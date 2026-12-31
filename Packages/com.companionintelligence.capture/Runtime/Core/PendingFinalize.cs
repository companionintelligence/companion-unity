using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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

    /// One session the app opened on a Scan server that a finalize is still to be sent for: it has not been finalized, or
    /// the scan has changed since (Named). What a later launch needs to send it.
    public sealed class PendingFinalize
    {
        public string SessionId { get; set; }
        /// The server the session is on (ScanServerClient.Address). It is finalized there and nowhere else.
        public string Server { get; set; }
        /// The original local queue scope. Absent on old records, which must never be claimed by a later sign-in.
        public string Owner { get; set; }

        public bool CanResume(string server, string owner) =>
            Server == server && !string.IsNullOrEmpty(owner) && owner == Owner;
        public PendingStage Stage { get; set; }
        /// The stored model the finalize names; null for none.
        public string GlbFilename { get; set; }
        /// A model of the scan kept on the device that the server does not hold: its file name in the scan's folder, never
        /// a path (IScanModels). The app sends it before the finalize names it. Null when none is owed.
        public string ModelFile { get; set; }
        /// Copies of the scan on the server that a newer one replaced as the record's (GlbFilename): once a finalize naming
        /// a newer one lands nothing names them (TakeReplaced). Null when none.
        public List<string> Replaced { get; set; }
        /// When the person made the last change to the finished scan that is recorded here (UTC); null before one, and when
        /// that is not known. The copies it replaces are deleted only for a while after it (PendingFinalizeStore.MayReplace).
        public DateTime? ChangedAtUtc { get; set; }
        /// The copy of the scan the session names on the server since its last finalize, "" for none. Null while it has not
        /// been finalized.
        public string Named { get; set; }
        /// True when the session names a copy of the scan already, so that what waits here is a change to it. One finalized
        /// with no copy waits for the scan itself, as one not finalized does.
        public bool HasChanges => !string.IsNullOrEmpty(Named);
        public int? DetectionCount { get; set; }
        public int? PoseCount { get; set; }
        /// When the session's state was last written (UTC).
        public DateTime SavedAtUtc { get; set; }
        /// When the scan began to record (UTC); null in a record from before 2026-12-30, which did not say.
        public DateTime? StartedAtUtc { get; set; }
        /// Tries the server failed since the count last started: finalizes, sends of the owed model, and, past
        /// MaxAgeDays, sends of its waiting keyframes. One that got no answer, or a sign-in, is not counted.
        public int Attempts { get; set; }
        /// Keyframes of the session still waiting on the device to be sent (KeyframeQueue). Its finalize waits until they
        /// are sent: the server counts the keyframes it holds when it finalizes.
        public int QueuedFrames { get; set; }

        /// The finalize body, as ScanCapture sends it.
        public string FinalizeJson => ScanServer.FinalizeJson(GlbFilename, DetectionCount, PoseCount);

        /// True when a finalize would only repeat the session's last one: it names this copy already, and nothing of the
        /// scan waits on the device. A finished scan whose changed copy is given up is left so.
        public bool NothingLeft =>
            Named != null && Named == (GlbFilename ?? "") && string.IsNullOrEmpty(ModelFile) && QueuedFrames == 0;

        /// The copies of the scan its server may have, each once: the one its finalize names, the one its session names, and
        /// those a newer one replaced. A withdrawal asks for each by its name.
        public List<string> Copies
        {
            get
            {
                var copies = new List<string>();
                foreach (string name in new List<string>(Replaced ?? new List<string>()) { Named, GlbFilename })
                {
                    if (!string.IsNullOrEmpty(name) && !copies.Contains(name)) copies.Add(name);
                }
                return copies;
            }
        }
    }

    /// What one answer to a finalize means for a pending session.
    public enum PendingVerdict
    {
        /// Finalized.
        Done,
        /// The server has no such session (its own 404, "Session not found"): withdrawn, deleted, or a server that never had
        /// it.
        Gone,
        /// The server refuses the request itself (any other 4xx of its own): sending it again cannot help.
        Refused,
        /// The server itself answered that the finalize failed for now (a 5xx, 408 or 429 of its own): it may go through
        /// later. Each one uses up a try (PendingFinalizeStore.MaxAttempts).
        TryAgain,
        /// The finalize was not judged: no answer (the server not reached: offline, or away from its network), a sign-in
        /// it needs (401, 403), or an answer that is not the server's own (ScanServer.IsFinalizedRecord, HasError), as
        /// something else at its address gives, or its web front while the server itself is down. Kept as it is, without
        /// using up a try; only MaxUnansweredDays end it, and only while the server is not reached (GiveUpAfterTry).
        Waiting,
    }

    /// The sessions the app opened and has not finalized, and those whose scan has changed since, kept as one JSON text in
    /// the settings store (PlayerPrefs on a device, through ScanCapture). A scan the app could not finalize (suspended,
    /// ended by the system, offline) is finalized at the next launch. The text is read and written whole at each call, so
    /// the store keeps no copy of it.
    public sealed class PendingFinalizeStore
    {
        /// At capacity only the oldest record of the same owner with no local model or keyframes may make room.
        /// Otherwise refuse the new walk until one of the pending records clears.
        public const int MaxScans = 8;
        /// Finalizes the server may fail (TryAgain) before a session is given up. Launches away from the server, or before
        /// a sign-in, use up none. As many failed sends of an owed model give up the model alone (SettleModel), and as many
        /// runs of the app in which the server fails its waiting keyframes, past MaxAgeDays, give it up (SettleKeyframes).
        public const int MaxAttempts = 10;
        /// Days after its last write from which a failed send of a session's waiting keyframes uses up a try
        /// (SettleKeyframes), as a failed finalize does at any age. Before that it costs nothing. Neither age alone nor one
        /// failure of the server's gives anything up, so what waits is sent, and sent again.
        public const int MaxAgeDays = 14;
        /// Days after its last write past which a session is given up when its server is not reached: a try gets no answer,
        /// or a web front says the server is not there (GiveUpAfterTry), or it is on a server the app does not point at,
        /// which cannot be tried (Prune). The server's own failure is not that: it uses up a try. What waits takes room from
        /// new scans (KeyframeQueue), so it does not wait for ever. A session held back from its server does not age (Defer).
        public const int MaxUnansweredDays = 90;
        /// Minutes after the person's last change in which the copies it replaces are deleted from the server. A change can
        /// wait for days, and deleting a scan there also deletes what was done with it since: where it was placed, what was
        /// written about it. The server does not say whether anything was. So later than this, the earlier copy stays.
        public const int ReplaceMinutes = 10;

        private readonly Func<string> _read;
        private readonly Action<string> _write;
        private readonly Func<string, string, bool> _hasFrameFiles;

        /// A store that reads its text from <paramref name="read"/> and writes it to <paramref name="write"/>, which gets
        /// the empty text when nothing is pending.
        /// The optional disk check covers an interruption after a frame was saved but before its count was updated.
        public PendingFinalizeStore(Func<string> read, Action<string> write, Func<string, string, bool> hasFrameFiles = null)
        {
            _read = read ?? throw new ArgumentNullException(nameof(read));
            _write = write ?? throw new ArgumentNullException(nameof(write));
            _hasFrameFiles = hasFrameFiles;
        }

        /// Every pending session, the one written longest ago first.
        public List<PendingFinalize> All() => Parse(_read());

        /// The pending session <paramref name="sessionId"/>, or null.
        public PendingFinalize Find(string sessionId) => All().Find(s => s.SessionId == sessionId);

        private bool Replaceable(PendingFinalize scan, string owner) =>
            scan.Owner == owner && string.IsNullOrEmpty(scan.ModelFile) && scan.QueuedFrames == 0 &&
            _hasFrameFiles?.Invoke(scan.Server, scan.SessionId) != true;

        /// Never take a different account's pending slot, even if the server reuses a session id.
        public bool CanBegin(string owner, string sessionId = null)
        {
            if (string.IsNullOrEmpty(owner)) return false;
            List<PendingFinalize> scans = All();
            return !scans.Exists(s => s.SessionId == sessionId) &&
                   (scans.Count < MaxScans || scans.Exists(s => Replaceable(s, owner)));
        }

        /// Keeps an update to the same session even when no new session may start.
        public void Put(PendingFinalize scan) => TryPut(scan);

        public bool TryPut(PendingFinalize scan)
        {
            if (scan == null || string.IsNullOrEmpty(scan.SessionId) || string.IsNullOrEmpty(scan.Server)) return false;
            List<PendingFinalize> scans = All();
            if (scans.Exists(s => s.SessionId == scan.SessionId && (s.Server != scan.Server || s.Owner != scan.Owner))) return false;
            scans.RemoveAll(s => s.SessionId == scan.SessionId);
            scans.Add(scan);
            while (scans.Count > MaxScans)
            {
                int at = scans.FindIndex(0, scans.Count - 1, s => Replaceable(s, scan.Owner));
                if (at < 0) return false;
                scans.RemoveAt(at);
            }
            Write(scans);
            return true;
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

        /// Forgets every session <paramref name="match"/> picks.
        public void RemoveAll(Predicate<PendingFinalize> match)
        {
            List<PendingFinalize> scans = All();
            if (scans.RemoveAll(match) > 0) Write(scans);
        }

        /// The scan of <paramref name="scans"/> that began last, or null for none. One that does not say when it began was
        /// kept by an earlier version, so it is older than each that does; among those the last one written counts.
        public static PendingFinalize Newest(IEnumerable<PendingFinalize> scans)
        {
            PendingFinalize newest = null;
            foreach (PendingFinalize scan in scans)
            {
                bool later = newest == null ||
                             (scan.StartedAtUtc.HasValue == newest.StartedAtUtc.HasValue
                                 ? (scan.StartedAtUtc ?? scan.SavedAtUtc) >= (newest.StartedAtUtc ?? newest.SavedAtUtc)
                                 : scan.StartedAtUtc.HasValue);
                if (later) newest = scan;
            }
            return newest;
        }

        /// Forgets <paramref name="sessionId"/> on <paramref name="server"/> once a finalize of it naming
        /// <paramref name="named"/> (null for no copy) has landed there, unless its record owes a model: a copy kept while the
        /// finalize was on its way is still to be sent, and the record notes what the session names now. True when forgotten.
        public bool Finalized(string sessionId, string server, string named)
        {
            List<PendingFinalize> scans = All();
            PendingFinalize scan = scans.Find(s => s.SessionId == sessionId && s.Server == server);
            if (scan == null) return false;
            bool forget = string.IsNullOrEmpty(scan.ModelFile);
            if (forget) scans.Remove(scan);
            else scan.Named = named ?? "";
            Write(scans);
            return forget;
        }

        /// The copies a finalize of <paramref name="sessionId"/> on <paramref name="server"/> naming <paramref name="named"/>
        /// has replaced (PendingFinalize.Replaced), which the record forgets. None when the finalize named no copy. They are
        /// the caller's to delete while MayReplace says so of <paramref name="changedAtUtc"/>, the time of the person's last
        /// change to the scan (null when nothing says), and stay on the server otherwise. Read before Finalized forgets the
        /// session.
        public List<string> TakeReplaced(string sessionId, string server, string named, out DateTime? changedAtUtc)
        {
            changedAtUtc = null;
            var taken = new List<string>();
            if (string.IsNullOrEmpty(named)) return taken;
            List<PendingFinalize> scans = All();
            PendingFinalize scan = scans.Find(s => s.SessionId == sessionId && s.Server == server);
            if (scan?.Replaced == null) return taken;
            taken = scan.Replaced.FindAll(n => n != named && n != scan.GlbFilename);
            changedAtUtc = scan.ChangedAtUtc;
            scan.Replaced = null;
            Write(scans);
            return taken;
        }

        /// Whether the copies a change replaces may still be deleted at <paramref name="utcNow"/>: it was made no more than
        /// ReplaceMinutes from then, either way (a clock set back since says as little as a long wait). Not when nothing says
        /// when it was made (null).
        public static bool MayReplace(DateTime? changedAtUtc, DateTime utcNow) =>
            changedAtUtc is DateTime changed && (utcNow - changed).Duration() <= TimeSpan.FromMinutes(ReplaceMinutes);

        /// Notes that <paramref name="queued"/> keyframes of <paramref name="sessionId"/> on <paramref name="server"/> wait on
        /// the device. A change counts as a write of the session's state (SavedAtUtc moves to <paramref name="utcNow"/>), so
        /// a session whose keyframes still go up is not given up for its age. When fewer wait than before, they are getting
        /// somewhere, and the count of failed tries starts again: the finalize and the model have all of theirs after them.
        /// False when the session is not pending.
        public bool SetQueued(string sessionId, string server, int queued, DateTime utcNow)
        {
            List<PendingFinalize> scans = All();
            PendingFinalize scan = scans.Find(s => s.SessionId == sessionId && s.Server == server);
            if (scan == null) return false;
            queued = Math.Max(0, queued);
            if (scan.QueuedFrames == queued) return true;
            if (queued < scan.QueuedFrames) scan.Attempts = 0;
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

        /// Records a send of the model <paramref name="sessionId"/> owes that the server failed (TryAgain). After
        /// MaxAttempts of them the model alone is given up (ForgetModel). True while it is still owed.
        public bool SettleModel(string sessionId, DateTime utcNow)
        {
            List<PendingFinalize> scans = All();
            PendingFinalize scan = scans.Find(s => s.SessionId == sessionId);
            if (scan == null || string.IsNullOrEmpty(scan.ModelFile)) return false;
            if (scan.Attempts + 1 < MaxAttempts) scan.Attempts++;
            else Release(scans, scan, utcNow);
            Write(scans);
            return !string.IsNullOrEmpty(scan.ModelFile);
        }

        /// Records that the server failed (TryAgain, from <paramref name="ok"/>, <paramref name="status"/> and
        /// <paramref name="body"/> as Verdict reads them) to take the keyframes <paramref name="sessionId"/> has waiting.
        /// Past MaxAgeDays that uses up a try, and the MaxAttempts-th (<paramref name="last"/>) gives the session up: the
        /// model alone while it owes one, as Prune does, else the session. The caller counts at most one of a session's
        /// failures in each run of the app, as an idle capture tries again every 30 seconds. True when a try was used up.
        public bool SettleKeyframes(string sessionId, bool ok, long status, string body, DateTime utcNow, out bool last)
        {
            last = false;
            if (Verdict(ok, status, body) != PendingVerdict.TryAgain) return false;
            List<PendingFinalize> scans = All();
            PendingFinalize scan = scans.Find(s => s.SessionId == sessionId);
            if (scan == null || (utcNow - scan.SavedAtUtc).TotalDays <= MaxAgeDays) return false;
            last = scan.Attempts + 1 >= MaxAttempts;
            if (!last) scan.Attempts++;
            else if (!string.IsNullOrEmpty(scan.ModelFile)) Release(scans, scan, utcNow);
            else scans.Remove(scan);
            Write(scans);
            return true;
        }

        /// Gives up the model <paramref name="sessionId"/> owes. The session is kept, to be finalized without it (naming
        /// the earlier copy it had, if any), with a fresh count of tries and date. One the server has finalized already,
        /// naming that copy, has nothing left to do and is forgotten. False when it owes none.
        public bool ForgetModel(string sessionId, DateTime utcNow)
        {
            List<PendingFinalize> scans = All();
            PendingFinalize scan = scans.Find(s => s.SessionId == sessionId);
            if (scan == null || string.IsNullOrEmpty(scan.ModelFile)) return false;
            Release(scans, scan, utcNow);
            Write(scans);
            return true;
        }

        /// Counts the age of each session whose server <paramref name="held"/> names, which may not be sent to for now
        /// (ScanCapture.SendingAllowed), from <paramref name="utcNow"/>, so that Prune does not give it up while it is held,
        /// and it has the whole time to go up once it may. The list keeps its order. A session is written at most once a day
        /// this way.
        public void Defer(Func<string, bool> held, DateTime utcNow)
        {
            List<PendingFinalize> scans = All();
            bool changed = false;
            foreach (PendingFinalize scan in scans)
            {
                if ((utcNow - scan.SavedAtUtc).TotalDays < 1 || !held(scan.Server)) continue;
                scan.SavedAtUtc = utcNow;
                changed = true;
            }
            if (changed) Write(scans);
        }

        /// Gives up, before a try, what has been tried MaxAttempts times, and what was last written more than
        /// MaxUnansweredDays before <paramref name="utcNow"/> on another server than <paramref name="server"/>, where the
        /// try goes: it cannot be tried. What waits for <paramref name="server"/> is not given up for its age here, but
        /// after its try (GiveUpAfterTry); null for none. A session that still owes its model gives up the model alone (it
        /// joins <paramref name="modelsGivenUp"/>), as ForgetModel does; the others are dropped, and returned. What
        /// <paramref name="eligible"/> leaves out stays, except what <paramref name="held"/> names: a scan that waits for another
        /// sign-in cannot be tried either, on whichever server, so its age ends it too.
        public List<PendingFinalize> Prune(DateTime utcNow, string server, ICollection<PendingFinalize> modelsGivenUp = null,
                                           Func<PendingFinalize, bool> eligible = null, Func<PendingFinalize, bool> held = null)
        {
            List<PendingFinalize> scans = All();
            bool TooOld(PendingFinalize s) => (utcNow - s.SavedAtUtc).TotalDays > MaxUnansweredDays;
            List<PendingFinalize> dropped = scans.FindAll(s =>
                ((eligible == null || eligible(s)) && (s.Attempts >= MaxAttempts || (s.Server != server && TooOld(s)))) ||
                (held != null && held(s) && TooOld(s)));
            if (dropped.Count == 0) return dropped;
            foreach (PendingFinalize scan in dropped.FindAll(s => !string.IsNullOrEmpty(s.ModelFile)))
            {
                dropped.Remove(scan);
                Release(scans, scan, utcNow);
                modelsGivenUp?.Add(scan);
            }
            scans.RemoveAll(dropped.Contains);
            Write(scans);
            return dropped;
        }

        /// Gives up for its age what <paramref name="sessionId"/> still has to send, after a try of it that did not reach its
        /// server, from the answer that stopped it (<paramref name="ok"/>, <paramref name="status"/> and
        /// <paramref name="body"/>, as Verdict reads them). Past MaxUnansweredDays, no answer ends it, and so does a 5xx, 408
        /// or 429 in words not the server's (its web front, while the server is down). The server's own failure does not: it
        /// uses up a try (Settle, SettleModel, SettleKeyframes). Nor does anything else that something in its place answers,
        /// such as a network's sign-in page (200, or its 511), nor a sign-in the server needs (401, 403), which the person can
        /// give. A session that owes its model gives up the model alone, as Prune does. True when something was given up.
        public bool GiveUpAfterTry(string sessionId, bool ok, long status, string body, DateTime utcNow)
        {
            // No answer, or a web front's word that the server is not there. A 511 is a network asking to be signed in to.
            bool unreached = (status == 0 || (FailedForNow(status) && status != 511)) &&
                             Verdict(ok, status, body) == PendingVerdict.Waiting;
            if (!unreached) return false;
            List<PendingFinalize> scans = All();
            PendingFinalize scan = scans.Find(s => s.SessionId == sessionId);
            if (scan == null || (utcNow - scan.SavedAtUtc).TotalDays <= MaxUnansweredDays) return false;
            if (!string.IsNullOrEmpty(scan.ModelFile)) Release(scans, scan, utcNow);
            else scans.Remove(scan);
            Write(scans);
            return true;
        }

        /// Gives up the model <paramref name="scan"/>, one of <paramref name="scans"/>, owes (ForgetModel). How many objects an
        /// earlier copy it still names has is not known here: the count was that model's. The poses are the walk's, the same
        /// for each copy.
        private static void Release(List<PendingFinalize> scans, PendingFinalize scan, DateTime utcNow)
        {
            if (!string.IsNullOrEmpty(scan.GlbFilename)) scan.DetectionCount = null;
            // Nor when the change in that copy was made: the time was that model's change's (MayReplace).
            scan.ChangedAtUtc = null;
            scan.ModelFile = null;
            // Nothing is left of a cut-off upload: the app gave the model up.
            if (scan.Stage == PendingStage.Finishing) scan.Stage = PendingStage.Finalizing;
            scan.Attempts = 0;
            scan.SavedAtUtc = utcNow;
            if (scan.NothingLeft) scans.Remove(scan);
        }

        /// What an answer means for a finalize, read from its success (ScanServerClient.FinalizeSession's, which only the
        /// session's own record is), its status and its <paramref name="body"/>: the server's own "Session not found" is Gone
        /// and its other refusals are Refused; a 5xx, 408 and 429 of its own are tried again; and what did not judge the
        /// request is Waiting: no answer (status 0), a sign-in (401, 403), and any answer that is not the server's own.
        /// ScanCapture retries at every launch (Configure), on another server (SetClient) and at a sign-in (RetryPendingNow,
        /// which the Scan app calls), so only the server's own word that the finalize failed may use up a try: a phone opened
        /// ten times away from the server's network, where something else may have the address, or while the server is down
        /// behind its web front, must not give its scan up.
        public static PendingVerdict Verdict(bool ok, long status, string body)
        {
            if (ok) return PendingVerdict.Done;
            if (status == 401 || status == 403) return PendingVerdict.Waiting;
            if (FailedForNow(status)) return ScanServer.HasError(body) ? PendingVerdict.TryAgain : PendingVerdict.Waiting;
            if (ScanServer.IsSessionNotFound(status, body)) return PendingVerdict.Gone;
            return ScanServer.IsOwnRefusal(status, body) ? PendingVerdict.Refused : PendingVerdict.Waiting;
        }

        /// Whether <paramref name="status"/> says that a request failed for now and may go through later: a 5xx, 408 or 429.
        public static bool FailedForNow(long status) => status >= 500 || status == 408 || status == 429;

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
                if (!string.IsNullOrEmpty(scan.Owner))
                {
                    sb.Append(",\"owner\":");
                    JsonText.AppendString(sb, scan.Owner);
                }
                sb.Append(",\"stage\":");
                JsonText.AppendString(sb, StageName(scan.Stage));
                if (!string.IsNullOrEmpty(scan.GlbFilename))
                {
                    sb.Append(",\"glbFilename\":");
                    JsonText.AppendString(sb, scan.GlbFilename);
                }
                if (!string.IsNullOrEmpty(scan.ModelFile))
                {
                    sb.Append(",\"model\":");
                    JsonText.AppendString(sb, scan.ModelFile);
                }
                if (scan.Replaced != null && scan.Replaced.Count > 0)
                {
                    sb.Append(",\"replaced\":[");
                    for (int i = 0; i < scan.Replaced.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        JsonText.AppendString(sb, scan.Replaced[i]);
                    }
                    sb.Append(']');
                }
                if (scan.ChangedAtUtc.HasValue)
                {
                    sb.Append(",\"changedAt\":");
                    JsonText.AppendString(sb, Utc(scan.ChangedAtUtc.Value).ToString("o", CultureInfo.InvariantCulture));
                }
                if (scan.Named != null)
                {
                    sb.Append(",\"named\":");
                    JsonText.AppendString(sb, scan.Named);
                }
                if (scan.DetectionCount.HasValue) sb.Append(",\"detectionCount\":").Append(scan.DetectionCount.Value.ToString(CultureInfo.InvariantCulture));
                if (scan.PoseCount.HasValue) sb.Append(",\"poseCount\":").Append(scan.PoseCount.Value.ToString(CultureInfo.InvariantCulture));
                if (scan.StartedAtUtc.HasValue)
                {
                    sb.Append(",\"startedAt\":");
                    JsonText.AppendString(sb, Utc(scan.StartedAtUtc.Value).ToString("o", CultureInfo.InvariantCulture));
                }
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
                string changed = Text(entry, "changedAt");
                string started = Text(entry, "startedAt");
                string named = Text(entry, "named");
                scans.RemoveAll(s => s.SessionId == sessionId);
                scans.Add(new PendingFinalize
                {
                    SessionId = sessionId,
                    Server = server,
                    Owner = Text(entry, "owner"),
                    Stage = StageFrom(Text(entry, "stage")),
                    GlbFilename = Text(entry, "glbFilename"),
                    ModelFile = ModelName(Text(entry, "model")),
                    Replaced = ModelNames(entry, "replaced"),
                    ChangedAtUtc = changed != null ? When(changed) : (DateTime?)null,
                    Named = named == "" ? named : ModelName(named),
                    DetectionCount = Count(entry, "detectionCount"),
                    PoseCount = Count(entry, "poseCount"),
                    StartedAtUtc = started != null ? When(started) : (DateTime?)null,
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

        /// <paramref name="name"/> when it is a GLB's file name; null for a path or anything else.
        private static string ModelName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0) return null;
            return name == Path.GetFileName(name) && name.EndsWith(".glb", StringComparison.Ordinal) ? name : null;
        }

        /// The GLB file names listed at <paramref name="name"/> (ModelName); null when it lists none.
        private static List<string> ModelNames(Dictionary<string, object> entry, string name)
        {
            if (!entry.TryGetValue(name, out object value) || !(value is List<object> items)) return null;
            var names = new List<string>();
            foreach (object item in items)
            {
                string glb = ModelName(item as string);
                if (glb != null) names.Add(glb);
            }
            return names.Count > 0 ? names : null;
        }

        private static int? Count(Dictionary<string, object> entry, string name)
        {
            if (!entry.TryGetValue(name, out object value) || !(value is double number)) return null;
            if (double.IsNaN(number) || number < 0 || number > int.MaxValue) return null;
            return (int)number;
        }

        /// A savedAt or changedAt time; DateTime.MinValue when it is missing or unreadable, so the session counts as past
        /// its days (Prune, GiveUpAfterTry), or an earlier copy stays (MayReplace).
        private static DateTime When(string text) =>
            text != null && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime at)
                ? at
                : DateTime.MinValue;

        private static DateTime Utc(DateTime value) =>
            value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}
