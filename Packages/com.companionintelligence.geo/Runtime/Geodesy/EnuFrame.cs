using System;

namespace Companion.Geo
{
    /// <summary>East, north and up, in metres.</summary>
    [Serializable]
    public readonly struct Enu
    {
        public readonly double East;
        public readonly double North;
        public readonly double Up;

        public Enu(double east, double north, double up)
        {
            East = east;
            North = north;
            Up = up;
        }

        /// <summary>The same offset on Unity's axes: x east, y up, z north.</summary>
        public Vec3d ToUnity() => new Vec3d(East, Up, North);

        public static Enu FromUnity(Vec3d v) => new Enu(v.X, v.Z, v.Y);

        /// <summary>The horizontal distance, metres.</summary>
        public double HorizontalDistance => Math.Sqrt(East * East + North * North);

        /// <summary>The direction clockwise from true north, [0, 360): atan2(east, north). 0 for a point straight up.</summary>
        public double BearingDeg => Angles.Wrap360(Math.Atan2(East, North) * Angles.RadToDeg);
    }

    /// <summary>
    /// The tangent frame at a geodetic origin: exact WGS-84 geodetic to ECEF to east, north and up (Compass's enu.ts,
    /// docs/AUDIT.md F-44 there). Bearings are the ellipsoid's, and the earth's curve is in <c>Up</c>: about -0.08 m at
    /// 1 km and -502 m at 80 km for a point at the origin's height.
    /// </summary>
    public sealed class EnuFrame
    {
        private readonly Vec3d _origin;
        private readonly double _sinPhi;
        private readonly double _cosPhi;
        private readonly double _sinLambda;
        private readonly double _cosLambda;

        public GeoPoint Origin { get; }

        public EnuFrame(double latDeg, double lonDeg, double heightM = 0)
            : this(new GeoPoint(latDeg, lonDeg, heightM))
        {
        }

        public EnuFrame(GeoPoint origin)
        {
            Origin = origin;
            _origin = Ecef.FromGeodetic(origin);
            _sinPhi = Math.Sin(origin.LatitudeDeg * Angles.DegToRad);
            _cosPhi = Math.Cos(origin.LatitudeDeg * Angles.DegToRad);
            _sinLambda = Math.Sin(origin.LongitudeDeg * Angles.DegToRad);
            _cosLambda = Math.Cos(origin.LongitudeDeg * Angles.DegToRad);
        }

        public Enu ToEnu(double latDeg, double lonDeg, double heightM) => FromEcef(Ecef.FromGeodetic(latDeg, lonDeg, heightM));

        public Enu ToEnu(GeoPoint p) => ToEnu(p.LatitudeDeg, p.LongitudeDeg, p.HeightM);

        public Enu FromEcef(Vec3d ecef)
        {
            double dx = ecef.X - _origin.X;
            double dy = ecef.Y - _origin.Y;
            double dz = ecef.Z - _origin.Z;
            return new Enu(
                -_sinLambda * dx + _cosLambda * dy,
                -_sinPhi * _cosLambda * dx - _sinPhi * _sinLambda * dy + _cosPhi * dz,
                _cosPhi * _cosLambda * dx + _cosPhi * _sinLambda * dy + _sinPhi * dz);
        }

        /// <summary>The ECEF metres of an offset in this frame (the transpose of <see cref="FromEcef"/>).</summary>
        public Vec3d ToEcef(Enu enu)
        {
            double e = enu.East, n = enu.North, u = enu.Up;
            return new Vec3d(
                _origin.X - _sinLambda * e - _sinPhi * _cosLambda * n + _cosPhi * _cosLambda * u,
                _origin.Y + _cosLambda * e - _sinPhi * _sinLambda * n + _cosPhi * _sinLambda * u,
                _origin.Z + _cosPhi * n + _sinPhi * u);
        }

        /// <summary>The geodetic point at an offset from the origin.</summary>
        public GeoPoint ToGeodetic(Enu enu) => Ecef.ToGeodetic(ToEcef(enu));

        public GeoPoint ToGeodetic(double east, double north, double up) => ToGeodetic(new Enu(east, north, up));
    }
}
