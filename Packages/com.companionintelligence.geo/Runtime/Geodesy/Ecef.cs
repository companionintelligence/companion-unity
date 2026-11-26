using System;

namespace Companion.Geo
{
    /// <summary>
    /// Earth-centred, earth-fixed coordinates on WGS-84, in metres: x through the equator at 0 E, y through the equator
    /// at 90 E, z through the north pole. Ported from Compass's enu.ts (geodeticToEcef); the inverse is new here.
    /// </summary>
    public static class Ecef
    {
        /// <summary>ECEF metres of a geodetic point (height above the ellipsoid).</summary>
        public static Vec3d FromGeodetic(double latDeg, double lonDeg, double heightM)
        {
            double phi = latDeg * Angles.DegToRad;
            double lambda = lonDeg * Angles.DegToRad;
            double sinPhi = Math.Sin(phi);
            double cosPhi = Math.Cos(phi);
            // Prime-vertical radius of curvature.
            double n = Wgs84.SemiMajorAxisM / Math.Sqrt(1 - Wgs84.EccentricitySquared * sinPhi * sinPhi);
            return new Vec3d(
                (n + heightM) * cosPhi * Math.Cos(lambda),
                (n + heightM) * cosPhi * Math.Sin(lambda),
                (n * (1 - Wgs84.EccentricitySquared) + heightM) * sinPhi);
        }

        public static Vec3d FromGeodetic(GeoPoint p) => FromGeodetic(p.LatitudeDeg, p.LongitudeDeg, p.HeightM);

        /// <summary>
        /// The geodetic point of ECEF metres. Latitude by fixed-point iteration of
        /// phi = atan2(z + e^2 N sin(phi), p), which gains about two digits a step; the height as
        /// p cos(phi) + z sin(phi) - a sqrt(1 - e^2 sin^2(phi)), which stays exact at the poles where p / cos(phi) does
        /// not. Agrees with <see cref="FromGeodetic(double,double,double)"/> to well under a millimetre from 1 km below
        /// the surface to beyond geostationary orbit.
        /// </summary>
        public static GeoPoint ToGeodetic(Vec3d ecef)
        {
            const double a = Wgs84.SemiMajorAxisM;
            const double e2 = Wgs84.EccentricitySquared;
            double x = ecef.X, y = ecef.Y, z = ecef.Z;
            double lon = Math.Atan2(y, x) * Angles.RadToDeg;
            double p = Math.Sqrt(x * x + y * y);
            if (p < 1e-9)
            {
                // On the axis: a pole, any longitude.
                double lat0 = z >= 0 ? 90.0 : -90.0;
                return new GeoPoint(lat0, 0.0, Math.Abs(z) - Wgs84.SemiMinorAxisM);
            }

            double phi = Math.Atan2(z, p * (1 - e2));
            for (int i = 0; i < 30; i++)
            {
                double s = Math.Sin(phi);
                double n = a / Math.Sqrt(1 - e2 * s * s);
                double next = Math.Atan2(z + e2 * n * s, p);
                bool done = Math.Abs(next - phi) < 1e-15;
                phi = next;
                if (done) break;
            }

            double sinPhi = Math.Sin(phi);
            double cosPhi = Math.Cos(phi);
            double h = p * cosPhi + z * sinPhi - a * Math.Sqrt(1 - e2 * sinPhi * sinPhi);
            return new GeoPoint(phi * Angles.RadToDeg, lon, h);
        }
    }
}
