using System.Collections;
using System.Collections.Generic;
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
    /// interactor on each hand that a controller or a tracked hand aims, and a poke interactor at each index fingertip
    /// (or controller tip), so any button can be pressed by touching it as well as by pointing at it. Each hand's poke
    /// comes before its ray (an XR Interaction Group): while the fingertip is within poke reach of a panel,
    /// that hand's ray stands down. The hands' outlines are drawn whenever they are tracked (<see cref="HandOutline"/>).
    /// On passthrough headsets the camera clears to transparent black and has an AR Camera Manager, which turns Meta's
    /// passthrough on. On see-through glasses black is transparent, so the camera clears to black.</item>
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

        /// <summary>
        /// The poke interactors' reach, in metres: a fingertip this close to a panel's surface is touching it (it hovers what
        /// is under it, and its ray stands down). XR Interaction Toolkit's own default; a press needs the fingertip to
        /// reach the button's face.
        /// </summary>
        public const float PokeReach = 0.1f;

        // A hovering poke blocks the same hand's pinch ray. On Aura the hands are close together at
        // the wrist panel, so reserve just the final 5 cm for direct touch. Contact still requires
        // reaching the face, and the anchor holds still throughout the longer approach.
        internal const float AuraHandPokeReach = 0.05f;

        /// <summary>How far a hand's ray reaches when nothing has asked for more, in metres: panels within reach of a person.</summary>
        public const float DefaultRayReach = 20f;

        public static CompanionRig Instance { get; private set; }

        private float _rayReach = DefaultRayReach;

        /// <summary>
        /// How far each hand's ray reaches, in metres (headsets): the farthest UI it can press. An app that draws something
        /// to press farther away sets it to cover that, as Compass does for its place labels (drawn up to 60 m away; the
        /// default 20 m ray passed under every far label in the 2026-12-01 simulator test). The drawn ray stays its own length.
        /// </summary>
        public float RayReach
        {
            get => _rayReach;
            set
            {
                _rayReach = Mathf.Max(0.5f, value);
                if (LeftRay != null) LeftRay.maxRaycastDistance = _rayReach;
                if (RightRay != null) RightRay.maxRaycastDistance = _rayReach;
            }
        }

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
        /// <summary>Headsets only: each hand's poke interactor, which presses UI it touches.</summary>
        public XRPokeInteractor LeftPoke { get; private set; }
        public XRPokeInteractor RightPoke { get; private set; }
        /// <summary>Headsets only: each hand's touch point (its index fingertip or controller tip), which its poke follows.</summary>
        public PokePoint LeftPokePoint { get; private set; }
        public PokePoint RightPokePoint { get; private set; }
        /// <summary>Headsets only: the hands' outlines.</summary>
        public HandOutline Outline { get; private set; }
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

        /// <summary>One hand's poke interactor (headsets), or null.</summary>
        public XRPokeInteractor Poke(bool left) => left ? LeftPoke : RightPoke;

        /// <summary>One hand's touch point (headsets), or null.</summary>
        public PokePoint PokePointOf(bool left) => left ? LeftPokePoint : RightPokePoint;

        /// <summary>
        /// Lets one hand touch UI, or stops it: a hand panel turns its own hand's poke off while it hovers above that hand,
        /// since that hand could only touch it by accident.
        /// </summary>
        public void SetPokeAllowed(bool left, bool allowed)
        {
            PokePoint point = PokePointOf(left);
            if (point == null || point.Allowed == allowed) return;
            point.Allowed = allowed;
            point.Refresh();
        }

        /// <summary>True while that hand follows a tracked controller or tracked hand.</summary>
        public bool IsHandTracked(bool left)
        {
            HandDeviceSelector selector = Selector(left);
            return selector != null && selector.IsCurrentTracked;
        }

        /// <summary>What each hand of a headset holds now, for hints that name a control.</summary>
        public enum HeldInput
        {
            /// <summary>Nothing tracked yet (or not a headset).</summary>
            None,
            /// <summary>A tracked controller, with its grip and menu buttons.</summary>
            Controller,
            /// <summary>A tracked hand: it touches or pinches, and has no grip button.</summary>
            Hand,
        }

        /// <summary>What that hand follows now: a tracked controller, a tracked hand, or nothing.</summary>
        public HeldInput Holds(bool left)
        {
            HandDeviceSelector selector = Selector(left);
            if (selector == null || !selector.IsCurrentTracked) return HeldInput.None;
            return PokePoint.IsHandDevice(selector.Current) ? HeldInput.Hand : HeldInput.Controller;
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

        private IEnumerator Start() => HandTrackingPermission.AskOnce(Traits.Device);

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
            if (XrStart.Failed(traits)) XrStart.Tell(traits);
            else Debug.Log("[CompanionRig] Built the " + traits.DisplayName + " rig (" + traits.Stack + ", " + traits.Display + ").");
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
            // The Compass Frame profile uses the OpenXR poses directly. Lepton has no AR Foundation
            // session or camera provider in this build, so leave tracking to the OpenXR loader.
            bool opaque = traits.Device == CompanionDevice.SteamFrame && BuildIdentity.Product == CompanionProduct.Compass;
            if (!opaque)
            {
                var sessionGo = new GameObject("AR Session");
                sessionGo.transform.SetParent(transform, false);
                Session = sessionGo.AddComponent<ARSession>();
                sessionGo.AddComponent<ARInputManager>();
            }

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
                Origin.CameraYOffset = 0f;
                Camera.backgroundColor = Color.black;
                CameraManager = cameraGo.AddComponent<ARCameraManager>();
                cameraGo.AddComponent<ARCameraBackground>();
                // Without AR tracking, fall back to 3DoF with the camera image (CI-AR-Common's approach).
                Fallback = gameObject.AddComponent<PhoneTrackingFallback>();
            }
            else
            {
                Origin.CameraYOffset = 0f;
                // Transparent black: passthrough shows through on Quest (Meta asks for alpha 0), and black is clear on
                // an additive see-through display.
                Camera.backgroundColor = opaque ? UiTheme.Hex(0x101917) : new Color(0f, 0f, 0f, 0f);
                if (!opaque && traits.Display == DisplayKind.VideoPassthrough) CameraManager = cameraGo.AddComponent<ARCameraManager>();

                var manager = new GameObject("XR Interaction Manager").AddComponent<XRInteractionManager>();
                manager.transform.SetParent(transform, false);
                LeftRay = BuildHand(offsetGo.transform, true, manager, out Transform leftGrip, out _leftSelector, out PokePoint leftPoke);
                RightRay = BuildHand(offsetGo.transform, false, manager, out Transform rightGrip, out _rightSelector, out PokePoint rightPoke);
                LeftGrip = leftGrip;
                RightGrip = rightGrip;
                LeftPokePoint = leftPoke;
                RightPokePoint = rightPoke;
                LeftPoke = leftPoke.Interactor;
                RightPoke = rightPoke.Interactor;
                // The hands' outlines live in tracking space, beside the hands and their touch points.
                Outline = gameObject.AddComponent<HandOutline>();
                Outline.Init(this, offsetGo.transform);
            }

            originGo.SetActive(true);
            // Setting the mode can start a coroutine when the XR subsystem is still coming up.
            Origin.RequestedTrackingOriginMode = traits.UsesArFoundation
                ? XROrigin.TrackingOriginMode.NotSpecified : XROrigin.TrackingOriginMode.Floor;
        }

        private XRRayInteractor BuildHand(Transform parent, bool left, XRInteractionManager manager, out Transform grip, out HandDeviceSelector selector,
                                          out PokePoint pokePoint)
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
            ray.maxRaycastDistance = _rayReach;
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
                // While the same hand's fingertip touches a panel, the ray stands down (the interaction group blocks it):
                // it is not drawn then, so only the touch shows.
                line.blockedColorGradient = Solid(new Color(0f, 0f, 0f, 0f));
                var renderer = handGo.GetComponent<LineRenderer>();
                var shader = Shader.Find("Sprites/Default");
                if (renderer != null && shader != null) renderer.sharedMaterial = new Material(shader) { name = "Companion Ray" };
            }

            // The hand's touch: a poke interactor at its index fingertip or controller tip (PokePoint moves it there each
            // frame). XR Interaction Toolkit presses a UI element when the point pushes through its face, through every
            // world canvas's tracked-device raycaster; no button needs anything of its own.
            var pokeGo = new GameObject(left ? "Left Poke" : "Right Poke");
            pokeGo.SetActive(false);
            pokeGo.transform.SetParent(parent, false);
            var poke = pokeGo.AddComponent<XRPokeInteractor>();
            poke.interactionManager = manager;
            poke.attachTransform = pokeGo.transform;
            poke.enableUIInteraction = true;
            poke.pokeDepth = PokeReach;
            // UI only: a 3D object would need a poke filter to be poked, and the apps have none.
            poke.requirePokeFilter = true;
            pokePoint = pokeGo.AddComponent<PokePoint>();
            pokePoint.Init(left, actions, selector, poke, Traits.Device == CompanionDevice.XrealAura ? AuraHandPokeReach : PokeReach);
            pokeGo.SetActive(true);

            // Poke before ray: while the fingertip is touching a panel the ray is blocked, as Meta's hybrid hands guidance asks.
            var group = handGo.AddComponent<XRInteractionGroup>();
            group.interactionManager = manager;
            group.startingGroupMembers = new List<Object> { poke, ray };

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
