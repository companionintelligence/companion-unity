using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Net;
using Companion.Core.Tests.PlayMode;
using Companion.Geo.Places;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    /// <summary>
    /// The CI Portal with the person's list of Memories (<c>GET /api/users/me/apps</c>, for the last access token only):
    /// the one picked (<c>dev-2</c>) is the in-memory Memory (<see cref="FakeMemoryServer"/>). Every other request goes to
    /// core's <see cref="FakePortal"/>.
    /// </summary>
    internal sealed class PortalWithMemories : IHttpTransport
    {
        private readonly FakePortal _portal;

        public PortalWithMemories(FakePortal portal) => _portal = portal;

        /// <summary>
        /// Off: the list has only the person's other Memory (<c>dev-1</c>), so the one the sign-in is for is not found, as
        /// when it has left their account.
        /// </summary>
        public bool ListsTheMemory { get; set; } = true;

        public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
        {
            if (call.Method != "GET" || FakeSignInServer.PathOf(call.Url) != MemoryLookup.AppsPath) return _portal.SendAsync(call, cancellationToken);
            call.Headers.TryGetValue("Authorization", out string authorization);
            if (authorization != "Bearer " + _portal.LastAccessToken)
                return Task.FromResult(FakePortal.Json(401, "{\"error\":\"Invalid or expired access token\",\"code\":\"INVALID_TOKEN\"}"));
            string app = ListsTheMemory
                ? "{\"slug\":\"ci-memory\",\"url\":\"" + FakeMemoryServer.Origin + "\",\"deviceName\":\"Office Hub\",\"deviceSlug\":\"office-hub\"," +
                  "\"resource\":\"urn:ci:device:dev-2\",\"source\":\"hub\"}"
                : "{\"slug\":\"ci-memory\",\"url\":\"https://home.example.org/\",\"deviceName\":\"Home Hub\",\"deviceSlug\":\"home-hub\"," +
                  "\"resource\":\"urn:ci:device:dev-1\",\"source\":\"hub\"}";
            return Task.FromResult(FakePortal.Json(200, "{\"apps\":[" + app + "]}"));
        }
    }
}
