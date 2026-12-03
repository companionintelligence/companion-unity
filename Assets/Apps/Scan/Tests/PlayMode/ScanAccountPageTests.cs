using System;
using System.Collections;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// Scan's "Companion Account" page (core's AccountPage), opened from Settings and pressed as on each device: a Quest
    /// controller's ray, an XREAL Aura hand's pinch, an Android phone's taps. The Scan server's sign-in routes are in memory
    /// (ScanTestScene.SignInServer), so nothing is sent anywhere, and the settings too, so the Editor's PlayerPrefs stay as
    /// they are.
    /// </summary>
    public class ScanAccountPageTests : InputTestFixture
    {
        private QuestInputDriver _driver;
        private Touchscreen _touch;
        private ScreenTestSurface _surface;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            WorldUi.ScreenForTests = null;
            _surface?.Release();
            _surface = null;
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
            yield return null; // the page refreshes in its Update
        }

        private IEnumerator Press(QuestInputDriver.Hand hand, string button)
        {
            Button target = ScanTestScene.FindButton(button);
            Assert.IsNotNull(target, button + " is not on the panel");
            Assert.IsTrue(target.IsInteractable(), button + " is not interactable");
            yield return _driver.AimAt(hand, target.transform.position);
            yield return _driver.Click(hand);
            yield return null;
        }

        private IEnumerator Tap(string name)
        {
            Button button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, name + " is not on the screen");
            Assert.IsTrue(button.IsInteractable(), name + " is not interactable");
            var rect = (RectTransform)button.transform;
            Rect screen = ScanTestScene.ScreenOf(rect.GetComponentInParent<Canvas>());
            Vector2 point = ScanTestScene.ScreenPoint(rect);
            Assert.IsTrue(screen.Contains(point), name + " is off the screen at " + point + " in " + screen);
            BeginTouch(1, point, screen: _touch);
            for (int i = 0; i < 2; i++) yield return null;
            EndTouch(1, point, screen: _touch);
            for (int i = 0; i < 3; i++) yield return null;
        }

        private static string StoredToken()
        {
            EndpointUrl.TryParse(ScanTestScene.TestServer, out EndpointUrl url, out _);
            return SettingsSignInStore.TokenFor(ScanTestScene.Settings, DeviceClientIds.Scan, url);
        }

        /// The page as it stands once a code is shown: the grouped code, twice, and the QR code of the address with it.
        private static void AssertCodeShown(ScanApp app, string grouped, string userCode)
        {
            AccountPage page = app.AccountPage;
            Assert.AreEqual("Account", app.Page);
            Assert.IsTrue(page.Visible);
            Assert.AreEqual(AccountPage.Title, app.Panel.Title.text);
            Assert.AreEqual(DeviceSignInState.ShowingCode, app.Account.SignIn.State, app.Account.SignIn.Message);
            Assert.AreEqual(grouped, page.CodeText.text, "the code, grouped XXXX-XXXX");
            Assert.IsTrue(page.CodeText.gameObject.activeInHierarchy);
            Assert.AreEqual(grouped, page.CodeBesideText.text, "and again beside the QR code");
            Assert.AreEqual(ScanTestScene.TestServer + "/authenticate/device?user_code=" + userCode, page.QrPayload);
            Assert.IsTrue(page.QrImage.gameObject.activeInHierarchy, "the QR code shows");
            Assert.AreEqual(37 + 2 * QrTexture.QuietZone, page.QrTexture2D.width, "version 5 with its quiet zone");
            Assert.AreEqual(FilterMode.Point, page.QrTexture2D.filterMode);
            Assert.AreEqual(ScanTestScene.TestServer + "/authenticate/device", page.UriText.text, "the short address");
            StringAssert.IsMatch("^Expires in [45]:[0-5][0-9]$", page.CountdownText.text, "the five minutes counting down");
            if (page.OpenInBrowserLabel != null)
            {
                // A phone's page: the code is approved on the phone itself, with the open button (U-06).
                StringAssert.StartsWith("Tap " + page.OpenInBrowserLabel + " to approve on this device", page.AddressText.text);
                Assert.IsTrue(page.OpenInBrowserButton.gameObject.activeInHierarchy, "the open button shows");
            }
            else
            {
                StringAssert.Contains("Approve this code on your phone", page.StatusText.text);
                Assert.IsFalse(page.OpenInBrowserButton.gameObject.activeInHierarchy, "no open button off a phone");
            }
            StringAssert.Contains("Scan sends this sign-in with every request", page.StatusText.text, "what signing in does in Scan");
        }

        [UnityTest]
        public IEnumerator Settings_WithNoUsableServer_SaysSo_InsteadOfAStandInAddress()
        {
            // Plain http off the local network: refused. Settings showed "Scan server: https://Scan
            // server.endpoint-unavailable.invalid" (Meta XR Simulator, 2026-12-01).
            yield return ScanTestScene.Load(CompanionDevice.Quest3, "http://scan.example.org:8000");
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            Assert.AreEqual("Settings", app.Page);
            StringAssert.Contains("Scan server: not usable (see below)", app.Panel.Body.text);
            StringAssert.Contains("Tagging: needs a usable Scan server", app.Panel.Body.text);
            StringAssert.DoesNotContain("endpoint-unavailable", app.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator Consent_WithNoUsableServer_SaysSo_InsteadOfAStandInAddress()
        {
            // Start opens the consent page whatever the server's state, and it said "Server:
            // https://scan-server.endpoint-unavailable.invalid" (code review of #27, 2026-12-02).
            yield return ScanTestScene.Load(CompanionDevice.Quest3, "http://scan.example.org:8000");
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Start");
            Assert.AreEqual("Consent", app.Page);
            StringAssert.Contains("Server: not usable (Settings says why)", app.Panel.Body.text);
            StringAssert.DoesNotContain("endpoint-unavailable", app.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator Consent_WithAUsableServer_NamesIt()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, "https://scan.example.org");
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Start");
            Assert.AreEqual("Consent", app.Page);
            StringAssert.Contains("Server: https://scan.example.org", app.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator Settings_WithNoServerSet_SaysNotSet_AndStartAsksForOne()
        {
            // No Scan server anywhere: none is committed, none typed in Settings, and none from the environment either.
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            Assert.AreEqual("Settings", app.Page);
            StringAssert.Contains("Scan server: not set", app.Panel.Body.text);
            StringAssert.DoesNotContain("endpoint-unavailable", app.Panel.Body.text);

            yield return Press(controller, "Back");
            yield return ScanTestScene.WaitForButton("Start");
            yield return Press(controller, "Start");
            Assert.AreEqual("Main", app.Page, "with no server there is nothing to ask consent for");
            StringAssert.Contains("no Scan server is set: set it in Settings with Type address", app.Status.Notice);
        }

        [UnityTest]
        public IEnumerator Consent_WithNoServerSet_SaysNotSet()
        {
            // Start opens the consent page with no server only on a device that keeps its poses (PICO 4 Pro). In the Editor
            // every device gets placeholder frames to upload, so the page is opened as its button would open it.
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            app.ShowForTests("Consent");
            // The page's text comes with the panel's next refresh, twice a second.
            float until = Time.realtimeSinceStartup + 2f;
            while (!app.Panel.Body.text.Contains("Server:") && Time.realtimeSinceStartup < until) yield return null;
            Assert.AreEqual("Consent", app.Page);
            StringAssert.Contains("Server: not set", app.Panel.Body.text);
            StringAssert.DoesNotContain("endpoint-unavailable", app.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator Quest_TheRay_OpensTheSignInPage_GetsANewCode_SignsIn_AndSignsOut()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            FakeSignInServer server = ScanTestScene.SignInServer;
            server.Interval = 1;
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            var controller = _driver.AddTouchPlusController(right: true);

            yield return Press(controller, "Settings");
            Assert.AreEqual("Settings", app.Page);
            StringAssert.Contains("Companion Account: not signed in", app.Panel.Body.text);
            yield return Press(controller, "Account");
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
            StringAssert.Contains("\"client_id\":\"companion-unity-scan\"", server.To(DeviceSignIn.CodePath).Single().Body);
            Assert.IsNull(ScanTestScene.FindButton(AccountPage.SignOutName), "no Sign out before a sign-in");
            Assert.AreEqual("Cancel", ScanTestScene.FindButton(AccountPage.CancelName).GetComponent<IconButton>().Label.text);

            yield return Press(controller, AccountPage.NewCodeName);
            Assert.AreEqual("BCDF-GHJK", app.AccountPage.CodeText.text, "New code gives a new code");

            server.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
            Assert.AreEqual(server.LastToken, StoredToken(), "the token is kept for Scan on this server");
            Assert.AreEqual("Signed in", app.AccountPage.HeadlineText.text);
            Assert.AreEqual(AccountPage.SignedInTitle, app.Panel.Title.text, "signed in, the page is the account's, not a sign-in");
            StringAssert.Contains("Signed in as Someone Example (someone@example.org)", app.AccountPage.StatusText.text);
            Assert.IsFalse(app.AccountPage.CodeText.gameObject.activeInHierarchy, "no code once signed in");
            Assert.AreEqual(server.LastToken, app.Account.TokenFor(app.Account.Server), "the Scan client's token now");

            yield return Press(controller, AccountPage.SignOutName);
            Assert.IsNull(StoredToken(), "Sign out drops the token");
            Assert.IsFalse(ScanTestScene.Settings.Keys.Any(k => k.EndsWith(".Session")));
            Assert.AreEqual("Signed out", app.AccountPage.HeadlineText.text);
            Assert.AreEqual(AccountPage.Title, app.Panel.Title.text, "signed out, it asks to sign in again");
            Assert.IsNull(app.Account.TokenFor(app.Account.Server));

            Assert.AreEqual("Back", ScanTestScene.FindButton(AccountPage.CancelName).GetComponent<IconButton>().Label.text);
            yield return Press(controller, AccountPage.CancelName);
            Assert.AreEqual("Settings", app.Page, "Back comes back to Settings");
            Assert.IsFalse(app.AccountPage.Visible);
        }

        [UnityTest]
        public IEnumerator Aura_APinch_OpensTheSignInPage_AndCancelStopsThePolls()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer);
            FakeSignInServer server = ScanTestScene.SignInServer;
            server.Interval = 1;
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            var hand = _driver.AddHand(right: true);

            yield return Press(hand, "Settings");
            yield return Press(hand, "Account");
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
            Assert.AreEqual(UiTheme.Additive.Accent, app.AccountPage.CodeText.color, "bright on the see-through glasses");
            yield return Until(() => server.To(DeviceSignIn.TokenPath).Count > 0, 5f, "the first poll");

            yield return Press(hand, AccountPage.CancelName);
            Assert.AreEqual("Settings", app.Page);
            Assert.AreEqual(DeviceSignInState.Idle, app.Account.SignIn.State);
            int polls = server.To(DeviceSignIn.TokenPath).Count;
            float until = Time.realtimeSinceStartup + 2.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            Assert.AreEqual(polls, server.To(DeviceSignIn.TokenPath).Count, "no polls after Cancel");
        }

        [UnityTest]
        public IEnumerator Phone_Taps_OpenTheSignInPage_SignIn_AndSignOut()
        {
            _touch = InputSystem.AddDevice<Touchscreen>();
            _surface = ScreenTestSurface.Phone(true, default);
            WorldUi.ScreenForTests = _surface;
            yield return ScanTestScene.Load(CompanionDevice.AndroidPhone, ScanTestScene.TestServer);
            FakeSignInServer server = ScanTestScene.SignInServer;
            server.Interval = 1;
            yield return ScanTestScene.WaitForButton("Settings");
            yield return null;
            ScanApp app = ScanTestScene.App();
            Assert.IsNotNull(app.Dock, "the phone layout");

            yield return Tap("Settings");
            yield return Tap("Account");
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
            Assert.IsTrue(app.Panel.CardVisible, "the page fills the screen");
            Assert.IsFalse(app.Dock.Visible);
            Rect screen = ScanTestScene.ScreenOf(app.Panel.Canvas);
            foreach (Graphic part in new Graphic[] { app.AccountPage.CodeText, app.AccountPage.QrImage, app.AccountPage.StatusText })
            {
                Rect r = ScanTestScene.ScreenRect(part.rectTransform);
                Assert.IsTrue(screen.Contains(r.min) && screen.Contains(r.max - Vector2.one * 0.01f), part.name + " is not wholly on the screen: " + r);
            }

            server.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
            Assert.AreEqual(server.LastToken, StoredToken());
            yield return Tap(AccountPage.SignOutName);
            Assert.IsNull(StoredToken(), "Sign out drops the token");
            yield return Tap(AccountPage.CancelName);
            Assert.AreEqual("Settings", app.Page);
        }

        [UnityTest]
        public IEnumerator A401_OpensTheSignInPage_OnlyWhenTheServerHasSignInOn()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            FakeSignInServer server = ScanTestScene.SignInServer;
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();

            server.SignInEnabled = false;
            app.UnauthorizedForTests();
            yield return null;
            Assert.AreEqual("Main", app.Page, "sign-in off: a 401 stays the request's own error");

            server.SignInEnabled = true;
            app.UnauthorizedForTests();
            yield return Until(() => app.Page == "Account", 2f, "the sign-in page");
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
        }

        [UnityTest]
        public IEnumerator A401WhileRecording_OnAHeadset_OpensTheSignInPageAtOnce()
        {
            // A phone keeps the page for Stop, since it would cover the view being scanned (ScanPanelPhoneTouchTests). A
            // headset's panel is beside the view, and a code approved meanwhile lets the scan's keyframes go up at once.
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.SetPhaseForTests("Recording");
            app.UnauthorizedForTests();
            yield return Until(() => app.Page == "Account", 2f, "the sign-in page");
            Assert.IsFalse(app.SignInAtStopForTests);
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
        }

        [UnityTest]
        public IEnumerator AKeptSignIn_IsCheckedWithWhoAmIAtStart_AndARefusedOneIsDropped()
        {
            EndpointUrl.TryParse(ScanTestScene.TestServer, out EndpointUrl url, out _);
            // A sign-in kept from an earlier run, which the server no longer takes.
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer, settings =>
                SettingsSignInStore.For(settings, DeviceClientIds.Scan, url).Session = new ShellSession { token = "expired-session", email = "someone@example.org" });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            FakeSignInServer.Request whoAmI = ScanTestScene.SignInServer.To(DeviceSignIn.WhoAmIPath).Single();
            Assert.AreEqual("Bearer expired-session", whoAmI.Authorization, "whoami checks the kept token at start");
            Assert.IsNull(StoredToken(), "a 401 from whoami drops it");
            Assert.AreEqual(DeviceSignInState.Idle, app.Account.SignIn.State);
            Assert.AreEqual(DeviceSignInProblem.SessionEnded, app.Account.SignIn.Problem);
            Assert.IsNull(app.Account.TokenFor(app.Account.Server), "and the Scan client sends none");
        }

        /// A sign-in made now asks the capture to finalize what earlier runs left waiting for one
        /// (ScanCapture.RetryPendingNow): a finalize refused with 401 or 403 uses up no try, and it waited for the next launch
        /// (review of #44, 2026-12-02). Here a 401 opens the sign-in page and the code is approved. Then Settings point the
        /// app at another server, whose sign-in is a new one (the capture's SetClient retries there by itself), and a
        /// sign-in there asks again. Nothing is pending, so the capture sends nothing: ScanCaptureLifecycleTests, in the
        /// capture package, check what a retry sends.
        [UnityTest]
        public IEnumerator ASignIn_AsksTheCaptureToRetry_AndASignInOnAnotherServerAsksAgain()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            FakeSignInServer server = ScanTestScene.SignInServer;
            server.Interval = 1;
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Assert.AreEqual(0, app.SignInRetries, "no sign-in at the start");

            app.UnauthorizedForTests();
            yield return Until(() => app.Page == "Account", 2f, "the sign-in page");
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
            Assert.AreEqual(0, app.SignInRetries, "a code shown is no sign-in yet");
            server.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
            Assert.AreEqual(1, app.SignInRetries, "the sign-in asks the capture to retry");

            ScanTestScene.FindButton(AccountPage.CancelName).onClick.Invoke();
            Assert.AreEqual("Settings", app.Page);
            DeviceSignIn first = app.Account.SignIn;
            app.KeyboardStandInForTests = true;
            ScanTestScene.FindButton("EditServer").onClick.Invoke();
            app.TypeForTests("https://other.example.org:5173");
            Assert.AreNotSame(first, app.Account.SignIn, "the other server has a sign-in of its own");
            Assert.AreEqual(DeviceSignInState.Idle, app.Account.SignIn.State, "none kept for it");
            Assert.AreEqual(1, app.SignInRetries, "another server's sign-in is no sign-in made now");

            ScanTestScene.FindButton("Account").onClick.Invoke();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 2f, "a code for the other server");
            server.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the sign-in on the other server");
            Assert.AreEqual(2, app.SignInRetries, "a sign-in there asks again");
        }

        /// A kept sign-in is checked with whoami as the app starts, and the capture's retry at launch sends its token
        /// anyway: the check is no sign-in made now, so it asks the capture for nothing more. whoami's answer is held here
        /// until the app has started, so the capture starts while the token is being checked.
        [UnityTest]
        public IEnumerator AKeptSignIn_CheckedAtStart_AsksTheCaptureForNoRetry()
        {
            EndpointUrl.TryParse(ScanTestScene.TestServer, out EndpointUrl url, out _);
            // A sign-in kept from an earlier run, which the server still takes.
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer,
                settings => SettingsSignInStore.For(settings, DeviceClientIds.Scan, url).Session = new ShellSession { token = "kept-session", email = "someone@example.org" },
                signIn =>
                {
                    signIn.Enqueue(DeviceSignIn.WhoAmIPath, FakeSignInServer.Json(200, "{\"sub\":\"user-1\",\"email\":\"someone@example.org\",\"name\":\"Someone Example\",\"via\":\"device\"}"));
                    signIn.Hold = true;
                });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            FakeSignInServer server = ScanTestScene.SignInServer;
            Assert.AreEqual(DeviceSignInState.Checking, app.Account.SignIn.State, "whoami not answered yet");

            server.Hold = false;
            server.Release();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 2f, "whoami's answer");
            Assert.AreEqual("Bearer kept-session", server.To(DeviceSignIn.WhoAmIPath).Single().Authorization);
            Assert.IsTrue(app.Account.SignIn.Verified, "the server took the kept token");
            Assert.AreEqual("kept-session", StoredToken());
            Assert.AreEqual(0, app.SignInRetries, "a kept sign-in checked at the start asks for no retry");
        }
    }
}
