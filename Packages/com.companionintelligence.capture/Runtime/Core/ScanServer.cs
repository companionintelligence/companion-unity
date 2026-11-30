using System;

namespace Companion.Capture
{
    /// The Scan server's capture-session contract (Companion-Scan server/main.ts), without the transport:
    ///
    /// | Call | Body | Reply |
    /// |---|---|---|
    /// | `POST /sessions` | none | `201` with the session record, whose `sessionId` the client keeps |
    /// | `POST /sessions/:id/keyframes` | multipart `image` (JPEG file) and `meta` (JSON text), and on a Quest the `depth` file (16-bit PNG) that `meta.depth` describes | `{ ok, index }`, plus `depth` or `depthDropped` |
    /// | `POST /sessions/:id/finalize` | JSON `{}` | the session record, with `finalizedAt` and `keyframeCount` |
    /// | `DELETE /sessions/:id` | none | removes that session's frames; `404` once gone |
    /// | `GET /sessions` | none | every session record (the macOS viewer's list) |
    /// | `GET /sessions/:id/keyframes/kf-NNNNN.jpg` | none | one keyframe JPEG |
    /// | `POST /upload-scan` | multipart `file` (the scan GLB) and `metadata` (the sidecar JSON) | `{ filename, size, job }` |
    /// | `DELETE /scans/:filename` | none | removes the scan, its sidecar and the sessions only it names |
    ///
    /// A scan reaches the Spatial Editor as a GLB and its sidecar through `/upload-scan`; finalize then names that GLB
    /// (`glbFilename`) with the counts, as the web client's stream does.
    ///
    /// With sign-in on, every route sits behind the Companion session guard: send the session token as
    /// `Authorization: Bearer`. The address itself comes from Companion Core's ServiceEndpoints (CompanionService.ScanServer),
    /// whose cleartext policy keeps a release build on HTTPS.
    public static class ScanServer
    {
        /// The server refuses an index at or past this (server/main.ts, MAX_KEYFRAMES_PER_SESSION).
        public const int MaxKeyframesPerSession = 2000;

        /// The server refuses a scan GLB above this (server/main.ts, UPLOAD_MAX_SCAN_BYTES: 300 MB).
        public const long MaxScanBytes = 300L * 1024 * 1024;

        public const string SessionsPath = "/sessions";
        public const string UploadScanPath = "/upload-scan";
        /// <summary>
        /// `GET /health`: `{ status, model, modelReady, mode, engineLoadState, uptimeMs, … }`. Open on every install (never
        /// behind the sign-in guard) and cheap, so the app reads it to show whether the server is reachable.
        /// </summary>
        public const string HealthPath = "/health";

        /// The path that deletes one uploaded scan (`DELETE /scans/:filename`).
        public static string ScanPath(string filename)
        {
            if (string.IsNullOrEmpty(filename)) throw new ArgumentException("a scan file name is required", nameof(filename));
            return "/scans/" + Uri.EscapeDataString(filename);
        }

        /// The finalize body: `{}` as before, or the uploaded GLB's name with the export's counts, as the web stream sends them.
        public static string FinalizeJson(string glbFilename, int? detectionCount, int? poseCount)
        {
            var sb = new System.Text.StringBuilder(96);
            sb.Append('{');
            bool first = true;
            if (!string.IsNullOrEmpty(glbFilename))
            {
                sb.Append("\"glbFilename\":");
                JsonText.AppendString(sb, glbFilename);
                first = false;
            }
            if (detectionCount.HasValue)
            {
                if (!first) sb.Append(',');
                sb.Append("\"detectionCount\":").Append(detectionCount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                first = false;
            }
            if (poseCount.HasValue)
            {
                if (!first) sb.Append(',');
                sb.Append("\"poseCount\":").Append(poseCount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            sb.Append('}');
            return sb.ToString();
        }

        /// The stored file name of an `/upload-scan` reply; false when the reply has none (the wrong server, or a failure page).
        public static bool TryParseUploadReply(string replyJson, out string filename)
        {
            if (JsonText.TryGetString(replyJson, "filename", out filename) && filename.Length > 0 && filename.EndsWith(".glb", StringComparison.Ordinal))
            {
                return true;
            }
            filename = null;
            return false;
        }

        public static string SessionPath(string sessionId)
        {
            return SessionsPath + "/" + Escape(sessionId);
        }

        public static string KeyframesPath(string sessionId)
        {
            return SessionPath(sessionId) + "/keyframes";
        }

        public static string FinalizePath(string sessionId)
        {
            return SessionPath(sessionId) + "/finalize";
        }

        /// The path of one keyframe JPEG, `kf-NNNNN.jpg` as the server names it.
        public static string KeyframeImagePath(string sessionId, int index)
        {
            if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
            return KeyframesPath(sessionId) + "/" + KeyframeFileName(index);
        }

        /// The file name the server gives keyframe `index`: kf- and five digits.
        public static string KeyframeFileName(int index)
        {
            return "kf-" + index.ToString("D5", System.Globalization.CultureInfo.InvariantCulture) + ".jpg";
        }

        /// The multipart file name the web client sends for keyframe `index` (`kf-<index>.jpg`).
        public static string UploadFileName(int index)
        {
            return "kf-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".jpg";
        }

        /// The multipart file name of keyframe `index`'s depth map. The server names the file it keeps itself
        /// (`kf-NNNNN.sensor-depth.png`); this one only says what the part is.
        public static string DepthUploadFileName(int index)
        {
            return "kf-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".depth.png";
        }

        /// True when a session id can name the session's folder on the device as it is: no separator, no "." or "..",
        /// no character a file name cannot hold. The id is the server's, and the folder is deleted when consent is withdrawn.
        public static bool IsFolderName(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId) || sessionId == "." || sessionId == ".." || sessionId.Trim() != sessionId) return false;
            foreach (char c in sessionId)
            {
                if (c == '/' || c == '\\' || c == ':' || c < ' ' || c == '"' || c == '<' || c == '>' || c == '|' || c == '?' || c == '*') return false;
            }
            return true;
        }

        /// The `sessionId` of a POST /sessions reply; false when the reply is not an object with a non-empty one.
        public static bool TryParseSessionId(string replyJson, out string sessionId)
        {
            if (JsonText.TryGetString(replyJson, "sessionId", out sessionId) && sessionId.Length > 0) return true;
            sessionId = null;
            return false;
        }

        private static string Escape(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId)) throw new ArgumentException("a session id is required", nameof(sessionId));
            return Uri.EscapeDataString(sessionId);
        }
    }
}
