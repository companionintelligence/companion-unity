using System;
using System.Globalization;

namespace Companion.Geo
{
    /// <summary>A latitude and longitude box, degrees. Longitudes are not wrapped at the antimeridian.</summary>
    [Serializable]
    public readonly struct GeoBox
    {
        public readonly double MinLat;
        public readonly double MaxLat;
        public readonly double MinLon;
        public readonly double MaxLon;

        public GeoBox(double minLat, double maxLat, double minLon, double maxLon)
        {
            MinLat = minLat;
            MaxLat = maxLat;
            MinLon = minLon;
            MaxLon = maxLon;
        }

        public bool Contains(double latDeg, double lonDeg) =>
            latDeg >= MinLat && latDeg <= MaxLat && lonDeg >= MinLon && lonDeg <= MaxLon;
    }

    /// <summary>
    /// Distances, bearings and the earth's curve: a port of Compass's src/utils/geo.ts, held to the same shared test
    /// vectors (Tests/Fixtures~/geo-vectors).
    /// </summary>
    public static class Geodesy
    {
        /// <summary>
        /// Great-circle distance in metres on the 6,371,000 m sphere, by the haversine formula: what Compass shows as a
        /// distance.
        /// </summary>
        public static double HaversineDistanceM(double lat1, double lon1, double lat2, double lon2)
        {
            double phi1 = lat1 * Angles.DegToRad;
            double phi2 = lat2 * Angles.DegToRad;
            double dPhi = (lat2 - lat1) * Angles.DegToRad;
            double dLambda = (lon2 - lon1) * Angles.DegToRad;
            double a = Math.Sin(dPhi / 2) * Math.Sin(dPhi / 2) +
                       Math.Cos(phi1) * Math.Cos(phi2) * Math.Sin(dLambda / 2) * Math.Sin(dLambda / 2);
            double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
            return Wgs84.SphereRadiusM * c;
        }

        public static double HaversineDistanceM(GeoPoint a, GeoPoint b) =>
            HaversineDistanceM(a.LatitudeDeg, a.LongitudeDeg, b.LatitudeDeg, b.LongitudeDeg);

        /// <summary>
        /// Bearing from the first point to the second, degrees clockwise from true north, [0, 360): the direction of the
        /// second point in the tangent plane at the first, on WGS-84, both at height 0. That is the direction the AR view
        /// draws a place in; a sphere's great-circle bearing differs from it by up to about 0.2 degrees.
        /// </summary>
        public static double BearingDeg(double lat1, double lon1, double lat2, double lon2)
        {
            Enu enu = new EnuFrame(lat1, lon1).ToEnu(lat2, lon2, 0);
            return Angles.Wrap360(Math.Atan2(enu.East, enu.North) * Angles.RadToDeg);
        }

        public static double BearingDeg(GeoPoint from, GeoPoint to) =>
            BearingDeg(from.LatitudeDeg, from.LongitudeDeg, to.LatitudeDeg, to.LongitudeDeg);

        /// <summary>Distance to the horizon from a height, metres: sqrt(2 R h).</summary>
        public static double DistanceToHorizonM(double altitudeM) => Math.Sqrt(2 * Wgs84.SphereRadiusM * altitudeM);

        /// <summary>How far the earth's curve drops below a tangent plane at a distance, metres: d^2 / 2R.</summary>
        public static double EarthCurvatureDropM(double distanceM) => distanceM * distanceM / (2 * Wgs84.SphereRadiusM);

        /// <summary>Elevation angle from an observer to a target at a distance, degrees, with the earth's curve.</summary>
        public static double ElevationAngleDeg(double observerAltM, double targetAltM, double distanceM)
        {
            double effectiveHeight = targetAltM - observerAltM - EarthCurvatureDropM(distanceM);
            return Math.Atan2(effectiveHeight, distanceM) * Angles.RadToDeg;
        }

        /// <summary>
        /// The box around the circle of <paramref name="radiusM"/> about a point, on the same sphere as
        /// <see cref="HaversineDistanceM(double,double,double,double)"/>, so as a pre-filter it never excludes a point that
        /// distance would keep. The longitude half-width is asin(sin(r / R) / cos(lat)), the exact extent of a spherical
        /// cap. A circle that reaches a pole covers every longitude, so it gets [-180, 180] and its latitudes are
        /// clamped to +/-90. Longitudes are not wrapped at the antimeridian.
        /// </summary>
        public static GeoBox BoundingBox(double latDeg, double lonDeg, double radiusM)
        {
            double angularRadius = radiusM / Wgs84.SphereRadiusM;
            double latDelta = angularRadius * Angles.RadToDeg;
            double minLat = Math.Max(-90, latDeg - latDelta);
            double maxLat = Math.Min(90, latDeg + latDelta);
            if (latDeg - latDelta <= -90 || latDeg + latDelta >= 90)
            {
                return new GeoBox(minLat, maxLat, -180, 180);
            }

            // Below 1 whenever the circle stays clear of both poles; the clamp only absorbs rounding at that boundary.
            double sinRatio = Math.Min(1, Math.Sin(angularRadius) / Math.Cos(latDeg * Angles.DegToRad));
            double lonDelta = Math.Asin(sinRatio) * Angles.RadToDeg;
            return new GeoBox(minLat, maxLat, lonDeg - lonDelta, lonDeg + lonDelta);
        }

        /// <summary>"412m" below a kilometre, "1.3km" from there, as Compass writes it.</summary>
        public static string FormatDistance(double meters)
        {
            if (meters < 1000)
            {
                return RoundHalfUp(meters).ToString("0", CultureInfo.InvariantCulture) + "m";
            }
            double tenths = RoundHalfUp(meters / 100.0);
            return (tenths / 10.0).ToString("0.0", CultureInfo.InvariantCulture) + "km";
        }

        private static readonly string[] Cardinals = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

        /// <summary>The nearest of the eight compass points. Unlike Compass's, it wraps a negative bearing first.</summary>
        public static string BearingToCardinal(double bearingDeg)
        {
            int index = (int)RoundHalfUp(Angles.Wrap360(bearingDeg) / 45.0) % 8;
            return Cardinals[index];
        }

        /// <summary>JavaScript's Math.round: halves go up. C#'s Math.Round would send 0.5 to 0.</summary>
        internal static double RoundHalfUp(double x) => Math.Floor(x + 0.5);
    }
}
