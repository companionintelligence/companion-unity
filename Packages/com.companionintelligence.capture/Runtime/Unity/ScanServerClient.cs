using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Companion.Core.Net;
using UnityEngine;
using UnityEngine.Networking;

namespace Companion.Capture
{
    /// The outcome of one request. Status is the HTTP status, or 0 when no response arrived.
    public struct ApiResult
    {
        public bool Ok;
        public long Status;
        public string Error;
        public string Body;
        /// The stamp of the token the request carried (ScanServerClient.StampOf; the empty token's when it carried none),
        /// on the results of ScanServerClient's requests that may carry one; null on the others. Not the token: it can be
        /// compared, never sent or shown (ScanServerClient.RefusedAnEarlierToken).
        public int? TokenStamp;
        /// Nothing was sent (Refused): Error says why, and no server failed to answer.
        public bool Unsent;

        public static ApiResult From(UnityWebRequest request)
        {
            return new ApiResult
            {
                Ok = request.result == UnityWebRequest.Result.Success && request.responseCode >= 200 && request.responseCode < 300,
                Status = request.responseCode,
                Error = request.error ?? "",
                Body = request.downloadHandler != null ? request.downloadHandler.text : null,
            };
        }

        public static ApiResult Refused(string why)
        {
            return new ApiResult { Ok = false, Status = 0, Error = why, Unsent = true };
        }

        public string Describe()
        {
            if (Ok) return "ok";
            if (Unsent && !string.IsNullOrEmpty(Error)) return Error;
            string status = Status > 0 ? "HTTP " + Status : "no response";
            return string.IsNullOrEmpty(Error) ? status : status + " (" + Error + ")";
        }
    }

    /// What became of an earlier copy of a scan once a finalize naming a newer one landed (ScanServerClient.FinalizeSession).
    public enum ReplacedCopy
    {
        /// Its delete was sent: the answer says how that went.
        DeleteSent,
        /// It stays on the server, beside the newer one.
        Stays,
        /// It stays, as the server did not say whether it has the newer one.
        NewerUnknown,
        /// It stays, and the server does not have the newer one.
        NewerGone,
    }

    /// The Scan server's capture-session routes (ScanServer has the table), as coroutines on the main thread. The
    /// address is an EndpointCheck from Companion Core's ServiceEndpoints (CompanionService.ScanServer), so a release
    /// build only ever sends to an https address. From the Aura scaffold's CompanionClient.
    ///
    /// Every request but /health carries `Authorization: Bearer <token>` while there is a token: the app's Companion
    /// Account session on this server (core's CompanionAccount), read at each request, so a sign-in during a scan reaches
    /// its next keyframe. A 401 is reported through Unauthorized, so the app can offer the sign-in. An upload whose
    /// attempts get no response twice in a row asks the server whether the sign-in is what is missing
    /// (UploadPolicy.ShouldCheckSignIn): with sign-in on, the server refuses before it reads the body and cuts a large one
    /// off, so the 401 itself never arrives. A refusal there (whoami's 401, or its 403 for an account the server no longer
    /// takes) ends the upload and is reported through Unauthorized too.
    public sealed class ScanServerClient
    {
        private readonly EndpointCheck _endpoint;
        private readonly Func<string> _bearerToken;
        private UnityWebRequest _inflight;
        /// The scan upload in flight (UploadScan), apart from the keyframes': CancelUploads lets it finish once its body is out.
        private UnityWebRequest _scanUpload;
        /// Every keyframe upload and sign-in check on its way (each names itself in _inflight as it is sent: Send lists
        /// it), so CancelUploads aborts each. Two keyframes can overlap on one client, one kept on the device and the
        /// scan's next, say, and _inflight names only the last of them. The scan upload is not listed: it is _scanUpload.
        private readonly List<UnityWebRequestAsyncOperation> _uploads = new List<UnityWebRequestAsyncOperation>();
        private int _cancelGeneration;
        private int _requestsInFlight;

        /// A client that sends <paramref name="bearerToken"/> (when not empty) with each request.
        public ScanServerClient(EndpointCheck endpoint, string bearerToken)
        {
            _endpoint = endpoint;
            string token = bearerToken ?? "";
            _bearerToken = () => token;
            QueueOwner = ScanQueueOwner.Configured(token);
            _owner = () => QueueOwner;
        }

        /// A client that asks <paramref name="bearerToken"/> for the token at each request (null or empty: none is sent).
        /// An account-backed client must supply its live stable subject scope, so a refresh is distinct from a switch.
        /// <paramref name="inherits"/>: other owners whose kept scans and deletes for this server it takes over (null for what
        /// was kept before records had an owner). None by default.
        public ScanServerClient(EndpointCheck endpoint, Func<string> bearerToken, Func<string> owner = null, Func<string, bool> inherits = null)
        {
            _endpoint = endpoint;
            _bearerToken = bearerToken ?? (() => "");
            _owner = owner ?? (() => ScanQueueOwner.Configured(_bearerToken()));
            _inherits = inherits ?? (_ => false);
            QueueOwner = _owner();
        }

        private readonly Func<string> _owner;
        private readonly Func<string, bool> _inherits = _ => false;
        internal string QueueOwner { get; }
        public bool OwnerCurrent => !string.IsNullOrEmpty(QueueOwner) && QueueOwner == _owner();
        /// Whether what the device keeps for <paramref name="owner"/> is this client's to send and to delete, while its own
        /// sign-in is the one in use (OwnerCurrent).
        internal bool Owns(string owner) => (!string.IsNullOrEmpty(owner) && owner == QueueOwner) || _inherits(owner);
        internal bool CanResume(PendingFinalize scan) => scan != null && scan.Server == Address && Owns(scan.Owner) && OwnerCurrent;

        /// Raised when the server answers a request with 401, or an upload's sign-in check finds the token refused (whoami's
        /// 401 or 403), on the main thread, before the request's own callback. Not raised for an upload cancelled meanwhile.
        public event Action<ApiResult> Unauthorized;

        public bool IsUsable => _endpoint.IsUsable;
        public string Address => _endpoint.UrlOrUnavailable("Scan server");
        public string Problem => _endpoint.IsUsable ? null : _endpoint.ToString();

        /// Requests this client has sent that have not ended yet (answered, failed or aborted), on any route and whichever
        /// code sent them. ScanCapture asks iOS for background time when the app leaves while its clients have any.
        public int RequestsInFlight => _requestsInFlight;

        /// A number that changes with the token the requests carry (a sign-in, a sign-out, another account), without
        /// keeping the token: ScanCapture holds the keyframes a sign-in refused until it changes.
        internal int TokenStamp => StampOf(_bearerToken());

        /// The stamp of <paramref name="token"/> (null or empty: none), as TokenStamp and ApiResult.TokenStamp give it.
        public static int StampOf(string token) => (token ?? "").GetHashCode();

        /// <summary>
        /// Whether the request <paramref name="refusal"/> reports was sent with another token than this client sends now:
        /// one renewed or replaced since it was sent (a keyframe or an /infer sent before a renewal, and answered after it).
        /// The next request carries the token kept now, so such a refusal says nothing of it. False when the request
        /// carried the token sent now, and for a result that does not say which token it carried.
        /// </summary>
        public bool RefusedAnEarlierToken(ApiResult refusal) => refusal.TokenStamp.HasValue && refusal.TokenStamp.Value != TokenStamp;

        /// POST /sessions with an empty JSON body, as the web client sends it. Calls back with the new session id.
        public IEnumerator CreateSession(Action<ApiResult, string> done)
        {
            if (!TryUrl(ScanServer.SessionsPath, out string url, out ApiResult refused))
            {
                done(refused, null);
                yield break;
            }
            using (var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(ScanServer.CreateSessionJson));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", ScanServer.JsonContentType);
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                int stamp = Authorize(request);
                yield return Send(request);

                ApiResult result = Seen(ApiResult.From(request), stamp);
                string sessionId = null;
                if (result.Ok && !ScanServer.TryParseSessionId(result.Body, out sessionId))
                {
                    // The server's web front answers any route it does not know with its index.html and a 200, so a
                    // reply without a sessionId is the wrong server, not a session.
                    result.Ok = false;
                    result.Error = "the reply has no sessionId: is this the Scan server's address?";
                }
                done(result, sessionId);
            }
        }

        /// POST /sessions/:id/keyframes as multipart { image, meta }, with the depth map as `depth` when there is one
        /// (`meta.depth` describes it; Companion-Scan docs/pipelines/keyframe-depth.md). A failed attempt is retried only
        /// when UploadPolicy allows it, with the web client's back-off. Calls back once, with the last attempt's result: Ok
        /// only when the reply is the server's own for this keyframe (ScanServer.IsKeyframeReply), whatever the status.
        public IEnumerator UploadKeyframe(string sessionId, int index, byte[] jpeg, string metaJson, Action<ApiResult> done,
                                          byte[] depthPng = null, Action onDispatched = null)
        {
            // Bind synchronously, before a coroutine can be delayed by the frame scheduler.
            return UploadBound(sessionId, index, jpeg, metaJson, done, depthPng, _bearerToken() ?? "", _cancelGeneration, onDispatched);
        }

        private IEnumerator UploadBound(string sessionId, int index, byte[] jpeg, string metaJson,
                                        Action<ApiResult> done, byte[] depthPng, string token, int generation, Action onDispatched)
        {
            if (!TryUrl(ScanServer.KeyframesPath(sessionId), out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            ApiResult result = default;
            int noResponses = 0;
            for (int attempt = 0; attempt < UploadPolicy.Attempts; attempt++)
            {
                // Compare the exact transient value. Never persist it with a pending frame.
                if (!OwnerCurrent || generation != _cancelGeneration || token != (_bearerToken() ?? ""))
                {
                    done(ApiResult.Refused("The capture session changed. Keep this frame on the device."));
                    yield break;
                }
                var form = new List<IMultipartFormSection>
                {
                    new MultipartFormFileSection(ScanServer.ImagePart, jpeg, ScanServer.UploadFileName(index), ScanServer.JpegType),
                    new MultipartFormDataSection(ScanServer.MetaPart, metaJson),
                };
                if (depthPng != null) form.Add(new MultipartFormFileSection(ScanServer.DepthPart, depthPng, ScanServer.DepthUploadFileName(index), ScanServer.PngType));
                using (UnityWebRequest request = UnityWebRequest.Post(url, form))
                {
                    request.timeout = UploadPolicy.UploadTimeoutSeconds;
                    if (token.Length > 0) request.SetRequestHeader("Authorization", "Bearer " + token);
                    int stamp = StampOf(token);
                    _inflight = request;
                    UnityWebRequestAsyncOperation sending = Send(request);
                    // Detection may run concurrently, only once and only after dispatch. A failed
                    // listener must never interrupt the upload, its retries or the queue handoff.
                    if (attempt == 0 && onDispatched != null)
                    {
                        try { onDispatched(); }
                        catch (Exception e) { Debug.LogWarning("[scan] keyframe listener failed: " + e.GetType().Name); }
                    }
                    yield return sending;
                    _inflight = null;
                    if (token != (_bearerToken() ?? ""))
                    {
                        done(new ApiResult { Error = "Sign-in changed during upload.", TokenStamp = stamp });
                        yield break;
                    }
                    result = Seen(ApiResult.From(request), stamp);
                }

                if (result.Ok || generation != _cancelGeneration || !UploadPolicy.IsRetryable(result.Status)) break;
                noResponses = result.Status == 0 ? noResponses + 1 : 0;
                if (UploadPolicy.ShouldCheckSignIn(noResponses))
                {
                    ApiResult refusal = default;
                    yield return SignInRefusal(generation, r => refusal = r);
                    // Cancelled while the check was out (consent withdrawn, or Stop's drain ran out): nothing more is
                    // reported, whatever the check found.
                    if (generation != _cancelGeneration) break;
                    if (refusal.Status != 0)
                    {
                        result = SignInRefused(refusal);
                        break;
                    }
                }
                yield return new WaitForSecondsRealtime(UploadPolicy.BackoffSeconds(attempt));
                if (generation != _cancelGeneration) break;
            }
            if (result.Ok && !ScanServer.IsKeyframeReply(result.Body, index))
            {
                // Something else answers at the address (the server's web front, a network's sign-in page): the server does
                // not have the keyframe.
                result.Ok = false;
                result.Error = "the reply is not the keyframe's: is this the Scan server's address?";
            }
            done(result);
        }

        /// POST /sessions/:id/finalize with an empty JSON object: the server counts the keyframes it holds.
        public IEnumerator FinalizeSession(string sessionId, Action<ApiResult> done)
        {
            yield return FinalizeSession(sessionId, "{}", done);
        }

        /// POST /sessions/:id/finalize with a body (ScanServer.FinalizeJson): the GLB the session made and its counts. One
        /// that lands also forgets the session's pending record (ScanCapture.Pending), whichever code sent it: Stop, the
        /// next launch's retry, or a later finalize of the same session naming another copy of its scan. Otherwise a
        /// record a failed finalize left would be sent at the next launch over the newer one. A record that owes a model
        /// stays: it is still to be sent. The copies of the scan the named one replaced (PendingFinalize.Replaced) are
        /// then deleted, after <paramref name="done"/> and before this ends, unless the change is too long ago or nothing says
        /// when it was made (PendingFinalizeStore.MayReplace), or the server does not say that it has the named one (HasScan):
        /// it finalizes a session without looking for that, someone may have deleted it there since, and an earlier copy would
        /// then be the last. <paramref name="replaced"/> gets the name of each, what became of it, and the answer to its delete
        /// if one was sent. Only the session's own record in the reply says that the finalize landed (ScanServer.IsFinalizedRecord):
        /// something else may answer 200 at the address.
        public IEnumerator FinalizeSession(string sessionId, string bodyJson, Action<ApiResult> done,
                                           Action<string, ReplacedCopy, ApiResult> replaced = null)
        {
            if (!TryUrl(ScanServer.FinalizePath(sessionId), out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            var earlier = new List<string>();
            DateTime? changedAtUtc = null;
            string named = null;
            using (var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(string.IsNullOrEmpty(bodyJson) ? "{}" : bodyJson));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", ScanServer.JsonContentType);
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                int stamp = Authorize(request);
                yield return Send(request);
                ApiResult result = Seen(ApiResult.From(request), stamp);
                if (result.Ok && !ScanServer.IsFinalizedRecord(result.Body, sessionId))
                {
                    result.Ok = false;
                    result.Error = "the reply is not the finalized session's record: is this the Scan server's address?";
                }
                if (result.Ok)
                {
                    JsonText.TryGetString(bodyJson ?? "", "glbFilename", out named);
                    // Nothing is left to send of it, and Withdraw can still delete it.
                    PendingFinalize landed = ScanCapture.Pending.Find(sessionId);
                    if (landed?.Server == Address) ScanCapture.KeepWithdrawable(landed, named);
                    earlier = ScanCapture.Pending.TakeReplaced(sessionId, Address, named, out changedAtUtc);
                    ScanCapture.Pending.Finalized(sessionId, Address, named);
                }
                done(result);
            }
            if (earlier.Count == 0) yield break;
            // Nothing names an earlier copy now. One that stays is left on the server.
            bool? newer = null;
            yield return HasScan(named, has => newer = has);
            foreach (string copy in earlier)
            {
                // Looked at again for each: the app may have been away for hours while the last answer was out.
                bool soon = PendingFinalizeStore.MayReplace(changedAtUtc, UtcNowForTests?.Invoke() ?? DateTime.UtcNow);
                if (newer != true || !soon)
                {
                    Debug.Log("[scan] the earlier copy " + copy + " of session " + sessionId + " stays on the server: " +
                              (newer == false ? "the server does not have " + named + ", which was to replace it"
                               : newer == null ? "the server did not say that it has " + named + ", which replaces it"
                               : (changedAtUtc == null ? "nothing says when the change that replaces it was made, "
                                  : "the change that replaces it was made more than " + PendingFinalizeStore.ReplaceMinutes + " minutes ago, ") +
                                 "and the copy may have been worked with since"));
                    replaced?.Invoke(copy, newer == false ? ReplacedCopy.NewerGone : newer == null ? ReplacedCopy.NewerUnknown : ReplacedCopy.Stays,
                                     default);
                    continue;
                }
                ApiResult removed = default;
                yield return DeleteScan(copy, r => removed = r);
                if (PendingWithdrawalStore.Verdict(WithdrawnKind.Scan, removed.Ok, removed.Status, removed.Body) != DeleteVerdict.Done)
                {
                    Debug.LogWarning("[scan] an earlier copy of session " + sessionId + " is still on the server (" + removed.Describe() + ")");
                }
                replaced?.Invoke(copy, ReplacedCopy.DeleteSent, removed);
            }
        }

        /// Tests only: the clock that says whether an earlier copy may still go (PendingFinalizeStore.MayReplace).
        internal static Func<DateTime> UtcNowForTests;

        /// HEAD /scans/:filename: whether the server has the scan stored as <paramref name="filename"/>. Calls back with true
        /// only for the answer that would bring the GLB (200, as ScanServer.GlbType), with false for a 404, and with null when
        /// the answer says neither: none, a sign-in, or something else at the address.
        public IEnumerator HasScan(string filename, Action<bool?> done)
        {
            if (!TryUrl(ScanServer.ScanPath(filename), out string url, out _))
            {
                done(null);
                yield break;
            }
            using (UnityWebRequest request = UnityWebRequest.Head(url))
            {
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                int stamp = Authorize(request);
                yield return Send(request);
                ApiResult result = Seen(ApiResult.From(request), stamp);
                string type = request.GetResponseHeader("Content-Type") ?? "";
                if (result.Ok && type.StartsWith(ScanServer.GlbType, StringComparison.OrdinalIgnoreCase)) done(true);
                else done(result.Status == 404 ? false : (bool?)null);
            }
        }

        /// Seconds the scan upload may take (UploadPolicy.ScanUploadTimeoutSeconds).
        public const int ScanUploadTimeoutSeconds = UploadPolicy.ScanUploadTimeoutSeconds;

        /// POST /upload-scan as multipart { file (the GLB), metadata (the sidecar JSON) }, as the web client sends a scan.
        /// Calls back with the result and the stored file name (null when the reply has none). Retried as a keyframe is.
        /// CancelUploads stops the retries, but aborts the upload only while its body is still being sent. Every attempt
        /// names the upload with the same Idempotency-Key (ScanServer.UploadKey, from <paramref name="sessionId"/> and the
        /// GLB), so a retry of an upload whose reply was lost gets that reply and is not stored a second time.
        public IEnumerator UploadScan(byte[] glb, string fileName, string metadataJson, Action<ApiResult, string> done,
                                      string sessionId = null)
        {
            return UploadBoundScan(glb, fileName, metadataJson, done, sessionId, _bearerToken() ?? "", _cancelGeneration);
        }

        private IEnumerator UploadBoundScan(byte[] glb, string fileName, string metadataJson, Action<ApiResult, string> done,
                                             string sessionId, string token, int generation)
        {
            if (glb == null || glb.Length == 0)
            {
                done(ApiResult.Refused("no GLB to upload"), null);
                yield break;
            }
            if (glb.LongLength > ScanServer.MaxScanBytes)
            {
                done(ApiResult.Refused("the GLB is larger than the server takes (" + glb.LongLength + " bytes, at most " + ScanServer.MaxScanBytes + ")"), null);
                yield break;
            }
            if (!TryUrl(ScanServer.UploadScanPath, out string url, out ApiResult refused))
            {
                done(refused, null);
                yield break;
            }
            string key = ScanServer.UploadKey(sessionId, glb);
            ApiResult result = default;
            int noResponses = 0;
            for (int attempt = 0; attempt < UploadPolicy.Attempts; attempt++)
            {
                if (!OwnerCurrent || generation != _cancelGeneration || token != (_bearerToken() ?? ""))
                {
                    done(ApiResult.Refused("The capture session changed. Keep this scan on the device."), null);
                    yield break;
                }
                var form = new List<IMultipartFormSection>
                {
                    new MultipartFormFileSection(ScanServer.ScanFilePart, glb, fileName, ScanServer.GlbType),
                    new MultipartFormDataSection(ScanServer.ScanMetadataPart, metadataJson ?? "{}"),
                };
                using (UnityWebRequest request = UnityWebRequest.Post(url, form))
                {
                    request.timeout = ScanUploadTimeoutSeconds;
                    request.SetRequestHeader(ScanServer.UploadKeyHeader, key);
                    if (token.Length > 0) request.SetRequestHeader("Authorization", "Bearer " + token);
                    int stamp = StampOf(token);
                    _scanUpload = request;
                    UnityWebRequestAsyncOperation sending = Send(request);
                    // Let go when the request ends, as RequestsInFlight is, whatever becomes of this coroutine.
                    sending.completed += _ =>
                    {
                        if (_scanUpload == request) _scanUpload = null;
                    };
                    yield return sending;
                    if (_scanUpload == request) _scanUpload = null; // before the request is disposed, whichever comes first
                    if (token != (_bearerToken() ?? ""))
                    {
                        done(new ApiResult { Error = "Sign-in changed during upload.", TokenStamp = stamp }, null);
                        yield break;
                    }
                    result = Seen(ApiResult.From(request), stamp);
                }
                if (result.Ok || generation != _cancelGeneration || !UploadPolicy.IsRetryable(result.Status)) break;
                noResponses = result.Status == 0 ? noResponses + 1 : 0;
                if (UploadPolicy.ShouldCheckSignIn(noResponses))
                {
                    ApiResult refusal = default;
                    yield return SignInRefusal(generation, r => refusal = r);
                    if (generation != _cancelGeneration) break; // cancelled while the check was out: nothing more is reported
                    if (refusal.Status != 0)
                    {
                        result = SignInRefused(refusal);
                        break;
                    }
                }
                yield return new WaitForSecondsRealtime(UploadPolicy.BackoffSeconds(attempt));
                if (generation != _cancelGeneration) break;
            }
            string stored = null;
            if (result.Ok && !ScanServer.TryParseUploadReply(result.Body, out stored))
            {
                result.Ok = false;
                result.Error = "the reply names no stored scan: is this the Scan server's address?";
            }
            done(result, stored);
        }

        /// DELETE /scans/:filename: the uploaded scan, its sidecar and the sessions only it names. 404 means already gone;
        /// 202 that a job still works on the scan, and the server deletes it once that job has ended (asked again, 202 until
        /// then and 404 after). Ok is true for both 200 and 202: PendingWithdrawalStore.Verdict tells them apart.
        public IEnumerator DeleteScan(string filename, Action<ApiResult> done)
        {
            if (!TryUrl(ScanServer.ScanPath(filename), out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            using (var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbDELETE))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = UploadPolicy.DeleteTimeoutSeconds;
                int stamp = Authorize(request);
                yield return Send(request);
                done(Seen(ApiResult.From(request), stamp));
            }
        }

        /// POSTs one image as multipart `image` (with any extra text fields) to `path` on this server, and calls back with
        /// the reply: the Scan server's vision model (`POST /infer`) takes a keyframe this way. Not retried: the caller has
        /// the next frame.
        public IEnumerator PostImage(string path, byte[] jpeg, string fileName, IList<KeyValuePair<string, string>> fields,
                                     int timeoutSeconds, Action<ApiResult> done)
        {
            if (jpeg == null || jpeg.Length == 0)
            {
                done(ApiResult.Refused("no image"));
                yield break;
            }
            if (!TryUrl(path, out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            var form = new List<IMultipartFormSection> { new MultipartFormFileSection(ScanServer.ImagePart, jpeg, fileName, ScanServer.JpegType) };
            if (fields != null)
            {
                foreach (KeyValuePair<string, string> field in fields)
                {
                    if (!string.IsNullOrEmpty(field.Key) && field.Value != null) form.Add(new MultipartFormDataSection(field.Key, field.Value));
                }
            }
            using (UnityWebRequest request = UnityWebRequest.Post(url, form))
            {
                request.timeout = timeoutSeconds;
                int stamp = Authorize(request);
                yield return Send(request);
                done(Seen(ApiResult.From(request), stamp));
            }
        }

        /// DELETE /sessions/:id, which removes that session's frames: the consent withdrawal. 404 means already gone; 202 that
        /// a job still reads the frames, and the server deletes them once it has ended (404 when asked after that). With
        /// <paramref name="withScans"/> (ScanServer.WithScansQuery) the server deletes every scan made from the session too, as
        /// DELETE /scans/:filename would, the one whose sidecar names the session among them: so a scan stored after its
        /// upload's reply was lost goes as well. It answers 202 then also while such a scan is still being stored, 200 when
        /// it deleted something and 404 when nothing was there.
        public IEnumerator DeleteSession(string sessionId, Action<ApiResult> done, bool withScans = false)
        {
            if (!TryUrl(ScanServer.SessionPath(sessionId) + (withScans ? ScanServer.WithScansQuery : ""), out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            using (var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbDELETE))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = UploadPolicy.DeleteTimeoutSeconds;
                int stamp = Authorize(request);
                yield return Send(request);
                done(Seen(ApiResult.From(request), stamp));
            }
        }

        /// GET /sessions: every session record, as JSON text (the macOS viewer's list).
        public IEnumerator ListSessions(Action<ApiResult> done)
        {
            yield return Get(ScanServer.SessionsPath, done);
        }

        /// GET /sessions/:id: one session record, as JSON text, with the indices of the keyframes it holds
        /// (SessionKeyframes reads them).
        public IEnumerator GetSession(string sessionId, Action<ApiResult> done)
        {
            yield return Get(ScanServer.SessionPath(sessionId), done);
        }

        /// GET /projects: the server's Places, as JSON text (ScanServer.TryParsePlaces reads them): where the app's scans go.
        public IEnumerator ListPlaces(Action<ApiResult> done)
        {
            yield return Get(ScanServer.ProjectsPath, done);
        }

        /// GET /worlds/:slug/scans/:scanId/geo-pose: where a scan is on Earth, as JSON text (ScanServer.TryParseScanGeoPose
        /// reads it). The scan is named by its id or its uploaded file name.
        public IEnumerator GetScanGeoPose(string worldSlug, string scanId, Action<ApiResult> done)
        {
            yield return Get(ScanServer.ScanGeoPosePath(worldSlug, scanId), done);
        }

        /// GET /sessions/:id/keyframes/kf-NNNNN.jpg: one keyframe's JPEG, in the result's bytes callback.
        public IEnumerator GetKeyframeImage(string sessionId, int index, Action<ApiResult, byte[]> done)
        {
            if (!TryUrl(ScanServer.KeyframeImagePath(sessionId, index), out string url, out ApiResult refused))
            {
                done(refused, null);
                yield break;
            }
            using (UnityWebRequest request = UnityWebRequest.Get(url))
            {
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                int stamp = Authorize(request);
                yield return Send(request);
                ApiResult result = Seen(ApiResult.From(request), stamp);
                result.Body = null;
                done(result, result.Ok ? request.downloadHandler.data : null);
            }
        }

        /// GET /health: whether the server answers, and its vision model's state. Sends no token: the route is open.
        public IEnumerator CheckHealth(Action<ApiResult> done)
        {
            if (!TryUrl(ScanServer.HealthPath, out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            using (UnityWebRequest request = UnityWebRequest.Get(url))
            {
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                yield return Send(request);
                done(ApiResult.From(request));
            }
        }

        /// Stops any upload from retrying, and aborts every keyframe upload in flight, and any sign-in check an upload has
        /// out. Used when consent is withdrawn. The scan upload in flight is aborted only while its body is still being sent:
        /// once the last byte is out, the server may store the scan under a name only its reply carries, so the reply is let
        /// come (ScanUploadLanding), and the withdrawal deletes the scan by that name (review 2026-12-02, C-01).
        public void CancelUploads()
        {
            _cancelGeneration++;
            // Each upload still on its way, not only the last one sent: one that has ended may be disposed already.
            foreach (UnityWebRequestAsyncOperation upload in _uploads.ToArray())
            {
                if (!upload.isDone) upload.webRequest.Abort();
            }
            if (_scanUpload != null && !BodySent(_scanUpload)) _scanUpload.Abort();
        }

        /// True while a scan upload whose body is all sent waits for its reply: CancelUploads lets it finish.
        public bool ScanUploadLanding => _scanUpload != null && BodySent(_scanUpload);

        /// Whether the last byte of <paramref name="request"/>'s body is out: Unity's uploadProgress is -1 until it starts
        /// sending, and 1 once it has sent it all.
        private static bool BodySent(UnityWebRequest request) => request.uploadProgress >= 1f;

        private IEnumerator Get(string path, Action<ApiResult> done)
        {
            if (!TryUrl(path, out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            using (UnityWebRequest request = UnityWebRequest.Get(url))
            {
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                int stamp = Authorize(request);
                yield return Send(request);
                done(Seen(ApiResult.From(request), stamp));
            }
        }

        /// Asks the server whether an upload that got no response was refused for want of a sign-in: `/authenticate/status`
        /// (open) says whether sign-in is on, and then `/authenticate/whoami` whether this client's token is good. Calls back
        /// with the whoami answer when it refuses the token (UploadPolicy.IsSignInRefusal), and with no status (0)
        /// otherwise: sign-in off, a good token, or no answer, all of which leave the upload to its own retries. An upload
        /// cancelled since it began (<paramref name="generation"/>) asks nothing more: CancelUploads aborts the question
        /// out, as it does an upload.
        private IEnumerator SignInRefusal(int generation, Action<ApiResult> done)
        {
            ApiResult status = default;
            yield return Ask(ScanServer.SignInStatusPath, false, r => status = r);
            if (generation != _cancelGeneration || !status.Ok || !ScanServer.TryParseSignInStatus(status.Body, out bool signInOn) || !signInOn)
            {
                done(default);
                yield break;
            }
            ApiResult whoAmI = default;
            yield return Ask(ScanServer.WhoAmIPath, true, r => whoAmI = r);
            done(UploadPolicy.IsSignInRefusal(whoAmI.Status) ? whoAmI : default);
        }

        /// A GET for the sign-in check, which reports nothing through Unauthorized itself: the upload that asked does. It is
        /// the request in flight while it is out, so CancelUploads aborts it.
        private IEnumerator Ask(string path, bool authorize, Action<ApiResult> done)
        {
            if (!TryUrl(path, out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            using (UnityWebRequest request = UnityWebRequest.Get(url))
            {
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                int? stamp = authorize ? Authorize(request) : (int?)null;
                _inflight = request;
                yield return Send(request);
                if (_inflight == request) _inflight = null;
                ApiResult result = ApiResult.From(request);
                result.TokenStamp = stamp;
                done(result);
            }
        }

        /// The sign-in check refused the token: reported through Unauthorized whether whoami said 401 or 403 (an account
        /// taken off the server's allowlist, whose uploads its guard answers with 401: server/portal_auth.ts). The app's
        /// own check then drops the token and opens the sign-in (core's DeviceSignIn.HandleUnauthorized).
        private ApiResult SignInRefused(ApiResult refusal)
        {
            Unauthorized?.Invoke(refusal);
            return refusal;
        }

        private bool TryUrl(string path, out string url, out ApiResult refused)
        {
            refused = default;
            url = null;
            if (!OwnerCurrent)
            {
                refused = ApiResult.Refused(ScanQueueOwner.Held);
                return false;
            }
            try
            {
                url = HttpsRequests.UrlFor(_endpoint, path);
                return true;
            }
            catch (InvalidOperationException e)
            {
                refused = ApiResult.Refused(e.Message);
                return false;
            }
        }

        /// Sends <paramref name="request"/>, counted in RequestsInFlight until it ends. The count follows the request's own
        /// completion, so a request whose coroutine was stopped still leaves it when it ends. An upload (the request
        /// _inflight names as it is sent) is listed in _uploads until it ends, the same way.
        private UnityWebRequestAsyncOperation Send(UnityWebRequest request)
        {
            request.redirectLimit = 0;
            UnityWebRequestAsyncOperation sending = request.SendWebRequest();
            _requestsInFlight++;
            bool upload = request == _inflight;
            if (upload) _uploads.Add(sending);
            sending.completed += _ =>
            {
                _requestsInFlight--;
                if (upload) _uploads.Remove(sending);
            };
            return sending;
        }

        /// Puts the token on <paramref name="request"/> (none when there is none), and gives the stamp of the token it put.
        private int Authorize(UnityWebRequest request)
        {
            string token = _bearerToken();
            if (!string.IsNullOrEmpty(token)) request.SetRequestHeader("Authorization", "Bearer " + token);
            return StampOf(token);
        }

        /// Notes on <paramref name="result"/> which token its request carried (<paramref name="stamp"/>), and reports a 401
        /// before the request's own callback sees it.
        private ApiResult Seen(ApiResult result, int stamp)
        {
            result.TokenStamp = stamp;
            if (result.Status == 401) Unauthorized?.Invoke(result);
            return result;
        }
    }
}
