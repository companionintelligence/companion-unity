using System;
using System.Collections.Generic;
using System.Text;

namespace Companion.Net
{
    /// <summary>One HTTP request, as the engine-free clients build it. The transport sends it as it is.</summary>
    public sealed class HttpRequest
    {
        private readonly List<KeyValuePair<string, string>> _headers = new List<KeyValuePair<string, string>>();

        public HttpRequest(string method, string url)
        {
            Method = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
            Url = url ?? string.Empty;
        }

        public string Method { get; }
        public string Url { get; }

        /// <summary>The body, or null for none.</summary>
        public byte[] Body { get; private set; }

        /// <summary>The body's media type, or null for none.</summary>
        public string ContentType { get; private set; }

        /// <summary>Seconds the whole exchange may take; the transport aborts it then. At least 1.</summary>
        public int TimeoutSeconds { get; private set; } = 30;

        /// <summary>Extra headers, in the order they were added (Content-Type is <see cref="ContentType"/>).</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Headers => _headers;

        public static HttpRequest Get(string url, float timeoutSeconds) => new HttpRequest("GET", url).WithTimeout(timeoutSeconds);

        public static HttpRequest PostJson(string url, string json, float timeoutSeconds) =>
            new HttpRequest("POST", url).WithBody(Encoding.UTF8.GetBytes(json ?? string.Empty), "application/json").WithTimeout(timeoutSeconds);

        public HttpRequest WithBody(byte[] body, string contentType)
        {
            Body = body;
            ContentType = string.IsNullOrWhiteSpace(contentType) ? null : contentType;
            return this;
        }

        /// <summary>Rounds up, and keeps at least one second, as UnityWebRequest's timeout does.</summary>
        public HttpRequest WithTimeout(float seconds)
        {
            TimeoutSeconds = float.IsNaN(seconds) || seconds < 1f ? 1 : (int)Math.Ceiling(Math.Min(seconds, 3600f));
            return this;
        }

        public HttpRequest WithHeader(string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(name) && value != null) _headers.Add(new KeyValuePair<string, string>(name.Trim(), value));
            return this;
        }

        /// <summary>Adds "Authorization: Bearer &lt;token&gt;" when a token is given; a blank token adds nothing.</summary>
        public HttpRequest WithBearer(string token) =>
            string.IsNullOrEmpty(token) ? this : WithHeader("Authorization", "Bearer " + token);

        /// <summary>The value of a header (case-insensitive), or null.</summary>
        public string Header(string name)
        {
            foreach (var header in _headers)
            {
                if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)) return header.Value;
            }
            return null;
        }

        /// <summary>The body as UTF-8 text, for tests and logs of JSON requests.</summary>
        public string BodyText => Body == null ? string.Empty : Encoding.UTF8.GetString(Body);

        public override string ToString() => Method + " " + Url;
    }

    /// <summary>How an exchange ended.</summary>
    public sealed class HttpResponse
    {
        private string _text;

        public HttpResponse(long status, byte[] body, string transportError, bool aborted = false, bool timedOut = false)
        {
            Status = status;
            Body = body ?? new byte[0];
            TransportError = string.IsNullOrWhiteSpace(transportError) ? null : transportError.Trim();
            Aborted = aborted && !timedOut;
            TimedOut = timedOut;
        }

        /// <summary>True when the request ran out of its <see cref="HttpRequest.TimeoutSeconds"/> before an answer came.</summary>
        public bool TimedOut { get; }

        /// <summary>The HTTP status, or 0 when no answer came (no connection, a timeout, an abort).</summary>
        public long Status { get; }

        public byte[] Body { get; }

        /// <summary>Why the exchange did not complete or failed (connection, timeout, HTTP error), or null.</summary>
        public string TransportError { get; }

        /// <summary>True when the request was aborted by its caller.</summary>
        public bool Aborted { get; }

        public bool IsSuccess => TransportError == null && !Aborted && !TimedOut && Status >= 200 && Status < 300;

        /// <summary>The body as UTF-8 text.</summary>
        public string Text => _text ?? (_text = Body.Length == 0 ? string.Empty : Encoding.UTF8.GetString(Body));

        /// <summary>A short reason for a failed exchange, as a user can read it: the status, or the transport error.</summary>
        public string Describe()
        {
            if (IsSuccess) return "OK";
            if (TimedOut) return "no answer in time";
            if (Aborted) return "cancelled";
            if (Status > 0) return "HTTP " + Status;
            return TransportError ?? "no answer";
        }

        public static HttpResponse Failed(string error) => new HttpResponse(0, null, error ?? "request failed");
    }

    /// <summary>A request in flight.</summary>
    public interface IHttpCall
    {
        bool IsDone { get; }

        /// <summary>Stops the request. Its callback then runs once with <see cref="HttpResponse.Aborted"/> set, or not at all if it had already run.</summary>
        void Abort();
    }

    /// <summary>
    /// Sends requests. The Unity layer's transport uses UnityWebRequest and calls back on the main thread; tests use a
    /// fake. A transport calls <c>done</c> exactly once per request.
    /// </summary>
    public interface IHttpTransport
    {
        IHttpCall Send(HttpRequest request, Action<HttpResponse> done);
    }

    /// <summary>A call that finished before it was returned (for example one the transport refused).</summary>
    public sealed class CompletedCall : IHttpCall
    {
        public static readonly CompletedCall Instance = new CompletedCall();
        public bool IsDone => true;
        public void Abort() { }
    }
}
