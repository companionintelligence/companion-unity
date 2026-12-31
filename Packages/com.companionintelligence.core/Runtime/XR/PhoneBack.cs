using System;
using Companion.Core.Devices;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Companion.Core.XR
{
    /// <summary>
    /// Android's Back on a phone or tablet, which Unity reports as Escape, the same in every product. The screen that is in
    /// front asks for it each frame and closes one thing for each press; what that is, each app decides.
    /// <para>An input action reads it, not the key's own state: Android sends the press and its release together, and adds
    /// the keyboard they come from with the first of them, so the key's state never showed the first Back.</para>
    /// </summary>
    public sealed class PhoneBack : IDisposable
    {
        /// <summary>The Back that closes the system's keyboard is the keyboard's, also when it arrives just after.</summary>
        private const float KeyboardGraceSeconds = 0.3f;

        /// <summary>Tests only: the device, in place of the build's own, and what leaving the app does. Null in apps.</summary>
        internal static CompanionDevice? DeviceForTests;
        internal static Action LeaveForTests;

        private readonly InputAction _back = new InputAction("Companion Back", InputActionType.Button, "<Keyboard>/escape");
        private int _pressedInFrame = -1;
        private float _typingSeenAt = float.NegativeInfinity;

        public PhoneBack()
        {
            _back.performed += _ => _pressedInFrame = Time.frameCount;
            _back.Enable();
        }

        public void Dispose() => _back.Dispose();

        /// <summary>
        /// Whether Back was pressed since the last frame, once for each press. <paramref name="typing"/> says that the app has
        /// the system's keyboard open for a field, which Unity itself may not show yet or any more.
        /// </summary>
        public bool TakePress(bool typing = false)
        {
            if (typing || TouchScreenKeyboard.visible) _typingSeenAt = Time.unscaledTime;
            bool pressed = _pressedInFrame >= 0 && Time.frameCount - _pressedInFrame <= 1;
            _pressedInFrame = -1;
            if (!pressed || Time.unscaledTime - _typingSeenAt <= KeyboardGraceSeconds) return false;
            CompanionRig rig = CompanionRig.Instance;
            return (DeviceForTests ?? (rig != null ? rig.Traits.Device : BuildIdentity.Device)) == CompanionDevice.AndroidPhone;
        }

        /// <summary>
        /// Sends the app to the background, as Android's own apps do when nothing is left to close. It keeps running there, so
        /// what is only in memory, such as a conversation or a sign-in, is still there when the person comes back.
        /// </summary>
        public static void LeaveApp()
        {
            if (LeaveForTests != null)
            {
                LeaveForTests();
                return;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    activity?.Call<bool>("moveTaskToBack", true);
            }
            catch (AndroidJavaException e)
            {
                Debug.LogWarning("[PhoneBack] Android did not put the app away: " + e.Message);
            }
#endif
        }
    }
}
