using System;

namespace Companion.Capture
{
    /// A pose: a position in metres and a unit quaternion (x, y, z, w). Plain floats, so the core has no engine types.
    /// Which convention it is in (Unity's, or the Scan server's) is the caller's to say; PoseConvention converts.
    public struct PoseF
    {
        public float X;
        public float Y;
        public float Z;
        public float Qx;
        public float Qy;
        public float Qz;
        public float Qw;

        public PoseF(float x, float y, float z, float qx, float qy, float qz, float qw)
        {
            X = x;
            Y = y;
            Z = z;
            Qx = qx;
            Qy = qy;
            Qz = qz;
            Qw = qw;
        }

        /// The pose at the origin with no rotation.
        public static PoseF Identity => new PoseF(0f, 0f, 0f, 0f, 0f, 0f, 1f);

        public override string ToString()
        {
            return "(" + X + ", " + Y + ", " + Z + ") (" + Qx + ", " + Qy + ", " + Qz + ", " + Qw + ")";
        }
    }

    /// Pose arithmetic on PoseF, in double precision. Quaternions are Hamilton products, q * v * q⁻¹, the same rule
    /// Unity, the Spatial SDK and three.js use, so the result does not depend on the handedness of the frame.
    public static class PoseMath
    {
        /// a ∘ b: the pose b, given in a's frame, expressed in the frame a is given in.
        public static PoseF Compose(PoseF a, PoseF b)
        {
            Rotate(a, b.X, b.Y, b.Z, out double x, out double y, out double z);
            Multiply(a.Qx, a.Qy, a.Qz, a.Qw, b.Qx, b.Qy, b.Qz, b.Qw, out double qx, out double qy, out double qz, out double qw);
            return new PoseF((float)(a.X + x), (float)(a.Y + y), (float)(a.Z + z), (float)qx, (float)qy, (float)qz, (float)qw);
        }

        /// The inverse pose: Compose(p, Inverse(p)) is the identity.
        public static PoseF Inverse(PoseF p)
        {
            double qx = -p.Qx, qy = -p.Qy, qz = -p.Qz, qw = p.Qw;
            Rotate(qx, qy, qz, qw, -p.X, -p.Y, -p.Z, out double x, out double y, out double z);
            return new PoseF((float)x, (float)y, (float)z, (float)qx, (float)qy, (float)qz, (float)qw);
        }

        /// The point (x, y, z) in the pose's frame, in the frame the pose is given in.
        public static void TransformPoint(PoseF pose, double x, double y, double z, out double ox, out double oy, out double oz)
        {
            Rotate(pose, x, y, z, out ox, out oy, out oz);
            ox += pose.X;
            oy += pose.Y;
            oz += pose.Z;
        }

        /// The vector (x, y, z) turned by the pose's rotation.
        public static void Rotate(PoseF pose, double x, double y, double z, out double ox, out double oy, out double oz)
        {
            Rotate(pose.Qx, pose.Qy, pose.Qz, pose.Qw, x, y, z, out ox, out oy, out oz);
        }

        /// v' = v + w t + q × t, with t = 2 (q × v): the rotation of v by the unit quaternion q.
        public static void Rotate(double qx, double qy, double qz, double qw, double x, double y, double z,
                                  out double ox, out double oy, out double oz)
        {
            double tx = 2 * (qy * z - qz * y);
            double ty = 2 * (qz * x - qx * z);
            double tz = 2 * (qx * y - qy * x);
            ox = x + qw * tx + (qy * tz - qz * ty);
            oy = y + qw * ty + (qz * tx - qx * tz);
            oz = z + qw * tz + (qx * ty - qy * tx);
        }

        /// The Hamilton product a * b (b applied first, then a).
        public static void Multiply(double ax, double ay, double az, double aw, double bx, double by, double bz, double bw,
                                    out double x, out double y, out double z, out double w)
        {
            x = aw * bx + ax * bw + ay * bz - az * by;
            y = aw * by - ax * bz + ay * bw + az * bx;
            z = aw * bz + ax * by - ay * bx + az * bw;
            w = aw * bw - ax * bx - ay * by - az * bz;
        }

        /// The pose with its quaternion scaled to unit length. A zero quaternion becomes the identity rotation.
        public static PoseF Normalized(PoseF p)
        {
            double n = Math.Sqrt((double)p.Qx * p.Qx + (double)p.Qy * p.Qy + (double)p.Qz * p.Qz + (double)p.Qw * p.Qw);
            if (!(n > 1e-12) || double.IsInfinity(n)) return new PoseF(p.X, p.Y, p.Z, 0f, 0f, 0f, 1f);
            return new PoseF(p.X, p.Y, p.Z, (float)(p.Qx / n), (float)(p.Qy / n), (float)(p.Qz / n), (float)(p.Qw / n));
        }

        /// The length of the pose's quaternion; 1 for a valid rotation.
        public static double RotationNorm(PoseF p)
        {
            return Math.Sqrt((double)p.Qx * p.Qx + (double)p.Qy * p.Qy + (double)p.Qz * p.Qz + (double)p.Qw * p.Qw);
        }

        /// True when every component is a finite number.
        public static bool IsFinite(PoseF p)
        {
            return Finite(p.X) && Finite(p.Y) && Finite(p.Z) && Finite(p.Qx) && Finite(p.Qy) && Finite(p.Qz) && Finite(p.Qw);
        }

        /// Camera transforms need a unit quaternion. Match the Scan replay tolerance for float rounding.
        public static bool IsRigid(PoseF pose)
        {
            return IsFinite(pose) && Math.Abs(RotationNorm(pose) - 1.0) <= 0.001;
        }

        /// A pose that can stand for a tracked device: finite, with a quaternion of plausible length.
        public static bool IsUsable(PoseF p)
        {
            if (!IsFinite(p)) return false;
            double n = RotationNorm(p);
            return n > 0.5 && n < 1.5;
        }

        /// How far from the origin, in metres and in each quaternion part, a pose may be and still count as unset: 10 µm,
        /// and about a thousandth of a degree. The tablet's unset camera was exactly at the origin with a rotation up to 6e-8
        /// from the identity's, which is float rounding; a camera in a hand is never this close to both.
        public const float UnsetTolerance = 1e-5f;

        /// The pose a tracked transform has before the tracker has written one: the origin, unturned, give or take float
        /// rounding (UnsetTolerance). A camera in a hand is never there, so a phone's AR camera found there has no pose yet,
        /// whatever its session says.
        public static bool IsUnset(PoseF p)
        {
            return Math.Abs(p.X) < UnsetTolerance && Math.Abs(p.Y) < UnsetTolerance && Math.Abs(p.Z) < UnsetTolerance &&
                   Math.Abs(p.Qx) < UnsetTolerance && Math.Abs(p.Qy) < UnsetTolerance && Math.Abs(p.Qz) < UnsetTolerance &&
                   Math.Abs(Math.Abs(p.Qw) - 1f) < UnsetTolerance;
        }

        /// The straight-line distance between two positions, in metres.
        public static float DistanceMetres(PoseF a, PoseF b)
        {
            double dx = (double)a.X - b.X;
            double dy = (double)a.Y - b.Y;
            double dz = (double)a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// The angle between two orientations in degrees. The sign of a quaternion does not matter (q and -q are one
        /// rotation), so the scalar part is taken in absolute value.
        public static float AngleDegrees(PoseF a, PoseF b)
        {
            // The relative rotation conj(a) * b has scalar part dot(a, b) and vector part v. The angle is 2 * atan2(|v|, |scalar|),
            // which stays accurate near zero, where 2 * acos(dot) does not (Companion-Scan src/shared/pose-math.ts makes the
            // same point).
            double ax = a.Qx, ay = a.Qy, az = a.Qz, aw = a.Qw;
            double bx = b.Qx, by = b.Qy, bz = b.Qz, bw = b.Qw;
            double scalar = aw * bw + ax * bx + ay * by + az * bz;
            double vx = aw * bx - bw * ax - (ay * bz - az * by);
            double vy = aw * by - bw * ay - (az * bx - ax * bz);
            double vz = aw * bz - bw * az - (ax * by - ay * bx);
            double vector = Math.Sqrt(vx * vx + vy * vy + vz * vz);
            return (float)(2.0 * Math.Atan2(vector, Math.Abs(scalar)) * 180.0 / Math.PI);
        }

        /// The pose a fraction t of the way from a to b: position linearly, rotation by slerp on the shorter arc
        /// (Companion-Scan meta/, PoseMath.kt lerpPose).
        public static PoseF Interpolate(PoseF a, PoseF b, double t)
        {
            double ax = a.Qx, ay = a.Qy, az = a.Qz, aw = a.Qw;
            double na = Math.Sqrt(ax * ax + ay * ay + az * az + aw * aw);
            double bx = b.Qx, by = b.Qy, bz = b.Qz, bw = b.Qw;
            double nb = Math.Sqrt(bx * bx + by * by + bz * bz + bw * bw);
            if (na > 0) { ax /= na; ay /= na; az /= na; aw /= na; }
            if (nb > 0) { bx /= nb; by /= nb; bz /= nb; bw /= nb; }
            double d = ax * bx + ay * by + az * bz + aw * bw;
            if (d < 0)
            {
                bx = -bx; by = -by; bz = -bz; bw = -bw;
                d = -d;
            }

            double wa;
            double wb;
            if (d > 0.9995)
            {
                wa = 1 - t;
                wb = t;
            }
            else
            {
                double theta = Math.Acos(d);
                double s = Math.Sin(theta);
                wa = Math.Sin((1 - t) * theta) / s;
                wb = Math.Sin(t * theta) / s;
            }

            double qx = ax * wa + bx * wb, qy = ay * wa + by * wb, qz = az * wa + bz * wb, qw = aw * wa + bw * wb;
            double n = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
            if (n > 0) { qx /= n; qy /= n; qz /= n; qw /= n; }
            return new PoseF(
                (float)(a.X + (b.X - (double)a.X) * t),
                (float)(a.Y + (b.Y - (double)a.Y) * t),
                (float)(a.Z + (b.Z - (double)a.Z) * t),
                (float)qx, (float)qy, (float)qz, (float)qw);
        }

        private static bool Finite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
