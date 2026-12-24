using UnityEngine.InputSystem;

namespace Companion.Core.XR
{
    /// <summary>
    /// The input bindings the rig uses, made in code so the core package needs no input action asset. Each action
    /// lists every device that can drive it, and whichever is present does:
    /// <list type="bullet">
    /// <item>Head: an OpenXR headset (<c>&lt;XRHMD&gt;</c>) or a phone's AR camera (<c>&lt;HandheldARInputDevice&gt;</c>).</item>
    /// <item>Aim: the OpenXR pointer pose of a controller (Oculus Touch, Meta Quest Touch Plus, Khronos Simple) or of a
    /// hand (Hand Interaction profile). The PICO Integration SDK exposes only its controller device pose.</item>
    /// <item>Select: a controller's trigger, the Khronos Simple <c>select</c>, or a hand's aim-activate gesture.</item>
    /// <item>Grip pose, grip and menu buttons, vibration: what the hand panel (<see cref="HandPanelAnchor"/>) and
    /// <see cref="RigHaptics"/> use. A hand's palm-up pinch arrives through <see cref="MenuGesture"/>.</item>
    /// </list>
    /// Touch and the mouse reach world-space panels through the XR UI input module instead.
    /// </summary>
    public static class RigInput
    {
        public static InputAction HeadPosition()
        {
            var action = new InputAction("Head Position", InputActionType.Value, expectedControlType: "Vector3");
            action.AddBinding("<XRHMD>/centerEyePosition");
            action.AddBinding("<HandheldARInputDevice>/devicePosition");
            return action;
        }

        public static InputAction HeadRotation()
        {
            var action = new InputAction("Head Rotation", InputActionType.Value, expectedControlType: "Quaternion");
            action.AddBinding("<XRHMD>/centerEyeRotation");
            action.AddBinding("<HandheldARInputDevice>/deviceRotation");
            return action;
        }

        public static InputAction HeadTrackingState()
        {
            var action = new InputAction("Head Tracking State", InputActionType.Value, expectedControlType: "Integer");
            action.AddBinding("<XRHMD>/trackingState");
            action.AddBinding("<HandheldARInputDevice>/trackingState");
            return action;
        }

        public static string HandUsage(bool left) => left ? "{LeftHand}" : "{RightHand}";

        // PXR_Loader registers PXR_Controller without OpenXR's pointer controls. Bind its
        // device pose by layout so other controllers never compete with their own aim pose.
        private static string[] AimBindings(bool left, string component)
        {
            string hand = HandUsage(left);
            return new[]
            {
                "<XRController>" + hand + "/pointer" + component,
                "<PXR_Controller>" + hand + "/device" + component
            };
        }

        public static InputAction AimPosition(bool left)
        {
            var action = new InputAction((left ? "Left" : "Right") + " Aim Position", InputActionType.Value, expectedControlType: "Vector3");
            foreach (string path in AimBindings(left, "Position")) action.AddBinding(path);
            return action;
        }

        public static InputAction AimRotation(bool left)
        {
            var action = new InputAction((left ? "Left" : "Right") + " Aim Rotation", InputActionType.Value, expectedControlType: "Quaternion");
            foreach (string path in AimBindings(left, "Rotation")) action.AddBinding(path);
            return action;
        }

        public static InputAction AimTrackingState(bool left)
        {
            var action = new InputAction((left ? "Left" : "Right") + " Aim Tracking State", InputActionType.Value, expectedControlType: "Integer");
            action.AddBinding("<XRController>" + HandUsage(left) + "/trackingState");
            return action;
        }

        /// <summary>The select button: trigger, Khronos Simple select, or a hand's aim-activate gesture.</summary>
        public static InputAction Select(bool left)
        {
            var action = new InputAction((left ? "Left" : "Right") + " Select", InputActionType.Button);
            string hand = HandUsage(left);
            action.AddBinding("<XRController>" + hand + "/triggerPressed");
            action.AddBinding("<XRController>" + hand + "/select");
            action.AddBinding("<XRController>" + hand + "/pointerActivated");
            return action;
        }

        /// <summary>The select axis XR Interaction Toolkit reads alongside the button.</summary>
        public static InputAction SelectValue(bool left)
        {
            var action = new InputAction((left ? "Left" : "Right") + " Select Value", InputActionType.Value, expectedControlType: "Axis");
            string hand = HandUsage(left);
            action.AddBinding("<XRController>" + hand + "/trigger");
            action.AddBinding("<XRController>" + hand + "/pointerActivateValue");
            return action;
        }

        /// <summary>Names of the actions in a <see cref="HandMap"/>.</summary>
        public static class HandAction
        {
            public const string AimPosition = "Aim Position";
            public const string AimRotation = "Aim Rotation";
            public const string AimTrackingState = "Aim Tracking State";
            public const string Select = "Select";
            public const string SelectValue = "Select Value";
            public const string UiPress = "UI Press";
            public const string UiPressValue = "UI Press Value";
            /// <summary>The grip pose: the controller's handle, or the hand's palm. The hand panel hovers above it.</summary>
            public const string GripPosition = "Grip Position";
            public const string GripRotation = "Grip Rotation";
            /// <summary>
            /// The grip button (Meta's "hand trigger", the one the middle finger squeezes on the inside of a Touch
            /// controller's handle). Tracked hands have no grip button: they use <see cref="MenuGesture"/> instead.
            /// </summary>
            public const string Grip = "Grip";
            /// <summary>The left controller's menu button (the right one's is Meta's own). Hands: <see cref="MenuGesture"/>.</summary>
            public const string Menu = "Menu";
            /// <summary>The controller's vibration motor, for <c>OpenXRInput.SendHapticImpulse</c>. Hands have none.</summary>
            public const string Haptic = "Haptic";
            /// <summary>
            /// A tracked hand's poke pose (the Hand Interaction profile's <c>poke_ext</c>: the index fingertip, pointing along
            /// the finger). Controllers have none: their poke point is the controller's tip (<see cref="PokePoint"/>).
            /// </summary>
            public const string PokePosition = "Poke Position";
            public const string PokeRotation = "Poke Rotation";
        }

        /// <summary>
        /// One hand's actions (aim and grip pose, tracking state, select and UI press, the grip and menu buttons and the
        /// vibration motor, with the bindings above) in one map, so <see cref="HandDeviceSelector"/> can hold them all on
        /// the same device. With the bindings alone, each action resolves separately: when a controller and a hand both
        /// exist for one hand, the position can come from one and the rotation from the other, and the ray points nowhere
        /// useful.
        /// </summary>
        public static InputActionMap HandMap(bool left)
        {
            string hand = HandUsage(left);
            var map = new InputActionMap((left ? "Left" : "Right") + " Hand");
            Add(map, HandAction.AimPosition, InputActionType.Value, "Vector3", AimBindings(left, "Position"));
            Add(map, HandAction.AimRotation, InputActionType.Value, "Quaternion", AimBindings(left, "Rotation"));
            Add(map, HandAction.AimTrackingState, InputActionType.Value, "Integer", "<XRController>" + hand + "/trackingState");
            foreach (string name in new[] { HandAction.Select, HandAction.UiPress })
            {
                Add(map, name, InputActionType.Button, null,
                    "<XRController>" + hand + "/triggerPressed", "<XRController>" + hand + "/select", "<XRController>" + hand + "/pointerActivated");
            }
            foreach (string name in new[] { HandAction.SelectValue, HandAction.UiPressValue })
            {
                Add(map, name, InputActionType.Value, "Axis",
                    "<XRController>" + hand + "/trigger", "<XRController>" + hand + "/pointerActivateValue");
            }
            // Controllers and the Hand Interaction profile both name their grip pose devicePosition / deviceRotation.
            Add(map, HandAction.GripPosition, InputActionType.Value, "Vector3", "<XRController>" + hand + "/devicePosition");
            Add(map, HandAction.GripRotation, InputActionType.Value, "Quaternion", "<XRController>" + hand + "/deviceRotation");
            Add(map, HandAction.Grip, InputActionType.Button, null, "<XRController>" + hand + "/gripPressed");
            Add(map, HandAction.Menu, InputActionType.Button, null, "<XRController>" + hand + "/menu");
            Add(map, HandAction.Haptic, InputActionType.PassThrough, null, "<XRController>" + hand + "/haptic");
            // The Hand Interaction profile's poke pose (Unity OpenXR's layout and the generic XR SDK one both name it so).
            Add(map, HandAction.PokePosition, InputActionType.Value, "Vector3", "<XRController>" + hand + "/pokePosition");
            Add(map, HandAction.PokeRotation, InputActionType.Value, "Quaternion", "<XRController>" + hand + "/pokeRotation");
            return map;
        }

        /// <summary>
        /// Meta's in-app menu gesture for tracked hands: the palm turned up towards the face, then an index pinch. The
        /// runtime reports it on the non-dominant hand (the left, unless the person set the headset to left-handed) as
        /// the menu-pressed bit of XR Hands' Meta Aim Hand flags; the other hand's palm-up pinch opens Meta's own menu and
        /// never reaches apps. Bound by layout name, so nothing here needs XR Hands: without it the action binds nothing.
        /// </summary>
        public static InputAction MenuGesture(bool left)
        {
            var action = new InputAction((left ? "Left" : "Right") + " Menu Gesture", InputActionType.Value, expectedControlType: "Integer");
            action.AddBinding("<MetaAimHand>" + HandUsage(left) + "/aimFlags");
            return action;
        }

        /// <summary>The menu-pressed bit of the Meta Aim Hand flags (XR Hands' <c>MetaAimFlags.MenuPressed</c>).</summary>
        public const int MetaAimMenuPressed = 1 << 8;

        private static void Add(InputActionMap map, string name, InputActionType type, string controlType, params string[] bindings)
        {
            InputAction action = map.AddAction(name, type, expectedControlLayout: controlType);
            foreach (string binding in bindings) action.AddBinding(binding);
        }
    }
}
