using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using UnityEngine;

namespace Companion.Core
{
    /// <summary>
    /// Connects the engine-free assembly to Unity as early as possible, in the player and in the Editor: PlayerPrefs
    /// becomes <see cref="ConfigOverrides"/>' store, <c>Debug.isDebugBuild</c> tells <see cref="CleartextPolicy"/>
    /// whether this is a development build, and <see cref="CoreLog"/> writes to the console. In an iPhone or Android
    /// player, before the first scene, the iOS Keychain or the Android Keystore becomes where sign-in sessions are kept
    /// (<see cref="KeychainFor"/>, <see cref="SignInStores.StartKeychain"/>).
    /// </summary>
    public static class CoreRuntime
    {
        /// <summary>
        /// Safe to call more than once: <c>AiRuntime.Install</c> calls it again (the avatar's <c>Awake</c>). It leaves
        /// <see cref="SignInStores.Keychain"/> alone, so a store made before keeps reading through the same keychain, and
        /// the problems already logged are not logged again.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Install()
        {
            ConfigOverrides.DefaultStoreFactory = () => new PlayerPrefsSettingsStore();
            ConfigOverrides.ResetToDefaults();
            CleartextPolicy.DevelopmentBuildReader = () => Debug.isDebugBuild;
            CoreLog.InfoWriter = message => Debug.Log(message);
            CoreLog.WarningWriter = message => Debug.LogWarning(message);
        }

        /// <summary>
        /// Where a player on <paramref name="platform"/> keeps sign-in sessions, each read once per account and remembered
        /// (<see cref="CachedKeychain"/>): the iOS Keychain in an iPhone player, its items under <paramref name="appId"/>
        /// (the bundle id, <c>Application.identifier</c>); the Android Keystore in an Android player (Quest, PICO, the Aura,
        /// phones). Null on macOS and in the Editor, which keep sessions on the settings store, PlayerPrefs.
        /// </summary>
        public static IKeychain KeychainFor(RuntimePlatform platform, string appId)
        {
            switch (platform)
            {
                case RuntimePlatform.IPhonePlayer: return new CachedKeychain(new IosKeychain(appId));
                case RuntimePlatform.Android: return new CachedKeychain(new AndroidKeystore(AndroidKeystorePlugin.Call));
                default: return null;
            }
        }

        /// <summary>
        /// The keys of the sign-in sessions in PlayerPrefs, as <paramref name="keychain"/>'s platform lists them, for the
        /// move at start: from NSUserDefaults on an iPhone, from Unity's SharedPreferences file on Android. Empty for any
        /// other keychain, and when the list cannot be read, which the log says: a session then moves when its app makes
        /// its store for that server (<see cref="SignInStores.For"/>), as at every start.
        /// </summary>
        public static string[] SessionKeysInPlayerPrefs(IKeychain keychain)
        {
            IKeychain inner = keychain is CachedKeychain cached ? cached.Inner : keychain;
            if (inner is IosKeychain) return IosKeychain.SessionKeysInPlayerPrefs();
            if (!(inner is AndroidKeystore keystore)) return new string[0];
            string[] keys = keystore.SessionKeysInPlayerPrefs(out string problem);
            if (problem != null)
                CoreLog.Warning("[sign-in] couldn't list the sign-ins in PlayerPrefs (" + problem + "); each moves to " + keystore.Name +
                                " when its app next makes its store for that server");
            return keys;
        }

        /// <summary>
        /// Makes <paramref name="keychain"/> where sign-in sessions are kept this run, and moves into it every session
        /// PlayerPrefs holds, with the keys its platform lists (<see cref="SessionKeysInPlayerPrefs"/>,
        /// <see cref="SignInStores.StartKeychain"/>); returns how many moved, none for no keychain. A player runs it before its
        /// first scene with <see cref="KeychainFor"/>'s keychain; tests with a stand-in for the platform's.
        /// </summary>
        public static int StartKeychain(IKeychain keychain) =>
            keychain == null ? 0 : SignInStores.StartKeychain(keychain, SessionKeysInPlayerPrefs(keychain));

#if (UNITY_IOS || UNITY_ANDROID) && !UNITY_EDITOR
        /// <summary>
        /// Before the first scene of an iPhone or Android player, once a run: PlayerPrefs is plain text on both
        /// (NSUserDefaults, which backups carry to other phones; SharedPreferences, which Android's backup carries off the
        /// device), so the sign-in sessions go to the iOS Keychain under the app's bundle id (core's
        /// Plugins/iOS/CompanionKeychain.mm), or are sealed with a key in the Android Keystore and kept in the app's
        /// no-backup files (Plugins/Android/CompanionKeystore.java); read once and remembered. At the first start of an
        /// install it deletes what an earlier install left there; then every session an older build kept in PlayerPrefs
        /// moves over, those for servers the app no longer points at too, so no token is left in PlayerPrefs. macOS and the
        /// Editor keep sign-in sessions on the settings store, PlayerPrefs.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void StartKeychainBeforeTheFirstScene() => StartKeychain(KeychainFor(Application.platform, Application.identifier));
#endif

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void InstallInEditor() => Install();
#endif
    }
}
