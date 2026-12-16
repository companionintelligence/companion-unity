using System;
using System.Linq;
using Companion.Geo;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Apps.Compass.Tests
{
    public class CompassLayerTests
    {
        private static readonly DateTime Epoch = new DateTime(2000, 6, 27, 18, 50, 19, 734, DateTimeKind.Utc);
        private const string Tle = "VANGUARD 1\n1 00005U 58002B   00179.78495062  .00000023  00000-0  28098-4 0  4753\n" +
                                   "2 00005  34.2682 348.7242 1859667 331.7664  19.3264 10.82419157413667";

        [Test]
        public void OfflineSkyHonoursIndividualSwitches()
        {
            var site = new GeoPoint(5, 142);
            Assert.IsEmpty(LayerSky.Fixed(site, Epoch, false, false));
            var stars = LayerSky.Fixed(site, Epoch, true, false);
            var planets = LayerSky.Fixed(site, Epoch, false, true);
            Assert.IsNotEmpty(stars);
            Assert.IsNotEmpty(planets);
            Assert.IsTrue(stars.All(x => x.Kind == LayerKind.Stars && x.Elevation > 0));
            Assert.IsTrue(planets.All(x => x.Kind == LayerKind.Planets && x.Elevation > 0));
        }

        [Test]
        public void Vallado00005MatchesReferenceAndExpires()
        {
            var site = new GeoPoint(5, 142);
            var orbits = LayerSky.Parse(Tle, Epoch);
            var sat = LayerSky.Above(orbits, site, Epoch).Single();
            Assert.AreEqual("VANGUARD 1", sat.Name);
            Assert.AreEqual(121.7931, sat.Azimuth, .002);
            Assert.AreEqual(30.4978, sat.Elevation, .002);
            Assert.IsEmpty(LayerSky.Above(orbits, new GeoPoint(-5, -38), Epoch));
            Assert.IsEmpty(LayerSky.Above(orbits, site, Epoch.AddDays(8)));
            Assert.Throws<FormatException>(() => LayerSky.Parse(Tle.Replace("4753", "4754"), Epoch));
            Assert.Throws<FormatException>(() => LayerSky.Parse(Tle, Epoch.AddDays(8)));
        }

        [Test]
        public void CurrentGpJsonPreservesSixDigitIdsAndMatchesVallado()
        {
            StringAssert.EndsWith("FORMAT=json", LayerData.Catalogue);
            const string row = @"[{""NORAD_CAT_ID"":100657,""OBJECT_NAME"":""Check"",""EPOCH"":""2000-06-27T18:50:19.733568"",
                ""MEAN_MOTION"":10.82419157,""ECCENTRICITY"":0.1859667,""INCLINATION"":34.2682,""RA_OF_ASC_NODE"":348.7242,
                ""ARG_OF_PERICENTER"":331.7664,""MEAN_ANOMALY"":19.3264,""BSTAR"":0.000028098,""MEAN_MOTION_DOT"":0.00000023,""MEAN_MOTION_DDOT"":0}]";
            var o = LayerSky.Parse(row, Epoch);
            var t = LayerSky.Above(o, new GeoPoint(5, 142), Epoch).Single();
            Assert.AreEqual("Satellites:100657", t.Id);
            Assert.AreEqual(121.7931, t.Azimuth, .001);
            Assert.AreEqual(30.4978, t.Elevation, .001);
            Assert.Throws<FormatException>(() => LayerSky.Parse(row, Epoch.AddDays(8)));
            Assert.Throws<FormatException>(() => LayerSky.Parse(row.Replace("10.82419157", "0"), Epoch));
            Assert.Throws<FormatException>(() => LayerSky.Parse(row.Replace("100657", "-1"), Epoch));
        }

        [Test]
        public void AdsbSnapshotMillisAndSecondsRetainFixAge()
        {
            const string body = @"{""now"":1800000000000,""ac"":[{""hex"":""abc123"",""lat"":42.34,""lon"":-71.03,""alt_baro"":11000,""seen_pos"":3}]}";
            foreach (var data in new[] { body, body.Replace("1800000000000", "1800000000") })
            {
                var plane = LayerData.Vehicles(LayerKind.Aircraft, data, 1800000000).Single();
                Assert.AreEqual(1799999997, plane.Observed);
                Assert.IsEmpty(LayerData.Vehicles(LayerKind.Aircraft, data, 1800000058));
            }
        }

        [Test]
        public void TracksOnlyMatchingIdsAndFreshPositions()
        {
            var point = new GeoPoint(5, 142);
            var orbits = LayerSky.Parse(Tle, Epoch);
            var first = LayerSky.Above(orbits, point, Epoch).Single();
            var next = LayerSky.Above(orbits, point, Epoch.AddSeconds(8)).Single();
            Assert.AreEqual(first.Id, next.Id);
            Assert.AreNotEqual(first.Azimuth, next.Azimuth);
            Assert.AreEqual(1353000, first.RangeM, 1000);
            Assert.AreEqual(25, LayerSky.Path(orbits.Single(), point, Epoch).Count);
            foreach (var mode in new[] { LayerKind.Buses, LayerKind.Trains, LayerKind.Aircraft })
            {
                var old = new LayerData.Report { Id = "a", Name = "35", Kind = mode, Point = new GeoPoint(5.002, 142), Observed = 100 };
                var current = new LayerData.Report { Id = "a", Name = "35", Kind = mode, Point = new GeoPoint(5.002, 142.002), Observed = 110 };
                current.TransitionFrom(old, 110);
                var start = current.Target(point, 110, out _).Value;
                var mid = current.Target(point, 112, out _).Value;
                var end = current.Target(point, 114, out _).Value;
                Assert.Less(start.Azimuth, mid.Azimuth);
                Assert.Less(mid.Azimuth, end.Azimuth);
                Assert.AreEqual(end.Azimuth, current.Target(point, 125, out _).Value.Azimuth);
                Assert.IsNull(current.Target(point, 231, out _));
                old.Id = "b";
                current.TransitionFrom(old, 110);
                Assert.AreEqual(end.Azimuth, current.Target(point, 110, out _).Value.Azimuth);
            }
        }

        [Test]
        public void DenseGroundTrafficLeavesEveryModeAndTheSelectionReachable()
        {
            var sorted = Enumerable.Range(0, 350).Select(i => new LayerTarget(LayerKind.Buses, "bus", 0, 0, i.ToString())).ToList();
            sorted.Add(new LayerTarget(LayerKind.Trains, "train", 0, 0, "1"));
            sorted.Add(new LayerTarget(LayerKind.Aircraft, "flight", 0, 0, "1"));
            var kept = LayerController.VehicleWindow(sorted, "Buses:349");
            Assert.AreEqual(200, kept.Count);
            CollectionAssert.AreEqual(new[] { "Buses:349", "Trains:1", "Aircraft:1" }, kept.Skip(197).Select(t => t.Id));
        }

        [Test]
        public void NearbyVehicleMotionIsVisiblePastOneKilometre()
        {
            string Card(double range) => LayerLabels.Description(new LayerTarget(LayerKind.Buses, "Bus 24", 344.94, 0, "24", range));
            StringAssert.Contains("1298 m", Card(1298.2));
            StringAssert.Contains("1305 m", Card(1304.6));
            Assert.AreNotEqual(Card(1298.2), Card(1304.6));
            StringAssert.Contains("km", Card(14172.5));
            StringAssert.Contains("km", LayerLabels.Description(new LayerTarget(LayerKind.Satellites, "Orbit", 10, 4, "1", 401000)));
        }

        [Test]
        public void NorthAlignmentIsAppliedOnce()
        {
            Assert.Less(Vector3.Angle(Vector3.forward, LayerLabels.LocalDirection(45, 0, 45)), .01f);
            Assert.Less(Vector3.Angle(Vector3.right, LayerLabels.LocalDirection(90, 0, 0)), .01f);
            Assert.Less(Vector3.Angle(Vector3.up, LayerLabels.LocalDirection(90, 90, 0)), .01f);
        }

        [Test]
        public void TransitUsesReportTimeAndMode()
        {
            const string gtfs = @"{""entity"":[{""id"":""123"",""vehicle"":{""timestamp"":1800000000,""trip"":{""routeId"":""22""},""position"":{""latitude"":5.01,""longitude"":142}}}]}";
            var site = new GeoPoint(5, 142);
            var bus = LayerData.Vehicles(LayerKind.Buses, gtfs, 1800000000).Single();
            Assert.AreEqual("Bus 22", bus.Name);
            Assert.AreEqual("Train 22", LayerData.Vehicles(LayerKind.Trains, gtfs, 1800000000).Single().Name);
            Assert.AreEqual(0, bus.Target(site, 1800000000, out _).Value.Azimuth, .001);
            Assert.IsNull(bus.Target(site, 1800000121, out _));
            Assert.IsEmpty(LayerData.Vehicles(LayerKind.Buses, gtfs.Replace("5.01", "95.01"), 1800000000));
            Assert.IsEmpty(LayerData.Vehicles(LayerKind.Buses, gtfs, 1800000121));
        }

        [Test]
        public void TransitSupportsAgencySnapshots()
        {
            var utc = DateTimeOffset.Parse("2026-12-16T12:00:00Z").ToUnixTimeSeconds();
            const string mbta = @"{""data"":[{""id"":""120"",""attributes"":{""updated_at"":""2026-12-16T12:00:00Z"",""latitude"":42.3,""longitude"":-71.1},""relationships"":{""route"":{""data"":{""id"":""Blue""}}}}]}";
            Assert.AreEqual("Train Blue", LayerData.Vehicles(LayerKind.Trains, mbta, utc).Single().Name);
            const string siri = @"{""Siri"":{""ServiceDelivery"":{""VehicleMonitoringDelivery"":{""VehicleActivity"":[{""RecordedAtTime"":""2026-12-16T12:00:00Z"",""MonitoredVehicleJourney"":{""VehicleRef"":""v1"",""LineRef"":""35"",""VehicleLocation"":{""Latitude"":37,""Longitude"":-122}}}]}}}}";
            Assert.AreEqual("Bus 35", LayerData.Vehicles(LayerKind.Buses, siri, utc).Single().Name);
            Assert.IsEmpty(LayerData.Vehicles(LayerKind.Buses, siri, utc + 121));
        }

        [Test]
        public void AircraftUsesPositionAgeAndGeometricAltitude()
        {
            const string data = @"{""now"":1800000000,""aircraft"":[{""hex"":""ab5412"",""lat"":5,""lon"":142.01,""seen_pos"":1,""alt_geom"":5400}]}";
            var plane = LayerData.Vehicles(LayerKind.Aircraft, data, 1800000000).Single();
            Assert.AreEqual(1645.92, plane.Point.HeightM, .01);
            Assert.Greater(plane.Target(new GeoPoint(5, 142), 1800000000, out _).Value.Elevation, 45);
            Assert.IsEmpty(LayerData.Vehicles(LayerKind.Aircraft, data.Replace("seen_pos", "seen"), 1800000000));
            Assert.IsEmpty(LayerData.Vehicles(LayerKind.Aircraft, data, 1800000060));
        }

        [Test]
        public void WeatherHasUnitsAndExpires()
        {
            const string json = @"{""current_units"":{""temperature_2m"":""°C"",""wind_speed_10m"":""m/s""},""current"":{""time"":1800000000,""temperature_2m"":18,""wind_speed_10m"":2,""relative_humidity_2m"":50}}";
            Assert.AreEqual("18°C · 7 km/h · 50%", LayerData.Weather(json, 1800000000).text);
            Assert.Throws<FormatException>(() => LayerData.Weather(json, 1800001801));
            Assert.Throws<FormatException>(() => LayerData.Weather(json.Replace("m/s", "mph"), 1800000000));
        }

        [Test]
        public void PublicEndpointsRejectCredentialsAndInsecureAddresses()
        {
            Assert.True(LayerData.PublicAddress("https://example.org/report?mode=rail"));
            foreach (string address in new[] { "https://x:p@example.org/", "http://example.org", "https://example.org/#address",
                         "https://example.org/?api%4Bey=secret", "https://example.org/?access_token=secret" })
                Assert.False(LayerData.PublicAddress(address));
            Assert.False(LayerData.Label("<b>route</b>").Contains("<"));
        }
    }
}
