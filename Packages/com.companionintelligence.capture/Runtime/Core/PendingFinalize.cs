using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Companion.Capture
{
    /// How far a scan on the Scan server got before the app stopped running it, and so what is left to do for it.
    public enum PendingStage
    {
        /// Frames were going up. Left to do: finalize, naming no model (the walk's detections were kept in memory only).
        Recording,
        /// The walk had ended and the finisher was building or uploading the scan's model. Left to do: finalize, naming no
        /// model, since the stored name never came back.
        Finishing,
        /// Finalize was being sent, naming the model and its counts when there was one. Left to do: send it again.
        Finalizing,
    }

    /// One session the app opened on a Scan server and has not finalized: what a later launch needs to finalize it.
    public sealed class PendingFinalize
    {
        public string SessionId { get; set; }
        /// The server the session is on (ScanServerClient.Address). It is finalized there and nowhere else.
        public string Server { get; set; }
        public PendingStage Stage { get; set; }
        /// The stored model the finalize names; null for none.
        public string GlbFilename { get; set; }
        public int? DetectionCount { get; set; }
        public int? PoseCount { get; set; }
        /// When the session's state was last written (UTC).
        public DateTime SavedAtUtc { get; set; }
        /// Finalizes the server failed for it (TryAgain). One that got no answer, or a sign-in, is not counted.
        public int Attempts { get; set; }
        /// Keyframes of the session still waiting on the device to be sent (KeyframeQueue). Its finalize waits until they
        /// are sent: the server counts the keyframes it holds when it finalizes.
        public int QueuedFrames { get; set; }

        /// The finalize body, as ScanCapture sends it.
        public string FinalizeJson => ScanServer.FinalizeJson(GlbFilename, DetectionCount, PoseCount);
    }

    /// What one answer to a finalize means for a pending session.
    public enum PendingVerdict
    {
        /// Finalized.
        Done,
        /// The server has no such session (404): withdrawn, deleted, or a server that never had it.
        Gone,
        /// The server refuses the request itself (any other 4xx): sending it again cannot help.
        Refused,
        /// The server answered that the finalize failed for now (a 5xx, 408 or 429): it may go through later. Each one
        /// uses up a try (PendingFinalizeStore.MaxAttempts).
        TryAgain,
        /// The finalize was not judged: no answer (the server not reached: offline, or away from its network) or a sign-in
        /// it needs (401, 403). Kept as it is, without using up a try, until it is MaxAgeDays old.
        Waiting,
    }

    /// The sessions the app opened and has not finalized, kept as one JSON text in the settings store (PlayerPrefs on a
    /// device, through ScanCapture). A scan the app could not finalize (suspended, ended by the system, offline) is
    /// finalized at the next launch. The text is read and written whole at each call, so the store keeps no copy of it.
    public sealed class PendingFinalizeStore
    {
        /// The most sessions kept: past it, the one written longest ago is dropped.
        public const int MaxScans = 8;
        /// Finalizes the server may fail (TryAgain) before a session is given up. Launches away from the server, or before
        /// a sign-in, use up none.
        public const int MaxAttempts = 10;
        /// Days after its last write that a session is given up.
        public const int MaxAgeDays = 14;

        private readonly Func<string> _read;
        private readonly Action<string> _write;

        /// A store that reads its text from <paramref name="read"/> and writes it to <paramref name="write"/>, which gets
        /// the empty text when nothing is pending.
        public PendingFinalizeStore(Func<string> read, Action<string> write)
        {
            _read = read ?? throw new ArgumentNullException(nameof(read));
            _write = write ?? throw new ArgumentNullException(nameof(write));
        }

        /// Every pending session, the one written longest ago first.
        public List<PendingFinalize> All() => Parse(_read());

        /// The pending session <paramref name="sessionId"/>, or null.
        public PendingFinalize Find(string sessionId) => All().Find(s => s.SessionId == sessionId);

        /// Keeps <paramref name="scan"/> as the newest, in place of an earlier record of the same session. One without a
        /// session id or a server is not kept.
        public void Put(PendingFinalize scan)
        {
            if (scan == null || string.IsNullOrEmpty(scan.SessionId) || string.IsNullOrEmpty(scan.Server)) return;
            List<PendingFinalize> scans = All();
            scans.RemoveAll(s => s.SessionId == scan.SessionId);
            scans.Add(scan);
            if (scans.Count > MaxScans) scans.RemoveRange(0, scans.Count - MaxScans);
            Write(scans);
        }

        /// Forgets <paramref name="sessionId"/>; given <paramref name="server"/>, only its record on that server (another
        /// server's session can have the same id). True when it was pending.
        public bool Remove(string sessionId, string server = null)
        {
            List<PendingFinalize> scans = All();
            if (scans.RemoveAll(s => s.SessionId == sessionId && (server == null || s.Server == server)) == 0) return false;
            Write(scans);
            return true;
        }

        /// Notes that <paramref name="queued"/> keyframes of <paramref name="sessionId"/> on <paramref name="server"/> wait on
        /// the device. A change counts as a write of the session's state (SavedAtUtc moves to <paramref name="utcNow"/>), so
        /// a session whose keyframes still go up is not given up for its age. False when the session is not pending.
        public bool SetQueued(string sessionId, string server, int queued, DateTime utcNow)
        {
            List<PendingFinalize> scans = All();
            PendingFinalize scan = scans.Find(s => s.SessionId == sessionId && s.Server == server);
            if (scan == null) return false;
            queued = Math.Max(0, queued);
            if (scan.QueuedFrames == queued) return true;
            scan.QueuedFrames = queued;
            scan.SavedAtUtc = utcNow;
            Write(scans);
            return true;
        }

        /// Records the answer to a finalize of <paramref name="sessionId"/>. TryAgain keeps the session, one attempt more,
        /// until it has had MaxAttempts; Waiting keeps it as it is; any other verdict forgets it. True when it is kept.
        public bool Settle(string sessionId, PendingVerdict verdict)
        {
            List<PendingFinalize> scans = All();
            int at = scans.FindIndex(s => s.SessionId == sessionId);
            if (at < 0) return false;
            if (verdict == PendingVerdict.Waiting) return true;
            bool keep = verdict == PendingVerdict.TryAgain && scans[at].Attempts + 1 < MaxAttempts;
            if (keep) scans[at].Attempts++;
            else scans.RemoveAt(at);
            Write(scans);
            return keep;
        }

        /// Drops the sessions that are given up: last written more than MaxAgeDays before <paramref name="utcNow"/>, or
        /// tried MaxAttempts times. Returns them.
        public List<PendingFinalize> Prune(DateTime utcNow)
        {
            List<PendingFinalize> scans = All();
            List<PendingFinalize> dropped = scans.FindAll(s => s.Attempts >= MaxAttempts || (utcNow - s.SavedAtUtc).TotalDays > MaxAgeDays);
            if (dropped.Count == 0) return dropped;
            scans.RemoveAll(dropped.Contains);
            Write(scans);
            return dropped;
        }

        /// What an answer to a finalize means: a success is Done and 404 is Gone; no answer (status 0) and a sign-in (401,
        /// 403) are Waiting, since the server did not judge the finalize; any other failure is tried again when the keyframe
        /// upload's rule (UploadPolicy.IsRetryable) would try it again. ScanCapture retries at every launch (Configure), on
        /// another server (SetClient) and at a sign-in (RetryPendingNow, which the Scan app calls), so only an answer from
        /// the server may use up a try: a phone opened ten times away from the server's network must not give its scan up.
        public static PendingVerdict Verdict(bool ok, long status)
        {
            if (ok) return PendingVerdict.Done;
            if (status == 404) return PendingVerdict.Gone;
            if (status == 0 || status == 401 || status == 403) return PendingVerdict.Waiting;
            return UploadPolicy.IsRetryable(status) ? PendingVerdict.TryAgain : PendingVerdict.Refused;
        }

        private void Write(List<PendingFinalize> scans) => _write(scans.Count == 0 ? "" : ToJson(scans));

        /// The store's text: a JSON array with one object per session.
        public static string ToJson(IEnumerable<PendingFinalize> scans)
        {
            var sb = new StringBuilder(256);
            sb.Append('[');
            bool first = true;
            foreach (PendingFinalize scan in scans ?? Array.Empty<PendingFinalize>())
            {
                if (scan == null) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"sessionId\":");
                JsonText.AppendString(sb, scan.SessionId);
                sb.Append(",\"server\":");
                JsonText.AppendString(sb, scan.Server);
                sb.Append(",\"stage\":");
                JsonText.AppendString(sb, StageName(scan.Stage));
                if (!string.IsNullOrEmpty(scan.GlbFilename))
                {
                    sb.Append(",\"glbFilename\":");
                    JsonText.AppendString(sb, scan.GlbFilename);
                }
                if (scan.DetectionCount.HasValue) sb.Append(",\"detectionCount\":").Append(scan.DetectionCount.Value.ToString(CultureInfo.InvariantCulture));
                if (scan.PoseCount.HasValue) sb.Append(",\"poseCount\":").Append(scan.PoseCount.Value.ToString(CultureInfo.InvariantCulture));
                sb.Append(",\"savedAt\":");
                JsonText.AppendString(sb, Utc(scan.SavedAtUtc).ToString("o", CultureInfo.InvariantCulture));
                sb.Append(",\"attempts\":").Append(scan.Attempts.ToString(CultureInfo.InvariantCulture));
                if (scan.QueuedFrames > 0) sb.Append(",\"queued\":").Append(scan.QueuedFrames.ToString(CultureInfo.InvariantCulture));
                sb.Append('}');
            }
            sb.Append(']');
            return sb.ToString();
        }

        /// The sessions in <paramref name="json"/>, as ToJson writes them. Damaged text reads as none; an entry without a
        /// session id or a server is skipped, and an unknown stage reads as Recording (finalize, naming no model).
        public static List<PendingFinalize> Parse(string json)
        {
            var scans = new List<PendingFinalize>();
            if (string.IsNullOrWhiteSpace(json) || !JsonText.TryParse(json, out object parsed, out _) || !(parsed is List<object> items)) return scans;
            foreach (object item in items)
            {
                if (!(item is Dictionary<string, object> entry)) continue;
                string sessionId = Text(entry, "sessionId");
                string server = Text(entry, "server");
                if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(server)) continue;
                scans.RemoveAll(s => s.SessionId == sessionId);
                scans.Add(new PendingFinalize
                {
                    SessionId = sessionId,
                    Server = server,
                    Stage = StageFrom(Text(entry, "stage")),
                    GlbFilename = Text(entry, "glbFilename"),
                    DetectionCount = Count(entry, "detectionCount"),
                    PoseCount = Count(entry, "poseCount"),
                    SavedAtUtc = When(Text(entry, "savedAt")),
                    Attempts = Count(entry, "attempts") ?? 0,
                    QueuedFrames = Count(entry, "queued") ?? 0,
                });
            }
            return scans;
        }

        private static string StageName(PendingStage stage)
        {
            switch (stage)
            {
                case PendingStage.Finishing: return "finishing";
                case PendingStage.Finalizing: return "finalizing";
                default: return "recording";
            }
        }

        private static PendingStage StageFrom(string name)
        {
            switch (name)
            {
                case "finishing": return PendingStage.Finishing;
                case "finalizing": return PendingStage.Finalizing;
                default: return PendingStage.Recording;
            }
        }

        private static string Text(Dictionary<string, object> entry, string name) =>
            entry.TryGetValue(name, out object value) ? value as string : null;

        private static int? Count(Dictionary<string, object> entry, string name)
        {
            if (!entry.TryGetValue(name, out object value) || !(value is double number)) return null;
            if (double.IsNaN(number) || number < 0 || number > int.MaxValue) return null;
            return (int)number;
        }

        /// A savedAt time; DateTime.MinValue when it is missing or unreadable, so the next Prune gives the session up.
        private static DateTime When(string text) =>
            text != null && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime at)
                ? at
                : DateTime.MinValue;

        private static DateTime Utc(DateTime value) =>
            value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}
