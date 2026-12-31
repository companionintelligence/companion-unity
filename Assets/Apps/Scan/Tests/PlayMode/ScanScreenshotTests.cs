using System;
using System.Collections;
using System.Collections.Generic;
using Companion.Capture;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using Companion.Perception.Facts;
using Companion.Perception.Tagging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// Pictures of every page of Scan's panel, for a development contact sheet (tools/contact-sheet.ps1): on an Android
    /// phone and an iPhone, each held upright and sideways, and on a tablet, through core's screen test surface
    /// (<see cref="WorldUi.ScreenForTests"/>), and on a Quest 3 and an XREAL Aura, seen from the viewer's eye
    /// (<see cref="PanelPictures"/>). The scan's states are shown with <see cref="ScanApp.SetPhaseForTests"/>, so no
    /// scan starts and nothing is sent; the sign-in is the in-memory CI Portal (core's FakePortal), and the tag is one placed by
    /// hand. They are written as PNGs under <c>SCAN_SCREENSHOT_DIR</c> (a folder per device) when it is set; either way
    /// each picture must show the page (it is not one colour). Like the other scene tests it runs on the input test
    /// fixture's own devices, so the Editor's input state is left as it was. The headsets also walk the states the pages
    /// pass through (<see cref="WalkStates"/>, G-1): 48 pictures each, named the same in every run.
    /// </summary>
    public class ScanScreenshotTests : InputTestFixture
    {
        private const string DirectoryVariable = "SCAN_SCREENSHOT_DIR";

        /// <summary>
        /// The tablet's screen: a Galaxy Tab S9 Ultra's 2960 x 1848 pixels, held sideways, at the 280 dpi it reports. Scan's
        /// pixels per dp are its density over 160 (<see cref="ScreenArea.PixelsPerDpFor"/>), so 1.75 pixels per dp, about
        /// 1691 x 1056 dp. The density is fixed here rather than read from the device, so the test is the same on any machine.
        /// </summary>
        private const int TabletLongSide = 2960, TabletShortSide = 1848;
        private const float TabletDpi = 280f;
        private const float TabletPixelsPerDp = TabletDpi / ScreenArea.DpPerInch;

        /// <summary>
        /// The iPhone's screen: 1179 x 2556 pixels at 460 ppi, with UIKit's safe area for the Dynamic Island and the home
        /// indicator (pixels from the lower left), as <see cref="ScanPanelPhoneTouchTests"/> draws an iPhone 15. With LiDAR
        /// (<see cref="ScanApp.LidarForTests"/>) it is an iPhone 15 Pro's, so the status and consent pages show what a LiDAR
        /// iPhone sends: its depth with each keyframe.
        /// </summary>
        private const int IPhoneShortSide = 1179, IPhoneLongSide = 2556;
        private const float IPhonePixelsPerDp = 460f / ScreenArea.DpPerInch;
        private static readonly Rect IPhoneSafeUpright = new Rect(0f, 102f, IPhoneShortSide, IPhoneLongSide - 177f - 102f);
        private static readonly Rect IPhoneSafeSideways = new Rect(177f, 63f, IPhoneLongSide - 2f * 177f, IPhoneShortSide - 63f);

        private ScreenTestSurface _surface;
        private readonly List<string> _written = new List<string>();

        public override void TearDown()
        {
            ScanTestScene.Unload();
            WorldUi.ScreenForTests = null;
            ScanApp.LidarForTests = null;
            _surface?.Release();
            _surface = null;
            if (_written.Count > 0) Debug.Log("[ScanScreenshots] wrote " + _written.Count + " pictures:\n" + string.Join("\n", _written));
            _written.Clear();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator EveryPage_OnAPhone_HeldUpright()
        {
            yield return Start(CompanionDevice.AndroidPhone, ScreenTestSurface.Phone(portrait: true));
            yield return Walk("phone", headset: false);
        }

        [UnityTest]
        public IEnumerator EveryPage_OnAPhone_HeldSideways()
        {
            yield return Start(CompanionDevice.AndroidPhone, ScreenTestSurface.Phone(portrait: false));
            yield return Walk("phone-sideways", headset: false);
        }

        [UnityTest]
        public IEnumerator EveryPage_OnATablet()
        {
            yield return Start(CompanionDevice.AndroidPhone, new ScreenTestSurface(TabletLongSide, TabletShortSide, TabletPixelsPerDp));
            yield return Walk("tablet", headset: false);
        }

        [UnityTest]
        public IEnumerator EveryPage_OnAnIPhone_HeldUpright()
        {
            ScanApp.LidarForTests = true;
            yield return Start(CompanionDevice.IPhone, new ScreenTestSurface(IPhoneShortSide, IPhoneLongSide, IPhonePixelsPerDp, IPhoneSafeUpright));
            yield return Walk("iphone", headset: false);
        }

        [UnityTest]
        public IEnumerator EveryPage_OnAnIPhone_HeldSideways()
        {
            ScanApp.LidarForTests = true;
            yield return Start(CompanionDevice.IPhone, new ScreenTestSurface(IPhoneLongSide, IPhoneShortSide, IPhonePixelsPerDp, IPhoneSafeSideways));
            yield return Walk("iphone-sideways", headset: false);
        }

        [UnityTest]
        public IEnumerator EveryPage_OnAQuest()
        {
            yield return Start(CompanionDevice.Quest3, null);
            yield return Walk("quest", headset: true);
            yield return WalkStates("quest");
        }

        [UnityTest]
        public IEnumerator EveryPage_OnAnAura()
        {
            yield return Start(CompanionDevice.XrealAura, null);
            yield return Walk("aura", headset: true);
            yield return WalkStates("aura");
        }

        // ---- The walk ----------------------------------------------------------------------------------------------

        /// <summary>
        /// The main page as the scan goes (ready, recording, saving), the phone's status page, consent, Settings and the
        /// Companion Account's sign-in, a tag's page while recording, after Stop (changes are sent again) and fixed, and,
        /// on a headset, placing a tag.
        /// </summary>
        private IEnumerator Walk(string device, bool headset)
        {
            ScanApp app = ScanTestScene.App();
            yield return Capture(device, "01-main-ready", app);

            app.SetPhaseForTests("Recording");
            yield return Capture(device, "02-main-recording", app);
            app.SetPhaseForTests("Finalizing");
            yield return Capture(device, "03-main-saving", app);
            app.SetPhaseForTests(null);

            if (!headset)
            {
                // The phone's own page of status rows, opened from the dock's chip.
                yield return Page(app, "Status");
                yield return Capture(device, "04-status", app);
            }

            yield return Page(app, "Consent");
            yield return Capture(device, "05-consent", app);

            yield return Page(app, "Settings");
            yield return Capture(device, "06-settings", app);

            yield return Press("Account");
            yield return Until(() => app.Page == "Account" && app.AccountPage != null && app.AccountPage.CodeText.text.Length > 0, 5f, "the sign-in code");
            yield return Capture(device, "07-account-sign-in", app);
            yield return Press(AccountPage.CancelName);

            // A tag placed by hand while a scan records, a little ahead of the viewer.
            app.SetPhaseForTests("Recording");
            app.Pinner.Book.Recording = true;
            Transform head = CompanionRig.Instance.Head;
            string tag = app.Pinner.AddManualTag("chair", head.position + head.forward * 1.2f + Vector3.down * 0.3f, Vector3.up);
            Assert.IsNotNull(tag, "the tag book took the tag");
            yield return TagPage(app, tag);
            yield return Capture(device, "08-tag-while-recording", app);

            // The pages the sheet opens: the type's groups and one group's types, a field to add, a number, the colours, a
            // day, and a new field's kind.
            yield return TagSubPage(app, tag, "TagType");
            yield return Capture(device, "08a-tag-type", app);
            yield return TagSubPage(app, tag, "TagType", "Furniture");
            yield return Capture(device, "08a2-tag-type-furniture", app);
            yield return TagSubPage(app, tag, "TagAdd");
            yield return Capture(device, "08b-tag-add-field", app);
            yield return TagSubPage(app, tag, "TagField", "massG");
            yield return Capture(device, "08c-tag-weight", app);
            yield return TagSubPage(app, tag, "TagField", "colors");
            yield return Capture(device, "08d-tag-colour", app);
            yield return TagSubPage(app, tag, "TagField", "acquiredAt");
            yield return Capture(device, "08e-tag-acquired", app);
            yield return TagSubPage(app, tag, "TagNewType", "Serial number");
            yield return Capture(device, "08f-tag-new-field", app);

            // A tag a person has filled in: a name, colours, a size, more of Memory's fields, and two of their own.
            var facts = new ObjectFacts();
            facts.SetTextOf("name", "Grandma's chair");
            facts.SetWordsOf("colors", new[] { "brown", "beige" });
            facts.SetNumberOf("lengthMm", 620);
            facts.SetNumberOf("widthMm", 580);
            facts.SetNumberOf("heightMm", 940);
            facts.SetTextOf("brand", "Ercol");
            facts.SetTextOf("condition", "good");
            facts.SetNumberOf("purchasePrice", 120);
            facts.SetTextOf("currency", "GBP");
            facts.SetTextOf("acquiredAt", "2019-06-02");
            Assert.IsTrue(app.Pinner.SetFacts(tag, facts, "name", "colors", "lengthMm", "widthMm", "heightMm", "brand", "condition", "purchasePrice",
                                              "currency", "acquiredAt"));
            Assert.IsTrue(app.Pinner.SetField(tag, "Reupholstered", FieldType.Boolean, true));
            Assert.IsTrue(app.Pinner.SetField(tag, "Serial number", FieldType.Text, "EC-4410"));
            yield return TagPage(app, tag);
            yield return Capture(device, "08g-tag-filled-in", app);
            // Its colours page: the chosen ones lit, a tick on their swatches.
            yield return TagSubPage(app, tag, "TagField", "colors");
            yield return Capture(device, "08h-tag-colours-chosen", app);

            // Stop: the scan was uploaded, and a change to its tags is sent again (TagBook.Resavable).
            app.SetPhaseForTests(null);
            app.Pinner.Book.Recording = false;
            app.Pinner.Book.Resavable = true;
            yield return TagPage(app, tag);
            yield return Capture(device, "09-tag-after-stop", app);

            // A withdrawn scan, or one kept only on the device: its tags are fixed.
            app.Pinner.Book.Resavable = false;
            yield return TagPage(app, tag);
            yield return Capture(device, "10-tag-fixed", app);

            if (headset)
            {
                // Placing a tag with a ray, while a scan records.
                app.SetPhaseForTests("Recording");
                yield return Page(app, "Placing");
                yield return Capture(device, "11-placing-a-tag", app);
                app.SetPhaseForTests(null);
            }
        }

        /// <summary>
        /// The states the walk above does not pass through (G-1), on the headsets: the main page while a scan opens, waits
        /// for the camera's prompt or is withdrawn, and with Withdraw armed; what became of the last scan (the upload's steps,
        /// SAVED, NOT FINALIZED, SAVING again, NOT SAVED); the tag sheet's other editors and Delete armed; Settings on
        /// /detect and with no server, and Start then; each way a sign-in ends, with the Scan server the Companion Account
        /// gives; and the server offline. Each is set with a test hook, so nothing is sent, and the badge each shows is
        /// checked as it is pictured. Run after <see cref="Walk"/>, which leaves the scan idle with a tag on the page.
        /// </summary>
        private IEnumerator WalkStates(string device)
        {
            ScanApp app = ScanTestScene.App();
            app.SetPhaseForTests(null);
            yield return Page(app, "Main");

            // A scan opening its session, waiting for the camera's prompt, and being withdrawn.
            app.SetPhaseForTests("Opening");
            yield return Badge(app, "CONNECTING");
            yield return Capture(device, "12-main-connecting", app);
            app.SetPhaseForTests("Preparing");
            app.Capture.AwaitingCameraForTests(true);
            yield return Badge(app, "WAITING");
            yield return Capture(device, "13-main-waiting-for-the-camera", app);
            app.Capture.AwaitingCameraForTests(false);
            app.SetPhaseForTests("Withdrawing");
            yield return Badge(app, "WITHDRAWING");
            yield return Capture(device, "14-main-withdrawing", app);
            app.SetPhaseForTests(null);

            // Withdraw's first press. No scan ran, so the button is greyed: its handler runs, as ScanNoticeTests run it.
            yield return Page(app, device == "aura" ? "Status" : "Main");
            ScanTestScene.FindButton("Withdraw").onClick.Invoke();
            Assert.IsTrue(app.WithdrawArmedForTests, "the first press arms Withdraw");
            yield return Capture(device, "15-main-withdraw-armed", app);
            // Another page puts it back.
            yield return Page(app, "Main");

            // What became of the last scan (G-4): the upload's steps, then each way it ended.
            string glb = device + "-scan-20261205-120000.glb";
            yield return Upload(app, DetectionPinner.ExportStep.Waiting);
            yield return Capture(device, "16-main-upload-waiting-for-tags", app);
            yield return Upload(app, DetectionPinner.ExportStep.Building);
            yield return Capture(device, "17-main-upload-building", app);
            yield return Upload(app, DetectionPinner.ExportStep.Uploading, "uploading " + glb);
            yield return Capture(device, "18-main-upload-uploading", app);
            yield return Upload(app, DetectionPinner.ExportStep.Uploaded, "uploaded", glb);
            yield return Badge(app, "SAVED");
            yield return Capture(device, "19-main-saved", app);
            app.Capture.FinalizeFailedForTests(true);
            yield return Badge(app, "NOT FINALIZED");
            yield return Capture(device, "20-main-not-finalized", app);
            app.Capture.FinalizeFailedForTests(false);
            app.Capture.ResavingForTests(true);
            yield return Badge(app, "SAVING");
            yield return Capture(device, "21-main-saving-again", app);
            app.Capture.ResavingForTests(false);
            yield return Upload(app, DetectionPinner.ExportStep.Failed, "upload failed: HTTP 500");
            yield return Badge(app, "NOT SAVED");
            yield return Capture(device, "22-main-not-saved", app);
            yield return Upload(app, DetectionPinner.ExportStep.None);

            // The tag sheet's other editors (a choice, a text, the size and one of its sides, a whole number) and Delete's
            // first press, on a tag placed while a scan records.
            app.SetPhaseForTests("Recording");
            app.Pinner.Book.Recording = true;
            Transform head = CompanionRig.Instance.Head;
            string tag = app.Pinner.AddManualTag("table", head.position + head.forward * 1.4f + head.right * 0.6f + Vector3.down * 0.4f, Vector3.up);
            Assert.IsNotNull(tag, "the tag book took the tag");
            yield return TagSubPage(app, tag, "TagField", "condition");
            yield return Capture(device, "23-tag-condition", app);
            yield return TagSubPage(app, tag, "TagField", "brand");
            yield return Capture(device, "24-tag-brand", app);
            yield return TagSubPage(app, tag, "TagField", "size");
            yield return Capture(device, "25-tag-size", app);
            yield return TagSubPage(app, tag, "TagField", "lengthMm");
            yield return Capture(device, "26-tag-length", app);
            yield return TagSubPage(app, tag, "TagField", "quantity");
            yield return Capture(device, "27-tag-quantity", app);
            yield return TagPage(app, tag);
            ScanTestScene.FindButton("Delete").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Tap again", ScanTestScene.FindButton("Delete").GetComponent<IconButton>().Label.text, "the first press arms Delete");
            yield return Capture(device, "28-tag-delete-armed", app);
            yield return TagPage(app, tag);
            app.Pinner.Book.Recording = false;
            app.SetPhaseForTests(null);

            // Settings with Tagging on /detect: Detection address and Clear beside the switch.
            yield return Page(app, "Settings");
            yield return Press("Backend");
            Assert.IsNotNull(ScanTestScene.FindButton("EditDetection"), "on /detect, Detection address shows");
            yield return Capture(device, "29-settings-detect", app);
            yield return Press("Backend");

            // No Scan server: none typed, and none from the environment or the build. Start then says where one comes from.
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return Press("ResetServer");
            yield return Press("ResetServer");
            StringAssert.Contains("Scan server: not set", app.Panel.Body.text);
            yield return Capture(device, "30-settings-no-server", app);
            yield return Page(app, "Main");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            StringAssert.Contains(ScanApp.NoServerNotice, app.Status.Notice);
            yield return Capture(device, "31-main-start-without-a-server", app);
            yield return Page(app, "Settings");
            yield return Type(app, "EditServer", ScanTestScene.TestServer);

            // Each way a sign-in ends. The person picks the Scan server on the Portal's page, and the Portal lists it.
            FakePortal portal = ScanTestScene.Portal;
            portal.PickedMemory = PortalWithScanServers.Device;
            ScanTestScene.ScanServers.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
            yield return Press("Account");
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 5f, "a code");
            portal.Deny();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.Denied, 5f, "the code declined");
            yield return Capture(device, "32-account-declined", app);
            app.Account.SignIn.Begin();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 5f, "a new code");
            portal.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the sign-in");
            yield return Capture(device, "33-account-signed-in", app);
            yield return Until(() => app.ScanServerFromAccountForTests, 5f, "the account's Scan server");
            yield return Page(app, "Settings");
            StringAssert.Contains("From: your Companion Account (Scan Hub)", app.Panel.Body.text);
            yield return Capture(device, "34-settings-from-the-account", app);
            yield return Type(app, "EditServer", "https://other.example.org:5173");
            StringAssert.Contains(ScanApp.TypedAddressKeptNotice, app.Panel.Body.text);
            yield return Capture(device, "35-settings-typed-address-kept", app);
            yield return Press("Account");
            yield return Press(AccountPage.SignOutName);
            Assert.AreEqual(DeviceSignInState.Idle, app.Account.SignIn.State);
            yield return Capture(device, "36-account-signed-out", app);
            portal.CodeExpiresIn = 1;
            app.Account.SignIn.Begin();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.Expired, 5f, "the code running out");
            yield return Capture(device, "37-account-code-ran-out", app);
            portal.CodeExpiresIn = 300;
            portal.Enqueue(PortalSignIn.CodePath, FakePortal.NoAnswer());
            app.Account.SignIn.Begin();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.Failed, 5f, "no answer from the Portal");
            yield return Capture(device, "38-account-no-portal", app);
            yield return Press(AccountPage.CancelName);

            // The Scan server out of reach: OFFLINE, and Settings says why.
            app.HealthForTests.Apply(ApiResult.Refused("connection refused"), 0);
            yield return Page(app, "Main");
            yield return Badge(app, "OFFLINE");
            yield return Capture(device, "39-main-offline", app);
            yield return Page(app, "Settings");
            StringAssert.Contains("Connection: not reachable", app.Panel.Body.text);
            yield return Capture(device, "40-settings-offline", app);
        }

        /// Refreshes the panel and checks the badge in its title band.
        private static IEnumerator Badge(ScanApp app, string badge)
        {
            app.NoticeForTests("");
            yield return null;
            Assert.AreEqual(badge, app.Status.Badge, "the badge");
        }

        /// Sets the last scan's export step, as its upload goes (DetectionPinner.ExportForTests), and refreshes the panel.
        private static IEnumerator Upload(ScanApp app, DetectionPinner.ExportStep step, string status = null, string uploadedFile = null)
        {
            app.Pinner.ExportForTests(step, status, uploadedFile);
            app.NoticeForTests("");
            yield return null;
        }

        /// Types <paramref name="text"/> with the system keyboard's stand-in, from the button that opens it.
        private static IEnumerator Type(ScanApp app, string button, string text)
        {
            app.KeyboardStandInForTests = true;
            yield return Press(button);
            app.TypeForTests(text);
            app.KeyboardStandInForTests = false;
            yield return null;
        }

        private static IEnumerator Page(ScanApp app, string page)
        {
            app.ShowForTests(page);
            // ShowForTests leaves the page as built; a notice refreshes it from the scan's state.
            app.NoticeForTests("");
            yield return null;
        }

        private static IEnumerator TagPage(ScanApp app, string key)
        {
            app.ShowTagForTests(key);
            app.NoticeForTests("");
            yield return null;
        }

        private static IEnumerator TagSubPage(ScanApp app, string key, string page, string field = null)
        {
            app.ShowTagPageForTests(key, page, field);
            app.NoticeForTests("");
            yield return null;
        }

        // ---- Pictures ----------------------------------------------------------------------------------------------

        private IEnumerator Start(CompanionDevice device, ScreenTestSurface surface)
        {
            _surface = surface;
            if (surface != null) WorldUi.ScreenForTests = surface;
            yield return ScanTestScene.Load(device, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            Camera camera = CompanionRig.Instance.Camera;
            if (surface != null && camera.targetTexture != surface.Texture) camera.targetTexture = surface.Texture;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = PanelPictures.Background;
            yield return null;
        }

        private IEnumerator Capture(string device, string name, ScanApp app)
        {
            // Buttons fade in over 60 ms after a page is built: let them settle.
            yield return new WaitForSecondsRealtime(0.3f);
            Canvas.ForceUpdateCanvases();
            Texture2D picture;
            if (_surface != null)
            {
                CompanionRig.Instance.Camera.Render();
                picture = PanelPictures.Read(_surface.Texture);
            }
            else
            {
                picture = PanelPictures.RenderPanel(app.Panel.Canvas, CompanionRig.Instance.Head.position);
            }
            string path = PanelPictures.Keep(DirectoryVariable, device, name, picture);
            if (path != null) _written.Add(path);
        }

        // ---- Helpers -----------------------------------------------------------------------------------------------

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

        private static IEnumerator Press(string name)
        {
            Button button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, name + " is not on the panel");
            Assert.IsTrue(button.IsInteractable(), name + " is not interactable");
            button.onClick.Invoke();
            yield return null;
            yield return null;
        }
    }
}
