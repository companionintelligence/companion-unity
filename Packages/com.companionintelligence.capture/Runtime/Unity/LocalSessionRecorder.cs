using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Companion.Capture
{
    /// Keeps a capture on the device, in the server's keyframe shape: `poses.jsonl` (one pose-only record per line,
    /// KeyframeRecord.ToPoseJson) and `session.json`, under Application.persistentDataPath/scan-sessions/<id>/. Used where
    /// a device gives no camera frames (PICO 4 Pro): the server's keyframe route needs an image, so nothing is uploaded.
    /// Pull a recording with `adb pull /sdcard/Android/data/<app id>/files/scan-sessions/`.
    public sealed class LocalSessionRecorder : IDisposable
    {
        private StreamWriter _poses;

        public string SessionId { get; private set; }
        public string Folder { get; private set; }
        public int Count { get; private set; }

        /// Opens a new local session; false (with a reason) when the folder cannot be written.
        public bool Begin(string device, out string error) =>
            Begin(device, Path.Combine(Application.persistentDataPath, "scan-sessions"), DateTime.UtcNow, out error);

        internal bool Begin(string device, string root, DateTime startUtc, out string error)
        {
            error = null;
            End(null);
            SessionId = "local-" + startUtc.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            Folder = Path.Combine(root, SessionId);
            // A quick restart or a clock change can repeat a second. A local recording is the only copy.
            if (Directory.Exists(Folder))
            {
                SessionId += "-" + Guid.NewGuid().ToString("N");
                Folder = Path.Combine(root, SessionId);
            }
            try
            {
                Directory.CreateDirectory(Folder);
                var poses = new FileStream(Path.Combine(Folder, "poses.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                _poses = new StreamWriter(poses, new UTF8Encoding(false));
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
            if (_poses == null) return;
            _poses.WriteLine(poseRecordJson);
            Count++;
            if (Count % 20 == 0) _poses.Flush();
        }

        /// Writes a file beside the poses (the scene data, scene.json).
        public void WriteFile(string name, string text)
        {
            if (Folder == null) return;
            File.WriteAllText(Path.Combine(Folder, name), text ?? "", new UTF8Encoding(false));
        }

        /// Closes the session and records when it ended.
        public void End(string device)
        {
            if (_poses == null) return;
            _poses.Flush();
            _poses.Dispose();
            _poses = null;
            WriteSessionJson(device, DateTime.UtcNow);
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
