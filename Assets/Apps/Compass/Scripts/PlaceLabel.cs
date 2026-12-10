using System;
using Companion.Core.UI;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// A place's label in the world: its name, how far it is and what it is, facing the viewer. The label hangs from a
    /// <see cref="GeoAnchor"/> at the place's position. A place further than the render distance is drawn at that
    /// distance in its true direction, scaled up so it looks the same size as it would far away: the camera's far plane
    /// is 200 m, and a label 8 km away would be a speck anyway. Labels stack upwards when they share a bearing.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public sealed class PlaceLabel : MonoBehaviour
    {
        /// <summary>The label's size at 1 m, in millimetres: about 13 degrees wide whatever its distance.</summary>
        private static readonly Vector2 SizeMm = new Vector2(230, 64);
        private const float StackSpacing = 1.15f;

        private GeoAnchor _anchor;
        private Canvas _canvas;
        private Image _strip;
        private Image _fill;
        private Text _title;
        private Text _subtitle;
        private CompassButtonFeedback _feedback;
        private Transform _viewer;
        private float _renderDistance;
        private int _stack;
        private float _nextTextTime;
        private GeoSession _session;
        private UiTheme _theme;
        private bool _selected;

        public Place Place { get; private set; }

        public event Action<PlaceLabel> Clicked;

        public bool Selected
        {
            set
            {
                _selected = value;
                if (_feedback != null) _feedback.SetSelected(value);
                else if (_fill != null) _fill.color = value ? Color.Lerp(_theme.Panel, _theme.Accent, 0.45f) : _theme.Panel;
            }
        }

        public static PlaceLabel Create(GeoSession session, Place place, int stack, UiTheme theme, Camera viewer, float renderDistanceM)
        {
            var go = new GameObject("Label " + place.Name);
            var label = go.AddComponent<PlaceLabel>();
            label._session = session;
            label._theme = theme;
            label._viewer = viewer != null ? viewer.transform : null;
            label._renderDistance = renderDistanceM;
            label.Place = place;
            label._stack = stack;
            label._anchor = go.AddComponent<GeoAnchor>();
            label._anchor.Attach(session, place.Point, atEyeLevel: !place.AltitudeM.HasValue || !session.Estimate.HeightKnown);
            label.BuildVisual(viewer);
            return label;
        }

        public void SetStack(int stack) => _stack = stack;

        private void BuildVisual(Camera viewer)
        {
            _canvas = WorldUi.CreateCanvas("Card", SizeMm, viewer, transform);
            WorldUi.AddImage(_canvas.transform, "Frame", _theme.Frame);
            _fill = WorldUi.AddImage(_canvas.transform, "Fill", _theme.Panel);
            WorldUi.Stretch(_fill.rectTransform, Vector2.zero, Vector2.one, new Vector2(2, 2), new Vector2(-2, -2));
            _strip = WorldUi.AddImage(_fill.transform, "Category", CategoryColour(Place.Category));
            WorldUi.Stretch(_strip.rectTransform, new Vector2(0, 0), new Vector2(0, 1), Vector2.zero, new Vector2(8, 0));
            var iconObject = new GameObject("Category icon", typeof(RectTransform));
            iconObject.transform.SetParent(_fill.transform, false);
            RectTransform iconRect = (RectTransform)iconObject.transform;
            iconRect.anchorMin = iconRect.anchorMax = new Vector2(0.07f, 0.69f);
            iconRect.pivot = new Vector2(0.5f, 0.5f);
            iconRect.sizeDelta = new Vector2(20f, 20f);
            CompassIconGraphic icon = iconObject.AddComponent<CompassIconGraphic>();
            icon.SetKind(CompassIconKind.Pin);
            icon.color = CategoryColour(Place.Category);
            icon.raycastTarget = false;
            _title = WorldUi.AddText(_fill.transform, "Name", Place.Name, 22, _theme.Title, TextAnchor.UpperLeft, FontStyle.Bold);
            WorldUi.Stretch(_title.rectTransform, new Vector2(0.19f, 0.45f), new Vector2(1, 1), Vector2.zero, new Vector2(-8, -6));
            _subtitle = WorldUi.AddText(_fill.transform, "Detail", string.Empty, 16, _theme.Body);
            WorldUi.Stretch(_subtitle.rectTransform, new Vector2(0, 0), new Vector2(1, 0.45f), new Vector2(16, 4), new Vector2(-8, 0));

            // The whole card is a button: a ray, a tap or a click picks the place.
            var button = _fill.gameObject.AddComponent<Button>();
            button.targetGraphic = _fill;
            button.transition = Selectable.Transition.None;
            button.onClick.AddListener(() => Clicked?.Invoke(this));
            var outline = _fill.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(_theme.Accent.r, _theme.Accent.g, _theme.Accent.b, 0f);
            outline.effectDistance = Vector2.zero;
            _feedback = _fill.gameObject.AddComponent<CompassButtonFeedback>();
            _feedback.Initialize(_fill, icon, _title, outline, _theme.Panel, CategoryColour(Place.Category));
            _feedback.SetSelected(_selected);
        }

        private void LateUpdate()
        {
            if (_viewer == null || _canvas == null) return;
            Vector3 eye = _viewer.position;
            Vector3 toPlace = transform.position - eye;
            float distance = toPlace.magnitude;
            if (distance < 0.01f) return;
            Vector3 direction = toPlace / distance;
            float shown = Mathf.Min(distance, _renderDistance);
            // The same angular size at any distance, a little smaller the further the place is.
            float far = Mathf.Clamp01(Mathf.Log10(Mathf.Max(1f, distance / 100f)) / 2f);
            float scale = shown * Mathf.Lerp(1f, 0.6f, far);
            Vector3 position = eye + direction * shown + Vector3.up * (_stack * SizeMm.y * WorldUi.MetresPerUnit * StackSpacing * scale);
            Transform card = _canvas.transform;
            card.position = position;
            card.rotation = Quaternion.LookRotation(position - eye, Vector3.up);
            card.localScale = Vector3.one * (WorldUi.MetresPerUnit * scale / Mathf.Max(1e-4f, transform.lossyScale.x));

            if (Time.unscaledTime >= _nextTextTime)
            {
                _nextTextTime = Time.unscaledTime + 0.5f;
                _subtitle.text = Detail();
            }
        }

        private string Detail()
        {
            GeoPoint? here = _session.DevicePosition;
            string distance = here.HasValue
                ? Geodesy.FormatDistance(Geodesy.HaversineDistanceM(here.Value.LatitudeDeg, here.Value.LongitudeDeg, Place.LatitudeDeg, Place.LongitudeDeg))
                : string.Empty;
            string what = Place.Description ?? string.Empty;
            if (Place.LowConfidence && !what.Contains("date unknown")) what += " · date unknown";
            return string.IsNullOrEmpty(distance) ? what : distance + "  ·  " + what;
        }

        /// <summary>Category colours: data, like Compass's dataPalette.ts, not theme colours.</summary>
        public static Color CategoryColour(string category)
        {
            switch (category)
            {
                case PlaceCategories.Memories: return UiTheme.Hex(0x8ff0d4);
                case PlaceCategories.Wikipedia: return UiTheme.Hex(0xe8e8e8);
                case PlaceCategories.Mountains: return UiTheme.Hex(0xc9a27a);
                case PlaceCategories.Lakes: return UiTheme.Hex(0x6fb7e8);
                case PlaceCategories.Cities: return UiTheme.Hex(0xf2c46d);
                case PlaceCategories.Parks: return UiTheme.Hex(0x7fd17a);
                case PlaceCategories.History: return UiTheme.Hex(0xd99a6c);
                case PlaceCategories.Medical: return UiTheme.Hex(0xf07f7f);
                case PlaceCategories.Airports: return UiTheme.Hex(0xb59cf0);
                default: return UiTheme.Hex(0xa8b8b2);
            }
        }
    }
}
