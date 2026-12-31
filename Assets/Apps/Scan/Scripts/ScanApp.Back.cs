using Companion.Core.Devices;
using UnityEngine.InputSystem;

namespace Companion.Apps.Scan
{
    /// Android's Back on a phone. What it does on each page: HandlePhoneBack.
    public sealed partial class ScanApp
    {
        // An action hears a press that begins and ends between two frames, and one that comes with the keyboard's first event.
        // Asking the keyboard each frame missed the first Back of every run: Android adds its keyboard with that very press.
        private InputAction _backAction;
        private bool _backPressed;

        private void ListenForBack()
        {
            if (_dock == null || _traits.Device != CompanionDevice.AndroidPhone) return;
            _backAction = new InputAction("Back", InputActionType.Button, "<Keyboard>/escape");
            _backAction.performed += _ => _backPressed = true;
            _backAction.Enable();
        }

        private void StopListeningForBack()
        {
            _backAction?.Dispose();
            _backAction = null;
        }
    }
}
