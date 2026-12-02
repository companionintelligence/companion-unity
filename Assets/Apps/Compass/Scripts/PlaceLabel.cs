using System;
using Companion.Core.UI;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>How a place is drawn, by how far it is.</summary>
    public enum PinBand
    {
        /// <summary>Within <see cref="PlaceLabel.NearM"/>: a true 3D pin at the place, a ring on the ground, a stem and the card on top.</summary>
        Near,
        /// <summary>Up to <see cref="PlaceLabel.FarM"/>: the card pulled in on its true bearing, with a short stem.</summary>
        Mid,
        /// <summary>Farther: a compact label on the horizon.</summary>
        Far,
    }

    /// <summary>
    /// A place in the world, drawn by its distance (<see cref="PinBand"/>):
    /// <list type="bullet">
    /// <item><b>Near (up to 50 m):</b> a 3D pin at the place itself. A ring lies on the ground there, a stem rises from it, and
    /// the card stands on the stem just above eye level. Where environment depth shows a real surface in front of
    /// the pin, the pin fades.</item>
    /// <item><b>Mid (up to 2 km):</b> the card pulled in to the render distance on its true bearing, scaled to look the size
    /// it would there, with a short stem below it.</item>
    /// <item><b>Far:</b> a compact label (the name and the distance) on a ring at the horizon.</item>
    /// </list>
    /// Labels that share a bearing stack upwards; a stacked card has a leader line down to its place's line of sight. The
    /// camera's far plane is 200 m, so nothing is drawn farther than the render distance.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public sealed class PlaceLabel : MonoBehaviour
    {
        public const float NearM = 50f;
        public const float FarM = 2000f;

        /// <summary>The label's size at 1 m, in millimetres: about 13 degrees wide whatever its distance.</summary>
        private static readonly Vector2 SizeMm = new Vector2(230, 64);
        private const float StackSpacing = 1.15f;
        /// <summary>A far label is this much smaller.</summary>
        private const float FarScale = 0.6f;

        /// <summary>
        /// How far apart in bearing two labels can be and still overlap: a card's width (230 mm at 1 m, about 13°).
        /// Compass stacks labels closer than this; at 6° the 2026-12-01 simulator test found cards beside each other
        /// covering half of one another.
        /// </summary>
        public static readonly float CardWidthDeg = 2f * Mathf.Atan(SizeMm.x / 2000f) * Mathf.Rad2Deg;

        /// <summary>
        /// A near or mid card's middle, in degrees above eye level, so it stands on its stem like a sign. It is an angle
        /// rather than a height in metres, so cards stacked on one bearing at different distances (memories 3 m and 6 m
        /// away) sit one above the other instead of covering each other, as 0.3 m above the eyes made them do.
        /// </summary>
        public const float CardAboveEyeDeg = 1f;

        /// <summary>
        /// Degrees between stacked cards: a little more than a card's height (64 mm at 1 m). With far labels at eye level
        /// and the others <see cref="CardAboveEyeDeg"/> higher, no two levels of one stack overlap, whatever their bands.
        /// </summary>
        public static readonly float StackStepDeg = StackSpacing * Mathf.Atan(SizeMm.y / 1000f) * Mathf.Rad2Deg;
        /// <summary>A near pin's card is never drawn nearer than this, so it is never larger than about 1 m across.</summary>
        private const float NearestCardM = 2f;
        public const float RingRadiusM = 0.35f;
        /// <summary>A surface this much in front of a near pin hides it.</summary>
        public const float OcclusionMarginM = 0.3f;
        public const float HiddenAlpha = 0.3f;

        private static Material s_lineMaterial;

        private GeoAnchor _anchor;
        private Canvas _canvas;
        private CanvasGroup _group;
        private Image _strip;
        private Image _fill;
        private Text _title;
        private Text _subtitle;
        private Transform _viewer;
        private float _renderDistance;
        private int _stack;
        private float _nextTextTime;
        private float _nextOcclusion;
        private GeoSession _session;
        private UiTheme _theme;
        private Func<float> _groundY;
        private IDepthSource _depth;
        private LineRenderer _ring;
        private LineRenderer _stem;
        private LineRenderer _leader;
        private bool _selected;

        public Place Place { get; private set; }

        public event Action<PlaceLabel> Clicked;

        /// <summary>The band the label is drawn in now.</summary>
        public PinBand Band { get; private set; } = PinBand.Mid;

        /// <summary>True while environment depth shows a real surface in front of this near pin.</summary>
        public bool Hidden { get; private set; }

        /// <summary>The place's distance from the viewer along the ground, metres (as last drawn).</summary>
        public float DistanceM { get; private set; }

        /// <summary>The card, the ring, the stem and the leader line (tests read where they are).</summary>
        public Transform Card => _canvas != null ? _canvas.transform : null;
        public LineRenderer Ring => _ring;
        public LineRenderer Stem => _stem;
        public LineRenderer Leader => _leader;
        public int Stack => _stack;

        public bool Selected
        {
            get => _selected;
            set
            {
                _selected = value;
                if (_fill != null) _fill.color = value ? Color.Lerp(_theme.Panel, _theme.Accent, 0.45f) : _theme.Panel;
            }
        }

        public static PinBand BandFor(float distanceM) => distanceM <= NearM ? PinBand.Near : distanceM <= FarM ? PinBand.Mid : PinBand.Far;

        private static float TanDeg(float degrees) => Mathf.Tan(degrees * Mathf.Deg2Rad);

        /// <summary>A level bearing turned up by <paramref name="degrees"/>: a unit direction.</summary>
        private static Vector3 Raised(Vector3 bearing, float degrees)
        {
            float r = degrees * Mathf.Deg2Rad;
            return (bearing * Mathf.Cos(r) + Vector3.up * Mathf.Sin(r)).normalized;
        }

        public static PlaceLabel Create(GeoSession session, Place place, int stack, UiTheme theme, Camera viewer, float renderDistanceM,
            Func<float> groundY = null, IDepthSource depth = null)
        {
            var go = new GameObject("Label " + place.Name);
            var label = go.AddComponent<PlaceLabel>();
            label._session = session;
            label._theme = theme;
            label._viewer = viewer != null ? viewer.transform : null;
            label._renderDistance = renderDistanceM;
            label._groundY = groundY;
            label._depth = depth;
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
            _group = _canvas.gameObject.AddComponent<CanvasGroup>();
            WorldUi.AddImage(_canvas.transform, "Frame", _theme.Frame);
            _fill = WorldUi.AddImage(_canvas.transform, "Fill", _theme.Panel);
            WorldUi.Stretch(_fill.rectTransform, Vector2.zero, Vector2.one, new Vector2(2, 2), new Vector2(-2, -2));
            _strip = WorldUi.AddImage(_fill.transform, "Category", CategoryColour(Place.Category));
            WorldUi.Stretch(_strip.rectTransform, new Vector2(0, 0), new Vector2(0, 1), Vector2.zero, new Vector2(8, 0));
            _title = WorldUi.AddText(_fill.transform, "Name", Place.Name, 22, _theme.Title, TextAnchor.UpperLeft, FontStyle.Bold);
            WorldUi.Stretch(_title.rectTransform, new Vector2(0, 0.45f), new Vector2(1, 1), new Vector2(16, 0), new Vector2(-8, -6));
            _subtitle = WorldUi.AddText(_fill.transform, "Detail", string.Empty, 16, _theme.Body);
            WorldUi.Stretch(_subtitle.rectTransform, new Vector2(0, 0), new Vector2(1, 0.45f), new Vector2(16, 4), new Vector2(-8, 0));

            // The whole card is a button: a ray, a tap or a click picks the place.
            var button = _fill.gameObject.AddComponent<Button>();
            button.targetGraphic = _fill;
            button.onClick.AddListener(() => Clicked?.Invoke(this));

            Color colour = CategoryColour(Place.Category);
            _ring = Line("Ring", colour, 32, loop: true);
            _ring.alignment = LineAlignment.TransformZ;
            _stem = Line("Stem", colour, 2, loop: false);
            _leader = Line("Leader", _theme.Frame, 2, loop: false);
        }

        private LineRenderer Line(string name, Color colour, int points, bool loop)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.loop = loop;
            line.positionCount = points;
            line.numCapVertices = 0;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.startColor = line.endColor = colour;
            if (s_lineMaterial == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader != null) s_lineMaterial = new Material(shader) { name = "Compass pin lines" };
            }
            line.sharedMaterial = s_lineMaterial;
            line.enabled = false;
            return line;
        }

        private void LateUpdate()
        {
            if (_viewer == null || _canvas == null) return;
            Vector3 eye = _viewer.position;
            Vector3 place = transform.position;
            Vector3 flat = place - eye;
            flat.y = 0f;
            float distance = flat.magnitude;
            DistanceM = distance;
            // A place where the person stands has no bearing of its own: its card goes north (the content's +z), not where
            // the head turns, which would make it follow the eyes.
            if (distance < 0.01f) flat = _session.ContentRoot.TransformDirection(Vector3.forward);
            flat.y = 0f;
            Vector3 bearing = flat.sqrMagnitude < 1e-8f ? Vector3.forward : flat.normalized;
            Band = BandFor(distance);

            // Every card is placed by angle: its stack's level is a fixed number of degrees above the level below, so cards on
            // one bearing never cover each other whatever their distances or bands (see StackStepDeg).
            Vector3 position;
            Vector3 basePosition;
            float scale;
            float cardHeightM;
            switch (Band)
            {
                case PinBand.Near:
                {
                    float shown = Mathf.Max(NearestCardM, distance);
                    scale = shown;
                    cardHeightM = SizeMm.y * WorldUi.MetresPerUnit * scale;
                    Vector3 ground = GroundUnder(place);
                    // Never nearer than NearestCardM: a pin closer than that, such as one where the person stands, has its card
                    // that far out on its bearing; at the place itself the card stood in their face once cards went by angle.
                    Vector3 foot = distance >= NearestCardM ? place : eye + bearing * shown;
                    basePosition = new Vector3(foot.x, eye.y + shown * TanDeg(CardAboveEyeDeg), foot.z);
                    position = new Vector3(foot.x, eye.y + shown * TanDeg(CardAboveEyeDeg + _stack * StackStepDeg), foot.z);
                    DrawRing(ground, shown);
                    DrawLine(_stem, new Vector3(foot.x, ground.y, foot.z), position - Vector3.up * (cardHeightM * 0.5f), shown);
                    break;
                }
                case PinBand.Mid:
                {
                    float shown = Mathf.Min(distance, _renderDistance);
                    // The same angular size at any distance, a little smaller the further the place is.
                    float far = Mathf.Clamp01(Mathf.Log10(Mathf.Max(1f, distance / 100f)) / 2f);
                    scale = shown * Mathf.Lerp(1f, FarScale, far);
                    cardHeightM = SizeMm.y * WorldUi.MetresPerUnit * scale;
                    // On the true bearing, pulled in to the render distance, just above the horizon like the near cards.
                    basePosition = eye + Raised(bearing, CardAboveEyeDeg) * shown;
                    position = eye + Raised(bearing, CardAboveEyeDeg + _stack * StackStepDeg) * shown;
                    _ring.enabled = false;
                    // A short stem under the card: half the card's height.
                    Vector3 bottom = position - Vector3.up * (cardHeightM * 0.5f);
                    DrawLine(_stem, bottom, bottom - Vector3.up * (cardHeightM * 0.5f), shown);
                    break;
                }
                default:
                {
                    // On the horizon: at eye level on the true bearing, compact, whatever the place's height.
                    float shown = _renderDistance;
                    scale = shown * FarScale;
                    cardHeightM = SizeMm.y * WorldUi.MetresPerUnit * scale;
                    basePosition = eye + bearing * shown;
                    position = eye + Raised(bearing, _stack * StackStepDeg) * shown;
                    _ring.enabled = false;
                    _stem.enabled = false;
                    break;
                }
            }

            Transform card = _canvas.transform;
            card.position = position;
            card.rotation = Quaternion.LookRotation(position - eye, Vector3.up);
            card.localScale = Vector3.one * (WorldUi.MetresPerUnit * scale / Mathf.Max(1e-4f, transform.lossyScale.x));

            // A stacked card's leader line goes down to where its place's own card would sit.
            if (_stack > 0)
            {
                Vector3 bottom = position - Vector3.up * (cardHeightM * 0.5f);
                Vector3 baseTop = basePosition + Vector3.up * (cardHeightM * 0.5f);
                DrawLine(_leader, bottom, Vector3.Lerp(bottom, baseTop, 0.85f), Vector3.Distance(eye, position));
            }
            else
            {
                _leader.enabled = false;
            }

            UpdateOcclusion(position, cardHeightM);

            if (Time.unscaledTime >= _nextTextTime)
            {
                _nextTextTime = Time.unscaledTime + 0.5f;
                _subtitle.text = Detail();
            }
        }

        /// <summary>The ground under a point, in the world: the height the app's ground model gives, under the place.</summary>
        private Vector3 GroundUnder(Vector3 place)
        {
            Transform root = _session.ContentRoot;
            Vector3 local = root.InverseTransformPoint(place);
            float groundY = _groundY != null ? _groundY() : local.y - _session.eyeHeightM;
            // A place with a known height above the ground (a peak's ele, with a trusted vertical fix) keeps its own.
            if (!_anchor.eyeLevel && Place.AltitudeM.HasValue) groundY = local.y;
            return root.TransformPoint(new Vector3(local.x, groundY, local.z));
        }

        private void DrawRing(Vector3 centre, float seenFrom)
        {
            _ring.enabled = true;
            Transform ringTransform = _ring.transform;
            ringTransform.position = centre + Vector3.up * 0.02f;
            // Its z axis up: TransformZ alignment lays the line flat on the ground.
            ringTransform.rotation = Quaternion.LookRotation(Vector3.up, Vector3.forward);
            float width = Mathf.Max(0.02f, seenFrom * 0.004f);
            _ring.startWidth = _ring.endWidth = width;
            for (int i = 0; i < _ring.positionCount; i++)
            {
                float a = i * Mathf.PI * 2f / _ring.positionCount;
                _ring.SetPosition(i, ringTransform.position + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * RingRadiusM);
            }
        }

        private static void DrawLine(LineRenderer line, Vector3 from, Vector3 to, float seenFrom)
        {
            line.enabled = true;
            line.startWidth = line.endWidth = Mathf.Max(0.004f, seenFrom * 0.0025f);
            line.SetPosition(0, from);
            line.SetPosition(1, to);
        }

        /// <summary>A near pin behind a real surface (environment depth) fades; other bands never do.</summary>
        private void UpdateOcclusion(Vector3 cardPosition, float cardHeightM)
        {
            if (Band != PinBand.Near || _depth == null)
            {
                SetHidden(false);
                return;
            }
            if (Time.unscaledTime < _nextOcclusion) return;
            _nextOcclusion = Time.unscaledTime + 0.2f;
            DepthSnapshot snapshot = _depth.Latest;
            if (snapshot == null)
            {
                SetHidden(false);
                return;
            }
            // The pin's stem halfway up, and the card: hidden when the surface stands in front of both.
            Vector3 stemMiddle = Vector3.Lerp(GroundUnder(transform.position), cardPosition, 0.5f);
            SetHidden(snapshot.Hides(stemMiddle, OcclusionMarginM) && snapshot.Hides(cardPosition, OcclusionMarginM));
        }

        private void SetHidden(bool hidden)
        {
            if (Hidden == hidden) return;
            Hidden = hidden;
            float alpha = hidden ? HiddenAlpha : 1f;
            if (_group != null) _group.alpha = alpha;
            foreach (LineRenderer line in new[] { _ring, _stem, _leader })
            {
                Color c = line.startColor;
                c.a = alpha;
                line.startColor = line.endColor = c;
            }
        }

        private string Detail()
        {
            GeoPoint? here = _session.DevicePosition;
            string distance = here.HasValue
                ? Geodesy.FormatDistance(Geodesy.HaversineDistanceM(here.Value.LatitudeDeg, here.Value.LongitudeDeg, Place.LatitudeDeg, Place.LongitudeDeg))
                : string.Empty;
            // A far label is compact: how far, and nothing else.
            if (Band == PinBand.Far) return distance;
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
