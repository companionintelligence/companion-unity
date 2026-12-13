using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.Core.Auth
{
    /// <summary>
    /// An <see cref="ISignInStore"/> for one app and one server origin, kept on a settings store: PlayerPrefs on a device
    /// (<see cref="ConfigOverrides.Store"/>, which the engine assembly makes PlayerPrefs), a
    /// <see cref="MemorySettingsStore"/> in tests. Each app (its sign-in client id) and each server origin
    /// (<c>https://host:port</c>, no path) has its own keys, so a token is only ever sent to the server that issued it:
    /// <c>Companion.Account.&lt;client id&gt;.&lt;escaped origin&gt;.Session</c>, <c>.Pending</c> and <c>.SeenCodes</c>.
    /// <para>The session is <c>{"token","email","name"}</c>, plus <c>refresh_token</c>, <c>expires_at_ms</c> (Unix ms) and
    /// <c>scope</c> when the session has them (a CI Portal sign-in). A session kept before those existed reads back as
    /// it was.</para>
    /// <para>PlayerPrefs is plain text in the app's private storage, not a secure store. On an iPhone the apps keep the
    /// session in the Keychain instead, and on Android sealed with a key in the Android Keystore
    /// (<see cref="KeychainSignInStore"/>, chosen by <see cref="SignInStores"/>), and this store holds only the rest; see
    /// the package README.</para>
    /// </summary>
    public sealed class SettingsSignInStore : ISignInStore
    {
        public const string KeyPrefix = "Companion.Account.";

        private readonly ISettingsStore _settings;

        /// <summary>The app's sign-in client id, such as <c>companion-unity-scan</c>.</summary>
        public string ClientId { get; }

        /// <summary>The server's origin, <c>https://host:port</c>.</summary>
        public string Origin { get; }

        /// <summary>The keys' common start: <c>Companion.Account.&lt;client id&gt;.&lt;escaped origin&gt;</c>.</summary>
        public string Key { get; }

        /// <summary>
        /// The store for <paramref name="clientId"/> on <paramref name="origin"/>. <paramref name="settings"/> null means
        /// <see cref="ConfigOverrides.Store"/> as it is at each read and write (PlayerPrefs in the player).
        /// </summary>
        public SettingsSignInStore(ISettingsStore settings, string clientId, string origin)
        {
            if (string.IsNullOrWhiteSpace(clientId)) throw new ArgumentException("A client id is needed.", nameof(clientId));
            if (string.IsNullOrWhiteSpace(origin)) throw new ArgumentException("An origin is needed.", nameof(origin));
            _settings = settings;
            ClientId = clientId.Trim();
            Origin = origin.Trim().ToLowerInvariant();
            Key = KeyPrefix + ClientId + "." + Uri.EscapeDataString(Origin);
        }

        /// <summary>The store for <paramref name="clientId"/> on <paramref name="server"/>'s origin; null when the server is not a usable address.</summary>
        public static SettingsSignInStore For(ISettingsStore settings, string clientId, EndpointUrl server) =>
            server.IsValid ? new SettingsSignInStore(settings, clientId, OriginOf(server)) : null;

        /// <summary>The token kept for <paramref name="clientId"/> on <paramref name="server"/>'s origin, or null. Never log it.</summary>
        public static string TokenFor(ISettingsStore settings, string clientId, EndpointUrl server)
        {
            if (!server.IsValid || string.IsNullOrWhiteSpace(clientId)) return null;
            string token = For(settings, clientId, server).Session?.token;
            return string.IsNullOrEmpty(token) ? null : token;
        }

        /// <summary>A server's origin: scheme, host and port (the port only when it is not the scheme's default), no path.</summary>
        public static string OriginOf(EndpointUrl server)
        {
            if (!server.IsValid) return string.Empty;
            return server.Scheme + "://" + server.HostForUrl + (server.IsDefaultPort ? string.Empty : ":" + server.Port.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>The settings store as it is now: the one given, or <see cref="ConfigOverrides.Store"/>.</summary>
        internal ISettingsStore Settings => _settings ?? ConfigOverrides.Store;

        /// <summary>The session's key: <c>Companion.Account.&lt;client id&gt;.&lt;escaped origin&gt;.Session</c>.</summary>
        internal string SessionKey => Key + ".Session";

        /// <summary>
        /// The client id and origin of a session's key (<see cref="SessionKey"/>), when <paramref name="key"/> is one this
        /// store would write for a client id without dots (as <see cref="DeviceClientIds"/> are); false for any other key.
        /// </summary>
        internal static bool TryReadSessionKey(string key, out string clientId, out string origin)
        {
            clientId = origin = null;
            const string end = ".Session";
            if (key == null || !key.StartsWith(KeyPrefix, StringComparison.Ordinal) || !key.EndsWith(end, StringComparison.Ordinal)) return false;
            string middle = key.Substring(KeyPrefix.Length, Math.Max(0, key.Length - KeyPrefix.Length - end.Length));
            int dot = middle.IndexOf('.');
            if (dot <= 0 || dot == middle.Length - 1) return false;
            string id = middle.Substring(0, dot), unescaped = Uri.UnescapeDataString(middle.Substring(dot + 1));
            if (string.IsNullOrWhiteSpace(id) || unescaped.IndexOf("://", StringComparison.Ordinal) <= 0) return false;
            if (new SettingsSignInStore(null, id, unescaped).SessionKey != key) return false;
            clientId = id;
            origin = unescaped;
            return true;
        }

        public ShellSession Session
        {
            get => ReadSession(Settings.GetString(SessionKey), Origin);
            set
            {
                ISettingsStore settings = Settings;
                if (value == null || string.IsNullOrEmpty(value.token)) settings.DeleteKey(SessionKey);
                else settings.SetString(SessionKey, SessionJson(value));
                settings.Save();
            }
        }

        /// <summary>A session as kept (<see cref="SessionJson"/>), for <paramref name="origin"/>; null when it holds no token.</summary>
        internal static ShellSession ReadSession(string json, string origin)
        {
            if (string.IsNullOrEmpty(json) || !MiniJson.TryGetString(json, "token", out string token) || string.IsNullOrEmpty(token)) return null;
            MiniJson.TryGetString(json, "email", out string email);
            MiniJson.TryGetString(json, "name", out string name);
            MiniJson.TryGetString(json, "refresh_token", out string refreshToken);
            MiniJson.TryGetString(json, "expires_at_ms", out string expiresAt);
            MiniJson.TryGetString(json, "scope", out string scope);
            long.TryParse(expiresAt, NumberStyles.Integer, CultureInfo.InvariantCulture, out long expiresAtUnixMs);
            return new ShellSession
            {
                token = token,
                server = origin,
                email = email,
                name = name,
                refreshToken = string.IsNullOrEmpty(refreshToken) ? null : refreshToken,
                expiresAtUnixMs = Math.Max(0, expiresAtUnixMs),
                scope = string.IsNullOrEmpty(scope) ? null : scope,
            };
        }

        /// <summary>A session as kept: token, email and name always; refresh token, expiry and scope only when it has them.</summary>
        internal static string SessionJson(ShellSession session)
        {
            var fields = new List<(string key, string value)> { ("token", session.token), ("email", session.email), ("name", session.name) };
            if (!string.IsNullOrEmpty(session.refreshToken)) fields.Add(("refresh_token", session.refreshToken));
            if (session.expiresAtUnixMs > 0) fields.Add(("expires_at_ms", session.expiresAtUnixMs.ToString(CultureInfo.InvariantCulture)));
            if (!string.IsNullOrEmpty(session.scope)) fields.Add(("scope", session.scope));
            return MiniJson.Object(fields.ToArray());
        }

        public PendingSignIn Pending
        {
            get
            {
                string json = Settings.GetString(Key + ".Pending");
                if (string.IsNullOrEmpty(json) || !MiniJson.TryGetString(json, "verifier", out string verifier)) return null;
                MiniJson.TryGetString(json, "server", out string server);
                MiniJson.TryGetString(json, "startedAtMs", out string started);
                long.TryParse(started, NumberStyles.Integer, CultureInfo.InvariantCulture, out long startedAtMs);
                return new PendingSignIn { verifier = verifier, server = server, startedAtMs = startedAtMs };
            }
            set
            {
                ISettingsStore settings = Settings;
                if (value == null) settings.DeleteKey(Key + ".Pending");
                else settings.SetString(Key + ".Pending", MiniJson.Object(("verifier", value.verifier), ("server", value.server),
                                                                           ("startedAtMs", value.startedAtMs.ToString(CultureInfo.InvariantCulture))));
                settings.Save();
            }
        }

        public List<string> SeenCodes
        {
            get
            {
                string joined = Settings.GetString(Key + ".SeenCodes");
                var codes = new List<string>();
                if (string.IsNullOrEmpty(joined)) return codes;
                foreach (string code in joined.Split('\n'))
                {
                    if (code.Length > 0) codes.Add(code);
                }
                return codes;
            }
            set
            {
                ISettingsStore settings = Settings;
                if (value == null || value.Count == 0) settings.DeleteKey(Key + ".SeenCodes");
                else settings.SetString(Key + ".SeenCodes", string.Join("\n", value));
                settings.Save();
            }
        }
    }
}
