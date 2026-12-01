using System;
using System.Globalization;
using Companion.Core.Settings;

namespace Companion.Apps.Scan
{
    /// The person's yes to sending camera frames and the room's layout, asked before the first scan and kept per Scan
    /// server, as the web client keeps it (Companion-Scan src/capture/keyframe-consent.ts): the answer, when, the version
    /// of the words, and the server it named. A yes for one server is not a yes for another, and a yes to older words is
    /// not a yes to these.
    public static class ScanConsent
    {
        /// The version of the words below. Bump it when they change, so everyone is asked again. Version 2 adds the
        /// room's layout (Space Setup and the room mesh), the device details that go with a scan, and depth.
        public const int CopyVersion = 2;

        public const string Title = "Send camera frames and the room?";
        public const string Line = "While you scan, sends camera photos, where the headset was and the room's layout to your Scan server, to build a 3D model and a map of the room. Turn it off any time.";
        public static readonly string[] Details =
        {
            "Photos can show people, screens and papers in the room.",
            "The room's layout is Space Setup's walls, floor and furniture, and the headset's room mesh.",
            "Device details go with each scan: the model, software versions, battery and temperature. Nothing names you.",
            "The headset's depth sensing helps place tags; depth images are not sent.",
            "It all goes only to your Scan server. Withdrawing stops sending at once and deletes this scan's frames and model there.",
            "Earlier scans stay on your server until deleted.",
        };
        public const string Allow = "Allow";
        public const string Decline = "Not now";

        /// The words on a device that gives no camera frames: only where it was is kept, on the device.
        public const string PosesOnlyTitle = "Record where the headset goes?";
        public const string PosesOnlyLine = "This headset gives apps no camera frames, so a scan records only where the headset was, and keeps it on the headset. Nothing is sent.";

        private const string Key = "Companion.Scan.Consent";

        /// Whether the person said yes to these words for this server.
        public static bool IsGranted(string server)
        {
            return TryGetGrant(server, out _);
        }

        /// Whether the person said yes to these words for this server, and when (ISO 8601 UTC).
        public static bool TryGetGrant(string server, out string agreedAtUtc)
        {
            agreedAtUtc = null;
            string stored = ConfigOverrides.Store.GetString(Key) ?? "";
            string[] parts = stored.Split('|');
            if (parts.Length < 4 || parts[0] != "granted") return false;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) || version != CopyVersion) return false;
            if (!string.Equals(parts[3], server ?? "", StringComparison.Ordinal)) return false;
            agreedAtUtc = parts[1];
            return true;
        }

        public static void Grant(string server)
        {
            Store("granted", server);
        }

        public static void Withdraw(string server)
        {
            Store("withdrawn", server);
        }

        /// Kept in the settings store (PlayerPrefs on a device; memory in tests, so a test's yes or withdrawal never
        /// reaches the Editor's own PlayerPrefs).
        private static void Store(string state, string server)
        {
            string at = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            ISettingsStore store = ConfigOverrides.Store;
            store.SetString(Key, state + "|" + at + "|" + CopyVersion.ToString(CultureInfo.InvariantCulture) + "|" + (server ?? ""));
            store.Save();
        }
    }
}
