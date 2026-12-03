using System;
using System.Collections;
using System.Collections.Generic;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// Pictures of every page of Scan's panel, for a development contact sheet (tools/contact-sheet.ps1): on a phone held
    /// upright and sideways and on a tablet, through core's screen test surface (<see cref="WorldUi.ScreenForTests"/>), and
    /// on a Quest 3 and an XREAL Aura, seen from the viewer's eye (<see cref="PanelPictures"/>). The scan's states are shown
    /// with <see cref="ScanApp.SetPhaseForTests"/>, so no scan starts and nothing is sent; the sign-in is the in-memory
    /// FakeSignInServer, and the tag is one placed by hand. They are written as PNGs under <c>SCAN_SCREENSHOT_DIR</c>
    /// (a folder per device) when it is set; either way each picture must show the page (it is not one colour).
    /// </summary>
    public class ScanScreenshotTests
    {
        private const string DirectoryVariable = "SCAN_SCREENSHOT_DIR";

        /// <summary>
        /// The tablet's screen: a Galaxy Tab S9 Ultra's 2960 x 1848 pixels, held sideways. Its density is assumed (2 pixels
        /// per dp, 1480 x 924 dp), not read from the device: the layout follows dp, so another density scales the panel.
        /// </summary>
        private const int TabletLongSide = 2960, TabletShortSide = 1848;
        private const float TabletPixelsPerDp = 2f;

        private ScreenTestSurface _surface;
        private readonly List<string> _written = new List<string>();

        [TearDown]
        public void TearDown()
        {
            ScanTestScene.Unload();
            WorldUi.ScreenForTests = null;
            _surface?.Release();
            _surface = null;
            if (_written.Count > 0) Debug.Log("[ScanScreenshots] wrote " + _written.Count + " pictures:\n" + string.Join("\n", _written));
            _written.Clear();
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
        public IEnumerator EveryPage_OnAQuest()
        {
            yield return Start(CompanionDevice.Quest3, null);
            yield return Walk("quest", headset: true);
        }

        [UnityTest]
        public IEnumerator EveryPage_OnAnAura()
        {
            yield return Start(CompanionDevice.XrealAura, null);
            yield return Walk("aura", headset: true);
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
