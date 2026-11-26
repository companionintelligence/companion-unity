using System;
using System.Globalization;

namespace Companion.Geo
{
    /// <summary>
    /// A double-precision 3-vector. In a tracking or scene frame it uses Unity's axes: x right (east), y up, z forward
    /// (north). Unity's own Vector3 is float, too coarse for earth-centred metres, so the maths here stays in double and
    /// the Unity layer converts at the end.
    /// </summary>
    [Serializable]
    public readonly struct Vec3d : IEquatable<Vec3d>
    {
        public readonly double X;
        public readonly double Y;
        public readonly double Z;

        public Vec3d(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static readonly Vec3d Zero = new Vec3d(0, 0, 0);
        public static readonly Vec3d Up = new Vec3d(0, 1, 0);
        public static readonly Vec3d Forward = new Vec3d(0, 0, 1);
        public static readonly Vec3d Right = new Vec3d(1, 0, 0);

        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

        /// <summary>The length of the part in the horizontal (x, z) plane.</summary>
        public double HorizontalLength => Math.Sqrt(X * X + Z * Z);

        public static Vec3d operator +(Vec3d a, Vec3d b) => new Vec3d(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3d operator -(Vec3d a, Vec3d b) => new Vec3d(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3d operator -(Vec3d a) => new Vec3d(-a.X, -a.Y, -a.Z);
        public static Vec3d operator *(Vec3d a, double s) => new Vec3d(a.X * s, a.Y * s, a.Z * s);
        public static Vec3d operator *(double s, Vec3d a) => new Vec3d(a.X * s, a.Y * s, a.Z * s);
        public static Vec3d operator /(Vec3d a, double s) => new Vec3d(a.X / s, a.Y / s, a.Z / s);

        public static double Dot(Vec3d a, Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Vec3d Cross(Vec3d a, Vec3d b) =>
            new Vec3d(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public Vec3d Normalized()
        {
            double l = Length;
            return l > 0 ? this / l : Zero;
        }

        /// <summary>
        /// The direction of the vector's horizontal part, clockwise from +z seen from above (+y): the azimuth in a
        /// tracking frame, or the true bearing in an east-up-north frame. NaN when the vector is vertical.
        /// </summary>
        public double AzimuthDeg
        {
            get
            {
                if (HorizontalLength < 1e-12) return double.NaN;
                return Angles.Wrap360(Math.Atan2(X, Z) * Angles.RadToDeg);
            }
        }

        public bool Equals(Vec3d other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        public override bool Equals(object obj) => obj is Vec3d other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);

        public override string ToString() =>
            string.Format(CultureInfo.InvariantCulture, "({0:0.###}, {1:0.###}, {2:0.###})", X, Y, Z);
    }
}
