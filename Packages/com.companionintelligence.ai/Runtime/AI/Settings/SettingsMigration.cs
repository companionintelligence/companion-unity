using System.Collections.Generic;
using Companion.AI.Diagnostics;
using Companion.Core.Settings;

namespace Companion.AI
{
    /// <summary>
    /// Moves PlayerPrefs values from their old keys (<c>XRScan.*</c>, companion-agent-unity) to their current keys. A value
    /// already stored under the current key wins, and the old key is deleted either way. It runs once at start-up (the
    /// Unity layer calls it after the core package has made PlayerPrefs the store), and running it again changes nothing.
    /// <para>PlayerPrefs belong to one app id. A build under a new app id (the companion-unity ids are
    /// <c>com.companionintelligence.&lt;product&gt;.unity</c>) starts with empty PlayerPrefs, so on a device this only carries
    /// settings over when a build keeps the app id the old values were written under. In the Editor it carries over what
    /// the Editor's player settings stored.</para>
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
                if (moved.Count > 0) Log.Info("[Settings] Moved " + moved.Count + " setting(s) from their old XRScan keys: " + string.Join(", ", moved));
            }
            return moved;
        }
    }
}
