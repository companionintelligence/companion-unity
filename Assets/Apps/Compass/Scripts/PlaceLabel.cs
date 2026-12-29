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
    /// Every card wears its category (<see cref="PlaceStyle"/>): its frame in the category's colour and, at its left, the
    /// category's icon on that colour. A card is smaller (<see cref="DepthScale"/>) and, past 200 m, a little fainter
    /// (<see cref="HazeAlpha"/>) the farther its place is, so near and far places read apart before their distances do.
    /// Labels on a crowded bearing alternate above and below their base row, with leader lines back to their bearings. The
    /// camera's far plane is 200 m, so nothing is drawn farther than the render distance.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public sealed class PlaceLabel : MonoBehaviour
    {
        public const float NearM = 50f;
        public const float FarM = 2000f;

        /// <summary>The label's size at 1 m, in millimetres: about 9 degrees wide at its largest.</summary>
        private static readonly Vector2 SizeMm = new Vector2(156, 54);
        // Keep the original 64 mm vertical slot for a ray hit even as the visible card shrinks.
        private const float StackSpacing = 1.15f;
        private const float SlotHeightMm = 64f;

        /// <summary>
        /// The smallest a card gets (at <see cref="SmallestAtM"/> and beyond): 0.6 of its full size, the size horizon
        /// cards always had, so they are never harder to read or aim at than before.
        /// </summary>
        public const float FarScale = 0.6f;
        /// <summary>A card is its full size up to this distance, and shrinks steadily (by the log of the distance) to <see cref="FarScale"/>.</summary>
        public const float FullSizeToM = 20f;
        /// <summary>The far band's edge: every horizon label is the smallest size, and haze tells them apart.</summary>
        public const float SmallestAtM = FarM;
        /// <summary>
        /// Cards farther than this fade a little with distance, as far things do outdoors, to <see cref="FarthestAlpha"/> at
        /// <see cref="HazestAtM"/>; a selected card never does.
        /// </summary>
        public const float HazeFromM = 200f;
        public const float HazestAtM = 10000f;
        public const float FarthestAlpha = 0.75f;

        /// <summary>The card's border, in its category's colour.</summary>
        private const float FrameMm = 2f;
        /// <summary>The category's tile at the card's left: its icon on its colour.</summary>
        private const float TileMm = 24f;
        /// <summary>Where the card's words start, right of the tile.</summary>
        private const float TextLeftMm = 35f;

        /// <summary>
        /// How far apart in bearing two labels can be and still overlap: a card's width (156 mm at 1 m, about 9°).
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
        /// Degrees between stacked cards: a little more than a card's height (54 mm at 1 m). With far labels at eye level
        /// and the others <see cref="CardAboveEyeDeg"/> higher, no two levels of one stack overlap, whatever their bands.
        /// </summary>
        public static readonly float StackStepDeg = StackSpacing * Mathf.Atan(SlotHeightMm / 1000f) * Mathf.Rad2Deg;
        /// <summary>A near pin's card is never drawn nearer than this, so it is never larger than about 1 m across.</summary>
        private const float NearestCardM = 2f;

        // Keep the first card nearest its bearing and share the space above and below it, as in native iOS.
        // Stack is a priority slot, not a signed angle. Slot 0, 1, 2, 3 maps to row 0, +1, -1, +2.
        internal static float RowOffsetDeg(int slot) =>
            ((slot + 1) / 2) * (slot % 2 == 0 ? -StackStepDeg : StackStepDeg);
        public const float RingRadiusM = 0.35f;
        /// <summary>A surface this much in front of a near pin hides it.</summary>
        public const float OcclusionMarginM = 0.3f;
        public const float HiddenAlpha = 0.3f;

        private static Material s_lineMaterial;

        private GeoAnchor _anchor;
        private Canvas _canvas;
        private CanvasGroup _group;
        private Image _tile;
        private Image _fill;
        private Text _title;
        private Text _subtitle;
        private Text _distance;
        private float _alpha = 1f;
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

        internal void Preview(bool over)
        {
            if (!_title || !_fill) return;
            _title.text = SearchPages.Short(Place.Name, over ? 22 : 12);
            if (over) _fill.color = Color.Lerp(_theme.Panel, _theme.Accent, .65f);
            else Selected = _selected;
        }

        public static PinBand BandFor(float distanceM) => distanceM <= NearM ? PinBand.Near : distanceM <= FarM ? PinBand.Mid : PinBand.Far;

        /// <summary>
        /// How big a card is for its distance, as a share of its full angular size: 1 up to <see cref="FullSizeToM"/>, then
        /// smaller by the log of the distance down to <see cref="FarScale"/> at <see cref="SmallestAtM"/>, the far band's
        /// edge: each tenfold of distance takes 0.2 of the full size off. The whole range is spent on the distances one
        /// walks, where most places are: the old cards kept one size to 100 m and shrank only to 0.8 by 1 km, so a bench 30 m
        /// away and steps 960 m away looked alike (1 and 0.8; now 0.96 and 0.66).
        /// </summary>
        public static float DepthScale(float distanceM)
        {
            float t = Mathf.Log10(Mathf.Max(1f, distanceM / FullSizeToM)) / Mathf.Log10(SmallestAtM / FullSizeToM);
            return Mathf.Lerp(1f, FarScale, Mathf.Clamp01(t));
        }

        /// <summary>A card's opacity for its distance: 1 up to <see cref="HazeFromM"/>, then fading to <see cref="FarthestAlpha"/> at <see cref="HazestAtM"/>.</summary>
        public static float HazeAlpha(float distanceM)
        {
            float t = Mathf.Log10(Mathf.Max(1f, distanceM / HazeFromM)) / Mathf.Log10(HazestAtM / HazeFromM);
            return Mathf.Lerp(1f, FarthestAlpha, Mathf.Clamp01(t));
        }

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

        // Reuse the world anchor only if its position and visual identity are unchanged. Even then,
        // presses and drags must see the latest address, hours, access and other non-visual metadata.
        internal bool TryRefresh(Place latest, int stack)
        {
            if (Place.Id != latest.Id || Place.LatitudeDeg != latest.LatitudeDeg || Place.LongitudeDeg != latest.LongitudeDeg ||
                Place.AltitudeM != latest.AltitudeM || Place.Name != latest.Name || PlaceStyle.Marker(Place) != PlaceStyle.Marker(latest))
                return false;
            Place = latest;
            SetStack(stack);
            return true;
        }

        /// <summary>
        /// The card's border in <paramref name="colour"/>: four edges round the fill, none under it. A whole rectangle behind
        /// the fill, as the panel has, showed through the fill's 8 % and more as a far card faded, and blending in linear
        /// space made that a tint: Wikipedia's white turned the card grey and memories' gold brown (2026-12-08).
        /// </summary>
        private void AddFrame(Color colour)
        {
            var frame = (RectTransform)new GameObject("Frame", typeof(RectTransform)).transform;
            frame.SetParent(_canvas.transform, false);
            WorldUi.Stretch(frame, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var edges = new[]
            {
                (min: new Vector2(0, 0), max: new Vector2(1, 0), offsetMin: Vector2.zero, offsetMax: new Vector2(0, FrameMm)),
                (min: new Vector2(0, 1), max: new Vector2(1, 1), offsetMin: new Vector2(0, -FrameMm), offsetMax: Vector2.zero),
                (min: new Vector2(0, 0), max: new Vector2(0, 1), offsetMin: new Vector2(0, FrameMm), offsetMax: new Vector2(FrameMm, -FrameMm)),
                (min: new Vector2(1, 0), max: new Vector2(1, 1), offsetMin: new Vector2(-FrameMm, FrameMm), offsetMax: new Vector2(0, -FrameMm)),
            };
            foreach (var edge in edges)
            {
                Image image = WorldUi.AddImage(frame, "Edge", colour);
                image.raycastTarget = false;
                WorldUi.Stretch(image.rectTransform, edge.min, edge.max, edge.offsetMin, edge.offsetMax);
            }
        }

        private void BuildVisual(Camera viewer)
        {
            _canvas = WorldUi.CreateCanvas("Card", SizeMm, viewer, transform);
            _group = _canvas.gameObject.AddComponent<CanvasGroup>();
            // The category shows before the words can be read, even on the horizon: the frame in its colour, and its tile
            // (its icon on its colour) at the card's left. It was an 8 mm strip down the left edge until 2026-12-08.
            Color colour = PlaceStyle.Colour(PlaceStyle.Marker(Place));
            AddFrame(colour);
            _fill = WorldUi.AddImage(_canvas.transform, "Fill", _theme.Panel);
            WorldUi.Stretch(_fill.rectTransform, Vector2.zero, Vector2.one, new Vector2(FrameMm, FrameMm), new Vector2(-FrameMm, -FrameMm));
            _tile = PlaceStyle.AddTile(_fill.transform, PlaceStyle.Marker(Place), TileMm);
            RectTransform tile = _tile.rectTransform;
            tile.anchorMin = tile.anchorMax = tile.pivot = new Vector2(0f, 0.5f);
            tile.anchoredPosition = new Vector2(5f, 10f);
            _title = WorldUi.AddText(_fill.transform, "Name", SearchPages.Short(Place.Name, 12), 22, _theme.Title, TextAnchor.UpperLeft, FontStyle.Bold);
            WorldUi.Stretch(_title.rectTransform, new Vector2(0, 0.45f), new Vector2(1, 1), new Vector2(TextLeftMm, 0), new Vector2(-5, -2));
            // A long name gets smaller rather than losing its end.
            _title.resizeTextForBestFit = true;
            _title.resizeTextMaxSize = 22;
            _title.resizeTextMinSize = 15;
            // The distance first, bold, in the title's colour, then what the place is (a far card: the distance alone, in Detail).
            _distance = WorldUi.AddText(_fill.transform, "Distance", string.Empty, 16, _theme.Title, TextAnchor.MiddleLeft, FontStyle.Bold);
            _distance.horizontalOverflow = HorizontalWrapMode.Overflow;
            WorldUi.Stretch(_distance.rectTransform, new Vector2(0, 0), new Vector2(0, 0.45f), new Vector2(5f, 2), new Vector2(5f, 0));
            _subtitle = WorldUi.AddText(_fill.transform, "Detail", string.Empty, 16, _theme.Body, TextAnchor.MiddleLeft);
            WorldUi.Stretch(_subtitle.rectTransform, new Vector2(0, 0), new Vector2(1, 0.45f), new Vector2(TextLeftMm, 4), new Vector2(-8, 0));
            // A long description gets smaller rather than losing its end, down to 12, where it is cut (the place's page has
            // all of it). Both lines are centred on one line, so the distance and a smaller description stay level.
            _subtitle.resizeTextForBestFit = true;
            _subtitle.resizeTextMaxSize = 16;
            _subtitle.resizeTextMinSize = 12;

            // The whole card is a button: a ray, a tap or a click picks the place.
            _fill.raycastPadding = new Vector4(-2f, -6f, -2f, -6f);
            var button = _fill.gameObject.AddComponent<Button>();
            button.targetGraphic = _fill;
            PinDrag.Attach(button);
            button.onClick.AddListener(() => Clicked?.Invoke(this));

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
                // Draw stems and rings before the transparent UI. Sorting both by distance painted a
                // nearby stem across the name on the lower card of a more distant place.
                if (shader != null) s_lineMaterial = new Material(shader)
                {
                    name = "Compass pin lines", renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent - 1,
                };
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

            float row = RowOffsetDeg(_stack);
            Vector3 position;
            Vector3 basePosition;
            float scale;
            float cardHeightM;
            switch (Band)
            {
                case PinBand.Near:
                {
                    float shown = Mathf.Max(NearestCardM, distance);
                    // Where the place is, a little smaller the farther it is (DepthScale).
                    scale = shown * DepthScale(distance);
                    cardHeightM = SizeMm.y * WorldUi.MetresPerUnit * scale;
                    Vector3 ground = GroundUnder(place);
                    // Never nearer than NearestCardM: a pin closer than that, such as one where the person stands, has its card
                    // that far out on its bearing; at the place itself the card stood in their face once cards went by angle.
                    Vector3 foot = distance >= NearestCardM ? place : eye + bearing * shown;
                    basePosition = new Vector3(foot.x, eye.y + shown * TanDeg(CardAboveEyeDeg), foot.z);
                    position = new Vector3(foot.x, eye.y + shown * TanDeg(CardAboveEyeDeg + row), foot.z);
                    DrawRing(ground, shown);
                    DrawLine(_stem, new Vector3(foot.x, ground.y, foot.z), position - Vector3.up * (cardHeightM * 0.5f), shown);
                    break;
                }
                case PinBand.Mid:
                {
                    float shown = Mathf.Min(distance, _renderDistance);
                    // Pulled in, but the size it would look from its true distance: smaller the farther it is (DepthScale).
                    scale = shown * DepthScale(distance);
                    cardHeightM = SizeMm.y * WorldUi.MetresPerUnit * scale;
                    // On the true bearing, pulled in to the render distance, just above the horizon like the near cards.
                    basePosition = eye + Raised(bearing, CardAboveEyeDeg) * shown;
                    position = eye + Raised(bearing, CardAboveEyeDeg + row) * shown;
                    _ring.enabled = false;
                    // A short stem under the card: half the card's height.
                    Vector3 bottom = position - Vector3.up * (cardHeightM * 0.5f);
                    DrawLine(_stem, bottom, bottom - Vector3.up * (cardHeightM * 0.5f), shown);
                    break;
                }
                default:
                {
                    // On the horizon: at eye level on the true bearing, whatever the place's height, at the smallest size
                    // (FarScale, by DepthScale); its haze tells it from nearer far places.
                    float shown = _renderDistance;
                    scale = shown * DepthScale(distance);
                    cardHeightM = SizeMm.y * WorldUi.MetresPerUnit * scale;
                    basePosition = eye + bearing * shown;
                    position = eye + Raised(bearing, row) * shown;
                    _ring.enabled = false;
                    _stem.enabled = false;
                    break;
                }
            }

            Transform card = _canvas.transform;
            card.position = position;
            card.rotation = Quaternion.LookRotation(position - eye, Vector3.up);
            card.localScale = Vector3.one * (WorldUi.MetresPerUnit * scale / Mathf.Max(1e-4f, transform.lossyScale.x));

            // Start from the edge facing the base row. A lower card must never draw a leader across its text.
            if (_stack > 0)
            {
                Vector3 halfHeight = Vector3.up * (Mathf.Sign(row) * cardHeightM * 0.5f);
                Vector3 start = position - halfHeight;
                DrawLine(_leader, start, Vector3.Lerp(start, basePosition + halfHeight, 0.85f), Vector3.Distance(eye, position));
            }
            else
            {
                _leader.enabled = false;
            }

            UpdateOcclusion(position, cardHeightM);
            ApplyAlpha(distance);

            if (Time.unscaledTime >= _nextTextTime)
            {
                _nextTextTime = Time.unscaledTime + 0.5f;
                UpdateText();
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

        private void SetHidden(bool hidden) => Hidden = hidden;

        /// <summary>
        /// The card's and its lines' opacity: faded behind a real surface (<see cref="HiddenAlpha"/>), and by distance
        /// (<see cref="HazeAlpha"/>) unless it is the selected place.
        /// </summary>
        private void ApplyAlpha(float distanceM)
        {
            float alpha = (Hidden ? HiddenAlpha : 1f) * (_selected ? 1f : HazeAlpha(distanceM));
            if (Mathf.Abs(alpha - _alpha) < 0.005f) return;
            _alpha = alpha;
            if (_group != null) _group.alpha = alpha;
            foreach (LineRenderer line in new[] { _ring, _stem, _leader })
            {
                Color c = line.startColor;
                c.a = alpha;
                line.startColor = line.endColor = c;
            }
        }

        /// <summary>
        /// The line under the name: the distance in bold, then what the place is. A far label is compact: the distance
        /// alone, in bold, in Detail.
        /// </summary>
        private void UpdateText()
        {
            GeoPoint? here = _session.DevicePosition;
            string distance = here.HasValue
                ? Geodesy.FormatDistance(Geodesy.HaversineDistanceM(here.Value.LatitudeDeg, here.Value.LongitudeDeg, Place.LatitudeDeg, Place.LongitudeDeg))
                : string.Empty;
            if (Band == PinBand.Far)
            {
                _distance.text = string.Empty;
                _subtitle.text = distance;
                _subtitle.fontStyle = FontStyle.Bold;
                _subtitle.rectTransform.offsetMin = new Vector2(5f, 2f);
                return;
            }
            string what = Place.Description ?? string.Empty;
            if (Place.AmenityLabel != null)
                what = Place.AmenityLabel == Place.Name ? string.Empty : Place.AmenityLabel;
            if (Place.LowConfidence && !what.Contains("date unknown")) what += " · date unknown";
            _distance.text = distance;
            _subtitle.text = what;
            _subtitle.fontStyle = FontStyle.Normal;
            float left = distance.Length > 0 ? 5f + _distance.preferredWidth + 6f : 5f;
            _subtitle.rectTransform.offsetMin = new Vector2(left, 2f);
        }

        /// <summary>A category's colour (<see cref="PlaceStyle.Colour"/>).</summary>
        public static Color CategoryColour(string category) => PlaceStyle.Colour(category);
    }
}
