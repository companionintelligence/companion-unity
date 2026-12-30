using System.Collections;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.XR.ARFoundation;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The consent page Start scan opens, in the scan app's own scene, in each device's own words. Until version 3 an iPhone
    /// was asked about "the headset", Space Setup and the headset's depth sensing, and a Quest 3 was told its depth images
    /// were not sent (review of the iOS clients, 2026-12-02). Version 4 tells an iPhone of its temperature, and one with
    /// LiDAR of its depth images and room mesh. On /detect the words name the detection service too. No scan starts:
    /// without a yes to these words Start only opens the page, and nothing presses Allow, so nothing is sent. Like the other
    /// scene tests it runs on the input test fixture's own devices. The room mesh's manager is there with LiDAR only, and on
    /// an iPhone it meshes only while a scan records. The iPhone's tests, with LiDAR and without (ScanApp.LidarForTests),
    /// are in the iPhone category, which tools/gate.sh runs.
    /// </summary>
    public class ScanConsentPageTests : InputTestFixture
    {
        private const string Key = "Companion.Scan.Consent";

        public override void TearDown()
        {
            ScanTestScene.Unload();
            ScanApp.LidarForTests = null;
            base.TearDown();
        }

        [UnityTest]
        [Category("iPhone")]
        public IEnumerator OnAnIPhone_AYesToVersion3_IsAskedAgain_AboutThePhone()
        {
            // An iPhone without LiDAR, whatever the AR runtime the tests run on measures (ArSensing).
            ScanApp.LidarForTests = false;
            yield return ScanTestScene.Load(CompanionDevice.IPhone, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            Assert.IsNotNull(app.Dock, "an iPhone docks the panel to its screen");
            // The address as typed is the one the app keeps the yes for (the page's "Server:" line below shows it).
            string server = ScanTestScene.TestServer;
            // A yes to version 3's words for this very server, as an iPhone that was told it sends no temperature keeps it.
            ScanTestScene.Settings.SetString(Key, "granted|2026-12-02T18:00:00.0000000Z|3|" + server);

            LogAssert.Expect(LogType.Log, "[scan] asking for consent: version 4 of the words, for ios");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;

            Assert.AreEqual("Consent", app.Page, "a yes to version 3's words is asked again");
            Assert.IsTrue(app.Panel.CardVisible, "the page fills the screen while it is open");
            Assert.AreEqual(app.Panel.Style.BodySize, app.Panel.Body.resizeTextMaxSize,
                            "the words at the body size (a size smaller until GAP-09), smaller only where a short screen needs it");
            Assert.AreEqual("Send camera frames and the room?", app.Panel.Title.text);
            string body = app.Panel.Body.text;
            StringAssert.Contains("where the phone was", body);
            StringAssert.Contains("The room's layout is the flat surfaces the phone finds: floor, walls and tables.", body);
            StringAssert.Contains("No depth images are sent.", body);
            StringAssert.Contains("the model, software versions, battery and temperature", body, "an iPhone sends its thermal state now");
            StringAssert.Contains("Server: " + server, body);
            // Nothing of a headset's, and nothing of a LiDAR scanner's.
            foreach (string notSent in new[] { "headset", "Space Setup", "room mesh", "LiDAR" })
            {
                StringAssert.DoesNotContain(notSent, body, "an iPhone's words");
            }
            Assert.IsNotNull(ScanTestScene.FindButton("Allow"));
            Assert.IsNotNull(ScanTestScene.FindButton("Decline"));
            StringAssert.StartsWith("granted|", ScanTestScene.Settings.GetString(Key), "opening the page answers nothing");
            Assert.IsNull(CompanionRig.Instance.GetComponentInChildren<ARMeshManager>(true), "no room mesh without LiDAR");
        }

        [UnityTest]
        [Category("iPhone")]
        public IEnumerator OnAnIPhoneWithLidar_TheWordsSayItsDepthImagesAndRoomMeshGo()
        {
            // As the AR runtime of an iPhone with LiDAR says (ArSensing): scene depth and meshing.
            ScanApp.LidarForTests = true;
            yield return ScanTestScene.Load(CompanionDevice.IPhone, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();

            LogAssert.Expect(LogType.Log, "[scan] asking for consent: version 4 of the words, for ios");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;

            Assert.AreEqual("Consent", app.Page, "no yes yet");
            string body = app.Panel.Body.text;
            StringAssert.Contains("where the phone was", body);
            StringAssert.Contains("the flat surfaces the phone finds (floor, walls and tables) and the room mesh its LiDAR scanner builds", body);
            StringAssert.Contains("Depth images from the phone's LiDAR scanner go with the photos.", body);
            StringAssert.Contains("battery and temperature", body);
            StringAssert.DoesNotContain("No depth images are sent.", body);
            StringAssert.DoesNotContain("headset", body);
            ARMeshManager meshes = CompanionRig.Instance.GetComponentInChildren<ARMeshManager>(true);
            Assert.IsNotNull(meshes, "the room mesh the words name has its manager");
            Assert.IsFalse(meshes.enabled, "and it meshes nothing until a scan records");
        }

        [UnityTest]
        [Category("iPhone")]
        public IEnumerator OnAnIPhoneWithLidar_TheRoomMeshIsBuiltOnlyWhileAScanRecords()
        {
            // ARKit's scene reconstruction ran from launch to quit (review of the iOS clients, 2026-12-02): CPU, memory and
            // heat for a mesh only a scan uses. The Editor has no meshing subsystem, so its manager turns itself off again
            // at once: the log says what the app asked of it.
            ScanApp.LidarForTests = true;
            yield return ScanTestScene.Load(CompanionDevice.IPhone, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            ARMeshManager meshes = CompanionRig.Instance.GetComponentInChildren<ARMeshManager>(true);
            Assert.IsNotNull(meshes);
            Assert.IsFalse(meshes.enabled, "nothing is meshed before a scan records");

            // The panel as a scan records, without starting one: nothing is sent.
            LogAssert.Expect(LogType.Log, "[scan] building the room mesh: a scan records");
            app.SetPhaseForTests("Recording");
            yield return null;

            LogAssert.Expect(LogType.Log, "[scan] no longer building the room mesh: the scan stopped");
            app.SetPhaseForTests(null);
            yield return null;
            Assert.IsFalse(meshes.enabled, "nothing is meshed once it stops");
        }

        [UnityTest]
        public IEnumerator OnAQuest3_TheWordsSayItsDepthImagesGoWithThePhotos()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();

            LogAssert.Expect(LogType.Log, "[scan] asking for consent: version 4 of the words, for quest3");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;

            Assert.AreEqual("Consent", app.Page, "no yes yet");
            string body = app.Panel.Body.text;
            StringAssert.Contains("where the headset was", body);
            StringAssert.Contains("Space Setup's walls, floor and furniture, and the headset's room mesh", body);
            StringAssert.Contains("Depth images from the headset's depth sensing go with the photos.", body);
            StringAssert.DoesNotContain("not sent", body, "version 2 said the depth images were not sent");
            StringAssert.Contains("battery and temperature", body);
        }

        /// The words a person agrees to, and a tag's sheet, are in the panel's body size (9 mm on the hand panel) and wrap
        /// at it: they were a size smaller until 2026-12-05 (GAP-09). Both still fit the hand panel.
        [UnityTest]
        public IEnumerator OnAQuest3_TheConsentPage_AndATagsSheet_AreInTheBodySize()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            int body = app.Panel.Style.BodySize;

            LogAssert.Expect(LogType.Log, "[scan] asking for consent: version 4 of the words, for quest3");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Consent", app.Page);
            Assert.AreEqual(body, app.Panel.Body.fontSize, "the consent words in the body size, not a size smaller");
            Assert.IsFalse(app.Panel.Body.resizeTextForBestFit, "and never shrunk on a headset: they wrap");
            ScanTestScene.AssertAllShown(app.Panel.Body);

            // A tag of the person's own, as one is added while a scan records; the sheet opens as a selected pin opens it.
            app.Pinner.Book.Recording = true;
            string tag = app.Pinner.AddManualTag("chair", CompanionRig.Instance.Head.position + new Vector3(0f, -0.3f, 1f), Vector3.up);
            Assert.IsNotNull(tag, "the tag book took the tag");
            app.ShowTagForTests(tag);
            yield return null;
            Assert.AreEqual("Tag", app.Page);
            Assert.AreEqual(body, app.Panel.Body.fontSize, "a tag's sheet in the body size too");
            ScanTestScene.AssertAllShown(app.Panel.Body);
        }

        /// On /detect the photos also go to the detection service, which a yes kept for the Scan server never named
        /// (review of #44, 2026-12-02): Start asks every time, in words that say so, and the page names the service under
        /// the Scan server. Tagging is switched in Settings, as a person does.
        [UnityTest]
        public IEnumerator OnDetect_StartAsksEveryTime_AndThePageNamesTheDetectionService()
        {
            const string detection = "https://detect.example.org:8010";
            // The test's own settings alone: no address from this machine's environment.
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer,
                                            settings => settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Detection), detection));
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            // A yes to these words for this server, as a scan on /infer keeps it.
            string kept = "granted|2026-12-02T18:00:00.0000000Z|" + ScanConsent.CopyVersion + "|" + ScanTestScene.TestServer;
            ScanTestScene.Settings.SetString(Key, kept);

            ScanTestScene.FindButton("Settings").onClick.Invoke();
            ScanTestScene.FindButton("Backend").onClick.Invoke();
            ScanTestScene.FindButton("Back").onClick.Invoke();
            yield return null;

            LogAssert.Expect(LogType.Log, "[scan] asking for consent: version 4+detect of the words, for quest3");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;

            Assert.AreEqual("Consent", app.Page, "the yes kept for the Scan server does not cover the detection service");
            string body = app.Panel.Body.text;
            StringAssert.Contains("Photos also go to the detection service below", body);
            StringAssert.DoesNotContain("It all goes only to your Scan server", body);
            StringAssert.Contains("Server: " + ScanTestScene.TestServer, body);
            StringAssert.Contains("Detection: " + detection, body);
            // The hand panel keeps its text size, the full body size since 2026-12-05: the longer page must still fit it.
            Assert.AreEqual(app.Panel.Style.BodySize, app.Panel.Body.fontSize);
            ScanTestScene.AssertAllShown(app.Panel.Body);
            Assert.AreEqual(kept, ScanTestScene.Settings.GetString(Key), "opening the page answers nothing");
        }

        /// The yes a scan started with covers where its photos went then, so Tagging changes only between scans: switched
        /// to /detect mid-scan, the photos went to the detection service under a yes to words that name the Scan server
        /// alone (review of #44, 2026-12-02). The panel is shown recording (SetPhaseForTests), so no scan starts.
        [UnityTest]
        public IEnumerator WhileAScanRuns_TaggingStaysAsItIs()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.SetPhaseForTests("Recording");
            ScanTestScene.FindButton("Settings").onClick.Invoke();
            ScanTestScene.FindButton("Backend").onClick.Invoke();
            yield return null;

            Assert.AreEqual(DetectionPinner.Backend.Infer, app.Pinner.backend, "still /infer");
            StringAssert.Contains("stop the scan before changing the tagging service", app.Panel.Body.text);
            var backend = ScanTestScene.FindButton("Backend");
            Assert.IsFalse(backend.IsInteractable());
            Assert.AreEqual("Use external", backend.GetComponent<IconButton>().Label.text);
            Assert.AreEqual("Scan server", app.Panel.Content.Find("Settings rows/Object tags/Value").GetComponent<UnityEngine.UI.Text>().text);

            app.SetPhaseForTests(null);
            ScanTestScene.FindButton("Backend").onClick.Invoke();
            Assert.AreEqual(DetectionPinner.Backend.Detect, app.Pinner.backend, "once the scan has stopped, it switches");
        }
    }
}
