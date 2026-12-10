using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Companion.Core.UI;

namespace Companion.Apps.Compass
{
    /// <summary>Bright hover, press and selected states that are visible with either pinch or controller input.</summary>
    [DisallowMultipleComponent]
    public sealed class CompassButtonFeedback : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
        IPointerDownHandler, IPointerUpHandler, ISelectHandler, IDeselectHandler
    {
        private Image _background;
        private Graphic _icon;
        private Text _label;
        private Outline _outline;
        private Color _normal;
        private Color _accent;
        private bool _hovered;
        private bool _pressed;
        private bool _selected;
        private Vector3 _baseScale = Vector3.one;

        public void Initialize(Image background, Graphic icon, Text label, Outline outline, Color normal, Color accent)
        {
            _background = background;
            _icon = icon;
            _label = label;
            _outline = outline;
            _normal = normal;
            _accent = accent;
            _baseScale = transform.localScale;
            Apply(instant: true);
        }

        public void SetSelected(bool selected)
        {
            _selected = selected;
            Apply(instant: false);
        }

        public void OnPointerEnter(PointerEventData eventData) { _hovered = true; }
        public void OnPointerExit(PointerEventData eventData) { _hovered = false; _pressed = false; }
        public void OnPointerDown(PointerEventData eventData) { _pressed = true; }
        public void OnPointerUp(PointerEventData eventData) { _pressed = false; }
        public void OnSelect(BaseEventData eventData) { _hovered = true; }
        public void OnDeselect(BaseEventData eventData) { _hovered = false; }

        private void Update() => Apply(instant: false);

        private void Apply(bool instant)
        {
            Color background = _pressed
                ? Color.Lerp(_normal, _accent, 0.62f)
                : _hovered || _selected ? Color.Lerp(_normal, _accent, 0.38f) : _normal;
            Color icon = _pressed || _hovered || _selected ? Color.white : _accent;
            Color label = _pressed || _hovered || _selected ? Color.white : UiTheme.Hex(0xf2fbff);
            float glow = _pressed ? 0.95f : _hovered ? 0.85f : _selected ? 0.72f : 0f;
            Vector3 scale = _pressed ? _baseScale * 0.97f : _hovered ? _baseScale * 1.015f : _baseScale;
            float blend = instant ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime * 18f);

            if (_background != null) _background.color = Color.Lerp(_background.color, background, blend);
            if (_icon != null) _icon.color = Color.Lerp(_icon.color, icon, blend);
            if (_label != null) _label.color = Color.Lerp(_label.color, label, blend);
            if (_outline != null)
            {
                Color target = new Color(_accent.r, _accent.g, _accent.b, glow);
                _outline.effectColor = Color.Lerp(_outline.effectColor, target, blend);
                _outline.effectDistance = Vector2.Lerp(_outline.effectDistance, glow > 0f ? new Vector2(2f, 2f) : Vector2.zero, blend);
            }
            transform.localScale = Vector3.Lerp(transform.localScale, scale, blend);
        }
    }
}
