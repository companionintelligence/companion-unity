using System.Collections;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>
    /// Presses a world panel's button through the Quest rig the way a Quest 3 does it: Unity's OpenXR plug-in creates
    /// one Input System device per active interaction profile (Touch, Touch Plus or the hand), the rig's bindings
    /// drive the ray's pose and select from it, the XR UI input module turns the ray into pointer events. Each test
    /// adds those devices, aims the ray at the button and presses; the button must click exactly once.
    /// </summary>
    public class QuestRigUiInputTests : InputTestFixture
    {
        private GameObject _root;
        private CompanionRig _rig;
        private WorldPanel _panel;
        private Button _button;
        private int _clicks;
        private QuestInputDriver _driver;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
            _clicks = 0;
        }

        public override void TearDown()
        {
            if (_root != null) Object.DestroyImmediate(_root);
            QuestInputDriver.DestroyEventSystems();
            _anchor = null;
            base.TearDown();
        }

        private IEnumerator BuildRigAndPanel()
        {
            _rig = QuestInputDriver.BuildQuestRig(out _root);
            _panel = WorldPanel.Create("Companion Scan", new Vector2(900f, 780f), DisplayKind.VideoPassthrough, _rig.Camera);
            _panel.transform.SetParent(_root.transform, false);
            _panel.follow = false;
            // The scan app's first row: four buttons along the bottom of the panel's content.
            _button = WorldUi.AddButton(_panel.Content, "Start", "Start scan", _panel.Theme, 26);
            WorldUi.Stretch((RectTransform)_button.transform, new Vector2(0f, 0f), new Vector2(0.25f, 0f), new Vector2(4f, 0f), new Vector2(-4f, 60f));
            _button.onClick.AddListener(() => _clicks++);
            // LateUpdate puts the panel in front of the camera; the deferred UI registration finishes a frame later.
            for (int i = 0; i < 3; i++) yield return null;
        }

        [UnityTest]
        public IEnumerator TheRaysReach20m_UntilAnAppAsksForMore()
        {
            yield return BuildRigAndPanel();
            Assert.AreEqual(CompanionRig.DefaultRayReach, _rig.RightRay.maxRaycastDistance);
            Assert.AreEqual(CompanionRig.DefaultRayReach, _rig.LeftRay.maxRaycastDistance);
            // Compass asks for its farthest label's distance and a little more.
            _rig.RayReach = 70f;
            Assert.AreEqual(70f, _rig.RightRay.maxRaycastDistance);
            Assert.AreEqual(70f, _rig.LeftRay.maxRaycastDistance);
        }

        [UnityTest]
        public IEnumerator TouchController_RightTrigger_ClicksTheButton()
        {
            yield return BuildRigAndPanel();
            var hand = _driver.AddTouchController(right: true);
            yield return _driver.AimAt(hand, _button.transform.position);
            yield return _driver.Click(hand);
            Assert.AreEqual(1, _clicks, QuestInputDriver.Describe(_rig, hand));
        }

        [UnityTest]
        public IEnumerator TouchController_LeftTrigger_ClicksTheButton()
        {
            yield return BuildRigAndPanel();
            var hand = _driver.AddTouchController(right: false);
            yield return _driver.AimAt(hand, _button.transform.position);
            yield return _driver.Click(hand);
            Assert.AreEqual(1, _clicks, QuestInputDriver.Describe(_rig, hand));
        }

        [UnityTest]
        public IEnumerator TouchPlusController_RightTrigger_ClicksTheButton()
        {
            yield return BuildRigAndPanel();
            var hand = _driver.AddTouchPlusController(right: true);
            yield return _driver.AimAt(hand, _button.transform.position);
            yield return _driver.Click(hand);
            Assert.AreEqual(1, _clicks, QuestInputDriver.Describe(_rig, hand));
        }

        [UnityTest]
        public IEnumerator TheInputLog_CountsTheClick()
        {
            yield return BuildRigAndPanel();
            Assert.IsNotNull(_rig.Diagnostics, "headset rigs log their input path");
            var hand = _driver.AddTouchPlusController(right: true);
            yield return _driver.AimAt(hand, _button.transform.position);
            yield return _driver.Click(hand);
            Assert.AreEqual(1, _rig.Diagnostics.Clicks);
            StringAssert.Contains("over Start", _rig.Diagnostics.DescribeState() + " " + _rig.Diagnostics.LastState);
        }

        [UnityTest]
        public IEnumerator EachHandFollowsOneTrackedDevice_AndSwitchesOnlyWhenItIsLost()
        {
            yield return BuildRigAndPanel();
            var selector = _rig.RightRay.GetComponent<HandDeviceSelector>();
            Assert.IsNotNull(selector);
            var controller = _driver.AddTouchPlusController(right: true);
            yield return _driver.AimAt(controller, _button.transform.position);
            Assert.AreSame(controller.Device, selector.Current);

            var hand = _driver.AddHand(right: true);
            yield return _driver.AimAt(hand, _button.transform.position + Vector3.up * 2f);
            Assert.AreSame(controller.Device, selector.Current, "keeps its device while that stays tracked");

            _driver.SetUntracked(controller);
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreSame(hand.Device, selector.Current, "moves to the hand once the controller is put down");
            // The ray follows the hand now, which points above the panel: a pinch presses nothing.
            yield return _driver.Click(hand);
            Assert.AreEqual(0, _clicks, QuestInputDriver.Describe(_rig, hand));
        }

        [UnityTest]
        public IEnumerator TrackedHand_Pinch_ClicksTheButton()
        {
            yield return BuildRigAndPanel();
            var hand = _driver.AddHand(right: true);
            yield return _driver.AimAt(hand, _button.transform.position);
            yield return _driver.Click(hand);
            Assert.AreEqual(1, _clicks, QuestInputDriver.Describe(_rig, hand));
        }

        [UnityTest]
        public IEnumerator UntrackedHandBesideATrackedController_ControllerStillClicks()
        {
            yield return BuildRigAndPanel();
            var idleHand = _driver.AddHand(right: true);
            _driver.SetUntracked(idleHand);
            var controller = _driver.AddTouchPlusController(right: true);
            yield return _driver.AimAt(controller, _button.transform.position);
            yield return _driver.Click(controller);
            Assert.AreEqual(1, _clicks, QuestInputDriver.Describe(_rig, controller));
        }

        [UnityTest]
        public IEnumerator RayPointingAway_DoesNotClick()
        {
            yield return BuildRigAndPanel();
            var hand = _driver.AddTouchPlusController(right: true);
            yield return _driver.AimAt(hand, _button.transform.position + Vector3.right * 3f);
            yield return _driver.Click(hand);
            Assert.AreEqual(0, _clicks);
        }

        // ── The hand panel ───────────────────────────────────────────────────────────────────────────────────────────

        private HandPanelAnchor _anchor;

        /// A hand panel as the scan app makes it: 26 by 21.5 cm, millimetre text, a Start button in its bottom row.
        private IEnumerator BuildRigAndHandPanel()
        {
            _rig = QuestInputDriver.BuildQuestRig(out _root);
            _panel = WorldPanel.Create("Companion Scan", new Vector2(260f, 215f), DisplayKind.VideoPassthrough, _rig.Camera, PanelStyle.Handheld);
            _panel.transform.SetParent(_root.transform, false);
            _button = WorldUi.AddButton(_panel.Content, "Start", "Start scan", _panel.Theme, 7);
            WorldUi.Stretch((RectTransform)_button.transform, new Vector2(0f, 0f), new Vector2(0.5f, 0f), new Vector2(1.5f, 0f), new Vector2(-1.5f, 22.5f));
            _button.onClick.AddListener(() => _clicks++);
            _anchor = HandPanelAnchor.Attach(_panel, _rig, PanelHand.Left, shown: true);
            _anchor.followTime = 0f; // catch up at once, so a test can read where it went
            for (int i = 0; i < 3; i++) yield return null;
        }

        private Vector3 HeadPlus(Vector3 offset) => _rig.Head.position + offset;

        [UnityTest]
        public IEnumerator HandPanel_StartsInFront_ThenHoversAboveItsTrackedHand_FacingTheEyes()
        {
            yield return BuildRigAndHandPanel();
            Assert.AreEqual(HandPanelAnchor.Placement.InFront, _anchor.State, "shown before any hand is tracked: in front, once");
            Assert.IsTrue(_button.gameObject.activeInHierarchy);

            var left = _driver.AddTouchPlusController(right: false);
            Vector3 grip = HeadPlus(new Vector3(-0.15f, -0.45f, 0.4f));
            yield return _driver.HoldGripAt(left, grip);
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, _anchor.State);
            Assert.AreEqual(PanelHand.Left, _anchor.Hand);
            Pose target = HandPanelPlacement.AboveHand(_rig.LeftGrip.position, _rig.Head.position, _anchor.PanelHeight, _anchor.lift, _anchor.outward);
            Assert.Less(Vector3.Distance(target.position, _panel.transform.position), 0.01f, "above the left grip: " + _anchor.Describe());
            Assert.Greater(_panel.transform.position.y - _anchor.PanelHeight * 0.5f, _rig.LeftGrip.position.y, "its lower edge clears the hand");
            Assert.Greater(Vector3.Dot(_panel.transform.forward, (_panel.transform.position - _rig.Head.position).normalized), 0.99f, "faces the eyes");

            // It follows the hand.
            yield return _driver.HoldGripAt(left, grip + new Vector3(0.1f, 0.05f, 0f));
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual(grip.x + 0.1f, _rig.LeftGrip.position.x, 1e-3f);
            Assert.Less(Vector3.Distance(_anchor.Target().position, _panel.transform.position), 0.01f, "it followed: " + _anchor.Describe());
        }

        [UnityTest]
        public IEnumerator Grips_ShowMoveAndHideThePanel_WithASoundAndAPulseInThatHand()
        {
            yield return BuildRigAndHandPanel();
            var left = _driver.AddTouchPlusController(right: false);
            var right = _driver.AddTouchPlusController(right: true);
            yield return _driver.HoldGripAt(left, HeadPlus(new Vector3(-0.15f, -0.45f, 0.4f)));
            yield return _driver.HoldGripAt(right, HeadPlus(new Vector3(0.15f, -0.45f, 0.4f)));
            Assert.AreEqual(PanelHand.Left, _anchor.Hand);
            var pulses = new System.Collections.Generic.List<bool>();
            _rig.Haptics.Pulsed += (isLeft, amplitude, seconds) => pulses.Add(isLeft);
            int sounds = _rig.Sounds.Played;

            yield return _driver.SqueezeGrip(right);
            Assert.AreEqual(PanelHand.Right, _anchor.Hand, "the right grip takes the panel");
            Assert.IsTrue(_anchor.Shown);
            Assert.Greater(_panel.transform.position.x, _rig.Head.position.x, "now above the right hand");
            CollectionAssert.Contains(pulses, false, "a pulse in the right hand");
            Assert.AreEqual(UiSound.Show, _rig.Sounds.Last);

            yield return _driver.SqueezeGrip(right);
            Assert.IsFalse(_anchor.Shown, "the same grip again hides it");
            Assert.AreEqual(HandPanelAnchor.Placement.Hidden, _anchor.State);
            Assert.IsFalse(_button.gameObject.activeInHierarchy, "a hidden panel's buttons are gone");
            Assert.AreEqual(UiSound.Hide, _rig.Sounds.Last);

            // A sound repeats only after its minimum gap: test frames are far shorter than a person's squeezes.
            yield return new WaitForSecondsRealtime(UiSounds.MinGap(UiSound.Show) + 0.05f);
            yield return _driver.SqueezeGrip(left);
            Assert.IsTrue(_anchor.Shown);
            Assert.AreEqual(PanelHand.Left, _anchor.Hand);
            Assert.IsTrue(_button.gameObject.activeInHierarchy);
            Assert.AreEqual(3, _anchor.Toggles);
            Assert.AreEqual(3, _rig.Sounds.Played - sounds, "show, hide, show");
            Assert.AreEqual(UiSound.Show, _rig.Sounds.Last);
            CollectionAssert.Contains(pulses, true, "a pulse in the left hand");
        }

        [UnityTest]
        public IEnumerator LeftMenuButton_TogglesLikeTheLeftGrip()
        {
            yield return BuildRigAndHandPanel();
            var left = _driver.AddTouchController(right: false);
            yield return _driver.HoldGripAt(left, HeadPlus(new Vector3(-0.15f, -0.45f, 0.4f)));
            yield return _driver.PressMenu(left);
            Assert.IsFalse(_anchor.Shown);
            yield return _driver.PressMenu(left);
            Assert.IsTrue(_anchor.Shown);
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, _anchor.State);
        }

        [UnityTest]
        public IEnumerator TrackedHand_PalmUpPinch_TogglesThePanel()
        {
            yield return BuildRigAndHandPanel();
            var hand = _driver.AddHand(right: false);
            yield return _driver.HoldGripAt(hand, HeadPlus(new Vector3(-0.15f, -0.45f, 0.4f)));
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, _anchor.State, "a tracked hand holds the panel too");
            var aim = _driver.AddMetaAimHand(right: false);
            yield return _driver.MenuGesture(aim);
            Assert.IsFalse(_anchor.Shown, "the palm-up pinch hides it");
            yield return _driver.MenuGesture(aim);
            Assert.IsTrue(_anchor.Shown, "and shows it again");
            Assert.AreEqual(PanelHand.Left, _anchor.Hand);
        }

        [UnityTest]
        public IEnumerator RightTrigger_PressesTheHandPanel_WhichHoldsStillUnderTheRay()
        {
            yield return BuildRigAndHandPanel();
            _anchor.hoverHold = 0.05f;
            var left = _driver.AddTouchPlusController(right: false);
            Vector3 grip = HeadPlus(new Vector3(-0.15f, -0.45f, 0.4f));
            yield return _driver.HoldGripAt(left, grip);
            var right = _driver.AddTouchPlusController(right: true);
            yield return _driver.AimAt(right, _button.transform.position);
            Assert.IsTrue(_anchor.RayOnPanel(), "the right ray is on the panel: " + QuestInputDriver.Describe(_rig, right));
            Vector3 before = _panel.transform.position;

            // The holding hand drifts a few centimetres: the panel stays put under the ray.
            yield return _driver.HoldGripAt(left, grip + new Vector3(0.04f, 0.02f, 0f));
            Assert.IsTrue(_anchor.Held);
            Assert.Less(Vector3.Distance(before, _panel.transform.position), 1e-4f, "held still while a ray is on it");
            yield return _driver.Click(right);
            Assert.AreEqual(1, _clicks, QuestInputDriver.Describe(_rig, right));
            Assert.AreEqual(UiSound.Click, _rig.Sounds.Last);

            // The ray leaves: the panel catches up with its hand.
            yield return _driver.AimAt(right, _button.transform.position + Vector3.right * 3f);
            yield return new WaitForSecondsRealtime(0.1f);
            for (int i = 0; i < 3; i++) yield return null;
            Assert.IsFalse(_anchor.Held);
            Assert.Less(Vector3.Distance(_anchor.Target().position, _panel.transform.position), 0.01f);
        }

        [UnityTest]
        public IEnumerator APanelWhoseHandIsLost_WaitsOutOfSight_AndComesBack()
        {
            yield return BuildRigAndHandPanel();
            _anchor.lostGrace = 0.05f;
            var left = _driver.AddTouchPlusController(right: false);
            Vector3 grip = HeadPlus(new Vector3(-0.15f, -0.45f, 0.4f));
            yield return _driver.HoldGripAt(left, grip);
            _driver.SetUntracked(left);
            yield return new WaitForSecondsRealtime(0.1f);
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual(HandPanelAnchor.Placement.Parked, _anchor.State, "not left hanging where the person walks");
            Assert.IsFalse(_button.gameObject.activeInHierarchy);
            Assert.IsTrue(_anchor.Shown, "still shown: it comes back with the hand");
            yield return _driver.HoldGripAt(left, grip);
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, _anchor.State);
            Assert.IsTrue(_button.gameObject.activeInHierarchy);
        }

        [UnityTest]
        public IEnumerator UiPress_PulsesThePressingController_AndClicks()
        {
            yield return BuildRigAndPanel();
            var hand = _driver.AddTouchPlusController(right: true);
            var pulses = new System.Collections.Generic.List<bool>();
            _rig.Haptics.Pulsed += (isLeft, amplitude, seconds) => pulses.Add(isLeft);
            yield return _driver.AimAt(hand, _button.transform.position);
            yield return _driver.Click(hand);
            Assert.AreEqual(1, _clicks);
            Assert.IsNotEmpty(pulses, "a hover tick and a press pulse");
            CollectionAssert.DoesNotContain(pulses, true, "only the right controller vibrates");
            Assert.AreEqual(UiSound.Click, _rig.Sounds.Last);
        }

        [UnityTest]
        public IEnumerator TrackedHand_Press_ClicksWithASound_AndNoPulse()
        {
            yield return BuildRigAndPanel();
            var hand = _driver.AddHand(right: true);
            yield return _driver.AimAt(hand, _button.transform.position);
            yield return _driver.Click(hand);
            Assert.AreEqual(1, _clicks);
            Assert.AreEqual(0, _rig.Haptics.Sent, "hands have no motor");
            Assert.AreEqual(UiSound.Click, _rig.Sounds.Last, "so the sound is the confirmation");
        }

        [UnityTest]
        public IEnumerator TheRaysRegisterWithTheOnlyEventSystem()
        {
            yield return BuildRigAndPanel();
            var systems = Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include);
            Assert.AreEqual(1, systems.Length, "the rig and XRI must share one EventSystem: " +
                                               string.Join(", ", systems.Select(s => s.name + (s == EventSystem.current ? " (current)" : ""))));
            var module = systems[0].GetComponent<XRUIInputModule>();
            Assert.IsNotNull(module);
            Assert.IsTrue(module.GetTrackedDeviceModel(_rig.RightRay, out _), "the right ray is registered with the module");
            Assert.IsTrue(module.GetTrackedDeviceModel(_rig.LeftRay, out _), "the left ray is registered with the module");
        }
    }
}
