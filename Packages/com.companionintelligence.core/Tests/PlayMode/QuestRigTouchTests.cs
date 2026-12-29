using System.Collections;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Hands.ProviderImplementation;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>
    /// Touch on the Quest rig: a controller's tip or a fingertip pushes through a button's face and presses it (XR
    /// Interaction Toolkit's UI poke through the canvas's tracked-device raycaster), the same hand's ray stands down
    /// meanwhile, the hand panel holds still for it and cannot be touched by its own hand, and a tracked hand's outline
    /// is drawn whatever else is going on.
    /// </summary>
    public class QuestRigTouchTests : InputTestFixture
    {
        private GameObject _root;
        private CompanionRig _rig;
        private WorldPanel _panel;
        private Button _button;
        private int _clicks;
        private QuestInputDriver _driver;
        private HandPanelAnchor _anchor;
        private QuestInputDriver.FakeHands _hands;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
            _clicks = 0;
        }

        public override void TearDown()
        {
            HandJoints.OverrideForTests = null;
            if (_root != null) Object.DestroyImmediate(_root);
            QuestInputDriver.DestroyEventSystems();
            _anchor = null;
            base.TearDown();
        }

        /// A panel in front of the eyes at arm's length, a 30 mm button in its bottom row.
        private IEnumerator BuildRigAndPanel(CompanionDevice device = CompanionDevice.Quest3)
        {
            _rig = QuestInputDriver.BuildRig(device, out _root);
            _panel = WorldPanel.Create("Companion Scan", new Vector2(300f, 260f), DisplayKind.VideoPassthrough, _rig.Camera, PanelStyle.Handheld);
            _panel.transform.SetParent(_root.transform, false);
            _panel.distance = 0.5f;
            _panel.follow = false;
            _button = WorldUi.AddButton(_panel.Content, "Start", "Start scan", _panel.Theme, 9, UiIcon.Record, ButtonTone.Primary, 13f, 6f);
            WorldUi.Stretch((RectTransform)_button.transform, new Vector2(0f, 0f), new Vector2(1f / 3f, 0f), new Vector2(0f, 0f), new Vector2(-8f, 30f));
            _button.onClick.AddListener(() => _clicks++);
            for (int i = 0; i < 3; i++) yield return null;
        }

        /// The scan app's hand panel on the left controller.
        private IEnumerator BuildRigAndHandPanel(QuestInputDriver.Hand holder)
        {
            yield return BuildRigAndPanel();
            _anchor = HandPanelAnchor.Attach(_panel, _rig, PanelHand.Left, shown: true);
            _anchor.followTime = 0f;
            yield return _driver.HoldGripAt(holder, _rig.Head.position + new Vector3(-0.15f, -0.45f, 0.4f));
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, _anchor.State);
        }

        private RectTransform Target => (RectTransform)_button.transform;

        private IEnumerator BuildAuraWrist()
        {
            yield return BuildRigAndPanel(CompanionDevice.XrealAura);
            _anchor = HandPanelAnchor.Attach(_panel, _rig);
            for (int i = 0; i < 3; ++i) yield return null;
        }

        [UnityTest]
        public IEnumerator Aura_OneTouchCannotPressTheButtonThatReplacesIt()
        {
            yield return BuildAuraWrist();
            var hand = _driver.AddHand(right: true);
            int nextClicks = 0, downs = 0, blocked = 0;
            var next = WorldUi.AddButton(_panel.Content, "Cancel", "Cancel", _panel.Theme, 9, UiIcon.Back, ButtonTone.Normal, 13f, 6f);
            var nextRect = (RectTransform)next.transform;
            WorldUi.Stretch(nextRect, Target.anchorMin, Target.anchorMax, Target.offsetMin, Target.offsetMax);
            next.onClick.AddListener(() => nextClicks++);
            next.gameObject.SetActive(false);
            _button.onClick.AddListener(() =>
            {
                _button.gameObject.SetActive(false);
                next.gameObject.SetActive(true);
            });
            Object.FindAnyObjectByType<XRUIInputModule>().pointerDown += (target, data) =>
            {
                if (target != next.gameObject) return;
                downs++;
                if (!data.eligibleForClick) blocked++;
            };

            Vector3 centre = Target.TransformPoint(Target.rect.center);
            Vector3 into = Target.forward;
            // Two real XRI presses. Lift only 1 cm between them, even while waiting for the toolkit's
            // velocity window to clear. The second down must be consumed before any button handles it.
            for (int tap = 0; tap < 2; tap++)
            {
                float from = tap == 0 ? 0.045f : 0.01f;
                for (int i = 0; i < QuestInputDriver.RestFrames; i++)
                    yield return _driver.HoldTipAt(hand, centre - into * from, into);
                for (int i = 0; i <= 16; i++)
                {
                    float z = i < 8 ? Mathf.Lerp(-from, 0.009f, i / 8f) : Mathf.Lerp(0.009f, -0.01f, (i - 8) / 8f);
                    yield return _driver.HoldTipAt(hand, centre + into * z, into);
                }
            }
            yield return null;
            Assert.AreEqual(1, _clicks);
            Assert.AreEqual(1, downs, "the second contact reached the replacement button");
            Assert.AreEqual(1, blocked, "the same fingertip cannot activate a new page before lifting");
            Assert.AreEqual(0, nextClicks);
            yield return _driver.Touch(hand, nextRect);
            Assert.AreEqual(1, nextClicks, "a deliberate new tap must work");
        }

        [UnityTest]
        public IEnumerator Aura_PinchNearTheWrist_IsNotBlockedByHover_AndOneFrameOfChatterCannotRepeatIt()
        {
            yield return BuildAuraWrist();
            var right = _driver.AddHand(right: true);
            Vector3 centre = Target.TransformPoint(Target.rect.center);
            for (int i = 0; i < 7; i++)
                yield return _driver.HoldTipAt(right, centre - Target.forward * (0.08f - 0.002f * i), Target.forward);
            Assert.IsTrue(_anchor.RayOnPanel(), QuestInputDriver.Describe(_rig, right));
            Assert.IsFalse(_rig.RightRay.IsBlockedByInteractionWithinGroup());

            Set(right.SelectValue, 1f);
            Press(right.Select);
            for (int i = 0; i < 3; i++) yield return null;
            Set(right.SelectValue, 0f);
            Release(right.Select);
            yield return null;
            yield return _driver.Click(right);
            Assert.AreEqual(1, _clicks, "a one-frame release followed by another down is still one pinch");
            yield return _driver.Click(right);
            Assert.AreEqual(2, _clicks, "a new pinch after opening the hand is accepted");
        }

        [UnityTest]
        public IEnumerator Aura_TrackingLossDoesNotClickOrKeepThePanelHeldByAStaleRay()
        {
            yield return BuildAuraWrist();
            var right = _driver.AddHand(right: true);
            yield return _driver.AimAt(right, Target.TransformPoint(Target.rect.center));
            Assert.IsTrue(_anchor.RayOnPanel());
            Set(right.SelectValue, 1f);
            Press(right.Select);
            for (int i = 0; i < 3; i++) yield return null;
            // Preserve the last valid pose as a runtime can do when the hand leaves view.
            Release(right.IsTracked);
            Set(right.TrackingState, 0);
            Set(right.SelectValue, 0f);
            Release(right.Select);
            for (int i = 0; i < 3; i++) yield return null;
            Assert.IsFalse(_anchor.RayOnPanel());
            Assert.AreEqual(0, _clicks);
            yield return _driver.AimAt(right, Target.TransformPoint(Target.rect.center));
            yield return _driver.Click(right);
            Assert.AreEqual(1, _clicks);
        }

        [UnityTest]
        public IEnumerator AControllersTip_PressesAButton_ByTouchingIt()
        {
            yield return BuildRigAndPanel();
            var right = _driver.AddTouchPlusController(right: true);
            yield return _driver.Touch(right, Target);
            Assert.AreEqual(1, _clicks, "the tip pushed through the button: " + QuestInputDriver.Describe(_rig, right) + "; " + _rig.RightPokePoint.Describe());
            Assert.AreEqual(PokePoint.Source.Controller, _rig.RightPokePoint.Current);
            Assert.AreEqual(1, _rig.Diagnostics.Clicks);
        }

        [UnityTest]
        public IEnumerator ALeftControllersTip_PressesAButtonToo()
        {
            yield return BuildRigAndPanel();
            var left = _driver.AddTouchController(right: false);
            yield return _driver.Touch(left, Target);
            Assert.AreEqual(1, _clicks, _rig.LeftPokePoint.Describe());
        }

        [UnityTest]
        public IEnumerator ATrackedHandsFingertip_PressesAButton()
        {
            yield return BuildRigAndPanel();
            var hand = _driver.AddHand(right: true);
            yield return _driver.Touch(hand, Target);
            Assert.AreEqual(1, _clicks, _rig.RightPokePoint.Describe());
            Assert.AreEqual(PokePoint.Source.HandProfile, _rig.RightPokePoint.Current, "the Hand Interaction profile's poke pose");
            Assert.IsFalse(_rig.Outline.IsTipShown(false), "the fingertip marker is specific to Aura");
            Assert.AreEqual(0, _rig.Haptics.Sent, "hands have no motor: the click sound confirms it");
            Assert.AreEqual(UiSound.Click, _rig.Sounds.Last);
        }

        [UnityTest]
        public IEnumerator AnXrHandsFingertip_PressesAButton_AndIsPreferred()
        {
            yield return BuildRigAndPanel();
            _hands = new QuestInputDriver.FakeHands { LeftTracked = false };
            HandJoints.OverrideForTests = _hands;
            var device = _driver.AddHand(right: true);
            yield return _driver.HoldTipAt(device, _rig.Head.position + Vector3.right, Vector3.forward);

            Vector3 centre = Target.TransformPoint(Target.rect.center);
            Vector3 into = Target.forward;
            Transform space = _rig.Origin.CameraFloorOffsetObject.transform;
            for (int i = 0; i <= 16; i++)
            {
                float t = i <= 8 ? i / 8f : (16 - i) / 8f;
                _hands.RightTip = space.InverseTransformPoint(centre + into * Mathf.Lerp(-0.05f, 0.01f, t));
                _hands.Forward = space.InverseTransformDirection(into);
                yield return null;
                if (i == 4) Assert.AreEqual(PokePoint.Source.HandJoint, _rig.RightPokePoint.Current, "XR Hands' index tip comes first");
            }
            _hands.RightTip = space.InverseTransformPoint(centre - into * 0.3f);
            yield return null;
            yield return null;
            Assert.AreEqual(1, _clicks, _rig.RightPokePoint.Describe());
        }

        [Test]
        public void IndexTouch_RequiresOnlyTheTip_AndUsesTheDistalJointWhenAvailable()
        {
            var pose = new Pose(new Vector3(0.2f, 1.1f, 0.4f), Quaternion.Euler(0, 20, 0));
            var tip = XRHandProviderUtility.CreateJoint(Handedness.Right, XRHandJointTrackingState.Pose,
                XRHandJointID.IndexTip, pose);
            var distal = XRHandProviderUtility.CreateJoint(Handedness.Right, XRHandJointTrackingState.Pose,
                XRHandJointID.IndexDistal, new Pose(pose.position - Vector3.forward * 0.03f, Quaternion.identity));
            Assert.IsTrue(HandJoints.TryIndexPose(tip, default, out Pose partial));
            Assert.AreEqual(pose.position, partial.position);
            Assert.AreEqual(pose.rotation, partial.rotation);
            Assert.IsTrue(HandJoints.TryIndexPose(tip, distal, out Pose full));
            Assert.AreEqual(pose.position, full.position);
            Assert.Less(Quaternion.Angle(Quaternion.identity, full.rotation), 0.01f);
            Assert.IsFalse(HandJoints.TryIndexPose(default, distal, out _), "a missing tip cannot press anything");
        }

        [UnityTest]
        public IEnumerator Aura_ShowsOnlyTheActiveTouchPoint_WhileTheOutlineIsMissing()
        {
            _rig = QuestInputDriver.BuildRig(CompanionDevice.XrealAura, out _root);
            _hands = new QuestInputDriver.FakeHands { LeftTracked = false, RightTracked = false };
            HandJoints.OverrideForTests = _hands;
            var right = _driver.AddHand(right: true);
            yield return _driver.HoldTipAt(right, _rig.Head.position + Vector3.forward * 0.4f, Vector3.forward);
            yield return null;
            Assert.AreEqual(PokePoint.Source.HandProfile, _rig.RightPokePoint.Current);
            Assert.IsTrue(_rig.Outline.IsTipShown(false));
            Assert.IsFalse(_rig.Outline.IsTipShown(true));
            _rig.SetPokeAllowed(false, false);
            _rig.Outline.Refresh();
            Assert.IsFalse(_rig.Outline.IsTipShown(false), "the hand holding the panel cannot touch it");
            _rig.SetPokeAllowed(false, true);
            _hands.RightTracked = true;
            _rig.Outline.Refresh();
            Assert.IsTrue(_rig.Outline.IsShown(false));
            Assert.IsFalse(_rig.Outline.IsTipShown(false), "do not double-draw the index tip");
            _hands.RightTracked = false;
            _driver.SetUntracked(right);
            yield return null;
            yield return null;
            Assert.AreEqual(PokePoint.Source.None, _rig.RightPokePoint.Current);
            Assert.IsFalse(_rig.Outline.IsTipShown(false));
        }

        [UnityTest]
        public IEnumerator TouchWithoutPushingThrough_PressesNothing()
        {
            yield return BuildRigAndPanel();
            var right = _driver.AddTouchPlusController(right: true);
            yield return _driver.Touch(right, Target, from: 0.05f, through: -0.02f);
            Assert.AreEqual(0, _clicks, "a tip that stops 2 cm short of the face presses nothing");
        }

        [UnityTest]
        public IEnumerator TouchingAPanel_StandsThatHandsRayDown()
        {
            yield return BuildRigAndPanel();
            var right = _driver.AddTouchPlusController(right: true);
            Vector3 centre = Target.TransformPoint(Target.rect.center);
            // The touch registers with the UI module once its controller is tracked, and the module hands the raycaster
            // the model of the frame before and skips a model that did not change: come up to 3 cm slowly, as a hand does
            // (a real fingertip is never perfectly still).
            for (int i = 0; i <= QuestInputDriver.RestFrames; i++)
                yield return _driver.HoldTipAt(right, centre - Target.forward * Mathf.Lerp(0.045f, 0.03f, (float)i / QuestInputDriver.RestFrames), Target.forward);
            Assert.IsTrue(TrackedDeviceGraphicRaycaster.IsPokeInteractingWithUI(_rig.RightPoke), "the tip is 3 cm from the button: " +
                          QuestInputDriver.TouchState(right, _rig, Target, centre, Target.forward));
            var group = _rig.RightRay.GetComponent<XRInteractionGroup>();
            Assert.AreSame(_rig.RightPoke, group.activeInteractor, "the touch is the hand's active interactor");
            Assert.IsTrue(_rig.RightRay.IsBlockedByInteractionWithinGroup(), "the ray stands down while the hand touches");
            // Pulling the trigger now presses nothing through the ray.
            yield return _driver.Click(right);
            Assert.AreEqual(0, _clicks);
        }

        [UnityTest]
        public IEnumerator TheRayStillPresses_WhenTheHandIsAwayFromThePanel()
        {
            yield return BuildRigAndPanel();
            var right = _driver.AddTouchPlusController(right: true);
            yield return _driver.AimAt(right, Target.TransformPoint(Target.rect.center));
            yield return _driver.Click(right);
            Assert.AreEqual(1, _clicks, QuestInputDriver.Describe(_rig, right));
        }

        [UnityTest]
        public IEnumerator TheHandPanel_HoldsStill_WhileTheOtherHandReachesForIt()
        {
            var left = _driver.AddTouchPlusController(right: false);
            yield return BuildRigAndHandPanel(left);
            _anchor.hoverHold = 0.05f;
            var right = _driver.AddTouchPlusController(right: true);
            Vector3 centre = Target.TransformPoint(Target.rect.center);
            yield return _driver.HoldTipAt(right, centre - Target.forward * 0.06f, Target.forward);
            Vector3 before = _panel.transform.position;
            Vector3 grip = _rig.Head.position + new Vector3(-0.15f, -0.45f, 0.4f);
            yield return _driver.HoldGripAt(left, grip + new Vector3(0.04f, 0.02f, 0f));
            Assert.IsTrue(_anchor.PokeNearPanel(), _rig.RightPokePoint.Describe());
            Assert.IsTrue(_anchor.Held);
            Assert.Less(Vector3.Distance(before, _panel.transform.position), 1e-4f, "held still while a fingertip reaches for it");
            yield return _driver.Touch(right, Target);
            Assert.AreEqual(1, _clicks);
            // The hand goes away and points elsewhere (a ray on the panel would hold it too).
            yield return _driver.AimAt(right, _rig.Head.position + new Vector3(2f, 0f, 1f));
            yield return new WaitForSecondsRealtime(0.1f);
            for (int i = 0; i < 3; i++) yield return null;
            Assert.IsFalse(_anchor.Held, "it follows its hand again once the fingertip leaves");
        }

        [UnityTest]
        public IEnumerator TheHandHoldingThePanel_CannotTouchIt_TheOtherCan()
        {
            var left = _driver.AddTouchPlusController(right: false);
            yield return BuildRigAndHandPanel(left);
            Assert.IsFalse(_rig.LeftPokePoint.Allowed, "the left hand holds the panel");
            Assert.AreEqual(PokePoint.Source.None, _rig.LeftPokePoint.Current);
            Assert.IsFalse(_rig.LeftPoke.enabled);
            yield return _driver.Touch(left, Target);
            Assert.AreEqual(0, _clicks, "its own hand cannot press it");

            var right = _driver.AddTouchPlusController(right: true);
            yield return _driver.HoldGripAt(left, _rig.Head.position + new Vector3(-0.15f, -0.45f, 0.4f));
            yield return _driver.Touch(right, Target);
            Assert.AreEqual(1, _clicks, "the other hand can");

            // Hidden, the panel sits on no hand: both may touch again.
            yield return _driver.SqueezeGrip(left);
            Assert.IsFalse(_anchor.Shown);
            Assert.IsTrue(_rig.LeftPokePoint.Allowed);
        }

        [UnityTest]
        public IEnumerator ATrackedHandsOutline_IsDrawn_WhateverElseHappens()
        {
            yield return BuildRigAndPanel();
            _hands = new QuestInputDriver.FakeHands();
            HandJoints.OverrideForTests = _hands;
            yield return null;
            HandOutline outline = _rig.Outline;
            Assert.IsNotNull(outline);
            Assert.IsTrue(outline.IsShown(true) && outline.IsShown(false), "both hands tracked: both outlined");
            Bounds bounds = outline.HandMesh(false).bounds;
            Assert.IsTrue(bounds.Contains(_hands.RightTip), "the outline is where the hand is");

            // Touching, pressing, hovering with the ray, hiding the panel: the outline stays.
            var device = _driver.AddHand(right: true);
            yield return _driver.HoldTipAt(device, Target.TransformPoint(Target.rect.center) - Target.forward * 0.02f, Target.forward);
            Assert.IsTrue(outline.IsShown(false));
            yield return _driver.AimAt(device, Target.TransformPoint(Target.rect.center));
            yield return _driver.Click(device);
            Assert.IsTrue(outline.IsShown(false));
            _panel.SetContentVisible(false);
            yield return null;
            Assert.IsTrue(outline.IsShown(true) && outline.IsShown(false), "the panel hidden");

            // Only losing the hand hides it.
            _hands.RightTracked = false;
            yield return null;
            Assert.IsFalse(outline.IsShown(false));
            Assert.IsTrue(outline.IsShown(true));
        }

        [UnityTest]
        public IEnumerator TheOutline_DrawsOnTopOfEverything()
        {
            yield return BuildRigAndPanel();
            HandOutline outline = _rig.Outline;
            foreach (Material material in outline.Materials)
                Assert.GreaterOrEqual(material.renderQueue, 4000, material.name + " draws after the UI (3000)");
            if (!outline.OutlineShaderSupported) Assert.Ignore("no outline shader on this graphics device: the fallback silhouette is drawn");
            Material[] steps = outline.Materials;
            Assert.AreEqual(3, steps.Length, "mask, rim, fill");
            Assert.AreEqual(0f, steps[0].GetFloat("_ColorMask"), "the mask writes no colour");
            Assert.Greater(steps[1].GetFloat("_Inflate"), 0f, "the rim is the hand grown by its width");
            Assert.Less(steps[0].renderQueue, steps[1].renderQueue);
            Assert.Less(steps[1].renderQueue, steps[2].renderQueue);
        }

        [UnityTest]
        public IEnumerator AControllersTouchPoint_IsDrawn_WhereItTouches()
        {
            yield return BuildRigAndPanel();
            var right = _driver.AddTouchPlusController(right: true);
            Vector3 tip = Target.TransformPoint(Target.rect.center) - Target.forward * 0.1f;
            yield return _driver.HoldTipAt(right, tip, Target.forward);
            // The ball is placed in LateUpdate, after this coroutine resumes: read it a frame later.
            yield return null;
            yield return null;
            Assert.IsTrue(_rig.Outline.IsTipShown(false), "a controller has no joints: its tip gets a ball; " + _rig.RightPokePoint.Describe());
            Assert.Less(Vector3.Distance(_rig.RightPokePoint.transform.position, tip), 1e-3f, "the touch point is the controller's tip");
            Assert.IsFalse(_rig.Outline.IsTipShown(true), "no left controller");
        }

        [UnityTest]
        public IEnumerator ATouch_ClicksWithASound_AndPulsesTheController()
        {
            yield return BuildRigAndPanel();
            var right = _driver.AddTouchPlusController(right: true);
            var pulses = new System.Collections.Generic.List<bool>();
            _rig.Haptics.Pulsed += (isLeft, amplitude, seconds) => pulses.Add(isLeft);
            yield return _driver.Touch(right, Target);
            Assert.AreEqual(1, _clicks);
            Assert.AreEqual(UiSound.Click, _rig.Sounds.Last);
            CollectionAssert.DoesNotContain(pulses, true, "only the right controller vibrates");
        }

        [UnityTest]
        public IEnumerator BothPokes_RegisterWithTheOnlyEventSystem_OnceTracked()
        {
            yield return BuildRigAndPanel();
            var left = _driver.AddTouchPlusController(right: false);
            var right = _driver.AddTouchPlusController(right: true);
            yield return _driver.HoldTipAt(left, _rig.Head.position + new Vector3(-0.3f, -0.3f, 0.2f), Vector3.forward);
            yield return _driver.HoldTipAt(right, _rig.Head.position + new Vector3(0.3f, -0.3f, 0.2f), Vector3.forward);
            for (int i = 0; i < 3; i++) yield return null;
            var module = Object.FindAnyObjectByType<XRUIInputModule>();
            Assert.IsTrue(module.GetTrackedDeviceModel(_rig.LeftPoke, out _));
            Assert.IsTrue(module.GetTrackedDeviceModel(_rig.RightPoke, out _));
            Assert.AreEqual(1, Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include).Length);
        }
    }
}
