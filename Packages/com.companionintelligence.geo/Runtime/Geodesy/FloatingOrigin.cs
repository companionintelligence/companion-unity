namespace Companion.Geo
{
    /// <summary>
    /// The floating origin of the scene: positions are metres in the tangent frame of an origin near the user, small
    /// enough for Unity's float32 and with the frame's tilt against the user's own negligible. Unity's axes: x east, y up,
    /// z north (Compass's three.js scene has z = -north; Unity is left-handed, so north is +z here).
    ///
    /// Two origins' frames differ by a rotation as well as a translation (their "up"s are about 0.009 degrees apart per
    /// kilometre), so re-centring recomputes every position from its geodetic coordinates; it never shifts them.
    /// </summary>
    public sealed class FloatingOrigin
    {
        /// <summary>How far the user may move from the origin before the scene is laid out around them again.</summary>
        public const double RecenterDistanceM = 1000;

        private EnuFrame _frame;

        public FloatingOrigin(GeoPoint origin)
        {
            _frame = new EnuFrame(origin);
        }

        public GeoPoint Origin => _frame.Origin;

        public EnuFrame Frame => _frame;

        public void SetOrigin(GeoPoint origin) => _frame = new EnuFrame(origin);

        /// <summary>Scene metres of a geodetic point: x east, y up, z north.</summary>
        public Vec3d ToLocal(double latDeg, double lonDeg, double heightM = 0) => _frame.ToEnu(latDeg, lonDeg, heightM).ToUnity();

        public Vec3d ToLocal(GeoPoint p) => _frame.ToEnu(p).ToUnity();

        /// <summary>The geodetic point at scene metres.</summary>
        public GeoPoint ToGeodetic(Vec3d local) => _frame.ToGeodetic(Enu.FromUnity(local));

        /// <summary>Whether a position is further than <paramref name="thresholdM"/> from the origin (haversine).</summary>
        public bool NeedsRecenter(double latDeg, double lonDeg, double thresholdM = RecenterDistanceM) =>
            Geodesy.HaversineDistanceM(Origin.LatitudeDeg, Origin.LongitudeDeg, latDeg, lonDeg) > thresholdM;
    }
}
