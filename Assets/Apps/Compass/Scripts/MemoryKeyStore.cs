using Companion.Core.Auth;
using Companion.Core.Settings;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Where the Memory key typed in Settings is kept: as core keeps every setting that is a secret (<see cref="SecretSettings"/>),
    /// in the Keychain on an iPhone and sealed with a key in the Android Keystore on Android. PlayerPrefs is plain text on both,
    /// and an iPhone's backups carry it to other phones. Without a keychain (macOS, the Editor and tests) the key stays on
    /// the settings store.
    /// <para>A copy on the settings store is read first, and each read tries to move it: it is the key an older version kept
    /// there, or the last change when the keychain refused it (blank for a key that was removed). The key is never logged.</para>
    /// </summary>
    public static class MemoryKeyStore
    {
        /// <summary>The keychain item's account: the settings-store key, as for core's other secrets.</summary>
        public const string Account = LaunchOptions.MemoryApiKeyPrefsKey;

        private static readonly SettingKey[] Key = { new SettingKey(LaunchOptions.MemoryApiKeyPrefsKey, null) };

        /// <summary>The key typed in Settings, or null when there is none.</summary>
        public static string Read()
        {
            SecretSettings.MoveFromSettings(Key);
            return SecretSettings.GetOverride(Key[0]);
        }

        /// <summary>Keeps <paramref name="key"/> in place of the one before; null removes it.</summary>
        public static void Write(string key)
        {
            if (key == null)
            {
                SecretSettings.Clear(Key);
                return;
            }
            ConfigOverrides.SetOverride(LaunchOptions.MemoryApiKeyPrefsKey, key);
            SecretSettings.MoveFromSettings(Key);
        }
    }
}
