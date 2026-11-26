using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Companion.Geo.Json;
using Companion.Geo.Magnetic;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    /// <summary>
    /// The package against the shared geo vectors, as Compass's tests/geoVectors.test.ts and tests/declination.test.ts
    /// read them: an absolute difference per number, the smaller angle for bearings, and the tolerance from the file.
    /// </summary>
    public class GeoVectorTests
    {
        private static readonly string[] Files = { "distances.json", "bearings.json", "ecef.json", "enu.json", "wmm2025.json" };

        /// <summary>The SHA-256 of each file as copied from companion-compass b4b698d (SOURCE.md): a hand edit here fails.</summary>
        private static readonly Dictionary<string, string> Sums = new Dictionary<string, string>
        {
            { "README.md", "12ae810b8cc9331182dcb1c9b5c8f504340cf03e244c158bdbd012ac58066b9d" },
            { "distances.json", "11973ea1dfad42d4071d9a5706bbe06bfba1e33595a18b2cad282830a1a190e0" },
            { "bearings.json", "f04dc664fe2a24a2d32a5d47476793ed8aa56cf60ce0d565273f0eeb420c3f00" },
            { "ecef.json", "6ef582cb526752b8037b8d56131b6927ea4223b7d955fa92b66a3d174e899ee4" },
            { "enu.json", "57e99fd594c6b13e4ce5664621184961ce06966ddde0299bc88e6a6b29a428b9" },
            { "wmm2025.json", "c45b645820f0920ca49c6859bc17739abd0b0bff8928936c2843c4bfb761d0ba" },
        };

        [Test]
        public void TheCopiedFilesAreTheOnesSourceMdNames()
        {
            using (SHA256 sha = SHA256.Create())
            {
                foreach (KeyValuePair<string, string> entry in Sums)
                {
                    byte[] hash = sha.ComputeHash(File.ReadAllBytes(Path.Combine(GeoVectors.Directory, entry.Key)));
                    string hex = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                    Assert.AreEqual(entry.Value, hex, entry.Key + " differs from the copy SOURCE.md records");
                }
            }
        }

        [Test]
        public void EachFileNamesItsSchemaQuantityToleranceAndCases()
        {
            foreach (string name in Files)
            {
                JsonNode file = GeoVectors.Load(name);
                Assert.Greater(file["quantity"].AsString("").Length, 20, name);
                Assert.Greater(file["tolerance"].Count, 0, name);
                Assert.Greater(file["cases"].Count, 5, name);
                var ids = new HashSet<string>();
                foreach (JsonNode c in file["cases"].Items)
                {
                    string id = c["id"].AsString();
                    if (id != null) Assert.IsTrue(ids.Add(id), name + ": duplicate id " + id);
                }
            }
        }

        [Test]
        public void BearingsCompareByTheAngleBetweenThem()
        {
            Assert.AreEqual(0.0001, Angles.Between(359.9999, 0), 1e-9);
            Assert.AreEqual(0.0001, Angles.Between(0, 359.9999), 1e-9);
            Assert.AreEqual(20, Angles.Between(10, 350), 1e-9);
            Assert.AreEqual(180, Angles.Between(90, 270), 1e-9);
        }

        [Test]
        public void HaversineDistance()
        {
            JsonNode file = GeoVectors.Load("distances.json");
            Assert.AreEqual(Wgs84.SphereRadiusM, file["sphereRadiusM"].AsDouble(), "the sphere distances.json is computed on");
            double tolerance = GeoVectors.Tolerance(file, "distanceM");
            Assert.AreEqual(10, file["cases"].Count);
            foreach (JsonNode c in file["cases"].Items)
            {
                double got = Geodesy.HaversineDistanceM(c["from"]["lat"].AsDouble(), c["from"]["lon"].AsDouble(), c["to"]["lat"].AsDouble(), c["to"]["lon"].AsDouble());
                Assert.LessOrEqual(Math.Abs(got - c["expected"]["distanceM"].AsDouble()), tolerance, c["id"].AsString());
            }
        }

        [Test]
        public void BearingInTheTangentFrame()
        {
            JsonNode file = GeoVectors.Load("bearings.json");
            double tolerance = GeoVectors.Tolerance(file, "bearingDeg");
            Assert.AreEqual(43, file["cases"].Count);
            foreach (JsonNode c in file["cases"].Items)
            {
                double got = Geodesy.BearingDeg(c["from"]["lat"].AsDouble(), c["from"]["lon"].AsDouble(), c["to"]["lat"].AsDouble(), c["to"]["lon"].AsDouble());
                string id = c["id"].AsString();
                Assert.GreaterOrEqual(got, 0, id);
                Assert.Less(got, 360, id);
                Assert.LessOrEqual(Angles.Between(got, c["expected"]["bearingDeg"].AsDouble()), tolerance, id);
            }
        }

        [Test]
        public void GeodeticToEcef()
        {
            JsonNode file = GeoVectors.Load("ecef.json");
            double tolerance = GeoVectors.Tolerance(file, "metres");
            foreach (JsonNode c in file["cases"].Items)
            {
                JsonNode p = c["point"];
                Vec3d got = Ecef.FromGeodetic(p["lat"].AsDouble(), p["lon"].AsDouble(), p["h"].AsDouble());
                string id = c["id"].AsString();
                Assert.LessOrEqual(Math.Abs(got.X - c["expected"]["x"].AsDouble()), tolerance, id + " x");
                Assert.LessOrEqual(Math.Abs(got.Y - c["expected"]["y"].AsDouble()), tolerance, id + " y");
                Assert.LessOrEqual(Math.Abs(got.Z - c["expected"]["z"].AsDouble()), tolerance, id + " z");
            }
        }

        [Test]
        public void EcefBackToGeodeticRoundTripsTheVectors()
        {
            JsonNode file = GeoVectors.Load("ecef.json");
            foreach (JsonNode c in file["cases"].Items)
            {
                JsonNode e = c["expected"];
                GeoPoint back = Ecef.ToGeodetic(new Vec3d(e["x"].AsDouble(), e["y"].AsDouble(), e["z"].AsDouble()));
                JsonNode p = c["point"];
                string id = c["id"].AsString();
                Assert.AreEqual(p["lat"].AsDouble(), back.LatitudeDeg, 1e-9, id + " lat");
                if (Math.Abs(p["lat"].AsDouble()) < 89.999) Assert.LessOrEqual(Angles.Between(p["lon"].AsDouble(), back.LongitudeDeg), 1e-9, id + " lon");
                Assert.AreEqual(p["h"].AsDouble(), back.HeightM, 1e-4, id + " h");
            }
        }

        [Test]
        public void EnuFrameToEnu()
        {
            JsonNode file = GeoVectors.Load("enu.json");
            double tolerance = GeoVectors.Tolerance(file, "metres");
            foreach (JsonNode c in file["cases"].Items)
            {
                JsonNode from = c["from"], to = c["to"];
                Enu got = new EnuFrame(from["lat"].AsDouble(), from["lon"].AsDouble(), from["h"].AsDouble())
                    .ToEnu(to["lat"].AsDouble(), to["lon"].AsDouble(), to["h"].AsDouble());
                string id = c["id"].AsString();
                Assert.LessOrEqual(Math.Abs(got.East - c["expected"]["east"].AsDouble()), tolerance, id + " east");
                Assert.LessOrEqual(Math.Abs(got.North - c["expected"]["north"].AsDouble()), tolerance, id + " north");
                Assert.LessOrEqual(Math.Abs(got.Up - c["expected"]["up"].AsDouble()), tolerance, id + " up");
            }
        }

        [Test]
        public void EnuBackToGeodeticRoundTripsTheVectors()
        {
            JsonNode file = GeoVectors.Load("enu.json");
            foreach (JsonNode c in file["cases"].Items)
            {
                JsonNode from = c["from"], to = c["to"], e = c["expected"];
                var frame = new EnuFrame(from["lat"].AsDouble(), from["lon"].AsDouble(), from["h"].AsDouble());
                GeoPoint back = frame.ToGeodetic(e["east"].AsDouble(), e["north"].AsDouble(), e["up"].AsDouble());
                string id = c["id"].AsString();
                Assert.AreEqual(to["lat"].AsDouble(), back.LatitudeDeg, 1e-9, id + " lat");
                Assert.LessOrEqual(Angles.Between(to["lon"].AsDouble(), back.LongitudeDeg), 1e-9, id + " lon");
                Assert.AreEqual(to["h"].AsDouble(), back.HeightM, 1e-3, id + " h");
            }
        }

        [Test]
        public void Wmm2025ReproducesNoaasTwelveRows()
        {
            JsonNode file = GeoVectors.Load("wmm2025.json");
            double nT = GeoVectors.Tolerance(file, "nT");
            double degrees = GeoVectors.Tolerance(file, "degrees");
            Assert.AreEqual(12, file["cases"].Count);
            foreach (JsonNode c in file["cases"].Items)
            {
                double year = c["decimalYear"].AsDouble();
                double lat = c["lat"].AsDouble(), lon = c["lon"].AsDouble(), heightKm = c["heightKm"].AsDouble();
                string where = year + ", " + heightKm + " km, lat " + lat + ", lon " + lon;
                Assert.IsTrue(MagneticModel.TryGetField(lat, lon, heightKm * 1000, DateAtYear(year), out MagneticFieldVector got), where);
                JsonNode want = c["expected"];
                Assert.LessOrEqual(Math.Abs(got.XNT - want["xNT"].AsDouble()), nT, "X at " + where);
                Assert.LessOrEqual(Math.Abs(got.YNT - want["yNT"].AsDouble()), nT, "Y at " + where);
                Assert.LessOrEqual(Math.Abs(got.ZNT - want["zNT"].AsDouble()), nT, "Z at " + where);
                Assert.LessOrEqual(Math.Abs(got.HNT - want["hNT"].AsDouble()), nT, "H at " + where);
                Assert.LessOrEqual(Math.Abs(got.FNT - want["fNT"].AsDouble()), nT, "F at " + where);
                Assert.LessOrEqual(Math.Abs(got.InclinationDeg - want["inclinationDeg"].AsDouble()), degrees, "I at " + where);
                Assert.LessOrEqual(Math.Abs(got.UnguardedDeclinationDeg - want["declinationDeg"].AsDouble()), degrees, "D at " + where);
            }
        }

        /// <summary>The UTC moment at a decimal year: 2027.5 is 2027-07-02T12:00:00Z.</summary>
        internal static DateTime DateAtYear(double year)
        {
            int whole = (int)Math.Floor(year);
            var start = new DateTime(whole, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var end = start.AddYears(1);
            return start.AddMilliseconds((year - whole) * (end - start).TotalMilliseconds);
        }
    }
}
