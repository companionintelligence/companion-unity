using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Companion.Capture
{
    /// The Scan server's capture-session contract (Companion-Scan server/main.ts), without the transport:
    ///
    /// | Call | Body | Reply |
    /// |---|---|---|
    /// | `POST /sessions` | none | `201` with the session record, whose `sessionId` the client keeps |
    /// | `POST /sessions/:id/keyframes` | multipart `image` (JPEG file) and `meta` (JSON text), and from a Quest 3, an Aura or an iPhone with LiDAR the `depth` file (16-bit PNG) that `meta.depth` describes | `{ ok, index }`, plus `depth` or `depthDropped` |
    /// | `POST /sessions/:id/finalize` | JSON `{}` | the session record, with `finalizedAt` and `keyframeCount` |
    /// | `DELETE /sessions/:id`, `?withScans=1` for a withdrawal | none | removes that session's frames, and with `withScans` every scan made from it; `202` while a job still uses them, `404` once gone |
    /// | `GET /sessions` | none | every session record (the macOS viewer's list) |
    /// | `GET /sessions/:id` | none | one session record, with `keyframeIndices`: the frames it holds |
    /// | `GET /sessions/:id/keyframes/kf-NNNNN.jpg` | none | one keyframe JPEG |
    /// | `POST /upload-scan` | multipart `file` (the scan GLB) and `metadata` (the sidecar JSON), named by an `Idempotency-Key` header | `{ filename, size, job }` |
    /// | `DELETE /scans/:filename` | none | removes the scan, its sidecar and the sessions only it names; `202` while a job still uses it, `404` once gone |
    /// | `GET /authenticate/status` | none | `{ enabled }`: whether sign-in is on (open) |
    /// | `GET /authenticate/whoami` | none | who the bearer token signs in, or `401` |
    /// | `GET /projects` | none | the Places, most recently changed first: `[{ projectId, name, … }]` |
    /// | `GET /worlds/:slug/scans/:scanId/geo-pose` | none | where a scan is on Earth: `{ pose, poseProblem, … }`, or `404` |
    ///
    /// Companion-Scan keeps these calls as data in tests/fixtures/scan-contract, which tools/sync-scan-contract.sh copies
    /// to Tests/Fixtures~/scan-contract; Tests/Editor/ScanContractTests.cs builds each request here against it. The last
    /// two are not in the contract's fixtures yet (contract version 1): they are written to Companion-Scan's server/main.ts
    /// (`GET /projects`, projectWorldSlug) and server/world/scan_geo_routes.ts, and tested in Tests/Editor/ScanPlaceTests.cs.
    /// A scan's Place goes in its sidecar's `projectId`, which the contract has.
    ///
    /// A scan reaches the Spatial Editor as a GLB and its sidecar through `/upload-scan`; finalize then names that GLB
    /// (`glbFilename`) with the counts, as the web client's stream does.
    ///
    /// With sign-in on, every route sits behind the Companion session guard: send the session token as
    /// `Authorization: Bearer`. The address itself comes from Companion Core's ServiceEndpoints (CompanionService.ScanServer),
    /// whose cleartext policy keeps a release build on HTTPS.
    public static class ScanServer
    {
        /// The version of the Scan contract (the fixtures' README) this code is written to.
        public const int ContractVersion = 1;

        /// The server refuses an index at or past this (server/main.ts, MAX_KEYFRAMES_PER_SESSION).
        public const int MaxKeyframesPerSession = 2000;

        /// The server refuses an `/upload-scan` body above this many bytes (server/main.ts, UPLOAD_MAX_SCAN_BYTES): the GLB,
        /// the sidecar and the form around them together.
        public const long UploadMaxBytes = 300_000_000L;

        /// What an upload leaves for its sidecar and the form: the server reads a sidecar up to 8,000,000 characters.
        public const long MetadataRoomBytes = 10_000_000L;

        /// The largest scan GLB the client sends: the server's cap less the sidecar's room.
        public const long MaxScanBytes = UploadMaxBytes - MetadataRoomBytes;

        public const string SessionsPath = "/sessions";
        public const string UploadScanPath = "/upload-scan";
        /// `GET /authenticate/status`: `{ enabled }`, open on every install.
        public const string SignInStatusPath = "/authenticate/status";
        /// `GET /authenticate/whoami`: `{ sub, email, name, via }` for the bearer token's account, 401 without a valid one.
        public const string WhoAmIPath = "/authenticate/whoami";

        /// The body of `POST /sessions`, as the web client sends it.
        public const string CreateSessionJson = "{}";

        /// The type a JSON body goes with (the contract's `request.headers`): the server answers 415 to a body that is not
        /// blank and is sent as anything else.
        public const string JsonContentType = "application/json";

        /// The query that asks `DELETE /sessions/:id` to delete every scan made from the session too (the contract's
        /// `request.query` in withdrawal.json).
        public const string WithScansQuery = "?withScans=1";

        /// The multipart parts: a keyframe's `image`, `meta` and `depth` (and /infer's `image`), and a scan's `file` and `metadata`.
        public const string ImagePart = "image";
        public const string MetaPart = "meta";
        public const string DepthPart = "depth";
        public const string ScanFilePart = "file";
        public const string ScanMetadataPart = "metadata";
        public const string JpegType = "image/jpeg";
        public const string PngType = "image/png";
        public const string GlbType = "model/gltf-binary";

        /// The header an upload is named by, so that the server answers a repeat of one it stored with that upload's reply
        /// and stores nothing (Companion-Scan server/scan_upload_replay.ts).
        public const string UploadKeyHeader = "Idempotency-Key";

        /// The key of one scan upload: its session id (`no-session` without a usable one), a colon, and the SHA-256 of the
        /// GLB in lowercase hex. Every attempt of one upload sends the same key; the server also hashes the bytes, so the
        /// same key with other bytes is another upload.
        public static string UploadKey(string sessionId, byte[] glb)
        {
            if (glb == null) throw new ArgumentNullException(nameof(glb));
            string session = IsKeyText(sessionId) ? sessionId : "no-session";
            byte[] hash;
            using (SHA256 sha = SHA256.Create()) hash = sha.ComputeHash(glb);
            var sb = new StringBuilder(session.Length + 1 + hash.Length * 2);
            sb.Append(session).Append(':');
            foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// Printable ASCII without spaces, and short enough that the whole key stays within the server's 200 characters
        /// (the contract's uploadKeyMaxChars): the server ignores a key of anything else.
        private static bool IsKeyText(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 128) return false;
            foreach (char c in text)
            {
                if (c < '!' || c > '~') return false;
            }
            return true;
        }

        /// <summary>
        /// `GET /health`: `{ status, model, modelReady, mode, engineLoadState, uptimeMs, … }`. Open on every install (never
        /// behind the sign-in guard) and cheap, so the app reads it to show whether the server is reachable.
        /// </summary>
        public const string HealthPath = "/health";

        /// `GET /projects`: the server's Places (Companion-Scan's Project records), the list the web scanner's Place picker
        /// shows, most recently changed first. Behind the sign-in guard, as the session routes are.
        public const string ProjectsPath = "/projects";

        /// The world a scan with no Place goes to (server/main.ts: `default`).
        public const string DefaultWorld = "default";

        /// <summary>
        /// The slug of the world the scans of Place <paramref name="projectId"/> go to: `project-` and its id, made safe as
        /// the server makes it (projectWorldSlug in Companion-Scan server/main.ts, safeSlug in server/scan_id.ts: lower case,
        /// every character but a-z, 0-9, _ and - made a -, runs of - made one, and a - at either end taken off). With no
        /// Place, <see cref="DefaultWorld"/>. A Place the server no longer knows has its scans in the default world too.
        /// </summary>
        public static string WorldSlug(string projectId)
        {
            if (string.IsNullOrEmpty(projectId)) return DefaultWorld;
            string raw = ("project-" + projectId).ToLowerInvariant();
            var sb = new StringBuilder(raw.Length);
            foreach (char c in raw)
            {
                char kept = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-' ? c : '-';
                if (kept == '-' && sb.Length > 0 && sb[sb.Length - 1] == '-') continue;
                sb.Append(kept);
            }
            string slug = sb.ToString().Trim('-');
            return slug.Length > 0 ? slug : DefaultWorld;
        }

        /// <summary>
        /// `GET /worlds/:slug/scans/:scanId/geo-pose`: where a scan of world <paramref name="worldSlug"/> is on Earth
        /// (Companion-Scan's server/world/scan_geo_routes.ts, which the map editor reads too). The scan is named by its id or
        /// by its file name, the `/upload-scan` reply's `filename`.
        /// </summary>
        public static string ScanGeoPosePath(string worldSlug, string scanId)
        {
            if (string.IsNullOrEmpty(worldSlug)) throw new ArgumentException("a world is required", nameof(worldSlug));
            if (string.IsNullOrEmpty(scanId)) throw new ArgumentException("a scan is required", nameof(scanId));
            return "/worlds/" + Uri.EscapeDataString(worldSlug) + "/scans/" + Uri.EscapeDataString(scanId) + "/geo-pose";
        }

        /// The Spatial Editor's page for a world, where a scan is put on the map (server/main.ts: `/editor?world=<slug>`).
        public static string EditorPath(string worldSlug)
        {
            return "/editor?world=" + Uri.EscapeDataString(string.IsNullOrEmpty(worldSlug) ? DefaultWorld : worldSlug);
        }

        /// <summary>
        /// The Places of a `GET /projects` reply, in its order; false when the reply is not a list. An entry without a
        /// `projectId`, or with one listed before, is passed over; one without a name is named by its id.
        /// </summary>
        public static bool TryParsePlaces(string replyJson, out List<ScanPlace> places)
        {
            places = null;
            if (!JsonText.TryParse(replyJson, out object parsed, out _) || !(parsed is List<object> list)) return false;
            places = new List<ScanPlace>(list.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (object entry in list)
            {
                if (!(entry is Dictionary<string, object> project)) continue;
                if (!project.TryGetValue("projectId", out object id) || !(id is string projectId) || projectId.Length == 0 || !seen.Add(projectId)) continue;
                project.TryGetValue("name", out object name);
                places.Add(new ScanPlace(projectId, name as string));
            }
            return true;
        }

        /// <summary>
        /// Where a `GET /worlds/:slug/scans/:scanId/geo-pose` reply puts the scan: its `pose` (latitude and longitude, the
        /// true heading or none, the accuracy, what it is read from, and whether the Place's georeference registers it), or
        /// no pose, with the reply's `poseProblem.message`. False when the reply is not the route's (neither), or its position
        /// is not one on Earth. A heading is given from 0 to under 360.
        /// </summary>
        public static bool TryParseScanGeoPose(string replyJson, out ScanGeoPose pose)
        {
            pose = null;
            if (!JsonText.TryParse(replyJson, out object parsed, out _) || !(parsed is Dictionary<string, object> reply)) return false;
            reply.TryGetValue("pose", out object poseValue);
            if (poseValue is Dictionary<string, object> at)
            {
                if (!(Finite(at, "lat") is double lat) || !(Finite(at, "lng") is double lng) || lat < -90 || lat > 90 || lng < -180 || lng > 180)
                {
                    return false;
                }
                double? heading = Finite(at, "headingDeg");
                if (heading.HasValue) heading = ((heading.Value % 360.0) + 360.0) % 360.0;
                double? accuracy = Finite(at, "accuracyM");
                if (accuracy.HasValue && accuracy.Value < 0) accuracy = null;
                at.TryGetValue("source", out object source);
                bool registered = at.TryGetValue("registered", out object r) && r is bool yes && yes;
                pose = ScanGeoPose.At(lat, lng, heading, accuracy, source as string, registered);
                return true;
            }
            if (poseValue != null) return false;
            if (!reply.TryGetValue("poseProblem", out object problemValue) || !(problemValue is Dictionary<string, object> problem)) return false;
            problem.TryGetValue("message", out object message);
            pose = ScanGeoPose.NotPlaced(message as string);
            return true;
        }

        /// A finite number at <paramref name="key"/>, or null.
        private static double? Finite(Dictionary<string, object> value, string key)
        {
            if (!value.TryGetValue(key, out object v) || !(v is double d) || double.IsNaN(d) || double.IsInfinity(d)) return null;
            return d;
        }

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

        /// The model and the vision engine's state (`loading`, `ready` or `failed`) of a `GET /health` reply; false when the
        /// reply is not the Scan server's health (no `status: "ok"`). A missing model or state reads as "".
        public static bool TryParseHealth(string replyJson, out string model, out string engineLoadState)
        {
            model = "";
            engineLoadState = "";
            if (!JsonText.TryParse(replyJson, out object parsed, out _) || !(parsed is Dictionary<string, object> health)) return false;
            if (!health.TryGetValue("status", out object status) || !"ok".Equals(status)) return false;
            if (health.TryGetValue("model", out object m) && m is string modelText) model = modelText;
            if (health.TryGetValue("engineLoadState", out object e) && e is string state) engineLoadState = state;
            return true;
        }

        /// Whether sign-in is on, from a `GET /authenticate/status` reply; false when the reply has no boolean `enabled`.
        public static bool TryParseSignInStatus(string replyJson, out bool enabled)
        {
            enabled = false;
            if (!JsonText.TryParse(replyJson, out object parsed, out _) || !(parsed is Dictionary<string, object> reply)) return false;
            if (!reply.TryGetValue("enabled", out object value) || !(value is bool on)) return false;
            enabled = on;
            return true;
        }

        /// The keyframe indices a `GET /sessions/:id` reply says the session holds, ascending and without repeats; false when
        /// it lists none (a server older than contract version 1). Anything in the list that is not an index is passed over.
        public static bool TryParseKeyframeIndices(string replyJson, out int[] indices)
        {
            indices = null;
            if (!JsonText.TryParse(replyJson, out object parsed, out _) || !(parsed is Dictionary<string, object> session)) return false;
            if (!session.TryGetValue("keyframeIndices", out object value) || !(value is List<object> list)) return false;
            var found = new SortedSet<int>();
            foreach (object item in list)
            {
                if (item is double d && d >= 0 && d < MaxKeyframesPerSession && Math.Floor(d) == d) found.Add((int)d);
            }
            indices = new int[found.Count];
            found.CopyTo(indices);
            return true;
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

        // Something other than the Scan server may answer at its address: its own web front while the API is down, a
        // network's sign-in page, a proxy while the server's app restarts, another machine that has the address now. So an
        // answer counts as the server's only in the shape the server gives it: the contract's replies, and an `error` in
        // JSON where it refuses.

        /// The error of the server's own 404 for a session it does not have.
        public const string SessionNotFoundError = "Session not found";

        /// Whether a `POST /sessions/:id/keyframes` reply says the server holds keyframe <paramref name="index"/>.
        public static bool IsKeyframeReply(string replyJson, int index)
        {
            return JsonText.TryParse(replyJson, out object parsed, out _) && parsed is Dictionary<string, object> reply &&
                   reply.TryGetValue("ok", out object ok) && ok is bool taken && taken &&
                   reply.TryGetValue("index", out object at) && at is double stored && stored == index;
        }

        /// Whether a reply is the record of <paramref name="sessionId"/> (`GET /sessions/:id`).
        public static bool IsSessionRecord(string replyJson, string sessionId)
        {
            return TryParseSessionId(replyJson, out string named) && named == sessionId;
        }

        /// Whether a `POST /sessions/:id/finalize` reply is that session's record, finalized.
        public static bool IsFinalizedRecord(string replyJson, string sessionId)
        {
            return IsSessionRecord(replyJson, sessionId) && JsonText.TryGetString(replyJson, "finalizedAt", out string at) && at.Length > 0;
        }

        /// Whether an answer is the server's own 404 for a session it does not have: deleted there, or never had.
        public static bool IsSessionNotFound(long status, string body)
        {
            return status == 404 && JsonText.TryGetString(body, "error", out string error) && error == SessionNotFoundError;
        }

        /// Whether an answer has an `error` in JSON, as each refusal and each failure of the server's own does.
        public static bool HasError(string body)
        {
            return JsonText.TryGetString(body, "error", out string error) && error.Length > 0;
        }

        /// Whether an answer is the server itself refusing the request, so that sending it again would only repeat that: a 4xx
        /// with an `error` in JSON, and of the 404s only SessionNotFoundError's (a server that does not know the route answers
        /// 404 too). Never 405, which the server does not answer, nor 421, its answer to being called by a host name it does
        /// not take: neither judges the request.
        public static bool IsOwnRefusal(long status, string body)
        {
            if (status < 400 || status >= 500 || status == 405 || status == 421) return false;
            if (status == 404) return IsSessionNotFound(status, body);
            return HasError(body);
        }

        /// Whether an upload's answer is the server's own refusal of what was sent, for good (IsOwnRefusal): not a sign-in it
        /// needs (401, 403), nor "later" (408, 429).
        public static bool RefusesUpload(long status, string body)
        {
            if (status == 401 || status == 403 || status == 408 || status == 429) return false;
            return IsOwnRefusal(status, body);
        }

        /// The status of an answer to a body larger than is taken. Without the server's own `error` (RefusesUpload) it may be
        /// a proxy's in front of the server, which would refuse the same body each time, or that of something else at its
        /// address. Only asking the server for the session tells the two apart, as ScanCapture does (AskAfterTooLarge).
        public const long TooLarge = 413;

        private static string Escape(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId)) throw new ArgumentException("a session id is required", nameof(sessionId));
            return Uri.EscapeDataString(sessionId);
        }
    }
}
