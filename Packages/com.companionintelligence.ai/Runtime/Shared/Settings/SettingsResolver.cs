using System;
using System.Collections.Generic;
using Companion.Diagnostics;

namespace Companion.Settings
{
    /// <summary>
    /// The resolution order every setting shares: (1) a PlayerPrefs override, written by the in-app settings panel,
    /// (2) an environment variable (Editor, desktop and CI runs), then (3) the value on the config asset. A setting's
    /// legacy names (<see cref="SettingKey"/>) are read after its current ones, so a build that predates the rename still
    /// configures the app. The store and the environment reader are swappable, so tests never read or write the real
    /// PlayerPrefs or the process environment.
    /// <para>Ported from companion-agent-unity's <c>ConfigOverrides</c> (f49ab18). The default store is in memory; the
    /// Unity layer installs the PlayerPrefs store before the first scene loads.</para>
    /// </summary>
    public static class SettingsResolver
    {
        public const string SourcePlayerPrefs = "PlayerPrefs";
        public const string SourceEnvironment = "environment";
        public const string SourceAsset = "config asset";

        private static Func<ISettingsStore> s_defaultStore = () => new MemorySettingsStore();
        private static ISettingsStore s_store = s_defaultStore();
        private static Func<string, string> s_environment = Environment.GetEnvironmentVariable;
        private static readonly HashSet<string> s_legacyWarned = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Makes the store <see cref="ResetToDefaults"/> restores (the Unity layer passes PlayerPrefs) and installs it.</summary>
        public static void UseDefaultStore(Func<ISettingsStore> factory)
        {
            s_defaultStore = factory ?? (() => new MemorySettingsStore());
            s_store = s_defaultStore() ?? new MemorySettingsStore();
        }

        public static ISettingsStore Store
        {
            get => s_store;
            set => s_store = value ?? s_defaultStore() ?? new MemorySettingsStore();
        }

        public static Func<string, string> EnvironmentReader
        {
            get => s_environment;
            set => s_environment = value ?? Environment.GetEnvironmentVariable;
        }

        /// <summary>Restores the default store and the process environment reader.</summary>
        public static void ResetToDefaults()
        {
            s_store = s_defaultStore() ?? new MemorySettingsStore();
            s_environment = Environment.GetEnvironmentVariable;
            s_legacyWarned.Clear();
        }

        /// <summary>The trimmed PlayerPrefs value of a raw key, or null when unset or blank.</summary>
        public static string GetOverride(string prefsKey)
        {
            if (string.IsNullOrEmpty(prefsKey)) return null;
            var value = s_store.GetString(prefsKey);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>The setting's PlayerPrefs override: its current key, then its legacy key (not yet migrated).</summary>
        public static string GetOverride(SettingKey key)
        {
            if (key == null) return null;
            return GetOverride(key.PrefsKey) ?? GetOverride(key.LegacyPrefsKey);
        }

        /// <summary>The trimmed value of a raw environment variable, or null when unset or blank.</summary>
        public static string GetEnvironment(string envKey)
        {
            if (string.IsNullOrEmpty(envKey)) return null;
            string value;
            try { value = s_environment(envKey); }
            catch (System.Security.SecurityException) { value = null; }
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// The setting's environment variable: its current name, then its legacy name, with a one-time warning that names
        /// the variable to use instead.
        /// </summary>
        public static string GetEnvironment(SettingKey key)
        {
            if (key == null) return null;
            string value = GetEnvironment(key.EnvKey);
            if (value != null) return value;

            value = GetEnvironment(key.LegacyEnvKey);
            if (value != null && s_legacyWarned.Add(key.LegacyEnvKey))
            {
                Log.Warning("[Settings] " + key.LegacyEnvKey + " is the old name of " +
                            (key.EnvKey ?? "a setting") + "; it still works, but set " + (key.EnvKey ?? "the new name") + " instead.");
            }
            return value;
        }

        /// <summary>PlayerPrefs override, then environment variable, then the asset value.</summary>
        public static string Resolve(SettingKey key, string assetValue, out string source)
        {
            var value = GetOverride(key);
            if (value != null) { source = SourcePlayerPrefs; return value; }

            value = GetEnvironment(key);
            if (value != null) { source = SourceEnvironment; return value; }

            source = SourceAsset;
            return string.IsNullOrWhiteSpace(assetValue) ? string.Empty : assetValue.Trim();
        }

        /// <summary>Parses a boolean ("1/0", "true/false", "yes/no", "on/off"); null when unset or unparsable.</summary>
        public static bool? ParseBool(string value)
        {
            if (value == null) return null;
            switch (value.Trim().ToLowerInvariant())
            {
                case "1": case "true": case "yes": case "on": return true;
                case "0": case "false": case "no": case "off": return false;
                default: return null;
            }
        }

        /// <summary>The setting's PlayerPrefs override read as a boolean; null when unset or unparsable.</summary>
        public static bool? GetBoolOverride(SettingKey key) => ParseBool(GetOverride(key));

        /// <summary>
        /// Stores (or, for a blank value, clears) the setting's override under its current key and saves. The legacy key is
        /// removed either way, so an old value cannot come back after a change or a reset.
        /// </summary>
        public static void SetOverride(SettingKey key, string value)
        {
            if (key == null || key.PrefsKey == null) return;
            if (string.IsNullOrWhiteSpace(value)) s_store.DeleteKey(key.PrefsKey);
            else s_store.SetString(key.PrefsKey, value.Trim());
            if (key.LegacyPrefsKey != null) s_store.DeleteKey(key.LegacyPrefsKey);
            s_store.Save();
        }

        /// <summary>Removes the settings' overrides, current and legacy keys, so the environment or asset values apply again.</summary>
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
    }
}
