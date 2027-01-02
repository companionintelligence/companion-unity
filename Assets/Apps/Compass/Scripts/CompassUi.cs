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
            // The headset home uses the list area for a full-width next step.
            public bool Home;
            public string Primary;
            public int ListColumns = 2;
            public int ActionColumns;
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
        private const float MaxHeadsetStatusHeight = 200f;
        private const float RowHeight = 38f;
        private const float RowGap = 6f;
        private const float ColumnGap = 8f;
        private const float PartGap = 8f;
        private const float MinBodyHeight = 96f;
        private const float MaxBodyHeight = 300f;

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
        private bool _home;
        private int _rows;
        private BearingDial _dial;
        private Text _degrees;
        private int _lastDegrees = -2;
        private float _rowHeight = RowHeight;

        public bool Headset { get; private set; }

        /// <summary>The panel is fitted to a phone's or tablet's screen (<see cref="FitScreen"/>).</summary>
        public bool OnPhone { get; private set; }
        // Half the view's width and height at one metre, while the phone is held sideways; zero when upright.
        private Vector2 _sideways;
        private const float PhoneDistance = 1.1f, PhoneDrop = 0.25f, SidewaysFill = 0.86f;

        /// <summary>
        /// Keeps the card readable on a phone however it is held, each frame. Upright, the card is as wide as the screen, so
        /// it comes back to the middle once a turn has moved it by about a fifth of the view: the headset's 35 degrees left
        /// it out of sight.
        /// Sideways the same card took a fifth of the screen, so it is drawn larger, most of the screen's height. The view
        /// is so low then that the card also goes up and down with the phone's tilt. While the system keyboard covers the lower part of an upright screen, the card stands above it.
        /// </summary>
        public void FitScreen(Camera viewer, bool typing)
        {
            Matrix4x4 view = viewer.projectionMatrix;
            if (!(view.m00 > 0f) || !(view.m11 > 0f)) return;
            float halfWidth = 1f / view.m00, halfHeight = 1f / view.m11;
            bool sideways = halfWidth > halfHeight;
            _panel.followAngle = Mathf.Clamp(Mathf.Atan(halfWidth) * Mathf.Rad2Deg * 0.4f, 6f, 35f);
            Vector3 ahead = viewer.transform.forward;
            float tilt = Mathf.Clamp(-ahead.y / Mathf.Max(0.01f, new Vector2(ahead.x, ahead.z).magnitude), -1f, 1f);
            float drop = sideways ? PhoneDistance * tilt : typing ? -PhoneDrop : PhoneDrop;
            // Sideways a small tilt leaves the card where it is, as there is this much room above and below it.
            float room = sideways ? PhoneDistance * halfHeight * (1f - SidewaysFill) * 0.8f : 1e-3f;
            Vector2 half = sideways ? new Vector2(halfWidth, halfHeight) : Vector2.zero;
            if (OnPhone && Mathf.Abs(_panel.drop - drop) <= room && (half - _sideways).sqrMagnitude < 2.5e-3f) return;
            OnPhone = _chip.OnPhone = true;
            _chip.GuidingOffset = new Vector3(0f, sideways ? -.18f : -.27f, 1f);
            _sideways = half;
            _panel.drop = drop;
            ScaleToScreen(((RectTransform)_panel.Canvas.transform).sizeDelta.y);
            _panel.PlaceInFront();
        }

        private void ScaleToScreen(float height)
        {
            if (!OnPhone) return;
            float scale = WorldUi.MetresPerUnit;
            if (_sideways != Vector2.zero)
            {
                float fit = Mathf.Min(2f * PhoneDistance * _sideways.y * SidewaysFill / height, 2f * PhoneDistance * _sideways.x * 0.9f / PanelMm.x);
                scale = Mathf.Clamp(fit, WorldUi.MetresPerUnit * 0.6f, WorldUi.MetresPerUnit * 3f);
            }
            _panel.Canvas.transform.localScale = Vector3.one * scale;
            _chip.transform.localScale = Vector3.one * Mathf.Max(scale, WorldUi.MetresPerUnit);
        }
        private bool _optical;
        private const float HeadsetWidth = 1024f;
        private const float HeadsetDistance = 1.6f;
        private const float HeadsetGap = 16f;
        private static readonly PanelStyle HeadsetStyle = new PanelStyle(3, 38, 130, 22, 20, 24, 54, 34,
            2f, cornerRadius: 46, titleIcon: 64, readingDistance: HeadsetDistance);
        private float Gap => Headset ? HeadsetGap : ColumnGap;
        private float SectionGap => Headset ? 20f : PartGap;

        public void SetBearing(double? degrees)
        {
            if (_dial == null || !_home) return;
            int angle = degrees.HasValue ? Mathf.RoundToInt(Mathf.Repeat((float)degrees.Value, 360)) % 360 : -1;
            if (_lastDegrees == angle) return;
            _lastDegrees = angle;
            _dial.PointNorth(angle);
            _degrees.text = angle < 0 ? "" : angle.ToString("000") + "°";
        }
        private bool _keyboard;
        private int _actionCount;
        private int _actionColumns;
        private float _statusHeight = StatusHeight;
        private bool _pictureShown;
        private bool _pictureLarge;
        private float _pictureMaxMm = LargePictureMaxMm;
        private LicencesPage _licences;
        private Action _licencesBack;
        private Action _back;

        /// <summary>What the page's own Back (or Cancel) button does; null on a page that has neither.</summary>
        public Action Back => _licences != null && _licences.Visible ? _licencesBack : _back;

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

        /// <summary>The licences (<see cref="ShowLicences"/>); null until they are first shown.</summary>
        internal LicencesPage Licences => _licences;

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

        public static CompassUi Create(DisplayKind display, Camera viewer, bool headset = false)
        {
            WorldPanel panel = headset
                ? WorldPanel.Create("Companion Compass", new Vector2(HeadsetWidth, 640), display, viewer, HeadsetStyle)
                : WorldPanel.Create("Companion Compass", PanelMm, display, viewer);
            // The canvas takes its scaler's scale at the end of the frame. The first screen is laid out before that, and its text,
            // measured at another scale, could lose its last line.
            panel.Canvas.scaleFactor = panel.Canvas.GetComponent<CanvasScaler>().dynamicPixelsPerUnit;
            panel.distance = headset ? HeadsetDistance : PhoneDistance;
            panel.drop = headset ? 0.52f : PhoneDrop;
            // A level optical view can lose the controls below the lower edge of the display.
            if (headset && display == DisplayKind.OpticalSeeThrough) panel.drop = 0f;
            // A long title ("Sign in to Companion", "Aim at" a long name) gets smaller instead of losing its end.
            AccountPage.FitTitle(panel);
            // The body text holds the screen's message; the status line sits under it. LayOut places both.
            panel.Body.fontSize = headset ? 34 : 24;
            if (headset)
            {
                // The frame fills the area behind the card. A translucent fill lets the
                // bright additive frame wash out the text on optical headsets.
                panel.Fill.color = UiTheme.Hex(0x081e28, 0.98f);
                if (display != DisplayKind.OpticalSeeThrough)
                    panel.Canvas.transform.Find("Frame").GetComponent<Image>().color = UiTheme.Hex(0x3b676b, .95f);
                panel.Title.color = UiTheme.Hex(0xf1faf6);
                panel.Title.resizeTextMaxSize = 54;
                panel.Title.resizeTextMinSize = 34;
                panel.Body.color = UiTheme.Hex(0xc6dfda);
            }

            Text status = WorldUi.AddText(panel.Content, "Status", string.Empty, 17, panel.Theme.Body);

            // The lead line: large, bold and centred, in the title's colour (the lightest on the panel). Best fit shrinks a
            // long one rather than wrapping it onto a second line its band has no room for.
            if (headset)
            {
                status.alignment = TextAnchor.MiddleCenter;
                status.fontSize = 24;
                status.color = UiTheme.Hex(0xb1d0ca);
            }
            Text lead = WorldUi.AddText(panel.Content, "Lead", string.Empty, LeadFontSize, panel.Theme.Title, TextAnchor.MiddleCenter, FontStyle.Bold);
            lead.resizeTextForBestFit = true;
            lead.resizeTextMinSize = LeadMinFontSize;
            lead.resizeTextMaxSize = headset ? 78 : LeadFontSize;
            lead.fontSize = lead.resizeTextMaxSize;
            lead.gameObject.SetActive(false);

            var list = new GameObject("List", typeof(RectTransform), typeof(GridLayoutGroup)).GetComponent<RectTransform>();
            list.SetParent(panel.Content, false);
            var grid = list.GetComponent<GridLayoutGroup>();
            grid.spacing = headset ? Vector2.one * HeadsetGap : new Vector2(ColumnGap, RowGap);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;

            // The actions: one row of up to ActionsPerRow equal buttons across the content, wrapping onto a second row.
            var actions = new GameObject("Actions", typeof(RectTransform), typeof(GridLayoutGroup)).GetComponent<RectTransform>();
            actions.SetParent(panel.Content, false);
            var row = actions.GetComponent<GridLayoutGroup>();
            row.spacing = Vector2.one * (headset ? HeadsetGap : ColumnGap);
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
                ButtonTone.Normal, headset ? 48 : 34f, headset ? 43 : 12f);
            var minimiseRect = (RectTransform)minimise.transform;
            minimiseRect.anchorMin = minimiseRect.anchorMax = new Vector2(1f, 1f);
            // Keep the tracked aim point at the centre of the hit area.
            minimiseRect.pivot = new Vector2(0.5f, 0.5f);
            minimiseRect.sizeDelta = Vector2.one * (headset ? 86 : MinimiseMm);
            minimiseRect.anchoredPosition = new Vector2(-style.Padding - minimiseRect.sizeDelta.x * 0.5f, -(style.TitleInset + style.TitleBand - style.TitleGap) * 0.5f);
            RectTransform titleRect = panel.Title.rectTransform;
            titleRect.offsetMax = new Vector2(-(style.Padding + minimiseRect.sizeDelta.x + 12f), titleRect.offsetMax.y);
            MenuChip chip = MenuChip.Create(panel, viewer, headset ? new Vector2(272, 92) : ChipMm, headset);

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

            var ui = new CompassUi(panel, list, actions, lead, status, CreateReticle(viewer, panel.Theme, headset), frame, picture, caption, minimise, chip);
            ui.Headset = headset;
            ui._optical = headset && display == DisplayKind.OpticalSeeThrough;
            if (headset)
            {
                ui._dial = BearingDial.Create(panel.TitleIcon.rectTransform);
                ui._degrees = WorldUi.AddText(panel.Fill.transform, "Heading", "", 38, UiTheme.Hex(0x7cddd3),
                    TextAnchor.MiddleRight, FontStyle.Bold);
                WorldUi.Stretch(ui._degrees.rectTransform, Vector2.one, Vector2.one,
                    new Vector2(-292, -110), new Vector2(-152, -22));
                minimise.colors = WorldUi.Colors(UiTheme.Hex(0x27434a));
                caption.fontSize = 28;
                panel.PlaceInFront();
            }
            minimise.onClick.AddListener(() => ui.Minimised = true);
            chip.Button.onClick.AddListener(() => ui.Minimised = false);
            ui.LayOut();
            return ui;
        }

        /// <summary>Shows a screen: its title, body, picture, list and actions.</summary>
        public void Show(Screen screen)
        {
            ScreenVersion++;
            if (_licences != null) _licences.SetVisible(false);
            ShowScreenParts(true);
            _home = Headset && screen.Home;
            if (Headset) _chip.ShowShortcuts(_home && !_chip.Guiding);
            _panel.SetTitleIcon(_home ? UiIcon.Pin : screen.TitleIcon);
            if (_dial != null)
            {
                _dial.gameObject.SetActive(_home);
                if (_home) _panel.TitleIcon.enabled = false;
                _panel.Title.rectTransform.offsetMax = new Vector2(-(_panel.Style.Padding + 98 + (_home ? 145 : 0)),
                    _panel.Title.rectTransform.offsetMax.y);
                _degrees.gameObject.SetActive(_home);
            }
            if (_panel.TitleIcon != null) _panel.TitleIcon.color = screen.TitleIconColour ?? _panel.Theme.Accent;
            _panel.Title.text = screen.Title;
            _panel.Body.text = screen.Body ?? string.Empty;
            _lead.text = screen.Lead ?? string.Empty;
            _rowHeight = !Headset ? RowHeight : _home ? 108f : screen.ListColumns >= 6 ? 76f : 86f;
            Fill(_list, screen.List, Headset ? (_home ? 40 : 32) : 18, screen.Checked, screen.ListCategories, screen.Primary);
            Fill(_actions, screen.Actions, Headset ? 33 : 22, null, null, screen.Primary);
            int columns = Mathf.Max(1, screen.ListColumns);
            var grid = _list.GetComponent<GridLayoutGroup>();
            grid.constraintCount = columns;
            grid.cellSize = new Vector2((_panel.Content.rect.width - (columns - 1) * Gap) / columns, _rowHeight);
            _rows = (screen.List.Count + columns - 1) / columns;
            _back = screen.Actions.Find(a => a.label == "Back").action ?? screen.Actions.Find(a => a.label == "Cancel").action;
            _keyboard = Headset && screen.ListColumns == 10;
            _actionCount = screen.Actions.Count;
            _actionColumns = screen.ActionColumns;
            _pictureShown = screen.HasPicture;
            _pictureLarge = screen.PictureLarge;
            _pictureMaxMm = screen.PictureMaxMm > 0f ? screen.PictureMaxMm : LargePictureMaxMm;
            _picture.texture = screen.Picture;
            _picture.enabled = screen.Picture != null;
            _caption.text = screen.Caption ?? string.Empty;
            LayOut();
        }

        /// <summary>
        /// Shows the licence notices (core's <see cref="LicencesPage"/>) in place of a screen's parts, until the next screen;
        /// <paramref name="back"/> is what its Back does.
        /// </summary>
        public void ShowLicences(Action back)
        {
            Show(new Screen { Title = LicencesPage.Title });
            ShowScreenParts(false);
            if (_licences == null)
            {
                _licences = LicencesPage.Create(_panel.Content, _panel.Theme, Headset
                    ? new AccountPage.Metrics(92f, HeadsetGap, 33, 38f, 22f, 24, 54, 78)
                    : new AccountPage.Metrics(ActionsHeight, PartGap, 22, 0f, 0f, 17, 30, LeadFontSize));
                _licences.Closed += () => _licencesBack?.Invoke();
            }
            _licencesBack = back;
            _licences.Open();
            SetHeight(Headset ? 640f : PanelMm.y);
        }

        /// <summary>
        /// The picture arrived (or was evicted and came back) after its screen was shown: it goes in the frame the screen
        /// left for it, fitted to its shape.
        /// </summary>
        public void SetPicture(Texture picture)
        {
            if (_picture == null) return; // it came after Compass was closed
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
            if (_licences != null && _licences.Visible) return; // it has the content to itself, whatever the hidden status says
            float width = _panel.Content.rect.width;
            int columns = Headset && _actionCount > 5
                ? (_actionCount <= 6 ? 3 : 4)
                : _actionCount <= ActionsPerRow ? Mathf.Max(1, _actionCount) : Mathf.CeilToInt(_actionCount / 2f);
            if (Headset && _actionCount == 5 && _rows == 0) columns = 3;
            if (_actionColumns > 0) columns = _actionColumns;
            int actionRows = _actionCount == 0 ? 1 : Mathf.CeilToInt(_actionCount / (float)columns);
            var grid = _actions.GetComponent<GridLayoutGroup>();
            grid.constraintCount = columns;
            float buttonHeight = Headset ? 92 : ActionsHeight;
            grid.cellSize = new Vector2((width - (columns - 1) * Gap) / columns, buttonHeight);
            float actionsHeight = actionRows * buttonHeight + (actionRows - 1) * Gap;
            float listHeight = _rows > 0 ? _rows * _rowHeight + (_rows - 1) * (Headset ? HeadsetGap : RowGap) : 0f;
            bool large = _pictureShown && _pictureLarge;
            bool thumbnail = _pictureShown && !_pictureLarge;
            Vector2 largeSize = large ? FitPicture(width, _pictureMaxMm) : Vector2.zero;
            float pictureBlock = large ? largeSize.y + SectionGap + CaptionHeight + SectionGap : 0f;

            // The body's width decides how tall its text is: narrower beside a thumbnail.
            float bodyInset = thumbnail ? ThumbnailMm + 12f : 0f;
            WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(bodyInset, 0f), Vector2.zero);
            float bodyText = Headset
                ? Mathf.Clamp(_panel.Body.preferredHeight + 4f, _home ? 138 : 48, 370)
                : Mathf.Clamp(_panel.Body.preferredHeight, MinBodyHeight, MaxBodyHeight);
            float body = thumbnail ? Mathf.Max(bodyText, ThumbnailMm) : bodyText;
            bool lead = _lead.text.Length > 0;
            float leadHeight = Headset ? 104 : LeadHeight;
            float leadBlock = lead ? leadHeight + SectionGap : 0f;

            _statusHeight = StatusHeightFor(_status.text);
            float content = actionsHeight + SectionGap + (listHeight > 0f ? listHeight + SectionGap : 0f) + _statusHeight + SectionGap + pictureBlock + body +
                            leadBlock;
            PanelStyle style = _panel.Style;
            float chrome = 2f * style.Frame + style.TitleBand + style.ContentBottom;
            SetHeight(Mathf.Max(Headset ? 0 : PanelMm.y, Mathf.Ceil(content + chrome)));

            float y = 0f;
            if (Headset)
            {
                Place(_status.rectTransform, y, _statusHeight);
                y += _statusHeight + SectionGap;
            }
            // The service shortcuts and tappable matches sit above the letter keys.
            Place(_actions, y + (_keyboard ? listHeight + SectionGap : 0f), actionsHeight);
            Place(_list, y + (_keyboard ? 0f : actionsHeight + SectionGap), listHeight);
            y += actionsHeight + SectionGap;
            if (listHeight > 0f) y += listHeight + SectionGap;
            if (!Headset)
            {
                Place(_status.rectTransform, y, _statusHeight);
                y += _statusHeight + SectionGap;
            }

            _pictureFrame.gameObject.SetActive(_pictureShown);
            _caption.gameObject.SetActive(large);
            if (large)
            {
                Place(_caption.rectTransform, y, CaptionHeight);
                y += CaptionHeight + SectionGap;
                // The frame spans the content; the picture keeps its shape, centred in it.
                Place(_pictureFrame.rectTransform, y, largeSize.y);
                CentrePicture(largeSize);
                y += largeSize.y + SectionGap;
            }
            // The lead line across the top of the content, and the body in the room between it and the parts under the body.
            _lead.gameObject.SetActive(lead);
            if (lead) WorldUi.Stretch(_lead.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, -leadHeight), Vector2.zero);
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
            if (Mathf.Abs(card.sizeDelta.y - height) > 0.5f) card.sizeDelta = new Vector2(Headset ? HeadsetWidth : PanelMm.x, height);
            ScaleToScreen(height);
            if (_optical)
            {
                // Leave a degree above and below a tall keyboard or results page in a level 30° optical view.
                // Keep the panel fixed in space so a ray still lands on the button after a page change.
                float visibleM = 2f * HeadsetDistance * Mathf.Tan(14f * Mathf.Deg2Rad);
                card.localScale = Vector3.one * Mathf.Min(WorldUi.MetresPerUnit, visibleM / height);
            }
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
        /// <param name="text">The status; when it needs more than the band's greatest height, its end is left out ("…").</param>
        /// <param name="credit">The sources' credit: a last line of its own that is always there in full.</param>
        public void SetStatus(string text, string credit = null)
        {
            text = text ?? string.Empty;
            if (_statusAsked == text && _creditAsked == credit) return;
            _statusAsked = text;
            _creditAsked = credit;
            string value = FitStatus(text, credit);
            if (_status.text == value) return;
            _status.text = value;
            if (!Mathf.Approximately(StatusHeightFor(value), _statusHeight)) LayOut();
        }

        private string _statusAsked, _creditAsked;

        private string FitStatus(string text, string credit)
        {
            string WithCredit(string status) => string.IsNullOrEmpty(credit) ? status : status.Length == 0 ? credit : status + "\n" + credit;
            string all = WithCredit(text);
            float most = Headset ? MaxHeadsetStatusHeight : MaxStatusHeight;
            if (string.IsNullOrEmpty(credit) || text.Length == 0 || StatusTextHeight(all) <= most) return all;
            int fits = 0, tooLong = text.Length;
            while (tooLong - fits > 1)
            {
                int middle = (fits + tooLong) / 2;
                if (StatusTextHeight(WithCredit(Shortened(text, middle))) <= most) fits = middle;
                else tooLong = middle;
            }
            return WithCredit(Shortened(text, fits));
        }

        private static string Shortened(string text, int length) =>
            text.Substring(0, length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length).TrimEnd() + "…";


        /// <summary>How tall the status band must be for this text at the content's width.</summary>
        private float StatusHeightFor(string text)
        {
            if (string.IsNullOrEmpty(text)) return Headset ? 40 : StatusHeight;
            return Mathf.Clamp(StatusTextHeight(text), Headset ? 40f : StatusHeight, Headset ? MaxHeadsetStatusHeight : MaxStatusHeight);
        }

        private float StatusTextHeight(string text)
        {
            var settings = _status.GetGenerationSettings(new Vector2(_panel.Content.rect.width, 0f));
            float needed = _status.cachedTextGeneratorForLayout.GetPreferredHeight(text, settings) / Mathf.Max(0.0001f, _status.pixelsPerUnit);
            if (Headset) return Mathf.Ceil(needed) + 5f;
            // Whole lines only, so a status that changes by a few characters does not move the panel.
            float line = Mathf.Max(1f, _status.fontSize * _status.lineSpacing * 1.15f);
            return Mathf.Ceil(needed / line) * line + 2f;
        }

        /// <summary>Changes the body text alone, leaving the buttons as they are (the panel grows if the text needs it).</summary>
        internal void RefreshSearchActions(Screen screen)
        {
            if (!_keyboard) return;
            Fill(_actions, screen.Actions, 33, null, null, screen.Primary);
            _actionCount = screen.Actions.Count;
            LayOut();
        }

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
            Dictionary<int, string> categories, string primary)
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
                Button button = Headset
                    ? HeadsetButton(parent, label, fontSize, isOn, label == primary)
                    : isOn
                    ? WorldUi.AddButton(parent, label, label, _panel.Theme, fontSize, UiIcon.Check, ButtonTone.Primary)
                    : WorldUi.AddButton(parent, label, label, _panel.Theme, fontSize);
                Action captured = action;
                button.onClick.AddListener(() => captured?.Invoke());
                if (categories != null && categories.TryGetValue(i, out string category))
                {
                    // The category's tile at the row's right end, inside its rounded corner.
                    RectTransform tile = PlaceStyle.AddTile(button.transform, category, Headset ? 50 : RowTileMm).rectTransform;
                    tile.anchorMin = tile.anchorMax = tile.pivot = new Vector2(1f, 0.5f);
                    tile.anchoredPosition = new Vector2(-(_rowHeight - (Headset ? 50 : RowTileMm)) * 0.5f, 0f);
                }
            }
        }

        private Button HeadsetButton(RectTransform parent, string label, int size, bool selected, bool primary)
        {
            string service = parent == _actions ? label switch
            {
                "Water" => "drinking_water",
                "Restroom" => "toilets",
                "Pharmacy" => "pharmacy",
                _ => null,
            } : null;
            UiIcon icon = selected ? UiIcon.Check : service != null ? PlaceStyle.Icon(service) : label switch
            {
                "Search" => UiIcon.Detect,
                "Filters" => UiIcon.Tag,
                "History" => UiIcon.Clock,
                "Settings" => UiIcon.Settings,
                "Position" or "Show places" => UiIcon.Pin,
                "Back" => UiIcon.Back,
                "Enter coordinates" or "Letters" => UiIcon.Keyboard,
                "Refresh" => UiIcon.Reset,
                "Find" or "Set" or "Next" => UiIcon.Confirm,
                "Companion Account" => UiIcon.Account,
                "I face north" => UiIcon.Check,
                "Aim at a place" => UiIcon.Mountain,
                "Show bearing" => parent == _list ? UiIcon.Pin : UiIcon.None,
                _ => UiIcon.None,
            };
            var theme = _panel.Theme;
            bool accent = primary;
            Button button = WorldUi.AddButton(parent, label, label, theme, size, icon,
                accent ? ButtonTone.Primary : ButtonTone.Normal, size * 1.15f, service == null ? 22f : 12f);
            if (service != null)
            {
                var control = button.GetComponent<IconButton>();
                control.SetStacked(true);
                control.Icon.color = accent ? PlaceStyle.Ink : PlaceStyle.Colour(service);
            }
            bool optical = theme.Frame == UiTheme.Additive.Frame;
            Color fill = primary ? UiTheme.Hex(0xc3e7dc) : selected ? UiTheme.Hex(0x06635b) :
                optical ? theme.Button : _home && parent == _actions ? UiTheme.Hex(0x10343d) : UiTheme.Hex(0x12343d);
            ColorBlock colours = WorldUi.Colors(fill);
            colours.highlightedColor = accent ? UiTheme.Hex(0xe0f7ed) : UiTheme.Hex(0x286b73);
            colours.pressedColor = accent ? UiTheme.Hex(0x72ddd4) : UiTheme.Hex(0x134138);
            if (selected) button.transform.Find("Icon").GetComponent<Image>().color = UiTheme.Hex(0x79f4cb);
            colours.fadeDuration = 0.08f;
            button.colors = colours;
            return button;
        }

        private static GameObject CreateReticle(Camera viewer, UiTheme theme, bool headset)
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
                if (headset)
                {
                    Image border = WorldUi.AddImage(canvas.transform, "Outline", UiTheme.Hex(0x062024));
                    WorldUi.Stretch(border.rectTransform, min, max, -Vector2.one * 5, Vector2.one * 5);
                    border.raycastTarget = false;
                }
                Image bar = WorldUi.AddImage(canvas.transform, "Bar", headset ? Color.white : theme.Accent);
                Vector2 edge = headset ? Vector2.one * 1.5f : Vector2.zero;
                WorldUi.Stretch(bar.rectTransform, min, max, -edge, edge);
                bar.raycastTarget = false;
            }
            canvas.gameObject.SetActive(false);
            return canvas.gameObject;
        }
    }
}
