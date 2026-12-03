using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    /// <summary>
    /// The device sign-in client (RFC 8628) against an in-memory Scan server (<see cref="FakeSignInServer"/>), on a test
    /// clock: nothing is sent anywhere, and no Unity frame loop runs. Every reply arrives at once unless the server holds it.
    /// </summary>
    public class DeviceSignInTests
    {
        private const string Server = "https://scan.example.org:5173";

        private long _now;
        private FakeSignInServer _server;
        private MemorySettingsStore _settings;
        private DeviceSignIn _signIn;
        private int _changes;

        [SetUp]
        public void SetUp()
        {
            _now = 1_000_000;
            _server = new FakeSignInServer { Clock = () => _now };
            _settings = new MemorySettingsStore();
            _signIn = Make(DeviceClientIds.Scan, Server);
            _changes = 0;
            _signIn.Changed += () => _changes++;
        }

        private DeviceSignIn Make(string clientId, string server, string deviceName = "Quest 3", string platform = "Android OS 14")
        {
            EndpointUrl.TryParse(server, out EndpointUrl url, out _);
            return new DeviceSignIn(_server, SettingsSignInStore.For(_settings, clientId, url), clientId, url, deviceName, platform, () => _now);
        }

        /// <summary>Moves the clock on and ticks the client, as frames would.</summary>
        private void Advance(double seconds)
        {
            long until = _now + (long)(seconds * 1000);
            while (_now < until)
            {
                _now = System.Math.Min(until, _now + 100);
                _signIn.Tick();
            }
        }

        private int Polls => _server.To(DeviceSignIn.TokenPath).Count;

        private void ShowCode()
        {
            _signIn.Begin();
            Assert.AreEqual(DeviceSignInState.ShowingCode, _signIn.State, _signIn.Message);
        }

        // ── The code ─────────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void Begin_AsksForTheStatus_ThenACode_AndShowsItGrouped()
        {
            ShowCode();
            Assert.AreEqual(new[] { DeviceSignIn.StatusPath, DeviceSignIn.CodePath }, _server.Requests.Select(r => r.Path).ToArray());
            Assert.AreEqual("GET", _server.Requests[0].Method);
            Assert.AreEqual(Server + DeviceSignIn.StatusPath, _server.Requests[0].Url);
            Assert.AreEqual("WDJBMJHT", _signIn.UserCode);
            Assert.AreEqual("WDJB-MJHT", _signIn.GroupedCode);
            Assert.AreEqual("https://scan.example.org:5173/authenticate/device", _signIn.VerificationUri);
            Assert.AreEqual("https://scan.example.org:5173/authenticate/device?user_code=WDJBMJHT", _signIn.VerificationUriComplete);
            Assert.AreEqual(5, _signIn.IntervalSeconds);
            Assert.AreEqual(300, _signIn.SecondsLeft);
            Assert.AreEqual("Approve this code on your phone.", _signIn.Message);
            Assert.Greater(_changes, 0);
        }

        [Test]
        public void TheCodeRequest_NamesTheApp_AndTheDevice_TrimmedTo64()
        {
            string longName = "  " + new string('n', 70) + "  ";
            _signIn = Make(DeviceClientIds.Compass, Server, longName, "Android OS 14 / API-34");
            _signIn.Begin();
            FakeSignInServer.Request code = _server.To(DeviceSignIn.CodePath).Single();
            Assert.AreEqual("POST", code.Method);
            Assert.AreEqual("{\"client_id\":\"companion-unity-compass\",\"device_name\":\"" + new string('n', 64) +
                            "\",\"device_platform\":\"Android OS 14 / API-34\"}", code.Body);
            Assert.AreEqual(64, DeviceSignIn.Field(new string('x', 100)).Length);
            Assert.AreEqual(63, DeviceSignIn.Field(new string('x', 63) + "\U0001F642" + "tail").Length, "never half an emoji");
        }

        [TestCase("WDJBMJHT", "WDJB-MJHT")]
        [TestCase("wdjb-mjht", "WDJB-MJHT")]
        [TestCase("WDJB MJHT", "WDJB-MJHT")]
        [TestCase("ABCDEFGHIJ", "ABCD-EFGH-IJ")]
        [TestCase("", "")]
        [TestCase(null, "")]
        public void TheCode_IsGroupedInFours(string code, string grouped)
        {
            Assert.AreEqual(grouped, DeviceSignIn.GroupCode(code));
        }

        // ── Polling ──────────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void Pending_ThenSlowDown_ThenApproved_PollsOnTheIntervalPlusFive()
        {
            _server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.Error("authorization_pending"));
            _server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.Error("slow_down"));
            ShowCode();
            long shown = _now;

            Advance(4.9);
            Assert.AreEqual(0, Polls, "no poll before the interval");
            Advance(0.1);
            Assert.AreEqual(1, Polls, "the first poll comes at the interval");
            Assert.AreEqual(shown + 5000, _server.To(DeviceSignIn.TokenPath)[0].AtMs);
            StringAssert.Contains("\"grant_type\":\"urn:ietf:params:oauth:grant-type:device_code\"", _server.To(DeviceSignIn.TokenPath)[0].Body);
            StringAssert.Contains("\"client_id\":\"companion-unity-scan\"", _server.To(DeviceSignIn.TokenPath)[0].Body);
            StringAssert.Contains("\"device_code\":\"" + _server.LastDeviceCode + "\"", _server.To(DeviceSignIn.TokenPath)[0].Body);
            Assert.AreEqual(DeviceSignInState.ShowingCode, _signIn.State, "authorization_pending: still waiting");

            Advance(5);
            Assert.AreEqual(2, Polls, "pending: the next poll a whole interval after the last reply");
            Assert.AreEqual(10, _signIn.IntervalSeconds, "slow_down adds 5 s");
            Assert.AreEqual(DeviceSignInState.ShowingCode, _signIn.State);

            _server.Approve();
            Advance(9.9);
            Assert.AreEqual(2, Polls, "never faster than the grown interval");
            Advance(0.1);
            Assert.AreEqual(3, Polls);
            long[] at = _server.To(DeviceSignIn.TokenPath).Select(r => r.AtMs).ToArray();
            Assert.AreEqual(new[] { 5000L, 10000L }, new[] { at[1] - at[0], at[2] - at[1] }, "5 s, then 10 s after slow_down");

            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.State);
            Assert.AreEqual("someone@example.org", _signIn.Email);
            Assert.AreEqual("Someone Example", _signIn.Name);
            Assert.AreEqual("Someone Example (someone@example.org)", _signIn.Account);
            Assert.AreEqual(_server.LastToken, _signIn.AccessToken);
            Assert.IsTrue(_signIn.Verified);
            Advance(30);
            Assert.AreEqual(3, Polls, "no polls once signed in");
        }

        [Test]
        public void TheWait_IsMeasuredFromTheReply_NotFromTheRequest()
        {
            ShowCode();
            _server.Hold = true;
            Advance(5);
            Assert.AreEqual(1, Polls);
            Advance(3);
            Assert.AreEqual(1, Polls, "no second poll while one is out");
            _server.Release();
            long replied = _now;
            Advance(4.9);
            Assert.AreEqual(1, Polls);
            Advance(0.2);
            Assert.AreEqual(2, Polls);
            Assert.GreaterOrEqual(_server.To(DeviceSignIn.TokenPath)[1].AtMs - replied, 5000L);
        }

        [Test]
        public void Denied_StopsPolling_AndOffersANewCode()
        {
            ShowCode();
            _server.Deny();
            Advance(5);
            Assert.AreEqual(DeviceSignInState.Denied, _signIn.State);
            Assert.IsFalse(_signIn.HasToken);
            Advance(60);
            Assert.AreEqual(1, Polls, "no polls after a refusal");
            Assert.IsTrue(_signIn.CanAskForCode);

            _signIn.NewCode();
            Assert.AreEqual(DeviceSignInState.ShowingCode, _signIn.State);
            Assert.AreEqual("BCDF-GHJK", _signIn.GroupedCode, "a new code");
            Assert.AreEqual(1, _server.To(DeviceSignIn.StatusPath).Count, "the status is known: a new code goes straight to the code route");
        }

        [Test]
        public void ExpiredToken_FromTheServer_StopsPolling()
        {
            _server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.Error("expired_token"));
            ShowCode();
            Advance(5);
            Assert.AreEqual(DeviceSignInState.Expired, _signIn.State);
            Advance(60);
            Assert.AreEqual(1, Polls);
        }

        [Test]
        public void TheCodeExpires_WhenExpiresInHasPassed_WithoutAnotherPoll()
        {
            _server.ExpiresIn = 12;
            ShowCode();
            Advance(11.9);
            Assert.AreEqual(2, Polls, "polls at 5 and 10 s");
            Assert.AreEqual(1, _signIn.SecondsLeft);
            Advance(0.1);
            Assert.AreEqual(DeviceSignInState.Expired, _signIn.State, "at 12 s the code is over");
            Assert.AreEqual(0, _signIn.SecondsLeft);
            Advance(60);
            Assert.AreEqual(2, Polls, "no polls after expiry");
            StringAssert.Contains("expired", _signIn.Message);
        }

        [Test]
        public void InvalidGrant_StopsPolling_AndOffersANewCode()
        {
            _server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.Error("invalid_grant"));
            ShowCode();
            Advance(5);
            Assert.AreEqual(DeviceSignInState.Failed, _signIn.State);
            Assert.AreEqual(DeviceSignInProblem.InvalidGrant, _signIn.Problem);
            Advance(60);
            Assert.AreEqual(1, Polls);
            Assert.IsTrue(_signIn.CanAskForCode);
            _signIn.NewCode();
            Assert.AreEqual(DeviceSignInState.ShowingCode, _signIn.State);
        }

        [Test]
        public void ANetworkError_IsRetriedOnTheSameInterval_WhileTheCodeLives()
        {
            _server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.NoAnswer());
            _server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.Json(502, "<html>Bad gateway</html>"));
            ShowCode();
            Advance(5);
            Assert.AreEqual(1, Polls);
            Assert.AreEqual(DeviceSignInState.ShowingCode, _signIn.State, "no answer is not an end");
            Assert.AreEqual(5, _signIn.IntervalSeconds, "and does not slow the polls");
            Advance(5);
            Assert.AreEqual(2, Polls, "retried after the same interval");
            Assert.AreEqual(DeviceSignInState.ShowingCode, _signIn.State);
            _server.Approve();
            Advance(5);
            Assert.AreEqual(3, Polls);
            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.State);
        }

        [Test]
        public void ANetworkError_AfterTheCodeRanOut_EndsIt_WithoutAnotherPoll()
        {
            _server.ExpiresIn = 6;
            ShowCode();
            _server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.NoAnswer());
            _server.Hold = true;
            Advance(5);
            Assert.AreEqual(1, Polls, "the poll at 5 s is out");
            _now += 2000; // and its failure comes back after the code ran out
            _server.Release();
            Assert.AreEqual(DeviceSignInState.Expired, _signIn.State);
            _server.Hold = false;
            Advance(30);
            Assert.AreEqual(1, Polls);
        }

        [Test]
        public void Cancel_StopsPolling_AndDropsALateReply()
        {
            ShowCode();
            _server.Hold = true;
            Advance(5);
            Assert.AreEqual(1, Polls);
            _signIn.Cancel();
            Assert.AreEqual(DeviceSignInState.Idle, _signIn.State);
            _server.Approve();
            _server.Hold = false;
            _server.Release();
            Assert.AreEqual(DeviceSignInState.Idle, _signIn.State, "a reply to a cancelled poll changes nothing");
            Advance(60);
            Assert.AreEqual(1, Polls);
            Assert.IsFalse(_signIn.HasToken);
        }

        // ── The server's answers before a code ───────────────────────────────────────────────────────────────────────

        [Test]
        public void StatusDisabled_MeansNoSignInIsNeeded_AndNoCodeIsAskedFor()
        {
            _server.SignInEnabled = false;
            _signIn.Begin();
            Assert.AreEqual(DeviceSignInState.NotNeeded, _signIn.State);
            Assert.AreEqual(false, _signIn.Enabled);
            Assert.AreEqual(0, _server.To(DeviceSignIn.CodePath).Count);
            Assert.IsFalse(_signIn.CanAskForCode, "no sign-in is offered");
            StringAssert.Contains("needs no sign-in", _signIn.Message);
        }

        [Test]
        public void TheStatus_Unreachable_OrNot200_IsCouldNotReach()
        {
            _server.Enqueue(DeviceSignIn.StatusPath, FakeSignInServer.NoAnswer());
            _signIn.Begin();
            Assert.AreEqual(DeviceSignInState.Failed, _signIn.State);
            Assert.AreEqual(DeviceSignInProblem.Unreachable, _signIn.Problem);
            StringAssert.StartsWith("Couldn't reach the Scan server", _signIn.Message);

            _server.Enqueue(DeviceSignIn.StatusPath, FakeSignInServer.Json(500, "{}"));
            _signIn.NewCode();
            Assert.AreEqual(DeviceSignInProblem.Unreachable, _signIn.Problem);
            StringAssert.Contains("HTTP 500", _signIn.Message);

            _server.Enqueue(DeviceSignIn.StatusPath, FakeSignInServer.Json(200, "<!doctype html><title>Companion Scan</title>"));
            _signIn.NewCode();
            Assert.AreEqual(DeviceSignInProblem.NotSupported, _signIn.Problem, "a web page is not a sign-in status");
            Assert.AreEqual(0, _server.To(DeviceSignIn.CodePath).Count);
        }

        [Test]
        public void TheCodeRoute_404_429_503_And400_AreToldApart()
        {
            _server.Enqueue(DeviceSignIn.CodePath, FakeSignInServer.Json(404, "{\"error\":\"not_found\"}"));
            _signIn.Begin();
            Assert.AreEqual(DeviceSignInState.NotNeeded, _signIn.State, "404: sign-in is off on that server");

            _server.SignInEnabled = true;
            _server.Enqueue(DeviceSignIn.CodePath, FakeSignInServer.Json(429, "{\"error\":\"slow_down\"}", retryAfter: "30"));
            _signIn = Make(DeviceClientIds.Scan, Server);
            _signIn.Begin();
            Assert.AreEqual(DeviceSignInProblem.TooManyRequests, _signIn.Problem);
            StringAssert.Contains("30 s", _signIn.Message);
            Assert.IsFalse(_signIn.CanAskForCode, "not before Retry-After");
            int asked = _server.To(DeviceSignIn.CodePath).Count;
            _signIn.NewCode();
            Assert.AreEqual(asked, _server.To(DeviceSignIn.CodePath).Count, "New code waits out Retry-After");
            _now += 30_000;
            Assert.IsTrue(_signIn.CanAskForCode);

            _server.Enqueue(DeviceSignIn.CodePath, FakeSignInServer.Error("temporarily_unavailable", 503));
            _signIn.NewCode();
            Assert.AreEqual(DeviceSignInProblem.Unavailable, _signIn.Problem);

            _server.Enqueue(DeviceSignIn.CodePath, FakeSignInServer.Error("invalid_client"));
            _signIn.NewCode();
            Assert.AreEqual(DeviceSignInProblem.InvalidClient, _signIn.Problem);
            StringAssert.Contains("companion-unity-scan", _signIn.Message);

            _server.Enqueue(DeviceSignIn.CodePath, FakeSignInServer.Error("invalid_request"));
            _signIn.NewCode();
            Assert.AreEqual(DeviceSignInProblem.InvalidRequest, _signIn.Problem);

            _server.Enqueue(DeviceSignIn.CodePath, FakeSignInServer.Json(200, "{\"user_code\":\"WDJBMJHT\"}"));
            _signIn.NewCode();
            Assert.AreEqual(DeviceSignInProblem.BadReply, _signIn.Problem, "a code reply without a device code or address");
        }

        /// C-02 of the 2026-12-02 iOS review: behind its proxy without APP_BASE_URL, a Scan server gives this address.
        [Test]
        public void AnHttpsServer_GivingAPlainHttpAddress_IsRefused_AndSaysWhy()
        {
            _server.VerificationUri = "http://localhost:8000/authenticate/device";
            _signIn.Begin();
            Assert.AreEqual(DeviceSignInState.Failed, _signIn.State);
            Assert.AreEqual(DeviceSignInProblem.InsecureAddress, _signIn.Problem);
            StringAssert.Contains("not https (http://localhost:8000/authenticate/device)", _signIn.Message);
            StringAssert.Contains("APP_BASE_URL", _signIn.Message);
            Assert.IsNull(_signIn.UserCode, "no code is shown");
            Assert.IsNull(_signIn.VerificationUri);
            Advance(30);
            Assert.AreEqual(0, Polls, "no polls for a code not shown");
            Assert.IsTrue(_signIn.CanAskForCode, "New code may ask again");
        }

        [Test]
        public void AnHttpsServer_GivingAPlainHttpAddressWithTheCode_IsRefusedToo_AndTheMessageLeavesOutTheCode()
        {
            _server.Enqueue(DeviceSignIn.CodePath, FakeSignInServer.Json(200,
                "{\"device_code\":\"" + new string('d', 43) + "\",\"user_code\":\"WDJBMJHT\"," +
                "\"verification_uri\":\"https://scan.example.org:5173/authenticate/device\"," +
                "\"verification_uri_complete\":\"http://scan.example.org:8000/authenticate/device?user_code=WDJBMJHT\"," +
                "\"expires_in\":300,\"interval\":5}"));
            _signIn.Begin();
            Assert.AreEqual(DeviceSignInProblem.InsecureAddress, _signIn.Problem);
            StringAssert.Contains("(http://scan.example.org:8000/authenticate/device)", _signIn.Message);
            StringAssert.DoesNotContain("WDJBMJHT", _signIn.Message);
            Advance(30);
            Assert.AreEqual(0, Polls);
        }

        [Test]
        public void APlainHttpServer_MayGiveAPlainHttpAddress()
        {
            // A Scan server on the local network over plain http: its own page is plain http too.
            _server.VerificationUri = "http://192.168.1.20:8000/authenticate/device";
            _signIn = Make(DeviceClientIds.Scan, "http://192.168.1.20:8000");
            ShowCode();
            Assert.AreEqual("http://192.168.1.20:8000/authenticate/device", _signIn.VerificationUri);
            Assert.AreEqual("http://192.168.1.20:8000/authenticate/device?user_code=WDJBMJHT", _signIn.VerificationUriComplete);
        }

        [Test]
        public void NoServerAddress_SaysSignInNeedsOne_AndSendsNothing()
        {
            _signIn = Make(DeviceClientIds.Avatar, "");
            Assert.AreEqual(DeviceSignInState.Failed, _signIn.State);
            Assert.AreEqual(DeviceSignInProblem.NoServer, _signIn.Problem);
            _signIn.Begin();
            _signIn.NewCode();
            Assert.AreEqual(DeviceSignInProblem.NoServer, _signIn.Problem);
            StringAssert.Contains("needs a Scan server address", _signIn.Message);
            Assert.AreEqual(0, _server.Requests.Count);
            Assert.IsFalse(_signIn.CanAskForCode);
        }

        // ── The kept token ───────────────────────────────────────────────────────────────────────────────────────────

        private void SignIn()
        {
            ShowCode();
            _server.Approve();
            Advance(5);
            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.State);
        }

        [Test]
        public void TheToken_IsKeptPerAppAndServer_AndReadBackAtStart()
        {
            SignIn();
            string token = _server.LastToken;
            EndpointUrl.TryParse(Server, out EndpointUrl url, out _);
            Assert.AreEqual(token, SettingsSignInStore.TokenFor(_settings, DeviceClientIds.Scan, url));
            Assert.IsNull(SettingsSignInStore.TokenFor(_settings, DeviceClientIds.Avatar, url), "another app has its own sign-in");
            EndpointUrl.TryParse("https://other.example.org:5173", out EndpointUrl other, out _);
            Assert.IsNull(SettingsSignInStore.TokenFor(_settings, DeviceClientIds.Scan, other), "another server never gets this token");

            DeviceSignIn restarted = Make(DeviceClientIds.Scan, Server + "/");
            Assert.AreEqual(DeviceSignInState.SignedIn, restarted.State, "kept across a restart");
            Assert.IsFalse(restarted.Verified);
            restarted.ValidateStoredSession();
            Assert.AreEqual(DeviceSignInState.SignedIn, restarted.State);
            Assert.IsTrue(restarted.Verified);
            Assert.AreEqual("Bearer " + token, _server.To(DeviceSignIn.WhoAmIPath).Last().Authorization);
        }

        [Test]
        public void WhoAmI401_AtStart_ClearsTheToken()
        {
            SignIn();
            _server.DropTokens();
            DeviceSignIn restarted = Make(DeviceClientIds.Scan, Server);
            restarted.ValidateStoredSession();
            Assert.AreEqual(DeviceSignInState.Idle, restarted.State);
            Assert.AreEqual(DeviceSignInProblem.SessionEnded, restarted.Problem);
            Assert.IsFalse(restarted.HasToken);
            Assert.IsNull(restarted.AccessToken);
            EndpointUrl.TryParse(Server, out EndpointUrl url, out _);
            Assert.IsNull(SettingsSignInStore.TokenFor(_settings, DeviceClientIds.Scan, url), "dropped from the store too");
        }

        [Test]
        public void WhoAmI403_ClearsTheToken_ButNoAnswerKeepsIt()
        {
            SignIn();
            _server.Enqueue(DeviceSignIn.WhoAmIPath, FakeSignInServer.NoAnswer());
            _signIn.ValidateStoredSession();
            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.State, "the server may only be out of reach");
            Assert.IsTrue(_signIn.HasToken);
            Assert.IsFalse(_signIn.Verified);
            StringAssert.StartsWith("Couldn't check your sign-in", _signIn.Message);

            _server.Enqueue(DeviceSignIn.WhoAmIPath, FakeSignInServer.Error("forbidden", 403));
            _signIn.ValidateStoredSession();
            Assert.AreEqual(DeviceSignInState.Idle, _signIn.State);
            Assert.IsFalse(_signIn.HasToken);
        }

        [Test]
        public void WhoAmI_BringsTheNameAndEmailUpToDate()
        {
            SignIn();
            _server.Name = "Renamed Person";
            _signIn.ValidateStoredSession();
            Assert.AreEqual("Renamed Person", _signIn.Name);
            _server.Name = null;
            _signIn.ValidateStoredSession();
            Assert.IsNull(_signIn.Name, "a null name clears it");
            Assert.AreEqual("someone@example.org", _signIn.Account);
        }

        [Test]
        public void SignOut_DiscardsTheToken_AndSendsNothing()
        {
            SignIn();
            int requests = _server.Requests.Count;
            _signIn.SignOut();
            Assert.AreEqual(DeviceSignInState.Idle, _signIn.State);
            Assert.AreEqual(DeviceSignInProblem.SignedOut, _signIn.Problem);
            Assert.IsFalse(_signIn.HasToken);
            Assert.AreEqual(requests, _server.Requests.Count, "there is no server-side revocation to call");
            Assert.IsFalse(_settings.Keys.Any(k => k.EndsWith(".Session")), "nothing of the session is left in the store");
        }

        [Test]
        public void Begin_WhenSignedIn_StaysSignedIn_WithoutANewCode()
        {
            SignIn();
            int codes = _server.CodesGiven;
            _signIn.Begin();
            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.State);
            Assert.AreEqual(codes, _server.CodesGiven);
        }

        // ── A 401 from another Scan-server request ───────────────────────────────────────────────────────────────────

        [Test]
        public void Unauthorized_WithoutAToken_PromptsWhenSignInIsOn()
        {
            bool? prompt = null;
            _signIn.HandleUnauthorized(p => prompt = p);
            Assert.AreEqual(true, prompt);
            Assert.AreEqual(true, _signIn.Enabled);

            _server.SignInEnabled = false;
            _signIn.HandleUnauthorized(p => prompt = p);
            Assert.AreEqual(false, prompt, "sign-in off: the 401 stays a plain error");

            _server.Enqueue(DeviceSignIn.StatusPath, FakeSignInServer.NoAnswer());
            _signIn.HandleUnauthorized(p => prompt = p);
            Assert.AreEqual(false, prompt, "no answer: no prompt");
        }

        [Test]
        public void Unauthorized_WithARefusedToken_DropsIt_AndPrompts()
        {
            SignIn();
            bool? prompt = null;
            _signIn.HandleUnauthorized(p => prompt = p);
            Assert.AreEqual(false, prompt, "whoami still takes the token: the 401 was about something else");
            Assert.IsTrue(_signIn.HasToken);

            _server.DropTokens();
            _signIn.HandleUnauthorized(p => prompt = p);
            Assert.AreEqual(true, prompt);
            Assert.IsFalse(_signIn.HasToken);
            Assert.AreEqual(DeviceSignInProblem.SessionEnded, _signIn.Problem);
        }

        [Test]
        public void Unauthorized_IsCheckedOnce_WhileACheckIsOut()
        {
            _server.Hold = true;
            int answers = 0;
            _signIn.HandleUnauthorized(_ => answers++);
            _signIn.HandleUnauthorized(_ => answers++);
            Assert.AreEqual(1, answers, "the second gets no at once");
            Assert.AreEqual(1, _server.To(DeviceSignIn.StatusPath).Count, "and sends nothing");
            _server.Release();
            Assert.AreEqual(2, answers);
        }

        // ── Secrets ──────────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheDeviceCodeAndToken_NeverReachTheMessagesOrTheLog()
        {
            var logged = new System.Collections.Generic.List<string>();
            System.Action<string> before = CoreLog.InfoWriter;
            CoreLog.InfoWriter = logged.Add;
            try
            {
                var seen = new System.Collections.Generic.List<string>();
                _signIn.Changed += () => seen.Add(_signIn.Message + "|" + _signIn.UserCode + "|" + _signIn.Account);
                _server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.Error("slow_down"));
                ShowCode();
                string deviceCode = _server.LastDeviceCode;
                Advance(5);
                _server.Approve();
                Advance(10);
                Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.State);
                _signIn.ValidateStoredSession();
                _signIn.SignOut();
                string token = _server.LastToken;
                foreach (string line in seen.Concat(logged))
                {
                    StringAssert.DoesNotContain(deviceCode, line);
                    StringAssert.DoesNotContain(token, line);
                }
                Assert.Greater(logged.Count, 0, "the flow is logged, without secrets");
            }
            finally
            {
                CoreLog.InfoWriter = before;
            }
        }
    }
}
