using System;
using System.Collections.Generic;
using Companion.Capture;

namespace Companion.Perception.Scene
{
    /// <summary>
    /// From Unity's world to the scan frame, the frame of every scene, detection and plane coordinate a scan uploads: the
    /// AR session frame of the capture, right-handed, +Y up, metres. Unity is left-handed, so the scan frame is Unity's
    /// with Z mirrored, the same mirror the keyframe poses take (<see cref="PoseConvention.ToRightHanded"/>): a point
    /// (x, y, z) is (x, y, -z) and a rotation (qx, qy, qz, qw) is (-qx, -qy, qz, qw). glTF is right-handed with +Y up,
    /// so a GLB written in the scan frame needs no root transform, as the web scanner's does not.
    /// </summary>
    /// <remarks>
    /// A mirror turns a triangle's winding over. Unity treats a clockwise triangle as its front and glTF a
    /// counter-clockwise one, so a Unity mesh keeps its front faces in the GLB only with two of each triangle's indices
    /// swapped (<see cref="Triangles"/>), as glTFast's exporter does when it mirrors X.
    /// </remarks>
    public static class ScanCoordinates
    {
        /// <summary>A Unity world point in the scan frame.</summary>
        public static Vec3 Point(Vec3 unity)
        {
            return new Vec3(unity.X, unity.Y, -unity.Z);
        }

        /// <summary>A Unity rotation in the scan frame.</summary>
        public static Quat Rotation(Quat unity)
        {
            return new Quat(-unity.X, -unity.Y, unity.Z, unity.W);
        }

        /// <summary>A Unity pose in the scan frame (<see cref="PoseConvention.ToRightHanded"/>).</summary>
        public static PoseF Pose(PoseF unity)
        {
            return PoseConvention.ToRightHanded(unity);
        }

        /// <summary>
        /// A Unity mesh's vertices (x, y, z per vertex, in the mesh's own frame) in the scan frame: z negated. The mesh's
        /// node takes <see cref="Pose"/> of its transform, so world positions come out mirrored as a whole.
        /// </summary>
        public static float[] Positions(IReadOnlyList<float> unityXyz)
        {
            if (unityXyz == null) return new float[0];
            int count = unityXyz.Count - unityXyz.Count % 3;
            var result = new float[count];
            for (int i = 0; i < count; i += 3)
            {
                result[i] = unityXyz[i];
                result[i + 1] = unityXyz[i + 1];
                result[i + 2] = -unityXyz[i + 2];
            }
            return result;
        }

        /// <summary>
        /// A Unity mesh's triangle list in glTF's winding: the second and third index of each triangle swapped. Triangles
        /// that name a vertex outside 0..<paramref name="vertexCount"/>-1 are dropped, and so is a trailing partial one.
        /// </summary>
        public static uint[] Triangles(IReadOnlyList<int> unityTriangles, int vertexCount)
        {
            if (unityTriangles == null) return new uint[0];
            var result = new List<uint>(unityTriangles.Count);
            for (int i = 0; i + 2 < unityTriangles.Count; i += 3)
            {
                int a = unityTriangles[i];
                int b = unityTriangles[i + 1];
                int c = unityTriangles[i + 2];
                if (a < 0 || b < 0 || c < 0 || a >= vertexCount || b >= vertexCount || c >= vertexCount) continue;
                result.Add((uint)a);
                result.Add((uint)c);
                result.Add((uint)b);
            }
            return result.ToArray();
        }
    }

    /// <summary>Rotations on <see cref="Quat"/> and <see cref="Vec3"/>: Hamilton products, q v q⁻¹, the rule Unity and glTF share.</summary>
    public static class SceneMath
    {
        /// <summary>The vector <paramref name="v"/> turned by the unit quaternion <paramref name="q"/>.</summary>
        public static Vec3 Rotate(Quat q, Vec3 v)
        {
            PoseMath.Rotate(q.X, q.Y, q.Z, q.W, v.X, v.Y, v.Z, out double x, out double y, out double z);
            return new Vec3(x, y, z);
        }

        /// <summary>The point <paramref name="local"/> of a frame at (<paramref name="position"/>, <paramref name="rotation"/>), in the frame the pose is given in.</summary>
        public static Vec3 Transform(Vec3 position, Quat rotation, Vec3 local)
        {
            return position + Rotate(rotation, local);
        }

        /// <summary>a * b: b applied first, then a.</summary>
        public static Quat Multiply(Quat a, Quat b)
        {
            PoseMath.Multiply(a.X, a.Y, a.Z, a.W, b.X, b.Y, b.Z, b.W, out double x, out double y, out double z, out double w);
            return new Quat(x, y, z, w);
        }

        /// <summary>The inverse of a unit quaternion.</summary>
        public static Quat Inverse(Quat q)
        {
            return new Quat(-q.X, -q.Y, -q.Z, q.W);
        }

        /// <summary>The quaternion scaled to unit length; the identity for a zero or broken one.</summary>
        public static Quat Normalized(Quat q)
        {
            double n = Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
            if (!(n > 1e-12) || double.IsInfinity(n) || double.IsNaN(n)) return Quat.Identity;
            return new Quat(q.X / n, q.Y / n, q.Z / n, q.W / n);
        }

        /// <summary>A rotation of <paramref name="degrees"/> about a unit axis.</summary>
        public static Quat AxisAngle(Vec3 axis, double degrees)
        {
            double half = degrees * Math.PI / 360.0;
            double s = Math.Sin(half);
            return new Quat(axis.X * s, axis.Y * s, axis.Z * s, Math.Cos(half));
        }

        /// <summary>A rotation about +Y by <paramref name="degrees"/> (yaw).</summary>
        public static Quat Yaw(double degrees)
        {
            return AxisAngle(new Vec3(0, 1, 0), degrees);
        }

        /// <summary>The pose's position as a <see cref="Vec3"/>.</summary>
        public static Vec3 PositionOf(PoseF pose)
        {
            return new Vec3(pose.X, pose.Y, pose.Z);
        }

        /// <summary>The pose's rotation as a <see cref="Quat"/>.</summary>
        public static Quat RotationOf(PoseF pose)
        {
            return new Quat(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
        }

        /// <summary>A pose from a position and a rotation.</summary>
        public static PoseF PoseOf(Vec3 position, Quat rotation)
        {
            return new PoseF((float)position.X, (float)position.Y, (float)position.Z,
                             (float)rotation.X, (float)rotation.Y, (float)rotation.Z, (float)rotation.W);
        }
    }

    /// <summary>
    /// An oriented box: centre, rotation and full side lengths along its own x, y and z, in one frame. Companion-Scan's
    /// <c>ObjectBox</c> without its basis, which the owner says.
    /// </summary>
    public readonly struct OrientedBox
    {
        public OrientedBox(Vec3 center, Quat rotation, Vec3 size)
        {
            Center = center;
            Rotation = rotation;
            Size = size;
        }

        public Vec3 Center { get; }
        public Quat Rotation { get; }
        /// <summary>Full side lengths along the box's own x, y, z, metres.</summary>
        public Vec3 Size { get; }

        public bool IsFinite => Center.IsFinite && Rotation.IsFinite && Size.IsFinite;

        /// <summary>
        /// The same box with its own +Y the axis that points most nearly up (+Y of the frame), the sides reordered to match.
        /// A volume a runtime reports with another axis up (a Meta scene volume is a z-up box in its anchor's frame)
        /// then reads as the contract's boxes do: size.y is the height and length and width lie flat.
        /// </summary>
        public OrientedBox Upright()
        {
            Quat q = SceneMath.Normalized(Rotation);
            Vec3 ux = SceneMath.Rotate(q, new Vec3(1, 0, 0));
            Vec3 uy = SceneMath.Rotate(q, new Vec3(0, 1, 0));
            Vec3 uz = SceneMath.Rotate(q, new Vec3(0, 0, 1));
            double ax = Math.Abs(ux.Y);
            double ay = Math.Abs(uy.Y);
            double az = Math.Abs(uz.Y);

            Quat turn;
            Vec3 size;
            if (ay >= ax && ay >= az)
            {
                turn = uy.Y >= 0 ? Quat.Identity : SceneMath.AxisAngle(new Vec3(1, 0, 0), 180);
                size = Size;
            }
            else if (ax >= az)
            {
                // The box's x is up: a quarter turn about its z makes its y the old x (or -x).
                turn = SceneMath.AxisAngle(new Vec3(0, 0, 1), ux.Y >= 0 ? -90 : 90);
                size = new Vec3(Size.Y, Size.X, Size.Z);
            }
            else
            {
                // The box's z is up: a quarter turn about its x makes its y the old z (or -z).
                turn = SceneMath.AxisAngle(new Vec3(1, 0, 0), uz.Y >= 0 ? 90 : -90);
                size = new Vec3(Size.X, Size.Z, Size.Y);
            }
            return new OrientedBox(Center, SceneMath.Normalized(SceneMath.Multiply(q, turn)), size);
        }

        /// <summary>True when <paramref name="point"/> is inside the box grown by <paramref name="margin"/> metres on every side.</summary>
        public bool Contains(Vec3 point, double margin = 0)
        {
            Vec3 local = SceneMath.Rotate(SceneMath.Inverse(SceneMath.Normalized(Rotation)), point - Center);
            return Math.Abs(local.X) <= Size.X / 2 + margin &&
                   Math.Abs(local.Y) <= Size.Y / 2 + margin &&
                   Math.Abs(local.Z) <= Size.Z / 2 + margin;
        }

        /// <summary>The middle of the box's top face: where a label sits.</summary>
        public Vec3 TopCenter()
        {
            return Center + SceneMath.Rotate(SceneMath.Normalized(Rotation), new Vec3(0, Size.Y / 2, 0));
        }

        /// <summary>The same box in the scan frame (<see cref="ScanCoordinates"/>).</summary>
        public OrientedBox ToScan()
        {
            return new OrientedBox(ScanCoordinates.Point(Center), ScanCoordinates.Rotation(Rotation), Size);
        }

        /// <summary>
        /// A box estimated from a 2D detection at the distance its ray met the room (basis <c>bbox-at-distance</c>): the
        /// box's width and height are the 2D box's angular size at <paramref name="distance"/>, its depth the smaller of
        /// the two, its centre <paramref name="hit"/> pushed half a depth further along the level view direction, and it
        /// stands upright facing the camera. Null when the sizes cannot be had.
        /// </summary>
        public static OrientedBox? FromDetection(Vec3 hit, Vec3 viewDirection, double distance, double widthPx, double heightPx,
                                                 double fx, double fy)
        {
            if (!(distance > 0) || !(fx > 0) || !(fy > 0) || !(widthPx > 0) || !(heightPx > 0) || !hit.IsFinite) return null;
            double width = widthPx / fx * distance;
            double height = heightPx / fy * distance;
            if (double.IsNaN(width) || double.IsNaN(height) || double.IsInfinity(width) || double.IsInfinity(height)) return null;
            double depth = Math.Min(width, height);
            var level = new Vec3(viewDirection.X, 0, viewDirection.Z);
            if (level.Length < 1e-6) level = new Vec3(0, 0, 1);
            level = level.Normalized();
            // Unity's frame: yaw that turns +Z onto the level view direction.
            double yaw = Math.Atan2(level.X, level.Z) * 180.0 / Math.PI;
            return new OrientedBox(hit + level * (depth / 2), SceneMath.Yaw(yaw), new Vec3(width, height, depth));
        }
    }

    /// <summary>Triangles of a simple polygon by ear clipping, with a fan for what the clipping cannot finish.</summary>
    public static class PolygonTriangulator
    {
        /// <summary>
        /// The polygon's signed area by the shoelace formula, positive when the points run counter-clockwise with x to the
        /// right and y up.
        /// </summary>
        public static double SignedArea(IReadOnlyList<Vec2> polygon)
        {
            if (polygon == null || polygon.Count < 3) return 0;
            double sum = 0;
            for (int i = 0; i < polygon.Count; i++)
            {
                Vec2 a = polygon[i];
                Vec2 b = polygon[(i + 1) % polygon.Count];
                sum += a.X * b.Y - b.X * a.Y;
            }
            return sum / 2;
        }

        /// <summary>
        /// Three indices into <paramref name="polygon"/> per triangle, covering a simple polygon given in order (either
        /// winding); each triangle runs the polygon's own way round. Points that repeat the one before are skipped.
        /// Empty for fewer than three distinct points.
        /// </summary>
        public static List<int> Triangulate(IReadOnlyList<Vec2> polygon)
        {
            var result = new List<int>();
            if (polygon == null) return result;
            var ring = new List<int>();
            for (int i = 0; i < polygon.Count; i++)
            {
                if (!polygon[i].IsFinite) continue;
                if (ring.Count > 0 && Near(polygon[ring[ring.Count - 1]], polygon[i])) continue;
                ring.Add(i);
            }
            if (ring.Count > 1 && Near(polygon[ring[0]], polygon[ring[ring.Count - 1]])) ring.RemoveAt(ring.Count - 1);
            if (ring.Count < 3) return result;

            double winding = Math.Sign(SignedAreaOf(polygon, ring));
            if (winding == 0) return result;

            int guard = ring.Count * ring.Count + 8;
            while (ring.Count > 3 && guard-- > 0)
            {
                bool clipped = false;
                for (int i = 0; i < ring.Count; i++)
                {
                    int prev = ring[(i + ring.Count - 1) % ring.Count];
                    int cur = ring[i];
                    int next = ring[(i + 1) % ring.Count];
                    double cross = Cross(polygon[prev], polygon[cur], polygon[next]);
                    if (Math.Abs(cross) < 1e-12)
                    {
                        // A straight run: the middle point adds nothing.
                        ring.RemoveAt(i);
                        clipped = true;
                        break;
                    }
                    if (Math.Sign(cross) != winding) continue; // a reflex corner is no ear
                    if (AnyInside(polygon, ring, prev, cur, next)) continue;
                    result.Add(prev);
                    result.Add(cur);
                    result.Add(next);
                    ring.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) break;
            }
            if (ring.Count == 3)
            {
                if (Math.Abs(Cross(polygon[ring[0]], polygon[ring[1]], polygon[ring[2]])) >= 1e-12)
                {
                    result.Add(ring[0]);
                    result.Add(ring[1]);
                    result.Add(ring[2]);
                }
            }
            else if (ring.Count > 3)
            {
                // Not a simple polygon: a fan over what is left still covers it.
                for (int i = 1; i + 1 < ring.Count; i++)
                {
                    result.Add(ring[0]);
                    result.Add(ring[i]);
                    result.Add(ring[i + 1]);
                }
            }
            return result;
        }

        private static double SignedAreaOf(IReadOnlyList<Vec2> polygon, List<int> ring)
        {
            double sum = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                Vec2 a = polygon[ring[i]];
                Vec2 b = polygon[ring[(i + 1) % ring.Count]];
                sum += a.X * b.Y - b.X * a.Y;
            }
            return sum / 2;
        }

        private static double Cross(Vec2 a, Vec2 b, Vec2 c)
        {
            return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        }

        private static bool AnyInside(IReadOnlyList<Vec2> polygon, List<int> ring, int a, int b, int c)
        {
            foreach (int i in ring)
            {
                if (i == a || i == b || i == c) continue;
                if (InTriangle(polygon[i], polygon[a], polygon[b], polygon[c])) return true;
            }
            return false;
        }

        private static bool InTriangle(Vec2 p, Vec2 a, Vec2 b, Vec2 c)
        {
            double d1 = Cross(a, b, p);
            double d2 = Cross(b, c, p);
            double d3 = Cross(c, a, p);
            bool negative = d1 < 0 || d2 < 0 || d3 < 0;
            bool positive = d1 > 0 || d2 > 0 || d3 > 0;
            return !(negative && positive);
        }

        private static bool Near(Vec2 a, Vec2 b)
        {
            return Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9;
        }
    }
}
