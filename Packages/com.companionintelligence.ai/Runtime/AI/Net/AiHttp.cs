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
    /// <para><b>Threading.</b> The clients await with <c>ConfigureAwait(false)</c>, so their callbacks run on the thread that
    /// completes the transport's task. Core's <c>UnityHttpTransport</c> completes it on the main thread (UnityWebRequest's
    /// <c>completed</c> event), and a test's fake completes it on the test's thread, so the same code runs unchanged in the
    /// player, in Unity's Test Runner and in the .NET harness, without locks.</para>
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
        /// True when the request ran out of its time before an answer came. UnityWebRequest reports a timeout as no status
        /// and the error "Request timeout"; a test's fake and the .NET harness use the same text.
        /// </summary>
        public static bool TimedOut(HttpReply reply) =>
            reply != null && reply.Status == 0 && reply.Error != null &&
            reply.Error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0;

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
            if (reply.Status > 0) return "HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(reply.Error) ? "no answer" : reply.Error.Trim();
        }

        /// <summary>Sends, and turns an exception from the transport into a failed reply, so a client always gets one.</summary>
        public static async Task<HttpReply> SendAsync(IHttpTransport transport, HttpCall call, CancellationToken cancellation)
        {
            try
            {
                return await transport.SendAsync(call, cancellation).ConfigureAwait(false) ?? HttpReply.Refused("No answer.");
            }
            catch (OperationCanceledException)
            {
                return HttpReply.Refused("Cancelled.");
            }
            catch (Exception e)
            {
                return HttpReply.Refused(e.GetType().Name + ": " + e.Message);
            }
        }
    }

    /// <summary>The app version a report names; the Unity layer sets <c>Application.version</c>.</summary>
    public static class AppInfo
    {
        public static string Version { get; set; } = "unknown";
    }
}
