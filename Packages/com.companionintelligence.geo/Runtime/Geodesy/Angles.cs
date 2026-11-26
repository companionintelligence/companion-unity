using System;
using System.Collections.Generic;

namespace Companion.Geo
{
    /// <summary>
    /// Angle arithmetic in degrees. Bearings and headings are clockwise from north, in [0, 360). Two directions are
    /// compared by the smaller angle between them, never by subtraction: 359.9999 and 0 are 0.0001 apart.
    /// </summary>
    public static class Angles
    {
        public const double DegToRad = Math.PI / 180.0;
        public const double RadToDeg = 180.0 / Math.PI;

        /// <summary>The angle folded into [0, 360).</summary>
        public static double Wrap360(double deg)
        {
            double r = deg % 360.0;
            if (r < 0) r += 360.0;
            // -1e-15 % 360 + 360 rounds to 360.
            return r >= 360.0 ? 0.0 : r;
        }

        /// <summary>The angle folded into [-180, 180).</summary>
        public static double Wrap180(double deg) => Wrap360(deg + 180.0) - 180.0;

        /// <summary>The smaller angle between two directions, in [0, 180].</summary>
        public static double Between(double a, double b) => Math.Abs(Wrap180(a - b));

        /// <summary>How far to turn from <paramref name="from"/> to reach <paramref name="to"/>, in [-180, 180).</summary>
        public static double Delta(double from, double to) => Wrap180(to - from);

        /// <summary>
        /// The weighted circular mean of directions, in [0, 360), and the length of the mean resultant (0 to 1: 1 when
        /// they all agree). Returns false when there is no weight or the directions cancel out.
        /// </summary>
        public static bool TryCircularMean(IEnumerable<(double deg, double weight)> samples, out double meanDeg, out double resultantLength)
        {
            double s = 0, c = 0, w = 0;
            foreach (var (deg, weight) in samples)
            {
                if (!(weight > 0) || double.IsNaN(deg) || double.IsInfinity(deg)) continue;
                s += weight * Math.Sin(deg * DegToRad);
                c += weight * Math.Cos(deg * DegToRad);
                w += weight;
            }
            meanDeg = 0;
            resultantLength = 0;
            if (w <= 0) return false;
            double r = Math.Sqrt(s * s + c * c) / w;
            if (r < 1e-9) return false;
            meanDeg = Wrap360(Math.Atan2(s, c) * RadToDeg);
            resultantLength = Math.Min(1.0, r);
            return true;
        }
    }
}
