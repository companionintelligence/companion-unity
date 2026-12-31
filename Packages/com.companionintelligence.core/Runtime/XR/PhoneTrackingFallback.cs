using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;

namespace Companion.Core.XR
{
    /// <summary>
    /// On a phone without AR tracking (no ARCore or ARKit support, or the AR service missing), drops to 3DoF: the
    /// camera turns with the phone's attitude sensor, and the back camera's image (a <see cref="WebCamTexture"/>) is
    /// drawn behind the scene. Ported from CI-AR-Common's <c>CIArModeController</c> and <c>CI3DoFRig</c>, onto the
    /// Input System (the project has the legacy input manager off, so <c>Input.gyro</c> is not available).
    /// <para>The camera image is compiled only into phone builds (and the Editor): any use of <see cref="WebCamTexture"/>
    /// makes Unity add the CAMERA permission on Android and ask for a camera text on macOS, which headset and desktop
    /// builds should not carry for a fallback they never run.</para>
    /// </summary>
    public sealed class PhoneTrackingFallback : MonoBehaviour
    {
        public enum Mode { Starting, SixDof, ThreeDof }

        [Tooltip("Seconds to wait for the AR session to report a state (it may be installing the AR service) before falling back.")]
        public float startTimeoutSeconds = 20f;

        public Mode Current { get; private set; } = Mode.Starting;
        public string Reason { get; private set; } = string.Empty;

        /// <summary>Whether the back camera's image is drawn behind the scene (only without AR tracking).</summary>
        public bool ShowsCamera
        {
            get
            {
#if COMPANION_DEVICE_ANDROID || COMPANION_DEVICE_IOS || UNITY_EDITOR
                return _camera != null;
#else
                return false;
#endif
            }
        }

        private CompanionRig _rig;
#if COMPANION_DEVICE_ANDROID || COMPANION_DEVICE_IOS || UNITY_EDITOR
        private WebCamTexture _camera;
        private RawImage _background;
#endif
        private Quaternion _offset = Quaternion.identity;

        /// <summary>
        /// Tests only: the mode as the start-up check would leave it, without switching the camera (no camera image starts).
        /// </summary>
        internal void SetModeForTests(Mode mode, string reason)
        {
            Current = mode;
            Reason = reason ?? string.Empty;
        }

        /// <summary>Whether an AR session in <paramref name="state"/> means the phone has no 6DoF tracking.</summary>
        public static bool NeedsFallback(ARSessionState state) =>
            state == ARSessionState.Unsupported || state == ARSessionState.None;

        /// <summary>
        /// Whether the session may still say if the phone can track. AR Foundation switches a session off that failed to
        /// start and leaves its state at None, so there is nothing more to wait for.
        /// </summary>
        internal static bool IsUndecided(ARSessionState state, ARSession session) =>
            state == ARSessionState.None && (session == null || session.enabled);

        private IEnumerator Start()
        {
            _rig = GetComponentInParent<CompanionRig>();
            // AR Foundation 6.7 starts the session itself (TryStartAsync, installing the AR service if needed), so
            // this only waits for the session to say whether the phone can track.
            float deadline = Time.realtimeSinceStartup + startTimeoutSeconds;
            while (IsUndecided(ARSession.state, _rig != null ? _rig.Session : null) && Time.realtimeSinceStartup < deadline) yield return null;
            var state = ARSession.state;
            if (NeedsFallback(state)) UseThreeDof("AR tracking unavailable (" + state + ")");
            else
            {
                Current = Mode.SixDof;
                Reason = "AR tracking available (" + state + ")";
            }
            Debug.Log("[PhoneTrackingFallback] " + Current + ": " + Reason);
        }

        private void UseThreeDof(string reason)
        {
            Current = Mode.ThreeDof;
            Reason = reason;
            if (_rig == null || _rig.Camera == null) return;

            if (_rig.Session != null) _rig.Session.enabled = false;
            var cameraGo = _rig.Camera.gameObject;
            var pose = cameraGo.GetComponent<TrackedPoseDriver>();
            if (pose != null) pose.enabled = false;
            var background = cameraGo.GetComponent<ARCameraBackground>();
            if (background != null) background.enabled = false;
            if (_rig.CameraManager != null) _rig.CameraManager.enabled = false;
            _rig.Camera.transform.localPosition = new Vector3(0f, 1.5f, 0f);

            if (AttitudeSensor.current != null) InputSystem.EnableDevice(AttitudeSensor.current);
            StartCameraImage();
        }

        // Back from the camera question or the system settings, where the person may have allowed the camera.
        private void OnApplicationFocus(bool focused)
        {
            if (focused && Current == Mode.ThreeDof && !ShowsCamera && _rig != null && _rig.Camera != null) StartCameraImage();
        }

        private void StartCameraImage()
        {
#if COMPANION_DEVICE_ANDROID || COMPANION_DEVICE_IOS || UNITY_EDITOR
            if (WebCamTexture.devices.Length == 0) return;
            var chosen = WebCamTexture.devices[0];
            foreach (var device in WebCamTexture.devices)
            {
                if (!device.isFrontFacing) { chosen = device; break; }
            }

            var canvasGo = new GameObject("Camera Image", typeof(Canvas));
            canvasGo.transform.SetParent(_rig.Camera.transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = _rig.Camera;
            canvas.planeDistance = _rig.Camera.farClipPlane * 0.95f;
            canvas.sortingOrder = -1000;

            var imageGo = new GameObject("Image", typeof(RectTransform), typeof(RawImage));
            imageGo.transform.SetParent(canvasGo.transform, false);
            _background = imageGo.GetComponent<RawImage>();
            _background.raycastTarget = false;

            _camera = new WebCamTexture(chosen.name, Screen.width, Screen.height);
            _background.texture = _camera;
            _camera.Play();
#endif
        }

        private void Update()
        {
            if (Current != Mode.ThreeDof || _rig == null || _rig.Camera == null) return;

            var sensor = AttitudeSensor.current;
            if (sensor != null && sensor.enabled)
                _rig.Camera.transform.localRotation = _offset * AttitudeToUnity(sensor.attitude.ReadValue());

#if COMPANION_DEVICE_ANDROID || COMPANION_DEVICE_IOS || UNITY_EDITOR
            if (_camera != null && _background != null && _camera.width > 16)
            {
                var rect = _background.rectTransform;
                rect.localEulerAngles = new Vector3(0f, 0f, -_camera.videoRotationAngle);
                rect.localScale = new Vector3(1f, _camera.videoVerticallyMirrored ? -1f : 1f, 1f);
                rect.sizeDelta = CoveringSize(((RectTransform)rect.parent).rect.size, new Vector2(_camera.width, _camera.height),
                                              _camera.videoRotationAngle);
            }
#endif
        }

        /// <summary>
        /// The size at which a camera picture covers the whole screen once it is turned by <paramref name="degrees"/>, in its
        /// own proportions: what does not fit is cut off at the edges. The size is that of the picture before it is turned.
        /// </summary>
        internal static Vector2 CoveringSize(Vector2 screen, Vector2 picture, int degrees)
        {
            Vector2 toCover = degrees % 180 != 0 ? new Vector2(screen.y, screen.x) : screen;
            return picture * Mathf.Max(toCover.x / picture.x, toCover.y / picture.y);
        }

        /// <summary>Turns the view so the phone's current heading is straight ahead.</summary>
        public void Recenter()
        {
            if (_rig == null || _rig.Camera == null) return;
            var forward = _rig.Camera.transform.forward;
            forward.y = 0f;
            float yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            _offset = Quaternion.Euler(0f, -yaw, 0f) * _offset;
        }

        /// <summary>The device attitude (right-handed, z up) as a Unity camera rotation.</summary>
        public static Quaternion AttitudeToUnity(Quaternion q) =>
            Quaternion.Euler(90f, 0f, 0f) * new Quaternion(q.x, q.y, -q.z, -q.w);

        private void OnDestroy()
        {
#if COMPANION_DEVICE_ANDROID || COMPANION_DEVICE_IOS || UNITY_EDITOR
            if (_camera != null) _camera.Stop();
#endif
        }
    }
}
