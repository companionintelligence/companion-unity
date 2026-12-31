using System.Collections.Generic;
using Companion.Core.Settings;

namespace Companion.Core.Auth
{
    /// <summary>
    /// Settings that are secrets, such as a speech server's token. In an iPhone or Android player they are kept where the
    /// sign-ins are (<see cref="SignInStores.Keychain"/>), each under its PlayerPrefs key, because PlayerPrefs is plain text
    /// there; without a keychain (macOS, the Editor and tests) they stay on the settings store.
    /// <para>A value on the settings store is still the one read: a build before 2026-12-30 or a tool wrote it there, or the
    /// keychain refused it. <see cref="MoveFromSettings"/> moves it over at start and deletes it only once the keychain has
    /// given the same value back, so a keychain that refuses loses nothing. No value is ever logged.</para>
    /// </summary>
    public static class SecretSettings
    {
        /// <summary>The secret kept on this device for <paramref name="key"/>, trimmed, or null. Never log it.</summary>
        public static string GetOverride(SettingKey key)
        {
            string value = ConfigOverrides.GetOverride(key);
            IKeychain keychain = SignInStores.Keychain;
            if (value != null || keychain == null || key?.PrefsKey == null) return value;
            // Blank there: cleared while the keychain refused to delete it.
            if (ConfigOverrides.Store.GetString(key.PrefsKey) != null) return null;
            if (keychain.TryRead(key.PrefsKey, out value, out string problem)) return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            Warn("read", key.PrefsKey, "couldn't read " + key.PrefsKey + " from " + keychain.Name + " (" + problem + "); it reads as not set");
            return null;
        }

        /// <summary>
        /// Moves the secrets among <paramref name="keys"/> that are on the settings store into the keychain; returns how many
        /// moved. One the keychain refuses, or does not give back as it was, stays where it is and is read from there; the
        /// log says why, and the next start tries again. Nothing moves without a keychain.
        /// </summary>
        public static int MoveFromSettings(IEnumerable<SettingKey> keys)
        {
            IKeychain keychain = SignInStores.Keychain;
            if (keychain == null || keys == null) return 0;
            int moved = 0;
            foreach (SettingKey key in keys)
            {
                string account = key?.PrefsKey;
                if (account == null) continue;
                string value = ConfigOverrides.GetOverride(key);
                if (value == null)
                {
                    // A blank one was cleared while the keychain refused: it is deleted there now.
                    if (ConfigOverrides.Store.GetString(account) != null) Clear(new[] { key });
                    continue;
                }
                if (!Keep(keychain, account, value, out string problem))
                {
                    Warn("move", account, "couldn't move " + account + " from PlayerPrefs to " + keychain.Name + " (" + problem +
                                          "); it stays in PlayerPrefs until the next start");
                    continue;
                }
                ConfigOverrides.ClearOverrides(new[] { key });
                CoreLog.Info("[Settings] Moved " + account + " from PlayerPrefs to " + keychain.Name + ".");
                moved++;
            }
            return moved;
        }

        /// <summary>
        /// Forgets the secrets, on the settings store and in the keychain. Where the keychain refuses to delete one, a blank
        /// value on the settings store, which is read first, keeps it forgotten until the next start deletes it.
        /// </summary>
        public static void Clear(IEnumerable<SettingKey> keys)
        {
            if (keys == null) return;
            ConfigOverrides.ClearOverrides(keys);
            IKeychain keychain = SignInStores.Keychain;
            if (keychain == null) return;
            foreach (SettingKey key in keys)
            {
                string account = key?.PrefsKey;
                if (account == null || keychain.TryDelete(account, out string problem)) continue;
                Warn("delete", account, keychain.Name + " refused to delete " + account + " (" + problem + "); it is not used, and the next start deletes it");
                ConfigOverrides.Store.SetString(account, string.Empty);
                ConfigOverrides.Store.Save();
            }
        }

        // Kept only when the keychain itself gives the same value back, not what is remembered of it.
        private static bool Keep(IKeychain keychain, string account, string value, out string problem)
        {
            if (!keychain.TryWrite(account, value, out problem)) return false;
            IKeychain itself = keychain is CachedKeychain cached ? cached.Inner : keychain;
            if (!itself.TryRead(account, out string kept, out problem)) return false;
            problem = kept == value ? null : "it did not give back what was written";
            return problem == null;
        }

        private static void Warn(string call, string account, string message) =>
            KeychainSignInStore.WarnOnce(call + " " + account, "[Settings] " + message);
    }
}
