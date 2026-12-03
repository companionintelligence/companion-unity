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

        public static ApiResult From(UnityWebRequest request)
        {
            return new ApiResult
            {
                Ok = request.result == UnityWebRequest.Result.Success,
                Status = request.responseCode,
                Error = request.error ?? "",
                Body = request.downloadHandler != null ? request.downloadHandler.text : null,
            };
        }

        public static ApiResult Refused(string why)
        {
            return new ApiResult { Ok = false, Status = 0, Error = why };
        }

        public string Describe()
        {
            if (Ok) return "ok";
            string status = Status > 0 ? "HTTP " + Status : "no response";
            return string.IsNullOrEmpty(Error) ? status : status + " (" + Error + ")";
        }
    }

    /// The Scan server's capture-session routes (ScanServer has the table), as coroutines on the main thread. The
    /// address is an EndpointCheck from Companion Core's ServiceEndpoints (CompanionService.ScanServer), so a release
    /// build only ever sends to an https address. From the Aura scaffold's CompanionClient.
    ///
    /// Every request but /health carries `Authorization: Bearer <token>` while there is a token: the app's Companion
    /// Account session on this server (core's CompanionAccount), read at each request, so a sign-in during a scan reaches
    /// its next keyframe. A 401 is reported through Unauthorized, so the app can offer the sign-in.
    public sealed class ScanServerClient
    {
        private readonly EndpointCheck _endpoint;
        private readonly Func<string> _bearerToken;
        private UnityWebRequest _inflight;
        private int _cancelGeneration;
        private int _requestsInFlight;

        /// A client that sends <paramref name="bearerToken"/> (when not empty) with each request.
        public ScanServerClient(EndpointCheck endpoint, string bearerToken)
        {
            _endpoint = endpoint;
            string token = bearerToken ?? "";
            _bearerToken = () => token;
        }

        /// A client that asks <paramref name="bearerToken"/> for the token at each request (null or empty: none is sent).
        public ScanServerClient(EndpointCheck endpoint, Func<string> bearerToken)
        {
            _endpoint = endpoint;
            _bearerToken = bearerToken ?? (() => "");
        }

        /// Raised when the server answers a request with 401 (on the main thread), before the request's own callback.
        public event Action<ApiResult> Unauthorized;

        public bool IsUsable => _endpoint.IsUsable;
        public string Address => _endpoint.UrlOrUnavailable("Scan server");
        public string Problem => _endpoint.IsUsable ? null : _endpoint.ToString();

        /// Requests this client has sent that have not ended yet (answered, failed or aborted), on any route and whichever
        /// code sent them. ScanCapture asks iOS for background time when the app leaves while its clients have any.
        public int RequestsInFlight => _requestsInFlight;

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
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes("{}"));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                Authorize(request);
                yield return Send(request);

                ApiResult result = Seen(ApiResult.From(request));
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
        /// when UploadPolicy allows it, with the web client's back-off. Calls back once, with the last attempt's result.
        public IEnumerator UploadKeyframe(string sessionId, int index, byte[] jpeg, string metaJson, Action<ApiResult> done,
                                          byte[] depthPng = null)
        {
            if (!TryUrl(ScanServer.KeyframesPath(sessionId), out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            int generation = _cancelGeneration;
            ApiResult result = default;
            for (int attempt = 0; attempt < UploadPolicy.Attempts; attempt++)
            {
                var form = new List<IMultipartFormSection>
                {
                    new MultipartFormFileSection("image", jpeg, ScanServer.UploadFileName(index), "image/jpeg"),
                    new MultipartFormDataSection("meta", metaJson),
                };
                if (depthPng != null) form.Add(new MultipartFormFileSection("depth", depthPng, ScanServer.DepthUploadFileName(index), "image/png"));
                using (UnityWebRequest request = UnityWebRequest.Post(url, form))
                {
                    request.timeout = UploadPolicy.UploadTimeoutSeconds;
                    Authorize(request);
                    _inflight = request;
                    yield return Send(request);
                    _inflight = null;
                    result = Seen(ApiResult.From(request));
                }

                if (result.Ok || generation != _cancelGeneration || !UploadPolicy.IsRetryable(result.Status)) break;
                yield return new WaitForSecondsRealtime(UploadPolicy.BackoffSeconds(attempt));
                if (generation != _cancelGeneration) break;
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
        /// record a failed finalize left would be sent at the next launch over the newer one.
        public IEnumerator FinalizeSession(string sessionId, string bodyJson, Action<ApiResult> done)
        {
            if (!TryUrl(ScanServer.FinalizePath(sessionId), out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            using (var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(string.IsNullOrEmpty(bodyJson) ? "{}" : bodyJson));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                Authorize(request);
                yield return Send(request);
                ApiResult result = Seen(ApiResult.From(request));
                if (result.Ok) ScanCapture.Pending.Remove(sessionId, Address);
                done(result);
            }
        }

        /// Seconds the scan upload may take: a room mesh makes the GLB a few megabytes, which a slow tailnet hop needs time for.
        public const int ScanUploadTimeoutSeconds = 180;

        /// POST /upload-scan as multipart { file (the GLB), metadata (the sidecar JSON) }, as the web client sends a scan.
        /// Calls back with the result and the stored file name (null when the reply has none). Retried as a keyframe is.
        public IEnumerator UploadScan(byte[] glb, string fileName, string metadataJson, Action<ApiResult, string> done)
        {
            if (glb == null || glb.Length == 0)
            {
                done(ApiResult.Refused("no GLB to upload"), null);
                yield break;
            }
            if (glb.LongLength > ScanServer.MaxScanBytes)
            {
                done(ApiResult.Refused("the GLB is larger than the server takes (" + glb.LongLength + " bytes)"), null);
                yield break;
            }
            if (!TryUrl(ScanServer.UploadScanPath, out string url, out ApiResult refused))
            {
                done(refused, null);
                yield break;
            }
            int generation = _cancelGeneration;
            ApiResult result = default;
            for (int attempt = 0; attempt < UploadPolicy.Attempts; attempt++)
            {
                var form = new List<IMultipartFormSection>
                {
                    new MultipartFormFileSection("file", glb, fileName, "model/gltf-binary"),
                    new MultipartFormDataSection("metadata", metadataJson ?? "{}"),
                };
                using (UnityWebRequest request = UnityWebRequest.Post(url, form))
                {
                    request.timeout = ScanUploadTimeoutSeconds;
                    Authorize(request);
                    _inflight = request;
                    yield return Send(request);
                    _inflight = null;
                    result = Seen(ApiResult.From(request));
                }
                if (result.Ok || generation != _cancelGeneration || !UploadPolicy.IsRetryable(result.Status)) break;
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

        /// DELETE /scans/:filename: the uploaded scan, its sidecar and the sessions only it names. 404 means already gone.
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
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                Authorize(request);
                yield return Send(request);
                done(Seen(ApiResult.From(request)));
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
            var form = new List<IMultipartFormSection> { new MultipartFormFileSection("image", jpeg, fileName, "image/jpeg") };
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
                Authorize(request);
                yield return Send(request);
                done(Seen(ApiResult.From(request)));
            }
        }

        /// DELETE /sessions/:id, which removes that session's frames: the consent withdrawal. 404 means already gone.
        public IEnumerator DeleteSession(string sessionId, Action<ApiResult> done)
        {
            if (!TryUrl(ScanServer.SessionPath(sessionId), out string url, out ApiResult refused))
            {
                done(refused);
                yield break;
            }
            using (var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbDELETE))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = UploadPolicy.ControlTimeoutSeconds;
                Authorize(request);
                yield return Send(request);
                done(Seen(ApiResult.From(request)));
            }
        }

        /// GET /sessions: every session record, as JSON text (the macOS viewer's list).
        public IEnumerator ListSessions(Action<ApiResult> done)
        {
            yield return Get(ScanServer.SessionsPath, done);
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
                Authorize(request);
                yield return Send(request);
                ApiResult result = Seen(ApiResult.From(request));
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

        /// Aborts the upload in flight, and stops any upload from retrying. Used when consent is withdrawn.
        public void CancelUploads()
        {
            _cancelGeneration++;
            if (_inflight != null) _inflight.Abort();
        }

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
                Authorize(request);
                yield return Send(request);
                done(Seen(ApiResult.From(request)));
            }
        }

        private bool TryUrl(string path, out string url, out ApiResult refused)
        {
            refused = default;
            url = null;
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
        /// completion, so a request whose coroutine was stopped still leaves it when it ends.
        private UnityWebRequestAsyncOperation Send(UnityWebRequest request)
        {
            UnityWebRequestAsyncOperation sending = request.SendWebRequest();
            _requestsInFlight++;
            sending.completed += _ => _requestsInFlight--;
            return sending;
        }

        private void Authorize(UnityWebRequest request)
        {
            string token = _bearerToken();
            if (!string.IsNullOrEmpty(token)) request.SetRequestHeader("Authorization", "Bearer " + token);
        }

        /// Reports a 401 before the request's own callback sees it.
        private ApiResult Seen(ApiResult result)
        {
            if (result.Status == 401) Unauthorized?.Invoke(result);
            return result;
        }
    }
}
