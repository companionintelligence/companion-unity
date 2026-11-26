using Companion.AI.Diagnostics;
using Companion.AI.Net;
using Companion.Core;
using Companion.Core.Net;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// Connects the ai package to Unity before the first scene loads. The core package's <see cref="CoreRuntime"/> makes
    /// PlayerPrefs the settings store and tells the transport policy the build type; on top of that this sends the
    /// package's log to the console, records the app version reports name, and moves the old <c>XRScan.*</c> PlayerPrefs
    /// keys to their Companion names (<see cref="AiKeys"/>), once per launch. It also holds the transport every component
    /// uses: the core package's <see cref="UnityHttpTransport"/>, which refuses any URL the transport policy refuses.
    /// </summary>
    public static class AiRuntime
    {
        public static bool Installed { get; private set; }

        /// <summary>The HTTP transport of every ai component (main thread, UnityWebRequest, policy-checked).</summary>
        public static IHttpTransport Transport { get; } = new UnityHttpTransport();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnLoad() => Install();

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void OnEditorLoad() => Install();
#endif

        /// <summary>Safe to call more than once.</summary>
        public static void Install()
        {
            CoreRuntime.Install(); // PlayerPrefs and the build type first: the migration below writes to the store
            Log.InfoSink = message => Debug.Log(message);
            Log.WarningSink = message => Debug.LogWarning(message);
            AppInfo.Version = Application.version;

            if (!Installed)
            {
                Installed = true;
                SettingsMigration.Migrate(AiKeys.All);
            }
        }
    }
}
