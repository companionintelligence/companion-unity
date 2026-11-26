using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Net;

namespace Companion.AI.Net
{
    /// <summary>
    /// The ai clients' use of the core package's HTTP seam (<see cref="IHttpTransport"/>, <see cref="HttpCall"/>,
    /// <see cref="HttpReply"/>): requests with a timeout in seconds, and the outcomes a user is told apart.
    /// <para><b>Threading.</b> <see cref="Send"/> runs its callback inline on the thread that completes the transport's
    /// task (<c>ContinueWith</c>, <c>ExecuteSynchronously</c>, the default scheduler). Core's <c>UnityHttpTransport</c>
    /// completes it on the main thread (UnityWebRequest's <c>completed</c> event), and a test's fake completes it on the
    /// test's thread, so the same code runs unchanged in the player, in Unity's Test Runner and in the .NET harness, without
    /// locks. Not <c>await</c>: on Unity's main thread an <c>await ... ConfigureAwait(false)</c> continuation is not inlined
    /// (a SynchronizationContext is present) and goes to the thread pool, off the main thread; a plain <c>await</c> posts
    /// it to the next frame, which a test cannot see. Found by the first EditMode run on 2026-11-25.</para>
    /// </summary>
    public static class AiHttp
    {
        /// <summary>Whole seconds of at least one, rounded up, as UnityWebRequest's timeout takes them.</summary>
        public static int Seconds(float seconds) =>
            float.IsNaN(seconds) || seconds < 1f ? 1 : (int)Math.Ceiling(Math.Min(seconds, 3600f));

        public static HttpCall Get(string url, float timeoutSeconds)
        {
            var call = HttpCall.Get(url);
            call.TimeoutSeconds = Seconds(timeoutSeconds);
            return call;
        }

        public static HttpCall PostJson(string url, string json, float timeoutSeconds)
        {
            var call = HttpCall.PostJson(url, json);
            call.TimeoutSeconds = Seconds(timeoutSeconds);
            return call;
        }

        public static HttpCall Post(string url, byte[] body, string contentType, float timeoutSeconds)
        {
            var call = new HttpCall { Method = "POST", Url = url, Body = body, TimeoutSeconds = Seconds(timeoutSeconds) };
            if (!string.IsNullOrEmpty(contentType)) call.Headers["Content-Type"] = contentType;
            return call;
        }

        /// <summary>
        /// True when the request ran out of its time before an answer came: core's <see cref="HttpReply.TimedOut"/>, or, from
        /// a transport that does not set it, no status and an error that says so (UnityWebRequest's "Request timeout").
        /// </summary>
        public static bool TimedOut(HttpReply reply) =>
            reply != null && (reply.TimedOut || (reply.Status == 0 && reply.Error != null &&
                                                 reply.Error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0));

        /// <summary>The body as text (the transport's text, else the bytes as UTF-8).</summary>
        public static string TextOf(HttpReply reply)
        {
            if (reply == null) return string.Empty;
            if (reply.Text != null) return reply.Text;
            return reply.Body == null || reply.Body.Length == 0 ? string.Empty : Encoding.UTF8.GetString(reply.Body);
        }

        /// <summary>A short reason for a failed exchange, as a user can read it.</summary>
        public static string Describe(HttpReply reply)
        {
            if (reply == null) return "no answer";
            if (reply.IsSuccess) return "OK";
            if (TimedOut(reply)) return "no answer in time";
            if (reply.Cancelled) return "cancelled";
            if (reply.Status > 0) return "HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(reply.Error) ? "no answer" : reply.Error.Trim();
        }

        /// <summary>
        /// Sends, and calls <paramref name="done"/> exactly once with the reply: inline on the thread that completes the
        /// transport's task, or at once when the transport answered at once (a refused URL). An exception from the transport,
        /// a cancelled or faulted task, or a null reply becomes a failed reply; an exception from <paramref name="done"/> is
        /// logged, not lost with the task.
        /// </summary>
        public static void Send(IHttpTransport transport, HttpCall call, CancellationToken cancellation, Action<HttpReply> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            Task<HttpReply> task;
            try
            {
                task = transport.SendAsync(call, cancellation);
            }
            catch (Exception e)
            {
                Deliver(done, HttpReply.Refused(e.GetType().Name + ": " + e.Message));
                return;
            }
            if (task == null)
            {
                Deliver(done, HttpReply.Refused("No answer."));
                return;
            }
            if (task.IsCompleted)
            {
                Deliver(done, ReplyOf(task));
                return;
            }
            task.ContinueWith(t => Deliver(done, ReplyOf(t)), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private static HttpReply ReplyOf(Task<HttpReply> task)
        {
            if (task.Status == TaskStatus.RanToCompletion) return task.Result ?? HttpReply.Refused("No answer.");
            if (task.IsCanceled) return HttpReply.Refused("Cancelled.");
            var error = task.Exception?.GetBaseException();
            return HttpReply.Refused(error == null ? "The request failed." : error.GetType().Name + ": " + error.Message);
        }

        private static void Deliver(Action<HttpReply> done, HttpReply reply)
        {
            try { done(reply); }
            catch (Exception e) { Companion.Core.CoreLog.Warning("[Http] A reply's callback failed: " + e); }
        }
    }

    /// <summary>The app version a report names; the Unity layer sets <c>Application.version</c>.</summary>
    public static class AppInfo
    {
        public static string Version { get; set; } = "unknown";
    }
}
