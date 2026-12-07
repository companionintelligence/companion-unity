using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Companion.Capture;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Tests.PlayMode;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The CI Portal with the person's Scan servers, in memory: <c>GET /api/users/me/apps?slug=ci-web-xr-scan</c> answers
    /// <see cref="Apps"/> for the last access token the Portal gave (or <see cref="AcceptedToken"/>), and 401 for any other,
    /// as the Portal's bearer guard does; <c>slug=ci-memory</c> answers <see cref="Memories"/> the same way. Every other
    /// request goes to core's <see cref="FakePortal"/>: the device sign-in and the token's renewal. Compass's
    /// PortalWithMemories does the same for Memories. A test can queue other answers for the Scan list
    /// (<see cref="Replies"/>: a Portal that cannot be reached, or 503) and hold them (<see cref="HoldLookups"/>), as
    /// FakePortal does for its own routes.
    /// <para>The Scan servers' own <c>GET /authenticate/whoami</c>, which Scan asks before it uses one, is answered here too
    /// (<see cref="Probes"/>): who the token is for a token the Portal gave, 401 for any other, nothing from a server in
    /// <see cref="Unreachable"/>, or the answer a test set in <see cref="ProbeReplies"/>.</para>
    /// </summary>
    public sealed class PortalWithScanServers : IHttpTransport
    {
        /// <summary>The device a test's sign-in is for, picked on the Portal's page (<see cref="FakePortal.PickedMemory"/>).</summary>
        public const string Device = "scan-hub";

        /// <summary>The address the Portal gives for the Scan server on <see cref="Device"/>: not the typed test server.</summary>
        public const string Server = "https://scan-hub.example.org";

        public PortalWithScanServers(FakePortal portal) => Portal = portal;

        public FakePortal Portal { get; }

        /// <summary>The entries of the answer's <c>apps</c> list, each a JSON object (<see cref="App"/>).</summary>
        public readonly List<string> Apps = new List<string>();

        /// <summary>Every look-up of the list that came, with its URL and headers.</summary>
        public readonly List<HttpCall> Lookups = new List<HttpCall>();

        /// <summary>A token the list is given for besides the Portal's last one: a sign-in a test kept from "an earlier run".</summary>
        public string AcceptedToken;

        /// <summary>Answers the next look-ups get, first in line, in place of the list: <see cref="FakePortal.NoAnswer"/>, a 503.</summary>
        public readonly Queue<HttpReply> Replies = new Queue<HttpReply>();

        /// <summary>While true, the look-ups' answers wait for <see cref="ReleaseLookups"/>: a Portal slow to answer.</summary>
        public bool HoldLookups;

        /// <summary>The entries of the answer's <c>apps</c> list for <c>slug=ci-memory</c>, each a JSON object (<see cref="Memory"/>).</summary>
        public readonly List<string> Memories = new List<string>();

        /// <summary>Every look-up of the Memory list that came. <see cref="Lookups"/> holds the Scan list's alone.</summary>
        public readonly List<HttpCall> MemoryLookups = new List<HttpCall>();

        /// <summary>Answers the next Memory look-ups get, first in line, in place of the list.</summary>
        public readonly Queue<HttpReply> MemoryReplies = new Queue<HttpReply>();

        /// <summary>Every <c>GET {server}/authenticate/whoami</c> a Scan server was asked, in order.</summary>
        public readonly List<HttpCall> Probes = new List<HttpCall>();

        /// <summary>Scan servers, by origin (<c>https://host[:port]</c>), that do not answer from here: a tailnet this device is not on.</summary>
        public readonly HashSet<string> Unreachable = new HashSet<string>();

        /// <summary>What a Scan server (by origin) answers whoami in place of who the token is: 404 with sign-in off, or 403.</summary>
        public readonly Dictionary<string, HttpReply> ProbeReplies = new Dictionary<string, HttpReply>();

        private readonly List<KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>> _held = new List<KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>>();

        /// <summary>Look-ups whose answers wait now (<see cref="HoldLookups"/>).</summary>
        public int HeldLookups => _held.Count;

        /// <summary>Lets every held answer go, in the order the look-ups came, and holds no more.</summary>
        public void ReleaseLookups()
        {
            HoldLookups = false;
            var held = new List<KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>>(_held);
            _held.Clear();
            foreach (KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply> pair in held) pair.Key.TrySetResult(pair.Value);
        }

        /// <summary>A Scan server as the Portal lists it, on the device <paramref name="device"/>.</summary>
        public static string App(string url, string device = Device, string reach = "public", string name = "Scan Hub", bool selfHosted = false) =>
            "{\"slug\":\"" + ScanServerFinder.ScanSlug + "\",\"url\":" + FakePortal.Quote(url) + ",\"deviceName\":" + FakePortal.Quote(name) +
            ",\"deviceSlug\":\"" + device + "\",\"resource\":\"" + PortalSignIn.MemoryAudiencePrefix + device + "\",\"reach\":" + FakePortal.Quote(reach) +
            (selfHosted ? ",\"source\":\"self-hosted\",\"scope\":\"network\"" : string.Empty) + "}";

        /// <summary>A Memory as the Portal lists it (<c>slug=ci-memory</c>), on the device <paramref name="device"/>.</summary>
        public static string Memory(string url, string device = Device, string reach = "public", string name = "Scan Hub") =>
            "{\"slug\":\"" + ScanServerFinder.MemorySlug + "\",\"url\":" + FakePortal.Quote(url) + ",\"deviceName\":" + FakePortal.Quote(name) +
            ",\"deviceSlug\":\"" + device + "\",\"resource\":\"" + PortalSignIn.MemoryAudiencePrefix + device + "\",\"reach\":" + FakePortal.Quote(reach) + "}";

        public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
        {
            string path = FakeSignInServer.PathOf(call.Url);
            if (call.Method == "GET" && path == ScanServer.WhoAmIPath) return Task.FromResult(WhoAmI(call));
            if (call.Method != "GET" || path != ScanServerFinder.AppsPath) return Portal.SendAsync(call, cancellationToken);
            if (SlugOf(call.Url) == ScanServerFinder.MemorySlug)
            {
                MemoryLookups.Add(call);
                return Task.FromResult(MemoryReplies.Count > 0 ? MemoryReplies.Dequeue() : List(call, Memories));
            }
            Lookups.Add(call);
            HttpReply reply = Replies.Count > 0 ? Replies.Dequeue() : List(call, Apps);
            if (!HoldLookups) return Task.FromResult(reply);
            var pending = new TaskCompletionSource<HttpReply>();
            _held.Add(new KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>(pending, reply));
            return pending.Task;
        }

        /// <summary>The list of <paramref name="entries"/>, for a token the Portal gave; 401 for any other.</summary>
        private HttpReply List(HttpCall call, List<string> entries)
        {
            if (!Known(call)) return FakePortal.Json(401, "{\"error\":\"Invalid or expired access token\",\"code\":\"INVALID_TOKEN\"}");
            return FakePortal.Json(200, "{\"apps\":[" + string.Join(",", entries) + "]}");
        }

        /// <summary>
        /// A Scan server's answer to whoami: who the token is for one the Portal gave (as server/portal_auth.ts answers), 401
        /// for any other; nothing from one in <see cref="Unreachable"/>; or what <see cref="ProbeReplies"/> holds for it.
        /// </summary>
        private HttpReply WhoAmI(HttpCall call)
        {
            Probes.Add(call);
            string origin = OriginOf(call.Url);
            if (Unreachable.Contains(origin)) return FakePortal.NoAnswer();
            if (ProbeReplies.TryGetValue(origin, out HttpReply reply)) return reply;
            if (!Known(call)) return FakePortal.Json(401, "{\"error\":\"unauthorized\"}");
            return FakePortal.Json(200, "{\"sub\":\"user-1\",\"email\":\"someone@example.org\",\"name\":\"Someone Example\",\"via\":\"portal\"}");
        }

        /// <summary>The request carries the last access token the Portal gave, or <see cref="AcceptedToken"/>.</summary>
        private bool Known(HttpCall call)
        {
            call.Headers.TryGetValue("Authorization", out string authorization);
            return (Portal.LastAccessToken != null && authorization == "Bearer " + Portal.LastAccessToken) ||
                   (AcceptedToken != null && authorization == "Bearer " + AcceptedToken);
        }

        /// <summary><c>scheme://host[:port]</c> of <paramref name="url"/>.</summary>
        public static string OriginOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ? uri.GetLeftPart(UriPartial.Authority) : url;

        /// <summary>The <c>slug</c> the list is asked for; null when none.</summary>
        private static string SlugOf(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri)) return null;
            foreach (string pair in uri.Query.TrimStart('?').Split('&'))
            {
                if (pair.StartsWith("slug=", StringComparison.Ordinal)) return Uri.UnescapeDataString(pair.Substring(5));
            }
            return null;
        }
    }
}
