using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Companion.Capture
{
    /// What a withdrawal deletes on a Scan server.
    public enum WithdrawnKind
    {
        /// An uploaded scan (`DELETE /scans/:filename`): its GLB, its sidecar and the sessions only it names.
        Scan,
        /// A session's frames, and every scan made from the session (`DELETE /sessions/:id?withScans=1`): a scan stored after
        /// its upload's reply was lost has no name to ask for.
        Session,
    }

    /// One delete a withdrawal asked a Scan server for and the server has not confirmed: what the app asks again, in this
    /// run and at a later launch.
    public sealed class PendingDelete
    {
        public WithdrawnKind Kind { get; set; }
        /// The scan's stored file name, or the session id.
        public string Name { get; set; }
        /// The server it is on (ScanServerClient.Address). It is asked there and nowhere else.
        public string Server { get; set; }
        public string Owner { get; set; }
        /// The withdrawn session it belongs to: the session itself, or the one that uploaded the scan.
        public string SessionId { get; set; }
        /// When consent was withdrawn (UTC).
        public DateTime SavedAtUtc { get; set; }
        /// The status of the last answer, which did not confirm it: 0 when none came, 202 when the server took the delete and
        /// runs it once the jobs using the scan have ended, 404 or another 2xx or 4xx when the answer was not the delete's own
        /// (PendingWithdrawalStore.IsUnconfirmed). One that is asked later (AskedLater) gets the 0 of one asked before it in
        /// the same round too, as the round ends there. Null until the server is first asked.
        public long? LastStatus { get; set; }
        /// The server answered the delete of this one's session without saying whether a model made from it is left
        /// (DeleteVerdict.FramesOnly): whoever hears this one confirmed, at a later launch too, still says so.
        public bool ModelMayBeLeft { get; set; }
    }

    /// What one answer to a withdrawal's delete means.
    public enum DeleteVerdict
    {
        /// The delete route's own answer that it is deleted (200 with what it deleted) or not there (404 saying so): gone
        /// either way. The delete is forgotten.
        Done,
        /// The server took the delete (202): it asked the jobs using the scan or its frames to stop, hides them meanwhile,
        /// and deletes them once those jobs have ended. Asked again until the answer is 404.
        Accepted,
        /// Not done for now: no answer (status 0: offline, or out of time), 408, 409 (a replaced scan was restored, or an older
        /// server refused while a job ran on the scan), 429 or a 5xx. Asked again, with a growing wait.
        TryAgain,
        /// A sign-in is missing (401, 403). Kept, and asked again later (PendingWithdrawalStore.AskedLater).
        Waiting,
        /// The server itself refuses the request (any other 4xx of its own: ScanServer.IsOwnRefusal): asking again cannot
        /// help. Forgotten, and said.
        Refused,
        /// Any other answer, which is not the server's own to a delete: a server without the route (or one older than its
        /// answer's shape), the web front's index.html, or something else at the address, such as a file server's 405.
        /// Kept, and asked again later (PendingWithdrawalStore.AskedLater).
        Unconfirmed,
        /// A session's delete answered without the list of the scans made from the session: the server (one from before
        /// that) deleted the frames and looked for no model made from them. Forgotten, as asking again could not say either.
        FramesOnly,
    }

    /// The deletes withdrawals asked for that the servers have not confirmed, kept as one JSON text in the settings store
    /// (PlayerPrefs on a device, through ScanCapture) until the delete route answers. The consent promises that the
    /// frames and the model are deleted; a withdrawal cut off by the network, by a timeout or by a job still running on
    /// the scan used to be forgotten whatever the answer (review 2026-12-02, C-01). The text is read and written whole at
    /// each call, so the store keeps no copy of it.
    public sealed class PendingWithdrawalStore
    {
        /// The most deletes kept: past it, the one kept longest is dropped (Put returns it).
        public const int MaxDeletes = 64;
        /// The longest wait between two asks while the app runs.
        public const float MaxRetrySeconds = 60f;

        private readonly Func<string> _read;
        private readonly Action<string> _write;

        /// A store that reads its text from <paramref name="read"/> and writes it to <paramref name="write"/>, which gets
        /// the empty text when nothing is left to confirm.
        public PendingWithdrawalStore(Func<string> read, Action<string> write)
        {
            _read = read ?? throw new ArgumentNullException(nameof(read));
            _write = write ?? throw new ArgumentNullException(nameof(write));
        }

        /// Every delete not confirmed, the one kept longest first.
        public List<PendingDelete> All() => Parse(_read());

        /// The deletes not confirmed on <paramref name="server"/>, uploaded scans before sessions' frames: the order they are
        /// sent in, as deleting a scan also takes the sessions only it names.
        public List<PendingDelete> On(string server)
        {
            List<PendingDelete> there = All().FindAll(d => d.Server == server);
            List<PendingDelete> ordered = there.FindAll(d => d.Kind == WithdrawnKind.Scan);
            ordered.AddRange(there.FindAll(d => d.Kind == WithdrawnKind.Session));
            return ordered;
        }

        /// True while a delete of the withdrawn session <paramref name="sessionId"/> waits on <paramref name="server"/>.
        public bool HasSession(string sessionId, string server) =>
            !string.IsNullOrEmpty(sessionId) && All().Exists(d => d.SessionId == sessionId && d.Server == server);

        /// Keeps <paramref name="delete"/> as the newest, in place of an earlier record of the same delete (its kind, name
        /// and server). One without a name or a server is not kept. Returns the deletes dropped to stay within MaxDeletes.
        public List<PendingDelete> Put(PendingDelete delete)
        {
            var dropped = new List<PendingDelete>();
            if (delete == null || string.IsNullOrEmpty(delete.Name) || string.IsNullOrEmpty(delete.Server)) return dropped;
            List<PendingDelete> deletes = All();
            deletes.RemoveAll(d => Same(d, delete));
            deletes.Add(delete);
            if (deletes.Count > MaxDeletes)
            {
                dropped = deletes.GetRange(0, deletes.Count - MaxDeletes);
                deletes.RemoveRange(0, deletes.Count - MaxDeletes);
            }
            Write(deletes);
            return dropped;
        }

        /// Records the answer to <paramref name="delete"/>, whose <paramref name="status"/> the verdict was read from: Done,
        /// Refused and FramesOnly forget it, any other verdict keeps it with that status (0 for no answer, which
        /// UnityWebRequest may give as -1). The same answer again writes nothing. True when it is kept.
        public bool Settle(PendingDelete delete, DeleteVerdict verdict, long status)
        {
            if (delete == null) return false;
            List<PendingDelete> deletes = All();
            int at = deletes.FindIndex(d => Same(d, delete));
            if (at < 0) return false;
            bool keep = verdict != DeleteVerdict.Done && verdict != DeleteVerdict.Refused && verdict != DeleteVerdict.FramesOnly;
            if (keep)
            {
                long kept = Math.Max(0L, status);
                if (deletes[at].LastStatus == kept) return true;
                deletes[at].LastStatus = kept;
            }
            else
            {
                deletes.RemoveAt(at);
            }
            Write(deletes);
            return keep;
        }

        /// Notes on every delete kept of the session <paramref name="sessionId"/> on <paramref name="server"/> that a model
        /// made from it may be left (PendingDelete.ModelMayBeLeft).
        public void MarkModelMayBeLeft(string sessionId, string server)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
            List<PendingDelete> deletes = All();
            List<PendingDelete> of = deletes.FindAll(d => d.SessionId == sessionId && d.Server == server && !d.ModelMayBeLeft);
            if (of.Count == 0) return;
            foreach (PendingDelete delete in of) delete.ModelMayBeLeft = true;
            Write(deletes);
        }

        /// What an answer to a delete of <paramref name="kind"/> means, read from the request's success (a 2xx), its status
        /// and its <paramref name="body"/>. Only the delete route's own answer confirms it: 200 with `ok` and what it
        /// deleted, or 404 naming what is not there. 202 says the server deletes it once its jobs have ended, so it is asked
        /// again until 404. No answer, 408, 409, 429 and a 5xx may go through later; 401 and 403 wait for a sign-in; any
        /// other 4xx of the server's own cannot. Any other answer says nothing of the delete: something else may have the
        /// server's address.
        public static DeleteVerdict Verdict(WithdrawnKind kind, bool ok, long status, string body)
        {
            if (status == 202) return DeleteVerdict.Accepted;
            if (ok || status == 404) return Answer(kind, status, body);
            if (status == 401 || status == 403) return DeleteVerdict.Waiting;
            if (status == 409 || UploadPolicy.IsRetryable(status)) return DeleteVerdict.TryAgain;
            return ScanServer.IsOwnRefusal(status, body) ? DeleteVerdict.Refused : DeleteVerdict.Unconfirmed;
        }

        /// What a 2xx or 404 answer says, in the shape Companion-Scan's server gives it (server/scan_deletion.ts and
        /// server/session_deletion.ts): a deleted scan names its file, a deleted session lists the scans made from it that
        /// went too (without that list, only the frames did), and a 404 says which thing was not found.
        private static DeleteVerdict Answer(WithdrawnKind kind, long status, string body)
        {
            if (!JsonText.TryParse(body, out object parsed, out _) || !(parsed is Dictionary<string, object> reply))
            {
                return DeleteVerdict.Unconfirmed;
            }
            if (status == 404)
            {
                string notFound = kind == WithdrawnKind.Scan ? "Scan not found" : "Session not found";
                return Text(reply, "error") == notFound ? DeleteVerdict.Done : DeleteVerdict.Unconfirmed;
            }
            if (status != 200 || !(reply.TryGetValue("ok", out object ok) && ok is true)) return DeleteVerdict.Unconfirmed;
            if (kind == WithdrawnKind.Scan)
            {
                return string.IsNullOrEmpty(Text(reply, "filename")) ? DeleteVerdict.Unconfirmed : DeleteVerdict.Done;
            }
            if (reply.TryGetValue("scans", out object scans)) return scans is List<object> ? DeleteVerdict.Done : DeleteVerdict.Unconfirmed;
            return Text(reply, "sessionId") != null ? DeleteVerdict.FramesOnly : DeleteVerdict.Unconfirmed;
        }

        /// True when the last answer to <paramref name="delete"/> asked for a sign-in. It is asked again later (AskedLater),
        /// not over and over: each 401 may open the sign-in page.
        public static bool WaitsForSignIn(PendingDelete delete) =>
            delete != null && (delete.LastStatus == 401 || delete.LastStatus == 403);

        /// True when the last answer to <paramref name="delete"/> was not the delete's own (DeleteVerdict.Unconfirmed): a 2xx
        /// other than 202, or a 4xx that is neither "later" (408, 409, 429) nor a sign-in's. A delete the server confirmed or
        /// refused with such a status is forgotten, so one still kept was answered by something else. It is asked again later
        /// (AskedLater), not over and over, as the same answer would only come back.
        public static bool IsUnconfirmed(PendingDelete delete) =>
            delete?.LastStatus is long status &&
            ((status >= 200 && status < 300 && status != 202) ||
             (status != 409 && !WaitsForSignIn(delete) && !UploadPolicy.IsRetryable(status)));

        /// True when <paramref name="delete"/> is not asked again and again while the app runs: it waits for a sign-in, or was
        /// answered by something other than the delete itself. The next launch asks for it, and so do a sign-in, pointing the
        /// capture at its server, and the app coming back to the foreground.
        public static bool AskedLater(PendingDelete delete) => WaitsForSignIn(delete) || IsUnconfirmed(delete);

        /// When the app asks <paramref name="server"/> again for <paramref name="deletes"/>, which are there, as the status
        /// line and Settings say it after "asks again": for all of them, so one that is asked later (AskedLater) decides. A
        /// launch, a sign-in and the app coming back ask only the server it points at, <paramref name="currentServer"/>. While
        /// it runs, it goes on asking another one too, if it is <paramref name="asking"/> there.
        public static string WhenAsked(List<PendingDelete> deletes, string server, string currentServer, bool asking = false) =>
            server != currentServer
                ? (asking && !deletes.Exists(AskedLater) ? "until the server confirms, and after a restart " : "") + "once it is pointed at that server"
            : deletes.Exists(AskedLater) ? "when you come back to it, when you sign in, or when it next starts"
            : "until the server confirms, also after a restart";

        /// The wait before ask <paramref name="round"/> + 1 (0-based) while the app runs: the keyframe upload's doubling from
        /// half a second (UploadPolicy.BackoffSeconds), at most MaxRetrySeconds.
        public static float RetrySeconds(int round) => Math.Min(UploadPolicy.BackoffSeconds(round), MaxRetrySeconds);

        /// What the app's Settings say while deletes wait: a line per server, or null when none waits. It never says the
        /// scan is deleted: only the delete route's own answer does, and then the delete is no longer here.
        /// <paramref name="currentServer"/> is the one the capture points at, and <paramref name="asking"/> says whether it is
        /// asking a server again and again (WhenAsked).
        public static string Describe(IEnumerable<PendingDelete> deletes, string currentServer, Func<string, bool> asking = null)
        {
            var servers = new List<string>();
            var byServer = new Dictionary<string, List<PendingDelete>>();
            foreach (PendingDelete delete in deletes ?? Array.Empty<PendingDelete>())
            {
                if (delete == null || string.IsNullOrEmpty(delete.Server)) continue;
                if (!byServer.TryGetValue(delete.Server, out List<PendingDelete> list))
                {
                    list = new List<PendingDelete>();
                    byServer[delete.Server] = list;
                    servers.Add(delete.Server);
                }
                list.Add(delete);
            }
            if (servers.Count == 0) return null;
            var sb = new StringBuilder();
            foreach (string server in servers)
            {
                List<PendingDelete> list = byServer[server];
                int scans = list.FindAll(d => d.Kind == WithdrawnKind.Scan).Count;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("Withdrawal not confirmed yet on ").Append(server).Append(": ").Append(What(scans, list.Count - scans))
                  .Append(" (").Append(Why(list)).Append("). The app asks again ")
                  .Append(WhenAsked(list, server, currentServer, asking?.Invoke(server) == true)).Append('.');
            }
            return sb.ToString();
        }

        /// What the app's Settings say of <paramref name="deletes"/> it may not ask for now, as they wait for another sign-in or
        /// Scan server: of how many scans, and nothing of whose or where, as another person may read it. Null for none.
        public static string DescribeHeld(IEnumerable<PendingDelete> deletes)
        {
            var scans = new HashSet<(string, string)>();
            foreach (PendingDelete delete in deletes) scans.Add((delete.Server, delete.SessionId ?? delete.Name));
            return scans.Count == 0 ? null
                : "Withdrawal not confirmed yet for " + (scans.Count == 1 ? "1 scan" : scans.Count.ToString(CultureInfo.InvariantCulture) + " scans") +
                  " made with another sign-in or Scan server. The app asks for the delete once that is in use again.";
        }

        private static string What(int scans, int sessions)
        {
            string models = scans == 0 ? null : scans == 1 ? "a scan's model" : scans.ToString(CultureInfo.InvariantCulture) + " scan models";
            string frames = sessions == 0 ? null : sessions == 1 ? "a session's frames" : "the frames of " + sessions.ToString(CultureInfo.InvariantCulture) + " sessions";
            return models != null && frames != null ? models + " and " + frames : models ?? frames;
        }

        private static string Why(List<PendingDelete> deletes)
        {
            if (deletes.Exists(WaitsForSignIn)) return "the server asks for a sign-in";
            if (deletes.Exists(IsUnconfirmed)) return "the answer was not the delete's own: an old server, or something else at its address";
            if (deletes.Exists(d => d.LastStatus == 202)) return "the server deletes them once the jobs using them have ended";
            PendingDelete answered = deletes.FindLast(d => d.LastStatus.HasValue);
            if (answered == null) return "not asked yet";
            return answered.LastStatus == 0 ? "no answer from the server" : "the server answered HTTP " + answered.LastStatus.Value.ToString(CultureInfo.InvariantCulture);
        }

        private static bool Same(PendingDelete a, PendingDelete b) => a.Kind == b.Kind && a.Name == b.Name && a.Server == b.Server && a.Owner == b.Owner;

        private void Write(List<PendingDelete> deletes) => _write(deletes.Count == 0 ? "" : ToJson(deletes));

        /// The store's text: a JSON array with one object per delete.
        public static string ToJson(IEnumerable<PendingDelete> deletes)
        {
            var sb = new StringBuilder(256);
            sb.Append('[');
            bool first = true;
            foreach (PendingDelete delete in deletes ?? Array.Empty<PendingDelete>())
            {
                if (delete == null) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"kind\":");
                JsonText.AppendString(sb, delete.Kind == WithdrawnKind.Scan ? "scan" : "session");
                sb.Append(",\"name\":");
                JsonText.AppendString(sb, delete.Name);
                sb.Append(",\"server\":");
                JsonText.AppendString(sb, delete.Server);
                if (!string.IsNullOrEmpty(delete.Owner))
                {
                    sb.Append(",\"owner\":");
                    JsonText.AppendString(sb, delete.Owner);
                }
                if (!string.IsNullOrEmpty(delete.SessionId))
                {
                    sb.Append(",\"sessionId\":");
                    JsonText.AppendString(sb, delete.SessionId);
                }
                sb.Append(",\"savedAt\":");
                JsonText.AppendString(sb, Utc(delete.SavedAtUtc).ToString("o", CultureInfo.InvariantCulture));
                if (delete.LastStatus.HasValue) sb.Append(",\"lastStatus\":").Append(delete.LastStatus.Value.ToString(CultureInfo.InvariantCulture));
                if (delete.ModelMayBeLeft) sb.Append(",\"modelMayBeLeft\":true");
                sb.Append('}');
            }
            sb.Append(']');
            return sb.ToString();
        }

        /// The deletes in <paramref name="json"/>, as ToJson writes them. Damaged text reads as none; an entry without a
        /// name, a server or a kind it knows is skipped, since it cannot be sent.
        public static List<PendingDelete> Parse(string json)
        {
            var deletes = new List<PendingDelete>();
            if (string.IsNullOrWhiteSpace(json) || !JsonText.TryParse(json, out object parsed, out _) || !(parsed is List<object> items)) return deletes;
            foreach (object item in items)
            {
                if (!(item is Dictionary<string, object> entry)) continue;
                string kind = Text(entry, "kind");
                var delete = new PendingDelete
                {
                    Kind = kind == "session" ? WithdrawnKind.Session : WithdrawnKind.Scan,
                    Name = Text(entry, "name"),
                    Server = Text(entry, "server"),
                    Owner = Text(entry, "owner"),
                    SessionId = Text(entry, "sessionId"),
                    SavedAtUtc = When(Text(entry, "savedAt")),
                    LastStatus = Status(entry, "lastStatus"),
                    ModelMayBeLeft = entry.TryGetValue("modelMayBeLeft", out object left) && left is true,
                };
                if ((kind != "scan" && kind != "session") || string.IsNullOrEmpty(delete.Name) || string.IsNullOrEmpty(delete.Server)) continue;
                deletes.RemoveAll(d => Same(d, delete));
                deletes.Add(delete);
            }
            return deletes;
        }

        private static string Text(Dictionary<string, object> entry, string name) =>
            entry.TryGetValue(name, out object value) ? value as string : null;

        private static long? Status(Dictionary<string, object> entry, string name)
        {
            if (!entry.TryGetValue(name, out object value) || !(value is double number)) return null;
            if (double.IsNaN(number) || number < 0 || number > 999) return null;
            return (long)number;
        }

        /// A savedAt time; DateTime.MinValue when it is missing or unreadable.
        private static DateTime When(string text) =>
            text != null && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime at)
                ? at
                : DateTime.MinValue;

        private static DateTime Utc(DateTime value) =>
            value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}
