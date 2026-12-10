using System;
using System.Collections.Generic;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Compass's world-space panel. Headset builds keep it just forward of the left palm, with a front-of-view fallback
    /// until that hand is tracked. Its list scrolls independently from the action grid so long screens never overlap.
    /// </summary>
    public sealed class CompassUi
    {
        public sealed class Screen
        {
            public string Title;
            public string Body;
            public bool ShowPositionControls;
            public string AddressText;
            public float PositionStepM = 10f;
            public float PositionDepthM = 4.2f;
            public Action<string> SearchAddress;
            public Action<double, double> NudgePosition;
            public readonly List<(string label, Action action)> List = new List<(string, Action)>();
            public readonly List<(string label, Action action)> Actions = new List<(string, Action)>();
        }

        private sealed class PositionControls
        {
            public GameObject AddressRoot;
            public GameObject Root;
            public InputField Address;
            public Button Search;
            public Text Step;
            public Button North;
            public Button East;
            public Button South;
            public Button West;
        }

        private static readonly Vector2 HandheldPanelMm = new Vector2(420, 520);
        private static readonly Vector2 WidePanelMm = new Vector2(560, 460);

        private static readonly Color PanelColor = UiTheme.Hex(0x071827, 0.96f);
        private static readonly Color FrameColor = UiTheme.Hex(0x3fe3c2);
        private static readonly Color TitleColor = UiTheme.Hex(0xf2fbff);
        private static readonly Color BodyColor = UiTheme.Hex(0xc8d8e6);
        private static readonly Color AccentColor = UiTheme.Hex(0x70f3d4);

        private readonly WorldPanel _panel;
        private readonly ScrollRect _listScroll;
        private readonly RectTransform _listContent;
        private readonly GridLayoutGroup _listGrid;
        private readonly RectTransform _actions;
        private readonly GridLayoutGroup _actionsGrid;
        private readonly Text _status;
        private readonly PositionControls _positionControls;
        private readonly GameObject _reticle;
        private readonly bool _handheld;
        private readonly HandPanelAnchor _handAnchor;

        public WorldPanel Panel => _panel;
        public HandPanelAnchor HandAnchor => _handAnchor;

        private CompassUi(WorldPanel panel, ScrollRect listScroll, RectTransform listContent, GridLayoutGroup listGrid,
                          RectTransform actions, GridLayoutGroup actionsGrid, Text status, PositionControls positionControls,
                          GameObject reticle,
                          bool handheld, HandPanelAnchor handAnchor)
        {
            _panel = panel;
            _listScroll = listScroll;
            _listContent = listContent;
            _listGrid = listGrid;
            _actions = actions;
            _actionsGrid = actionsGrid;
            _status = status;
            _positionControls = positionControls;
            _reticle = reticle;
            _handheld = handheld;
            _handAnchor = handAnchor;
        }

        public static CompassUi Create(DeviceTraits traits, CompanionRig rig)
        {
            bool handheld = traits.IsHeadset;
            Camera viewer = rig != null ? rig.Camera : Camera.main;
            Vector2 panelSize = handheld ? HandheldPanelMm : WidePanelMm;
            PanelStyle style = handheld
                ? new PanelStyle(2f, 12f, 32f, 7f, 5f, 10f, 14, 11, WorldUi.PixelsPerMm(0.62f))
                : PanelStyle.Wide;

            WorldPanel panel = WorldPanel.Create("Companion Compass", panelSize, traits.Display, viewer, style);
            panel.distance = 1.1f;
            panel.drop = 0.2f;
            ApplyPalette(panel, handheld);

            WorldUi.Stretch(panel.Body.rectTransform, new Vector2(0, 0.79f), new Vector2(1, 1), Vector2.zero, Vector2.zero);
            panel.Body.fontSize = handheld ? 11 : 24;
            panel.Body.color = BodyColor;
            panel.Body.alignment = TextAnchor.MiddleLeft;

            Text status = WorldUi.AddText(panel.Content, "Status", string.Empty, handheld ? 9 : 17, BodyColor);
            WorldUi.Stretch(status.rectTransform, new Vector2(0, 0.60f), new Vector2(1, 0.77f), Vector2.zero, Vector2.zero);
            status.alignment = TextAnchor.MiddleLeft;

            var viewportObject = new GameObject("List viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
            viewportObject.transform.SetParent(panel.Content, false);
            RectTransform viewport = (RectTransform)viewportObject.transform;
            WorldUi.Stretch(viewport, new Vector2(0, 0.29f), new Vector2(1, 0.58f), Vector2.zero, Vector2.zero);
            Image viewportImage = viewportObject.GetComponent<Image>();
            viewportImage.color = new Color(0f, 0f, 0f, 0.02f);
            viewportImage.raycastTarget = true;

            var listContentObject = new GameObject("List content", typeof(RectTransform), typeof(GridLayoutGroup));
            listContentObject.transform.SetParent(viewport, false);
            RectTransform listContent = (RectTransform)listContentObject.transform;
            listContent.anchorMin = new Vector2(0f, 1f);
            listContent.anchorMax = new Vector2(1f, 1f);
            listContent.pivot = new Vector2(0.5f, 1f);
            listContent.anchoredPosition = Vector2.zero;
            listContent.sizeDelta = new Vector2(0f, 0f);

            GridLayoutGroup listGrid = listContentObject.GetComponent<GridLayoutGroup>();
            listGrid.startCorner = GridLayoutGroup.Corner.UpperLeft;
            listGrid.startAxis = GridLayoutGroup.Axis.Horizontal;
            listGrid.cellSize = new Vector2(190f, 48f);
            listGrid.spacing = new Vector2(8f, 7f);
            listGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            listGrid.constraintCount = 2;
            listGrid.childAlignment = TextAnchor.UpperCenter;

            ScrollRect listScroll = viewportObject.GetComponent<ScrollRect>();
            listScroll.content = listContent;
            listScroll.viewport = viewport;
            listScroll.horizontal = false;
            listScroll.vertical = true;
            listScroll.movementType = ScrollRect.MovementType.Clamped;
            listScroll.inertia = true;
            listScroll.scrollSensitivity = 36f;

            var actionsObject = new GameObject("Actions", typeof(RectTransform), typeof(GridLayoutGroup));
            actionsObject.transform.SetParent(panel.Content, false);
            RectTransform actions = (RectTransform)actionsObject.transform;
            WorldUi.Stretch(actions, new Vector2(0, 0), new Vector2(1, 0.27f), Vector2.zero, Vector2.zero);
            GridLayoutGroup actionsGrid = actionsObject.GetComponent<GridLayoutGroup>();
            actionsGrid.startCorner = GridLayoutGroup.Corner.UpperLeft;
            actionsGrid.startAxis = GridLayoutGroup.Axis.Horizontal;
            actionsGrid.spacing = new Vector2(8f, 8f);
            actionsGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            actionsGrid.constraintCount = 2;
            actionsGrid.childAlignment = TextAnchor.MiddleCenter;

            PositionControls positionControls = CreatePositionControls(panel.Content, panel.Theme, handheld);

            HandPanelAnchor handAnchor = null;
            if (handheld && rig != null)
            {
                handAnchor = HandPanelAnchor.Attach(panel, rig, PanelHand.Left, shown: true);
                handAnchor.lift = 0.07f;
                handAnchor.towardHead = -0.12f;
                handAnchor.frontDistance = 0.62f;
                handAnchor.frontDrop = 0.12f;
                handAnchor.lostGrace = 1.5f;
                handAnchor.Summon(PanelHand.Left);
            }

            return new CompassUi(panel, listScroll, listContent, listGrid, actions, actionsGrid, status,
                                 positionControls, CreateReticle(viewer), handheld, handAnchor);
        }

        public void Show(Screen screen)
        {
            _panel.Title.text = screen.Title ?? "Companion Compass";
            _panel.Body.text = screen.Body ?? string.Empty;
            WorldUi.Stretch(_panel.Body.rectTransform,
                screen.ShowPositionControls ? new Vector2(0, 0.91f) : new Vector2(0, 0.79f),
                Vector2.one, Vector2.zero, Vector2.zero);
            FillPositionControls(screen);
            FillList(screen.List);
            FillActions(screen.Actions);
        }

        public void SetStatus(string text) => _status.text = text ?? string.Empty;
        public void SetBody(string text) => _panel.Body.text = text ?? string.Empty;

        public bool ReticleVisible
        {
            set => _reticle.SetActive(value);
        }

        private void FillList(List<(string label, Action action)> items)
        {
            _listScroll.gameObject.SetActive(_positionControls == null || !_positionControls.Root.activeSelf);
            Clear(_listContent);
            int rows = (items.Count + 1) / 2;
            _listGrid.cellSize = new Vector2(ListCellWidth(), 48f);
            float contentHeight = rows == 0 ? 0f : rows * 48f + (rows - 1) * _listGrid.spacing.y + 4f;
            _listContent.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, contentHeight);

            foreach (var (label, action) in items)
                AddButton(_listContent, label, action, fontSize: _handheld ? 10 : 21, listItem: true);

            _listScroll.velocity = Vector2.zero;
            _listScroll.verticalNormalizedPosition = 1f;
        }

        private void FillActions(List<(string label, Action action)> items)
        {
            Clear(_actions);
            int rows = (items.Count + 1) / 2;
            if (rows == 0) return;

            float availableHeight = (_handheld ? HandheldPanelMm.y : WidePanelMm.y) * 0.27f;
            float cellHeight = Mathf.Clamp((availableHeight - (rows - 1) * _actionsGrid.spacing.y) / rows, 34f, 60f);
            _actionsGrid.cellSize = new Vector2(ActionCellWidth(), cellHeight);
            foreach (var (label, action) in items)
                AddButton(_actions, label, action, fontSize: rows >= 3 ? (_handheld ? 9 : 16) : (_handheld ? 11 : 22), listItem: false);
        }

        private void FillPositionControls(Screen screen)
        {
            if (_positionControls == null) return;
            bool visible = screen.ShowPositionControls;
            _positionControls.AddressRoot.SetActive(visible);
            _positionControls.Root.SetActive(visible);
            if (!visible) return;

            _positionControls.Address.text = screen.AddressText ?? string.Empty;
            _positionControls.Step.text = "DEPTH " + screen.PositionDepthM.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) +
                                          " m  ·  MOVE " + screen.PositionStepM.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " m";
            Wire(_positionControls.Search, () => screen.SearchAddress?.Invoke(_positionControls.Address.text));
            Wire(_positionControls.North, () => screen.NudgePosition?.Invoke(0, screen.PositionStepM));
            Wire(_positionControls.East, () => screen.NudgePosition?.Invoke(screen.PositionStepM, 0));
            Wire(_positionControls.South, () => screen.NudgePosition?.Invoke(0, -screen.PositionStepM));
            Wire(_positionControls.West, () => screen.NudgePosition?.Invoke(-screen.PositionStepM, 0));
        }

        private static PositionControls CreatePositionControls(Transform parent, UiTheme theme, bool handheld)
        {
            var controls = new PositionControls();

            var addressRow = new GameObject("Address search", typeof(RectTransform));
            addressRow.transform.SetParent(parent, false);
            controls.AddressRoot = addressRow;
            WorldUi.Stretch((RectTransform)addressRow.transform, new Vector2(0, 0.80f), new Vector2(1, 0.90f), Vector2.zero, Vector2.zero);

            var inputObject = new GameObject("Address", typeof(RectTransform), typeof(Image), typeof(InputField));
            inputObject.transform.SetParent(addressRow.transform, false);
            RectTransform inputRect = (RectTransform)inputObject.transform;
            WorldUi.Stretch(inputRect, new Vector2(0, 0), new Vector2(0.77f, 1), Vector2.zero, Vector2.zero);
            Image inputBackground = inputObject.GetComponent<Image>();
            inputBackground.color = UiTheme.Hex(0x102c3b);
            controls.Address = inputObject.GetComponent<InputField>();
            controls.Address.targetGraphic = inputBackground;
            controls.Address.lineType = InputField.LineType.SingleLine;
            controls.Address.characterLimit = 200;
            controls.Address.contentType = InputField.ContentType.Standard;
            Text fieldText = WorldUi.AddText(inputObject.transform, "Text", string.Empty, handheld ? 10 : 18, TitleColor,
                                             TextAnchor.MiddleLeft);
            WorldUi.Stretch(fieldText.rectTransform, new Vector2(0.06f, 0.02f), new Vector2(0.94f, 0.98f), Vector2.zero, Vector2.zero);
            Text placeholder = WorldUi.AddText(inputObject.transform, "Placeholder", "Address or place…", handheld ? 10 : 18,
                                               UiTheme.Hex(0x7890a0), TextAnchor.MiddleLeft);
            WorldUi.Stretch(placeholder.rectTransform, new Vector2(0.06f, 0.02f), new Vector2(0.94f, 0.98f), Vector2.zero, Vector2.zero);
            controls.Address.textComponent = fieldText;
            controls.Address.placeholder = placeholder;

            controls.Search = WorldUi.AddButton(addressRow.transform, "Find address", "Find", theme, handheld ? 10 : 18);
            WorldUi.Stretch(controls.Search.GetComponent<RectTransform>(), new Vector2(0.79f, 0), Vector2.one, Vector2.zero, Vector2.zero);
            controls.Search.GetComponent<Image>().color = UiTheme.Hex(0x0f6559);
            Text searchLabel = controls.Search.transform.Find("Label").GetComponent<Text>();
            searchLabel.color = TitleColor;
            searchLabel.alignment = TextAnchor.MiddleCenter;
            controls.Search.transition = Selectable.Transition.None;

            var root = new GameObject("Position mini map", typeof(RectTransform), typeof(Image));
            root.transform.SetParent(parent, false);
            controls.Root = root;
            WorldUi.Stretch((RectTransform)root.transform, new Vector2(0, 0.29f), new Vector2(1, 0.58f), Vector2.zero, Vector2.zero);
            Image rootImage = root.GetComponent<Image>();
            rootImage.color = UiTheme.Hex(0x0b1f2c, 0.98f);
            rootImage.raycastTarget = false;

            Image map = WorldUi.AddImage(root.transform, "Map grid", UiTheme.Hex(0x102d3d));
            WorldUi.Stretch(map.rectTransform, new Vector2(0.28f, 0.04f), new Vector2(0.72f, 0.96f), Vector2.zero, Vector2.zero);
            map.raycastTarget = false;
            var border = map.gameObject.AddComponent<Outline>();
            border.effectColor = FrameColor;
            border.effectDistance = new Vector2(1, 1);
            border.useGraphicAlpha = true;

            for (int i = 1; i <= 2; i++)
            {
                float x = i / 3f;
                Image vertical = WorldUi.AddImage(map.transform, "Grid vertical", UiTheme.Hex(0x2a6275, 0.55f));
                WorldUi.Stretch(vertical.rectTransform, new Vector2(x, 0), new Vector2(x, 1), new Vector2(-0.7f, 0), new Vector2(0.7f, 0));
                vertical.raycastTarget = false;
                float y = i / 3f;
                Image horizontal = WorldUi.AddImage(map.transform, "Grid horizontal", UiTheme.Hex(0x2a6275, 0.55f));
                WorldUi.Stretch(horizontal.rectTransform, new Vector2(0, y), new Vector2(1, y), new Vector2(0, -0.7f), new Vector2(0, 0.7f));
                horizontal.raycastTarget = false;
            }

            var crosshairObject = new GameObject("Position crosshair", typeof(RectTransform));
            crosshairObject.transform.SetParent(map.transform, false);
            RectTransform crossRect = (RectTransform)crosshairObject.transform;
            crossRect.anchorMin = crossRect.anchorMax = new Vector2(0.5f, 0.5f);
            crossRect.sizeDelta = new Vector2(32, 32);
            CompassIconGraphic target = crosshairObject.AddComponent<CompassIconGraphic>();
            target.SetKind(CompassIconKind.Crosshair);
            target.color = UiTheme.Hex(0xffcf72);
            target.raycastTarget = false;

            controls.North = CreateMapArrow(root.transform, "North", CompassIconKind.North, UiTheme.Hex(0x55e7bd), theme,
                                            new Vector2(0.5f, 0.86f), handheld);
            controls.East = CreateMapArrow(root.transform, "East", CompassIconKind.East, UiTheme.Hex(0x72bdff), theme,
                                           new Vector2(0.82f, 0.5f), handheld);
            controls.South = CreateMapArrow(root.transform, "South", CompassIconKind.South, UiTheme.Hex(0xffbd66), theme,
                                            new Vector2(0.5f, 0.14f), handheld);
            controls.West = CreateMapArrow(root.transform, "West", CompassIconKind.West, UiTheme.Hex(0xc2a2ff), theme,
                                           new Vector2(0.18f, 0.5f), handheld);

            Text mapLabel = WorldUi.AddText(root.transform, "Map north label", "N", handheld ? 9 : 16, AccentColor,
                                            TextAnchor.MiddleCenter, FontStyle.Bold);
            mapLabel.rectTransform.anchorMin = mapLabel.rectTransform.anchorMax = new Vector2(0.5f, 0.99f);
            mapLabel.rectTransform.sizeDelta = new Vector2(30, 22);
            mapLabel.raycastTarget = false;

            controls.Step = WorldUi.AddText(root.transform, "Movement step", "MOVE  10 m", handheld ? 8 : 14, BodyColor,
                                            TextAnchor.MiddleCenter, FontStyle.Bold);
            controls.Step.rectTransform.anchorMin = controls.Step.rectTransform.anchorMax = new Vector2(0.5f, 0.02f);
            controls.Step.rectTransform.sizeDelta = new Vector2(180, 20);
            controls.Step.raycastTarget = false;

            root.SetActive(false);
            return controls;
        }

        private static Button CreateMapArrow(Transform parent, string name, CompassIconKind kind, Color accent, UiTheme theme,
                                             Vector2 anchor, bool handheld)
        {
            var button = WorldUi.AddButton(parent, "Move " + name, string.Empty, theme, handheld ? 10 : 18);
            RectTransform rect = button.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = anchor;
            rect.sizeDelta = new Vector2(handheld ? 44 : 54, handheld ? 44 : 54);
            rect.anchoredPosition = Vector2.zero;
            Image background = button.GetComponent<Image>();
            background.color = UiTheme.Hex(0x153649);
            button.transition = Selectable.Transition.None;
            var iconObject = new GameObject("Arrow icon", typeof(RectTransform));
            iconObject.transform.SetParent(button.transform, false);
            RectTransform iconRect = (RectTransform)iconObject.transform;
            iconRect.anchorMin = iconRect.anchorMax = new Vector2(0.5f, 0.5f);
            iconRect.sizeDelta = new Vector2(handheld ? 24 : 30, handheld ? 24 : 30);
            CompassIconGraphic icon = iconObject.AddComponent<CompassIconGraphic>();
            icon.SetKind(kind);
            icon.color = accent;
            icon.raycastTarget = false;
            return button;
        }

        private static void Wire(Button button, Action action)
        {
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(() => action?.Invoke());
        }

        private float ListCellWidth()
        {
            float panelWidth = _handheld ? HandheldPanelMm.x : WidePanelMm.x;
            float padding = _handheld ? 12f : 28f;
            float frame = _handheld ? 2f : 6f;
            return (panelWidth - padding * 2f - frame * 2f - 8f) * 0.5f;
        }

        private float ActionCellWidth()
        {
            float panelWidth = _handheld ? HandheldPanelMm.x : WidePanelMm.x;
            float padding = _handheld ? 12f : 28f;
            float frame = _handheld ? 2f : 6f;
            return (panelWidth - padding * 2f - frame * 2f - _actionsGrid.spacing.x) * 0.5f;
        }

        private void AddButton(Transform parent, string label, Action action, int fontSize, bool listItem)
        {
            var colors = ColorsFor(label, listItem);
            Button button = WorldUi.AddButton(parent, label, label, _panel.Theme, fontSize);
            button.transition = Selectable.Transition.None;
            button.targetGraphic = button.GetComponent<Image>();

            Text text = button.transform.Find("Label").GetComponent<Text>();
            text.text = label;
            text.fontSize = fontSize;
            text.fontStyle = FontStyle.Bold;
            text.color = TitleColor;
            text.alignment = TextAnchor.MiddleLeft;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            WorldUi.Stretch(text.rectTransform, new Vector2(0.28f, 0.03f), new Vector2(0.96f, 0.97f), Vector2.zero, Vector2.zero);

            var iconObject = new GameObject("Icon", typeof(RectTransform));
            iconObject.transform.SetParent(button.transform, false);
            var iconRect = (RectTransform)iconObject.transform;
            iconRect.anchorMin = iconRect.anchorMax = new Vector2(0.14f, 0.5f);
            iconRect.pivot = new Vector2(0.5f, 0.5f);
            iconRect.sizeDelta = new Vector2(_handheld ? 25f : 30f, _handheld ? 25f : 30f);
            iconRect.anchoredPosition = Vector2.zero;
            CompassIconGraphic icon = iconObject.AddComponent<CompassIconGraphic>();
            icon.SetKind(IconFor(label));
            icon.color = colors.accent;
            icon.raycastTarget = false;

            Image background = button.GetComponent<Image>();
            background.color = colors.normal;
            var outline = button.gameObject.AddComponent<Outline>();
            outline.useGraphicAlpha = true;
            outline.effectDistance = Vector2.zero;
            outline.effectColor = new Color(colors.accent.r, colors.accent.g, colors.accent.b, 0f);

            CompassButtonFeedback feedback = button.gameObject.AddComponent<CompassButtonFeedback>();
            feedback.Initialize(background, icon, text, outline, colors.normal, colors.accent);
            button.onClick.AddListener(() => action?.Invoke());
        }

        private static void Clear(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(parent.GetChild(i).gameObject);
        }

        private static void ApplyPalette(WorldPanel panel, bool handheld)
        {
            panel.Fill.color = PanelColor;
            panel.Title.color = TitleColor;
            panel.Title.fontStyle = FontStyle.Bold;
            panel.Title.fontSize = handheld ? 14 : 44;
            panel.Title.alignment = TextAnchor.MiddleLeft;
            panel.Body.color = BodyColor;
            panel.Body.fontSize = handheld ? 11 : 24;

            Transform frame = panel.transform.Find("Frame");
            if (frame != null && frame.TryGetComponent(out Image frameImage)) frameImage.color = FrameColor;
        }

        private static (Color normal, Color accent) ColorsFor(string label, bool listItem)
        {
            string value = (label ?? string.Empty).ToLowerInvariant();
            if (value.Contains("sun")) return (UiTheme.Hex(0x4d3a1b), UiTheme.Hex(0xffcf72));
            if (value.Contains("place") || value.StartsWith("i am at")) return (UiTheme.Hex(0x143b50), UiTheme.Hex(0x67d8f2));
            if (value.Contains("refresh")) return (UiTheme.Hex(0x1b3a62), UiTheme.Hex(0x82bdff));
            if (value.Contains("forget")) return (UiTheme.Hex(0x533625), UiTheme.Hex(0xffbb71));
            if (value.Contains("north")) return (UiTheme.Hex(0x16483e), UiTheme.Hex(0x55e7bd));
            if (value.Contains("east")) return (UiTheme.Hex(0x183d62), UiTheme.Hex(0x72bdff));
            if (value.Contains("south")) return (UiTheme.Hex(0x583a22), UiTheme.Hex(0xffbd66));
            if (value.Contains("west")) return (UiTheme.Hex(0x3a2c5c), UiTheme.Hex(0xc2a2ff));
            if (value == "set" || value.StartsWith("i am at"))
                return (UiTheme.Hex(0x0f6559), AccentColor);
            if (value == "cancel" || value == "back")
                return (UiTheme.Hex(0x203144), UiTheme.Hex(0x9eb1c2));
            return listItem
                ? (UiTheme.Hex(0x17354b), UiTheme.Hex(0x67d8f2))
                : (UiTheme.Hex(0x164558), AccentColor);
        }

        private static CompassIconKind IconFor(string label)
        {
            string value = (label ?? string.Empty).ToLowerInvariant();
            if (value.Contains("sun")) return CompassIconKind.Sun;
            if (value.Contains("refresh")) return CompassIconKind.Refresh;
            if (value == "set") return CompassIconKind.Check;
            if (value == "cancel" || value == "back") return CompassIconKind.Back;
            if (value.Contains("position") || value.Contains("trail") || value.StartsWith("i am at")) return CompassIconKind.Pin;
            if (value.Contains("north")) return CompassIconKind.North;
            if (value.Contains("east")) return CompassIconKind.East;
            if (value.Contains("south")) return CompassIconKind.South;
            if (value.Contains("west")) return CompassIconKind.West;
            if (value.Contains("forget")) return CompassIconKind.Clear;
            if (value.Contains("account") || value.Contains("sign in") || value.Contains("sign out")) return CompassIconKind.Account;
            if (value.Contains("nearer") || value.Contains("farther") || value.Contains("find address")) return CompassIconKind.Target;
            return CompassIconKind.Target;
        }

        private static GameObject CreateReticle(Camera viewer)
        {
            Canvas canvas = WorldUi.CreateCanvas("Aiming ring", new Vector2(76, 76), viewer,
                                                 viewer != null ? viewer.transform : null, WorldUi.PixelsPerMm(2f));
            canvas.transform.localPosition = new Vector3(0, 0, 2f);
            canvas.transform.localRotation = Quaternion.identity;
            canvas.transform.localScale = Vector3.one * WorldUi.MetresPerUnit;
            foreach (var (min, max) in new[]
                     {
                         (new Vector2(0.46f, 0.0f), new Vector2(0.54f, 0.28f)),
                         (new Vector2(0.46f, 0.72f), new Vector2(0.54f, 1.0f)),
                         (new Vector2(0.0f, 0.46f), new Vector2(0.28f, 0.54f)),
                         (new Vector2(0.72f, 0.46f), new Vector2(1.0f, 0.54f)),
                     })
            {
                Image bar = WorldUi.AddImage(canvas.transform, "Reticle mark", AccentColor);
                WorldUi.Stretch(bar.rectTransform, min, max, Vector2.zero, Vector2.zero);
                bar.raycastTarget = false;
            }
            canvas.gameObject.SetActive(false);
            return canvas.gameObject;
        }
    }
}
