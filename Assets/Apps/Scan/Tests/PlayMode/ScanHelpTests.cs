using System.Collections;
using System.Linq;
using Companion.Capture;
using Companion.Perception;
using Companion.Perception.Scene;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// The hand guide must fit at its intended font size, including on a locked menu.
    /// The phone's separate text layout is exercised by ScanPanelPhoneTouchTests.
    public class ScanHelpTests : InputTestFixture
    {
        public override void TearDown()
        {
#if UNITY_EDITOR
            ScanApp.PortalReaderForTests = null;
#endif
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
            StringAssert.Contains("top-right anchor", ReadTopic(app, 0));
            Press("Back");
            yield return null;
            Assert.AreEqual("Main", app.Page, "Done returns to the main page");
            Assert.IsFalse(app.Panel.Content.Find("Hand help").gameObject.activeSelf);

            Press("Settings");
            yield return null;
            Press("Help");
            yield return null;
            Assert.AreEqual("Help", app.Page);
            ReadTopic(app, 1);
            Press("Back");
            yield return null;
            Assert.AreEqual("Settings", app.Page, "and to Settings from there");
            ScanTestScene.AssertSettingsShown(app);
            Assert.IsFalse(app.Panel.Content.Find("Hand help").gameObject.activeSelf);
        }

        private static string ReadTopic(ScanApp app, int topic)
        {
            Canvas.ForceUpdateCanvases();
            Assert.AreEqual(topic, app.HelpTopicForTests);
            Assert.AreEqual($"{topic + 1}/{app.HandHelpCount}   {ScanApp.HandHelpTopics[topic]}", app.Panel.Title.text);
            ScanTestScene.AssertAllShown(app.Panel.Title);
            Assert.IsFalse(app.Panel.Body.gameObject.activeSelf, "keep the text of the previous page out of the guide");
            var guide = app.Panel.Content.Find("Hand help");
            Assert.IsTrue(guide.gameObject.activeInHierarchy);
            var rows = guide.GetComponentsInChildren<Text>();
            Assert.AreEqual(8, rows.Length, "a heading and short instruction for each row");
            foreach (var label in rows)
            {
                Assert.IsNotEmpty(label.text);
                Assert.IsFalse(label.raycastTarget);
                Assert.GreaterOrEqual(label.fontSize, 10);
                Assert.IsFalse(label.resizeTextForBestFit);
                ScanTestScene.AssertAllShown(label);
            }
            var symbols = guide.GetComponentsInChildren<Image>();
            Assert.AreEqual(4, symbols.Length);
            Assert.IsTrue(symbols.All(icon => icon.sprite != null && !icon.raycastTarget));
            if (topic == 0) Assert.AreEqual(UiIcons.Get(UiIcon.Anchor), symbols[0].sprite);
            foreach (var name in new[] { "Back", "PreviousTopic", "NextTopic" })
            {
                var button = ScanTestScene.FindButton(name);
                Assert.IsNotNull(button);
                ScanTestScene.AssertAllShown(button.GetComponent<IconButton>().Label);
                Assert.LessOrEqual(InFill(app, (RectTransform)button.transform).yMax,
                                   InFill(app, (RectTransform)guide).yMin);
            }
            return string.Join("\n", rows.Select(text => text.text));
        }

        [UnityTest]
        public IEnumerator Help_RecordingStartsOnScanning_AndDoesNotJumpWhenRecordingEnds()
        {
            yield return LoadQuest();
            var app = ScanTestScene.App();
            app.SetPhaseForTests("Recording");
            Press("Help");
            yield return null;
            ReadTopic(app, 2);
            app.SetPhaseForTests(null);
            yield return null;
            ReadTopic(app, 2);
            Press("Back");
            Press("Help");
            yield return null;
            ReadTopic(app, 0);
        }

        [UnityTest]
        public IEnumerator ReviewActionsOnlyReplaceTheLastScanningRowWhenARingNeedsDepth()
        {
            yield return LoadQuest();
            var app = ScanTestScene.App();
            app.enabled = false; // Exercise Help without live capture clearing the synthetic ring.
            app.SetPhaseForTests("Recording");
            Press("Help");
            Assert.IsNull(ScanTestScene.FindButton("RetryDepth"));
            Press("Back");
            var room = new SceneGraph();
            var plane = ScenePlaneRecord.FromUnity("wall", 0, "vertical", new PoseF(0, 0, 3, .70710678f, 0, 0, .70710678f),
                new[] { new Vec2(-2, -2), new Vec2(2, -2), new Vec2(2, 2), new Vec2(-2, 2) }, true);
            plane.SemanticLabel = "wall";
            room.SetPlane(plane);
            var view = new KeyframeDepthRecord
            {
                Pose = new PoseF(0, 0, 0, 0, 0, 0, 1),
                Intrinsics = new PinholeIntrinsics(60, 60, 32, 24, 64, 48),
            };
            var guide = app.DepthGuideForTests;
            guide.Observe(room, "walk", 1, 10, view, Enumerable.Repeat((ushort)3060, 64 * 48).ToArray(), Time.unscaledTime);
            Press("Help");
            Canvas.ForceUpdateCanvases();
            var instructions = app.Panel.Content.Find("Hand help").GetComponentsInChildren<Text>();
            Assert.AreEqual(6, instructions.Length);
            foreach (var label in instructions) ScanTestScene.AssertAllShown(label);
            foreach (var button in new[] { "RetryDepth", "SkipDepth" })
                ScanTestScene.AssertAllShown(ScanTestScene.FindButton(button).GetComponent<IconButton>().Label);
            Press("NextTopic");
            Assert.IsNull(ScanTestScene.FindButton("SkipDepth"));
            Press("PreviousTopic");
            Press("RetryDepth");
            Assert.AreEqual("Main", app.Page);
            Assert.IsTrue(guide.Reviewing);
            Press("Help");
            Press("SkipDepth");
            Assert.AreEqual("Main", app.Page);
            Assert.IsFalse(guide.Reviewing);
            Press("Help");
            ReadTopic(app, 2);
        }

        [UnityTest]
        public IEnumerator Help_ControllerOnlyHeadset_DoesNotSuggestPinching()
        {
            yield return ScanTestScene.Load(CompanionDevice.SteamFrame, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Help");
            var app = ScanTestScene.App();
            Press("Help");
            yield return null;
            string controls = ReadTopic(app, 0);
            StringAssert.Contains("trigger", controls);
            Press("PreviousTopic");
            if (app.HandHelpCount == 5) Press("PreviousTopic");
            yield return null;
            string tags = ReadTopic(app, 3);
            StringAssert.Contains("trigger", tags);
            StringAssert.DoesNotContain("pinch", controls + tags);
            StringAssert.DoesNotContain("palm up", controls + tags);
        }

        [UnityTest]
        public IEnumerator EachTopic_IsWholeOnTheHandPanel_AndNavigationWorksBothWays()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            Press("Help");
            yield return null;
            for (int topic = 0; topic < app.HandHelpCount; topic++)
            {
                ReadTopic(app, topic);
                Press("NextTopic");
                yield return null;
            }
            ReadTopic(app, 0);
            Press("PreviousTopic");
            yield return null;
            ReadTopic(app, app.HandHelpCount - 1);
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
            Press("Help");
            yield return null;
            string menu = ReadTopic(app, 0);
            StringAssert.Contains("Following your hand", menu);
            StringAssert.Contains("pull the trigger", menu);
            StringAssert.Contains("Squeeze either grip", menu);
            StringAssert.Contains("palm up, then pinch", menu);
            app.Anchor.SetPinned(true);
            yield return new WaitForSecondsRealtime(0.6f);
            StringAssert.Contains("Locked in the room", ReadTopic(app, 0));
            Press("NextTopic");
            yield return null;
            string account = ReadTopic(app, 1);
            StringAssert.Contains("enter the code", account);
            StringAssert.DoesNotContain("Tap Sign in", account, "the test origin has no reader");
            Press("NextTopic");
            yield return null;
            string scanning = ReadTopic(app, 2);
            StringAssert.Contains("Stop scan", scanning);
            StringAssert.Contains("floor", scanning);
            StringAssert.Contains("ceiling", scanning);
            Press("NextTopic");
            yield return null;
            string tags = ReadTopic(app, 3);
            StringAssert.Contains("choose Move", tags);
            StringAssert.Contains("Detect", tags);
            StringAssert.Contains(ScanApp.ConfirmWithdrawLabel + " within " + ScanApp.WithdrawConfirmSeconds + " seconds", tags);
            Assert.IsTrue(app.Anchor.Pinned);
            Press("Back");
            Assert.IsTrue(app.Anchor.Pinned);
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator AuraHelp_ExplainsComputerQrAndManualFallback_WithoutStartingAReader()
        {
            ScanApp.PortalReaderForTests = _ => Assert.Fail("Opening help must not start the camera");
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer,
                settings => settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), ScanApp.DefaultPortal),
                servers => servers.Portal.VerificationUri = ScanApp.DefaultPortal + "/device");
            yield return ScanTestScene.WaitForButton("PortalQr");
            Press("Help");
            Press("NextTopic");
            yield return null;
            string account = ReadTopic(ScanTestScene.App(), 1);
            StringAssert.Contains("hub.ci.computer/device?app=scan", account);
            StringAssert.Contains("Tap Sign in", account);
            StringAssert.Contains("QR on your computer", account);
            StringAssert.Contains("only if the letters match", account);
            StringAssert.Contains("Use code", account);
        }
#endif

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

            // Withdraw's first press says what Help says it does.
            Press("Withdraw");
            Assert.IsTrue(app.WithdrawArmedForTests);
            StringAssert.StartsWith(ScanApp.WithdrawArmedKeptNotice, app.Status.Notice);
            StringAssert.DoesNotContain("Scan server", app.Status.Notice);

            Press("Help");
            yield return null;
            StringAssert.DoesNotContain("palm up", ReadTopic(app, 0));
            Press("NextTopic");
            yield return null;
            StringAssert.Contains("This headset sends no scans", ReadTopic(app, 1));
            Press("NextTopic");
            yield return null;
            string scanning = ReadTopic(app, 2);
            StringAssert.Contains("your path and tags", scanning);
            StringAssert.Contains("Nothing is sent", scanning);
            Press("NextTopic");
            yield return null;
            string tags = ReadTopic(app, 3);
            StringAssert.Contains("pull the trigger or pinch", tags);
            StringAssert.Contains("Delete this local scan", tags);
            StringAssert.Contains(ScanApp.ConfirmWithdrawLabel, tags);
            foreach (string sending in new[] { "SAVING", "SAVED", "Detect", "server", "until the next scan starts" })
                StringAssert.DoesNotContain(sending, scanning + tags);
            Press("NextTopic");
            yield return null;
            ReadTopic(app, 0); // The local-only headset has no Ask page.
        }

        [UnityTest]
        public IEnumerator AuraHelp_ShowsTheServerFallback_AndTheActualHandAndWithdrawalControls()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Help");
            var app = ScanTestScene.App();
            Press("Help");
            yield return null;
            string menu = ReadTopic(app, 0);
            StringAssert.Contains("pinch and release", menu);
            StringAssert.Contains("lift it away", menu);
            StringAssert.Contains("left hand", menu);
            StringAssert.Contains("top-right anchor", menu);
            Press("NextTopic");
            yield return null;
            StringAssert.Contains("Companion Account", ReadTopic(app, 1));
            Press("NextTopic");
            yield return null;
            string scanning = ReadTopic(app, 2);
            StringAssert.Contains("typed or built-in address", scanning);
            StringAssert.Contains("Stop & save", scanning);
            StringAssert.DoesNotContain("Space Setup", scanning);
            Press("NextTopic");
            yield return null;
            string tags = ReadTopic(app, 3);
            StringAssert.Contains("In Details, choose Withdraw, then " + ScanApp.ConfirmWithdrawLabel, tags);
            StringAssert.Contains("choose Move", tags);
            Press("NextTopic");
            yield return null;
            string ask = ReadTopic(app, 4);
            foreach (string instruction in new[] { "Tap Ask", "current room", "most recent saved room", "AI model",
                "model name", "Use model", "Next question", "Type", "Ask Hub" })
                StringAssert.Contains(instruction, ask);
            foreach (string otherInput in new[] { "grip", "menu button", "trigger", "palm up" })
                StringAssert.DoesNotContain(otherInput, menu + tags + ask);
            Press("NextTopic");
            yield return null;
            ReadTopic(app, 0);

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
