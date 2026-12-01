using System.Collections;
using System.Linq;
using Companion.Core.Devices;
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
