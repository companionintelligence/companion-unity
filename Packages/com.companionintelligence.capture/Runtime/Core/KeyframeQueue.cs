using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Companion.Capture
{
    /// One keyframe waiting on the device for the Scan server: where KeyframeQueue keeps it.
    public sealed class QueuedKeyframe
    {
        internal QueuedKeyframe(string server, string sessionId, int index, string folder, long bytes, bool hasDepth)
        {
            Server = server;
            SessionId = sessionId;
            Index = index;
            Folder = folder;
            Bytes = bytes;
            HasDepth = hasDepth;
        }

        /// The server its session is on (ScanServerClient.Address).
        public string Server { get; }
        public string SessionId { get; }
        /// Its index in the session, as its meta JSON says.
        public int Index { get; }
        /// Its files' size on the device, bytes.
        public long Bytes { get; }
        /// Whether a depth map goes with it.
        public bool HasDepth { get; }
        internal string Folder { get; }
    }

    /// One session that has keyframes waiting on the device.
    public sealed class QueuedSession
    {
        internal QueuedSession(string server, string sessionId, int count)
        {
            Server = server;
            SessionId = sessionId;
            Count = count;
        }

        public string Server { get; }
        public string SessionId { get; }
        /// How many of its keyframes wait.
        public int Count { get; }
    }

    /// Keyframes whose upload failed, kept on the device until the Scan server takes them, so a scan that loses the
    /// server for a while loses no frames. Each keyframe is three files: its JPEG, its meta JSON and, when it has one, its
    /// depth map's PNG, exactly as they would have gone up. There is a folder per session, named from its server and its
    /// id, with a session.json that says which. They are sent again oldest first (by index), and the server takes a
    /// session's keyframes in any order. Nothing is held in memory, so the queue is the same after a pause or a relaunch.
    ///
    /// The queue is bounded by MaxFrames and MaxBytes across all sessions, except that the frames of a server set aside
    /// (SetAside) take none of another server's room. A keyframe that would go over them is refused, and the caller drops
    /// it. A keyframe's meta is written last, through a temporary name, so a keyframe cut off while
    /// it was being written is never listed: its stray files are deleted when the session is next listed.
    ///
    /// Engine-free: ScanCapture keeps it where ScanFolders says, in a folder excluded from iCloud backup on iOS (the
    /// folderMade callback). Main thread only.
    public sealed class KeyframeQueue
    {
        /// The queue's folder under the app's data folder.
        public const string FolderName = "scan-queue";
        /// The most keyframes kept, across sessions: about half an hour of a walk with the server out of reach. A capture
        /// pauses UploadPolicy.FailurePauseSeconds after each failed keyframe. A server set aside (SetAside) takes none of
        /// another's room, so the queue holds more than this while one is.
        public const int DefaultMaxFrames = 300;
        /// The most bytes kept, across sessions, a server set aside apart as above. A keyframe is 100 to 400 KB.
        public const long DefaultMaxBytes = 128L * 1024 * 1024;

        private const string SessionFile = "session.json";
        private const string MetaExtension = ".json";
        private const string ImageExtension = ".jpg";
        private const string DepthExtension = ".png";
        private const string PartExtension = ".part";
        /// The longest a session folder's name may carry of the session id.
        private const int MaxIdInName = 48;

        private readonly Action<string> _folderMade;

        /// A queue kept in <paramref name="folder"/>, which is made when the first keyframe is kept. <paramref name="folderMade"/>
        /// is called with the queue's folder each time a session's folder is made in it (ScanCapture excludes the queue's
        /// folder from iCloud backup there).
        public KeyframeQueue(string folder, int maxFrames = DefaultMaxFrames, long maxBytes = DefaultMaxBytes, Action<string> folderMade = null)
        {
            if (string.IsNullOrEmpty(folder)) throw new ArgumentException("the queue needs a folder", nameof(folder));
            if (maxFrames <= 0) throw new ArgumentOutOfRangeException(nameof(maxFrames));
            if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            Folder = folder;
            MaxFrames = maxFrames;
            MaxBytes = maxBytes;
            _folderMade = folderMade;
        }

        public string Folder { get; }
        public int MaxFrames { get; }
        public long MaxBytes { get; }

        /// Says of a server's address that its kept keyframes wait for more than the next send, as those of a server the
        /// person withdrew from do (ScanCapture.SendingAllowed): they do not count against another server's room. Null:
        /// every server's count.
        public Func<string, bool> SetAside { get; set; }

        /// Whether a keyframe whose upload failed with <paramref name="status"/> and <paramref name="body"/> is kept to be
        /// sent again: after no answer (the device offline, the server out of reach, an upload cut off), an answer that means
        /// "later" (a 5xx, 408 or 429), a sign-in the server asks for (401, 403), which the person can give, and any answer
        /// that is not the Scan server's own, since something else at its address says nothing of the keyframe. Only the
        /// server's own refusal of the keyframe itself drops it (ScanServer.RefusesUpload: the session is gone, or it is too
        /// large), as sending it again would only repeat that. Another's "too large" is looked into first
        /// (ScanServer.TooLarge).
        public static bool Keeps(long status, string body) => !ScanServer.RefusesUpload(status, body);

        /// Keeps keyframe <paramref name="index"/> of <paramref name="sessionId"/> on <paramref name="server"/>, in place of
        /// one kept before with that index. False, with <paramref name="why"/>, when the queue is full or the device could
        /// not write it; nothing of it is kept then.
        public bool TryAdd(string server, string sessionId, int index, byte[] jpeg, string metaJson, byte[] depthPng, out string why)
        {
            why = null;
            if (string.IsNullOrEmpty(server) || string.IsNullOrEmpty(sessionId))
            {
                why = "a queued keyframe needs its session and its server";
                return false;
            }
            if (index < 0 || jpeg == null || jpeg.Length == 0 || metaJson == null)
            {
                why = "a queued keyframe needs an index, a JPEG and its meta";
                return false;
            }

            byte[] meta = Encoding.UTF8.GetBytes(metaJson);
            long bytes = jpeg.Length + meta.Length + (depthPng != null ? depthPng.Length : 0);
            string folder = SessionFolder(server, sessionId);
            int count = 0;
            long total = 0;
            foreach (QueuedSession session in Sessions())
            {
                if (session.Server != server && SetAside != null && SetAside(session.Server)) continue;
                foreach (QueuedKeyframe kept in Keyframes(session.Server, session.SessionId))
                {
                    if (kept.Server == server && kept.SessionId == sessionId && kept.Index == index) continue; // replaced
                    count++;
                    total += kept.Bytes;
                }
            }
            if (count + 1 > MaxFrames)
            {
                why = "the device already keeps " + count + " keyframes for the server, the most it keeps";
                return false;
            }
            if (total + bytes > MaxBytes)
            {
                why = "the device already keeps " + Megabytes(total) + " of keyframes for the server, and " + Megabytes(MaxBytes) +
                      " is the most it keeps";
                return false;
            }

            string name = Name(index);
            string image = Path.Combine(folder, name + ImageExtension);
            string depth = Path.Combine(folder, name + DepthExtension);
            string metaFile = Path.Combine(folder, name + MetaExtension);
            try
            {
                MakeSessionFolder(folder, server, sessionId);
                // The meta goes first out and last in: a keyframe is listed only once its meta is there, so it is never
                // listed half written.
                Delete(metaFile);
                WriteWhole(image, jpeg);
                if (depthPng != null) WriteWhole(depth, depthPng);
                else Delete(depth);
                WriteWhole(metaFile, meta);
                return true;
            }
            catch (Exception e)
            {
                Delete(metaFile);
                Delete(image);
                Delete(depth);
                why = "the device could not keep the keyframe: " + e.Message;
                return false;
            }
        }

        /// The keyframes of <paramref name="sessionId"/> on <paramref name="server"/> that wait, by index. Stray files of a
        /// keyframe cut off while it was being kept are deleted.
        public List<QueuedKeyframe> Keyframes(string server, string sessionId)
        {
            var keyframes = new List<QueuedKeyframe>();
            if (string.IsNullOrEmpty(server) || string.IsNullOrEmpty(sessionId)) return keyframes;
            string folder = SessionFolder(server, sessionId);
            if (!Directory.Exists(folder)) return keyframes;
            try
            {
                foreach (string part in Directory.GetFiles(folder, "*" + PartExtension)) Delete(part);
                var indices = new HashSet<int>();
                foreach (string file in Directory.GetFiles(folder))
                {
                    string fileName = Path.GetFileName(file);
                    if (fileName == SessionFile) continue;
                    if (TryIndex(fileName, out int index)) indices.Add(index);
                    else Delete(file);
                }
                foreach (int index in indices)
                {
                    string name = Name(index);
                    var meta = new FileInfo(Path.Combine(folder, name + MetaExtension));
                    var image = new FileInfo(Path.Combine(folder, name + ImageExtension));
                    var depth = new FileInfo(Path.Combine(folder, name + DepthExtension));
                    if (!meta.Exists || !image.Exists)
                    {
                        // Cut off while it was being kept: what there is of it goes.
                        Delete(meta.FullName);
                        Delete(image.FullName);
                        Delete(depth.FullName);
                        continue;
                    }
                    keyframes.Add(new QueuedKeyframe(server, sessionId, index, folder,
                                                     meta.Length + image.Length + (depth.Exists ? depth.Length : 0), depth.Exists));
                }
            }
            catch (Exception)
            {
                // A folder that cannot be read keeps nothing that can be sent.
                return new List<QueuedKeyframe>();
            }
            keyframes.Sort((a, b) => a.Index.CompareTo(b.Index));
            return keyframes;
        }

        /// Read-only capacity check. A photo may already be on disk when the pending counter still says zero.
        /// Do not run Keyframes' housekeeping here or reclaim a slot whose folder cannot be checked.
        public bool HasFrameFiles(string server, string sessionId)
        {
            try
            {
                foreach (string _ in Directory.EnumerateFiles(SessionFolder(server, sessionId), "*" + ImageExtension))
                    return true;
                return false;
            }
            catch (DirectoryNotFoundException) { return false; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        /// How many keyframes of <paramref name="sessionId"/> on <paramref name="server"/> wait.
        public int Count(string server, string sessionId) => Keyframes(server, sessionId).Count;

        /// How many keyframes wait, across sessions.
        public int Count()
        {
            int count = 0;
            foreach (QueuedSession session in Sessions()) count += session.Count;
            return count;
        }

        /// The bytes the waiting keyframes take, across sessions.
        public long Bytes()
        {
            long total = 0;
            foreach (QueuedSession session in Sessions())
            {
                foreach (QueuedKeyframe keyframe in Keyframes(session.Server, session.SessionId)) total += keyframe.Bytes;
            }
            return total;
        }

        /// Reads a waiting keyframe's files back: its JPEG, its meta and its depth map (null without one). False, with
        /// <paramref name="why"/>, when they cannot be read.
        public bool TryRead(QueuedKeyframe keyframe, out byte[] jpeg, out string metaJson, out byte[] depthPng, out string why)
        {
            jpeg = null;
            metaJson = null;
            depthPng = null;
            why = null;
            if (keyframe == null)
            {
                why = "no keyframe";
                return false;
            }
            string name = Name(keyframe.Index);
            try
            {
                jpeg = File.ReadAllBytes(Path.Combine(keyframe.Folder, name + ImageExtension));
                metaJson = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(keyframe.Folder, name + MetaExtension)));
                string depth = Path.Combine(keyframe.Folder, name + DepthExtension);
                if (File.Exists(depth)) depthPng = File.ReadAllBytes(depth);
                return true;
            }
            catch (Exception e)
            {
                jpeg = null;
                metaJson = null;
                depthPng = null;
                why = "its files could not be read: " + e.Message;
                return false;
            }
        }

        /// Forgets a keyframe once the server has it (or never will). The session's folder goes with its last keyframe.
        /// True when it was kept.
        public bool Remove(QueuedKeyframe keyframe)
        {
            if (keyframe == null) return false;
            string name = Name(keyframe.Index);
            string meta = Path.Combine(keyframe.Folder, name + MetaExtension);
            bool kept = File.Exists(meta);
            Delete(meta);
            Delete(Path.Combine(keyframe.Folder, name + ImageExtension));
            Delete(Path.Combine(keyframe.Folder, name + DepthExtension));
            if (Keyframes(keyframe.Server, keyframe.SessionId).Count == 0) DeleteFolder(keyframe.Folder);
            return kept;
        }

        /// Forgets every keyframe of <paramref name="sessionId"/> on <paramref name="server"/> (withdrawn, finalized without
        /// them, or gone from the server). Returns how many there were.
        public int RemoveSession(string server, string sessionId)
        {
            if (string.IsNullOrEmpty(server) || string.IsNullOrEmpty(sessionId)) return 0;
            int count = Count(server, sessionId);
            DeleteFolder(SessionFolder(server, sessionId));
            return count;
        }

        /// Confirms deletion for an explicit device cleanup. A count from RemoveSession says how many
        /// keyframes were present, even when a locked folder prevented their removal.
        public bool TryRemoveSession(string server, string sessionId)
        {
            if (string.IsNullOrEmpty(server) || string.IsNullOrEmpty(sessionId)) return false;
            string folder = SessionFolder(server, sessionId);
            try
            {
                Directory.Delete(folder, true);
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                // A finalize-only scan may never have had a queue folder. A conflicting file is a failure.
                return !File.Exists(folder);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// The sessions that have keyframes waiting. A folder that does not say whose it is, or holds none, is deleted.
        public List<QueuedSession> Sessions()
        {
            var sessions = new List<QueuedSession>();
            if (!Directory.Exists(Folder)) return sessions;
            string[] folders;
            try
            {
                folders = Directory.GetDirectories(Folder);
            }
            catch (Exception)
            {
                return sessions;
            }
            Array.Sort(folders, StringComparer.Ordinal);
            foreach (string folder in folders)
            {
                if (!TryReadSession(folder, out string server, out string sessionId) ||
                    Path.GetFileName(SessionFolder(server, sessionId)) != Path.GetFileName(folder))
                {
                    DeleteFolder(folder);
                    continue;
                }
                int count = Keyframes(server, sessionId).Count;
                if (count == 0)
                {
                    DeleteFolder(folder);
                    continue;
                }
                sessions.Add(new QueuedSession(server, sessionId, count));
            }
            return sessions;
        }

        /// Forgets the keyframes of every session <paramref name="keep"/> (server, session id) says no to: sessions nothing
        /// is pending for any more. Returns how many keyframes went.
        public int RemoveSessionsExcept(Func<string, string, bool> keep)
        {
            if (keep == null) throw new ArgumentNullException(nameof(keep));
            int removed = 0;
            foreach (QueuedSession session in Sessions())
            {
                if (keep(session.Server, session.SessionId)) continue;
                removed += RemoveSession(session.Server, session.SessionId);
            }
            return removed;
        }

        /// The folder of one session: a hash of its server and id, so two servers' sessions of the same id stay apart,
        /// then the id's own letters, digits and dashes, so a person reading the folder sees whose it is. Nothing in the id
        /// can lead out of the queue's folder.
        private string SessionFolder(string server, string sessionId)
        {
            var name = new StringBuilder(64);
            name.Append(Fnv1a(server + "\n" + sessionId).ToString("x8", CultureInfo.InvariantCulture)).Append('-');
            int kept = 0;
            foreach (char c in sessionId)
            {
                if (kept >= MaxIdInName) break;
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_')
                {
                    name.Append(c);
                    kept++;
                }
            }
            return Path.Combine(Folder, name.ToString());
        }

        /// Makes a session's folder, and the queue's when it is not there yet, with the session.json that says whose it is.
        private void MakeSessionFolder(string folder, string server, string sessionId)
        {
            string session = Path.Combine(folder, SessionFile);
            if (File.Exists(session)) return;
            Directory.CreateDirectory(folder);
            var json = new StringBuilder(128);
            json.Append("{\"server\":");
            JsonText.AppendString(json, server);
            json.Append(",\"sessionId\":");
            JsonText.AppendString(json, sessionId);
            json.Append('}');
            WriteWhole(session, Encoding.UTF8.GetBytes(json.ToString()));
            // The queue's folder, whatever made it: what is set on it covers the folders and files in it.
            _folderMade?.Invoke(Folder);
        }

        private static bool TryReadSession(string folder, out string server, out string sessionId)
        {
            server = null;
            sessionId = null;
            try
            {
                string text = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, SessionFile)));
                if (!JsonText.TryParse(text, out object parsed, out _) || !(parsed is Dictionary<string, object> session)) return false;
                server = session.TryGetValue("server", out object s) ? s as string : null;
                sessionId = session.TryGetValue("sessionId", out object id) ? id as string : null;
                return !string.IsNullOrEmpty(server) && !string.IsNullOrEmpty(sessionId);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// A keyframe's file name without its extension: its index, five digits wide (a session holds at most 2000).
        private static string Name(int index) => index.ToString("D5", CultureInfo.InvariantCulture);

        private static bool TryIndex(string fileName, out int index)
        {
            index = -1;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            if (extension != MetaExtension && extension != ImageExtension && extension != DepthExtension) return false;
            if (stem.Length != 5) return false;
            foreach (char c in stem)
            {
                if (c < '0' || c > '9') return false;
            }
            return int.TryParse(stem, NumberStyles.None, CultureInfo.InvariantCulture, out index);
        }

        /// Writes a file whole or not at all: to a temporary name, then moved into place.
        private static void WriteWhole(string path, byte[] bytes)
        {
            string part = path + PartExtension;
            File.WriteAllBytes(part, bytes);
            if (File.Exists(path)) File.Delete(path);
            File.Move(part, path);
        }

        private static void Delete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
                // Listed again next time, and deleted then.
            }
        }

        private static void DeleteFolder(string folder)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
            catch (Exception)
            {
                // Listed again next time, and deleted then.
            }
        }

        private static string Megabytes(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.InvariantCulture) + " MB";

        /// FNV-1a, 32 bits, of the text's UTF-8 bytes: a stable name, not a secret.
        private static uint Fnv1a(string text)
        {
            uint hash = 2166136261;
            foreach (byte b in Encoding.UTF8.GetBytes(text ?? ""))
            {
                hash ^= b;
                hash *= 16777619;
            }
            return hash;
        }
    }
}
