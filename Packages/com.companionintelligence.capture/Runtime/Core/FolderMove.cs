using System;
using System.Collections.Generic;
using System.IO;

namespace Companion.Capture
{
    /// Moves a folder of the app's to another place on the device, which may be on another file system: an Android phone's
    /// external app folder and its internal storage are, and a folder cannot be renamed from one to the other. Its files are
    /// copied, and the old ones deleted once every copy is in place.
    ///
    /// The app may end at any moment of it. The copies are made under a name of their own (PartSuffix) and take the new name
    /// together, so the new folder is there whole or not at all, and nothing of the old one goes before that. The next Run
    /// starts again, or deletes what is left of the old folder (OldSuffix). Engine-free: ScanFolders moves the scans'
    /// folders with it.
    public static class FolderMove
    {
        /// The end of the new folder's name while the copies are made. They are beside the new folder, not in it:
        /// KeyframeQueue deletes what it does not know in its folder.
        public const string PartSuffix = ".part";

        /// The end of the old folder's name while it is deleted. What is left of it is only ever deleted: were it moved again,
        /// what has been sent or deleted since would wait once more.
        public const string OldSuffix = ".old";

        /// The file in a scan's folder while its model there has not reached the server (the perception package's
        /// SessionFolders.NotUploadedMarker). It says something of the files beside it, so it is moved to a scan's folder that
        /// is in the new place already only along with one of them: a scan sent since stays marked as sent.
        public const string NotUploadedMarker = "not-uploaded";

        /// Moves <paramref name="from"/>, with all that is in it, to <paramref name="to"/>, unless an earlier call has, and
        /// returns the folder that holds the files now: <paramref name="to"/>, or <paramref name="from"/>, whole, when they
        /// could not all be copied (no room on the device). <paramref name="problem"/> says what failed, and the next call
        /// tries again. Call it before anything reads or writes either folder.
        /// When both folders are there, a call was cut off once its copies were in place, or something came to the old one
        /// since: a file the new one has under the same name stays as it is there, and only the rest is copied to it, also
        /// inside a scan's folder that both have.
        public static string Run(string from, string to, out string problem)
        {
            problem = null;
            string part = to + PartSuffix;
            string old = from + OldSuffix;
            try
            {
                Delete(part);
                Delete(old);
                if (!Directory.Exists(from)) return to;
                if (!Directory.Exists(to))
                {
                    Copy(from, part);
                    Directory.Move(part, to);
                }
                else
                {
                    CopyTheRest(from, to, part);
                    Delete(part);
                }
                Directory.Move(from, old);
                Delete(old);
            }
            catch (Exception e)
            {
                problem = e.Message;
                try
                {
                    Delete(part);
                }
                catch (Exception)
                {
                    // Deleted by the next call.
                }
            }
            return Directory.Exists(to) || !Directory.Exists(from) ? to : from;
        }

        /// Copies what <paramref name="from"/> has and <paramref name="to"/> has not, each by way of <paramref name="part"/>, so
        /// a file is there whole or not at all.
        private static void CopyTheRest(string from, string to, string part)
        {
            var missing = new List<string>();
            foreach (string entry in Directory.GetFileSystemEntries(from))
            {
                string name = Path.GetFileName(entry);
                string place = Path.Combine(to, name);
                if (Directory.Exists(entry) && Directory.Exists(place)) CopyTheRest(entry, place, part);
                else if (Directory.Exists(place) || File.Exists(place)) continue;
                else if (name == NotUploadedMarker) missing.Insert(0, name); // first, as when a scan's copy is written
                else missing.Add(name);
            }
            if (missing.Count == 1 && missing[0] == NotUploadedMarker) return;
            foreach (string name in missing)
            {
                string copy = Path.Combine(part, name);
                Directory.CreateDirectory(part);
                Copy(Path.Combine(from, name), copy);
                if (Directory.Exists(copy)) Directory.Move(copy, Path.Combine(to, name));
                else File.Move(copy, Path.Combine(to, name));
            }
        }

        private static void Copy(string from, string to)
        {
            bool folder = Directory.Exists(from);
            if (folder)
            {
                Directory.CreateDirectory(to);
                foreach (string entry in Directory.GetFileSystemEntries(from)) Copy(entry, Path.Combine(to, Path.GetFileName(entry)));
            }
            else
            {
                CopyFile(from, to);
            }
            try
            {
                // A folder's own time comes last, as its files change it. The perception package's SessionFolders reads both
                // to tell which scans leave the device first.
                if (folder) Directory.SetLastWriteTimeUtc(to, Directory.GetLastWriteTimeUtc(from));
                else File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
            }
            catch (Exception)
            {
                // It counts as written now. The files matter more than the order they go in.
            }
        }

        /// Copies a file and waits until the device has written it: the old one is deleted soon after, and a phone whose
        /// battery ends then would otherwise have an empty copy and nothing else.
        private static void CopyFile(string from, string to)
        {
            using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }
        }

        private static void Delete(string folder)
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
