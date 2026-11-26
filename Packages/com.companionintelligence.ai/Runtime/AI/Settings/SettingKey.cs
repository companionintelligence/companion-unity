namespace Companion.AI
{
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
