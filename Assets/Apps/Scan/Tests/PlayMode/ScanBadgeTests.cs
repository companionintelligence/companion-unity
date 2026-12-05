using System.Collections;
using Companion.Core.Devices;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The status badge in the title band of Scan's panel follows the scan on the pages other than the main page: a tag's
    /// pages, the Companion Account's page, and placing a tag. Until 2026-12-05 only the main, Status and Settings pages
    /// refreshed it, so on the others its clock stood still while the scan recorded, and a tag's page still read
    /// "● REC 00:00" after Stop (the UI audit's screenshots, ScanScreenshotTests' 09-tag-after-stop). The scan's states
    /// are shown with <see cref="ScanApp.SetPhaseForTests"/>, so no scan starts and nothing is sent. Like the other scene
    /// tests it runs on the input test fixture's own devices, so the Editor's input state is left as it was.
    /// </summary>
    public class ScanBadgeTests : InputTestFixture
    {
        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator OnATagsPages_TheClockGoesOn_AndStopEndsRec(
            [Values("Tag", "TagType", "TagField", "TagAdd", "TagNewType")] string page)
        {
            yield return ScanTestScene.Load(CompanionDevice.AndroidPhone, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.SetPhaseForTests("Recording");
            app.Pinner.Book.Recording = true;
            Transform head = CompanionRig.Instance.Head;
            string tag = app.Pinner.AddManualTag("chair", head.position + head.forward * 1.2f, Vector3.up);
            Assert.IsNotNull(tag, "the tag book took the tag");
            ScanTestScene.ShowPage(app, page, tag);
            yield return null;
            Assert.AreEqual(page, app.Page);

            yield return ClockGoesOn(app);

            // Stop: the badge says the scan is being saved, then what became of it.
            app.SetPhaseForTests("Finalizing");
            Assert.AreEqual("SAVING", app.Status.Badge);
            app.SetPhaseForTests(null);
            app.Pinner.Book.Recording = false;
            Assert.AreEqual("READY", app.Status.Badge, "no longer REC after Stop");
            Assert.AreEqual(page, app.Page, "the page stays open");
        }

        [UnityTest]
        public IEnumerator OnTheAccountPage_TheClockGoesOn_AndStopEndsRec()
        {
            // A headset opens this page by itself when the Scan server asks for a sign-in while recording
            // (ScanAccountPageTests); here it is opened from Settings.
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.SetPhaseForTests("Recording");
            app.ShowForTests("Settings");
            yield return null;
            Button account = ScanTestScene.FindButton("Account");
            Assert.IsNotNull(account, "Settings shows the Companion Account");
            account.onClick.Invoke();
            yield return null;
            Assert.AreEqual("Account", app.Page);

            yield return ClockGoesOn(app);

            app.SetPhaseForTests(null);
            Assert.AreEqual("READY", app.Status.Badge, "no longer REC after Stop");
            Assert.AreEqual("Account", app.Page, "the page stays open");
        }

        [UnityTest]
        public IEnumerator WhilePlacingATag_OnAHeadset_TheClockGoesOn()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.SetPhaseForTests("Recording");
            app.ShowForTests("Placing");
            yield return null;
            Assert.AreEqual("Placing", app.Page);

            yield return ClockGoesOn(app);
        }

        /// The badge reads REC, and its clock moves on while the page stays open (the panel refreshes twice a second).
        private static IEnumerator ClockGoesOn(ScanApp app)
        {
            string first = app.Status.Badge;
            StringAssert.StartsWith("● REC ", first, "the scan records");
            float deadline = Time.realtimeSinceStartup + 5f;
            while (app.Status.Badge == first && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.AreNotEqual(first, app.Status.Badge, "the clock stood still on the " + app.Page + " page");
            StringAssert.StartsWith("● REC ", app.Status.Badge, "the scan records");
        }
    }
}
