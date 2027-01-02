using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Geo;
using Companion.Geo.History;
using Companion.Geo.Json;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using NUnit.Framework;

namespace Companion.Apps.Compass.Tests
{
    /// <summary>
    /// Compass's Companion Account against an in-memory CI Portal (core's <see cref="FakePortal"/>, with the person's list of
    /// Memories) and an in-memory Memory gateway that reads a Portal token as Memory's <c>history</c> scope does: the token on
    /// Memory calls and its one renewal, the Memory found from the token's audience, the pins from search where an older
    /// Memory's scope refuses <c>mapPins</c> and from <c>mapPins</c> where a newer one's reads it, the kinds of event refused
    /// and read likewise, the place feed across a change of credentials, and the account page's buttons. Nothing is sent
    /// anywhere, and every reply arrives at once.
    /// </summary>
    public class CompassPortalTests
    {
        [Test]
        public void BrowserQrOnlyBindsThePublicCodeToOurPortal()
        {
            const string ticket = "2b372590-17b4-41ff-a713-6f53fec8828b";
            Assert.IsTrue(BrowserPair.IsPortal("https://hub.ci.computer/"));
            Assert.IsFalse(BrowserPair.IsPortal("https://hub.ci.computer.example.org"));
            Assert.IsFalse(BrowserPair.IsPortal("http://hub.ci.computer"));
            Assert.IsNull(BrowserPair.LinkBody("https://example.org/" + ticket, "WDJB-MJHT"));
            Assert.IsNull(BrowserPair.LinkBody(Guid.Empty.ToString(), "WDJBMJHT"));
            Assert.IsNull(BrowserPair.LinkBody(ticket, "invalid!"));
            Assert.AreEqual("{\"ticket\":\"" + ticket + "\",\"user_code\":\"WDJBMJHT\"}",
                BrowserPair.LinkBody(ticket, "WDJB-MJHT", forScan: false));
        }

        private const string PortalAddress = "https://portal.example.org";
        private const string MemoryAddress = "https://memory.example.org";
        private const string ReadKey = "synthetic-read-key";
        private static readonly GeoPoint Here = new GeoPoint(37.8047, -122.443);

        private long _now;
        private FakePortal _portalServer;
        private PortalWithApps _portalTransport;
        private GatewayMemory _memoryServer;
        private MemorySettingsStore _settings;
        private readonly List<PortalAccountPage> _pages = new List<PortalAccountPage>();

        [SetUp]
        public void SetUp()
        {
            _now = 1_767_225_600_000; // 2026-01-01 00:00 UTC
            _portalServer = new FakePortal { Clock = () => _now, Interval = 1, PickedMemory = "dev-2" };
            _portalTransport = new PortalWithApps(_portalServer);
            _memoryServer = new GatewayMemory { AcceptedKey = ReadKey };
            _memoryServer.AcceptsToken = token => token == _portalServer.LastAccessToken;
            GeoWeb.TransportForTests = _memoryServer;
            _settings = new MemorySettingsStore();
        }

        [TearDown]
        public void TearDown()
        {
            GeoWeb.TransportForTests = null;
            PortalAccountPage.OpenUrlForTests = null;
            foreach (PortalAccountPage page in _pages)
            {
                if (page.Qr != null) UnityEngine.Object.DestroyImmediate(page.Qr);
            }
            _pages.Clear();
        }

        // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────

        private CompassPortal MakePortal(string address = PortalAddress)
        {
            var portal = new CompassPortal(_portalTransport, _settings, "Quest 3", "Android OS 14", () => _now, () => _now);
            if (address != null) portal.SetAddress(CleartextPolicy.Evaluate(address, false, new string[0], "test"));
            return portal;
        }

        /// <summary>Shows a code, approves it on the Portal (picking <see cref="FakePortal.PickedMemory"/>) and waits for the poll.</summary>
        private void SignIn(CompassPortal portal)
        {
            portal.SignIn.SignIn.Begin();
            Assert.AreEqual(DeviceSignInState.ShowingCode, portal.SignIn.SignIn.State, portal.SignIn.SignIn.Message);
            _portalServer.Approve();
            Advance(portal, _portalServer.Interval);
            Assert.AreEqual(DeviceSignInState.SignedIn, portal.SignIn.SignIn.State, portal.SignIn.SignIn.Message);
        }

        /// <summary>Moves the clock on and ticks the sign-in, as frames would.</summary>
        private void Advance(CompassPortal portal, double seconds)
        {
            long until = _now + (long)(seconds * 1000);
            while (_now < until)
            {
                _now = Math.Min(until, _now + 100);
                portal.Tick();
            }
        }

        private PortalAccountPage Page(CompassPortal portal, bool canOpenLinks, Action closed = null, Action typeAddress = null)
        {
            var page = new PortalAccountPage(null, portal, "Purpose.", canOpenLinks, closed, typeAddress);
            _pages.Add(page);
            return page;
        }

        private static string[] Labels(CompassUi.Screen screen) => screen.Actions.Select(a => a.label).ToArray();

        private static void Press(CompassUi.Screen screen, string label)
        {
            (string label, Action action) button = screen.Actions.FirstOrDefault(a => a.label == label);
            Assert.IsNotNull(button.action, label + " is not on the page");
            button.action();
        }

        private static MemoryConnection Signed(IBearerTokenSource tokens)
        {
            var memory = new MemoryConnection(null);
            memory.UseBearer(MemoryAddress + "/", tokens);
            return memory;
        }

        private static T Done<T>(Task<T> task)
        {
            Assert.IsTrue(task.IsCompleted, "answered at once");
            return task.Result;
        }

        private static void Done(Task task)
        {
            Assert.IsTrue(task.IsCompleted, "finished at once");
            if (task.IsFaulted) throw task.Exception;
        }

        private MemoriesResult Places(MemoryConnection memory) => Done(memory.PlacesNearAsync(Here.LatitudeDeg, Here.LongitudeDeg, 1000));

        private string[] Operations() => _memoryServer.Calls.Select(c => c.Operation).ToArray();

        // ── The token on Memory calls ────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void WithAPortalSignIn_MemoryIsAskedBehindItsGateway_WithTheTokenOnly()
        {
            var tokens = new Tokens { Current = "token-1" };
            _memoryServer.AcceptsToken = token => token == "token-1";
            MemoryConnection memory = Signed(tokens);
            Assert.IsTrue(memory.IsConfigured);
            Assert.IsTrue(memory.UsesPortalSignIn);
            Assert.AreEqual(MemoryAddress, memory.ServerUrl);
            Assert.AreEqual(MemoryAddress + "/api/graphql", memory.GraphqlUrl);

            MemoriesResult places = Places(memory);

            Assert.IsTrue(places.Ok, places.Error);
            Assert.AreEqual(new[] { "ciserver_place_p1" }, places.Places.Select(p => p.Id).ToArray());
            GatewayMemory.Call call = _memoryServer.Calls.Single();
            Assert.AreEqual(MemoryAddress + "/api/graphql", call.Url);
            Assert.AreEqual("Bearer token-1", call.Authorization);
            Assert.IsNull(call.ApiKey, "no key goes with a Portal token");
            Assert.AreEqual(0, tokens.Renewals);
            Assert.AreEqual("connected", memory.Status);
        }

        [TestCase(200, TestName = "ATokenRefusedInTheAnswer_IsRenewedOnce_AndTheCallRetried")]
        [TestCase(401, TestName = "ATokenRefusedWithA401_IsRenewedOnce_AndTheCallRetried")]
        public void ARefusedToken_IsRenewedOnce_AndTheCallRetried(int refusal)
        {
            _memoryServer.RefusalStatus = refusal;
            var tokens = new Tokens { Current = "old" };
            tokens.Next.Enqueue("new");
            _memoryServer.AcceptsToken = token => token == "new";
            MemoryConnection memory = Signed(tokens);

            MemoriesResult places = Places(memory);

            Assert.IsTrue(places.Ok, places.Error);
            Assert.AreEqual(1, tokens.Renewals);
            Assert.AreEqual(new[] { "Bearer old", "Bearer new" }, _memoryServer.Calls.Select(c => c.Authorization).ToArray());
            Assert.AreEqual("connected", memory.Status);
        }

        [Test]
        public void ATokenStillRefusedAfterItsRenewal_IsNotRenewedAgain_ButTheNextSignInIsTried()
        {
            var tokens = new Tokens { Current = "old" };
            tokens.Next.Enqueue("renewed");
            _memoryServer.AcceptsToken = token => false;
            MemoryConnection memory = Signed(tokens);

            MemoriesResult first = Places(memory);
            Assert.IsTrue(first.IsUnauthenticated, first.Error);
            Assert.AreEqual(1, tokens.Renewals);
            Assert.AreEqual(2, _memoryServer.Calls.Count, "the call and its one retry");
            Assert.AreEqual("sign-in refused", memory.Status);

            MemoriesResult second = Places(memory);
            Assert.IsTrue(second.IsUnauthenticated);
            Assert.AreEqual(1, tokens.Renewals, "a token refused after its renewal is not renewed again: the Portal's one-time refresh tokens are kept");
            Assert.AreEqual(3, _memoryServer.Calls.Count);

            tokens.Current = "signed-in-again";
            _memoryServer.AcceptsToken = token => token == "signed-in-again";
            MemoriesResult third = Places(memory);
            Assert.IsTrue(third.Ok, third.Error);
            Assert.AreEqual("connected", memory.Status);
        }

        [Test]
        public void SignedOut_NothingIsSent_AndTheStatusSaysSo()
        {
            MemoryConnection memory = Signed(new Tokens { Current = null });

            MemoriesResult all = Done(memory.MemoriesAsync(Here.LatitudeDeg, Here.LongitudeDeg, 1000, null));

            Assert.IsFalse(all.Ok);
            Assert.IsTrue(all.IsUnauthenticated);
            Assert.AreEqual(0, _memoryServer.Calls.Count, "no token: nothing is sent");
            Assert.AreEqual("signed out", memory.Status, "not 'sign-in refused': there was no token to refuse");
        }

        [Test]
        public void Photos_AreFetchedWithoutTheToken()
        {
            MemoryConnection memory = Signed(new Tokens { Current = "token-1" });
            DateTime now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
            memory.UtcNow = () => now;

            WebReply reply = Done(memory.MediaAsync(new MediaLink("/photos/p1.jpg?sig=1", now)));

            Assert.AreEqual(200, reply.Status, reply.Describe());
            GatewayMemory.Call call = _memoryServer.Calls.Single();
            Assert.AreEqual(MemoryAddress + "/static/photos/p1.jpg?sig=1", call.Url);
            Assert.IsNull(call.Authorization, "Memory's static route refuses any request with credentials");
            Assert.IsNull(call.ApiKey);
        }

        [Test]
        public void AnAddressTypedIn_IsAskedAtItsApi_WithItsKey()
        {
            var memory = new MemoryConnection(MemoryAddress, ReadKey);

            MemoriesResult places = Places(memory);

            Assert.IsTrue(places.Ok, places.Error);
            Assert.IsFalse(memory.UsesPortalSignIn);
            GatewayMemory.Call call = _memoryServer.Calls.Single();
            Assert.AreEqual(MemoryAddress + "/graphql", call.Url);
            Assert.AreEqual(ReadKey, call.ApiKey);
            Assert.IsNull(call.Authorization);
        }

        // ── The Memory the sign-in is for ────────────────────────────────────────────────────────────────────────────

        [Test]
        public void SigningIn_FindsTheMemoryTheTokenIsFor_OnThePortalsList()
        {
            CompassPortal portal = MakePortal();
            Assert.AreEqual(CompassPortal.MemoryState.None, portal.State);

            SignIn(portal);

            Assert.AreEqual(CompassPortal.MemoryState.Found, portal.State, portal.MemoryProblem);
            Assert.AreEqual(MemoryAddress, portal.Memory.Url);
            Assert.AreEqual("Office Hub", portal.Memory.Name);
            Assert.AreEqual("urn:ci:device:dev-2", portal.Memory.Resource);
            Assert.IsFalse(portal.Memory.SelfHosted);
            HttpCall apps = _portalTransport.AppsCalls.Single();
            Assert.AreEqual("GET", apps.Method);
            Assert.AreEqual(PortalAddress + "/api/users/me/apps?slug=ci-memory&include=self-hosted", apps.Url);
            Assert.AreEqual("Bearer " + _portalServer.LastAccessToken, apps.Headers["Authorization"]);
            Assert.IsNull(portal.MemoryProblem);
        }

        [Test]
        public void ASignInForNoMemory_SaysToPickOne_AndAsksNothing()
        {
            _portalServer.PickedMemory = null;
            CompassPortal portal = MakePortal();

            SignIn(portal);

            Assert.AreEqual(CompassPortal.MemoryState.Failed, portal.State);
            Assert.AreEqual(MemoryLookup.NoMemoryPicked, portal.MemoryProblem);
            Assert.IsNull(portal.Memory);
            Assert.AreEqual(0, _portalTransport.AppsCalls.Count);
        }

        [Test]
        public void MissingSelection_NeedsExplicitRepairAndOnlyThenRequestsANewCode()
        {
            _portalServer.PickedMemory = null;
            CompassPortal portal = MakePortal();
            SignIn(portal);
            PortalAccountPage page = Page(portal, false);
            CompassUi.Screen screen = page.Build();
            Assert.AreEqual("Choose a Memory", screen.Primary);
            CollectionAssert.DoesNotContain(Labels(screen), "Retry");
            Press(screen, "Choose a Memory");
            Assert.IsTrue(portal.SignedIn);
            Assert.AreEqual("Pair again", page.Build().Primary);
            Press(page.Build(), "Back");
            Assert.IsTrue(portal.SignedIn);
            Assert.AreEqual(0, _portalTransport.AppsCalls.Count);
            Press(page.Build(), "Choose a Memory");
            Press(page.Build(), "Pair again");
            Assert.IsFalse(portal.SignedIn);
            Assert.AreEqual(DeviceSignInState.ShowingCode, portal.SignIn.SignIn.State);
        }

        [Test]
        public void TheListRefusingTheToken_RenewsItOnce_ThenFindsTheMemory()
        {
            _portalTransport.RefuseNext = 1;
            CompassPortal portal = MakePortal();

            SignIn(portal);

            Assert.AreEqual(CompassPortal.MemoryState.Found, portal.State, portal.MemoryProblem);
            Assert.AreEqual(1, _portalServer.To(PortalSignIn.RefreshPath).Count, "one renewal");
            Assert.AreEqual(2, _portalTransport.AppsCalls.Count, "the list and one retry");
            Assert.AreEqual("Bearer " + _portalServer.LastAccessToken, _portalTransport.AppsCalls[1].Headers["Authorization"], "the renewed token");
        }

        [Test]
        public void AMemoryTheListDoesNotHave_IsAProblemToShow_AndCanBeLookedForAgain()
        {
            _portalTransport.AppsJson = "{\"apps\":[]}";
            CompassPortal portal = MakePortal();
            SignIn(portal);
            Assert.AreEqual(CompassPortal.MemoryState.Failed, portal.State);
            Assert.AreEqual("The CI Portal lists no Memory for this account.", portal.MemoryProblem);

            _portalTransport.AppsJson = null;
            portal.FindMemoryAgain();

            Assert.AreEqual(CompassPortal.MemoryState.Found, portal.State, portal.MemoryProblem);
            Assert.AreEqual(2, _portalTransport.AppsCalls.Count);
        }

        [Test]
        public void SigningOut_ForgetsTheMemory()
        {
            CompassPortal portal = MakePortal();
            SignIn(portal);
            int changes = 0;
            portal.Changed += () => changes++;

            portal.SignOut();

            Assert.IsFalse(portal.SignedIn);
            Assert.AreEqual(CompassPortal.MemoryState.None, portal.State);
            Assert.IsNull(portal.Memory);
            Assert.Greater(changes, 0);
        }

        [Test]
        public void AKeptSignIn_FindsItsMemoryAtStart()
        {
            SignIn(MakePortal());
            Assert.AreEqual(1, _portalTransport.AppsCalls.Count);

            CompassPortal restarted = MakePortal();

            Assert.IsTrue(restarted.SignedIn, "the tokens are kept per Portal and app");
            Assert.AreEqual(CompassPortal.MemoryState.Found, restarted.State, restarted.MemoryProblem);
            Assert.AreEqual(2, _portalTransport.AppsCalls.Count);
        }

        [Test]
        public void AnotherPortal_IsAnotherSignIn_WithNoMemoryYet()
        {
            CompassPortal portal = MakePortal();
            SignIn(portal);

            portal.SetAddress(CleartextPolicy.Evaluate("https://other-portal.example.org", false, new string[0], "test"));

            Assert.IsFalse(portal.SignedIn);
            Assert.AreEqual(CompassPortal.MemoryState.None, portal.State);
            Assert.AreEqual("https://other-portal.example.org", portal.Origin);
        }

        // ── The pins and the kinds: an older Memory refuses them to a Portal sign-in, a newer one reads them ─────────

        [Test]
        public void UnderAnOlderHistoryScope_ThePlacesStay_AndThePinsComeFromSearch()
        {
            MemoryConnection memory = Signed(new Tokens { Current = "token-1" });
            _memoryServer.AcceptsToken = token => token == "token-1";

            MemoriesResult all = Done(memory.MemoriesAsync(Here.LatitudeDeg, Here.LongitudeDeg, 1000, null));

            Assert.IsTrue(all.Ok, all.Error);
            Assert.IsTrue(memory.PinsBySearch);
            Assert.AreEqual(new[] { "CompanionCompassPlaces", "CompanionCompassPins", "CompanionCompassPinsSearch" }, Operations());
            CollectionAssert.AreEquivalent(new[] { "ciserver_place_p1", "ciserver_event_e1", "ciserver_event_e2" }, all.Places.Select(p => p.Id).ToArray());
            Assert.AreEqual(2, all.TotalPins);
            JsonNode input = _memoryServer.Calls[2].Variables["input"];
            Assert.IsTrue(input["hasLocation"].AsBool(false));
            Assert.AreEqual("event", input["includeTypes"][0].AsString());
            Assert.AreEqual(4, input["bbox"].Count);
            Assert.IsTrue(input["shareToken"].IsMissing, "the history scope refuses a search with a share token");
            Assert.AreEqual("connected", memory.Status);

            _memoryServer.Calls.Clear();
            MemoriesResult pins = Done(memory.PinsAsync(Here.LatitudeDeg, Here.LongitudeDeg, 1000, null, null, null));
            Assert.IsTrue(pins.Ok, pins.Error);
            Assert.AreEqual(new[] { "CompanionCompassPinsSearch" }, Operations(), "remembered: mapPins is not asked again");
        }

        [Test]
        public void UnderANewerHistoryScope_ThePinsComeFromMapPins_WithTheSignIn()
        {
            MemoryConnection memory = Signed(new Tokens { Current = "token-1" });
            _memoryServer.AcceptsToken = token => token == "token-1";
            _memoryServer.PinsAndKindsInHistoryScope = true;

            MemoriesResult all = Done(memory.MemoriesAsync(Here.LatitudeDeg, Here.LongitudeDeg, 1000, null));

            Assert.IsTrue(all.Ok, all.Error);
            Assert.IsFalse(memory.PinsBySearch);
            Assert.AreEqual(new[] { "CompanionCompassPlaces", "CompanionCompassPins" }, Operations());
            CollectionAssert.AreEquivalent(new[] { "ciserver_place_p1", "ciserver_event_e1", "ciserver_event_e2" }, all.Places.Select(p => p.Id).ToArray());
            Assert.AreEqual(2, all.TotalPins);
            Assert.AreEqual("Bearer token-1", _memoryServer.Calls[1].Authorization);
            Assert.AreEqual("connected", memory.Status);

            _memoryServer.Calls.Clear();
            MemoriesResult pins = Done(memory.PinsAsync(Here.LatitudeDeg, Here.LongitudeDeg, 1000, null, null, null));
            Assert.IsTrue(pins.Ok, pins.Error);
            Assert.AreEqual(new[] { "CompanionCompassPins" }, Operations(), "still from mapPins");
        }

        [Test]
        public void TheKinds_AnOlderHistoryScopeRefusesThem_ANewerOneReadsThem()
        {
            MemoryConnection memory = Signed(new Tokens { Current = "token-1" });
            _memoryServer.AcceptsToken = token => token == "token-1";

            MemoryAnswer<List<string>> older = Done(memory.EventTypesAsync());
            Assert.IsFalse(older.HasValue);
            Assert.IsTrue(older.IsForbidden, older.Error);

            _memoryServer.PinsAndKindsInHistoryScope = true;
            MemoryAnswer<List<string>> newer = Done(memory.EventTypesAsync());
            Assert.IsTrue(newer.HasValue, newer.Error);
            CollectionAssert.AreEquivalent(new[] { "photo", "visited" }, newer.Value);

            Assert.AreEqual(new[] { "CompanionCompassEventTypes", "CompanionCompassEventTypes" }, Operations());
            Assert.IsTrue(_memoryServer.Calls.All(c => c.Authorization == "Bearer token-1"));
        }

        [Test]
        public void WithAKey_ThePinsComeFromMapPins()
        {
            var memory = new MemoryConnection(MemoryAddress, ReadKey);

            MemoriesResult all = Done(memory.MemoriesAsync(Here.LatitudeDeg, Here.LongitudeDeg, 1000, null));

            Assert.IsTrue(all.Ok, all.Error);
            Assert.IsFalse(memory.PinsBySearch);
            Assert.AreEqual(new[] { "CompanionCompassPlaces", "CompanionCompassPins" }, Operations());
            Assert.AreEqual(3, all.Places.Count);
        }

        [Test]
        public void OtherCredentials_AskForMapPinsAgain()
        {
            MemoryConnection memory = Signed(new Tokens { Current = "token-1" });
            _memoryServer.AcceptsToken = token => token == "token-1";
            Done(memory.MemoriesAsync(Here.LatitudeDeg, Here.LongitudeDeg, 1000, null));
            Assert.IsTrue(memory.PinsBySearch);
            int generation = memory.Generation;

            memory.Configure(MemoryAddress, ReadKey);

            Assert.IsFalse(memory.UsesPortalSignIn);
            Assert.IsFalse(memory.PinsBySearch);
            Assert.AreNotEqual(generation, memory.Generation);
            _memoryServer.Calls.Clear();
            Done(memory.PinsAsync(Here.LatitudeDeg, Here.LongitudeDeg, 1000, null, null, null));
            Assert.AreEqual(new[] { "CompanionCompassPins" }, Operations());
        }

        [Test]
        public void ThePinsFailing_LeavesThePlaces_InTheFeed()
        {
            MemoryConnection memory = Signed(new Tokens { Current = "token-1" });
            _memoryServer.AcceptsToken = token => token == "token-1";
            _memoryServer.Override["CompanionCompassPinsSearch"] =
                FakePortal.Json(200, "{\"errors\":[{\"message\":\"search is down\",\"extensions\":{\"code\":\"INTERNAL_SERVER_ERROR\"}}],\"data\":null}");
            var feed = new PlaceFeed { UseWikipedia = false, UseOverpass = false, RadiusM = 1000, Memory = memory };

            Done(feed.RefreshAsync(Here));

            Assert.AreEqual(new[] { "ciserver_place_p1" }, feed.Places().Select(p => p.Id).ToArray());
            Assert.AreEqual("Memories 1; pins failed (search is down)", feed.DescribeShort());
        }

        [Test]
        public void AMemoryNoRequestReaches_IsNamedInTheFeed()
        {
            // As on the Quest on 2026-12-05: the CI Portal listed a Private VPN Memory under a public name with no DNS record.
            MemoryConnection memory = Signed(new Tokens { Current = "token-1" });
            _memoryServer.AcceptsToken = token => token == "token-1";
            var noSuchHost = new HttpReply { Status = 0, Error = "Cannot resolve destination host" };
            foreach (string operation in new[] { "CompanionCompassPlaces", "CompanionCompassPins", "CompanionCompassPinsSearch" })
                _memoryServer.Override[operation] = noSuchHost;
            var feed = new PlaceFeed { UseWikipedia = false, UseOverpass = false, RadiusM = 1000, Memory = memory };

            Done(feed.RefreshAsync(Here));

            Assert.AreEqual("Memories failed (CI-Server at memory.example.org: Cannot resolve destination host)", feed.DescribeShort());
        }

        [Test]
        public void OtherCredentials_DoNotShowWhatTheSignInRead()
        {
            MemoryConnection memory = Signed(new Tokens { Current = "token-1" });
            _memoryServer.AcceptsToken = token => token == "token-1";
            var feed = new PlaceFeed { UseWikipedia = false, UseOverpass = false, RadiusM = 1000, Memory = memory };
            Done(feed.RefreshAsync(Here));
            Assert.AreEqual(3, feed.Places().Count);

            memory.Configure(MemoryAddress, "another-key");
            Done(feed.RefreshAsync(Here));

            Assert.AreEqual(0, feed.Places().Count, "the old sign-in's memories are not kept as the 'last good' answer for other credentials");
            StringAssert.DoesNotContain("showing the last", feed.Describe());

            memory.UseBearer(MemoryAddress, new Tokens { Current = "token-1" });
            Done(feed.RefreshAsync(Here));
            Assert.AreEqual(3, feed.Places().Count);
            int changes = 0;
            feed.Changed += () => changes++;
            feed.ForgetMemories();
            Assert.AreEqual(0, feed.Places().Count, "signed out: Compass drops them at once, before any refresh");
            StringAssert.DoesNotContain(PlaceFeed.MemoriesSource, feed.Describe());
            Assert.AreEqual(1, changes);
        }

        // ── The account page ─────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void ThePage_WithNoPortalAddress_OffersToTypeOne()
        {
            int typed = 0, closed = 0;
            CompassPortal portal = MakePortal(null);
            PortalAccountPage page = Page(portal, true, () => closed++, () => typed++);

            page.Open();
            CompassUi.Screen screen = page.Build();

            Assert.AreEqual(PortalAccountPage.Title, screen.Title);
            Assert.AreEqual(new[] { "Portal address", "Back" }, Labels(screen));
            StringAssert.StartsWith("No CI Portal address is set.\n", screen.Body);
            StringAssert.Contains("Press Portal address to type one, such as hub.ci.computer.", screen.Body);
            StringAssert.DoesNotContain("portalUrl", screen.Body, "a launch argument is for developers, not on the page");
            Assert.IsNull(screen.Picture);
            Assert.IsNull(screen.Lead);
            Assert.AreEqual(0, _portalServer.Requests.Count, "nothing is sent");
            Press(screen, "Portal address");
            Assert.AreEqual(1, typed);
            Press(screen, "Back");
            Assert.AreEqual(1, closed);
        }

        [Test]
        public void ThePage_ShowsTheCodeAndItsQr_ThenTheAccountAndItsMemory()
        {
            string opened = null;
            PortalAccountPage.OpenUrlForTests = url => opened = url;
            CompassPortal portal = MakePortal();
            PortalAccountPage page = Page(portal, true);

            page.Open();
            CompassUi.Screen screen = page.Build();

            Assert.AreEqual(PortalAccountPage.Title, screen.Title);
            Assert.AreEqual(new[] { "New code", "Open link", "Cancel" }, Labels(screen));
            Assert.AreEqual("WDJB-MJHT", screen.Lead, "the code, grouped, in large type above the text");
            StringAssert.DoesNotContain("WDJB-MJHT", screen.Body, "said once");
            StringAssert.StartsWith("1. On your phone, open\nportal.example.org/device\n2. Enter the code above.\nIt expires in ", screen.Body,
                "the address as it is typed, on a line of its own");
            StringAssert.Contains("3. Sign in and choose your Memory.", screen.Body);
            StringAssert.DoesNotContain("CI Portal:", screen.Body, "the address above is the Portal's");
            StringAssert.DoesNotContain("Purpose.", screen.Body);
            Assert.IsNotNull(screen.Picture, "the QR code of the address with the code in it");
            Assert.AreSame(page.Qr, screen.Picture);
            Assert.IsTrue(screen.PictureLarge, "under the text, which keeps the panel's width for the address");
            Assert.AreEqual(PortalAccountPage.QrMm, screen.PictureMaxMm);
            Assert.AreEqual(PortalAccountPage.ScanCaption, screen.Caption);
            Press(screen, "Open link");
            Assert.AreEqual("https://portal.example.org/device?user_code=WDJBMJHT", opened);

            _portalServer.Approve();
            Advance(portal, _portalServer.Interval);
            screen = page.Build();

            Assert.AreEqual(PortalAccountPage.SignedInTitle, screen.Title);
            Assert.AreEqual(new[] { "Sign out", "Back" }, Labels(screen));
            StringAssert.Contains("Signed in as Someone Example (someone@example.org).", screen.Body);
            StringAssert.Contains("Your Memory: Office Hub, memory.example.org.", screen.Body);
            StringAssert.EndsWith("CI Portal: https://portal.example.org", screen.Body);
            StringAssert.DoesNotContain("Purpose.", screen.Body, "the Memory line says what the sign-in reads");
            Assert.IsNull(screen.Picture, "the code's QR goes once signed in");
            Assert.IsNull(screen.Caption);
            Assert.IsNull(screen.Lead, "and so does the code");
            foreach (string secret in _portalServer.Secrets) StringAssert.DoesNotContain(secret, screen.Body);

            Press(screen, "Sign out");
            Assert.IsFalse(portal.SignedIn);
            Assert.AreEqual(PortalAccountPage.Title, page.Build().Title);
        }

        [TestCase("https://portal.example.org/device", "portal.example.org/device")]
        [TestCase("HTTPS://portal.example.org/device", "portal.example.org/device")]
        [TestCase("http://portal.test:8787/device", "http://portal.test:8787/device")]
        public void TheAddressToOpen_IsShownAsItIsTyped_ACleartextOneWithItsScheme(string address, string shown) =>
            Assert.AreEqual(shown, PortalAccountPage.AsTyped(address));

        [Test]
        public void ThePage_OnAHeadset_LeadsWithTheCodeAndOffersAnOptionalQr()
        {
            CompassPortal portal = MakePortal();
            PortalAccountPage page = Page(portal, false);

            page.Open();
            CompassUi.Screen screen = page.Build();

            Assert.AreEqual(new[] { "New code", "QR for cast", "Cancel" }, Labels(screen));
            StringAssert.DoesNotContain("Open link", screen.Body);
            Assert.AreEqual("WDJB-MJHT", screen.Lead);
            Assert.IsNull(page.Qr, "no phone's camera sees inside a headset");
            Assert.IsNull(screen.Picture);
            Assert.IsFalse(screen.PictureLarge, "no room kept for one");
            Assert.IsNull(screen.Caption, "no line asking to scan it");
            StringAssert.Contains("\nportal.example.org/device\n", screen.Body, "the address to type");
        }

        [Test]
        public void ThePage_WithAnAddressItCantUse_SaysWhy()
        {
            CompassPortal portal = MakePortal("http://portal.example.org");
            PortalAccountPage page = Page(portal, false);

            CompassUi.Screen screen = page.Build();

            Assert.AreEqual(new[] { "Portal address", "Back" }, Labels(screen));
            Assert.IsNotEmpty(portal.Address.Message);
            StringAssert.StartsWith("The CI Portal address can't be used.\n" + portal.Address.Message + "\n", screen.Body);
            StringAssert.EndsWith("Press Portal address to type one, such as hub.ci.computer.", screen.Body,
                "why, rather than what signing in is for: both ran past the panel");
            Assert.IsNull(screen.Lead);
            Assert.AreEqual(0, _portalServer.Requests.Count, "nothing is sent");
        }

        [Test]
        public void ThePublicPortal_IsTheAddress_WhenTheAppsOwnNamesNone()
        {
            ServiceEndpoints none = CompassApp.WithPublicPortal(null);
            ServiceEndpoints asset = ServiceEndpoints.CreateEmpty();
            asset.devCleartextHosts.Add("192.168.1.20");
            ServiceEndpoints blank = CompassApp.WithPublicPortal(asset);
            ServiceEndpoints named = ServiceEndpoints.CreateEmpty();
            named.SetAssetValue(CompanionService.Portal, "https://portal.example.org");
            ServiceEndpoints kept = CompassApp.WithPublicPortal(named);
            try
            {
                Assert.AreEqual(CompassPortal.PublicAddress, none.AssetValue(CompanionService.Portal));
                Assert.AreEqual(CompassPortal.PublicAddress, blank.AssetValue(CompanionService.Portal));
                Assert.AreEqual(new[] { "192.168.1.20" }, blank.devCleartextHosts.ToArray(), "the rest of the asset comes along");
                Assert.AreEqual(string.Empty, asset.AssetValue(CompanionService.Portal), "the asset itself is not changed");
                Assert.AreEqual("https://portal.example.org", kept.AssetValue(CompanionService.Portal), "an app's own Portal wins");
                Assert.AreEqual("https://hub.ci.computer", CompassPortal.PublicAddress, "core's CompanionAccount uses this one too");
            }
            finally
            {
                foreach (ServiceEndpoints each in new[] { none, asset, blank, named, kept }) UnityEngine.Object.DestroyImmediate(each);
            }
        }

        [Test]
        public void ThePage_WhenTheMemoryIsNotFound_OffersToLookAgain()
        {
            _portalTransport.AppsJson = "{\"apps\":[]}";
            CompassPortal portal = MakePortal();
            SignIn(portal);
            PortalAccountPage page = Page(portal, true);

            CompassUi.Screen screen = page.Build();

            Assert.AreEqual(new[] { "Retry", "Choose a Memory", "Sign out", "Back" }, Labels(screen));
            StringAssert.Contains("The CI Portal lists no Memory for this account.", screen.Body);
            _portalTransport.AppsJson = null;
            Press(screen, "Retry");
            Assert.AreEqual(CompassPortal.MemoryState.Found, portal.State, portal.MemoryProblem);
            Assert.AreEqual(new[] { "Sign out", "Back" }, Labels(page.Build()));
        }

        // ── Fakes ────────────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>A token source the test drives: the token now, the ones renewals give, and how many renewals were asked.</summary>
        private sealed class Tokens : IBearerTokenSource
        {
            public string Current;
            public readonly Queue<string> Next = new Queue<string>();
            public int Renewals;

            public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

            public Task<bool> RenewAfterUnauthorizedAsync(string refusedToken, CancellationToken cancellationToken = default)
            {
                if (Current == null) return Task.FromResult(false);
                if (refusedToken != null && refusedToken != Current) return Task.FromResult(true);
                Renewals++;
                if (Next.Count == 0) return Task.FromResult(false);
                Current = Next.Dequeue();
                return Task.FromResult(true);
            }
        }

        /// <summary>
        /// The CI Portal with the person's list of Memories (<c>GET /api/users/me/apps</c>, for the last access token only):
        /// every other request goes to core's <see cref="FakePortal"/>.
        /// </summary>
        private sealed class PortalWithApps : IHttpTransport
        {
            public const string DefaultApps =
                "{\"apps\":[{\"slug\":\"ci-memory\",\"url\":\"https://home.example.org\",\"deviceName\":\"Home Hub\",\"deviceSlug\":\"home-hub\"," +
                "\"resource\":\"urn:ci:device:dev-1\"},{\"slug\":\"ci-memory\",\"url\":\"https://memory.example.org/\",\"deviceName\":\"Office Hub\"," +
                "\"deviceSlug\":\"office-hub\",\"resource\":\"urn:ci:device:dev-2\",\"source\":\"hub\"}]}";

            private readonly FakePortal _portal;
            public readonly List<HttpCall> AppsCalls = new List<HttpCall>();
            /// <summary>The list to answer; null for <see cref="DefaultApps"/>.</summary>
            public string AppsJson;
            /// <summary>How many list requests to refuse with 401 whatever their token.</summary>
            public int RefuseNext;

            public PortalWithApps(FakePortal portal) => _portal = portal;

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                if (call.Method != "GET" || FakeSignInServer.PathOf(call.Url) != MemoryLookup.AppsPath) return _portal.SendAsync(call, cancellationToken);
                AppsCalls.Add(call);
                call.Headers.TryGetValue("Authorization", out string authorization);
                if (RefuseNext > 0 || authorization != "Bearer " + _portal.LastAccessToken)
                {
                    RefuseNext = Math.Max(0, RefuseNext - 1);
                    return Task.FromResult(FakePortal.Json(401, "{\"error\":\"Invalid or expired access token\",\"code\":\"INVALID_TOKEN\"}"));
                }
                return Task.FromResult(FakePortal.Json(200, AppsJson ?? DefaultApps));
            }
        }

        /// <summary>
        /// Companion Memory behind its gateway, for <see cref="GeoWeb.TransportForTests"/>: GraphQL at <c>/graphql</c> and
        /// <c>/api/graphql</c>; a key reads everything, a Portal token reads as the <c>history</c> scope does (by default as in
        /// v2026.12.5 and earlier, mapPins and eventTypes FORBIDDEN; with <see cref="PinsAndKindsInHistoryScope"/> as with
        /// Companion-Memory #3757, both read), a refused one gets UNAUTHENTICATED (in a 200, as Memory answers, or a 401);
        /// <c>/static</c> refuses any request with credentials.
        /// </summary>
        private sealed class GatewayMemory : IHttpTransport
        {
            public sealed class Call
            {
                public string Method;
                public string Url;
                public string Path;
                public string Operation;
                public string Authorization;
                public string ApiKey;
                public JsonNode Variables;
            }

            private const string Unauthenticated = "{\"errors\":[{\"message\":\"Unauthorized\",\"extensions\":{\"code\":\"UNAUTHENTICATED\"}}],\"data\":null}";

            public readonly List<Call> Calls = new List<Call>();
            public Func<string, bool> AcceptsToken = _ => false;
            public string AcceptedKey;
            public long RefusalStatus = 200;
            /// <summary>A Memory with Companion-Memory #3757: its history scope reads mapPins and eventTypes.</summary>
            public bool PinsAndKindsInHistoryScope;
            /// <summary>What an older Memory's history scope refuses a Portal token (v2026.12.5 and earlier).</summary>
            public readonly HashSet<string> OutsideAnOlderHistoryScope = new HashSet<string> { "CompanionCompassPins", "CompanionCompassEventTypes" };
            /// <summary>Answers by operation, given before any other.</summary>
            public readonly Dictionary<string, HttpReply> Override = new Dictionary<string, HttpReply>();

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default) => Task.FromResult(Answer(call));

            private HttpReply Answer(HttpCall http)
            {
                var uri = new Uri(http.Url);
                var call = new Call
                {
                    Method = http.Method,
                    Url = http.Url,
                    Path = uri.AbsolutePath,
                    Authorization = Header(http, "Authorization"),
                    ApiKey = Header(http, "x-api-key"),
                };
                Calls.Add(call);
                if (call.Path.StartsWith("/static/", StringComparison.Ordinal))
                {
                    if (call.Authorization != null || call.ApiKey != null) return FakePortal.Json(403, "{\"message\":\"Forbidden\"}");
                    return new HttpReply { Status = 200, Body = new byte[] { 0x89, 0x50, 0x4E, 0x47 } };
                }
                if (http.Method != "POST" || (call.Path != "/graphql" && call.Path != "/api/graphql")) return FakePortal.Json(404, "{\"message\":\"not found\"}");
                JsonNode body = JsonText.Parse(Encoding.UTF8.GetString(http.Body ?? new byte[0]));
                Match name = Regex.Match(body["query"].AsString() ?? string.Empty, @"query\s+(\w+)");
                call.Operation = name.Success ? name.Groups[1].Value : null;
                call.Variables = body["variables"];

                bool history = false;
                if (call.ApiKey != null)
                {
                    if (call.ApiKey != AcceptedKey) return FakePortal.Json(401, Unauthenticated);
                }
                else if (call.Authorization != null && call.Authorization.StartsWith("Bearer ", StringComparison.Ordinal))
                {
                    if (!AcceptsToken(call.Authorization.Substring(7))) return FakePortal.Json(RefusalStatus, Unauthenticated);
                    history = true;
                }
                else
                {
                    return FakePortal.Json(401, Unauthenticated);
                }
                if (Override.TryGetValue(call.Operation ?? string.Empty, out HttpReply given)) return given;
                if (history && !PinsAndKindsInHistoryScope && OutsideAnOlderHistoryScope.Contains(call.Operation ?? string.Empty))
                    return FakePortal.Json(200, "{\"errors\":[{\"message\":\"This sign-in can only read history, places and photos\",\"extensions\":{\"code\":\"FORBIDDEN\"}}],\"data\":null}");
                switch (call.Operation)
                {
                    case "CompanionCompassEventTypes":
                        return FakePortal.Json(200, "{\"data\":{\"eventTypes\":[\"visited\",\"photo\"]}}");
                    case "CompanionCompassPlaces":
                        return FakePortal.Json(200, "{\"data\":{\"places\":[{\"distanceMeters\":10,\"place\":{\"id\":\"p1\",\"name\":\"Home\",\"latitude\":37.8047,\"longitude\":-122.443,\"placeKind\":\"home\"}}]}}");
                    case "CompanionCompassPins":
                        return FakePortal.Json(200, "{\"data\":{\"memories\":{\"pins\":[" + Pin("e1", 37.805, -122.444) + "," + Pin("e2", 37.806, -122.445) +
                                                    "],\"totalCount\":2,\"truncated\":false}}}");
                    case "CompanionCompassPinsSearch":
                        return FakePortal.Json(200, "{\"data\":{\"search\":{\"totalCount\":2,\"pageInfo\":{\"hasNextPage\":false},\"edges\":[" +
                                                    "{\"node\":" + Located("e1", 37.805, -122.444) + "},{\"node\":" + Located("e2", 37.806, -122.445) + "}]}}}");
                    default:
                        return FakePortal.Json(400, "{\"errors\":[{\"message\":\"unknown operation\",\"extensions\":{\"code\":\"BAD_REQUEST\"}}]}");
                }
            }

            private static string Pin(string id, double lat, double lon) =>
                "{\"id\":\"" + id + "\",\"title\":\"Lunch\",\"latitude\":" + JsonText.Number(lat) + ",\"longitude\":" + JsonText.Number(lon) +
                ",\"startTime\":\"2026-11-30T12:00:00.000Z\",\"endTime\":\"2026-11-30T13:00:00.000Z\",\"eventType\":\"visited\",\"locationName\":\"Marina\",\"timeSource\":\"source\"}";

            private static string Located(string id, double lat, double lon) =>
                "{\"id\":\"" + id + "\",\"title\":\"Lunch\",\"startTime\":\"2026-11-30T12:00:00.000Z\",\"endTime\":\"2026-11-30T13:00:00.000Z\"," +
                "\"eventType\":\"visited\",\"locationName\":\"Marina\",\"locationCoordinates\":{\"type\":\"Point\",\"coordinates\":[" +
                JsonText.Number(lon) + "," + JsonText.Number(lat) + "]},\"timeSource\":\"source\"}";

            private static string Header(HttpCall call, string name) =>
                call.Headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).FirstOrDefault();
        }
    }
}
