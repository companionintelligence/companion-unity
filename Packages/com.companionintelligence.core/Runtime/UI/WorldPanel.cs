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

        public PanelStyle(float frame, float padding, float titleBand, float titleInset, float titleGap, float contentBottom,
                          int titleSize, int bodySize, float pixelsPerMm, float cornerRadius = 0f, float titleIcon = 0f,
                          float readingDistance = 0.8f)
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
    }

    /// <summary>
    /// A titled card in the world: a frame, a fill, a title and a body text, sized in millimetres. By itself it starts in
    /// front of the viewer and follows lazily: it moves back in front only when the viewer has turned away by more
    /// than <see cref="followAngle"/>, so it can be read without chasing the head. On headsets the apps hold it above a
    /// hand instead (Companion.Core.XR's HandPanelAnchor), which turns <see cref="autoPlace"/> off.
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

        private Transform _viewer;
        private Vector3 _targetPosition;
        private Quaternion _targetRotation;
        private Vector3 _velocity;
        private bool _placed;

        /// <summary>Makes a panel for the given display and viewer, with the original measurements.</summary>
        public static WorldPanel Create(string name, Vector2 sizeMm, DisplayKind display, Camera viewer) =>
            Create(name, sizeMm, display, viewer, PanelStyle.Wide);

        /// <summary>Makes a panel for the given display and viewer, measured by <paramref name="style"/>.</summary>
        public static WorldPanel Create(string name, Vector2 sizeMm, DisplayKind display, Camera viewer, PanelStyle style)
        {
            var theme = UiTheme.For(display);
            var canvas = WorldUi.CreateCanvas(name, sizeMm, viewer, null, style.PixelsPerMm);
            var panel = canvas.gameObject.AddComponent<WorldPanel>();
            panel.Canvas = canvas;
            panel.Theme = theme;
            panel.Style = style;
            panel._viewer = viewer != null ? viewer.transform : null;

            float frame = style.Frame;
            var frameImage = WorldUi.AddImage(canvas.transform, "Frame", theme.Frame);
            var fill = WorldUi.AddImage(canvas.transform, "Fill", theme.Panel);
            WorldUi.Stretch(fill.rectTransform, Vector2.zero, Vector2.one, new Vector2(frame, frame), new Vector2(-frame, -frame));
            if (style.CornerRadius > 0f)
            {
                WorldUi.MakeRounded(frameImage, style.CornerRadius);
                WorldUi.MakeRounded(fill, Mathf.Max(0.5f, style.CornerRadius - frame));
            }
            panel.Fill = fill;
            // On an additive display the dark fill reads as clear, so the bright frame and text carry the panel.

            float pad = style.Padding;
            panel.Title = WorldUi.AddText(fill.transform, "Title", name, style.TitleSize, theme.Title, TextAnchor.MiddleLeft, FontStyle.Bold);
            WorldUi.Stretch(panel.Title.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(pad, -style.TitleBand + style.TitleGap), new Vector2(-pad, -style.TitleInset));
            if (style.TitleIcon > 0f)
            {
                panel.TitleIcon = WorldUi.AddIcon(fill.transform, "Title Icon", UiIcon.None, theme.Accent, style.TitleIcon);
                var iconRect = panel.TitleIcon.rectTransform;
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
            panel.Content = (RectTransform)content.transform;
            WorldUi.Stretch(panel.Content, Vector2.zero, Vector2.one, new Vector2(pad, style.ContentBottom), new Vector2(-pad, -style.TitleBand));

            panel.Body = WorldUi.AddText(panel.Content, "Body", string.Empty, style.BodySize, theme.Body);
            WorldUi.Stretch(panel.Body.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            return panel;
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

        /// <summary>Moves the panel in front of the viewer at once.</summary>
        public void PlaceInFront()
        {
            if (_viewer == null) return;
            ComputeTarget(out _targetPosition, out _targetRotation);
            transform.SetPositionAndRotation(_targetPosition, _targetRotation);
            _velocity = Vector3.zero;
            _placed = true;
        }

        private void LateUpdate()
        {
            if (_viewer == null)
            {
                var main = Camera.main;
                if (main == null) return;
                _viewer = main.transform;
                if (Canvas != null && Canvas.worldCamera == null) Canvas.worldCamera = main;
            }
            if (!autoPlace) return;
            if (!_placed) { PlaceInFront(); return; }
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
            rotation = Quaternion.LookRotation(position - _viewer.position, Vector3.up);
        }

        private static Vector3 Flatten(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude < 1e-6f ? Vector3.forward : v.normalized;
        }
    }
}
