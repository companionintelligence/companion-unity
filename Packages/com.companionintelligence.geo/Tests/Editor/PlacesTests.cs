using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Geo.Json;
using Companion.Geo.Places;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    public class PlacesTests
    {
        [Test]
        public void WikipediaUrlClampsTheRadiusAndWritesCoordinatesInvariantly()
        {
            string url = WikipediaGeoSearch.BuildUrl(37.8047, -122.443, 25000);
            Assert.AreEqual(
                "https://en.wikipedia.org/w/api.php?action=query&list=geosearch&gscoord=37.8047%7C-122.443&gsradius=10000&gslimit=50&format=json",
                url);
            StringAssert.StartsWith("https://en.", WikipediaGeoSearch.BuildUrl(0, 0, 100, 10, "evil.example/"), "a bad language code falls back");
            StringAssert.StartsWith("https://de.", WikipediaGeoSearch.BuildUrl(0, 0, 100, 10, "de"));
        }

        [Test]
        public void WikipediaAnswerBecomesPlaces()
        {
            const string json = @"{""batchcomplete"":"""",""query"":{""geosearch"":[
                {""pageid"":18618509,""ns"":0,""title"":""Palace of Fine Arts"",""lat"":37.8029,""lon"":-122.4484,""dist"":515.2,""primary"":""""},
                {""pageid"":42,""ns"":0,""title"":""No position""},
                {""pageid"":43,""ns"":0,""title"":""Out of range"",""lat"":95,""lon"":0}
            ]}}";
            PlaceResult result = WikipediaGeoSearch.Parse(json);
            Assert.IsTrue(result.Ok);
            Assert.AreEqual(1, result.Places.Count);
            Place p = result.Places[0];
            Assert.AreEqual("wiki_18618509", p.Id);
            Assert.AreEqual("Palace of Fine Arts", p.Name);
            Assert.AreEqual(PlaceSource.Wikipedia, p.Source);
            Assert.AreEqual(PlaceCategories.Wikipedia, p.Category);
            Assert.AreEqual("https://en.wikipedia.org/?curid=18618509", p.Url);
            Assert.IsNull(p.AltitudeM);
        }

        [Test]
        public void WikipediaErrorsAndJunkAreErrors()
        {
            PlaceResult refused = WikipediaGeoSearch.Parse(@"{""error"":{""code"":""badcoord"",""info"":""Invalid coordinate provided""}}");
            Assert.IsFalse(refused.Ok);
            StringAssert.Contains("Invalid coordinate", refused.Error);
            Assert.IsFalse(WikipediaGeoSearch.Parse("<html>busy</html>").Ok);
            Assert.IsTrue(WikipediaGeoSearch.Parse(@"{""query"":{}}").Ok, "no geosearch list is no places, not an error");
        }

        [Test]
        public void OverpassQueriesAreCompasssWithTheCapsPerPart()
        {
            string nature = Overpass.BuildQuery(Overpass.Part.Nature, 37.8047, -122.443, 20000);
            StringAssert.Contains("node[\"natural\"=\"peak\"](around:20000,37.8047,-122.443);", nature);
            StringAssert.Contains("way[\"leisure\"=\"park\"][\"name\"](around:10000,37.8047,-122.443);", nature);
            StringAssert.StartsWith("\n[out:json][timeout:25];", nature);
            StringAssert.EndsWith("out center body;\n", nature);
            string buildings = Overpass.BuildQuery(Overpass.Part.Buildings, 37.8047, -122.443, 30000);
            StringAssert.Contains("node[\"building\"][\"name\"](around:5000,", buildings);
            StringAssert.Contains("way[\"historic\"][\"name\"](around:20000,", buildings);
            string infra = Overpass.BuildQuery(Overpass.Part.Infrastructure, 1, 2, 3000);
            StringAssert.Contains("node[\"place\"~\"city|town|village\"](around:3000,1,2);", infra);
            StringAssert.Contains("node[\"amenity\"=\"hospital\"](around:3000,1,2);", infra);
        }

        [Test]
        public void OverpassElementsAreClassifiedInCompasssOrder()
        {
            const string json = @"{""elements"":[
                {""type"":""node"",""id"":1,""lat"":37.92,""lon"":-122.59,""tags"":{""natural"":""peak"",""name"":""Mount Tamalpais"",""ele"":""784 m""}},
                {""type"":""way"",""id"":2,""center"":{""lat"":37.8,""lon"":-122.46},""tags"":{""natural"":""water"",""water"":""lake"",""name"":""Mountain Lake""}},
                {""type"":""node"",""id"":3,""lat"":37.9,""lon"":-122.5,""tags"":{""place"":""town"",""name:en"":""Sausalito""}},
                {""type"":""way"",""id"":4,""center"":{""lat"":37.77,""lon"":-122.48},""tags"":{""leisure"":""park"",""name"":""Golden Gate Park"",""historic"":""yes""}},
                {""type"":""node"",""id"":5,""lat"":37.8,""lon"":-122.4,""tags"":{""historic"":""monument"",""name"":""Coit"",""building"":""yes""}},
                {""type"":""node"",""id"":6,""lat"":37.7,""lon"":-122.4,""tags"":{""amenity"":""hospital"",""name"":""General""}},
                {""type"":""way"",""id"":7,""center"":{""lat"":37.62,""lon"":-122.38},""tags"":{""aeroway"":""aerodrome"",""name"":""SFO""}},
                {""type"":""way"",""id"":8,""center"":{""lat"":37.79,""lon"":-122.40},""tags"":{""building"":""yes"",""name"":""Ferry Building"",""ele"":""high""}},
                {""type"":""node"",""id"":9,""lat"":37.79,""lon"":-122.40,""tags"":{""shop"":""bakery"",""name"":""Not a category""}},
                {""type"":""node"",""id"":10,""lat"":37.79,""lon"":-122.40,""tags"":{""natural"":""peak""}},
                {""type"":""way"",""id"":11,""tags"":{""building"":""yes"",""name"":""No centre""}}
            ]}";
            PlaceResult result = Overpass.Parse(json);
            Assert.IsTrue(result.Ok);
            var byId = result.Places.ToDictionary(p => p.Id);
            Assert.AreEqual(8, result.Places.Count);
            Assert.AreEqual(PlaceCategories.Mountains, byId["osm_node_1"].Category);
            Assert.AreEqual(784, byId["osm_node_1"].AltitudeM, "parseFloat reads the leading number");
            Assert.AreEqual("https://www.openstreetmap.org/node/1", byId["osm_node_1"].Url);
            Assert.AreEqual(PlaceCategories.Lakes, byId["osm_way_2"].Category);
            Assert.AreEqual("Sausalito", byId["osm_node_3"].Name);
            Assert.AreEqual(PlaceCategories.Cities, byId["osm_node_3"].Category);
            Assert.AreEqual(PlaceCategories.Parks, byId["osm_way_4"].Category, "park comes before historic");
            Assert.AreEqual(PlaceCategories.History, byId["osm_node_5"].Category, "historic comes before building");
            Assert.AreEqual(PlaceCategories.Medical, byId["osm_node_6"].Category);
            Assert.AreEqual(PlaceCategories.Airports, byId["osm_way_7"].Category);
            Assert.AreEqual(PlaceCategories.Buildings, byId["osm_way_8"].Category);
            Assert.IsNull(byId["osm_way_8"].AltitudeM, "an ele that is not a number is no height");
        }

        [Test]
        public void OverpassRemarksThatCutTheQueryShortAreErrors()
        {
            Assert.IsFalse(Overpass.Parse(@"{""elements"":[],""remark"":""runtime error: Query timed out in \""query\"" at line 3""}").Ok);
            Assert.IsTrue(Overpass.Parse(@"{""elements"":[],""remark"":""just a note""}").Ok);
            Assert.IsFalse(Overpass.Parse(@"{""version"":0.6}").Ok, "no elements at all");
            Assert.IsTrue(Overpass.IsBusyStatus(429));
            Assert.IsTrue(Overpass.IsBusyStatus(504));
            Assert.IsFalse(Overpass.IsBusyStatus(400));
        }

        [Test]
        public void OverpassBacksOffFromAMinuteToFifteen()
        {
            var b = new OverpassBackoff();
            var t = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);
            Assert.IsFalse(b.IsBlocked(t));
            b.OnRefresh(true, 1, t);
            Assert.IsTrue(b.IsBlocked(t.AddSeconds(59)));
            Assert.IsFalse(b.IsBlocked(t.AddSeconds(61)));
            var waits = new List<double>();
            for (int i = 0; i < 6; i++)
            {
                b.OnRefresh(true, 1, t);
                waits.Add((b.BlockedUntilUtc - t).TotalMinutes);
            }
            CollectionAssert.AreEqual(new double[] { 2, 4, 8, 15, 15, 15 }, waits);
            b.OnRefresh(false, 1, t);
            b.OnRefresh(true, 1, t);
            Assert.AreEqual(30, (b.BlockedUntilUtc - t).TotalMinutes / 0.5, 1e-9, "a partial failure does not reset the wait");
            b.OnRefresh(false, 0, t);
            b.OnRefresh(true, 1, t);
            Assert.AreEqual(1, (b.BlockedUntilUtc - t).TotalMinutes, 1e-9, "a full answer does");
        }

        private const string MemoriesAnswer = @"{""data"":{
            ""places"":[
                {""distanceMeters"":120.5,""place"":{""id"":""p1"",""name"":""Home"",""latitude"":37.805,""longitude"":-122.44,""placeKind"":""home""}},
                {""distanceMeters"":900,""place"":{""id"":""p2"",""name"":null,""latitude"":37.81,""longitude"":-122.45,""placeKind"":null}}
            ],
            ""memories"":{
                ""pins"":[
                    {""id"":""e/1"",""title"":""Picnic"",""latitude"":37.80,""longitude"":-122.46,""startTime"":""2024-06-03T18:30:00.000Z"",""endTime"":null,""eventType"":""photo"",""locationName"":""Crissy Field"",""timeSource"":""source""},
                    {""id"":""e2"",""title"":null,""latitude"":37.79,""longitude"":-122.41,""startTime"":""2026-11-01T00:00:00Z"",""endTime"":null,""eventType"":""checkin"",""locationName"":""Cafe"",""timeSource"":""ingest""},
                    {""id"":""e3"",""title"":"""",""latitude"":37.79,""longitude"":-122.41,""startTime"":null,""endTime"":null,""eventType"":null,""locationName"":null,""timeSource"":null}
                ],
                ""totalCount"":412,
                ""truncated"":true
            }}}";

        [Test]
        public void MemoriesBecomePlacesAsCompassMapsThem()
        {
            MemoriesResult result = CiServerMemories.ParseMemories(MemoriesAnswer, "https://memory.example/");
            Assert.IsTrue(result.Ok, result.Error);
            Assert.AreEqual(412, result.TotalPins);
            Assert.IsTrue(result.Truncated);
            var byId = result.Places.ToDictionary(p => p.Id);
            Assert.AreEqual(5, byId.Count);

            Place home = byId["ciserver_place_p1"];
            Assert.AreEqual("Home", home.Name);
            Assert.AreEqual("home", home.Description);
            Assert.AreEqual(PlaceSource.Memory, home.Source);
            Assert.AreEqual(PlaceCategories.Memories, home.Category);
            Assert.AreEqual("https://memory.example/places/p1", home.Url);
            StringAssert.StartsWith("https://memory.example/memory?bbox=-122.443", home.SecondaryUrl);
            Assert.AreEqual("Unnamed place", byId["ciserver_place_p2"].Name);
            Assert.AreEqual("Place", byId["ciserver_place_p2"].Description);

            Place picnic = byId["ciserver_event_e/1"];
            Assert.AreEqual("Picnic", picnic.Name);
            Assert.AreEqual("photo · 3 Jun 2024", picnic.Description);
            Assert.AreEqual(new DateTime(2024, 6, 3, 18, 30, 0, DateTimeKind.Utc), picnic.WhenUtc);
            Assert.AreEqual(DateTimeKind.Utc, picnic.WhenUtc.Value.Kind);
            Assert.IsFalse(picnic.LowConfidence);
            Assert.AreEqual("https://memory.example/events/e%2F1", picnic.Url, "the id is escaped");

            Place cafe = byId["ciserver_event_e2"];
            Assert.AreEqual("Cafe", cafe.Name, "the location name stands in for a missing title");
            Assert.IsTrue(cafe.LowConfidence);
            Assert.IsNull(cafe.WhenUtc, "an ingest date is not shown as a date");
            Assert.AreEqual("checkin · date unknown", cafe.Description);

            Place bare = byId["ciserver_event_e3"];
            Assert.AreEqual("Memory", bare.Name);
            Assert.AreEqual("Memory", bare.Description);
        }

        [Test]
        public void MemoriesWithoutAServerHaveNoLinks()
        {
            MemoriesResult result = CiServerMemories.ParseMemories(MemoriesAnswer);
            Assert.IsTrue(result.Places.All(p => p.Url == null && p.SecondaryUrl == null));
        }

        [Test]
        public void MemoriesErrorsCarryCiServersCode()
        {
            MemoriesResult expired = CiServerMemories.ParseMemories(
                @"{""errors"":[{""message"":""Unauthorized"",""extensions"":{""code"":""UNAUTHENTICATED""}}],""data"":null}");
            Assert.IsFalse(expired.Ok);
            Assert.IsTrue(expired.IsUnauthenticated);
            Assert.AreEqual("Unauthorized", expired.Error);
            Assert.IsFalse(CiServerMemories.ParseMemories("not json").Ok);
            // Data with a partial error: the places stay, and the error is reported.
            MemoriesResult partial = CiServerMemories.ParseMemories(
                @"{""errors"":[{""message"":""mapPins failed""}],""data"":{""places"":[{""place"":{""id"":""p"",""name"":""A"",""latitude"":1,""longitude"":2}}],""memories"":null}}");
            Assert.AreEqual(1, partial.Places.Count);
            Assert.AreEqual("mapPins failed", partial.Error);
        }

        [Test]
        public void TheMemoriesRequestCarriesCompasssDocumentAndTheBox()
        {
            string body = CiServerMemories.BuildMemoriesRequest(37.8047, -122.443, 2000, new DateTime(2025, 11, 25, 0, 0, 0, DateTimeKind.Utc), 500, 0);
            JsonNode root = JsonText.Parse(body);
            Assert.AreEqual(CiServerMemories.MemoriesQuery, root["query"].AsString());
            JsonNode v = root["variables"];
            Assert.AreEqual(37.8047, v["lat"].AsDouble());
            Assert.AreEqual(-122.443, v["lon"].AsDouble());
            Assert.AreEqual(2000, v["radiusMeters"].AsDouble());
            GeoBox box = Geodesy.BoundingBox(37.8047, -122.443, 2000);
            Assert.AreEqual(box.MinLon, v["bbox"][0].AsDouble());
            Assert.AreEqual(box.MinLat, v["bbox"][1].AsDouble());
            Assert.AreEqual(box.MaxLon, v["bbox"][2].AsDouble());
            Assert.AreEqual(box.MaxLat, v["bbox"][3].AsDouble());
            Assert.AreEqual("2025-11-25T00:00:00.000Z", v["startTime"].AsString());
            Assert.AreEqual(200, v["placeLimit"].AsInt(), "placesNear clamps to 200");
            Assert.AreEqual(1, v["pinLimit"].AsInt());
            Assert.AreEqual(JsonKind.Null, JsonText.Parse(CiServerMemories.BuildMemoriesRequest(0, 0, 10, null))["variables"]["startTime"].Kind);
        }

        [Test]
        public void TheLatestPositionIsTheNewestPointOfTheTrail()
        {
            string request = CiServerMemories.BuildLatestPositionRequest(new DateTime(2026, 11, 25, 20, 0, 0, DateTimeKind.Utc), 20);
            JsonNode r = JsonText.Parse(request);
            StringAssert.Contains("positionTrack(input: { startTime: $startTime, maxPoints: $maxPoints })", r["query"].AsString());
            Assert.AreEqual("2026-11-25T20:00:00.000Z", r["variables"]["startTime"].AsString());

            const string answer = @"{""data"":{""positionTrack"":{""points"":[
                {""latitude"":37.80,""longitude"":-122.44,""startTime"":""2026-11-25T20:01:00Z"",""endTime"":""2026-11-25T20:02:00Z"",""fixCount"":4},
                {""latitude"":37.81,""longitude"":-122.45,""startTime"":""2026-11-25T20:04:00Z"",""endTime"":""2026-11-25T20:05:30Z"",""fixCount"":9},
                {""latitude"":37.70,""longitude"":-122.40,""startTime"":""2026-11-25T20:02:00Z"",""endTime"":""2026-11-25T20:03:00Z"",""fixCount"":2}
            ]}}}";
            Assert.IsTrue(CiServerMemories.TryParseLatestPosition(answer, out GeoPoint p, out DateTime end, out int fixes, out string error), error);
            Assert.AreEqual(37.81, p.LatitudeDeg);
            Assert.AreEqual(new DateTime(2026, 11, 25, 20, 5, 30, DateTimeKind.Utc), end);
            Assert.AreEqual(9, fixes);
            Assert.IsFalse(CiServerMemories.TryParseLatestPosition(@"{""data"":{""positionTrack"":{""points"":[]}}}", out _, out _, out _, out error));
            Assert.IsNull(error, "an empty trail is not an error");
            Assert.IsFalse(CiServerMemories.TryParseLatestPosition(@"{""errors"":[{""message"":""no""}],""data"":null}", out _, out _, out _, out error));
            Assert.AreEqual("no", error);
        }

        [Test]
        public void ServerUrlsAreNormalisedAndSignInBodiesQuoted()
        {
            Assert.AreEqual("https://memory.example", CiServerMemories.NormalizeServerUrl(" https://memory.example/graphql/ "));
            Assert.AreEqual("https://memory.example/ci", CiServerMemories.NormalizeServerUrl("memory.example/ci/"));
            Assert.IsNull(CiServerMemories.NormalizeServerUrl("ftp://memory.example"));
            Assert.IsNull(CiServerMemories.NormalizeServerUrl(""));
            Assert.AreEqual("https://m.example/graphql", CiServerMemories.GraphqlUrl("https://m.example/"));
            JsonNode login = JsonText.Parse(CiServerMemories.BuildLoginBody("li\"am", "p\\w"));
            Assert.AreEqual("li\"am", login["username"].AsString());
            Assert.AreEqual("p\\w", login["password"].AsString());
            Assert.IsTrue(CiServerMemories.TryParseCsrfToken(@"{""csrfToken"":""abc""}", out string csrf));
            Assert.AreEqual("abc", csrf);
            Assert.IsFalse(CiServerMemories.TryParseAccessToken(@"{""accessToken"":""""}", out _));
        }

        private static Place At(string id, string name, PlaceSource source, double bearing, double distance, string category = PlaceCategories.Buildings)
        {
            var (lat, lon) = Oracles.VincentyDestination(37.8047, -122.443, bearing, distance);
            return new Place(id, name, source, category, lat, lon);
        }

        [Test]
        public void DuplicatesAcrossSourcesAreMergedKeepingTheRicherOne()
        {
            var places = new List<Place>
            {
                At("osm_way_1", "Palace of Fine Arts", PlaceSource.OpenStreetMap, 250, 515),
                At("wiki_1", "Palace of Fine Arts", PlaceSource.Wikipedia, 250, 560),
                At("wiki_2", "Palace of fine arts!", PlaceSource.Wikipedia, 10, 3000),
                At("osm_node_2", "Palace of Fine Arts", PlaceSource.OpenStreetMap, 250, 515),
            };
            List<Place> kept = PlaceSelection.Deduplicate(places);
            CollectionAssert.AreEquivalent(new[] { "wiki_1", "wiki_2" }, kept.Select(p => p.Id));
        }

        [Test]
        public void ALabelTakesTheLowestLevelThatNoLabelCloseInBearingHolds()
        {
            // Compass's cards are 13° wide: b overlaps a and c, but a and c (20° apart) do not overlap each other, so c
            // goes back to the ground level instead of climbing above b (which left the third crowded label out).
            var places = new List<Place>
            {
                At("a", "First", PlaceSource.Wikipedia, 0, 500, PlaceCategories.Wikipedia),
                At("b", "Second", PlaceSource.Wikipedia, 10, 600, PlaceCategories.Wikipedia),
                At("c", "Third", PlaceSource.Wikipedia, 20, 700, PlaceCategories.Wikipedia),
                At("d", "Fourth", PlaceSource.Wikipedia, 15, 800, PlaceCategories.Wikipedia),
            };
            List<LabelledPlace> chosen = PlaceSelection.Select(places, new GeoPoint(37.8047, -122.443), new SelectionOptions { MinSeparationDeg = 13 });
            CollectionAssert.AreEqual(new[] { "a", "b", "c", "d" }, chosen.Select(l => l.Place.Id));
            CollectionAssert.AreEqual(new[] { 0, 1, 0, 2 }, chosen.Select(l => l.Stack), "d is close to b and c");
        }

        [Test]
        public void SelectionPutsMemoriesFirstThenWikipediaThenTheNearestAndStacksCrowdedBearings()
        {
            var places = new List<Place>
            {
                At("a", "Far memory", PlaceSource.Memory, 90, 9000, PlaceCategories.Memories),
                At("b", "Near", PlaceSource.OpenStreetMap, 92, 100),
                At("c", "Nearer", PlaceSource.OpenStreetMap, 91, 50),
                At("d", "Next", PlaceSource.OpenStreetMap, 93, 200),
                At("e", "Crowded out", PlaceSource.OpenStreetMap, 89, 300),
                At("f", "Elsewhere", PlaceSource.Wikipedia, 200, 400, PlaceCategories.Wikipedia),
                At("g", "Too far", PlaceSource.Wikipedia, 0, 50000, PlaceCategories.Wikipedia),
            };
            List<LabelledPlace> chosen = PlaceSelection.Select(places, new GeoPoint(37.8047, -122.443));
            CollectionAssert.AreEqual(new[] { "a", "f", "c", "b" }, chosen.Select(l => l.Place.Id));
            CollectionAssert.AreEqual(new[] { 0, 0, 1, 2 }, chosen.Select(l => l.Stack));
            // A distance is Compass's, on the sphere: a 9 km geodesic east at 37.8 N is about 8,979 m there.
            Place far = places[0];
            Assert.AreEqual(Geodesy.HaversineDistanceM(37.8047, -122.443, far.LatitudeDeg, far.LongitudeDeg), chosen[0].DistanceM, 1e-6);
            Assert.AreEqual(9000, chosen[0].DistanceM, 25);
            Assert.Less(Angles.Between(chosen[0].BearingDeg, 90), 0.01);

            // A preferred (selected) place goes first, whatever its source: it takes its bearing's base.
            List<LabelledPlace> preferred = PlaceSelection.Select(places, new GeoPoint(37.8047, -122.443), new SelectionOptions { PreferredId = "e" });
            Assert.AreEqual("e", preferred[0].Place.Id);
            Assert.AreEqual(0, preferred[0].Stack);
            Assert.AreEqual(1, preferred.Single(l => l.Place.Id == "a").Stack);

            List<LabelledPlace> wikiOnly = PlaceSelection.Select(places, new GeoPoint(37.8047, -122.443),
                new SelectionOptions { Categories = new HashSet<string> { PlaceCategories.Wikipedia } });
            CollectionAssert.AreEqual(new[] { "f" }, wikiOnly.Select(l => l.Place.Id));
        }
    }
}
