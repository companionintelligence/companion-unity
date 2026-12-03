using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using UnityEngine;

namespace Companion.Core
{
    /// <summary>
    /// Connects the engine-free assembly to Unity as early as possible, in the player and in the Editor: PlayerPrefs
    /// becomes <see cref="ConfigOverrides"/>' store, <c>Debug.isDebugBuild</c> tells <see cref="CleartextPolicy"/>
    /// whether this is a development build, and <see cref="CoreLog"/> writes to the console. In an iPhone player, before
    /// the first scene, the iOS Keychain becomes where sign-in sessions are kept (<see cref="SignInStores.StartKeychain"/>).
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

#if UNITY_IOS && !UNITY_EDITOR
        /// <summary>
        /// Before the first scene of an iPhone player, once a run: iOS keeps PlayerPrefs in NSUserDefaults, plain text that
        /// backups carry to other phones, so the sign-in sessions go to the Keychain under the app's bundle id (core's
        /// Plugins/iOS/CompanionKeychain.mm), read once and remembered. At the first start of an install it deletes what an
        /// earlier install left there; then every session an older build kept in PlayerPrefs moves over, those for servers
        /// the app no longer points at too, so no token is left in NSUserDefaults. Android, macOS and the Editor keep sign-in
        /// sessions on the settings store, PlayerPrefs.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void StartKeychain() =>
            SignInStores.StartKeychain(new CachedKeychain(new IosKeychain(Application.identifier)), IosKeychain.SessionKeysInPlayerPrefs());
#endif

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void InstallInEditor() => Install();
#endif
    }
}
