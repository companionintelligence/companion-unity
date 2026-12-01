using System;
using System.Collections;
using System.Collections.Generic;
using Companion.Core.Net;
using Companion.Core.Settings;
using UnityEngine;

namespace Companion.Core.Auth
{
    /// <summary>
    /// An app's Companion Account on its Scan server: one <see cref="DeviceSignIn"/> for the app's client id
    /// (<see cref="DeviceClientIds"/>) and the Scan server's address now, ticked every frame, with the token kept per app and
    /// server origin in the settings store (PlayerPrefs; <see cref="SettingsSignInStore"/>). It lives on the app's own
    /// object, so polling goes on while the sign-in page is hidden (a hand panel put away). Core's <c>AccountPage</c> shows it.
    /// <para>The token is a Scan-server session: an app sends it to that server only (<see cref="TokenFor"/>), never to
    /// another service.</para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CompanionAccount : MonoBehaviour
    {
        /// <summary>Tests only: every sign-in request goes here instead of the network (an in-memory server).</summary>
        internal static IHttpTransport TransportForTests;

        /// <summary>Tests only: the sign-in's clock in milliseconds, so a test can pass a poll interval without waiting.</summary>
        internal static Func<long> ClockForTests;

        private static IHttpTransport s_transport;

        /// <summary>The app's sign-in client id, such as <c>companion-unity-scan</c>.</summary>
        public string ClientId { get; private set; }

        /// <summary>What signing in does in this app, in plain words: the sign-in page shows it.</summary>
        public string Purpose { get; set; } = string.Empty;

        /// <summary>How to give this app a Scan server address, for the page to say when it has none.</summary>
        public string ServerHint { get; set; } = "Set the Scan server's address (Companion.Url.ScanServer or COMPANION_SCAN_SERVER_URL), " +
                                                  "or build with -scanServerUrl.";

        /// <summary>The Scan server's address as the app resolved it (PlayerPrefs, the environment, the build, the asset).</summary>
        public EndpointCheck Server { get; private set; }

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
            EndpointUrl url = server.IsUsable ? server.Url : default;
            if (SignIn != null && SignIn.Server.ToString() == url.ToString())
            {
                // The same address (or still none): the sign-in carries on; only the reason an address is unusable may differ.
                Server = server;
                Changed?.Invoke();
                return;
            }
            if (SignIn != null)
            {
                SignIn.Changed -= OnSignInChanged;
                SignIn.Cancel();
            }
            Server = server;
            SignIn = new DeviceSignIn(Transport, SettingsSignInStore.For(null, ClientId, url), ClientId, url, SystemInfo.deviceModel,
                                      SystemInfo.operatingSystem, ClockForTests);
            SignIn.Changed += OnSignInChanged;
            if (validate && SignIn.HasToken) SignIn.ValidateStoredSession();
            Changed?.Invoke();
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

        /// <summary>
        /// The token to send to <paramref name="server"/> as <c>Authorization: Bearer</c>: the one kept for this app on that
        /// server's origin, or null. Null too while that server says it needs no sign-in. Never log it.
        /// </summary>
        public string TokenFor(EndpointCheck server)
        {
            if (!server.IsUsable) return null;
            if (SignIn != null && SignIn.Enabled == false && SettingsSignInStore.OriginOf(SignIn.Server) == SettingsSignInStore.OriginOf(server.Url)) return null;
            return SettingsSignInStore.TokenFor(null, ClientId, server.Url);
        }

        private static IHttpTransport Transport => TransportForTests ?? (s_transport ?? (s_transport = new UnityHttpTransport()));

        private void OnSignInChanged() => Changed?.Invoke();

        private void Update() => SignIn?.Tick();

        private void OnDestroy()
        {
            if (SignIn == null) return;
            SignIn.Changed -= OnSignInChanged;
            // Stops a poll in flight; the kept token stays.
            SignIn.Cancel();
        }
    }
}
