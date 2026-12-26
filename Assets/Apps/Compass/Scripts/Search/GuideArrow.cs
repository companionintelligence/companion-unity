using Companion.Core.UI;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// The guide arrow: a flat arrow below the line of sight, turned towards the selected place, with its name and how far
    /// it is beside it. It follows the viewer and points along the ground, so turning until it points straight ahead faces
    /// the place. Hidden while nothing is selected or the session has no position and north.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GuideArrow : MonoBehaviour
    {
        /// <summary>Where it floats: ahead of the eyes and below them, metres.</summary>
        public const float AheadM = 0.75f;
        public const float BelowM = 0.42f;
        public const float LengthM = 0.16f;

        private GeoSession _session;
        private Transform _viewer;
        private Transform _arrow;
        private MeshRenderer _renderer;
        private Material _material;
        private Canvas _canvas;
        private Text _label;
        private float _nextText;
        internal WalkingRoute Route { get; set; }
        private bool _wide;

        /// <summary>The place it points to, or null.</summary>
        public Place Target { get; private set; }

        public bool IsShown => _arrow != null && _arrow.gameObject.activeSelf;

        internal bool HiddenByPanel { get; set; }

        /// <summary>How far the place is to the right of straight ahead, degrees (-180 to 180); 0 while hidden.</summary>
        public float TurnDeg { get; private set; }

        public static GuideArrow Create(GeoSession session, Camera viewer, UiTheme theme)
        {
            var go = new GameObject("Guide arrow");
            var guide = go.AddComponent<GuideArrow>();
            guide._session = session;
            guide._viewer = viewer != null ? viewer.transform : null;

            var arrow = new GameObject("Arrow", typeof(MeshFilter), typeof(MeshRenderer));
            arrow.transform.SetParent(go.transform, false);
            arrow.GetComponent<MeshFilter>().sharedMesh = ArrowMesh();
            guide._renderer = arrow.GetComponent<MeshRenderer>();
            Shader shader = Shader.Find("Sprites/Default");
            if (shader != null)
            {
                guide._material = new Material(shader) { name = "Compass guide arrow", color = theme.Accent };
                guide._renderer.sharedMaterial = guide._material;
            }
            guide._renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            guide._arrow = arrow.transform;

            guide._canvas = WorldUi.CreateCanvas("Guide label", new Vector2(334, 80), viewer, go.transform, WorldUi.PixelsPerMm(AheadM));
            var backdrop = WorldUi.AddImage(guide._canvas.transform, "Contrast", new Color(.025f, .10f, .12f, .94f));
            backdrop.raycastTarget = false;
            WorldUi.Stretch(backdrop.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            WorldUi.MakeRounded(backdrop, 16);
            guide._label = WorldUi.AddText(guide._canvas.transform, "Text", string.Empty, 25, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            guide._label.resizeTextForBestFit = true;
            guide._label.resizeTextMinSize = 17;
            guide._label.resizeTextMaxSize = 25;
            guide._label.raycastTarget = false;
            guide._label.supportRichText = false;
            WorldUi.Stretch(guide._label.rectTransform, Vector2.zero, Vector2.one, new Vector2(8, 2), new Vector2(-8, -2));
            guide._canvas.GetComponent<GraphicRaycaster>().enabled = false;
            arrow.SetActive(false);
            guide._canvas.gameObject.SetActive(false);
            return guide;
        }

        public void Point(Place place)
        {
            if (place == null || place.Id != Target?.Id) Route = null;
            Target = place;
            _nextText = 0f;
        }

        public void Clear() => Point(null);

        internal static float Cue(float turn)
        {
            if (Mathf.Abs(turn) < 6f) return 0;
            if (Mathf.Abs(turn) > 165f) return 180;
            return Mathf.Sign(turn) * (Mathf.Abs(turn) < 60f ? 45f : Mathf.Abs(turn) < 120f ? 90f : 135f);
        }

        // A head turn changes where the path is in view, never the upcoming manoeuvre.
        internal static string WalkingLabel(WalkingRoute route, string name, bool oriented, float turn)
        {
            string status;
            if (route.State == WalkingRoute.Status.Arrived) status = SearchPages.Short(name, 22) + " · Menu to finish";
            else if (route.State != WalkingRoute.Status.Walking) status = "Menu for steps";
            else if (!oriented) status = "Check north · Menu for steps";
            else if (Mathf.Abs(turn) > 40)
                status = (Mathf.Abs(turn) > 165 ? "Path behind you" : turn > 0 ? "Path on your right" : "Path on your left")
                    + " · " + Geodesy.FormatDistance(route.Total - route.Progress) + " left";
            else status = route.Summary + " left";
            return SearchPages.Short(route.Cue, 58) + "\n" + status;
        }

        private void LateUpdate()
        {
            bool show = !HiddenByPanel && Target != null && _viewer != null && _session != null && _session.Estimate.IsPlaced;
            if (_wide != (Route != null))
            {
                _wide = Route != null;
                ((RectTransform)_canvas.transform).sizeDelta = _wide ? new Vector2(414, 94) : new Vector2(334, 80);
                _nextText = 0;
            }
            double? yaw = _session?.ViewerBearingDeg;
            if (show && Route != null && Time.unscaledTime >= _nextText)
            {
                if (_session.DevicePosition is GeoPoint position)
                    Route.Locate(position, _session.Estimate.PositionSigmaM);
                else Route.Pause();
            }
            bool directional = show && (Route == null || (yaw.HasValue && Route.State == WalkingRoute.Status.Walking));
            if (_arrow.gameObject.activeSelf != directional) _arrow.gameObject.SetActive(directional);
            if (_canvas.gameObject.activeSelf != show) _canvas.gameObject.SetActive(show);
            if (!show)
            {
                TurnDeg = 0f;
                return;
            }
            Vector3 forward = _viewer.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-6f) forward = Vector3.forward;
            forward.Normalize();
            Vector3 eye = _viewer.position;
            Vector3 at = eye + forward * AheadM + Vector3.down * BelowM;
            transform.position = at;

            Vector3 toPlace = PlaceInWorld(Target) - eye;
            toPlace.y = 0f;
            if (toPlace.sqrMagnitude < 1e-6f) toPlace = forward;
            TurnDeg = Vector3.SignedAngle(forward, toPlace, Vector3.up);
            if (Route != null && yaw.HasValue)
                TurnDeg = Mathf.DeltaAngle((float)yaw.Value, (float)Route.Bearing);
            // Only the turn cue follows the viewer. Do not counter-rotate for each degree of head motion.
            _arrow.rotation = Quaternion.AngleAxis(Cue(TurnDeg), Vector3.up) * Quaternion.LookRotation(forward, Vector3.up);

            // The label stands above the arrow, facing the viewer.
            Transform card = _canvas.transform;
            card.position = at + Vector3.up * 0.087f;
            card.rotation = Quaternion.LookRotation(card.position - eye, Vector3.up);
            if (Time.unscaledTime >= _nextText)
            {
                _nextText = Time.unscaledTime + 0.15f;
                if (Route != null)
                {
                    _label.text = WalkingLabel(Route, Target.Name, yaw.HasValue, TurnDeg);
                    return;
                }
                GeoPoint? here = _session.DevicePosition;
                string distance = here.HasValue
                    ? " · " + Geodesy.FormatDistance(Geodesy.HaversineDistanceM(here.Value.LatitudeDeg, here.Value.LongitudeDeg, Target.LatitudeDeg, Target.LongitudeDeg))
                    : string.Empty;
                string turn = Mathf.Abs(TurnDeg) < 6 ? "Straight ahead" : Mathf.Abs(TurnDeg) > 165 ? "Turn around" :
                    $"{Mathf.Abs(TurnDeg):0}° {(TurnDeg > 0 ? "right" : "left")}";
                string bearing = here.HasValue ? $"  ·  {Geodesy.BearingDeg(here.Value.LatitudeDeg, here.Value.LongitudeDeg, Target.LatitudeDeg, Target.LongitudeDeg):000}°" : "";
                _label.text = SearchPages.Short(Target.Name, 20) + distance + "\n" + turn + bearing;
            }
        }

        /// <summary>The place in the world, at the viewer's eye height (its own height is not known here).</summary>
        private Vector3 PlaceInWorld(Place place)
        {
            Vec3d enu = _session.Registration.GeodeticToEnu(place.Point);
            Transform root = _session.ContentRoot;
            Vector3 world = root.TransformPoint(new Vector3((float)enu.X, (float)enu.Y, (float)enu.Z));
            world.y = _viewer.position.y;
            return world;
        }

        private void OnDestroy()
        {
            if (_material != null) Destroy(_material);
        }

        /// <summary>A flat arrow along +z, 16 cm long: a shaft and a head, both faces drawn.</summary>
        private static Mesh ArrowMesh()
        {
            float l = LengthM, w = 0.025f, head = 0.07f, headW = 0.065f;
            var mesh = new Mesh { name = "Guide arrow" };
            mesh.vertices = new[]
            {
                new Vector3(-w / 2, 0, -l / 2), new Vector3(w / 2, 0, -l / 2), new Vector3(w / 2, 0, l / 2 - head), new Vector3(-w / 2, 0, l / 2 - head),
                new Vector3(-headW / 2, 0, l / 2 - head), new Vector3(headW / 2, 0, l / 2 - head), new Vector3(0, 0, l / 2),
            };
            mesh.triangles = new[] { 0, 3, 2, 0, 2, 1, 4, 6, 5 };
            mesh.colors = new[] { Color.white, Color.white, Color.white, Color.white, Color.white, Color.white, Color.white };
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
