// Helpers the capture tests share: plain-double vectors, a seeded random source and pose builders, so the tests need no
// engine type and no maths library.

using System;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    internal readonly struct V3
    {
        public readonly double X;
        public readonly double Y;
        public readonly double Z;

        public V3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static V3 operator +(V3 a, V3 b) => new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V3 operator -(V3 a, V3 b) => new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
        public override string ToString() => "(" + X + ", " + Y + ", " + Z + ")";
    }

    internal static class TestMath
    {
        internal static bool Near(double a, double b, double tolerance = 1e-4)
        {
            return Math.Abs(a - b) <= tolerance;
        }

        internal static void AssertNear(V3 expected, V3 actual, double tolerance, string what)
        {
            Assert.IsTrue(Near(expected.X, actual.X, tolerance) && Near(expected.Y, actual.Y, tolerance) &&
                          Near(expected.Z, actual.Z, tolerance), what + ": expected " + expected + " but was " + actual);
        }

        /// q and -q are one rotation, so two quaternions match when they or their negation agree.
        internal static void AssertSameRotation(PoseF expected, PoseF actual, double tolerance, string what)
        {
            bool same = Near(expected.Qx, actual.Qx, tolerance) && Near(expected.Qy, actual.Qy, tolerance) &&
                        Near(expected.Qz, actual.Qz, tolerance) && Near(expected.Qw, actual.Qw, tolerance);
            bool negated = Near(expected.Qx, -actual.Qx, tolerance) && Near(expected.Qy, -actual.Qy, tolerance) &&
                           Near(expected.Qz, -actual.Qz, tolerance) && Near(expected.Qw, -actual.Qw, tolerance);
            Assert.IsTrue(same || negated, what + ": expected " + expected + " but was " + actual);
        }

        internal static V3 Rotate(PoseF pose, V3 v)
        {
            PoseMath.Rotate(pose, v.X, v.Y, v.Z, out double x, out double y, out double z);
            return new V3(x, y, z);
        }

        internal static V3 Transform(PoseF pose, V3 v)
        {
            PoseMath.TransformPoint(pose, v.X, v.Y, v.Z, out double x, out double y, out double z);
            return new V3(x, y, z);
        }

        internal static V3 Position(PoseF pose) => new V3(pose.X, pose.Y, pose.Z);

        internal static double QuatLength(PoseF p)
        {
            return Math.Sqrt((double)p.Qx * p.Qx + (double)p.Qy * p.Qy + (double)p.Qz * p.Qz + (double)p.Qw * p.Qw);
        }

        internal static PoseF Still() => new PoseF(0, 0, 0, 0, 0, 0, 1);

        internal static PoseF At(float x, float y, float z) => new PoseF(x, y, z, 0, 0, 0, 1);

        /// A rotation of `degrees` about the vertical axis (Unity's Quaternion.Euler(0, degrees, 0)).
        internal static PoseF Yaw(double degrees)
        {
            double half = degrees * Math.PI / 360.0;
            return new PoseF(0, 0, 0, 0, (float)Math.Sin(half), 0, (float)Math.Cos(half));
        }

        internal static PoseF AxisAngle(double ax, double ay, double az, double degrees)
        {
            double n = Math.Sqrt(ax * ax + ay * ay + az * az);
            double half = degrees * Math.PI / 360.0;
            double s = Math.Sin(half) / n;
            return new PoseF(0, 0, 0, (float)(ax * s), (float)(ay * s), (float)(az * s), (float)Math.Cos(half));
        }

        internal static PoseF RandomPose(Random random, double positionRange = 5)
        {
            double x = random.NextDouble() * 2 - 1;
            double y = random.NextDouble() * 2 - 1;
            double z = random.NextDouble() * 2 - 1;
            double w = random.NextDouble() * 2 - 1;
            double n = Math.Sqrt(x * x + y * y + z * z + w * w);
            return new PoseF(
                (float)(random.NextDouble() * 2 * positionRange - positionRange),
                (float)(random.NextDouble() * 2 * positionRange - positionRange),
                (float)(random.NextDouble() * 2 * positionRange - positionRange),
                (float)(x / n), (float)(y / n), (float)(z / n), (float)(w / n));
        }

        /// A standard normal sample (Box-Muller), for the Kotlin tests' nextGaussian.
        internal static double Gaussian(Random random)
        {
            double u1 = 1.0 - random.NextDouble();
            double u2 = random.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
        }
    }
}
