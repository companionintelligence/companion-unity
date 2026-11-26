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
            if (cancellationToken.IsCancellationRequested) return Task.FromResult(HttpReply.Refused("Cancelled."));

            var request = new UnityWebRequest(call.Url, call.Method)
            {
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = call.TimeoutSeconds,
            };
            if (call.Body != null) request.uploadHandler = new UploadHandlerRaw(call.Body);
            foreach (var header in call.Headers) request.SetRequestHeader(header.Key, header.Value);

            var done = new TaskCompletionSource<HttpReply>();
            var registration = cancellationToken.Register(() => { if (!request.isDone) request.Abort(); });
            var operation = request.SendWebRequest();
            operation.completed += _ =>
            {
                registration.Dispose();
                var reply = new HttpReply
                {
                    Status = request.responseCode,
                    Body = request.downloadHandler?.data,
                    Text = request.downloadHandler?.text,
                    Error = request.result == UnityWebRequest.Result.Success ? null : request.error,
                };
                request.Dispose();
                done.TrySetResult(reply);
            };
            return done.Task;
        }
    }
}
