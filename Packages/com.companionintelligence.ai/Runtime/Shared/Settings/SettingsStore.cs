using System;
using System.Collections.Generic;

namespace Companion.Settings
{
    /// <summary>Key/value storage for runtime setting overrides: PlayerPrefs on a device, memory in tests.</summary>
    public interface ISettingsStore
    {
        /// <summary>The stored value, or null when the key is absent.</summary>
        string GetString(string key);

        void SetString(string key, string value);
        void DeleteKey(string key);
        void Save();
    }

    /// <summary>In-memory store for tests and previews; it never touches the real PlayerPrefs.</summary>
    public sealed class MemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

        public int Count => _values.Count;

        /// <summary>The keys stored, for tests that check nothing else was written.</summary>
        public IEnumerable<string> Keys => _values.Keys;

        /// <summary>How often <see cref="Save"/> ran.</summary>
        public int Saves { get; private set; }

        public string GetString(string key) => key != null && _values.TryGetValue(key, out var v) ? v : null;
        public void SetString(string key, string value) => _values[key] = value ?? string.Empty;
        public void DeleteKey(string key) { if (key != null) _values.Remove(key); }
        public void Save() => Saves++;
    }

    /// <summary>
    /// A setting's names: the PlayerPrefs key the settings panel writes and the environment variable desktop and CI runs
    /// set, plus the names builds before companion-unity used (<c>XRScan.*</c> keys and <c>XRSCAN_*</c> variables), which
    /// are still read and are migrated (<see cref="SettingsMigration"/>). Either name may be null.
    /// </summary>
    public sealed class SettingKey
    {
        public SettingKey(string prefsKey, string envKey, string legacyPrefsKey = null, string legacyEnvKey = null)
        {
            PrefsKey = Blank(prefsKey);
            EnvKey = Blank(envKey);
            LegacyPrefsKey = Blank(legacyPrefsKey);
            LegacyEnvKey = Blank(legacyEnvKey);
        }

        public string PrefsKey { get; }
        public string EnvKey { get; }
        public string LegacyPrefsKey { get; }
        public string LegacyEnvKey { get; }

        public override string ToString() => PrefsKey ?? EnvKey ?? "(unnamed setting)";

        private static string Blank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
