using System;
using Companion.Geo.Json;

namespace Companion.Geo.Places
{
    /// <summary>A Wikipedia article's summary: its opening text and lead image, with what showing them needs.</summary>
    public sealed class WikiSummary
    {
        /// <summary>The credit shown with the text and image wherever they appear.</summary>
        public const string Attribution = "Wikipedia, CC BY-SA";

        public string Title { get; set; }
        public string Extract { get; set; }

        /// <summary>The lead image's thumbnail (on upload.wikimedia.org), or null when the article has none.</summary>
        public string ThumbnailUrl { get; set; }
        public int ThumbnailWidth { get; set; }
        public int ThumbnailHeight { get; set; }

        /// <summary>The article itself, to link to.</summary>
        public string PageUrl { get; set; }

        /// <summary>"en.wikipedia.org/wiki/Palace_of_Fine_Arts": the article's link, short enough for a caption.</summary>
        public string ShortPageUrl
        {
            get
            {
                if (string.IsNullOrEmpty(PageUrl)) return null;
                string s = PageUrl;
                int scheme = s.IndexOf("://", StringComparison.Ordinal);
                if (scheme >= 0) s = s.Substring(scheme + 3);
                return Uri.UnescapeDataString(s);
            }
        }
    }

    /// <summary>
    /// Wikipedia's page summary (the REST API's <c>/page/summary/{title}</c>): an article's extract and lead image. The
    /// text is CC BY-SA and the image comes from Wikimedia Commons, so both are shown with <see cref="WikiSummary.Attribution"/>
    /// and the article's link. The request and the parsing; the app sends it.
    /// </summary>
    public static class WikipediaSummary
    {
        /// <summary>The GET URL of an article's summary by its title (spaces become underscores; everything else is escaped).</summary>
        public static string BuildUrl(string title, string language = "en")
        {
            string t = (title ?? string.Empty).Trim().Replace(' ', '_');
            return "https://" + WikipediaGeoSearch.SafeLanguageCode(language) + ".wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(t);
        }

        /// <summary>The summary, or null with an error when the answer is not one (a missing page is an error too).</summary>
        public static WikiSummary Parse(string json, out string error)
        {
            error = null;
            if (!JsonText.TryParse(json ?? string.Empty, out JsonNode root, out string parseError))
            {
                error = "Wikipedia's answer was not JSON: " + parseError;
                return null;
            }
            string title = root["title"].AsString();
            string type = root["type"].AsString() ?? string.Empty;
            // A missing page answers 404 with a problem document whose type is a URL:
            // {"type": "https://mediawiki.org/wiki/HyperSwitch/errors/not_found", "title": "Not found.", "detail": ...}
            if (string.IsNullOrEmpty(title) || type.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                error = "Wikipedia has no summary for it: " + (root["detail"].AsString() ?? title ?? "no title");
                return null;
            }
            JsonNode thumbnail = root["thumbnail"];
            string source = thumbnail["source"].AsString();
            return new WikiSummary
            {
                Title = title,
                Extract = root["extract"].AsString(),
                ThumbnailUrl = IsHttps(source) ? source : null,
                ThumbnailWidth = thumbnail["width"].AsInt(0),
                ThumbnailHeight = thumbnail["height"].AsInt(0),
                PageUrl = root["content_urls"]["desktop"]["page"].AsString(),
            };
        }

        private static bool IsHttps(string url) =>
            !string.IsNullOrEmpty(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }
}
