using UnityEngine;

namespace Companion.Core.Settings
{
    /// <summary>The store on a device: Unity PlayerPrefs, which an in-app settings panel writes.</summary>
    public sealed class PlayerPrefsSettingsStore : ISettingsStore
    {
        public string GetString(string key) => PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key, string.Empty) : null;
        public void SetString(string key, string value) => PlayerPrefs.SetString(key, value ?? string.Empty);
        public void DeleteKey(string key) => PlayerPrefs.DeleteKey(key);
        public void Save() => PlayerPrefs.Save();
    }
}
