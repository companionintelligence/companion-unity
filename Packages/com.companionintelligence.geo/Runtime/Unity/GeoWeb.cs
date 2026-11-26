using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Net;
using UnityEngine;
using UnityEngine.Networking;

namespace Companion.Geo.Unity
{
    /// <summary>A finished request: the status and body, or why there is none.</summary>
    public readonly struct WebReply
    {
        public readonly long Status;
        public readonly string Body;
        /// <summary>Null when the server answered, whatever the status.</summary>
        public readonly string NetworkError;

        public WebReply(long status, string body, string networkError)
        {
            Status = status;
            Body = body;
            NetworkError = networkError;
        }

        public bool Ok => NetworkError == null && Status >= 200 && Status < 300;

        public string Describe() => NetworkError ?? ("HTTP " + Status);
    }

    /// <summary>
    /// The geo package's requests, through Companion Core's transport policy (<see cref="CleartextPolicy"/> and
    /// <see cref="HttpsRequests"/>): https always, plain http only to an allow-listed LAN host in a development build. The
    /// fixed public services (Wikipedia, Overpass) are https addresses, and a CI-Server address the user typed goes
    /// through the same check. This is the only file in the package that calls core's networking.
    /// </summary>
    public static class GeoWeb
    {
        public const int TimeoutSeconds = 30;

        /// <summary>Sent to Wikipedia and Overpass, which ask clients to name themselves. No contact details.</summary>
        public const string UserAgent = "CompanionCompass-Unity/0.1";

        /// <summary>
        /// Checks the origin of an absolute URL (scheme, host and port) against the transport policy. Core's endpoints
        /// carry no query string, so the path and query go back on afterwards, unchanged.
        /// </summary>
        public static EndpointCheck Check(string absoluteUrl, string source, out string pathAndQuery)
        {
            Split(absoluteUrl ?? string.Empty, out string origin, out pathAndQuery);
            return CleartextPolicy.Evaluate(origin, CleartextPolicy.IsDevelopmentBuild, CleartextPolicy.DevAllowlist, source);
        }

        /// <summary>"https://host:port" and "/path?query", split by hand so no escape in the query is touched.</summary>
        public static void Split(string absoluteUrl, out string origin, out string pathAndQuery)
        {
            int scheme = absoluteUrl.IndexOf("://", StringComparison.Ordinal);
            int start = scheme < 0 ? 0 : scheme + 3;
            int slash = absoluteUrl.IndexOfAny(new[] { '/', '?', '#' }, start);
            if (slash < 0)
            {
                origin = absoluteUrl;
                pathAndQuery = string.Empty;
                return;
            }
            origin = absoluteUrl.Substring(0, slash);
            pathAndQuery = absoluteUrl.Substring(slash);
            if (pathAndQuery.StartsWith("?", StringComparison.Ordinal)) pathAndQuery = "/" + pathAndQuery;
        }

        public static Task<WebReply> GetAsync(string absoluteUrl, CancellationToken cancel = default, Action<UnityWebRequest> headers = null)
        {
            EndpointCheck check = Check(absoluteUrl, "geo", out string pathAndQuery);
            if (!check.IsUsable) return Task.FromResult(new WebReply(0, null, "refused by the transport policy: " + check));
            var request = HttpsRequests.Get(check, pathAndQuery, TimeoutSeconds);
            return SendAsync(request, cancel, headers);
        }

        public static Task<WebReply> PostAsync(string absoluteUrl, string body, string contentType, CancellationToken cancel = default,
            Action<UnityWebRequest> headers = null)
        {
            EndpointCheck check = Check(absoluteUrl, "geo", out string pathAndQuery);
            if (!check.IsUsable) return Task.FromResult(new WebReply(0, null, "refused by the transport policy: " + check));
            var request = new UnityWebRequest(HttpsRequests.UrlFor(check, pathAndQuery), UnityWebRequest.kHttpVerbPOST)
            {
                uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body ?? string.Empty)),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = TimeoutSeconds,
            };
            request.SetRequestHeader("Content-Type", contentType);
            return SendAsync(request, cancel, headers);
        }

        /// <summary>
        /// Sends a request and completes on Unity's main thread with its reply. The request is disposed. A cancelled
        /// token aborts the request and completes with a network error.
        /// </summary>
        public static Task<WebReply> SendAsync(UnityWebRequest request, CancellationToken cancel = default, Action<UnityWebRequest> headers = null)
        {
            var done = new TaskCompletionSource<WebReply>();
            try
            {
                if (!Application.isEditor || Application.isPlaying)
                {
                    // UnityWebRequest refuses to set User-Agent on some platforms; it is a courtesy, never required.
                    try { request.SetRequestHeader("User-Agent", UserAgent); } catch (Exception) { }
                }
                headers?.Invoke(request);
                UnityWebRequestAsyncOperation operation = request.SendWebRequest();
                CancellationTokenRegistration registration = default;
                if (cancel.CanBeCanceled) registration = cancel.Register(() => { try { request.Abort(); } catch (Exception) { } });
                operation.completed += _ =>
                {
                    registration.Dispose();
                    WebReply reply;
                    if (request.result == UnityWebRequest.Result.ConnectionError || request.result == UnityWebRequest.Result.DataProcessingError)
                        reply = new WebReply(request.responseCode, null, string.IsNullOrEmpty(request.error) ? "no answer" : request.error);
                    else
                        reply = new WebReply(request.responseCode, request.downloadHandler != null ? request.downloadHandler.text : null, null);
                    request.Dispose();
                    done.TrySetResult(reply);
                };
            }
            catch (Exception e)
            {
                request.Dispose();
                done.TrySetResult(new WebReply(0, null, e.Message));
            }
            return done.Task;
        }
    }
}
