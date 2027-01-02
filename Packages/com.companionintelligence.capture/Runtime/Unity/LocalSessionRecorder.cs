using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Companion.Capture
{
    /// Keeps a capture on the device, in the server's keyframe shape: `poses.jsonl` (one pose-only record per line,
    /// KeyframeRecord.ToPoseJson) and `session.json`, in a folder of its own in ScanFolders.Sessions. Used where
    /// a device gives no camera frames (PICO 4 Pro): the server's keyframe route needs an image, so nothing is uploaded.
    /// Pull a recording with `adb pull /sdcard/Android/data/<app id>/files/scan-sessions/`.
    public sealed class LocalSessionRecorder : IDisposable
    {
        private StreamWriter _poses;

        public string SessionId { get; private set; }
        public string Folder { get; private set; }
        public int Count { get; private set; }
        /// Why the recording is not whole: the first write that failed since Begin, as on a full disk. Null while none has. No
        /// failed write is thrown: what it stopped, Stop or a withdrawal, would never end.
        public string Problem { get; private set; }

        /// Opens a new local session; false (with a reason) when the folder cannot be written.
        public bool Begin(string device, out string error) => Begin(device, DateTime.UtcNow, out error);

        internal bool Begin(string device, DateTime startedUtc, out string error)
        {
            error = null;
            End(null);
            Problem = null;
            string name = "local-" + startedUtc.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            SessionId = name;
            Folder = ScanCapture.SessionFolder(SessionId);
            // A quick restart, or a clock set back, gives a second that already has a recording, and that recording is the
            // only copy: this one gets a folder of its own.
            for (int n = 2; Directory.Exists(Folder); n++)
            {
                SessionId = name + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Folder = ScanCapture.SessionFolder(SessionId);
            }
            try
            {
                Directory.CreateDirectory(Folder);
                // CreateNew: a recording that is there is never opened over.
                _poses = new StreamWriter(new FileStream(Path.Combine(Folder, "poses.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                    new UTF8Encoding(false));
                Count = 0;
                WriteSessionJson(device, null);
                return true;
            }
            catch (Exception e)
            {
                error = "the recording could not be opened in " + Folder + ": " + e.Message;
                _poses?.Dispose();
                _poses = null;
                return false;
            }
        }

        public void Append(string poseRecordJson)
        {
            if (_poses == null || Problem != null) return;
            try
            {
                _poses.WriteLine(poseRecordJson);
                Count++;
                if (Count % 20 == 0) _poses.Flush();
            }
            catch (Exception e)
            {
                Problem = e.Message;
            }
        }

        /// Writes a file beside the poses (the scene data, scene.json).
        public void WriteFile(string name, string text)
        {
            if (Folder == null) return;
            File.WriteAllText(Path.Combine(Folder, name), text ?? "", new UTF8Encoding(false));
        }

        /// Closes the session and records when it ended. The poses' file is closed whatever becomes of its last lines.
        public void End(string device)
        {
            StreamWriter poses = _poses;
            if (poses == null) return;
            _poses = null;
            try
            {
                poses.Dispose();
                WriteSessionJson(device, DateTime.UtcNow);
            }
            catch (Exception e)
            {
                Problem = Problem ?? e.Message;
            }
        }

        private void WriteSessionJson(string device, DateTime? finalizedAt)
        {
            var sb = new StringBuilder();
            sb.Append("{\"sessionId\":").Append(JsonText.Quote(SessionId));
            sb.Append(",\"device\":").Append(JsonText.Quote(device ?? ""));
            sb.Append(",\"poseCount\":").Append(Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(",\"frames\":false");
            sb.Append(",\"note\":").Append(JsonText.Quote("poses only: this device gives an app no camera frames"));
            if (finalizedAt.HasValue)
            {
                sb.Append(",\"finalizedAt\":").Append(JsonText.Quote(finalizedAt.Value.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));
            }
            sb.Append('}');
            File.WriteAllText(Path.Combine(Folder, "session.json"), sb.ToString(), new UTF8Encoding(false));
        }

        public void Dispose()
        {
            End(null);
        }
    }
}
