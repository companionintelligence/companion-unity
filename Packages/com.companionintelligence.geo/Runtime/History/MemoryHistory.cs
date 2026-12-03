using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Companion.Geo.Json;
using Companion.Geo.Places;

namespace Companion.Geo.History
{
    /// <summary>
    /// The user's history in Companion Memory over GraphQL: days with activity, a day's events with a location, events
    /// near a point, one event, the position trail over a window, and fresh signatures for media links. The requests and
    /// the parsing; the app sends them (<c>MemoryConnection</c>).
    /// <para>The documents are built against Memory's committed schema (<c>schema.graphql</c> on CI-Memory's main), since
    /// introspection is off in production; a pinned slice of it in Tests/Fixtures~/memory-schema checks every field they
    /// select, and that each stays under Memory's limits (<see cref="MaxComplexity"/> fields, <see cref="MaxDepth"/>
    /// levels). Never <c>/position/range</c>, which has no limit: the trail comes from <c>positionTrack</c>.</para>
    /// </summary>
    public static class MemoryHistory
    {
        /// <summary>Memory's GraphQL limits: one point per field selected, and nesting.</summary>
        public const int MaxComplexity = 150;
        public const int MaxDepth = 12;

        /// <summary>The days the History page lists, back from today.</summary>
        public const int HistoryDays = 30;

        /// <summary>A page of a day's events (Memory's default page; it allows 100).</summary>
        public const int PageSize = 30;
        public const int MaxPageSize = 100;

        /// <summary>The most trail points drawn: the server merges points into time buckets to stay under it.</summary>
        public const int MaxTrailPoints = 2000;

        /// <summary>"Here, before" looks this far around the user.</summary>
        public const double HereBeforeRadiusM = 200;
        public const int HereBeforePlaces = 10;

        /// <summary>The most links one <c>refreshMediaUrls</c> call takes (Memory's FileResolver).</summary>
        public const int MaxRefreshLinks = 100;

        /// <summary>The event's fields every document selects (EventType).</summary>
        public const string EventFields =
            "id title startTime endTime eventType sourceSystem locationName locationCoordinates timeSource " +
            "previewUrl mediaUrl mediaContentType mediaWidth mediaHeight";

        public const string ActivityDaysQuery = @"
  query CompanionCompassActivityDays($start: String!, $end: String!, $filters: ActivityTimelineFiltersInput) {
    activityTimeline(start: $start, end: $end, filters: $filters) { date count }
  }
";

        public const string EventsQuery = @"
  query CompanionCompassEvents($input: SearchInput!) {
    search(input: $input) {
      totalCount
      pageInfo { endCursor hasNextPage }
      edges { node { ... on EventType { " + EventFields + @" } } }
    }
  }
";

        public const string HereBeforeQuery = @"
  query CompanionCompassHereBefore($input: SearchInput!, $lat: Float!, $lon: Float!, $radiusMeters: Float!, $placeLimit: Int!) {
    search(input: $input) {
      totalCount
      pageInfo { endCursor hasNextPage }
      edges { node { ... on EventType { " + EventFields + @" } } }
    }
    places: placesNear(latitude: $lat, longitude: $lon, radiusMeters: $radiusMeters, limit: $placeLimit) {
      distanceMeters
      place { id name latitude longitude placeKind }
    }
  }
";

        public const string SearchQuery = @"
  query CompanionCompassSearch($input: SearchInput!) {
    search(input: $input) {
      totalCount
      pageInfo { endCursor hasNextPage }
      edges { node { ... on EventType { " + EventFields + @" } } }
    }
  }
";

        public const string EventTypesQuery = @"
  query CompanionCompassEventTypes {
    eventTypes
  }
";

        public const string EventQuery = @"
  query CompanionCompassEvent($id: ID!) {
    event(id: $id) { " + EventFields + @" }
  }
";

        public const string TrailQuery = @"
  query CompanionCompassTrail($input: PositionTrackInput) {
    positionTrack(input: $input) {
      points { latitude longitude startTime endTime }
      totalCount
      hasNextPage
      bucketSeconds
    }
  }
";

        public const string RefreshMediaQuery = @"
  query CompanionCompassRefreshMedia($urls: [String!]!) {
    refreshMediaUrls(urls: $urls)
  }
";

        /// <summary>Every document here, by operation name (the schema test reads them).</summary>
        public static IReadOnlyDictionary<string, string> Documents => new Dictionary<string, string>
        {
            { "CompanionCompassActivityDays", ActivityDaysQuery },
            { "CompanionCompassEvents", EventsQuery },
            { "CompanionCompassHereBefore", HereBeforeQuery },
            { "CompanionCompassSearch", SearchQuery },
            { "CompanionCompassEventTypes", EventTypesQuery },
            { "CompanionCompassEvent", EventQuery },
            { "CompanionCompassTrail", TrailQuery },
            { "CompanionCompassRefreshMedia", RefreshMediaQuery },
        };

        // ---- Requests ------------------------------------------------------------------------------------------------

        /// <summary>
        /// Days with events from <paramref name="firstDay"/> to <paramref name="lastDay"/>, inclusive (yyyy-MM-dd). The
        /// timeline counts events of every kind (it has no location filter), so a day may have none with a location.
        /// </summary>
        public static string BuildActivityDaysRequest(DateTime firstDay, DateTime lastDay)
        {
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(ActivityDaysQuery));
            sb.Append(",\"variables\":{");
            sb.Append("\"start\":").Append(JsonText.Quote(Day(firstDay)));
            sb.Append(",\"end\":").Append(JsonText.Quote(Day(lastDay)));
            sb.Append(",\"filters\":{\"includeTypes\":[\"event\"]}");
            sb.Append("}}");
            return sb.ToString();
        }

        /// <summary>
        /// Events with a location between two instants, in time order, a page at a time (<paramref name="after"/> is the
        /// last page's end cursor, or null for the first). <paramref name="newestFirst"/> turns the order round, so the
        /// first page is the newest events (a trail's pins) rather than the oldest.
        /// </summary>
        public static string BuildDayEventsRequest(DateTime startUtc, DateTime endUtc, string after, int first = PageSize, bool newestFirst = false)
        {
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(EventsQuery));
            sb.Append(",\"variables\":{\"input\":{");
            sb.Append("\"includeTypes\":[\"event\"],\"hasLocation\":true");
            sb.Append(",\"startTime\":").Append(JsonText.Quote(CiServerMemories.IsoUtc(startUtc)));
            sb.Append(",\"endTime\":").Append(JsonText.Quote(CiServerMemories.IsoUtc(endUtc)));
            sb.Append(",\"sortBy\":\"time\",\"sortOrder\":").Append(newestFirst ? "\"desc\"" : "\"asc\"");
            sb.Append(",\"first\":").Append(ClampPage(first).ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(after)) sb.Append(",\"after\":").Append(JsonText.Quote(after));
            sb.Append("}}}");
            return sb.ToString();
        }

        /// <summary>Events within <paramref name="radiusM"/> of a point, newest first, and the places the user knows there.</summary>
        public static string BuildHereBeforeRequest(double latDeg, double lonDeg, double radiusM = HereBeforeRadiusM, int first = PageSize,
            int placeLimit = HereBeforePlaces)
        {
            GeoBox box = Geodesy.BoundingBox(latDeg, lonDeg, radiusM);
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(HereBeforeQuery));
            sb.Append(",\"variables\":{\"input\":{");
            sb.Append("\"includeTypes\":[\"event\"],\"hasLocation\":true");
            sb.Append(",\"bbox\":").Append(CiServerMemories.BoxJson(box));
            sb.Append(",\"sortBy\":\"time\",\"sortOrder\":\"desc\"");
            sb.Append(",\"first\":").Append(ClampPage(first).ToString(CultureInfo.InvariantCulture));
            sb.Append("}");
            sb.Append(",\"lat\":").Append(JsonText.Number(latDeg));
            sb.Append(",\"lon\":").Append(JsonText.Number(lonDeg));
            sb.Append(",\"radiusMeters\":").Append(JsonText.Number(radiusM));
            sb.Append(",\"placeLimit\":").Append(Math.Max(1, Math.Min(200, placeLimit)).ToString(CultureInfo.InvariantCulture));
            sb.Append("}}");
            return sb.ToString();
        }

        /// <summary>
        /// Events at a place whose name holds <paramref name="words"/> ("pala" finds the Palace of Fine Arts), newest first,
        /// within a time range and kinds when given.
        /// <para>The words go to Memory as <c>places</c>, which matches place names only. They never go as <c>query</c>,
        /// which also reads descriptions and photos, so Memory refuses it to a CI Portal sign-in (its <c>history</c>
        /// scope). No box goes with them either: Memory takes an event by its place's name OR inside a box, so a box would
        /// bring every event in it. The caller keeps the events near enough (<see cref="WithinRadius"/>), which is why a
        /// whole page is asked for.</para>
        /// </summary>
        public static string BuildSearchRequest(string words, DateTime? startUtc = null, DateTime? endUtc = null, IEnumerable<string> eventTypes = null,
            int first = MaxPageSize)
        {
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(SearchQuery));
            sb.Append(",\"variables\":{\"input\":{");
            sb.Append("\"places\":[").Append(JsonText.Quote(PlaceNamePattern(words))).Append(']');
            sb.Append(",\"includeTypes\":[\"event\"],\"hasLocation\":true");
            if (startUtc.HasValue) sb.Append(",\"startTime\":").Append(JsonText.Quote(CiServerMemories.IsoUtc(startUtc.Value)));
            if (endUtc.HasValue) sb.Append(",\"endTime\":").Append(JsonText.Quote(CiServerMemories.IsoUtc(endUtc.Value)));
            if (eventTypes != null) sb.Append(",\"eventTypes\":").Append(CiServerMemories.StringList(eventTypes));
            sb.Append(",\"sortBy\":\"time\",\"sortOrder\":\"desc\"");
            sb.Append(",\"first\":").Append(ClampPage(first).ToString(CultureInfo.InvariantCulture));
            sb.Append("}}}");
            return sb.ToString();
        }

        /// <summary>
        /// The words as <c>places</c> matches them. Memory looks for a pattern anywhere in a place's name, ignoring case
        /// (<c>ILIKE '%…%'</c>), where a <c>%</c> or <c>_</c> matches any text: those and the backslash are escaped so that
        /// they stand for themselves. Runs of spaces become one, as names are written.
        /// </summary>
        private static string PlaceNamePattern(string words)
        {
            string text = string.Join(" ", (words ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == '\\' || c == '%' || c == '_') sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// The events of a search's answer within <paramref name="radiusM"/> of a point, at most <paramref name="first"/>,
        /// in Memory's order. A search by place name sends no box (<see cref="BuildSearchRequest"/>), so its radius is
        /// applied here. The page it makes is the last one: Memory's cursor would skip what this drops, and its count was of
        /// the matches anywhere. An answer with no page comes back as it is.
        /// </summary>
        public static MemoryAnswer<EventPage> WithinRadius(MemoryAnswer<EventPage> answer, double latDeg, double lonDeg, double radiusM,
            int first)
        {
            if (answer?.Value == null) return answer;
            int most = ClampPage(first);
            var kept = new List<MemoryEvent>();
            foreach (MemoryEvent e in answer.Value.Events)
            {
                if (kept.Count == most) break;
                if (e.HasLocation && Geodesy.HaversineDistanceM(latDeg, lonDeg, e.LatitudeDeg.Value, e.LongitudeDeg.Value) <= radiusM) kept.Add(e);
            }
            return new MemoryAnswer<EventPage>(new EventPage(kept, null, false, kept.Count), answer.Error, answer.ErrorCode);
        }

        public static string BuildEventTypesRequest() => "{\"query\":" + JsonText.Quote(EventTypesQuery) + "}";

        /// <summary>The user's kinds of event, sorted, without blanks.</summary>
        public static MemoryAnswer<List<string>> ParseEventTypes(string json)
        {
            if (!TryRoot(json, out JsonNode root, out MemoryAnswer<List<string>> failed)) return failed;
            var kinds = new List<string>();
            foreach (JsonNode k in root["data"]["eventTypes"].Items)
            {
                string kind = CiServerMemories.NonEmpty(k.AsString());
                if (kind != null && !kinds.Contains(kind)) kinds.Add(kind);
            }
            kinds.Sort(StringComparer.Ordinal);
            return Partial(root, kinds);
        }

        public static string BuildEventRequest(string id) =>
            "{\"query\":" + JsonText.Quote(EventQuery) + ",\"variables\":{\"id\":" + JsonText.Quote(id ?? string.Empty) + "}}";

        /// <summary>
        /// The trail between two instants, at most <paramref name="maxPoints"/> points (capped at
        /// <see cref="MaxTrailPoints"/>), all on one page. The server merges points into time buckets to stay under its
        /// <c>maxPoints</c>: each the window's length over <c>maxPoints</c>, rounded up to a second, and lined up with its
        /// own clock rather than with the window, so a window can touch one bucket more than <c>maxPoints</c>. It is asked
        /// for one fewer than the page holds; asked for as many, the 30 days' window came to 2,001 buckets and its newest,
        /// where the user is now, was cut off the page (Memory's positionTrack, code review, 2026-12-02).
        /// </summary>
        public static string BuildTrailRequest(DateTime startUtc, DateTime endUtc, int maxPoints = MaxTrailPoints)
        {
            int points = Math.Max(2, Math.Min(MaxTrailPoints, maxPoints));
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(TrailQuery));
            sb.Append(",\"variables\":{\"input\":{");
            sb.Append("\"startTime\":").Append(JsonText.Quote(CiServerMemories.IsoUtc(startUtc)));
            sb.Append(",\"endTime\":").Append(JsonText.Quote(CiServerMemories.IsoUtc(endUtc)));
            sb.Append(",\"maxPoints\":").Append((points - 1).ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"first\":").Append(points.ToString(CultureInfo.InvariantCulture));
            sb.Append("}}}");
            return sb.ToString();
        }

        /// <summary>Fresh signatures for up to <see cref="MaxRefreshLinks"/> links, in order.</summary>
        public static string BuildRefreshMediaRequest(IReadOnlyList<string> links)
        {
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(RefreshMediaQuery));
            sb.Append(",\"variables\":{\"urls\":[");
            int n = links == null ? 0 : Math.Min(MaxRefreshLinks, links.Count);
            for (int i = 0; i < n; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(JsonText.Quote(links[i] ?? string.Empty));
            }
            sb.Append("]}}");
            return sb.ToString();
        }

        // ---- Answers -------------------------------------------------------------------------------------------------

        public static MemoryAnswer<List<ActivityDay>> ParseActivityDays(string json)
        {
            if (!TryRoot(json, out JsonNode root, out MemoryAnswer<List<ActivityDay>> failed)) return failed;
            var days = new List<ActivityDay>();
            foreach (JsonNode bucket in root["data"]["activityTimeline"].Items)
            {
                if (!TryParseDay(bucket["date"].AsString(), out DateTime day)) continue;
                int count = bucket["count"].AsInt(0);
                if (count > 0) days.Add(new ActivityDay(day, count));
            }
            days.Sort((a, b) => b.Date.CompareTo(a.Date));
            return Partial(root, days);
        }

        /// <summary>A page of events from a <c>search</c> answer (non-events in it are skipped).</summary>
        public static MemoryAnswer<EventPage> ParseEvents(string json, DateTime issuedUtc)
        {
            if (!TryRoot(json, out JsonNode root, out MemoryAnswer<EventPage> failed)) return failed;
            return Partial(root, ReadPage(root["data"]["search"], issuedUtc));
        }

        public static MemoryAnswer<HereBefore> ParseHereBefore(string json, DateTime issuedUtc)
        {
            if (!TryRoot(json, out JsonNode root, out MemoryAnswer<HereBefore> failed)) return failed;
            JsonNode data = root["data"];
            var places = new List<NearPlace>();
            foreach (JsonNode item in data["places"].Items)
            {
                JsonNode p = item["place"];
                string id = p["id"].AsIdString();
                double lat = p["latitude"].AsDouble();
                double lon = p["longitude"].AsDouble();
                if (id == null || !IsLatLon(lat, lon)) continue;
                places.Add(new NearPlace(id, CiServerMemories.NonEmpty(p["name"].AsString()) ?? "Unnamed place", lat, lon,
                    CiServerMemories.NonEmpty(p["placeKind"].AsString()), item["distanceMeters"].AsDouble(double.NaN)));
            }
            places.Sort((a, b) => a.DistanceM.CompareTo(b.DistanceM));
            return Partial(root, new HereBefore(ReadPage(data["search"], issuedUtc), places));
        }

        /// <summary>One event, or an error; a missing event (another user's, or deleted) is an error too.</summary>
        public static MemoryAnswer<MemoryEvent> ParseEvent(string json, DateTime issuedUtc)
        {
            if (!TryRoot(json, out JsonNode root, out MemoryAnswer<MemoryEvent> failed)) return failed;
            MemoryEvent e = ReadEvent(root["data"]["event"], issuedUtc);
            if (e == null) return MemoryAnswer<MemoryEvent>.Failed("Memory has no such event");
            return Partial(root, e);
        }

        public static MemoryAnswer<Trail> ParseTrail(string json)
        {
            if (!TryRoot(json, out JsonNode root, out MemoryAnswer<Trail> failed)) return failed;
            JsonNode track = root["data"]["positionTrack"];
            var points = new List<TrailPoint>();
            foreach (JsonNode p in track["points"].Items)
            {
                double lat = p["latitude"].AsDouble();
                double lon = p["longitude"].AsDouble();
                DateTime? start = CiServerMemories.ParseIso(p["startTime"].AsString());
                DateTime? end = CiServerMemories.ParseIso(p["endTime"].AsString()) ?? start;
                if (!IsLatLon(lat, lon) || !start.HasValue) continue;
                points.Add(new TrailPoint(lat, lon, start.Value, end.Value));
            }
            points.Sort((a, b) => a.StartUtc.CompareTo(b.StartUtc));
            return Partial(root, new Trail(points, track["hasNextPage"].AsBool(false), track["totalCount"].AsInt(points.Count),
                track["bucketSeconds"].AsInt(0)));
        }

        /// <summary>The fresh links, in the order asked; null where Memory no longer has the file for this user.</summary>
        public static MemoryAnswer<List<string>> ParseRefreshedLinks(string json)
        {
            if (!TryRoot(json, out JsonNode root, out MemoryAnswer<List<string>> failed)) return failed;
            var links = new List<string>();
            foreach (JsonNode link in root["data"]["refreshMediaUrls"].Items) links.Add(CiServerMemories.NonEmpty(link.AsString()));
            return Partial(root, links);
        }

        /// <summary>
        /// The latitude and longitude of a GeoJSON Point (<c>{"type":"Point","coordinates":[lon, lat]}</c>), as Memory
        /// stores <c>locationCoordinates</c>. False for anything else, or for a point off the globe.
        /// </summary>
        public static bool TryReadPoint(JsonNode geometry, out double latDeg, out double lonDeg)
        {
            latDeg = double.NaN;
            lonDeg = double.NaN;
            if (geometry == null || geometry.IsNull) return false;
            string type = geometry["type"].AsString();
            if (type != null && !string.Equals(type, "Point", StringComparison.OrdinalIgnoreCase)) return false;
            JsonNode c = geometry["coordinates"];
            if (c.Count < 2) return false;
            double lon = c[0].AsDouble();
            double lat = c[1].AsDouble();
            if (!IsLatLon(lat, lon)) return false;
            latDeg = lat;
            lonDeg = lon;
            return true;
        }

        // ---- Helpers ---------------------------------------------------------------------------------------------------

        /// <summary>yyyy-MM-dd, as activityTimeline takes and gives days.</summary>
        public static string Day(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public static bool TryParseDay(string text, out DateTime day) =>
            DateTime.TryParseExact(text ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

        private static EventPage ReadPage(JsonNode search, DateTime issuedUtc)
        {
            var events = new List<MemoryEvent>();
            foreach (JsonNode edge in search["edges"].Items)
            {
                MemoryEvent e = ReadEvent(edge["node"], issuedUtc);
                if (e != null) events.Add(e);
            }
            JsonNode pageInfo = search["pageInfo"];
            return new EventPage(events, CiServerMemories.NonEmpty(pageInfo["endCursor"].AsString()), pageInfo["hasNextPage"].AsBool(false),
                search["totalCount"].AsInt(events.Count));
        }

        /// <summary>An EventType node; null when it is not one (search returns many kinds) or has no id.</summary>
        private static MemoryEvent ReadEvent(JsonNode node, DateTime issuedUtc)
        {
            if (node == null || node.IsNull) return null;
            string id = node["id"].AsIdString();
            // Only an event selects startTime here: other kinds in a search answer come back as empty objects.
            if (id == null || node["startTime"].IsMissing) return null;
            bool unknown = node["timeSource"].AsString() == "ingest";
            var e = new MemoryEvent(id)
            {
                Title = CiServerMemories.NonEmpty(node["title"].AsString()),
                TimeUnknown = unknown,
                StartUtc = unknown ? null : CiServerMemories.ParseIso(node["startTime"].AsString()),
                EndUtc = unknown ? null : CiServerMemories.ParseIso(node["endTime"].AsString()),
                EventType = CiServerMemories.NonEmpty(node["eventType"].AsString()),
                SourceSystem = CiServerMemories.NonEmpty(node["sourceSystem"].AsString()),
                LocationName = CiServerMemories.NonEmpty(node["locationName"].AsString()),
                MediaContentType = CiServerMemories.NonEmpty(node["mediaContentType"].AsString()),
                MediaWidth = node["mediaWidth"].AsInt(0),
                MediaHeight = node["mediaHeight"].AsInt(0),
            };
            if (TryReadPoint(node["locationCoordinates"], out double lat, out double lon))
            {
                e.LatitudeDeg = lat;
                e.LongitudeDeg = lon;
            }
            string preview = CiServerMemories.NonEmpty(node["previewUrl"].AsString());
            string media = CiServerMemories.NonEmpty(node["mediaUrl"].AsString());
            if (preview != null) e.Preview = new MediaLink(preview, issuedUtc);
            if (media != null) e.Media = new MediaLink(media, issuedUtc);
            return e;
        }

        private static bool TryRoot<T>(string json, out JsonNode root, out MemoryAnswer<T> failed)
        {
            failed = null;
            if (!JsonText.TryParse(json ?? string.Empty, out root, out string parseError))
            {
                failed = MemoryAnswer<T>.Failed("Memory's answer was not JSON: " + parseError);
                return false;
            }
            if (CiServerMemories.TryReadErrors(root, out string message, out string code) && root["data"].IsNull)
            {
                failed = MemoryAnswer<T>.Failed(message, code);
                return false;
            }
            return true;
        }

        /// <summary>The value, with the errors of a partial answer (data and errors both) kept beside it.</summary>
        private static MemoryAnswer<T> Partial<T>(JsonNode root, T value)
        {
            CiServerMemories.TryReadErrors(root, out string message, out string code);
            return new MemoryAnswer<T>(value, message, code);
        }

        private static int ClampPage(int first) => Math.Max(1, Math.Min(MaxPageSize, first));

        private static bool IsLatLon(double lat, double lon) =>
            !double.IsNaN(lat) && !double.IsNaN(lon) && lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180;
    }
}
