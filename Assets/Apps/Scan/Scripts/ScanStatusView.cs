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

    /// The scan panel's state at a glance: a coloured badge in the title band (READY, CONNECTING, WAITING, REC 01:23, SAVING,
    /// SAVED, OFFLINE), one row per part of the scan, each with its icon in the colour of its state (the light), a name
    /// and what it is doing (the server, keyframes, tagging, the room's layout, the scan's upload), and a notice line for
    /// the latest message. The state is never told by colour alone: the value says it in words. Sizes follow the panel's
    /// style, so the same view fits the hand panel (millimetre text) and the phone's wide panel.
    public sealed class ScanStatusView
    {
        public const int Server = 0, Frames = 1, Tagging = 2, Room = 3, Upload = 4;
        private static readonly string[] Labels = { "Server", "Keyframes", "Tagging", "Room", "Scan" };
        /// Each row's icon.
        public static readonly UiIcon[] Icons = { UiIcon.Server, UiIcon.Keyframes, UiIcon.Tagging, UiIcon.Room, UiIcon.Upload };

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
        private RectTransform _title;
        // How far the title's right edge stays from the panel's: the badge, the padding beside it, and a gap.
        private float _titleClear;
        private float _rowHeight;
        private int _focus = Server;
        private bool _serverHidden;

        /// <summary>The badge's width in canvas units: a button in the title band goes left of it (ScanApp's Help).</summary>
        public float BadgeWidth { get; private set; }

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
            float rowHeight = size * 1.65f;
            view._rowHeight = rowHeight;
            float icon = size * 1.15f;
            float labelLeft = icon + size * 0.6f;
            float labelWidth = size * 5.6f;

            // The badge: a filled pill at the right of the title band.
            view._badge = WorldUi.AddImage(panel.Fill.transform, "Badge", IdleColor);
            var badgeRect = view._badge.rectTransform;
            badgeRect.anchorMin = badgeRect.anchorMax = new Vector2(1f, 1f);
            badgeRect.pivot = new Vector2(1f, 0.5f);
            float badgeHeight = Mathf.Max(size * 1.6f, style.TitleBand - style.TitleInset * 2f);
            float badgeWidth = size * 9.5f;
            badgeRect.sizeDelta = new Vector2(badgeWidth, badgeHeight);
            badgeRect.anchoredPosition = new Vector2(-style.Padding, -(style.TitleInset + style.TitleBand - style.TitleGap) * 0.5f);
            WorldUi.MakeRounded(view._badge, badgeHeight * 0.5f);
            view._badge.raycastTarget = false;
            view._badgeText = WorldUi.AddText(view._badge.transform, "Text", "READY", size, UiTheme.Hex(0x06201c), TextAnchor.MiddleCenter, FontStyle.Bold);
            // The title stops short of the badge, and a long one (the consent question, an object's name) gets smaller.
            RectTransform title = panel.Title.rectTransform;
            view.BadgeWidth = badgeWidth;
            view._title = title;
            view._titleClear = style.Padding + badgeWidth + size;
            title.offsetMax = new Vector2(-view._titleClear, title.offsetMax.y);
            panel.Title.resizeTextForBestFit = true;
            panel.Title.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(style.TitleSize * 0.65f));
            panel.Title.resizeTextMaxSize = style.TitleSize;

            view._root = new GameObject("Status", typeof(RectTransform));
            view._root.transform.SetParent(panel.Content, false);
            WorldUi.Stretch((RectTransform)view._root.transform, Vector2.zero, Vector2.one, new Vector2(0f, bottom), Vector2.zero);

            for (int i = 0; i < Labels.Length; i++)
            {
                var row = new Row { Root = new GameObject("Row " + Labels[i], typeof(RectTransform)) };
                row.Root.transform.SetParent(view._root.transform, false);
                WorldUi.Stretch((RectTransform)row.Root.transform, new Vector2(0f, 1f), new Vector2(1f, 1f),
                                new Vector2(0f, -(i + 1) * rowHeight), new Vector2(0f, -i * rowHeight));
                // The row's icon is its light: grey, green, amber (blinking), red.
                row.Light = WorldUi.AddIcon(row.Root.transform, "Light", Icons[i], IdleColor, icon);
                var lightRect = row.Light.rectTransform;
                lightRect.anchorMin = lightRect.anchorMax = new Vector2(0f, 0.5f);
                lightRect.pivot = new Vector2(0f, 0.5f);
                lightRect.anchoredPosition = Vector2.zero;
                Text label = WorldUi.AddText(row.Root.transform, "Label", Labels[i], size, theme.Title, TextAnchor.MiddleLeft, FontStyle.Bold);
                WorldUi.Stretch(label.rectTransform, Vector2.zero, new Vector2(0f, 1f), new Vector2(labelLeft, 0f), new Vector2(labelLeft + labelWidth, 0f));
                row.Value = WorldUi.AddText(row.Root.transform, "Value", "", size, theme.Body, TextAnchor.MiddleLeft);
                WorldUi.Stretch(row.Value.rectTransform, Vector2.zero, Vector2.one, new Vector2(labelLeft + labelWidth + size * 0.4f, 0f), Vector2.zero);
                row.Value.horizontalOverflow = HorizontalWrapMode.Wrap;
                row.Value.verticalOverflow = VerticalWrapMode.Truncate;
                row.Value.resizeTextForBestFit = true;
                row.Value.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(size * 0.8f));
                row.Value.resizeTextMaxSize = size;
                view._rows[i] = row;
            }

            // Meta's typography guidance: no italics in headsets; the notice reads as plain body text, a little dimmer.
            var noticeColor = new Color(theme.Body.r, theme.Body.g, theme.Body.b, theme.Body.a * 0.85f);
            view._notice = WorldUi.AddText(view._root.transform, "Notice", "", Mathf.Max(1, size - 1), noticeColor, TextAnchor.UpperLeft);
            WorldUi.Stretch(view._notice.rectTransform, Vector2.zero, Vector2.one, new Vector2(0f, 0f), new Vector2(0f, -Labels.Length * rowHeight - size * 0.5f));
            // A long notice gets a little smaller rather than losing its last line.
            view._notice.resizeTextForBestFit = true;
            view._notice.resizeTextMinSize = Mathf.Max(1, size - 2);
            view._notice.resizeTextMaxSize = Mathf.Max(1, size - 1);
            return view;
        }

        /// <summary>
        /// Keeps the title short of the badge and of <paramref name="before"/> canvas units more on the badge's left, where
        /// a page has a button in the title band; 0: of the badge alone.
        /// </summary>
        public void KeepTitleClear(float before)
        {
            if (_title != null) _title.offsetMax = new Vector2(-(_titleClear + Mathf.Max(0f, before)), _title.offsetMax.y);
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

        // Mirror the phone's status chip on the hand panel. Lead with the live count,
        // then the save result. A server problem stays visible even while recording.
        internal void FocusOnCapture(bool recording, bool saving)
        {
            int focus = recording ? Frames : saving ? Upload : Server;
            bool hideServer = focus != Server && _rows[Server].Tone == StatusTone.Ok;
            if (focus == _focus && hideServer == _serverHidden) return;
            _focus = focus;
            _serverHidden = hideServer;
            _rows[Server].Root.SetActive(!hideServer);
            for (int i = 0; i < _rows.Length; i++)
            {
                Row row = _rows[i];
                int slot = i == focus ? 0 : i == Server ? focus : i;
                if (hideServer && slot > focus) slot--;
                WorldUi.Stretch((RectTransform)row.Root.transform, new Vector2(0f, 1f), new Vector2(1f, 1f),
                                new Vector2(0f, -(slot + 1) * _rowHeight), new Vector2(0f, -slot * _rowHeight));
                row.Value.fontStyle = i == focus && focus != Server ? FontStyle.Bold : FontStyle.Normal;
            }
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
