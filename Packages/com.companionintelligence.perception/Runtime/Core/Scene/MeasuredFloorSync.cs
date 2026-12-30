using System;
using System.Collections.Generic;
using Companion.Capture;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Scene
{
    /// <summary>Two deliberately placed points on one measured contour. Inputs and outputs are in scan metres.</summary>
    public sealed class MeasuredFloorSync
    {
        public const double MinimumDistance = 0.60;
        private readonly SceneGraph _graph;
        private readonly HashSet<ScenePlaneRecord> _stale = new HashSet<ScenePlaneRecord>();
        private readonly Vec3[] _points = new Vec3[2];
        private string _floorId;
        private int _count;
        private int _epoch;
        private bool _tracked;
        private bool _started;
        internal MeasuredFloorSync(SceneGraph graph) { _graph = graph; }

        public int Count
        {
            get
            {
                if (_count != 0 && !StillMeasured()) Reset();
                return _count;
            }
        }

        /// A lost or shifted frame cannot inherit either the pair or an old plane. Wait for a fresh runtime sample.
        public void Track(bool tracked, int epoch)
        {
            tracked &= epoch >= 0;
            if (_started && (_tracked && !tracked || epoch != _epoch))
            {
                Reset();
                _stale.Clear();
                foreach (var plane in _graph.Planes) _stale.Add(plane);
            }
            _started = true;
            _tracked = tracked;
            _epoch = epoch;
        }

        public bool Stale(ScenePlaneRecord plane) => _stale.Contains(plane);
        internal void Forget(ScenePlaneRecord plane, bool removed = false)
        {
            _stale.Remove(plane);
            if (removed && _floorId == plane.Id) Reset();
        }
        internal void Observe(ScenePlaneRecord plane)
        {
            if (_started && !_tracked) _stale.Add(plane);
        }

        private bool CurrentRoom()
        {
            if (!_tracked || _graph.Source != SceneGraph.MetaOpenXrSource || _stale.Count != 0) return false;
            foreach (var plane in _graph.Planes)
                if (plane.Epoch.HasValue && plane.Epoch.Value != _epoch) return false;
            return true;
        }

        public void Reset()
        {
            _count = 0;
            _floorId = null;
            Array.Clear(_points, 0, _points.Length);
        }

        public void Undo()
        {
            if (Count <= 1) Reset();
            else { _points[1] = default; _count = 1; }
        }

        public bool TryPoint(int index, out Vec3 point)
        {
            point = default;
            if (index < 0 || index >= Count) return false;
            point = _points[index];
            return true;
        }

        public bool TryHit(Vec3 origin, Vec3 direction, out Vec3 point, out string reason) =>
            Cast(origin, direction, out point, out _, out reason);

        public bool TryMark(Vec3 origin, Vec3 direction, out string reason)
        {
            if (!Cast(origin, direction, out Vec3 point, out string floorId, out reason)) return false;
            if (_count == 1 && new Vec3(point.X - _points[0].X, 0, point.Z - _points[0].Z).Length < MinimumDistance)
            { reason = "Aim at least 60 cm from the first point."; return false; }
            _points[_count++] = point;
            _floorId = floorId;
            return true;
        }

        private bool Cast(Vec3 origin, Vec3 direction, out Vec3 point, out string id, out string reason)
        {
            point = default;
            id = null;
            if (!_tracked) { reason = "Wait for tracking to return."; return false; }
            if (Count == 2) { reason = "Both points are set. Undo to move the second."; return false; }
            reason = "Look down to find a measured floor.";
            double? floor = _graph.FloorY;
            if (!CurrentRoom() || !floor.HasValue) return false;
            if (!origin.IsFinite || !direction.IsFinite || direction.Y >= -1e-6 || origin.Y <= floor.Value)
            { reason = "Point down at the floor."; return false; }
            Vec3 hit = origin + direction * ((floor.Value - origin.Y) / direction.Y);
            bool hasFloor = false;
            foreach (ScenePlaneRecord plane in _graph.Planes)
            {
                if (!Measured(plane, floor.Value) || _count != 0 && plane.Id != _floorId) continue;
                hasFloor = true;
                if (!Inside(plane.Outline, hit)) continue;
                point = hit;
                id = plane.Id;
                reason = "";
                return true;
            }
            if (hasFloor) reason = "Aim inside the measured floor.";
            return false;
        }

        private bool Measured(ScenePlaneRecord p, double floor)
        {
            if (!p.HasMeasuredBoundary || p.SemanticLabel != "floor" || p.RawSemanticLabel != "FLOOR" || p.Orientation != "horizontal" ||
                string.IsNullOrEmpty(p.Id) || Stale(p) || p.Epoch.HasValue && p.Epoch.Value != _epoch ||
                !PoseMath.IsRigid(p.Pose) || Math.Abs(p.Pose.Y - floor) > 0.001 ||
                p.Polygon.Count < 3 || p.Outline.Count != p.Polygon.Count || !(p.AreaM2 > 0.0001)) return false;
            var normal = SceneMath.Rotate(SceneMath.RotationOf(p.Pose), new Vec3(0, 1, 0));
            if (normal.Y < 0.999) return false;
            foreach (Vec3 v in p.Outline)
                if (!v.IsFinite || Math.Abs(v.Y - floor) > 0.02) return false;
            return true;
        }

        // Even-odd test, including a point on the edge. Do not fill concavities with a bounding rectangle.
        private static bool Inside(List<Vec3> polygon, Vec3 p)
        {
            if (!p.IsFinite) return false;
            bool inside = false;
            Vec3 a = polygon[polygon.Count - 1];
            foreach (Vec3 b in polygon)
            {
                double dx = b.X - a.X, dz = b.Z - a.Z;
                double x = p.X - a.X, z = p.Z - a.Z, along = x * dx + z * dz, length2 = dx * dx + dz * dz;
                if (length2 > 0 && along >= 0 && along <= length2 && Math.Abs(x * dz - z * dx) <= 1e-8 * Math.Sqrt(length2)) return true;
                if ((a.Z > p.Z) != (b.Z > p.Z) && p.X < a.X + dx * z / dz) inside = !inside;
                a = b;
            }
            return inside;
        }

        private bool StillMeasured()
        {
            double? y = _graph.FloorY;
            if (!CurrentRoom() || !y.HasValue) return false;
            foreach (var plane in _graph.Planes)
                if (plane.Id == _floorId && Measured(plane, y.Value) && Math.Abs(_points[0].Y - y.Value) <= 0.001 &&
                    Inside(plane.Outline, _points[0]) && (_count == 1 || Inside(plane.Outline, _points[1]))) return true;
            return false;
        }

        internal void WriteTo(JObject graph)
        {
            if (Count != 2) return;
            graph["epoch"] = _epoch;
            foreach (JToken plane in (JArray)graph["planes"]) plane["epoch"] = _epoch;
            Vec3 delta = _points[1] - _points[0];
            graph["syncAnchor"] = new JObject
            {
                ["label"] = "Sync point", ["epoch"] = _epoch,
                ["position"] = SceneJson.Vector(_points[0], 7),
                ["forward"] = SceneJson.Vector(new Vec3(delta.X, 0, delta.Z).Normalized(), 7),
            };
            graph["syncTarget"] = SceneJson.Vector(_points[1], 7);
        }
    }
}
