using System;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Perception
{
    /// <summary>
    /// A pin in the room: a label on a small world-space card that turns to face the viewer, placed where an object is,
    /// with a second line for its facts. The card is a button: a controller or hand ray (or a tap on a phone) selects
    /// the object, so a person can rename, confirm or delete it. A lost track's pin dims and stays (a later sweep may find
    /// the object again); a person's label shows with the accent frame.
    /// </summary>
    public sealed class PinView : MonoBehaviour
    {
        /// <summary>The label card, in millimetres (WorldUi: 1 canvas unit is 1 mm).</summary>
        public static readonly Vector2 SizeMm = new Vector2(220f, 64f);

        /// <summary>The distance, in metres, a pin's label is drawn for (its text density, see WorldUi.PixelsPerMm).</summary>
        public const float LabelDistance = 1.2f;

        private Transform _viewer;
        private Text _label;
        private Text _facts;
        private Image _fill;
        private Image _frame;
        private UiTheme _theme;
        private bool _lost;
        private bool _reviewed;

        /// <summary>The object's key in the tag book ("track-7", "volume-...", "user-...").</summary>
        public string Key { get; private set; }

        /// <summary>Called with <see cref="Key"/> when the card is pressed.</summary>
        public event Action<string> Selected;

        public static PinView Create(string key, Camera viewer, UiTheme theme, Transform parent)
        {
            var root = new GameObject("Pin " + key);
            if (parent != null) root.transform.SetParent(parent, false);
            var pin = root.AddComponent<PinView>();
            pin.Key = key;
            pin._viewer = viewer != null ? viewer.transform : null;
            pin._theme = theme;

            // Pins are read from one to three metres: text drawn at that density stays crisp instead of shimmering.
            Canvas canvas = WorldUi.CreateCanvas("Label", SizeMm, viewer, root.transform, WorldUi.PixelsPerMm(LabelDistance));
            // The card floats a little above the point, so the point itself stays visible.
            canvas.transform.localPosition = new Vector3(0f, 0.07f, 0f);
            pin._frame = WorldUi.AddImage(canvas.transform, "Frame", theme.Accent);
            pin._frame.enabled = false;
            pin._fill = WorldUi.AddImage(canvas.transform, "Fill", theme.Panel);
            WorldUi.Stretch(pin._fill.rectTransform, Vector2.zero, Vector2.one, new Vector2(3f, 3f), new Vector2(-3f, -3f));
            var button = pin._fill.gameObject.AddComponent<Button>();
            button.targetGraphic = pin._fill;
            button.onClick.AddListener(() => pin.Selected?.Invoke(pin.Key));

            pin._label = WorldUi.AddText(pin._fill.transform, "Text", "", 24, theme.Title, TextAnchor.MiddleCenter, FontStyle.Bold);
            WorldUi.Stretch((RectTransform)pin._label.transform, new Vector2(0, 0.45f), Vector2.one, new Vector2(6f, 0f), new Vector2(-6f, -2f));
            pin._facts = WorldUi.AddText(pin._fill.transform, "Facts", "", 16, theme.Body, TextAnchor.MiddleCenter);
            WorldUi.Stretch((RectTransform)pin._facts.transform, Vector2.zero, new Vector2(1, 0.45f), new Vector2(6f, 2f), new Vector2(-6f, 0f));

            Canvas dot = WorldUi.CreateCanvas("Point", new Vector2(14f, 14f), viewer, root.transform);
            WorldUi.AddImage(dot.transform, "Fill", theme.Accent);
            return pin;
        }

        /// <summary>Shows the label and the facts line at <paramref name="position"/>; <paramref name="reviewed"/> marks a person's label.</summary>
        public void Show(string text, string facts, Vector3 position, bool reviewed)
        {
            transform.position = position;
            _label.text = text;
            _facts.text = facts ?? string.Empty;
            if (_reviewed != reviewed)
            {
                _reviewed = reviewed;
                _frame.enabled = reviewed;
            }
            SetLost(false);
        }

        public void SetLost(bool lost)
        {
            if (_lost == lost) return;
            _lost = lost;
            float alpha = lost ? 0.35f : 1f;
            Color fill = _theme.Panel;
            fill.a *= alpha;
            _fill.color = fill;
            Color text = _theme.Title;
            text.a = alpha;
            _label.color = text;
            Color body = _theme.Body;
            body.a = alpha;
            _facts.color = body;
        }

        private void LateUpdate()
        {
            if (_viewer == null) return;
            Vector3 away = transform.position - _viewer.position;
            if (away.sqrMagnitude < 1e-6f) return;
            transform.rotation = Quaternion.LookRotation(away, Vector3.up);
        }
    }
}
