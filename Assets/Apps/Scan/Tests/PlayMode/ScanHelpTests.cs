using System.Collections;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The Help page (W4 gap G2: Unity Scan had none) on a Quest 3, in the scan app's own scene: a Help button in the title
    /// band of the main page and of Settings opens it, Back returns to that page, Next goes through its three topics, each
    /// whole on the hand panel, and the words are this headset's (a grip, a palm-up pinch, a ray), not a phone's. On a PICO
    /// 4 Pro, which sends nothing, they say what that headset does instead. The phone's Help is in
    /// ScanPanelPhoneTouchTests. Like the other scene tests it runs on the input test fixture's own devices.
    /// </summary>
    public class ScanHelpTests : InputTestFixture
    {
        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        private static IEnumerator LoadQuest()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
        }

        private static void Press(string name)
        {
            Button button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, name + " is not shown");
            button.onClick.Invoke();
        }

        [UnityTest]
        public IEnumerator Help_OpensFromTheMainPage_AndFromSettings_AndBackReturnsThere()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            Assert.AreEqual("Main", app.Page);
            // Help is something else than Withdraw's second press.
            Press("Withdraw");
            Assert.IsTrue(app.WithdrawArmedForTests);
            Press("Help");
            yield return null;
            Assert.IsFalse(app.WithdrawArmedForTests, "Help puts an armed Withdraw back");
            Assert.AreEqual("Help", app.Page);
            Assert.AreEqual("Help: Signing in (1 of 3)", app.Panel.Title.text);
            Assert.AreEqual(app.HelpTextForTests(0), app.Panel.Body.text);
            Press("Back");
            yield return null;
            Assert.AreEqual("Main", app.Page, "Back returns to the main page");

            Press("Settings");
            yield return null;
            Press("Help");
            yield return null;
            Assert.AreEqual("Help", app.Page);
            Press("Back");
            yield return null;
            Assert.AreEqual("Settings", app.Page, "and to Settings from there");
        }

        [UnityTest]
        public IEnumerator EachTopic_IsWholeOnTheHandPanel_AndNextGoesThroughThem()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            Press("Help");
            yield return null;
            for (int topic = 0; topic < ScanApp.HelpTopics.Length; topic++)
            {
                Assert.AreEqual(topic, app.HelpTopicForTests);
                Assert.AreEqual("Help: " + ScanApp.HelpTopics[topic] + " (" + (topic + 1) + " of " + ScanApp.HelpTopics.Length + ")", app.Panel.Title.text);
                Assert.AreEqual(app.HelpTextForTests(topic), app.Panel.Body.text);
                ScanTestScene.AssertAllShown(app.Panel.Body);
                var next = ScanTestScene.FindButton("NextTopic").GetComponent<IconButton>();
                Assert.AreEqual("Next: " + ScanApp.HelpTopics[(topic + 1) % ScanApp.HelpTopics.Length], next.Label.text, "Next names the next topic");
                next.Button.onClick.Invoke();
                yield return null;
            }
            Assert.AreEqual(0, app.HelpTopicForTests, "after the last topic, Next comes round to the first");
        }

        [UnityTest]
        public IEnumerator TheHelpButton_SitsInTheTitleBand_ClearOfTheTitleAndTheBadge()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            Rect fill = ((RectTransform)app.Panel.Fill.transform).rect;
            float bandBottom = fill.yMax - app.Panel.Style.TitleBand;
            Rect onMain = default;
            foreach (string page in new[] { "Main", "Settings" })
            {
                app.ShowForTests(page);
                yield return null;
                Canvas.ForceUpdateCanvases();
                Button help = app.ButtonsByPage()[page].Single(b => b.name == "Help");
                Assert.IsTrue(help.gameObject.activeInHierarchy, page + " shows its Help");
                Rect rect = InFill(app, (RectTransform)help.transform);
                Rect badge = InFill(app, (RectTransform)app.Panel.Fill.transform.Find("Badge"));
                Rect title = InFill(app, app.Panel.Title.rectTransform);
                Assert.GreaterOrEqual(rect.yMin, bandBottom - 1e-3f, page + ": Help is in the title band, above the page's content");
                Assert.LessOrEqual(rect.yMax, fill.yMax + 1e-3f, page + ": and inside the panel");
                Assert.LessOrEqual(rect.xMax, badge.xMin + 1e-3f, page + ": left of the badge");
                Assert.LessOrEqual(title.xMax, rect.xMin + 1e-3f, page + ": the title stops short of it");
                Assert.GreaterOrEqual(Mathf.Min(rect.width, rect.height), 22f, page + ": Meta's 22 mm minimum target for hands");
                ScanTestScene.AssertAllShown(app.Panel.Title);
                if (page == "Main") onMain = rect;
            }
            // A page without Help gives its title the room again.
            app.ShowForTests("Consent");
            yield return null;
            Canvas.ForceUpdateCanvases();
            Assert.Greater(InFill(app, app.Panel.Title.rectTransform).xMax, onMain.xMin, "the consent question's title reaches past Help's place");
        }

        [UnityTest]
        public IEnumerator TheHelp_IsInThisHeadsetsOwnWords()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            StringAssert.Contains("enter the code", app.HelpTextForTests(0), "a headset's code is entered on another device");
            StringAssert.DoesNotContain("Open sign-in page", app.HelpTextForTests(0), "a phone's button");
            string scanning = app.HelpTextForTests(1);
            StringAssert.Contains("point a ray at the object and pull the trigger, or pinch", scanning);
            StringAssert.Contains(ScanApp.ConfirmWithdrawLabel + " within " + ScanApp.WithdrawConfirmSeconds + " seconds", scanning);
            StringAssert.DoesNotContain("It is in Settings", scanning, "a headset's Withdraw is on the main page");
            string gestures = app.HelpTextForTests(2);
            StringAssert.Contains("Press a button by touching it", gestures);
            StringAssert.Contains("squeeze a grip to show this panel above that hand", gestures);
            StringAssert.Contains("The left menu button does what the left grip does", gestures);
            StringAssert.Contains("turn your palm up, then pinch", gestures, "a Quest's hands");
            StringAssert.Contains(ScanApp.RayMoveHelp, gestures, "a ray moves a tag with its sheet's Move (G21), not by holding its pin");
            StringAssert.DoesNotContain("hold a pin", gestures, "holding a pin is a finger's way");
            StringAssert.DoesNotContain("Tap", gestures, "no taps on a headset");
        }

        [UnityTest]
        public IEnumerator OnAHeadsetThatSendsNothing_TheHelpSaysWhatItDoes()
        {
            // The PICO 4 Pro gives apps no camera frames, so a scan records only where the headset goes and keeps that on
            // the headset (ScanApp.PosesOnly). In the Editor every device gets placeholder frames to send: without them the
            // app is as it is on the headset.
            yield return ScanTestScene.Load(CompanionDevice.Pico4Pro, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.Capture.placeholderFrames = false;
            app.ShowForTests("Main");
            // Showing a page this way does not check it against the device: the panel's next refresh does, within half a second.
            yield return new WaitForSecondsRealtime(0.6f);
            Assert.IsNull(ScanTestScene.FindButton("Detect"), "this headset has no Detect");

            string signingIn = app.HelpTextForTests(0);
            StringAssert.Contains("This headset sends no scans", signingIn);
            StringAssert.DoesNotContain("go to", signingIn, "no scans go to a Scan server, signed in or out");

            string scanning = app.HelpTextForTests(1);
            StringAssert.Contains("then records where the headset goes", scanning);
            StringAssert.Contains("keeps where the headset went and the scan's tags on this headset. Nothing is sent", scanning);
            StringAssert.Contains("point a ray at the object and pull the trigger, or pinch", scanning, "its controllers' rays");
            StringAssert.Contains("Withdraw deletes this scan's recording on this headset: press it, then " + ScanApp.ConfirmWithdrawLabel + " within " +
                                  ScanApp.WithdrawConfirmSeconds + " seconds.", scanning);
            foreach (string sending in new[] { "camera frames and the room", "SAVING", "SAVED", "Detect", "Scan server", "until the next scan starts" })
                StringAssert.DoesNotContain(sending, scanning, "nothing is sent, saved on a server or detected from this headset");

            // Withdraw's first press says what Help says it does.
            Press("Withdraw");
            Assert.IsTrue(app.WithdrawArmedForTests);
            StringAssert.StartsWith(ScanApp.WithdrawArmedKeptNotice, app.Status.Notice);
            StringAssert.DoesNotContain("Scan server", app.Status.Notice);

            Press("Help");
            yield return null;
            for (int topic = 0; topic < ScanApp.HelpTopics.Length; topic++)
            {
                Assert.AreEqual(app.HelpTextForTests(topic), app.Panel.Body.text);
                ScanTestScene.AssertAllShown(app.Panel.Body);
                ScanTestScene.FindButton("NextTopic").onClick.Invoke();
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator AuraHelp_ShowsTheServerFallback_AndTheActualHandAndWithdrawalControls()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Help");
            var app = ScanTestScene.App();
            Press("Help");
            yield return null;
            StringAssert.Contains("Companion Account", app.Panel.Body.text);
            StringAssert.Contains("typed or built-in address", app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);

            Press("NextTopic");
            yield return null;
            StringAssert.Contains("Stop & save", app.Panel.Body.text);
            StringAssert.Contains("open Details, press Withdraw, then " + ScanApp.ConfirmWithdrawLabel, app.Panel.Body.text);
            StringAssert.DoesNotContain("Space Setup", app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);

            Press("NextTopic");
            yield return null;
            StringAssert.Contains("pinch and release", app.Panel.Body.text);
            StringAssert.Contains("choose Move", app.Panel.Body.text);
            foreach (string otherInput in new[] { "grip", "menu button", "trigger", "palm up" })
                StringAssert.DoesNotContain(otherInput, app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);

            Press("Back");
            yield return null;
            Assert.IsNull(ScanTestScene.FindButton("Withdraw"));
            Press("Details");
            yield return null;
            Assert.IsNotNull(ScanTestScene.FindButton("Withdraw"));
        }

        /// <paramref name="rect"/> in the panel's fill, where the title band, the badge and the content are laid out.
        private static Rect InFill(ScanApp app, RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Transform fill = app.Panel.Fill.transform;
            Vector3 min = fill.InverseTransformPoint(corners[0]), max = fill.InverseTransformPoint(corners[2]);
            return Rect.MinMaxRect(Mathf.Min(min.x, max.x), Mathf.Min(min.y, max.y), Mathf.Max(min.x, max.x), Mathf.Max(min.y, max.y));
        }
    }
}
