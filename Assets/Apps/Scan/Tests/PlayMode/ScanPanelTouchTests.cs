using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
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
    /// The scan app's own scene, started as on a Quest 3, its panel held above the left controller and touched with the
    /// right one's tip: every button on every page is pressed by touch, every button has an icon, the buttons are as
    /// large and as far apart as Meta asks for hands, and the panel sits 10 cm farther from the body than it did.
    /// The buttons' own actions are replaced by a counter for the touch test, so nothing is sent to a server.
    /// </summary>
    public class ScanPanelTouchTests : InputTestFixture
    {
        private QuestInputDriver _driver;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        private static readonly Vector3 GripOffset = new Vector3(-0.15f, -0.45f, 0.4f);

        private IEnumerator LoadWithThePanelOnTheLeftController(System.Action<ScanApp, QuestInputDriver.Hand> ready)
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.Anchor.followTime = 0f;
            var left = _driver.AddTouchPlusController(right: false);
            yield return _driver.HoldGripAt(left, CompanionRig.Instance.Head.position + GripOffset);
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, app.Anchor.State);
            ready(app, left);
        }

        /// A tag in the book, so the tag page has an object to show (a person's tags are added while a scan records).
        private static string AddTag(ScanApp app, Vector3 where)
        {
            app.Pinner.Book.Recording = true;
            string key = app.Pinner.AddManualTag("chair", where, Vector3.up);
            Assert.IsNotNull(key, "the tag book took the tag");
            return key;
        }

        [UnityTest]
        public IEnumerator EveryButtonOnEveryPage_IsPressedByTouch()
        {
            ScanApp app = null;
            yield return LoadWithThePanelOnTheLeftController((a, _) => app = a);
            CompanionRig rig = CompanionRig.Instance;
            string tag = AddTag(app, rig.Head.position + new Vector3(0.5f, 0f, 1.5f));
            var right = _driver.AddTouchPlusController(right: true);
            // On /detect, Settings also has the buttons for its address.
            app.Pinner.backend = DetectionPinner.Backend.Detect;
            // The app stops refreshing (its own updates and the capture's events), so each page stays as shown while its
            // buttons are touched one by one.
            app.enabled = false;
            app.FrozenForTests = true;

            var pressed = new List<string>();
            var report = new StringBuilder();
            foreach (KeyValuePair<string, IReadOnlyList<Button>> page in app.ButtonsByPage())
            {
                ScanTestScene.ShowPage(app, page.Key, tag);
                yield return null;
                Assert.AreEqual(page.Key, app.Page, "the " + page.Key + " page opened");
                foreach (Button button in page.Value)
                {
                    // Start and Stop share a place: show only the one under test. Space Setup shows on headsets that
                    // can start it (not in the Editor), and a button that cannot be pressed now is made pressable.
                    foreach (Button other in page.Value) other.gameObject.SetActive(other == button || (other.name != "Start" && other.name != "Stop"));
                    button.gameObject.SetActive(true);
                    button.interactable = true;
                    int clicks = 0;
                    button.onClick.RemoveAllListeners();
                    button.onClick.AddListener(() => clicks++);
                    yield return null;
                    Assert.IsTrue(button.gameObject.activeInHierarchy && button.IsInteractable(), page.Key + "/" + button.name + " is not shown and pressable");
                    var trace = new StringBuilder();
                    yield return _driver.Touch(right, (RectTransform)button.transform, rig, trace: trace);
                    var icon = button.GetComponent<IconButton>();
                    Assert.AreEqual(1, clicks, page.Key + " / " + button.name + " was not pressed by touch; " + rig.RightPokePoint.Describe() +
                                               "; panel " + app.Anchor.Describe() + "; shown " + button.gameObject.activeInHierarchy +
                                               ", pressable " + button.IsInteractable() + "\n" + trace);
                    // The ray and trigger still press it, from a hand held away from the panel.
                    yield return _driver.AimAt(right, ((RectTransform)button.transform).TransformPoint(((RectTransform)button.transform).rect.center), rig);
                    yield return _driver.Click(right);
                    Assert.AreEqual(2, clicks, page.Key + " / " + button.name + " was not pressed by the ray: " + QuestInputDriver.Describe(rig, right));
                    pressed.Add(page.Key + "/" + button.name);
                    report.AppendLine(page.Key + " | " + button.name + " | \"" + (icon != null ? icon.Label.text : "") + "\" | " +
                                      (icon != null ? icon.IconId.ToString() : "-") + " | touch, ray | " + (icon != null ? icon.Tone.ToString() : ""));
                }
            }
            TestContext.WriteLine("page | button | label | icon | pressed by | tone\n" + report);
            Assert.AreEqual(app.ButtonsByPage().Values.Sum(b => b.Count), pressed.Count, "every button was touched");
            CollectionAssert.IsSubsetOf(new[] { "Main/Start", "Main/Stop", "Main/AddTag", "Main/Detect", "Main/SpaceSetup", "Main/Settings", "Main/Withdraw",
                                                "Consent/Allow", "Consent/Decline", "Settings/Back", "Settings/EditServer", "Settings/ResetServer",
                                                "Settings/Backend", "Settings/EditDetection", "Settings/ClearDetection",
                                                "Tag/Done", "Tag/Confirm", "Tag/Delete", "Tag/Row type", "Tag/Row name",
                                                "TagType/Back", "TagType/Other", "TagType/Group Furniture", "TagField/StepUp", "TagField/Done",
                                                "TagAdd/OwnField", "TagNewType/Type float", "Placing/Cancel" }, pressed);
        }

        [UnityTest]
        public IEnumerator TouchLocksThePanelInTheRoom_AndAPinchReturnsItToTheHand()
        {
            ScanApp app = null;
            QuestInputDriver.Hand left = null;
            yield return LoadWithThePanelOnTheLeftController((a, hand) => { app = a; left = hand; });
            var rig = CompanionRig.Instance;
            var right = _driver.AddHand(right: true);
            var button = (RectTransform)app.Panel.Content.Find("PanelAnchor");
            Assert.IsNotNull(button);
            Transform panel = app.Panel.transform;
            Pose locked = new Pose(panel.position, panel.rotation);
            app.Anchor.lostGrace = 0.05f;
            Assert.IsFalse(app.Anchor.Pinned);
            yield return _driver.Touch(right, button, rig);
            Assert.AreEqual(HandPanelAnchor.Placement.Pinned, app.Anchor.State, rig.RightPokePoint.Describe());
            Assert.IsTrue(rig.LeftPokePoint.Allowed && rig.RightPokePoint.Allowed, "both hands can touch a pinned menu");

            // Walk away, move the wrist beyond its usual hover hold, then lose wrist tracking.
            rig.transform.position += new Vector3(0.12f, 0f, -0.08f);
            rig.transform.rotation = Quaternion.Euler(0f, 12f, 0f);
            Vector3 grip = rig.Head.position + GripOffset + Vector3.down * 0.25f;
            yield return _driver.HoldGripAt(left, grip);
            _driver.SetUntracked(left);
            yield return new WaitForSecondsRealtime(0.1f);
            Assert.IsTrue(app.Anchor.Pinned && button.gameObject.activeInHierarchy);
            Assert.Less(Vector3.Distance(locked.position, panel.position), 0.001f);
            Assert.Less(Quaternion.Angle(locked.rotation, panel.rotation), 0.1f);

            yield return _driver.HoldGripAt(left, grip);
            Assert.IsTrue(app.Anchor.Pinned, "tracking recovery must not unpin the menu");
            Assert.Greater(Vector3.Distance(app.Anchor.Target().position, panel.position), 0.2f);
            yield return _driver.AimAt(right, button.TransformPoint(button.rect.center), rig);
            yield return _driver.Click(right);
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, app.Anchor.State, QuestInputDriver.Describe(rig, right));
            Assert.AreEqual(PanelHand.Left, app.Anchor.Hand);
            Assert.IsFalse(rig.LeftPokePoint.Allowed, "the holding hand cannot poke its own menu");
            Assert.Less(Vector3.Distance(app.Anchor.Target().position, panel.position), 0.005f);
        }

        [UnityTest]
        public IEnumerator EitherGripRecallsAPinnedPanel_ThenTheSameGripHidesIt()
        {
            ScanApp app = null;
            QuestInputDriver.Hand left = null;
            yield return LoadWithThePanelOnTheLeftController((a, hand) => { app = a; left = hand; });
            var right = _driver.AddTouchPlusController(right: true);
            yield return _driver.HoldGripAt(right, CompanionRig.Instance.Head.position + new Vector3(0.15f, -0.45f, 0.4f));
            var button = (RectTransform)app.Panel.Content.Find("PanelAnchor");
            foreach (var hand in new[] { left, right })
            {
                yield return _driver.AimAt(right, button.TransformPoint(button.rect.center));
                yield return _driver.Click(right);
                Assert.IsTrue(app.Anchor.Pinned);
                yield return _driver.SqueezeGrip(hand);
                Assert.AreEqual(HandPanelAnchor.Placement.OnHand, app.Anchor.State);
                Assert.AreEqual(hand.Right ? PanelHand.Right : PanelHand.Left, app.Anchor.Hand);
                Assert.Less(Vector3.Distance(app.Anchor.Target().position, app.Panel.transform.position), 0.005f);
            }
            yield return _driver.SqueezeGrip(right);
            Assert.AreEqual(HandPanelAnchor.Placement.Hidden, app.Anchor.State);
            Assert.IsFalse(app.Anchor.Pinned);
        }

        [UnityTest]
        public IEnumerator APin_IsSelectedByTouch()
        {
            ScanApp app = null;
            yield return LoadWithThePanelOnTheLeftController((a, _) => app = a);
            CompanionRig rig = CompanionRig.Instance;
            Vector3 where = rig.Head.position + new Vector3(0.25f, -0.2f, 0.55f);
            string tag = AddTag(app, where);
            string selected = null;
            app.Pinner.PinSelected += key => selected = key;
            Button card = null;
            float until = Time.realtimeSinceStartup + 5f;
            while (card == null && Time.realtimeSinceStartup < until)
            {
                GameObject pin = GameObject.Find("Pin " + tag);
                card = pin != null ? pin.GetComponentInChildren<Button>() : null;
                yield return null;
            }
            Assert.IsNotNull(card, "the tag has a pin with a card");
            yield return null; // the card turns to face the viewer in LateUpdate
            var right = _driver.AddTouchPlusController(right: true);
            yield return _driver.Touch(right, (RectTransform)card.transform, rig);
            Assert.AreEqual(tag, selected, "touching the pin's card selects its object: " + rig.RightPokePoint.Describe());
            selected = null;
            yield return _driver.AimAt(right, card.transform.position, rig);
            yield return _driver.Click(right);
            Assert.AreEqual(tag, selected, "and its ray still does: " + QuestInputDriver.Describe(rig, right));
            Assert.AreEqual(UiIcon.Chair, card.GetComponentInParent<Companion.Perception.PinView>().IconShown, "the card shows the object's kind");
        }

        [UnityTest]
        public IEnumerator EveryButton_HasAnIcon_AndALabel()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            foreach (KeyValuePair<string, IReadOnlyList<Button>> page in app.ButtonsByPage())
            {
                foreach (Button button in page.Value)
                {
                    var icon = button.GetComponent<IconButton>();
                    Assert.IsNotNull(icon, page.Key + "/" + button.name + " is not an icon button");
                    Assert.AreNotEqual(UiIcon.None, icon.IconId, page.Key + "/" + button.name + " has no icon");
                    Assert.IsNotNull(icon.Icon.sprite, page.Key + "/" + button.name);
                    Assert.IsNotEmpty(icon.Label.text, page.Key + "/" + button.name + " has no label");
                }
            }
            Assert.AreEqual(UiIcon.Record, ScanTestScene.FindButton("Start").GetComponent<IconButton>().IconId);
            Assert.AreEqual(ButtonTone.Primary, ScanTestScene.FindButton("Start").GetComponent<IconButton>().Tone);
            Assert.AreEqual(ButtonTone.Caution, ScanTestScene.FindButton("Withdraw").GetComponent<IconButton>().Tone, "it deletes on the server");
        }

        /// Meta's sizes for hands: each button at least 22 mm and 2.5 degrees where the hand panel is read, 12 mm apart.
        private static void AssertSizedAndSpacedForHands(string page, IEnumerable<Button> buttons)
        {
            float distance = PanelStyle.HandheldDistance;
            var rects = new List<KeyValuePair<string, Rect>>();
            foreach (Button button in buttons)
            {
                var rt = (RectTransform)button.transform;
                Rect r = rt.rect;
                r.position += (Vector2)rt.localPosition;
                Assert.GreaterOrEqual(Mathf.Min(r.width, r.height), 22f, page + "/" + button.name + ": Meta's 22 mm minimum target for hands");
                float degrees = 2f * Mathf.Atan(Mathf.Min(r.width, r.height) * 0.001f * 0.5f / distance) * Mathf.Rad2Deg;
                Assert.GreaterOrEqual(degrees, 2.5f, page + "/" + button.name + ": at least 2.5 degrees at " + distance + " m");
                if (button.name != "Stop") rects.Add(new KeyValuePair<string, Rect>(button.name, r)); // Stop takes Start's place
            }
            for (int i = 0; i < rects.Count; i++)
            for (int j = i + 1; j < rects.Count; j++)
            {
                Rect a = rects[i].Value, b = rects[j].Value;
                float gapX = Mathf.Max(b.xMin - a.xMax, a.xMin - b.xMax);
                float gapY = Mathf.Max(b.yMin - a.yMax, a.yMin - b.yMax);
                Assert.GreaterOrEqual(Mathf.Max(gapX, gapY), 12f - 1e-3f, page + ": " + rects[i].Key + " and " + rects[j].Key + " are closer than Meta's 12 mm");
            }
        }

        [UnityTest]
        public IEnumerator TheButtons_AreAsLargeAndAsFarApart_AsMetaAsksForHands()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Button anchor = app.Panel.Content.Find("PanelAnchor").GetComponent<Button>();
            foreach (KeyValuePair<string, IReadOnlyList<Button>> page in app.ButtonsByPage())
            {
                if (page.Key != "Settings")
                {
                    AssertSizedAndSpacedForHands(page.Key, page.Value.Append(anchor));
                    continue;
                }
                // Settings has two layouts: on /detect the detection address's buttons join the tagging service's row.
                foreach (DetectionPinner.Backend backend in new[] { DetectionPinner.Backend.Infer, DetectionPinner.Backend.Detect })
                {
                    app.Pinner.backend = backend;
                    app.ShowForTests(page.Key);
                    CollectionAssert.AreEquivalent(backend == DetectionPinner.Backend.Detect ? new string[0] : new[] { "EditDetection", "ClearDetection" },
                                                   page.Value.Where(b => !b.gameObject.activeSelf).Select(b => b.name), "hidden on " + backend);
                    AssertSizedAndSpacedForHands(page.Key + " on /" + backend, page.Value.Where(b => b.gameObject.activeSelf).Append(anchor));
                }
            }
            RectTransform panel = (RectTransform)app.Panel.transform;
            Assert.AreEqual(ScanApp.HandPanelSize, panel.rect.size);
            Assert.IsFalse(app.Panel.OnScreen, "headsets keep their hand panel: a screen overlay never reaches the eye buffers");
            Assert.AreEqual(RenderMode.WorldSpace, app.Panel.Canvas.renderMode);
            Assert.IsNull(app.Dock, "the phone's dock is the phone's");
        }

        [UnityTest]
        public IEnumerator ThePanel_SitsCloserToTheHand_ThanFromNovember29()
        {
            ScanApp app = null;
            yield return LoadWithThePanelOnTheLeftController((a, _) => app = a);
            CompanionRig rig = CompanionRig.Instance;
            Vector3 head = rig.Head.position, grip = rig.LeftGrip.position;
            float height = app.Anchor.PanelHeight;
            Assert.AreEqual(ScanApp.PanelLift, app.Anchor.lift, "Scan sets its own lift on the anchor");
            Assert.AreEqual(ScanApp.PanelOutward, app.Anchor.outward, "and its own outward");
            // From 2026-11-29 to 2026-12-05 the panel sat at core's 7 cm lift and its "10 cm farther" outward.
            Pose before = HandPanelPlacement.AboveHand(grip, head, height, 0.07f, HandPanelPlacement.DefaultOutward);
            Pose now = HandPanelPlacement.AboveHand(grip, head, height, ScanApp.PanelLift, ScanApp.PanelOutward);
            Assert.Less(Vector3.Distance(now.position, app.Panel.transform.position), 0.005f, "the panel is where the new placement puts it");
            float Flat(Vector3 p) => new Vector2(p.x - head.x, p.z - head.z).magnitude;
            Assert.AreEqual(0.05f, before.position.y - app.Panel.transform.position.y, 0.005f, "5 cm lower");
            Assert.AreEqual(0.05f, Flat(before.position) - Flat(app.Panel.transform.position), 0.005f, "5 cm nearer along the floor");
            TestContext.WriteLine("grip {0} m from the eyes: panel centre {1:0.000} m away before, {2:0.000} m now",
                                  Vector3.Distance(head, grip).ToString("0.000"), Vector3.Distance(head, before.position), Vector3.Distance(head, app.Panel.transform.position));
        }

        [UnityTest]
        public IEnumerator TheOutline_IsDrawnForTrackedHands_InTheScanScene()
        {
            var hands = new QuestInputDriver.FakeHands();
            HandJoints.OverrideForTests = hands;
            try
            {
                yield return ScanTestScene.Load(CompanionDevice.Quest3);
                yield return ScanTestScene.WaitForButton("Settings");
                yield return null;
                Assert.IsNotNull(CompanionRig.Instance.Outline);
                Assert.IsTrue(CompanionRig.Instance.Outline.IsShown(true));
                Assert.IsTrue(CompanionRig.Instance.Outline.IsShown(false));
            }
            finally
            {
                HandJoints.OverrideForTests = null;
            }
        }
    }
}
