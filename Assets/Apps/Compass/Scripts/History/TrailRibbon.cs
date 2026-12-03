using System;
using System.Collections.Generic;
using Companion.Geo;
using Companion.Geo.History;
using Companion.Geo.Unity;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// The user's trail drawn as a ribbon on the ground around them: a flat strip through each point of
    /// <c>positionTrack</c>, shaded from faint (the window's start) to bright (its end). It lies in the geo session's
    /// east-up-north content, so it stays put as the user walks, and is laid out again when the floating origin moves. A
    /// jump longer than <see cref="BreakAfterM"/> or a gap longer than <see cref="BreakAfter"/> starts a new strip rather
    /// than a line across places never walked. Hidden until the session has a position and north; a trail given before
    /// the first position is laid out as soon as there is one.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class TrailRibbon : MonoBehaviour
    {
        public const float WidthM = 0.35f;
        /// <summary>Farther out the ribbon widens with its distance from the viewer, so it stays about 0.2 degrees wide.</summary>
        public const float WidthPerMetre = 0.004f;
        /// <summary>Above the ground, so the ribbon does not flicker against a floor plane drawn at the same height.</summary>
        public const float LiftM = 0.02f;
        public const double BreakAfterM = 300;
        public static readonly TimeSpan BreakAfter = TimeSpan.FromMinutes(30);
        /// <summary>Points closer than this to the last one kept add nothing.</summary>
        public const double MinStepM = 0.3;

        private GeoSession _session;
        private Func<float> _groundY;
        private Color _colour = Color.white;
        private readonly List<TrailPoint> _points = new List<TrailPoint>();
        private Mesh _mesh;
        private MeshRenderer _renderer;
        private Material _material;
        private Vector3 _viewerAtBuild;
        private bool _waitingForPosition;

        /// <summary>The points shown (after the server's limit), and how many strips they make.</summary>
        public int PointCount => _points.Count;
        public int StripCount { get; private set; }
        public int VertexCount => _mesh != null ? _mesh.vertexCount : 0;
        public bool IsShown => _points.Count > 0;

        /// <summary>The points came before the session had a position: they are laid out once it has one.</summary>
        public bool WaitingForPosition => _waitingForPosition;

        /// <summary>
        /// A ribbon under <paramref name="session"/>'s content root. <paramref name="groundY"/> gives the ground's height in
        /// that frame (metres, east-up-north) when the ribbon is laid out.
        /// </summary>
        public static TrailRibbon Create(GeoSession session, Func<float> groundY, Color colour)
        {
            var go = new GameObject("Trail ribbon", typeof(MeshFilter), typeof(MeshRenderer));
            go.transform.SetParent(session.ContentRoot, false);
            var ribbon = go.AddComponent<TrailRibbon>();
            ribbon._session = session;
            ribbon._groundY = groundY;
            ribbon._colour = colour;
            ribbon._mesh = new Mesh { name = "Trail" };
            ribbon._mesh.MarkDynamic();
            go.GetComponent<MeshFilter>().sharedMesh = ribbon._mesh;
            ribbon._renderer = go.GetComponent<MeshRenderer>();
            Shader shader = Shader.Find("Sprites/Default");
            if (shader != null)
            {
                // Sprites/Default: unlit, vertex colours with alpha, both faces, in every build (always included).
                ribbon._material = new Material(shader) { name = "Compass trail" };
                ribbon._renderer.sharedMaterial = ribbon._material;
            }
            ribbon._renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ribbon._renderer.receiveShadows = false;
            session.OriginMoved += ribbon.Rebuild;
            return ribbon;
        }

        public void Show(IReadOnlyList<TrailPoint> points)
        {
            _points.Clear();
            if (points != null) _points.AddRange(points);
            _points.Sort((a, b) => a.StartUtc.CompareTo(b.StartUtc));
            Rebuild();
        }

        public void Hide()
        {
            _points.Clear();
            Rebuild();
        }

        private void OnDestroy()
        {
            if (_session != null) _session.OriginMoved -= Rebuild;
            if (_mesh != null) Destroy(_mesh);
            if (_material != null) Destroy(_material);
        }

        private void LateUpdate()
        {
            // The first fix makes the floating origin without moving it, so OriginMoved never comes for it: a trail drawn
            // before the first position stayed empty until the origin next moved, 1 km later (code review, 2026-12-02).
            if (_waitingForPosition && _session != null && _session.Estimate.HasPosition) Rebuild();
            if (_renderer != null) _renderer.enabled = _points.Count > 1 && _session != null && _session.Estimate.IsPlaced;
        }

        /// <summary>
        /// Lays the ribbon out again from its points, in the content root's current frame. Without a position yet it waits
        /// for one (<see cref="WaitingForPosition"/>).
        /// </summary>
        public void Rebuild()
        {
            if (_mesh == null) return;
            _mesh.Clear();
            StripCount = 0;
            _waitingForPosition = false;
            if (_points.Count < 2 || _session == null) return;
            if (!_session.Estimate.HasPosition)
            {
                _waitingForPosition = true;
                return;
            }

            float ground = (_groundY != null ? _groundY() : 0f) + LiftM;
            // Where the viewer stands in the content frame, for the widths.
            Vector3 viewer = _session.viewer != null ? transform.parent.InverseTransformPoint(_session.viewer.position) : Vector3.zero;
            viewer.y = ground;
            _viewerAtBuild = viewer;
            DateTime first = _points[0].StartUtc, last = _points[_points.Count - 1].EndUtc;
            double span = Math.Max(1, (last - first).TotalSeconds);

            var vertices = new List<Vector3>(_points.Count * 2);
            var colours = new List<Color>(_points.Count * 2);
            var triangles = new List<int>(_points.Count * 6);
            var strip = new List<(Vector3 at, float t)>();
            TrailPoint? previous = null;
            foreach (TrailPoint p in _points)
            {
                Vec3d enu = _session.Registration.GeodeticToEnu(new GeoPoint(p.LatitudeDeg, p.LongitudeDeg, 0));
                var at = new Vector3((float)enu.X, ground, (float)enu.Z);
                float t = (float)((p.StartUtc - first).TotalSeconds / span);
                if (previous.HasValue)
                {
                    double step = Geodesy.HaversineDistanceM(previous.Value.LatitudeDeg, previous.Value.LongitudeDeg, p.LatitudeDeg, p.LongitudeDeg);
                    bool broken = step > BreakAfterM || p.StartUtc - previous.Value.EndUtc > BreakAfter;
                    if (broken)
                    {
                        AddStrip(strip, vertices, colours, triangles);
                        strip.Clear();
                    }
                    else if (step < MinStepM)
                    {
                        continue;
                    }
                }
                strip.Add((at, t));
                previous = p;
            }
            AddStrip(strip, vertices, colours, triangles);

            if (vertices.Count > 65000) _mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            _mesh.SetVertices(vertices);
            _mesh.SetColors(colours);
            _mesh.SetTriangles(triangles, 0);
            _mesh.RecalculateBounds();
        }

        /// <summary>One strip: two vertices per point, mitred where it turns, faint at the window's start.</summary>
        private void AddStrip(List<(Vector3 at, float t)> strip, List<Vector3> vertices, List<Color> colours, List<int> triangles)
        {
            if (strip.Count < 2) return;
            StripCount++;
            int start = vertices.Count;
            for (int i = 0; i < strip.Count; i++)
            {
                Vector3 before = strip[Mathf.Max(0, i - 1)].at, after = strip[Mathf.Min(strip.Count - 1, i + 1)].at;
                Vector3 along = after - before;
                along.y = 0f;
                if (along.sqrMagnitude < 1e-8f) along = Vector3.forward;
                float width = Mathf.Max(WidthM, Vector3.Distance(strip[i].at, _viewerAtBuild) * WidthPerMetre);
                Vector3 side = Vector3.Cross(Vector3.up, along.normalized) * (width * 0.5f);
                Color c = _colour;
                c.a = Mathf.Lerp(0.25f, 0.9f, strip[i].t);
                vertices.Add(strip[i].at - side);
                vertices.Add(strip[i].at + side);
                colours.Add(c);
                colours.Add(c);
            }
            for (int i = 0; i < strip.Count - 1; i++)
            {
                int a = start + 2 * i;
                triangles.Add(a);
                triangles.Add(a + 2);
                triangles.Add(a + 1);
                triangles.Add(a + 1);
                triangles.Add(a + 2);
                triangles.Add(a + 3);
            }
        }
    }
}
