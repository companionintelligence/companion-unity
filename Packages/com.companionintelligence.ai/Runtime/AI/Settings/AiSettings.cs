using System;
using System.Collections.Generic;
using Companion.AI.Diagnostics;
using Companion.Core.Settings;

namespace Companion.AI
{
    /// <summary>
    /// The ai package's settings, on the core package's <see cref="ConfigOverrides"/> (PlayerPrefs, then the environment,
    /// then the asset), with each setting's old name still read after its current one (<see cref="SettingKey"/>): the
    /// <c>XRScan.*</c> PlayerPrefs keys and the <c>XRSCAN_*</c> variables companion-agent-unity used. An old variable is
    /// named once in the log with the one to set instead. Writing or clearing a setting also removes its old key, so a
    /// reset cannot bring an old value back.
    /// </summary>
    public static class AiSettings
    {
        private static readonly HashSet<string> s_legacyWarned = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The setting's PlayerPrefs override: its current key, then its old key (not migrated yet).</summary>
        public static string GetOverride(SettingKey key)
        {
            if (key == null) return null;
            return ConfigOverrides.GetOverride(key.PrefsKey) ?? ConfigOverrides.GetOverride(key.LegacyPrefsKey);
        }

        /// <summary>The setting's environment variable: its current name, then its old name, which is warned about once.</summary>
        public static string GetEnvironment(SettingKey key)
        {
            if (key == null) return null;
            string value = ConfigOverrides.GetEnvironment(key.EnvKey);
            if (value != null) return value;

            value = ConfigOverrides.GetEnvironment(key.LegacyEnvKey);
            if (value != null && s_legacyWarned.Add(key.LegacyEnvKey))
            {
                Log.Warning("[Settings] " + key.LegacyEnvKey + " is the old name of " + (key.EnvKey ?? "a setting") +
                            "; it still works, but set " + (key.EnvKey ?? "the new name") + " instead.");
            }
            return value;
        }

        /// <summary>PlayerPrefs override, then environment variable, then the asset value.</summary>
        public static string Resolve(SettingKey key, string assetValue, out string source)
        {
            var value = GetOverride(key);
            if (value != null) { source = ConfigOverrides.SourcePlayerPrefs; return value; }

            value = GetEnvironment(key);
            if (value != null) { source = ConfigOverrides.SourceEnvironment; return value; }

            source = ConfigOverrides.SourceAsset;
            return string.IsNullOrWhiteSpace(assetValue) ? string.Empty : assetValue.Trim();
        }

        /// <summary>The setting's PlayerPrefs override read as a boolean; null when unset or unparsable.</summary>
        public static bool? GetBoolOverride(SettingKey key) => ConfigOverrides.ParseBool(GetOverride(key));

        /// <summary>Stores (or, for a blank value, clears) the setting's override and saves; the old key goes either way.</summary>
        public static void SetOverride(SettingKey key, string value)
        {
            if (key == null || key.PrefsKey == null) return;
            ConfigOverrides.SetOverride(key.PrefsKey, value);
            if (key.LegacyPrefsKey != null)
            {
                ConfigOverrides.Store.DeleteKey(key.LegacyPrefsKey);
                ConfigOverrides.Store.Save();
            }
        }

        /// <summary>Removes the settings' overrides, current and old keys, so the environment or asset values apply again.</summary>
        public static void ClearOverrides(IEnumerable<SettingKey> keys)
        {
            if (keys == null) return;
            var names = new List<string>();
            foreach (var key in keys)
            {
                if (key == null) continue;
                if (key.PrefsKey != null) names.Add(key.PrefsKey);
                if (key.LegacyPrefsKey != null) names.Add(key.LegacyPrefsKey);
            }
            ConfigOverrides.ClearOverrides(names);
        }

        /// <summary>Forgets which old variables were warned about (tests).</summary>
        public static void ResetWarnings() => s_legacyWarned.Clear();
    }
}
