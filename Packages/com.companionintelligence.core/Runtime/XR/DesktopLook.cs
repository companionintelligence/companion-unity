using UnityEngine;
using UnityEngine.InputSystem;

namespace Companion.Core.XR
{
    /// <summary>
    /// Desktop and Editor camera: hold the right mouse button and move to look, WASD to walk, Q and E to go down and
    /// up. The left button stays free for clicking world-space panels.
    /// </summary>
    public sealed class DesktopLook : MonoBehaviour
    {
        public float lookSpeed = 0.15f;
        public float moveSpeed = 1.5f;

        private float _yaw;
        private float _pitch;

        private void OnEnable()
        {
            var e = transform.localEulerAngles;
            _yaw = e.y;
            _pitch = e.x > 180f ? e.x - 360f : e.x;
        }

        private void Update()
        {
            var mouse = Mouse.current;
            if (mouse != null && mouse.rightButton.isPressed)
            {
                var delta = mouse.delta.ReadValue();
                _yaw += delta.x * lookSpeed;
                _pitch = Mathf.Clamp(_pitch - delta.y * lookSpeed, -85f, 85f);
                transform.localRotation = Quaternion.Euler(_pitch, _yaw, 0f);
            }

            var keyboard = Keyboard.current;
            if (keyboard == null) return;
            var move = Vector3.zero;
            if (keyboard.wKey.isPressed) move += Vector3.forward;
            if (keyboard.sKey.isPressed) move += Vector3.back;
            if (keyboard.aKey.isPressed) move += Vector3.left;
            if (keyboard.dKey.isPressed) move += Vector3.right;
            if (keyboard.eKey.isPressed) move += Vector3.up;
            if (keyboard.qKey.isPressed) move += Vector3.down;
            if (move == Vector3.zero) return;
            var flatForward = Quaternion.Euler(0f, _yaw, 0f);
            transform.localPosition += flatForward * move.normalized * (moveSpeed * Time.deltaTime);
        }
    }
}
