using Companion.Core.Devices;
using Companion.Core.UI;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;

namespace Companion.Core.XR
{
    /// <summary>
    /// One rig for every device. Put this component in a scene and it builds, at start, the rig the device needs:
    /// <list type="bullet">
    /// <item><b>Phones (ARCore, ARKit):</b> an AR Session and an XR Origin whose camera has an AR Camera Manager and an
    /// AR Camera Background, so the camera feed draws behind the scene. The pose comes from the phone's AR tracking;
    /// without it, <see cref="PhoneTrackingFallback"/> drops to 3DoF. Touch reaches world-space panels through the XR
    /// UI input module.</item>
    /// <item><b>Headsets (OpenXR):</b> an XR Origin at floor level whose camera follows the headset, with a ray
    /// interactor on each hand that a controller or a tracked hand aims. On passthrough headsets the camera clears to
    /// transparent black and has an AR Camera Manager, which turns Meta's passthrough on. On see-through glasses black
    /// is transparent, so the camera clears to black.</item>
    /// <item><b>macOS and the Editor:</b> a plain camera at eye height with mouse look (<see cref="DesktopLook"/>).</item>
    /// </list>
    /// The rig is made from code, not from a prefab, so it is the same in every scene and needs no input action asset.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-1000)]
    public sealed class CompanionRig : MonoBehaviour
    {
        [Tooltip("Eye height of the desktop camera, in metres.")]
        public float desktopEyeHeight = 1.6f;

        [Tooltip("Show a ray from each hand on headsets.")]
        public bool showRays = true;

        public static CompanionRig Instance { get; private set; }

        /// <summary>
        /// Tests only: the device Awake builds the rig for, in place of the build's own (the Editor builds the desktop
        /// rig). Play-mode tests set it to build a Quest rig in the same order the headset does. Null in apps.
        /// </summary>
        internal static DeviceTraits? TraitsOverrideForTests;

        public DeviceTraits Traits { get; private set; }
        public XROrigin Origin { get; private set; }
        public Camera Camera { get; private set; }
        public Transform Head => Camera != null ? Camera.transform : null;
        public ARSession Session { get; private set; }
        public ARCameraManager CameraManager { get; private set; }
        public XRRayInteractor LeftRay { get; private set; }
        public XRRayInteractor RightRay { get; private set; }
        /// <summary>Headsets only: each hand's grip pose (a controller's handle, a hand's palm), which hand panels hover above.</summary>
        public Transform LeftGrip { get; private set; }
        public Transform RightGrip { get; private set; }
        /// <summary>Phones only: the 3DoF fallback for a phone without AR tracking.</summary>
        public PhoneTrackingFallback Fallback { get; private set; }
        /// <summary>Headsets only: the input log (<c>[xr-input]</c> lines) that device tests read.</summary>
        public XrInputDiagnostics Diagnostics { get; private set; }
        /// <summary>Headsets only: controller vibration, per hand.</summary>
        public RigHaptics Haptics { get; private set; }
        /// <summary>The interface sounds, on the camera (which has the audio listener).</summary>
        public UiSounds Sounds { get; private set; }
        /// <summary>Click, hover and panel sounds and pulses.</summary>
        public UiFeedback Feedback { get; private set; }
        public bool IsBuilt { get; private set; }

        private HandDeviceSelector _leftSelector;
        private HandDeviceSelector _rightSelector;

        /// <summary>The device choice and actions of one hand (headsets), or null.</summary>
        public HandDeviceSelector Selector(bool left) => left ? _leftSelector : _rightSelector;

        /// <summary>One hand's grip pose (headsets), or null.</summary>
        public Transform Grip(bool left) => left ? LeftGrip : RightGrip;

        /// <summary>One hand's ray (headsets), or null.</summary>
        public XRRayInteractor Ray(bool left) => left ? LeftRay : RightRay;

        /// <summary>True while that hand follows a tracked controller or tracked hand.</summary>
        public bool IsHandTracked(bool left)
        {
            HandDeviceSelector selector = Selector(left);
            return selector != null && selector.IsCurrentTracked;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning("[CompanionRig] A second rig in the scene was removed.", this);
                Destroy(gameObject);
                return;
            }
            Instance = this;
            Build(TraitsOverrideForTests ?? BuildIdentity.Traits);
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>Builds the rig for <paramref name="traits"/>. Called once from Awake; public for tests.</summary>
        public void Build(DeviceTraits traits)
        {
            if (IsBuilt) return;
            Traits = traits;
            RemoveOtherCameras();

            if (traits.Stack == XrStack.None) BuildDesktop();
            else BuildXr(traits);

            WorldUi.EnsureEventSystem();
            if (Camera != null) Sounds = UiSounds.Ensure(Camera.gameObject);
            if (traits.IsHeadset && LeftRay != null)
            {
                Haptics = gameObject.AddComponent<RigHaptics>();
                Haptics.Init(_leftSelector, _rightSelector);
                // Headsets log their input path ([xr-input] lines), so a device log shows where a press is lost.
                Diagnostics = gameObject.AddComponent<XrInputDiagnostics>();
            }
            Feedback = gameObject.AddComponent<UiFeedback>();
            Feedback.Init(this);
            IsBuilt = true;
            Debug.Log("[CompanionRig] Built the " + traits.DisplayName + " rig (" + traits.Stack + ", " + traits.Display + ").");
        }

        private void BuildDesktop()
        {
            var cameraGo = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
            cameraGo.tag = "MainCamera";
            cameraGo.transform.SetParent(transform, false);
            cameraGo.transform.localPosition = new Vector3(0f, desktopEyeHeight, 0f);
            Camera = cameraGo.GetComponent<Camera>();
            Camera.clearFlags = CameraClearFlags.SolidColor;
            Camera.backgroundColor = UiTheme.Hex(0x101917);
            Camera.nearClipPlane = 0.05f;
            cameraGo.AddComponent<DesktopLook>();
        }

        private void BuildXr(DeviceTraits traits)
        {
            // AR Foundation's session drives ARCore and ARKit, and the AR features of Meta OpenXR and Android XR.
            var sessionGo = new GameObject("AR Session");
            sessionGo.transform.SetParent(transform, false);
            Session = sessionGo.AddComponent<ARSession>();
            sessionGo.AddComponent<ARInputManager>();

            // Build the origin inactive, so XR Origin's Awake sees its camera and offset already set.
            var originGo = new GameObject("XR Origin");
            originGo.SetActive(false);
            originGo.transform.SetParent(transform, false);
            Origin = originGo.AddComponent<XROrigin>();

            var offsetGo = new GameObject("Camera Offset");
            offsetGo.transform.SetParent(originGo.transform, false);

            var cameraGo = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
            cameraGo.tag = "MainCamera";
            cameraGo.transform.SetParent(offsetGo.transform, false);
            Camera = cameraGo.GetComponent<Camera>();
            Camera.nearClipPlane = 0.05f;
            Camera.farClipPlane = 200f;
            Camera.clearFlags = CameraClearFlags.SolidColor;

            var head = cameraGo.AddComponent<TrackedPoseDriver>();
            head.positionInput = new InputActionProperty(RigInput.HeadPosition());
            head.rotationInput = new InputActionProperty(RigInput.HeadRotation());
            head.trackingStateInput = new InputActionProperty(RigInput.HeadTrackingState());

            Origin.Camera = Camera;
            Origin.CameraFloorOffsetObject = offsetGo;

            if (traits.UsesArFoundation)
            {
                // Phone: the camera feed is the background.
                Origin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.NotSpecified;
                Origin.CameraYOffset = 0f;
                Camera.backgroundColor = Color.black;
                CameraManager = cameraGo.AddComponent<ARCameraManager>();
                cameraGo.AddComponent<ARCameraBackground>();
                // Without AR tracking, fall back to 3DoF with the camera image (CI-AR-Common's approach).
                Fallback = gameObject.AddComponent<PhoneTrackingFallback>();
            }
            else
            {
                Origin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Floor;
                Origin.CameraYOffset = 0f;
                // Transparent black: passthrough shows through on Quest (Meta asks for alpha 0), and black is clear on
                // an additive see-through display.
                Camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
                if (traits.Display == DisplayKind.VideoPassthrough) CameraManager = cameraGo.AddComponent<ARCameraManager>();

                var manager = new GameObject("XR Interaction Manager").AddComponent<XRInteractionManager>();
                manager.transform.SetParent(transform, false);
                LeftRay = BuildHand(offsetGo.transform, true, manager, out Transform leftGrip, out _leftSelector);
                RightRay = BuildHand(offsetGo.transform, false, manager, out Transform rightGrip, out _rightSelector);
                LeftGrip = leftGrip;
                RightGrip = rightGrip;
            }

            originGo.SetActive(true);
        }

        private XRRayInteractor BuildHand(Transform parent, bool left, XRInteractionManager manager, out Transform grip, out HandDeviceSelector selector)
        {
            var handGo = new GameObject(left ? "Left Hand" : "Right Hand");
            handGo.SetActive(false);
            handGo.transform.SetParent(parent, false);

            // All of this hand's actions live in one map, which the selector holds on one tracked device at a time.
            InputActionMap actions = RigInput.HandMap(left);
            var pose = handGo.AddComponent<TrackedPoseDriver>();
            pose.positionInput = new InputActionProperty(actions[RigInput.HandAction.AimPosition]);
            pose.rotationInput = new InputActionProperty(actions[RigInput.HandAction.AimRotation]);
            pose.trackingStateInput = new InputActionProperty(actions[RigInput.HandAction.AimTrackingState]);

            // The grip pose, from the same device: what a hand panel hovers above.
            var gripGo = new GameObject(left ? "Left Grip" : "Right Grip");
            gripGo.transform.SetParent(parent, false);
            var gripPose = gripGo.AddComponent<TrackedPoseDriver>();
            gripPose.positionInput = new InputActionProperty(actions[RigInput.HandAction.GripPosition]);
            gripPose.rotationInput = new InputActionProperty(actions[RigInput.HandAction.GripRotation]);
            gripPose.trackingStateInput = new InputActionProperty(actions[RigInput.HandAction.AimTrackingState]);
            grip = gripGo.transform;

            var ray = handGo.AddComponent<XRRayInteractor>();
            ray.interactionManager = manager;
            ray.enableUIInteraction = true;
            ray.maxRaycastDistance = 20f;
            UseActions(ray.selectInput, actions[RigInput.HandAction.Select], actions[RigInput.HandAction.SelectValue]);
            UseActions(ray.uiPressInput, actions[RigInput.HandAction.UiPress], actions[RigInput.HandAction.UiPressValue]);
            selector = handGo.AddComponent<HandDeviceSelector>();
            selector.Init(actions, left);
            ray.activateInput.inputSourceMode = XRInputButtonReader.InputSourceMode.Unused;
            ray.uiScrollInput.inputSourceMode = XRInputValueReader.InputSourceMode.Unused;

            if (showRays)
            {
                var line = handGo.AddComponent<XRInteractorLineVisual>();
                line.lineWidth = 0.004f;
                line.validColorGradient = Solid(UiTheme.Hex(0x8ff0d4));
                line.invalidColorGradient = Solid(UiTheme.Hex(0xc5e8dc, 0.35f));
                var renderer = handGo.GetComponent<LineRenderer>();
                var shader = Shader.Find("Sprites/Default");
                if (renderer != null && shader != null) renderer.sharedMaterial = new Material(shader) { name = "Companion Ray" };
            }

            handGo.SetActive(true);
            return ray;
        }

        private static void UseActions(XRInputButtonReader reader, InputAction performed, InputAction value)
        {
            reader.inputSourceMode = XRInputButtonReader.InputSourceMode.InputAction;
            reader.inputActionPerformed = performed;
            reader.inputActionValue = value;
        }

        private static Gradient Solid(Color color)
        {
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(color, 0f), new GradientColorKey(color, 1f) },
                             new[] { new GradientAlphaKey(color.a, 0f), new GradientAlphaKey(color.a, 1f) });
            return gradient;
        }

        /// <summary>The rig owns the main camera: any other camera in the scene would render over it.</summary>
        private void RemoveOtherCameras()
        {
            foreach (var other in FindObjectsByType<Camera>(FindObjectsInactive.Exclude))
            {
                if (other.transform.IsChildOf(transform)) continue;
                Debug.LogWarning("[CompanionRig] Disabled the scene camera '" + other.name + "': the rig provides the camera.", other);
                other.gameObject.SetActive(false);
            }
        }
    }
}
