using System;

namespace Companion.Capture
{
    /// The Scan server's capture-session contract (Companion-Scan server/main.ts), without the transport:
    ///
    /// | Call | Body | Reply |
    /// |---|---|---|
    /// | `POST /sessions` | none | `201` with the session record, whose `sessionId` the client keeps |
    /// | `POST /sessions/:id/keyframes` | multipart `image` (JPEG file) and `meta` (JSON text) | `{ ok, index }` |
    /// | `POST /sessions/:id/finalize` | JSON `{}` | the session record, with `finalizedAt` and `keyframeCount` |
    /// | `DELETE /sessions/:id` | none | removes that session's frames; `404` once gone |
    /// | `GET /sessions` | none | every session record (the macOS viewer's list) |
    /// | `GET /sessions/:id/keyframes/kf-NNNNN.jpg` | none | one keyframe JPEG |
    ///
    /// With sign-in on, every route sits behind the Companion session guard: send the session token as
    /// `Authorization: Bearer`. The address itself comes from Companion Core's ServiceEndpoints (CompanionService.ScanServer),
    /// whose cleartext policy keeps a release build on HTTPS.
    public static class ScanServer
    {
        /// The server refuses an index at or past this (server/main.ts, MAX_KEYFRAMES_PER_SESSION).
        public const int MaxKeyframesPerSession = 2000;

        public const string SessionsPath = "/sessions";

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
