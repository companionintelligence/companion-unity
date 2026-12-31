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
            const string services = "nwr[\"amenity\"~\"^(drinking_water|toilets|pharmacy)$\"]";
            StringAssert.Contains(services + "(around:1500,37.8047,-122.443);", buildings);
            StringAssert.Contains(services + "(around:300,1,2);", Overpass.BuildQuery(Overpass.Part.Buildings, 1, 2, 300));
            StringAssert.DoesNotContain(services, nature);
            string infra = Overpass.BuildQuery(Overpass.Part.Infrastructure, 1, 2, 3000);
            StringAssert.DoesNotContain(services, infra);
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
        public void AWikipediaTag_IsNotShownAsADescription()
        {
            const string json = @"{""elements"":[
                {""type"":""node"",""id"":1,""lat"":51.5,""lon"":-0.08,""tags"":{""name"":""Old Ship"",""historic"":""ship"",""wikipedia"":""en:Old Ship""}},
                {""type"":""node"",""id"":2,""lat"":51.5,""lon"":-0.08,""tags"":{""name"":""New Ship"",""historic"":""ship"",""wikipedia"":""en:New Ship"",""description"":""A museum""}}
            ]}";
            var places = Overpass.Parse(json).Places;
            StringAssert.DoesNotContain("en:", places[0].Description);
            Assert.AreEqual("A museum", places[1].Description);
        }

        [Test]
        public void NearbyServicesPreserveMappedDetailsAndSupplyNamesForUnnamedFacilities()
        {
            const string json = @"{""elements"":[
                {""type"":""node"",""id"":1,""lat"":51.501,""lon"":-0.13,""tags"":{""amenity"":""drinking_water"",""drinking_water"":""yes""}},
                {""type"":""way"",""id"":2,""center"":{""lat"":51.502,""lon"":-0.13},""tags"":{""amenity"":""toilets"",""name"":"" "",""access"":""permissive"",""fee"":""yes"",""wheelchair"":""limited"",""operator"":""Parks"",""opening_hours"":""09:00-17:00""}},
                {""type"":""relation"",""id"":3,""center"":{""lat"":51.503,""lon"":-0.13},""tags"":{""amenity"":""pharmacy"",""disused"":""no"",""access"":""public"",""addr:housenumber"":""25"",""addr:street"":""High Street""}},
                {""type"":""node"",""id"":4,""lat"":51.504,""lon"":-0.13,""tags"":{""name:en"":""Waterside"",""amenity"":""pharmacy"",""building"":""yes"",""access"":""yes"",""description"":""Next to the pier""}}
            ]}";
            var places = Overpass.Parse(json).Places;
            CollectionAssert.AreEqual(new[] { "Drinking water", "Restroom", "Pharmacy", "Waterside" }, places.Select(p => p.Name));
            Assert.IsTrue(places.All(p => p.Source == PlaceSource.OpenStreetMap && p.Category == PlaceCategories.Buildings));
            Assert.IsNull(places[0].Access, "an unknown access tag must not be presented as public");
            Assert.AreEqual("drinking_water", places[0].Amenity);
            StringAssert.Contains("refill", places[0].AmenitySearchTerms);
            Assert.AreEqual("permissive", places[1].Access);
            Assert.AreEqual("yes", places[1].Fee);
            Assert.AreEqual("limited", places[1].Wheelchair);
            Assert.AreEqual("Parks", places[1].Operator);
            Assert.AreEqual("09:00-17:00", places[1].OpeningHours);
            StringAssert.Contains("toilets", places[1].AmenitySearchTerms);
            Assert.AreEqual("25 High Street", places[2].Address);
            Assert.AreEqual("https://www.openstreetmap.org/relation/3", places[2].Url);
            Assert.AreEqual("Next to the pier", places[3].Description);
            Assert.AreEqual("Pharmacy", places[3].AmenityLabel);
            StringAssert.Contains("chemist", places[3].AmenitySearchTerms);
        }

        [TestCase("fountain", "bottle_refill", "Bottle refill")]
        [TestCase("bottle", "yes", "Bottle refill")]
        [TestCase("fountain", "bubbler", "Drinking fountain")]
        [TestCase("man_made", "water_tap", "Water tap")]
        [TestCase("bottle", "no", "Drinking water")]
        [TestCase("name", "Garden pump", "Garden pump")]
        public void WaterPointsHaveDistinctFallbacksWithoutChangingTheirService(string key, string value, string expected)
        {
            string json = @"{""type"":""node"",""id"":1,""lat"":51.501,""lon"":-0.13,""tags"":{
                ""amenity"":""drinking_water"",""" + key + "\":\"" + value + "\"}}";
            var place = Overpass.ParseElement(JsonText.Parse(json));
            Assert.AreEqual(expected, place.Name);
            Assert.AreEqual("drinking_water", place.Amenity);
            Assert.AreEqual("Drinking water", place.AmenityLabel);
        }

        [Test]
        public void FacilityHintsAndChargesReflectOnlyExplicitTags()
        {
            const string json = @"{""elements"":[
                {""type"":""node"",""id"":1,""lat"":51.501,""lon"":-0.13,""tags"":{""amenity"":""toilets"",""indoor"":""yes"",""level"":""1"",""fee"":""yes"",""charge"":"" 0.50 GBP ""}},
                {""type"":""node"",""id"":2,""lat"":51.501,""lon"":-0.13,""tags"":{""amenity"":""pharmacy"",""level"":""0"",""charge"":""2 GBP""}},
                {""type"":""node"",""id"":3,""lat"":51.501,""lon"":-0.13,""tags"":{""amenity"":""drinking_water"",""indoor"":"" YES "",""bottle"":""yes"",""fountain"":""bubbler"",""fee"":""no"",""charge"":""1 GBP""}},
                {""type"":""node"",""id"":4,""lat"":51.501,""lon"":-0.13,""tags"":{""amenity"":""drinking_water"",""name"":""Garden pump"",""man_made"":""water_tap"",""indoor"":""no"",""level"":"" "",""fee"":""yes""}}
            ]}";
            var places = Overpass.Parse(json).Places;
            CollectionAssert.AreEqual(new[] { "Indoors · Level 1", "Level 0", "Indoors", null }, places.Select(p => p.FacilityLocation));
            CollectionAssert.AreEqual(new[] { "0.50 GBP", null, null, null }, places.Select(p => p.Charge));
            Assert.AreEqual("Bottle refill", places[2].Name);
            Assert.AreEqual("Garden pump", places[3].Name, "keep the source name when a subtype is also present");
        }

        [TestCase("access", "no")]
        [TestCase("access", " PRIVATE ")]
        [TestCase("access", "customers")]
        [TestCase("access", "permit")]
        [TestCase("disused", "yes")]
        [TestCase("abandoned", "yes")]
        [TestCase("closed", "yes")]
        [TestCase("construction", "yes")]
        [TestCase("maintenance", "broken")]
        [TestCase("operational_status", " OUT_OF_ORDER ")]
        [TestCase("opening_hours", "closed")]
        [TestCase("opening_hours", "OFF")]
        [TestCase("drinking_water", "no")]
        [TestCase("drinking_water:legal", " NO ")]
        [TestCase("drinking_water", "conditional")]
        public void AServiceDoesNotReappearAsANamedBuildingWhenRestricted(string tag, string value)
        {
            string json = @"{""type"":""node"",""id"":1,""lat"":51.501,""lon"":-0.13,""tags"":{
                ""amenity"":""drinking_water"",""building"":""yes"",""name"":""Fountain"",""" + tag + "\":\"" + value + "\"}}";
            Assert.IsNull(Overpass.ParseElement(JsonText.Parse(json)));
        }

        [Test]
        public void ServicesFromTheWiderBuildingQueryMustStillBeNearby()
        {
            const string json = @"{""elements"":[
                {""type"":""way"",""id"":1,""center"":{""lat"":51.51,""lon"":-0.13},""tags"":{""amenity"":""toilets"",""building"":""yes"",""name"":""Pier""}},
                {""type"":""way"",""id"":2,""center"":{""lat"":51.52,""lon"":-0.13},""tags"":{""amenity"":""pharmacy"",""building"":""yes"",""name"":""Quay""}},
                {""type"":""way"",""id"":3,""center"":{""lat"":51.52,""lon"":-0.13},""tags"":{""building"":""yes"",""name"":""Gallery""}},
                {""type"":""node"",""id"":4,""lat"":51.5,""lon"":359.87,""tags"":{""amenity"":""drinking_water""}}
            ]}";
            var here = new GeoPoint(51.5, -0.13);
            var places = Overpass.Parse(json).Places;
            Assert.AreEqual(3, places.Count, "out-of-range coordinates must not wrap around");
            IEnumerable<string> Names(GeoPoint centre, double radiusM) =>
                places.Where(p => Overpass.WithinAmenityRadius(p, centre, radiusM)).Select(p => p.Name);
            CollectionAssert.AreEqual(new[] { "Pier", "Gallery" }, Names(here, 5000));
            CollectionAssert.AreEqual(new[] { "Gallery" }, Names(here, 250));
            CollectionAssert.AreEqual(new[] { "Quay", "Gallery" }, Names(new GeoPoint(51.52, -0.13), 250));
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
        public void ThePlacesAndThePinsAreAskedForInSeparateDocuments()
        {
            // One document per root field: Memory refuses a whole document when one field is outside what the sign-in may
            // read, and a read-only Portal sign-in may read placesNear but not mapPins.
            JsonNode places = JsonText.Parse(CiServerMemories.BuildPlacesRequest(37.8047, -122.443, 2000, 500));
            Assert.AreEqual(CiServerMemories.PlacesQuery, places["query"].AsString());
            StringAssert.Contains("placesNear(", CiServerMemories.PlacesQuery);
            StringAssert.DoesNotContain("mapPins", CiServerMemories.PlacesQuery);
            JsonNode v = places["variables"];
            Assert.AreEqual(37.8047, v["lat"].AsDouble());
            Assert.AreEqual(-122.443, v["lon"].AsDouble());
            Assert.AreEqual(2000, v["radiusMeters"].AsDouble());
            Assert.AreEqual(200, v["placeLimit"].AsInt(), "placesNear clamps to 200");
            Assert.IsTrue(v["bbox"].IsMissing, "the places document declares no box");

            string body = CiServerMemories.BuildPinsRequest(37.8047, -122.443, 2000, new DateTime(2025, 11, 25, 0, 0, 0, DateTimeKind.Utc), null, null, 0);
            JsonNode pins = JsonText.Parse(body);
            Assert.AreEqual(CiServerMemories.PinsQuery, pins["query"].AsString());
            StringAssert.Contains("mapPins(", CiServerMemories.PinsQuery);
            StringAssert.DoesNotContain("placesNear", CiServerMemories.PinsQuery);
            v = pins["variables"];
            GeoBox box = Geodesy.BoundingBox(37.8047, -122.443, 2000);
            Assert.AreEqual(box.MinLon, v["bbox"][0].AsDouble());
            Assert.AreEqual(box.MinLat, v["bbox"][1].AsDouble());
            Assert.AreEqual(box.MaxLon, v["bbox"][2].AsDouble());
            Assert.AreEqual(box.MaxLat, v["bbox"][3].AsDouble());
            Assert.AreEqual("2025-11-25T00:00:00.000Z", v["startTime"].AsString());
            Assert.AreEqual(1, v["pinLimit"].AsInt());
            Assert.IsTrue(v["lat"].IsMissing, "the pins document declares no centre");
            Assert.AreEqual(JsonKind.Null, JsonText.Parse(CiServerMemories.BuildPinsRequest(0, 0, 10))["variables"]["startTime"].Kind);
            Assert.AreEqual(CiServerMemories.PinLimit, JsonText.Parse(CiServerMemories.BuildPinsRequest(0, 0, 10))["variables"]["pinLimit"].AsInt());
        }

        [Test]
        public void ThePinsSearchAsksForEventsWithALocationInTheBox_NewestFirst()
        {
            var start = new DateTime(2025, 11, 25, 0, 0, 0, DateTimeKind.Utc);
            JsonNode r = JsonText.Parse(CiServerMemories.BuildPinsSearchRequest(37.8047, -122.443, 2000, start, start.AddDays(1), new[] { "photo" }, 500));
            Assert.AreEqual(CiServerMemories.PinsSearchQuery, r["query"].AsString());
            StringAssert.Contains("search(input: $input)", CiServerMemories.PinsSearchQuery);
            StringAssert.Contains("locationCoordinates", CiServerMemories.PinsSearchQuery);
            JsonNode input = r["variables"]["input"];
            Assert.AreEqual("event", input["includeTypes"][0].AsString());
            Assert.AreEqual(1, input["includeTypes"].Count);
            Assert.IsTrue(input["hasLocation"].AsBool(false), "Memory's history scope takes a search only with hasLocation: true");
            GeoBox box = Geodesy.BoundingBox(37.8047, -122.443, 2000);
            Assert.AreEqual(box.MinLon, input["bbox"][0].AsDouble());
            Assert.AreEqual(box.MaxLat, input["bbox"][3].AsDouble());
            Assert.AreEqual("2025-11-25T00:00:00.000Z", input["startTime"].AsString());
            Assert.AreEqual("2025-11-26T00:00:00.000Z", input["endTime"].AsString());
            Assert.AreEqual("photo", input["eventTypes"][0].AsString());
            Assert.AreEqual("time", input["sortBy"].AsString());
            Assert.AreEqual("desc", input["sortOrder"].AsString());
            Assert.AreEqual(CiServerMemories.PinSearchLimit, input["first"].AsInt(), "a search page holds at most 100");

            JsonNode bare = JsonText.Parse(CiServerMemories.BuildPinsSearchRequest(0, 0, 10))["variables"]["input"];
            Assert.IsTrue(bare["startTime"].IsMissing && bare["endTime"].IsMissing && bare["eventTypes"].IsMissing,
                "no time range or kinds: none sent, rather than nulls the input may not take");
            Assert.IsTrue(bare["shareToken"].IsMissing, "a share token is never sent: the history scope refuses one");
        }

        [Test]
        public void APinsSearchAnswerBecomesTheSameMemoriesAsMapPins()
        {
            const string answer = @"{""data"":{""search"":{""totalCount"":250,""pageInfo"":{""hasNextPage"":true},""edges"":[
                {""node"":{""id"":""e/1"",""title"":""Picnic"",""startTime"":""2024-06-03T18:30:00Z"",""endTime"":null,""eventType"":""photo"",
                    ""locationName"":""Park"",""locationCoordinates"":{""type"":""Point"",""coordinates"":[-122.44,37.80]},""timeSource"":""exif""}},
                {""node"":{""id"":""e2"",""title"":null,""startTime"":""2025-01-01T00:00:00Z"",""eventType"":""checkin"",""locationName"":""Cafe"",
                    ""locationCoordinates"":{""type"":""Point"",""coordinates"":[-122.45,37.81]},""timeSource"":""ingest""}},
                {""node"":{""id"":""e3"",""title"":""Nowhere"",""locationCoordinates"":null}},
                {""node"":{}}
            ]}}}";
            MemoriesResult result = CiServerMemories.ParsePinsSearch(answer, "https://memory.example");
            Assert.IsTrue(result.Ok, result.Error);
            Assert.AreEqual(2, result.Places.Count, "only events with a point are pins");
            Assert.AreEqual(250, result.TotalPins);
            Assert.IsTrue(result.Truncated, "more pages: say the pins were cut");

            Place picnic = result.Places.Single(p => p.Id == "ciserver_event_e/1");
            Assert.AreEqual("Picnic", picnic.Name);
            Assert.AreEqual(37.80, picnic.LatitudeDeg, 1e-9, "GeoJSON is [lon, lat]");
            Assert.AreEqual(-122.44, picnic.LongitudeDeg, 1e-9);
            Assert.AreEqual("photo · 3 Jun 2024", picnic.Description);
            Assert.AreEqual(PlaceSource.Memory, picnic.Source);
            Assert.AreEqual("https://memory.example/events/e%2F1", picnic.Url);

            Place cafe = result.Places.Single(p => p.Id == "ciserver_event_e2");
            Assert.AreEqual("Cafe", cafe.Name);
            Assert.IsTrue(cafe.LowConfidence);
            Assert.AreEqual("checkin · date unknown", cafe.Description);

            MemoriesResult whole = CiServerMemories.ParsePinsSearch(
                @"{""data"":{""search"":{""totalCount"":1,""pageInfo"":{""hasNextPage"":false},""edges"":[{""node"":{""id"":""a"",
                    ""locationCoordinates"":{""type"":""Point"",""coordinates"":[1,2]}}}]}}}");
            Assert.IsFalse(whole.Truncated);
            Assert.AreEqual(1, whole.TotalPins);

            MemoriesResult refused = CiServerMemories.ParsePinsSearch(
                @"{""errors"":[{""message"":""Unauthorized"",""extensions"":{""code"":""UNAUTHENTICATED""}}],""data"":null}");
            Assert.IsTrue(refused.IsUnauthenticated);
            Assert.AreEqual(0, refused.Places.Count);
            Assert.IsFalse(CiServerMemories.ParsePinsSearch("<html>").Ok);
        }

        [Test]
        public void EachHalfOfTheMemoriesParsesAlone_AndTheyCombine()
        {
            const string placesOnly = @"{""data"":{""places"":[{""distanceMeters"":5,""place"":{""id"":""p"",""name"":""Home"",""latitude"":1,""longitude"":2}}]}}";
            MemoriesResult places = CiServerMemories.ParseMemories(placesOnly, "https://memory.example");
            Assert.IsTrue(places.Ok, places.Error);
            Assert.AreEqual(1, places.Places.Count);
            Assert.AreEqual(0, places.TotalPins);
            Assert.IsFalse(places.Truncated);

            const string forbidden = @"{""errors"":[{""message"":""This sign-in can only read history, places and photos, not mapPins."",
                ""extensions"":{""code"":""FORBIDDEN""}}],""data"":null}";
            MemoriesResult pins = CiServerMemories.ParseMemories(forbidden, "https://memory.example");
            Assert.IsTrue(pins.IsForbidden);
            Assert.IsFalse(pins.IsUnauthenticated);

            MemoriesResult both = MemoriesResult.Combine(places, pins);
            Assert.AreEqual(1, both.Places.Count, "the places survive the pins' refusal");
            Assert.IsFalse(both.Ok);
            StringAssert.Contains("mapPins", both.Error);
            Assert.AreEqual("FORBIDDEN", both.ErrorCode);

            MemoriesResult fine = MemoriesResult.Combine(places, CiServerMemories.ParseMemories(MemoriesAnswer));
            Assert.IsTrue(fine.Ok);
            Assert.AreEqual(1 + 5, fine.Places.Count, "every place of both answers");
            Assert.AreEqual(412, fine.TotalPins);
            Assert.IsTrue(fine.Truncated);
            Assert.AreSame(places, MemoriesResult.Combine(places, null));
        }

        [Test]
        public void ARefusedTokenIsSeenInTheBody_NotOnlyInTheStatus()
        {
            Assert.IsTrue(CiServerMemories.SaysUnauthenticated(
                @"{""errors"":[{""message"":""Unauthorized"",""extensions"":{""code"":""UNAUTHENTICATED""}}],""data"":null}"));
            Assert.IsTrue(CiServerMemories.SaysUnauthenticated(
                @"{""errors"":[{""message"":""x""},{""message"":""Unauthorized"",""extensions"":{""code"":""UNAUTHENTICATED""}}]}"), "any error");
            Assert.IsFalse(CiServerMemories.SaysUnauthenticated(
                @"{""errors"":[{""message"":""no"",""extensions"":{""code"":""FORBIDDEN""}}],""data"":null}"), "outside the scope is not a bad token");
            Assert.IsFalse(CiServerMemories.SaysUnauthenticated(@"{""data"":{""places"":[]}}"));
            Assert.IsFalse(CiServerMemories.SaysUnauthenticated(null));
            Assert.IsFalse(CiServerMemories.SaysUnauthenticated("Unauthorized"));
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
            Assert.AreEqual("https://m.example/api/graphql", CiServerMemories.GatewayGraphqlUrl("https://m.example/"),
                "behind Memory's gateway, /graphql is the web app");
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
        public void DeduplicationChecksEveryNamesakeAndPreservesSourceOrder()
        {
            var places = new[]
            {
                At("near", "St. Mary's", PlaceSource.OpenStreetMap, 0, 620),
                At("first", "St Mary's", PlaceSource.Wikipedia, 0, 100),
                At("second", "ST MARYS", PlaceSource.Wikipedia, 0, 600),
                At("third", "St. Mary's", PlaceSource.Wikipedia, 0, 620),
                At("far", "St Marys", PlaceSource.OpenStreetMap, 0, 900),
                At("memory", "Museum", PlaceSource.Memory, 0, 100),
                At("custom", "St. Mary's", PlaceSource.Custom, 0, 910),
            };
            CollectionAssert.AreEqual(new[] { "memory", "first", "second", "third", "far" },
                PlaceSelection.Deduplicate(places).Select(p => p.Id));
        }

        [Test]
        public void ADiscardedPlaceReservesItsIdButCannotHideAnotherNearbyPlace()
        {
            var places = new[]
            {
                At("memory", "Market", PlaceSource.Memory, 0, 100),
                At("wiki", "Market", PlaceSource.Wikipedia, 0, 200),
                At("wiki", "Different place", PlaceSource.OpenStreetMap, 0, 900),
                At("osm", "Market", PlaceSource.OpenStreetMap, 0, 300),
            };
            CollectionAssert.AreEqual(new[] { "memory", "osm" }, PlaceSelection.Deduplicate(places).Select(p => p.Id));
        }

        [Test]
        public void ASelectedServiceSurvivesANamesakeMemoryAndKeepsItsOwnDetails()
        {
            var service = At("osm", "Pier", PlaceSource.OpenStreetMap, 0, 110);
            service.Amenity = "toilets";
            service.Wheelchair = "yes";
            var memory = At("memory", "Pier", PlaceSource.Memory, 0, 100);
            var places = new[] { service, memory, service };
            CollectionAssert.AreEqual(new[] { memory, service }, PlaceSelection.Deduplicate(places));
            var selected = PlaceSelection.Select(places, new GeoPoint(37.8047, -122.443),
                new SelectionOptions { PreferredId = service.Id, MaxLabels = 1 });
            Assert.AreSame(service, selected.Single().Place);
        }

        [Test]
        public void DenseSameSourceNamesRemainDistinct()
        {
            var places = Enumerable.Range(0, 14319)
                .Select(i => new Place("osm_" + i, "Building", PlaceSource.OpenStreetMap, PlaceCategories.Buildings,
                    51.506, -0.119)).ToList();
            CollectionAssert.AreEqual(places, PlaceSelection.Deduplicate(places));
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
        public void ALabelAddedAfterTheSelection_TakesTheLowestLevelItsNeighboursLeaveFree()
        {
            // Compass adds its selected place after Select when the filters hide it, and put it at level 0, on whatever
            // label was there (code review of #27). Cards 13° wide.
            var places = new List<Place>
            {
                At("a", "First", PlaceSource.Wikipedia, 0, 500, PlaceCategories.Wikipedia),
                At("b", "Second", PlaceSource.Wikipedia, 10, 600, PlaceCategories.Wikipedia),
                At("c", "Third", PlaceSource.Wikipedia, 40, 700, PlaceCategories.Wikipedia),
            };
            List<LabelledPlace> chosen = PlaceSelection.Select(places, new GeoPoint(37.8047, -122.443), new SelectionOptions { MinSeparationDeg = 13 });
            CollectionAssert.AreEqual(new[] { 0, 1, 0 }, chosen.Select(l => l.Stack));
            Assert.AreEqual(2, PlaceSelection.LowestFreeStack(chosen, 5, 13), "a and b both overlap it");
            Assert.AreEqual(1, PlaceSelection.LowestFreeStack(chosen, 30, 13), "only c does");
            Assert.AreEqual(1, PlaceSelection.LowestFreeStack(chosen, 352, 13), "a does, across north");
            Assert.AreEqual(0, PlaceSelection.LowestFreeStack(chosen, 200, 13), "none does");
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
