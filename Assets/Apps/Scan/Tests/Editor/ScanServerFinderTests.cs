using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Net;
using NUnit.Framework;

namespace Companion.Apps.Scan.Tests
{
    /// How Scan finds the person's Scan server through the CI Portal (ScanServerFinder, LOGIN-01): the request it sends,
    /// the entry a sign-in is for, and the words for each way there is none. The answers are shaped as the Portal's
    /// GET /api/users/me/apps (slug ci-web-xr-scan, and ci-memory for the person's Memory); the Scan servers' as their
    /// GET /authenticate/whoami. ScanAccountServerTests (PlayMode) check what the app does with them.
    public class ScanServerFinderTests
    {
        private const string Device = "urn:ci:device:hub-1";

        private static EndpointUrl Portal()
        {
            Assert.IsTrue(EndpointUrl.TryParse("https://portal.example.org", out EndpointUrl url, out string error), error);
            return url;
        }

        /// An entry of the Portal's list. A null <paramref name="reach"/> or <paramref name="source"/> leaves it out.
        private static string App(string resource, string url, string reach = "public", string name = "Living room Hub", string source = null)
        {
            var sb = new StringBuilder("{\"slug\":\"ci-web-xr-scan\"");
            if (url != null) sb.Append(",\"url\":\"").Append(url).Append('"');
            if (name != null) sb.Append(",\"deviceName\":\"").Append(name).Append('"');
            sb.Append(",\"deviceSlug\":\"hub\",\"resource\":\"").Append(resource).Append('"');
            if (reach != null) sb.Append(",\"reach\":\"").Append(reach).Append('"');
            if (source != null) sb.Append(",\"source\":\"").Append(source).Append("\",\"scope\":\"network\"");
            return sb.Append('}').ToString();
        }

        private static string List(params string[] apps) => "{\"apps\":[" + string.Join(",", apps) + "]}";

        private static HttpReply Json(long status, string json) => new HttpReply { Status = status, Text = json, Body = Encoding.UTF8.GetBytes(json) };

        /// The Portal, as a transport: the replies queued, in turn; every request kept.
        private sealed class Transport : IHttpTransport
        {
            public readonly List<HttpCall> Calls = new List<HttpCall>();
            public readonly Queue<HttpReply> Replies = new Queue<HttpReply>();
            public bool Throws;

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                Calls.Add(call);
                if (Throws) throw new InvalidOperationException("the transport broke");
                return Task.FromResult(Replies.Count > 0 ? Replies.Dequeue() : HttpReply.Refused("no reply queued"));
            }
        }

        /// The sign-in, as PortalSignIn gives its tokens: a renewal gives <see cref="Renewed"/>, or fails while it is null.
        /// Its tasks are complete when returned, so FindAsync completes before it returns.
        private sealed class Bearer : IBearerTokenSource
        {
            public string Token = "access-token-for-tests-1";
            public string Renewed;
            public readonly List<string> Refused = new List<string>();

            public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult(Token);

            public Task<bool> RenewAfterUnauthorizedAsync(string refusedToken, CancellationToken cancellationToken = default)
            {
                Refused.Add(refusedToken);
                if (Renewed == null) return Task.FromResult(false);
                Token = Renewed;
                return Task.FromResult(true);
            }
        }

        private static ScanServerLookup Find(Transport transport, Bearer bearer, string audience = Device)
        {
            Task<ScanServerLookup> finding = ScanServerFinder.FindAsync(transport, Portal(), bearer, audience);
            Assert.IsTrue(finding.IsCompleted, "the fakes answer at once");
            return finding.Result;
        }

        // ---- The request ---------------------------------------------------------------------------------------------

        [Test]
        public void TheList_IsAskedForScanServersOnly_TheSelfHostedOnesIncluded()
        {
            Assert.AreEqual("https://portal.example.org/api/users/me/apps?slug=ci-web-xr-scan&include=self-hosted", ScanServerFinder.AppsUrl(Portal()));
            Assert.AreEqual(string.Empty, ScanServerFinder.AppsUrl(default), "no Portal, no address");
        }

        [Test]
        public void TheList_IsAskedForWithTheSignInsToken()
        {
            var transport = new Transport();
            transport.Replies.Enqueue(Json(200, List(App(Device, "https://scan.example.org:5173"))));
            var bearer = new Bearer();
            ScanServerLookup found = Find(transport, bearer);
            Assert.IsTrue(found.Ok, found.Error);
            HttpCall call = transport.Calls[0];
            Assert.AreEqual("GET", call.Method);
            Assert.AreEqual(ScanServerFinder.AppsUrl(Portal()), call.Url);
            Assert.AreEqual("Bearer " + bearer.Token, call.Headers["Authorization"]);
            Assert.AreEqual(1, transport.Calls.Count);
            Assert.AreEqual(0, bearer.Refused.Count, "nothing renewed");
        }

        [Test]
        public void ARefusal_RenewsTheSignInOnce_AndAsksAgainWithTheNewToken()
        {
            // The token may have been revoked or run out early: IBearerTokenSource's one renewal and one retry.
            var transport = new Transport();
            transport.Replies.Enqueue(Json(401, "{\"error\":\"Invalid or expired access token\"}"));
            transport.Replies.Enqueue(Json(200, List(App(Device, "https://scan.example.org:5173"))));
            var bearer = new Bearer { Renewed = "access-token-for-tests-2" };
            ScanServerLookup found = Find(transport, bearer);
            Assert.IsTrue(found.Ok, found.Error);
            CollectionAssert.AreEqual(new[] { "access-token-for-tests-1" }, bearer.Refused, "the refused token is the one renewed");
            Assert.AreEqual(2, transport.Calls.Count);
            Assert.AreEqual("Bearer access-token-for-tests-2", transport.Calls[1].Headers["Authorization"]);
        }

        [Test]
        public void ARefusalAfterTheRenewal_AsksForANewSignIn_AndAsksNoMore()
        {
            var transport = new Transport();
            transport.Replies.Enqueue(Json(401, "{\"error\":\"Invalid or expired access token\"}"));
            transport.Replies.Enqueue(Json(401, "{\"error\":\"Invalid or expired access token\"}"));
            var bearer = new Bearer { Renewed = "access-token-for-tests-2" };
            ScanServerLookup found = Find(transport, bearer);
            Assert.IsFalse(found.Ok);
            Assert.IsTrue(found.Unauthorized);
            Assert.AreEqual("The CI Portal no longer accepts this sign-in. Sign in again.", found.Error);
            Assert.AreEqual(2, transport.Calls.Count, "one retry only");
            Assert.AreEqual(1, bearer.Refused.Count, "one renewal only");
        }

        [Test]
        public void ARenewalThatFails_SendsNoRetry()
        {
            var transport = new Transport();
            transport.Replies.Enqueue(Json(401, "{\"error\":\"Invalid or expired access token\"}"));
            ScanServerLookup found = Find(transport, new Bearer());
            Assert.IsTrue(found.Unauthorized);
            Assert.AreEqual(1, transport.Calls.Count);
        }

        [Test]
        public void ASignInForNoDevice_OrNone_AsksNothing()
        {
            // The person picked no Scan server while approving: no token is addressed to one, so there is nothing to look up.
            var transport = new Transport();
            ScanServerLookup found = Find(transport, new Bearer(), audience: null);
            Assert.AreEqual(ScanServerFinder.NoServerPicked, found.Error);
            found = Find(transport, new Bearer { Token = null });
            Assert.IsTrue(found.Unauthorized, "signed out");
            Assert.AreEqual(0, transport.Calls.Count);
        }

        [Test]
        public void ATransportThatThrows_IsARequestThatFailed()
        {
            var transport = new Transport { Throws = true };
            ScanServerLookup found = Find(transport, new Bearer());
            Assert.IsFalse(found.Ok);
            Assert.AreEqual("Could not reach the CI Portal: the transport broke", found.Error);
        }

        [Test]
        public void TheMessages_NeverHoldTheToken()
        {
            var bearer = new Bearer();
            foreach (HttpReply reply in new[]
                     {
                         Json(401, "{\"error\":\"Invalid or expired access token\"}"), Json(500, "{\"error\":\"oops\"}"), Json(200, "not json"),
                         Json(200, "{\"apps\":[]}"), HttpReply.Refused("connection refused"),
                     })
            {
                var transport = new Transport();
                transport.Replies.Enqueue(reply);
                ScanServerLookup found = Find(transport, bearer);
                StringAssert.DoesNotContain(bearer.Token, found.Error ?? string.Empty);
            }
        }

        // ---- The answer ----------------------------------------------------------------------------------------------

        [Test]
        public void TheServer_IsTheEntryTheSignInIsAddressedTo()
        {
            ScanServerLookup found = ScanServerFinder.Parse(
                List(App("urn:ci:device:hub-2", "https://other.example.org"), App(Device, "https://scan.example.org:5173/", reach: "tailnet")), Device);
            Assert.IsTrue(found.Ok, found.Error);
            Assert.AreEqual("https://scan.example.org:5173", found.Server.Url, "read as an endpoint");
            Assert.AreEqual(Device, found.Server.Resource);
            Assert.AreEqual("Living room Hub", found.Server.Name);
            Assert.AreEqual("tailnet", found.Server.Reach);
            Assert.IsFalse(found.Server.SelfHosted);
            Assert.AreEqual(2, found.Listed);
        }

        [Test]
        public void ASelfHostedServer_IsUsedToo()
        {
            ScanServerLookup found = ScanServerFinder.Parse(List(App("urn:ci:device:sh-1", "https://scan.example.org", reach: null, name: null, source: "self-hosted")),
                                                            "urn:ci:device:sh-1");
            Assert.IsTrue(found.Ok, found.Error);
            Assert.IsTrue(found.Server.SelfHosted);
            Assert.AreEqual(string.Empty, found.Server.Reach, "no reach given");
            Assert.AreEqual("hub", found.Server.Name, "with no device name, the device's slug names it in Settings");
        }

        [Test]
        public void AServerThatAnswersOnlyOnItsOwnComputer_IsNotUsed()
        {
            ScanServerLookup found = ScanServerFinder.Parse(List(App(Device, "http://localhost:5173", reach: ScanServerFinder.ThisMachine)), Device);
            Assert.IsFalse(found.Ok);
            StringAssert.StartsWith("Your Scan server (Living room Hub) answers only on the computer it runs on", found.Error);
        }

        [Test]
        public void OfTwoWaysToTheServer_OneFromAnywhere_ComesFirst()
        {
            // The contract's look-up prefers public, then tailnet; one the device cannot reach is passed over.
            ScanServerLookup found = ScanServerFinder.Parse(List(App(Device, "http://localhost:5173", reach: ScanServerFinder.ThisMachine),
                                                                 App(Device, "https://scan-hub.tailnet.example.org:18878", reach: "tailnet"),
                                                                 App(Device, "https://scan-hub.example.org", reach: "public")), Device);
            Assert.IsTrue(found.Ok, found.Error);
            Assert.AreEqual("https://scan-hub.example.org", found.Server.Url);
            Assert.AreEqual("public", found.Server.Reach);
            found = ScanServerFinder.Parse(List(App(Device, "http://localhost:5173", reach: ScanServerFinder.ThisMachine),
                                                App(Device, "https://scan-hub.tailnet.example.org:18878", reach: "tailnet")), Device);
            Assert.AreEqual("https://scan-hub.tailnet.example.org:18878", found.Server.Url, "a tailnet's beats one this device cannot reach");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("ftp://scan.example.org")]
        [TestCase("https://someone@scan.example.org")]
        [TestCase("https://scan.example.org/?token=x")]
        public void AnEntryWithNoUsableAddress_IsNotUsed(string url)
        {
            // No address yet (the Hub offline), or one that is no endpoint: credentials and queries are never sent anywhere.
            ScanServerLookup found = ScanServerFinder.Parse(List(App(Device, url)), Device);
            Assert.IsFalse(found.Ok);
            Assert.AreEqual("The CI Portal lists your Scan server (Living room Hub) with no address it can be reached at. Is it online?", found.Error);
        }

        [Test]
        public void NoEntryForTheSignIn_SaysWhichWay()
        {
            Assert.AreEqual("The CI Portal lists no Scan server for this account.", ScanServerFinder.Parse(List(), Device).Error);
            ScanServerLookup other = ScanServerFinder.Parse(List(App("urn:ci:device:hub-2", "https://other.example.org")), Device);
            Assert.AreEqual("The Scan server this sign-in is for is not among the 1 the CI Portal lists for this account. Sign in again and pick it.", other.Error);
            Assert.AreEqual(1, other.Listed);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("companion-unity-scan")]
        public void AnAudienceThatIsNoDevice_FindsNothing(string audience)
        {
            ScanServerLookup found = ScanServerFinder.Parse(List(App(Device, "https://scan.example.org")), audience);
            Assert.AreEqual(ScanServerFinder.NoServerPicked, found.Error);
        }

        [TestCase("not json", "The CI Portal's answer was not JSON: ")]
        [TestCase("{\"apps\":{}}", "The CI Portal's answer had no list of apps.")]
        [TestCase("[]", "The CI Portal's answer had no list of apps.")]
        public void AnAnswerOfAnotherShape_SaysSo(string json, string error)
        {
            StringAssert.StartsWith(error, ScanServerFinder.Parse(json, Device).Error);
        }

        // ---- A failed request ------------------------------------------------------------------------------------------

        [Test]
        public void AFailedRequest_SaysWhy()
        {
            Assert.AreEqual("Could not reach the CI Portal: timed out", ScanServerFinder.Refused(0, null, "timed out").Error);
            Assert.AreEqual("Could not reach the CI Portal.", ScanServerFinder.Refused(0, null, null).Error);
            ScanServerLookup refused = ScanServerFinder.Refused(401, "{\"error\":\"Invalid or expired access token\"}", null);
            Assert.IsTrue(refused.Unauthorized, "a 401: sign in again");
            Assert.AreEqual("The CI Portal answered HTTP 503 (Hub offline).", ScanServerFinder.Refused(503, "{\"error\":\"Hub offline\"}", null).Error);
            Assert.AreEqual("The CI Portal answered HTTP 403 (Not your device).", ScanServerFinder.Refused(403, "{\"message\":\"Not your device\"}", null).Error);
            Assert.AreEqual("The CI Portal answered HTTP 500.", ScanServerFinder.Refused(500, "<html>oops</html>", null).Error);
            Assert.IsFalse(ScanServerFinder.Refused(503, null, null).Unauthorized);
        }

        // ---- Whether asking again soon may help (ScanApp.LookAgainLater) ---------------------------------------------------

        [Test]
        public void NoAnswerFromThePortal_IsTransient_AndItsAnswersAreNot()
        {
            // No answer may pass by itself, so the app asks again within seconds; an answer would be the same again soon.
            Assert.IsTrue(ScanServerFinder.Refused(0, null, "timed out").Transient, "no answer");
            Assert.IsFalse(ScanServerFinder.Refused(0, null, "timed out").Silent, "the Portal's, not the servers': Start asks again");
            foreach (long status in new long[] { 408, 429, 500, 502, 503, 504 })
                Assert.IsTrue(ScanServerFinder.Refused(status, null, null).Transient, "HTTP " + status);
            foreach (long status in new long[] { 400, 401, 403, 404 })
                Assert.IsFalse(ScanServerFinder.Refused(status, null, null).Transient, "HTTP " + status);
            Assert.IsTrue(ScanServerFinder.Parse("<html>Sign in to this Wi-Fi network</html>", Device).Transient, "a Wi-Fi network's sign-in page is not the Portal's answer");
            Assert.IsFalse(ScanServerFinder.Parse("{\"apps\":{}}", Device).Transient, "the Portal's answer, of another shape");
            Assert.IsFalse(ScanServerFinder.Parse(List(), Device).Transient, "none listed");
            Assert.IsFalse(ScanServerFinder.Parse(List(App(Device, "http://localhost:5173", reach: ScanServerFinder.ThisMachine)), Device).Transient,
                           "none this device can reach");
            Assert.IsFalse(ScanServerFinder.Parse(List(App(Device, "https://scan.example.org")), Device).Transient, "found");
            Assert.IsFalse(ScanServerFinder.Parse(List(), null).Transient, "no server picked");
        }

        [Test]
        public void NoTokenToAskWith_OrATransportThatThrows_IsTransient()
        {
            // While signed in, no token means its renewal failed (no network at the start, say): it is tried again.
            var transport = new Transport();
            ScanServerLookup found = Find(transport, new Bearer { Token = null });
            Assert.IsTrue(found.Unauthorized);
            Assert.IsTrue(found.Transient);
            Assert.AreEqual(0, transport.Calls.Count, "nothing asked without a token");

            transport.Throws = true;
            Assert.IsTrue(Find(transport, new Bearer()).Transient);

            var notJson = new Transport();
            notJson.Replies.Enqueue(Json(200, "<html>Sign in to this Wi-Fi network</html>"));
            Assert.IsTrue(Find(notJson, new Bearer()).Transient, "a 200 that is not the Portal's JSON");
        }

        // ---- Which of the addresses listed answers (as the shells' checkScanServer) ------------------------------------------

        /// The Portal's list for the device, with its tailnet address first and its public one second.
        private static ScanServerLookup TailnetAndPublic() => ScanServerFinder.Parse(
            List(App(Device, "https://scan-hub.tailnet.example.org:18878", reach: "tailnet"), App(Device, "https://scan-hub.example.org", reach: "public")), Device);

        private static ScanServerLookup FirstThatAnswers(Transport transport, ScanServerLookup found, Func<string, string> unusable = null)
        {
            Task<ScanServerLookup> asking = ScanServerFinder.FirstThatAnswersAsync(transport, found, new Bearer(), unusable);
            Assert.IsTrue(asking.IsCompleted, "the fakes answer at once");
            return asking.Result;
        }

        private static HttpReply Who() => Json(200, "{\"sub\":\"user-1\",\"email\":\"someone@example.org\",\"name\":\"Someone Example\",\"via\":\"portal\"}");

        [Test]
        public void EveryAddressForTheDevice_IsACandidate_BestFirst()
        {
            ScanServerLookup found = TailnetAndPublic();
            CollectionAssert.AreEqual(new[] { "https://scan-hub.example.org", "https://scan-hub.tailnet.example.org:18878" },
                                      found.Candidates.Select(c => c.Url).ToArray());
            Assert.AreSame(found.Server, found.Candidates[0]);
            Assert.AreEqual("NotAsked", found.Server.Check.ToString(), "the list alone asks no Scan server");
            CollectionAssert.IsEmpty(ScanServerFinder.Parse(List(), Device).Candidates);
        }

        [Test]
        public void EachAddress_IsAskedWhoTheSignInIs_InTurn_UntilOneAnswers()
        {
            var transport = new Transport();
            transport.Replies.Enqueue(HttpReply.Refused("Cannot connect to destination host"));
            transport.Replies.Enqueue(Who());
            ScanServerLookup found = FirstThatAnswers(transport, TailnetAndPublic());
            Assert.IsTrue(found.Ok, found.Error);
            Assert.AreEqual("https://scan-hub.tailnet.example.org:18878", found.Server.Url, "the public address did not answer");
            Assert.AreEqual("Accepted", found.Server.Check.ToString());
            Assert.AreEqual(2, found.Listed);
            Assert.AreEqual(2, transport.Calls.Count);
            Assert.AreEqual("https://scan-hub.example.org/authenticate/whoami", transport.Calls[0].Url);
            Assert.AreEqual("https://scan-hub.tailnet.example.org:18878/authenticate/whoami", transport.Calls[1].Url);
            foreach (HttpCall call in transport.Calls)
            {
                Assert.AreEqual("GET", call.Method);
                Assert.AreEqual("Bearer access-token-for-tests-1", call.Headers["Authorization"], "with the sign-in, as the shells ask");
                Assert.AreEqual(ScanServerFinder.ProbeTimeoutSeconds, call.TimeoutSeconds, "a short wait for each, as the shells' 8 s");
            }
        }

        [Test]
        public void TheFirstThatAnswers_IsUsed_AndTheRestAreNotAsked()
        {
            // Any answer of the server's own: it is there, and the panel says what it said.
            var transport = new Transport();
            transport.Replies.Enqueue(Json(401, "{\"error\":\"unauthorized\"}"));
            ScanServerLookup found = FirstThatAnswers(transport, TailnetAndPublic());
            Assert.IsTrue(found.Ok, found.Error);
            Assert.AreEqual("https://scan-hub.example.org", found.Server.Url);
            Assert.AreEqual("Refused", found.Server.Check.ToString());
            Assert.AreEqual(1, transport.Calls.Count);
        }

        [Test]
        public void AServerListedOnlyOnTheTailnet_ThatDoesNotAnswer_SaysThisDeviceIsNotOnIt()
        {
            var transport = new Transport();
            ScanServerLookup found = FirstThatAnswers(transport,
                ScanServerFinder.Parse(List(App(Device, "https://scan-hub.tailnet.example.org:18878", reach: "tailnet")), Device));
            Assert.IsFalse(found.Ok);
            Assert.AreEqual("Your Scan server (Living room Hub) is listed only on your tailnet, and it did not answer: this device is not on your " +
                            "tailnet, or the server is off.", found.Error);
            Assert.IsTrue(found.Transient, "the device may join the tailnet, or the server come back: asked again soon");
            Assert.IsTrue(found.Silent, "the servers, not the Portal, gave no answer");
            Assert.IsFalse(found.Unauthorized);
            Assert.AreEqual(1, transport.Calls.Count);
        }

        /// The Portal's list for the device with only its tailnet address.
        private static ScanServerLookup TailnetOnly() =>
            ScanServerFinder.Parse(List(App(Device, "https://scan-hub.tailnet.example.org:18878", reach: "tailnet")), Device);

        [Test]
        public void AServerListedOnlyOnTheTailnet_ThatTimesOut_SaysThisDeviceIsNotOnIt()
        {
            // Off the tailnet, its address most often gives nothing within the 8 s, rather than a refusal.
            var transport = new Transport();
            transport.Replies.Enqueue(new HttpReply { Status = 0, TimedOut = true, Error = "Request timeout" });
            ScanServerLookup found = FirstThatAnswers(transport, TailnetOnly());
            Assert.IsFalse(found.Ok);
            Assert.AreEqual("Your Scan server (Living room Hub) is listed only on your tailnet, and it did not answer: this device is not on your " +
                            "tailnet, or the server is off.", found.Error);
            Assert.IsTrue(found.Transient);
            Assert.IsTrue(found.Silent);
            Assert.AreEqual(1, transport.Calls.Count);
        }

        [Test]
        public void AServerListedOnlyOnTheTailnet_ThatAnswers500_SaysWhatItAnswered_NotThatThisDeviceIsOffTheTailnet()
        {
            // A status means this device reached the server on the tailnet, so the tailnet is not why it cannot be used.
            var transport = new Transport();
            transport.Replies.Enqueue(Json(500, "{\"error\":\"oops\"}"));
            ScanServerLookup found = FirstThatAnswers(transport, TailnetOnly());
            Assert.IsFalse(found.Ok);
            Assert.AreEqual("Your Scan server (Living room Hub) answered HTTP 500 from here instead of checking your sign-in.", found.Error);
            StringAssert.DoesNotContain("tailnet", found.Error);
            Assert.IsTrue(found.Transient, "the server may mend: asked again soon");
            Assert.IsTrue(found.Silent, "no answer about the sign-in: Start does not wait for it while it has an address to fall back to");
            Assert.IsFalse(found.Unauthorized);
            Assert.AreEqual(1, transport.Calls.Count);
        }

        [TestCase(502, "Bad Gateway")]
        [TestCase(503, "Service Unavailable")]
        [TestCase(504, "Gateway Timeout")]
        public void AServerListedOnlyOnTheTailnet_WhoseProxyAnswers502To504_SaysWhatCame_AndThatTheServerMayBeOff(int status, string body)
        {
            // The proxy in front of the server answered, on the tailnet: this device is on it, and the server behind may be off.
            var transport = new Transport();
            transport.Replies.Enqueue(Json(status, body));
            ScanServerLookup found = FirstThatAnswers(transport, TailnetOnly());
            Assert.IsFalse(found.Ok);
            Assert.AreEqual("Your Scan server (Living room Hub) answered HTTP " + status + " from here: the server is off, or the proxy in front of " +
                            "it cannot reach it.", found.Error);
            StringAssert.DoesNotContain("tailnet", found.Error);
            Assert.IsTrue(found.Transient);
            Assert.IsTrue(found.Silent);
            Assert.AreEqual(1, transport.Calls.Count);
        }

        [Test]
        public void NoAddressThatAnswers_SaysSo()
        {
            // Nothing at all from either address: no connection to the public one, and nothing in time from the tailnet one.
            var transport = new Transport();
            transport.Replies.Enqueue(HttpReply.Refused("Cannot connect to destination host"));
            transport.Replies.Enqueue(new HttpReply { Status = 0, TimedOut = true, Error = "Request timeout" });
            ScanServerLookup found = FirstThatAnswers(transport, TailnetAndPublic());
            Assert.IsFalse(found.Ok);
            Assert.AreEqual("Your Scan server (Living room Hub) is listed, but it did not answer from here.", found.Error);
            Assert.IsTrue(found.Transient);
            Assert.IsTrue(found.Silent);
            Assert.AreEqual(2, transport.Calls.Count, "both asked");
        }

        [Test]
        public void AProxysBadGateway_IsNoAnswerOfTheServers_ButIsNamed()
        {
            // A proxy's 502 for a server that is off is no answer of the server's: the next address is asked. This device
            // reached the first address, though, so the words name what came rather than say nothing answered.
            var transport = new Transport();
            transport.Replies.Enqueue(Json(502, "Bad Gateway"));
            ScanServerLookup found = FirstThatAnswers(transport, TailnetAndPublic());
            Assert.IsFalse(found.Ok);
            Assert.AreEqual("Your Scan server (Living room Hub) answered HTTP 502 from here: the server is off, or the proxy in front of it " +
                            "cannot reach it.", found.Error);
            Assert.IsTrue(found.Transient);
            Assert.IsTrue(found.Silent);
            Assert.AreEqual(2, transport.Calls.Count, "both asked");

            // Nothing from the first address and a 500 from the second: the status is named, whichever address got it.
            var second = new Transport();
            second.Replies.Enqueue(HttpReply.Refused("Cannot connect to destination host"));
            second.Replies.Enqueue(Json(500, "{\"error\":\"oops\"}"));
            Assert.AreEqual("Your Scan server (Living room Hub) answered HTTP 500 from here instead of checking your sign-in.",
                            FirstThatAnswers(second, TailnetAndPublic()).Error);
        }

        [Test]
        public void AnAddressThisDeviceMayNotUse_IsNeverAsked()
        {
            // The transport policy: the sign-in's token never goes over plain http to the internet, not even to ask who it is.
            var transport = new Transport();
            ScanServerLookup listed = ScanServerFinder.Parse(List(App(Device, "http://scan-hub.example.org:18878")), Device);
            ScanServerLookup found = FirstThatAnswers(transport, listed, url => url.StartsWith("http://", StringComparison.Ordinal) ? "plain http" : null);
            Assert.IsFalse(found.Ok);
            Assert.AreEqual(ScanServerFinder.CannotUse + "plain http", found.Error);
            Assert.IsFalse(found.Transient, "the same again soon");
            Assert.IsFalse(found.Silent, "none was asked");
            Assert.AreEqual(0, transport.Calls.Count);

            transport.Replies.Enqueue(Who());
            found = FirstThatAnswers(transport, ScanServerFinder.Parse(List(App(Device, "http://scan-hub.example.org:18878"),
                                                                            App(Device, "https://scan-hub.tailnet.example.org:18878", reach: "tailnet")), Device),
                                     url => url.StartsWith("http://", StringComparison.Ordinal) ? "plain http" : null);
            Assert.AreEqual("https://scan-hub.tailnet.example.org:18878", found.Server.Url, "the next one is asked");
            Assert.AreEqual(1, transport.Calls.Count);
        }

        [Test]
        public void ALookUpThatFoundNone_IsNotAskedAbout()
        {
            var transport = new Transport();
            ScanServerLookup none = ScanServerFinder.Parse(List(), Device);
            Assert.AreSame(none, FirstThatAnswers(transport, none));
            Assert.AreEqual(0, transport.Calls.Count);
        }

        [TestCase(200, "{\"sub\":\"user-1\"}", "Accepted")]
        [TestCase(200, "{\"email\":\"someone@example.org\"}", "Accepted")]
        [TestCase(200, "<html>Sign in to continue</html>", "Refused")]
        [TestCase(200, "{\"name\":\"Someone Example\"}", "Refused")]
        [TestCase(401, "{\"error\":\"unauthorized\"}", "Refused")]
        [TestCase(403, "{\"error\":\"forbidden\"}", "NotAllowed")]
        [TestCase(404, "Not Found", "Open")]
        [TestCase(500, "{\"error\":\"oops\"}", "NoAnswer")]
        [TestCase(502, "Bad Gateway", "NoAnswer")]
        public void AnAnswerToWhoAmI_IsReadAsTheShellsReadIt(int status, string body, string check)
        {
            // A 200 that names nobody is another page (a proxy's own sign-in page); 404: the server has sign-in off.
            Assert.AreEqual(check, ScanServerFinder.CheckOf(Json(status, body)).ToString());
        }

        [Test]
        public void NoAnswerToWhoAmI_IsNoAnswer()
        {
            Assert.AreEqual("NoAnswer", ScanServerFinder.CheckOf(HttpReply.Refused("Cannot connect to destination host")).ToString());
            Assert.AreEqual("NoAnswer", ScanServerFinder.CheckOf(new HttpReply { Status = 0, TimedOut = true }).ToString());
            Assert.AreEqual("NoAnswer", ScanServerFinder.CheckOf(null).ToString());
        }

        // ---- The person's Memory (as the shells name it: "Memory: <name>") -------------------------------------------------

        /// An entry of the Portal's list of Memories (slug ci-memory).
        private static string Memory(string resource, string url, string reach = "public", string name = "Living room Hub") =>
            App(resource, url, reach, name).Replace("\"slug\":\"ci-web-xr-scan\"", "\"slug\":\"ci-memory\"");

        private static MemoryLookup FindMemory(Transport transport, Bearer bearer, string audience = Device)
        {
            Task<MemoryLookup> finding = ScanServerFinder.FindMemoryAsync(transport, Portal(), bearer, audience);
            Assert.IsTrue(finding.IsCompleted, "the fakes answer at once");
            return finding.Result;
        }

        [Test]
        public void TheMemory_IsAskedFor_WithTheSameSignIn()
        {
            Assert.AreEqual("https://portal.example.org/api/users/me/apps?slug=ci-memory&include=self-hosted", ScanServerFinder.MemoryUrl(Portal()));
            Assert.AreEqual(string.Empty, ScanServerFinder.MemoryUrl(default), "no Portal, no address");
            var transport = new Transport();
            transport.Replies.Enqueue(Json(200, List(Memory(Device, "https://memory.example.org"))));
            var bearer = new Bearer();
            MemoryLookup memory = FindMemory(transport, bearer);
            Assert.IsTrue(memory.Found, memory.Problem);
            Assert.AreEqual("Living room Hub", memory.Name);
            Assert.AreEqual(ScanServerFinder.MemoryUrl(Portal()), transport.Calls.Single().Url);
            Assert.AreEqual("Bearer " + bearer.Token, transport.Calls[0].Headers["Authorization"]);
        }

        [Test]
        public void TheMemory_IsTheOneOnTheSignInsDevice_RankedAsTheScanServers()
        {
            MemoryLookup memory = ScanServerFinder.ParseMemory(List(Memory("urn:ci:device:hub-2", "https://other.example.org", name: "Office Hub"),
                                                                    Memory(Device, "http://localhost:4000", reach: ScanServerFinder.ThisMachine, name: "Local"),
                                                                    Memory(Device, "https://memory.tailnet.example.org", reach: "tailnet", name: "Tailnet name"),
                                                                    Memory(Device, "https://memory.example.org", name: "Living room Hub")), Device);
            Assert.IsTrue(memory.Found);
            Assert.AreEqual("Living room Hub", memory.Name, "public first; never another device's, nor one only on its own computer");
            Assert.AreEqual("hub", ScanServerFinder.ParseMemory(List(Memory(Device, "https://memory.example.org", name: null)), Device).Name,
                            "with no device name, the device's slug");
        }

        [Test]
        public void NoMemoryOnTheDevice_IsAnAnswer()
        {
            MemoryLookup none = ScanServerFinder.ParseMemory(List(Memory("urn:ci:device:hub-2", "https://other.example.org")), Device);
            Assert.IsFalse(none.Found);
            Assert.IsTrue(none.Answered);
            Assert.IsNull(none.Problem, "none listed");
            MemoryLookup local = ScanServerFinder.ParseMemory(List(Memory(Device, "http://localhost:4000", reach: ScanServerFinder.ThisMachine)), Device);
            Assert.IsFalse(local.Found);
            Assert.IsTrue(local.Answered);
            Assert.AreEqual("Your Memory (Living room Hub) answers only on the computer it runs on, so this device cannot reach it.", local.Problem);
        }

        [Test]
        public void NoListOfMemories_SaysWhy()
        {
            var transport = new Transport();
            transport.Replies.Enqueue(Json(503, "{\"error\":\"Hub offline\"}"));
            MemoryLookup memory = FindMemory(transport, new Bearer());
            Assert.IsFalse(memory.Answered);
            Assert.IsFalse(memory.Found);
            Assert.IsTrue(memory.Transient);
            Assert.AreEqual("The CI Portal answered HTTP 503 (Hub offline).", memory.Problem);
            Assert.IsFalse(FindMemory(new Transport(), new Bearer(), audience: null).Answered, "a sign-in for no device asks nothing");
        }
    }
}
