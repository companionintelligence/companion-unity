using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Companion.Perception.Export;
using UnityEngine;

namespace Companion.Apps.Scan
{
    /// The scans a device that sends nothing (the PICO 4 Pro) keeps in its own storage: each is a folder that never goes by
    /// itself (SessionFolders.LocalRecordingPrefix), those of earlier runs of the app included. Nothing else holds a copy.
    internal static class KeptScans
    {
        internal readonly struct Kept
        {
            public readonly string Id, Folder;
            /// When it was started (UTC), from its name; null when the name does not say.
            public readonly DateTime? BeganUtc;

            public Kept(string id, string folder, DateTime? beganUtc)
            {
                Id = id;
                Folder = folder;
                BeganUtc = beganUtc;
            }
        }

        /// The kept scans in <paramref name="root"/>, the newest first, without the one named <paramref name="except"/> (the
        /// one recording now).
        internal static List<Kept> In(string root, string except = null)
        {
            var kept = new List<Kept>();
            try
            {
                if (!Directory.Exists(root)) return kept;
                foreach (string folder in Directory.GetDirectories(root, SessionFolders.LocalRecordingPrefix + "*"))
                {
                    string id = Path.GetFileName(folder);
                    if (id != except && id.StartsWith(SessionFolders.LocalRecordingPrefix, StringComparison.Ordinal))
                        kept.Add(new Kept(id, folder, Began(id)));
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning("[scan] the kept scans could not be listed: " + e.Message);
            }
            // The names hold the start time, so their order is the scans' order.
            kept.Sort((a, b) => string.CompareOrdinal(b.Id, a.Id));
            return kept;
        }

        private static DateTime? Began(string id) =>
            DateTime.TryParseExact(id.Substring(SessionFolders.LocalRecordingPrefix.Length), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                                   DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime began) ? began : (DateTime?)null;

        /// Deletes one kept scan with everything in it. True once nothing of it is left.
        internal static bool Delete(Kept scan)
        {
            try
            {
                if (Directory.Exists(scan.Folder)) Directory.Delete(scan.Folder, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning("[scan] a kept scan could not be deleted: " + e.Message);
            }
            return !Directory.Exists(scan.Folder);
        }
    }
}
