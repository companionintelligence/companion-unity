using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Geo.Json;

namespace Companion.Geo.Places
{
    /// <summary>
    /// OpenStreetMap places through the Overpass API, in Compass's three parts (src/api/osm.ts), each its own query so one
    /// failing leaves the others: nature (peaks, lakes, parks), infrastructure (cities, towns and villages, airports,
    /// hospitals) and buildings (named buildings, historic sites). The query text and the classification are Compass's.
    /// </summary>
    public static class Overpass
    {
        /// <summary>
        /// The Overpass servers asked, in this order: overpass-api.de's two. FOSSGIS runs that name as two servers (lz4 and
        /// z), and the name alone sends each query to either one. On 2026-12-05 z gave no answer and lz4 answered in 30
        /// seconds, so half of Compass's queries went to the server that was down, and the other half gave up at 30 seconds.
        /// Naming both lets a query one of them can't answer go to the other. They are the operator the name always reached,
        /// so the user's location goes nowhere new.
        /// </summary>
        public static readonly IReadOnlyList<string> Servers = new[]
        {
            "https://lz4.overpass-api.de/api/interpreter",
            "https://z.overpass-api.de/api/interpreter",
        };

        /// <summary>
        /// How long to wait for a server's answer. A query runs for up to its own <c>[timeout:25]</c>, and may first wait
        /// for a free slot: 30 seconds gave up on a busy server that answered in 30.
        /// </summary>
        public const int TimeoutSeconds = 60;

        /// <summary>An Overpass server runs two queries at a time for one address and refuses a third with a 429.</summary>
        public const int MaxQueriesInFlight = 2;

        public enum Part
        {
            Nature,
            Infrastructure,
            Buildings,
        }

        /// <summary>The parts in the order to ask them: the two the compass needs most first, the heaviest last.</summary>
        public static readonly IReadOnlyList<Part> Parts = new[] { Part.Nature, Part.Infrastructure, Part.Buildings };

        /// <summary>Statuses that mean "busy, ask later": a rate limit, the server at capacity, a gateway that gave up.</summary>
        public static bool IsBusyStatus(long status) => status == 429 || status == 502 || status == 503 || status == 504;

        /// <summary>The Overpass QL for a part, to POST as the request body.</summary>
        public static string BuildQuery(Part part, double latDeg, double lonDeg, double radiusM)
        {
            string r = F(radiusM);
            string r5 = F(Math.Min(radiusM, 5000));
            string r10 = F(Math.Min(radiusM, 10000));
            string r20 = F(Math.Min(radiusM, 20000));
            string at = F(latDeg) + "," + F(lonDeg);
            switch (part)
            {
                case Part.Nature:
                    return "\n[out:json][timeout:25];\n(\n" +
                           "  node[\"natural\"=\"peak\"](around:" + r + "," + at + ");\n" +
                           "  node[\"natural\"=\"water\"][\"water\"=\"lake\"](around:" + r + "," + at + ");\n" +
                           "  way[\"natural\"=\"water\"][\"water\"=\"lake\"](around:" + r + "," + at + ");\n" +
                           "  node[\"leisure\"=\"park\"][\"name\"](around:" + r10 + "," + at + ");\n" +
                           "  way[\"leisure\"=\"park\"][\"name\"](around:" + r10 + "," + at + ");\n" +
                           ");\nout center body;\n";
                case Part.Infrastructure:
                    return "\n[out:json][timeout:25];\n(\n" +
                           "  node[\"place\"~\"city|town|village\"](around:" + r + "," + at + ");\n" +
                           "  node[\"aeroway\"=\"aerodrome\"](around:" + r + "," + at + ");\n" +
                           "  way[\"aeroway\"=\"aerodrome\"](around:" + r + "," + at + ");\n" +
                           "  node[\"amenity\"=\"hospital\"](around:" + r10 + "," + at + ");\n" +
                           "  way[\"amenity\"=\"hospital\"](around:" + r10 + "," + at + ");\n" +
                           ");\nout center body;\n";
                default:
                    return "\n[out:json][timeout:25];\n(\n" +
                           "  node[\"building\"][\"name\"](around:" + r5 + "," + at + ");\n" +
                           "  way[\"building\"][\"name\"](around:" + r5 + "," + at + ");\n" +
                           "  node[\"historic\"][\"name\"](around:" + r20 + "," + at + ");\n" +
                           "  way[\"historic\"][\"name\"](around:" + r20 + "," + at + ");\n" +
                           ");\nout center body;\n";
            }
        }

        /// <summary>
        /// Places from an answer. Overpass answers 200 with a "remark" when its own time or memory limit cut the query
        /// short; that is an error here, so the caller keeps the part's last good answer.
        /// </summary>
        public static PlaceResult Parse(string json)
        {
            if (!JsonText.TryParse(json ?? "", out JsonNode root, out string parseError))
                return PlaceResult.Failed("Overpass's answer was not JSON: " + parseError);
            string remark = root["remark"].AsString();
            if (remark != null)
            {
                string lower = remark.ToLowerInvariant();
                if (lower.Contains("error") || lower.Contains("timed out") || lower.Contains("out of memory"))
                    return PlaceResult.Failed("Overpass cut the query short: " + remark);
            }
            if (root["elements"].Kind != JsonKind.Array) return PlaceResult.Failed("Overpass's answer had no elements");

            var places = new List<Place>();
            foreach (JsonNode element in root["elements"].Items)
            {
                Place place = ParseElement(element);
                if (place != null) places.Add(place);
            }
            return new PlaceResult(places);
        }

        /// <summary>One element to a place, or null when it has no name, no position or no category Compass shows.</summary>
        public static Place ParseElement(JsonNode element)
        {
            JsonNode tags = element["tags"];
            string name = tags["name"].AsString() ?? tags["name:en"].AsString();
            if (string.IsNullOrEmpty(name)) return null;

            string type = element["type"].AsString();
            double lat, lon;
            if (type == "node" && element.Has("lat") && element.Has("lon"))
            {
                lat = element["lat"].AsDouble();
                lon = element["lon"].AsDouble();
            }
            else if (element["center"].Kind == JsonKind.Object)
            {
                lat = element["center"]["lat"].AsDouble();
                lon = element["center"]["lon"].AsDouble();
            }
            else
            {
                return null;
            }
            if (double.IsNaN(lat) || double.IsNaN(lon)) return null;

            string natural = tags["natural"].AsString();
            string water = tags["water"].AsString();
            string placeTag = tags["place"].AsString();
            string category;
            if (natural == "peak") category = PlaceCategories.Mountains;
            else if (natural == "water" || water == "lake") category = PlaceCategories.Lakes;
            else if (placeTag == "city" || placeTag == "town" || placeTag == "village") category = PlaceCategories.Cities;
            else if (tags["leisure"].AsString() == "park") category = PlaceCategories.Parks;
            else if (tags.Has("historic")) category = PlaceCategories.History;
            else if (tags["amenity"].AsString() == "hospital") category = PlaceCategories.Medical;
            else if (tags["aeroway"].AsString() == "aerodrome") category = PlaceCategories.Airports;
            else if (tags.Has("building")) category = PlaceCategories.Buildings;
            else return null;

            long id = element["id"].AsLong(-1);
            if (id < 0 || (type != "node" && type != "way" && type != "relation")) return null;
            string idText = id.ToString(CultureInfo.InvariantCulture);
            var place = new Place("osm_" + type + "_" + idText, name, PlaceSource.OpenStreetMap, category, lat, lon)
            {
                Address = ((tags["addr:housenumber"].AsString() ?? "") + " " + tags["addr:street"].AsString() +
                           " " + tags["addr:city"].AsString()).Trim(),
                OpeningHours = tags["opening_hours"].AsString(),
                Wheelchair = tags["wheelchair"].AsString(),
                Fee = tags["fee"].AsString(),
                Operator = tags["operator"].AsString(),
                Description = tags["description"].AsString() ?? tags["wikipedia"].AsString() ?? DescriptionFor(category),
                Url = "https://www.openstreetmap.org/" + type + "/" + idText,
            };
            // Elevation, when the feature has a usable `ele` tag; without one the label goes at eye level.
            string ele = tags["ele"].AsString();
            if (ele != null && TryParseLeadingNumber(ele, out double metres)) place.AltitudeM = metres;
            return place;
        }

        private static string DescriptionFor(string category)
        {
            switch (category)
            {
                case PlaceCategories.Mountains: return "Peak";
                case PlaceCategories.Lakes: return "Lake";
                case PlaceCategories.Cities: return "Town";
                case PlaceCategories.Parks: return "Park";
                case PlaceCategories.History: return "Historic site";
                case PlaceCategories.Medical: return "Hospital";
                case PlaceCategories.Airports: return "Airport";
                default: return "Building";
            }
        }

        /// <summary>JavaScript's parseFloat: the number at the start of the text ("1234 m" is 1234), or false.</summary>
        internal static bool TryParseLeadingNumber(string text, out double value)
        {
            value = double.NaN;
            string s = text.Trim();
            int end = 0;
            bool digits = false, dot = false;
            if (end < s.Length && (s[end] == '-' || s[end] == '+')) end++;
            while (end < s.Length)
            {
                char c = s[end];
                if (c >= '0' && c <= '9')
                {
                    digits = true;
                    end++;
                }
                else if (c == '.' && !dot)
                {
                    dot = true;
                    end++;
                }
                else
                {
                    break;
                }
            }
            if (!digits) return false;
            return double.TryParse(s.Substring(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                   !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static string F(double v) => v.ToString("0.#######", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Compass's Overpass backoff: when Overpass is busy, wait a minute before asking again, doubling to fifteen minutes;
    /// a refresh where every part answered starts the next busy spell from a minute again.
    /// </summary>
    public sealed class OverpassBackoff
    {
        public static readonly TimeSpan First = TimeSpan.FromMinutes(1);
        public static readonly TimeSpan Max = TimeSpan.FromMinutes(15);

        private TimeSpan _current = TimeSpan.Zero;

        public DateTime BlockedUntilUtc { get; private set; } = DateTime.MinValue;

        public bool IsBlocked(DateTime nowUtc) => nowUtc < BlockedUntilUtc;

        /// <summary>After a refresh: whether any part failed as busy, and how many parts failed in all.</summary>
        public void OnRefresh(bool busy, int failed, DateTime nowUtc)
        {
            if (busy)
            {
                _current = _current == TimeSpan.Zero ? First : TimeSpan.FromTicks(Math.Min(_current.Ticks * 2, Max.Ticks));
                BlockedUntilUtc = nowUtc + _current;
            }
            else if (failed == 0)
            {
                _current = TimeSpan.Zero;
            }
        }
    }
}
