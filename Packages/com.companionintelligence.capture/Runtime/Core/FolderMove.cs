using System;
using System.Collections.Generic;
using System.IO;

namespace Companion.Capture
{
    /// Moves a folder of the app's to another place on the device, which may be on another file system: an Android phone's
    /// external app folder and its internal storage are, and a folder cannot be renamed from one to the other. Its files are
    /// copied, and the old ones deleted once every copy is in place.
    ///
    /// A restart discards unfinished copies (.part) and resumes publication of complete ones (.ready).
    /// Only files still in .ready can enter the queue. The external originals never come back after a
    /// withdrawal or upload, even if the phone cannot rename the old folder for cleanup.
    public static class FolderMove
    {
        /// The end of the new folder's name while the copies are made. They are beside the new folder, not in it:
        /// KeyframeQueue deletes what it does not know in its folder.
        public const string PartSuffix = ".part";

        // Keep this directory until the external originals have been retired, even when it is empty.
        public const string ReadySuffix = ".ready";
        public const string Payload = "files";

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
            string ready = to + ReadySuffix;
            string old = from + OldSuffix;
            try
            {
                Delete(part);
                if (!Directory.Exists(ready))
                {
                    Delete(old);
                    if (!Directory.Exists(from)) return to;
                    string copies = Path.Combine(part, Payload);
                    Directory.CreateDirectory(part);
                    if (Directory.Exists(to)) StageMissing(from, to, copies);
                    else Copy(from, copies);
                    // Commit the entire batch on the destination file system before anything can see a file.
                    Directory.Move(part, ready);
                }
                string pending = Path.Combine(ready, Payload);
                if (Directory.Exists(pending)) Publish(pending, to);
                // A missing source could be unmounted. Only the rename (or its result) proves retirement.
                if (!Directory.Exists(old)) Directory.Move(from, old);
                Delete(ready);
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
            return Directory.Exists(ready) || Directory.Exists(to) || !Directory.Exists(from) ? to : from;
        }

        private static void StageMissing(string from, string to, string part)
        {
            var missing = new List<string>();
            foreach (string entry in Directory.GetFileSystemEntries(from))
            {
                string name = Path.GetFileName(entry);
                string place = Path.Combine(to, name);
                if (Directory.Exists(entry) && Directory.Exists(place)) StageMissing(entry, place, Path.Combine(part, name));
                else if (Directory.Exists(place) || File.Exists(place)) continue;
                else missing.Add(name);
            }
            if (missing.Count == 1 && missing[0] == NotUploadedMarker) return;
            foreach (string name in missing)
            {
                Directory.CreateDirectory(part);
                Copy(Path.Combine(from, name), Path.Combine(part, name));
            }
        }

        // Each rename both publishes a copy and takes it out of the retry set.
        private static void Publish(string pending, string to)
        {
            if (!Directory.Exists(to))
            {
                Directory.Move(pending, to);
                return;
            }
            string marker = Path.Combine(pending, NotUploadedMarker);
            if (File.Exists(marker) && !File.Exists(Path.Combine(to, NotUploadedMarker)))
                File.Move(marker, Path.Combine(to, NotUploadedMarker));
            foreach (string entry in Directory.GetFileSystemEntries(pending))
            {
                string place = Path.Combine(to, Path.GetFileName(entry));
                if (File.Exists(place) || (!Directory.Exists(entry) && Directory.Exists(place)))
                {
                    // A newer copy appeared between launches. It wins and its old counterpart cannot retry.
                    if (Directory.Exists(entry)) Delete(entry);
                    else File.Delete(entry);
                    continue;
                }
                if (Directory.Exists(entry)) Publish(entry, place);
                else File.Move(entry, place);
            }
            Directory.Delete(pending);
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
