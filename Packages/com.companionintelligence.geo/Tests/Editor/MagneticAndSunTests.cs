using System;
using Companion.Geo.Magnetic;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    /// <summary>Compass's tests/declination.test.ts (NOAA's rows are in GeoVectorTests) and tests/sun.test.ts, ported.</summary>
    public class MagneticAndSunTests
    {
        private static DateTime Utc(int y, int mo, int d, int h = 0, int mi = 0, int s = 0) =>
            new DateTime(y, mo, d, h, mi, s, DateTimeKind.Utc);

        [Test]
        public void ReadsDatesInUtcWith2027Point5AtNoonOnTheSecondOfJuly() =>
            Assert.AreEqual(2027.5, MagneticModel.DecimalYear(Utc(2027, 7, 2, 12)), 1e-12);

        [Test]
        public void CoversItsFiveYearsAndNeverExtrapolates()
        {
            Assert.AreEqual(ModelValidity.NotYetValid, MagneticModel.Validity(Utc(2024, 12, 31, 23, 59, 59)));
            Assert.AreEqual(ModelValidity.Valid, MagneticModel.Validity(Utc(2025, 1, 1)));
            Assert.AreEqual(ModelValidity.Valid, MagneticModel.Validity(Utc(2029, 12, 31, 23, 59, 59)));
            Assert.AreEqual(ModelValidity.Expired, MagneticModel.Validity(Utc(2030, 1, 1)));
            Declination expired = MagneticModel.GetDeclination(37.8, -122.4, 0, Utc(2030, 1, 1));
            Assert.AreEqual(DeclinationStatus.Expired, expired.Status);
            Assert.IsFalse(expired.HasValue);
            Assert.IsTrue(double.IsNaN(expired.DeclinationDeg));
        }

        [Test]
        public void UsesNoaasBlackoutAndCautionLimitsAndErrorFormula()
        {
            Assert.AreEqual(DeclinationStatus.Blackout, MagneticModel.StatusForHorizontalIntensity(1999));
            Assert.AreEqual(DeclinationStatus.Blackout, MagneticModel.StatusForHorizontalIntensity(double.NaN));
            Assert.AreEqual(DeclinationStatus.Caution, MagneticModel.StatusForHorizontalIntensity(2000));
            Assert.AreEqual(DeclinationStatus.Ok, MagneticModel.StatusForHorizontalIntensity(6000));
            Assert.AreEqual(Math.Sqrt(0.26 * 0.26 + Math.Pow(5417 / 40000.0, 2)), MagneticModel.DeclinationSigmaDeg(40000), 1e-12);
            Declination pole = MagneticModel.GetDeclination(90, 0, 0, Utc(2026, 11, 23));
            Assert.AreEqual(DeclinationStatus.Blackout, pole.Status, "the north geographic pole is in the blackout zone in 2026");
            Assert.IsFalse(pole.HasValue);
        }

        [Test]
        public void SanFranciscoIsAbout13DegreesEast()
        {
            // NOAA's calculator gives about 12.9 E for San Francisco in late 2026.
            Declination d = MagneticModel.GetDeclination(37.8047, -122.443, 0, Utc(2026, 11, 25));
            Assert.AreEqual(DeclinationStatus.Ok, d.Status);
            Assert.AreEqual(12.9, d.DeclinationDeg, 0.6);
            Assert.Less(d.SigmaDeg, 0.5);
        }

        [Test]
        public void RefusesAPlaceThatIsNotANumberInRange()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => MagneticModel.GetDeclination(91, 0, 0, Utc(2026, 1, 1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => MagneticModel.GetDeclination(0, double.NaN, 0, Utc(2026, 1, 1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => MagneticModel.GetDeclination(0, 0, 900000, Utc(2026, 1, 1)));
            Assert.Throws<ArgumentException>(() => MagneticModel.GetDeclination(0, 0, 0, new DateTime(2026, 1, 1)),
                "a date of unspecified kind is refused rather than guessed");
        }

        [Test]
        public void TheWmm2030Reminder()
        {
            // WMM2025 ends on 2030-01-01. Warn from 180 days before, fail from 14 days before, until it is replaced.
            double daysLeft = (MagneticModel.ValidUntilUtc - DateTime.UtcNow).TotalDays;
            if (daysLeft < 180)
            {
                Console.WriteLine("WMM2025 ends in " + Math.Floor(daysLeft) + " days: replace it with WMM2030 (WmmCoefficients2025.cs).");
            }
            Assert.Greater(daysLeft, 14);
        }

        private static readonly (string name, double lat, double lon)[] Places =
        {
            ("San Francisco", 37.8047, -122.4058),
            ("Phoenix", 33.5, -112),
            ("London", 51.5, -0.12),
            ("Quito", -0.18, -78.47),
            ("Sydney", -33.87, 151.21),
        };

        [Test]
        public void SunAgreesWithTheAlmanacOnAzimuthAndDeclinationThrough2026And2029()
        {
            int compared = 0;
            foreach (var place in Places)
            {
                foreach (DateTime start in new[] { Utc(2026, 1, 1), Utc(2029, 7, 1) })
                {
                    // Every 7 hours 13 minutes for a year: each time of day, each season.
                    for (DateTime t = start; t < start.AddDays(365); t = t.AddMilliseconds(26000000))
                    {
                        SunFix mine = SunPosition.Compute(place.lat, place.lon, t);
                        var theirs = Oracles.AlmanacSun(place.lat, place.lon, t);
                        string where = place.name + " " + t.ToString("o");
                        Assert.Less(Math.Abs(mine.DeclinationDeg - theirs.declinationDeg), 0.02, where);
                        if (theirs.elevationDeg > 2 && theirs.elevationDeg < 80)
                        {
                            Assert.Less(Angles.Between(mine.AzimuthDeg, theirs.azimuthDeg), 0.05, where);
                            compared++;
                        }
                    }
                }
            }
            Assert.Greater(compared, 1000);
        }

        [Test]
        public void SunPutsTheSolsticeAndEquinoxWhereTheyAre()
        {
            // 2026: the March equinox at 14:46 UTC on the 20th, the June solstice at 08:24 UTC on the 21st.
            Assert.Less(Math.Abs(SunPosition.Compute(0, 0, Utc(2026, 3, 20, 14, 46)).DeclinationDeg), 0.01);
            Assert.AreEqual(23.436, SunPosition.Compute(0, 0, Utc(2026, 6, 21, 8, 24)).DeclinationDeg, 0.005);
        }

        [Test]
        public void RefractionRaisesTheSunAtTheHorizonAndBarelyHighUp()
        {
            DateTime day = Utc(2026, 11, 23, 12);
            foreach (var place in Places)
            {
                for (int minutes = 0; minutes < 1440; minutes += 7)
                {
                    DateTime at = day.AddMinutes(minutes);
                    double seen = SunPosition.Compute(place.lat, place.lon, at).ElevationDeg;
                    double geometric = Oracles.AlmanacSun(place.lat, place.lon, at).elevationDeg;
                    if (Math.Abs(geometric) < 0.3) Assert.Greater(seen - geometric, 0.35, place.name);
                    if (geometric > 45) Assert.Less(Math.Abs(seen - geometric), 0.05, place.name);
                }
            }
        }
    }
}
