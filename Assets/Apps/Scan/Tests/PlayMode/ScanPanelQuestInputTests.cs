using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using Companion.Perception.Tagging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The scan app's own scene, started as on a Quest 3, driven by a simulated controller and a simulated hand. It
    /// presses buttons that change only the panel (Settings, Back) and moves a tag the test put in the tag book, so nothing
    /// is sent to a server.
    /// </summary>
    public class ScanPanelQuestInputTests : InputTestFixture
    {
        private QuestInputDriver _driver;
        private readonly List<Object> _made = new List<Object>();

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            foreach (Object made in _made)
            {
                if (made != null) Object.Destroy(made);
            }
            _made.Clear();
            base.TearDown();
        }

        private IEnumerator Press(QuestInputDriver.Hand hand, string button)
        {
            Button target = ScanTestScene.FindButton(button);
            Assert.IsNotNull(target, button + " is not on the panel");
            Assert.IsTrue(target.interactable, button + " is not interactable");
            yield return _driver.AimAt(hand, target.transform.position);
            yield return _driver.Click(hand);
        }

        [UnityTest]
        public IEnumerator Controller_OpensSettings_AndComesBack()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");

            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "Settings did not open: " + QuestInputDriver.Describe(CompanionRig.Instance, controller));
            Assert.IsNull(ScanTestScene.FindButton("Start"), "the main buttons should be hidden in Settings");

            yield return Press(controller, "Back");
            Assert.IsNotNull(ScanTestScene.FindButton("Start"), "Back did not return to the main panel: " + QuestInputDriver.Describe(CompanionRig.Instance, controller));
        }

        [UnityTest]
        public IEnumerator Hand_OpensSettings()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");

            var hand = _driver.AddHand(right: true);
            yield return Press(hand, "Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "a pinch on Settings did not open it: " + QuestInputDriver.Describe(CompanionRig.Instance, hand));
        }

        [UnityTest]
        public IEnumerator ThePanel_HoversAboveTheLeftHand_IsPressedWithTheRight_AndTheGripHidesIt()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Assert.IsNotNull(app.Anchor, "on Quest the panel is held above a hand");
            Assert.AreEqual(PanelHand.Left, app.Anchor.Hand, "the left hand holds it; the right one points");
            Assert.AreEqual(ScanApp.HandPanelSize.x * WorldUi.MetresPerUnit, ((RectTransform)app.Panel.transform).rect.width * app.Panel.transform.lossyScale.x, 1e-4f);
            app.Anchor.followTime = 0f;

            CompanionRig rig = CompanionRig.Instance;
            var left = _driver.AddTouchPlusController(right: false);
            yield return _driver.HoldGripAt(left, rig.Head.position + new Vector3(-0.15f, -0.45f, 0.4f));
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, app.Anchor.State);
            Assert.Greater(app.Panel.transform.position.y, rig.LeftGrip.position.y, "above the hand, not in front of the eyes");

            var right = _driver.AddTouchPlusController(right: true);
            yield return Press(right, "Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "Settings did not open: " + QuestInputDriver.Describe(rig, right));
            yield return Press(right, "Back");
            Assert.IsNotNull(ScanTestScene.FindButton("Start"));

            // The left grip hides the panel; nothing on it can be pressed or found. Again, and it is back.
            yield return _driver.SqueezeGrip(left);
            Assert.IsFalse(app.Anchor.Shown);
            Assert.IsNull(ScanTestScene.FindButton("Settings"), "a hidden panel's buttons are inactive");
            yield return _driver.SqueezeGrip(left);
            Assert.IsNotNull(ScanTestScene.FindButton("Settings"));
        }

        /// Hiding or moving the hand panel is something else than Withdraw's second press: an armed Withdraw is put back
        /// (GAP-01). The first press is the button's own handler; no scan runs, so nothing would be deleted anyway.
        [UnityTest]
        public IEnumerator HidingThePanel_PutsAnArmedWithdrawBack()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.Anchor.followTime = 0f;
            var left = _driver.AddTouchPlusController(right: false);
            yield return _driver.HoldGripAt(left, CompanionRig.Instance.Head.position + new Vector3(-0.15f, -0.45f, 0.4f));
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, app.Anchor.State);

            ScanTestScene.FindButton("Withdraw").onClick.Invoke();
            Assert.IsTrue(app.WithdrawArmedForTests, "the first press arms it");
            yield return _driver.SqueezeGrip(left);
            Assert.IsFalse(app.Anchor.Shown);
            Assert.IsFalse(app.WithdrawArmedForTests, "hiding the panel puts it back");
            yield return _driver.SqueezeGrip(left);
            Button withdraw = ScanTestScene.FindButton("Withdraw");
            Assert.IsNotNull(withdraw);
            Assert.AreEqual("Withdraw", withdraw.GetComponent<IconButton>().Label.text, "it shows as Withdraw again");
        }

        [UnityTest]
        public IEnumerator TheMainPage_ShowsTheScansState_BeforeAScan()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Assert.IsNotNull(app.Status);
            Assert.AreEqual("READY", app.Status.Badge);
            Assert.AreEqual("none yet", app.Status.Value(ScanStatusView.Frames));
            Assert.AreEqual("nothing sent yet", app.Status.Value(ScanStatusView.Upload));
            Assert.AreEqual(StatusTone.Idle, app.Status.Tone(ScanStatusView.Upload));
            Assert.IsNotEmpty(app.Status.Value(ScanStatusView.Tagging));
            Assert.IsNotEmpty(app.Status.Value(ScanStatusView.Room));
            Assert.IsNotNull(ScanTestScene.FindButton("Start"), "Start shows while no scan records");
            Assert.IsNull(ScanTestScene.FindButton("Stop"), "Stop takes Start's place only while recording");
            StringAssert.Contains("grip", app.Status.Notice, "the panel says how to move and hide it until it has been");
            StringAssert.Contains("ceiling", app.Status.Notice);
            StringAssert.DoesNotContain("CPU image", app.Status.Notice);
        }

        [UnityTest]
        public IEnumerator TheSceneHasOneEventSystem_WithTheXrModule()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            var systems = Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include);
            Assert.AreEqual(1, systems.Length);
            Assert.IsNotNull(systems[0].GetComponent<UnityEngine.XR.Interaction.Toolkit.UI.XRUIInputModule>());
        }

        /// G5 of the Scan parity review (2026-12-04), Meta's 60 dp for a headset's primary controls: on the hand panel, read
        /// from 55 cm, the bottom row, which holds the page's main action (Start scan, Allow), is 33 mm high, 60 dp there
        /// (1 dp is 1 mm seen from a metre, so 3.44 degrees); the row above keeps its 30 mm buttons.
        [UnityTest]
        public IEnumerator TheMainActionsRow_Is60Dp_WhereTheHandPanelIsRead()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            float primary = ScanApp.Layout.PrimaryDp * PanelStyle.HandheldDistance;
            Assert.AreEqual(33f, primary, 1e-3f, "60 dp at 55 cm");
            Assert.AreEqual(3.44f, 2f * Mathf.Atan(primary * 0.001f * 0.5f / PanelStyle.HandheldDistance) * Mathf.Rad2Deg, 0.01f);
            Assert.AreEqual(primary, ScanApp.Layout.Handheld.Primary, 1e-3f);

            IReadOnlyDictionary<string, IReadOnlyList<Button>> pages = app.ButtonsByPage();
            foreach (string name in new[] { "Start", "AddTag", "Detect" })
                Assert.AreEqual(primary, Height(pages["Main"], name), 1e-3f, "Main/" + name + ", the bottom row");
            foreach (string name in new[] { "Settings", "Withdraw" })
                Assert.AreEqual(ScanApp.Layout.Handheld.Button, Height(pages["Main"], name), 1e-3f, "Main/" + name + ", the row above");
            foreach (string name in new[] { "Allow", "Decline" })
                Assert.AreEqual(primary, Height(pages["Consent"], name), 1e-3f, "Consent/" + name);
            Assert.AreEqual(ScanApp.Layout.Handheld.Button, Height(pages["Settings"], "Back"), 1e-3f, "a page without a main action keeps 30 mm");
        }

        private static float Height(IReadOnlyList<Button> buttons, string name)
        {
            Button button = buttons.FirstOrDefault(b => b.name == name);
            Assert.IsNotNull(button, name + " is not on the page");
            return ((RectTransform)button.transform).rect.height;
        }

        // ── Moving a tag with the ray (G21) ──────────────────────────────────────────────────────────────────────────

        /// The scene for a move: the panel held above the left controller, a tag in the book as while a scan records (none
        /// is started), its sheet open, and the right controller to point with.
        private sealed class TagScene
        {
            public ScanApp App;
            public string Tag;
            public TaggedObject Item;
            public QuestInputDriver.Hand Left, Right;
        }

        private IEnumerator LoadWithATag(TagScene scene)
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.Anchor.followTime = 0f;
            CompanionRig rig = CompanionRig.Instance;
            scene.Left = _driver.AddTouchPlusController(right: false);
            yield return _driver.HoldGripAt(scene.Left, rig.Head.position + new Vector3(-0.15f, -0.45f, 0.4f));
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, app.Anchor.State);

            app.SetPhaseForTests("Recording");
            app.Pinner.Book.Recording = true;
            string tag = app.Pinner.AddManualTag("chair", rig.Head.position + new Vector3(0.5f, -0.3f, 1.4f), Vector3.up);
            Assert.IsNotNull(tag, "the tag book took the tag");
            Assert.IsTrue(app.Pinner.Book.TryGet(tag, out TaggedObject item));
            float until = Time.realtimeSinceStartup + 5f;
            while (app.Pinner.PinPosition(tag) == null && Time.realtimeSinceStartup < until) yield return null;
            Assert.IsNotNull(app.Pinner.PinPosition(tag), "the pinner drew the tag's pin");

            scene.Right = _driver.AddTouchPlusController(right: true);
            app.ShowTagForTests(tag);
            yield return null;
            Assert.AreEqual("Tag", app.Page);
            scene.App = app;
            scene.Tag = tag;
            scene.Item = item;
        }

        private static Vector3 At(TaggedObject item) => new Vector3((float)item.Position.X, (float)item.Position.Y, (float)item.Position.Z);

        /// Where the tests move a tag to: to the right of it and farther, clear of the panel on the left hand.
        private static Vector3 Target() => CompanionRig.Instance.Head.position + new Vector3(0.9f, -0.2f, 1.6f);

        /// A wall through <paramref name="point"/>, facing the eyes: the Editor has no AR raycasts, so the scene probe meets
        /// colliders, as it meets the room's planes and mesh on the headset. It is not drawn.
        private void WallThrough(Vector3 point)
        {
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Wall for tests";
            wall.transform.SetPositionAndRotation(point, Quaternion.LookRotation(CompanionRig.Instance.Camera.transform.forward));
            wall.transform.localScale = new Vector3(6f, 6f, 0.001f);
            wall.GetComponent<Renderer>().enabled = false;
            // Physics takes a moved collider at its next step, which a few quick frames may not reach: without this the wall
            // is still a one-metre cube at the origin, around the controller, and the ray goes through to the floor.
            Physics.SyncTransforms();
            _made.Add(wall);
        }

        [UnityTest]
        public IEnumerator MoveOnATagsSheet_ArmsTheRay_AndTheTriggerPutsTheTagWhereTheRayMeetsTheRoom()
        {
            var scene = new TagScene();
            yield return LoadWithATag(scene);
            ScanApp app = scene.App;
            Assert.IsFalse(app.Pinner.holdToMove, "a headset's rays hold no pins: its tag sheet has Move");
            Vector3 before = At(scene.Item);
            Vector3 target = Target();
            WallThrough(target);
            var outcomes = new List<DetectionPinner.PinMove>();
            app.Pinner.MoveEnded += (key, outcome) => outcomes.Add(outcome);

            yield return Press(scene.Right, "Move");
            Assert.AreEqual("Moving", app.Page, "Move arms the ray: " + QuestInputDriver.Describe(CompanionRig.Instance, scene.Right));
            Assert.AreEqual(scene.Tag, app.Pinner.MovingKey);
            Assert.AreEqual("Move chair", app.Panel.Title.text);
            StringAssert.Contains("Pull the trigger (or pinch) to put it there. Back, or a grip, leaves it where it was.", app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);

            yield return _driver.AimAt(scene.Right, target);
            Vector3 shown = app.Pinner.PinPosition(scene.Tag).Value;
            Assert.Less(Vector3.Distance(target, shown), 0.01f, "the pin follows the ray onto the wall: " + shown + " for " + target);
            Assert.AreEqual(before, At(scene.Item), "the tag itself moves at the trigger only");
            Assert.IsEmpty(outcomes);

            yield return _driver.Click(scene.Right);
            Assert.IsNull(app.Pinner.MovingKey, "the trigger drops it");
            CollectionAssert.AreEqual(new[] { DetectionPinner.PinMove.Moved }, outcomes);
            Assert.AreEqual("Tag", app.Page, "the tag's sheet is back");
            StringAssert.StartsWith("moved chair", app.Panel.Body.text);
            Vector3 after = At(scene.Item);
            Assert.Less(Vector3.Distance(target, after), 0.01f, "the tag is where the ray met the wall: " + after);
            Assert.IsTrue(scene.Item.Moved, "its place is the person's now");
            Assert.AreEqual("manual", scene.Item.Placement);
            TagEdit edit = app.Pinner.Book.Edits.Last();
            Assert.AreEqual("move", edit.Action);
            Assert.AreEqual(before.x, (float)edit.From.Value.X, 1e-4f, "the edit keeps where it was");
            Assert.AreEqual(after.x, (float)edit.To.Value.X, 1e-4f);
            yield return null;
            Assert.Less(Vector3.Distance(after, app.Pinner.PinPosition(scene.Tag).Value), 1e-3f, "the pin shows where the tag is");
        }

        [UnityTest]
        public IEnumerator TheTriggerThatDropsATag_OnAnotherTagsCard_DoesNotOpenThatTag()
        {
            // The trigger is the UI's press too (core's RigInput), so a pin's card under the ray gets the press that drops the
            // tag, and the card's click comes when the trigger is let go, after the tag's sheet is back. Until 2026-12-06 that
            // click opened the other tag's sheet, and the "moved" notice went with it.
            var scene = new TagScene();
            yield return LoadWithATag(scene);
            ScanApp app = scene.App;
            CompanionRig rig = CompanionRig.Instance;
            // A lamp between the right controller (where the driver holds it to aim) and where the chair goes: its card, 7 cm
            // above its pin, is in the ray's way.
            Vector3 from = rig.Head.position + new Vector3(0.2f, -0.35f, 0.15f);
            Vector3 cardAt = Vector3.Lerp(from, Target(), 0.45f);
            string lamp = app.Pinner.AddManualTag("lamp", cardAt - new Vector3(0f, 0.07f, 0f), Vector3.up);
            Assert.IsNotNull(lamp, "the tag book took the lamp");
            float until = Time.realtimeSinceStartup + 5f;
            while (app.Pinner.PinPosition(lamp) == null && Time.realtimeSinceStartup < until) yield return null;
            yield return null;
            PinView lampPin = Object.FindObjectsByType<PinView>().Single(p => p.Key == lamp);
            Transform lampCard = lampPin.transform.Find("Label/Fill");
            Assert.IsNotNull(lampCard, "the lamp's card");
            // The wall the chair goes to: behind the card, on the line from the controller through the card's middle.
            Vector3 target = from + (lampCard.position - from).normalized * Vector3.Distance(from, Target());
            WallThrough(target);
            app.ShowTagForTests(scene.Tag);
            yield return null;
            var outcomes = new List<DetectionPinner.PinMove>();
            app.Pinner.MoveEnded += (key, outcome) => outcomes.Add(outcome);

            yield return Press(scene.Right, "Move");
            Assert.AreEqual("Moving", app.Page);
            yield return _driver.AimAt(scene.Right, target);
            Assert.IsTrue(rig.RightRay.TryGetCurrentUIRaycastResult(out RaycastResult ui) && ui.gameObject != null &&
                          ui.gameObject.transform.IsChildOf(lampPin.transform),
                          "the lamp's card is under the ray: " + QuestInputDriver.Describe(rig, scene.Right));
            Assert.Less(Vector3.Distance(target, app.Pinner.PinPosition(scene.Tag).Value), 0.01f, "the card does not stop the ray: the chair's pin is on the wall");

            yield return _driver.Click(scene.Right);
            CollectionAssert.AreEqual(new[] { DetectionPinner.PinMove.Moved }, outcomes, "the press dropped the chair");
            Assert.Less(Vector3.Distance(target, At(scene.Item)), 0.01f, "on the wall behind the card");
            Assert.AreEqual("Tag", app.Page);
            Assert.AreEqual("chair", app.Panel.Title.text, "the chair's sheet, not the lamp's: the card's click on release was the drop's press");
            StringAssert.StartsWith("moved chair", app.Panel.Body.text, "and it says the chair moved");

            // The trigger let go, the card takes a press of its own again.
            yield return _driver.Click(scene.Right);
            Assert.AreEqual("Tag", app.Page);
            Assert.AreEqual("lamp", app.Panel.Title.text, "a press of its own opens the lamp's sheet");
            CollectionAssert.AreEqual(new[] { DetectionPinner.PinMove.Moved }, outcomes, "and moves nothing");
        }

        [UnityTest]
        public IEnumerator WhileTheRayMovesATag_TheGripOrBack_LeavesItWhereItWas()
        {
            var scene = new TagScene();
            yield return LoadWithATag(scene);
            ScanApp app = scene.App;
            Vector3 before = At(scene.Item);
            Vector3 target = Target();
            WallThrough(target);
            var outcomes = new List<DetectionPinner.PinMove>();
            app.Pinner.MoveEnded += (key, outcome) => outcomes.Add(outcome);

            // The grip of the hand that holds the panel: the move ends where it started, and the panel stays shown.
            yield return Press(scene.Right, "Move");
            Assert.AreEqual("Moving", app.Page);
            yield return _driver.AimAt(scene.Right, target);
            Assert.Less(Vector3.Distance(target, app.Pinner.PinPosition(scene.Tag).Value), 0.01f, "the pin is on the wall");
            yield return _driver.SqueezeGrip(scene.Left);
            Assert.IsNull(app.Pinner.MovingKey, "the grip cancels the move");
            Assert.AreEqual("Tag", app.Page, "the tag's sheet is back");
            Assert.IsTrue(app.Anchor.Shown, "and the panel stays: the grip was the move's cancel");
            StringAssert.StartsWith("not moved: chair stays where it was", app.Panel.Body.text);
            Assert.AreEqual(before, At(scene.Item));
            yield return null;
            Assert.Less(Vector3.Distance(before, app.Pinner.PinPosition(scene.Tag).Value), 1e-3f, "its pin is back where the tag is");

            // Back on the Moving page does the same.
            yield return Press(scene.Right, "Move");
            Assert.AreEqual("Moving", app.Page);
            yield return _driver.AimAt(scene.Right, target);
            yield return Press(scene.Right, "Back");
            Assert.IsNull(app.Pinner.MovingKey, "Back cancels the move");
            Assert.AreEqual("Tag", app.Page);
            Assert.AreEqual(before, At(scene.Item));
            CollectionAssert.AreEqual(new[] { DetectionPinner.PinMove.Unmoved, DetectionPinner.PinMove.Unmoved }, outcomes);
            Assert.IsFalse(scene.Item.Moved);
            CollectionAssert.DoesNotContain(app.Pinner.Book.Edits.Select(e => e.Action), "move");
        }

        [UnityTest]
        public IEnumerator AfterStop_Move_LeavesTheTag_AndTheSheetSaysWhy()
        {
            var scene = new TagScene();
            yield return LoadWithATag(scene);
            ScanApp app = scene.App;
            Vector3 before = At(scene.Item);
            // Stop: the scan's tags can still be renamed and the scan sent again, but they are moved while a scan records.
            app.Pinner.Book.Recording = false;
            app.Pinner.Book.Resavable = true;
            app.SetPhaseForTests(null);
            app.ShowTagForTests(scene.Tag);
            yield return null;

            yield return Press(scene.Right, "Move");
            Assert.IsNull(app.Pinner.MovingKey, "after Stop the ray is not armed");
            Assert.AreEqual("Tag", app.Page, "the sheet stays");
            StringAssert.StartsWith("tags move while a scan records: start a scan, then select a tag's pin and choose Move", app.Panel.Body.text);
            Assert.AreEqual(before, At(scene.Item));
        }

        [UnityTest]
        public IEnumerator OnTheAura_TheTagSheetHasMove_BesideDone()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Assert.IsFalse(app.Pinner.holdToMove, "the Aura's hand rays hold no pins either");
            IReadOnlyList<Button> sheet = app.ButtonsByPage()["Tag"];
            CollectionAssert.AreEqual(new[] { "Done", "Move", "Confirm", "Delete" }, sheet.Select(b => b.name).ToArray());
            Assert.AreEqual(new[] { "Back" }, app.ButtonsByPage()["Moving"].Select(b => b.name).ToArray());
            // Left to right, in one row.
            float[] xs = sheet.Select(b => ((RectTransform)b.transform).localPosition.x).ToArray();
            for (int i = 1; i < xs.Length; i++) Assert.Greater(xs[i], xs[i - 1], sheet[i].name + " is right of " + sheet[i - 1].name);
        }
    }
}
