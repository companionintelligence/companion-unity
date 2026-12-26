using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace Companion.Core.Net
{
    /// <summary>
    /// <see cref="IHttpTransport"/> on <see cref="UnityWebRequest"/>. Every request first passes
    /// <see cref="CleartextPolicy.CheckRequestUrl"/>: a release build never sends plain http, whatever resolved the URL.
    /// Call it from the main thread, as UnityWebRequest requires.
    /// </summary>
    public sealed class UnityHttpTransport : IHttpTransport
    {
        public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
        {
            if (call == null) return Task.FromResult(HttpReply.Refused("No request."));
            if (!CleartextPolicy.CheckRequestUrl(call.Url, CleartextPolicy.IsDevelopmentBuild, out var reason))
                return Task.FromResult(HttpReply.Refused("Refusing to send a request: " + reason));
            if (cancellationToken.IsCancellationRequested)
                return Task.FromResult(new HttpReply { Status = 0, Error = "Cancelled.", Cancelled = true });

            var request = new UnityWebRequest(call.Url, call.Method)
            {
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = call.TimeoutSeconds,
                redirectLimit = 0, // Only the checked endpoint may receive credentials or request bodies.
            };
            if (call.Body != null) request.uploadHandler = new UploadHandlerRaw(call.Body);
            foreach (var header in call.Headers) request.SetRequestHeader(header.Key, header.Value);

            var done = new TaskCompletionSource<HttpReply>();
            bool cancelled = false;
            var clock = Stopwatch.StartNew();
            var registration = cancellationToken.Register(() =>
            {
                if (request.isDone) return;
                cancelled = true;
                request.Abort();
            });
            var operation = request.SendWebRequest();
            operation.completed += _ =>
            {
                registration.Dispose();
                bool failed = request.result != UnityWebRequest.Result.Success;
                bool timedOut = failed && !cancelled && IsTimeout(request, clock.Elapsed.TotalSeconds, call.TimeoutSeconds);
                var reply = new HttpReply
                {
                    Status = request.responseCode,
                    Body = request.downloadHandler?.data,
                    Text = request.downloadHandler?.text,
                    Error = failed ? (cancelled ? "Cancelled." : request.error) : null,
                    TimedOut = timedOut,
                    Cancelled = cancelled,
                    Headers = CopyHeaders(request),
                };
                request.Dispose();
                done.TrySetResult(reply);
            };
            return done.Task;
        }

        /// <summary>The response headers, names compared without case (a later duplicate wins), or null when none came.</summary>
        private static System.Collections.Generic.Dictionary<string, string> CopyHeaders(UnityWebRequest request)
        {
            var headers = request.GetResponseHeaders();
            if (headers == null) return null;
            var copy = new System.Collections.Generic.Dictionary<string, string>(headers.Count, System.StringComparer.OrdinalIgnoreCase);
            foreach (var header in headers) copy[header.Key] = header.Value;
            return copy;
        }

        /// <summary>UnityWebRequest reports a timeout as a connection error whose text says so; the clock backs that up.</summary>
        internal static bool IsTimeout(UnityWebRequest request, double elapsedSeconds, int timeoutSeconds)
        {
            if (request.result != UnityWebRequest.Result.ConnectionError) return false;
            var error = request.error ?? string.Empty;
            return error.IndexOf("timeout", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   error.IndexOf("timed out", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   (timeoutSeconds > 0 && elapsedSeconds >= timeoutSeconds);
        }
    }
}
