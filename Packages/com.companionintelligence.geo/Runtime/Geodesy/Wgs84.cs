namespace Companion.Geo
{
    /// <summary>
    /// The WGS-84 ellipsoid, and the sphere Compass measures distances on.
    /// </summary>
    public static class Wgs84
    {
        /// <summary>Semi-major axis, metres.</summary>
        public const double SemiMajorAxisM = 6378137.0;

        /// <summary>Flattening.</summary>
        public const double Flattening = 1.0 / 298.257223563;

        /// <summary>Semi-minor axis, metres: 6,356,752.314 m.</summary>
        public const double SemiMinorAxisM = SemiMajorAxisM * (1.0 - Flattening);

        /// <summary>First eccentricity squared.</summary>
        public const double EccentricitySquared = Flattening * (2.0 - Flattening);

        /// <summary>
        /// The radius of the sphere distances are measured on (the haversine formula), as in Compass's geo.ts. It is
        /// not the mean radius 6,371,008.8 m: the shared vectors (distances.json) are computed on this one.
        /// </summary>
        public const double SphereRadiusM = 6371000.0;
    }
}
