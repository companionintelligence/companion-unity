using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Utilities;
using UnityEngine.InputSystem.XR;

namespace Companion.Core.XR
{
    /// <summary>
    /// Holds one hand's actions (a <see cref="RigInput.HandMap"/>) on a single device: the tracked controller or tracked
    /// hand (Unity OpenXR makes an <c>XRController</c> device per interaction profile, all with the hand's usage). It keeps
    /// the current device while it stays tracked and moves to another tracked one only when it is lost, so the ray never
    /// mixes one device's position with another's rotation, and never flips between two tracked devices. With no tracked
    /// device it lets the map bind any device again, so the first one to report tracking is picked up.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HandDeviceSelector : MonoBehaviour
    {
        private InputActionMap _map;
        private bool _left;

        /// <summary>The device the hand's actions follow, or null while none is tracked.</summary>
        public InputDevice Current { get; private set; }

        /// <summary>The hand's actions, held on <see cref="Current"/>.</summary>
        public InputActionMap Map => _map;

        /// <summary>True while the hand follows a device that reports itself tracked.</summary>
        public bool IsCurrentTracked => Current != null && Current.added && IsTracked(Current);

        public void Init(InputActionMap map, bool left)
        {
            _map = map;
            _left = left;
            Choose();
        }

        private void OnEnable() => InputSystem.onDeviceChange += OnDeviceChange;

        private void OnDisable() => InputSystem.onDeviceChange -= OnDeviceChange;

        private void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (device is XRController) Choose();
        }

        private void Update() => Choose();

        /// <summary>Checks the choice; public so tests can run it between input updates.</summary>
        public void Choose()
        {
            if (_map == null) return;
            if (Current != null && Current.added && IsTracked(Current)) return;

            InputDevice best = null;
            InternedString usage = _left ? CommonUsages.LeftHand : CommonUsages.RightHand;
            foreach (InputDevice device in InputSystem.devices)
            {
                if (!(device is XRController) || !device.enabled || !device.usages.Contains(usage) || !IsTracked(device)) continue;
                if (best == null || device.lastUpdateTime > best.lastUpdateTime) best = device;
            }
            if (best == Current) return;
            Current = best;
            _map.devices = best != null ? new ReadOnlyArray<InputDevice>(new[] { best }) : (ReadOnlyArray<InputDevice>?)null;
            Debug.Log(XrInputDiagnostics.Tag + " " + (_left ? "left" : "right") + " hand follows " +
                      (best != null ? best.layout + " " + best.path : "any device (none tracked)"));
        }

        /// <summary>Tracked: OpenXR reports the device tracked, or its pose valid in both position and rotation.</summary>
        public static bool IsTracked(InputDevice device)
        {
            if (device.TryGetChildControl("isTracked") is ButtonControl tracked && tracked.isPressed) return true;
            const int positionAndRotation = 3; // InputTrackingState.Position | InputTrackingState.Rotation
            return device.TryGetChildControl("trackingState") is IntegerControl state &&
                   (state.ReadValue() & positionAndRotation) == positionAndRotation;
        }
    }
}
