using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Avatar
{
    /// <summary>
    /// The avatar's main screen on a phone or tablet: the status line in a small card at the top; at the bottom the
    /// transcript, the typed question and a bar with Hold to talk, Settings and Recenter. Nothing covers the middle of the
    /// screen, where the avatar stands. Held sideways, the transcript moves to a column on the left and the controls keep
    /// to the lower right. Every size is in dp, inside the screen's safe area. (Phones used to show the headsets' world
    /// card, wider than an upright phone's screen and in front of the avatar.)
    /// </summary>
    internal sealed class AvatarPhoneDock
    {
        /// <summary>Space between the dock's parts and from the edges of the safe area.</summary>
        public const float Margin = 8f;
        public const float BarHeight = 64f;
        private const float BarPadding = 6f;
        private const float BarGap = 6f;
        private const int BarColumns = 4;
        private const int BarLabelSize = 12;
        private const float BarIconSize = 24f;
        /// <summary>The bar, the field and the cards are at most this wide, so they stay within a thumb's reach on a tablet.</summary>
        public const float MaxWidth = 480f;
        public const float FieldHeight = 48f;
        private const int FieldTextSize = 15;
        private const int StatusTextSize = 14;
        private const int StatusMaxLines = 3;
        private const int TranscriptTextSize = 14;
        /// <summary>Upright, the transcript takes at most this share of the safe area's height; a longer one scrolls.</summary>
        public const float TranscriptMaxShare = 0.22f;
        /// <summary>Sideways, the transcript's column: this share of the width, within these bounds.</summary>
        private const float SideShare = 0.3f, SideMinWidth = 160f, SideMaxWidth = 300f;
        private const float CardPadding = 10f;

        private readonly WorldPanel _panel;
        private RectTransform _statusCard;
        private ScrollRect _transcriptCard;

        /// <summary>Everything the dock shows, under the screen's safe area.</summary>
        public RectTransform Root { get; private set; }
        public RectTransform Bar { get; private set; }
        public RectTransform StatusCard => _statusCard;
        public RectTransform TranscriptCard => (RectTransform)_transcriptCard.transform;
        public Text Status { get; private set; }
        public Text Transcript { get; private set; }
        public InputField Typed { get; private set; }
        public Button Talk { get; private set; }
        public Button Settings { get; private set; }
        public Button Recenter { get; private set; }
        public bool Visible => Root.gameObject.activeSelf;

        private AvatarPhoneDock(WorldPanel panel)
        {
            _panel = panel;
        }

        public static AvatarPhoneDock Create(WorldPanel panel)
        {
            var dock = new AvatarPhoneDock(panel);
            dock.Build();
            panel.ScreenArea.Changed += dock.Fit;
            dock.Fit();
            return dock;
        }

        private void Build()
        {
            UiTheme theme = _panel.Theme;
            var root = new GameObject("Dock", typeof(RectTransform));
            root.transform.SetParent(_panel.SafeArea, false);
            Root = (RectTransform)root.transform;
            WorldUi.Stretch(Root, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            // The fills: the panel's dark card, a little lighter, so what is behind shows faintly through.
            var fill = new Color(theme.Panel.r, theme.Panel.g, theme.Panel.b, 0.86f);

            Image status = WorldUi.AddImage(Root, "StatusCard", fill);
            WorldUi.MakeRounded(status, 12f);
            status.raycastTarget = false;
            _statusCard = status.rectTransform;
            Status = WorldUi.AddText(status.transform, "Status", string.Empty, StatusTextSize, theme.Title, TextAnchor.MiddleCenter, FontStyle.Bold);
            WorldUi.Stretch(Status.rectTransform, Vector2.zero, Vector2.one, new Vector2(CardPadding, 4f), new Vector2(-CardPadding, -4f));
            Status.resizeTextForBestFit = true;
            Status.resizeTextMinSize = StatusTextSize - 2;
            Status.resizeTextMaxSize = StatusTextSize;

            _transcriptCard = AvatarScreenUi.AddScroll(Root, "TranscriptCard", fill);
            WorldUi.MakeRounded(_transcriptCard.GetComponent<Image>(), 12f);
            Transcript = WorldUi.AddText(_transcriptCard.content, "Transcript", string.Empty, TranscriptTextSize, theme.Body);
            Transcript.verticalOverflow = VerticalWrapMode.Overflow;
            WorldUi.Stretch(Transcript.rectTransform, Vector2.zero, Vector2.one, new Vector2(CardPadding, CardPadding), new Vector2(-CardPadding, -CardPadding));
            _transcriptCard.gameObject.SetActive(false);

            Typed = AvatarApp.AddInputField(Root, "Ask", "Type a question", theme, FieldTextSize);

            Image bar = WorldUi.AddImage(Root, "Bar", fill);
            WorldUi.MakeRounded(bar, 18f);
            Bar = bar.rectTransform;
            var buttons = new GameObject("Buttons", typeof(RectTransform));
            buttons.transform.SetParent(Bar, false);
            var row = (RectTransform)buttons.transform;
            WorldUi.Stretch(row, Vector2.zero, Vector2.one, new Vector2(BarPadding, BarPadding), new Vector2(-BarPadding, -BarPadding));
            // Talking is the main action: its button takes two of the four columns.
            Talk = AddButton(row, "Talk", "Hold to talk", UiIcon.Record, ButtonTone.Primary, 0, 2);
            Settings = AddButton(row, "Settings", "Settings", UiIcon.Settings, ButtonTone.Normal, 2, 1);
            Recenter = AddButton(row, "Recenter", "Recenter", UiIcon.Reset, ButtonTone.Normal, 3, 1);
        }

        /// <summary>A button in the bar, from <paramref name="column"/> over <paramref name="span"/> columns, its icon above its label.</summary>
        private Button AddButton(RectTransform row, string name, string text, UiIcon icon, ButtonTone tone, int column, int span)
        {
            Button button = WorldUi.AddButton(row, name, text, _panel.Theme, BarLabelSize, icon, tone, BarIconSize, 12f);
            float from = (float)column / BarColumns, to = (float)(column + span) / BarColumns;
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

        public void SetStatus(string text)
        {
            text = text ?? string.Empty;
            if (Status.text == text) return;
            Status.text = text;
            Fit();
        }

        /// <summary>Shows the transcript (hidden while empty); a new one reads from its start.</summary>
        public void SetTranscript(string text)
        {
            text = (text ?? string.Empty).TrimEnd();
            if (Transcript.text == text) return;
            Transcript.text = text;
            _transcriptCard.content.anchoredPosition = Vector2.zero;
            Fit();
        }

        /// <summary>The cards, the field and the bar for the safe area: again whenever the screen turns or a text changes.</summary>
        public void Fit()
        {
            ScreenArea area = _panel.ScreenArea;
            float width = Mathf.Max(1f, area.SafeDp.width - 2f * Margin);
            float height = Mathf.Max(1f, area.SafeDp.height - 2f * Margin);
            bool sideways = area.SafeDp.width > area.SafeDp.height;
            float side = sideways ? Mathf.Clamp(width * SideShare, SideMinWidth, SideMaxWidth) : 0f;
            float room = sideways ? Mathf.Max(1f, width - side - Margin) : width;
            float column = Mathf.Min(MaxWidth, room);
            // Sideways, the controls are centred in the room right of the transcript's column.
            float centre = sideways ? (side + Margin) * 0.5f : 0f;

            var bottom = new Vector2(0.5f, 0f);
            AvatarScreenUi.Place(Bar, bottom, centre, Margin, column, BarHeight);
            AvatarScreenUi.Place((RectTransform)Typed.transform, bottom, centre, Margin * 2f + BarHeight, column, FieldHeight);

            float lines = StatusTextSize * 1.3f * StatusMaxLines;
            float statusHeight = Mathf.Min(AvatarScreenUi.TextHeight(Status, column - 2f * CardPadding), lines) + 12f;
            AvatarScreenUi.Place(_statusCard, new Vector2(0.5f, 1f), centre, -Margin, column, Mathf.Ceil(statusHeight));

            bool shown = !string.IsNullOrEmpty(Transcript.text);
            _transcriptCard.gameObject.SetActive(shown);
            if (!shown) return;
            float cardWidth = sideways ? side : column;
            float full = Mathf.Ceil(AvatarScreenUi.TextHeight(Transcript, cardWidth - 2f * CardPadding)) + 2f * CardPadding;
            float most = sideways ? height : area.SafeDp.height * TranscriptMaxShare;
            var card = (RectTransform)_transcriptCard.transform;
            if (sideways) AvatarScreenUi.Place(card, Vector2.zero, Margin, Margin, cardWidth, Mathf.Floor(Mathf.Min(full, most)));
            else AvatarScreenUi.Place(card, bottom, 0f, Margin * 3f + BarHeight + FieldHeight, cardWidth, Mathf.Floor(Mathf.Min(full, most)));
            _transcriptCard.content.sizeDelta = new Vector2(0f, full);
        }
    }
}
