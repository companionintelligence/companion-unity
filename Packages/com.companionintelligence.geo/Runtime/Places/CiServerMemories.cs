using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Companion.Geo.History;
using Companion.Geo.Json;

namespace Companion.Geo.Places
{
    /// <summary>What a CI-Server memories query answered.</summary>
    public sealed class MemoriesResult
    {
        public MemoriesResult(List<Place> places, int totalPins, bool truncated, string error, string errorCode)
        {
            Places = places ?? new List<Place>();
            TotalPins = totalPins;
            Truncated = truncated;
            Error = error;
            ErrorCode = errorCode;
        }

        public List<Place> Places { get; }

        /// <summary>How many pins the server has in the box; more than were sent when <see cref="Truncated"/>.</summary>
        public int TotalPins { get; }

        /// <summary>The pins were cut at the limit: say so rather than pass a partial answer off as complete.</summary>
        public bool Truncated { get; }

        public string Error { get; }

        /// <summary>CI-Server's machine-readable code (UNAUTHENTICATED, FORBIDDEN, BAD_REQUEST), when it gave one.</summary>
        public string ErrorCode { get; }

        public bool Ok => Error == null;

        /// <summary>The token expired or the key is wrong: sign in again rather than show an empty world.</summary>
        public bool IsUnauthenticated => ErrorCode == "UNAUTHENTICATED";

        /// <summary>
        /// Memory refused the document as outside what these credentials may read (FORBIDDEN), such as <c>mapPins</c> under a
        /// read-only CI Portal sign-in's <c>history</c> scope. Another document may still be allowed.
        /// </summary>
        public bool IsForbidden => ErrorCode == "FORBIDDEN";

        /// <summary>
        /// The answers to the places document and a pins document as one: every place either found, the pins' count, and
        /// the error of whichever failed (both, when both did and differ).
        /// </summary>
        public static MemoriesResult Combine(MemoriesResult places, MemoriesResult pins)
        {
            if (places == null) return pins;
            if (pins == null) return places;
            var all = new List<Place>(places.Places);
            all.AddRange(pins.Places);
            string error = places.Error == null ? pins.Error
                : pins.Error == null || pins.Error == places.Error ? places.Error
                : places.Error + "; " + pins.Error;
            return new MemoriesResult(all, pins.TotalPins, pins.Truncated, error, places.ErrorCode ?? pins.ErrorCode);
        }
    }

    /// <summary>
    /// The user's own memories from CI-Server (Companion Memory) over GraphQL: places they know and memories with a
    /// location, around a point. The fields are those of Compass's CompanionCompassMemories (src/api/queries.ts), checked
    /// against a pinned slice of Memory's schema; the mapping is Compass's ciserverMapper.ts. Unity asks for the places
    /// and the pins in separate documents (<see cref="PlacesQuery"/>, <see cref="PinsQuery"/>): Memory checks a whole
    /// document against what the credentials may read, and a read-only CI Portal sign-in (the <c>history</c> scope) may
    /// read <c>placesNear</c> but not <c>mapPins</c>, so one document lost the places with the pins. Where <c>mapPins</c> is
    /// refused, the same memories come from <c>search</c> (<see cref="PinsSearchQuery"/>), which that scope allows.
    /// <para>The app sends the requests: GraphQL at <c>{server}/graphql</c> for an address typed in (the API itself), or
    /// <c>{address}/api/graphql</c> for one the CI Portal lists (Memory's gateway, <see cref="GatewayGraphqlUrl"/>), with an
    /// API key in <c>x-api-key</c> or a token as <c>Authorization: Bearer</c>.</para>
    /// </summary>
    public static class CiServerMemories
    {
        /// <summary>placesNear clamps its limit to 1-200; mapPins to 1-20,000 (newest first).</summary>
        public const int PlaceLimit = 100;
        public const int PinLimit = 300;

        /// <summary>The most pins one <see cref="PinsSearchQuery"/> answer holds: a page of Memory's search, which allows 100.</summary>
        public const int PinSearchLimit = 100;

        /// <summary>A memory link opens Companion Memory's map this far around the memory, metres.</summary>
        public const double MemoryLinkRadiusM = 300;

        /// <summary>
        /// The places the user knows around a point (<c>placesNear</c>), alone: a refusal of the pins never takes them down.
        /// </summary>
        public const string PlacesQuery = @"
  query CompanionCompassPlaces($lat: Float!, $lon: Float!, $radiusMeters: Float!, $placeLimit: Int!) {
    places: placesNear(latitude: $lat, longitude: $lon, radiusMeters: $radiusMeters, limit: $placeLimit) {
      distanceMeters
      place { id name latitude longitude placeKind }
    }
  }
";

        /// <summary>
        /// The user's memories with a location in a box (<c>mapPins</c>, newest first), within a time range and of the given
        /// kinds for the Filters page (null for none). Outside a read-only Portal sign-in's scope: see <see cref="PinsSearchQuery"/>.
        /// </summary>
        public const string PinsQuery = @"
  query CompanionCompassPins($bbox: [Float!]!, $startTime: String, $endTime: String, $eventTypes: [String!], $pinLimit: Int!) {
    memories: mapPins(input: { bbox: $bbox, hasLocation: true, startTime: $startTime, endTime: $endTime, eventTypes: $eventTypes }, limit: $pinLimit) {
      pins { id title latitude longitude startTime endTime eventType locationName timeSource }
      totalCount
      truncated
    }
  }
";

        /// <summary>
        /// The same memories through <c>search</c>: events with a location in the box, newest first, one page of at most
        /// <see cref="PinSearchLimit"/>. Every field is in Memory's <c>history</c> scope (search with <c>hasLocation: true</c>),
        /// so a read-only Portal sign-in gets the pins where <c>mapPins</c> is refused.
        /// </summary>
        public const string PinsSearchQuery = @"
  query CompanionCompassPinsSearch($input: SearchInput!) {
    search(input: $input) {
      totalCount
      pageInfo { hasNextPage }
      edges { node { ... on EventType { id title startTime endTime eventType locationName locationCoordinates timeSource } } }
    }
  }
";

        /// <summary>The cheapest authenticated round trip: a success means the URL and credentials are good.</summary>
        public const string ConnectionProbeQuery = "{ __typename }";

        /// <summary>
        /// The newest points of the user's own position trail (<c>positionTrack</c>, scoped by the server to the signed-in
        /// user). A headset without GPS uses the newest one as its position when the user's phone has recorded it lately.
        /// Only fields of Compass's pinned schema slice are selected (PositionTrackInput, PositionPointType).
        /// </summary>
        public const string LatestPositionQuery = @"
  query CompanionCompassLatestPosition($startTime: String, $maxPoints: Int) {
    positionTrack(input: { startTime: $startTime, maxPoints: $maxPoints }) {
      points { latitude longitude startTime endTime fixCount }
    }
  }
";

        public const string CsrfPath = "/authenticate/csrf";
        public const string LoginPath = "/authenticate";

        /// <summary>
        /// The server's address as the user typed it, trimmed, with no trailing slash and no "/graphql". Returns null when
        /// it is not an absolute http(s) address.
        /// </summary>
        public static string NormalizeServerUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            string s = url.Trim();
            if (!s.Contains("://")) s = "https://" + s;
            if (!Uri.TryCreate(s, UriKind.Absolute, out Uri uri)) return null;
            if (uri.Scheme != "https" && uri.Scheme != "http") return null;
            string text = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            if (text.EndsWith("/graphql", StringComparison.OrdinalIgnoreCase)) text = text.Substring(0, text.Length - "/graphql".Length);
            return text.TrimEnd('/');
        }

        /// <summary>Where GraphQL answers on an address typed in: the API itself, <c>{server}/graphql</c>.</summary>
        public const string GraphqlPath = "/graphql";

        /// <summary>
        /// Where GraphQL answers behind Memory's gateway, the address the CI Portal lists for a Memory: the gateway sends
        /// <c>/api/graphql</c> to the API and <c>/graphql</c> to the web app.
        /// </summary>
        public const string GatewayGraphqlPath = "/api/graphql";

        public static string GraphqlUrl(string serverUrl) => serverUrl.TrimEnd('/') + GraphqlPath;

        /// <summary><c>{address}/api/graphql</c>: GraphQL behind Memory's gateway (<see cref="GatewayGraphqlPath"/>).</summary>
        public static string GatewayGraphqlUrl(string gatewayUrl) => gatewayUrl.TrimEnd('/') + GatewayGraphqlPath;

        /// <summary>The POST body for the places around a point (a circle).</summary>
        public static string BuildPlacesRequest(double latDeg, double lonDeg, double radiusM, int placeLimit = PlaceLimit)
        {
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(PlacesQuery));
            sb.Append(",\"variables\":{");
            sb.Append("\"lat\":").Append(JsonText.Number(latDeg));
            sb.Append(",\"lon\":").Append(JsonText.Number(lonDeg));
            sb.Append(",\"radiusMeters\":").Append(JsonText.Number(radiusM));
            sb.Append(",\"placeLimit\":").Append(Math.Max(1, Math.Min(200, placeLimit)).ToString(CultureInfo.InvariantCulture));
            sb.Append("}}");
            return sb.ToString();
        }

        /// <summary>The POST body for the memories in the circle's box (<c>mapPins</c>), in a time range and of kinds when given.</summary>
        public static string BuildPinsRequest(double latDeg, double lonDeg, double radiusM, DateTime? startTimeUtc = null, DateTime? endTimeUtc = null,
            IEnumerable<string> eventTypes = null, int pinLimit = PinLimit)
        {
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(PinsQuery));
            sb.Append(",\"variables\":{");
            sb.Append("\"bbox\":").Append(BoxJson(Geodesy.BoundingBox(latDeg, lonDeg, radiusM)));
            sb.Append(",\"startTime\":").Append(startTimeUtc.HasValue ? JsonText.Quote(IsoUtc(startTimeUtc.Value)) : "null");
            sb.Append(",\"endTime\":").Append(endTimeUtc.HasValue ? JsonText.Quote(IsoUtc(endTimeUtc.Value)) : "null");
            sb.Append(",\"eventTypes\":").Append(StringList(eventTypes));
            sb.Append(",\"pinLimit\":").Append(Math.Max(1, Math.Min(20000, pinLimit)).ToString(CultureInfo.InvariantCulture));
            sb.Append("}}");
            return sb.ToString();
        }

        /// <summary>
        /// The POST body for the same memories through <c>search</c> (<see cref="PinsSearchQuery"/>): events with a location
        /// in the circle's box, newest first, at most <paramref name="first"/> (1-100), in a time range and of kinds when given.
        /// </summary>
        public static string BuildPinsSearchRequest(double latDeg, double lonDeg, double radiusM, DateTime? startTimeUtc = null,
            DateTime? endTimeUtc = null, IEnumerable<string> eventTypes = null, int first = PinSearchLimit)
        {
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(PinsSearchQuery));
            sb.Append(",\"variables\":{\"input\":{");
            // hasLocation is what Memory's history scope requires of a search; it also keeps the answer to events.
            sb.Append("\"includeTypes\":[\"event\"],\"hasLocation\":true");
            sb.Append(",\"bbox\":").Append(BoxJson(Geodesy.BoundingBox(latDeg, lonDeg, radiusM)));
            if (startTimeUtc.HasValue) sb.Append(",\"startTime\":").Append(JsonText.Quote(IsoUtc(startTimeUtc.Value)));
            if (endTimeUtc.HasValue) sb.Append(",\"endTime\":").Append(JsonText.Quote(IsoUtc(endTimeUtc.Value)));
            if (eventTypes != null) sb.Append(",\"eventTypes\":").Append(StringList(eventTypes));
            sb.Append(",\"sortBy\":\"time\",\"sortOrder\":\"desc\"");
            sb.Append(",\"first\":").Append(Math.Max(1, Math.Min(PinSearchLimit, first)).ToString(CultureInfo.InvariantCulture));
            sb.Append("}}}");
            return sb.ToString();
        }

        /// <summary><c>[minLon, minLat, maxLon, maxLat]</c>, as mapPins and search take a box.</summary>
        internal static string BoxJson(GeoBox box) =>
            "[" + JsonText.Number(box.MinLon) + "," + JsonText.Number(box.MinLat) + "," + JsonText.Number(box.MaxLon) + "," +
            JsonText.Number(box.MaxLat) + "]";

        public static string BuildLatestPositionRequest(DateTime sinceUtc, int maxPoints = 50)
        {
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(LatestPositionQuery));
            sb.Append(",\"variables\":{\"startTime\":").Append(JsonText.Quote(IsoUtc(sinceUtc)));
            sb.Append(",\"maxPoints\":").Append(Math.Max(1, maxPoints).ToString(CultureInfo.InvariantCulture)).Append("}}");
            return sb.ToString();
        }

        public static string BuildProbeRequest() => "{\"query\":" + JsonText.Quote(ConnectionProbeQuery) + "}";

        /// <summary>The sign-in body for POST /authenticate (after GET /authenticate/csrf, sent as X-CSRF-Token).</summary>
        public static string BuildLoginBody(string username, string password) =>
            "{\"username\":" + JsonText.Quote(username ?? "") + ",\"password\":" + JsonText.Quote(password ?? "") + "}";

        public static bool TryParseCsrfToken(string json, out string token) => TryReadString(json, "csrfToken", out token);

        public static bool TryParseAccessToken(string json, out string token) => TryReadString(json, "accessToken", out token);

        /// <summary>Places and memories from a memories answer (Compass's mapMemoriesToPOIs).</summary>
        public static MemoriesResult ParseMemories(string json, string serverUrl = "")
        {
            if (!JsonText.TryParse(json ?? "", out JsonNode root, out string parseError))
                return new MemoriesResult(null, 0, false, "CI-Server's answer was not JSON: " + parseError, null);
            if (TryReadErrors(root, out string message, out string code) && root["data"].IsNull)
                return new MemoriesResult(null, 0, false, message, code);

            JsonNode data = root["data"];
            var places = new List<Place>();
            string server = string.IsNullOrEmpty(serverUrl) ? null : serverUrl.TrimEnd('/');

            foreach (JsonNode item in data["places"].Items)
            {
                JsonNode p = item["place"];
                string id = p["id"].AsIdString();
                double lat = p["latitude"].AsDouble();
                double lon = p["longitude"].AsDouble();
                if (id == null || double.IsNaN(lat) || double.IsNaN(lon)) continue;
                string kind = p["placeKind"].AsString();
                places.Add(new Place("ciserver_place_" + id, NonEmpty(p["name"].AsString()) ?? "Unnamed place", PlaceSource.Memory,
                    PlaceCategories.Memories, lat, lon)
                {
                    Description = NonEmpty(kind) ?? "Place",
                    Url = server == null ? null : RecordHref(server, "places", id),
                    SecondaryUrl = server == null ? null : MemoryHref(server, lat, lon),
                });
            }

            JsonNode memories = data["memories"];
            foreach (JsonNode pin in memories["pins"].Items)
            {
                Place memory = PinPlace(pin, pin["latitude"].AsDouble(), pin["longitude"].AsDouble(), server);
                if (memory != null) places.Add(memory);
            }

            TryReadErrors(root, out string partial, out string partialCode);
            return new MemoriesResult(places, memories["totalCount"].AsInt(0), memories["truncated"].AsBool(false), partial, partialCode);
        }

        /// <summary>
        /// The memories from a <see cref="PinsSearchQuery"/> answer, as the same places a mapPins answer gives: events whose
        /// <c>locationCoordinates</c> is a GeoJSON point. <see cref="MemoriesResult.Truncated"/> when the search has more pages.
        /// </summary>
        public static MemoriesResult ParsePinsSearch(string json, string serverUrl = "")
        {
            if (!JsonText.TryParse(json ?? "", out JsonNode root, out string parseError))
                return new MemoriesResult(null, 0, false, "CI-Server's answer was not JSON: " + parseError, null);
            if (TryReadErrors(root, out string message, out string code) && root["data"].IsNull)
                return new MemoriesResult(null, 0, false, message, code);

            JsonNode search = root["data"]["search"];
            var places = new List<Place>();
            string server = string.IsNullOrEmpty(serverUrl) ? null : serverUrl.TrimEnd('/');
            foreach (JsonNode edge in search["edges"].Items)
            {
                JsonNode node = edge["node"];
                if (!MemoryHistory.TryReadPoint(node["locationCoordinates"], out double lat, out double lon)) continue;
                Place memory = PinPlace(node, lat, lon, server);
                if (memory != null) places.Add(memory);
            }

            TryReadErrors(root, out string partial, out string partialCode);
            int total = Math.Max(search["totalCount"].AsInt(places.Count), places.Count);
            bool more = search["pageInfo"]["hasNextPage"].AsBool(false) || total > places.Count;
            return new MemoriesResult(places, total, more, partial, partialCode);
        }

        /// <summary>A memory with a location, from a mapPins pin or a search's EventType (the same fields); null with no id.</summary>
        private static Place PinPlace(JsonNode pin, double lat, double lon, string server)
        {
            string id = pin["id"].AsIdString();
            if (id == null || double.IsNaN(lat) || double.IsNaN(lon)) return null;
            // 'ingest' means startTime is only the import's wall clock, not a date anything happened on.
            bool lowConfidence = pin["timeSource"].AsString() == "ingest";
            DateTime? when = lowConfidence ? (DateTime?)null : ParseIso(pin["startTime"].AsString());
            string eventType = NonEmpty(pin["eventType"].AsString());
            var parts = new List<string>();
            if (eventType != null) parts.Add(eventType);
            if (lowConfidence) parts.Add("date unknown");
            else if (when.HasValue) parts.Add(when.Value.ToString("d MMM yyyy", CultureInfo.InvariantCulture));
            string name = NonEmpty(pin["title"].AsString()) ?? NonEmpty(pin["locationName"].AsString()) ?? eventType ?? "Memory";
            return new Place("ciserver_event_" + id, name, PlaceSource.Memory, PlaceCategories.Memories, lat, lon)
            {
                Description = parts.Count > 0 ? string.Join(" · ", parts) : "Memory",
                Kind = eventType,
                WhenUtc = when,
                LowConfidence = lowConfidence,
                Url = server == null ? null : RecordHref(server, "events", id),
                SecondaryUrl = server == null ? null : MemoryHref(server, lat, lon),
            };
        }

        /// <summary>
        /// Whether a GraphQL answer says the credentials were refused: an error with the code UNAUTHENTICATED. Memory answers
        /// a refused token so with HTTP 200, not 401, so a renewal must look at the body as well as the status.
        /// </summary>
        public static bool SaysUnauthenticated(string json)
        {
            if (string.IsNullOrEmpty(json) || !JsonText.TryParse(json, out JsonNode root, out _)) return false;
            foreach (JsonNode e in root["errors"].Items)
            {
                if (e["extensions"]["code"].AsString() == "UNAUTHENTICATED") return true;
            }
            return false;
        }

        /// <summary>
        /// The newest point of the user's trail from a latest-position answer, by its end time. False with an error when
        /// the server refused, or with no error when the trail has no point in the window.
        /// </summary>
        public static bool TryParseLatestPosition(string json, out GeoPoint point, out DateTime endTimeUtc, out int fixCount, out string error)
        {
            point = default;
            endTimeUtc = default;
            fixCount = 0;
            error = null;
            if (!JsonText.TryParse(json ?? "", out JsonNode root, out string parseError))
            {
                error = "CI-Server's answer was not JSON: " + parseError;
                return false;
            }
            if (TryReadErrors(root, out string message, out _) && root["data"].IsNull)
            {
                error = message;
                return false;
            }
            bool found = false;
            foreach (JsonNode p in root["data"]["positionTrack"]["points"].Items)
            {
                double lat = p["latitude"].AsDouble();
                double lon = p["longitude"].AsDouble();
                DateTime? end = ParseIso(p["endTime"].AsString()) ?? ParseIso(p["startTime"].AsString());
                if (double.IsNaN(lat) || double.IsNaN(lon) || !end.HasValue) continue;
                if (!found || end.Value > endTimeUtc)
                {
                    found = true;
                    point = new GeoPoint(lat, lon, 0);
                    endTimeUtc = end.Value;
                    fixCount = p["fixCount"].AsInt(1);
                }
            }
            return found;
        }

        /// <summary><c>{server}/{kind}/{id}</c>: the memory's own record.</summary>
        public static string RecordHref(string serverUrl, string kind, string id) =>
            serverUrl.TrimEnd('/') + "/" + kind + "/" + Uri.EscapeDataString(id);

        /// <summary><c>{server}/memory?bbox=minLon,minLat,maxLon,maxLat</c>, six decimals, as Companion Memory's map reads it.</summary>
        public static string MemoryHref(string serverUrl, double latDeg, double lonDeg)
        {
            GeoBox box = Geodesy.BoundingBox(latDeg, lonDeg, MemoryLinkRadiusM);
            return serverUrl.TrimEnd('/') + "/memory?bbox=" + string.Join(",", new[]
            {
                box.MinLon.ToString("F6", CultureInfo.InvariantCulture),
                box.MinLat.ToString("F6", CultureInfo.InvariantCulture),
                box.MaxLon.ToString("F6", CultureInfo.InvariantCulture),
                box.MaxLat.ToString("F6", CultureInfo.InvariantCulture),
            });
        }

        /// <summary>An ISO 8601 UTC time with milliseconds, as JavaScript's toISOString writes it.</summary>
        public static string IsoUtc(DateTime time) =>
            time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        internal static DateTime? ParseIso(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out DateTime t))
            {
                return DateTime.SpecifyKind(t, DateTimeKind.Utc);
            }
            return null;
        }

        internal static bool TryReadErrors(JsonNode root, out string message, out string code)
        {
            message = null;
            code = null;
            IReadOnlyList<JsonNode> errors = root["errors"].Items;
            if (errors.Count == 0) return false;
            var parts = new List<string>();
            foreach (JsonNode e in errors)
            {
                string m = e["message"].AsString();
                if (!string.IsNullOrEmpty(m)) parts.Add(m);
                if (code == null) code = e["extensions"]["code"].AsString();
            }
            message = parts.Count > 0 ? string.Join("; ", parts) : "CI-Server reported an error";
            return true;
        }

        private static bool TryReadString(string json, string key, out string value)
        {
            value = null;
            if (!JsonText.TryParse(json ?? "", out JsonNode root, out _)) return false;
            value = NonEmpty(root[key].AsString());
            return value != null;
        }

        internal static string NonEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

        /// <summary>A JSON array of strings, or null for none (GraphQL then applies no filter).</summary>
        internal static string StringList(IEnumerable<string> values)
        {
            if (values == null) return "null";
            var quoted = new List<string>();
            foreach (string v in values)
            {
                if (!string.IsNullOrEmpty(v)) quoted.Add(JsonText.Quote(v));
            }
            return "[" + string.Join(",", quoted) + "]";
        }
    }
}
