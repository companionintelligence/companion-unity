using System.Collections;
using Companion.Core.Devices;
using Companion.Core.XR;
using Companion.Perception;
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
        public IEnumerator HeadsetsKeepFinishInTheStartTargetAndShowSavingBeforeAReceipt(
            [Values(CompanionDevice.Quest3, CompanionDevice.XrealAura, CompanionDevice.Pico4Pro)] CompanionDevice device)
        {
            yield return ScanTestScene.Load(device, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            var start = (RectTransform)ScanTestScene.FindButton("Start").transform;
            var add = (RectTransform)ScanTestScene.FindButton("AddTag").transform;
            Assert.Greater(start.rect.width, add.rect.width);
            app.SetPhaseForTests("Recording");
            var stop = ScanTestScene.FindButton("Stop");
            Assert.IsTrue(stop.interactable);
            Assert.AreEqual("Stop & save", stop.GetComponent<Companion.Core.UI.IconButton>().Label.text);
            var finish = (RectTransform)stop.transform;
            Assert.AreEqual(start.anchorMin, finish.anchorMin);
            Assert.AreEqual(start.anchorMax, finish.anchorMax);
            Assert.AreEqual(start.sizeDelta, finish.sizeDelta);
            app.SetPhaseForTests("Finalizing");
            Assert.IsNull(ScanTestScene.FindButton("Stop"));
            Assert.IsFalse(ScanTestScene.FindButton("Start").interactable);
            Assert.AreEqual("SAVING", app.Status.Badge);
            Assert.AreEqual(StatusTone.Busy, app.Status.Tone(ScanStatusView.Upload));
            StringAssert.Contains(device == CompanionDevice.Pico4Pro ? "this headset" : "Saving scan",
                                  app.Status.Value(ScanStatusView.Upload));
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

        /// The last scan's states after Stop, in the badge and the upload row, staged through the capture's and the
        /// pinner's test hooks (G-4), so nothing is built or sent: the upload's steps, SAVED, NOT SAVED, NOT FINALIZED
        /// (which comes before SAVED: the model is there, the session does not name it), and SAVING while a changed scan
        /// is sent again, when Start waits.
        [UnityTest]
        public IEnumerator AfterStop_TheBadgeAndUploadRow_SayWhatBecameOfTheScan()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            const string glb = "quest-scan-20261205-120000.glb";

            Stage(app, DetectionPinner.ExportStep.Waiting);
            Assert.AreEqual("waiting for the last tags…", app.Status.Value(ScanStatusView.Upload));
            Stage(app, DetectionPinner.ExportStep.Building);
            Assert.AreEqual("Building the 3D model…", app.Status.Value(ScanStatusView.Upload));
            Stage(app, DetectionPinner.ExportStep.Uploading, "uploading " + glb);
            Assert.AreEqual("Sending the 3D model…", app.Status.Value(ScanStatusView.Upload));
            Assert.AreEqual(StatusTone.Busy, app.Status.Tone(ScanStatusView.Upload));

            Stage(app, DetectionPinner.ExportStep.Uploaded, "uploaded", glb);
            Assert.AreEqual("SAVED", app.Status.Badge);
            Assert.AreEqual(StatusTone.Ok, app.Status.BadgeTone);
            Assert.AreEqual("Saved on the Scan server", app.Status.Value(ScanStatusView.Upload));
            app.SetPhaseForTests("Finalizing");
            Assert.AreEqual("SAVING", app.Status.Badge);
            Assert.AreEqual("Sent. Waiting for the server…", app.Status.Value(ScanStatusView.Upload));
            Assert.AreEqual(StatusTone.Busy, app.Status.Tone(ScanStatusView.Upload));
            app.SetPhaseForTests(null);

            app.Capture.FinalizeFailedForTests(true);
            Assert.AreEqual("NOT FINALIZED", app.Status.Badge, "the model is there, but the session does not name it");
            Assert.AreEqual(StatusTone.Bad, app.Status.BadgeTone);
            Assert.AreEqual("uploaded, but not finalized", app.Status.Value(ScanStatusView.Upload), "one short line; the message says why");
            app.Capture.FinalizeFailedForTests(false);
            Assert.AreEqual("SAVED", app.Status.Badge);

            app.Capture.ResavingForTests(true);
            Assert.AreEqual("SAVING", app.Status.Badge, "a changed scan is being sent again");
            Button start = ScanTestScene.FindButton("Start");
            Assert.IsFalse(start.interactable, "a new scan waits for it");
            Assert.AreEqual("Saving…", start.GetComponent<Companion.Core.UI.IconButton>().Label.text);
            app.Capture.ResavingForTests(false);
            Assert.AreEqual("SAVED", app.Status.Badge);

            Stage(app, DetectionPinner.ExportStep.Failed, "upload failed: HTTP 500");
            Assert.AreEqual("NOT SAVED", app.Status.Badge);
            Assert.AreEqual(StatusTone.Bad, app.Status.BadgeTone);
            Assert.AreEqual("upload failed: HTTP 500", app.Status.Value(ScanStatusView.Upload));
        }

        /// Sets the last scan's export step and refreshes the panel now (the pinner's changes reach it within 0.1 s).
        private static void Stage(ScanApp app, DetectionPinner.ExportStep step, string status = null, string uploadedFile = null)
        {
            app.Pinner.ExportForTests(step, status, uploadedFile);
            app.SetPhaseForTests(null);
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
