using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Companion.Capture;
using Companion.Core.Settings;

namespace Companion.Apps.Scan
{
    /// <summary>
    /// The Place chosen for the scans, for each Scan server (G20 of the Unity Scan review). A Place is one server's own
    /// (`GET /projects`), so a choice made for one server is never sent to another. Kept in the settings store (PlayerPrefs
    /// on a device; memory in tests) as one JSON object: the server's address to the Place's `projectId` and name, the name
    /// so the panel can say where scans go before the server's list has been read again.
    /// </summary>
    internal static class ScanPlaceMemory
    {
        /// Where the choices are kept: renaming it would forget them.
        internal const string Key = "Companion.Scan.Places";

        /// The Place chosen for <paramref name="server"/> (its address as the app reaches it), or null for none.
        public static ScanPlace For(string server)
        {
            if (string.IsNullOrEmpty(server)) return null;
            return Parse(ConfigOverrides.Store.GetString(Key)).TryGetValue(server, out ScanPlace place) ? place : null;
        }

        /// Keeps <paramref name="place"/> as <paramref name="server"/>'s Place, or none with null; the others' stay.
        public static void Set(string server, ScanPlace place)
        {
            if (string.IsNullOrEmpty(server)) return;
            ISettingsStore store = ConfigOverrides.Store;
            Dictionary<string, ScanPlace> all = Parse(store.GetString(Key));
            if (place == null) all.Remove(server);
            else all[server] = place;
            if (all.Count == 0) store.DeleteKey(Key);
            else store.SetString(Key, ToJson(all));
            store.Save();
        }

        /// The choices in <paramref name="json"/>, by server; none when it is empty or unreadable, and an entry without a
        /// `projectId` is passed over.
        internal static Dictionary<string, ScanPlace> Parse(string json)
        {
            var all = new Dictionary<string, ScanPlace>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(json) || !JsonText.TryParse(json, out object parsed, out _) || !(parsed is Dictionary<string, object> servers))
            {
                return all;
            }
            foreach (KeyValuePair<string, object> pair in servers)
            {
                if (!(pair.Value is Dictionary<string, object> place)) continue;
                if (!place.TryGetValue("projectId", out object id) || !(id is string projectId) || projectId.Length == 0) continue;
                place.TryGetValue("name", out object name);
                all[pair.Key] = new ScanPlace(projectId, name as string);
            }
            return all;
        }

        /// The choices as kept: servers in order, so the same choices are always kept the same.
        internal static string ToJson(Dictionary<string, ScanPlace> all)
        {
            var sb = new StringBuilder();
            sb.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, ScanPlace> pair in all.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!first) sb.Append(',');
                first = false;
                JsonText.AppendString(sb, pair.Key);
                sb.Append(":{\"projectId\":");
                JsonText.AppendString(sb, pair.Value.ProjectId);
                sb.Append(",\"name\":");
                JsonText.AppendString(sb, pair.Value.Name);
                sb.Append('}');
            }
            sb.Append('}');
            return sb.ToString();
        }
    }
}
