using System.Collections;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The message under the main page's rows after Withdraw and Stop, in the scan app's own scene on a Quest 3. In the
    /// Meta XR Simulator run of 2026-12-01 a tag's notice ("deleted chair: it stays out of this scan") stayed after
    /// Withdraw and hid the withdrawal's confirmation. No scan runs here, so the capture has nothing to delete or upload
    /// and both buttons are greyed: the test runs their handlers, which is where the notice was kept. Like the other
    /// scene tests it runs on the input test fixture's own devices, so the Editor's input state is left as it was.
    /// </summary>
    public class ScanNoticeTests : InputTestFixture
    {
        private const string TagNotice = "deleted chair: it stays out of this scan";

        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator Withdraw_ReplacesAnOlderTagNotice()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Withdraw");
            ScanApp app = ScanTestScene.App();
            app.NoticeForTests(TagNotice);
            StringAssert.Contains(TagNotice, app.Status.Notice, "the tag's notice shows first");

            Button withdraw = ScanTestScene.FindButton("Withdraw");
            withdraw.onClick.Invoke();
            yield return null;
            StringAssert.DoesNotContain(TagNotice, app.Status.Notice, "the withdrawal's own message, not the tag's");
            StringAssert.StartsWith("withdrawn|", ScanTestScene.Settings.GetString("Companion.Scan.Consent"),
                                    "the withdrawal is kept, in the test's settings rather than the Editor's PlayerPrefs");
        }

        [UnityTest]
        public IEnumerator OnAPhone_WithdrawOnSettings_GoesBackToTheDock_WithoutTheTagNotice()
        {
            // A phone's Withdraw is on Settings, where the emulator run of 2026-12-01 saw nothing confirm the withdrawal,
            // the old tag message stay, and the badge freeze at "REC 00:41".
            yield return ScanTestScene.Load(CompanionDevice.AndroidPhone, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.NoticeForTests(TagNotice);
            StringAssert.Contains(TagNotice, app.Dock.MessageText, "the dock shows the tag's notice first");
            ScanTestScene.FindButton("Settings").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Settings", app.Page);

            app.ButtonsByPage()["Settings"].Single(b => b.name == "Withdraw").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Main", app.Page, "back on the dock, whose chip and message show the withdrawal");
            StringAssert.DoesNotContain(TagNotice, app.Dock.MessageText);
            StringAssert.StartsWith("withdrawn|", ScanTestScene.Settings.GetString("Companion.Scan.Consent"));
        }

        [UnityTest]
        public IEnumerator OnAPhoneWithoutArTracking_TheStatusSaysSo_NotTheArPath()
        {
            // The emulator's Status page said "ARCore's CPU image and camera pose through AR Foundation" on the 3DoF
            // fallback, with ARCore failed (2026-12-01).
            yield return ScanTestScene.Load(CompanionDevice.AndroidPhone, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            CompanionRig.Instance.Fallback.SetModeForTests(PhoneTrackingFallback.Mode.ThreeDof, "AR tracking unavailable (Unsupported)");
            app.NoticeForTests(null);
            StringAssert.Contains("No AR tracking on this phone", app.Status.Notice);
            StringAssert.DoesNotContain("ARCore's CPU image", app.Status.Notice, "not the AR path that is not running");
            StringAssert.Contains("No AR tracking on this phone", app.Dock.MessageText, "the dock's message too");

            CompanionRig.Instance.Fallback.SetModeForTests(PhoneTrackingFallback.Mode.SixDof, "AR tracking available (SessionTracking)");
            app.NoticeForTests(null);
            StringAssert.DoesNotContain("No AR tracking", app.Status.Notice, "with ARCore tracking, nothing about it");
        }

        [UnityTest]
        public IEnumerator Start_WithNoScanServer_SaysWhereToSetIt_AndAsksNothing()
        {
            // No Scan server is committed, so this is a fresh install. The consent page named a stand-in server before.
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();

            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;

            Assert.AreEqual("Main", app.Page, "no consent page for a server that is not set");
            StringAssert.Contains("Type address", app.Status.Notice);
            Assert.IsNull(ScanTestScene.Settings.GetString("Companion.Scan.Consent"), "nothing was agreed to");
        }

        [UnityTest]
        public IEnumerator Start_WithATypedScanServer_AsksConsent()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();

            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;

            Assert.AreEqual("Consent", app.Page);
        }

        [UnityTest]
        public IEnumerator Stop_ReplacesAnOlderTagNotice()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Withdraw");
            ScanApp app = ScanTestScene.App();
            app.NoticeForTests(TagNotice);

            Button stop = app.ButtonsByPage()["Main"].Single(b => b.name == "Stop");
            stop.onClick.Invoke();
            yield return null;
            StringAssert.DoesNotContain(TagNotice, app.Status.Notice, "the upload's result shows next, not the tag's notice");
        }
    }
}
