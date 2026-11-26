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

        /// <summary>Adds <c>Authorization: Bearer &lt;token&gt;</c> when a token is set.</summary>
        public HttpCall WithBearer(string token)
        {
            if (!string.IsNullOrEmpty(token)) Headers["Authorization"] = "Bearer " + token;
            return this;
        }
    }

    /// <summary>The answer to an <see cref="HttpCall"/>. Status 0 means the request never got an answer.</summary>
    public sealed class HttpReply
    {
        public long Status;
        public byte[] Body;
        public string Text;
        public string Error;

        public bool IsSuccess => Status >= 200 && Status < 300 && string.IsNullOrEmpty(Error);

        public static HttpReply Refused(string reason) => new HttpReply { Status = 0, Error = reason };
    }

    /// <summary>
    /// The HTTP seam: engine-free code (and its .NET tests) sends through this interface; in Unity the
    /// implementation is <c>UnityHttpTransport</c>, which runs <see cref="CleartextPolicy.CheckRequestUrl"/> first.
    /// </summary>
    public interface IHttpTransport
    {
        Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default);
    }
}
