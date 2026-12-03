using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Geo.Places;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// Finds the person's Companion Memory through the CI Portal they signed in to: the Portal's list of their Memories
    /// (<see cref="MemoryLookup.AppsUrl"/>), asked with the sign-in's token, and the one whose resource is the token's
    /// <c>urn:ci:device:&lt;id&gt;</c> audience (<see cref="MemoryLookup.Parse"/>). The request goes through the transport
    /// the sign-in uses (core's UnityHttpTransport, with its transport policy), and a 401 gets one renewal and one retry, as
    /// <see cref="IBearerTokenSource"/> asks. Its <see cref="PortalMemory.Url"/> goes to
    /// <see cref="MemoryConnection.UseBearer"/>. Call from Unity's main thread; the token is never logged or shown.
    /// </summary>
    public static class PortalMemoryFinder
    {
        public static async Task<MemoryLookupResult> FindAsync(IHttpTransport transport, string portalUrl, IBearerTokenSource bearer, string audience,
            CancellationToken cancel = default)
        {
            if (string.IsNullOrEmpty(audience)) return MemoryLookupResult.Failed(MemoryLookup.NoMemoryPicked);
            if (transport == null || bearer == null || string.IsNullOrEmpty(portalUrl)) return MemoryLookupResult.Failed("No CI Portal to ask.");
            string url = MemoryLookup.AppsUrl(portalUrl);
            string token = await TokenAsync(bearer, cancel);
            if (token == null) return MemoryLookupResult.Failed(cancel.IsCancellationRequested ? "Stopped." : "Not signed in to the CI Portal.", 0, true);
            HttpReply reply = await transport.SendAsync(HttpCall.Get(url).WithBearer(token), cancel);
            if (reply != null && reply.Status == 401)
            {
                bool renewed;
                try
                {
                    renewed = await bearer.RenewAfterUnauthorizedAsync(token, cancel);
                }
                catch (OperationCanceledException)
                {
                    renewed = false;
                }
                string fresh = renewed ? await TokenAsync(bearer, cancel) : null;
                if (fresh != null) reply = await transport.SendAsync(HttpCall.Get(url).WithBearer(fresh), cancel);
            }
            if (reply == null || reply.Cancelled || cancel.IsCancellationRequested) return MemoryLookupResult.Failed("Stopped.");
            string text = reply.Text ?? (reply.Body != null ? Encoding.UTF8.GetString(reply.Body) : null);
            if (!reply.IsSuccess) return MemoryLookup.Refused(reply.TimedOut ? 0 : reply.Status, text, reply.TimedOut ? "timed out" : reply.Error);
            return MemoryLookup.Parse(text, audience);
        }

        private static async Task<string> TokenAsync(IBearerTokenSource bearer, CancellationToken cancel)
        {
            try
            {
                string token = await bearer.GetAccessTokenAsync(cancel);
                return string.IsNullOrEmpty(token) ? null : token;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }
    }
}
