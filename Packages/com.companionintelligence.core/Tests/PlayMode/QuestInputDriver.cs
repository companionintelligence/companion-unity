using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text;
using Companion.Core.Devices;
using Companion.Core.XR;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;
using UnityEngine.XR.OpenXR.Features.Interactions;
using Object = UnityEngine.Object;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>
    /// Simulated Quest 3 input for play-mode tests, made of the devices Unity's OpenXR plug-in creates on the headset:
    /// an Oculus Touch or Meta Quest Touch Plus controller, or a tracked hand (the Hand Interaction profile), each with
    /// the LeftHand or RightHand usage. <see cref="AimAt"/> sets the pointer (aim) pose the rig's rays follow, and
    /// <see cref="Click"/> presses and releases the trigger or pinches. Use it from an <see cref="InputTestFixture"/>.
    /// </summary>
    public sealed class QuestInputDriver
    {
        public const int TrackedPositionAndRotation =
            (int)(UnityEngine.XR.InputTrackingState.Position | UnityEngine.XR.InputTrackingState.Rotation);

        /// <summary>One simulated hand: a controller or a tracked hand, and the controls the rig reads from it.</summary>
        public sealed class Hand
        {
            public string Kind;
            public bool Right;
            public InputDevice Device;
            public Vector3Control Position;
            public QuaternionControl Rotation;
            public IntegerControl TrackingState;
            public ButtonControl IsTracked;
            public ButtonControl Select;
            public AxisControl SelectValue;
            /// <summary>The grip pose (devicePosition / deviceRotation), which a hand panel hovers above.</summary>
            public Vector3Control GripPosition;
            public QuaternionControl GripRotation;
            /// <summary>The grip button; null for a tracked hand, which has none.</summary>
            public ButtonControl Grip;
            /// <summary>The menu button; null for a tracked hand.</summary>
            public ButtonControl Menu;
            /// <summary>A tracked hand's poke pose (the index fingertip); null for a controller, whose touch point is its tip.</summary>
            public Vector3Control PokePosition;
            public QuaternionControl PokeRotation;
        }

        private readonly InputTestFixture _input;

        public QuestInputDriver(InputTestFixture input) => _input = input;

        /// <summary>
        /// The OpenXR layouts a Quest 3 build uses. The test fixture resets the Input System, so add them again: first
        /// what Unity OpenXR's loader registers at start (its Haptic and Pose controls, the OpenXR device and HMD), then
        /// the three interaction profiles a Quest 3 build turns on.
        /// </summary>
        public void RegisterOpenXrLayouts()
        {
            MethodInfo register = typeof(UnityEngine.XR.OpenXR.Input.OpenXRInput)
                .GetMethod("RegisterLayouts", BindingFlags.NonPublic | BindingFlags.Static);
            if (register == null)
                throw new InvalidOperationException("Unity OpenXR no longer has OpenXRInput.RegisterLayouts; update the test driver for this package version.");
            register.Invoke(null, null);
            InputSystem.RegisterLayout<OculusTouchControllerProfile.OculusTouchController>();
            InputSystem.RegisterLayout<MetaQuestTouchPlusControllerProfile.QuestTouchPlusController>();
            InputSystem.RegisterLayout<HandInteractionProfile.HandInteraction>();
            // XR Hands' Meta Aim Hand: its flags carry the palm-up pinch (the in-app menu gesture).
            InputSystem.RegisterLayout<UnityEngine.XR.Hands.MetaAimHand>();
        }

        /// <summary>Builds the Quest rig through its own Awake, as the headset does when the scene loads.</summary>
        public static CompanionRig BuildQuestRig(out GameObject root) => BuildRig(CompanionDevice.Quest3, out root);

        /// <summary>Builds the rig for <paramref name="device"/> (a phone's, say) through its own Awake.</summary>
        public static CompanionRig BuildRig(CompanionDevice device, out GameObject root)
        {
            // A rig left by an earlier test would make this one remove itself as the scene's second rig.
            if (CompanionRig.Instance != null) Object.DestroyImmediate(CompanionRig.Instance.gameObject);
            CompanionRig.TraitsOverrideForTests = DeviceCatalog.Traits(device);
            try
            {
                root = new GameObject((device == CompanionDevice.Quest3 ? "Quest" : device.ToString()) + " rig under test");
                return root.AddComponent<CompanionRig>();
            }
            finally
            {
                CompanionRig.TraitsOverrideForTests = null;
            }
        }

        /// <summary>Removes every EventSystem at once (not at the end of the frame), so the next test starts clean.</summary>
        public static void DestroyEventSystems()
        {
            foreach (var system in Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include))
                Object.DestroyImmediate(system.gameObject);
        }

        public Hand AddTouchController(bool right)
        {
            var device = InputSystem.AddDevice<OculusTouchControllerProfile.OculusTouchController>();
            Use(device, right);
            return new Hand
            {
                Kind = "Oculus Touch", Right = right, Device = device,
                Position = device.pointerPosition, Rotation = device.pointerRotation,
                TrackingState = device.trackingState, IsTracked = device.isTracked,
                Select = device.triggerPressed, SelectValue = device.trigger,
                GripPosition = device.devicePosition, GripRotation = device.deviceRotation,
                Grip = device.gripPressed, Menu = device.menu,
            };
        }

        public Hand AddTouchPlusController(bool right)
        {
            var device = InputSystem.AddDevice<MetaQuestTouchPlusControllerProfile.QuestTouchPlusController>();
            Use(device, right);
            return new Hand
            {
                Kind = "Meta Quest Touch Plus", Right = right, Device = device,
                Position = device.pointerPosition, Rotation = device.pointerRotation,
                TrackingState = device.trackingState, IsTracked = device.isTracked,
                Select = device.triggerPressed, SelectValue = device.trigger,
                GripPosition = device.devicePosition, GripRotation = device.deviceRotation,
                Grip = device.gripPressed, Menu = device.menu,
            };
        }

        /// <summary>A tracked hand: its aim pose is the pointer, and the aim-activate (index pinch) gesture is select.</summary>
        public Hand AddHand(bool right)
        {
            var device = InputSystem.AddDevice<HandInteractionProfile.HandInteraction>();
            Use(device, right);
            return new Hand
            {
                Kind = "Hand Interaction", Right = right, Device = device,
                Position = device.pointerPosition, Rotation = device.pointerRotation,
                TrackingState = device.trackingState, IsTracked = device.isTracked,
                Select = device.pointerActivated, SelectValue = device.pointerActivateValue,
                GripPosition = device.devicePosition, GripRotation = device.deviceRotation,
                PokePosition = device.pokePosition, PokeRotation = device.pokeRotation,
            };
        }

        // ── Touch ─────────────────────────────────────────────────────────────────────────────────────────────────────

        private static Transform TrackingSpace(CompanionRig rig)
        {
            rig = rig != null ? rig : CompanionRig.Instance;
            return rig != null && rig.Origin != null && rig.Origin.CameraFloorOffsetObject != null ? rig.Origin.CameraFloorOffsetObject.transform : null;
        }

        /// <summary>
        /// Holds the hand's touch point at <paramref name="worldTip"/>, pointing along <paramref name="worldForward"/>: a
        /// controller's aim pose is set so its tip (<see cref="PokePoint.ControllerTip"/> ahead of it) lands there; a tracked
        /// hand's poke pose is set there (and its aim pose beside it). Waits a frame for the rig to read it.
        /// </summary>
        public IEnumerator HoldTipAt(Hand hand, Vector3 worldTip, Vector3 worldForward, CompanionRig rig = null)
        {
            SetTip(hand, worldTip, worldForward, rig);
            yield return null;
        }

        private void SetTip(Hand hand, Vector3 worldTip, Vector3 worldForward, CompanionRig rig)
        {
            Transform space = TrackingSpace(rig);
            Vector3 tip = space != null ? space.InverseTransformPoint(worldTip) : worldTip;
            Vector3 forward = space != null ? space.InverseTransformDirection(worldForward) : worldForward;
            Quaternion look = Quaternion.LookRotation(forward, Vector3.up);
            _input.Press(hand.IsTracked);
            _input.Set(hand.TrackingState, TrackedPositionAndRotation);
            if (hand.PokePosition != null)
            {
                _input.Set(hand.PokePosition, tip);
                _input.Set(hand.PokeRotation, look);
                _input.Set(hand.Position, tip - forward * 0.12f);
                _input.Set(hand.Rotation, look);
            }
            else
            {
                _input.Set(hand.Position, tip - look * PokePoint.ControllerTip);
                _input.Set(hand.Rotation, look);
            }
        }

        /// <summary>Frames a touch rests at its start: more than XR Interaction Toolkit's 20-frame velocity window.</summary>
        public const int RestFrames = 24;

        /// <summary>
        /// Touches a UI element as a person does: the touch point comes in from <paramref name="from"/> metres in front of
        /// its face to <paramref name="through"/> metres behind it in small steps, then goes back out. A canvas faces the
        /// viewer along its -Z, so +Z of the element goes into it.
        /// </summary>
        public IEnumerator Touch(Hand hand, RectTransform target, CompanionRig rig = null, float from = 0.05f, float through = 0.01f, int steps = 8,
                                 StringBuilder trace = null)
        {
            Vector3 centre = target.TransformPoint(target.rect.center);
            Vector3 into = target.forward;
            // Rest at the start first. XR Interaction Toolkit takes "moving into the button" from a regression over the
            // touch point's last 20 frames, and a test's jump back from the previous touch would still be in it; a person's
            // finger never jumps. Resting also gives a touch point that has just become tracked time to register.
            for (int i = 0; i < RestFrames; i++)
            {
                SetTip(hand, centre - into * from, into, rig);
                yield return null;
            }
            for (int i = 0; i <= 2 * steps; i++)
            {
                float t = i <= steps ? (float)i / steps : (float)(2 * steps - i) / steps;
                SetTip(hand, centre + into * Mathf.Lerp(-from, through, t), into, rig);
                yield return null;
                if (trace != null) trace.Append(TouchState(hand, rig, target, centre, into)).Append('\n');
            }
            // Away from every panel, so the next touch starts clean.
            SetTip(hand, centre - into * 0.3f, into, rig);
            yield return null;
            yield return null;
        }

        /// One line of a touch's progress, for a failed assertion: where the tip is against the face, and what the UI saw.
        public static string TouchState(Hand hand, CompanionRig rig, RectTransform target, Vector3 centre, Vector3 into)
        {
            rig = rig != null ? rig : CompanionRig.Instance;
            PokePoint point = rig != null ? rig.PokePointOf(!hand.Right) : null;
            if (point == null) return "no touch point";
            XRPokeInteractor poke = point.Interactor;
            float depth = Vector3.Dot(point.transform.position - centre, into);
            var text = new StringBuilder();
            text.Append("depth ").Append((depth * 100f).ToString("F1")).Append(" cm, ").Append(point.Current)
                .Append(poke != null && poke.isActiveAndEnabled ? " on" : " off");
            if (poke != null)
            {
                text.Append(", hover ").Append(TrackedDeviceGraphicRaycaster.IsPokeInteractingWithUI(poke))
                    .Append(", press ").Append(TrackedDeviceGraphicRaycaster.IsPokeSelectingWithUI(poke));
                if (TrackedDeviceGraphicRaycaster.TryGetPokeStateDataForInteractor(poke, out var data))
                    text.Append(", target ").Append(data.target != null ? data.target.name : "-").Append(" meets ").Append(data.meetsRequirements);
                var module = Object.FindAnyObjectByType<XRUIInputModule>();
                if (module != null && module.GetTrackedDeviceModel(poke, out TrackedDeviceModel model))
                    text.Append(", model select ").Append(model.select).Append(" over ").Append(model.currentRaycast.gameObject != null ? model.currentRaycast.gameObject.name : "-");
                else text.Append(", not registered");
                var group = poke.containingGroup;
                if (group != null) text.Append(", group active ").Append(group.activeInteractor != null ? ((Component)group.activeInteractor).name : "-");
            }
            return text.ToString();
        }

        /// <summary>XR Hands' Meta Aim Hand for one hand, whose flags carry the palm-up pinch.</summary>
        public InputDevice AddMetaAimHand(bool right)
        {
            var device = InputSystem.AddDevice<UnityEngine.XR.Hands.MetaAimHand>();
            Use(device, right);
            return device;
        }

        /// <summary>The palm-up pinch: the menu-pressed flag on, a few frames, then off.</summary>
        public IEnumerator MenuGesture(InputDevice metaAimHand)
        {
            var flags = (IntegerControl)metaAimHand["aimFlags"];
            _input.Set(flags, RigInput.MetaAimMenuPressed | 2);
            for (int i = 0; i < 3; i++) yield return null;
            _input.Set(flags, 2);
            for (int i = 0; i < 3; i++) yield return null;
        }

        /// <summary>
        /// Holds the hand's grip pose at <paramref name="worldPosition"/>, tracked (poses are in tracking space). The aim
        /// pose points ahead from just in front of it, away from any panel above.
        /// </summary>
        public IEnumerator HoldGripAt(Hand hand, Vector3 worldPosition, CompanionRig rig = null)
        {
            rig = rig != null ? rig : CompanionRig.Instance;
            Transform space = rig != null && rig.Origin != null && rig.Origin.CameraFloorOffsetObject != null
                ? rig.Origin.CameraFloorOffsetObject.transform
                : null;
            Vector3 grip = space != null ? space.InverseTransformPoint(worldPosition) : worldPosition;
            _input.Press(hand.IsTracked);
            _input.Set(hand.TrackingState, TrackedPositionAndRotation);
            _input.Set(hand.GripPosition, grip);
            _input.Set(hand.GripRotation, Quaternion.identity);
            _input.Set(hand.Position, grip + new Vector3(0f, -0.02f, 0.06f));
            _input.Set(hand.Rotation, Quaternion.Euler(30f, 0f, 0f));
            for (int i = 0; i < 3; i++) yield return null;
        }

        /// <summary>Squeezes and lets go of the grip button.</summary>
        public IEnumerator SqueezeGrip(Hand hand)
        {
            if (hand.Grip == null) throw new InvalidOperationException(hand.Kind + " has no grip button");
            _input.Press(hand.Grip);
            for (int i = 0; i < 3; i++) yield return null;
            _input.Release(hand.Grip);
            for (int i = 0; i < 3; i++) yield return null;
        }

        /// <summary>Presses and lets go of the menu button.</summary>
        public IEnumerator PressMenu(Hand hand)
        {
            if (hand.Menu == null) throw new InvalidOperationException(hand.Kind + " has no menu button");
            _input.Press(hand.Menu);
            for (int i = 0; i < 3; i++) yield return null;
            _input.Release(hand.Menu);
            for (int i = 0; i < 3; i++) yield return null;
        }

        private static void Use(InputDevice device, bool right) =>
            InputSystem.SetDeviceUsage(device, right ? CommonUsages.RightHand : CommonUsages.LeftHand);

        /// <summary>
        /// Holds the hand at chest height, a little to its side, and points its aim pose at <paramref name="worldTarget"/>.
        /// Poses are in tracking space, the parent of the rig's hands (the XR Origin's camera offset).
        /// </summary>
        public IEnumerator AimAt(Hand hand, Vector3 worldTarget, CompanionRig rig = null)
        {
            rig = rig != null ? rig : CompanionRig.Instance;
            Transform space = rig != null && rig.Origin != null && rig.Origin.CameraFloorOffsetObject != null
                ? rig.Origin.CameraFloorOffsetObject.transform
                : null;
            Vector3 head = rig != null && rig.Head != null ? rig.Head.position : Vector3.zero;
            Vector3 fromWorld = head + new Vector3(hand.Right ? 0.2f : -0.2f, -0.35f, 0.15f);
            Vector3 from = space != null ? space.InverseTransformPoint(fromWorld) : fromWorld;
            Vector3 target = space != null ? space.InverseTransformPoint(worldTarget) : worldTarget;

            _input.Press(hand.IsTracked);
            _input.Set(hand.TrackingState, TrackedPositionAndRotation);
            _input.Set(hand.Position, from);
            _input.Set(hand.Rotation, Quaternion.LookRotation(target - from, Vector3.up));
            for (int i = 0; i < 3; i++) yield return null;
        }

        public void SetUntracked(Hand hand)
        {
            _input.Release(hand.IsTracked);
            _input.Set(hand.TrackingState, 0);
            _input.Set(hand.Position, Vector3.zero);
            _input.Set(hand.Rotation, Quaternion.identity);
            if (hand.PokePosition != null) _input.Set(hand.PokePosition, Vector3.zero);
        }

        /// <summary>
        /// XR Hands joints for tests: a flat, open hand whose index fingertip is at a given point (tracking space),
        /// with the joints' default radii. Turn <see cref="LeftTracked"/> or <see cref="RightTracked"/> off to lose a hand.
        /// </summary>
        public sealed class FakeHands : HandJoints.ISource
        {
            public bool LeftTracked = true;
            public bool RightTracked = true;
            public Vector3 LeftTip = new Vector3(-0.2f, 1.2f, 0.4f);
            public Vector3 RightTip = new Vector3(0.2f, 1.2f, 0.4f);
            public Vector3 Forward = Vector3.forward;

            public bool TryGet(bool left, Pose[] poses, float[] radii)
            {
                if (left ? !LeftTracked : !RightTracked) return false;
                Vector3 tip = left ? LeftTip : RightTip;
                Quaternion along = Quaternion.LookRotation(Forward, Vector3.up);
                Vector3 side = along * Vector3.right * (left ? 1f : -1f);
                // Fingers lie along Forward, side by side; the wrist 18 cm behind the index tip.
                for (int i = 0; i < HandJoints.Count; i++)
                {
                    int finger = i < 2 ? -1 : i < 6 ? 0 : (i - 6) / 5 + 1; // -1 wrist/palm, 0 thumb, 1 index .. 4 little
                    int joint = i < 2 ? 0 : i < 6 ? i - 2 : (i - 6) % 5;  // 0 metacarpal .. 4 tip
                    float sideways = finger <= 0 ? 0f : (finger - 1) * 0.02f;
                    float back = 0.14f - joint * 0.035f;
                    if (finger == 0) { sideways = -0.035f; back = 0.15f - joint * 0.03f; }
                    if (i == 0) back = 0.19f;
                    if (i == 1) back = 0.12f;
                    poses[i] = new Pose(tip - Forward * back + side * sideways, along);
                    radii[i] = HandJoints.DefaultRadii[i];
                }
                poses[HandJoints.IndexTip] = new Pose(tip, along);
                return true;
            }
        }

        /// <summary>Presses and releases the trigger (or pinches), with a few frames between, as a person does.</summary>
        public IEnumerator Click(Hand hand)
        {
            _input.Set(hand.SelectValue, 1f);
            _input.Press(hand.Select);
            for (int i = 0; i < 3; i++) yield return null;
            _input.Set(hand.SelectValue, 0f);
            _input.Release(hand.Select);
            for (int i = 0; i < 3; i++) yield return null;
        }

        /// <summary>What the rig saw, for a failed assertion: the ray's pose and hit, its bindings, the UI module.</summary>
        public static string Describe(CompanionRig rig, Hand hand)
        {
            var text = new StringBuilder();
            XRRayInteractor ray = hand.Right ? rig.RightRay : rig.LeftRay;
            text.Append(hand.Kind).Append(hand.Right ? " (right)" : " (left)");
            if (ray == null) return text.Append(": the rig has no ray for this hand").ToString();
            text.Append("; ray at ").Append(ray.transform.position.ToString("F3")).Append(" facing ").Append(ray.transform.forward.ToString("F2"));
            var pose = ray.GetComponent<TrackedPoseDriver>();
            if (pose != null)
            {
                text.Append("; pose bound to [").Append(string.Join(", ", pose.positionInput.action.controls.Select(c => c.path))).Append("]");
                text.Append(", tracking [").Append(string.Join(", ", pose.trackingStateInput.action.controls.Select(c => c.path + "=" + c.ReadValueAsObject()))).Append("]");
            }
            InputAction select = ray.selectInput.inputActionPerformed;
            if (select != null)
                text.Append("; select bound to [").Append(string.Join(", ", select.controls.Select(c => c.path))).Append("] enabled=").Append(select.enabled);
            text.Append("; UI hit: ").Append(ray.TryGetCurrentUIRaycastResult(out var hit) ? hit.gameObject.name : "none");
            var systems = Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include);
            text.Append("; event systems: ").Append(string.Join(", ", systems.Select(s => s.name + "[" +
                string.Join("+", s.GetComponents<BaseInputModule>().Select(m => m.GetType().Name + (m.enabled ? "" : " off"))) + "]" +
                (s == EventSystem.current ? " current" : ""))));
            var module = Object.FindAnyObjectByType<XRUIInputModule>();
            if (module != null) text.Append("; registered with the module: ").Append(module.GetTrackedDeviceModel(ray, out _));
            return text.ToString();
        }
    }
}
