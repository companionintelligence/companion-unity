using System.Collections;
using Companion.Core.Devices;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The detection service's address, which only Settings can give a phone or headset: offered while Tagging is /detect,
    /// checked, kept and cleared, and said plainly where there is none. In the scan app's own scene on a Quest 3; no
    /// scan runs and nothing is sent.
    /// </summary>
    public class ScanDetectionAddressTests : InputTestFixture
    {
        private const string Typed = "https://detect.example.org:8010";
        private static readonly string Key = ServiceEndpoints.PrefsKey(CompanionService.Detection);

        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        private static IEnumerator LoadQuest(string scanServer = ScanTestScene.TestServer)
        {
            // The test's own settings alone: no address from this machine's environment.
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return ScanTestScene.Load(CompanionDevice.Quest3, scanServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanTestScene.App().KeyboardStandInForTests = true;
        }

        private static void Press(string name)
        {
            Assert.IsNotNull(ScanTestScene.FindButton(name), "no " + name + " button on this page");
            ScanTestScene.FindButton(name).onClick.Invoke();
        }

        [UnityTest]
        public IEnumerator Settings_OffersTheAddressOnDetect_ChecksIt_KeepsIt_AndClearsIt()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            Press("Settings");
            Assert.IsNull(ScanTestScene.FindButton("EditDetection"), "no detection address while Tagging is /infer");
            Assert.IsNull(ScanTestScene.FindButton("ClearDetection"));

            Press("Backend");
            yield return null;
            StringAssert.Contains("/detect has no address", app.Panel.Body.text);
            Assert.IsFalse(app.Pinner.BackendUsable);
            ScanTestScene.AssertSettingsShown(app);

            Press("EditDetection");
            StringAssert.Contains("detection service", app.KeyboardPromptForTests);
            app.TypeForTests("detect.example.org");
            StringAssert.Contains("not a server address", app.Panel.Body.text);
            Assert.IsNull(ScanTestScene.Settings.GetString(Key), "nothing was kept");

            Press("EditDetection");
            app.TypeForTests(Typed);
            Assert.AreEqual(Typed, ScanTestScene.Settings.GetString(Key));
            Assert.IsTrue(app.Pinner.BackendUsable, "tagging goes there without a restart");
            Assert.AreEqual(Typed + "/detect", app.Pinner.BackendAddress);
            StringAssert.Contains("Tagging: " + Typed + "/detect", app.Panel.Body.text);
            StringAssert.DoesNotContain("has no address", app.Panel.Body.text);

            Press("ClearDetection");
            Assert.AreEqual(Typed, ScanTestScene.Settings.GetString(Key), "the first press only asks");
            Press("ClearDetection");
            Assert.IsNull(ScanTestScene.Settings.GetString(Key), "cleared");
            Assert.IsFalse(app.Pinner.BackendUsable);
            StringAssert.Contains("/detect has no address", app.Panel.Body.text);

            Press("Backend");
            Assert.IsNull(ScanTestScene.FindButton("EditDetection"), "gone again on /infer");
            Assert.IsNull(ScanTestScene.FindButton("ClearDetection"));
        }

        /// The headset's panel keeps its text size, so the page's longest states must still fit it: no Scan server either
        /// (so every line has something to explain), no detection address, then a typed one refused.
        [UnityTest]
        public IEnumerator OnDetect_WithNothingSet_TheHeadsetsSettingsShowsAllItsText()
        {
            yield return LoadQuest(null);
            ScanApp app = ScanTestScene.App();
            Press("Settings");
            Press("Backend");
            yield return null;
            StringAssert.Contains("/detect has no address", app.Panel.Body.text);
            ScanTestScene.AssertSettingsShown(app);

            Press("EditDetection");
            app.TypeForTests("detect.example.org");
            yield return null;
            StringAssert.Contains("not a server address", app.Panel.Body.text);
            ScanTestScene.AssertSettingsShown(app);
        }

        [UnityTest]
        public IEnumerator OnDetect_WithNoAddress_TheStatusRowAndAStartingScanSaySo()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            Assert.IsEmpty(app.StartNotice(), "nothing to say on /infer");

            Press("Settings");
            Press("Backend");
            Press("Back");
            yield return null;
            StringAssert.Contains("/detect has no address", app.Status.Value(ScanStatusView.Tagging));
            StringAssert.StartsWith("not tagging: /detect has no address", app.StartNotice());

            Press("Settings");
            Press("EditDetection");
            app.TypeForTests(Typed);
            Assert.IsEmpty(app.StartNotice(), "and nothing once it has one");
        }
    }
}
