using System;

namespace Companion.Geo
{
    /// <summary>Where the sun is in the sky.</summary>
    public readonly struct SunFix
    {
        /// <summary>Degrees clockwise from true north, [0, 360).</summary>
        public readonly double AzimuthDeg;
        /// <summary>Degrees above the horizon, refraction included; negative below it.</summary>
        public readonly double ElevationDeg;
        /// <summary>The sun's declination, degrees.</summary>
        public readonly double DeclinationDeg;

        public SunFix(double azimuthDeg, double elevationDeg, double declinationDeg)
        {
            AzimuthDeg = azimuthDeg;
            ElevationDeg = elevationDeg;
            DeclinationDeg = declinationDeg;
        }
    }

    /// <summary>
    /// Where the sun is at a place and a time, for calibrating the heading against it: no network and no data, only the
    /// date and the position. A port of Compass's src/utils/sun.ts: NOAA's solar position algorithm (the NOAA Solar
    /// Calculator, after Meeus), good to about 0.01 degrees from 1800 to 2100 away from the poles. The elevation includes
    /// NOAA's refraction approximation, so it is the sun as it is seen.
    /// </summary>
    public static class SunPosition
    {
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static double Sin(double deg) => Math.Sin(deg * Angles.DegToRad);
        private static double Cos(double deg) => Math.Cos(deg * Angles.DegToRad);
        private static double Tan(double deg) => Math.Tan(deg * Angles.DegToRad);
        private static double Mod(double x, double m) => ((x % m) + m) % m;

        /// <summary>NOAA's refraction approximation, degrees, for a geometric elevation in degrees.</summary>
        public static double RefractionDeg(double elevationDeg)
        {
            if (elevationDeg > 85) return 0;
            double t = Tan(elevationDeg);
            double arcsec;
            if (elevationDeg > 5)
            {
                arcsec = 58.1 / t - 0.07 / (t * t * t) + 0.000086 / Math.Pow(t, 5);
            }
            else if (elevationDeg > -0.575)
            {
                double e = elevationDeg;
                arcsec = 1735 + e * (-518.2 + e * (103.4 + e * (-12.79 + e * 0.711)));
            }
            else
            {
                arcsec = -20.772 / t;
            }
            return arcsec / 3600;
        }

        /// <summary>The sun seen from a place (longitude east positive) at a moment.</summary>
        public static SunFix Compute(double latDeg, double lonDeg, DateTime date)
        {
            if (date.Kind == DateTimeKind.Unspecified)
            {
                throw new ArgumentException("date must say whether it is UTC or local (DateTimeKind)", nameof(date));
            }
            double ms = (date.ToUniversalTime() - UnixEpoch).TotalMilliseconds;
            double julianDay = ms / 86400000.0 + 2440587.5;
            double t = (julianDay - 2451545) / 36525;

            double meanLongitude = Mod(280.46646 + t * (36000.76983 + t * 0.0003032), 360);
            double meanAnomaly = 357.52911 + t * (35999.05029 - 0.0001537 * t);
            double eccentricity = 0.016708634 - t * (0.000042037 + 0.0000001267 * t);
            double centre =
                Sin(meanAnomaly) * (1.914602 - t * (0.004817 + 0.000014 * t)) +
                Sin(2 * meanAnomaly) * (0.019993 - 0.000101 * t) +
                Sin(3 * meanAnomaly) * 0.000289;
            double omega = 125.04 - 1934.136 * t;
            double apparentLongitude = meanLongitude + centre - 0.00569 - 0.00478 * Sin(omega);
            double meanObliquity = 23 + (26 + (21.448 - t * (46.815 + t * (0.00059 - t * 0.001813))) / 60) / 60;
            double obliquity = meanObliquity + 0.00256 * Cos(omega);
            double declination = Math.Asin(Sin(obliquity) * Sin(apparentLongitude)) * Angles.RadToDeg;

            // The equation of time, minutes.
            double y = Math.Pow(Tan(obliquity / 2), 2);
            double equationOfTime =
                4 * Angles.RadToDeg *
                (y * Sin(2 * meanLongitude) -
                 2 * eccentricity * Sin(meanAnomaly) +
                 4 * eccentricity * y * Sin(meanAnomaly) * Cos(2 * meanLongitude) -
                 0.5 * y * y * Sin(4 * meanLongitude) -
                 1.25 * eccentricity * eccentricity * Sin(2 * meanAnomaly));

            double minutesUtc = Mod(ms / 60000.0, 1440);
            double trueSolarTime = Mod(minutesUtc + equationOfTime + 4 * lonDeg, 1440);
            double hourAngle = trueSolarTime / 4 < 0 ? trueSolarTime / 4 + 180 : trueSolarTime / 4 - 180;

            double cosZenith = Math.Min(1, Math.Max(-1,
                Sin(latDeg) * Sin(declination) + Cos(latDeg) * Cos(declination) * Cos(hourAngle)));
            double zenith = Math.Acos(cosZenith) * Angles.RadToDeg;
            double geometricElevation = 90 - zenith;

            // Azimuth from north, clockwise. At the zenith or a pole it has no value; 180 is returned there.
            double denominator = Cos(latDeg) * Sin(zenith);
            double azimuth = 180;
            if (Math.Abs(denominator) > 1e-12)
            {
                double cosAzimuth = Math.Min(1, Math.Max(-1, (Sin(latDeg) * Cos(zenith) - Sin(declination)) / denominator));
                double fromSouth = Math.Acos(cosAzimuth) * Angles.RadToDeg;
                azimuth = hourAngle > 0 ? Mod(fromSouth + 180, 360) : Mod(540 - fromSouth, 360);
            }

            return new SunFix(azimuth, geometricElevation + RefractionDeg(geometricElevation), declination);
        }
    }
}
