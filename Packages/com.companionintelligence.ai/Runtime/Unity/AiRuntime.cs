using Companion.AI.Net;
using Companion.Core;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// Connects the ai package to Unity before the first scene loads. The core package's <see cref="CoreRuntime"/> makes
    /// PlayerPrefs the settings store, tells the transport policy the build type and routes <see cref="CoreLog"/> to the
    /// console; on top of that this records the app version reports name and moves the old <c>XRScan.*</c> PlayerPrefs keys
    /// to their Companion names (<see cref="AiKeys"/>, core's <see cref="SettingsMigration"/>), once per launch. It also
    /// holds the transport every component uses: the core package's <see cref="UnityHttpTransport"/>, which refuses any URL
    /// the transport policy refuses. Send and cancel on the main thread: UnityWebRequest is main-thread only.
    /// </summary>
    public static class AiRuntime
    {
        public static bool Installed { get; private set; }

        /// <summary>The HTTP transport of every ai component (main thread, UnityWebRequest, policy-checked).</summary>
        public static IHttpTransport Transport { get; } = new UnityHttpTransport();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnLoad() => Install();

        // After the first scene, because core sets the keychain just before it: the speech key and token that an older build
        // kept in PlayerPrefs, plain text on a phone or headset, move there.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void MoveSecrets() => SecretSettings.MoveFromSettings(AiKeys.Secrets);

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void OnEditorLoad() => Install();
#endif

        /// <summary>Safe to call more than once.</summary>
        public static void Install()
        {
            CoreRuntime.Install(); // PlayerPrefs, the build type and the log first: the migration below writes to the store
            AppInfo.Version = Application.version;

            if (!Installed)
            {
                Installed = true;
                SettingsMigration.Migrate(AiKeys.All);
            }
        }
    }
}
