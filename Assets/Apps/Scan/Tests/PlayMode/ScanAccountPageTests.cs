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
    /// controller's ray, an XREAL Aura hand's pinch, an Android phone's taps. The sign-in is the CI Portal's device grant
    /// as companion-unity-scan since 2026-12-05 (LOGIN-01; it was the Scan server's own grant before). The Portal is in
    /// memory (ScanTestScene.Portal), so nothing is sent anywhere, and the settings too, so the Editor's PlayerPrefs stay as
    /// they are. ScanAccountServerTests check the Scan server the Portal gives for the sign-in.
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
#if UNITY_EDITOR
            ScanApp.PortalReaderForTests = null;
#endif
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

        /// The access token kept for Scan on the test's CI Portal (core keeps a sign-in per app and Portal origin).
        private static string StoredToken()
        {
            EndpointUrl.TryParse(ScanTestScene.TestPortal, out EndpointUrl url, out _);
            return SettingsSignInStore.TokenFor(ScanTestScene.Settings, DeviceClientIds.Scan, url);
        }

        /// The headset shows only the letters. Phone and desktop keep the approval address in a QR.
        private static void AssertCodeShown(ScanApp app, string grouped, string userCode)
        {
            AccountPage page = app.AccountPage;
            Assert.AreEqual("Account", app.Page);
            Assert.IsTrue(page.Visible);
            Assert.AreEqual(AccountPage.Title, app.Panel.Title.text);
            Assert.AreEqual(DeviceSignInState.ShowingCode, app.Account.SignIn.State, app.Account.SignIn.Message);
            Assert.AreEqual(grouped, page.CodeText.text, "the code, grouped XXXX-XXXX");
            Assert.IsTrue(page.CodeText.gameObject.activeInHierarchy);
            if (page.HideQr)
            {
                Assert.IsFalse(page.CodeBesideText.gameObject.activeInHierarchy);
                Assert.IsFalse(page.QrImage.gameObject.activeInHierarchy);
                Assert.IsNull(page.QrTexture2D);
                Assert.IsNull(page.QrPayload);
            }
            else
            {
                Assert.AreEqual(grouped, page.CodeBesideText.text, "and again beside the QR code");
                Assert.AreEqual(ScanTestScene.TestPortal + "/device?user_code=" + userCode, page.QrPayload, "the Portal's verification_uri_complete");
                Assert.IsTrue(page.QrImage.gameObject.activeInHierarchy, "the QR code shows");
                Assert.AreEqual(33 + 2 * QrTexture.QuietZone, page.QrTexture2D.width, "version 4 with its quiet zone");
                Assert.AreEqual(FilterMode.Point, page.QrTexture2D.filterMode);
            }
            Assert.AreEqual(ScanTestScene.TestPortal + "/device", page.UriText.text, "the short address: the Portal's /device");
            StringAssert.IsMatch("^Expires in [45]:[0-5][0-9]$", page.CountdownText.text, "the five minutes counting down");
            if (page.OpenInBrowserLabel != null)
            {
                // A phone's page: the code is approved on the phone itself, with the open button (U-06).
                StringAssert.StartsWith("Tap " + page.OpenInBrowserLabel + " to approve on this device", page.AddressText.text);
                Assert.IsTrue(page.OpenInBrowserButton.gameObject.activeInHierarchy, "the open button shows");
            }
            else
            {
                if (page.HideQr) StringAssert.Contains("enter the letters", page.AddressText.text);
                else StringAssert.Contains("Approve this code on your phone", page.StatusText.text);
                Assert.IsFalse(page.OpenInBrowserButton.gameObject.activeInHierarchy, "no open button off a phone");
            }
            StringAssert.Contains("sends this sign-in with every request", page.StatusText.text, "what signing in does in Scan");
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
            StringAssert.Contains(ScanApp.NoServerNotice, app.Status.Notice, "and it says where one comes from");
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
            FakePortal portal = ScanTestScene.Portal;
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            var controller = _driver.AddTouchPlusController(right: true);

            yield return Press(controller, "Settings");
            Assert.AreEqual("Settings", app.Page);
            StringAssert.Contains("Companion Account: not signed in", app.Panel.Body.text);
            yield return Press(controller, "Account");
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
            FakePortal.Request code = portal.To(PortalSignIn.CodePath).Single();
            StringAssert.Contains("\"client_id\":\"companion-unity-scan\"", code.Body, "Scan's own client id on the Portal");
            StringAssert.StartsWith(ScanTestScene.TestPortal + "/", code.Url, "the code comes from the CI Portal, not the Scan server");
            Assert.IsNull(ScanTestScene.FindButton(AccountPage.SignOutName), "no Sign out before a sign-in");
            Assert.AreEqual("Cancel", ScanTestScene.FindButton(AccountPage.CancelName).GetComponent<IconButton>().Label.text);

            yield return Press(controller, AccountPage.NewCodeName);
            Assert.AreEqual("BCDF-GHJK", app.AccountPage.CodeText.text, "New code gives a new code");

            portal.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
            Assert.AreEqual(portal.LastAccessToken, StoredToken(), "the token is kept for Scan on this Portal");
            Assert.AreEqual("Signed in", app.AccountPage.HeadlineText.text);
            Assert.AreEqual(AccountPage.SignedInTitle, app.Panel.Title.text, "signed in, the page is the account's, not a sign-in");
            StringAssert.Contains("Signed in as Someone Example (someone@example.org)", app.AccountPage.StatusText.text);
            Assert.IsFalse(app.AccountPage.CodeText.gameObject.activeInHierarchy, "no code once signed in");
            // The person picked no Scan server on the Portal's page: the typed server stays in use, and it never gets the
            // Portal's token, which is for the device picked (ScanAccountServerTests).
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests);
            Assert.AreNotEqual(portal.LastAccessToken, app.ScanServerTokenForTests, "the typed server gets no Portal token");
            Assert.AreEqual(ScanServerFinder.NoServerPicked, app.AccountServerProblemForTests);

            yield return Press(controller, AccountPage.SignOutName);
            Assert.IsNull(StoredToken(), "Sign out drops the token");
            Assert.IsFalse(ScanTestScene.Settings.Keys.Any(k => k.EndsWith(".Session")), "and the refresh token with it");
            Assert.AreEqual("Signed out", app.AccountPage.HeadlineText.text);
            Assert.AreEqual(AccountPage.Title, app.Panel.Title.text, "signed out, it asks to sign in again");
            Assert.IsNull(app.AccountServerProblemForTests, "signed out, the account gives no Scan server and has nothing to say of one");

            Assert.AreEqual("Back", ScanTestScene.FindButton(AccountPage.CancelName).GetComponent<IconButton>().Label.text);
            yield return Press(controller, AccountPage.CancelName);
            Assert.AreEqual("Settings", app.Page, "Back comes back to Settings");
            Assert.IsFalse(app.AccountPage.Visible);
        }

#if UNITY_EDITOR
        private static IEnumerator LoadReader(CompanionDevice headset, Action<string> read)
        {
            // Real origin check and identity, but only the in-memory Portal and a recording callback.
            ScanApp.PortalReaderForTests = read;
            yield return ScanTestScene.Load(headset, ScanTestScene.TestServer,
                settings => settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), ScanApp.DefaultPortal),
                servers => servers.Portal.VerificationUri = ScanApp.DefaultPortal + "/device");
            yield return ScanTestScene.WaitForButton("PortalQr");
        }

        private static string Guide(ScanApp app, string part) =>
            app.Panel.Content.Find("Scan guidance/" + part).GetComponent<Text>().text;

        [UnityTest]
        public IEnumerator Aura_CancelAfterUsingManualCode_ReturnsToWrist_NoCaptureOrRestart()
        {
            int reads = 0;
            yield return LoadReader(CompanionDevice.XrealAura, _ => reads++);
            var app = ScanTestScene.App();
            var hand = _driver.AddHand(right: true);
            yield return Press(hand, "PortalQr");
            yield return Until(() => reads == 1, 5f, "the camera");
            yield return Press(hand, "ReadPortalQr");
            Assert.AreEqual(app.Account.SignIn.GroupedCode, Guide(app, "Value"));
            StringAssert.IsMatch("^0[45]:[0-5][0-9]$", app.Status.Badge, "the code clock immediately replaces the camera clock");
            StringAssert.Contains("letters match", Guide(app, "Explanation"));
            yield return Picture(app, "portal-manual");
            yield return Press(hand, AccountPage.CancelName);
            Assert.AreEqual("Main", app.Page);
            Assert.AreEqual(DeviceSignInState.Idle, app.Account.SignIn.State);
            Assert.IsNull(app.Capture.SessionId);
            Assert.AreEqual(1, reads);
        }

        [UnityTest]
        public IEnumerator Aura_QueuedAndMissedPhotosStayVisibleBesideSignIn()
        {
            yield return LoadReader(CompanionDevice.XrealAura, _ => Assert.Fail("No camera requested"));
            var app = ScanTestScene.App();
            var gate = app.Capture.Gate;
            gate.Begin();
            gate.TakeIndex();
            gate.UploadFailed(Time.realtimeSinceStartup, true);
            gate.End();
            app.NoticeForTests("");
            Assert.AreEqual("QUEUED", app.Status.Badge);
            Assert.IsNotNull(ScanTestScene.FindButton("PortalQr"));
            Assert.IsNotNull(GameObject.Find("Walk path"));
            Assert.IsFalse(app.Panel.Content.Find("Scan guidance").gameObject.activeSelf);

            gate.WaitingLost();
            app.NoticeForTests("");
            Assert.AreEqual("MISSED", app.Status.Badge);
            Assert.IsNotNull(GameObject.Find("Walk path"));
            Assert.IsFalse(app.Panel.Content.Find("Scan guidance").gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator Aura_DeniedApprovalOffersNewCodeWithoutRestartingCamera()
        {
            int reads = 0;
            yield return LoadReader(CompanionDevice.XrealAura, _ => reads++);
            var app = ScanTestScene.App();
            var hand = _driver.AddHand(right: true);
            yield return Press(hand, "PortalQr");
            yield return Until(() => reads == 1, 5f, "the camera");
            app.LinkPortalForTests();
            ScanTestScene.Portal.Deny();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.Denied, 5f, "a declined sign-in");
            Assert.AreEqual("RETRY", app.Status.Badge);
            Assert.IsTrue(app.AccountPage.HeadlineText.enabled);
            Assert.IsFalse(app.Panel.Content.Find("Scan guidance").gameObject.activeSelf);
            yield return Press(hand, AccountPage.NewCodeName);
            yield return ScanTestScene.WaitForButton("ReadPortalQr");
            Assert.AreEqual("BCDF-GHJK", Guide(app, "Value"));
            StringAssert.IsMatch("^0[45]:[0-5][0-9]$", app.Status.Badge);
            Assert.AreEqual(1, reads, "a new grant must wait for another explicit Scan QR tap");
            Assert.IsFalse(app.Account.SignIn.HasToken);
        }

        private static IEnumerator Picture(ScanApp app, string name)
        {
            const string folder = "SCAN_SCREENSHOT_DIR";
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(folder))) yield break;
            yield return new WaitForSecondsRealtime(0.3f);
            Canvas.ForceUpdateCanvases();
            PanelPictures.Keep(folder, "aura", name,
                PanelPictures.RenderPanel(app.Panel.Canvas, CompanionRig.Instance.Head.position));
        }

        [UnityTest]
        public IEnumerator Aura_PortalQr_FingertipStartsOneRead_AndCannotApproveTheGrant()
        {
            int reads = 0;
            yield return LoadReader(CompanionDevice.XrealAura, _ => reads++);
            var app = ScanTestScene.App();
            var rig = CompanionRig.Instance;
            var left = _driver.AddHand(right: false);
            var right = _driver.AddHand(right: true);
            yield return _driver.HoldGripAt(left, rig.Head.position + new Vector3(-0.15f, -0.44f, 0.45f));
            yield return _driver.Touch(right, (RectTransform)ScanTestScene.FindButton("PortalQr").transform, rig);
            yield return Until(() => reads > 0, 5f, "one camera request");
            Assert.AreEqual("Account", app.Page);
            Assert.AreEqual(1, reads);
            Assert.IsFalse(app.Account.SignIn.HasToken);
            Assert.IsNull(app.Capture.SessionId);
        }

        [UnityTest]
        public IEnumerator Aura_PortalQr_APinchRequestsOneReadAndWaitsForBrowserApproval()
        {
            var reads = new System.Collections.Generic.List<string>();
            yield return LoadReader(CompanionDevice.XrealAura, reads.Add);
            var app = ScanTestScene.App();
            var hand = _driver.AddHand(right: true);
            Assert.IsNull(ScanTestScene.FindButton("AddTag"));
            Assert.IsEmpty(reads);
            yield return Picture(app, "portal-ready");
            yield return Press(hand, "PortalQr");
            yield return Until(() => reads.Count == 1, 5f, "the Portal QR reader");
            Assert.AreEqual("Account", app.Page);
            Assert.AreEqual(app.Account.SignIn.UserCode, reads.Single());
            Assert.AreEqual(DeviceClientIds.Scan, app.Account.SignIn.ClientId);
            Assert.AreEqual("WDJB-MJHT", app.AccountPage.CodeText.text);
            Assert.IsFalse(app.AccountPage.CodeText.enabled, "the camera step shows only the current instruction");
            StringAssert.Contains("hub.ci.computer/device?app=scan", Guide(app, "Value"));
            Assert.IsNull(app.AccountPage.QrPayload);
            Assert.IsFalse(app.AccountPage.QrImage.gameObject.activeInHierarchy);
            Assert.IsFalse(app.Account.SignIn.HasToken, "Reading a QR cannot approve a sign-in");
            yield return Until(() => app.Status.Badge.StartsWith("CAM "), 2f, "camera countdown");
            StringAssert.IsMatch("^CAM ([1-9]|[12][0-9]|30)s$", app.Status.Badge);
            yield return Picture(app, "portal-pair");
            app.LinkPortalForTests();
            yield return Until(() => Guide(app, "Value") == app.Account.SignIn.GroupedCode, 2f, "the match step");
            StringAssert.Contains("server", Guide(app, "Explanation"));
            Assert.IsFalse(app.Account.SignIn.HasToken);
            Assert.IsNull(ScanTestScene.FindButton("ReadPortalQr"));
            Assert.IsNull(ScanTestScene.FindButton(AccountPage.NewCodeName));
            yield return Picture(app, "portal-approve");
            ScanTestScene.Portal.Approve();
            yield return Until(() => app.Account.SignIn.HasToken && app.Page == "Main", 5f, "return to the wrist after approval");
            Assert.IsNull(app.Capture.SessionId, "approving sign-in must never start capture");
            Assert.IsFalse(ScanTestScene.FindButton("Start").interactable, "a failed lookup must not silently pick a fallback server");
            Assert.AreEqual("No server selected", Guide(app, "Value"));
            Assert.AreEqual(1, reads.Count);
            Assert.IsNull(ScanTestScene.FindButton("ReadPortalQr"));
            Assert.IsNull(ScanTestScene.FindButton("PortalQr"));
            yield return Press(hand, "Settings");
            yield return Press(hand, "Account");
            StringAssert.Contains("No server selected", app.AccountPage.StatusText.text);
            StringAssert.DoesNotContain(ScanTestScene.TestServer, app.AccountPage.StatusText.text,
                "a typed fallback is not the server selected for the account");
            yield return Press(hand, AccountPage.SignOutName);
            Assert.AreEqual("Main", app.Page);
            Assert.IsNotNull(ScanTestScene.FindButton("PortalQr"));
        }

        [UnityTest]
        public IEnumerator Aura_PortalQr_LoweringWristDuringGrantAndReadKeepsOneCameraUntilExplicitHide()
        {
            int reads = 0;
            yield return LoadReader(CompanionDevice.XrealAura, _ => reads++);
            var app = ScanTestScene.App();
            var rig = CompanionRig.Instance;
            var left = _driver.AddHand(right: false);
            var right = _driver.AddHand(right: true);
            Vector3 wrist = rig.Head.position + new Vector3(-0.15f, -0.44f, 0.45f);
            yield return _driver.HoldGripAt(left, wrist);
            app.Anchor.lostGrace = 0f;
            var portal = ScanTestScene.Portal;
            portal.Hold = true;
            var entry = (RectTransform)ScanTestScene.FindButton("PortalQr").transform;
            yield return _driver.Touch(right, entry, rig);
            Assert.AreEqual("Account", app.Page);
            Assert.Zero(reads);
            _driver.SetUntracked(left);
            yield return Until(() => !app.Panel.ContentVisible, 2f, "the wrist to park");
            Assert.AreEqual(HandPanelAnchor.Placement.Parked, app.Anchor.State);
            portal.Hold = false;
            portal.Release();
            yield return Until(() => reads == 1, 5f, "the requested camera while looking at the computer");
            yield return _driver.HoldGripAt(left, wrist);
            StringAssert.Contains("whole QR", Guide(app, "Instruction"));
            _driver.SetUntracked(left);
            yield return Until(() => !app.Panel.ContentVisible, 2f, "the wrist to park during the read");
            yield return _driver.HoldGripAt(left, wrist);
            Assert.AreEqual("Use code", ScanTestScene.FindButton("ReadPortalQr").GetComponent<IconButton>().Label.text);
            Assert.IsFalse(app.Account.SignIn.HasToken);
            app.Anchor.SetHidden();
            yield return null;
            yield return null;
            app.Anchor.Reveal();
            yield return null;
            yield return null;
            Assert.AreEqual("Scan QR", ScanTestScene.FindButton("ReadPortalQr").GetComponent<IconButton>().Label.text);
            Assert.AreEqual(1, reads, "revealing the wrist must not reopen a stopped camera");
        }

        [UnityTest]
        public IEnumerator Quest_SettingsWaitsForAnExplicitReadAndDoesNotRestartTheCamera()
        {
            int reads = 0;
            yield return LoadReader(CompanionDevice.Quest3, code => reads++);
            var app = ScanTestScene.App();
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            yield return Press(controller, "Account");
            yield return ScanTestScene.WaitForButton("ReadPortalQr");
            Assert.Zero(reads, "manual entry is available without a camera");
            yield return Press(controller, "ReadPortalQr");
            Assert.AreEqual(1, reads);
            Assert.IsNull(ScanTestScene.FindButton(AccountPage.NewCodeName), "Use code closes the camera before replacing the grant");
            yield return Press(controller, "ReadPortalQr");
            yield return Press(controller, AccountPage.NewCodeName);
            Assert.AreEqual("BCDF-GHJK", app.AccountPage.CodeText.text);
            yield return Press(controller, AccountPage.CancelName);
            app.SetPhaseForTests("Recording");
            yield return Press(controller, "Back");
            Assert.IsNull(ScanTestScene.FindButton("PortalQr"));
            Assert.IsNotNull(ScanTestScene.FindButton("AddTag"));
            yield return Press(controller, "Settings");
            yield return Press(controller, "Account");
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 5f, "manual sign in while recording");
            Assert.IsNull(ScanTestScene.FindButton("ReadPortalQr"));
            Assert.AreEqual(1, reads);
        }
#endif

        [UnityTest]
        public IEnumerator Aura_APinch_OpensTheSignInPage_AndCancelStopsThePolls()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer);
            FakePortal portal = ScanTestScene.Portal;
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            var hand = _driver.AddHand(right: true);

            Assert.IsTrue(app.AccountPage.HideQr);
            Assert.IsNull(ScanTestScene.FindButton("PortalQr"), "custom Portal uses manual sign-in");
            yield return Press(hand, "Settings");
            yield return Press(hand, "Account");
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
            Assert.AreEqual(UiTheme.Additive.Accent, app.AccountPage.CodeText.color, "bright on the see-through glasses");
            yield return Until(() => portal.To(PortalSignIn.TokenPath).Count > 0, 5f, "the first poll");

            yield return Press(hand, AccountPage.CancelName);
            Assert.AreEqual("Settings", app.Page);
            Assert.AreEqual(DeviceSignInState.Idle, app.Account.SignIn.State);
            int polls = portal.To(PortalSignIn.TokenPath).Count;
            float until = Time.realtimeSinceStartup + 2.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            Assert.AreEqual(polls, portal.To(PortalSignIn.TokenPath).Count, "no polls after Cancel");
        }

        [UnityTest]
        public IEnumerator Phone_Taps_OpenTheSignInPage_SignIn_AndSignOut()
        {
            _touch = InputSystem.AddDevice<Touchscreen>();
            _surface = ScreenTestSurface.Phone(true, default);
            WorldUi.ScreenForTests = _surface;
            yield return ScanTestScene.Load(CompanionDevice.AndroidPhone, ScanTestScene.TestServer);
            FakePortal portal = ScanTestScene.Portal;
            yield return ScanTestScene.WaitForButton("Settings");
            yield return null;
            ScanApp app = ScanTestScene.App();
            Assert.IsNotNull(app.Dock, "the phone layout");
            Assert.IsFalse(app.AccountPage.HideQr);
            Assert.IsNull(ScanTestScene.FindButton("PortalQr"));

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

            portal.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
            Assert.AreEqual(portal.LastAccessToken, StoredToken());
            yield return Tap(AccountPage.SignOutName);
            Assert.IsNull(StoredToken(), "Sign out drops the token");
            yield return Tap(AccountPage.CancelName);
            Assert.AreEqual("Settings", app.Page);
        }

        /// The CI Portal always signs in (it has no status route to say otherwise): signed out, a 401 opens the sign-in page.
        /// The Scan server's own grant asked its /authenticate/status first, and a server with sign-in off kept the 401 as
        /// the request's own error.
        [UnityTest]
        public IEnumerator A401_WhenSignedOut_OpensTheSignInPage()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();

            app.UnauthorizedForTests();
            yield return Until(() => app.Page == "Account", 2f, "the sign-in page");
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
            Assert.AreEqual(0, ScanTestScene.ScanServers.Lookups.Count, "nothing to look up before a sign-in");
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

        /// A sign-in made now asks the capture to finalize what earlier runs left waiting for one
        /// (ScanCapture.RetryPendingNow): a finalize refused with 401 or 403 uses up no try, and it waited for the next launch
        /// (review of #44, 2026-12-02). Here a 401 opens the sign-in page and the code is approved. An address typed in
        /// Settings afterwards changes the Scan server only: the sign-in is the CI Portal's, and stays as it is, so it is no
        /// new sign-in and asks nothing more. Nothing is pending, so the capture sends nothing: ScanCaptureLifecycleTests, in
        /// the capture package, check what a retry sends.
        [UnityTest]
        public IEnumerator ASignIn_AsksTheCaptureToRetry_AndATypedAddressLeavesTheSignInAsItIs()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            FakePortal portal = ScanTestScene.Portal;
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Assert.AreEqual(0, app.SignInRetries, "no sign-in at the start");

            app.UnauthorizedForTests();
            yield return Until(() => app.Page == "Account", 2f, "the sign-in page");
            AssertCodeShown(app, "WDJB-MJHT", "WDJBMJHT");
            Assert.AreEqual(0, app.SignInRetries, "a code shown is no sign-in yet");
            portal.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
            Assert.AreEqual(1, app.SignInRetries, "the sign-in asks the capture to retry");

            ScanTestScene.FindButton(AccountPage.CancelName).onClick.Invoke();
            Assert.AreEqual("Settings", app.Page);
            DeviceSignIn first = app.Account.SignIn;
            app.KeyboardStandInForTests = true;
            ScanTestScene.FindButton("EditServer").onClick.Invoke();
            app.TypeForTests("https://other.example.org:5173");
            Assert.AreEqual("https://other.example.org:5173", app.ScanServerForTests, "the typed server is the one in use");
            Assert.AreSame(first, app.Account.SignIn, "the Portal's sign-in stays");
            Assert.AreEqual(DeviceSignInState.SignedIn, app.Account.SignIn.State);
            Assert.AreEqual(portal.LastAccessToken, StoredToken(), "and so does its token");
            Assert.AreEqual(1, app.SignInRetries, "a typed address is no sign-in made now");
        }

        /// A sign-in kept from an earlier run looks its Scan server up as the app starts, and the server's requests carry
        /// its token. The capture's retry at launch carries it anyway, so the kept sign-in asks the capture for nothing more.
        [UnityTest]
        public IEnumerator AKeptSignIn_FindsItsScanServerAtStart_AndAsksTheCaptureForNoRetry()
        {
            EndpointUrl.TryParse(ScanTestScene.TestPortal, out EndpointUrl portalUrl, out _);
            string kept = FakePortal.Jwt("{\"sub\":\"user-1\",\"aud\":[\"" + DeviceClientIds.Scan + "\",\"" + PortalSignIn.MemoryAudiencePrefix +
                                         PortalWithScanServers.Device + "\"],\"azp\":\"" + DeviceClientIds.Scan + "\",\"email\":\"someone@example.org\"," +
                                         "\"email_verified\":true,\"name\":\"Someone Example\"}");
            long expires = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3600 * 1000L;
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer,
                settings => SettingsSignInStore.For(settings, DeviceClientIds.Scan, portalUrl).Session = new ShellSession
                {
                    token = kept, refreshToken = "kept-refresh-for-tests", expiresAtUnixMs = expires, email = "someone@example.org",
                    name = "Someone Example", scope = PortalSignIn.DefaultScope,
                },
                portal =>
                {
                    portal.AcceptedToken = kept;
                    portal.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
                });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            yield return Until(() => app.ScanServerFromAccountForTests, 2f, "the account's Scan server");

            HttpCall lookup = ScanTestScene.ScanServers.Lookups.Single();
            Assert.AreEqual(ScanTestScene.TestPortal + "/api/users/me/apps?slug=ci-web-xr-scan&include=self-hosted", lookup.Url);
            Assert.AreEqual("Bearer " + kept, lookup.Headers["Authorization"], "asked with the kept sign-in");
            Assert.AreEqual(PortalWithScanServers.Server, app.ScanServerForTests, "the scans go to the account's Scan server");
            Assert.AreEqual(kept, app.ScanServerTokenForTests, "with the account's token");
            Assert.AreEqual(DeviceSignInState.SignedIn, app.Account.SignIn.State);
            Assert.AreEqual(0, ScanTestScene.Portal.To(PortalSignIn.RefreshPath).Count, "a token with an hour left is not renewed");
            Assert.AreEqual(0, app.SignInRetries, "a kept sign-in asks the capture for no retry");
        }
    }
}
