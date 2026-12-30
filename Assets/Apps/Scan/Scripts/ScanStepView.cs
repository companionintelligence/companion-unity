using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    // A single instruction and its supporting value, above the real wrist controls.
    // The stage marks are decorative. Every step also has a spoken-language label.
    internal sealed class ScanStepView
    {
        readonly RectTransform _root;
        readonly Image[] _track = new Image[3];
        readonly Image _icon;
        readonly Text _step, _heading, _value, _detail;
        readonly UiTheme _theme;
        readonly int _size;
        private float _bottom = -1;
        private UiIcon _currentIcon;
        private bool _longValue, _longHeading;

        internal ScanStepView(WorldPanel panel, UiTheme theme, int size)
        {
            _theme = theme;
            _size = size;
            _root = new GameObject("Scan guidance", typeof(RectTransform)).GetComponent<RectTransform>();
            _root.SetParent(panel.Content, false);
            for (int i = 0; i < 3; i++)
            {
                var line = _track[i] = WorldUi.AddImage(_root, "Step " + (i + 1), theme.Accent);
                line.raycastTarget = false;
                WorldUi.Stretch(line.rectTransform, new Vector2(i / 3f, 1), new Vector2((i + 1) / 3f, 1),
                    new Vector2(i == 0 ? 0 : 2, -2), new Vector2(i == 2 ? 0 : -2, 0));
            }
            _icon = WorldUi.AddIcon(_root, "Step icon", UiIcon.Computer, theme.Accent, 13);
            _icon.raycastTarget = false;
            WorldUi.Stretch(_icon.rectTransform, new Vector2(0, .84f), new Vector2(0, .84f),
                new Vector2(0, -6.5f), new Vector2(13, 6.5f));
            _step = Line("Step", size, theme.Accent, .74f, .94f, 18);
            _heading = Line("Instruction", size + 5, theme.Title, .51f, .74f);
            _value = Line("Value", size + 2, theme.Accent, .28f, .51f);
            _detail = Line("Explanation", size, theme.Body, 0, .27f);
            _detail.fontStyle = FontStyle.Normal;
            _detail.lineSpacing = 1.13f;
            Hide();
        }

        Text Line(string name, int size, Color tint, float bottom, float top, float x = 0)
        {
            var t = WorldUi.AddText(_root, name, "", size, tint, TextAnchor.MiddleLeft, FontStyle.Bold);
            t.supportRichText = false;
            t.raycastTarget = false;
            t.resizeTextForBestFit = true;
            t.resizeTextMinSize = Mathf.Max(7, _size - 2);
            t.resizeTextMaxSize = size;
            WorldUi.Stretch(t.rectTransform, new Vector2(0, bottom), new Vector2(1, top), new Vector2(x, 0), Vector2.zero);
            return t;
        }

        internal void Hide() => _root.gameObject.SetActive(false);

        internal void Present(float bottom, int step, UiIcon icon, string label, string heading, string value, string detail, bool code = false)
        {
            if (!_root.gameObject.activeSelf) _root.gameObject.SetActive(true);
            bool longValue = (value?.Length ?? 0) > 38;
            bool longHeading = (heading?.Length ?? 0) > 38;
            if (_bottom != bottom || _longValue != longValue || _longHeading != longHeading)
            {
                _bottom = bottom;
                _longValue = longValue;
                _longHeading = longHeading;
                bool compact = bottom > 110;
                WorldUi.Stretch(_root, Vector2.zero, Vector2.one, new Vector2(0, bottom), new Vector2(0, compact ? -4 : -7));
                // A typed question may need three lines above the model name. Keep two lines
                // for instructions even on the shorter Settings page with a long server URL.
                float line = compact || longHeading ? .90f : .84f;
                WorldUi.Stretch(_icon.rectTransform, new Vector2(0, line), new Vector2(0, line),
                    new Vector2(0, -6.5f), new Vector2(13, 6.5f));
                WorldUi.Stretch(_step.rectTransform, new Vector2(0, line - .10f), new Vector2(1, line + .10f), new Vector2(18, 0), Vector2.zero);
                float headingTop = compact || longHeading ? .78f : .74f;
                float headingBottom = longHeading ? .47f : longValue ? .55f : compact ? .54f : .51f;
                float valueBottom = longValue && !compact ? .21f : .28f;
                WorldUi.Stretch(_heading.rectTransform, new Vector2(0, headingBottom), new Vector2(1, headingTop), Vector2.zero, Vector2.zero);
                WorldUi.Stretch(_value.rectTransform, new Vector2(0, valueBottom), new Vector2(1, headingBottom), Vector2.zero, Vector2.zero);
                WorldUi.Stretch(_detail.rectTransform, Vector2.zero, new Vector2(1, Mathf.Min(valueBottom, .27f)), Vector2.zero, Vector2.zero);
            }
            for (int i = 0; i < 3; i++)
            {
                _track[i].enabled = step > 0;
                _track[i].color = i < step ? _theme.Accent : UiTheme.Hex(0x34535c);
            }
            if (_currentIcon != icon)
            {
                _currentIcon = icon;
                _icon.sprite = UiIcons.Get(icon);
            }
            _step.text = label;
            _heading.text = heading;
            int font = code ? 25 : _size + 2;
            if (_value.fontSize != font) _value.resizeTextMaxSize = _value.fontSize = font;
            _value.text = value;
            _detail.text = detail;
        }
    }
}
