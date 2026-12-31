using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Capture;

namespace Companion.Perception.Export
{
    /// <summary>
    /// The scans' folders on the device, <c>scan-sessions/&lt;session id&gt;/</c> in the capture package's ScanFolders.Sessions: each
    /// holds the session's <c>extras.json</c> and, when DetectionPinner keeps one, a copy of the GLB and sidecar it sent.
    /// The server keeps every scan it was sent; the device keeps the newest <see cref="MaxSessions"/> sessions, none last
    /// written more than <see cref="MaxAgeDays"/> days ago, so a recent scan can still be pulled off the device. A scan whose
    /// model has not reached the server (<see cref="NotUploadedMarker"/>) is kept whatever its age, since the device holds
    /// its only copy. On an iPhone the folder is in Documents, which iCloud backs up, so the folders and files of the scans
    /// the server has are kept out of the backup (<see cref="SetBackup"/>). Until 2026-12-02 every scan stayed on the device,
    /// and an iPhone backed them all up; the folders left then that hold a model are marked before anything is pruned
    /// (<see cref="MarkEarlierCopies"/>), since nothing says whether their upload succeeded.
    /// </summary>
    public static class SessionFolders
    {
        /// <summary>The most sessions' folders kept, the current session's among them: past it, the oldest go.</summary>
        public const int MaxSessions = 10;

        /// <summary>Days after anything in it was last written that a session's folder goes.</summary>
        public const int MaxAgeDays = 30;

        /// <summary>
        /// The start of a recording kept on a device that sends no frames (LocalSessionRecorder, on a PICO 4 Pro). Nothing
        /// of it was uploaded, so the folder is the only copy: it never goes, and it does not count towards MaxSessions.
        /// </summary>
        public const string LocalRecordingPrefix = "local-";

        /// <summary>
        /// The file in a session's folder while the scan's model there has not reached the server. It is written before the
        /// local copy (<see cref="WriteCopy"/>), so the copy is never there unmarked before its upload (even when the app is
        /// ended during it), and DetectionPinner deletes it once an upload of the scan succeeds (<see cref="MarkUploaded"/>).
        /// Until then the folder holds the only copy of the model: it never goes, and it does not count towards MaxSessions,
        /// as a local recording.
        /// </summary>
        public const string NotUploadedMarker = FolderMove.NotUploadedMarker;

        /// <summary>What the marker says, for a person who finds it in the app's container.</summary>
        public const string NotUploadedText =
            "This scan's model has not reached the Scan server, so this folder holds its only copy. The app keeps the folder " +
            "until an upload of the scan succeeds; copy it off the device to keep it.\n";

        /// <summary>What the marker says in a folder an app from before 2026-12-02 left (<see cref="MarkEarlierCopies"/>).</summary>
        public const string EarlierCopyText =
            "An earlier version of the app kept this scan's model without noting whether it reached the Scan server, so this " +
            "folder may hold its only copy. The app keeps the folder; copy it off the device to keep it.\n";

        /// <summary>
        /// The file in the sessions' root once the folders an app from before 2026-12-02 left are marked
        /// (<see cref="MarkEarlierCopies"/>). It is a file, and hidden, so it is never taken for a session's folder.
        /// </summary>
        public const string EarlierCopiesMarked = ".not-uploaded-marks-v1";

        /// <summary>What the stamp says, for a person who finds it.</summary>
        public const string EarlierCopiesMarkedText =
            "The scans' folders an earlier version of the app left holding a model are marked not-uploaded: it noted no " +
            "upload, so each may hold its scan's only copy. The folders written since are marked as they are written.\n";

        /// <summary>One session's folder: its name (the session id), when anything in it was last written, and whether its
        /// model is still to reach the server.</summary>
        public readonly struct Folder
        {
            public Folder(string name, DateTime lastWrittenUtc, bool notUploaded = false)
            {
                Name = name;
                LastWrittenUtc = lastWrittenUtc;
                NotUploaded = notUploaded;
            }

            public string Name { get; }
            public DateTime LastWrittenUtc { get; }

            /// <summary>True when the folder holds <see cref="NotUploadedMarker"/>: its copy of the model is the only one.</summary>
            public bool NotUploaded { get; }
        }

        /// <summary>
        /// The folders to delete, the newest first: those past the newest MaxSessions, and those last written more than
        /// MaxAgeDays days before <paramref name="nowUtc"/>. <paramref name="currentSession"/> (null for none) is one of the
        /// sessions kept, written yet or not, and never goes. A local recording never goes, nor does a scan not yet uploaded
        /// (<see cref="Folder.NotUploaded"/>, the current session's included), and neither takes a scan's place; nor does a
        /// folder whose name could not be a session id (ScanServer.IsFolderName, or a hidden one).
        /// </summary>
        public static List<string> ToDelete(IEnumerable<Folder> folders, string currentSession, DateTime nowUtc)
        {
            if (folders == null) throw new ArgumentNullException(nameof(folders));
            List<Folder> listed = folders.ToList();
            // The newest first; two written at the same moment by their names, so the choice does not depend on how the
            // folder was listed.
            List<Folder> others = listed
                .Where(f => IsScanSession(f.Name) && f.Name != currentSession && !f.NotUploaded)
                .OrderByDescending(f => f.LastWrittenUtc)
                .ThenByDescending(f => f.Name, StringComparer.Ordinal)
                .ToList();
            bool currentCounts = IsScanSession(currentSession) && !listed.Any(f => f.Name == currentSession && f.NotUploaded);
            int room = currentCounts ? MaxSessions - 1 : MaxSessions;
            TimeSpan maxAge = TimeSpan.FromDays(MaxAgeDays);
            var delete = new List<string>();
            for (int i = 0; i < others.Count; i++)
            {
                if (i >= room || nowUtc - others[i].LastWrittenUtc > maxAge) delete.Add(others[i].Name);
            }
            return delete;
        }

        /// <summary>
        /// Deletes <paramref name="root"/>'s session folders that <see cref="ToDelete"/> names, and returns their names. A
        /// folder holding <see cref="NotUploadedMarker"/> stays. The first prune on a device marks the folders an app from
        /// before 2026-12-02 left (<see cref="MarkEarlierCopies"/>) before it deletes anything, and until all of them are
        /// marked nothing is deleted. A folder that cannot be deleted stays. What went wrong is in
        /// <paramref name="problems"/>. A missing root deletes nothing.
        /// </summary>
        public static List<string> Prune(string root, string currentSession, DateTime nowUtc, ICollection<string> problems = null)
        {
            var deleted = new List<string>();
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return deleted;
            if (!MarkEarlierCopies(root, problems))
            {
                problems?.Add("nothing was deleted: the folders an earlier version of the app left are not all marked yet");
                return deleted;
            }
            var folders = new List<Folder>();
            foreach (DirectoryInfo folder in new DirectoryInfo(root).EnumerateDirectories())
            {
                folders.Add(new Folder(folder.Name, LastWrittenUtc(folder), IsNotUploaded(folder.FullName)));
            }
            foreach (string name in ToDelete(folders, currentSession, nowUtc))
            {
                try
                {
                    Directory.Delete(Path.Combine(root, name), true);
                    deleted.Add(name);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    problems?.Add(name + " was not deleted: " + e.Message);
                }
            }
            return deleted;
        }

        /// <summary>
        /// Before the first prune on a device: marks each scan's folder in <paramref name="root"/> that holds a model (a
        /// <c>.glb</c>) and no <see cref="NotUploadedMarker"/> (<see cref="EarlierCopyText"/>), then writes
        /// <see cref="EarlierCopiesMarked"/> in the root. An app from before 2026-12-02 wrote no marker and deleted no
        /// folder, so such a folder may hold the only copy of a scan whose upload failed, and nothing tells it from one the
        /// server has: marked, it stays as a scan not yet uploaded does. A folder of then without a model holds nothing but
        /// its extras.json, as an uploaded scan's folder does, and goes in time as one does. With the stamp there it does
        /// nothing. Returns true when the stamp is there, or there is no root; false when a folder could not be marked or
        /// the stamp could not be written, with why in <paramref name="problems"/>, and the next call tries again.
        /// </summary>
        public static bool MarkEarlierCopies(string root, ICollection<string> problems = null)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return true;
            string stamp = Path.Combine(root, EarlierCopiesMarked);
            if (File.Exists(stamp)) return true;
            bool marked = true;
            foreach (DirectoryInfo folder in new DirectoryInfo(root).EnumerateDirectories())
            {
                if (!IsScanSession(folder.Name)) continue;
                try
                {
                    if (IsNotUploaded(folder.FullName) || !HoldsModel(folder)) continue;
                    File.WriteAllText(Path.Combine(folder.FullName, NotUploadedMarker), EarlierCopyText);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    problems?.Add(folder.Name + " could not be marked not-uploaded: " + e.Message);
                    marked = false;
                }
            }
            if (!marked) return false;
            try
            {
                File.WriteAllText(stamp, EarlierCopiesMarkedText);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                problems?.Add(EarlierCopiesMarked + " could not be written: " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// When anything in <paramref name="folder"/> was last written: the folder or a file in it. A file written over in
        /// place (extras.json, when a scan is sent again) leaves its folder's own time as it was.
        /// </summary>
        public static DateTime LastWrittenUtc(DirectoryInfo folder)
        {
            if (folder == null) throw new ArgumentNullException(nameof(folder));
            DateTime last = folder.LastWriteTimeUtc;
            foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos())
            {
                if (entry.LastWriteTimeUtc > last) last = entry.LastWriteTimeUtc;
            }
            return last;
        }

        /// <summary>True when <paramref name="sessionFolder"/> holds <see cref="NotUploadedMarker"/>.</summary>
        public static bool IsNotUploaded(string sessionFolder)
        {
            return !string.IsNullOrEmpty(sessionFolder) && File.Exists(Path.Combine(sessionFolder, NotUploadedMarker));
        }

        /// <summary>
        /// Writes <see cref="NotUploadedMarker"/> into <paramref name="sessionFolder"/>, making the folder if need be: the
        /// scan's model there is still to reach the server. <see cref="WriteCopy"/> calls it before it writes the copy.
        /// </summary>
        public static void MarkNotUploaded(string sessionFolder)
        {
            if (string.IsNullOrEmpty(sessionFolder)) throw new ArgumentException("no session folder", nameof(sessionFolder));
            Directory.CreateDirectory(sessionFolder);
            File.WriteAllText(Path.Combine(sessionFolder, NotUploadedMarker), NotUploadedText);
        }

        /// <summary>
        /// Writes a scan's copy into <paramref name="sessionFolder"/>, making the folder if need be: first
        /// <see cref="NotUploadedMarker"/>, then the GLB as <paramref name="fileName"/> and its sidecar beside it (the same
        /// name, <c>.json</c>), then deletes the <paramref name="earlier"/> copy's files but these (a scan sent again leaves
        /// one copy). The mark comes first, so a copy is never on the device unmarked before an upload of it succeeded, even
        /// when the app is ended while the copy is written. Each file is written beside its place and moved there once both
        /// are whole, so an app ended meanwhile leaves no part of a model under its name, and an earlier file of that name
        /// stays as it was. <paramref name="written"/> is called once the copy is in place and before the earlier one goes:
        /// an app ended between leaves both. Returns the two files' paths; throws when one cannot be written, and the folder
        /// keeps its mark.
        /// </summary>
        public static string[] WriteCopy(string sessionFolder, string fileName, byte[] glb, string sidecar, IEnumerable<string> earlier,
                                         Action written = null)
        {
            if (string.IsNullOrEmpty(fileName)) throw new ArgumentException("no file name", nameof(fileName));
            if (glb == null) throw new ArgumentNullException(nameof(glb));
            MarkNotUploaded(sessionFolder);
            string glbPath = Path.Combine(sessionFolder, fileName);
            string jsonPath = Path.Combine(sessionFolder, Path.ChangeExtension(fileName, ".json"));
            string glbPart = glbPath + PartSuffix;
            string jsonPart = jsonPath + PartSuffix;
            try
            {
                File.WriteAllBytes(glbPart, glb);
                File.WriteAllText(jsonPart, sidecar ?? "");
                MoveIntoPlace(glbPart, glbPath);
                MoveIntoPlace(jsonPart, jsonPath);
            }
            finally
            {
                // Moved, neither is there; after a failure, what was written of them goes.
                if (File.Exists(glbPart)) File.Delete(glbPart);
                if (File.Exists(jsonPart)) File.Delete(jsonPart);
            }
            written?.Invoke();
            foreach (string path in earlier ?? Enumerable.Empty<string>())
            {
                if (path != glbPath && path != jsonPath && File.Exists(path)) File.Delete(path);
            }
            return new[] { glbPath, jsonPath };
        }

        /// <summary>The end of a copy's file while it is written (<see cref="WriteCopy"/>).</summary>
        private const string PartSuffix = ".part";

        private static void MoveIntoPlace(string part, string path)
        {
            if (File.Exists(path)) File.Replace(part, path, null);
            else File.Move(part, path);
        }

        /// <summary>
        /// Deletes <see cref="NotUploadedMarker"/> from <paramref name="sessionFolder"/> once an upload of its scan succeeded:
        /// the server has the scan, so the folder goes in time like any other. A folder without the marker is left as it is.
        /// </summary>
        public static void MarkUploaded(string sessionFolder)
        {
            if (string.IsNullOrEmpty(sessionFolder)) return;
            string marker = Path.Combine(sessionFolder, NotUploadedMarker);
            if (File.Exists(marker)) File.Delete(marker);
        }

        /// <summary>
        /// Puts <paramref name="sessionFolder"/> and every file in it out of a device backup (<paramref name="exclude"/>) once
        /// the server has its scan, or back in (<paramref name="include"/>) while it holds <see cref="NotUploadedMarker"/>:
        /// then the device holds the only copy, and a backup is the one other place it can be. Each file is set as well as
        /// the folder, since a file left out stays out in a folder put back. The sessions' root is left as it is: a folder
        /// left out of a backup takes everything in it along. DetectionPinner passes iOS's no-backup flag and its reset
        /// (UnityEngine.iOS.Device.SetNoBackupFlag and ResetNoBackupFlag); no other device backs the folder up.
        /// </summary>
        public static void SetBackup(string sessionFolder, Action<string> exclude, Action<string> include)
        {
            if (exclude == null) throw new ArgumentNullException(nameof(exclude));
            if (include == null) throw new ArgumentNullException(nameof(include));
            if (string.IsNullOrEmpty(sessionFolder) || !Directory.Exists(sessionFolder)) return;
            Action<string> set = IsNotUploaded(sessionFolder) ? include : exclude;
            set(sessionFolder);
            foreach (string file in Directory.EnumerateFiles(sessionFolder, "*", SearchOption.AllDirectories)) set(file);
        }

        /// <summary>True for a folder that a scan's session left: a plain session id, not hidden, not a local recording.</summary>
        private static bool IsScanSession(string name)
        {
            return ScanServer.IsFolderName(name) && !name.StartsWith(".", StringComparison.Ordinal) &&
                   !name.StartsWith(LocalRecordingPrefix, StringComparison.Ordinal);
        }

        /// <summary>True when <paramref name="folder"/> holds a model: a <c>.glb</c> file, as DetectionPinner's copy is.</summary>
        private static bool HoldsModel(DirectoryInfo folder)
        {
            return folder.EnumerateFiles().Any(f => string.Equals(f.Extension, ".glb", StringComparison.OrdinalIgnoreCase));
        }
    }
}
