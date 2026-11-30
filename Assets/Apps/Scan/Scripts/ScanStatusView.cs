using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    /// How a status row or the badge reads at a glance.
    public enum StatusTone
    {
        /// Nothing going on, or not used here: grey.
        Idle,
        /// Working and fine: green.
        Ok,
        /// In progress or waiting: amber, blinking.
        Busy,
        /// Failed or blocked: red.
        Bad,
        /// Recording: red, blinking.
        Live,
    }

    /// The scan panel's state at a glance: a coloured badge in the title band (READY, CONNECTING, REC 01:23, SAVING,
    /// SAVED, OFFLINE), one row per part of the scan, each with a status light, a name and what it is doing (the server,
    /// keyframes, tagging, the room's layout, the scan's upload), and a notice line for the latest message. Sizes follow
    /// the panel's style, so the same view fits the hand panel (millimetre text) and the phone's wide panel.
    public sealed class ScanStatusView
    {
        public const int Server = 0, Frames = 1, Tagging = 2, Room = 3, Upload = 4;
        private static readonly string[] Labels = { "Server", "Keyframes", "Tagging", "Room", "Scan" };

        public static readonly Color IdleColor = UiTheme.Hex(0x7d9690);
        public static readonly Color OkColor = UiTheme.Hex(0x4fd1b5);
        public static readonly Color BusyColor = UiTheme.Hex(0xf2c14e);
        public static readonly Color BadColor = UiTheme.Hex(0xef6f6c);

        private sealed class Row
        {
            public GameObject Root;
            public Image Light;
            public Text Value;
            public StatusTone Tone;
        }

        private readonly Row[] _rows = new Row[Labels.Length];
        private GameObject _root;
        private Image _badge;
        private Text _badgeText;
        private StatusTone _badgeTone;
        private Text _notice;

        /// The rows' values as shown (tests and the input log read them).
        public string Value(int row) => _rows[row].Value.text;
        public StatusTone Tone(int row) => _rows[row].Tone;
        public string Badge => _badgeText.text;
        public StatusTone BadgeTone => _badgeTone;
        public string Notice => _notice.text;

        /// Builds the view on <paramref name="panel"/>: the badge in its title band, the rows and the notice in its content,
        /// from the top down to <paramref name="bottom"/> (canvas units above the content's lower edge, where the buttons end).
        public static ScanStatusView Create(WorldPanel panel, float bottom)
        {
            var view = new ScanStatusView();
            PanelStyle style = panel.Style;
            UiTheme theme = panel.Theme;
            int size = style.BodySize;
            float rowHeight = size * 1.75f;
            float light = size * 0.75f;

            // The badge: a filled pill at the right of the title band.
            view._badge = WorldUi.AddImage(panel.Fill.transform, "Badge", IdleColor);
            var badgeRect = view._badge.rectTransform;
            badgeRect.anchorMin = badgeRect.anchorMax = new Vector2(1f, 1f);
            badgeRect.pivot = new Vector2(1f, 1f);
            badgeRect.sizeDelta = new Vector2(size * 9.5f, style.TitleBand - style.TitleInset * 2f);
            badgeRect.anchoredPosition = new Vector2(-style.Padding, -style.TitleInset);
            view._badge.raycastTarget = false;
            view._badgeText = WorldUi.AddText(view._badge.transform, "Text", "READY", size, UiTheme.Hex(0x06201c), TextAnchor.MiddleCenter, FontStyle.Bold);

            view._root = new GameObject("Status", typeof(RectTransform));
            view._root.transform.SetParent(panel.Content, false);
            WorldUi.Stretch((RectTransform)view._root.transform, Vector2.zero, Vector2.one, new Vector2(0f, bottom), Vector2.zero);

            for (int i = 0; i < Labels.Length; i++)
            {
                var row = new Row { Root = new GameObject("Row " + Labels[i], typeof(RectTransform)) };
                row.Root.transform.SetParent(view._root.transform, false);
                WorldUi.Stretch((RectTransform)row.Root.transform, new Vector2(0f, 1f), new Vector2(1f, 1f),
                                new Vector2(0f, -(i + 1) * rowHeight), new Vector2(0f, -i * rowHeight));
                row.Light = WorldUi.AddDot(row.Root.transform, "Light", IdleColor, light, 0f);
                Text label = WorldUi.AddText(row.Root.transform, "Label", Labels[i], size, theme.Title, TextAnchor.MiddleLeft, FontStyle.Bold);
                WorldUi.Stretch(label.rectTransform, Vector2.zero, new Vector2(0f, 1f), new Vector2(light * 1.8f, 0f), new Vector2(light * 1.8f + size * 6.2f, 0f));
                row.Value = WorldUi.AddText(row.Root.transform, "Value", "", size, theme.Body, TextAnchor.MiddleLeft);
                WorldUi.Stretch(row.Value.rectTransform, Vector2.zero, Vector2.one, new Vector2(light * 1.8f + size * 6.4f, 0f), Vector2.zero);
                row.Value.horizontalOverflow = HorizontalWrapMode.Wrap;
                row.Value.verticalOverflow = VerticalWrapMode.Truncate;
                row.Value.resizeTextForBestFit = true;
                row.Value.resizeTextMinSize = Mathf.Max(1, size - 2);
                row.Value.resizeTextMaxSize = size;
                view._rows[i] = row;
            }

            view._notice = WorldUi.AddText(view._root.transform, "Notice", "", Mathf.Max(1, size - 1), theme.Body, TextAnchor.UpperLeft, FontStyle.Italic);
            WorldUi.Stretch(view._notice.rectTransform, Vector2.zero, Vector2.one, new Vector2(0f, 0f), new Vector2(0f, -Labels.Length * rowHeight - size * 0.4f));
            return view;
        }

        public void SetVisible(bool visible)
        {
            _root.SetActive(visible);
        }

        public void SetBadge(string text, StatusTone tone)
        {
            _badgeText.text = text;
            _badgeTone = tone;
            _badge.color = ColorOf(tone);
        }

        public void SetRow(int row, string value, StatusTone tone)
        {
            _rows[row].Value.text = value ?? "";
            _rows[row].Tone = tone;
            _rows[row].Light.color = ColorOf(tone);
        }

        public void SetNotice(string text)
        {
            _notice.text = text ?? "";
        }

        /// Blinks the lights of rows in progress (and the badge while recording or busy): call every frame.
        public void Animate(float time)
        {
            float pulse = 0.45f + 0.55f * (0.5f + 0.5f * Mathf.Cos(time * Mathf.PI * 2f * 1.2f));
            foreach (Row row in _rows)
            {
                if (row == null) continue;
                Color c = ColorOf(row.Tone);
                if (row.Tone == StatusTone.Busy || row.Tone == StatusTone.Live) c.a = pulse;
                row.Light.color = c;
            }
            if (_badge != null)
            {
                Color b = ColorOf(_badgeTone);
                if (_badgeTone == StatusTone.Live || _badgeTone == StatusTone.Busy) b = Color.Lerp(b, Color.white, (1f - pulse) * 0.35f);
                _badge.color = b;
            }
        }

        public static Color ColorOf(StatusTone tone)
        {
            switch (tone)
            {
                case StatusTone.Ok: return OkColor;
                case StatusTone.Busy: return BusyColor;
                case StatusTone.Bad:
                case StatusTone.Live: return BadColor;
                default: return IdleColor;
            }
        }
    }
}
