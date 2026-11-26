using System;

namespace Companion.Geo.Magnetic
{
    /// <summary>What the model says about a declination at a place and a date.</summary>
    public enum DeclinationStatus
    {
        /// <summary>H at least 6000 nT.</summary>
        Ok,
        /// <summary>2000 nT &lt;= H &lt; 6000 nT: a weak field, and sigma is large.</summary>
        Caution,
        /// <summary>H below 2000 nT: NOAA's blackout zone, no usable value.</summary>
        Blackout,
        /// <summary>The date is on or after 2030-01-01.</summary>
        Expired,
        /// <summary>The date is before 2025-01-01.</summary>
        NotYetValid,
    }

    /// <summary>A declination with NOAA's error; the numbers are set for <c>Ok</c> and <c>Caution</c> only.</summary>
    public readonly struct Declination
    {
        public readonly DeclinationStatus Status;
        /// <summary>East positive, degrees. NaN unless <see cref="HasValue"/>.</summary>
        public readonly double DeclinationDeg;
        /// <summary>NOAA's 1-sigma error, degrees. NaN unless <see cref="HasValue"/>.</summary>
        public readonly double SigmaDeg;
        /// <summary>Horizontal intensity, nT. NaN when the date is outside the model.</summary>
        public readonly double HorizontalIntensityNT;

        public Declination(DeclinationStatus status, double declinationDeg, double sigmaDeg, double hNT)
        {
            Status = status;
            DeclinationDeg = declinationDeg;
            SigmaDeg = sigmaDeg;
            HorizontalIntensityNT = hNT;
        }

        public bool HasValue => Status == DeclinationStatus.Ok || Status == DeclinationStatus.Caution;
    }

    /// <summary>The field vector at a place and date, geodetic frame: X north, Y east, Z down, nT.</summary>
    public readonly struct MagneticFieldVector
    {
        public readonly double XNT;
        public readonly double YNT;
        public readonly double ZNT;
        public readonly double HNT;
        public readonly double FNT;
        /// <summary>Inclination (dip), positive when the field points down, degrees.</summary>
        public readonly double InclinationDeg;
        /// <summary>The declination with none of the guards. Correct a compass with <see cref="MagneticModel.GetDeclination"/>, never this.</summary>
        public readonly double UnguardedDeclinationDeg;

        public MagneticFieldVector(double x, double y, double z, double h, double f, double inclinationDeg, double declinationDeg)
        {
            XNT = x;
            YNT = y;
            ZNT = z;
            HNT = h;
            FNT = f;
            InclinationDeg = inclinationDeg;
            UnguardedDeclinationDeg = declinationDeg;
        }
    }

    public enum ModelValidity
    {
        Valid,
        Expired,
        NotYetValid,
    }

    /// <summary>
    /// Magnetic declination from the World Magnetic Model WMM2025: pure, no dependency, no network. A port of Compass's
    /// src/utils/declination.ts (itself from Companion Scan), checked against NOAA's 12 published test rows
    /// (Tests/Fixtures~/geo-vectors/wmm2025.json).
    ///
    /// A phone's compass reads magnetic north; a bearing on a map is a true one:
    /// <c>true bearing = magnetic bearing + declination</c> (declination east positive).
    ///
    /// The method is the WMM technical report's (Chulliat et al., NOAA NCEI, 2025, doi:10.25923/prbc-s316): g and h
    /// moved to the date by their annual rates; the geodetic latitude and height turned into a geocentric radius and
    /// latitude; the potential's gradient summed to degree and order 12 with Schmidt semi-normalised associated Legendre
    /// functions; the vector turned back into geodetic axes. P / cos(latitude) is its own recurrence, so nothing divides
    /// by cos(latitude): at a pole the result is the limit along the meridian. Dates are read in UTC.
    ///
    /// Outside 2025-01-01 to 2030-01-01 the model is never extrapolated. Before 2030-01-01, replace the coefficients with
    /// WMM2030 (see <see cref="WmmCoefficients2025"/>); the test suite warns from 180 days before.
    /// </summary>
    public static class MagneticModel
    {
        public const string ModelName = "WMM2025";
        /// <summary>Below this horizontal intensity NOAA calls a place a blackout zone, nT.</summary>
        public const double BlackoutHNT = 2000;
        /// <summary>Below this horizontal intensity NOAA asks for caution, nT.</summary>
        public const double CautionHNT = 6000;
        /// <summary>The part of NOAA's 1-sigma declination error that does not depend on the field, degrees.</summary>
        public const double SigmaDFloorDeg = 0.26;
        /// <summary>The field-strength term of NOAA's declination error, nT times degrees: 5417 / H.</summary>
        public const double SigmaDFieldTermNTDeg = 5417;
        /// <summary>Lowest height the model is used at, metres above the ellipsoid (NOAA's calculator: -1 km).</summary>
        public const double MinHeightM = -1000;
        /// <summary>Highest height the model is used at, metres above the ellipsoid (NOAA's calculator: 850 km).</summary>
        public const double MaxHeightM = 850000;

        private const double ReferenceRadiusKm = 6371.2;
        private const double AKm = Wgs84.SemiMajorAxisM / 1000.0;
        private const double E2 = Wgs84.EccentricitySquared;

        private static readonly int NMax;
        private static readonly int Triangle;
        private static readonly DateTime ValidFrom = new DateTime(WmmCoefficients2025.Epoch, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime ValidUntil = new DateTime(WmmCoefficients2025.ValidUntil, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        static MagneticModel()
        {
            int nMax = 0;
            double[] rows = WmmCoefficients2025.Rows;
            for (int i = 0; i < rows.Length; i += WmmCoefficients2025.ColumnCount)
            {
                nMax = Math.Max(nMax, (int)rows[i]);
            }
            NMax = nMax;
            Triangle = (NMax + 1) * (NMax + 2) / 2;
        }

        private static int At(int n, int m) => n * (n + 1) / 2 + m;

        /// <summary>The first day the model covers, 00:00 UTC.</summary>
        public static DateTime ValidFromUtc => ValidFrom;

        /// <summary>The first day the model no longer covers, 00:00 UTC.</summary>
        public static DateTime ValidUntilUtc => ValidUntil;

        /// <summary>The date as a decimal year in UTC: 2027-07-02T12:00:00Z is 2027.5.</summary>
        public static double DecimalYear(DateTime date)
        {
            DateTime utc = ToUtc(date);
            var start = new DateTime(utc.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var next = start.AddYears(1);
            return utc.Year + (utc - start).TotalMilliseconds / (next - start).TotalMilliseconds;
        }

        /// <summary>Whether the model covers this date: from 2025-01-01 up to, not including, 2030-01-01.</summary>
        public static ModelValidity Validity(DateTime date)
        {
            DateTime utc = ToUtc(date);
            if (utc < ValidFrom) return ModelValidity.NotYetValid;
            if (utc >= ValidUntil) return ModelValidity.Expired;
            return ModelValidity.Valid;
        }

        /// <summary>What a horizontal intensity in nT means for a compass. A NaN is a blackout.</summary>
        public static DeclinationStatus StatusForHorizontalIntensity(double hNT)
        {
            if (!(hNT >= BlackoutHNT)) return DeclinationStatus.Blackout;
            return hNT < CautionHNT ? DeclinationStatus.Caution : DeclinationStatus.Ok;
        }

        /// <summary>NOAA's 1-sigma declination error, degrees, for a horizontal intensity in nT.</summary>
        public static double DeclinationSigmaDeg(double hNT)
        {
            double field = SigmaDFieldTermNTDeg / hNT;
            return Math.Sqrt(SigmaDFloorDeg * SigmaDFloorDeg + field * field);
        }

        /// <summary>
        /// The magnetic declination at a place and a date, east positive, with NOAA's error and the guards. Throws an
        /// <see cref="ArgumentOutOfRangeException"/> for a latitude beyond +/-90, a non-finite longitude, or a height
        /// outside -1 km to 850 km. Pass a height of 0 when it is not known: 100 m moves the declination by under 0.01
        /// degrees.
        /// </summary>
        public static Declination GetDeclination(double latDeg, double lonDeg, double heightM, DateTime date)
        {
            AssertPlace(latDeg, lonDeg, heightM);
            switch (Validity(date))
            {
                case ModelValidity.Expired:
                    return new Declination(DeclinationStatus.Expired, double.NaN, double.NaN, double.NaN);
                case ModelValidity.NotYetValid:
                    return new Declination(DeclinationStatus.NotYetValid, double.NaN, double.NaN, double.NaN);
            }

            MagneticFieldVector field = FieldAt(latDeg, lonDeg, heightM / 1000.0, DecimalYear(date));
            DeclinationStatus status = StatusForHorizontalIntensity(field.HNT);
            if (status == DeclinationStatus.Blackout)
            {
                return new Declination(status, double.NaN, double.NaN, field.HNT);
            }
            return new Declination(status, field.UnguardedDeclinationDeg, DeclinationSigmaDeg(field.HNT), field.HNT);
        }

        /// <summary>
        /// The full field at a place and date, or false when the date is outside the model. The blackout and caution
        /// guards do not apply here.
        /// </summary>
        public static bool TryGetField(double latDeg, double lonDeg, double heightM, DateTime date, out MagneticFieldVector field)
        {
            AssertPlace(latDeg, lonDeg, heightM);
            if (Validity(date) != ModelValidity.Valid)
            {
                field = default;
                return false;
            }
            field = FieldAt(latDeg, lonDeg, heightM / 1000.0, DecimalYear(date));
            return true;
        }

        private static DateTime ToUtc(DateTime date)
        {
            if (date.Kind == DateTimeKind.Unspecified)
            {
                throw new ArgumentException("date must say whether it is UTC or local (DateTimeKind)", nameof(date));
            }
            return date.ToUniversalTime();
        }

        private static void AssertPlace(double latDeg, double lonDeg, double heightM)
        {
            if (double.IsNaN(latDeg) || double.IsInfinity(latDeg) || latDeg < -90 || latDeg > 90)
                throw new ArgumentOutOfRangeException(nameof(latDeg), latDeg, "latitude must be a number from -90 to 90");
            if (double.IsNaN(lonDeg) || double.IsInfinity(lonDeg))
                throw new ArgumentOutOfRangeException(nameof(lonDeg), lonDeg, "longitude must be a finite number");
            if (double.IsNaN(heightM) || double.IsInfinity(heightM) || heightM < MinHeightM || heightM > MaxHeightM)
                throw new ArgumentOutOfRangeException(nameof(heightM), heightM,
                    "height must be a number from -1000 to 850000 m; pass 0 when it is not known");
        }

        private static void Legendre(double sinLat, double cosLat, double[] p, double[] dp, double[] q)
        {
            Array.Clear(p, 0, p.Length);
            Array.Clear(dp, 0, dp.Length);
            Array.Clear(q, 0, q.Length);
            p[0] = 1;
            for (int n = 1; n <= NMax; n++)
            {
                int diagonal = At(n, n);
                if (n == 1)
                {
                    p[diagonal] = cosLat;
                    dp[diagonal] = -sinLat;
                    q[diagonal] = 1;
                }
                else
                {
                    double k = Math.Sqrt((2.0 * n - 1) / (2.0 * n));
                    int previous = At(n - 1, n - 1);
                    p[diagonal] = k * cosLat * p[previous];
                    dp[diagonal] = k * (cosLat * dp[previous] - sinLat * p[previous]);
                    q[diagonal] = k * cosLat * q[previous];
                }
                for (int m = 0; m < n; m++)
                {
                    int here = At(n, m);
                    int one = At(n - 1, m);
                    double root = Math.Sqrt((double)n * n - (double)m * m);
                    double pv = (2.0 * n - 1) * sinLat * p[one];
                    double dpv = (2.0 * n - 1) * (cosLat * p[one] + sinLat * dp[one]);
                    double qv = (2.0 * n - 1) * sinLat * q[one];
                    if (n - 2 >= m)
                    {
                        int two = At(n - 2, m);
                        double k2 = Math.Sqrt((double)(n - 1) * (n - 1) - (double)m * m);
                        pv -= k2 * p[two];
                        dpv -= k2 * dp[two];
                        qv -= k2 * q[two];
                    }
                    p[here] = pv / root;
                    dp[here] = dpv / root;
                    q[here] = m >= 1 ? qv / root : 0;
                }
            }
        }

        private static MagneticFieldVector FieldAt(double latDeg, double lonDeg, double heightKm, double year)
        {
            // Geodetic latitude and height to a geocentric radius and latitude on the WGS-84 ellipsoid.
            double phi = latDeg * Angles.DegToRad;
            double sinPhi = Math.Sin(phi);
            double cosPhi = Math.Cos(phi);
            double primeVertical = AKm / Math.Sqrt(1 - E2 * sinPhi * sinPhi);
            double horizontal = (primeVertical + heightKm) * cosPhi;
            double vertical = (primeVertical * (1 - E2) + heightKm) * sinPhi;
            double r = Math.Sqrt(horizontal * horizontal + vertical * vertical);
            double sinLat = vertical / r;
            double cosLat = horizontal / r;

            double lambda = Angles.Wrap180(lonDeg) * Angles.DegToRad;
            var cosMLon = new double[NMax + 1];
            var sinMLon = new double[NMax + 1];
            for (int m = 0; m <= NMax; m++)
            {
                cosMLon[m] = Math.Cos(m * lambda);
                sinMLon[m] = Math.Sin(m * lambda);
            }

            // (a / r)^(n + 2) for n = 0..NMax
            double ratio = ReferenceRadiusKm / r;
            var radial = new double[NMax + 1];
            radial[0] = ratio * ratio;
            for (int n = 1; n <= NMax; n++) radial[n] = radial[n - 1] * ratio;

            var p = new double[Triangle];
            var dp = new double[Triangle];
            var q = new double[Triangle];
            Legendre(sinLat, cosLat, p, dp, q);

            double dt = year - WmmCoefficients2025.Epoch;
            double north = 0, east = 0, down = 0;
            double[] rows = WmmCoefficients2025.Rows;
            for (int i = 0; i < rows.Length; i += WmmCoefficients2025.ColumnCount)
            {
                int n = (int)rows[i];
                int m = (int)rows[i + 1];
                double g = rows[i + 2] + dt * rows[i + 4];
                double h = rows[i + 3] + dt * rows[i + 5];
                int k = At(n, m);
                double cosine = g * cosMLon[m] + h * sinMLon[m];
                double sine = g * sinMLon[m] - h * cosMLon[m];
                north -= radial[n] * cosine * dp[k];
                down -= (n + 1) * radial[n] * cosine * p[k];
                east += radial[n] * m * sine * q[k];
            }

            // Geocentric (north, east, down) to geodetic: a turn about the east axis by the angle between the latitudes.
            double cosPsi = cosLat * cosPhi + sinLat * sinPhi;
            double sinPsi = sinLat * cosPhi - cosLat * sinPhi;
            double x = north * cosPsi - down * sinPsi;
            double y = east;
            double z = north * sinPsi + down * cosPsi;
            double hNT = Math.Sqrt(x * x + y * y);
            return new MagneticFieldVector(
                x, y, z, hNT,
                Math.Sqrt(hNT * hNT + z * z),
                Math.Atan2(z, hNT) * Angles.RadToDeg,
                Math.Atan2(y, x) * Angles.RadToDeg);
        }
    }
}
