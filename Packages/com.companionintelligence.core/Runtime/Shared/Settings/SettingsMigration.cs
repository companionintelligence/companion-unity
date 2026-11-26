using System.Collections.Generic;

namespace Companion.Core.Settings
{
    /// <summary>
    /// Moves PlayerPrefs values from settings' old keys to their current keys. A value already under the current key
    /// wins, and the old key is deleted either way, so running it again changes nothing. Run it once at start-up, before
    /// the first scene reads a setting. From the avatar session's <c>SettingsMigration</c>.
    /// <para>PlayerPrefs belong to one app id. A build under a new id (the companion-unity ids are
    /// <c>com.companionintelligence.&lt;product&gt;.unity</c>) starts empty, so on a device this carries settings over only
    /// when a build keeps the id the old values were written under.</para>
    /// </summary>
    public static class SettingsMigration
    {
        /// <summary>Migrates every key that has an old name. Returns the current keys that received an old value.</summary>
        public static List<string> Migrate(IEnumerable<SettingKey> keys) => Migrate(keys, ConfigOverrides.Store);

        public static List<string> Migrate(IEnumerable<SettingKey> keys, ISettingsStore store)
        {
            var moved = new List<string>();
            if (keys == null || store == null) return moved;

            bool changed = false;
            foreach (var key in keys)
            {
                if (key == null || key.PrefsKey == null || key.LegacyPrefsKey == null) continue;
                string legacy = store.GetString(key.LegacyPrefsKey);
                if (legacy == null) continue;
                if (store.GetString(key.PrefsKey) == null && !string.IsNullOrWhiteSpace(legacy))
                {
                    store.SetString(key.PrefsKey, legacy.Trim());
                    moved.Add(key.PrefsKey);
                }
                store.DeleteKey(key.LegacyPrefsKey);
                changed = true;
            }

            if (changed)
            {
                store.Save();
                if (moved.Count > 0) CoreLog.Info("[Settings] Moved " + moved.Count + " setting(s) from their old keys: " + string.Join(", ", moved));
            }
            return moved;
        }
    }
}
