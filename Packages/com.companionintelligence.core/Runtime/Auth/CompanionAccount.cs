using System;
using System.Collections;
using System.Collections.Generic;
using Companion.Core.Net;
using Companion.Core.Settings;
using UnityEngine;

namespace Companion.Core.Auth
{
    /// <summary>
    /// An app's Companion Account on its identity server: a Scan-server <see cref="DeviceSignIn"/> or renewable CI Portal
    /// <see cref="PortalSignIn"/> for the app's client id (<see cref="DeviceClientIds"/>), ticked every frame, with the token
    /// kept per app and server origin where <see cref="SignInStores"/> says (the iOS Keychain on an iPhone, the Android
    /// Keystore on Android, PlayerPrefs elsewhere), or on the store <see cref="SetPortalServer"/> is given. It lives on the
    /// app's own object, so polling goes
    /// on while the sign-in page is hidden (a hand panel put away). Core's <c>AccountPage</c> shows it.
    /// <para>Portal sessions renew through OAuth. Scan-server tokens are exposed only to their issuing server through
    /// <see cref="TokenFor"/>, never to another service.</para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CompanionAccount : MonoBehaviour
    {
        /// <summary>Tests only: every sign-in request goes here instead of the network (an in-memory server).</summary>
        internal static IHttpTransport TransportForTests;

        /// <summary>Tests only: the sign-in's clock in milliseconds, so a test can pass a poll interval without waiting.</summary>
        internal static Func<long> ClockForTests;

        private static IHttpTransport s_transport;
        private PortalSignIn _portalSignIn;
        private float _nextPortalSessionCheck;

        /// <summary>The Portal OAuth session when this account uses CI Portal; null for a Scan-server account.</summary>
        public PortalSignIn Portal => _portalSignIn;

        /// <summary>The app's sign-in client id, such as <c>companion-unity-scan</c>.</summary>
        public string ClientId { get; private set; }

        /// <summary>What signing in does in this app, in plain words: the sign-in page shows it.</summary>
        public string Purpose { get; set; } = string.Empty;

        /// <summary>How to give this app an identity server address, for the page to say when it has none.</summary>
        public string ServerHint { get; set; } = "Set the CI Portal address (Companion.Url.Portal or COMPANION_PORTAL_URL).";

        /// <summary>The identity server's address as resolved from settings, environment, build values and the asset.</summary>
        public EndpointCheck Server { get; private set; }

        /// <summary>The identity server's plain-language name for the account page.</summary>
        public string ServerLabel { get; private set; } = "Scan server";

        /// <summary>The sign-in for <see cref="Server"/>; it reports a missing server itself (<see cref="DeviceSignInProblem.NoServer"/>).</summary>
        public DeviceSignIn SignIn { get; private set; }

        /// <summary>Why the server's address cannot be used (not set, plain http in a release build, ...), or null when it can.</summary>
        public string ServerProblem => Server.IsUsable ? null : Server.Status == EndpointStatus.NotConfigured ? null : Server.Message;

        /// <summary>The server's origin for the page (<c>https://host:port</c>), or empty.</summary>
        public string Origin => Server.IsUsable ? SettingsSignInStore.OriginOf(Server.Url) : string.Empty;

        /// <summary>Raised when the sign-in changes, and when the server does.</summary>
        public event Action Changed;

        /// <summary>The account on <paramref name="host"/> (added once), for <paramref name="clientId"/>.</summary>
        public static CompanionAccount Attach(GameObject host, string clientId, string purpose)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            CompanionAccount account = host.GetComponent<CompanionAccount>();
            if (account == null) account = host.AddComponent<CompanionAccount>();
            account.ClientId = clientId;
            account.Purpose = purpose ?? string.Empty;
            if (account.SignIn == null) account.SetServer(default, validate: false);
            return account;
        }

        /// <summary>
        /// Points the account at the Scan server <paramref name="server"/> (an unusable one too: the page then says why). A
        /// new origin gets a new sign-in, with the token kept for that origin; with <paramref name="validate"/> a kept token
        /// is checked with whoami at once, as at the app's start. The same origin again changes nothing.
        /// </summary>
        public void SetServer(EndpointCheck server, bool validate = true)
        {
            if (string.IsNullOrEmpty(ClientId)) throw new InvalidOperationException("Attach the account with a client id first.");
            ServerLabel = "Scan server";
            EndpointUrl url = server.IsUsable ? server.Url : default;
            if (_portalSignIn == null && SignIn != null && SignIn.Server.ToString() == url.ToString())
            {
                // The same address (or still none): the sign-in carries on; only the reason an address is unusable may differ.
                Server = server;
                Changed?.Invoke();
                return;
            }
            if (_portalSignIn != null) _portalSignIn.Changed -= OnSignInChanged;
            _portalSignIn = null;
            if (SignIn != null)
            {
                SignIn.Changed -= OnSignInChanged;
                SignIn.Cancel();
            }
            Server = server;
            // On an iPhone or Android this also moves a token an older build kept in PlayerPrefs into the keychain.
            SignIn = new DeviceSignIn(Transport, SignInStores.For(null, ClientId, url), ClientId, url, SystemInfo.deviceModel,
                                      SystemInfo.operatingSystem, ClockForTests);
            SignIn.Changed += OnSignInChanged;
            if (validate && SignIn.HasToken) SignIn.ValidateStoredSession();
            Changed?.Invoke();
        }

        /// <summary>Points this account at CI Portal, using its device-grant flow and renewable OAuth session.</summary>
        public void SetPortalServer(EndpointCheck portal, ISettingsStore sessionStore = null)
        {
            if (string.IsNullOrEmpty(ClientId)) throw new InvalidOperationException("Attach the account with a client id first.");
            ServerLabel = "CI Portal";
            EndpointUrl url = portal.IsUsable ? portal.Url : default;
            if (_portalSignIn != null && _portalSignIn.Portal.ToString() == url.ToString())
            {
                Server = portal;
                Changed?.Invoke();
                return;
            }
            if (SignIn != null)
            {
                SignIn.Changed -= OnSignInChanged;
                SignIn.Cancel();
            }

            Server = portal;
            _portalSignIn = new PortalSignIn(Transport, sessionStore, ClientId, url, SystemInfo.deviceModel,
                SystemInfo.operatingSystem, ClockForTests);
            SignIn = _portalSignIn.SignIn;
            _portalSignIn.Changed += OnSignInChanged;
            Changed?.Invoke();
        }

        /// <summary>Signs out and clears the complete session, including a Portal refresh token.</summary>
        public void SignOut()
        {
            if (_portalSignIn != null) _portalSignIn.SignOut();
            else SignIn?.SignOut();
        }

        /// <summary>
        /// Reads the build's addresses (a test build's <c>companion-build.json</c>) over <paramref name="endpoints"/> (none: an
        /// empty asset, so PlayerPrefs and the environment only), then points the account at the Scan server they give.
        /// For apps whose own start-up does not read the build's addresses.
        /// </summary>
        public IEnumerator UseScanServerOf(ServiceEndpoints endpoints)
        {
            ServiceEndpoints asset = endpoints != null ? endpoints : ServiceEndpoints.CreateEmpty();
            Dictionary<string, string> addresses = null;
            yield return BuildOverridesFile.Load((found, problem) =>
            {
                addresses = found;
                if (problem != null) Debug.LogWarning("[account] " + problem);
            });
            ServiceEndpoints resolved = addresses != null && addresses.Count > 0 ? asset.WithBuildValues(addresses) : asset;
            SetServer(resolved.Resolve(CompanionService.ScanServer));
        }

        /// <summary>Reads configured build values and uses CI Portal, defaulting to its public origin.</summary>
        public IEnumerator UsePortalServerOf(ServiceEndpoints endpoints, ISettingsStore sessionStore = null)
        {
            ServiceEndpoints defaults = ServiceEndpoints.CreateEmpty();
            string configured = endpoints != null ? endpoints.AssetValue(CompanionService.Portal) : string.Empty;
            defaults.SetAssetValue(CompanionService.Portal,
                string.IsNullOrWhiteSpace(configured) ? "https://hub.ci.computer" : configured);
            Dictionary<string, string> addresses = null;
            yield return BuildOverridesFile.Load((found, problem) =>
            {
                addresses = found;
                if (problem != null) Debug.LogWarning("[account] " + problem);
            });
            ServiceEndpoints resolved = addresses != null && addresses.Count > 0 ? defaults.WithBuildValues(addresses) : defaults;
            SetPortalServer(resolved.Resolve(CompanionService.Portal), sessionStore);
        }

        /// <summary>
        /// The token to send to <paramref name="server"/> as <c>Authorization: Bearer</c>: the one kept for this app on that
        /// server's origin, or null. Null too while that server says it needs no sign-in. Never log it.
        /// </summary>
        public string TokenFor(EndpointCheck server)
        {
            if (!server.IsUsable || _portalSignIn != null) return null;
            if (SignIn != null && SignIn.Enabled == false && SettingsSignInStore.OriginOf(SignIn.Server) == SettingsSignInStore.OriginOf(server.Url)) return null;
            return SignInStores.TokenFor(null, ClientId, server.Url);
        }

        private static IHttpTransport Transport => TransportForTests ?? (s_transport ?? (s_transport = new UnityHttpTransport()));

        private void OnSignInChanged() => Changed?.Invoke();

        private void Update()
        {
            if (_portalSignIn == null)
            {
                SignIn?.Tick();
                return;
            }

            _portalSignIn.Tick();
            if (Time.unscaledTime < _nextPortalSessionCheck) return;
            _nextPortalSessionCheck = Time.unscaledTime + 15f;
            long expiresAt = _portalSignIn.AccessTokenExpiresAtUnixMs;
            long remaining = expiresAt - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (expiresAt > 0 && remaining <= PortalSignIn.RefreshMarginSeconds * 1000L && !_portalSignIn.Renewing)
                _ = _portalSignIn.GetAccessTokenAsync(); // refresh stays in the Portal session store; the token is not logged or displayed
        }

        private void OnDestroy()
        {
            if (SignIn == null) return;
            SignIn.Changed -= OnSignInChanged;
            if (_portalSignIn != null) _portalSignIn.Changed -= OnSignInChanged;
            // Stops a poll in flight; the kept token stays.
            SignIn.Cancel();
        }
    }
}
