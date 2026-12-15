using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Net;
using Companion.Geo;
using Companion.Geo.History;
using Companion.Geo.Json;
using UnityEngine;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    /// <summary>
    /// A mock Companion Memory, in memory, as an <see cref="IHttpTransport"/> for <c>GeoWeb.TransportForTests</c>: nothing
    /// is sent anywhere. It answers Compass's GraphQL operations by name with synthetic history around public San
    /// Francisco landmarks, serves photos from <c>/static</c> as Memory does (signed links that last 300 s by
    /// <see cref="Clock"/>, refused with 403 when a request carries any credentials), and stands in for Wikipedia's page
    /// summary and Wikimedia's image server. It keeps every request it got (<see cref="Requests"/>) for tests to check.
    /// <para>GraphQL answers at <c>/graphql</c> (the API, as an address typed in reaches it) and at <c>/api/graphql</c> (behind
    /// Memory's gateway, the address the CI Portal lists). A read-only key (<see cref="AcceptedKey"/>) reads everything; a
    /// CI Portal token (<see cref="AcceptsToken"/>) reads as Memory's <c>history</c> scope does. In a Memory released before
    /// Companion-Memory #3757 (v2026.12.5 and earlier, the default here) that scope refuses <c>mapPins</c> and
    /// <c>eventTypes</c> with FORBIDDEN; with <see cref="PinsAndKindsInHistoryScope"/> it reads them, as later Memories do. A
    /// refused token gets UNAUTHENTICATED. Both come with HTTP 200, as Memory answers GraphQL.</para>
    /// </summary>
    public sealed class FakeMemoryServer : IHttpTransport
    {
        public const string Origin = "https://memory.example.org";
        public const string Key = "synthetic-read-key-7f3a";

        /// <summary>The landmarks the synthetic history happens at: public places only.</summary>
        public static readonly (string name, double lat, double lon)[] Landmarks =
        {
            ("Palace of Fine Arts", 37.8029, -122.4484),
            ("Marina Green", 37.8047, -122.4430),
            ("Fort Mason", 37.8065, -122.4318),
            ("Crissy Field", 37.8039, -122.4645),
            ("Exploratorium", 37.8016, -122.3975),
            ("Ferry Building", 37.7955, -122.3937),
        };

        public sealed class Request
        {
            public string Method;
            public string Url;
            public string Host;
            public string Path;
            public string Query;
            public Dictionary<string, string> Headers;
            public string Body;
            public string Operation;
            public JsonNode Variables;
            public DateTime AtUtc;

            public string Header(string name) =>
                Headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).FirstOrDefault();

            public override string ToString() => Method + " " + Host + Path + (Operation != null ? " " + Operation : string.Empty);
        }

        public readonly List<Request> Requests = new List<Request>();

        /// <summary>The server's clock: links are signed by it and expire 300 s later. Share it with the app's connection.</summary>
        public DateTime NowUtc = DateTime.UtcNow;
        public DateTime Clock() => NowUtc;

        /// <summary>The key it takes; any other gets UNAUTHENTICATED.</summary>
        public string AcceptedKey = Key;

        /// <summary>
        /// Which CI Portal access tokens it takes (null: none, as before a Portal sign-in). A token it takes reads with the
        /// history scope; one it does not gets UNAUTHENTICATED in a 200.
        /// </summary>
        public Func<string, bool> AcceptsToken;

        /// <summary>
        /// The history scope reads mapPins and eventTypes, as in a Memory with Companion-Memory #3757. False (the default): a
        /// Memory released before it, v2026.12.5 and earlier, which refuses both to a Portal token.
        /// </summary>
        public bool PinsAndKindsInHistoryScope;
        public string[] EventTypes = { "visited", "photo" };

        /// <summary>The operations an older Memory's history scope refuses a Portal token: mapPins and eventTypes.</summary>
        public static readonly HashSet<string> OutsideAnOlderHistoryScope = new HashSet<string> { "CompanionCompassPins", "CompanionCompassEventTypes" };

        private const string Unauthenticated = "{\"errors\":[{\"message\":\"Unauthorized\",\"extensions\":{\"code\":\"UNAUTHENTICATED\"}}],\"data\":null}";

        /// <summary>Today as the app has it: the days of the synthetic history count back from it.</summary>
        public DateTime Today = DateTime.Today;

        /// <summary>How many points the trail has before the server's cut to maxPoints.</summary>
        public int TrailPointsOnServer = 5000;

        /// <summary>Return a recent phone position for tests that exercise the paired source.</summary>
        public bool HasPhonePosition;

        /// <summary>Operations answered 503 with an error, as a Memory that is down.</summary>
        public readonly HashSet<string> Failing = new HashSet<string>();

        /// <summary>Operations whose answers wait for <see cref="Release"/>: a request still running.</summary>
        public readonly HashSet<string> Held = new HashSet<string>();

        /// <summary>Originals (<c>mediaUrl</c>) served as bytes no decoder reads; previews stay pictures.</summary>
        public bool OriginalsUndecodable;

        private TaskCompletionSource<bool> _gate = new TaskCompletionSource<bool>();

        /// <summary>Lets the held answers go.</summary>
        public void Release()
        {
            TaskCompletionSource<bool> gate = _gate;
            _gate = new TaskCompletionSource<bool>();
            gate.TrySetResult(true);
        }

        private readonly Dictionary<string, MemoryEventData> _events = new Dictionary<string, MemoryEventData>();
        private readonly Dictionary<string, DateTime> _signedAt = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, byte[]> _pictures = new Dictionary<string, byte[]>();
        private int _signatures;

        private sealed class MemoryEventData
        {
            public string Id;
            public string Title;
            public DateTime StartUtc;
            public DateTime EndUtc;
            public string EventType;
            public string Source;
            public string LocationName;
            public double Lat, Lon;
            public string PreviewKey;
            public string MediaKey;
            public string MediaType;
            public bool Ingest;
        }

        /// <summary>The synthetic days with events: (days before today, events that day, of which with a place).</summary>
        public static readonly (int daysAgo, int count, int located)[] Days = { (0, 6, 5), (1, 3, 3), (3, 40, 40), (6, 2, 0), (10, 4, 4) };

        public FakeMemoryServer()
        {
        }

        public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
        {
            var uri = new Uri(call.Url);
            var request = new Request
            {
                Method = call.Method,
                Url = call.Url,
                Host = uri.Host,
                Path = uri.AbsolutePath,
                Query = uri.Query,
                Headers = new Dictionary<string, string>(call.Headers),
                Body = call.Body != null ? Encoding.UTF8.GetString(call.Body) : null,
                AtUtc = NowUtc,
            };
            Requests.Add(request);
            HttpReply reply;
            try
            {
                reply = Answer(request, uri);
            }
            catch (Exception e)
            {
                reply = Json(500, "{\"errors\":[{\"message\":\"fake server: " + e.GetType().Name + "\"}]}");
                Debug.LogException(e);
            }
            if (request.Operation != null && Held.Contains(request.Operation)) return Later(reply, _gate.Task);
            return Task.FromResult(reply);
        }

        private static async Task<HttpReply> Later(HttpReply reply, Task gate)
        {
            await gate;
            return reply;
        }

        // ---- Routes -------------------------------------------------------------------------------------------------

        private HttpReply Answer(Request request, Uri uri)
        {
            if (uri.Host == "memory.example.org")
            {
                if ((request.Path == "/graphql" || request.Path == "/api/graphql") && request.Method == "POST") return Graphql(request);
                if (request.Path.StartsWith("/static/", StringComparison.Ordinal) && request.Method == "GET") return Static(request);
                return Json(404, "{\"message\":\"not found\"}");
            }
            if (uri.Host == "en.wikipedia.org" && request.Path.StartsWith("/api/rest_v1/page/summary/", StringComparison.Ordinal))
                return WikipediaSummary(Uri.UnescapeDataString(request.Path.Substring("/api/rest_v1/page/summary/".Length)));
            if (uri.Host == "upload.wikimedia.org") return Png(PictureFor(request.Path, 480, 320));
            return new HttpReply { Status = 0, Error = "fake server: no route to " + uri.Host };
        }

        private HttpReply Graphql(Request request)
        {
            JsonNode body = JsonText.Parse(request.Body ?? "{}");
            string query = body["query"].AsString() ?? string.Empty;
            Match name = Regex.Match(query, @"query\s+(\w+)");
            request.Operation = name.Success ? name.Groups[1].Value : null;
            request.Variables = body["variables"];
            string authorization = request.Header("Authorization");
            bool history = false;
            if (authorization != null && request.Header("x-api-key") == null && AcceptsToken != null)
            {
                string token = authorization.StartsWith("Bearer ", StringComparison.Ordinal) ? authorization.Substring(7) : null;
                if (token == null || !AcceptsToken(token)) return Json(200, Unauthenticated);
                history = true;
            }
            else if (authorization != null && request.Header("x-api-key") == null)
            {
                return Json(401, Unauthenticated);
            }
            else if (request.Header("x-api-key") != AcceptedKey)
            {
                return Json(401, Unauthenticated);
            }
            if (history && !PinsAndKindsInHistoryScope && OutsideAnOlderHistoryScope.Contains(request.Operation ?? string.Empty))
            {
                string field = request.Operation == "CompanionCompassPins" ? "Query.mapPins" : "Query.eventTypes";
                return Json(200, "{\"errors\":[{\"message\":\"This sign-in can only read history, places and photos, not " + field +
                                 "\",\"extensions\":{\"code\":\"FORBIDDEN\"}}],\"data\":null}");
            }
            if (request.Operation != null && Failing.Contains(request.Operation))
                return Json(503, "{\"errors\":[{\"message\":\"Service Unavailable (fake)\"}],\"data\":null}");
            JsonNode v = request.Variables;
            switch (request.Operation)
            {
                case "CompanionCompassActivityDays": return Json(200, ActivityDays(v));
                case "CompanionCompassEvents": return Json(200, "{\"data\":{" + Search(v["input"]) + "}}");
                case "CompanionCompassHereBefore": return Json(200, "{\"data\":{" + Search(v["input"]) + "," + PlacesNear(v) + "}}");
                case "CompanionCompassSearch": return Json(200, "{\"data\":{" + Search(v["input"]) + "}}");
                case "CompanionCompassEventTypes": return Json(200, "{\"data\":{\"eventTypes\":[" +
                    string.Join(",", EventTypes.Select(kind => JsonText.Quote(kind))) + "]}}");
                case "CompanionCompassEvent": return Json(200, EventById(v["id"].AsString()));
                case "CompanionCompassTrail": return Json(200, Trail(v["input"]));
                case "CompanionCompassRefreshMedia": return Json(200, Refresh(v["urls"]));
                case "CompanionCompassPlaces": return Json(200, "{\"data\":{" + PlacesNear(v) + "}}");
                case "CompanionCompassPins": return Json(200, Pins(v));
                case "CompanionCompassPinsSearch": return Json(200, "{\"data\":{" + Search(v["input"]) + "}}");
                case "CompanionCompassLatestPosition":
                    string point = HasPhonePosition
                        ? "{\"latitude\":37.8029,\"longitude\":-122.4484,\"endTime\":\"" + CiIso(NowUtc) + "\"}"
                        : "";
                    return Json(200, "{\"data\":{\"positionTrack\":{\"points\":[" + point + "]}}}");
                default: return Json(400, "{\"errors\":[{\"message\":\"unknown operation\",\"extensions\":{\"code\":\"BAD_REQUEST\"}}]}");
            }
        }

        /// <summary>Memory's /static route: a signed link, fetched with no credentials, within its 300 s.</summary>
        private HttpReply Static(Request request)
        {
            if (request.Header("Authorization") != null || request.Header("x-api-key") != null) return Json(403, "{\"message\":\"Forbidden\"}");
            string key = request.Path.Substring("/static".Length);
            string signature = Regex.Match(request.Query ?? string.Empty, @"sig=(\d+)").Groups[1].Value;
            if (!_signedAt.TryGetValue(key + "#" + signature, out DateTime signedAt)) return Json(403, "{\"message\":\"bad signature\"}");
            if ((NowUtc - signedAt).TotalSeconds > 300) return Json(403, "{\"message\":\"expired\"}");
            if (OriginalsUndecodable && _events.Values.Any(e => e.MediaKey == key))
                return new HttpReply { Status = 200, Body = Encoding.ASCII.GetBytes("not a picture any decoder reads") };
            return Png(PictureFor(key, 640, 480));
        }

        // ---- Answers ------------------------------------------------------------------------------------------------

        private string ActivityDays(JsonNode v)
        {
            MemoryHistory.TryParseDay(v["start"].AsString(), out DateTime start);
            MemoryHistory.TryParseDay(v["end"].AsString(), out DateTime end);
            var buckets = new List<string>();
            for (DateTime d = start; d <= end; d = d.AddDays(1))
            {
                int count = Days.Where(x => Today.AddDays(-x.daysAgo) == d).Select(x => x.count).FirstOrDefault();
                buckets.Add("{\"date\":\"" + MemoryHistory.Day(d) + "\",\"count\":" + count + "}");
            }
            return "{\"data\":{\"activityTimeline\":[" + string.Join(",", buckets) + "]}}";
        }

        private string Search(JsonNode input)
        {
            IEnumerable<MemoryEventData> events = AllEvents();
            DateTime? start = ParseIso(input["startTime"].AsString());
            DateTime? end = ParseIso(input["endTime"].AsString());
            if (start.HasValue) events = events.Where(e => e.EndUtc >= start.Value);
            if (end.HasValue) events = events.Where(e => e.StartUtc < end.Value);
            if (input["hasLocation"].AsBool()) events = events.Where(e => !double.IsNaN(e.Lat));
            if (input["eventTypes"].Kind == JsonKind.Array)
            {
                var kinds = new HashSet<string>(input["eventTypes"].Items.Select(k => k.AsString()));
                events = events.Where(e => kinds.Contains(e.EventType));
            }
            // Memory's "Where": an event at a place whose name holds one of `places` (ILIKE '%…%', so ignoring case; the
            // escapes are undone here) OR inside the box. Either alone narrows; the two together widen, as in Memory.
            List<string> names = input["places"].Kind == JsonKind.Array
                ? input["places"].Items.Select(p => Unescape(p.AsString() ?? string.Empty)).ToList()
                : new List<string>();
            JsonNode box = input["bbox"];
            bool boxed = box.Count == 4;
            if (names.Count > 0 || boxed)
                events = events.Where(e =>
                    names.Any(n => (e.LocationName ?? string.Empty).IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (boxed && e.Lon >= box[0].AsDouble() && e.Lat >= box[1].AsDouble() && e.Lon <= box[2].AsDouble() && e.Lat <= box[3].AsDouble()));
            events = input["sortOrder"].AsString() == "desc" ? events.OrderByDescending(e => e.StartUtc) : events.OrderBy(e => e.StartUtc);
            List<MemoryEventData> all = events.ToList();
            int offset = 0;
            string after = input["after"].AsString();
            if (after != null && after.StartsWith("offset-", StringComparison.Ordinal)) offset = int.Parse(after.Substring(7), CultureInfo.InvariantCulture);
            int first = input["first"].AsInt(MemoryHistory.PageSize);
            List<MemoryEventData> page = all.Skip(offset).Take(first).ToList();
            bool more = offset + page.Count < all.Count;
            string edges = string.Join(",", page.Select(e => "{\"cursor\":\"c\",\"node\":" + EventJson(e) + "}"));
            return "\"search\":{\"totalCount\":" + all.Count + ",\"pageInfo\":{\"endCursor\":" +
                   (page.Count > 0 ? JsonText.Quote("offset-" + (offset + page.Count)) : "null") + ",\"hasNextPage\":" + (more ? "true" : "false") +
                   "},\"edges\":[" + edges + "]}";
        }

        /// <summary>Compass's map pins: the memories in the box, time range and kinds asked, newest first.</summary>
        private string Pins(JsonNode v)
        {
            IEnumerable<MemoryEventData> events = AllEvents().Where(e => !double.IsNaN(e.Lat));
            JsonNode box = v["bbox"];
            if (box.Count == 4)
                events = events.Where(e => e.Lon >= box[0].AsDouble() && e.Lat >= box[1].AsDouble() && e.Lon <= box[2].AsDouble() && e.Lat <= box[3].AsDouble());
            DateTime? start = ParseIso(v["startTime"].AsString());
            DateTime? end = ParseIso(v["endTime"].AsString());
            if (start.HasValue) events = events.Where(e => e.StartUtc >= start.Value);
            if (end.HasValue) events = events.Where(e => e.StartUtc < end.Value);
            if (v["eventTypes"].Kind == JsonKind.Array)
            {
                var kinds = new HashSet<string>(v["eventTypes"].Items.Select(k => k.AsString()));
                events = events.Where(e => kinds.Contains(e.EventType));
            }
            List<MemoryEventData> pins = events.OrderByDescending(e => e.StartUtc).ToList();
            string pinsJson = string.Join(",", pins.Select(e =>
                "{\"id\":" + JsonText.Quote(e.Id) + ",\"title\":" + JsonText.Quote(e.Title) + ",\"latitude\":" + JsonText.Number(e.Lat) +
                ",\"longitude\":" + JsonText.Number(e.Lon) + ",\"startTime\":" + JsonText.Quote(CiIso(e.StartUtc)) + ",\"endTime\":" +
                JsonText.Quote(CiIso(e.EndUtc)) + ",\"eventType\":" + JsonText.Quote(e.EventType) + ",\"locationName\":" +
                JsonText.Quote(e.LocationName) + ",\"timeSource\":\"source\"}"));
            return "{\"data\":{\"memories\":{\"pins\":[" + pinsJson + "],\"totalCount\":" + pins.Count + ",\"truncated\":false}}}";
        }

        private static string PlacesNear(JsonNode v)
        {
            double lat = v["lat"].AsDouble(), lon = v["lon"].AsDouble();
            var near = Landmarks.Select(l => (l, d: Geodesy.HaversineDistanceM(lat, lon, l.lat, l.lon)))
                .Where(x => x.d <= v["radiusMeters"].AsDouble() + 400).OrderBy(x => x.d).Take(2)
                .Select(x => "{\"distanceMeters\":" + JsonText.Number(Math.Round(x.d)) + ",\"place\":{\"id\":\"place-" + x.l.name.Length + "\",\"name\":" +
                             JsonText.Quote(x.l.name) + ",\"latitude\":" + JsonText.Number(x.l.lat) + ",\"longitude\":" + JsonText.Number(x.l.lon) +
                             ",\"placeKind\":\"landmark\"}}");
            return "\"places\":[" + string.Join(",", near) + "]";
        }

        private string EventById(string id)
        {
            AllEvents();
            return _events.TryGetValue(id ?? string.Empty, out MemoryEventData e) ? "{\"data\":{\"event\":" + EventJson(e) + "}}" : "{\"data\":{\"event\":null}}";
        }

        /// <summary>
        /// Memory's positionTrack: the raw points while there are at most maxPoints, else one point per bucket of
        /// ceil(span / maxPoints) seconds on a grid of its own (from the Unix epoch here, not the window's start), so a window
        /// can touch maxPoints + 1 buckets. A page is the oldest <c>first</c> of them, and hasNextPage says more were left.
        /// The trail is dense: every bucket the window touches has points.
        /// </summary>
        private string Trail(JsonNode input)
        {
            DateTime start = ParseIso(input["startTime"].AsString()) ?? NowUtc.AddDays(-1);
            DateTime end = ParseIso(input["endTime"].AsString()) ?? NowUtc;
            int maxPoints = Math.Max(2, input["maxPoints"].AsInt(2000));
            int first = Math.Max(1, input["first"].AsInt(2000));
            double span = Math.Max(1, (end - start).TotalSeconds);
            var slots = new List<(DateTime at, double seconds)>();
            long bucket = 0;
            if (TrailPointsOnServer <= maxPoints)
            {
                double step = span / TrailPointsOnServer;
                for (int i = 0; i < TrailPointsOnServer; i++) slots.Add((start.AddSeconds(i * step), step));
            }
            else
            {
                bucket = (long)Math.Ceiling(span / maxPoints);
                long s0 = UnixSeconds(start), s1 = UnixSeconds(end);
                for (long b = s0 - ((s0 % bucket) + bucket) % bucket; b < s1; b += bucket)
                    slots.Add((UnixEpoch.AddSeconds(Math.Max(b, s0)), bucket));
            }
            List<(DateTime at, double seconds)> page = slots.Take(first).ToList();
            var points = new List<string>(page.Count);
            // A walk from the Palace of Fine Arts along the Marina to Fort Mason and back: about 2.5 km each way.
            foreach ((DateTime at, double seconds) in page)
            {
                double t = Math.Max(0, Math.Min(1, (at - start).TotalSeconds / span));
                double leg = t < 0.5 ? t * 2 : (1 - t) * 2;
                double lat = Lerp(Landmarks[0].lat, Landmarks[2].lat, leg) + 0.0004 * Math.Sin(leg * 12);
                double lon = Lerp(Landmarks[0].lon, Landmarks[2].lon, leg);
                points.Add("{\"latitude\":" + JsonText.Number(lat) + ",\"longitude\":" + JsonText.Number(lon) + ",\"startTime\":" +
                           JsonText.Quote(CiIso(at)) + ",\"endTime\":" + JsonText.Quote(CiIso(at.AddSeconds(seconds))) + "}");
            }
            return "{\"data\":{\"positionTrack\":{\"points\":[" + string.Join(",", points) + "],\"totalCount\":" + slots.Count +
                   ",\"hasNextPage\":" + (slots.Count > first ? "true" : "false") + ",\"bucketSeconds\":" + bucket + "}}}";
        }

        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static long UnixSeconds(DateTime utc) => (long)Math.Floor((utc.ToUniversalTime() - UnixEpoch).TotalSeconds);

        private string Refresh(JsonNode urls)
        {
            var fresh = new List<string>();
            foreach (JsonNode u in urls.Items)
            {
                string key = MediaLinks.StorageKey(u.AsString());
                fresh.Add(key != null && _pictures.ContainsKey(key) || key != null && key.StartsWith("/photos/", StringComparison.Ordinal)
                    ? JsonText.Quote(Sign(key))
                    : "null");
            }
            return "{\"data\":{\"refreshMediaUrls\":[" + string.Join(",", fresh) + "]}}";
        }

        private static HttpReply WikipediaSummary(string title)
        {
            string t = title.Replace('_', ' ');
            if (!Landmarks.Any(l => l.name == t))
                return Json(404, "{\"type\":\"https://mediawiki.org/wiki/HyperSwitch/errors/not_found\",\"title\":\"Not found.\",\"detail\":\"Page or revision not found.\"}");
            string path = t.Replace(' ', '_');
            return Json(200, "{\"type\":\"standard\",\"title\":" + JsonText.Quote(t) + ",\"extract\":" +
                             JsonText.Quote(t + " is a public landmark in San Francisco. (Synthetic text for tests.)") +
                             ",\"thumbnail\":{\"source\":\"https://upload.wikimedia.org/synthetic/" + path + ".png\",\"width\":480,\"height\":320}," +
                             "\"content_urls\":{\"desktop\":{\"page\":\"https://en.wikipedia.org/wiki/" + path + "\"}}}");
        }

        // ---- Synthetic history --------------------------------------------------------------------------------------

        private IEnumerable<MemoryEventData> AllEvents()
        {
            if (_events.Count > 0) return _events.Values;
            foreach (var (daysAgo, count, located) in Days)
            {
                DateTime day = Today.AddDays(-daysAgo);
                for (int i = 0; i < count; i++)
                {
                    var (name, lat, lon) = Landmarks[(i + daysAgo) % Landmarks.Length];
                    DateTime start = day.AddHours(8).AddMinutes(17 * i).ToUniversalTime();
                    bool hasPlace = i < located;
                    bool photo = i % 3 != 2;
                    var e = new MemoryEventData
                    {
                        Id = "ev-" + daysAgo + "-" + i,
                        Title = (photo ? "Photo at " : "Visit to ") + name,
                        StartUtc = start,
                        EndUtc = start.AddMinutes(photo ? 0 : 40),
                        EventType = photo ? "photo" : "visited",
                        Source = photo ? "synthetic-photos" : "synthetic-places",
                        LocationName = name,
                        // A few metres apart (at most about 15 m) so the day's pins do not sit on one point.
                        Lat = hasPlace ? lat + 0.00002 * (i % 8) : double.NaN,
                        Lon = hasPlace ? lon + 0.00002 * (i % 8) : double.NaN,
                        PreviewKey = photo ? "/photos/" + FileId(daysAgo, i, 1) : null,
                        MediaKey = photo ? "/photos/" + FileId(daysAgo, i, 2) : null,
                        MediaType = photo ? (i % 4 == 1 ? "image/heic" : "image/jpeg") : null,
                    };
                    _events[e.Id] = e;
                }
            }
            return _events.Values;
        }

        private string EventJson(MemoryEventData e)
        {
            var sb = new StringBuilder("{");
            sb.Append("\"id\":").Append(JsonText.Quote(e.Id));
            sb.Append(",\"title\":").Append(JsonText.Quote(e.Title));
            sb.Append(",\"startTime\":").Append(JsonText.Quote(CiIso(e.StartUtc)));
            sb.Append(",\"endTime\":").Append(JsonText.Quote(CiIso(e.EndUtc)));
            sb.Append(",\"eventType\":").Append(JsonText.Quote(e.EventType));
            sb.Append(",\"sourceSystem\":").Append(JsonText.Quote(e.Source));
            sb.Append(",\"locationName\":").Append(JsonText.Quote(e.LocationName));
            sb.Append(",\"locationCoordinates\":").Append(double.IsNaN(e.Lat)
                ? "null"
                : "{\"type\":\"Point\",\"coordinates\":[" + JsonText.Number(e.Lon) + "," + JsonText.Number(e.Lat) + "]}");
            sb.Append(",\"timeSource\":").Append(JsonText.Quote(e.Ingest ? "ingest" : "source"));
            sb.Append(",\"previewUrl\":").Append(e.PreviewKey != null ? JsonText.Quote(Sign(e.PreviewKey)) : "null");
            sb.Append(",\"mediaUrl\":").Append(e.MediaKey != null ? JsonText.Quote(Sign(e.MediaKey)) : "null");
            sb.Append(",\"mediaContentType\":").Append(e.MediaType != null ? JsonText.Quote(e.MediaType) : "null");
            sb.Append(",\"mediaWidth\":").Append(e.MediaKey != null ? "4032" : "null");
            sb.Append(",\"mediaHeight\":").Append(e.MediaKey != null ? "3024" : "null");
            return sb.Append('}').ToString();
        }

        /// <summary>A link to <paramref name="key"/> signed now: an object-store path with its signature, as Memory gives them.</summary>
        private string Sign(string key)
        {
            int signature = ++_signatures;
            _signedAt[key + "#" + signature.ToString(CultureInfo.InvariantCulture)] = NowUtc;
            return key + "?sig=" + signature.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>A synthetic photo: a sky, a low sun and a bay, tinted by the file's name, so each looks its own.</summary>
        private byte[] PictureFor(string key, int width, int height)
        {
            if (_pictures.TryGetValue(key, out byte[] png)) return png;
            int hash = key.Aggregate(17, (h, c) => h * 31 + c);
            float hue = Mathf.Abs(hash % 360) / 360f;
            Color sky = Color.HSVToRGB(hue, 0.35f, 0.95f), sea = Color.HSVToRGB((hue + 0.5f) % 1f, 0.55f, 0.55f), sun = new Color(1f, 0.93f, 0.7f);
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var pixels = new Color32[width * height];
            float sunX = width * (0.25f + 0.5f * Mathf.Abs(hash % 100) / 100f), sunY = height * 0.68f, sunR = height * 0.09f;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float v = y / (float)height;
                    Color c = v > 0.4f ? Color.Lerp(sky * 0.85f, sky, (v - 0.4f) / 0.6f) : Color.Lerp(sea * 0.7f, sea, v / 0.4f);
                    float dx = x - sunX, dy = y - sunY;
                    if (dx * dx + dy * dy < sunR * sunR) c = sun;
                    c.a = 1f;
                    pixels[y * width + x] = c;
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            png = texture.EncodeToPNG();
            UnityEngine.Object.Destroy(texture);
            _pictures[key] = png;
            return png;
        }

        // ---- Helpers ------------------------------------------------------------------------------------------------

        /// <summary>The GraphQL requests of an operation, in order.</summary>
        public List<Request> Operations(string name) => Requests.Where(r => r.Operation == name).ToList();

        /// <summary>The photo requests to /static, in order.</summary>
        public List<Request> StaticRequests() => Requests.Where(r => r.Host == "memory.example.org" && r.Path.StartsWith("/static/", StringComparison.Ordinal)).ToList();

        private static string FileId(int day, int i, int kind) =>
            string.Format(CultureInfo.InvariantCulture, "{0:x8}-{1:x4}-4{2:x3}-8000-{3:x12}", day * 1000 + i, kind, i, day * 7919 + i * 31 + kind);

        private static HttpReply Json(long status, string json) =>
            new HttpReply { Status = status, Text = json, Body = Encoding.UTF8.GetBytes(json) };

        private static HttpReply Png(byte[] png) => new HttpReply { Status = 200, Body = png };

        private static double Lerp(double a, double b, double t) => a + (b - a) * t;

        private static string CiIso(DateTime utc) => utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        private static DateTime? ParseIso(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime t)
                ? DateTime.SpecifyKind(t, DateTimeKind.Utc)
                : (DateTime?)null;
        }

        /// <summary>A <c>places</c> pattern as the text it stands for: <c>\%</c>, <c>\_</c> and <c>\\</c> undone.</summary>
        private static string Unescape(string pattern) => Regex.Replace(pattern, @"\\(.)", "$1");
    }
}
