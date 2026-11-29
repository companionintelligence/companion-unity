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
