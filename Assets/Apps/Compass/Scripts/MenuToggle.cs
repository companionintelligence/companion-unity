using System;
using Companion.Core.XR;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// On a headset, the left controller's menu button, or Meta's palm-up pinch on the left hand, minimises Compass's panel
    /// and brings it back (<see cref="CompassUi.Minimised"/>): Meta keeps that button and that gesture for an app's menu.
    /// The right hand's are Meta's own and never reach the app.
    /// </summary>
    public sealed class MenuToggle : MonoBehaviour
    {
        private CompassUi _ui;
        private InputAction _menu;
        private InputAction _gesture;
        private bool _gestureDown;

        public static MenuToggle Attach(GameObject host, CompassUi ui, CompanionRig rig)
        {
            var toggle = host.AddComponent<MenuToggle>();
            toggle._ui = ui;
            HandDeviceSelector left = rig != null ? rig.Selector(true) : null;
            toggle._menu = left != null && left.Map != null ? left.Map.FindAction(RigInput.HandAction.Menu) : null;
            if (toggle._menu != null && !toggle._menu.enabled) toggle._menu.Enable();
            toggle._gesture = RigInput.MenuGesture(true);
            toggle._gesture.Enable();
            return toggle;
        }

        private void OnDestroy() => _gesture?.Dispose();

        private void Update()
        {
            if (_ui == null) return;
            bool button = _menu != null && _menu.enabled && _menu.WasPressedThisFrame();
            // Both are read every frame, so the gesture's state stays current while the button is pressed.
            bool gesture = Rising();
            if (button || gesture) _ui.Minimised = !_ui.Minimised;
        }

        /// <summary>The menu-pressed bit of the left Meta Aim Hand's flags turning on.</summary>
        private bool Rising()
        {
            bool now = false;
            if (_gesture != null && _gesture.enabled && _gesture.controls.Count > 0)
            {
                try { now = (_gesture.ReadValue<int>() & RigInput.MetaAimMenuPressed) != 0; }
                catch (InvalidOperationException) { now = false; }
            }
            bool rising = now && !_gestureDown;
            _gestureDown = now;
            return rising;
        }
    }
}
