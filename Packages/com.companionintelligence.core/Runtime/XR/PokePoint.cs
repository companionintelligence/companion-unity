using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace Companion.Core.XR
{
    /// <summary>
    /// Where one hand touches UI: the attach point of that hand's <see cref="XRPokeInteractor"/>, which presses a button
    /// when it pushes through the button's face (XR Interaction Toolkit's UI poke, through the canvas's tracked-device
    /// raycaster). It follows, in this order:
    /// <list type="number">
    /// <item>a tracked hand's index fingertip, from XR Hands' joints (the same joints the hand outline draws);</item>
    /// <item>a tracked hand's poke pose from the Hand Interaction profile, when XR Hands has no joints for it;</item>
    /// <item>a tracked controller's tip: <see cref="ControllerTip"/> ahead of its aim pose.</item>
    /// </list>
    /// With none of them (the hand is not tracked), or while <see cref="Allowed"/> is off (the hand holds the panel, so
    /// it could only press it by accident), the interactor is switched off and presses nothing. It runs before the
    /// EventSystem and XR Interaction Toolkit read it each frame.
    /// </summary>
    [DefaultExecutionOrder(-1200)]
    [DisallowMultipleComponent]
    public sealed class PokePoint : MonoBehaviour
    {
        /// <summary>What the poke point follows now.</summary>
        public enum Source { None, HandJoint, HandProfile, Controller }

        /// <summary>
        /// A controller's touch point in its aim pose's frame: 2.5 cm ahead of where the pointer ray starts, about the
        /// front of a Touch Plus controller's head. The hand outline draws a small ring there, so the person sees it.
        /// </summary>
        public static readonly Vector3 ControllerTip = new Vector3(0f, 0f, 0.025f);

        public bool Left { get; private set; }
        public XRPokeInteractor Interactor { get; private set; }
        public Source Current { get; private set; } = Source.None;
        /// <summary>False while this hand may not poke (it holds the hand panel); the interactor is off then.</summary>
        public bool Allowed { get; set; } = true;

        private HandDeviceSelector _selector;
        private InputAction _aimPosition, _aimRotation, _pokePosition, _pokeRotation;
        private float _handReach, _controllerReach;

        public void Init(bool left, InputActionMap map, HandDeviceSelector selector, XRPokeInteractor interactor, float? handReach = null)
        {
            Left = left;
            Interactor = interactor;
            _controllerReach = interactor != null ? interactor.pokeDepth : CompanionRig.PokeReach;
            _handReach = handReach ?? _controllerReach;
            _selector = selector;
            _aimPosition = map.FindAction(RigInput.HandAction.AimPosition);
            _aimRotation = map.FindAction(RigInput.HandAction.AimRotation);
            _pokePosition = map.FindAction(RigInput.HandAction.PokePosition);
            _pokeRotation = map.FindAction(RigInput.HandAction.PokeRotation);
            foreach (InputAction action in new[] { _aimPosition, _aimRotation, _pokePosition, _pokeRotation })
                if (action != null && !action.enabled) action.Enable();
            Refresh();
        }

        private void Update() => Refresh();

        /// <summary>Moves the poke point to its source now, or switches the interactor off; public so tests can call it between input updates.</summary>
        public void Refresh()
        {
            Source source = Source.None;
            Pose pose = default;
            // The hand's device first (the selector runs later in the frame): a controller picked up this frame touches now.
            if (_selector != null) _selector.Choose();
            if (Allowed)
            {
                if (HandJoints.TryGetIndexTip(Left, out pose)) source = Source.HandJoint;
                else if (TryHandProfile(out pose)) source = Source.HandProfile;
                else if (TryControllerTip(out pose)) source = Source.Controller;
            }
            if (source != Source.None) transform.SetLocalPositionAndRotation(pose.position, pose.rotation);
            if (Interactor != null && source != Current && _handReach != _controllerReach)
                Interactor.pokeDepth = source == Source.HandJoint || source == Source.HandProfile ? _handReach : _controllerReach;
            Current = source;
            if (Interactor != null && Interactor.enabled != (source != Source.None)) Interactor.enabled = source != Source.None;
        }

        /// <summary>True when the hand's current device is a tracked hand (its profile has a poke pose), not a controller.</summary>
        public bool FollowsAHand => _selector != null && _selector.Current != null && IsHandDevice(_selector.Current);

        private bool TryHandProfile(out Pose pose)
        {
            pose = default;
            if (_selector == null || !_selector.IsCurrentTracked || !IsHandDevice(_selector.Current)) return false;
            if (_pokePosition == null || _pokePosition.controls.Count == 0) return false;
            Vector3 position = _pokePosition.ReadValue<Vector3>();
            Quaternion rotation = _pokeRotation != null && _pokeRotation.controls.Count > 0 ? _pokeRotation.ReadValue<Quaternion>() : Quaternion.identity;
            if (position.sqrMagnitude < 1e-10f) return false; // the runtime gave no poke pose this frame
            pose = new Pose(position, Normalised(rotation));
            return true;
        }

        private bool TryControllerTip(out Pose pose)
        {
            pose = default;
            if (_selector == null || !_selector.IsCurrentTracked || IsHandDevice(_selector.Current)) return false;
            if (_aimPosition == null || _aimPosition.controls.Count == 0) return false;
            Quaternion rotation = _aimRotation != null && _aimRotation.controls.Count > 0 ? Normalised(_aimRotation.ReadValue<Quaternion>()) : Quaternion.identity;
            pose = new Pose(_aimPosition.ReadValue<Vector3>() + rotation * ControllerTip, rotation);
            return true;
        }

        /// <summary>A tracked hand's device (the Hand Interaction profile, Unity's layout or the generic one), not a controller.</summary>
        public static bool IsHandDevice(InputDevice device)
        {
            if (device == null) return false;
            if (device.TryGetChildControl("pokePosition") != null) return true;
            return device.layout != null && device.layout.IndexOf("HandInteraction", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static Quaternion Normalised(Quaternion q)
        {
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return m > 1e-6f ? new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m) : Quaternion.identity;
        }

        /// <summary>One line for the input log: the source and where the point is.</summary>
        public string Describe()
        {
            if (Current == Source.None) return "poke off" + (Allowed ? "" : " (holds the panel)");
            Vector3 p = transform.position;
            return "poke " + Current.ToString().ToLowerInvariant() + " at " + p.x.ToString("F2") + "," + p.y.ToString("F2") + "," + p.z.ToString("F2");
        }
    }
}
