using System.Text;
using Companion.Core.Net;

namespace Companion.AI.Tests
{
    /// <summary>What a test reads off a request on the core package's seam.</summary>
    internal static class HttpCallReading
    {
        public static string BodyText(this HttpCall call) => call.Body == null ? string.Empty : Encoding.UTF8.GetString(call.Body);
        public static string Header(this HttpCall call, string name) => call.Headers.TryGetValue(name, out var value) ? value : null;
        public static string ContentType(this HttpCall call) => call.Header("Content-Type");
    }
}
