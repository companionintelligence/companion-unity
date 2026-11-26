using Companion.Core.Net;
using Companion.Core.Settings;
using UnityEngine;

namespace Companion.Core
{
    /// <summary>
    /// Connects the engine-free assembly to Unity as early as possible, in the player and in the Editor: PlayerPrefs
    /// becomes <see cref="ConfigOverrides"/>' store, <c>Debug.isDebugBuild</c> tells <see cref="CleartextPolicy"/>
    /// whether this is a development build, and <see cref="CoreLog"/> writes to the console.
    /// </summary>
    public static class CoreRuntime
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Install()
        {
            ConfigOverrides.DefaultStoreFactory = () => new PlayerPrefsSettingsStore();
            ConfigOverrides.ResetToDefaults();
            CleartextPolicy.DevelopmentBuildReader = () => Debug.isDebugBuild;
            CoreLog.InfoWriter = message => Debug.Log(message);
            CoreLog.WarningWriter = message => Debug.LogWarning(message);
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void InstallInEditor() => Install();
#endif
    }
}
