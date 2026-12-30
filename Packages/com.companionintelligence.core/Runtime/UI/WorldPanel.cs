using Companion.Core.Devices;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Core.UI
{
    /// <summary>
    /// The measurements of a <see cref="WorldPanel"/>, in millimetres (canvas units), and how densely its text is drawn.
    /// </summary>
    public readonly struct PanelStyle
    {
        /// <summary>Width of the bright frame around the fill.</summary>
        public float Frame { get; }
        /// <summary>Space between the fill's sides and the title and content.</summary>
        public float Padding { get; }
        /// <summary>Height of the title band at the top; the content starts below it.</summary>
        public float TitleBand { get; }
        /// <summary>Space above the title.</summary>
        public float TitleInset { get; }
        /// <summary>Space between the title and the content.</summary>
        public float TitleGap { get; }
        /// <summary>Space below the content.</summary>
        public float ContentBottom { get; }
        public int TitleSize { get; }
        public int BodySize { get; }
        /// <summary>Text pixels per millimetre (the canvas scaler's dynamic pixels per unit); see <see cref="WorldUi.PixelsPerMm"/>.</summary>
        public float PixelsPerMm { get; }
        /// <summary>The radius of the panel's corners (0: square).</summary>
        public float CornerRadius { get; }
        /// <summary>The side of the icon before the title (0: no room for one).</summary>
        public float TitleIcon { get; }
        /// <summary>The distance the panel is designed to be read from, in metres.</summary>
        public float ReadingDistance { get; }
        /// <summary>On a screen: the space between the card and the screen's safe area.</summary>
        public float ScreenMargin { get; }
        /// <summary>On a screen: the card's greatest width (0: as wide as the screen), so lines stay readable on a tablet.</summary>
        public float MaxWidth { get; }

        public PanelStyle(float frame, float padding, float titleBand, float titleInset, float titleGap, float contentBottom,
                          int titleSize, int bodySize, float pixelsPerMm, float cornerRadius = 0f, float titleIcon = 0f,
                          float readingDistance = 0.8f, float screenMargin = 0f, float maxWidth = 0f)
        {
            Frame = frame;
            Padding = padding;
            TitleBand = titleBand;
            TitleInset = titleInset;
            TitleGap = titleGap;
            ContentBottom = contentBottom;
            TitleSize = titleSize;
            BodySize = bodySize;
            PixelsPerMm = pixelsPerMm;
            CornerRadius = cornerRadius;
            TitleIcon = titleIcon;
            ReadingDistance = readingDistance;
            ScreenMargin = screenMargin;
            MaxWidth = maxWidth;
        }

        /// <summary>A panel read from about a metre away (phones, desktops): the kit's original measurements, with rounded corners.</summary>
        public static PanelStyle Wide => new PanelStyle(6f, 28f, 96f, 20f, 12f, 24f, 44, 26, 4f, cornerRadius: 24f, titleIcon: 52f);

        /// <summary>The distance a hand panel is read from: half a metre and a bit, since the panel sits 10 cm beyond its hand.</summary>
        public const float HandheldDistance = 0.55f;

        /// <summary>
        /// A panel held above a hand, read from about 55 cm (it was 45 cm until the owner asked, 2026-11-29, for the panel
        /// 10 cm farther from the body; every size grew with the distance, so the panel looks as large as before): 9 mm
        /// body text (about 0.94° there, above Meta's 14 dp minimum), 12 mm titles, 13 mm icons (Meta's 24 dp icon) and
        /// text drawn at the density a Quest 3 eye buffer resolves at that distance.
        /// </summary>
        public static PanelStyle Handheld => new PanelStyle(2f, 10f, 26f, 6f, 4f, 10f, 12, 9, WorldUi.PixelsPerMm(HandheldDistance),
                                                            cornerRadius: 8f, titleIcon: 13f, readingDistance: HandheldDistance);

        /// <summary>
        /// A card on a phone's or tablet's screen (<see cref="WorldPanel.CreateOnScreen"/>), measured in dp: 15 sp body
        /// text and 20 sp titles (about Material's body and title sizes), a 24 dp title icon, 16 dp padding, 10 dp from the
        /// edges of the screen's safe area and at most 840 dp wide. The screen draws text at its own density, so the text
        /// density is 1.
        /// </summary>
        public static PanelStyle Screen => new PanelStyle(1f, 16f, 56f, 10f, 8f, 16f, 20, 15, 1f, cornerRadius: 16f, titleIcon: 24f,
                                                          readingDistance: 0.35f, screenMargin: 10f, maxWidth: 840f);
    }

    /// <summary>
    /// A titled card in the world: a frame, a fill, a title and a body text, sized in millimetres. By itself it starts in
    /// front of the viewer and follows lazily: it moves back in front only when the viewer has turned away by more
    /// than <see cref="followAngle"/>, so it can be read without chasing the head. On headsets the apps hold it above a
    /// hand instead (Companion.Core.XR's HandPanelAnchor), which turns <see cref="autoPlace"/> off.
    /// <para>On a phone or tablet the same card can sit on the screen instead (<see cref="CreateOnScreen"/>), measured in
    /// dp: it fills the screen's safe area while the app has a page open and hides otherwise
    /// (<see cref="SetCardVisible"/>), and the app docks its own controls to <see cref="SafeArea"/>, so the camera view
    /// stays clear while nothing is open.</para>
    /// </summary>
    public sealed class WorldPanel : MonoBehaviour
    {
        [Tooltip("Metres from the viewer.")]
        public float distance = 1.2f;
        [Tooltip("Metres below eye height.")]
        public float drop = 0.1f;
        [Tooltip("Degrees off the line of sight before the panel moves back in front.")]
        public float followAngle = 35f;
        [Tooltip("Seconds the panel takes to settle when it follows.")]
        public float followTime = 0.35f;
        public bool follow = true;
        [Tooltip("Place the panel in front of the viewer (and follow when follow is on). Off when another component places it.")]
        public bool autoPlace = true;

        public Canvas Canvas { get; private set; }
        public Text Title { get; private set; }
        /// <summary>The icon before the title (hidden until <see cref="SetTitleIcon"/>).</summary>
        public Image TitleIcon { get; private set; }
        public Text Body { get; private set; }
        public RectTransform Content { get; private set; }
        public UiTheme Theme { get; private set; }
        public PanelStyle Style { get; private set; }
        /// <summary>The fill behind the title and content; a panel's own extra elements go on it or in Content.</summary>
        public Image Fill { get; private set; }
        /// <summary>False while the panel's contents are hidden (<see cref="SetContentVisible"/>).</summary>
        public bool ContentVisible { get; private set; } = true;
        /// <summary>True for a panel on a phone's or tablet's screen (<see cref="CreateOnScreen"/>), false for one in the world.</summary>
        public bool OnScreen { get; private set; }
        /// <summary>On a screen: its measure in dp and its safe area, kept fitted as the screen turns. Null in the world.</summary>
        public ScreenArea ScreenArea { get; private set; }
        /// <summary>On a screen: the part of it nothing of the system's covers, where an app docks its bars. Null in the world.</summary>
        public RectTransform SafeArea => ScreenArea != null ? ScreenArea.SafeArea : null;
        /// <summary>The card: the frame and the fill with the title and the content. In the world it is the whole panel.</summary>
        public RectTransform Card { get; private set; }
        /// <summary>False while the card is hidden (<see cref="SetCardVisible"/>).</summary>
        public bool CardVisible => OnScreen ? Card != null && Card.gameObject.activeSelf : ContentVisible;

        private Transform _viewer;
        private Vector3 _targetPosition;
        private Quaternion _targetRotation;
        private Vector3 _velocity;
        private bool _placed;
        private bool _placedBeforePose;

        /// <summary>Makes a panel for the given display and viewer, with the original measurements.</summary>
        public static WorldPanel Create(string name, Vector2 sizeMm, DisplayKind display, Camera viewer) =>
            Create(name, sizeMm, display, viewer, PanelStyle.Wide);

        /// <summary>Makes a panel for the given display and viewer, measured by <paramref name="style"/>.</summary>
        public static WorldPanel Create(string name, Vector2 sizeMm, DisplayKind display, Camera viewer, PanelStyle style) =>
            CreateWithTheme(name, sizeMm, UiTheme.For(display), viewer, style);

        /// <summary>Use one app palette for the frame, controls and every page refresh.</summary>
        public static WorldPanel CreateWithTheme(string name, Vector2 sizeMm, UiTheme theme, Camera viewer, PanelStyle style)
        {
            var canvas = WorldUi.CreateCanvas(name, sizeMm, viewer, null, style.PixelsPerMm);
            var panel = canvas.gameObject.AddComponent<WorldPanel>();
            panel.Init(canvas, theme, viewer, style);
            panel.Card = (RectTransform)canvas.transform;
            panel.BuildCard(canvas.transform, name);
            return panel;
        }

        /// <summary>
        /// Makes a panel on the screen of a phone or tablet (a flat screen with the camera feed behind the scene; never a
        /// headset, see <see cref="WorldUi.CreateScreenCanvas"/>), measured by <paramref name="style"/> in dp
        /// (<see cref="PanelStyle.Screen"/>). Its card fills the screen's safe area, less the style's margin and at most its
        /// width; the app hides it while no page is open (<see cref="SetCardVisible"/>) and docks its own controls to
        /// <see cref="SafeArea"/>. <paramref name="viewer"/> is the scene's camera (tests draw the screen through it).
        /// </summary>
        public static WorldPanel CreateOnScreen(string name, DisplayKind display, Camera viewer, PanelStyle style) =>
            CreateOnScreenWithTheme(name, UiTheme.For(display), viewer, style);

        /// <summary>Build the safe-area card and its children using an explicit app palette.</summary>
        public static WorldPanel CreateOnScreenWithTheme(string name, UiTheme theme, Camera viewer, PanelStyle style)
        {
            Canvas canvas = WorldUi.CreateScreenCanvas(name, viewer);
            var panel = canvas.gameObject.AddComponent<WorldPanel>();
            panel.Init(canvas, theme, viewer, style);
            panel.OnScreen = true;
            panel.autoPlace = false;
            panel.follow = false;
            panel.ScreenArea = canvas.GetComponent<ScreenArea>();
            var card = new GameObject("Card", typeof(RectTransform));
            card.transform.SetParent(panel.ScreenArea.SafeArea, false);
            panel.Card = (RectTransform)card.transform;
            panel.BuildCard(card.transform, name);
            panel.ScreenArea.Changed += panel.FitCard;
            panel.FitCard();
            return panel;
        }

        private void Init(Canvas canvas, UiTheme theme, Camera viewer, PanelStyle style)
        {
            Canvas = canvas;
            Theme = theme;
            Style = style;
            _viewer = viewer != null ? viewer.transform : null;
        }

        /// <summary>The frame, the fill, the title (with its icon and the line under it), the content and the body, under <paramref name="parent"/>.</summary>
        private void BuildCard(Transform parent, string name)
        {
            PanelStyle style = Style;
            UiTheme theme = Theme;
            float frame = style.Frame;
            var frameImage = WorldUi.AddImage(parent, "Frame", theme.Frame);
            var fill = WorldUi.AddImage(parent, "Fill", theme.Panel);
            WorldUi.Stretch(fill.rectTransform, Vector2.zero, Vector2.one, new Vector2(frame, frame), new Vector2(-frame, -frame));
            if (style.CornerRadius > 0f)
            {
                WorldUi.MakeRounded(frameImage, style.CornerRadius);
                WorldUi.MakeRounded(fill, Mathf.Max(0.5f, style.CornerRadius - frame));
            }
            Fill = fill;
            // On an additive display the dark fill reads as clear, so the bright frame and text carry the panel.

            float pad = style.Padding;
            Title = WorldUi.AddText(fill.transform, "Title", name, style.TitleSize, theme.Title, TextAnchor.MiddleLeft, FontStyle.Bold);
            WorldUi.Stretch(Title.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(pad, -style.TitleBand + style.TitleGap), new Vector2(-pad, -style.TitleInset));
            if (style.TitleIcon > 0f)
            {
                TitleIcon = WorldUi.AddIcon(fill.transform, "Title Icon", UiIcon.None, theme.Accent, style.TitleIcon);
                var iconRect = TitleIcon.rectTransform;
                iconRect.anchorMin = iconRect.anchorMax = new Vector2(0f, 1f);
                iconRect.pivot = new Vector2(0f, 0.5f);
                iconRect.anchoredPosition = new Vector2(pad, -(style.TitleInset + style.TitleBand - style.TitleGap) * 0.5f);
                // A line under the title band: the title, its icon and the badge read as a header, the content below.
                var divider = WorldUi.AddImage(fill.transform, "Divider", new Color(theme.Frame.r, theme.Frame.g, theme.Frame.b, 0.55f));
                divider.raycastTarget = false;
                WorldUi.Stretch(divider.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(pad, -style.TitleBand - 0.5f), new Vector2(-pad, -style.TitleBand + 0.5f));
            }

            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(fill.transform, false);
            Content = (RectTransform)content.transform;
            WorldUi.Stretch(Content, Vector2.zero, Vector2.one, new Vector2(pad, style.ContentBottom), new Vector2(-pad, -style.TitleBand));

            Body = WorldUi.AddText(Content, "Body", string.Empty, style.BodySize, theme.Body);
            WorldUi.Stretch(Body.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        }

        /// <summary>
        /// On a screen: the card's height in dp, as a sheet along the safe area's lower edge that leaves the camera view
        /// above it; 0 (the default) fills the safe area. A height the safe area cannot give fills it too.
        /// </summary>
        public float CardHeight { get; private set; }

        /// <summary>Sets <see cref="CardHeight"/> and fits the card to it (on a screen; a world panel keeps its size).</summary>
        public void SetCardHeight(float dp)
        {
            dp = Mathf.Max(0f, dp);
            if (Mathf.Approximately(CardHeight, dp)) return;
            CardHeight = dp;
            FitCard();
        }

        /// <summary>
        /// On a screen: the card fills the safe area less the style's margin, at most the style's width, centred; with a
        /// <see cref="CardHeight"/> the safe area can give, it is that high instead, on the safe area's lower edge.
        /// </summary>
        private void FitCard()
        {
            if (!OnScreen || Card == null || ScreenArea == null) return;
            float margin = Style.ScreenMargin;
            float width = Mathf.Max(1f, ScreenArea.SafeDp.width - 2f * margin);
            if (Style.MaxWidth > 0f) width = Mathf.Min(width, Style.MaxWidth);
            if (CardHeight > 0f && CardHeight < ScreenArea.SafeDp.height - 2f * margin)
            {
                Card.anchorMin = new Vector2(0.5f, 0f);
                Card.anchorMax = new Vector2(0.5f, 0f);
                Card.pivot = new Vector2(0.5f, 0f);
                Card.sizeDelta = new Vector2(width, CardHeight);
                Card.anchoredPosition = new Vector2(0f, margin);
                return;
            }
            Card.anchorMin = new Vector2(0.5f, 0f);
            Card.anchorMax = new Vector2(0.5f, 1f);
            Card.pivot = new Vector2(0.5f, 0.5f);
            Card.sizeDelta = new Vector2(width, -2f * margin);
            Card.anchoredPosition = Vector2.zero;
        }

        private void OnDestroy()
        {
            if (ScreenArea != null) ScreenArea.Changed -= FitCard;
        }

        /// <summary>
        /// Shows or hides the card. On a screen the rest of the canvas (the app's docked controls) stays as it is; in the
        /// world the card is the whole panel, so this is <see cref="SetContentVisible"/>.
        /// </summary>
        public void SetCardVisible(bool visible)
        {
            if (!OnScreen)
            {
                SetContentVisible(visible);
                return;
            }
            if (Card != null) Card.gameObject.SetActive(visible);
        }

        public void SetViewer(Transform viewer)
        {
            _viewer = viewer;
            _placed = false;
        }

        /// <summary>Shows <paramref name="icon"/> before the title (<see cref="UiIcon.None"/> hides it), moving the title to make room.</summary>
        public void SetTitleIcon(UiIcon icon)
        {
            if (TitleIcon == null || Title == null) return;
            TitleIcon.sprite = UiIcons.Get(icon);
            TitleIcon.enabled = icon != UiIcon.None;
            float shift = TitleIcon.enabled ? Style.TitleIcon + Style.TitleIcon * 0.45f : 0f;
            Title.rectTransform.offsetMin = new Vector2(Style.Padding + shift, Title.rectTransform.offsetMin.y);
        }

        /// <summary>
        /// Shows or hides everything on the panel. The panel's own object stays active, so components on it (its anchor)
        /// keep running; its buttons are inactive while hidden, so nothing can press them or find them.
        /// </summary>
        public void SetContentVisible(bool visible)
        {
            ContentVisible = visible;
            if (Canvas != null) Canvas.enabled = visible;
            foreach (Transform child in transform) child.gameObject.SetActive(visible);
        }

        /// <summary>
        /// Moves the panel in front of the viewer at once (a panel on a screen stays where it is). A tracked camera sits at
        /// its parent's origin until its first pose arrives, which on a floor-level headset is the floor, so a panel placed
        /// that early is placed once more when the pose arrives (while <see cref="autoPlace"/> is on).
        /// </summary>
        public void PlaceInFront()
        {
            if (OnScreen || _viewer == null) return;
            ComputeTarget(out _targetPosition, out _targetRotation);
            transform.SetPositionAndRotation(_targetPosition, _targetRotation);
            _velocity = Vector3.zero;
            _placed = true;
            _placedBeforePose = !HasPose(_viewer);
        }

        private void LateUpdate()
        {
            if (OnScreen) return;
            if (_viewer == null)
            {
                var main = Camera.main;
                if (main == null) return;
                _viewer = main.transform;
                if (Canvas != null && Canvas.worldCamera == null) Canvas.worldCamera = main;
            }
            if (!autoPlace) return;
            if (!_placed || (_placedBeforePose && HasPose(_viewer))) { PlaceInFront(); return; }
            if (!follow) return;

            Vector3 toPanel = transform.position - _viewer.position;
            Vector3 forward = Flatten(_viewer.forward);
            if (Vector3.Angle(Flatten(toPanel), forward) > followAngle || Mathf.Abs(toPanel.magnitude - distance) > 0.6f)
                ComputeTarget(out _targetPosition, out _targetRotation);

            transform.position = Vector3.SmoothDamp(transform.position, _targetPosition, ref _velocity, followTime);
            transform.rotation = Quaternion.Slerp(transform.rotation, _targetRotation, 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.01f, followTime) * 3f));
        }

        private void ComputeTarget(out Vector3 position, out Quaternion rotation)
        {
            Vector3 forward = Flatten(_viewer.forward);
            position = _viewer.position + forward * distance + Vector3.down * drop;
            // A world-space canvas is read from its -Z side, so its +Z points away from the viewer (as in
            // HandPanelPlacement.Facing). Turned round it is mirrored, and takes no mouse clicks or taps.
            rotation = Quaternion.LookRotation(position - _viewer.position, Vector3.up);
        }

        /// <summary>Whether the viewer has left its parent's origin or turned from it, as its first tracked pose makes it.</summary>
        private static bool HasPose(Transform viewer) =>
            viewer.localPosition != Vector3.zero || viewer.localRotation != Quaternion.identity;

        private static Vector3 Flatten(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude < 1e-6f ? Vector3.forward : v.normalized;
        }
    }
}
