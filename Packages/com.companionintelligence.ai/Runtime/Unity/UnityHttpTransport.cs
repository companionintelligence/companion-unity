using System;
using Companion.Diagnostics;
using Companion.Net;
using UnityEngine.Networking;

namespace Companion.AI.Unity
{
    /// <summary>
    /// The HTTP seam on UnityWebRequest. Every answer comes back on the main thread (the request's
    /// <c>completed</c> event), exactly once. Before sending, it checks the URL once more against the transport policy
    /// (<see cref="TransportGuard"/>): https, or http only to an allow-listed LAN host in a development build, so a
    /// client bug cannot send a prompt, audio or an image in cleartext. UnityWebRequest on Android ignores the network
    /// security config, so this check and the policy are the gate.
    /// </summary>
    public sealed class UnityHttpTransport : IHttpTransport
    {
        public static readonly UnityHttpTransport Shared = new UnityHttpTransport();

        private sealed class Call : IHttpCall
        {
            public UnityWebRequest Request;
            public bool Aborted;
            public bool Done;
            public bool IsDone => Done;

            public void Abort()
            {
                if (Done || Request == null) return;
                Aborted = true;
                Request.Abort(); // completes the operation; the callback reports the abort
            }
        }

        public IHttpCall Send(HttpRequest request, Action<HttpResponse> done)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (done == null) throw new ArgumentNullException(nameof(done));

            if (!TransportGuard.Allows(request.Url, out string reason))
            {
                Log.Warning("[Http] Refused " + request.Method + " to " + SafeHost(request.Url) + ": " + reason);
                done(HttpResponse.Failed("refused: " + reason));
                return CompletedCall.Instance;
            }

            var web = new UnityWebRequest(request.Url, request.Method)
            {
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = request.TimeoutSeconds,
            };
            if (request.Body != null)
            {
                web.uploadHandler = new UploadHandlerRaw(request.Body) { contentType = request.ContentType };
                if (request.ContentType != null) web.SetRequestHeader("Content-Type", request.ContentType);
            }
            foreach (var header in request.Headers) web.SetRequestHeader(header.Key, header.Value);

            var call = new Call { Request = web };
            var started = UnityEngine.Time.realtimeSinceStartupAsDouble;
            var operation = web.SendWebRequest();
            operation.completed += _ =>
            {
                if (call.Done) return;
                call.Done = true;
                HttpResponse response;
                try
                {
                    response = Read(web, call.Aborted, UnityEngine.Time.realtimeSinceStartupAsDouble - started, request.TimeoutSeconds);
                }
                finally
                {
                    web.Dispose();
                }
                done(response);
            };
            return call;
        }

        private static HttpResponse Read(UnityWebRequest web, bool aborted, double elapsed, int timeoutSeconds)
        {
            byte[] body = web.downloadHandler != null ? web.downloadHandler.data : null;
            long status = web.responseCode;
            switch (web.result)
            {
                case UnityWebRequest.Result.Success:
                    return new HttpResponse(status, body, null);
                case UnityWebRequest.Result.ProtocolError:
                    return new HttpResponse(status, body, web.error ?? "HTTP " + status);
                default:
                    if (aborted) return new HttpResponse(0, null, "aborted", true);
                    bool timedOut = (web.error != null && web.error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0)
                                    || elapsed >= timeoutSeconds - 0.05;
                    return new HttpResponse(status, body, web.error ?? "request failed", false, timedOut);
            }
        }

        // Logs name the host only: a URL can carry a path the user typed.
        private static string SafeHost(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Scheme + "://" + uri.Host : "(not a URL)";
    }
}
