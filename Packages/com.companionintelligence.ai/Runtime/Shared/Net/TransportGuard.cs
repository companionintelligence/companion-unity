using System;
using System.Collections.Generic;

namespace Companion.Net
{
    /// <summary>
    /// The last check before a request leaves the app: the transport refuses any URL the transport policy would not have
    /// produced, so a client bug cannot send prompts, audio or images in cleartext or to the <c>.invalid</c> stand-in.
    /// https is allowed; http only for an allow-listed LAN host in a development build (<see cref="CleartextPolicy"/>).
    /// </summary>
    public static class TransportGuard
    {
        public static bool Allows(string url, out string reason) =>
            Allows(url, CleartextPolicy.IsDevelopmentBuild, CleartextPolicy.DevAllowlist, out reason);

        public static bool Allows(string url, bool isDevelopmentBuild, IEnumerable<string> devAllowlist, out string reason)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            {
                reason = "not a URL";
                return false;
            }
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                reason = "credentials in the URL";
                return false;
            }

            string host = EndpointUrl.NormalizeHost(uri.Host);
            if (host.EndsWith(".invalid", StringComparison.Ordinal) || host == "invalid")
            {
                reason = "the endpoint is not configured or not allowed";
                return false;
            }

            string scheme = uri.Scheme.ToLowerInvariant();
            if (scheme == "https")
            {
                reason = null;
                return true;
            }
            if (scheme == "http" && CleartextPolicy.IsCleartextPermitted(host, isDevelopmentBuild, devAllowlist))
            {
                reason = null;
                return true;
            }

            reason = scheme == "http" ? "plain http:// to " + host + " is not allowed in this build" : "unsupported scheme " + scheme;
            return false;
        }
    }
}
