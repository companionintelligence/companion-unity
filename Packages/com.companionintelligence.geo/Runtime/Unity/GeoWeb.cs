using System;
using System.Collections.Generic;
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
        /// <summary>The body's bytes (an image), or null.</summary>
        public readonly byte[] Data;

        public WebReply(long status, string body, string networkError, byte[] data = null)
        {
            Status = status;
            Body = body;
            NetworkError = networkError;
            Data = data;
        }

        public bool Ok => NetworkError == null && Status >= 200 && Status < 300;

        public string Describe() => NetworkError ?? ("HTTP " + Status);
    }

    /// <summary>
    /// The geo package's requests, through Companion Core's transport policy (<see cref="CleartextPolicy"/> and
    /// <see cref="HttpsRequests"/>): https always, plain http only to an allow-listed LAN host in a development build. The
    /// fixed public services (Wikipedia, Overpass) are https addresses, and a CI-Server address the user typed goes
    /// through the same check. Only that checked address gets a request: a redirect is an answer like any other, and is
    /// followed only for a public article or picture (<c>publicPage</c>), never with a sign-in, a body or a position. This
    /// is the only file in the package that calls core's networking.
    /// </summary>
    public static class GeoWeb
    {
        public const int TimeoutSeconds = 30;

        /// <summary>
        /// Sent to Wikipedia, Wikimedia's image server and Overpass, which ask clients to name themselves with a way to
        /// reach their maker (Wikimedia's User-Agent policy): the app and its public repository.
        /// </summary>
        public const string UserAgent = "CompanionCompass-Unity/0.2 (https://github.com/companionintelligence/companion-unity)";

        /// <summary>
        /// Tests only: while set, every request goes to it instead of the network (an in-memory server answers), after the
        /// same transport policy check.
        /// </summary>
        internal static IHttpTransport TransportForTests;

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

        /// <summary>
        /// A GET with the given headers (none by default: a media link must carry no credentials).
        /// <paramref name="publicPage"/> follows redirects: only for an address that says nothing about the person.
        /// </summary>
        public static Task<WebReply> GetAsync(string absoluteUrl, CancellationToken cancel = default, IReadOnlyDictionary<string, string> headers = null,
            bool publicPage = false) =>
            Get(absoluteUrl, cancel, headers, binary: false, publicPage);

        /// <summary>
        /// A GET for bytes (an image): the reply's <see cref="WebReply.Data"/>, with no text decoded. No headers are sent.
        /// <paramref name="publicPage"/> as for <see cref="GetAsync"/>.
        /// </summary>
        public static Task<WebReply> GetBytesAsync(string absoluteUrl, CancellationToken cancel = default, bool publicPage = false) =>
            Get(absoluteUrl, cancel, null, binary: true, publicPage);

        private static Task<WebReply> Get(string absoluteUrl, CancellationToken cancel, IReadOnlyDictionary<string, string> headers, bool binary,
            bool publicPage)
        {
            EndpointCheck check = Check(absoluteUrl, "geo", out string pathAndQuery);
            if (!check.IsUsable) return Task.FromResult(new WebReply(0, null, "refused by the transport policy: " + check));
            string url = HttpsRequests.UrlFor(check, pathAndQuery);
            if (TransportForTests != null) return SendForTestsAsync("GET", url, null, null, headers, binary, cancel);
            return SendAsync(GetRequest(check, pathAndQuery, publicPage && headers == null), cancel, headers, binary);
        }

        /// <summary>The GET that is sent. It follows no redirect, but for a public page.</summary>
        internal static UnityWebRequest GetRequest(EndpointCheck check, string pathAndQuery, bool followsRedirects)
        {
            UnityWebRequest request = HttpsRequests.Get(check, pathAndQuery, TimeoutSeconds);
            if (!followsRedirects) request.redirectLimit = 0;
            return request;
        }

        /// <summary>A POST, given up after <paramref name="timeoutSeconds"/> (<see cref="TimeoutSeconds"/> when 0 or less).</summary>
        public static Task<WebReply> PostAsync(string absoluteUrl, string body, string contentType, CancellationToken cancel = default,
            IReadOnlyDictionary<string, string> headers = null, int timeoutSeconds = 0)
        {
            EndpointCheck check = Check(absoluteUrl, "geo", out string pathAndQuery);
            if (!check.IsUsable) return Task.FromResult(new WebReply(0, null, "refused by the transport policy: " + check));
            string url = HttpsRequests.UrlFor(check, pathAndQuery);
            byte[] bytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
            int timeout = timeoutSeconds > 0 ? timeoutSeconds : TimeoutSeconds;
            if (TransportForTests != null) return SendForTestsAsync("POST", url, bytes, contentType, headers, false, cancel, timeout);
            return SendAsync(PostRequest(url, bytes, contentType, timeout), cancel, headers);
        }

        /// <summary>The POST that is sent. It follows no redirect: its body holds a position or a question to the person's Memory.</summary>
        internal static UnityWebRequest PostRequest(string url, byte[] body, string contentType, int timeoutSeconds)
        {
            var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST)
            {
                uploadHandler = new UploadHandlerRaw(body),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = timeoutSeconds,
                redirectLimit = 0,
            };
            request.SetRequestHeader("Content-Type", contentType);
            return request;
        }

        /// <summary>
        /// Sends a request and completes on Unity's main thread with its reply. The request is disposed. A cancelled
        /// token aborts the request and completes with a network error.
        /// </summary>
        public static Task<WebReply> SendAsync(UnityWebRequest request, CancellationToken cancel = default, IReadOnlyDictionary<string, string> headers = null,
            bool binary = false)
        {
            var done = new TaskCompletionSource<WebReply>();
            try
            {
                if (!Application.isEditor || Application.isPlaying)
                {
                    // UnityWebRequest refuses to set User-Agent on some platforms; it is a courtesy, never required.
                    try { request.SetRequestHeader("User-Agent", UserAgent); } catch (Exception) { }
                }
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers) request.SetRequestHeader(header.Key, header.Value);
                }
                UnityWebRequestAsyncOperation operation = request.SendWebRequest();
                CancellationTokenRegistration registration = default;
                if (cancel.CanBeCanceled) registration = cancel.Register(() => { try { request.Abort(); } catch (Exception) { } });
                operation.completed += _ =>
                {
                    registration.Dispose();
                    WebReply reply;
                    if (request.result == UnityWebRequest.Result.ConnectionError || request.result == UnityWebRequest.Result.DataProcessingError)
                        reply = new WebReply(request.responseCode, null, string.IsNullOrEmpty(request.error) ? "no answer" : request.error);
                    else if (binary)
                        reply = new WebReply(request.responseCode, null, null, request.downloadHandler != null ? request.downloadHandler.data : null);
                    else
                        reply = new WebReply(request.responseCode, request.downloadHandler != null ? request.downloadHandler.text : null, null,
                            request.downloadHandler != null ? request.downloadHandler.data : null);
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

        private static async Task<WebReply> SendForTestsAsync(string method, string url, byte[] body, string contentType,
            IReadOnlyDictionary<string, string> headers, bool binary, CancellationToken cancel, int timeoutSeconds = TimeoutSeconds)
        {
            var call = new HttpCall { Method = method, Url = url, Body = body, TimeoutSeconds = timeoutSeconds };
            call.Headers["User-Agent"] = UserAgent;
            if (contentType != null) call.Headers["Content-Type"] = contentType;
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> header in headers) call.Headers[header.Key] = header.Value;
            }
            HttpReply reply = await TransportForTests.SendAsync(call, cancel);
            if (reply == null || reply.Status == 0) return new WebReply(0, null, reply?.Error ?? "no answer");
            string text = binary ? null : reply.Text ?? (reply.Body != null ? Encoding.UTF8.GetString(reply.Body) : null);
            return new WebReply(reply.Status, text, null, reply.Body);
        }
    }
}
