using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Geo.Json;

namespace Companion.Geo.Places
{
    /// <summary>
    /// Wikipedia's GeoSearch (the MediaWiki API's list=geosearch): articles with coordinates near a point. The request
    /// and the parsing; the app sends it. Ported from Compass's src/api/wikipedia.ts.
    /// </summary>
    public static class WikipediaGeoSearch
    {
        /// <summary>The API's largest radius, metres.</summary>
        public const double MaxRadiusM = 10000;

        /// <summary>The API's largest page for anonymous clients.</summary>
        public const int MaxLimit = 500;

        public const int DefaultLimit = 50;

        /// <summary>The GET URL for articles within <paramref name="radiusM"/> (clamped to 10 km) of a point.</summary>
        public static string BuildUrl(double latDeg, double lonDeg, double radiusM, int limit = DefaultLimit, string language = "en")
        {
            double radius = Math.Max(10, Math.Min(radiusM, MaxRadiusM));
            int n = Math.Max(1, Math.Min(limit, MaxLimit));
            return string.Format(CultureInfo.InvariantCulture,
                "https://{0}.wikipedia.org/w/api.php?action=query&list=geosearch&gscoord={1:0.#######}%7C{2:0.#######}&gsradius={3:0}&gslimit={4}&format=json",
                SafeLanguage(language), latDeg, lonDeg, radius, n);
        }

        /// <summary>The article's address by page id, which survives a rename.</summary>
        public static string ArticleUrl(long pageId, string language = "en") =>
            "https://" + SafeLanguage(language) + ".wikipedia.org/?curid=" + pageId.ToString(CultureInfo.InvariantCulture);

        /// <summary>Places from an answer. An "error" object in the answer, or JSON that does not parse, gives an error.</summary>
        public static PlaceResult Parse(string json, string language = "en")
        {
            if (!JsonText.TryParse(json ?? "", out JsonNode root, out string parseError))
                return PlaceResult.Failed("Wikipedia's answer was not JSON: " + parseError);
            JsonNode error = root["error"];
            if (!error.IsMissing)
                return PlaceResult.Failed("Wikipedia refused the search: " + (error["info"].AsString() ?? error["code"].AsString() ?? "unknown error"));

            var places = new List<Place>();
            foreach (JsonNode item in root["query"]["geosearch"].Items)
            {
                long pageId = item["pageid"].AsLong(-1);
                double lat = item["lat"].AsDouble();
                double lon = item["lon"].AsDouble();
                string title = item["title"].AsString();
                if (pageId < 0 || double.IsNaN(lat) || double.IsNaN(lon) || string.IsNullOrEmpty(title)) continue;
                if (lat < -90 || lat > 90 || lon < -180 || lon > 180) continue;
                places.Add(new Place("wiki_" + pageId.ToString(CultureInfo.InvariantCulture), title, PlaceSource.Wikipedia,
                    PlaceCategories.Wikipedia, lat, lon)
                {
                    Description = "Wikipedia",
                    Url = ArticleUrl(pageId, language),
                });
            }
            return new PlaceResult(places);
        }

        /// <summary>A language code is letters and hyphens only; anything else falls back to English.</summary>
        public static string SafeLanguageCode(string language) => SafeLanguage(language);

        private static string SafeLanguage(string language)
        {
            if (string.IsNullOrEmpty(language) || language.Length > 12) return "en";
            foreach (char c in language)
            {
                if (!(c >= 'a' && c <= 'z') && c != '-') return "en";
            }
            return language;
        }
    }
}
