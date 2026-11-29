using UnityEngine.InputSystem;

namespace Companion.Core.XR
{
    /// <summary>
    /// The input bindings the rig uses, made in code so the core package needs no input action asset. Each action
    /// lists every device that can drive it, and whichever is present does:
    /// <list type="bullet">
    /// <item>Head: an OpenXR headset (<c>&lt;XRHMD&gt;</c>) or a phone's AR camera (<c>&lt;HandheldARInputDevice&gt;</c>).</item>
    /// <item>Aim: the OpenXR pointer pose of a controller (Oculus Touch, Meta Quest Touch Plus, Khronos Simple) or of a
    /// hand (Hand Interaction profile). All of them are <c>XRController</c> layouts with <c>pointerPosition</c>.</item>
    /// <item>Select: a controller's trigger, the Khronos Simple <c>select</c>, or a hand's aim-activate gesture.</item>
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

        public static InputAction AimPosition(bool left)
        {
            var action = new InputAction((left ? "Left" : "Right") + " Aim Position", InputActionType.Value, expectedControlType: "Vector3");
            action.AddBinding("<XRController>" + HandUsage(left) + "/pointerPosition");
            return action;
        }

        public static InputAction AimRotation(bool left)
        {
            var action = new InputAction((left ? "Left" : "Right") + " Aim Rotation", InputActionType.Value, expectedControlType: "Quaternion");
            action.AddBinding("<XRController>" + HandUsage(left) + "/pointerRotation");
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
        }

        /// <summary>
        /// One hand's actions (aim pose, tracking state, select and UI press, with the bindings above) in one map, so
        /// <see cref="HandDeviceSelector"/> can hold them all on the same device. With the bindings alone, each action
        /// resolves separately: when a controller and a hand both exist for one hand, the position can come from one and
        /// the rotation from the other, and the ray points nowhere useful.
        /// </summary>
        public static InputActionMap HandMap(bool left)
        {
            string hand = HandUsage(left);
            var map = new InputActionMap((left ? "Left" : "Right") + " Hand");
            Add(map, HandAction.AimPosition, InputActionType.Value, "Vector3", "<XRController>" + hand + "/pointerPosition");
            Add(map, HandAction.AimRotation, InputActionType.Value, "Quaternion", "<XRController>" + hand + "/pointerRotation");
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
            return map;
        }

        private static void Add(InputActionMap map, string name, InputActionType type, string controlType, params string[] bindings)
        {
            InputAction action = map.AddAction(name, type, expectedControlLayout: controlType);
            foreach (string binding in bindings) action.AddBinding(binding);
        }
    }
}
