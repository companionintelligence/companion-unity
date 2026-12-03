using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Companion.Geo.History;
using Companion.Geo.Json;
using Companion.Geo.Places;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    /// <summary>
    /// Compass's history requests to Companion Memory and its reading of the answers, on synthetic answers shaped as
    /// Memory's committed schema gives them (public landmarks only: San Francisco's Marina Green and the Palace of Fine
    /// Arts). The documents themselves are checked against the schema in <see cref="MemorySchemaTests"/>.
    /// </summary>
    public class MemoryHistoryTests
    {
        private const double PalaceLat = 37.8029, PalaceLon = -122.4484;
        private static readonly DateTime Issued = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

        // ---- Requests -------------------------------------------------------------------------------------------------

        [Test]
        public void TheDays_AreAskedAsLocalDates_ForEventsOnly()
        {
            JsonNode v = Variables(MemoryHistory.BuildActivityDaysRequest(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30)));
            Assert.AreEqual("2026-11-01", v["start"].AsString());
            Assert.AreEqual("2026-11-30", v["end"].AsString());
            Assert.AreEqual("event", v["filters"]["includeTypes"][0].AsString());
        }

        [Test]
        public void ADaysEvents_AreAskedWithAPlace_InTimeOrder_APageAtATime()
        {
            var start = new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc);
            JsonNode input = Variables(MemoryHistory.BuildDayEventsRequest(start, start.AddDays(1), null))["input"];
            Assert.IsTrue(input["hasLocation"].AsBool());
            Assert.AreEqual("event", input["includeTypes"][0].AsString());
            Assert.AreEqual("2026-11-29T08:00:00.000Z", input["startTime"].AsString());
            Assert.AreEqual("2026-11-30T08:00:00.000Z", input["endTime"].AsString());
            Assert.AreEqual("time", input["sortBy"].AsString());
            Assert.AreEqual("asc", input["sortOrder"].AsString());
            Assert.AreEqual(MemoryHistory.PageSize, input["first"].AsInt());
            Assert.IsTrue(input["after"].IsMissing, "no cursor on the first page");

            input = Variables(MemoryHistory.BuildDayEventsRequest(start, start.AddDays(1), "cursor-30", 500))["input"];
            Assert.AreEqual("cursor-30", input["after"].AsString());
            Assert.AreEqual(MemoryHistory.MaxPageSize, input["first"].AsInt(), "Memory takes at most 100 a page");
        }

        [Test]
        public void ATrailsPins_AreTheWindowsNewestEvents()
        {
            // Code review, 2026-12-02: the first page in time order pinned the oldest 30 of the last 30 days.
            var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            JsonNode input = Variables(MemoryHistory.BuildDayEventsRequest(start, start.AddDays(30), null, newestFirst: true))["input"];
            Assert.AreEqual("time", input["sortBy"].AsString());
            Assert.AreEqual("desc", input["sortOrder"].AsString(), "newest first");
            Assert.AreEqual(MemoryHistory.PageSize, input["first"].AsInt());
            Assert.IsTrue(input["hasLocation"].AsBool(), "pins need a place");
            Assert.AreEqual("2026-12-01T00:00:00.000Z", input["endTime"].AsString());
        }

        [Test]
        public void HereBefore_AsksABoxAroundThePoint_NewestFirst_AndThePlacesThere()
        {
            JsonNode v = Variables(MemoryHistory.BuildHereBeforeRequest(PalaceLat, PalaceLon));
            JsonNode box = v["input"]["bbox"];
            Assert.AreEqual(4, box.Count);
            double minLon = box[0].AsDouble(), minLat = box[1].AsDouble(), maxLon = box[2].AsDouble(), maxLat = box[3].AsDouble();
            Assert.Less(minLon, PalaceLon);
            Assert.Greater(maxLon, PalaceLon);
            Assert.Less(minLat, PalaceLat);
            Assert.Greater(maxLat, PalaceLat);
            Assert.AreEqual(MemoryHistory.HereBeforeRadiusM, Geodesy.HaversineDistanceM(PalaceLat, PalaceLon, maxLat, PalaceLon), 2, "about 200 m to its edge");
            Assert.AreEqual("desc", v["input"]["sortOrder"].AsString());
            Assert.IsTrue(v["input"]["hasLocation"].AsBool());
            Assert.AreEqual(MemoryHistory.HereBeforeRadiusM, v["radiusMeters"].AsDouble());
            Assert.AreEqual(PalaceLat, v["lat"].AsDouble(), 1e-9);
        }

        [Test]
        public void TheTrail_IsNeverAskedForMoreThan2000Points()
        {
            var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            JsonNode input = Variables(MemoryHistory.BuildTrailRequest(start, start.AddDays(30), 20000))["input"];
            Assert.AreEqual(2000, input["first"].AsInt(), "one page of 2,000 holds them all");
            Assert.AreEqual(1999, input["maxPoints"].AsInt(), "one bucket fewer than the page holds");
            Assert.AreEqual("2026-11-01T00:00:00.000Z", input["startTime"].AsString());
            StringAssert.DoesNotContain("position/range", MemoryHistory.TrailQuery);
        }

        [Test]
        public void TheTrailsBuckets_AlwaysFitOnItsPage_WhereverTheWindowStarts()
        {
            // Memory's positionTrack: buckets of ceil(span / maxPoints) seconds on a grid of their own, so a window can
            // touch maxPoints + 1 of them, and a page is the oldest `first`. Asked for maxPoints = first, the 30 days came
            // to 2,001 buckets (2,592,000 s / 2,000 is exactly 1,296 s) and the newest, now, was cut (code review, 2026-12-02).
            var windows = new[] { TimeSpan.FromHours(1), TimeSpan.FromHours(24), TimeSpan.FromDays(7), TimeSpan.FromDays(30), TimeSpan.FromHours(23) };
            var random = new Random(20261202);
            foreach (TimeSpan window in windows)
            {
                for (int i = 0; i < 200; i++)
                {
                    DateTime start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(random.Next(0, 86400 * 30));
                    JsonNode input = Variables(MemoryHistory.BuildTrailRequest(start, start + window))["input"];
                    int maxPoints = input["maxPoints"].AsInt(), first = input["first"].AsInt();
                    long span = (long)window.TotalSeconds, bucket = (span + maxPoints - 1) / maxPoints;
                    long s0 = (long)(start - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds, s1 = s0 + span;
                    long touched = (s1 - 1) / bucket - s0 / bucket + 1;
                    Assert.LessOrEqual(touched, first, window + " from " + start.ToString("o", CultureInfo.InvariantCulture));
                }
            }
            // The 30 days asked as before: 2,001 buckets from a start off the grid.
            var unaligned = new DateTime(2026, 11, 1, 0, 0, 7, DateTimeKind.Utc);
            long s = (long)(unaligned - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            Assert.AreEqual(2001, (s + 2592000 - 1) / 1296 - s / 1296 + 1, "the cut the old request made");
        }

        [Test]
        public void RefreshingLinks_SendsAtMost100()
        {
            List<string> links = Enumerable.Range(0, 150).Select(i => "/photos/k" + i + "?sig=x").ToList();
            JsonNode urls = Variables(MemoryHistory.BuildRefreshMediaRequest(links))["urls"];
            Assert.AreEqual(MemoryHistory.MaxRefreshLinks, urls.Count);
            Assert.AreEqual("/photos/k0?sig=x", urls[0].AsString());
        }

        [Test]
        public void ASearch_SendsTheWordsAsAPlaceName_WithNoQueryOrBox_WithinTheFilters()
        {
            var start = new DateTime(2026, 11, 22, 8, 0, 0, DateTimeKind.Utc);
            JsonNode input = Variables(MemoryHistory.BuildSearchRequest("pala", start, start.AddDays(7), new[] { "photo" }))["input"];
            Assert.AreEqual(1, input["places"].Count);
            Assert.AreEqual("pala", input["places"][0].AsString(), "Memory finds it anywhere in a place's name");
            Assert.IsTrue(input["query"].IsMissing && input["prefix"].IsMissing, "no query: it reads descriptions and photos too");
            Assert.IsTrue(input["bbox"].IsMissing && input["areas"].IsMissing, "no box: Memory takes an event by its name OR in a box");
            Assert.IsTrue(input["hasLocation"].AsBool());
            Assert.AreEqual("event", input["includeTypes"][0].AsString());
            Assert.AreEqual("time", input["sortBy"].AsString());
            Assert.AreEqual("desc", input["sortOrder"].AsString());
            Assert.AreEqual(MemoryHistory.MaxPageSize, input["first"].AsInt(0), "a whole page, of which those near enough are kept");
            Assert.AreEqual("2026-11-22T08:00:00.000Z", input["startTime"].AsString());
            Assert.AreEqual("photo", input["eventTypes"][0].AsString());

            input = Variables(MemoryHistory.BuildSearchRequest("pala"))["input"];
            Assert.IsTrue(input["startTime"].IsMissing && input["eventTypes"].IsMissing, "no time or kinds: no filter");
        }

        [Test]
        public void TheWordsSearched_StandForThemselves_NotForAnyText()
        {
            JsonNode places = Variables(MemoryHistory.BuildSearchRequest("  50%  off_now \\ "))["input"]["places"];
            Assert.AreEqual("50\\% off\\_now \\\\", places[0].AsString(), "%, _ and \\ escaped; runs of spaces made one");
        }

        [Test]
        public void ASearchByName_KeepsTheEventsWithinTheRadius_InMemorysOrder()
        {
            var events = new List<MemoryEvent>
            {
                At("far", PalaceLat + 0.02, PalaceLon), // about 2.2 km north
                At("here", PalaceLat, PalaceLon),
                new MemoryEvent("nowhere"),
                At("near", PalaceLat + 0.008, PalaceLon), // about 890 m north
            };
            var answer = new MemoryAnswer<EventPage>(new EventPage(events, "cursor-1", true, 40), "one source failed");

            MemoryAnswer<EventPage> kept = MemoryHistory.WithinRadius(answer, PalaceLat, PalaceLon, 1000, 20);
            Assert.AreEqual(new[] { "here", "near" }, kept.Value.Events.Select(e => e.Id).ToArray());
            Assert.AreEqual(2, kept.Value.TotalCount, "a count of those kept, not of the matches anywhere");
            Assert.IsFalse(kept.Value.HasNextPage, "Memory's cursor would skip what was dropped");
            Assert.IsNull(kept.Value.EndCursor);
            Assert.AreEqual("one source failed", kept.Error, "a partial answer stays partial");

            Assert.AreEqual(new[] { "here" }, MemoryHistory.WithinRadius(answer, PalaceLat, PalaceLon, 1000, 1).Value.Events.Select(e => e.Id).ToArray(),
                "at most first");
            MemoryAnswer<EventPage> failed = MemoryAnswer<EventPage>.Failed("Memory did not answer");
            Assert.AreSame(failed, MemoryHistory.WithinRadius(failed, PalaceLat, PalaceLon, 1000, 20));
        }

        private static MemoryEvent At(string id, double latDeg, double lonDeg) => new MemoryEvent(id) { LatitudeDeg = latDeg, LongitudeDeg = lonDeg };

        [Test]
        public void TheKindsOfEvent_ComeSorted_WithoutBlanksOrRepeats()
        {
            MemoryAnswer<List<string>> answer = MemoryHistory.ParseEventTypes("{\"data\":{\"eventTypes\":[\"visited\",\"photo\",\"\",\"photo\"]}}");
            Assert.AreEqual(new[] { "photo", "visited" }, answer.Value.ToArray());
        }

        [Test]
        public void TheMemoriesQuery_TakesATimeRangeAndKinds_AndItsPinsKnowTheirKind()
        {
            var start = new DateTime(2026, 11, 22, 8, 0, 0, DateTimeKind.Utc);
            JsonNode v = Variables(CiServerMemories.BuildPinsRequest(PalaceLat, PalaceLon, 5000, start, start.AddDays(1), new[] { "photo", "visited" }));
            Assert.AreEqual("2026-11-23T08:00:00.000Z", v["endTime"].AsString());
            Assert.AreEqual(2, v["eventTypes"].Count);
            v = Variables(CiServerMemories.BuildPinsRequest(PalaceLat, PalaceLon, 5000));
            Assert.IsTrue(v["endTime"].IsNull && v["eventTypes"].IsNull, "null: no filter");

            const string json = "{\"data\":{\"places\":[],\"memories\":{\"pins\":[{\"id\":\"e1\",\"title\":\"Lunch\",\"latitude\":37.8,\"longitude\":-122.4," +
                                "\"startTime\":\"2026-11-29T12:00:00.000Z\",\"eventType\":\"visited\",\"timeSource\":\"source\"}],\"totalCount\":1,\"truncated\":false}}}";
            Place pin = CiServerMemories.ParseMemories(json).Places.Single();
            Assert.AreEqual("visited", pin.Kind);
            Assert.AreEqual("visited", MemoryHistory.ParseEvents(EventsJson(), Issued).Value.Events[0].ToPlace(null).Kind);
        }

        // ---- Answers --------------------------------------------------------------------------------------------------

        [Test]
        public void Days_WithNoEvents_AreLeftOut_AndTheRestComeNewestFirst()
        {
            const string json = "{\"data\":{\"activityTimeline\":[{\"date\":\"2026-11-27\",\"count\":3},{\"date\":\"2026-11-28\",\"count\":0}," +
                                "{\"date\":\"2026-11-29\",\"count\":12},{\"date\":\"not a day\",\"count\":4}]}}";
            MemoryAnswer<List<ActivityDay>> answer = MemoryHistory.ParseActivityDays(json);
            Assert.IsTrue(answer.Ok);
            Assert.AreEqual(2, answer.Value.Count);
            Assert.AreEqual(new DateTime(2026, 11, 29), answer.Value[0].Date);
            Assert.AreEqual(12, answer.Value[0].Count);
            Assert.AreEqual(new DateTime(2026, 11, 27), answer.Value[1].Date);
        }

        [Test]
        public void Events_ReadTheirPointAsGeoJson_LongitudeFirst()
        {
            MemoryAnswer<EventPage> answer = MemoryHistory.ParseEvents(EventsJson(), Issued);
            Assert.IsTrue(answer.Ok, answer.Error);
            EventPage page = answer.Value;
            Assert.AreEqual(2, page.Events.Count, "the note (not an event) is skipped");
            MemoryEvent visit = page.Events[0];
            Assert.AreEqual("ev-1", visit.Id);
            Assert.AreEqual("Palace of Fine Arts", visit.DisplayName);
            Assert.AreEqual(PalaceLat, visit.LatitudeDeg.Value, 1e-9, "coordinates are [lon, lat]");
            Assert.AreEqual(PalaceLon, visit.LongitudeDeg.Value, 1e-9);
            Assert.AreEqual(new DateTime(2026, 11, 29, 17, 5, 0, DateTimeKind.Utc), visit.StartUtc);
            Assert.AreEqual("visited", visit.EventType);
            Assert.AreEqual("synthetic-photos", visit.SourceSystem);
            Assert.AreEqual("/photos/11111111-1111-4111-8111-111111111111?sig=a", visit.Preview.Value);
            Assert.AreEqual(Issued, visit.Preview.IssuedUtc);
            Assert.AreEqual(visit.Media, visit.ViewerLink, "a JPEG original is what the viewer shows");
            Assert.AreEqual("cursor-2", page.EndCursor);
            Assert.IsTrue(page.HasNextPage);
            Assert.AreEqual(31, page.TotalCount);

            MemoryEvent imported = page.Events[1];
            Assert.IsTrue(imported.TimeUnknown, "'ingest' is no date");
            Assert.IsNull(imported.StartUtc);
            Assert.IsFalse(imported.HasLocation, "a point off the globe is no location");
            Assert.AreEqual(imported.Preview, imported.ViewerLink, "a HEIC is shown by its JPEG preview");
            Assert.IsNull(imported.ToPlace("https://memory.example.org"), "no pin without a place");
        }

        [Test]
        public void AnEventsPin_HasTheIdMapPinsGivesIt_SoTheyMerge()
        {
            MemoryEvent visit = MemoryHistory.ParseEvents(EventsJson(), Issued).Value.Events[0];
            Place pin = visit.ToPlace("https://memory.example.org");
            Assert.AreEqual("ciserver_event_ev-1", pin.Id);
            Assert.AreEqual(PlaceSource.Memory, pin.Source);
            Assert.AreEqual("https://memory.example.org/events/ev-1", pin.Url);
        }

        [Test]
        public void HereBefore_ReadsEventsAndThePlacesNearestFirst()
        {
            string json = "{\"data\":{" + SearchJson() + ",\"places\":[" +
                          "{\"distanceMeters\":150,\"place\":{\"id\":\"p2\",\"name\":\"Marina Green\",\"latitude\":37.8047,\"longitude\":-122.443,\"placeKind\":\"park\"}}," +
                          "{\"distanceMeters\":20,\"place\":{\"id\":\"p1\",\"name\":\"Palace of Fine Arts\",\"latitude\":37.8029,\"longitude\":-122.4484,\"placeKind\":\"landmark\"}}]}}";
            MemoryAnswer<HereBefore> answer = MemoryHistory.ParseHereBefore(json, Issued);
            Assert.IsTrue(answer.Ok, answer.Error);
            Assert.AreEqual(2, answer.Value.Events.Events.Count);
            Assert.AreEqual(new[] { "Palace of Fine Arts", "Marina Green" }, answer.Value.Places.Select(p => p.Name).ToArray());
            Assert.AreEqual(20, answer.Value.Places[0].DistanceM);
        }

        [Test]
        public void TheTrail_ComesOldestFirst_AndSaysWhenItWasCut()
        {
            const string json = "{\"data\":{\"positionTrack\":{\"points\":[" +
                                "{\"latitude\":37.8047,\"longitude\":-122.443,\"startTime\":\"2026-11-29T18:00:00.000Z\",\"endTime\":\"2026-11-29T18:05:00.000Z\"}," +
                                "{\"latitude\":37.8029,\"longitude\":-122.4484,\"startTime\":\"2026-11-29T17:00:00.000Z\",\"endTime\":\"2026-11-29T17:05:00.000Z\"}," +
                                "{\"latitude\":95,\"longitude\":0,\"startTime\":\"2026-11-29T17:30:00.000Z\",\"endTime\":\"2026-11-29T17:31:00.000Z\"}]," +
                                "\"totalCount\":4100,\"hasNextPage\":true,\"bucketSeconds\":60}}}";
            MemoryAnswer<Trail> answer = MemoryHistory.ParseTrail(json);
            Assert.IsTrue(answer.Ok);
            Trail trail = answer.Value;
            Assert.AreEqual(2, trail.Points.Count, "the point off the globe is dropped");
            Assert.Less(trail.Points[0].StartUtc, trail.Points[1].StartUtc);
            Assert.IsTrue(trail.Truncated);
            Assert.AreEqual(60, trail.BucketSeconds);
            Assert.AreEqual(4100, trail.TotalCount);
        }

        [Test]
        public void ARefusedKey_IsUnauthenticated_AndAPartialAnswerKeepsItsData()
        {
            const string refused = "{\"errors\":[{\"message\":\"Unauthorized\",\"extensions\":{\"code\":\"UNAUTHENTICATED\"}}],\"data\":null}";
            MemoryAnswer<EventPage> answer = MemoryHistory.ParseEvents(refused, Issued);
            Assert.IsFalse(answer.Ok);
            Assert.IsFalse(answer.HasValue);
            Assert.IsTrue(answer.IsUnauthenticated);

            string partial = "{\"data\":{" + SearchJson() + "},\"errors\":[{\"message\":\"one source failed\"}]}";
            answer = MemoryHistory.ParseEvents(partial, Issued);
            Assert.IsFalse(answer.Ok);
            Assert.IsTrue(answer.HasValue, "the events that came are shown");
            Assert.AreEqual(2, answer.Value.Events.Count);
            Assert.AreEqual("one source failed", answer.Error);

            Assert.IsFalse(MemoryHistory.ParseEvents("<html>", Issued).Ok, "not JSON");
            Assert.IsFalse(MemoryHistory.ParseEvent("{\"data\":{\"event\":null}}", Issued).HasValue, "no such event");
        }

        [Test]
        public void RefreshedLinks_ComeInOrder_WithNullForAFileThatIsGone()
        {
            MemoryAnswer<List<string>> answer = MemoryHistory.ParseRefreshedLinks("{\"data\":{\"refreshMediaUrls\":[\"/photos/a?sig=new\",null]}}");
            Assert.AreEqual(new[] { "/photos/a?sig=new", null }, answer.Value.ToArray());
        }

        // ---- Media links ------------------------------------------------------------------------------------------------

        [Test]
        public void AMediaLink_IsFetchedFromTheServersOriginUnderStatic_NeverUnderApi()
        {
            const string link = "/photos/11111111-1111-4111-8111-111111111111?X-Amz-Signature=abc";
            Assert.AreEqual("https://memory.example.org/static/photos/11111111-1111-4111-8111-111111111111?X-Amz-Signature=abc",
                MediaLinks.Resolve("https://memory.example.org/api", link));
            Assert.AreEqual("https://memory.example.org:8443/static/photos/k?s=1", MediaLinks.Resolve("https://memory.example.org:8443", "/static/photos/k?s=1"),
                "a link that already names /static gets no second one");
            Assert.AreEqual("https://cdn.example.org/photos/k?s=1", MediaLinks.Resolve("https://memory.example.org", "https://cdn.example.org/photos/k?s=1"));
            Assert.IsNull(MediaLinks.Resolve("https://memory.example.org", "data:image/png;base64,AAAA"));
            Assert.IsNull(MediaLinks.Resolve(null, link), "no server, no address");
        }

        [Test]
        public void AMediaLinksKey_IsTheSameForEverySignatureOfTheFile()
        {
            string a = MediaLinks.StorageKey("/photos/k1?sig=first");
            Assert.AreEqual("/photos/k1", a);
            Assert.AreEqual(a, MediaLinks.StorageKey("/static/photos/k1?sig=second"));
            Assert.AreEqual(a, MediaLinks.StorageKey("https://memory.example.org/static/photos/k1?sig=third"));
            var link = new MediaLink("/photos/k1?sig=first", Issued);
            link.Resigned("/photos/k1?sig=fourth", Issued.AddMinutes(6));
            Assert.AreEqual(a, link.Key);
            Assert.AreEqual("/photos/k1?sig=fourth", link.Value);
        }

        [Test]
        public void ALink_IsReSigned_OnceItIsNearlyFiveMinutesOld()
        {
            Assert.IsFalse(MediaLinks.NeedsResign(Issued, Issued.AddMinutes(1)));
            Assert.IsFalse(MediaLinks.NeedsResign(Issued, Issued.AddSeconds(269)));
            Assert.IsTrue(MediaLinks.NeedsResign(Issued, Issued.AddSeconds(270)), "30 s before the server's 300 s run out");
            Assert.IsTrue(MediaLinks.NeedsResign(Issued, Issued.AddMinutes(6)));
            Assert.AreEqual(300, MediaLinks.Lifetime.TotalSeconds);
        }

        [Test]
        public void HeicAndVideos_AreShownByTheirPreview()
        {
            Assert.IsTrue(MediaLinks.NeedsJpegPreview("image/heic"));
            Assert.IsTrue(MediaLinks.NeedsJpegPreview("image/HEIF; q=1"));
            Assert.IsFalse(MediaLinks.NeedsJpegPreview("image/jpeg"));
            Assert.IsTrue(MediaLinks.IsVideo("video/mp4"));
            var video = new MemoryEvent("v") { Media = new MediaLink("/v/1", Issued), MediaContentType = "video/mp4" };
            Assert.IsNull(video.ViewerLink, "no preview: nothing the app can show");
            video.Preview = new MediaLink("/v/1-poster", Issued);
            Assert.AreEqual(video.Preview, video.ViewerLink);
            Assert.IsTrue(video.IsVideo);
        }

        [Test]
        public void AnOriginalTooBigToDecodeHere_IsShownByItsPreview()
        {
            // A 50 MP phone photo decodes to 200 MB on the main thread (code review, 2026-12-02).
            var photo = new MemoryEvent("p")
            {
                Media = new MediaLink("/photos/original", Issued),
                Preview = new MediaLink("/photos/preview", Issued),
                MediaContentType = "image/jpeg",
                MediaWidth = 8160,
                MediaHeight = 6120,
            };
            Assert.IsTrue(photo.OriginalTooBig);
            Assert.AreEqual(photo.Preview, photo.ViewerLink);
            photo.MediaWidth = 4032;
            photo.MediaHeight = 3024;
            Assert.IsFalse(photo.OriginalTooBig, "a phone's usual 12 MP is shown as it is");
            Assert.AreEqual(photo.Media, photo.ViewerLink);
            photo.MediaWidth = 6000;
            photo.MediaHeight = 4000;
            Assert.AreEqual(photo.Media, photo.ViewerLink, "24 MP, the most decoded");
            photo.MediaWidth = photo.MediaHeight = 0;
            Assert.AreEqual(photo.Media, photo.ViewerLink, "a size Memory does not give is no reason to refuse");
            photo.MediaWidth = 12000;
            photo.MediaHeight = 9000;
            photo.Preview = null;
            Assert.IsNull(photo.ViewerLink, "too big and no preview: nothing the app can show");
            Assert.IsFalse(photo.HasPicture);
            Assert.IsTrue(MediaLinks.TooBigToDecode(6001, 4000));
            Assert.IsFalse(MediaLinks.TooBigToDecode(-1, 99999999));
        }

        // ---- Wikipedia's summary ----------------------------------------------------------------------------------------

        [Test]
        public void AnArticlesSummary_IsAskedByItsTitle()
        {
            Assert.AreEqual("https://en.wikipedia.org/api/rest_v1/page/summary/Palace_of_Fine_Arts",
                WikipediaSummary.BuildUrl("Palace of Fine Arts"));
            Assert.AreEqual("https://de.wikipedia.org/api/rest_v1/page/summary/AC%2FDC", WikipediaSummary.BuildUrl("AC/DC", "de"));
            Assert.AreEqual("https://en.wikipedia.org/api/rest_v1/page/summary/Caf%C3%A9", WikipediaSummary.BuildUrl("Café", "not a language!"));
        }

        [Test]
        public void ASummary_GivesTheExtract_TheLeadImage_AndTheArticle()
        {
            const string json = "{\"type\":\"standard\",\"title\":\"Palace of Fine Arts\",\"extract\":\"A monumental structure in the Marina District.\"," +
                                "\"thumbnail\":{\"source\":\"https://upload.wikimedia.org/wikipedia/commons/thumb/x/xx/Palace.jpg/320px-Palace.jpg\",\"width\":320,\"height\":213}," +
                                "\"content_urls\":{\"desktop\":{\"page\":\"https://en.wikipedia.org/wiki/Palace_of_Fine_Arts\"}}}";
            WikiSummary summary = WikipediaSummary.Parse(json, out string error);
            Assert.IsNull(error);
            Assert.AreEqual("Palace of Fine Arts", summary.Title);
            Assert.AreEqual(320, summary.ThumbnailWidth);
            StringAssert.StartsWith("https://upload.wikimedia.org/", summary.ThumbnailUrl);
            Assert.AreEqual("en.wikipedia.org/wiki/Palace_of_Fine_Arts", summary.ShortPageUrl);
            Assert.AreEqual("Wikipedia, CC BY-SA", WikiSummary.Attribution);

            Assert.IsNull(WikipediaSummary.Parse("{\"type\":\"https://mediawiki.org/wiki/HyperSwitch/errors/not_found\",\"title\":\"Not found.\"}", out error));
            StringAssert.Contains("no summary", error);
            WikiSummary plain = WikipediaSummary.Parse("{\"type\":\"standard\",\"title\":\"X\",\"thumbnail\":{\"source\":\"http://insecure.example/x.jpg\"}}", out _);
            Assert.IsNull(plain.ThumbnailUrl, "only https images");
        }

        // ---- Helpers ------------------------------------------------------------------------------------------------------

        private static JsonNode Variables(string body) => JsonText.Parse(body)["variables"];

        /// <summary>A search answer: a visit at the Palace of Fine Arts, an imported photo with no date or place, and a note.</summary>
        private static string SearchJson() =>
            "\"search\":{\"totalCount\":31,\"pageInfo\":{\"endCursor\":\"cursor-2\",\"hasNextPage\":true},\"edges\":[" +
            "{\"node\":{\"id\":\"ev-1\",\"title\":\"Palace of Fine Arts\",\"startTime\":\"2026-11-29T17:05:00.000Z\",\"endTime\":\"2026-11-29T18:20:00.000Z\"," +
            "\"eventType\":\"visited\",\"sourceSystem\":\"synthetic-photos\",\"locationName\":\"Palace Drive\"," +
            "\"locationCoordinates\":{\"type\":\"Point\",\"coordinates\":[" + PalaceLon.ToString("R", CultureInfo.InvariantCulture) + "," +
            PalaceLat.ToString("R", CultureInfo.InvariantCulture) + "]},\"timeSource\":\"source\"," +
            "\"previewUrl\":\"/photos/11111111-1111-4111-8111-111111111111?sig=a\",\"mediaUrl\":\"/photos/22222222-2222-4222-8222-222222222222?sig=b\"," +
            "\"mediaContentType\":\"image/jpeg\",\"mediaWidth\":4032,\"mediaHeight\":3024}}," +
            "{\"node\":{\"id\":\"ev-2\",\"title\":\"Imported photo\",\"startTime\":\"2026-11-30T09:00:00.000Z\",\"timeSource\":\"ingest\"," +
            "\"locationCoordinates\":{\"type\":\"Point\",\"coordinates\":[0,95]},\"previewUrl\":\"/photos/p3?sig=c\",\"mediaUrl\":\"/photos/p4?sig=d\"," +
            "\"mediaContentType\":\"image/heic\"}}," +
            "{\"node\":{}}]}";

        private static string EventsJson() => "{\"data\":{" + SearchJson() + "}}";
    }
}
