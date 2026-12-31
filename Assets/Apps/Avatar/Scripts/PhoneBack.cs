using System;
using Companion.Core.Devices;
using Companion.Core.XR;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Companion.Avatar
{
    /// <summary>
    /// Android's Back on a phone or tablet, which Unity reports as Escape. The screen that is in front asks for it each
    /// frame and closes one thing for each press; with nothing left to close the app goes to the background, as Android's
    /// own apps do. It keeps running there, so the conversation and the sign-in, which is only in memory, are still there
    /// when the person comes back.
    /// <para>An input action reads it, not the key's own state: Android sends the press and its release together, and adds
    /// the keyboard they come from with the first of them, so the key's state never showed the first Back.</para>
    /// </summary>
    internal sealed class PhoneBack : IDisposable
    {
        /// <summary>Tests only: the device, in place of the build's own, and what leaving the app does. Null in apps.</summary>
        internal static CompanionDevice? DeviceForTests;
        internal static Action LeaveForTests;

        private readonly InputAction _back = new InputAction("Companion Back", InputActionType.Button, "<Keyboard>/escape");

        public PhoneBack() => _back.Enable();

        public void Dispose() => _back.Dispose();

        /// <summary>Back was pressed in this frame. While the system's keyboard is up, Back is the keyboard's.</summary>
        public bool Pressed
        {
            get
            {
                CompanionRig rig = CompanionRig.Instance;
                CompanionDevice device = DeviceForTests ?? (rig != null ? rig.Traits.Device : BuildIdentity.Device);
                return device == CompanionDevice.AndroidPhone && !TouchScreenKeyboard.visible && _back.WasPressedThisFrame();
            }
        }

        /// <summary>Sends the app to the background.</summary>
        public static void LeaveApp()
        {
            if (LeaveForTests != null)
            {
                LeaveForTests();
                return;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                activity?.Call<bool>("moveTaskToBack", true);
#endif
        }
    }
}
