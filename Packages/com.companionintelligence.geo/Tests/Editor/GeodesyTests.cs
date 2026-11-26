using System;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    /// <summary>Compass's tests/geo.test.ts and tests/enu.test.ts, ported, plus the inverse conversions that are new here.</summary>
    public class GeodesyTests
    {
        private static readonly (string name, double lat, double lon)[] Origins =
        {
            ("equator", 0, 10),
            ("Phoenix", 33.5, -112),
            ("San Francisco", 37.8047, -122.4),
            ("Seattle", 47.6, -122.3),
            ("Sydney", -33.87, 151.21),
            ("Tromso", 69.65, 18.96),
        };

        [Test]
        public void ZeroDistanceForIdenticalPoints() =>
            Assert.AreEqual(0, Geodesy.HaversineDistanceM(37.7749, -122.4194, 37.7749, -122.4194), 1e-6);

        [Test]
        public void SanFranciscoToLosAngelesIsAbout559Km()
        {
            double km = Geodesy.HaversineDistanceM(37.7749, -122.4194, 34.0522, -118.2437) / 1000;
            Assert.Greater(km, 540);
            Assert.Less(km, 590);
        }

        [Test]
        public void CardinalBearings()
        {
            string[] want = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
            for (int i = 0; i < 8; i++) Assert.AreEqual(want[i], Geodesy.BearingToCardinal(i * 45));
            Assert.AreEqual("N", Geodesy.BearingToCardinal(359));
            Assert.AreEqual("NW", Geodesy.BearingToCardinal(-50), "a negative bearing wraps first");
            Assert.AreEqual("NE", Geodesy.BearingToCardinal(22.5), "halves go up, as in JavaScript");
        }

        [Test]
        public void SanFranciscoToLosAngelesBearsSouthEast()
        {
            double b = Geodesy.BearingDeg(37.7749, -122.4194, 34.0522, -118.2437);
            Assert.Greater(b, 120);
            Assert.Less(b, 160);
        }

        [Test]
        public void HorizonCurveAndElevation()
        {
            Assert.Greater(Geodesy.DistanceToHorizonM(1000), Geodesy.DistanceToHorizonM(1));
            Assert.Greater(Geodesy.EarthCurvatureDropM(10000), Geodesy.EarthCurvatureDropM(1000));
            Assert.Less(Math.Abs(Geodesy.ElevationAngleDeg(0, 0, 10000)), 1);
        }

        [Test]
        public void FormatsDistancesAsCompassDoes()
        {
            Assert.AreEqual("0m", Geodesy.FormatDistance(0));
            Assert.AreEqual("413m", Geodesy.FormatDistance(412.5));
            Assert.AreEqual("999m", Geodesy.FormatDistance(999.4));
            Assert.AreEqual("1.0km", Geodesy.FormatDistance(1000));
            Assert.AreEqual("12.3km", Geodesy.FormatDistance(12345));
        }

        [Test]
        public void BoundingBoxIsSymmetricAndSpansRadiusOverR()
        {
            GeoBox box = Geodesy.BoundingBox(45, 10, 10000);
            double latHalf = 10000 / 6371000.0 * (180 / Math.PI);
            Assert.AreEqual(latHalf, box.MaxLat - 45, 1e-9);
            Assert.AreEqual(latHalf, 45 - box.MinLat, 1e-9);
            Assert.AreEqual(10 - box.MinLon, box.MaxLon - 10, 1e-9);
        }

        [Test]
        public void BoundingBoxIsAsWideAsTallAtTheEquatorAndTwiceAt60()
        {
            GeoBox eq = Geodesy.BoundingBox(0, 30, 10000);
            Assert.AreEqual(eq.MaxLat - eq.MinLat, eq.MaxLon - eq.MinLon, 1e-6);
            GeoBox at60 = Geodesy.BoundingBox(60, 0, 10000);
            Assert.AreEqual(2, (at60.MaxLon - at60.MinLon) / (at60.MaxLat - at60.MinLat), 0.01);
        }

        [Test]
        public void BoundingBoxNeverExcludesAPointHaversinePutsInside()
        {
            foreach (double lat in new double[] { -70, -30, 0, 45, 80, 88 })
            {
                const double radius = 50000;
                GeoBox box = Geodesy.BoundingBox(lat, 0, radius);
                for (int bearing = 0; bearing < 360; bearing += 3)
                {
                    double b = bearing * Math.PI / 180;
                    double d = 0.9999 * radius / 6371000;
                    double phi1 = lat * Math.PI / 180;
                    double phi2 = Math.Asin(Math.Sin(phi1) * Math.Cos(d) + Math.Cos(phi1) * Math.Sin(d) * Math.Cos(b));
                    double dLon = Math.Atan2(Math.Sin(b) * Math.Sin(d) * Math.Cos(phi1), Math.Cos(d) - Math.Sin(phi1) * Math.Sin(phi2));
                    double pLat = phi2 * 180 / Math.PI, pLon = dLon * 180 / Math.PI;
                    Assert.LessOrEqual(Geodesy.HaversineDistanceM(lat, 0, pLat, pLon), radius);
                    Assert.IsTrue(box.Contains(pLat, pLon), lat + " at " + bearing);
                }
            }
        }

        [Test]
        public void BoundingBoxCoversEveryLongitudeWhenItReachesAPole()
        {
            GeoBox north = Geodesy.BoundingBox(89.9, 20, 50000);
            Assert.AreEqual(89.9 - 0.4496, north.MinLat, 1e-3);
            Assert.AreEqual(90, north.MaxLat);
            Assert.AreEqual(-180, north.MinLon);
            Assert.AreEqual(180, north.MaxLon);
            GeoBox south = Geodesy.BoundingBox(-89.9, 20, 50000);
            Assert.AreEqual(-90, south.MinLat);
            Assert.AreEqual(-89.9 + 0.4496, south.MaxLat, 1e-3);
            foreach (double lat in new double[] { 90, -90 })
            {
                GeoBox onPole = Geodesy.BoundingBox(lat, 0, 1000);
                Assert.AreEqual(-180, onPole.MinLon);
                Assert.AreEqual(180, onPole.MaxLon);
            }
            GeoBox near = Geodesy.BoundingBox(89, 0, 1000);
            Assert.Less(near.MaxLat, 90);
            Assert.Greater(near.MaxLon - near.MinLon, 1);
            Assert.Less(near.MaxLon - near.MinLon, 2);
        }

        [Test]
        public void EcefPutsTheEquatorAndPolesWhereTheEllipsoidHasThem()
        {
            Vec3d e0 = Ecef.FromGeodetic(0, 0, 0);
            Assert.AreEqual(Wgs84.SemiMajorAxisM, e0.X, 1e-6);
            Assert.AreEqual(0, e0.Y, 1e-6);
            Assert.AreEqual(0, e0.Z, 1e-6);
            Vec3d e90 = Ecef.FromGeodetic(0, 90, 0);
            Assert.AreEqual(0, e90.X, 1e-6);
            Assert.AreEqual(Wgs84.SemiMajorAxisM, e90.Y, 1e-6);
            Assert.AreEqual(Wgs84.SemiMinorAxisM, Ecef.FromGeodetic(90, 0, 0).Z, 1e-6);
            Assert.AreEqual(-Wgs84.SemiMinorAxisM - 100, Ecef.FromGeodetic(-90, 0, 100).Z, 1e-6);
        }

        [Test]
        public void EcefInverseRoundTripsFromDeepToOrbit()
        {
            var rng = new TestRandom(7);
            for (int i = 0; i < 2000; i++)
            {
                double lat = rng.NextDouble() * 180 - 90;
                double lon = rng.NextDouble() * 360 - 180;
                double h = i % 4 == 0 ? rng.NextDouble() * 4e7 : rng.NextDouble() * 10000 - 1000;
                GeoPoint back = Ecef.ToGeodetic(Ecef.FromGeodetic(lat, lon, h));
                Assert.AreEqual(lat, back.LatitudeDeg, 1e-10, "lat " + i);
                if (Math.Abs(lat) < 89.9999) Assert.LessOrEqual(Angles.Between(lon, back.LongitudeDeg), 1e-10, "lon " + i);
                Assert.AreEqual(h, back.HeightM, 1e-4, "h " + i);
            }
        }

        [Test]
        public void EnuReadsHeightStraightUpAtTheOrigin()
        {
            foreach (var o in Origins)
            {
                Enu enu = new EnuFrame(o.lat, o.lon).ToEnu(o.lat, o.lon, 340);
                Assert.Less(Math.Abs(enu.East), 1e-6, o.name);
                Assert.Less(Math.Abs(enu.North), 1e-6, o.name);
                Assert.AreEqual(340, enu.Up, 1e-6, o.name);
            }
        }

        [Test]
        public void EnuGivesAPointPlacedByVincentyItsBearingAndDistance()
        {
            foreach (var o in Origins)
            {
                var frame = new EnuFrame(o.lat, o.lon);
                foreach (double distance in new double[] { 1000, 10000 })
                {
                    for (int bearing = 0; bearing < 360; bearing += 15)
                    {
                        var (lat, lon) = Oracles.VincentyDestination(o.lat, o.lon, bearing, distance);
                        Enu enu = frame.ToEnu(lat, lon, 0);
                        string label = o.name + " " + distance + " m at " + bearing;
                        Assert.Less(Angles.Between(enu.BearingDeg, bearing), 1e-5, label);
                        // The chord is a hair shorter than the arc: under 2 mm at 10 km.
                        Assert.Less(Math.Abs(enu.HorizontalDistance - distance), 0.002 * (distance / 1000), label);
                    }
                }
            }
        }

        [Test]
        public void EnuDropsADistantPointByTheCurve()
        {
            foreach (var o in Origins)
            {
                var frame = new EnuFrame(o.lat, o.lon);
                foreach (double bearing in new double[] { 0, 45, 90 })
                {
                    var (lat, lon) = Oracles.VincentyDestination(o.lat, o.lon, bearing, 80000);
                    double up = frame.ToEnu(lat, lon, 0).Up;
                    Assert.Less(up, -(80000.0 * 80000.0) / (2 * 6400000), o.name);
                    Assert.Greater(up, -(80000.0 * 80000.0) / (2 * 6335000), o.name);
                }
            }
        }

        [Test]
        public void EnuMeasuresAcrossTheAntimeridianTheShortWay()
        {
            Enu enu = new EnuFrame(10, 179.999).ToEnu(10, -179.999, 0);
            Assert.Greater(enu.East, 218);
            Assert.Less(enu.East, 220);
        }

        [Test]
        public void BearingIsTheTangentDirectionNotTheGreatCircle()
        {
            foreach (var o in Origins)
            {
                for (int bearing = 0; bearing < 360; bearing += 15)
                {
                    var (lat, lon) = Oracles.VincentyDestination(o.lat, o.lon, bearing, 500);
                    Assert.Less(Angles.Between(Geodesy.BearingDeg(o.lat, o.lon, lat, lon), bearing), 1e-5, o.name + " " + bearing);
                }
            }
        }

        [Test]
        public void EnuRoundTripsThroughGeodetic()
        {
            var rng = new TestRandom(11);
            foreach (var o in Origins)
            {
                var frame = new EnuFrame(o.lat, o.lon, 12);
                for (int i = 0; i < 200; i++)
                {
                    var enu = new Enu(rng.NextGaussian(20000), rng.NextGaussian(20000), rng.NextGaussian(500));
                    Enu back = frame.ToEnu(frame.ToGeodetic(enu));
                    Assert.AreEqual(enu.East, back.East, 1e-6, o.name);
                    Assert.AreEqual(enu.North, back.North, 1e-6, o.name);
                    Assert.AreEqual(enu.Up, back.Up, 1e-6, o.name);
                }
            }
        }

        [Test]
        public void FloatingOriginUsesUnityAxesAndRecentres()
        {
            var origin = new FloatingOrigin(new GeoPoint(37.8047, -122.443));
            var (lat, lon) = Oracles.VincentyDestination(37.8047, -122.443, 0, 100);
            Vec3d north = origin.ToLocal(lat, lon, 0);
            Assert.AreEqual(0, north.X, 1e-6, "x is east");
            Assert.AreEqual(100, north.Z, 0.01, "z is north");
            Assert.Less(north.Y, 0, "the curve drops it a little");
            (lat, lon) = Oracles.VincentyDestination(37.8047, -122.443, 90, 100);
            Assert.AreEqual(100, origin.ToLocal(lat, lon, 0).X, 0.01, "x is east");
            GeoPoint back = origin.ToGeodetic(new Vec3d(30, 2, -40));
            Vec3d again = origin.ToLocal(back);
            Assert.AreEqual(30, again.X, 1e-6);
            Assert.AreEqual(2, again.Y, 1e-6);
            Assert.AreEqual(-40, again.Z, 1e-6);
            Assert.IsFalse(origin.NeedsRecenter(37.8047, -122.443));
            (lat, lon) = Oracles.VincentyDestination(37.8047, -122.443, 200, 1200);
            Assert.IsTrue(origin.NeedsRecenter(lat, lon));
        }

        [Test]
        public void AnglesWrapAndAverageOnTheCircle()
        {
            Assert.AreEqual(0, Angles.Wrap360(360));
            Assert.AreEqual(0, Angles.Wrap360(-1e-15));
            Assert.AreEqual(350, Angles.Wrap360(-10), 1e-12);
            Assert.AreEqual(-180, Angles.Wrap180(180));
            Assert.AreEqual(-20, Angles.Delta(10, 350), 1e-12);
            Assert.IsTrue(Angles.TryCircularMean(new[] { (350.0, 1.0), (10.0, 1.0) }, out double mean, out double r));
            Assert.Less(Angles.Between(mean, 0), 1e-9);
            Assert.Greater(r, 0.98);
            Assert.IsFalse(Angles.TryCircularMean(new[] { (0.0, 1.0), (180.0, 1.0) }, out _, out _), "opposite directions cancel");
        }
    }
}
