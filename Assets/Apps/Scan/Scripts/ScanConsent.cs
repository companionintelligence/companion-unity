using System;
using System.Globalization;
using UnityEngine;

namespace Companion.Apps.Scan
{
    /// The person's yes to sending camera frames, asked before the first scan and kept per Scan server, as the web client
    /// keeps it (Companion-Scan src/capture/keyframe-consent.ts): the answer, when, the version of the words, and the server
    /// it named. A yes for one server is not a yes for another.
    public static class ScanConsent
    {
        /// The version of the words below. Bump it when they change, so everyone is asked again.
        public const int CopyVersion = 1;

        public const string Title = "Send camera frames?";
        public const string Line = "While you scan, sends camera photos and where the device was to your Scan server, to build 3D models. Turn it off any time.";
        public static readonly string[] Details =
        {
            "Photos can show people, screens and papers in the room.",
            "They go only to your Scan server. Withdrawing stops sending at once and deletes this scan's frames there.",
            "Frames of earlier scans stay on your server until deleted.",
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
            string stored = PlayerPrefs.GetString(Key, "");
            string[] parts = stored.Split('|');
            if (parts.Length < 4 || parts[0] != "granted") return false;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) || version != CopyVersion) return false;
            return string.Equals(parts[3], server ?? "", StringComparison.Ordinal);
        }

        public static void Grant(string server)
        {
            Store("granted", server);
        }

        public static void Withdraw(string server)
        {
            Store("withdrawn", server);
        }

        private static void Store(string state, string server)
        {
            string at = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            PlayerPrefs.SetString(Key, state + "|" + at + "|" + CopyVersion.ToString(CultureInfo.InvariantCulture) + "|" + (server ?? ""));
            PlayerPrefs.Save();
        }
    }
}
