using System;
using Companion.Core.Settings;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// What the app was started with: an Android intent extra, a command-line argument (macOS, the Editor), a PlayerPrefs
    /// override or an environment variable, in that order (the last two in ConfigOverrides' order). They set a starting position on a device with no GPS and a
    /// CI-Server for the memories, without typing in a headset:
    /// <code>
    /// adb shell am start -n com.companionintelligence.compass.unity/com.unity3d.player.UnityPlayerGameActivity \
    ///   --es position "37.8047,-122.443,20" --es memoryUrl "https://memory.example"
    /// </code>
    /// The activity is the one the build uses: <c>UnityPlayerGameActivity</c> on the headsets, <c>UnityPlayerActivity</c>
    /// on phones; <c>adb shell cmd package resolve-activity --brief &lt;app id&gt;</c> prints it. Both set
    /// <c>UnityPlayer.currentActivity</c> (in <c>UnityPlayer</c>'s constructor), which is what the intent is read from.
    /// The Memory address and key can also be typed in Settings (stored under <see cref="MemoryUrlPrefsKey"/> and
    /// <see cref="MemoryApiKeyPrefsKey"/> in the shared settings store); an intent extra or a command-line argument still wins
    /// over them, an environment variable does not. Where the device has a keychain, the app keeps the typed API key there
    /// instead (<see cref="MemoryKeyStore"/>). The key is never logged or shown.
    /// <para>The CI Portal to sign in to (<see cref="PortalUrlKey"/>, <c>-portalUrl</c>) is read from the intent and the
    /// command line only: after them, the app resolves it as core does every service address (PlayerPrefs
    /// <c>Companion.Url.Portal</c>, which Settings writes, then <c>COMPANION_PORTAL_URL</c>, the build's file and the asset).</para>
    /// </summary>
    public sealed class LaunchOptions
    {
        public const string PositionKey = "position";
        public const string MemoryUrlKey = "memoryUrl";
        public const string MemoryApiKeyKey = "memoryKey";
        public const string PortalUrlKey = "portalUrl";

        /// <summary>The settings-store keys the launch options read last, and Settings writes.</summary>
        public const string PositionPrefsKey = "Companion.Compass.Position";
        public const string MemoryUrlPrefsKey = "Companion.Compass.MemoryUrl";
        public const string MemoryApiKeyPrefsKey = "Companion.Compass.MemoryApiKey";

        /// <summary>Where a value came from, for Settings to say (never the value itself, for the key).</summary>
        public const string FromLaunch = "given at launch";
        public const string FromSettings = "set in Settings";
        public const string FromEnvironment = "from the environment";

        /// <summary>"lat,lon" or "lat,lon,accuracy".</summary>
        public string Position { get; private set; }
        public string MemoryUrl { get; private set; }
        public string MemoryApiKey { get; private set; }

        /// <summary>The CI Portal given at launch (an intent extra or <c>-portalUrl</c>), or null.</summary>
        public string PortalUrl { get; private set; }

        /// <summary>Where the address and the key came from (<see cref="FromLaunch"/> and so on), or null when unset.</summary>
        public string MemoryUrlSource { get; private set; }
        public string MemoryApiKeySource { get; private set; }

        public static LaunchOptions Read()
        {
            var options = new LaunchOptions
            {
                Position = First(PositionKey, "-compassPosition", new CompanionSetting(PositionPrefsKey, "COMPANION_COMPASS_POSITION", ""), out _),
            };
            options.MemoryUrl = First(MemoryUrlKey, "-memoryUrl", new CompanionSetting(MemoryUrlPrefsKey, "COMPANION_MEMORY_URL", ""), out string urlSource);
            options.MemoryUrlSource = urlSource;
            options.MemoryApiKey = First(MemoryApiKeyKey, "-memoryKey", new CompanionSetting(MemoryApiKeyPrefsKey, "COMPANION_MEMORY_API_KEY", ""),
                out string keySource);
            options.MemoryApiKeySource = keySource;
            string portal = IntentExtra(PortalUrlKey);
            if (string.IsNullOrWhiteSpace(portal)) portal = CommandLine(Environment.GetCommandLineArgs(), "-portalUrl");
            options.PortalUrl = string.IsNullOrWhiteSpace(portal) ? null : portal.Trim();
            return options;
        }

        private static string First(string intentKey, string argument, CompanionSetting setting, out string source)
        {
            source = FromLaunch;
            string value = IntentExtra(intentKey);
            if (string.IsNullOrWhiteSpace(value)) value = CommandLine(Environment.GetCommandLineArgs(), argument);
            if (string.IsNullOrWhiteSpace(value))
            {
                value = setting.Resolve(out string from);
                source = from == ConfigOverrides.SourcePlayerPrefs ? FromSettings : from == ConfigOverrides.SourceEnvironment ? FromEnvironment : null;
            }
            if (string.IsNullOrWhiteSpace(value))
            {
                source = null;
                return null;
            }
            return value.Trim();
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
