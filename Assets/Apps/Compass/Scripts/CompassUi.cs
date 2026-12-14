using System;
using System.Collections.Generic;
using Companion.Core.Devices;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Compass's panel: core's <see cref="WorldPanel"/> with a status text, a row of actions and a list. Each screen of the
    /// app (home, aiming, picking a place, setting the position, history, photos) is a title, a body, an optional picture
    /// and a set of buttons, so the panel is rebuilt from a <see cref="Screen"/> rather than kept as separate panels. A
    /// ray, a tap and a click all press the buttons (core's world UI).
    /// </summary>
    public sealed class CompassUi
    {
        /// <summary>One screen of the panel.</summary>
        public sealed class Screen
        {
            public string Title;
            public string Body;
            public int ListColumns = 2;
            public readonly List<(string label, Action action)> List = new List<(string, Action)>();
            public readonly List<(string label, Action action)> Actions = new List<(string, Action)>();

            /// <summary>The list entries that are on (a filter's choices): drawn filled, with a check mark.</summary>
            public readonly HashSet<int> Checked = new HashSet<int>();

            /// <summary>A picture: beside the body as a thumbnail, or across the panel (<see cref="PictureLarge"/>).</summary>
            public Texture Picture;

            /// <summary>Room for a picture that is still loading (a frame with <see cref="Caption"/> in it).</summary>
            public bool PictureExpected;

            /// <summary>The picture fills the panel's width (the photo viewer) rather than sitting beside the body.</summary>
            public bool PictureLarge;

            /// <summary>A large picture's greatest height in mm when it is not <see cref="LargePictureMaxMm"/> (a QR code's is less).</summary>
            public float PictureMaxMm;

            /// <summary>A line under a large picture: where it is from and its licence.</summary>
            public string Caption;

            public bool HasPicture => Picture != null || PictureExpected;

            /// <summary>The icon before the title (the account page's, a place's category); none by default.</summary>
            public UiIcon TitleIcon = UiIcon.None;

            /// <summary>The title icon's colour (a place's category colour); the theme's accent when not set.</summary>
            public Color? TitleIconColour;

            /// <summary>
            /// List entries that stand for a place category, by index: each gets the category's tile (its icon on its colour,
            /// <see cref="PlaceStyle.AddTile"/>) at its right end, so the Categories filter is also the legend.
            /// </summary>
            public readonly Dictionary<int, string> ListCategories = new Dictionary<int, string>();

            /// <summary>
            /// A line in large type at the top of the content, above the body: what the person copies onto another device,
            /// such as a sign-in code read through a headset's lenses. None by default.
            /// </summary>
            public string Lead;
        }

        /// <summary>The panel's size with nothing that needs more room; a long list or body makes it taller, never narrower.</summary>
        public static readonly Vector2 PanelMm = new Vector2(560, 420);

        // The parts of a screen, in canvas units (mm, read from 1.1 m), stacked from the bottom: the actions, the list's
        // rows, the status, a large picture and its caption, and the body above them.
        private const float ActionsHeight = 46f;
        /// <summary>The status band's least height (three lines) and most (seven): it grows to fit its text.</summary>
        private const float StatusHeight = 62f;
        private const float MaxStatusHeight = 140f;
        private const float RowHeight = 38f;
        private const float RowGap = 6f;
        private const float ColumnGap = 8f;
        private const float PartGap = 8f;
        private const float MinBodyHeight = 96f;
        private const float MaxBodyHeight = 240f;

        /// <summary>At most this many actions share a row; more wrap onto a second row.</summary>
        public const int ActionsPerRow = 5;

        /// <summary>A thumbnail's side beside the body, and a large picture's greatest height.</summary>
        public const float ThumbnailMm = 150f;
        public const float LargePictureMaxMm = 300f;
        private const float CaptionHeight = 40f;

        /// <summary>
        /// The lead line's type: more than twice the body's 24, so a sign-in code reads at a glance from 1.1 m. It shrinks to
        /// as little as <see cref="LeadMinFontSize"/> to fit the panel's width, and its band is <see cref="LeadHeight"/> tall.
        /// </summary>
        public const int LeadFontSize = 56;
        public const int LeadMinFontSize = 28;
        private const float LeadHeight = 72f;

        /// <summary>The minimise button's side, at the title band's right end.</summary>
        public const float MinimiseMm = 56f;
        /// <summary>The Menu chip that stands in for the minimised panel (<see cref="MenuChip"/>).</summary>
        public static readonly Vector2 ChipMm = new Vector2(160, 48);
        /// <summary>A category tile's side on a list row.</summary>
        private const float RowTileMm = 28f;

        private readonly WorldPanel _panel;
        private readonly Button _minimise;
        private readonly MenuChip _chip;
        private bool _minimised;
        private readonly RectTransform _list;
        private readonly RectTransform _actions;
        private readonly Text _lead;
        private readonly Text _status;
        private readonly GameObject _reticle;
        private readonly Image _pictureFrame;
        private readonly RawImage _picture;
        private readonly Text _caption;
        private int _rows;
        private int _actionCount;
        private float _statusHeight = StatusHeight;
        private bool _pictureShown;
        private bool _pictureLarge;
        private float _pictureMaxMm = LargePictureMaxMm;

        public WorldPanel Panel => _panel;

        /// <summary>The list's buttons and the action row's, in order (tests press them and check where they are).</summary>
        public RectTransform List => _list;
        public RectTransform Actions => _actions;

        /// <summary>The picture on the screen and its caption (tests check what shows).</summary>
        public RawImage Picture => _picture;
        public Text Caption => _caption;

        /// <summary>The status line under the body.</summary>
        public Text Status => _status;

        /// <summary>The lead line above the body (<see cref="Screen.Lead"/>); inactive on a screen without one.</summary>
        public Text Lead => _lead;

        /// <summary>
        /// Counts the screens shown. Something that finishes loading after its screen was shown (a photo, a page of
        /// history) updates the panel only while this is still what it was then.
        /// </summary>
        public int ScreenVersion { get; private set; }

        /// <summary>The button at the title band's right end that minimises the panel.</summary>
        public Button MinimiseButton => _minimise;

        /// <summary>The Menu chip shown while the panel is minimised.</summary>
        public MenuChip Chip => _chip;

        /// <summary>Raised when the panel is minimised (true) or brought back (false).</summary>
        public event Action<bool> MinimisedChanged;

        /// <summary>
        /// True while the panel is put away: its contents hidden and a small Menu chip (<see cref="MenuChip"/>) where its
        /// lower edge was, so the horizon is clear. The minimise button in the title band sets it; the chip, the left menu
        /// button or palm-up pinch (<see cref="MenuToggle"/>) and pressing a place's card clear it. A screen shown meanwhile
        /// (a page that finished loading) waits behind the chip.
        /// </summary>
        public bool Minimised
        {
            get => _minimised;
            set
            {
                if (_minimised == value) return;
                _minimised = value;
                _panel.SetContentVisible(!value);
                _chip.gameObject.SetActive(value);
                MinimisedChanged?.Invoke(value);
            }
        }

        private CompassUi(WorldPanel panel, RectTransform list, RectTransform actions, Text lead, Text status, GameObject reticle,
            Image pictureFrame, RawImage picture, Text caption, Button minimise, MenuChip chip)
        {
            _panel = panel;
            _minimise = minimise;
            _chip = chip;
            _list = list;
            _actions = actions;
            _lead = lead;
            _status = status;
            _reticle = reticle;
            _pictureFrame = pictureFrame;
            _picture = picture;
            _caption = caption;
        }

        public static CompassUi Create(DisplayKind display, Camera viewer)
        {
            WorldPanel panel = WorldPanel.Create("Companion Compass", PanelMm, display, viewer);
            panel.distance = 1.1f;
            panel.drop = 0.25f;
            // A long title ("Sign in to Companion", "Aim at" a long name) gets smaller instead of losing its end.
            AccountPage.FitTitle(panel);
            // The body text holds the screen's message; the status line sits under it. LayOut places both.
            panel.Body.fontSize = 24;

            Text status = WorldUi.AddText(panel.Content, "Status", string.Empty, 17, panel.Theme.Body);

            // The lead line: large, bold and centred, in the title's colour (the lightest on the panel). Best fit shrinks a
            // long one rather than wrapping it onto a second line its band has no room for.
            Text lead = WorldUi.AddText(panel.Content, "Lead", string.Empty, LeadFontSize, panel.Theme.Title, TextAnchor.MiddleCenter, FontStyle.Bold);
            lead.resizeTextForBestFit = true;
            lead.resizeTextMinSize = LeadMinFontSize;
            lead.resizeTextMaxSize = LeadFontSize;
            lead.gameObject.SetActive(false);

            var list = new GameObject("List", typeof(RectTransform), typeof(GridLayoutGroup)).GetComponent<RectTransform>();
            list.SetParent(panel.Content, false);
            var grid = list.GetComponent<GridLayoutGroup>();
            grid.spacing = new Vector2(ColumnGap, RowGap);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;

            // The actions: one row of up to ActionsPerRow equal buttons across the content, wrapping onto a second row.
            var actions = new GameObject("Actions", typeof(RectTransform), typeof(GridLayoutGroup)).GetComponent<RectTransform>();
            actions.SetParent(panel.Content, false);
            var row = actions.GetComponent<GridLayoutGroup>();
            row.spacing = new Vector2(ColumnGap, ColumnGap);
            row.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            row.constraintCount = 1;
            row.cellSize = new Vector2(panel.Content.rect.width, ActionsHeight);

            // The picture: a dim frame (seen while it loads) with the image fitted inside it, and a caption line under it.
            Image frame = WorldUi.AddImage(panel.Content, "Picture Frame", new Color(panel.Theme.Frame.r, panel.Theme.Frame.g, panel.Theme.Frame.b, 0.25f));
            frame.raycastTarget = false;
            var pictureGo = new GameObject("Picture", typeof(RectTransform), typeof(RawImage));
            pictureGo.transform.SetParent(frame.transform, false);
            var picture = pictureGo.GetComponent<RawImage>();
            picture.raycastTarget = false;
            Text caption = WorldUi.AddText(panel.Content, "Caption", string.Empty, 17, panel.Theme.Body);
            frame.gameObject.SetActive(false);
            caption.gameObject.SetActive(false);

            // Minimise: a button at the title band's right end puts the panel away, leaving the Menu chip where its lower edge
            // was. The title stops short of the button.
            PanelStyle style = panel.Style;
            Button minimise = WorldUi.AddButton(panel.Fill.transform, "Minimise", string.Empty, panel.Theme, 22, UiIcon.Minimise,
                ButtonTone.Normal, 34f, 12f);
            var minimiseRect = (RectTransform)minimise.transform;
            minimiseRect.anchorMin = minimiseRect.anchorMax = new Vector2(1f, 1f);
            minimiseRect.pivot = new Vector2(1f, 0.5f);
            minimiseRect.sizeDelta = new Vector2(MinimiseMm, MinimiseMm);
            minimiseRect.anchoredPosition = new Vector2(-style.Padding, -(style.TitleInset + style.TitleBand - style.TitleGap) * 0.5f);
            RectTransform titleRect = panel.Title.rectTransform;
            titleRect.offsetMax = new Vector2(-(style.Padding + MinimiseMm + 12f), titleRect.offsetMax.y);
            MenuChip chip = MenuChip.Create(panel, viewer, ChipMm);

            // On a headset only the panel's buttons stop a ray: its frame, fill and title let a ray through to a label or pin
            // behind them. The panel stands in front of what the person looks at, and a ray from the hand to a pin straight
            // ahead crosses it; it hit the empty fill and pressed nothing (simulator, 2026-12-01). A phone's tap still stops
            // on the panel, which covers the labels behind it.
            if (display != DisplayKind.Screen)
            {
                foreach (Image image in panel.GetComponentsInChildren<Image>(true))
                {
                    if (image.GetComponentInParent<Selectable>(true) == null) image.raycastTarget = false;
                }
            }

            var ui = new CompassUi(panel, list, actions, lead, status, CreateReticle(viewer, panel.Theme), frame, picture, caption, minimise, chip);
            minimise.onClick.AddListener(() => ui.Minimised = true);
            chip.Button.onClick.AddListener(() => ui.Minimised = false);
            ui.LayOut();
            return ui;
        }

        /// <summary>Shows a screen: its title, body, picture, list and actions.</summary>
        public void Show(Screen screen)
        {
            ScreenVersion++;
            ShowScreenParts(true);
            _panel.SetTitleIcon(screen.TitleIcon);
            if (_panel.TitleIcon != null) _panel.TitleIcon.color = screen.TitleIconColour ?? _panel.Theme.Accent;
            _panel.Title.text = screen.Title;
            _panel.Body.text = screen.Body ?? string.Empty;
            _lead.text = screen.Lead ?? string.Empty;
            Fill(_list, screen.List, 18, screen.Checked, screen.ListCategories);
            Fill(_actions, screen.Actions, 22, null, null);
            int columns = Mathf.Max(1, screen.ListColumns);
            var grid = _list.GetComponent<GridLayoutGroup>();
            grid.constraintCount = columns;
            grid.cellSize = new Vector2((_panel.Content.rect.width - (columns - 1) * ColumnGap) / columns, RowHeight);
            _rows = (screen.List.Count + columns - 1) / columns;
            _actionCount = screen.Actions.Count;
            _pictureShown = screen.HasPicture;
            _pictureLarge = screen.PictureLarge;
            _pictureMaxMm = screen.PictureMaxMm > 0f ? screen.PictureMaxMm : LargePictureMaxMm;
            _picture.texture = screen.Picture;
            _picture.enabled = screen.Picture != null;
            _caption.text = screen.Caption ?? string.Empty;
            LayOut();
        }

        /// <summary>
        /// The picture arrived (or was evicted and came back) after its screen was shown: it goes in the frame the screen
        /// left for it, fitted to its shape.
        /// </summary>
        public void SetPicture(Texture picture)
        {
            _picture.texture = picture;
            _picture.enabled = picture != null;
            if (!_pictureShown) return;
            LayOut();
        }

        public void SetCaption(string text)
        {
            string value = text ?? string.Empty;
            if (_caption.text == value) return;
            _caption.text = value;
            LayOut();
        }

        /// <summary>Changes the lead line alone (a new sign-in code), leaving the buttons as they are.</summary>
        public void SetLead(string text)
        {
            string value = text ?? string.Empty;
            if (_lead.text == value) return;
            _lead.text = value;
            LayOut();
        }

        /// <summary>
        /// Stacks the screen's parts from the bottom (the actions, the list's rows, the status, a large picture with its
        /// caption, then the body above them, and the lead line at the top) and makes the panel tall enough for all of them,
        /// never shorter than <see cref="PanelMm"/>. Every row of the list gets its own room, so no place or move is ever
        /// drawn under the action row, where pressing it pressed the action on top (simulator test, 2026-12-01).
        /// </summary>
        private void LayOut()
        {
            float width = _panel.Content.rect.width;
            int columns = _actionCount <= ActionsPerRow ? Mathf.Max(1, _actionCount) : Mathf.CeilToInt(_actionCount / 2f);
            int actionRows = _actionCount == 0 ? 1 : Mathf.CeilToInt(_actionCount / (float)columns);
            var grid = _actions.GetComponent<GridLayoutGroup>();
            grid.constraintCount = columns;
            grid.cellSize = new Vector2((width - (columns - 1) * ColumnGap) / columns, ActionsHeight);
            float actionsHeight = actionRows * ActionsHeight + (actionRows - 1) * ColumnGap;

            float listHeight = _rows > 0 ? _rows * RowHeight + (_rows - 1) * RowGap : 0f;
            bool large = _pictureShown && _pictureLarge;
            bool thumbnail = _pictureShown && !_pictureLarge;
            Vector2 largeSize = large ? FitPicture(width, _pictureMaxMm) : Vector2.zero;
            float pictureBlock = large ? largeSize.y + PartGap + CaptionHeight + PartGap : 0f;

            // The body's width decides how tall its text is: narrower beside a thumbnail.
            float bodyInset = thumbnail ? ThumbnailMm + 12f : 0f;
            WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(bodyInset, 0f), Vector2.zero);
            float bodyText = Mathf.Clamp(_panel.Body.preferredHeight, MinBodyHeight, MaxBodyHeight);
            float body = thumbnail ? Mathf.Max(bodyText, ThumbnailMm) : bodyText;
            bool lead = _lead.text.Length > 0;
            float leadBlock = lead ? LeadHeight + PartGap : 0f;

            _statusHeight = StatusHeightFor(_status.text);
            float content = actionsHeight + PartGap + (listHeight > 0f ? listHeight + PartGap : 0f) + _statusHeight + PartGap + pictureBlock + body +
                            leadBlock;
            PanelStyle style = _panel.Style;
            float chrome = 2f * style.Frame + style.TitleBand + style.ContentBottom;
            SetHeight(Mathf.Max(PanelMm.y, Mathf.Ceil(content + chrome)));

            float y = 0f;
            Place(_actions, y, actionsHeight);
            y += actionsHeight + PartGap;
            Place(_list, y, listHeight);
            if (listHeight > 0f) y += listHeight + PartGap;
            Place(_status.rectTransform, y, _statusHeight);
            y += _statusHeight + PartGap;

            _pictureFrame.gameObject.SetActive(_pictureShown);
            _caption.gameObject.SetActive(large);
            if (large)
            {
                Place(_caption.rectTransform, y, CaptionHeight);
                y += CaptionHeight + PartGap;
                // The frame spans the content; the picture keeps its shape, centred in it.
                Place(_pictureFrame.rectTransform, y, largeSize.y);
                CentrePicture(largeSize);
                y += largeSize.y + PartGap;
            }
            // The lead line across the top of the content, and the body in the room between it and the parts under the body.
            _lead.gameObject.SetActive(lead);
            if (lead) WorldUi.Stretch(_lead.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, -LeadHeight), Vector2.zero);
            WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(bodyInset, y), new Vector2(0f, -leadBlock));
            if (thumbnail)
            {
                // A square at the top left of the body's room, the picture fitted inside it.
                RectTransform frame = _pictureFrame.rectTransform;
                frame.anchorMin = new Vector2(0f, 1f);
                frame.anchorMax = new Vector2(0f, 1f);
                frame.pivot = new Vector2(0f, 1f);
                frame.sizeDelta = new Vector2(ThumbnailMm, ThumbnailMm);
                frame.anchoredPosition = new Vector2(0f, -leadBlock);
                CentrePicture(FitInside(ThumbnailMm, ThumbnailMm));
            }
        }

        /// <summary>The picture's size inside a box <paramref name="width"/> wide and at most <paramref name="maxHeight"/> tall.</summary>
        private Vector2 FitPicture(float width, float maxHeight)
        {
            Texture t = _picture.texture;
            if (t == null || t.width <= 0 || t.height <= 0) return new Vector2(width, maxHeight * 0.6f);
            Vector2 size = FitInside(width, maxHeight);
            // The frame spans the content's width; its height is the picture's.
            return new Vector2(width, size.y);
        }

        private Vector2 FitInside(float boxWidth, float boxHeight)
        {
            Texture t = _picture.texture;
            if (t == null || t.width <= 0 || t.height <= 0) return new Vector2(boxWidth, boxHeight);
            float aspect = t.width / (float)t.height;
            float w = boxWidth, h = boxWidth / aspect;
            if (h > boxHeight)
            {
                h = boxHeight;
                w = boxHeight * aspect;
            }
            return new Vector2(w, h);
        }

        private void CentrePicture(Vector2 frameSize)
        {
            RectTransform rect = _picture.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            Texture t = _picture.texture;
            if (t == null || t.width <= 0 || t.height <= 0)
            {
                rect.sizeDelta = Vector2.zero;
                return;
            }
            float aspect = t.width / (float)t.height;
            float w = frameSize.x, h = frameSize.x / aspect;
            if (h > frameSize.y)
            {
                h = frameSize.y;
                w = frameSize.y * aspect;
            }
            rect.sizeDelta = new Vector2(w, h);
        }

        private void SetHeight(float height)
        {
            var card = (RectTransform)_panel.Canvas.transform;
            if (Mathf.Abs(card.sizeDelta.y - height) > 0.5f) card.sizeDelta = new Vector2(PanelMm.x, height);
        }

        /// <summary>A band across the content, <paramref name="height"/> tall, its bottom <paramref name="bottom"/> above the content's.</summary>
        private static void Place(RectTransform rect, float bottom, float height) =>
            WorldUi.Stretch(rect, Vector2.zero, new Vector2(1f, 0f), new Vector2(0f, bottom), new Vector2(0f, bottom + height));

        /// <summary>The screen's own body, status, picture, list and actions: shown with each screen.</summary>
        private void ShowScreenParts(bool visible)
        {
            _panel.Body.gameObject.SetActive(visible);
            _status.gameObject.SetActive(visible);
            _list.gameObject.SetActive(visible);
            _actions.gameObject.SetActive(visible);
            if (!visible)
            {
                _pictureFrame.gameObject.SetActive(false);
                _caption.gameObject.SetActive(false);
                _lead.gameObject.SetActive(false);
            }
        }

        /// <summary>
        /// Sets the status line. Its band grows to fit the text, so the last line, the sources' credit, always shows: a
        /// fixed three-line band cut the credit off whenever a source failed (simulator, 2026-12-01: 133 of 346 characters
        /// drawn). The panel is laid out again only when the band's height changes.
        /// </summary>
        public void SetStatus(string text)
        {
            string value = text ?? string.Empty;
            if (_status.text == value) return;
            _status.text = value;
            if (!Mathf.Approximately(StatusHeightFor(value), _statusHeight)) LayOut();
        }

        /// <summary>How tall the status band must be for this text at the content's width.</summary>
        private float StatusHeightFor(string text)
        {
            if (string.IsNullOrEmpty(text)) return StatusHeight;
            var settings = _status.GetGenerationSettings(new Vector2(_panel.Content.rect.width, 0f));
            float needed = _status.cachedTextGeneratorForLayout.GetPreferredHeight(text, settings) / Mathf.Max(0.0001f, _status.pixelsPerUnit);
            // Whole lines only, so a status that changes by a few characters does not move the panel.
            float line = Mathf.Max(1f, _status.fontSize * _status.lineSpacing * 1.15f);
            return Mathf.Clamp(Mathf.Ceil(needed / line) * line + 2f, StatusHeight, MaxStatusHeight);
        }

        /// <summary>Changes the body text alone, leaving the buttons as they are (the panel grows if the text needs it).</summary>
        public void SetBody(string text)
        {
            string value = text ?? string.Empty;
            if (_panel.Body.text == value) return;
            _panel.Body.text = value;
            LayOut();
        }

        /// <summary>The ring in the middle of the view that the user lines a target up in.</summary>
        public bool ReticleVisible
        {
            set => _reticle.SetActive(value);
        }

        /// <summary>The ring's canvas (tests check that it shows and that it is drawn over the panel).</summary>
        public Canvas Reticle => _reticle.GetComponent<Canvas>();

        /// <summary>
        /// The ring's order among the world canvases: after the panel and the place labels, so neither hides it. On a
        /// phone the card covers the middle of the view, where the ring is, and it hid the ring (phone emulator, 2026-12-01).
        /// UI writes no depth, so the later canvas shows on top although the ring is farther away.
        /// </summary>
        public const int ReticleSortingOrder = 50;

        private void Fill(RectTransform parent, List<(string label, Action action)> buttons, int fontSize, HashSet<int> on,
            Dictionary<int, string> categories)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                // Out of the layout at once (Destroy waits for the frame's end), so the new buttons take the first cells.
                GameObject old = parent.GetChild(i).gameObject;
                old.SetActive(false);
                UnityEngine.Object.Destroy(old);
            }
            for (int i = 0; i < buttons.Count; i++)
            {
                var (label, action) = buttons[i];
                bool isOn = on != null && on.Contains(i);
                Button button = isOn
                    ? WorldUi.AddButton(parent, label, label, _panel.Theme, fontSize, UiIcon.Check, ButtonTone.Primary)
                    : WorldUi.AddButton(parent, label, label, _panel.Theme, fontSize);
                Action captured = action;
                button.onClick.AddListener(() => captured?.Invoke());
                if (categories != null && categories.TryGetValue(i, out string category))
                {
                    // The category's tile at the row's right end, inside its rounded corner.
                    RectTransform tile = PlaceStyle.AddTile(button.transform, category, RowTileMm).rectTransform;
                    tile.anchorMin = tile.anchorMax = tile.pivot = new Vector2(1f, 0.5f);
                    tile.anchoredPosition = new Vector2(-(RowHeight - RowTileMm) * 0.5f, 0f);
                }
            }
        }

        private static GameObject CreateReticle(Camera viewer, UiTheme theme)
        {
            Canvas canvas = WorldUi.CreateCanvas("Aiming ring", new Vector2(70, 70), viewer, viewer != null ? viewer.transform : null);
            canvas.sortingOrder = ReticleSortingOrder;
            canvas.transform.localPosition = new Vector3(0, 0, 2f);
            canvas.transform.localRotation = Quaternion.identity;
            // 70 mm at 2 m: about 2 degrees across, the size of an aim worth taking.
            canvas.transform.localScale = Vector3.one * WorldUi.MetresPerUnit;
            foreach (var (min, max) in new[]
                     {
                         (new Vector2(0.47f, 0.0f), new Vector2(0.53f, 0.3f)), (new Vector2(0.47f, 0.7f), new Vector2(0.53f, 1.0f)),
                         (new Vector2(0.0f, 0.47f), new Vector2(0.3f, 0.53f)), (new Vector2(0.7f, 0.47f), new Vector2(1.0f, 0.53f)),
                     })
            {
                Image bar = WorldUi.AddImage(canvas.transform, "Bar", theme.Accent);
                WorldUi.Stretch(bar.rectTransform, min, max, Vector2.zero, Vector2.zero);
                bar.raycastTarget = false;
            }
            canvas.gameObject.SetActive(false);
            return canvas.gameObject;
        }
    }
}
