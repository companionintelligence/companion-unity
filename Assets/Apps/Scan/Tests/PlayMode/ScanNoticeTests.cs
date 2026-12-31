using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.Settings;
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
    /// The message under the main page's rows after Withdraw and Stop, in the scan app's own scene on a Quest 3. In the
    /// Meta XR Simulator run of 2026-12-01 a tag's notice ("deleted chair: it stays out of this scan") stayed after
    /// Withdraw and hid the withdrawal's confirmation. No scan runs here, so the capture has nothing to delete or upload
    /// and both buttons are greyed: the test runs their handlers, which is where the notice was kept. Withdraw takes two
    /// presses, so these tests press it twice, and the ones below hold the first press to arming it only. Like the other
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
            withdraw.onClick.Invoke();
            yield return null;
            StringAssert.DoesNotContain(TagNotice, app.Status.Notice, "the withdrawal's own message, not the tag's");
            StringAssert.DoesNotContain(ScanApp.WithdrawArmedNotice, app.Status.Notice, "nor the arming's, once it is withdrawn");
            StringAssert.StartsWith("withdrawn|", ScanTestScene.Settings.GetString("Companion.Scan.Consent"),
                                    "the withdrawal is kept, in the test's settings rather than the Editor's PlayerPrefs");
        }

        /// The first press only arms Withdraw: the danger fill and ink, "Confirm withdraw", and a line that says what the
        /// second press deletes; nothing is withdrawn until that press.
        [UnityTest]
        public IEnumerator Withdraw_TheFirstPressArmsIt_InTheDangerFill_AndTheSecondWithdraws()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Withdraw");
            ScanApp app = ScanTestScene.App();
            Button withdraw = ScanTestScene.FindButton("Withdraw");
            var icon = withdraw.GetComponent<IconButton>();
            UiTheme theme = app.Panel.Theme;
            Assert.AreEqual(theme.FillFor(ButtonTone.Caution), withdraw.colors.normalColor, "as built: the caution fill");

            withdraw.onClick.Invoke();
            yield return null;
            Assert.IsTrue(app.WithdrawArmedForTests, "the first press arms it");
            Assert.AreEqual(ScanApp.ConfirmWithdrawLabel, icon.Label.text);
            Assert.AreEqual(theme.FillFor(ButtonTone.Danger), withdraw.colors.normalColor, "in the danger fill");
            Assert.AreEqual(theme.InkFor(ButtonTone.Danger), icon.Label.color, "with the danger ink");
            Assert.AreEqual(ButtonTone.Caution, icon.Tone, "its tone stays: only its colours and label change for the few seconds");
            StringAssert.Contains("deletes what this device sent for this scan from the Scan server", app.Status.Notice,
                                  "the panel says what the second press does, as the web means Withdraw");
            Assert.IsNull(ScanTestScene.Settings.GetString(ConsentKey), "nothing is withdrawn yet");

            withdraw.onClick.Invoke();
            yield return null;
            Assert.IsFalse(app.WithdrawArmedForTests);
            StringAssert.StartsWith("withdrawn|", ScanTestScene.Settings.GetString(ConsentKey), "the second press withdraws");
            Assert.AreEqual("Withdraw", icon.Label.text, "and the button is Withdraw again");
            Assert.AreEqual(theme.FillFor(ButtonTone.Caution), withdraw.colors.normalColor);
            Assert.AreEqual(theme.InkFor(ButtonTone.Caution), icon.Label.color);
        }

        /// Anything but the second press puts an armed Withdraw back, so a later press arms it again rather than withdraw:
        /// another button, another page, and the time running out.
        [UnityTest]
        public IEnumerator AnArmedWithdraw_IsPutBack_ByAnotherButton_AnotherPage_AndTheTime()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Withdraw");
            ScanApp app = ScanTestScene.App();
            IReadOnlyList<Button> main = app.ButtonsByPage()["Main"];
            Button withdraw = main.Single(b => b.name == "Withdraw");
            var icon = withdraw.GetComponent<IconButton>();

            withdraw.onClick.Invoke();
            Assert.IsTrue(app.WithdrawArmedForTests);
            main.Single(b => b.name == "Detect").onClick.Invoke();
            yield return null;
            Assert.IsFalse(app.WithdrawArmedForTests, "another button puts it back");
            Assert.AreEqual("Withdraw", icon.Label.text);
            Assert.AreEqual(app.Panel.Theme.FillFor(ButtonTone.Caution), withdraw.colors.normalColor);
            StringAssert.DoesNotContain(ScanApp.WithdrawArmedNotice, app.Status.Notice, "and the panel no longer asks for the second press");

            withdraw.onClick.Invoke();
            Assert.IsTrue(app.WithdrawArmedForTests, "so the next press arms it again");
            main.Single(b => b.name == "Settings").onClick.Invoke();
            Assert.IsFalse(app.WithdrawArmedForTests, "another page puts it back");
            app.ButtonsByPage()["Settings"].Single(b => b.name == "Back").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Withdraw", icon.Label.text);

            withdraw.onClick.Invoke();
            Assert.IsTrue(app.WithdrawArmedForTests);
            yield return new WaitForSecondsRealtime(ScanApp.WithdrawConfirmSeconds + 0.5f);
            Assert.IsFalse(app.WithdrawArmedForTests, "its time ran out");
            Assert.AreEqual("Withdraw", icon.Label.text, "and the panel put it back by itself");
            StringAssert.DoesNotContain(ScanApp.WithdrawArmedNotice, app.Status.Notice);
            Assert.IsNull(ScanTestScene.Settings.GetString(ConsentKey), "none of those presses withdrew anything");
        }

        /// Armed while a new scan is starting, the second press would cancel only that start: the panel says so, and a start
        /// that comes to nothing puts Withdraw back, so that a later press cannot reach the scan before it unasked.
        [UnityTest]
        public IEnumerator AnArmedWithdraw_IsPutBack_WhenAStartEndsWithoutAScan()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Withdraw");
            ScanApp app = ScanTestScene.App();
            Button withdraw = ScanTestScene.FindButton("Withdraw");
            app.SetPhaseForTests("Preparing");

            withdraw.onClick.Invoke();
            yield return null;
            Assert.IsTrue(app.WithdrawArmedForTests);
            StringAssert.Contains(ScanApp.WithdrawArmedStartNotice, app.Status.Notice, "it cancels only the new scan");
            StringAssert.DoesNotContain(ScanApp.WithdrawArmedNotice, app.Status.Notice, "and deletes nothing sent before");

            app.SetPhaseForTests("Idle");
            Assert.IsFalse(app.WithdrawArmedForTests, "the start came to nothing");
            Assert.AreEqual("Withdraw", withdraw.GetComponent<IconButton>().Label.text);
            StringAssert.DoesNotContain(ScanApp.WithdrawArmedStartNotice, app.Status.Notice);
            Assert.IsNull(ScanTestScene.Settings.GetString(ConsentKey), "nothing was withdrawn");
        }

        /// Armed while a new scan is starting, and the scan records before the second press: it then deletes what the new
        /// scan sent, so the panel says that instead.
        [UnityTest]
        public IEnumerator AnArmedWithdraw_SaysWhatItDeletes_OnceTheNewScanRecords()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Withdraw");
            ScanApp app = ScanTestScene.App();
            app.SetPhaseForTests("Opening");
            ScanTestScene.FindButton("Withdraw").onClick.Invoke();

            app.SetPhaseForTests("Recording");
            Assert.IsTrue(app.WithdrawArmedForTests, "still armed, for the new scan");
            StringAssert.Contains(ScanApp.WithdrawArmedNotice, app.Status.Notice);
            StringAssert.DoesNotContain(ScanApp.WithdrawArmedStartNotice, app.Status.Notice);
        }

        /// The headsets' main page has Settings and Withdraw at the two ends of a row (they were side by side): a press
        /// meant for Settings cannot land on Withdraw. Space Setup sits between them where the headset has it.
        [UnityTest]
        public IEnumerator OnAHeadset_SettingsAndWithdraw_AreAtTheEndsOfTheirRow()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Withdraw");
            IReadOnlyList<Button> main = ScanTestScene.App().ButtonsByPage()["Main"];
            Rect settings = InContent(main.Single(b => b.name == "Settings"));
            Rect spaceSetup = InContent(main.Single(b => b.name == "SpaceSetup"));
            Rect withdraw = InContent(main.Single(b => b.name == "Withdraw"));
            Assert.AreEqual(settings.center.y, withdraw.center.y, 1e-3f, "one row");
            Assert.GreaterOrEqual(withdraw.xMin - settings.xMax, settings.width, "a button's width or more between them");
            Assert.That(spaceSetup.center.x, Is.GreaterThan(settings.xMax).And.LessThan(withdraw.xMin), "Space Setup's place is between them");
        }

        private const string ConsentKey = "Companion.Scan.Consent";

        /// A button's rect in the panel's content.
        private static Rect InContent(Button button)
        {
            var rect = (RectTransform)button.transform;
            Rect r = rect.rect;
            r.position += (Vector2)rect.localPosition;
            return r;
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

            Button withdraw = app.ButtonsByPage()["Settings"].Single(b => b.name == "Withdraw");
            withdraw.onClick.Invoke();
            yield return null;
            Assert.AreEqual("Settings", app.Page, "the first press only arms it, on Settings");
            StringAssert.Contains(ScanApp.WithdrawArmedNotice, app.Panel.Body.text, "and Settings says what the second does");
            withdraw.onClick.Invoke();
            yield return null;
            Assert.AreEqual("Main", app.Page, "back on the dock, whose chip and message show the withdrawal");
            StringAssert.DoesNotContain(TagNotice, app.Dock.MessageText);
            StringAssert.StartsWith("withdrawn|", ScanTestScene.Settings.GetString("Companion.Scan.Consent"));
        }

        /// The phone's Settings button is where "Use build's" is on Settings, so a second tap on it presses that.
        [UnityTest]
        public IEnumerator UseBuilds_AsksBeforeItRemovesATypedAddress()
        {
            string key = Companion.Core.Settings.ServiceEndpoints.PrefsKey(Companion.Core.Settings.CompanionService.ScanServer);
            yield return ScanTestScene.Load(CompanionDevice.AndroidPhone, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            ScanTestScene.FindButton("Settings").onClick.Invoke();
            Button reset = ScanTestScene.FindButton("ResetServer");
            Text label = reset.GetComponent<Companion.Core.UI.IconButton>().Label;
            reset.onClick.Invoke();
            yield return null;
            Assert.AreEqual(ScanTestScene.TestServer, ScanTestScene.Settings.GetString(key), "one press removes nothing");
            Assert.AreEqual(ScanApp.ConfirmLabel, label.text);
            StringAssert.Contains("This removes the Scan server's address you typed", app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);
            ScanTestScene.FindButton("Back").onClick.Invoke();
            ScanTestScene.FindButton("Settings").onClick.Invoke();
            Assert.AreEqual("Use build's", label.text, "another page puts it back");
            reset.onClick.Invoke();
            Assert.AreEqual(ScanTestScene.TestServer, ScanTestScene.Settings.GetString(key), "so the next press asks again");
            reset.onClick.Invoke();
            Assert.IsNull(ScanTestScene.Settings.GetString(key), "the second press within the time removes it");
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
            // Where one comes from: a sign-in, or an address typed in Settings. Until the Companion Account gave the Scan
            // server (2026-12-05) it named only Settings' "Type address".
            StringAssert.Contains(ScanApp.NoServerNotice, app.Status.Notice);
            StringAssert.Contains("type an address (Settings)", app.Status.Notice, "it says where to set one");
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
