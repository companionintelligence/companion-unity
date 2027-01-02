using System;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Perception
{
    /// <summary>
    /// A pin in the room: a label on a small world-space card that turns to face the viewer, placed where an object is,
    /// with a second line for its facts. The card is a button: a controller or hand ray (or a tap on a phone) selects
    /// the object, so a person can rename, confirm or delete it. With a <see cref="Mover"/>, holding the card for a
    /// second on a touchscreen moves the pin (<see cref="PinDrag"/>). A lost track's pin dims and stays (a later sweep
    /// may find the object again); a person's label shows with the accent frame.
    /// </summary>
    public sealed class PinView : MonoBehaviour
    {
        /// <summary>How much larger a pin is drawn while a finger moves it, so it shows above the finger.</summary>
        public const float MovingScale = 1.25f;

        /// <summary>The label card, in millimetres (WorldUi: 1 canvas unit is 1 mm).</summary>
        public static readonly Vector2 SizeMm = new Vector2(220f, 64f);

        /// <summary>The distance, in metres, a pin's label is drawn for (its text density, see WorldUi.PixelsPerMm).</summary>
        public const float LabelDistance = 1.2f;

        /// <summary>The card's icon, in millimetres: 1.7 degrees at 1.2 m.</summary>
        public const float IconSize = 36f;

        private Transform _viewer;
        private Image _icon;
        private Text _label;
        private Text _facts;
        private Image _fill;
        private Image _frame;
        private UiTheme _theme;
        private PinDrag _drag;
        private bool _lost;
        private bool _reviewed;
        private bool _moving;
        private bool _inspecting;
        private string _latestFacts;

        /// <summary>The object's key in the tag book ("track-7", "volume-...", "user-...").</summary>
        public string Key { get; private set; }

        /// <summary>Called with <see cref="Key"/> when the card is pressed.</summary>
        public event Action<string> Selected;

        /// <summary>Who moves the pin when its card is held; null (the default, and on headsets): holding it is a tap.</summary>
        public IPinMover Mover
        {
            get => _drag != null ? _drag.Mover : null;
            set
            {
                if (_drag != null) _drag.Mover = value;
            }
        }

        /// <summary>True while a finger moves the pin.</summary>
        public bool IsMoving => _drag != null && _drag.IsMoving;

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
            WorldUi.MakeRounded(pin._frame, 10f);
            WorldUi.MakeRounded(pin._fill, 8f);
            var button = pin._fill.gameObject.AddComponent<Button>();
            button.targetGraphic = pin._fill;
            // The card is a button: a ray, a tap or a fingertip touching it selects the object.
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() => pin.Selected?.Invoke(pin.Key));
            // Held instead of tapped, the card moves the pin (when the pin has a mover).
            pin._drag = pin._fill.gameObject.AddComponent<PinDrag>();
            pin._drag.Key = key;

            // The object's kind as an icon at the card's left; the label and its facts beside it.
            pin._icon = WorldUi.AddIcon(pin._fill.transform, "Icon", UiIcon.Tag, theme.Accent, IconSize);
            var iconRect = pin._icon.rectTransform;
            iconRect.anchorMin = iconRect.anchorMax = new Vector2(0f, 0.5f);
            iconRect.pivot = new Vector2(0f, 0.5f);
            iconRect.anchoredPosition = new Vector2(10f, 0f);
            float textLeft = 10f + IconSize + 8f;
            pin._label = WorldUi.AddText(pin._fill.transform, "Text", "", 24, theme.Title, TextAnchor.MiddleLeft, FontStyle.Bold);
            WorldUi.Stretch((RectTransform)pin._label.transform, new Vector2(0, 0.45f), Vector2.one, new Vector2(textLeft, 0f), new Vector2(-8f, -2f));
            pin._facts = WorldUi.AddText(pin._fill.transform, "Facts", "", 16, theme.Body, TextAnchor.MiddleLeft);
            WorldUi.Stretch((RectTransform)pin._facts.transform, Vector2.zero, new Vector2(1, 0.45f), new Vector2(textLeft, 2f), new Vector2(-8f, 0f));

            Canvas dot = WorldUi.CreateCanvas("Point", new Vector2(14f, 14f), viewer, root.transform);
            WorldUi.AddImage(dot.transform, "Fill", theme.Accent);
            return pin;
        }

        /// <summary>
        /// Shows the label, its kind's icon (<see cref="TagIcons"/>: the label may carry more than the type, as a detector's
        /// confidence) and the facts line at <paramref name="position"/>; <paramref name="reviewed"/> marks a person's label.
        /// </summary>
        public void Show(string text, UiIcon icon, string facts, Vector3 position, bool reviewed)
        {
            transform.position = position;
            if (IconShown != icon)
            {
                IconShown = icon;
                _icon.sprite = UiIcons.Get(icon);
            }
            _label.text = text;
            _latestFacts = facts ?? string.Empty;
            if (!_inspecting) _facts.text = _latestFacts;
            if (_reviewed != reviewed)
            {
                _reviewed = reviewed;
                _frame.enabled = reviewed || _moving || _inspecting;
            }
            SetLost(false);
        }

        /// <summary>Puts the pin at <paramref name="position"/> while a finger moves it; the tag book has not taken the place yet.</summary>
        public void MoveTo(Vector3 position)
        {
            transform.position = position;
        }

        /// <summary>Shows the pin as being moved: drawn larger, with the accent frame, until it is dropped.</summary>
        public void SetMoving(bool moving)
        {
            if (moving) SetInspecting(false);
            _moving = moving;
            transform.localScale = Vector3.one * (moving ? MovingScale : 1f);
            _frame.enabled = _reviewed || moving || _inspecting;
        }

        /// A temporary cue only. Preserve the latest facts across detector
        /// refreshes without changing any tag data or marking it reviewed.
        public void SetInspecting(bool inspecting)
        {
            if ((inspecting && (_moving || _lost)) || _inspecting == inspecting) return;
            _inspecting = inspecting;
            _frame.enabled = _reviewed || _moving || inspecting;
            _facts.text = inspecting ? "Inspect this tag" : _latestFacts;
            _facts.color = inspecting ? _theme.Accent : _theme.Body;
        }

        public void SetLost(bool lost)
        {
            if (_lost == lost) return;
            if (lost) SetInspecting(false);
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
            Color accent = _theme.Accent;
            accent.a = alpha;
            _icon.color = accent;
        }

        /// <summary>The icon shown for the object's kind now (tests read it).</summary>
        public UiIcon IconShown { get; private set; } = UiIcon.Tag;

        private void LateUpdate()
        {
            if (_viewer == null) return;
            Vector3 away = transform.position - _viewer.position;
            if (away.sqrMagnitude < 1e-6f) return;
            transform.rotation = Quaternion.LookRotation(away, Vector3.up);
        }
    }
}
