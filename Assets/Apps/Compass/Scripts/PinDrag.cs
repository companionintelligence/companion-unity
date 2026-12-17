using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// A press on an existing pin can slide onto another. The final ray hit owns the release.
    internal sealed class PinDrag : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        private int? _pointer;
        private PinDrag _preview;
        private Button _button;
        private Outline _outline;
        private int _pointers;

        internal static PinDrag Attach(Button button)
        {
            var pin = button.gameObject.AddComponent<PinDrag>();
            pin._button = button;
            pin._outline = button.gameObject.AddComponent<Outline>();
            pin._outline.effectColor = Color.white;
            pin._outline.effectDistance = new Vector2(4, -4);
            pin._outline.enabled = false;
            return pin;
        }

        public void OnBeginDrag(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left) return;
            e.eligibleForClick = false;
            if (_pointer.HasValue || !_button.IsInteractable()) return;
            _pointer = e.pointerId;
            OnDrag(e);
        }

        private static PinDrag Hit(PointerEventData e)
        {
            var go = e.pointerCurrentRaycast.gameObject;
            var pin = go ? go.GetComponentInParent<PinDrag>() : null;
            return pin && pin.isActiveAndEnabled && pin._button.isActiveAndEnabled &&
                pin._button.IsInteractable() && pin._button.targetGraphic.raycastTarget ? pin : null;
        }

        public void OnDrag(PointerEventData e)
        {
            if (e.pointerId != _pointer) return;
            var next = Hit(e);
            if (_preview == next) return;
            if (_preview) _preview.Highlight(false);
            _preview = next;
            if (next) next.Highlight(true);
        }

        private void Highlight(bool enter)
        {
            _pointers = Mathf.Max(0, _pointers + (enter ? 1 : -1));
            _outline.enabled = _pointers > 0;
            var label = GetComponentInParent<PlaceLabel>();
            if (label) label.Preview(_outline.enabled);
        }

        public void OnEndDrag(PointerEventData e)
        {
            if (e.pointerId != _pointer) return;
            var destination = Hit(e);
            Cancel();
            if (destination) destination._button.onClick.Invoke();
        }

        private void Cancel()
        {
            if (_preview) _preview.Highlight(false);
            _preview = null;
            _pointer = null;
        }

        private void OnApplicationFocus(bool focused) { if (!focused) Cancel(); }
        private void OnDisable()
        {
            Cancel();
            if (_pointers > 0) { _pointers = 1; Highlight(false); }
        }
    }
}
