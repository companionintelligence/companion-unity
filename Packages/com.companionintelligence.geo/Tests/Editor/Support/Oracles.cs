using System;

namespace Companion.Geo.Tests
{
    /// <summary>
    /// Second methods, written apart from the package, so a test checks the code against something it did not write:
    /// Vincenty's direct formula (Compass's tests/helpers/geodesic.ts) and the Astronomical Almanac's low-precision sun
    /// (Compass's tests/sun.test.ts).
    /// </summary>
    internal static class Oracles
    {
        private const double A = 6378137;
        private const double F = 1 / 298.257223563;
        private const double B = A * (1 - F);
        private const double Deg = Math.PI / 180;

        /// <summary>The point a distance along a geodesic of WGS-84 from a start and azimuth (Survey Review XXIII, 176, 1975).</summary>
        public static (double lat, double lon) VincentyDestination(double latDeg, double lonDeg, double bearingDeg, double distanceM)
        {
            double alpha1 = bearingDeg * Deg;
            double sinAlpha1 = Math.Sin(alpha1);
            double cosAlpha1 = Math.Cos(alpha1);
            double tanU1 = (1 - F) * Math.Tan(latDeg * Deg);
            double cosU1 = 1 / Math.Sqrt(1 + tanU1 * tanU1);
            double sinU1 = tanU1 * cosU1;
            double sigma1 = Math.Atan2(tanU1, cosAlpha1);
            double sinAlpha = cosU1 * sinAlpha1;
            double cosSqAlpha = 1 - sinAlpha * sinAlpha;
            double uSq = cosSqAlpha * (A * A - B * B) / (B * B);
            double bigA = 1 + uSq / 16384 * (4096 + uSq * (-768 + uSq * (320 - 175 * uSq)));
            double bigB = uSq / 1024 * (256 + uSq * (-128 + uSq * (74 - 47 * uSq)));

            double sigma = distanceM / (B * bigA);
            double cos2SigmaM = 0, sinSigma = 0, cosSigma = 0;
            for (int i = 0; i < 200; i++)
            {
                cos2SigmaM = Math.Cos(2 * sigma1 + sigma);
                sinSigma = Math.Sin(sigma);
                cosSigma = Math.Cos(sigma);
                double deltaSigma = bigB * sinSigma * (cos2SigmaM + bigB / 4 *
                    (cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM) -
                     bigB / 6 * cos2SigmaM * (-3 + 4 * sinSigma * sinSigma) * (-3 + 4 * cos2SigmaM * cos2SigmaM)));
                double next = distanceM / (B * bigA) + deltaSigma;
                bool done = Math.Abs(next - sigma) < 1e-13;
                sigma = next;
                if (done) break;
            }
            cos2SigmaM = Math.Cos(2 * sigma1 + sigma);
            sinSigma = Math.Sin(sigma);
            cosSigma = Math.Cos(sigma);

            double x = sinU1 * sinSigma - cosU1 * cosSigma * cosAlpha1;
            double phi2 = Math.Atan2(sinU1 * cosSigma + cosU1 * sinSigma * cosAlpha1, (1 - F) * Math.Sqrt(sinAlpha * sinAlpha + x * x));
            double lambda = Math.Atan2(sinSigma * sinAlpha1, cosU1 * cosSigma - sinU1 * sinSigma * cosAlpha1);
            double c = F / 16 * cosSqAlpha * (4 + F * (4 - 3 * cosSqAlpha));
            double l = lambda - (1 - c) * F * sinAlpha *
                (sigma + c * sinSigma * (cos2SigmaM + c * cosSigma * (-1 + 2 * cos2SigmaM * cos2SigmaM)));
            double lon = (lonDeg + l / Deg + 540) % 360 - 180;
            return (phi2 / Deg, lon);
        }

        /// <summary>The Almanac's low-precision sun, geometric (no refraction), good to about 0.01 degrees from 1950 to 2050.</summary>
        public static (double azimuthDeg, double elevationDeg, double declinationDeg) AlmanacSun(double latDeg, double lonDeg, DateTime utc)
        {
            double n = (utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds / 86400000.0 + 2440587.5 - 2451545;
            double l = (280.46 + 0.9856474 * n) % 360;
            double g = (357.528 + 0.9856003 * n) % 360 * Deg;
            double lambda = (l + 1.915 * Math.Sin(g) + 0.02 * Math.Sin(2 * g)) * Deg;
            double epsilon = (23.439 - 0.0000004 * n) * Deg;
            double rightAscension = Math.Atan2(Math.Cos(epsilon) * Math.Sin(lambda), Math.Cos(lambda));
            double declination = Math.Asin(Math.Sin(epsilon) * Math.Sin(lambda));
            double gmstHours = (18.697374558 + 24.06570982441908 * n) % 24;
            double hourAngle = (gmstHours * 15 + lonDeg) * Deg - rightAscension;
            double phi = latDeg * Deg;
            double elevation = Math.Asin(Math.Sin(phi) * Math.Sin(declination) + Math.Cos(phi) * Math.Cos(declination) * Math.Cos(hourAngle));
            double azimuth = Math.Atan2(-Math.Sin(hourAngle), Math.Tan(declination) * Math.Cos(phi) - Math.Sin(phi) * Math.Cos(hourAngle));
            return (((azimuth / Deg) % 360 + 360) % 360, elevation / Deg, declination / Deg);
        }
    }

    /// <summary>A seeded xorshift64* generator, so a synthetic test draws the same numbers on every runtime.</summary>
    internal sealed class TestRandom
    {
        private ulong _state;

        public TestRandom(ulong seed)
        {
            _state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
        }

        public double NextDouble()
        {
            _state ^= _state >> 12;
            _state ^= _state << 25;
            _state ^= _state >> 27;
            ulong r = _state * 0x2545F4914F6CDD1DUL;
            return (r >> 11) * (1.0 / (1UL << 53));
        }

        /// <summary>A normal draw by Box-Muller.</summary>
        public double NextGaussian(double sigma = 1)
        {
            double u1 = Math.Max(1e-300, NextDouble());
            double u2 = NextDouble();
            return sigma * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }
    }
}
