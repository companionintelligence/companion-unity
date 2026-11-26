using System;

namespace Companion.Geo
{
    /// <summary>
    /// A double-precision unit quaternion with Unity's layout and meaning (x, y, z, w): <c>Rotate</c> is Unity's
    /// <c>q * v</c>, and <see cref="FromYawDeg"/> is <c>Quaternion.Euler(0, yaw, 0)</c>, which turns +z towards +x
    /// (clockwise seen from above) for a positive yaw.
    /// </summary>
    [Serializable]
    public readonly struct Quatd
    {
        public readonly double X;
        public readonly double Y;
        public readonly double Z;
        public readonly double W;

        public Quatd(double x, double y, double z, double w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public static readonly Quatd Identity = new Quatd(0, 0, 0, 1);

        /// <summary>A turn about +y (up): +z goes towards +x for a positive angle.</summary>
        public static Quatd FromYawDeg(double yawDeg)
        {
            double half = yawDeg * Angles.DegToRad / 2;
            return new Quatd(0, Math.Sin(half), 0, Math.Cos(half));
        }

        /// <summary>A turn of <paramref name="angleDeg"/> about <paramref name="axis"/>, with Unity's sense.</summary>
        public static Quatd FromAxisAngleDeg(Vec3d axis, double angleDeg)
        {
            Vec3d n = axis.Normalized();
            double half = angleDeg * Angles.DegToRad / 2;
            double s = Math.Sin(half);
            return new Quatd(n.X * s, n.Y * s, n.Z * s, Math.Cos(half));
        }

        /// <summary>
        /// Unity's <c>Quaternion.Euler(x, y, z)</c>: a turn about z, then about x, then about y, each in Unity's sense.
        /// </summary>
        public static Quatd FromEulerDeg(double xDeg, double yDeg, double zDeg) =>
            FromAxisAngleDeg(Vec3d.Up, yDeg) * FromAxisAngleDeg(Vec3d.Right, xDeg) * FromAxisAngleDeg(Vec3d.Forward, zDeg);

        public static Quatd operator *(Quatd a, Quatd b) => new Quatd(
            a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
            a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
            a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
            a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

        public Quatd Inverse()
        {
            double n = X * X + Y * Y + Z * Z + W * W;
            return n > 0 ? new Quatd(-X / n, -Y / n, -Z / n, W / n) : Identity;
        }

        public Quatd Normalized()
        {
            double n = Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
            return n > 0 ? new Quatd(X / n, Y / n, Z / n, W / n) : Identity;
        }

        /// <summary>The vector turned by this rotation: Unity's <c>q * v</c>.</summary>
        public Vec3d Rotate(Vec3d v)
        {
            var u = new Vec3d(X, Y, Z);
            Vec3d t = 2.0 * Vec3d.Cross(u, v);
            return v + W * t + Vec3d.Cross(u, t);
        }

        /// <summary>Where this rotation points +z (a Unity camera's forward).</summary>
        public Vec3d Forward => Rotate(Vec3d.Forward);

        /// <summary>Where this rotation points +y (a Unity camera's up).</summary>
        public Vec3d UpAxis => Rotate(Vec3d.Up);
    }
}
