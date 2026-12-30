using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Companion.Core.UI
{
    /// <summary>
    /// A button with an icon and a label (<see cref="WorldUi.AddButton(Transform, string, string, UiTheme, int, UiIcon, ButtonTone, float, float)"/>):
    /// the two sit side by side, centred as a group, and move back to the centre when the label changes. It shows each of
    /// its states (Meta: every control shows hover, press and release): the fill brightens under a ray or a fingertip,
    /// darkens and the whole button sinks a little while pressed, and a button that cannot be pressed now fades to 45%,
    /// its icon and label with it.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class IconButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
    {
        /// <summary>The button's scale while pressed: a press you can see, as Meta asks for when hands have no haptics.</summary>
        public const float PressedScale = 0.96f;
        /// <summary>The opacity of a button that cannot be pressed now.</summary>
        public const float DisabledAlpha = 0.45f;

        private static TextGenerator s_generator;

        public Button Button { get; private set; }
        public Image Background { get; private set; }
        public Image Icon { get; private set; }
        public Text Label { get; private set; }
        public UiIcon IconId { get; private set; }
        public ButtonTone Tone { get; private set; }
        /// <summary>True between a press and its release on this button.</summary>
        public bool Pressed { get; private set; }
        /// <summary>True: the icon above the label, both centred (a phone's bar of narrow buttons); false: side by side.</summary>
        public bool Stacked { get; private set; }

        private CanvasGroup _group;
        private float _iconSize;
        private float _stackedIconSize;
        private float _padding;
        private float _gap;
        private bool _shownInteractable = true;
        private Vector2 _laidOutFor;
        private string _laidOutText;
        private int _fontSize;

        internal void Init(Button button, Image background, Image icon, Text label, UiIcon iconId, ButtonTone tone, float iconSize, float padding)
        {
            Button = button;
            Background = background;
            Icon = icon;
            Label = label;
            IconId = iconId;
            Tone = tone;
            _iconSize = iconSize;
            _padding = padding;
            _gap = Mathf.Max(1f, iconSize * 0.35f);
            _group = gameObject.GetComponent<CanvasGroup>();
            if (_group == null) _group = gameObject.AddComponent<CanvasGroup>();
            Layout();
        }

        /// <summary>The label's text; the icon and the label are centred again when it changes.</summary>
        public void SetLabel(string text)
        {
            if (Label == null || Label.text == text) return;
            Label.text = text;
            Layout();
        }

        public void SetIcon(UiIcon icon)
        {
            if (Icon == null || IconId == icon) return;
            IconId = icon;
            Icon.sprite = UiIcons.Get(icon);
            Icon.enabled = icon != UiIcon.None;
            Layout();
        }

        /// <summary>Puts the icon above the label (<paramref name="stacked"/>) or beside it.</summary>
        public void SetStacked(bool stacked)
        {
            if (Stacked == stacked) return;
            Stacked = stacked;
            Layout();
        }

        /// <summary>Prefer a larger symbol on square actions, keeping the original size in a toolbar.</summary>
        public void SetStackedIconSize(float size)
        {
            _stackedIconSize = Mathf.Max(0f, size);
            if (Stacked) Layout();
        }

        /// <summary>Centres the icon and the label as a group: the label as wide as its text, never wider than the button allows.</summary>
        public void Layout()
        {
            var rect = (RectTransform)transform;
            float width = rect.rect.width, height = rect.rect.height;
            _laidOutFor = new Vector2(width, height);
            _laidOutText = Label != null ? Label.text : null;
            if (width <= 0f || height <= 0f) return;
            bool hasIcon = Icon != null && Icon.enabled && Icon.sprite != null;
            bool hasLabel = Label != null && !string.IsNullOrEmpty(Label.text);
            if (!hasIcon)
            {
                // A label alone fills the button, as before icons: any later text fits without a new layout.
                if (Label != null)
                {
                    WorldUi.Stretch(Label.rectTransform, Vector2.zero, Vector2.one, new Vector2(_padding * 0.5f, 0f), new Vector2(-_padding * 0.5f, 0f));
                    Label.alignment = TextAnchor.MiddleCenter;
                }
                return;
            }
            if (Stacked)
            {
                LayoutStacked(width, height, hasLabel);
                return;
            }
            float icon = Mathf.Min(_iconSize, height - _padding);
            float gap = hasLabel ? _gap : 0f;
            float room = LabelRoom(width, height);
            // One line: a label too long for the room gets a smaller size (down to three quarters), not a second line.
            bool fits = true;
            if (hasLabel)
            {
                if (_fontSize <= 0) _fontSize = Label.fontSize;
                Label.resizeTextForBestFit = false;
                Label.fontSize = SizeFor(Label.text, room);
                fits = PreferredLabelWidth() <= room;
                // A label that fits stays on one line even if the glyphs come out a hair wider when drawn.
                Label.horizontalOverflow = fits ? HorizontalWrapMode.Overflow : HorizontalWrapMode.Wrap;
            }
            float labelWidth = hasLabel ? Mathf.Min(PreferredLabelWidth(), room) : 0f;
            float left = (width - (icon + gap + labelWidth)) * 0.5f;
            PlaceLeftMiddle(Icon.rectTransform, left, icon, icon);
            if (Label != null)
            {
                PlaceLeftMiddle(Label.rectTransform, left + icon + gap, Mathf.Max(labelWidth, 0.01f), height);
                Label.alignment = TextAnchor.MiddleLeft;
            }
        }

        /// <summary>
        /// The icon above a one-line label, the two centred as a group: the label as wide as the button allows, a size
        /// smaller (down to three quarters) when its text is too long, and the icon smaller when the button is short.
        /// </summary>
        private void LayoutStacked(float width, float height, bool hasLabel)
        {
            float room = LabelRoom(width, height);
            float line = 0f, gap = 0f;
            if (hasLabel)
            {
                if (_fontSize <= 0) _fontSize = Label.fontSize;
                Label.resizeTextForBestFit = false;
                Label.fontSize = SizeFor(Label.text, room);
                Label.horizontalOverflow = PreferredLabelWidth() <= room ? HorizontalWrapMode.Overflow : HorizontalWrapMode.Wrap;
                line = Label.fontSize * 1.3f;
                gap = Mathf.Max(1f, _fontSize * 0.25f);
            }
            float desired = _stackedIconSize > 0 ? _stackedIconSize : _iconSize;
            float icon = Mathf.Max(1f, Mathf.Min(desired, Mathf.Min(room, height - _padding - line - gap)));
            float bottom = (height - (icon + gap + line)) * 0.5f;
            PlaceBottomCentre(Icon.rectTransform, width * 0.5f, bottom + line + gap, icon, icon);
            if (Label != null)
            {
                PlaceBottomCentre(Label.rectTransform, width * 0.5f, bottom, room, Mathf.Max(line, 0.01f));
                Label.alignment = TextAnchor.MiddleCenter;
            }
        }

        private static void PlaceBottomCentre(RectTransform rect, float centre, float bottom, float width, float height)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.zero;
            rect.pivot = new Vector2(0.5f, 0f);
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(centre, bottom);
        }

        /// <summary>
        /// True when <see cref="Layout"/> would keep <paramref name="text"/> on one line as this button's label, the button
        /// as large as it is now: at the label's own size, or a smaller one down to three quarters of it. A longer text is
        /// wrapped, a word broken where it has no space, so a grid can ask before it lays out labels whether its columns
        /// are wide enough for them.
        /// </summary>
        public bool FitsOnOneLine(string text)
        {
            if (Label == null || string.IsNullOrEmpty(text)) return true;
            Rect rect = ((RectTransform)transform).rect;
            bool hasIcon = Icon != null && Icon.enabled && Icon.sprite != null;
            if (!hasIcon)
            {
                // A label alone fills the button but for half the padding at each side, at the size best fit gives it.
                int smallest = Label.resizeTextForBestFit ? Label.resizeTextMinSize : Label.fontSize;
                return PreferredWidth(text, smallest) <= rect.width - _padding;
            }
            float room = LabelRoom(rect.width, rect.height);
            return PreferredWidth(text, SizeFor(text, room)) <= room;
        }

        /// <summary>The width a label has in a button <paramref name="width"/> by <paramref name="height"/>: beside the icon
        /// and the gap after it, or under the icon when stacked.</summary>
        private float LabelRoom(float width, float height) =>
            Stacked ? Mathf.Max(1f, width - _padding) : Mathf.Max(0f, width - 2f * _padding - Mathf.Min(_iconSize, height - _padding) - _gap);

        /// <summary>The size a label of <paramref name="text"/> gets in <paramref name="room"/>: its own, or for a text too
        /// long at its own a smaller one, down to three quarters of it.</summary>
        private int SizeFor(string text, float room)
        {
            int own = _fontSize > 0 ? _fontSize : Label.fontSize;
            float preferred = PreferredWidth(text, own);
            if (preferred <= room || preferred <= 0f) return own;
            return Mathf.Max(Mathf.CeilToInt(own * 0.75f), Mathf.FloorToInt(own * room / preferred));
        }

        private float PreferredLabelWidth() => PreferredWidth(Label.text, Label.fontSize);

        /// <summary>The width of <paramref name="text"/> in the label's font at <paramref name="fontSize"/>, in canvas units,
        /// measured at a fine pixel scale (glyph advances are rounded to whole pixels, so a measure at the canvas's scale
        /// before it is set would be coarse), with a small margin.</summary>
        private float PreferredWidth(string text, int fontSize)
        {
            const float measureScale = 8f;
            if (s_generator == null) s_generator = new TextGenerator();
            TextGenerationSettings settings = Label.GetGenerationSettings(Vector2.zero);
            settings.fontSize = fontSize;
            settings.resizeTextForBestFit = false;
            settings.horizontalOverflow = HorizontalWrapMode.Overflow;
            settings.generateOutOfBounds = true;
            settings.scaleFactor = measureScale;
            return s_generator.GetPreferredWidth(text, settings) / measureScale * 1.04f + 0.5f;
        }

        private static void PlaceLeftMiddle(RectTransform rect, float left, float width, float height)
        {
            rect.anchorMin = new Vector2(0f, 0.5f);
            rect.anchorMax = new Vector2(0f, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(left, 0f);
        }

        private void OnRectTransformDimensionsChange()
        {
            if (Button == null) return;
            var rect = ((RectTransform)transform).rect;
            if (!Mathf.Approximately(rect.width, _laidOutFor.x) || !Mathf.Approximately(rect.height, _laidOutFor.y)) Layout();
        }

        private void LateUpdate()
        {
            if (Button == null) return;
            // A label set straight on its Text (not through SetLabel) is centred again too.
            if (Label != null && !ReferenceEquals(Label.text, _laidOutText)) Layout();
            bool interactable = Button.IsInteractable();
            if (interactable != _shownInteractable)
            {
                _shownInteractable = interactable;
                if (_group != null) _group.alpha = interactable ? 1f : DisabledAlpha;
                if (!interactable) Release();
            }
        }

        private void OnDisable() => Release();

        public void OnPointerDown(PointerEventData eventData)
        {
            if (Button == null || !Button.IsInteractable()) return;
            Pressed = true;
            transform.localScale = new Vector3(PressedScale, PressedScale, 1f);
        }

        public void OnPointerUp(PointerEventData eventData) => Release();

        public void OnPointerExit(PointerEventData eventData) => Release();

        private void Release()
        {
            Pressed = false;
            transform.localScale = Vector3.one;
        }
    }
}
