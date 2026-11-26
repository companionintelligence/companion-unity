using System;

namespace Companion.Core.Settings
{
    /// <summary>
    /// One string setting with its two override keys and the value from the asset. Serializable, so a settings
    /// asset can hold a list of them. <see cref="Resolve(out string)"/> applies <see cref="ConfigOverrides"/>.
    /// </summary>
    [Serializable]
    public struct CompanionSetting
    {
        /// <summary>PlayerPrefs key, such as <c>Companion.Url.ScanServer</c>.</summary>
        public string prefsKey;

        /// <summary>Environment variable, such as <c>COMPANION_SCAN_SERVER_URL</c>.</summary>
        public string envKey;

        /// <summary>The value the asset ships with. Empty means "not configured".</summary>
        public string value;

        public CompanionSetting(string prefsKey, string envKey, string value)
        {
            this.prefsKey = prefsKey;
            this.envKey = envKey;
            this.value = value;
        }

        public string Resolve(out string source) => ConfigOverrides.Resolve(prefsKey, envKey, value, out source);
        public string Resolve() => ConfigOverrides.Resolve(prefsKey, envKey, value, out _);
    }
}
