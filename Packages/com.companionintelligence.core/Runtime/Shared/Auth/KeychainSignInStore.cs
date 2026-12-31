using System;
using System.Collections.Generic;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.Core.Auth
{
    /// <summary>
    /// An <see cref="ISignInStore"/> for one app and one server origin that keeps the session (the bearer token, a CI Portal
    /// sign-in's refresh token, the account's email and name) in a keychain, and the rest of the sign-in on the settings
    /// store as <see cref="SettingsSignInStore"/> does: a browser sign-in's pending PKCE verifier, good for 10 minutes, and
    /// the return codes seen. On an iPhone the keychain is the iOS Keychain (<see cref="IosKeychain"/>), so no token is in
    /// PlayerPrefs, which iOS keeps in NSUserDefaults: plain text that device and iCloud backups carry to other phones. On
    /// Android (Quest, PICO, the Aura, phones) it is the Android Keystore (<see cref="AndroidKeystore"/>), so no token is in
    /// PlayerPrefs there either, which Android keeps in SharedPreferences: plain text that Android's backup carries off the
    /// device. <see cref="SignInStores"/> chooses this store. The log names the keychain (<see cref="IKeychain.Name"/>).
    /// <para>The keychain item's account is the settings key the session had,
    /// <c>Companion.Account.&lt;client id&gt;.&lt;escaped origin&gt;.Session</c>, and it holds the same JSON.</para>
    /// <para><b>Moving over.</b> <see cref="MoveFromSettings"/> writes a session that a build without the keychain kept on the
    /// settings store into the keychain, then deletes its settings key; <see cref="SignInStores.For"/> runs it each time it
    /// makes a store, which the apps do at start and when the server changes, and core's start-up runs it for every
    /// session in PlayerPrefs, those of other servers too (<see cref="SignInStores.MoveAllFromSettings"/>). While a value is
    /// on the settings store under the session's key it is the one read: a session an older build wrote, or one the
    /// keychain refused (so it is the newest), or a sign-out the keychain refused (no token, so signed out).</para>
    /// <para><b>When the keychain refuses.</b> A refused move or write keeps the session on the settings store, the old
    /// store, and the log says why (once per account and run), so a keychain problem signs nobody out; the next start tries
    /// the move again. A refused read reads as signed out. Signing out deletes the keychain item and any copy on the
    /// settings store; when the keychain refuses the delete, a value without a token takes the item's place, and when it
    /// refuses that too, the settings store keeps one, which is read first and makes the next move delete the item: a
    /// session signed out never reads back. Neither the token nor the session's JSON is ever logged.</para>
    /// </summary>
    public sealed class KeychainSignInStore : ISignInStore
    {
        // What a sign-out leaves where the keychain refused to delete: no token, so it reads as signed out.
        internal const string SignedOut = "{}";

        // The keychain problems logged this run, by call and account: a keychain that keeps refusing is logged once, not at
        // every Scan server request.
        private static readonly HashSet<string> s_logged = new HashSet<string>(StringComparer.Ordinal);

        private readonly IKeychain _keychain;
        private readonly SettingsSignInStore _settings;

        /// <summary>
        /// The store for <paramref name="clientId"/> on <paramref name="origin"/>: the session in <paramref name="keychain"/>,
        /// the rest on <paramref name="settings"/> (null: <see cref="ConfigOverrides.Store"/> as it is at each read and
        /// write, PlayerPrefs in the player).
        /// </summary>
        public KeychainSignInStore(IKeychain keychain, ISettingsStore settings, string clientId, string origin)
        {
            _keychain = keychain ?? throw new ArgumentNullException(nameof(keychain));
            _settings = new SettingsSignInStore(settings, clientId, origin);
        }

        /// <summary>The app's sign-in client id, such as <c>companion-unity-scan</c>.</summary>
        public string ClientId => _settings.ClientId;

        /// <summary>The server's origin, <c>https://host:port</c>.</summary>
        public string Origin => _settings.Origin;

        /// <summary>The keychain item's account: <c>Companion.Account.&lt;client id&gt;.&lt;escaped origin&gt;.Session</c>.</summary>
        public string Account => _settings.SessionKey;

        public ShellSession Session
        {
            get
            {
                string left = _settings.Settings.GetString(Account);
                if (left != null) return SettingsSignInStore.ReadSession(left, Origin);
                if (_keychain.TryRead(Account, out string json, out string problem)) return SettingsSignInStore.ReadSession(json, Origin);
                Warn("read", "couldn't read the sign-in for " + Origin + " from " + _keychain.Name + " (" + problem + "); it reads as signed out");
                return null;
            }
            set
            {
                if (value == null || string.IsNullOrEmpty(value.token))
                {
                    SignOut();
                    return;
                }
                if (_keychain.TryWrite(Account, SettingsSignInStore.SessionJson(value), out string problem))
                {
                    DropSettingsCopy();
                    return;
                }
                Warn("write", _keychain.Name + " refused the sign-in for " + Origin + " (" + problem + "); it is kept in PlayerPrefs, " +
                              "and the next start moves it to " + _keychain.Name);
                _settings.Session = value;
            }
        }

        public PendingSignIn Pending
        {
            get => _settings.Pending;
            set => _settings.Pending = value;
        }

        public List<string> SeenCodes
        {
            get => _settings.SeenCodes;
            set => _settings.SeenCodes = value;
        }

        /// <summary>
        /// Moves a session kept on the settings store into the keychain and deletes its settings key. True when one was
        /// moved. One the keychain refuses stays where it is, read from there, and the log says why. A kept value without a
        /// token is a sign-out the keychain refused (or was never a sign-in): the keychain item is deleted now, and the value
        /// goes once it is.
        /// </summary>
        public bool MoveFromSettings()
        {
            ISettingsStore settings = _settings.Settings;
            string json = settings.GetString(Account);
            if (json == null) return false;
            if (SettingsSignInStore.ReadSession(json, Origin) == null)
            {
                if (_keychain.TryDelete(Account, out string refused)) DropSettingsCopy();
                else Warn("delete", _keychain.Name + " refused to delete the sign-in for " + Origin + " (" + refused + "); it stays signed out " +
                                    "in PlayerPrefs, and the next start deletes it");
                return false;
            }
            if (!_keychain.TryWrite(Account, json, out string problem))
            {
                Warn("move", "couldn't move the sign-in for " + Origin + " from PlayerPrefs to " + _keychain.Name + " (" + problem +
                             "); it stays in PlayerPrefs until the next start");
                return false;
            }
            DropSettingsCopy();
            CoreLog.Info(Prefix + "moved the sign-in for " + Origin + " from PlayerPrefs to " + _keychain.Name);
            return true;
        }

        /// <summary>Tests only: logs every keychain problem again, as at a new start.</summary>
        internal static void ForgetLoggedProblems()
        {
            lock (s_logged) s_logged.Clear();
        }

        private string Prefix => "[sign-in] " + ClientId + ": ";

        // Signing out: the item is deleted. When the keychain refuses, a value without a token takes its place; when it
        // refuses that too, the settings store keeps one, which is read before the keychain and which the next move turns
        // into the delete. Either way the session never reads back, now or after a restart.
        private void SignOut()
        {
            if (_keychain.TryDelete(Account, out string refused))
            {
                DropSettingsCopy();
                return;
            }
            if (_keychain.TryWrite(Account, SignedOut, out _))
            {
                Warn("delete", _keychain.Name + " refused to delete the sign-in for " + Origin + " (" + refused + "); a signed-out one " +
                               "took its place");
                DropSettingsCopy();
                return;
            }
            Warn("delete", _keychain.Name + " refused to delete the sign-in for " + Origin + " (" + refused + "); it stays signed out " +
                           "in PlayerPrefs, and the next start deletes it");
            ISettingsStore settings = _settings.Settings;
            settings.SetString(Account, SignedOut);
            settings.Save();
        }

        private void DropSettingsCopy()
        {
            ISettingsStore settings = _settings.Settings;
            if (settings.GetString(Account) == null) return;
            settings.DeleteKey(Account);
            settings.Save();
        }

        private void Warn(string call, string message) => WarnOnce(call + " " + Account, Prefix + message);

        /// <summary>Logs a keychain problem, once a run for <paramref name="what"/>: the call and the account.</summary>
        internal static void WarnOnce(string what, string message)
        {
            lock (s_logged)
            {
                if (!s_logged.Add(what)) return;
            }
            CoreLog.Warning(message);
        }
    }

    /// <summary>
    /// Where an app's sign-in is kept on this device, for <c>CompanionAccount</c> (Scan, Avatar) and <see cref="PortalSignIn"/>
    /// (Compass). With a <see cref="Keychain"/> (an iPhone or Android player) the session goes there
    /// (<see cref="KeychainSignInStore"/>); without one (macOS, the Editor and tests) it stays on the settings store,
    /// PlayerPrefs, as before (<see cref="SettingsSignInStore"/>).
    /// </summary>
    public static class SignInStores
    {
        /// <summary>
        /// The settings key that says this install has deleted what an earlier install of the app left in the keychain. It
        /// is no secret, and deleting the app deletes it with the rest of PlayerPrefs, while Keychain items outlive the app
        /// (Android deletes its Keystore key and files with the app, so there the delete finds nothing).
        /// </summary>
        public const string InstalledKey = "Companion.Keychain.Installed";

        /// <summary>
        /// What the account of every item of ours in the keychain starts with: the sign-ins
        /// (<see cref="SettingsSignInStore.KeyPrefix"/>) and the settings that are secrets (<see cref="SecretSettings"/>).
        /// </summary>
        public const string ItemPrefix = "Companion.";

        private static IKeychain s_keychain;

        /// <summary>
        /// The keychain sessions are kept in, or null to keep them on the settings store. Core's start-up sets the iOS
        /// Keychain in an iPhone player and the Android Keystore in an Android player (<see cref="StartKeychain"/>, once a
        /// run); on macOS and in the Editor it stays null. Tests set a <see cref="MemoryKeychain"/> or an
        /// <see cref="AndroidKeystore"/> over a stand-in plug-in, and put null back. Setting it logs keychain problems again,
        /// as at a new start.
        /// </summary>
        public static IKeychain Keychain
        {
            get => s_keychain;
            set
            {
                s_keychain = value;
                KeychainSignInStore.ForgetLoggedProblems();
            }
        }

        /// <summary>
        /// Core's start-up in an iPhone or Android player, before the first scene: makes <paramref name="keychain"/> where
        /// sessions are kept this run and moves into it the sessions the settings store keeps under
        /// <paramref name="sessionKeys"/> (<see cref="MoveAllFromSettings"/>); returns how many moved.
        /// <para>iOS Keychain items outlive the app, so at the first start of an install (no <see cref="InstalledKey"/> on the
        /// settings store) it first deletes every item an earlier install left in the keychain (<see cref="ItemPrefix"/>),
        /// then sets the key, and only then moves: deleting and reinstalling the app signs out, and an update from a build
        /// without the keychain keeps its sign-in. Setting the key before moving means a start cut short after it never
        /// deletes a session it moved. When the keychain refuses that delete, nothing is marked or moved, and this run keeps
        /// the sessions on the settings store, as without a keychain (the log says why); the next start tries again. Android
        /// deletes the app's Keystore key and files with the app, so there the delete finds nothing, and the start runs the
        /// same way.</para>
        /// <para>A keychain already set is kept, with what it remembers and the problems already logged: the start-up runs
        /// once a run.</para>
        /// </summary>
        public static int StartKeychain(IKeychain keychain, IEnumerable<string> sessionKeys)
        {
            if (keychain == null || s_keychain != null) return 0;
            ISettingsStore settings = ConfigOverrides.Store;
            if (settings.GetString(InstalledKey) == null)
            {
                if (!keychain.TryDeleteAll(ItemPrefix, out string problem))
                {
                    CoreLog.Warning("[sign-in] couldn't delete the sign-ins an earlier install of this app left in " + keychain.Name + " (" + problem +
                                    "); sign-ins stay in PlayerPrefs this run, and the next start tries again");
                    return 0;
                }
                settings.SetString(InstalledKey, "1");
                settings.Save();
            }
            Keychain = keychain;
            return MoveAllFromSettings(sessionKeys);
        }

        /// <summary>
        /// The store for <paramref name="clientId"/> on <paramref name="server"/>'s origin; null when the server is not a usable
        /// address. With a <see cref="Keychain"/> and no settings store given (<paramref name="settings"/> null: the device's
        /// own, PlayerPrefs), a <see cref="KeychainSignInStore"/>, after it has moved a session an older build left in
        /// PlayerPrefs. Otherwise a <see cref="SettingsSignInStore"/> on <paramref name="settings"/>: a test's store is kept to.
        /// </summary>
        public static ISignInStore For(ISettingsStore settings, string clientId, EndpointUrl server)
        {
            if (!server.IsValid) return null;
            IKeychain keychain = s_keychain;
            if (keychain == null || settings != null) return SettingsSignInStore.For(settings, clientId, server);
            var store = new KeychainSignInStore(keychain, null, clientId, SettingsSignInStore.OriginOf(server));
            store.MoveFromSettings();
            return store;
        }

        /// <summary>
        /// Moves into the <see cref="Keychain"/> every session the device's settings store (PlayerPrefs) keeps under one of
        /// <paramref name="sessionKeys"/>, the sessions of servers no app points at now too, so none is left there; other
        /// keys, and keys the store would not write, are left alone. Core's start-up runs it before the first scene
        /// (<see cref="StartKeychain"/>) with the session keys PlayerPrefs holds: NSUserDefaults lists them in an iPhone
        /// player, Unity's SharedPreferences file in an Android player. Returns how many moved; none without a keychain.
        /// </summary>
        public static int MoveAllFromSettings(IEnumerable<string> sessionKeys)
        {
            IKeychain keychain = s_keychain;
            if (keychain == null || sessionKeys == null) return 0;
            int moved = 0;
            foreach (string key in new List<string>(sessionKeys))
            {
                if (!SettingsSignInStore.TryReadSessionKey(key, out string clientId, out string origin)) continue;
                if (new KeychainSignInStore(keychain, null, clientId, origin).MoveFromSettings()) moved++;
            }
            return moved;
        }

        /// <summary>
        /// The token kept for <paramref name="clientId"/> on <paramref name="server"/>'s origin, or null, from the store
        /// <see cref="For"/> gives; this only reads, so nothing is moved. Never log it.
        /// </summary>
        public static string TokenFor(ISettingsStore settings, string clientId, EndpointUrl server)
        {
            if (!server.IsValid || string.IsNullOrWhiteSpace(clientId)) return null;
            IKeychain keychain = s_keychain;
            ISignInStore store = keychain == null || settings != null
                ? (ISignInStore)SettingsSignInStore.For(settings, clientId, server)
                : new KeychainSignInStore(keychain, null, clientId, SettingsSignInStore.OriginOf(server));
            string token = store.Session?.token;
            return string.IsNullOrEmpty(token) ? null : token;
        }
    }
}
