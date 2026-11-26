using System;
using System.Globalization;

namespace Companion.Geo
{
    /// <summary>
    /// A geodetic point on WGS-84: latitude and longitude in degrees, height in metres. Heights are used as given (see
    /// <see cref="EnuFrame"/>): the app's sources do not agree on a vertical datum, and between points a few kilometres
    /// apart the difference cancels.
    /// </summary>
    [Serializable]
    public readonly struct GeoPoint : IEquatable<GeoPoint>
    {
        public readonly double LatitudeDeg;
        public readonly double LongitudeDeg;
        public readonly double HeightM;

        public GeoPoint(double latitudeDeg, double longitudeDeg, double heightM = 0)
        {
            LatitudeDeg = latitudeDeg;
            LongitudeDeg = longitudeDeg;
            HeightM = heightM;
        }

        /// <summary>The same place at another height.</summary>
        public GeoPoint WithHeight(double heightM) => new GeoPoint(LatitudeDeg, LongitudeDeg, heightM);

        /// <summary>Whether all three numbers are finite and the latitude is within +/-90.</summary>
        public bool IsValid =>
            !double.IsNaN(LatitudeDeg) && !double.IsInfinity(LatitudeDeg) &&
            !double.IsNaN(LongitudeDeg) && !double.IsInfinity(LongitudeDeg) &&
            !double.IsNaN(HeightM) && !double.IsInfinity(HeightM) &&
            LatitudeDeg >= -90 && LatitudeDeg <= 90;

        public bool Equals(GeoPoint other) =>
            LatitudeDeg.Equals(other.LatitudeDeg) && LongitudeDeg.Equals(other.LongitudeDeg) && HeightM.Equals(other.HeightM);

        public override bool Equals(object obj) => obj is GeoPoint other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(LatitudeDeg, LongitudeDeg, HeightM);

        public static bool operator ==(GeoPoint a, GeoPoint b) => a.Equals(b);

        public static bool operator !=(GeoPoint a, GeoPoint b) => !a.Equals(b);

        public override string ToString() =>
            string.Format(CultureInfo.InvariantCulture, "{0:0.0000000}, {1:0.0000000}, {2:0.0} m", LatitudeDeg, LongitudeDeg, HeightM);
    }
}
