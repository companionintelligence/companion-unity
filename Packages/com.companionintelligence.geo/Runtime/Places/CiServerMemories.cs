using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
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
    }

    /// <summary>
    /// The user's own memories from CI-Server (Companion Memory) over GraphQL: places they know and memories with a
    /// location, around a point. The documents are Compass's (src/api/queries.ts), checked there against a pinned slice
    /// of CI-Server's schema; the mapping is Compass's ciserverMapper.ts. The app sends the requests: GraphQL at
    /// <c>{server}/graphql</c>, with an API key in <c>x-api-key</c> or a sign-in token as <c>Authorization: Bearer</c>.
    /// </summary>
    public static class CiServerMemories
    {
        /// <summary>placesNear clamps its limit to 1-200; mapPins to 1-20,000 (newest first).</summary>
        public const int PlaceLimit = 100;
        public const int PinLimit = 300;

        /// <summary>A memory link opens Companion Memory's map this far around the memory, metres.</summary>
        public const double MemoryLinkRadiusM = 300;

        /// <summary>
        /// Compass's CompanionCompassMemories document, with an end time and kinds of event for the Filters page (both null
        /// for none).
        /// </summary>
        public const string MemoriesQuery = @"
  query CompanionCompassMemories($lat: Float!, $lon: Float!, $radiusMeters: Float!, $bbox: [Float!]!, $startTime: String, $endTime: String, $eventTypes: [String!], $placeLimit: Int!, $pinLimit: Int!) {
    places: placesNear(latitude: $lat, longitude: $lon, radiusMeters: $radiusMeters, limit: $placeLimit) {
      distanceMeters
      place { id name latitude longitude placeKind }
    }
    memories: mapPins(input: { bbox: $bbox, hasLocation: true, startTime: $startTime, endTime: $endTime, eventTypes: $eventTypes }, limit: $pinLimit) {
      pins { id title latitude longitude startTime endTime eventType locationName timeSource }
      totalCount
      truncated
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

        public static string GraphqlUrl(string serverUrl) => serverUrl.TrimEnd('/') + "/graphql";

        /// <summary>The POST body for the memories around a point: a circle for places, its box for pins.</summary>
        public static string BuildMemoriesRequest(double latDeg, double lonDeg, double radiusM, DateTime? startTimeUtc,
            int placeLimit = PlaceLimit, int pinLimit = PinLimit, DateTime? endTimeUtc = null, IEnumerable<string> eventTypes = null)
        {
            GeoBox box = Geodesy.BoundingBox(latDeg, lonDeg, radiusM);
            var sb = new StringBuilder();
            sb.Append("{\"query\":").Append(JsonText.Quote(MemoriesQuery));
            sb.Append(",\"variables\":{");
            sb.Append("\"lat\":").Append(JsonText.Number(latDeg));
            sb.Append(",\"lon\":").Append(JsonText.Number(lonDeg));
            sb.Append(",\"radiusMeters\":").Append(JsonText.Number(radiusM));
            sb.Append(",\"bbox\":[").Append(JsonText.Number(box.MinLon)).Append(',').Append(JsonText.Number(box.MinLat)).Append(',')
                .Append(JsonText.Number(box.MaxLon)).Append(',').Append(JsonText.Number(box.MaxLat)).Append(']');
            sb.Append(",\"startTime\":").Append(startTimeUtc.HasValue ? JsonText.Quote(IsoUtc(startTimeUtc.Value)) : "null");
            sb.Append(",\"endTime\":").Append(endTimeUtc.HasValue ? JsonText.Quote(IsoUtc(endTimeUtc.Value)) : "null");
            sb.Append(",\"eventTypes\":").Append(StringList(eventTypes));
            sb.Append(",\"placeLimit\":").Append(Math.Max(1, Math.Min(200, placeLimit)).ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"pinLimit\":").Append(Math.Max(1, Math.Min(20000, pinLimit)).ToString(CultureInfo.InvariantCulture));
            sb.Append("}}");
            return sb.ToString();
        }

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
                string id = pin["id"].AsIdString();
                double lat = pin["latitude"].AsDouble();
                double lon = pin["longitude"].AsDouble();
                if (id == null || double.IsNaN(lat) || double.IsNaN(lon)) continue;
                // 'ingest' means startTime is only the import's wall clock, not a date anything happened on.
                bool lowConfidence = pin["timeSource"].AsString() == "ingest";
                DateTime? when = lowConfidence ? (DateTime?)null : ParseIso(pin["startTime"].AsString());
                string eventType = NonEmpty(pin["eventType"].AsString());
                var parts = new List<string>();
                if (eventType != null) parts.Add(eventType);
                if (lowConfidence) parts.Add("date unknown");
                else if (when.HasValue) parts.Add(when.Value.ToString("d MMM yyyy", CultureInfo.InvariantCulture));
                string name = NonEmpty(pin["title"].AsString()) ?? NonEmpty(pin["locationName"].AsString()) ?? eventType ?? "Memory";
                places.Add(new Place("ciserver_event_" + id, name, PlaceSource.Memory, PlaceCategories.Memories, lat, lon)
                {
                    Description = parts.Count > 0 ? string.Join(" · ", parts) : "Memory",
                    Kind = eventType,
                    WhenUtc = when,
                    LowConfidence = lowConfidence,
                    Url = server == null ? null : RecordHref(server, "events", id),
                    SecondaryUrl = server == null ? null : MemoryHref(server, lat, lon),
                });
            }

            TryReadErrors(root, out string partial, out string partialCode);
            return new MemoriesResult(places, memories["totalCount"].AsInt(0), memories["truncated"].AsBool(false), partial, partialCode);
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
