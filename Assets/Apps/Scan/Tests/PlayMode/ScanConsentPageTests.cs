using System.Collections;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The consent page Start scan opens, in the scan app's own scene, in each device's own words. Until version 3 an iPhone
    /// was asked about "the headset", Space Setup and the headset's depth sensing, and a Quest 3 was told its depth images
    /// were not sent (review of the iOS clients, 2026-12-02). No scan starts: without a yes to these words Start only opens
    /// the page, and nothing presses Allow, so nothing is sent. Like the other scene tests it runs on the input test
    /// fixture's own devices.
    /// </summary>
    public class ScanConsentPageTests : InputTestFixture
    {
        private const string Key = "Companion.Scan.Consent";

        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator OnAnIPhone_AYesToVersion2_IsAskedAgain_AboutThePhone()
        {
            yield return ScanTestScene.Load(CompanionDevice.IPhone, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            Assert.IsNotNull(app.Dock, "an iPhone docks the panel to its screen");
            // The address as typed is the one the app keeps the yes for (the page's "Server:" line below shows it).
            string server = ScanTestScene.TestServer;
            // A yes to version 2's words for this very server, as an iPhone that ran the build of 2026-12-02 keeps it.
            ScanTestScene.Settings.SetString(Key, "granted|2026-12-02T18:00:00.0000000Z|2|" + server);

            LogAssert.Expect(LogType.Log, "[scan] asking for consent: version 3 of the words, for ios");
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;

            Assert.AreEqual("Consent", app.Page, "a yes to version 2's words is asked again");
            Assert.IsTrue(app.Panel.CardVisible, "the page fills the screen while it is open");
            Assert.AreEqual("Send camera frames and the room?", app.Panel.Title.text);
            string body = app.Panel.Body.text;
            StringAssert.Contains("where the phone was", body);
            StringAssert.Contains("The room's layout is the flat surfaces the phone finds: floor, walls and tables.", body);
            StringAssert.Contains("No depth images are sent.", body);
            StringAssert.Contains("the model, software versions and battery", body);
            StringAssert.Contains("Server: " + server, body);
            foreach (string headsetWord in new[] { "headset", "Space Setup", "room mesh", "temperature" })
            {
                StringAssert.DoesNotContain(headsetWord, body, "an iPhone's words");
            }
            Assert.IsNotNull(ScanTestScene.FindButton("Allow"));
            Assert.IsNotNull(ScanTestScene.FindButton("Decline"));
            StringAssert.StartsWith("granted|", ScanTestScene.Settings.GetString(Key), "opening the page answers nothing");
        }

        [UnityTest]
        public IEnumerator OnAQuest3_TheWordsSayItsDepthImagesGoWithThePhotos()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();

            LogAssert.Expect(LogType.Log, "[scan] asking for consent: version 3 of the words, for quest3");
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
    }
}
