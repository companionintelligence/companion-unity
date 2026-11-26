using Companion.Diagnostics;
using Companion.Net;
using Companion.Settings;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>PlayerPrefs, the store every setting override lives in on a device.</summary>
    public sealed class PlayerPrefsSettingsStore : ISettingsStore
    {
        public string GetString(string key) => PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key, string.Empty) : null;
        public void SetString(string key, string value) => PlayerPrefs.SetString(key, value ?? string.Empty);
        public void DeleteKey(string key) => PlayerPrefs.DeleteKey(key);
        public void Save() => PlayerPrefs.Save();
    }

    /// <summary>
    /// Connects the engine-free code to Unity before the first scene loads: PlayerPrefs as the settings store, the log
    /// to the console, the build type for the transport policy, the app version for reports, and the move of the old
    /// <c>XRScan.*</c> PlayerPrefs keys to their Companion names (<see cref="AiKeys"/>). It runs once per launch, and
    /// again whenever the Editor reloads scripts.
    /// </summary>
    public static class AiRuntime
    {
        public static bool Installed { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnLoad() => Install();

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void OnEditorLoad() => Install();
#endif

        /// <summary>Safe to call more than once.</summary>
        public static void Install()
        {
            SettingsResolver.UseDefaultStore(() => new PlayerPrefsSettingsStore());
            Log.InfoSink = message => Debug.Log(message);
            Log.WarningSink = message => Debug.LogWarning(message);
            BuildInfo.IsDevelopmentBuild = Debug.isDebugBuild;
            BuildInfo.AppVersion = Application.version;

            if (!Installed)
            {
                Installed = true;
                SettingsMigration.Migrate(AiKeys.All);
            }
        }
    }
}
