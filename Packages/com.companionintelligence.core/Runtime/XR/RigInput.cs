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
    }
}
