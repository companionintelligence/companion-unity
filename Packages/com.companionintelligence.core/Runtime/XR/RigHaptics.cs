using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.OpenXR.Input;

namespace Companion.Core.XR
{
    /// <summary>
    /// Short vibrations on the rig's controllers. Each hand's motor is its <see cref="RigInput.HandMap"/>'s
    /// <see cref="RigInput.HandAction.Haptic"/> action, held on the device that hand follows (<see cref="HandDeviceSelector"/>),
    /// so a pulse reaches the controller in that hand and no other. Unity OpenXR sends it as an OpenXR haptic action.
    /// <para>Tracked hands have no motor: a pulse for a hand is skipped and counted, and the app's sounds carry the
    /// feedback alone, as Meta's hands guidance asks. The rig adds this component on headsets.</para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RigHaptics : MonoBehaviour
    {
        [Tooltip("Scales every pulse; 0 turns vibration off.")]
        [Range(0f, 1f)] public float strength = 1f;

        private HandDeviceSelector _left;
        private HandDeviceSelector _right;
        private bool _warned;

        /// <summary>Pulses sent to a controller since start.</summary>
        public int Sent { get; private set; }

        /// <summary>Pulses not sent: no tracked device in that hand, a hand without a motor, or vibration off.</summary>
        public int Skipped { get; private set; }

        /// <summary>The last pulse sent: which hand, its amplitude and length, and the device's layout.</summary>
        public string LastPulse { get; private set; } = "";

        /// <summary>A pulse was sent: left hand or not, amplitude (0..1), seconds. Tests and the input log listen.</summary>
        public event Action<bool, float, float> Pulsed;

        public void Init(HandDeviceSelector left, HandDeviceSelector right)
        {
            _left = left;
            _right = right;
        }

        /// <summary>One pulse on one hand. Returns true when it went to a controller.</summary>
        public bool Pulse(bool left, float amplitude, float seconds)
        {
            HandDeviceSelector selector = left ? _left : _right;
            InputDevice device = selector != null ? selector.Current : null;
            InputAction action = selector != null && selector.Map != null ? selector.Map.FindAction(RigInput.HandAction.Haptic) : null;
            float value = Mathf.Clamp01(amplitude * strength);
            if (device == null || action == null || value <= 0f || seconds <= 0f || !HasMotor(device))
            {
                Skipped++;
                return false;
            }
            try
            {
                if (!action.enabled) action.Enable();
                OpenXRInput.SendHapticImpulse(action, value, seconds, device);
            }
            catch (Exception e)
            {
                // Outside an OpenXR session (the Editor, tests) the plug-in may have nothing to send through.
                Skipped++;
                if (!_warned) Debug.LogWarning(XrInputDiagnostics.Tag + " haptics unavailable: " + e.Message);
                _warned = true;
                return false;
            }
            Sent++;
            LastPulse = (left ? "left " : "right ") + value.ToString("0.00") + " " + Mathf.RoundToInt(seconds * 1000f) + " ms on " + device.layout;
            Pulsed?.Invoke(left, value, seconds);
            return true;
        }

        /// <summary>The same pulse on both hands.</summary>
        public void PulseBoth(float amplitude, float seconds)
        {
            Pulse(true, amplitude, seconds);
            Pulse(false, amplitude, seconds);
        }

        /// <summary>Whether the device has a vibration motor: controllers do, tracked hands do not.</summary>
        public static bool HasMotor(InputDevice device) => device != null && device.TryGetChildControl("haptic") != null;
    }
}
