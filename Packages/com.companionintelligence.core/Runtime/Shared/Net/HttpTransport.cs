using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Companion.Core.Net
{
    /// <summary>One HTTP request: method, URL, headers and body. Build the URL from an <see cref="EndpointCheck"/>.</summary>
    public sealed class HttpCall
    {
        public string Method = "GET";
        public string Url;
        public Dictionary<string, string> Headers = new Dictionary<string, string>();
        public byte[] Body;
        public int TimeoutSeconds = 15;

        public static HttpCall Get(string url) => new HttpCall { Method = "GET", Url = url };

        public static HttpCall PostJson(string url, string json)
        {
            var call = new HttpCall { Method = "POST", Url = url, Body = Encoding.UTF8.GetBytes(json ?? "{}") };
            call.Headers["Content-Type"] = "application/json";
            return call;
        }

        /// <summary>
        /// A POST with an <c>application/x-www-form-urlencoded</c> body, as an OAuth token endpoint takes it:
        /// <c>name=value</c> pairs, each name and value percent-encoded, joined with <c>&amp;</c>. A null value is sent empty.
        /// Secrets go in the body this way, never in the URL.
        /// </summary>
        public static HttpCall PostForm(string url, params (string name, string value)[] fields)
        {
            var body = new StringBuilder();
            foreach ((string name, string value) in fields ?? Array.Empty<(string, string)>())
            {
                if (body.Length > 0) body.Append('&');
                body.Append(Uri.EscapeDataString(name ?? string.Empty)).Append('=').Append(Uri.EscapeDataString(value ?? string.Empty));
            }
            var call = new HttpCall { Method = "POST", Url = url, Body = Encoding.UTF8.GetBytes(body.ToString()) };
            call.Headers["Content-Type"] = "application/x-www-form-urlencoded";
            return call;
        }

        /// <summary>Adds <c>Authorization: Bearer &lt;token&gt;</c> when a token is set.</summary>
        public HttpCall WithBearer(string token)
        {
            if (!string.IsNullOrEmpty(token)) Headers["Authorization"] = "Bearer " + token;
            return this;
        }
    }

    /// <summary>
    /// The answer to an <see cref="HttpCall"/>. Status 0 means no answer came: the reason is in <see cref="Error"/>, and
    /// <see cref="TimedOut"/> and <see cref="Cancelled"/> tell a timeout ("the model may still be loading") and the
    /// caller's own cancellation apart from a server that cannot be reached.
    /// </summary>
    public sealed class HttpReply
    {
        public long Status;
        public byte[] Body;
        public string Text;
        public string Error;

        /// <summary>The request ran out of <see cref="HttpCall.TimeoutSeconds"/> before an answer came.</summary>
        public bool TimedOut;

        /// <summary>The caller cancelled the request (its token), so this is not a failure of the server.</summary>
        public bool Cancelled;

        /// <summary>The response's headers (names compared without case), or null when none came or the transport keeps none.</summary>
        public Dictionary<string, string> Headers;

        public bool IsSuccess => Status >= 200 && Status < 300 && string.IsNullOrEmpty(Error) && !TimedOut && !Cancelled;

        /// <summary>A response header's value, or null.</summary>
        public string Header(string name)
        {
            if (Headers == null || string.IsNullOrEmpty(name)) return null;
            if (Headers.TryGetValue(name, out string value)) return value;
            foreach (KeyValuePair<string, string> pair in Headers)
            {
                if (string.Equals(pair.Key, name, System.StringComparison.OrdinalIgnoreCase)) return pair.Value;
            }
            return null;
        }

        public static HttpReply Refused(string reason) => new HttpReply { Status = 0, Error = reason };
    }

    /// <summary>
    /// The HTTP seam: engine-free code (and its .NET tests) sends through this interface; in Unity the
    /// implementation is <c>UnityHttpTransport</c>, which runs <see cref="CleartextPolicy.CheckRequestUrl"/> first.
    /// <para><b>Threads.</b> Call <see cref="SendAsync"/> from the main thread. In the player the returned task completes on
    /// the main thread (UnityWebRequest's completed event), so code that awaits it there needs no locks. A .NET harness
    /// that relies on the same must install a pumping SynchronizationContext. A refused or already-cancelled call
    /// completes synchronously.</para>
    /// <para><b>Cancellation.</b> Cancelling the token aborts the request; the reply then has <c>Cancelled</c> set. Cancel
    /// from the main thread as well: UnityWebRequest.Abort is main-thread only.</para>
    /// </summary>
    public interface IHttpTransport
    {
        Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default);
    }
}
