using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using Companion.Capture;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The Scan server the Companion Account gives (LOGIN-01): signed in through the CI Portal, Scan asks the Portal for the
    /// person's Scan servers (<c>GET /api/users/me/apps?slug=ci-web-xr-scan</c>, ScanServerFinder) and sends its scans to the
    /// one the sign-in is addressed to, with the sign-in's token. The address typed in Settings (or built in) is the fallback,
    /// and never gets the Portal's token. The Portal and its list are in memory (ScanTestScene.Portal and ScanServers); no
    /// request reaches a Scan server (the capture's requests are not made here: the tests read where they would go and with
    /// which token, through ScanApp's test hooks).
    /// </summary>
    public class ScanAccountServerTests : InputTestFixture
    {
        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        private static IEnumerator Until(Func<bool> condition, float seconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
            yield return null;
        }

        /// Loads Scan on a Quest with the test's typed server, and the Portal listing <paramref name="apps"/>.
        private static IEnumerator Load(params string[] apps)
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer, portal: p => p.Apps.AddRange(apps));
            yield return ScanTestScene.WaitForButton("Settings");
        }

        /// Signs in as the person does: a code, approved on the Portal's page with <paramref name="device"/> picked (null:
        /// none). The sign-in page is not opened: the account polls on its own.
        private static IEnumerator SignIn(ScanApp app, string device = PortalWithScanServers.Device)
        {
            ScanTestScene.Portal.PickedMemory = device;
            app.Account.SignIn.Begin();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 5f, "the code");
            ScanTestScene.Portal.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
        }

        private static IEnumerator ShowSettings(ScanApp app)
        {
            app.ShowForTests("Settings");
            app.NoticeForTests("");
            yield return null;
        }

        [UnityTest]
        public IEnumerator TheAccountsScanServer_GetsTheScans_WithItsToken_AndSigningOutGoesBackToTheTypedOne()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests, "signed out, the typed server");
            Assert.IsFalse(app.ScanServerFromAccountForTests);
            Assert.AreEqual(0, ScanTestScene.ScanServers.Lookups.Count, "signed out, nothing to look up");

            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            FakePortal portal = ScanTestScene.Portal;
            string token = portal.LastAccessToken;
            HttpCall lookup = ScanTestScene.ScanServers.Lookups.Single();
            Assert.AreEqual(ScanTestScene.TestPortal + "/api/users/me/apps?slug=ci-web-xr-scan&include=self-hosted", lookup.Url, "asked of the Portal signed in to");
            Assert.AreEqual("Bearer " + token, lookup.Headers["Authorization"], "with the sign-in");
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests, "the scans go to the Scan server the Portal lists for the device picked");
            Assert.AreEqual(token, app.ScanServerTokenForTests, "with the account's token");
            Assert.IsNull(app.AccountServerProblemForTests);
            yield return ShowSettings(app);
            StringAssert.Contains("From: your Companion Account (Scan Hub)", app.Panel.Body.text, "Settings says where the server comes from");

            app.Account.SignIn.SignOut();
            yield return null;
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests, "signed out, the typed server again");
            Assert.IsFalse(app.ScanServerFromAccountForTests);
            Assert.AreNotEqual(token, app.ScanServerTokenForTests, "and the account's token goes nowhere");
        }

        [UnityTest]
        public IEnumerator TheAccountsToken_NeverGoesToATypedServer_AndARefusalThereSaysSo()
        {
            // The device picked has no Scan server on the Portal's list: the typed server stays in use.
            yield return Load();
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            FakePortal portal = ScanTestScene.Portal;
            Assert.AreEqual("The CI Portal lists no Scan server for this account.", app.AccountServerProblemForTests);
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests);
            Assert.IsFalse(app.ScanServerFromAccountForTests);
            Assert.AreNotEqual(portal.LastAccessToken, app.ScanServerTokenForTests, "the Portal's token is for the server the person picked, not this one");

            // Signing in again would change nothing, so no sign-in page and no renewal: the panel says why.
            app.UnauthorizedForTests();
            yield return null;
            Assert.AreEqual("Main", app.Page);
            StringAssert.Contains(ScanApp.TypedServerRefusedNotice, app.Status.Notice);
            Assert.AreEqual(0, portal.To(PortalSignIn.RefreshPath).Count, "nothing renewed: the token was never sent there");
            yield return ShowSettings(app);
            StringAssert.Contains("The CI Portal lists no Scan server for this account.", app.Panel.Body.text, "Settings says why the account gives none");
        }

        [UnityTest]
        public IEnumerator AServerThatAnswersOnlyOnItsOwnComputer_IsNotUsed()
        {
            // A Scan server the person runs on their computer for that computer alone (the Portal's reach "this-machine").
            yield return Load(PortalWithScanServers.App("http://localhost:5173", reach: ScanServerFinder.ThisMachine, selfHosted: true));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            StringAssert.Contains("answers only on the computer it runs on", app.AccountServerProblemForTests);
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests, "the typed server stays in use");
            Assert.IsFalse(app.ScanServerFromAccountForTests);
        }

        [UnityTest]
        public IEnumerator APlainHttpAddressFromThePortal_IsNotUsed()
        {
            // The transport policy holds for the Portal's addresses as for typed ones: no token over plain http to the internet.
            yield return Load(PortalWithScanServers.App("http://scan-hub.example.org:5173"));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            StringAssert.StartsWith("Your Companion Account lists a Scan server this device cannot use: ", app.AccountServerProblemForTests);
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests);
            Assert.IsFalse(app.ScanServerFromAccountForTests);
            Assert.AreNotEqual(ScanTestScene.Portal.LastAccessToken, app.ScanServerTokenForTests);
            Assert.AreEqual(0, ScanTestScene.ScanServers.Probes.Count, "not even asked who the sign-in is: the token never goes there");
        }

        [UnityTest]
        public IEnumerator AChangeOfScanServer_WaitsForTheScanToEnd()
        {
            // A scan keeps the server it started with: its session, keyframes and finalize all go to one server.
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            app.SetPhaseForTests("Recording");
            yield return SignIn(app);
            yield return Until(() => app.ServerChangeWaitsForTests, 2f, "the change, waiting");
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests, "the scan under way keeps its server");
            Assert.IsFalse(app.ScanServerFromAccountForTests);
            yield return ShowSettings(app);
            StringAssert.Contains("The Scan server to use has changed: this scan keeps its own, and the next goes to the new one.", app.Panel.Body.text);

            app.SetPhaseForTests(null);
            yield return null;
            Assert.IsFalse(app.ServerChangeWaitsForTests);
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests, "the next scan goes to the account's server");
            Assert.IsTrue(app.ScanServerFromAccountForTests);
        }

        [UnityTest]
        public IEnumerator AnotherSubjectOnTheSameDevice_RetiresThePreviousUploadClient()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the first subject's server");
            var first = app.Capture.Client;
            Assert.IsTrue(first.OwnerCurrent);

            // A different subject must invalidate the old client even when server, email and display name are unchanged.
            ScanTestScene.Portal.Subject = "user-2";
            app.UnauthorizedForTests();
            yield return Until(() => app.ScanServerFromAccountForTests && app.Capture.Client != first,
                5f, "a fresh client after a change of subject");
            Assert.IsFalse(first.OwnerCurrent);
            Assert.IsTrue(app.Capture.Client.OwnerCurrent);
            Assert.AreEqual(first.Address, app.Capture.Client.Address);
        }

        [UnityTest]
        public IEnumerator AScanMadeSignedOut_HeldWhileTheAccountsServerIsUsed_SaysToSignOut()
        {
            // "Sign in to the original account and server to resume", though there was no account and the way out is to sign out.
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            string typed = app.Capture.ServerAddress;
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = "sess-signed-out", Server = typed, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
            });
            app.Capture.RetryPendingNow();
            yield return Until(() => app.Capture.HeldUploads != null, 2f, "the scan to be held");
            StringAssert.DoesNotContain("original account", app.Capture.HeldUploads);
            StringAssert.Contains("Settings", app.Capture.HeldUploads, "it says where to look");
            yield return ShowSettings(app);
            StringAssert.Contains("1 scan made without a Companion Account: sign out", app.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator AScanOfTheAccountInUse_WhileThePortalDoesNotAnswer_IsNotSaidToNeedASignIn()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            for (int i = 0; i < 5; i++) ScanTestScene.ScanServers.Replies.Enqueue(FakePortal.NoAnswer());
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            PortalSignIn portal = app.Account.Portal;
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Portal(portal.Origin, portal.Subject, portal.MemoryAudience), SessionId = "sess-own",
                Server = PortalWithScanServers.Server, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
            });
            yield return ShowSettings(app);
            StringAssert.Contains("1 scan made with a Companion Account: sent once that account is signed in here and the same Scan server is found.", app.Panel.Body.text);
            StringAssert.DoesNotContain("sign in with that account", app.Panel.Body.text, "the person is signed in with it");
        }

        [UnityTest]
        public IEnumerator ARefusalByTheAccountsServer_RenewsTheSignInOnce_ThenSaysTheServerDoesNotTakeIt()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            FakePortal portal = ScanTestScene.Portal;
            string first = portal.LastAccessToken;

            // A token the server refused may have been revoked or run out early: one renewal, and the next request carries it.
            app.UnauthorizedForTests();
            yield return Until(() => portal.To(PortalSignIn.RefreshPath).Count == 1 && app.ScanServerTokenForTests != first, 5f, "the renewal");
            Assert.AreEqual(portal.LastAccessToken, app.ScanServerTokenForTests, "the renewed token");
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests, "for the same server");
            Assert.AreEqual(1, ScanTestScene.ScanServers.Lookups.Count, "a renewal is for the same device: nothing is looked up again");
            StringAssert.DoesNotContain(ScanApp.AccountSignInRefusedNotice, app.Status.Notice);

            // Refused again: this server does not take CI Portal sign-ins. Renewing at each keyframe would only spend refresh tokens.
            app.UnauthorizedForTests();
            yield return null;
            StringAssert.Contains(ScanApp.AccountSignInRefusedNotice, app.Status.Notice);
            Assert.AreEqual(1, portal.To(PortalSignIn.RefreshPath).Count, "no second renewal");
            Assert.AreEqual("Main", app.Page, "signed in: no sign-in page");
        }

        [UnityTest]
        public IEnumerator ARefusalWhenTheSignInHasEnded_AsksForANewSignIn()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");

            // The person signed this device out on the Portal: the renewal gets invalid_grant, and the sign-in ends.
            ScanTestScene.Portal.RevokeRefreshTokens();
            app.UnauthorizedForTests();
            yield return Until(() => app.Page == "Account", 5f, "the sign-in page");
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 5f, "a new code");
            Assert.AreEqual("BCDF-GHJK", app.AccountPage.CodeText.text, "the Portal's second code");
            Assert.IsFalse(app.ScanServerFromAccountForTests, "signed out, the account gives no server");
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests);
        }

        [UnityTest]
        public IEnumerator ATypedAddress_IsKeptAsTheFallback_WhileTheAccountGivesTheServer()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");

            yield return ShowSettings(app);
            app.KeyboardStandInForTests = true;
            ScanTestScene.FindButton("EditServer").onClick.Invoke();
            app.TypeForTests("https://other.example.org:5173");
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests, "the account's server stays in use");
            StringAssert.Contains(ScanApp.TypedAddressKeptNotice, app.Panel.Body.text, "and Settings says what the typed address is for");

            app.Account.SignIn.SignOut();
            yield return null;
            Assert.AreEqual("https://other.example.org:5173", app.ScanServerForTests, "signed out, the typed address is used");
            Assert.IsFalse(app.ScanServerFromAccountForTests);
        }

        [UnityTest]
        public IEnumerator UseBuilds_WhileTheAccountGivesTheServer_SaysTheTypedAddressIsCleared()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");

            yield return ShowSettings(app);
            ScanTestScene.FindButton("ResetServer").onClick.Invoke();
            yield return null;
            Assert.IsNotNull(ScanTestScene.Settings.GetString(ServiceEndpoints.PrefsKey(CompanionService.ScanServer)), "the first press only asks");
            ScanTestScene.FindButton("ResetServer").onClick.Invoke();
            yield return null;
            Assert.IsNull(ScanTestScene.Settings.GetString(ServiceEndpoints.PrefsKey(CompanionService.ScanServer)), "the typed address is gone");
            StringAssert.Contains(ScanApp.TypedAddressClearedNotice, app.Panel.Body.text, "the build's address is the fallback now");
            StringAssert.DoesNotContain(ScanApp.TypedAddressKeptNotice, app.Panel.Body.text, "no typed address is kept");
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests, "the account's server stays in use");
        }

        // ── A look-up that finds no server is asked again (W4 review: it was never asked again for the rest of the run) ──

        [UnityTest]
        public IEnumerator ALookUpThePortalDidNotAnswer_IsAskedAgain_AfterAWaitThatGrows()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            PortalWithScanServers servers = ScanTestScene.ScanServers;
            servers.Replies.Enqueue(FakePortal.Json(503, "{\"error\":\"Hub offline\"}"));
            servers.Replies.Enqueue(FakePortal.NoAnswer());
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            Assert.AreEqual("The CI Portal answered HTTP 503 (Hub offline).", app.AccountServerProblemForTests);
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests, "the typed server meanwhile");
            Assert.That(app.LookupAgainInForTests, Is.InRange(ScanApp.LookupAgainFirstSeconds - 1f, ScanApp.LookupAgainFirstSeconds), "asked again soon");
            yield return ShowSettings(app);
            StringAssert.Contains("The CI Portal answered HTTP 503 (Hub offline). " + ScanApp.LookupAgainLine, app.Panel.Body.text,
                                  "Settings says nothing needs doing for it");

            app.LookupTimePassesForTests(ScanApp.LookupAgainFirstSeconds);
            yield return Until(() => servers.Lookups.Count == 2 && app.LookupAgainInForTests > 0f, 2f, "the second look-up");
            StringAssert.StartsWith("Could not reach the CI Portal", app.AccountServerProblemForTests);
            Assert.That(app.LookupAgainInForTests, Is.InRange(2f * ScanApp.LookupAgainFirstSeconds - 1f, 2f * ScanApp.LookupAgainFirstSeconds),
                        "twice as long after a second in a row");

            app.LookupTimePassesForTests(2f * ScanApp.LookupAgainFirstSeconds);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server, once the Portal answers");
            Assert.AreEqual(3, servers.Lookups.Count);
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests);
            Assert.IsNull(app.AccountServerProblemForTests);
            Assert.AreEqual(-1f, app.LookupAgainInForTests, "found: nothing more is asked");
            Assert.AreEqual(ScanApp.LookupAgainMostSeconds, ScanApp.LookupWait(40), "the wait grows to a few minutes at most");
        }

        [UnityTest]
        public IEnumerator ALookUpThePortalDidNotAnswer_IsAskedAgainAtOnce_WhenTheSignInIsRenewed()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            ScanTestScene.ScanServers.Replies.Enqueue(FakePortal.NoAnswer());
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            Assert.Greater(app.LookupAgainInForTests, 1f, "the next look-up waits");

            // A renewal: the Portal answers again, and gave a new token to ask with.
            Task<bool> renewal = app.Account.Portal.RenewAfterUnauthorizedAsync();
            yield return Until(() => renewal.IsCompleted, 2f, "the renewal");
            Assert.IsTrue(renewal.Result);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            Assert.AreEqual(2, ScanTestScene.ScanServers.Lookups.Count, "asked again at the renewal, not at the look-up's next time");
            Assert.AreEqual("Bearer " + ScanTestScene.Portal.LastAccessToken, ScanTestScene.ScanServers.Lookups[1].Headers["Authorization"], "with the new token");
        }

        /// The W4 review's case: the app starts offline with a kept sign-in whose access token has run out. Its renewal gets
        /// no answer, so the look-up has no token to ask with. Once the network is back, the account's next renewal (every
        /// 15 s while the token has run out: CompanionAccount) asks the Portal again. The test waits out PortalSignIn's
        /// RetryAfterFailureSeconds before a failed renewal is tried again: about 11 s.
        [UnityTest]
        public IEnumerator AnOfflineStart_FindsTheServer_OnceTheKeptSignInIsRenewed()
        {
            EndpointUrl.TryParse(ScanTestScene.TestPortal, out EndpointUrl portalUrl, out _);
            string kept = AddressedToTheScanHub("kept-1");
            string renewed = AddressedToTheScanHub("renewed-2");
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer,
                settings => SettingsSignInStore.For(settings, DeviceClientIds.Scan, portalUrl).Session = new ShellSession
                {
                    token = kept, refreshToken = "kept-refresh-for-tests", scope = PortalSignIn.DefaultScope,
                    // Ran out a minute ago: it is renewed before it is used.
                    expiresAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 60 * 1000L,
                },
                portal =>
                {
                    portal.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
                    portal.AcceptedToken = renewed;
                    // No network: the renewal gets no answer.
                    portal.Portal.Enqueue(PortalSignIn.RefreshPath, FakePortal.NoAnswer());
                });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            yield return Until(() => app.AccountServerProblemForTests != null, 5f, "the look-up's answer");
            StringAssert.StartsWith("Couldn't reach the CI Portal to renew your sign-in", app.AccountServerProblemForTests,
                                    "the renewal's words: \"not signed in\" would contradict Settings");
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests, "the typed server meanwhile");
            Assert.AreEqual(0, ScanTestScene.ScanServers.Lookups.Count, "no token, so nothing was asked");
            Assert.Greater(app.LookupAgainInForTests, 0f, "it is asked again");

            // The network is back: the next renewal gets the new token.
            ScanTestScene.Portal.Enqueue(PortalSignIn.RefreshPath, FakePortal.Json(200, "{\"access_token\":" + FakePortal.Quote(renewed) +
                ",\"token_type\":\"Bearer\",\"expires_in\":3600,\"refresh_token\":\"kept-refresh-for-tests-2\",\"scope\":\"openid profile email\"}"));
            yield return new WaitForSecondsRealtime(PortalSignIn.RetryAfterFailureSeconds + 0.5f);
            // As the account's own check does (CompanionAccount.Update), unless it came first.
            _ = app.Account.Portal.GetAccessTokenAsync();
            yield return Until(() => app.ScanServerFromAccountForTests, 5f, "the account's Scan server");
            Assert.AreEqual("Bearer " + renewed, ScanTestScene.ScanServers.Lookups.Last().Headers["Authorization"], "asked with the renewed token");
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests);
            Assert.AreEqual(renewed, app.ScanServerTokenForTests);
        }

        /// An access token as the Portal gives one for a sign-in addressed to the Scan server's device; <paramref name="id"/>
        /// tells two apart.
        private static string AddressedToTheScanHub(string id) =>
            FakePortal.Jwt("{\"sub\":\"user-1\",\"aud\":[\"" + DeviceClientIds.Scan + "\",\"" + PortalSignIn.MemoryAudiencePrefix + PortalWithScanServers.Device +
                           "\"],\"azp\":\"" + DeviceClientIds.Scan + "\",\"jti\":\"" + id + "\",\"email\":\"someone@example.org\",\"email_verified\":true}");

        [UnityTest]
        public IEnumerator ALookUpThatFoundNone_IsAskedAgain_WhenTheAppComesBack()
        {
            // A Scan server set up, or let answer on the network, while the person was away is found then, not at the next launch.
            yield return Load();
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            Assert.AreEqual("The CI Portal lists no Scan server for this account.", app.AccountServerProblemForTests);
            Assert.That(app.LookupAgainInForTests, Is.InRange(ScanApp.LookupAgainMostSeconds - 2f, ScanApp.LookupAgainMostSeconds),
                        "the Portal's answer of none is asked again every few minutes");
            yield return ShowSettings(app);
            StringAssert.DoesNotContain(ScanApp.LookupAgainLine, app.Panel.Body.text, "the Portal answered: the person has something to do");

            ScanTestScene.ScanServers.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
            app.ResumeForTests();
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            Assert.AreEqual(2, ScanTestScene.ScanServers.Lookups.Count);
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests);
        }

        // ── Start while the account's server is looked up (W4 review: it scanned to the typed server meanwhile) ────────────

        [UnityTest]
        public IEnumerator Start_WaitsForTheLookUp_RatherThanScanToTheTypedServer()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            PortalWithScanServers servers = ScanTestScene.ScanServers;
            servers.HoldLookups = true;
            yield return SignIn(app);
            yield return Until(() => servers.HeldLookups == 1, 2f, "the look-up, out");

            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Main", app.Page, "no consent for the typed server, which the person did not pick on the Portal");
            StringAssert.Contains(ScanApp.FindingServerNotice, app.Status.Notice);

            servers.ReleaseLookups();
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Consent", app.Page);
            StringAssert.Contains(PortalWithScanServers.Server, app.Panel.Body.text, "the consent is for the account's server");
        }

        [UnityTest]
        public IEnumerator Start_WaitsForTheLookUp_NoLongerThanItsTime_WithATypedServerToFallBackTo()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            PortalWithScanServers servers = ScanTestScene.ScanServers;
            servers.HoldLookups = true;
            yield return SignIn(app);
            yield return Until(() => servers.HeldLookups == 1, 2f, "the look-up, out");

            // A Portal that does not answer keeps nobody from scanning.
            app.LookupTimePassesForTests(ScanApp.StartWaitsForLookupSeconds);
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Consent", app.Page);
            StringAssert.Contains(ScanTestScene.TestServer, app.Panel.Body.text, "the typed server, while the look-up is out");

            servers.ReleaseLookups();
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server, for the next scan");
        }

        [UnityTest]
        public IEnumerator Start_AfterALookUpThePortalDidNotAnswer_AsksAgain_AndWaitsForIt()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            PortalWithScanServers servers = ScanTestScene.ScanServers;
            servers.Replies.Enqueue(FakePortal.NoAnswer());
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");

            app.LookupTimePassesForTests(ScanApp.StartAsksAgainSeconds);
            servers.HoldLookups = true;
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            Assert.AreEqual(2, servers.Lookups.Count, "Start asked again");
            Assert.AreEqual("Main", app.Page);
            StringAssert.Contains(ScanApp.FindingServerNotice, app.Status.Notice);

            servers.ReleaseLookups();
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Consent", app.Page);
            StringAssert.Contains(PortalWithScanServers.Server, app.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator Start_SignedInToAnAccountThatGivesNoServer_SaysSo_NotSignIn()
        {
            // No Scan server typed, in the environment, or built in.
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");

            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Main", app.Page, "nothing to ask consent for");
            StringAssert.Contains(ScanApp.NoAccountServerNotice, app.Status.Notice);
            StringAssert.DoesNotContain("sign in to your Companion Account", app.Status.Notice, "signed in already");
        }

        // ── A 401 for an earlier token (W4 review: it was read as a refusal of the renewed one) ────────────────────────────

        [UnityTest]
        public IEnumerator ALateRefusalOfTheTokenBeforeTheRenewal_IsNoRefusalOfTheRenewedOne()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            FakePortal portal = ScanTestScene.Portal;
            string first = portal.LastAccessToken;
            app.UnauthorizedForTests(sentWith: first);
            yield return Until(() => portal.To(PortalSignIn.RefreshPath).Count == 1 && app.ScanServerTokenForTests != first, 5f, "the renewal");
            string renewed = app.ScanServerTokenForTests;

            // A keyframe or an /infer sent with the first token, answered after the renewal: the next request carries the new one.
            app.UnauthorizedForTests(sentWith: first);
            yield return null;
            StringAssert.DoesNotContain(ScanApp.AccountSignInRefusedNotice, app.Status.Notice, "the renewed token was not refused");
            Assert.AreEqual(1, portal.To(PortalSignIn.RefreshPath).Count, "and nothing more is renewed");
            Assert.AreEqual(renewed, app.ScanServerTokenForTests);

            // The renewed token refused too: this server does not take the sign-in.
            app.UnauthorizedForTests(sentWith: renewed);
            yield return null;
            StringAssert.Contains(ScanApp.AccountSignInRefusedNotice, app.Status.Notice);
            Assert.AreEqual(1, portal.To(PortalSignIn.RefreshPath).Count);
        }

        [UnityTest]
        public IEnumerator ARenewedTokenThatRunsOut_IsRenewedAgain_NotTakenForARefusal()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            FakePortal portal = ScanTestScene.Portal;
            // The renewal gives a token with under a minute left, as one is once its renewals in the background failed for a while.
            portal.AccessTokenExpiresIn = 30;
            app.UnauthorizedForTests();
            yield return Until(() => portal.To(PortalSignIn.RefreshPath).Count == 1 && app.ScanServerTokenForTests == portal.LastAccessToken, 5f, "the renewal");
            string renewed = portal.LastAccessToken;

            // Refused for its age: renewed again, with no word that the server does not take the sign-in.
            app.UnauthorizedForTests(sentWith: renewed);
            yield return Until(() => portal.To(PortalSignIn.RefreshPath).Count == 2, 5f, "a second renewal");
            StringAssert.DoesNotContain(ScanApp.AccountSignInRefusedNotice, app.Status.Notice);
            Assert.AreEqual(portal.LastAccessToken, app.ScanServerTokenForTests);
            Assert.AreNotEqual(renewed, app.ScanServerTokenForTests);
        }

        // ── Which listed address answers from here (W4 gap G12: the best-ranked was used unasked) ─────────────────────────

        /// The Scan server's address on the person's tailnet, as the Portal lists it besides its public one.
        private const string TailnetServer = "https://scan-hub.tailnet.example.org";

        [UnityTest]
        public IEnumerator EachListedAddress_IsAskedWhoTheSignInIs_InRankOrder_AndTheFirstThatAnswersIsUsed()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer, portal: p =>
            {
                // The Portal's order puts the tailnet address first; the public one is asked first all the same, and is down.
                p.Apps.Add(PortalWithScanServers.App(TailnetServer, reach: ScanServerFinder.Tailnet));
                p.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
                p.Unreachable.Add(PortalWithScanServers.Server);
            });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            PortalWithScanServers servers = ScanTestScene.ScanServers;
            CollectionAssert.AreEqual(new[] { PortalWithScanServers.Server + ScanServer.WhoAmIPath, TailnetServer + ScanServer.WhoAmIPath },
                                      servers.Probes.Select(p => p.Url).ToArray(), "public first, then the tailnet");
            foreach (HttpCall probe in servers.Probes)
            {
                Assert.AreEqual("Bearer " + ScanTestScene.Portal.LastAccessToken, probe.Headers["Authorization"], "with the sign-in, as the shells ask");
                Assert.AreEqual(ScanServerFinder.ProbeTimeoutSeconds, probe.TimeoutSeconds, "a short wait for each");
            }
            Assert.AreEqual(TailnetServer, app.ScanServerForTests, "the first that answered gets the scans");
            Assert.AreEqual(ScanTestScene.Portal.LastAccessToken, app.ScanServerTokenForTests);
            Assert.AreEqual("Accepted", app.AccountServerCheckForTests);
            yield return ShowSettings(app);
            StringAssert.Contains("From: your Companion Account (Scan Hub)", app.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator AServerListedOnlyOnTheTailnet_ThatDoesNotAnswer_SaysThisDeviceIsNotOnIt_AndKeepsTheTypedAddress()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer, portal: p =>
            {
                p.Apps.Add(PortalWithScanServers.App(TailnetServer, reach: ScanServerFinder.Tailnet));
                p.Unreachable.Add(TailnetServer);
            });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            StringAssert.Contains("this device is not on your tailnet", app.AccountServerProblemForTests);
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests, "the typed address stays in use");
            Assert.IsFalse(app.ScanServerFromAccountForTests);
            Assert.AreNotEqual(ScanTestScene.Portal.LastAccessToken, app.ScanServerTokenForTests);
            Assert.AreEqual(1, ScanTestScene.ScanServers.Probes.Count);
            Assert.That(app.LookupAgainInForTests, Is.InRange(ScanApp.LookupAgainFirstSeconds - 1f, ScanApp.LookupAgainFirstSeconds),
                        "asked again soon: the device may join the tailnet");
            yield return ShowSettings(app);
            StringAssert.Contains("this device is not on your tailnet", app.Panel.Body.text, "Settings says why");
            StringAssert.Contains("From: typed in this app", app.Panel.Body.text);

            // On the tailnet now: the next look-up finds the server answering.
            ScanTestScene.ScanServers.Unreachable.Clear();
            app.LookupTimePassesForTests(ScanApp.LookupAgainFirstSeconds);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            Assert.AreEqual(TailnetServer, app.ScanServerForTests);
            Assert.AreEqual(2, ScanTestScene.ScanServers.Probes.Count);
        }

        [UnityTest]
        public IEnumerator Start_AfterTheListedServersDidNotAnswer_ScansToTheTypedServerAtOnce()
        {
            // Off the person's tailnet its server stays silent: Start does not ask again and wait out the time a server gets
            // to answer (8 s) before every scan while the typed address is there. The look-up goes on in the background.
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer, portal: p =>
            {
                p.Apps.Add(PortalWithScanServers.App(TailnetServer, reach: ScanServerFinder.Tailnet));
                p.Unreachable.Add(TailnetServer);
            });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            PortalWithScanServers servers = ScanTestScene.ScanServers;
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            // The background look-up comes again 5 s on; the one after it waits 10 s.
            app.LookupTimePassesForTests(ScanApp.LookupAgainFirstSeconds);
            yield return Until(() => servers.Probes.Count == 2 && app.LookupAgainInForTests > 0f, 2f, "the look-up, asked again");
            int lookups = servers.Lookups.Count;

            // Start well after that look-up ended, and before the next is due.
            app.LookupTimePassesForTests(ScanApp.StartAsksAgainSeconds);
            Assert.Greater(app.LookupAgainInForTests, 0f, "the next look-up is not due yet");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            Assert.AreEqual(lookups, servers.Lookups.Count, "Start did not ask again");
            Assert.AreEqual(2, servers.Probes.Count);
            Assert.AreEqual("Consent", app.Page);
            StringAssert.Contains(ScanTestScene.TestServer, app.Panel.Body.text, "the typed server, at once");
        }

        [UnityTest]
        public IEnumerator AServerWithSignInOff_IsUsed_AndSettingsSaysSo()
        {
            // Its sign-in routes are registered only with sign-in on, so whoami is a 404: the shells use it and say so.
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanTestScene.ScanServers.ProbeReplies[PortalWithScanServers.Server] = FakePortal.Json(404, "{\"error\":\"not_found\"}");
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests);
            Assert.AreEqual("Open", app.AccountServerCheckForTests);
            yield return ShowSettings(app);
            StringAssert.Contains("From: your Companion Account (Scan Hub). It has sign-in off.", app.Panel.Body.text);
        }

        // ── The person's Memory (W4 gap G6: the shells name it, Unity Scan did not look) ─────────────────────────────────

        [UnityTest]
        public IEnumerator TheMemoryOnTheSignInsDevice_IsNamedInSettings_AsTheShellsNameIt()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer, portal: p =>
            {
                p.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
                p.Memories.Add(PortalWithScanServers.Memory("https://memory-hub.example.org", name: "Living room Hub"));
            });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Assert.IsNull(app.MemoryLineForTests, "signed out, no Memory is named");

            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            HttpCall lookup = ScanTestScene.ScanServers.MemoryLookups.Single();
            Assert.AreEqual(ScanTestScene.TestPortal + "/api/users/me/apps?slug=ci-memory&include=self-hosted", lookup.Url, "asked of the Portal signed in to");
            Assert.AreEqual("Bearer " + ScanTestScene.Portal.LastAccessToken, lookup.Headers["Authorization"], "with the same sign-in");
            Assert.AreEqual(1, ScanTestScene.ScanServers.Lookups.Count, "the Scan list was asked once");
            Assert.AreEqual("Memory: Living room Hub.", app.MemoryLineForTests);
            yield return ShowSettings(app);
            StringAssert.Contains("Memory: Living room Hub.", app.Panel.Body.text, "under the Companion Account's line");

            app.Account.SignIn.SignOut();
            yield return null;
            Assert.IsNull(app.MemoryLineForTests, "signed out, no Memory is named");
        }

        [UnityTest]
        public IEnumerator NoMemoryOnTheSignInsDevice_SaysSo_NamingTheDevice()
        {
            // The sign-in lists only the device it is addressed to, so the person may still keep a Memory on another.
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            Assert.AreEqual(1, ScanTestScene.ScanServers.MemoryLookups.Count);
            Assert.AreEqual("No Memory on Scan Hub.", app.MemoryLineForTests);
            yield return ShowSettings(app);
            StringAssert.Contains("No Memory on Scan Hub.", app.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator AMemoryThatAnswersOnlyOnItsOwnComputer_SaysSo()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer, portal: p =>
            {
                p.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
                p.Memories.Add(PortalWithScanServers.Memory("http://localhost:4000", reach: ScanServerFinder.ThisMachine));
            });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            Assert.AreEqual("Your Memory (Scan Hub) answers only on the computer it runs on, so this device cannot reach it.", app.MemoryLineForTests);
        }

        [UnityTest]
        public IEnumerator AMemoryListThePortalDidNotGive_NamesNoMemory_AndTheScanServerIsUsedAllTheSame()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanTestScene.ScanServers.MemoryReplies.Enqueue(FakePortal.Json(503, "{\"error\":\"Hub offline\"}"));
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");
            Assert.IsNull(app.MemoryLineForTests, "nothing said rather than a guess");
            Assert.IsNull(app.AccountServerProblemForTests);
        }

        [UnityTest]
        public IEnumerator ALookUpThePortalDidNotAnswer_AsksForNoMemory()
        {
            yield return Load(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanTestScene.ScanServers.Replies.Enqueue(FakePortal.NoAnswer());
            ScanApp app = ScanTestScene.App();
            yield return SignIn(app);
            yield return Until(() => app.AccountServerProblemForTests != null, 2f, "the look-up's answer");
            Assert.AreEqual(0, ScanTestScene.ScanServers.MemoryLookups.Count, "asked with the Scan server, when the Portal answers");
            Assert.IsNull(app.MemoryLineForTests);
        }
    }
}
