using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    /// <summary>
    /// The CI Portal sign-in (device grant, then renewal with the refresh token) against an in-memory Portal
    /// (<see cref="FakePortal"/>), on one test clock for the polls and the tokens' expiry: nothing is sent anywhere, and
    /// every reply arrives at once unless the Portal holds it.
    /// </summary>
    public class PortalSignInTests
    {
        private const string PortalAddress = "https://portal.example.org";
        private const string SessionKey = "Companion.Account.companion-unity-compass.https%3A%2F%2Fportal.example.org.Session";

        private long _now;
        private FakePortal _portal;
        private MemorySettingsStore _settings;
        private PortalSignIn _signIn;

        [SetUp]
        public void SetUp()
        {
            _now = 1_767_225_600_000; // 2026-01-01 00:00 UTC
            _portal = new FakePortal { Clock = () => _now };
            _settings = new MemorySettingsStore();
            _signIn = Make(DeviceClientIds.Compass, PortalAddress);
        }

        private PortalSignIn Make(string clientId, string portal)
        {
            EndpointUrl.TryParse(portal, out EndpointUrl url, out _);
            return new PortalSignIn(_portal, _settings, clientId, url, "Quest 3", "Android OS 14", () => _now, () => _now);
        }

        private static EndpointUrl Url(string raw)
        {
            Assert.IsTrue(EndpointUrl.TryParse(raw, out EndpointUrl url, out string error), error);
            return url;
        }

        /// <summary>Moves the clock on and ticks the sign-in, as frames would.</summary>
        private void Advance(double seconds)
        {
            long until = _now + (long)(seconds * 1000);
            while (_now < until)
            {
                _now = Math.Min(until, _now + 100);
                _signIn.Tick();
            }
        }

        private void SignInWithCode()
        {
            _signIn.SignIn.Begin();
            Assert.AreEqual(DeviceSignInState.ShowingCode, _signIn.SignIn.State, _signIn.SignIn.Message);
            _portal.Approve();
            Advance(_portal.Interval);
            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.SignIn.State, _signIn.SignIn.Message);
        }

        private int Renewals => _portal.To(PortalSignIn.RefreshPath).Count;

        private ShellSession Kept => SettingsSignInStore.For(_settings, DeviceClientIds.Compass, Url(PortalAddress)).Session;

        /// <summary>The token a call answered at once (every reply here is in memory unless held).</summary>
        private static T Done<T>(Task<T> task)
        {
            Assert.IsTrue(task.IsCompleted, "answered at once");
            return task.Result;
        }

        /// <summary>A JWT with <paramref name="payloadJson"/> as its claims; its signature is never checked on the device.</summary>
        private static string Jwt(string payloadJson) =>
            B64("{\"alg\":\"ES256\",\"typ\":\"JWT\"}") + "." + B64(payloadJson) + "." + B64("signature");

        private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // ── The code ─────────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheCode_IsAskedOfThePortal_WithTheScope_AndNoStatusRequest()
        {
            _signIn.SignIn.Begin();
            Assert.AreEqual(DeviceSignInState.ShowingCode, _signIn.SignIn.State, _signIn.SignIn.Message);
            Assert.AreEqual(new[] { PortalSignIn.CodePath }, _portal.Requests.Select(r => r.Path).ToArray(), "no status request: the Portal always signs in");
            FakePortal.Request code = _portal.Requests[0];
            Assert.AreEqual("POST", code.Method);
            Assert.AreEqual("https://portal.example.org/api/auth/device/code", code.Url);
            Assert.AreEqual("application/json", code.ContentType);
            Assert.AreEqual("{\"client_id\":\"companion-unity-compass\",\"scope\":\"openid profile email\",\"device_name\":\"Quest 3\",\"device_platform\":\"Android OS 14\"}", code.Body);
            Assert.AreEqual(true, _signIn.SignIn.Enabled);
            Assert.AreSame(DeviceSignInEndpoints.Portal, _signIn.SignIn.Endpoints);
            Assert.AreEqual("WDJB-MJHT", _signIn.SignIn.GroupedCode);
            Assert.AreEqual("https://portal.example.org/device?user_code=WDJBMJHT", _signIn.SignIn.VerificationUriComplete);
            Assert.AreEqual(300, _signIn.SignIn.SecondsLeft);
            Assert.IsFalse(_signIn.HasSession);
        }

        [Test]
        public void Approved_ThePollsGoToTheTokenRoute_AndBothTokensAreKept_WithTheAccountFromTheJwt()
        {
            _portal.Enqueue(PortalSignIn.TokenPath, FakePortal.Error("authorization_pending"));
            _portal.Enqueue(PortalSignIn.TokenPath, FakePortal.Error("slow_down"));
            _signIn.SignIn.Begin();
            Advance(5);
            Advance(5);
            Assert.AreEqual(10, _signIn.SignIn.IntervalSeconds, "slow_down adds 5 s");
            _portal.Approve();
            Advance(9.9);
            Assert.AreEqual(2, _portal.To(PortalSignIn.TokenPath).Count);
            Advance(0.1);

            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.SignIn.State, _signIn.SignIn.Message);
            List<FakePortal.Request> polls = _portal.To(PortalSignIn.TokenPath);
            Assert.AreEqual(3, polls.Count);
            Assert.AreEqual("https://portal.example.org/api/auth/device/token", polls[0].Url);
            Assert.AreEqual("{\"grant_type\":\"urn:ietf:params:oauth:grant-type:device_code\",\"device_code\":\"" + _portal.LastDeviceCode +
                            "\",\"client_id\":\"companion-unity-compass\"}", polls[0].Body);
            Assert.IsTrue(_signIn.HasSession);
            Assert.AreEqual("someone@example.org", _signIn.Email, "the reply has no email: the JWT's");
            Assert.AreEqual("Someone Example", _signIn.Name);
            Assert.AreEqual("Someone Example (someone@example.org)", _signIn.Account);
            Assert.AreEqual("openid profile email", _signIn.Scope);
            Assert.AreEqual(_now + 3_600_000, _signIn.AccessTokenExpiresAtUnixMs, "expires_in from now, on the wall clock");
            Assert.AreEqual(_portal.LastRefreshToken, Kept.refreshToken);
            Assert.IsTrue(_signIn.SignIn.Verified);
            Assert.AreEqual(_portal.LastAccessToken, Done(_signIn.GetAccessTokenAsync()));
            Assert.AreEqual(TokenRenewal.None, _signIn.LastRenewal);
        }

        [TestCase("access_denied", DeviceSignInState.Denied)]
        [TestCase("expired_token", DeviceSignInState.Expired)]
        [TestCase("invalid_grant", DeviceSignInState.Failed)]
        public void APollRefusal_EndsTheCode_AndKeepsNothing(string error, DeviceSignInState state)
        {
            _portal.Enqueue(PortalSignIn.TokenPath, FakePortal.Error(error));
            _signIn.SignIn.Begin();
            Advance(5);
            Assert.AreEqual(state, _signIn.SignIn.State);
            Advance(60);
            Assert.AreEqual(1, _portal.To(PortalSignIn.TokenPath).Count, "no polls after a refusal");
            Assert.IsFalse(_signIn.HasSession);
            Assert.IsEmpty(_settings.Keys);
            Assert.IsTrue(_signIn.SignIn.CanAskForCode);
            if (state == DeviceSignInState.Failed) Assert.AreEqual("The CI Portal no longer takes this code. Get a new code to try again.", _signIn.SignIn.Message);
        }

        [Test]
        public void ThePortalsRefusals_OfACode_NameThePortal()
        {
            _portal.Enqueue(PortalSignIn.CodePath, FakePortal.Error("invalid_scope"));
            _signIn.SignIn.Begin();
            Assert.AreEqual(DeviceSignInProblem.Refused, _signIn.SignIn.Problem);
            Assert.AreEqual("The CI Portal refused to give a code (HTTP 400: invalid_scope).", _signIn.SignIn.Message);

            _portal.Enqueue(PortalSignIn.CodePath, FakePortal.Json(404, "{\"error\":\"not_found\"}"));
            _signIn.SignIn.NewCode();
            Assert.AreEqual(DeviceSignInState.Failed, _signIn.SignIn.State, "the Portal always signs in: a 404 is a wrong address, not 'no sign-in needed'");
            Assert.AreEqual(DeviceSignInProblem.NotSupported, _signIn.SignIn.Problem);
            Assert.AreEqual(true, _signIn.SignIn.Enabled);
            StringAssert.Contains("CI Portal", _signIn.SignIn.Message);

            _portal.Enqueue(PortalSignIn.CodePath, FakePortal.Json(503, "{\"error\":\"temporarily_unavailable\"}"));
            _signIn.SignIn.NewCode();
            Assert.AreEqual("Sign-in is not available on the CI Portal right now. Try again later.", _signIn.SignIn.Message);

            _portal.Enqueue(PortalSignIn.CodePath, FakePortal.Json(429, "{\"error\":\"slow_down\"}", retryAfter: "20"));
            _signIn.SignIn.NewCode();
            Assert.AreEqual(DeviceSignInProblem.TooManyRequests, _signIn.SignIn.Problem);
            StringAssert.Contains("20 s", _signIn.SignIn.Message);
            _now += 20_000;

            _signIn = Make("companion-unity-unknown", PortalAddress);
            _signIn.SignIn.Begin();
            Assert.AreEqual(DeviceSignInProblem.InvalidClient, _signIn.SignIn.Problem);
            Assert.AreEqual("The CI Portal does not know this app (companion-unity-unknown).", _signIn.SignIn.Message);

            Assert.IsTrue(_portal.Requests.All(r => r.Path == PortalSignIn.CodePath), "only the code route was asked");
        }

        [Test]
        public void NoPortalAddress_SaysSignInNeedsOne_AndSendsNothing()
        {
            _signIn = Make(DeviceClientIds.Compass, "");
            Assert.AreEqual(DeviceSignInProblem.NoServer, _signIn.SignIn.Problem);
            Assert.AreEqual("Sign-in needs a CI Portal address, and this app has none set.", _signIn.SignIn.Message);
            _signIn.SignIn.Begin();
            Assert.IsNull(Done(_signIn.GetAccessTokenAsync()));
            Assert.IsFalse(Done(_signIn.RenewAfterUnauthorizedAsync()));
            Assert.AreEqual(0, _portal.Requests.Count);
            Assert.IsEmpty(_settings.Keys);
        }

        [Test]
        public void OnThePortal_A401Check_AsksNothing()
        {
            bool? prompt = null;
            _signIn.SignIn.HandleUnauthorized(p => prompt = p);
            Assert.AreEqual(true, prompt, "no token kept, and the Portal always signs in");
            Assert.AreEqual(0, _portal.Requests.Count);

            SignInWithCode();
            int requests = _portal.Requests.Count;
            _signIn.SignIn.HandleUnauthorized(p => prompt = p);
            Assert.AreEqual(false, prompt, "a token kept: there is no whoami; RenewAfterUnauthorizedAsync renews it instead");
            _signIn.SignIn.ValidateStoredSession();
            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.SignIn.State);
            Assert.AreEqual(requests, _portal.Requests.Count);
        }

        // ── Where the tokens are kept ────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheTokens_AreKeptPerPortalAndApp_AndReadBackAtStart()
        {
            SignInWithCode();
            CollectionAssert.AreEqual(new[] { SessionKey }, _settings.Keys.ToArray());
            string json = _settings.GetString(SessionKey);
            StringAssert.Contains("\"token\":\"" + _portal.LastAccessToken + "\"", json);
            StringAssert.Contains("\"refresh_token\":\"" + _portal.LastRefreshToken + "\"", json);
            StringAssert.Contains("\"expires_at_ms\":\"" + (_now + 3_600_000) + "\"", json);
            StringAssert.Contains("\"scope\":\"openid profile email\"", json);

            PortalSignIn otherApp = Make(DeviceClientIds.Scan, PortalAddress);
            Assert.IsFalse(otherApp.HasSession, "another app has its own sign-in");
            Assert.IsNull(Done(otherApp.GetAccessTokenAsync()));
            Assert.IsFalse(Make(DeviceClientIds.Compass, "https://portal.example.net").HasSession, "another Portal never gets these tokens");
            Assert.IsFalse(Make(DeviceClientIds.Compass, "https://portal.example.org:8443").HasSession, "nor another port");
            Assert.IsFalse(Make(DeviceClientIds.Compass, "http://portal.example.org").HasSession, "nor plain http");

            int requests = _portal.Requests.Count;
            PortalSignIn restarted = Make(DeviceClientIds.Compass, PortalAddress + "/");
            Assert.AreEqual(DeviceSignInState.SignedIn, restarted.SignIn.State, "kept across a restart");
            Assert.AreEqual("someone@example.org", restarted.Email);
            Assert.AreEqual(_portal.LastAccessToken, Done(restarted.GetAccessTokenAsync()));
            restarted.SignIn.Begin();
            Assert.AreEqual(DeviceSignInState.SignedIn, restarted.SignIn.State, "Begin keeps it: there is no whoami to ask");
            Assert.AreEqual(requests, _portal.Requests.Count, "and nothing was asked");
        }

        [Test]
        public void SignOut_DropsBothTokens_AndTheAnswerOfARenewalStillOut()
        {
            SignInWithCode();
            _now += 3_600_000;
            _portal.Hold = true;
            Task<string> waiting = _signIn.GetAccessTokenAsync();
            Assert.AreEqual(1, Renewals);
            _signIn.SignOut();
            Assert.IsFalse(_signIn.HasSession);
            Assert.IsEmpty(_settings.Keys, "neither token is left");
            _portal.Release();
            Assert.IsNull(Done(waiting), "the renewal's answer is dropped: the person signed out");
            Assert.IsFalse(_signIn.HasSession);
            Assert.IsEmpty(_settings.Keys);
            Assert.AreEqual(DeviceSignInProblem.SignedOut, _signIn.SignIn.Problem);
            Assert.AreEqual(TokenRenewal.None, _signIn.LastRenewal);
            Assert.AreEqual(1, Renewals, "signing out calls nothing");
        }

        // ── Renewal ──────────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void BeforeTheLastMinute_TheTokenComesWithoutARequest()
        {
            SignInWithCode();
            int requests = _portal.Requests.Count;
            string token = _portal.LastAccessToken;
            Assert.AreEqual(token, Done(_signIn.GetAccessTokenAsync()));
            _now += (3600 - 61) * 1000L;
            Assert.AreEqual(token, Done(_signIn.GetAccessTokenAsync()), "61 s left");
            Assert.AreEqual(requests, _portal.Requests.Count, "no request while more than a minute is left");
        }

        [Test]
        public void InTheLastMinute_ItIsRenewed_WithAFormBody_AndTheNewPairIsKeptBeforeTheTokenIsHandedOut()
        {
            SignInWithCode();
            string firstAccess = _portal.LastAccessToken;
            string firstRefresh = _portal.LastRefreshToken;
            int changes = 0;
            _signIn.Changed += () => changes++;
            _now += (3600 - 60) * 1000L;
            _portal.Hold = true;
            Task<string> pending = _signIn.GetAccessTokenAsync();
            string keptWhenHandedOut = null;
            pending.ContinueWith(_ => keptWhenHandedOut = Kept.refreshToken, TaskContinuationOptions.ExecuteSynchronously);
            Assert.IsFalse(pending.IsCompleted);
            Assert.IsTrue(_signIn.Renewing);
            _portal.Release();
            string renewed = Done(pending);

            FakePortal.Request refresh = _portal.To(PortalSignIn.RefreshPath).Single();
            Assert.AreEqual("POST", refresh.Method);
            Assert.AreEqual("https://portal.example.org/api/auth/oauth2/token", refresh.Url);
            Assert.AreEqual("application/x-www-form-urlencoded", refresh.ContentType);
            Assert.AreEqual("grant_type=refresh_token&refresh_token=" + firstRefresh + "&client_id=companion-unity-compass", refresh.Body);
            Assert.IsNull(refresh.Authorization, "a public client: no secret, no bearer");
            Assert.IsFalse(refresh.Cancellable, "a renewal is never aborted: the Portal may have spent the refresh token already");

            Assert.AreEqual(_portal.LastAccessToken, renewed);
            Assert.AreNotEqual(firstAccess, renewed);
            Assert.IsFalse(_portal.IsLive(firstRefresh), "the presented refresh token is spent");
            Assert.AreEqual(_portal.LastRefreshToken, keptWhenHandedOut, "the new refresh token was kept before the access token was handed out");
            Assert.AreEqual(renewed, Kept.token);
            Assert.AreEqual(_now + 3_600_000, Kept.expiresAtUnixMs);
            Assert.AreEqual("someone@example.org", _signIn.Email);
            Assert.AreEqual(TokenRenewal.Renewed, _signIn.LastRenewal);
            Assert.AreEqual(string.Empty, _signIn.RenewalMessage);
            Assert.IsFalse(_signIn.Renewing);
            Assert.Greater(changes, 0, "a renewal raises Changed");

            _portal.Hold = false;
            Assert.AreEqual(renewed, Done(_signIn.GetAccessTokenAsync()), "fresh again");
            Assert.AreEqual(1, Renewals);
            _now += 3_600_000;
            string next = Done(_signIn.GetAccessTokenAsync());
            Assert.AreEqual(_portal.LastAccessToken, next);
            Assert.AreEqual(2, Renewals);
            Assert.AreEqual(keptWhenHandedOut, _portal.To(PortalSignIn.RefreshPath)[1].Form["refresh_token"], "the next renewal presents the rotated token");
        }

        [Test]
        public void TwoCallers_AtExpiry_ShareOneRenewal()
        {
            SignInWithCode();
            _now += 3_600_000;
            _portal.Hold = true;
            Task<string> first = _signIn.GetAccessTokenAsync();
            Task<string> second = _signIn.GetAccessTokenAsync();
            Task<bool> afterA401 = _signIn.RenewAfterUnauthorizedAsync();
            Assert.AreEqual(1, Renewals, "one renewal for every caller");
            Assert.IsFalse(first.IsCompleted || second.IsCompleted || afterA401.IsCompleted);

            _portal.Release();
            Assert.AreEqual(_portal.LastAccessToken, Done(first));
            Assert.AreEqual(_portal.LastAccessToken, Done(second));
            Assert.IsTrue(Done(afterA401));
            Assert.AreEqual(1, Renewals);
            Assert.AreEqual(2, _portal.TokensGiven, "the sign-in's and one renewal's");
            Assert.AreEqual(_portal.LastRefreshToken, Kept.refreshToken);
        }

        /// <summary>A context of its own type whose posts never run, as a stand-in for Unity's outside the Editor.</summary>
        private sealed class PostOnlyContext : SynchronizationContext
        {
            public override void Post(SendOrPostCallback d, object state) { }
        }

        [Test]
        public void TheRenewalsAnswer_IsHandledOnTheThreadThatCompletesTheRequest()
        {
            // Unity's main thread has a SynchronizationContext, under which .NET runs no await continuation inline: an await
            // in the renewal would move PlayerPrefs writes and the Changed handlers to the thread pool. The Editor's own
            // context is used as it is; a plain runner gets a stand-in.
            SynchronizationContext before = SynchronizationContext.Current;
            if (before == null) SynchronizationContext.SetSynchronizationContext(new PostOnlyContext());
            try
            {
                SignInWithCode();
                _now += 3_600_000;
                _portal.Hold = true;
                int thread = Thread.CurrentThread.ManagedThreadId;
                int? changedOn = null;
                _signIn.Changed += () => changedOn = Thread.CurrentThread.ManagedThreadId;
                Task<string> pending = _signIn.GetAccessTokenAsync();
                Task<bool> retry = _signIn.RenewAfterUnauthorizedAsync();
                _portal.Release();
                Assert.IsTrue(pending.IsCompleted && retry.IsCompleted, "answered at once, on the thread that let the reply go");
                Assert.AreEqual(thread, changedOn, "never on the thread pool");
                Assert.AreEqual(_portal.LastAccessToken, pending.Result);
                Assert.IsTrue(retry.Result);
            }
            finally
            {
                if (before == null) SynchronizationContext.SetSynchronizationContext(null);
            }
        }

        [Test]
        public void ACallerWhoStopsWaiting_DoesNotAbortTheRenewal()
        {
            SignInWithCode();
            _now += 3_600_000;
            _portal.Hold = true;
            using (var cancel = new CancellationTokenSource())
            {
                Task<string> waiting = _signIn.GetAccessTokenAsync(cancel.Token);
                Assert.IsFalse(waiting.IsCompleted);
                cancel.Cancel();
                Assert.IsTrue(waiting.IsCanceled, "the caller stopped waiting");
            }
            Assert.IsTrue(_signIn.Renewing, "the renewal goes on");
            _portal.Release();
            Assert.AreEqual(_portal.LastRefreshToken, Kept.refreshToken, "and its answer is kept");
            Assert.AreEqual(_portal.LastAccessToken, Done(_signIn.GetAccessTokenAsync()));
            Assert.AreEqual(1, Renewals);
        }

        [TestCase("invalid_grant")]
        [TestCase("invalid_client")]
        public void ARefusedRefreshToken_DropsBothTokens_AndAsksForASignIn(string error)
        {
            SignInWithCode();
            int changes = 0;
            _signIn.Changed += () => changes++;
            if (error == "invalid_grant") _portal.RevokeRefreshTokens();
            else _portal.Enqueue(PortalSignIn.RefreshPath, FakePortal.Error(error, 401));
            _now += 3_600_000;

            Assert.IsNull(Done(_signIn.GetAccessTokenAsync()));
            Assert.AreEqual(1, Renewals);
            Assert.IsFalse(_signIn.HasSession);
            Assert.IsEmpty(_settings.Keys, "neither token is left in the store");
            Assert.AreEqual(TokenRenewal.SignInNeeded, _signIn.LastRenewal);
            Assert.AreEqual("Your sign-in has ended. Sign in again.", _signIn.RenewalMessage);
            Assert.AreEqual(DeviceSignInState.Idle, _signIn.SignIn.State);
            Assert.AreEqual(DeviceSignInProblem.SessionEnded, _signIn.SignIn.Problem);
            Assert.IsFalse(_signIn.SignIn.Verified);
            Assert.Greater(changes, 0);
            Assert.IsNull(Done(_signIn.GetAccessTokenAsync()));
            Assert.AreEqual(1, Renewals, "nothing left to renew with");

            SignInWithCode();
            Assert.AreEqual(TokenRenewal.None, _signIn.LastRenewal, "a new sign-in starts afresh");
            Assert.AreEqual(_portal.LastAccessToken, Done(_signIn.GetAccessTokenAsync()));
        }

        [Test]
        public void ServerErrorsAndNoAnswer_KeepBothTokens_AndTheRenewalIsTriedAgainLater()
        {
            SignInWithCode();
            string access = _portal.LastAccessToken;
            string refresh = _portal.LastRefreshToken;
            _now += (3600 - 30) * 1000L;
            _portal.Enqueue(PortalSignIn.RefreshPath, FakePortal.Json(503, "{\"error\":\"temporarily_unavailable\"}"));
            Assert.AreEqual(access, Done(_signIn.GetAccessTokenAsync()), "30 s left: still handed out");
            Assert.AreEqual(1, Renewals);
            Assert.AreEqual(TokenRenewal.Unreachable, _signIn.LastRenewal);
            StringAssert.Contains("HTTP 503", _signIn.RenewalMessage);
            Assert.IsTrue(_signIn.HasSession);
            Assert.AreEqual(refresh, Kept.refreshToken);
            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.SignIn.State);

            Assert.AreEqual(access, Done(_signIn.GetAccessTokenAsync()));
            Assert.IsFalse(Done(_signIn.RenewAfterUnauthorizedAsync(access)), "within the wait after a failure: no renewal");
            Assert.AreEqual(1, Renewals, "no request while waiting out the failure");

            _now += 40_000;
            _portal.Enqueue(PortalSignIn.RefreshPath, FakePortal.NoAnswer());
            Assert.IsNull(Done(_signIn.GetAccessTokenAsync()), "run out, and no answer: nothing to send");
            Assert.AreEqual(2, Renewals);
            Assert.AreEqual(TokenRenewal.Unreachable, _signIn.LastRenewal);
            Assert.IsTrue(_signIn.HasSession, "but the sign-in stays");

            _now += 10_000;
            _portal.Enqueue(PortalSignIn.RefreshPath, FakePortal.Error("invalid_request"));
            Assert.IsNull(Done(_signIn.GetAccessTokenAsync()));
            Assert.AreEqual(TokenRenewal.Failed, _signIn.LastRenewal, "another refusal keeps the tokens too");
            Assert.IsTrue(_signIn.HasSession);

            _now += 10_000;
            string back = Done(_signIn.GetAccessTokenAsync());
            Assert.AreEqual(_portal.LastAccessToken, back, "the Portal is back");
            Assert.AreEqual(4, Renewals);
            Assert.AreEqual(refresh, _portal.To(PortalSignIn.RefreshPath)[3].Form["refresh_token"], "with the same refresh token");
            Assert.AreEqual(TokenRenewal.Renewed, _signIn.LastRenewal);
        }

        [Test]
        public void AMemory401_RenewsOnce_AndTheCallIsRetriedWithTheNewToken()
        {
            SignInWithCode();
            string refused = Done(_signIn.GetAccessTokenAsync());
            Assert.IsTrue(Done(_signIn.RenewAfterUnauthorizedAsync(refused)));
            Assert.AreEqual(1, Renewals, "renewed although it had time left: Memory refused it");
            string fresh = Done(_signIn.GetAccessTokenAsync());
            Assert.AreNotEqual(refused, fresh);

            Assert.IsTrue(Done(_signIn.RenewAfterUnauthorizedAsync(refused)), "another call that went out with the old token: retry with the new one");
            Assert.AreEqual(1, Renewals, "without another renewal");

            Assert.IsTrue(Done(_signIn.RenewAfterUnauthorizedAsync(fresh)));
            Assert.AreEqual(2, Renewals, "the new token refused too: one more renewal");

            _portal.Enqueue(PortalSignIn.RefreshPath, FakePortal.Json(502, "<html>Bad gateway</html>"));
            Assert.IsFalse(Done(_signIn.RenewAfterUnauthorizedAsync(Done(_signIn.GetAccessTokenAsync()))), "the Portal out of reach: no retry");
            Assert.IsTrue(_signIn.HasSession, "and the tokens are kept");
            _now += 10_000;

            _portal.RevokeRefreshTokens();
            Assert.IsFalse(Done(_signIn.RenewAfterUnauthorizedAsync(Done(_signIn.GetAccessTokenAsync()))));
            Assert.AreEqual(4, Renewals);
            Assert.IsFalse(_signIn.HasSession, "invalid_grant: signed out");
            Assert.AreEqual(DeviceSignInProblem.SessionEnded, _signIn.SignIn.Problem);
            Assert.IsFalse(Done(_signIn.RenewAfterUnauthorizedAsync()), "nothing left to renew");
            Assert.AreEqual(4, Renewals);
        }

        // ── What the token says ──────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheAccountAndTheMemory_AreReadFromTheJwt()
        {
            string jwt = Jwt("{\"sub\":\"user-9\",\"aud\":[\"companion-unity-compass\",\"urn:ci:device:sh-7f3a\"],\"azp\":\"companion-unity-compass\"," +
                             "\"client_id\":\"companion-unity-compass\",\"scope\":\"openid profile email\",\"exp\":1767229200,\"iat\":1767225600," +
                             "\"email\":\"zo\\u00eb@example.org\",\"email_verified\":true,\"name\":\"Zo\\u00eb \\\"Z\\\" Example\",\"ci_appliance_binding\":1}");
            _portal.Enqueue(PortalSignIn.TokenPath, FakePortal.Json(200, "{\"access_token\":\"" + jwt + "\",\"token_type\":\"Bearer\",\"expires_in\":3600," +
                                                                         "\"refresh_token\":\"abcdefghijklmnopqrstuvwxyzABCDEF\",\"scope\":\"openid profile email\"}"));
            _signIn.SignIn.Begin();
            Advance(5);
            Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.SignIn.State, _signIn.SignIn.Message);
            Assert.AreEqual("zoë@example.org", _signIn.Email);
            Assert.AreEqual("Zoë \"Z\" Example", _signIn.Name);
            Assert.AreEqual("urn:ci:device:sh-7f3a", _signIn.MemoryAudience, "a self-hosted Memory's sh- id");
            Assert.AreEqual("sh-7f3a", _signIn.MemoryDeviceId);
            Assert.AreEqual(jwt, Done(_signIn.GetAccessTokenAsync()));
        }

        [Test]
        public void TheMemoryPicked_IsTheTokensAudience_AndStaysThroughARenewal()
        {
            _portal.PickedMemory = "hub-device-42";
            SignInWithCode();
            Assert.AreEqual("urn:ci:device:hub-device-42", _signIn.MemoryAudience);
            Assert.AreEqual("hub-device-42", _signIn.MemoryDeviceId);
            Assert.AreEqual(_portal.Subject, _signIn.Subject);
            _now += 3_600_000;
            Done(_signIn.GetAccessTokenAsync());
            Assert.AreEqual(1, Renewals);
            Assert.AreEqual("urn:ci:device:hub-device-42", _signIn.MemoryAudience, "read from the renewed token");
            Assert.AreEqual(_portal.Subject, _signIn.Subject);

            _signIn.SignOut();
            Assert.IsNull(_signIn.MemoryAudience);
            Assert.IsNull(_signIn.Subject);
            _portal.PickedMemory = null;
            SignInWithCode();
            Assert.IsNull(_signIn.MemoryAudience, "approved without a Memory: aud is the client alone");
            Assert.IsNull(_signIn.MemoryDeviceId);
        }

        [TestCase("{\"aud\":[\"companion-unity-scan\",\"urn:ci:device:dev-1\"]}", "urn:ci:device:dev-1")]
        [TestCase("{\"aud\":[\"urn:ci:device:dev-2\",\"companion-unity-scan\"]}", "urn:ci:device:dev-2")]
        [TestCase("{\"aud\":\"companion-unity-scan\"}", null)]
        [TestCase("{\"aud\":[\"companion-unity-scan\"]}", null)]
        [TestCase("{\"aud\":[\"companion-unity-scan\",\"urn:ci:device:\"]}", null)]
        [TestCase("{\"aud\":[\"companion-unity-scan\",\"urn:ci:other:dev-1\"]}", null)]
        [TestCase("{\"aud\":[1,{\"x\":2},\"urn:ci:device:dev-3\"]}", "urn:ci:device:dev-3")]
        [TestCase("{\"sub\":\"user-1\"}", null)]
        public void TheMemoryAudience_OfAToken(string claims, string audience)
        {
            Assert.AreEqual(audience, PortalSignIn.MemoryAudienceOf(Jwt(claims)));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("session-token-1-for-tests")]
        [TestCase("a.b")]
        [TestCase("a.!!!.c")]
        [TestCase("eyJhbGciOiJub25lIn0.bm90IGpzb24.c2ln")]
        [TestCase("a.eyJhdWQiOiJ1cm46Y2k6ZGV2aWNlOngifQ.c.d.e")]
        public void NotAJwt_HasNoMemoryAudience(string token)
        {
            Assert.IsNull(PortalSignIn.MemoryAudienceOf(token));
        }

        // ── Secrets ──────────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void NoTokenOrCode_ReachesTheLogOrAMessage()
        {
            var logged = new List<string>();
            Action<string> info = CoreLog.InfoWriter, warning = CoreLog.WarningWriter;
            CoreLog.InfoWriter = logged.Add;
            CoreLog.WarningWriter = logged.Add;
            try
            {
                var seen = new List<string>();
                _signIn.Changed += () => seen.Add(_signIn.SignIn.Message + "|" + _signIn.RenewalMessage + "|" + _signIn.Account + "|" + _signIn.SignIn.UserCode);
                _portal.Enqueue(PortalSignIn.TokenPath, FakePortal.Error("slow_down"));
                _signIn.SignIn.Begin();
                Advance(5);
                _portal.Approve();
                Advance(10);
                Assert.AreEqual(DeviceSignInState.SignedIn, _signIn.SignIn.State);
                _now += 3_600_000;
                Done(_signIn.GetAccessTokenAsync());
                _portal.Enqueue(PortalSignIn.RefreshPath, FakePortal.Json(500, "{\"error\":\"server_error\"}"));
                _now += 3_600_000;
                Done(_signIn.GetAccessTokenAsync());
                _now += 10_000;
                Done(_signIn.RenewAfterUnauthorizedAsync());
                _portal.RevokeRefreshTokens();
                Done(_signIn.RenewAfterUnauthorizedAsync());
                Assert.IsFalse(_signIn.HasSession);
                SignInWithCode();
                _signIn.SignOut();

                Assert.GreaterOrEqual(_portal.Secrets.Count, 8, "codes, access tokens and refresh tokens were given out");
                var secrets = new List<string>(_portal.Secrets);
                // Each part of a JWT too: its claims or signature must not show either.
                foreach (string secret in _portal.Secrets) secrets.AddRange(secret.Split('.').Where(part => part.Length >= 16));
                foreach (string line in seen.Concat(logged))
                {
                    foreach (string secret in secrets) StringAssert.DoesNotContain(secret, line);
                }
                Assert.IsTrue(logged.Any(l => l.Contains("renewed")), "the renewals are logged, without secrets");
                Assert.IsTrue(logged.Any(l => l.Contains("refused the refresh token")));
            }
            finally
            {
                CoreLog.InfoWriter = info;
                CoreLog.WarningWriter = warning;
            }
        }
    }
}
