using System;
using System.Text;
using UnityEngine.Networking;

namespace Companion.Core.Net
{
    /// <summary>
    /// The one place the Companion apps make a <see cref="UnityWebRequest"/>. A request is made only for an
    /// endpoint that <see cref="CleartextPolicy"/> passed (<see cref="EndpointCheck.IsUsable"/>): https always,
    /// plain http only to an allow-listed LAN host in a development build. Anything else throws, so no prompt,
    /// image or audio goes to an address the policy refused.
    /// <para>UnityWebRequest on Android runs on Unity's own libcurl and ignores the Android network security
    /// config, so this check, and Player Settings' "Allow downloads over HTTP" (set by the builder), are what
    /// keep a release build on HTTPS.</para>
    /// </summary>
    public static class HttpsRequests
    {
        /// <summary>Default request timeout, in seconds.</summary>
        public const int DefaultTimeoutSeconds = 15;

        public static UnityWebRequest Get(EndpointCheck endpoint, string relativePath, int timeoutSeconds = DefaultTimeoutSeconds)
        {
            var request = UnityWebRequest.Get(UrlFor(endpoint, relativePath));
            request.timeout = timeoutSeconds;
            return request;
        }

        public static UnityWebRequest PostJson(EndpointCheck endpoint, string relativePath, string json, int timeoutSeconds = DefaultTimeoutSeconds)
        {
            var request = new UnityWebRequest(UrlFor(endpoint, relativePath), UnityWebRequest.kHttpVerbPOST)
            {
                uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json ?? "{}")),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = timeoutSeconds,
            };
            request.SetRequestHeader("Content-Type", "application/json");
            return request;
        }

        /// <summary>The URL for a request, or an exception when the policy refused the endpoint.</summary>
        public static string UrlFor(EndpointCheck endpoint, string relativePath)
        {
            if (!endpoint.IsUsable)
                throw new InvalidOperationException("Refusing to send a request: " + endpoint);
            return endpoint.Url.Combine(relativePath);
        }
    }
}
