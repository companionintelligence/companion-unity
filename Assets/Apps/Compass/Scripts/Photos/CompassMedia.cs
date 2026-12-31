using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Companion.Geo.History;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.Rendering;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// The pictures Compass shows: Memory's photos (through <see cref="MemoryConnection.MediaAsync"/>, which re-signs old
    /// links and sends no credentials) and Wikipedia's lead images (the page summary's thumbnail). Each is decoded (never
    /// one over <see cref="MediaLinks.MaxDecodePixels"/>), scaled down to at most <see cref="ThumbnailPixels"/> for a card
    /// or <see cref="ViewerPixels"/> for the viewer, turned upright as its EXIF orientation says, and kept in
    /// a least-recently-used cache of about <see cref="DefaultBudgetBytes"/>: the oldest pictures are let go when a new one
    /// would go over, but never the one just shown. Keys name the file, not its signature, so a re-signed link hits the
    /// cache. One request per picture at a time.
    /// </summary>
    public sealed class CompassMedia
    {
        public const long DefaultBudgetBytes = 50L * 1024 * 1024;
        public const int ThumbnailPixels = 256;
        public const int ViewerPixels = 1024;

        private sealed class Entry
        {
            public string Key;
            public Texture2D Texture;
            public long Bytes;
        }

        // Most recently used first.
        private readonly LinkedList<Entry> _lru = new LinkedList<Entry>();
        private readonly Dictionary<string, LinkedListNode<Entry>> _byKey = new Dictionary<string, LinkedListNode<Entry>>(StringComparer.Ordinal);
        private readonly Dictionary<string, Task<Texture2D>> _loading = new Dictionary<string, Task<Texture2D>>(StringComparer.Ordinal);
        private int _epoch;
        private MemoryConnection _owner;
        private int _ownerGeneration;
        private readonly Dictionary<string, WikiSummary> _summaries = new Dictionary<string, WikiSummary>(StringComparer.Ordinal);
        private readonly Dictionary<string, Task<WikiSummary>> _summaryLoading = new Dictionary<string, Task<WikiSummary>>(StringComparer.Ordinal);

        public CompassMedia(long budgetBytes = DefaultBudgetBytes)
        {
            BudgetBytes = Math.Max(1, budgetBytes);
        }

        public long BudgetBytes { get; }

        /// <summary>What the cached pictures take, by their pixels (4 bytes each, no mipmaps).</summary>
        public long Bytes { get; private set; }

        public int Count => _byKey.Count;

        /// <summary>Why the last picture could not be had, or null.</summary>
        public string LastError { get; private set; }

        /// <summary>
        /// Whether Wikipedia may be asked: the person's switch in Filters. Places that the feed had before it went off can
        /// still be found, and then have no picture.
        /// </summary>
        public bool UseWikipedia { get; set; } = true;

        /// <summary>The cached picture under <paramref name="key"/>, now the most recently used; false when there is none.</summary>
        public bool TryGet(string key, out Texture2D texture)
        {
            texture = null;
            if (key == null || !_byKey.TryGetValue(key, out LinkedListNode<Entry> node)) return false;
            if (node.Value.Texture == null)
            {
                // Destroyed from outside: forget it.
                Remove(node);
                return false;
            }
            _lru.Remove(node);
            _lru.AddFirst(node);
            texture = node.Value.Texture;
            return true;
        }

        public bool Contains(string key) => key != null && _byKey.ContainsKey(key);

        /// <summary>Keeps a picture (replacing one under the same key) and lets the least recently used go while over budget.</summary>
        public void Put(string key, Texture2D texture)
        {
            if (key == null || texture == null) return;
            if (_byKey.TryGetValue(key, out LinkedListNode<Entry> old))
            {
                if (old.Value.Texture != texture) DestroyTexture(old.Value.Texture);
                Remove(old);
            }
            var entry = new Entry { Key = key, Texture = texture, Bytes = SizeOf(texture) };
            _byKey[key] = _lru.AddFirst(entry);
            Bytes += entry.Bytes;
            while (Bytes > BudgetBytes && _lru.Count > 1)
            {
                LinkedListNode<Entry> last = _lru.Last;
                DestroyTexture(last.Value.Texture);
                Remove(last);
            }
        }

        public void Clear()
        {
            // Pending decodes must neither refill this cache nor remove a newer request for the same key.
            _epoch++;
            _owner = null;
            _loading.Clear();
            _summaryLoading.Clear();
            _summaries.Clear();
            LastError = null;
            foreach (Entry e in _lru) DestroyTexture(e.Texture);
            _lru.Clear();
            _byKey.Clear();
            Bytes = 0;
        }

        /// <summary>The bytes a texture of this size takes here: 4 per pixel.</summary>
        public static long SizeOf(Texture2D texture) => texture == null ? 0 : 4L * texture.width * texture.height;

        // ---- Memory ------------------------------------------------------------------------------------------------------

        /// <summary>The cache key of a Memory picture at a size: the stored file, never its signature.</summary>
        public static string MemoryKey(MediaLink link, int maxPixels) => link == null ? null : "memory:" + link.Key + "@" + maxPixels;

        /// <summary>A Memory photo at most <paramref name="maxPixels"/> on its long side, or null (see <see cref="LastError"/>).</summary>
        public Task<Texture2D> MemoryPictureAsync(MemoryConnection memory, MediaLink link, int maxPixels, CancellationToken cancel = default)
        {
            if (memory == null || link == null || !memory.IsConfigured) return Task.FromResult<Texture2D>(null);
            if (_owner != null && (_owner != memory || _ownerGeneration != memory.Generation)) Clear();
            _owner = memory;
            _ownerGeneration = memory.Generation;
            string key = MemoryKey(link, maxPixels);
            if (TryGet(key, out Texture2D cached)) return Task.FromResult(cached);
            if (_loading.TryGetValue(key, out Task<Texture2D> running)) return running;
            Task<Texture2D> task = LoadAsync(key, maxPixels, () => memory.MediaAsync(link, cancel));
            if (!task.IsCompleted) _loading[key] = task;
            return task;
        }

        // ---- Wikipedia ---------------------------------------------------------------------------------------------------

        /// <summary>An article's summary (its extract and lead image), asked once per title; null when there is none.</summary>
        public Task<WikiSummary> WikipediaSummaryAsync(string title, string language = "en", CancellationToken cancel = default)
        {
            if (string.IsNullOrWhiteSpace(title)) return Task.FromResult<WikiSummary>(null);
            string key = WikipediaGeoSearch.SafeLanguageCode(language) + ":" + title;
            if (_summaries.TryGetValue(key, out WikiSummary known)) return Task.FromResult(known);
            if (!UseWikipedia) return Task.FromResult<WikiSummary>(null);
            if (_summaryLoading.TryGetValue(key, out Task<WikiSummary> running)) return running;
            Task<WikiSummary> task = LoadSummaryAsync(key, title, language, cancel);
            if (!task.IsCompleted) _summaryLoading[key] = task;
            return task;
        }

        /// <summary>The summary's lead image at most <paramref name="maxPixels"/> on its long side, or null.</summary>
        public Task<Texture2D> WikipediaPictureAsync(WikiSummary summary, int maxPixels, CancellationToken cancel = default)
        {
            if (summary == null || string.IsNullOrEmpty(summary.ThumbnailUrl)) return Task.FromResult<Texture2D>(null);
            string key = "wikipedia:" + summary.ThumbnailUrl + "@" + maxPixels;
            if (TryGet(key, out Texture2D cached)) return Task.FromResult(cached);
            if (!UseWikipedia) return Task.FromResult<Texture2D>(null);
            if (_loading.TryGetValue(key, out Task<Texture2D> running)) return running;
            Task<Texture2D> task = LoadAsync(key, maxPixels, () => GeoWeb.GetBytesAsync(summary.ThumbnailUrl, cancel, publicPage: true));
            if (!task.IsCompleted) _loading[key] = task;
            return task;
        }

        private async Task<WikiSummary> LoadSummaryAsync(string key, string title, string language, CancellationToken cancel)
        {
            int epoch = _epoch;
            try
            {
                WebReply reply = await GeoWeb.GetAsync(WikipediaSummary.BuildUrl(title, language), cancel, publicPage: true);
                if (epoch != _epoch) return null;
                if (reply.Body == null)
                {
                    LastError = "Wikipedia: " + reply.Describe();
                    return null;
                }
                WikiSummary summary = WikipediaSummary.Parse(reply.Body, out string error);
                if (summary == null) LastError = error;
                // A page with no summary is remembered as none, so it is not asked again; a network failure is not.
                if (summary != null || reply.Status == 404) _summaries[key] = summary;
                return summary;
            }
            finally
            {
                if (epoch == _epoch) _summaryLoading.Remove(key);
            }
        }

        private async Task<Texture2D> LoadAsync(string key, int maxPixels, Func<Task<WebReply>> fetch)
        {
            int epoch = _epoch;
            try
            {
                WebReply reply = await fetch();
                if (epoch != _epoch) return null;
                if (!reply.Ok || reply.Data == null || reply.Data.Length == 0)
                {
                    LastError = "the picture could not be fetched (" + reply.Describe() + ")";
                    return null;
                }
                Texture2D texture = Decode(reply.Data, maxPixels, key, out string problem);
                if (texture == null)
                {
                    LastError = problem;
                    return null;
                }
                Put(key, texture);
                return texture;
            }
            finally
            {
                if (epoch == _epoch) _loading.Remove(key);
            }
        }

        // ---- Decoding ----------------------------------------------------------------------------------------------------

        /// <summary>
        /// A JPEG or PNG, decoded and scaled down so its long side is at most <paramref name="maxPixels"/> (on the GPU where
        /// there is one, else on the CPU), and turned upright as its EXIF orientation says. Not readable afterwards, so it
        /// keeps no copy in memory. Null when it does not decode, or is over <see cref="MediaLinks.MaxDecodePixels"/>.
        /// </summary>
        public static Texture2D Decode(byte[] data, int maxPixels, string name = "Compass picture") => Decode(data, maxPixels, name, out _);

        /// <summary>As <see cref="Decode(byte[], int, string)"/>, with why there is no picture when there is none.</summary>
        public static Texture2D Decode(byte[] data, int maxPixels, string name, out string problem) => Decode(data, maxPixels, name, false, out problem);

        /// <summary>As <see cref="Decode(byte[], int, string)"/>, but readable afterwards: tests look at its pixels.</summary>
        internal static Texture2D DecodeReadableForTests(byte[] data, int maxPixels, out string problem) =>
            Decode(data, maxPixels, "Compass picture (test)", true, out problem);

        private static Texture2D Decode(byte[] data, int maxPixels, string name, bool readable, out string problem)
        {
            problem = null;
            if (data == null || data.Length == 0)
            {
                problem = "the picture was empty";
                return null;
            }
            // Its size first: a picture too big to decode here is never decoded at all (code review, 2026-12-02).
            ImageHeader.TryRead(data, out ImageHeader header);
            if (MediaLinks.TooBigToDecode(header.Width, header.Height))
            {
                problem = string.Format(CultureInfo.InvariantCulture, "the picture is too big to show here ({0:0} MP)", header.Pixels / 1e6);
                return null;
            }
            var source = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = name };
            if (!source.LoadImage(data, false))
            {
                DestroyTexture(source);
                problem = "the picture could not be decoded";
                return null;
            }
            Texture2D picture = source;
            int longest = Mathf.Max(source.width, source.height);
            if (longest > Mathf.Max(1, maxPixels))
            {
                float scale = maxPixels / (float)longest;
                int w = Mathf.Max(1, Mathf.RoundToInt(source.width * scale));
                int h = Mathf.Max(1, Mathf.RoundToInt(source.height * scale));
                picture = SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null ? ScaleOnGpu(source, w, h) : ScaleOnCpu(source, w, h);
                DestroyTexture(source);
            }
            // Turned after it is scaled down, so at most maxPixels squared are moved. Unity's decoder ignores EXIF, and a
            // phone held upright stores its photo on its side (code review, 2026-12-02).
            TurnUpright(picture, header.Orientation);
            picture.name = name;
            picture.wrapMode = TextureWrapMode.Clamp;
            picture.Apply(false, !readable);
            return picture;
        }

        /// <summary>Turns a readable texture's pixels upright as an EXIF orientation says (its sides swap for 5 to 8).</summary>
        private static void TurnUpright(Texture2D texture, int orientation)
        {
            if (orientation < 2 || orientation > 8) return;
            Color32[] upright = ImageHeader.Upright(texture.GetPixels32(), texture.width, texture.height, orientation, out int w, out int h);
            if (w != texture.width || h != texture.height) texture.Reinitialize(w, h);
            texture.SetPixels32(upright);
        }

        // Both scalers leave the picture readable, without uploading it: Decode turns it upright and uploads it once.
        private static Texture2D ScaleOnGpu(Texture2D source, int w, int h)
        {
            RenderTexture target = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
            target.filterMode = FilterMode.Bilinear;
            Graphics.Blit(source, target);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            var small = new Texture2D(w, h, TextureFormat.RGBA32, false);
            small.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            return small;
        }

        /// <summary>A box filter over the source's pixels: slower, for a device with no GPU (batch tests).</summary>
        private static Texture2D ScaleOnCpu(Texture2D source, int w, int h)
        {
            Color32[] from = source.GetPixels32();
            int sw = source.width, sh = source.height;
            var to = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                int y0 = y * sh / h, y1 = Mathf.Max(y0 + 1, (y + 1) * sh / h);
                for (int x = 0; x < w; x++)
                {
                    int x0 = x * sw / w, x1 = Mathf.Max(x0 + 1, (x + 1) * sw / w);
                    int r = 0, g = 0, b = 0, a = 0, n = 0;
                    for (int yy = y0; yy < y1; yy++)
                    {
                        int row = yy * sw;
                        for (int xx = x0; xx < x1; xx++)
                        {
                            Color32 c = from[row + xx];
                            r += c.r;
                            g += c.g;
                            b += c.b;
                            a += c.a;
                            n++;
                        }
                    }
                    to[y * w + x] = new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)(a / n));
                }
            }
            var small = new Texture2D(w, h, TextureFormat.RGBA32, false);
            small.SetPixels32(to);
            return small;
        }

        private void Remove(LinkedListNode<Entry> node)
        {
            _lru.Remove(node);
            _byKey.Remove(node.Value.Key);
            Bytes -= node.Value.Bytes;
        }

        private static void DestroyTexture(Texture2D texture)
        {
            if (texture == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(texture);
            else UnityEngine.Object.DestroyImmediate(texture);
        }
    }
}
