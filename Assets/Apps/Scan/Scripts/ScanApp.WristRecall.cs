using Companion.Core.XR;
using UnityEngine;

namespace Companion.Apps.Scan
{
    public sealed partial class ScanApp
    {
        // On Aura, grip/menu and the Meta Aim menu gesture need not exist. A wrist that
        // has gone out of view must not leave the wearer with no way to reach Switch hand.
        private WristRecall _recall;

        private void UpdateWristRecall()
        {
            if (_wrist == null || _mode != Mode.Main || _rig == null || _anchor == null ||
                !_anchor.Shown || _anchor.State != HandPanelAnchor.Placement.Parked ||
                _rig.IsHandTracked(_anchor.Hand == PanelHand.Left))
            {
                _recall = default;
                return;
            }

            bool left = _anchor.Hand == PanelHand.Right;
            var ray = _rig.Ray(left);
            if (_rig.Holds(left) != CompanionRig.HeldInput.Hand || ray == null ||
                !ray.isActiveAndEnabled || ray.hasSelection)
            {
                _recall = default;
                return;
            }
            var hand = left ? PanelHand.Left : PanelHand.Right;
            if (_recall.Sample(hand, ray.uiPressInput.ReadIsPerformed(), Time.unscaledTime))
                MoveMenuTo(hand);
        }

        internal struct WristRecall
        {
            private PanelHand _hand;
            private bool _ready, _held;
            private float _last, _start;

            // Require open, pinch for a second, then open. A pinch that was in progress
            // when tracking returned must never count. Move only once the input is up.
            internal bool Sample(PanelHand hand, bool down, float now)
            {
                if (hand != _hand || now < _last || now - _last > .35f) this = default;
                _hand = hand;
                _last = now;
                if (!down)
                {
                    bool recall = _held && now - _start >= 1f && now - _start <= 3f;
                    _held = false;
                    _ready = true;
                    return recall;
                }
                if (_ready && !_held)
                {
                    _held = true;
                    _ready = false;
                    _start = now;
                }
                return false;
            }
        }
    }
}
