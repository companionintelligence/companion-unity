using System.Collections.Generic;
using Companion.Capture;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.Apps.Scan.Tests
{
    /// The Place chosen for the scans, kept for each Scan server (G20), and how the Place page words a scan's pose on Earth
    /// (G30, ScanGeoText). The settings are in memory, never the Editor's PlayerPrefs; the servers are example hosts and the
    /// coordinates are made up.
    public class ScanPlaceMemoryTests
    {
        private const string Server = "https://scan.example.org:5173";
        private const string OtherServer = "https://other.example.org";
        /// Where the choices are kept on a device: renaming it would forget them.
        private const string Key = "Companion.Scan.Places";

        private MemorySettingsStore _settings;

        [SetUp]
        public void SetUp()
        {
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
        }

        [TearDown]
        public void TearDown()
        {
            ConfigOverrides.ResetToDefaults();
        }

        [Test]
        public void APlace_IsKeptForItsServer_AndNoOther()
        {
            Assert.IsNull(ScanPlaceMemory.For(Server), "none at first");
            ScanPlaceMemory.Set(Server, new ScanPlace("proj-2", "Kitchen"));
            ScanPlace kept = ScanPlaceMemory.For(Server);
            Assert.AreEqual("proj-2", kept.ProjectId);
            Assert.AreEqual("Kitchen", kept.Name, "its name, for the page before the list is read again");
            Assert.IsNull(ScanPlaceMemory.For(OtherServer), "another server's Places are its own");
            Assert.AreEqual(Key, ScanPlaceMemory.Key);
            CollectionAssert.AreEquivalent(new[] { Key }, _settings.Keys);
            Assert.Greater(_settings.Saves, 0, "saved at once");

            ScanPlaceMemory.Set(OtherServer, new ScanPlace("proj-9", "Hall"));
            ScanPlaceMemory.Set(Server, new ScanPlace("proj-3", "Office"));
            Assert.AreEqual("proj-3", ScanPlaceMemory.For(Server).ProjectId, "a new choice replaces the server's last");
            Assert.AreEqual("proj-9", ScanPlaceMemory.For(OtherServer).ProjectId, "and leaves the other's");
        }

        [Test]
        public void NoPlace_ForgetsTheServersChoice_Only()
        {
            ScanPlaceMemory.Set(Server, new ScanPlace("proj-2", "Kitchen"));
            ScanPlaceMemory.Set(OtherServer, new ScanPlace("proj-9", "Hall"));
            ScanPlaceMemory.Set(Server, null);
            Assert.IsNull(ScanPlaceMemory.For(Server));
            Assert.AreEqual("proj-9", ScanPlaceMemory.For(OtherServer).ProjectId);
            ScanPlaceMemory.Set(OtherServer, null);
            CollectionAssert.IsEmpty(_settings.Keys, "nothing is kept once no server has a Place");
        }

        [Test]
        public void WhatIsKept_ReadsBack_AndAnythingUnreadableIsNoChoice()
        {
            var all = new Dictionary<string, ScanPlace>
            {
                [Server] = new ScanPlace("proj-2", "Kitchen \"north\""),
                [OtherServer] = new ScanPlace("proj-9", null),
            };
            Dictionary<string, ScanPlace> back = ScanPlaceMemory.Parse(ScanPlaceMemory.ToJson(all));
            Assert.AreEqual(2, back.Count);
            Assert.AreEqual("Kitchen \"north\"", back[Server].Name);
            Assert.AreEqual("proj-9", back[OtherServer].Name, "a Place without a name goes by its id");

            foreach (string kept in new[] { null, "", "not json", "[]", "{\"" + Server + "\":\"proj-2\"}", "{\"" + Server + "\":{\"name\":\"no id\"}}" })
            {
                _settings.SetString(Key, kept ?? "");
                Assert.IsNull(ScanPlaceMemory.For(Server), "kept: " + (kept ?? "null"));
            }
            Assert.IsNull(ScanPlaceMemory.For(null));
            Assert.IsNull(ScanPlaceMemory.For(""));
        }

        [Test]
        public void APose_IsWordedWithItsTrueHeading_AndNoPose_AsNotPlacedYet()
        {
            Assert.AreEqual("Your last scan is at 10.25000° N, 20.50000° W, facing 88° from true north, ± 3 m.",
                            ScanGeoText.Line(ScanGeoPose.At(10.25, -20.5, 87.5, 3.0, "georeference", true)));
            Assert.AreEqual("Your last scan is at 10.25000° S, 20.50000° E, facing 0° from true north (approximate).",
                            ScanGeoText.Line(ScanGeoPose.At(-10.25, 20.5, 359.6, null, "gps-compass", false)),
                            "a phone's fix is approximate; a heading rounds to 0, not 360");
            Assert.AreEqual("Your last scan is at 10.25000° N, 20.50000° E, facing straight up or down, ± 1 m.",
                            ScanGeoText.Line(ScanGeoPose.At(10.25, 20.5, null, 0.6, "hand-placed", true)));
            Assert.AreEqual("Your last scan is at 0.00000° N, 0.00000° E, facing 180° from true north, ± 1 m.",
                            ScanGeoText.Line(ScanGeoPose.At(0, 0, 180, 0.2, "earth-anchor", true)),
                            "never ± 0 m");
            Assert.AreEqual("Your last scan is not placed on the map yet.",
                            ScanGeoText.Line(ScanGeoPose.NotPlaced("This scan stands on the grid: nothing has said where it is yet.")));
            Assert.AreEqual("Your last scan is not placed on the map yet.", ScanGeoText.Line(null));
        }
    }
}
