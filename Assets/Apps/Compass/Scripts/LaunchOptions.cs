using System;
using Companion.Core.Settings;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// What the app was started with: an Android intent extra, a command-line argument (macOS, the Editor), an environment
    /// variable or a PlayerPrefs override, in that order. They set a starting position on a device with no GPS and a
    /// CI-Server for the memories, without typing in a headset:
    /// <code>
    /// adb shell am start -n com.companionintelligence.compass.unity/com.unity3d.player.UnityPlayerGameActivity \
    ///   --es position "37.8047,-122.443,20" --es memoryUrl "https://memory.example"
    /// </code>
    /// The activity is the one the build uses: <c>UnityPlayerGameActivity</c> on the headsets, <c>UnityPlayerActivity</c>
    /// on phones; <c>adb shell cmd package resolve-activity --brief &lt;app id&gt;</c> prints it. Both set
    /// <c>UnityPlayer.currentActivity</c> (in <c>UnityPlayer</c>'s constructor), which is what the intent is read from.
    /// The API key is never logged.
    /// </summary>
    public sealed class LaunchOptions
    {
        public const string PositionKey = "position";
        public const string MemoryUrlKey = "memoryUrl";
        public const string MemoryApiKeyKey = "memoryKey";

        /// <summary>"lat,lon" or "lat,lon,accuracy".</summary>
        public string Position { get; private set; }
        public string MemoryUrl { get; private set; }
        public string MemoryApiKey { get; private set; }

        public static LaunchOptions Read()
        {
            var options = new LaunchOptions
            {
                Position = First(PositionKey, "-compassPosition", new CompanionSetting("Companion.Compass.Position", "COMPANION_COMPASS_POSITION", "")),
                MemoryUrl = First(MemoryUrlKey, "-memoryUrl", new CompanionSetting("Companion.Compass.MemoryUrl", "COMPANION_MEMORY_URL", "")),
                MemoryApiKey = First(MemoryApiKeyKey, "-memoryKey", new CompanionSetting("Companion.Compass.MemoryApiKey", "COMPANION_MEMORY_API_KEY", "")),
            };
            return options;
        }

        private static string First(string intentKey, string argument, CompanionSetting setting)
        {
            string value = IntentExtra(intentKey);
            if (string.IsNullOrWhiteSpace(value)) value = CommandLine(Environment.GetCommandLineArgs(), argument);
            if (string.IsNullOrWhiteSpace(value)) value = setting.Resolve();
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>The value after <paramref name="name"/> on a command line, or null.</summary>
        public static string CommandLine(string[] args, string name)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.Ordinal)) return args[i + 1];
            }
            return null;
        }

        private static string IntentExtra(string key)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaObject intent = activity.Call<AndroidJavaObject>("getIntent"))
                {
                    return intent?.Call<string>("getStringExtra", key);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Compass] Could not read the launch intent: " + e.Message);
                return null;
            }
#else
            return null;
#endif
        }
    }
}
