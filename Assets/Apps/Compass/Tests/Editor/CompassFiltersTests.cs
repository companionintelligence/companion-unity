using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Settings;
using Companion.Geo;
using Companion.Geo.Places;
using NUnit.Framework;

namespace Companion.Apps.Compass.Tests
{
    /// <summary>Compass's filters (what they let through, and that they last) and search's matching of names.</summary>
    public class CompassFiltersTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        private MemorySettingsStore _store;

        [SetUp]
        public void SetUp()
        {
            _store = new MemorySettingsStore();
            ConfigOverrides.Store = _store;
            ConfigOverrides.EnvironmentReader = _ => null;
        }

        [TearDown]
        public void TearDown() => ConfigOverrides.ResetToDefaults();

        [TestCase("Memories 54 · Wikipedia 50 · OpenStreetMap 12", "")]
        [TestCase("Wikipedia failed (Cannot resolve destination host) · OpenStreetMap failed (no server answered: Request timeout; HTTP 504)", "Wikipedia,OpenStreetMap")]
        [TestCase("Memories 12; pins failed (HTTP 502) · Wikipedia 50 · OpenStreetMap 12, buildings failed (HTTP 429)", "Memories,OpenStreetMap")]
        [TestCase("", "")]
        public void TheSourcesThatFailed_AreReadFromTheFeedsDescription(string described, string failed) =>
            Assert.AreEqual(failed, string.Join(",", CompassApp.FailedSources(described)));

        [TestCase("https://https://memory.example.org", "https://memory.example.org")]
        [TestCase("https:// http://memory.example.org:8080/x", "http://memory.example.org:8080/x")]
        [TestCase(" https://memory.example.org ", "https://memory.example.org")]
        [TestCase("memory.example.org", "memory.example.org")]
        [TestCase("https://", "https://")]
        [TestCase(null, "")]
        public void AnAddressPastedAfterTheFieldsHttps_IsKeptWithoutIt(string typed, string kept) =>
            Assert.AreEqual(kept, CompassApp.TypedAddress(typed));

        [Test]
        public void ByDefault_EverythingWithinTheAssetsRadiusIsShown()
        {
            var filters = new CompassFilters(5);
            Assert.AreEqual(5, filters.RadiusKm);
            Assert.AreEqual(5, filters.Sources.Count);
            Assert.IsNull(filters.Categories);
            foreach (Place p in Places()) Assert.IsTrue(filters.Accepts(p, Now), p.Name);
            Assert.AreEqual("Places from Wikipedia, © OpenStreetMap contributors and your Memory", filters.Attribution());
            Assert.AreEqual(0, _store.Count, "defaults write nothing");
        }

        [Test]
        public void ASourceOrCategoryTurnedOff_LeavesItsPlacesOut_AndItsCreditGoes()
        {
            var filters = new CompassFilters(5);
            filters.Toggle(CompassFilters.Source.Wikipedia);
            filters.Toggle(CompassFilters.Source.OsmBuildings);
            Assert.IsFalse(filters.Accepts(Named("Article"), Now));
            Assert.IsFalse(filters.Accepts(Named("Old Mint"), Now), "a historic site is OSM buildings");
            Assert.IsTrue(filters.Accepts(Named("Marina Green"), Now), "a park is OSM nature, still on");
            Assert.AreEqual("Places from © OpenStreetMap contributors and your Memory", filters.Attribution());
            CollectionAssert.AreEquivalent(new[] { Overpass.Part.Nature, Overpass.Part.Infrastructure }, filters.OverpassParts);

            filters.ToggleCategory(PlaceCategories.Parks);
            Assert.IsFalse(filters.Accepts(Named("Marina Green"), Now));
            Assert.IsTrue(filters.ShowsCategory(PlaceCategories.Memories));
            filters.ToggleCategory(PlaceCategories.Parks);
            Assert.IsNull(filters.Categories, "every category on again is no filter");
        }

        [Test]
        public void TheMemoriesTimeRangeAndKinds_FilterEventsOnly()
        {
            var filters = new CompassFilters(5);
            filters.SetMemoriesFrom(CompassFilters.TimeRange.Week);
            Assert.AreEqual(Now.AddDays(-7), filters.MemoriesSinceUtc(Now));
            Assert.IsTrue(filters.Accepts(Named("Lunch yesterday"), Now));
            Assert.IsFalse(filters.Accepts(Named("Walk last month"), Now));
            Assert.IsTrue(filters.Accepts(Named("Home"), Now), "a place the user knows has no time and stays");

            filters.SetCustomRange(Now.AddDays(-30).Date, Now.AddDays(-29).Date);
            Assert.AreEqual(CompassFilters.TimeRange.Custom, filters.MemoriesFrom);
            Assert.IsTrue(filters.Accepts(Named("Walk last month"), Now));
            Assert.IsFalse(filters.Accepts(Named("Lunch yesterday"), Now));

            filters.SetMemoriesFrom(CompassFilters.TimeRange.Any);
            filters.ToggleEventType("visited", new[] { "photo", "visited" });
            CollectionAssert.AreEqual(new[] { "photo" }, filters.EventTypes.ToArray());
            Assert.IsFalse(filters.Accepts(Named("Lunch yesterday"), Now), "a visit");
            Assert.IsTrue(filters.Accepts(Named("Walk last month"), Now), "a photo");
            filters.ToggleEventType("visited", new[] { "photo", "visited" });
            Assert.IsNull(filters.EventTypes, "every kind on again is no filter");
        }

        [Test]
        public void TheRadius_StaysWithinHalfAKilometreAnd20()
        {
            var filters = new CompassFilters(5);
            filters.SetRadius(0.1);
            Assert.AreEqual(0.5, filters.RadiusKm);
            filters.SetRadius(80);
            Assert.AreEqual(20, filters.RadiusKm);
            Assert.AreEqual(20000, filters.RadiusM);
            CollectionAssert.AreEqual(new[] { 0.5, 1, 2, 5, 10, 20 }, CompassFilters.RadiiKm);
        }

        [Test]
        public void Filters_AreKept_AndReadBackAtTheNextLaunch()
        {
            var filters = new CompassFilters(5);
            filters.Toggle(CompassFilters.Source.Wikipedia);
            filters.ToggleCategory(PlaceCategories.Airports);
            filters.SetRadius(2);
            filters.SetCustomRange(new DateTime(2026, 11, 28, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc));
            filters.ToggleEventType("visited", new[] { "photo", "visited" });
            CollectionAssert.IsSubsetOf(_store.Keys.ToList(), CompassFilters.Keys.ToList(), "nothing but the filters' keys");

            var again = new CompassFilters(5);
            again.Load();
            Assert.IsFalse(again.Has(CompassFilters.Source.Wikipedia));
            Assert.IsTrue(again.Has(CompassFilters.Source.Memories));
            Assert.IsFalse(again.ShowsCategory(PlaceCategories.Airports));
            Assert.IsTrue(again.ShowsCategory(PlaceCategories.Parks));
            Assert.AreEqual(2, again.RadiusKm);
            Assert.AreEqual(CompassFilters.TimeRange.Custom, again.MemoriesFrom);
            Assert.AreEqual(new DateTime(2026, 11, 28, 8, 0, 0, DateTimeKind.Utc), again.CustomStartUtc);
            Assert.AreEqual(new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc), again.MemoriesUntilUtc);
            CollectionAssert.AreEqual(new[] { "photo" }, again.EventTypes.ToArray());

            again.Reset();
            Assert.AreEqual(0, _store.Count, "Show everything clears what was kept");
        }

        [Test]
        public void EverySourceOff_IsKeptAsNone()
        {
            var filters = new CompassFilters(5);
            foreach (CompassFilters.Source s in Enum.GetValues(typeof(CompassFilters.Source))) filters.Toggle(s);
            Assert.AreEqual("none", _store.GetString(CompassFilters.SourcesKey));
            var again = new CompassFilters(5);
            again.Load();
            Assert.AreEqual(0, again.Sources.Count);
            Assert.AreEqual("No place sources on (Filters)", again.Attribution());
        }

        [Test]
        public void APlaceOnShow_IsCredited_WhateverTheFiltersSay()
        {
            // A selected OpenStreetMap place keeps its pin and Search lists every place fetched, with the layers off
            // (code review, 2026-12-02).
            var filters = new CompassFilters(5);
            foreach (CompassFilters.Source s in new[] { CompassFilters.Source.OsmNature, CompassFilters.Source.OsmInfrastructure, CompassFilters.Source.OsmBuildings })
                filters.Toggle(s);
            Assert.AreEqual("Places from Wikipedia and your Memory", filters.Attribution(), "the layers off, nothing of theirs shown");
            Assert.AreEqual("Places from Wikipedia and your Memory", filters.Attribution(new PlaceSource[0]));
            Assert.AreEqual("Places from Wikipedia, © OpenStreetMap contributors and your Memory",
                filters.Attribution(new[] { PlaceSource.Wikipedia, PlaceSource.OpenStreetMap }), "an OpenStreetMap place shown");

            filters.Toggle(CompassFilters.Source.Wikipedia);
            filters.Toggle(CompassFilters.Source.Memories);
            Assert.AreEqual("No place sources on (Filters)", filters.Attribution(new[] { PlaceSource.Custom }));
            Assert.AreEqual("Places from Wikipedia and your Memory", filters.Attribution(new[] { PlaceSource.Memory, PlaceSource.Wikipedia, PlaceSource.Custom }));
        }

        // ---- Search's matching ----------------------------------------------------------------------------------------

        [Test]
        public void Search_MatchesTheStartsOfWords_BestMatchFirst_ThenNearest()
        {
            var here = new GeoPoint(37.8047, -122.443);
            List<Place> places = Places().ToList();
            places.Add(new Place("w9", "Palace", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 37.80, -122.44));
            places.Add(new Place("w10", "Café de la Paix", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 37.805, -122.44));
            List<SearchPages.Result> results = SearchPages.MatchPlaces(places, "palace", here);
            Assert.AreEqual(new[] { "Palace", "Palace of Fine Arts" }, results.Select(r => r.Place.Name).ToArray(), "the whole name first");
            Assert.AreEqual("Café de la Paix", SearchPages.MatchPlaces(places, "cafe pa", here).Single().Place.Name, "accents and word starts");
            Assert.IsEmpty(SearchPages.MatchPlaces(places, "alace", here), "only a word's start");
            Assert.Greater(results[0].DistanceM, 0);
        }

        [TestCase("drinking_water", "refill")]
        [TestCase("toilets", "bathroom")]
        [TestCase("pharmacy", "chemist")]
        public void NamedServices_MatchByUseAndStreetWithoutOutrankingAnExactName(string amenity, string term)
        {
            var here = new GeoPoint(37.8047, -122.443);
            var service = new Place("osm_1", "Buena Vista", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 37.805, -122.443)
                { Amenity = amenity, Address = "8 Alameda" };
            var exact = new Place("wiki_1", term, PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 37.80, -122.44);
            var places = new[] { service, exact };
            Assert.AreSame(service, SearchPages.MatchPlaces(places, term + " alam", here).Single().Place);
            CollectionAssert.AreEqual(new[] { exact, service }, SearchPages.MatchPlaces(places, term, here).Select(r => r.Place));
            Assert.IsEmpty(SearchPages.MatchPlaces(places, term + " missing", here));
            Assert.AreNotEqual(PlaceStyle.Icon(PlaceCategories.Buildings), PlaceStyle.Icon(PlaceStyle.Marker(service)));
        }

        [Test]
        public void ABearing_IsNamedByTheSixteenPointsOfTheCompass()
        {
            Assert.AreEqual("N", SearchPages.CompassPoint(0));
            Assert.AreEqual("N", SearchPages.CompassPoint(359));
            Assert.AreEqual("NNE", SearchPages.CompassPoint(22.5));
            Assert.AreEqual("ENE", SearchPages.CompassPoint(70));
            Assert.AreEqual("S", SearchPages.CompassPoint(180));
            Assert.AreEqual("WNW", SearchPages.CompassPoint(-65));
        }

        // ---- Places -----------------------------------------------------------------------------------------------------

        private static IEnumerable<Place> Places()
        {
            yield return new Place("wiki_1", "Article", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 37.80, -122.44);
            yield return new Place("wiki_2", "Palace of Fine Arts", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 37.8029, -122.4484);
            yield return new Place("osm_1", "Marina Green", PlaceSource.OpenStreetMap, PlaceCategories.Parks, 37.8047, -122.443);
            yield return new Place("osm_2", "Old Mint", PlaceSource.OpenStreetMap, PlaceCategories.History, 37.78, -122.41);
            yield return new Place("ciserver_place_1", "Home", PlaceSource.Memory, PlaceCategories.Memories, 37.80, -122.44);
            yield return new Place("ciserver_event_1", "Lunch yesterday", PlaceSource.Memory, PlaceCategories.Memories, 37.80, -122.44)
            {
                WhenUtc = Now.AddDays(-1),
                Kind = "visited",
            };
            yield return new Place("ciserver_event_2", "Walk last month", PlaceSource.Memory, PlaceCategories.Memories, 37.80, -122.44)
            {
                WhenUtc = Now.AddDays(-30).Date.AddHours(9),
                Kind = "photo",
            };
        }

        private static Place Named(string name) => Places().Single(p => p.Name == name);
    }
}
