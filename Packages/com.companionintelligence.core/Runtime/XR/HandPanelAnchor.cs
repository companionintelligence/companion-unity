using System;
using Companion.Core.Devices;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace Companion.Core.XR
{
    /// <summary>Which hand holds a hand panel.</summary>
    public enum PanelHand { Left, Right }

    /// <summary>Where a hand panel goes, as plain math (the anchor and the tests use it).</summary>
    public static class HandPanelPlacement
    {
        /// <summary>
        /// How much farther from the body the panel sits than it did before 2026-11-29, in metres: the owner asked for the
        /// menu "a bit 10cm farther away from my body" (read as 10 cm).
        /// </summary>
        public const float PushedOut = 0.10f;

        /// <summary>Where the panel's centre sat until then: 2 cm towards the head from straight above the hand.</summary>
        public const float FormerOutward = -0.02f;

        /// <summary>Where it sits now: 8 cm beyond the hand, away from the head (<see cref="FormerOutward"/> plus <see cref="PushedOut"/>).</summary>
        public const float DefaultOutward = FormerOutward + PushedOut;

        /// <summary>The panel shown before any hand is tracked: 55 cm in front of the eyes until then, 65 cm now.</summary>
        public const float FormerFrontDistance = 0.55f;
        public const float DefaultFrontDistance = FormerFrontDistance + PushedOut;

        /// <summary>
        /// Above the hand: the panel's lower edge <paramref name="lift"/> metres over the grip, pushed <paramref name="outward"/>
        /// metres away from the head along the floor (negative: towards it), turned to face the head in yaw and pitch, never
        /// rolled, so it reads level however the wrist turns.
        /// </summary>
        public static Pose AboveHand(Vector3 hand, Vector3 head, float panelHeight, float lift, float outward)
        {
            Vector3 fromHead = hand - head;
            fromHead.y = 0f;
            Vector3 flat = fromHead.sqrMagnitude > 1e-6f ? fromHead.normalized : Vector3.zero;
            Vector3 centre = hand + Vector3.up * (lift + panelHeight * 0.5f) + flat * outward;
            return new Pose(centre, Facing(centre, head));
        }

        /// <summary>In front of the head, <paramref name="distance"/> metres out along the floor and <paramref name="drop"/> below the eyes.</summary>
        public static Pose InFront(Vector3 head, Vector3 headForward, float distance, float drop)
        {
            headForward.y = 0f;
            Vector3 forward = headForward.sqrMagnitude > 1e-6f ? headForward.normalized : Vector3.forward;
            Vector3 centre = head + forward * distance + Vector3.down * drop;
            return new Pose(centre, Facing(centre, head));
        }

        /// <summary>A world-space canvas's rotation so its face is seen from <paramref name="head"/>: its +Z points away.</summary>
        public static Quaternion Facing(Vector3 panel, Vector3 head)
        {
            Vector3 away = panel - head;
            return away.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(away, Vector3.up) : Quaternion.identity;
        }
    }

    /// <summary>
    /// Keeps a <see cref="WorldPanel"/> hovering above one hand instead of floating in front of the person, and lets
    /// either hand show, hide or take it:
    /// <list type="bullet">
    /// <item><b>Controllers:</b> the grip (the "hand trigger" the middle finger squeezes, on the inside of the handle) shows
    /// the panel above that hand; the same grip again hides it; the other grip moves it over. The left menu button does
    /// what the left grip does.</item>
    /// <item><b>Tracked hands:</b> Meta's in-app menu gesture, the palm turned up then an index pinch, on the non-dominant
    /// hand (the left by default; the other hand's is Meta's own menu). A fist is not used: walking a room, hands close by
    /// accident.</item>
    /// </list>
    /// The panel follows its hand smoothly, faces the eyes and never rolls. It sits <see cref="outward"/> beyond the hand,
    /// 10 cm farther from the body than it first did (<see cref="HandPanelPlacement.PushedOut"/>). While a ray is on it, or
    /// the other hand's fingertip is close to it, the panel holds still (Meta's hands guidance: a menu that moves while
    /// the other hand aims at it or reaches for it gets missed presses), unless its own hand moves away by more than
    /// <see cref="breakHold"/>. Its own hand cannot touch it (the rig's poke for that hand is off while it holds the panel),
    /// so a fingertip of the holding hand never presses a button by accident. When its hand is not tracked it waits out of
    /// sight, so it never hangs in the room where the person walks; a panel shown before any hand is tracked starts in
    /// front, once.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HandPanelAnchor : MonoBehaviour
    {
        /// <summary>Where the panel is now.</summary>
        public enum Placement
        {
            /// <summary>Hidden by the person.</summary>
            Hidden,
            /// <summary>Shown before its hand was tracked: in front of the person, until the hand appears.</summary>
            InFront,
            /// <summary>Above its hand, following it.</summary>
            OnHand,
            /// <summary>Shown, but its hand is not tracked: out of sight until the hand comes back.</summary>
            Parked,
            /// <summary>Fixed in this session's world coordinates, independent of either hand and the head.</summary>
            Pinned,
        }

        [Tooltip("Metres between the grip and the panel's lower edge.")]
        public float lift = 0.07f;
        [Tooltip("Metres the panel sits beyond the hand, away from the head (negative: towards it).")]
        public float outward = HandPanelPlacement.DefaultOutward;
        [Tooltip("Seconds the panel takes to catch up with its hand (0: at once).")]
        public float followTime = 0.07f;
        [Tooltip("Seconds a lost hand keeps its panel in place before it hides.")]
        public float lostGrace = 0.75f;
        [Tooltip("Seconds the panel stays still after a ray leaves it.")]
        public float hoverHold = 0.6f;
        [Tooltip("Metres the hand may move while the panel holds still before it follows again.")]
        public float breakHold = 0.2f;
        [Tooltip("Metres in front of the eyes for a panel shown before any hand is tracked.")]
        public float frontDistance = HandPanelPlacement.DefaultFrontDistance;
        [Tooltip("Metres below the eyes for that panel.")]
        public float frontDrop = 0.2f;
        [Tooltip("Metres in front of the panel within which the other hand's fingertip holds it still.")]
        public float pokeHoldDepth = 0.15f;
        [Tooltip("Metres beyond the panel's edges that still count as reaching for it.")]
        public float pokeHoldMargin = 0.04f;

        /// <summary>The anchor in the scene, for the input log and agent tools; null when none.</summary>
        public static HandPanelAnchor Active { get; private set; }

        public WorldPanel Panel { get; private set; }
        public PanelHand Hand { get; private set; } = PanelHand.Left;
        /// <summary>The person's choice: shown or hidden.</summary>
        public bool Shown { get; private set; }
        public Placement State { get; private set; } = Placement.Hidden;
        /// <summary>True while the panel can be seen and pressed.</summary>
        public bool Visible => State == Placement.InFront || State == Placement.OnHand || Pinned;
        public bool Pinned => State == Placement.Pinned;
        public event Action<bool> PinChanged;
        private Pose _pinnedPose;
        /// <summary>True while a ray is on the panel (or just left it), so it holds still.</summary>
        public bool Held { get; private set; }
        /// <summary>Show, hide and move presses since start.</summary>
        public int Toggles { get; private set; }

        /// <summary>The person showed, hid or moved the panel: the hand that did it, and whether it is shown now.</summary>
        public event Action<PanelHand, bool> Toggled;

        private CompanionRig _rig;
        private AuraPanelInput _auraInput;
        private InputAction _leftGrip, _rightGrip, _leftMenu, _rightMenu;
        private InputAction _leftGesture, _rightGesture;
        private bool _leftGestureDown, _rightGestureDown;
        private float _lastTracked = float.NegativeInfinity;
        private float _heldUntil;
        private Vector3 _heldHand;
        private bool _shownContent = true;

        /// <summary>Puts <paramref name="panel"/> on <paramref name="hand"/>, shown or hidden, and starts reading the toggles.</summary>
        public static HandPanelAnchor Attach(WorldPanel panel, CompanionRig rig, PanelHand hand = PanelHand.Left, bool shown = true)
        {
            var anchor = panel.gameObject.GetComponent<HandPanelAnchor>();
            if (anchor == null) anchor = panel.gameObject.AddComponent<HandPanelAnchor>();
            anchor.Init(panel, rig, hand, shown);
            return anchor;
        }

        private void Init(WorldPanel panel, CompanionRig rig, PanelHand hand, bool shown)
        {
            Panel = panel;
            _rig = rig;
            _auraInput?.Disable();
            _auraInput = rig != null && rig.Traits.Device == CompanionDevice.XrealAura ? new AuraPanelInput(this, rig) : null;
            Hand = hand;
            Panel.autoPlace = false;
            _leftGrip = Find(true, RigInput.HandAction.Grip);
            _rightGrip = Find(false, RigInput.HandAction.Grip);
            _leftMenu = Find(true, RigInput.HandAction.Menu);
            _rightMenu = Find(false, RigInput.HandAction.Menu);
            if (_leftGesture == null)
            {
                _leftGesture = RigInput.MenuGesture(true);
                _rightGesture = RigInput.MenuGesture(false);
                _leftGesture.Enable();
                _rightGesture.Enable();
            }
            foreach (InputAction action in new[] { _leftGrip, _rightGrip, _leftMenu, _rightMenu })
                if (action != null && !action.enabled) action.Enable();
            if (shown) Summon(hand);
            else SetHidden();
        }

        private InputAction Find(bool left, string name)
        {
            HandDeviceSelector selector = _rig != null ? _rig.Selector(left) : null;
            return selector != null && selector.Map != null ? selector.Map.FindAction(name) : null;
        }

        private void OnEnable() => Active = this;

        private void OnDisable()
        {
            _auraInput?.Disable();
            if (Active == this) Active = null;
            // Both hands may touch UI again once no panel sits on either.
            if (_rig != null)
            {
                _rig.SetPokeAllowed(true, true);
                _rig.SetPokeAllowed(false, true);
            }
        }

        private void OnDestroy()
        {
            _leftGesture?.Dispose();
            _rightGesture?.Dispose();
        }

        /// <summary>
        /// A grip press, or the hand's menu gesture, from <paramref name="hand"/>: shows the panel above that hand, hides it
        /// when it is already there, or moves it over from the other hand.
        /// </summary>
        public void Toggle(PanelHand hand)
        {
            // Either hand can retrieve a panel left out of reach, even the one it came from.
            if (!Pinned && Shown && Hand == hand) SetHidden();
            else Summon(hand);
            Toggles++;
            Debug.Log(XrInputDiagnostics.Tag + " panel " + (Shown ? "shown on the " + Describe(hand) : "hidden by the " + Describe(hand)));
            Toggled?.Invoke(hand, Shown);
        }

        /// <summary>Keep the actual pose at release, including any temporary hold while aiming.
        /// Returning to the hand uses the normal front fallback until that hand is tracked.</summary>
        public void SetPinned(bool pinned)
        {
            if (pinned == Pinned || !Visible) return;
            if (!pinned)
            {
                Summon(Hand);
                return;
            }
            _pinnedPose = new Pose(transform.position, transform.rotation);
            _frontTarget = null;
            Release();
            State = Placement.Pinned;
            UpdatePokeAllowed();
            PinChanged?.Invoke(true);
        }

        /// <summary>Shows the panel above <paramref name="hand"/> (in front, once, if that hand is not tracked yet).</summary>
        public void Summon(PanelHand hand)
        {
            bool wasPinned = Pinned;
            Hand = hand;
            Shown = true;
            if (IsTracked(hand))
            {
                State = Placement.OnHand;
                _lastTracked = Time.unscaledTime;
                Snap();
            }
            else
            {
                PlaceInFront();
            }
            Release();
            ApplyVisibility();
            if (wasPinned)
            {
                UpdatePokeAllowed();
                PinChanged?.Invoke(false);
            }
        }

        /// <summary>Shows the panel where the person can see it now: above its hand, or in front.</summary>
        public void Reveal()
        {
            if (!Shown || State == Placement.Parked) Summon(Hand);
        }

        public void SetHidden()
        {
            bool wasPinned = Pinned;
            Shown = false;
            State = Placement.Hidden;
            Release();
            ApplyVisibility();
            if (wasPinned) PinChanged?.Invoke(false);
        }

        private void Update()
        {
            PollToggles();
        }

        private void PollToggles()
        {
            if (Pressed(_leftGrip) || Pressed(_leftMenu)) Toggle(PanelHand.Left);
            if (Pressed(_rightGrip) || Pressed(_rightMenu)) Toggle(PanelHand.Right);
            if (Rising(_leftGesture, ref _leftGestureDown)) Toggle(PanelHand.Left);
            if (Rising(_rightGesture, ref _rightGestureDown)) Toggle(PanelHand.Right);
        }

        private static bool Pressed(InputAction action) => action != null && action.enabled && action.WasPressedThisFrame();

        /// <summary>The menu-pressed bit of a Meta Aim Hand's flags turning on.</summary>
        private static bool Rising(InputAction gesture, ref bool down)
        {
            bool now = false;
            if (gesture != null && gesture.enabled && gesture.controls.Count > 0)
            {
                try { now = (gesture.ReadValue<int>() & RigInput.MetaAimMenuPressed) != 0; }
                catch (InvalidOperationException) { now = false; }
            }
            bool rising = now && !down;
            down = now;
            return rising;
        }

        private void LateUpdate()
        {
            if (Panel == null || _rig == null) return;
            _auraInput?.Update();
            float now = Time.unscaledTime;
            if (!Shown)
            {
                ApplyVisibility();
                UpdatePokeAllowed();
                return;
            }

            if (Pinned)
            {
                // A parent can move with the rig. Only write to the canvas if its world pose changed.
                if (transform.position != _pinnedPose.position || transform.rotation != _pinnedPose.rotation)
                    transform.SetPositionAndRotation(_pinnedPose.position, _pinnedPose.rotation);
            }
            else if (IsTracked(Hand))
            {
                _lastTracked = now;
                if (State != Placement.OnHand)
                {
                    State = Placement.OnHand;
                    Snap();
                }
                else
                {
                    Follow(now);
                }
            }
            else if (State == Placement.OnHand && now - _lastTracked > lostGrace)
            {
                State = Placement.Parked;
                Release();
            }
            else if (State == Placement.InFront)
            {
                FollowInFront();
            }
            ApplyVisibility();
            UpdatePokeAllowed();
        }

        /// <summary>
        /// The hand holding the panel cannot touch it: its fingertip sits just below the panel, where it would press the
        /// bottom row by accident. Its ray still works, and the other hand touches and points as usual.
        /// </summary>
        private void UpdatePokeAllowed()
        {
            if (_rig == null) return;
            bool onHand = Shown && State == Placement.OnHand;
            _rig.SetPokeAllowed(true, !(onHand && Hand == PanelHand.Left));
            _rig.SetPokeAllowed(false, !(onHand && Hand == PanelHand.Right));
        }

        /// <summary>
        /// Until its hand is tracked, a shown panel stays in front of the person, lazily: it moves back in front only when
        /// the head has turned away by more than 35 degrees or moved off by 0.3 m (the head pose can also arrive a few
        /// frames after start).
        /// </summary>
        private void FollowInFront()
        {
            Transform head = _rig.Head;
            if (head == null) return;
            Pose front = HandPanelPlacement.InFront(head.position, head.forward, frontDistance, frontDrop);
            Vector3 toPanel = transform.position - head.position;
            Vector3 flatToPanel = new Vector3(toPanel.x, 0f, toPanel.z);
            Vector3 flatForward = new Vector3(head.forward.x, 0f, head.forward.z);
            bool off = flatToPanel.sqrMagnitude < 1e-6f || flatForward.sqrMagnitude < 1e-6f ||
                       Vector3.Angle(flatToPanel, flatForward) > 35f || Vector3.Distance(transform.position, front.position) > 0.3f;
            if (off) _frontTarget = front;
            if (!_frontTarget.HasValue) return;
            float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.3f);
            transform.SetPositionAndRotation(Vector3.Lerp(transform.position, _frontTarget.Value.position, k),
                                             Quaternion.Slerp(transform.rotation, _frontTarget.Value.rotation, k));
            if (Vector3.Distance(transform.position, _frontTarget.Value.position) < 0.005f) _frontTarget = null;
        }

        private Pose? _frontTarget;

        private void Follow(float now)
        {
            Transform grip = _rig.Grip(Hand == PanelHand.Left);
            if (grip == null) return;
            if (RayOnPanel() || PokeNearPanel())
            {
                if (!Held) _heldHand = grip.position;
                Held = true;
                _heldUntil = now + hoverHold;
            }
            if (Held && (now > _heldUntil || Vector3.Distance(grip.position, _heldHand) > breakHold)) Release();
            if (Held) return;

            Pose target = Target();
            // A stationary Aura wrist still moves by a few millimetres. Leave the canvas alone inside
            // this dead zone so the labels stay readable while waiting for a ray or finger to arrive.
            if (_auraInput != null && followTime > 0f && (target.position - transform.position).sqrMagnitude < 0.003f * 0.003f &&
                Quaternion.Angle(target.rotation, transform.rotation) < 0.75f) return;
            float k = followTime <= 0f ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime / followTime);
            transform.SetPositionAndRotation(Vector3.Lerp(transform.position, target.position, k),
                                             Quaternion.Slerp(transform.rotation, target.rotation, k));
        }

        /// <summary>Where the panel goes above its hand now.</summary>
        public Pose Target()
        {
            Transform grip = _rig != null ? _rig.Grip(Hand == PanelHand.Left) : null;
            Transform head = _rig != null ? _rig.Head : null;
            if (grip == null || head == null) return new Pose(transform.position, transform.rotation);
            return HandPanelPlacement.AboveHand(grip.position, head.position, PanelHeight, lift, outward);
        }

        /// <summary>The panel's distance from the eyes now, in metres (the device tools report it).</summary>
        public float DistanceFromHead => _rig != null && _rig.Head != null ? Vector3.Distance(_rig.Head.position, transform.position) : 0f;

        private void Snap()
        {
            Pose target = Target();
            transform.SetPositionAndRotation(target.position, target.rotation);
        }

        private void PlaceInFront()
        {
            State = Placement.InFront;
            _frontTarget = null;
            Transform head = _rig != null ? _rig.Head : null;
            if (head == null) return;
            Pose front = HandPanelPlacement.InFront(head.position, head.forward, frontDistance, frontDrop);
            transform.SetPositionAndRotation(front.position, front.rotation);
        }

        private void Release()
        {
            Held = false;
            _heldUntil = 0f;
        }

        /// <summary>The panel's height in metres.</summary>
        public float PanelHeight
        {
            get
            {
                var rect = transform as RectTransform;
                return rect != null ? rect.rect.height * Mathf.Abs(transform.lossyScale.y) : 0.2f;
            }
        }

        /// <summary>Whether a rig ray is over one of the panel's elements now.</summary>
        public bool RayOnPanel() => RayOnPanel(true) || RayOnPanel(false);

        private bool RayOnPanel(bool left)
        {
            XRRayInteractor ray = _rig.Ray(left);
            // A pose driver retains its last pose after tracking loss. That stale ray must not hold the wrist still.
            if (ray == null || !ray.isActiveAndEnabled || (_auraInput != null && !_rig.IsHandTracked(left))) return false;
            return ray.TryGetCurrentUIRaycastResult(out RaycastResult hit) && hit.gameObject != null &&
                   hit.gameObject.transform.IsChildOf(transform);
        }

        /// <summary>
        /// Whether a fingertip (or controller tip) of the hand not holding the panel is reaching for it: in front of its
        /// face within <see cref="pokeHoldDepth"/>, or just behind it, and over it or within <see cref="pokeHoldMargin"/>
        /// of its edges.
        /// </summary>
        public bool PokeNearPanel()
        {
            var rect = transform as RectTransform;
            if (rect == null || _rig == null) return false;
            return PokeNearPanel(rect, _rig.LeftPokePoint) || PokeNearPanel(rect, _rig.RightPokePoint);
        }

        private bool PokeNearPanel(RectTransform rect, PokePoint point) =>
            point != null && point.Current != PokePoint.Source.None &&
            !(State == Placement.OnHand && point.Left == (Hand == PanelHand.Left)) &&
            IsNear(rect, point.transform.position, pokeHoldDepth, pokeHoldMargin);

        /// <summary>
        /// Whether a world point is within <paramref name="depth"/> metres in front of a world canvas's face (or 3 cm
        /// behind it) and over it, or within <paramref name="margin"/> metres of its edges. A canvas faces the viewer
        /// along its -Z.
        /// </summary>
        public static bool IsNear(RectTransform canvas, Vector3 world, float depth, float margin)
        {
            Vector3 local = canvas.InverseTransformPoint(world);
            Vector3 scale = canvas.lossyScale;
            float metresPerUnit = Mathf.Abs(scale.x) > 1e-9f ? Mathf.Abs(scale.x) : 1f;
            float z = local.z * Mathf.Abs(scale.z);
            if (z < -depth || z > 0.03f) return false;
            Rect r = canvas.rect;
            float m = margin / metresPerUnit;
            return local.x >= r.xMin - m && local.x <= r.xMax + m && local.y >= r.yMin - m && local.y <= r.yMax + m;
        }

        private bool IsTracked(PanelHand hand)
        {
            HandDeviceSelector selector = _rig != null ? _rig.Selector(hand == PanelHand.Left) : null;
            return selector != null && selector.IsCurrentTracked;
        }

        private void ApplyVisibility()
        {
            bool visible = Visible;
            if (visible == _shownContent || Panel == null) return;
            _shownContent = visible;
            Panel.SetContentVisible(visible);
        }

        /// <summary>One line for the input log: where the panel is and on which hand.</summary>
        public string Describe()
        {
            if (Pinned) return "panel pinned";
            return "panel " + (Shown ? State.ToString().ToLowerInvariant() + " (" + Hand.ToString().ToLowerInvariant() + ")" : "hidden") +
                   (Held ? " held" : "");
        }

        private static string Describe(PanelHand hand) => hand == PanelHand.Left ? "left hand" : "right hand";
    }
}
