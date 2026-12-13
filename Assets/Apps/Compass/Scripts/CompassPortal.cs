using System;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Geo.Places;
using Companion.Geo.Unity;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Compass's Companion Account: a CI Portal sign-in (core's <see cref="PortalSignIn"/>, client
    /// <see cref="DeviceClientIds.Compass"/>) and the Companion Memory it may read. When the person picks one of their
    /// Memories while approving the code, the access token's audience names it (<c>urn:ci:device:&lt;id&gt;</c>); the Portal's
    /// list of the person's Memories gives its address (<see cref="PortalMemoryFinder"/>), and Compass then reads it with
    /// the token (<see cref="MemoryConnection.UseBearer"/>). Nothing here is drawn: <see cref="PortalAccountPage"/> shows it.
    /// <para>The tokens are kept per Portal and app where core's <see cref="SignInStores"/> keeps them: the Keychain on an
    /// iPhone, the Android Keystore on Android, PlayerPrefs elsewhere; a settings store given here (tests) keeps them on
    /// that store. Call everything from
    /// Unity's main thread; <see cref="Tick"/> each frame. No token is logged or shown.</para>
    /// </summary>
    public sealed class CompassPortal
    {
        /// <summary>
        /// The CI Portal everyone can sign in at: Compass's address when nothing names another (launch, Settings, the
        /// environment, the build), so Sign in goes straight to a code, with no address to type on a headset first. Core's
        /// <c>CompanionAccount</c> uses the same one for the Scan app.
        /// </summary>
        public const string PublicAddress = "https://hub.ci.computer";

        /// <summary>Where the search for the person's Memory stands.</summary>
        public enum MemoryState
        {
            /// <summary>Not signed in, or no Portal.</summary>
            None,
            /// <summary>Asking the Portal where the Memory is.</summary>
            Finding,
            /// <summary><see cref="Memory"/> is the one the sign-in may read.</summary>
            Found,
            /// <summary>None to read: <see cref="MemoryProblem"/> says why.</summary>
            Failed,
        }

        private readonly IHttpTransport _transport;
        private readonly ISettingsStore _settings;
        private readonly string _deviceName;
        private readonly string _devicePlatform;
        private readonly Func<long> _clockMs;
        private readonly Func<long> _unixTimeMs;
        private CancellationTokenSource _lookup;
        // The audience the last search was for: a renewal (same audience) does not search again.
        private string _lookedUpFor;

        /// <param name="settings">Where the tokens are kept (tests); null for where core's <see cref="SignInStores"/> keeps them: the Keychain on an iPhone, the Android Keystore on Android, PlayerPrefs elsewhere.</param>
        public CompassPortal(IHttpTransport transport, ISettingsStore settings, string deviceName, string devicePlatform,
                             Func<long> clockMs = null, Func<long> unixTimeMs = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _settings = settings;
            _deviceName = deviceName;
            _devicePlatform = devicePlatform;
            _clockMs = clockMs;
            _unixTimeMs = unixTimeMs;
            SetAddress(default);
        }

        /// <summary>The Portal's address as Compass resolved it (launch, Settings, the environment, the build), usable or not.</summary>
        public EndpointCheck Address { get; private set; }

        /// <summary>The sign-in on <see cref="Address"/>; an unusable address gives one that reports NoServer.</summary>
        public PortalSignIn SignIn { get; private set; }

        public bool HasAddress => Address.IsUsable;

        /// <summary>The Portal's origin for the page (<c>https://host</c>), or empty.</summary>
        public string Origin => HasAddress && SignIn != null ? SignIn.Origin ?? string.Empty : string.Empty;

        public bool SignedIn => SignIn != null && SignIn.HasSession;

        public MemoryState State { get; private set; }

        /// <summary>The Memory the sign-in may read, once found.</summary>
        public PortalMemory Memory { get; private set; }

        /// <summary>Why there is no Memory to read (<see cref="MemoryState.Failed"/>), in words for the page; null otherwise.</summary>
        public string MemoryProblem { get; private set; }

        /// <summary>Raised on the main thread when the sign-in, its Memory or the address changes, and after each renewal.</summary>
        public event Action Changed;

        /// <summary>
        /// Points the sign-in at the Portal at <paramref name="address"/>. A new origin gets a new sign-in (a kept one for
        /// that origin carries on, and its Memory is looked up); the same origin changes nothing but the reason shown.
        /// </summary>
        public void SetAddress(EndpointCheck address)
        {
            EndpointUrl url = address.IsUsable ? address.Url : default;
            if (SignIn != null && SignIn.Portal.ToString() == url.ToString())
            {
                Address = address;
                Changed?.Invoke();
                return;
            }
            if (SignIn != null)
            {
                SignIn.Changed -= OnSignInChanged;
                SignIn.SignIn.Cancel();
            }
            Address = address;
            SignIn = new PortalSignIn(_transport, _settings, DeviceClientIds.Compass, url, _deviceName, _devicePlatform, _clockMs, _unixTimeMs);
            SignIn.Changed += OnSignInChanged;
            Forget();
            OnSignInChanged();
        }

        /// <summary>Call each frame: the sign-in sends its polls while a code is shown.</summary>
        public void Tick() => SignIn?.Tick();

        /// <summary>Asks the Portal for the Memory again (after it could not be found, or was offline).</summary>
        public void FindMemoryAgain()
        {
            _lookedUpFor = null;
            OnSignInChanged();
        }

        /// <summary>Signs out: both tokens are forgotten here (the Portal is not called), and so is the Memory.</summary>
        public void SignOut() => SignIn?.SignOut();

        private void OnSignInChanged()
        {
            string audience = SignedIn ? SignIn.MemoryAudience : null;
            if (!SignedIn)
            {
                if (State != MemoryState.None) Forget();
            }
            else if (audience == null)
            {
                // Signed in, but for no Memory: the person picked none on the Portal's page.
                Forget();
                State = MemoryState.Failed;
                MemoryProblem = MemoryLookup.NoMemoryPicked;
            }
            else if (audience != _lookedUpFor)
            {
                LookUpAsync(audience).Forget();
                return;
            }
            Changed?.Invoke();
        }

        private async Task LookUpAsync(string audience)
        {
            Forget();
            _lookedUpFor = audience;
            _lookup = new CancellationTokenSource();
            CancellationToken cancel = _lookup.Token;
            State = MemoryState.Finding;
            Changed?.Invoke();
            MemoryLookupResult found = await PortalMemoryFinder.FindAsync(_transport, SignIn.Portal.ToString(), SignIn, audience, cancel);
            // Signed out, or in again for another Memory, while the Portal answered: that answer is for nobody now.
            if (cancel.IsCancellationRequested || _lookedUpFor != audience) return;
            if (found.Ok)
            {
                State = MemoryState.Found;
                Memory = found.Memory;
                MemoryProblem = null;
            }
            else
            {
                State = MemoryState.Failed;
                Memory = null;
                MemoryProblem = found.Error;
            }
            Changed?.Invoke();
        }

        private void Forget()
        {
            // Cancelled, not disposed: the search it stops may still register on its token while it unwinds.
            _lookup?.Cancel();
            _lookup = null;
            _lookedUpFor = null;
            State = MemoryState.None;
            Memory = null;
            MemoryProblem = null;
        }
    }
}
