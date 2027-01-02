using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    /// <summary>
    /// Search, select and filter in Compass on a Quest rig: the Filters pages change the labels at once and last to the
    /// next launch; the memories' time range and kinds are asked of Memory; a search finds the places around and the
    /// user's memories with how far and which way, and picking one highlights its pin, turns the guide arrow and opens its
    /// card. Against <see cref="FakeMemoryServer"/>, with Wikipedia and OpenStreetMap off (their places are put in).
    /// </summary>
    public class CompassSearchFilterTests : InputTestFixture
    {
        private static readonly GeoPoint Palace = new GeoPoint(37.8029, -122.4484);

        private MemorySettingsStore _settings;
        private FakeMemoryServer _server;
        private GameObject _root;
        private CompassSettings _compass;
        private CompassApp _app;

        public override void Setup()
        {
            base.Setup();
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
            ConfigOverrides.EnvironmentReader = _ => null;
            CompassApp.PortalTransportForTests = new FakePortal();
            _server = new FakeMemoryServer();
            GeoWeb.TransportForTests = _server;
            PhotoViewer.OpenUrl = _ => { };
        }

        public override void TearDown()
        {
            StopCompass();
            QuestInputDriver.DestroyEventSystems();
            GeoWeb.TransportForTests = null;
            PhotoViewer.OpenUrl = Application.OpenURL;
            CompassApp.PortalTransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        // ---- The flows ---------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator SkyLayersAreOptInAndClearWithoutChangingPlaceFilters()
        {
            yield return StartCompass(memories: false);
            Assert.IsFalse(_app.Layers.Enabled(LayerKind.Stars));
            yield return Press("Filters");
            yield return Press("Sky & transport");
            yield return Press("Stars");
            yield return Press("Planets");
            Assert.IsTrue(_app.Layers.Enabled(LayerKind.Stars));
            Assert.IsTrue(_app.Layers.Enabled(LayerKind.Planets));
            Assert.IsFalse(_app.Layers.Enabled(LayerKind.Satellites));
            yield return Press("Weather");
            Assert.IsFalse(_app.Layers.Enabled(LayerKind.Weather));
            yield return Press("Back");
            yield return Press("Turn all off");
            Assert.IsEmpty(_app.Layers.Targets);
            Assert.IsFalse(_app.Layers.Enabled(LayerKind.Stars));
            yield return Press("Back");
            yield return Press("Sources");
            Assert.IsTrue(_app.Filters.Has(CompassFilters.Source.Wikipedia));
        }

        [UnityTest]
        public IEnumerator AgencySelection_SeparatesRailAndBusesAndRequiresConfirmation()
        {
            yield return StartCompass(memories: false);
            var layers = _app.Layers;
            int calls = 0;
            layers.Read = (address, limit, token) =>
            {
                calls++;
                Assert.AreEqual(LayerController.AgencyFeed(LayerKind.Buses), address);
                return Task.FromResult("{\"data\":[]}");
            };
            Assert.AreNotEqual(LayerController.AgencyFeed(LayerKind.Buses), LayerController.AgencyFeed(LayerKind.Trains));
            Assert.IsNull(LayerController.AgencyFeed(LayerKind.Aircraft));
            yield return Press("Filters");
            yield return Press("Sky & transport");
            Assert.AreEqual("Needs feed", layers.StateLabel(LayerKind.Buses));
            yield return Press("Buses");
            yield return Press("Boston · MBTA");
            StringAssert.Contains("api-v3.mbta.com", Body());
            Assert.AreEqual(0, calls);
            Assert.IsFalse(layers.Enabled(LayerKind.Buses));
            yield return Press("Connect");
            yield return Until(() => layers.StateLabel(LayerKind.Buses) == "None nearby", 5f, "empty agency response");
            Assert.AreEqual(1, calls);
            yield return Press("Disconnect");
            Assert.AreEqual("Needs feed", layers.StateLabel(LayerKind.Buses));
        }

        internal const string SampleCatalogue = "Aurora 7\n1 94001U 26001A   26327.50000000  .00010000  00000-0  50000-4 0  9998\n2 94001  51.6000  94.0000 0003100   3.0000  40.0000 14.45000000    17";

        [UnityTest]
        public IEnumerator SatelliteFromTrackListMovesAndStopsWhenDisabled()
        {
            yield return StartCompass(memories: false);
            yield return FaceNorth();
            var layers = _app.Layers;
            var clock = new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);
            layers.UtcNow = () => clock;
            layers.Read = (address, max, token) => Task.FromResult(SampleCatalogue);
            layers.Show();
            yield return Press("Satellites");
            yield return Until(() => layers.Targets.Count == 1, 6f, "predicted position");
            yield return Press("Track");
            yield return Press(ListButtons().Single());
            Assert.IsTrue(_app.Ui.Minimised);
            var before = layers.Tracked.Value;
            Assert.AreEqual("Aurora 7", before.Name);
            clock = clock.AddSeconds(15);
            yield return null;
            yield return null;
            Assert.AreEqual(before.Id, layers.Tracked.Value.Id);
            Assert.AreNotEqual(before.Azimuth, layers.Tracked.Value.Azimuth);
            Assert.AreNotEqual(before.RangeM, layers.Tracked.Value.RangeM);
            Assert.IsNull(_app.Selected);
            layers.Toggle(LayerKind.Satellites);
            Assert.IsNull(layers.Tracked);
            Assert.IsEmpty(layers.Targets);
        }

        private string BusSnapshot(string id, long stamp, double east = 0)
        {
            var site = _app.Session.DevicePosition.Value;
            var lat = (site.LatitudeDeg + .005).ToString("R", CultureInfo.InvariantCulture);
            var lon = (site.LongitudeDeg + east).ToString("R", CultureInfo.InvariantCulture);
            return "{\"entity\":[{\"id\":\"" + id + "\",\"vehicle\":{\"timestamp\":" + stamp +
                   ",\"trip\":{\"routeId\":\"501\"},\"position\":{\"latitude\":" + lat + ",\"longitude\":" + lon + "}}}]}";
        }

        private IEnumerator TrackSingleBus()
        {
            var layers = _app.Layers;
            layers.Connect(LayerKind.Buses, "https://agency.example/buses");
            layers.Show();
            yield return Until(() => layers.Targets.Count == 1, 6f, "bus available");
            yield return Press("Track");
            yield return Press(ListButtons().Single());
            Assert.AreEqual("Buses:bus-7", layers.Tracked.Value.Id);
        }

        [UnityTest]
        public IEnumerator BusResumeWaitsForTheSameVehicleAfterQuestSleep()
        {
            yield return StartCompass(memories: false);
            var layers = _app.Layers;
            var time = DateTimeOffset.FromUnixTimeSeconds(1800000000);
            layers.UtcNow = () => time.UtcDateTime;
            var next = new TaskCompletionSource<string>();
            int requests = 0;
            layers.Read = (url, size, token) => ++requests == 1
                ? Task.FromResult(BusSnapshot("bus-7", time.ToUnixTimeSeconds())) : next.Task;
            yield return TrackSingleBus();
            var before = layers.Tracked.Value;
            _app.SendMessage("OnApplicationPause", true);
            Assert.IsNull(layers.Tracked);
            Assert.IsEmpty(layers.Targets);
            time = time.AddMilliseconds(6725);
            yield return null;
            Assert.AreEqual(1, requests, "no downloads while asleep");
            _app.SendMessage("OnApplicationPause", false);
            yield return Until(() => requests == 2, 5f, "refresh on wake");
            yield return null;
            Assert.IsNull(layers.Tracked, "never display the old coordinates during refresh");
            next.SetResult(BusSnapshot("bus-7", time.ToUnixTimeSeconds(), .003));
            yield return Until(() => layers.Targets.Count == 1, 5f, "fresh bus");
            Assert.IsTrue(layers.Tracked.HasValue, "tracking should survive a short headset sleep");
            Assert.AreEqual(before.Id, layers.Tracked.Value.Id);
            Assert.AreNotEqual(before.Azimuth, layers.Tracked.Value.Azimuth);
            layers.Toggle(LayerKind.Buses);
            Assert.IsNull(layers.Tracked);
        }

        [UnityTest]
        public IEnumerator BusResumeIgnoresAResponseFromBeforeTheSecondPause()
        {
            yield return StartCompass(memories: false);
            var layers = _app.Layers;
            var time = DateTimeOffset.FromUnixTimeSeconds(1800000000);
            layers.UtcNow = () => time.UtcDateTime;
            var old = new TaskCompletionSource<string>();
            var current = new TaskCompletionSource<string>();
            int requests = 0;
            CancellationToken firstWake = default;
            layers.Read = (url, size, token) =>
            {
                if (++requests == 1) return Task.FromResult(BusSnapshot("bus-7", time.ToUnixTimeSeconds()));
                if (requests == 2) { firstWake = token; return old.Task; }
                return current.Task;
            };
            yield return TrackSingleBus();
            _app.SendMessage("OnApplicationPause", true);
            time = time.AddSeconds(7);
            _app.SendMessage("OnApplicationPause", false);
            yield return Until(() => requests == 2, 5f, "initial wake request");

            // The system can return to a boundary dialog while the feed is still loading.
            _app.SendMessage("OnApplicationPause", true);
            Assert.IsTrue(firstWake.IsCancellationRequested);
            time = time.AddSeconds(58);
            _app.SendMessage("OnApplicationPause", false);
            yield return Until(() => requests == 3, 5f, "second wake request");
            old.SetResult(BusSnapshot("bus-9", time.ToUnixTimeSeconds()));
            yield return null;
            Assert.IsEmpty(layers.Targets);
            Assert.IsNull(layers.Tracked);
            current.SetResult(BusSnapshot("bus-7", time.ToUnixTimeSeconds(), .004));
            yield return Until(() => layers.Tracked.HasValue, 5f, "recover from the active request");
            Assert.AreEqual("Buses:bus-7", layers.Tracked.Value.Id);
            Assert.AreEqual(3, requests);
        }

        [UnityTest]
        public IEnumerator BusResumeKeepsTheOriginalSelectionThroughABoundaryAfterRecovery()
        {
            yield return StartCompass(memories: false);
            var layers = _app.Layers;
            var time = DateTimeOffset.FromUnixTimeSeconds(1800000000);
            layers.UtcNow = () => time.UtcDateTime;
            var first = new TaskCompletionSource<string>();
            var second = new TaskCompletionSource<string>();
            int requests = 0;
            layers.Read = (url, size, token) =>
            {
                if (++requests == 1) return Task.FromResult(BusSnapshot("bus-7", time.ToUnixTimeSeconds()));
                return requests == 2 ? first.Task : second.Task;
            };
            yield return TrackSingleBus();
            var selected = layers.Tracked.Value;
            _app.SendMessage("OnApplicationPause", true);
            time = time.AddMilliseconds(6736);
            _app.SendMessage("OnApplicationPause", false);
            yield return Until(() => requests == 2, 5f, "first return");
            time = time.AddMilliseconds(724);
            first.SetResult(BusSnapshot("bus-7", time.ToUnixTimeSeconds(), .002));
            yield return Until(() => layers.Tracked.HasValue, 5f, "first fresh position");
            var recovered = layers.Tracked.Value;
            Assert.AreEqual(selected.Id, recovered.Id);
            Assert.AreNotEqual(selected.Azimuth, recovered.Azimuth);

            // Quest paused again after the bus returned. No new Track press occurs.
            time = time.AddMilliseconds(3131);
            _app.SendMessage("OnApplicationPause", true);
            Assert.IsNull(layers.Tracked);
            Assert.IsEmpty(layers.Targets);
            time = time.AddMilliseconds(57584);
            yield return null;
            Assert.AreEqual(2, requests);
            _app.SendMessage("OnApplicationPause", false);
            yield return Until(() => requests == 3, 5f, "return from boundary");
            yield return null;
            Assert.IsNull(layers.Tracked, "the previous position must stay hidden until the feed returns");
            Assert.IsEmpty(layers.Targets);
            second.SetResult(BusSnapshot("bus-7", time.ToUnixTimeSeconds(), .004));
            yield return Until(() => layers.Tracked.HasValue, 5f, "second fresh position");
            Assert.AreEqual(selected.Id, layers.Tracked.Value.Id);
            Assert.AreNotEqual(recovered.Azimuth, layers.Tracked.Value.Azimuth);
            time = time.AddSeconds(5);
            yield return null;
            Assert.AreEqual(selected.Id, layers.Tracked.Value.Id);
            Assert.AreEqual(3, requests);
        }

        [UnityTest]
        public IEnumerator BusResumeRejectsSubstitutionsAndCancelledSelections()
        {
            yield return StartCompass(memories: false);
            var layers = _app.Layers;
            var time = DateTimeOffset.FromUnixTimeSeconds(1800000000);
            layers.UtcNow = () => time.UtcDateTime;
            string reply = null;
            layers.Read = (url, size, token) => Task.FromResult(reply);
            foreach (string reason in new[] { "same route", "older", "expired", "disconnected", "source changed", "position lost" })
            {
                reply = BusSnapshot("bus-7", time.ToUnixTimeSeconds());
                yield return TrackSingleBus();
                layers.Suspend(true);
                if (reason == "disconnected") layers.Toggle(LayerKind.Buses);
                time = time.AddSeconds(reason == "expired" ? 121 : 7);
                reply = BusSnapshot(reason == "same route" ? "bus-9" : "bus-7",
                    time.ToUnixTimeSeconds() - (reason == "older" ? 12 : 0), .002);
                layers.Suspend(false);
                if (reason == "disconnected") layers.Connect(LayerKind.Buses, "https://agency.example/buses");
                if (reason == "source changed") layers.Connect(LayerKind.Buses, "https://other.example/buses");
                if (reason == "position lost") layers.Update(null, Array.Empty<PlaceLabel>());
                yield return Until(() => layers.Targets.Count == 1, 5f, reason);
                Assert.IsNull(layers.Tracked, reason);
                layers.Toggle(LayerKind.Buses);
                _app.Ui.Minimised = false;
            }
        }

        [UnityTest]
        public IEnumerator MovingMarkersTrackByIdAndClearOnLoss()
        {
            yield return StartCompass(memories: false);
            yield return FaceNorth();
            var layers = _app.Layers;
            var driver = new QuestInputDriver(this);
            driver.RegisterOpenXrLayouts();
            var hand = driver.AddTouchPlusController(right: true);
            var time = DateTimeOffset.FromUnixTimeSeconds(1800000000);
            layers.UtcNow = () => time.UtcDateTime;
            bool moved = false;
            layers.Read = (url, size, token) =>
            {
                var site = _app.Session.DevicePosition.Value;
                var lon = (site.LongitudeDeg + (moved ? .001 : 0)).ToString("R", CultureInfo.InvariantCulture);
                var lat = (site.LatitudeDeg + .005).ToString("R", CultureInfo.InvariantCulture);
                string stamp = time.ToUnixTimeSeconds().ToString();
                return Task.FromResult(url.EndsWith("Aircraft", StringComparison.Ordinal)
                    ? "{\"now\":" + stamp + ",\"aircraft\":[{\"hex\":\"ab5412\",\"flight\":\"KL614\",\"lat\":" + lat +
                      ",\"lon\":" + lon + ",\"seen_pos\":0,\"alt_geom\":440}]}"
                    : "{\"entity\":[{\"id\":\"42\",\"vehicle\":{\"timestamp\":" + stamp +
                      ",\"position\":{\"latitude\":" + lat + ",\"longitude\":" + lon + "}}}]}");
            };
            foreach (var mode in new[] { LayerKind.Buses, LayerKind.Trains, LayerKind.Aircraft })
            {
                moved = false;
                layers.Connect(mode, "https://agency.example/" + mode);
                _app.Ui.Minimised = true;
                yield return Until(() => layers.Targets.Count == 1, 6f, "one marker");
                var button = GameObject.Find("Compass layer").GetComponentInChildren<Button>();
                Assert.IsTrue(button.targetGraphic.raycastTarget);
                yield return driver.AimAt(hand, button.transform.position);
                yield return driver.Click(hand);
                Assert.IsTrue(layers.Tracked.HasValue, "Controller selected " + mode);
                var first = layers.Tracked.Value;
                Assert.AreEqual(mode, first.Kind);
                Assert.IsNull(_app.Selected);
                time = time.AddSeconds(31);
                moved = true;
                // The old target remains visible while the new feed is parsed on a worker.
                // A frame count can race that task and advance the clock past another poll.
                // Wait for the same marker to move within a single refresh interval.
                var refresh = time;
                double started = Time.realtimeSinceStartupAsDouble;
                yield return Until(() =>
                {
                    time = refresh.AddSeconds(Time.realtimeSinceStartupAsDouble - started);
                    Assert.IsTrue(layers.Tracked.HasValue, mode + " lost selection during refresh");
                    Assert.AreEqual(first.Id, layers.Tracked.Value.Id);
                    return layers.Targets.Count == 1 && layers.Tracked.Value.Azimuth != first.Azimuth;
                }, 8f, mode + " to move on the next report");
                Assert.AreEqual(first.Id, layers.Tracked.Value.Id);
                Assert.AreNotEqual(first.Azimuth, layers.Tracked.Value.Azimuth);
                layers.Toggle(mode);
                Assert.IsNull(layers.Tracked);
                Assert.IsEmpty(layers.Targets);
                _app.Ui.Minimised = false;
                time = time.AddSeconds(60);
            }
        }

        [UnityTest]
        public IEnumerator TurningSourcesAndCategoriesOff_TakesTheirLabelsAway_AndTheFiltersLast()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return Labels(5, "every place labelled");

            yield return Press("Filters");
            StringAssert.Contains("Sources: all", Body());
            yield return Press("Sources");
            Assert.AreEqual(5, CheckedButtons().Count, "every source on");
            yield return Press("Wikipedia");
            Assert.AreEqual(4, CheckedButtons().Count);
            yield return Labels(3, "the two Wikipedia labels gone");
            Assert.IsFalse(LabelNames().Any(n => n.StartsWith("Wiki ", StringComparison.Ordinal)));
            yield return new WaitForSecondsRealtime(0.6f); // the status line is refreshed twice a second
            StringAssert.DoesNotContain("Wikipedia", Status(), "its credit goes with it");
            StringAssert.Contains("© OpenStreetMap contributors", Status());

            yield return Press("Back");
            yield return Press("Categories");
            yield return Press("Parks");
            yield return Labels(2, "the park's label gone");
            CollectionAssert.DoesNotContain(LabelNames(), "Marina Green");
            Assert.IsNotNull(_settings.GetString(CompassFilters.SourcesKey), "kept");
            Assert.IsNotNull(_settings.GetString(CompassFilters.CategoriesKey));

            // The next launch reads them back.
            StopCompass();
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return Labels(2, "the same two labels after a restart");
            Assert.IsFalse(_app.Filters.Has(CompassFilters.Source.Wikipedia));
            Assert.IsFalse(_app.Filters.ShowsCategory(PlaceCategories.Parks));

            yield return Press("Filters");
            yield return Press("Show everything");
            yield return Labels(5, "everything back");
            Assert.IsNull(_settings.GetString(CompassFilters.SourcesKey));
        }

        [UnityTest]
        public IEnumerator TheRadius_LimitsTheLabels_AndHowFarTheSourcesAreAsked()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            _app.Feed.Put("Far (test)", new List<Place> { At("osm_far", "Far Hill", PlaceSource.OpenStreetMap, PlaceCategories.Mountains, 0, 3000) });
            yield return Labels(6, "every place within 5 km");
            yield return Press("Filters");
            yield return Press("Radius: 5 km");
            Assert.AreEqual("5 km", CheckedButtons().Single());
            yield return Press("2 km");
            yield return Labels(5, "the hill 3 km away left out");
            CollectionAssert.DoesNotContain(LabelNames(), "Far Hill");
            Assert.AreEqual(2000, _app.Feed.RadiusM, "and the sources asked 2 km around");
            Assert.AreEqual("2", _settings.GetString(CompassFilters.RadiusKey));
        }

        [UnityTest]
        public IEnumerator TheMemoriesTimeRangeAndKinds_AreAskedOfMemory_AndFilterItsPins()
        {
            yield return StartCompass(memories: true);
            yield return Until(() => MemoryPins().Count > 0, 5f, "the memories' pins");
            yield return Until(() => MemoryLabels().Count > 0, 5f, "their labels");
            int all = MemoryPins().Count;
            Assert.IsTrue(MemoryPins().Any(p => p.WhenUtc < DateTime.UtcNow.AddDays(-7)), "some older than a week");

            yield return Press("Filters");
            yield return Press("Memories from: any time");
            yield return Press("The past week");
            yield return Until(() => _server.Operations("CompanionCompassPins").Last().Variables["startTime"].AsString() != null, 5f, "a new ask");
            DateTime since = DateTime.Parse(_server.Operations("CompanionCompassPins").Last().Variables["startTime"].AsString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal);
            Assert.AreEqual(7, (DateTime.UtcNow - since).TotalDays, 0.01, "Memory is asked for the past week");
            yield return Until(() => MemoryLabels().Count > 0 && MemoryLabels().All(l => !l.Place.WhenUtc.HasValue || l.Place.WhenUtc >= DateTime.UtcNow.AddDays(-7)),
                5f, "the older labels gone");

            yield return Press("Back");
            yield return Press("Kinds of memory");
            yield return Until(() => ListNames().Contains("visited"), 5f, "the kinds Memory has");
            CollectionAssert.AreEquivalent(new[] { "photo", "visited" }, CheckedButtons(), "all on");
            yield return Press("visited");
            CollectionAssert.AreEqual(new[] { "photo" }, CheckedButtons());
            yield return Until(() => _server.Operations("CompanionCompassPins").Last().Variables["eventTypes"].Count == 1, 5f, "the kinds asked");
            Assert.AreEqual("photo", _server.Operations("CompanionCompassPins").Last().Variables["eventTypes"][0].AsString());
            yield return Until(() => MemoryLabels().Count > 0 && MemoryLabels().All(l => l.Place.Kind != "visited"), 5f, "the visits' labels gone");
            Assert.Less(MemoryPins().Count(p => _app.Filters.Accepts(p, DateTime.UtcNow)), all);
        }

        [UnityTest]
        public IEnumerator KindsBeyondTheFirstTwelve_AreReachableAndKeepTheirFullFilterKey()
        {
            yield return StartCompass(memories: false);
            const string last = "z-a-long-kind-of-memory-from-travel";
            _server.EventTypes = Enumerable.Range(1, 12).Select(n => "kind-" + n).Concat(new[] { last }).ToArray();
            yield return Press("Filters");
            yield return Press("Kinds of memory");
            yield return Until(() => ListButtons().Count == 12, 5f, "the first page");
            yield return Press("Next");
            StringAssert.Contains("Page 2 of 2", Body());
            Assert.AreEqual(1, ListButtons().Count);
            StringAssert.Contains("…", ListNames()[0]);
            yield return Press(ListButtons()[0]);
            Assert.IsFalse(_app.Filters.ShowsEventType(last));
            yield return Press("Previous");
            Assert.AreEqual(12, CheckedButtons().Count);
            yield return Press("All");
            Assert.IsTrue(_app.Filters.ShowsEventType(last));
        }

        [UnityTest]
        public IEnumerator AFilterChangedWhileMemoryIsAsked_IsAskedForOnceItAnswers()
        {
            yield return StartCompass(memories: true);
            yield return Until(() => MemoryPins().Count > 0 && !_app.Feed.IsRefreshing, 5f, "the memories' pins");

            // Memory is slow with the past week, and the past day is picked meanwhile.
            _server.Held.Add(PinsAsk);
            yield return Press("Filters");
            yield return Press("Memories from: any time");
            yield return Press("The past week");
            yield return Until(() => Math.Abs(DaysBack(LastMemoriesAsk()) - 7) < 0.01, 5f, "the past week asked");
            int asked = _server.Operations(PinsAsk).Count;
            Assert.IsTrue(_app.Feed.IsRefreshing, "Memory has not answered");
            yield return Press("The past day");
            Assert.AreEqual(asked, _server.Operations(PinsAsk).Count, "one ask at a time");

            // The change made meanwhile was lost: the past week's pins stayed until the next refresh, 15 minutes or 500 m
            // later (code review, 2026-12-02).
            _server.Held.Remove(PinsAsk);
            _server.Release();
            yield return Until(() => _server.Operations(PinsAsk).Count == asked + 1 && !_app.Feed.IsRefreshing, 5f,
                "the past day, asked once the past week was answered");
            Assert.AreEqual(1, DaysBack(LastMemoriesAsk()), 0.01, "Memory is asked for the past day");
            DateTime since = DateTime.UtcNow.AddDays(-1).AddMinutes(-1);
            Assert.IsTrue(MemoryPins().All(p => p.WhenUtc.HasValue && p.WhenUtc >= since), "the past day's pins only");
        }

        // The memories' time range is asked with their pins (mapPins, with a key); the places near are asked apart.
        private const string PinsAsk = "CompanionCompassPins";

        private FakeMemoryServer.Request LastMemoriesAsk() => _server.Operations(PinsAsk).LastOrDefault();

        /// <summary>How many days back a memories ask reached: NaN for none, or one with no start.</summary>
        private static double DaysBack(FakeMemoryServer.Request request)
        {
            string start = request?.Variables["startTime"].AsString();
            if (start == null) return double.NaN;
            return (DateTime.UtcNow - DateTime.Parse(start, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal)).TotalDays;
        }

        [UnityTest]
        public IEnumerator OpenStreetMapIsCredited_WhileAPlaceOfItsIsOnShow_WithItsLayersOff()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return Labels(5, "every place labelled");
            yield return Press("Filters");
            yield return Press("Sources");
            foreach (string layer in new[] { "OSM nature", "OSM infrastructure", "Buildings and local services" }) yield return Press(layer);
            yield return Labels(3, "the park's and the gate's labels gone");
            yield return new WaitForSecondsRealtime(0.6f); // the status line is refreshed twice a second
            StringAssert.DoesNotContain(OsmCredit, Status(), "nothing of OpenStreetMap's on show");

            // Search lists every place fetched, whatever the filters say, and a picked place keeps its pin: both showed an
            // OpenStreetMap place with no credit (code review, 2026-12-02).
            yield return Press("Back");
            yield return Press("Back");
            yield return Press("Search");
            _app.TypedSearchForTests("south gate");
            yield return null;
            StringAssert.StartsWith("South Gate · ", ListNames()[0]);
            yield return new WaitForSecondsRealtime(0.6f);
            StringAssert.Contains(OsmCredit, Status(), "a result from OpenStreetMap");

            yield return Press(ListButtons()[0]);
            Assert.AreEqual("osm_gate", _app.Selected.Id);
            yield return new WaitForSecondsRealtime(0.6f);
            CollectionAssert.Contains(LabelNames(), "South Gate", "the picked place keeps its pin");
            StringAssert.Contains(OsmCredit, Status(), "a picked place from OpenStreetMap");

            yield return Press("Clear");
            yield return Press("Back");
            yield return new WaitForSecondsRealtime(0.6f);
            StringAssert.DoesNotContain(OsmCredit, Status(), "nothing of OpenStreetMap's on show again");
        }

        private const string OsmCredit = "© OpenStreetMap contributors";

        [UnityTest]
        public IEnumerator ASearch_FindsPlacesAndMemories_WithHowFarAndWhichWay_AndPickingOneSelectsIt()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return FaceNorth();
            yield return Press("Search");
            Assert.AreEqual(40, ListButtons().Count, "controller keys are on screen immediately");
            StringAssert.Contains("Find", Body());
            StringAssert.DoesNotContain("Keyboard unavailable", Body());

            _app.TypedSearchForTests("east");
            yield return null;
            Assert.AreEqual("Search: east", Title());
            List<string> results = ListNames();
            StringAssert.StartsWith("East Pier · ", results[0], "the place");
            StringAssert.EndsWith("m E", results[0], "how far, and which way");
            double metres = double.Parse(results[0].Substring("East Pier · ".Length).Split('m')[0], CultureInfo.InvariantCulture);
            Assert.AreEqual(600, metres, 2, "600 m east");

            _app.TypedSearchForTests("palace");
            yield return Until(() => ListNames().Any(n => n.StartsWith("Photo at Palac", StringComparison.Ordinal)), 5f, "Memory's results");
            FakeMemoryServer.Request asked = _server.Operations("CompanionCompassSearch").Last();
            Assert.AreEqual("palace", asked.Variables["input"]["places"][0].AsString(), "the words, as a place name");
            Assert.IsTrue(asked.Variables["input"]["query"].IsMissing, "no query, which a CI Portal sign-in may not send");
            Assert.IsTrue(asked.Variables["input"]["bbox"].IsMissing, "no box, which Memory would take as well as the name: the radius is kept in Compass");
            StringAssert.StartsWith("Wiki Palace · ", ListNames()[0], "the place around first");

            yield return Press(ListButtons()[0]);
            Assert.AreEqual("Wiki Palace", Title(), "its card");
            StringAssert.Contains("Wikipedia", Body());
            StringAssert.Contains(" to the ", Body());
            Assert.AreEqual("wiki_palace", _app.Selected.Id);
            yield return null;
            PlaceLabel selected = UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsInactive.Include, FindObjectsSortMode.None).Single(l => l.Place.Id == "wiki_palace");
            Assert.IsTrue(selected.Selected, "its pin is highlighted");
            Assert.IsTrue(UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(l => l != selected).All(l => !l.Selected), "and no other");
            Assert.IsFalse(_app.Arrow.IsShown, "the card stays readable");
            yield return Press("Show bearing");
            Assert.IsTrue(_app.Arrow.IsShown, "the guide arrow shows");
            yield return Press(_app.Ui.Chip.Button);
            Assert.AreEqual("wiki_palace", _app.Arrow.Target.Id);

            // A memory found by the search gets its own pin when picked.
            yield return Press("Back");
            yield return Press(ListButtons().First(b => b.name.StartsWith("Photo at Palac", StringComparison.Ordinal)));
            StringAssert.StartsWith("ciserver_event_", _app.Selected.Id);
            yield return null;
            Assert.IsTrue(UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsInactive.Include, FindObjectsSortMode.None).Any(l => l.Place.Id == _app.Selected.Id && l.Selected),
                "a pin for the memory, highlighted");
            yield return Until(() => _app.Ui.Picture.texture != null, 5f, "the memory's picture, by event(id)");
            Assert.AreEqual(1, _server.Operations("CompanionCompassEvent").Count);

            yield return Press("Clear");
            Assert.IsNull(_app.Selected);
            Assert.IsFalse(_app.Arrow.IsShown);
        }

        [UnityTest]
        public IEnumerator Search_RespectsRadiusForLocalResultsAndDropsOldResultsWhenTheRadiusChanges()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return FaceNorth();
            yield return Press("Search");
            _app.TypedSearchForTests("east");
            Assert.IsTrue(_app.Search.Results.Any(r => r.Place.Id == "wiki_pier"));
            yield return Press("Back");
            _app.Filters.SetRadius(0.5);
            yield return Press("Search");
            Assert.IsFalse(_app.Search.Results.Any(r => r.Place.Id == "wiki_pier"), "a previous search must not outlive a filter change");
            _app.TypedSearchForTests("east");
            Assert.IsFalse(_app.Search.Results.Any(r => r.Place.Id == "wiki_pier"), "a 600 m local result is outside the 500 m radius");
        }

        private sealed class SlowMap : IHttpTransport
        {
            public readonly TaskCompletionSource<HttpReply> Pending = new TaskCompletionSource<HttpReply>();
            private bool _sentPark;

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                if (_sentPark) return Pending.Task;
                _sentPark = true;
                const string park = "{\"elements\":[{\"type\":\"node\",\"id\":42,\"lat\":37.8047,\"lon\":-122.4430," +
                                    "\"tags\":{\"leisure\":\"park\",\"name\":\"Regional Park\"}}]}";
                return Task.FromResult(new HttpReply { Status = 200, Text = park, Body = Encoding.UTF8.GetBytes(park) });
            }
        }

        [UnityTest]
        public IEnumerator Search_ShowsTheFirstLayerWhileAnotherMapLayerIsStillPending()
        {
            yield return StartCompass(memories: false);
            yield return Press("Search");
            _app.TypedSearchForTests("regional park");
            yield return null;
            Assert.IsEmpty(_app.Search.Results);
            int searches = _server.Operations("CompanionCompassSearch").Count;
            var map = new SlowMap();
            GeoWeb.TransportForTests = map;
            _app.Feed.UseOverpass = true;
            Task refresh = _app.Feed.RefreshAsync(Palace);
            try
            {
                Assert.IsTrue(_app.Feed.Places().Any(p => p.Name == "Regional Park"));
                yield return new WaitForSecondsRealtime(0.8f);
                Assert.IsFalse(refresh.IsCompleted);
                Assert.IsTrue(_app.Search.Results.Any(r => r.Place.Name == "Regional Park"),
                    "The open search must show an available park before the slower layers finish");
            }
            finally
            {
                map.Pending.TrySetResult(new HttpReply { Status = 400, Error = "unavailable" });
            }
            yield return Until(() => refresh.IsCompleted, 3f, "the remaining map layers");
            Assert.IsFalse(refresh.IsFaulted);
            Assert.AreEqual(1, _app.Search.Results.Count(r => r.Place.Name == "Regional Park"));
            Assert.AreEqual(searches, _server.Operations("CompanionCompassSearch").Count);
        }

        [UnityTest]
        public IEnumerator ControllerSearch_RefreshesLatePlacesWithoutResubmittingToMemory()
        {
            yield return StartCompass(memories: false);
            yield return FaceNorth();
            yield return Press("Search");
            Assert.AreEqual(40, ListButtons().Count);
            foreach (string key in new[] { "X", "Clear", "E", "A", "S", "T", "Space", "P", "9", "Delete" })
                yield return Press(key);
            Assert.IsEmpty(_server.Operations("CompanionCompassSearch"));
            yield return Press("Find");
            Assert.AreEqual("east p", _app.Search.Query);
            Assert.IsEmpty(_app.Search.Results);
            PutPlaces();
            yield return null;
            Assert.AreEqual("wiki_pier", _app.Search.Results.Single().Place.Id);
            Assert.AreEqual(1, _server.Operations("CompanionCompassSearch").Count);
            yield return Press("Letters");
            yield return Press("Clear");
            yield return Press("Cancel");
            Assert.AreEqual("east p", _app.Search.Query);
            Assert.AreEqual("wiki_pier", _app.Search.Results.Single().Place.Id);
        }

        [UnityTest]
        public IEnumerator LocalMatch_PreservesDraftAndRequiresAlignmentBeforeRouteConsent()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return Press("Search");
            foreach (string key in new[] { "E", "A", "S", "T" }) yield return Press(key);
            var match = _app.Ui.Actions.GetComponentsInChildren<Button>().First(b => b.name.StartsWith("↗ "));
            Assert.Greater(Find("Water").transform.position.y, Find("A").transform.position.y);
            yield return Press(match);
            Assert.IsEmpty(_server.Operations("CompanionCompassSearch"));
            Assert.AreEqual("wiki_pier", _app.Selected.Id);
            yield return Press("Walk");
            Assert.IsNull(Find("Get route"));
            yield return Press("I face north");
            Assert.IsNotNull(Find("Get route"));
            Assert.AreEqual("wiki_pier", _app.Selected.Id);
            _app.RecentredForTests();
            yield return Press("Get route");
            Assert.IsNull(Find("Get route"));
            Assert.IsNotNull(Find("I face north"));
            yield return Press("Back");
            yield return Press("Back");
            StringAssert.StartsWith("east", Body());
        }

        [UnityTest]
        public IEnumerator GuideHint_FollowsPlacementAndRecentering()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return Press("Search");
            _app.TypedSearchForTests("east pier");
            yield return null;
            yield return Press(ListButtons()[0]);
            StringAssert.Contains("north", Body());
            Assert.IsFalse(_app.Arrow.IsShown);
            yield return Press("Back");
            yield return Press("Back");
            yield return FaceNorth();
            yield return Press("Search");
            yield return Press(ListButtons()[0]);
            Assert.IsNotNull(GameObject.Find("Show bearing"));
            _app.RecentredForTests();
            yield return null;
            yield return null;
            StringAssert.Contains("north", Body());
            StringAssert.DoesNotContain("arrow below", Body());
            Assert.IsNull(GameObject.Find("Show bearing"));
            yield return Press("Align on Home");
            Assert.IsNotNull(Find("I face north"));
            Assert.IsFalse(_app.Arrow.IsShown);
        }

        private static Place Service(string id, string name, string amenity, double east)
        {
            var p = At(id, name, PlaceSource.OpenStreetMap, PlaceCategories.Buildings, east, 0);
            p.Amenity = amenity;
            return p;
        }

        [UnityTest]
        public IEnumerator ServiceShortcuts_StayLocalSortByDistanceAndRestoreTheDraft()
        {
            yield return StartCompass(memories: true);
            yield return FaceNorth();
            yield return Press("Search");
            foreach (string name in new[] { "Water", "Restroom", "Pharmacy" })
            {
                var control = Find(name).GetComponent<IconButton>();
                Assert.IsTrue(control.FitsOnOneLine(name), name);
                Assert.AreNotEqual(UiIcon.None, control.IconId);
            }
            yield return Press("P");
            yield return Press("Water");
            Assert.IsEmpty(_app.Search.Results);
            var tap = Service("osm_tap", "Drinking water", "drinking_water", 90);
            tap.Address = "3 Ocean Ave";
            tap.Fee = "no";
            _app.Feed.Put("services", new[]
            {
                Service("osm_far", "Park tap", "drinking_water", 600),
                Service("osm_out", "Hill tap", "drinking_water", 1600),
                At("osm_fake", "Water park", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 10, 0),
                Service("osm_wc", "Pier", "toilets", 50),
                Service("osm_rx", "Green cross", "pharmacy", 100),
                tap
            });
            yield return null;
            CollectionAssert.AreEqual(new[] { "osm_tap", "osm_far" }, _app.Search.Results.Select(r => r.Place.Id));
            StringAssert.Contains("3 Ocean Ave", ListNames()[0]);
            StringAssert.Contains(" E", ListNames()[0]);
            StringAssert.Contains("No fee", ListNames()[0]);
            yield return Press("Restroom");
            Assert.AreEqual("osm_wc", _app.Search.Results.Single().Place.Id);
            yield return Press("Pharmacy");
            Assert.AreEqual("osm_rx", _app.Search.Results.Single().Place.Id);
            yield return Press("Back");
            StringAssert.StartsWith("p", Body());
            Assert.IsEmpty(_server.Operations("CompanionCompassSearch"));
            yield return Press("Cancel");
            _app.Filters.SetRadius(0.5);
            yield return Press("Search");
            yield return Press("Water");
            Assert.AreEqual("osm_tap", _app.Search.Results.Single().Place.Id);
            yield return Press("Back");
            yield return Press("Cancel");
            _app.Filters.Toggle(CompassFilters.Source.OsmBuildings);
            yield return Press("Search");
            yield return Press("Water");
            Assert.IsEmpty(_app.Search.Results);
            StringAssert.Contains("Buildings and local services", Body());
            yield return Press("Enable services");
            Assert.IsTrue(_app.Filters.Has(CompassFilters.Source.OsmBuildings));
            Assert.IsEmpty(_server.Operations("CompanionCompassSearch"));
        }

        [UnityTest]
        public IEnumerator ServiceCardAndGuide_UseCurrentPlaceMetadataWithoutMovingThePin()
        {
            yield return StartCompass(memories: false);
            yield return FaceNorth();
            var wc = Service("osm_wc", "Pier", "toilets", 50);
            _app.Feed.Put("services", new[] { wc });
            yield return Press("Search");
            yield return Press("Restroom");
            yield return Press(ListButtons().Single());
            StringAssert.Contains("Access unlisted", Body());
            StringAssert.Contains("Hours unlisted", Body());
            StringAssert.Contains("OpenStreetMap", Body());
            Assert.IsNotNull(Find("Show bearing"));
            var pin = UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsSortMode.None).Single(p => p.Place.Id == wc.Id);
            var fresh = Service("osm_wc", "Pier", "toilets", 50);
            fresh.Address = "1 Harbour Way";
            fresh.Fee = "yes";
            fresh.Charge = "0.50 GBP";
            fresh.FacilityLocation = "Indoors · Level 1";
            fresh.OpeningHours = "08:00-18:00";
            fresh.Access = "yes";
            fresh.Wheelchair = "limited";
            _app.Feed.Put("services", new[] { fresh });
            yield return null;
            Assert.AreSame(fresh, _app.Selected);
            Assert.AreSame(fresh, _app.Arrow.Target);
            Assert.AreSame(fresh, pin.Place);
            StringAssert.Contains(fresh.Address, Body());
            StringAssert.Contains("Entry 0.50 GBP", Body());
            StringAssert.Contains(fresh.FacilityLocation, Body());
            StringAssert.Contains(fresh.OpeningHours, Body());
            yield return Press("Details");
            StringAssert.Contains("limited", Body());
            var corrected = Service("osm_wc", "Pier", "toilets", 50);
            corrected.Wheelchair = "yes";
            _app.Feed.Put("services", new[] { corrected });
            yield return null;
            StringAssert.Contains("Wheelchair  yes", Body());
            StringAssert.DoesNotContain("limited", Body());
            StringAssert.DoesNotContain(fresh.Charge, Body());
            StringAssert.DoesNotContain(fresh.FacilityLocation, Body());
            yield return Press("Back");
            yield return Press("Walk");
            Assert.IsNotNull(Find("Get route"), "opening a public service still needs a separate request for routing");
            _app.Feed.Put("services", Array.Empty<Place>());
            yield return null;
            Assert.IsNull(_app.Selected);
            Assert.IsNull(_app.Arrow.Target);
            Assert.IsNull(Find("Get route"));
            Assert.IsNull(Find("Walk"));
            StringAssert.Contains("no longer on this map", Body());
            Assert.IsFalse(LabelNames().Contains("Pier"));
            Assert.IsEmpty(_app.Search.Results);
            Assert.IsEmpty(_server.Operations("CompanionCompassSearch"));

            _app.Feed.Put("services", new[] { fresh });
            yield return Press("Search");
            _app.TypedSearchForTests("restroom");
            yield return null;
            Assert.AreSame(fresh, _app.Search.Results.Single().Place);
            yield return Press("Letters");
            _app.Feed.Put("services", Array.Empty<Place>());
            yield return Press("Cancel");
            Assert.IsEmpty(_app.Search.Results, "Cancel must not restore a withdrawn service");
        }

        [UnityTest]
        public IEnumerator ServiceMoves_CloseConsentAndCancelAnOutstandingRequest()
        {
            yield return StartCompass(memories: false);
            yield return FaceNorth();
            var reply = new TaskCompletionSource<string>();
            CancellationToken pending = default;
            _app.Walks.Fetch = (from, to, token) => { pending = token; return reply.Task; };
            for (int i = 0; i < 2; ++i)
            {
                _app.Feed.Put("services", new[] { Service("osm_wc", "Pier", "toilets", 50) });
                yield return Press("Search");
                yield return Press("Restroom");
                yield return Press(ListButtons().Single());
                yield return Press("Walk");
                Assert.IsNotNull(Find("Get route"));
                if (i == 1) yield return Press("Get route");
                _app.Feed.Put("services", new[] { Service("osm_wc", "Pier", "toilets", 250) });
                yield return null;
                Assert.IsNull(_app.Selected);
                Assert.IsNull(_app.Arrow.Target);
                Assert.IsNull(Find("Get route"));
                StringAssert.Contains("destination changed", Body());
            }
            Assert.IsTrue(pending.IsCancellationRequested);
            reply.SetResult("{}");
            yield return null;
            Assert.IsNull(Find("Retry"), "a late reply cannot resurrect an invalid destination");
        }

        [UnityTest]
        public IEnumerator ServiceWalk_PreservesMetadataUpdatesButStopsAtChangedCoordinates()
        {
            yield return StartCompass(memories: false);
            yield return FaceNorth();
            // A synthetic route from Palace, with two turns and an arrival.
            const string route = @"{""trip"":{""legs"":[{""shape"":""gxhbgA~_tphFoU??b^ob@?"",""summary"":{""time"":116},""maneuvers"":[
                {""type"":1,""instruction"":""Walk north."",""travel_mode"":""pedestrian"",""begin_shape_index"":0,""end_shape_index"":1},
                {""type"":15,""instruction"":""Turn left."",""travel_mode"":""pedestrian"",""begin_shape_index"":1,""end_shape_index"":2},
                {""type"":10,""instruction"":""Turn right."",""travel_mode"":""pedestrian"",""begin_shape_index"":2,""end_shape_index"":3},
                {""type"":4,""instruction"":""Arrive."",""travel_mode"":""pedestrian"",""begin_shape_index"":3,""end_shape_index"":3}]}]}}";
            Place Tap() => new Place("osm_tap", "Park tap", PlaceSource.OpenStreetMap, PlaceCategories.Buildings,
                37.803828, -122.448898) { Amenity = "drinking_water" };
            _app.Walks.Fetch = (from, to, token) => Task.FromResult(route);
            _app.Feed.Put("services", new[] { Tap() });
            yield return Press("Search");
            yield return Press("Water");
            yield return Press(ListButtons().Single());
            yield return Press("Walk");
            yield return Press("Get route");
            StringAssert.Contains("Turn left.", Body());
            yield return Press("Start walk");
            var active = _app.Arrow.Route;
            Assert.IsNotNull(active);
            var fresh = Tap();
            fresh.Fee = "no";
            _app.Feed.Put("services", new[] { fresh });
            Assert.AreSame(active, _app.Arrow.Route);
            Assert.AreSame(fresh, _app.Arrow.Target);
            _app.Feed.Put("services", new[] { Service(fresh.Id, fresh.Name, fresh.Amenity, 150) });
            yield return null;
            Assert.IsNull(_app.Arrow.Route);
            Assert.IsNull(_app.Arrow.Target);
            _app.Ui.Minimised = false;
            Assert.IsNull(Find("Resume"));
        }

        [UnityTest]
        public IEnumerator Nearby_RefreshesOtherRowsAndCannotReinsertAWithdrawnService()
        {
            yield return StartCompass(memories: false);
            yield return FaceNorth();
            var centre = Service("osm_wc", "Pier", "toilets", 50);
            var tap = Service("osm_tap", "Old tap", "drinking_water", -90);
            _app.Feed.Put("services", new[] { centre, tap });
            yield return Press("Search");
            yield return Press("Restroom");
            yield return Press(ListButtons().Single());
            yield return Press("Nearby");
            StringAssert.Contains("Old tap", ListNames().Single());
            var renamed = Service(tap.Id, "Quay tap", tap.Amenity, -90);
            _app.Feed.Put("services", new[] { centre, renamed });
            yield return null;
            StringAssert.Contains("Quay tap", ListNames().Single());
            var oldClick = ListButtons().Single().onClick;
            _app.Feed.Put("services", new[] { centre });
            oldClick.Invoke();
            yield return null;
            Assert.IsEmpty(ListNames());
            Assert.AreSame(centre, _app.Selected);
            Assert.IsFalse(_app.Feed.Places().Any(p => p.Id == tap.Id));
            yield return Press("Back");
            Assert.AreEqual(centre.Name, Title());
        }

        [UnityTest]
        public IEnumerator ControllerTypingPreviewsNearbyPlacesBeforeSubmitting()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return FaceNorth();
            yield return Press("Search");
            Assert.AreEqual("Q", ListButtons()[10].name);
            foreach (string key in new[] { "P", "I", "E" }) yield return Press(key);
            StringAssert.Contains("East Pier", Body());
            Assert.IsEmpty(_server.Operations("CompanionCompassSearch"));
            yield return Press("Clear");
            StringAssert.DoesNotContain("East Pier", Body());
            yield return Press("Cancel");
            Assert.IsEmpty(_server.Operations("CompanionCompassSearch"));
        }

        [UnityTest]
        public IEnumerator CalibratingFromACardRequiresAnExplicitNorthConfirmation()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return FaceNorth();
            yield return Press("Search");
            _app.TypedSearchForTests("east pier");
            yield return null;
            yield return Press(ListButtons()[0]);
            Assert.IsNotNull(Find("Show bearing"));
            var before = _app.Session.Estimate;
            yield return Press("Calibrate");
            StringAssert.Contains("north", Body());
            Assert.IsNotNull(Find("Set"));
            yield return Press("Cancel");
            Assert.AreEqual("wiki_pier", _app.Selected.Id);
            Assert.AreEqual(before.HasYaw, _app.Session.Estimate.HasYaw);
            Assert.AreEqual(before.YawDeg, _app.Session.Estimate.YawDeg, .01);
            yield return Press("Show bearing");
            Assert.IsTrue(_app.Ui.Minimised);
            Assert.AreEqual("wiki_pier", _app.Arrow.Target.Id);
        }

        [UnityTest]
        public IEnumerator PinDragCommitsOnlyOnReleaseAndPreservesTheWorldAnchor()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return FaceNorth();
            _app.Ui.Minimised = true;
            yield return Until(() => LabelNames().Contains("East Pier") && LabelNames().Contains("Wiki Palace"), 5, "pins for dragging");
            Assert.IsNull(GameObject.Find("Bearing scale"));
            var pins = UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsSortMode.None);
            var source = pins.First(p => p.Place.Id == "wiki_pier").Card.GetComponentInChildren<PinDrag>();
            var target = pins.First(p => p.Place.Id == "wiki_palace").Card.GetComponentInChildren<PinDrag>();
            var e = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current) { pointerId = 31, eligibleForClick = true };
            void Aim(PinDrag pin) => e.pointerCurrentRaycast = new UnityEngine.EventSystems.RaycastResult { gameObject = pin ? pin.gameObject : null };
            Aim(source);
            source.OnBeginDrag(e);
            Assert.IsFalse(e.eligibleForClick);
            Aim(target);
            source.OnDrag(e);
            Assert.IsTrue(target.GetComponent<UnityEngine.UI.Outline>().enabled);
            Assert.IsNull(_app.Selected);
            Aim(null);
            source.OnEndDrag(e);
            Assert.IsNull(_app.Selected);
            Assert.IsFalse(target.GetComponent<UnityEngine.UI.Outline>().enabled);
            Aim(source);
            source.OnBeginDrag(e);
            Aim(target);
            source.OnDrag(e);
            source.OnEndDrag(e);
            yield return null;
            Assert.AreEqual("wiki_palace", _app.Selected.Id);
            Assert.AreEqual("Wiki Palace", Title());
            yield return Press("Show bearing");
            var label = UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsSortMode.None)
                .First(p => p.Place.Id == "wiki_palace");
            var head = _app.Session.viewer;
            Vector3 world = label.transform.position;
            var saved = head.localRotation;
            head.localRotation = Quaternion.Euler(0, 40, 0);
            yield return null;
            yield return null;
            Assert.Less(Vector3.Distance(world, label.transform.position), .05f);
            Assert.AreEqual("wiki_palace", _app.Arrow.Target.Id);
            head.localRotation = saved;
            yield return null;
            // Previewing a second place must not consume the route on Back.
            source.GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            yield return null;
            Assert.AreEqual("wiki_pier", _app.Selected.Id);
            yield return Press("Back");
            Assert.IsTrue(_app.Ui.Minimised);
            Assert.AreEqual("wiki_palace", _app.Arrow.Target.Id);
            source.GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            yield return null;
            yield return Press("Clear");
            Assert.IsNull(_app.Selected);
            Assert.IsNull(_app.Arrow.Target);
        }

        [UnityTest]
        public IEnumerator ACollapsedFilterPanelDoesNotSwallowAnAnchorPress()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return FaceNorth();
            yield return Press("Filters");
            _app.Ui.Minimised = true;
            yield return null;
            var label = UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsSortMode.None)
                .First(p => p.Place.Id == "wiki_pier");
            label.Card.GetComponentInChildren<Button>().onClick.Invoke();
            yield return null;
            Assert.AreEqual("wiki_pier", _app.Selected.Id);
            Assert.AreEqual("East Pier", Title());
            Assert.IsFalse(_app.Ui.Minimised);
        }

        [UnityTest]
        public IEnumerator TheGuideArrow_TurnsTowardsThePlace()
        {
            yield return StartCompass(memories: false);
            PutPlaces();
            yield return FaceNorth();
            yield return Press("Search");
            _app.TypedSearchForTests("east pier");
            yield return null;
            yield return Press(ListButtons()[0]);
            yield return Press("Show bearing");
            yield return null;
            yield return null;
            Assert.AreEqual(90, _app.Arrow.TurnDeg, 3, "facing north, the pier 600 m east is a right turn of 90°");
            yield return Press(_app.Ui.Chip.Button);
            _app.TypedSearchForTests("south gate");
            yield return null;
            yield return Press(ListButtons()[0]);
            yield return Press("Show bearing");
            yield return null;
            yield return null;
            Assert.AreEqual(180, Mathf.Abs(_app.Arrow.TurnDeg), 3, "the gate behind");
        }

        [UnityTest]
        public IEnumerator AnEventsCard_ShowsItOnTheGround_AndOnlyThisDay_FiltersTheMemories()
        {
            yield return StartCompass(memories: false);
            yield return FaceNorth();
            yield return Press("History");
            yield return Until(() => ListButtons().Count > 0, 5f, "the days");
            yield return Press(ListButtons()[0]);
            yield return Until(() => ListButtons().Count > 0, 5f, "the day's events");
            yield return Press("Only this day");
            Assert.AreEqual(CompassFilters.TimeRange.Custom, _app.Filters.MemoriesFrom);
            Assert.AreEqual(DateTime.Today.ToUniversalTime(), _app.Filters.CustomStartUtc);
            StringAssert.Contains("this day's memories only", Body());

            yield return Press(ListButtons()[1]);
            yield return Press("Show on the ground");
            StringAssert.StartsWith("ciserver_event_ev-0-1", _app.Selected.Id);
            yield return null;
            Assert.IsFalse(_app.Arrow.IsShown);
            yield return Press(_app.Ui.MinimiseButton);
            Assert.IsTrue(_app.Arrow.IsShown);
            yield return Press(_app.Ui.Chip.Button);
            yield return Press("Back");
            yield return Press("Back");
            yield return Press("Back");
            yield return Press("Clear destination");
            yield return null;
            Assert.IsNull(_app.Selected);
            Assert.IsFalse(_app.Arrow.IsShown);
            Assert.IsFalse(_app.Feed.Places().Any(p => p.Id == "ciserver_event_ev-0-1"));
        }

        // ---- Helpers -----------------------------------------------------------------------------------------------

        /// <summary>Five places 500 m to 1 km away: two Wikipedia articles, a park, a building and a memory.</summary>
        private void PutPlaces()
        {
            _app.Feed.Put("Test", new List<Place>
            {
                At("wiki_palace", "Wiki Palace", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 0, 500),
                At("wiki_pier", "East Pier", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 600, 0),
                At("osm_park", "Marina Green", PlaceSource.OpenStreetMap, PlaceCategories.Parks, -700, 0),
                At("osm_gate", "South Gate", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 0, -800),
                At("ciserver_place_home", "A place I know", PlaceSource.Memory, PlaceCategories.Memories, 450, 450),
            });
        }

        private static Place At(string id, string name, PlaceSource source, string category, double east, double north)
        {
            GeoPoint p = new EnuFrame(Palace.LatitudeDeg, Palace.LongitudeDeg).ToGeodetic(east, north, 0);
            return new Place(id, name, source, category, p.LatitudeDeg, p.LongitudeDeg);
        }

        private IEnumerator StartCompass(bool memories)
        {
            _settings.SetString(LaunchOptions.PositionPrefsKey,
                Palace.LatitudeDeg.ToString("R", CultureInfo.InvariantCulture) + "," + Palace.LongitudeDeg.ToString("R", CultureInfo.InvariantCulture) + ",20");
            _settings.SetString(LaunchOptions.MemoryUrlPrefsKey, FakeMemoryServer.Origin);
            _settings.SetString(LaunchOptions.MemoryApiKeyPrefsKey, FakeMemoryServer.Key);
            QuestInputDriver.BuildQuestRig(out _root);
            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            _compass.wikipedia = false;
            _compass.openStreetMap = false;
            _compass.memories = memories;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => Find("Settings") != null && _app.Session != null && _app.Session.Estimate.HasPosition, 5f, "Compass's home screen");
            _app.Memory.UtcNow = _server.Clock;
            yield return null;
        }

        private void StopCompass()
        {
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
            if (_compass != null)
            {
                UnityEngine.Object.DestroyImmediate(_compass.endpoints);
                UnityEngine.Object.DestroyImmediate(_compass);
            }
            foreach (Canvas canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include))
            {
                if (canvas != null && canvas.isRootCanvas) UnityEngine.Object.DestroyImmediate(canvas.gameObject);
            }
            foreach (PlaceLabel label in UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                UnityEngine.Object.DestroyImmediate(label.gameObject);
            _root = null;
            _compass = null;
        }

        private IEnumerator FaceNorth()
        {
            yield return Press("Aim at a place");
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.HasYaw);
        }

        private IEnumerator Labels(int count, string what)
        {
            yield return Until(() => LabelNames().Count == count, 5f, what + " (labels: " + string.Join(", ", LabelNames()) + ")");
        }

        private static List<string> LabelNames() =>
            UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsInactive.Include, FindObjectsSortMode.None).Select(l => l.Place.Name).OrderBy(n => n).ToList();

        private static List<PlaceLabel> MemoryLabels() =>
            UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(l => l.Place.Id.StartsWith("ciserver_event_", StringComparison.Ordinal)).ToList();

        private List<Place> MemoryPins() => _app.Feed.Places().Where(p => p.Id.StartsWith("ciserver_event_", StringComparison.Ordinal)).ToList();

        private string Title() => _app.Ui.Panel.Title.text;
        private string Body() => _app.Ui.Panel.Body.text;
        private string Status() => _app.Ui.Status.text;

        private static IEnumerator Until(Func<bool> condition, float seconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
            yield return null;
        }

        private static Button Find(string name)
        {
            GameObject go = GameObject.Find(name);
            return go != null ? go.GetComponent<Button>() : null;
        }

        private IEnumerator Press(string name)
        {
            Button button = Find(name);
            Assert.IsNotNull(button, name + " is not on the panel (" + Title() + ": " + Body() + ")");
            yield return Press(button);
        }

        private static IEnumerator Press(Button button)
        {
            Assert.IsTrue(button.IsInteractable(), button.name + " is not interactable");
            button.onClick.Invoke();
            yield return null;
            yield return null;
        }

        private List<Button> ListButtons() =>
            _app.Ui.List.Cast<Transform>().Select(t => t.GetComponent<Button>()).Where(b => b != null && b.gameObject.activeInHierarchy).ToList();

        private List<string> ListNames() => ListButtons().Select(b => b.name).ToList();

        /// <summary>The list's entries drawn as on (with a check mark): their names.</summary>
        private List<string> CheckedButtons() =>
            ListButtons().Where(b => b.GetComponentsInChildren<Image>(true).Any(i => i.name == "Icon" && i.enabled)).Select(b => b.name).ToList();
    }
}
