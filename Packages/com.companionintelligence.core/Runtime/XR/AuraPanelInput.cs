using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Core.XR
{
    /// <summary>
    /// One gesture per Aura wrist button press. XRI can report several distinct presses as a fingertip
    /// crosses the canvas back and forth, including a press on the page that just replaced the target.
    /// Keep the gesture on the hand, independent of the button, its lifetime and the current page.
    /// </summary>
    internal sealed class AuraPanelInput
    {
        private readonly HandPanelAnchor _panel;
        private readonly CompanionRig _rig;
        private readonly Hand _left = new Hand();
        private readonly Hand _right = new Hand();
        private XRUIInputModule _module;

        private sealed class Hand
        {
            // Require two clear samples so a single noisy frame or a tracking dropout isn't a release.
            private const int ClearSamples = 2;
            private const float Lift = 0.018f;
            private int _touch, _pinch;

            public bool Begin(bool touch)
            {
                bool ready = _touch == 0 && _pinch == 0;
                if (touch) _touch = ClearSamples;
                else _pinch = ClearSamples;
                return ready;
            }

            public void Update(CompanionRig rig, bool left, Transform panel)
            {
                if (_touch > 0)
                {
                    var tip = rig.PokePointOf(left);
                    bool clear = tip.Current != PokePoint.Source.None &&
                                 Vector3.Dot(panel.position - tip.transform.position, panel.forward) >= Lift;
                    _touch = clear ? _touch - 1 : ClearSamples;
                }
                if (_pinch > 0)
                {
                    bool clear = rig.IsHandTracked(left) && !rig.Ray(left).uiPressInput.ReadIsPerformed();
                    _pinch = clear ? _pinch - 1 : ClearSamples;
                }
            }
        }

        public AuraPanelInput(HandPanelAnchor panel, CompanionRig rig)
        {
            _panel = panel;
            _rig = rig;
        }

        public void Update()
        {
            if (_module == null)
            {
                _module = Object.FindAnyObjectByType<XRUIInputModule>();
                if (_module != null)
                {
                    _module.pointerDown += OnPointerDown;
                    _module.pointerUp += OnPointerUp;
                }
            }
            _left.Update(_rig, true, _panel.transform);
            _right.Update(_rig, false, _panel.transform);
        }

        public void Disable()
        {
            if (_module == null) return;
            _module.pointerDown -= OnPointerDown;
            _module.pointerUp -= OnPointerUp;
            _module = null;
        }

        private void OnPointerDown(GameObject target, PointerEventData data)
        {
            if (!(data is TrackedDeviceEventData tracked) || target == null || !target.transform.IsChildOf(_panel.transform))
                return;
            var button = target.GetComponentInParent<Button>();
            if (button == null || !button.IsInteractable()) return;

            // XRI calls this before dispatching IPointerDownHandler. Clearing eligibility also cancels the
            // later click for conventional release-based buttons. The interactor still gets hover and up.
            bool left = ReferenceEquals(tracked.interactor, _rig.LeftPoke) || ReferenceEquals(tracked.interactor, _rig.LeftRay);
            bool touch = ReferenceEquals(tracked.interactor, _rig.Poke(left));
            if (touch)
            {
                var source = _rig.PokePointOf(left).Current;
                if (source != PokePoint.Source.HandJoint && source != PokePoint.Source.HandProfile) return;
            }
            else if (!ReferenceEquals(tracked.interactor, _rig.Ray(left)) || _rig.Holds(left) == CompanionRig.HeldInput.Controller)
                return;

            if ((!touch && !_rig.IsHandTracked(left)) || !(left ? _left : _right).Begin(touch))
                data.eligibleForClick = false;
        }

        private void OnPointerUp(GameObject target, PointerEventData data)
        {
            if (!(data is TrackedDeviceEventData tracked) || target == null || !target.transform.IsChildOf(_panel.transform))
                return;
            // A lost hand can release the UI action while its ray still has the last tracked pose.
            if ((ReferenceEquals(tracked.interactor, _rig.LeftRay) && !_rig.IsHandTracked(true)) ||
                (ReferenceEquals(tracked.interactor, _rig.RightRay) && !_rig.IsHandTracked(false)))
                data.eligibleForClick = false;
        }
    }
}
