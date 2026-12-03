using System;

namespace Companion.Geo.History
{
    /// <summary>
    /// Companion Memory's media links: where to fetch a photo from and when its signature runs out. Memory hands out
    /// <c>previewUrl</c> and <c>mediaUrl</c> as object-store paths (<c>/bucket/key?signature</c>, valid for
    /// <see cref="Lifetime"/>), served at <c>&lt;origin&gt;/static/…</c> (the server's origin, never under <c>/api</c>), and
    /// refuses any request to them that carries an <c>Authorization</c> header. The rules are Memory's own (FileService's
    /// signed links and its web app's resolveMediaUrl); <c>refreshMediaUrls</c> re-signs a link that has run out.
    /// </summary>
    public static class MediaLinks
    {
        /// <summary>How long a signed link lasts on the server.</summary>
        public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(300);

        /// <summary>
        /// A link this old is re-signed before it is used: 30 s inside its lifetime, so a fetch never starts on a link that
        /// is about to run out (a 403 also re-signs it once).
        /// </summary>
        public static readonly TimeSpan ResignAfter = Lifetime - TimeSpan.FromSeconds(30);

        public const string StaticPrefix = "/static";

        /// <summary>
        /// The most pixels an original is decoded on the device: 24 MP (a 6000 × 4000 camera photo; a phone's usual photo
        /// is 12 MP). Unity decodes on the main thread at 4 bytes a pixel, so a 50 to 200 MP phone photo would take 200 to
        /// 800 MB at once and stall the app: its preview is shown instead (code review, 2026-12-02).
        /// </summary>
        public const long MaxDecodePixels = 24_000_000;

        /// <summary>Whether a picture of this size is over <see cref="MaxDecodePixels"/> (an unknown size, 0, is not).</summary>
        public static bool TooBigToDecode(long width, long height) => width > 0 && height > 0 && width * height > MaxDecodePixels;

        /// <summary>The scheme, host and port of a server address ("https://memory.example:8443"), or null.</summary>
        public static string Origin(string serverUrl)
        {
            if (string.IsNullOrWhiteSpace(serverUrl)) return null;
            if (!Uri.TryCreate(serverUrl.Trim(), UriKind.Absolute, out Uri uri)) return null;
            if (uri.Scheme != "https" && uri.Scheme != "http") return null;
            return uri.GetLeftPart(UriPartial.Authority);
        }

        /// <summary>
        /// The address to fetch a media link from: an absolute http(s) link as it is, an object-store path under the
        /// server's origin and <c>/static</c>. Null for nothing, for inline <c>data:</c> or <c>blob:</c> images, and when
        /// the server's address is unusable.
        /// </summary>
        public static string Resolve(string serverUrl, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string v = value.Trim();
            if (v.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return v;
            if (v.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || v.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) return null;
            string origin = Origin(serverUrl);
            if (origin == null) return null;
            if (!v.StartsWith("/", StringComparison.Ordinal)) v = "/" + v;
            // A path that already names /static is not given a second one (Memory's parseSignedLink takes both forms).
            if (v.StartsWith(StaticPrefix + "/", StringComparison.Ordinal)) return origin + v;
            return origin + StaticPrefix + v;
        }

        /// <summary>
        /// The stored file a link names, without its signature, origin or <c>/static</c>: "/bucket/key". The same for
        /// every signature of the file, so a texture cache keys on it. Null for nothing.
        /// </summary>
        public static string StorageKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string v = value.Trim();
            int query = v.IndexOfAny(new[] { '?', '#' });
            if (query >= 0) v = v.Substring(0, query);
            int scheme = v.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0)
            {
                int path = v.IndexOf('/', scheme + 3);
                v = path >= 0 ? v.Substring(path) : "/";
            }
            if (!v.StartsWith("/", StringComparison.Ordinal)) v = "/" + v;
            if (v.StartsWith(StaticPrefix + "/", StringComparison.Ordinal)) v = v.Substring(StaticPrefix.Length);
            return v;
        }

        /// <summary>True when a link handed out at <paramref name="issuedUtc"/> should be re-signed before use at <paramref name="nowUtc"/>.</summary>
        public static bool NeedsResign(DateTime issuedUtc, DateTime nowUtc) => nowUtc - issuedUtc >= ResignAfter;

        public static bool IsImage(string contentType) => BaseType(contentType).StartsWith("image/", StringComparison.Ordinal);

        public static bool IsVideo(string contentType) => BaseType(contentType).StartsWith("video/", StringComparison.Ordinal);

        /// <summary>
        /// HEIC and HEIF, which an iPhone's camera writes: Unity cannot decode them, so the JPEG preview is the picture
        /// (as Memory's web app does).
        /// </summary>
        public static bool NeedsJpegPreview(string contentType)
        {
            string type = BaseType(contentType);
            return type == "image/heic" || type == "image/heif" || type.StartsWith("image/heic-", StringComparison.Ordinal) ||
                   type.StartsWith("image/heif-", StringComparison.Ordinal);
        }

        private static string BaseType(string contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType)) return string.Empty;
            string type = contentType.Split(';')[0].Trim().ToLowerInvariant();
            return type;
        }
    }
}
