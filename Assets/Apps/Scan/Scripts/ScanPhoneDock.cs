using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    /// The scan app's controls on a phone's or tablet's screen (ScanApp's screen layout, on a screen panel): the main
    /// actions in a bar along the screen's lower edge (Start or Stop, Add tag, Detect, Settings), the scan's state in a
    /// small chip at the top (its badge and a short line; a tap opens the status page), and the latest message for a few
    /// seconds just under the chip. Nothing else lies over the camera view while the main page shows: the middle of the
    /// screen stays clear in portrait and in landscape. The other pages open full size on the panel's card instead, and
    /// the dock hides meanwhile. Every size is in dp, inside the screen's safe area.
    internal sealed class ScanPhoneDock
    {
        /// Space between the dock's parts and the edges of the safe area.
        public const float Margin = 8f;
        /// The bar: 64 dp high, its buttons at most 112 dp wide, 6 dp apart and from the bar's edge (52 dp targets; Material
        /// and Android ask for at least 48).
        public const float BarHeight = 64f;
        public const float BarPadding = 6f;
        public const float BarGap = 6f;
        public const float BarButtonMaxWidth = 112f;
        public const int BarColumns = 4;
        public const int BarLabelSize = 12;
        public const float BarIconSize = 24f;
        /// The chip: 36 dp high (its hit area reaches 6 dp further on every side, 48 dp in all), at most 360 dp wide (about
        /// 50 characters of its line).
        public const float ChipHeight = 36f;
        public const float ChipMaxWidth = 360f;
        public const int ChipTextSize = 13;
        private const float BadgeHeight = 24f;
        private const float ChipInset = 6f;
        /// A message shows for this long after it changes, under the chip, in at most two lines (a longer one a size or two
        /// smaller, then cut: the Status page has it whole), so even a landscape phone's middle stays clear.
        public const float MessageSeconds = 6f;
        public const float MessageMaxWidth = 480f;
        public const int MessageTextSize = 13;
        public const int MessageMaxLines = 2;
        private const float MessagePadding = 10f;

        private readonly WorldPanel _panel;
        private Image _badge;
        private Text _badgeText;
        private StatusTone _badgeTone;
        private Text _line;
        private GameObject _message;
        private Text _messageText;
        private string _lastMessage = "";
        private float _messageUntil;

        /// Everything the dock shows, under the safe area.
        public RectTransform Root { get; private set; }
        public RectTransform Bar { get; private set; }
        /// The bar's row of buttons (inside its padding).
        public RectTransform Buttons { get; private set; }
        /// The state chip, a button that opens the status page.
        public Button Chip { get; private set; }
        public RectTransform Message => _message != null ? (RectTransform)_message.transform : null;

        /// What the chip and the message say (tests read them).
        public string ChipBadge => _badgeText.text;
        public string ChipLine => _line.text;
        public string MessageText => _messageText.text;
        public bool MessageShown => _message.activeSelf;
        public bool Visible => Root.gameObject.activeSelf;

        private ScanPhoneDock(WorldPanel panel)
        {
            _panel = panel;
        }

        public static ScanPhoneDock Create(WorldPanel panel)
        {
            var dock = new ScanPhoneDock(panel);
            UiTheme theme = panel.Theme;
            var root = new GameObject("Dock", typeof(RectTransform));
            root.transform.SetParent(panel.SafeArea, false);
            dock.Root = (RectTransform)root.transform;
            WorldUi.Stretch(dock.Root, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            // The dock's fills: the panel's dark card, a little lighter, so the camera view shows faintly through.
            var fill = new Color(theme.Panel.r, theme.Panel.g, theme.Panel.b, 0.86f);

            Image bar = WorldUi.AddImage(dock.Root, "Bar", fill);
            WorldUi.MakeRounded(bar, 18f);
            dock.Bar = bar.rectTransform;
            dock.Bar.anchorMin = dock.Bar.anchorMax = new Vector2(0.5f, 0f);
            dock.Bar.pivot = new Vector2(0.5f, 0f);
            var buttons = new GameObject("Buttons", typeof(RectTransform));
            buttons.transform.SetParent(dock.Bar, false);
            dock.Buttons = (RectTransform)buttons.transform;
            WorldUi.Stretch(dock.Buttons, Vector2.zero, Vector2.one, new Vector2(BarPadding, BarPadding), new Vector2(-BarPadding, -BarPadding));

            Image chip = WorldUi.AddImage(dock.Root, "StatusChip", fill);
            WorldUi.MakeRounded(chip, ChipHeight * 0.5f);
            // Negative padding grows the hit area: 48 dp to a finger.
            chip.raycastPadding = new Vector4(-ChipInset, -ChipInset, -ChipInset, -ChipInset);
            var button = chip.gameObject.AddComponent<Button>();
            button.targetGraphic = chip;
            // As every button's: the image stays white and the colour block gives each state its exact fill.
            chip.color = Color.white;
            button.colors = WorldUi.Colors(fill);
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            dock.Chip = button;
            RectTransform chipRect = chip.rectTransform;
            chipRect.anchorMin = chipRect.anchorMax = new Vector2(0.5f, 1f);
            chipRect.pivot = new Vector2(0.5f, 1f);
            chipRect.anchoredPosition = new Vector2(0f, -Margin);

            dock._badge = WorldUi.AddImage(chip.transform, "Badge", ScanStatusView.IdleColor);
            WorldUi.MakeRounded(dock._badge, BadgeHeight * 0.5f);
            dock._badge.raycastTarget = false;
            RectTransform badgeRect = dock._badge.rectTransform;
            badgeRect.anchorMin = badgeRect.anchorMax = new Vector2(0f, 0.5f);
            badgeRect.pivot = new Vector2(0f, 0.5f);
            badgeRect.anchoredPosition = new Vector2(ChipInset, 0f);
            dock._badgeText = WorldUi.AddText(dock._badge.transform, "Text", "READY", BarLabelSize, UiTheme.Hex(0x06201c), TextAnchor.MiddleCenter, FontStyle.Bold);
            WorldUi.Stretch(dock._badgeText.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            dock._badgeText.horizontalOverflow = HorizontalWrapMode.Overflow;
            // At most two lines in the chip's height: a longer one loses its last words rather than spill onto the camera view.
            dock._line = WorldUi.AddText(chip.transform, "Line", "", ChipTextSize, theme.Body, TextAnchor.MiddleLeft);
            RectTransform lineRect = dock._line.rectTransform;
            lineRect.anchorMin = lineRect.anchorMax = new Vector2(0f, 0.5f);
            lineRect.pivot = new Vector2(0f, 0.5f);

            Image message = WorldUi.AddImage(dock.Root, "Message", new Color(theme.Panel.r, theme.Panel.g, theme.Panel.b, 0.8f));
            WorldUi.MakeRounded(message, 12f);
            // A tap on a message reaches the room (a pin) behind it.
            message.raycastTarget = false;
            RectTransform messageRect = message.rectTransform;
            messageRect.anchorMin = messageRect.anchorMax = new Vector2(0.5f, 1f);
            messageRect.pivot = new Vector2(0.5f, 1f);
            messageRect.anchoredPosition = new Vector2(0f, -(Margin + ChipHeight + 6f));
            dock._message = message.gameObject;
            dock._messageText = WorldUi.AddText(message.transform, "Text", "", MessageTextSize, theme.Body, TextAnchor.MiddleCenter);
            WorldUi.Stretch(dock._messageText.rectTransform, Vector2.zero, Vector2.one, new Vector2(MessagePadding, 4f), new Vector2(-MessagePadding, -4f));
            dock._messageText.resizeTextForBestFit = true;
            dock._messageText.resizeTextMinSize = MessageTextSize - 2;
            dock._messageText.resizeTextMaxSize = MessageTextSize;
            dock._message.SetActive(false);

            panel.ScreenArea.Changed += dock.Fit;
            dock.Fit();
            return dock;
        }

        /// A button in column <paramref name="column"/> of the bar: its icon above its label.
        public Button AddButton(string name, string text, UiIcon icon, ButtonTone tone, int column)
        {
            Button button = WorldUi.AddButton(Buttons, name, text, _panel.Theme, BarLabelSize, icon, tone, BarIconSize, 12f);
            float from = (float)column / BarColumns, to = (float)(column + 1) / BarColumns;
            WorldUi.Stretch((RectTransform)button.transform, new Vector2(from, 0f), new Vector2(to, 1f),
                            new Vector2(from * BarGap, 0f), new Vector2(to * BarGap - BarGap, 0f));
            var iconButton = button.GetComponent<IconButton>();
            iconButton.SetStacked(true);
            iconButton.Layout();
            return button;
        }

        public void SetVisible(bool visible)
        {
            if (Root.gameObject.activeSelf != visible) Root.gameObject.SetActive(visible);
        }

        /// The chip: the badge (as the status view's) and one line in the colour of its state when that is a problem.
        public void SetState(string badge, StatusTone badgeTone, string line, StatusTone lineTone)
        {
            bool resize = _badgeText.text != badge || _line.text != line;
            _badgeText.text = badge ?? "";
            _badgeTone = badgeTone;
            _badge.color = ScanStatusView.ColorOf(badgeTone);
            _line.text = line ?? "";
            Color body = _panel.Theme.Body;
            _line.color = lineTone == StatusTone.Bad ? Color.Lerp(body, ScanStatusView.BadColor, 0.65f) : body;
            if (resize) FitChip();
        }

        /// Shows <paramref name="text"/> under the chip for a few seconds if it differs from the last message; an empty
        /// one hides the message.
        public void ShowMessage(string text, float now)
        {
            text = (text ?? "").Trim();
            if (text == _lastMessage) return;
            _lastMessage = text;
            if (text.Length == 0)
            {
                _message.SetActive(false);
                return;
            }
            _messageText.text = text;
            _messageUntil = now + MessageSeconds;
            _message.SetActive(true);
            FitMessage();
        }

        /// Takes <paramref name="text"/> as already said: the capture's start-up summary belongs in the log, not on the screen.
        public void Seed(string text)
        {
            _lastMessage = (text ?? "").Trim();
        }

        /// Each frame: hides a message whose time is up, and blinks the badge while recording or busy.
        public void Tick(float now)
        {
            if (_message.activeSelf && now >= _messageUntil) _message.SetActive(false);
            Color c = ScanStatusView.ColorOf(_badgeTone);
            if (_badgeTone == StatusTone.Live || _badgeTone == StatusTone.Busy)
            {
                float pulse = 0.45f + 0.55f * (0.5f + 0.5f * Mathf.Cos(now * Mathf.PI * 2f * 1.2f));
                c = Color.Lerp(c, Color.white, (1f - pulse) * 0.35f);
            }
            _badge.color = c;
        }

        /// The bar, the chip and the message for the safe area's width: again whenever the screen turns.
        private void Fit()
        {
            float room = Room();
            float barWidth = Mathf.Min(room, BarColumns * BarButtonMaxWidth + (BarColumns - 1) * BarGap + 2f * BarPadding);
            Bar.sizeDelta = new Vector2(barWidth, BarHeight);
            Bar.anchoredPosition = new Vector2(0f, Margin);
            FitChip();
            FitMessage();
        }

        private float Room() => Mathf.Max(1f, _panel.ScreenArea.SafeDp.width - 2f * Margin);

        /// The chip as wide as its badge and line need, at most <see cref="ChipMaxWidth"/> and the safe area.
        private void FitChip()
        {
            float max = Mathf.Min(ChipMaxWidth, Room());
            float badgeWidth = Mathf.Max(56f, _badgeText.preferredWidth + 16f);
            _badge.rectTransform.sizeDelta = new Vector2(badgeWidth, BadgeHeight);
            float lineLeft = ChipInset + badgeWidth + 8f;
            float lineWidth = string.IsNullOrEmpty(_line.text) ? 0f : Mathf.Max(0f, Mathf.Min(_line.preferredWidth + 2f, max - lineLeft - 12f));
            float width = lineWidth > 0f ? lineLeft + lineWidth + 12f : badgeWidth + 2f * ChipInset;
            ((RectTransform)Chip.transform).sizeDelta = new Vector2(Mathf.Min(max, width), ChipHeight);
            RectTransform lineRect = _line.rectTransform;
            lineRect.sizeDelta = new Vector2(Mathf.Max(0.01f, lineWidth), ChipHeight);
            lineRect.anchoredPosition = new Vector2(lineLeft, 0f);
        }

        /// The message as tall as its text at the full size, at most <see cref="MessageMaxLines"/> lines; a longer text gets
        /// smaller to fit (the text's best fit), then loses its end.
        private void FitMessage()
        {
            float width = Mathf.Min(MessageMaxWidth, Room());
            if (s_measure == null) s_measure = new TextGenerator();
            TextGenerationSettings settings = _messageText.GetGenerationSettings(new Vector2(width - 2f * MessagePadding, 0f));
            settings.resizeTextForBestFit = false;
            settings.fontSize = MessageTextSize;
            float scale = Mathf.Max(0.01f, _messageText.pixelsPerUnit);
            float height = s_measure.GetPreferredHeight(_messageText.text, settings) / scale;
            height = Mathf.Min(height, MessageMaxLines * MessageTextSize * 1.3f);
            Message.sizeDelta = new Vector2(width, Mathf.Ceil(height) + 8f + 4f);
        }

        private static TextGenerator s_measure;
    }
}
