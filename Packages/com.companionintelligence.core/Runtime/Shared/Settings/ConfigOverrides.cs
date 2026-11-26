using System;
using System.Collections.Generic;

namespace Companion.Core.Settings
{
    /// <summary>Key/value storage for runtime setting overrides (PlayerPrefs on a device: see <c>PlayerPrefsSettingsStore</c>).</summary>
    public interface ISettingsStore
    {
        /// <summary>The stored value, or null when the key is absent.</summary>
        string GetString(string key);
        void SetString(string key, string value);
        void DeleteKey(string key);
        void Save();
    }

    /// <summary>In-memory store for tests and previews. It never touches the real PlayerPrefs.</summary>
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
    /// A setting's names: the PlayerPrefs key a settings panel writes and the environment variable desktop and CI runs
    /// set, plus the names an older app used (such as the avatar's <c>XRScan.*</c> keys and <c>XRSCAN_*</c> variables).
    /// Old names are still read, after the current ones, and <see cref="SettingsMigration"/> moves old PlayerPrefs values
    /// to the current key. Any name may be null. From the avatar session's <c>SettingKey</c>.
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

    /// <summary>
    /// The resolution order every Companion setting shares: (1) a PlayerPrefs override, written by an in-app
    /// settings panel; (2) an environment variable, for the Editor, desktop builds and CI; then (3) the value
    /// serialized on the settings asset. The store and the environment reader can be swapped, so EditMode
    /// tests never read or write the real PlayerPrefs.
    /// <para>This assembly is engine-free, so its own default store is in memory. The engine assembly makes
    /// <c>PlayerPrefsSettingsStore</c> the default (<see cref="DefaultStoreFactory"/>) when the player or the Editor
    /// starts. Ported from companion-agent-unity (<c>XRScan.Core.ConfigOverrides</c>, f49ab18).</para>
    /// </summary>
    public static class ConfigOverrides
    {
        public const string SourcePlayerPrefs = "PlayerPrefs";
        public const string SourceEnvironment = "environment";
        public const string SourceAsset = "settings asset";

        private static readonly HashSet<string> s_legacyWarned = new HashSet<string>(StringComparer.Ordinal);
        private static Func<ISettingsStore> s_defaultStore = () => new MemorySettingsStore();
        private static ISettingsStore s_store = s_defaultStore();
        private static Func<string, string> s_environment = Environment.GetEnvironmentVariable;

        /// <summary>Makes the store <see cref="ResetToDefaults"/> goes back to. The engine assembly sets PlayerPrefs.</summary>
        public static Func<ISettingsStore> DefaultStoreFactory
        {
            get => s_defaultStore;
            set => s_defaultStore = value ?? (() => new MemorySettingsStore());
        }

        public static ISettingsStore Store
        {
            get => s_store;
            set => s_store = value ?? s_defaultStore();
        }

        public static Func<string, string> EnvironmentReader
        {
            get => s_environment;
            set => s_environment = value ?? Environment.GetEnvironmentVariable;
        }

        /// <summary>Restores the default store (PlayerPrefs in Unity) and the process environment reader.</summary>
        public static void ResetToDefaults()
        {
            s_store = s_defaultStore();
            s_environment = Environment.GetEnvironmentVariable;
            s_legacyWarned.Clear();
        }

        /// <summary>The trimmed PlayerPrefs override, or null when it is unset or blank.</summary>
        public static string GetOverride(string prefsKey)
        {
            if (string.IsNullOrEmpty(prefsKey)) return null;
            var value = s_store.GetString(prefsKey);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>The trimmed environment variable, or null when it is unset or blank.</summary>
        public static string GetEnvironment(string envKey)
        {
            if (string.IsNullOrEmpty(envKey)) return null;
            string value;
            try { value = s_environment(envKey); }
            catch (System.Security.SecurityException) { value = null; }
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>The PlayerPrefs override, then the environment variable, then the asset value.</summary>
        public static string Resolve(string prefsKey, string envKey, string assetValue, out string source)
        {
            var value = GetOverride(prefsKey);
            if (value != null) { source = SourcePlayerPrefs; return value; }

            value = GetEnvironment(envKey);
            if (value != null) { source = SourceEnvironment; return value; }

            source = SourceAsset;
            return string.IsNullOrWhiteSpace(assetValue) ? string.Empty : assetValue.Trim();
        }

        /// <summary>Resolve without the source.</summary>
        public static string Resolve(string prefsKey, string envKey, string assetValue) =>
            Resolve(prefsKey, envKey, assetValue, out _);

        /// <summary>Parses a boolean ("1/0", "true/false", "yes/no", "on/off"); null when blank or unparsable.</summary>
        public static bool? ParseBool(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            switch (value.Trim().ToLowerInvariant())
            {
                case "1": case "true": case "yes": case "on": return true;
                case "0": case "false": case "no": case "off": return false;
                default: return null;
            }
        }

        /// <summary>A boolean PlayerPrefs override; null when unset or unparsable.</summary>
        public static bool? GetBoolOverride(string prefsKey) => ParseBool(GetOverride(prefsKey));

        /// <summary>A boolean through the full resolution order; <paramref name="assetValue"/> when nothing parses.</summary>
        public static bool ResolveBool(string prefsKey, string envKey, bool assetValue, out string source)
        {
            var prefs = ParseBool(GetOverride(prefsKey));
            if (prefs.HasValue) { source = SourcePlayerPrefs; return prefs.Value; }
            var env = ParseBool(GetEnvironment(envKey));
            if (env.HasValue) { source = SourceEnvironment; return env.Value; }
            source = SourceAsset;
            return assetValue;
        }

        /// <summary>An integer through the full resolution order; <paramref name="assetValue"/> when nothing parses.</summary>
        public static int ResolveInt(string prefsKey, string envKey, int assetValue, out string source)
        {
            if (int.TryParse(GetOverride(prefsKey), out var prefs)) { source = SourcePlayerPrefs; return prefs; }
            if (int.TryParse(GetEnvironment(envKey), out var env)) { source = SourceEnvironment; return env; }
            source = SourceAsset;
            return assetValue;
        }

        /// <summary>Stores, or for a blank value clears, a PlayerPrefs override, and saves.</summary>
        public static void SetOverride(string prefsKey, string value)
        {
            if (string.IsNullOrEmpty(prefsKey)) return;
            if (string.IsNullOrWhiteSpace(value)) s_store.DeleteKey(prefsKey);
            else s_store.SetString(prefsKey, value.Trim());
            s_store.Save();
        }

        /// <summary>The setting's PlayerPrefs override: its current key, then its legacy key (not yet migrated).</summary>
        public static string GetOverride(SettingKey key) =>
            key == null ? null : GetOverride(key.PrefsKey) ?? GetOverride(key.LegacyPrefsKey);

        /// <summary>The setting's environment variable: the current name, then the old one, with a warning once per old name.</summary>
        public static string GetEnvironment(SettingKey key)
        {
            if (key == null) return null;
            var value = GetEnvironment(key.EnvKey);
            if (value != null) return value;
            value = GetEnvironment(key.LegacyEnvKey);
            if (value != null && s_legacyWarned.Add(key.LegacyEnvKey))
                CoreLog.Warning("[Settings] " + key.LegacyEnvKey + " is the old name of " + (key.EnvKey ?? "a setting") +
                                "; it still works, but set " + (key.EnvKey ?? "the new name") + " instead.");
            return value;
        }

        /// <summary>The PlayerPrefs override, then the environment variable (current names first), then the asset value.</summary>
        public static string Resolve(SettingKey key, string assetValue, out string source)
        {
            var value = GetOverride(key);
            if (value != null) { source = SourcePlayerPrefs; return value; }
            value = GetEnvironment(key);
            if (value != null) { source = SourceEnvironment; return value; }
            source = SourceAsset;
            return string.IsNullOrWhiteSpace(assetValue) ? string.Empty : assetValue.Trim();
        }

        public static bool? GetBoolOverride(SettingKey key) => ParseBool(GetOverride(key));

        /// <summary>Stores, or for a blank value clears, the override under the current key; the old key goes either way.</summary>
        public static void SetOverride(SettingKey key, string value)
        {
            if (key == null || key.PrefsKey == null) return;
            if (string.IsNullOrWhiteSpace(value)) s_store.DeleteKey(key.PrefsKey);
            else s_store.SetString(key.PrefsKey, value.Trim());
            if (key.LegacyPrefsKey != null) s_store.DeleteKey(key.LegacyPrefsKey);
            s_store.Save();
        }

        /// <summary>Removes the settings' overrides, current and old keys, so a reset cannot bring an old value back.</summary>
        public static void ClearOverrides(IEnumerable<SettingKey> keys)
        {
            if (keys == null) return;
            foreach (var key in keys)
            {
                if (key == null) continue;
                if (key.PrefsKey != null) s_store.DeleteKey(key.PrefsKey);
                if (key.LegacyPrefsKey != null) s_store.DeleteKey(key.LegacyPrefsKey);
            }
            s_store.Save();
        }

        /// <summary>Removes the given overrides, so the environment and asset values apply again.</summary>
        public static void ClearOverrides(IEnumerable<string> prefsKeys)
        {
            if (prefsKeys == null) return;
            foreach (var key in prefsKeys)
            {
                if (!string.IsNullOrEmpty(key)) s_store.DeleteKey(key);
            }
            s_store.Save();
        }
    }
}
