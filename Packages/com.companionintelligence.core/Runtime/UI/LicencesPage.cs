using System;
using System.Collections.Generic;
using System.Text;
using Companion.Core.Settings;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Core.UI
{
    /// <summary>
    /// "Licences": the notices of the code and content by others in this app (<see cref="ThirdPartyNotices"/>), one long text
    /// that a finger, a held pinch or trigger, or a mouse wheel scrolls, with Back under it. Like <see cref="AccountPage"/> it
    /// is built into a panel's content area, and the host shows its title and closes it.
    /// </summary>
    public sealed class LicencesPage : MonoBehaviour
    {
        public const string Title = "Licences";
        public const string BackName = "LicencesBack";
        internal const string NoFile = "The licence texts were not found in this app. The project lists them in THIRD_PARTY_NOTICES.md.";

        /// <summary>A Text can draw some 16,000 letters, and only the pieces in view are drawn: a licence is split at its empty lines.</summary>
        private const int PieceLength = 1500;

        public Button BackButton { get; private set; }
        public ScrollRect Scroll { get; private set; }

        /// <summary>True while the page is shown.</summary>
        public bool Visible => gameObject.activeSelf;

        /// <summary>Back was pressed: the host closes the page.</summary>
        public event Action Closed;

        private UiTheme _theme;
        private AccountPage.Metrics _metrics;
        private bool _filled;

        /// <summary>Builds the page under <paramref name="parent"/> (a panel's content), hidden until <see cref="Open"/>.</summary>
        public static LicencesPage Create(RectTransform parent, UiTheme theme, AccountPage.Metrics metrics)
        {
            if (parent == null) throw new ArgumentNullException(nameof(parent));
            var go = new GameObject("Licences Page", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var page = go.AddComponent<LicencesPage>();
            page.Build(theme, metrics);
            go.SetActive(false);
            return page;
        }

        private void Build(UiTheme theme, AccountPage.Metrics metrics)
        {
            var root = (RectTransform)transform;
            WorldUi.Stretch(root, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _theme = theme;
            _metrics = metrics;

            Image view = WorldUi.AddImage(root, "Text", Color.clear);
            WorldUi.Stretch(view.rectTransform, Vector2.zero, Vector2.one, new Vector2(0f, metrics.ButtonHeight + metrics.Gap), Vector2.zero);
            view.gameObject.AddComponent<RectMask2D>();
            var text = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            text.transform.SetParent(view.transform, false);
            var content = (RectTransform)text.transform;
            content.pivot = new Vector2(0.5f, 1f);
            WorldUi.Stretch(content, new Vector2(0f, 1f), Vector2.one, Vector2.zero, Vector2.zero);
            var column = text.GetComponent<VerticalLayoutGroup>();
            column.childControlWidth = column.childControlHeight = column.childForceExpandWidth = true;
            column.childForceExpandHeight = false;
            column.spacing = metrics.BodySize;
            text.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            Scroll = view.gameObject.AddComponent<ScrollRect>();
            Scroll.viewport = view.rectTransform;
            Scroll.content = content;
            Scroll.horizontal = false;
            Scroll.movementType = ScrollRect.MovementType.Clamped;
            Scroll.scrollSensitivity = metrics.BodySize * 3f;

            BackButton = WorldUi.AddButton(root, BackName, "Back", theme, metrics.ButtonFont, UiIcon.Back, ButtonTone.Normal, metrics.IconSize, metrics.Corner);
            WorldUi.Stretch((RectTransform)BackButton.transform, Vector2.zero, new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, metrics.ButtonHeight));
            BackButton.GetComponent<IconButton>().Layout();
            BackButton.onClick.AddListener(() => Closed?.Invoke());
        }

        /// <summary>Shows the page from the top of its text.</summary>
        public void Open()
        {
            SetVisible(true);
            Scroll.StopMovement();
            Scroll.content.anchoredPosition = Vector2.zero;
            if (!_filled) StartCoroutine(ThirdPartyNotices.Load(Fill));
        }

        public void SetVisible(bool visible)
        {
            if (gameObject.activeSelf != visible) gameObject.SetActive(visible);
        }

        private void Fill(IReadOnlyList<KeyValuePair<string, string>> notices)
        {
            if (_filled) return;
            _filled = true;
            if (notices.Count == 0) AddText(NoFile, _theme.Body, FontStyle.Normal);
            foreach (KeyValuePair<string, string> notice in notices)
            {
                AddText(notice.Key, _theme.Title, FontStyle.Bold);
                foreach (string piece in Pieces(notice.Value)) AddText(piece, _theme.Body, FontStyle.Normal);
            }
        }

        private void AddText(string value, Color color, FontStyle style)
        {
            Text text = WorldUi.AddText(Scroll.content, "Piece", value, _metrics.BodySize, color, TextAnchor.UpperLeft, style);
            text.verticalOverflow = VerticalWrapMode.Overflow;
        }

        /// <summary>
        /// The text in pieces of about <see cref="PieceLength"/>, split between paragraphs. The licences' own line ends are for
        /// a page wider than most panels, so the lines of a paragraph are joined and wrap where the panel ends.
        /// </summary>
        internal static List<string> Pieces(string text)
        {
            var pieces = new List<string>();
            var piece = new StringBuilder();
            foreach (string paragraph in text.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (piece.Length > 0 && piece.Length + paragraph.Length > PieceLength)
                {
                    pieces.Add(piece.ToString());
                    piece.Clear();
                }
                if (piece.Length > 0) piece.Append("\n\n");
                piece.Append(Joined(paragraph));
            }
            if (piece.Length > 0) pieces.Add(piece.ToString());
            return pieces;
        }

        private static string Joined(string paragraph)
        {
            var joined = new StringBuilder();
            foreach (string line in paragraph.Split('\n'))
            {
                string words = line.Trim();
                if (words.Trim('-', '=').Length == 0) continue; // a line drawn across the page
                // A new copyright line, list entry or address keeps its own line.
                bool own = words.StartsWith("Copyright", StringComparison.OrdinalIgnoreCase) || words.StartsWith("- ", StringComparison.Ordinal) ||
                           words.StartsWith("http", StringComparison.Ordinal);
                if (joined.Length > 0) joined.Append(own ? '\n' : ' ');
                joined.Append(words);
            }
            return joined.ToString();
        }
    }
}
