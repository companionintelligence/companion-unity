using System;
using Companion.Capture;
using Companion.Perception;
using Companion.Perception.Scene;

namespace Companion.Apps.Scan
{
    /// Local review of one measured spot, using the depth lens and pose (not the RGB lens or the current
    /// head pose). A disagreement can be an obstruction. It never edits the plane or marks a room complete.
    internal sealed class ScanDepthGuide
    {
        public Vec3 Point { get; private set; }
        public Vec3 Normal { get; private set; }
        public bool Verified { get; private set; }
        public string Cue { get; private set; }

        private string _walk, _plane, _label, _semantic;
        private int _epoch, _sequence;
        private long? _timestamp;
        private Vec3 _origin;
        private double _expires;
        private int _version;

        private void Drop()
        {
            Cue = _plane = null;
            Verified = false;
            Point = Normal = default;
        }

        public void Tick(string walk, int epoch, bool tracked, double now)
        {
            if (_walk != walk || _epoch != epoch)
            {
                _walk = walk;
                _epoch = epoch;
                _sequence = 0;
                _timestamp = null;
                Drop();
            }
            if (!tracked || now >= _expires) Drop();
        }

        public void CheckMap(SceneGraph graph)
        {
            if (_plane == null) return;
            if (graph == null) { Drop(); return; }
            if (_version == graph.Version) return;
            _version = graph.Version;
            foreach (var p in graph.Planes)
                if (p.Id == _plane && p.SemanticLabel == _semantic && Current(graph, p, _epoch) &&
                    p.HasMeasuredBoundary && Math.Abs(Vec3.Dot(Up(p), Normal)) >= .995 &&
                    Math.Abs(Vec3.Dot(Up(p), Point - SceneMath.PositionOf(p.Pose))) <= .03 &&
                    Inside(p, Point, .07) && !Opening(graph, Point, _epoch)) return;
            Drop();
        }

        public void Observe(SceneGraph graph, string walk, int epoch, int sequence,
                            KeyframeDepthRecord depth, ushort[] mm, double now)
        {
            Tick(walk, epoch, true, now);
            if (string.IsNullOrEmpty(walk) || epoch < 0 || graph == null || depth == null || !depth.IsValid ||
                sequence <= _sequence || depth.TimestampNs <= _timestamp || mm == null ||
                mm.Length != (long)depth.Intrinsics.Width * depth.Intrinsics.Height) return;
            _sequence = sequence;
            if (depth.TimestampNs.HasValue) _timestamp = depth.TimestampNs;
            if (_plane != null)
            {
                CheckMap(graph);
                if (_plane == null || Verified) return;
            }

            var eye = SceneMath.PositionOf(depth.Pose);
            var forward = SceneMath.Rotate(SceneMath.RotationOf(depth.Pose), new Vec3(0, 0, -1));
            var ray = _plane == null ? forward : (Point - eye).Normalized();
            var nearest = FirstHit(graph, eye, ray, epoch, out var hit);
            if (_plane == null)
            {
                if (nearest == null || string.IsNullOrEmpty(nearest.Id) || !nearest.HasMeasuredBoundary ||
                    Vec3.Distance(eye, hit) > 6 || !Inside(nearest, hit, .07) || Opening(graph, hit, epoch)) return;
                switch (nearest.SemanticLabel)
                {
                    case "wall": _label = "Wall"; break;
                    case "floor": _label = "Floor"; break;
                    case "ceiling": _label = "Ceiling"; break;
                    case null:
                        if (nearest.Orientation == null) return;
                        _label = "Surface"; break;
                    default: return;
                }
                var normal = Up(nearest);
                if (Math.Abs(Vec3.Dot(normal, ray)) < .985 || !Patch(depth, mm, hit, normal, true)) return;
                _plane = nearest.Id;
                _semantic = nearest.SemanticLabel;
                _version = graph.Version;
                _origin = eye;
                Normal = Vec3.Dot(normal, ray) > 0 ? -normal : normal;
                Point = hit;
                _expires = now + 20;
                Cue = _label + " · Check ring from the side";
                return;
            }

            // Recheck the same finite surface. A shifted map or a new opening cannot certify the old spot.
            if (nearest == null || nearest.Id != _plane || nearest.SemanticLabel != _semantic || !nearest.HasMeasuredBoundary ||
                Vec3.Distance(hit, Point) > .03 || Math.Abs(Vec3.Dot(Up(nearest), Normal)) < .995 ||
                Opening(graph, Point, epoch))
            {
                Drop();
                return;
            }
            if (Vec3.Dot(ray, forward) <= 0 || Vec3.Dot(ray, Normal) > -.6)
            {
                Cue = _label + " · Face the ring";
                return;
            }
            var originalRay = (Point - _origin).Normalized();
            var delta = eye - _origin;
            if ((delta - originalRay * Vec3.Dot(delta, originalRay)).Length < .12 ||
                Vec3.Dot(ray, originalRay) > Math.Cos(5 * Math.PI / 180))
            {
                Cue = _label + " · Check ring from the side";
                return;
            }
            if (!Patch(depth, mm, Point, Normal, false))
            {
                Cue = _label + " · Keep ring in clear view";
                return;
            }
            Verified = true;
            _expires = now + 3;
            Cue = _label + " · Depth checked at ring";
        }

        // Near-normal 3×3 coherent offset for suspicion, all 25 native returns for verification.
        // Offset is measured along the normal for suspicion and along the optical axis for verification.
        private static bool Patch(KeyframeDepthRecord depth, ushort[] mm, Vec3 point, Vec3 normal, bool suspect)
        {
            var k = depth.Intrinsics;
            var inverse = PoseMath.Inverse(depth.Pose);
            PoseMath.TransformPoint(inverse, point.X, point.Y, point.Z, out double x, out double y, out double z);
            if (-z < .12 || -z > 6) return false;
            double u = k.Cx - k.Fx * x / z, v = k.Cy + k.Fy * y / z;
            if (!(u >= 2 && u < k.Width - 2 && v >= 2 && v < k.Height - 2)) return false;
            var n = SceneMath.Rotate(SceneMath.RotationOf(inverse), normal);
            double c = n.X * x + n.Y * y + n.Z * z;
            double low = double.PositiveInfinity, high = double.NegativeInfinity;
            int r = suspect ? 1 : 2;
            for (int j = (int)v - r; j <= (int)v + r; j++)
            for (int i = (int)u - r; i <= (int)u + r; i++)
            {
                double m = mm[j * k.Width + i] * .001;
                double d = n.X * (i + .5 - k.Cx) / k.Fx + n.Y * (k.Cy - j - .5) / k.Fy - n.Z;
                if (m < .12 || m > 16 || m <= depth.NearM || m >= depth.FarM || Math.Abs(d) < .1) return false;
                double offset = m * d - c;
                if (!suspect && Math.Abs(offset / d) > .03) return false;
                low = Math.Min(low, offset);
                high = Math.Max(high, offset);
            }
            return !suspect || (high - low <= .02 && (low > .04 || high < -.04) && Math.Max(Math.Abs(low), Math.Abs(high)) <= .12);
        }

        private static Vec3 Up(ScenePlaneRecord p) => SceneMath.Rotate(SceneMath.RotationOf(p.Pose), new Vec3(0, 1, 0));

        private static bool Current(SceneGraph graph, ScenePlaneRecord p, int epoch) =>
            p != null && !graph.FloorSync.Stale(p) && (!p.Epoch.HasValue || p.Epoch == epoch) &&
            PoseMath.IsRigid(p.Pose) && p.Polygon.Count >= 3;

        private static ScenePlaneRecord FirstHit(SceneGraph graph, Vec3 eye, Vec3 ray, int epoch, out Vec3 hit)
        {
            hit = default;
            ScenePlaneRecord first = null;
            double best = double.PositiveInfinity;
            foreach (var p in graph.Planes)
            {
                if (!Current(graph, p, epoch)) continue;
                var n = Up(p);
                double d = Vec3.Dot(n, ray);
                if (Math.Abs(d) < .001) continue;
                double distance = Vec3.Dot(n, SceneMath.PositionOf(p.Pose) - eye) / d;
                if (distance <= 0 || distance >= best) continue;
                var point = eye + ray * distance;
                if (!Inside(p, point)) continue;
                first = p;
                best = distance;
                hit = point;
            }
            return first;
        }

        private static bool Opening(SceneGraph graph, Vec3 point, int epoch)
        {
            foreach (var p in graph.Planes)
                if ((p.SemanticLabel == "door" || p.SemanticLabel == "window" || p.SemanticLabel == "opening") &&
                    Current(graph, p, epoch) && Math.Abs(Vec3.Dot(Up(p), point - SceneMath.PositionOf(p.Pose))) < .15 &&
                    Inside(p, point)) return true;
            return false;
        }

        private static bool Inside(ScenePlaneRecord plane, Vec3 point, double inset = 0)
        {
            PoseMath.TransformPoint(PoseMath.Inverse(plane.Pose), point.X, point.Y, point.Z, out double x, out _, out double z);
            var polygon = plane.Polygon;
            bool inside = false;
            var a = polygon[polygon.Count - 1];
            foreach (var b in polygon)
            {
                if (inset > 0)
                {
                    // The complete marker should fit on the measured polygon, including concave outlines.
                    double dx = b.X - a.X, dz = b.Y - a.Y;
                    double l = dx * dx + dz * dz;
                    double t = l == 0 ? 0 : Math.Max(0, Math.Min(1, ((x - a.X) * dx + (z - a.Y) * dz) / l));
                    double sx = x - a.X - t * dx, sz = z - a.Y - t * dz;
                    if (sx * sx + sz * sz < inset * inset) return false;
                }
                if ((a.Y > z) != (b.Y > z) && x < (b.X - a.X) * (z - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
                a = b;
            }
            return inside;
        }
    }
}
