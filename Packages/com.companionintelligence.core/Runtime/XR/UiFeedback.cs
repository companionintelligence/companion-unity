using Companion.Core.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Core.XR
{
    /// <summary>
    /// Sound and vibration for the rig's UI, for every app: a click and a short pulse in the pressing hand for each UI
    /// press (a tap or a mouse click gets the sound alone), a faint tick in a hand whose ray moves onto a control that
    /// can be pressed, and a two-note sound and a pulse when a hand panel is shown or hidden. Tracked hands have no
    /// motor, so for them the sound is the confirmation (Meta: every successful pinch needs a distinct sound).
    /// The rig adds it; it finds the XR UI input module and the hand panel as they appear.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class UiFeedback : MonoBehaviour
    {
        [Tooltip("Pulse for a UI press: amplitude (0..1) and seconds.")]
        public float pressAmplitude = 0.35f;
        public float pressSeconds = 0.03f;
        [Tooltip("Pulse when a ray moves onto a control that can be pressed.")]
        public float hoverAmplitude = 0.12f;
        public float hoverSeconds = 0.012f;
        [Tooltip("Pulse when a hand panel is shown or hidden.")]
        public float toggleAmplitude = 0.3f;
        public float toggleSeconds = 0.045f;

        private CompanionRig _rig;
        private XRUIInputModule _module;
        private HandPanelAnchor _anchor;
        private bool _raysHooked;

        public void Init(CompanionRig rig)
        {
            _rig = rig;
            HookRays();
        }

        private void Update()
        {
            if (_module == null)
            {
                _module = FindAnyObjectByType<XRUIInputModule>();
                if (_module != null) _module.pointerClick += OnPointerClick;
            }
            if (_anchor != HandPanelAnchor.Active)
            {
                if (_anchor != null) _anchor.Toggled -= OnToggled;
                _anchor = HandPanelAnchor.Active;
                if (_anchor != null) _anchor.Toggled += OnToggled;
            }
        }

        private void OnDestroy()
        {
            if (_module != null) _module.pointerClick -= OnPointerClick;
            if (_anchor != null) _anchor.Toggled -= OnToggled;
            if (_rig == null) return;
            foreach (XRRayInteractor ray in new[] { _rig.LeftRay, _rig.RightRay })
                if (ray != null) ray.uiHoverEntered.RemoveListener(OnHoverEntered);
        }

        private void HookRays()
        {
            if (_raysHooked || _rig == null) return;
            foreach (XRRayInteractor ray in new[] { _rig.LeftRay, _rig.RightRay })
                if (ray != null) ray.uiHoverEntered.AddListener(OnHoverEntered);
            _raysHooked = true;
        }

        private void OnPointerClick(GameObject target, PointerEventData data)
        {
            if (_rig == null) return;
            if (_rig.Sounds != null) _rig.Sounds.Play(UiSound.Click);
            if (data is TrackedDeviceEventData tracked && tracked.interactor is XRRayInteractor ray && _rig.Haptics != null)
                _rig.Haptics.Pulse(ray == _rig.LeftRay, pressAmplitude, pressSeconds);
        }

        private void OnHoverEntered(UIHoverEventArgs args)
        {
            if (_rig == null || _rig.Haptics == null || args == null || args.uiObject == null) return;
            var selectable = args.uiObject.GetComponentInParent<Selectable>();
            if (selectable == null || !selectable.IsInteractable()) return;
            if (args.interactorObject is XRRayInteractor ray) _rig.Haptics.Pulse(ray == _rig.LeftRay, hoverAmplitude, hoverSeconds);
        }

        private void OnToggled(PanelHand hand, bool shown)
        {
            if (_rig == null) return;
            if (_rig.Sounds != null) _rig.Sounds.Play(shown ? UiSound.Show : UiSound.Hide);
            if (_rig.Haptics != null) _rig.Haptics.Pulse(hand == PanelHand.Left, toggleAmplitude, toggleSeconds);
        }
    }
}
