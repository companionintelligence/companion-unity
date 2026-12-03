using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Core.Auth;
using Companion.Core.Qr;
using Companion.Core.UI;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// "Sign in to Companion" in Compass: the CI Portal sign-in (<see cref="CompassPortal"/>) on Compass's own panel, as a
    /// <see cref="CompassUi.Screen"/>. While a code is shown: the address to open and the code, how long it lasts, the QR
    /// code of the address with the code in it beside them, New code, Open link (on a phone or a computer, which can open the
    /// Portal's page themselves) and Cancel. Signed in: the account, the Memory Compass reads with it (or why none), Sign
    /// out and Back. With no Portal address: why, and Portal address to type one.
    /// <para>Core's AccountPage draws the Scan server's sign-in (<c>CompanionAccount</c>) only, so Compass builds its own
    /// from the same parts until core's page takes a Portal sign-in.</para>
    /// </summary>
    public sealed class PortalAccountPage
    {
        /// <summary>The page's title until signed in, and after (core's AccountPage's own).</summary>
        public const string Title = "Sign in to Companion";
        public const string SignedInTitle = "Companion Account";

        /// <summary>Tests only: where Open link goes instead of the system's browser.</summary>
        internal static Action<string> OpenUrlForTests;

        private readonly CompassUi _ui;
        private readonly CompassPortal _portal;
        private readonly string _purpose;
        private readonly bool _canOpenLinks;
        private readonly Action _closed;
        private readonly Action _typeAddress;
        private Texture2D _qr;
        private string _qrPayload;
        private int _shownVersion = -1;
        private string _shownActions;

        /// <param name="canOpenLinks">A phone or a computer: Open link takes the person to the Portal's page in a browser.</param>
        /// <param name="closed">Back or Cancel was pressed.</param>
        /// <param name="typeAddress">Portal address was pressed: the system keyboard for one.</param>
        public PortalAccountPage(CompassUi ui, CompassPortal portal, string purpose, bool canOpenLinks, Action closed, Action typeAddress)
        {
            _ui = ui;
            _portal = portal ?? throw new ArgumentNullException(nameof(portal));
            _purpose = purpose ?? string.Empty;
            _canOpenLinks = canOpenLinks;
            _closed = closed;
            _typeAddress = typeAddress;
        }

        /// <summary>True while the panel shows this page (no other screen since).</summary>
        public bool IsShowing => _ui != null && _ui.ScreenVersion == _shownVersion;

        /// <summary>The QR code shown now (tests read it); null when none is.</summary>
        public Texture2D Qr => _qr;

        /// <summary>Opens the page and starts the sign-in (a code is asked for unless signed in, or one is shown already).</summary>
        public void Open()
        {
            _portal.SignIn?.SignIn.Begin();
            Show();
        }

        /// <summary>Draws the page as the sign-in stands now.</summary>
        public void Show()
        {
            if (_ui == null) return;
            CompassUi.Screen screen = Build();
            _ui.Show(screen);
            _shownVersion = _ui.ScreenVersion;
            _shownActions = ActionsKey(screen);
        }

        /// <summary>
        /// The sign-in changed while the page shows: the page is drawn again when its buttons change, else only its text (so
        /// a renewal or a poll does not rebuild the buttons under the person's finger).
        /// </summary>
        public void Refresh()
        {
            if (!IsShowing) return;
            CompassUi.Screen screen = Build();
            if (ActionsKey(screen) != _shownActions || screen.Picture != _ui.Picture.texture)
            {
                Show();
                return;
            }
            _ui.SetBody(screen.Body);
        }

        /// <summary>Each half second while it shows: the code's countdown.</summary>
        public void Tick()
        {
            if (IsShowing && State == DeviceSignInState.ShowingCode) _ui.SetBody(Body());
        }

        private DeviceSignInState State => _portal.SignIn != null ? _portal.SignIn.SignIn.State : DeviceSignInState.Idle;

        /// <summary>The screen as the sign-in stands now (EditMode tests read it without a panel).</summary>
        public CompassUi.Screen Build()
        {
            DeviceSignIn signIn = _portal.SignIn?.SignIn;
            DeviceSignInState state = State;
            bool code = state == DeviceSignInState.ShowingCode && _portal.HasAddress;
            // The QR code first: the text says to scan it only when there is one.
            ShowQr(code ? signIn.VerificationUriComplete : null);
            var screen = new CompassUi.Screen
            {
                Title = _portal.SignedIn ? SignedInTitle : Title,
                TitleIcon = UiIcon.Account,
                Body = Body(),
                Picture = _qr,
            };

            if (!_portal.HasAddress)
            {
                screen.Actions.Add(("Portal address", () => _typeAddress?.Invoke()));
                screen.Actions.Add(("Back", Close));
                return screen;
            }
            if (_portal.SignedIn)
            {
                if (_portal.State == CompassPortal.MemoryState.Failed) screen.Actions.Add(("Find my Memory", _portal.FindMemoryAgain));
                screen.Actions.Add(("Sign out", _portal.SignOut));
                screen.Actions.Add(("Back", Close));
                return screen;
            }
            bool underWay = state == DeviceSignInState.Checking || code;
            if (state != DeviceSignInState.Checking && signIn != null && signIn.CanAskForCode)
                screen.Actions.Add(("New code", () => _portal.SignIn?.SignIn.NewCode()));
            if (code && _canOpenLinks && !string.IsNullOrEmpty(signIn.VerificationUriComplete))
                screen.Actions.Add(("Open link", () => OpenLink(signIn.VerificationUriComplete)));
            if (!underWay) screen.Actions.Add(("Portal address", () => _typeAddress?.Invoke()));
            screen.Actions.Add((underWay ? "Cancel" : "Back", Close));
            return screen;
        }

        /// <summary>The page's text as the sign-in stands now. Never a token.</summary>
        public string Body()
        {
            var lines = new List<string>();
            if (!_portal.HasAddress)
            {
                lines.Add("No CI Portal address is set.");
                string why = _portal.Address.Status == Companion.Core.Net.EndpointStatus.NotConfigured ? null : _portal.Address.Message;
                if (!string.IsNullOrEmpty(why)) lines.Add(why);
                lines.Add("Type your Portal's (Portal address), or give it at launch (portalUrl).");
                lines.Add(_purpose);
                return Join(lines);
            }
            DeviceSignIn signIn = _portal.SignIn.SignIn;
            switch (signIn.State)
            {
                case DeviceSignInState.ShowingCode:
                    lines.Add("Open this address on your phone or computer and enter the code" + (_qr != null ? ", or scan the QR code:" : ":"));
                    lines.Add(signIn.VerificationUri);
                    lines.Add(signIn.GroupedCode);
                    lines.Add("Expires in " + (signIn.SecondsLeft / 60).ToString(CultureInfo.InvariantCulture) + ":" +
                              (signIn.SecondsLeft % 60).ToString("00", CultureInfo.InvariantCulture));
                    if (_canOpenLinks) lines.Add("Or press Open link to approve it here.");
                    lines.Add("Pick your Memory on the Portal's page: Compass reads it with this sign-in.");
                    lines.Add(signIn.Message);
                    break;
                case DeviceSignInState.Checking:
                    lines.Add("Asking the CI Portal for a code…");
                    break;
                case DeviceSignInState.SignedIn:
                    lines.Add("Signed in as " + signIn.Account + ".");
                    lines.Add(MemoryLine());
                    lines.Add(_portal.SignIn.RenewalMessage);
                    lines.Add(_purpose);
                    break;
                default:
                    lines.Add(Headline(signIn));
                    lines.Add(signIn.Message);
                    if (signIn.CanAskForCode) lines.Add("Press New code to sign in with a code from your phone.");
                    lines.Add(_purpose);
                    break;
            }
            lines.Add("CI Portal: " + _portal.Origin);
            return Join(lines);
        }

        /// <summary>What the sign-in reads, for the page and Settings.</summary>
        public string MemoryLine()
        {
            switch (_portal.State)
            {
                case CompassPortal.MemoryState.Finding: return "Finding your Memory on the CI Portal…";
                case CompassPortal.MemoryState.Found:
                    return "Your Memory: " + (_portal.Memory.Name != null ? _portal.Memory.Name + ", " : string.Empty) + HostOf(_portal.Memory.Url) +
                           ". Compass reads your history, places and photos from it, read only.";
                case CompassPortal.MemoryState.Failed: return _portal.MemoryProblem;
                default: return string.Empty;
            }
        }

        private static string Headline(DeviceSignIn signIn)
        {
            switch (signIn.State)
            {
                case DeviceSignInState.Expired: return "The code expired.";
                case DeviceSignInState.Denied: return "Sign-in declined.";
                case DeviceSignInState.Failed: return "Couldn't sign in.";
                default:
                    return signIn.Problem == DeviceSignInProblem.SignedOut ? "Signed out." :
                           signIn.Problem == DeviceSignInProblem.SessionEnded ? "Your sign-in has ended: sign in again." : "Not signed in.";
            }
        }

        private void Close()
        {
            DeviceSignIn signIn = _portal.SignIn?.SignIn;
            if (signIn != null && (signIn.State == DeviceSignInState.Checking || signIn.State == DeviceSignInState.ShowingCode)) signIn.Cancel();
            ShowQr(null);
            _shownVersion = -1;
            _closed?.Invoke();
        }

        private static void OpenLink(string url)
        {
            if (OpenUrlForTests != null) OpenUrlForTests(url);
            else Application.OpenURL(url);
        }

        /// <summary>The QR code of <paramref name="payload"/>, made once per payload; null drops it.</summary>
        private void ShowQr(string payload)
        {
            if (payload == _qrPayload) return;
            if (_qr != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_qr);
                else UnityEngine.Object.DestroyImmediate(_qr);
                _qr = null;
            }
            _qrPayload = payload;
            if (string.IsNullOrEmpty(payload)) return;
            try
            {
                _qr = QrTexture.Render(QrCode.EncodeText(payload, QrEcc.Medium));
            }
            catch (Exception e)
            {
                // Too long for a QR code (never for the Portal's address): the address and the code are there to type.
                Debug.LogWarning("[Compass] No QR code for the sign-in address: " + e.Message);
                _qr = null;
            }
        }

        private static string ActionsKey(CompassUi.Screen screen)
        {
            var labels = new List<string>();
            foreach ((string label, Action action) entry in screen.Actions) labels.Add(entry.label);
            return string.Join("|", labels);
        }

        private static string Join(List<string> lines) => string.Join("\n", lines.FindAll(l => !string.IsNullOrEmpty(l)));

        internal static string HostOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ? uri.Host + (uri.IsDefaultPort ? string.Empty : ":" + uri.Port) : url;
    }
}
