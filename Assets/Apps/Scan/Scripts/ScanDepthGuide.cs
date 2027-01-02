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
        private Vec3 _origin, _side, _ignoredSpot;
        private bool _edge;
        private string _ignoredPlane;
        private double _ignoreUntil;
        public bool Reviewing => _plane != null && !Verified;

        // A deliberate retry keeps the same world target. The capture loop also excludes
        // any pending receipt whose sensor samples predate the tap.
        public void Retry(double now)
        {
            if (!Reviewing) return;
            if (now >= _expires) { Drop(); return; }
            _expires = now + 20;
            Cue = _label + " · Retry from the side";
        }

        public void Skip(double now)
        {
            if (!Reviewing) return;
            _ignoredPlane = _plane;
            _ignoredSpot = Point;
            _ignoreUntil = now + 20;
            Drop();
        }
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
                _ignoredPlane = null;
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
                if (_ignoredPlane == nearest.Id && now < _ignoreUntil && Vec3.Distance(hit, _ignoredSpot) < .25) return;
                var normal = Up(nearest);
                if (Math.Abs(Vec3.Dot(normal, ray)) < .985) return;
                var sample = Patch(graph, nearest, depth, mm, hit, normal, true);
                if (sample != Result.Offset && sample != Result.LeftEdge && sample != Result.RightEdge) return;
                _side = SceneMath.Rotate(SceneMath.RotationOf(depth.Pose),
                    new Vec3(sample == Result.LeftEdge ? -1 : 1, 0, 0));
                _plane = nearest.Id;
                _semantic = nearest.SemanticLabel;
                _version = graph.Version;
                _origin = eye;
                Normal = Vec3.Dot(normal, ray) > 0 ? -normal : normal;
                Point = hit;
                _expires = now + 20;
                _edge = sample != Result.Offset;
                Cue = SideCue(graph, depth);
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
                Cue = SideCue(graph, depth);
                return;
            }
            switch (Patch(graph, nearest, depth, mm, Point, Normal, false))
            {
                case Result.Agree: break;
                case Result.Blocked: Cue = "Ring obscured · Try a clear side view"; return;
                case Result.Missing: Cue = "Depth missing · Hold the ring in view"; return;
                case Result.Outside: Cue = _label + " · Centre the ring"; return;
                default: Cue = "Depth differs · Retry or skip in Help"; return;
            }
            Verified = true;
            _expires = now + 3;
            Cue = _label + " · Depth checked at ring";
        }

        // The side was measured in the original sensor view. Never keep a stale
        // left/right instruction if the wearer turns their head or rolls the lens.
        private string SideCue(SceneGraph graph, KeyframeDepthRecord depth)
        {
            var inverse = PoseMath.Inverse(depth.Pose);
            PoseMath.TransformPoint(inverse, Point.X, Point.Y, Point.Z, out double x, out double y, out double z);
            if (!FramePatch(depth.Intrinsics, x, y, z, out _, out _)) return _label + " · Centre the ring";
            var right = SceneMath.Rotate(SceneMath.RotationOf(depth.Pose), new Vec3(1, 0, 0));
            var eye = SceneMath.PositionOf(depth.Pose);
            double shift = Vec3.Dot(eye - _origin, _side);
            double preferred = !_edge && shift < -.025 ? -1 : 1;
            double baseline = Math.Max(.15, Vec3.Distance(Point, eye) * .10);
            for (int i = 0; i < (_edge ? 1 : 2); i++)
            {
                // A mapped obstruction can rule out a view. An empty map cannot
                // promise that the wearer can safely move there.
                var candidate = eye + _side * ((i == 0 ? preferred : -preferred) * baseline - shift);
                var toward = (candidate - eye).Normalized();
                if (FirstHit(graph, eye, toward, _epoch, out var obstruction) != null &&
                    Vec3.Distance(eye, obstruction) <= Vec3.Distance(eye, candidate)) continue;
                if (FirstHit(graph, candidate, (Point - candidate).Normalized(), _epoch, out _)?.Id != _plane) continue;
                double side = Vec3.Dot(right, toward);
                if (Math.Abs(side) < .8) return "If clear, view ring from the side";
                return (_edge ? "Edge" : _label) + (side < 0 ? " · Left side if clear" : " · Right side if clear");
            }
            return "Side blocked · Retry or skip in Help";
        }

        private enum Result { Agree, Offset, LeftEdge, RightEdge, Missing, Blocked, Outside, Different }

        private static bool FramePatch(PinholeIntrinsics k, double x, double y, double z, out double u, out double v)
        {
            u = v = 0;
            if (-z < .12 || -z > 6) return false;
            u = k.Cx - k.Fx * x / z;
            v = k.Cy + k.Fy * y / z;
            return u >= 2 && u < k.Width - 2 && v >= 2 && v < k.Height - 2;
        }

        // A coherent small offset may need review. A large foreground return only
        // merits a ring when two clear columns see the measured plane alongside
        // three nearer columns. Uniform blockers and unknown depth never seed pins.
        private Result Patch(SceneGraph graph, ScenePlaneRecord plane, KeyframeDepthRecord depth,
                             ushort[] mm, Vec3 point, Vec3 normal, bool suspect)
        {
            var k = depth.Intrinsics;
            var inverse = PoseMath.Inverse(depth.Pose);
            PoseMath.TransformPoint(inverse, point.X, point.Y, point.Z, out double x, out double y, out double z);
            if (!FramePatch(k, x, y, z, out double u, out double v)) return Result.Outside;
            var n = SceneMath.Rotate(SceneMath.RotationOf(inverse), normal);
            double c = n.X * x + n.Y * y + n.Z * z;
            double low = double.PositiveInfinity, high = double.NegativeInfinity;
            bool left = true, right = true, foreground = false, disagrees = false;
            var eye = SceneMath.PositionOf(depth.Pose);
            var rotation = SceneMath.RotationOf(depth.Pose);
            for (int j = (int)v - 2; j <= (int)v + 2; j++)
            for (int i = (int)u - 2; i <= (int)u + 2; i++)
            {
                double m = mm[j * k.Width + i] * .001;
                var axis = new Vec3((i + .5 - k.Cx) / k.Fx, (k.Cy - j - .5) / k.Fy, -1);
                double d = Vec3.Dot(n, axis);
                if (m < .12 || m > 16 || m <= depth.NearM || m >= depth.FarM || Math.Abs(d) < .1)
                    return Result.Missing;
                double expected = c / d;
                if (expected < .12 || expected > 6 || expected <= depth.NearM || expected >= depth.FarM)
                    return Result.Missing;
                double error = m - expected;
                bool near = error < -.12, aligned = Math.Abs(error) <= .03;
                int col = i - (int)u;
                left &= col < 0 ? aligned : near;
                right &= col > 0 ? aligned : near;
                foreground |= near;
                disagrees |= !aligned;
                if (Math.Abs(col) <= 1 && Math.Abs(j - (int)v) <= 1)
                {
                    low = Math.Min(low, error * d);
                    high = Math.Max(high, error * d);
                }
            }

            // Only walk the map for viable targets or potential confirmations.
            // This avoids testing every opening 25 times on ordinary frames.
            Result result = Result.Agree;
            if (suspect)
            {
                if (left) result = Result.LeftEdge;
                else if (right) result = Result.RightEdge;
                else if (high - low <= .02 && (low > .04 || high < -.04) && Math.Max(Math.Abs(low), Math.Abs(high)) <= .12)
                    result = Result.Offset;
                else return Result.Different;
            }
            else if (disagrees) return foreground ? Result.Blocked : Result.Different;

            // A target near a boundary can reproject across an opening from
            // another angle. Keep all samples on the same measured plane.
            for (int j = (int)v - 2; j <= (int)v + 2; j++)
            for (int i = (int)u - 2; i <= (int)u + 2; i++)
            {
                var axis = new Vec3((i + .5 - k.Cx) / k.Fx, (k.Cy - j - .5) / k.Fy, -1);
                var sample = eye + SceneMath.Rotate(rotation, axis) * (c / Vec3.Dot(n, axis));
                if (!Inside(plane, sample) || Opening(graph, sample, _epoch)) return Result.Outside;
            }
            return result;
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
