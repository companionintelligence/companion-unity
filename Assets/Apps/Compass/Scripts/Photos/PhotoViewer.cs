using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Companion.Geo.History;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>One picture for the viewer: what it shows, where it is from, and how to get it.</summary>
    public sealed class PhotoItem
    {
        /// <summary>What it shows: the memory's title, the article's name.</summary>
        public string Title;

        /// <summary>The source line under it, with the licence where one applies ("Wikipedia, CC BY-SA · en.wikipedia.org/wiki/…").</summary>
        public string Source;

        /// <summary>A few lines beside the picture: an article's opening, a memory's date and place.</summary>
        public string Detail;

        /// <summary>A page to open from the viewer (the Wikipedia article), or null.</summary>
        public string Link;

        /// <summary>Gets the picture, at most <see cref="CompassMedia.ViewerPixels"/> on its long side; null when it cannot.</summary>
        public Func<CancellationToken, Task<Texture2D>> Load;

        /// <summary>The source line's note when Memory says the original is too big to decode here.</summary>
        public const string TooBigNote = "a small preview: the original is too big to show here";

        /// <summary>The source line's note when the original could not be had or decoded, and its preview is shown.</summary>
        public const string PreviewNote = "a small preview: the original could not be shown";

        /// <summary>
        /// A Memory photo: the event's picture, with the event's source and date. When the original cannot be shown (a file
        /// Unity does not decode, one bigger than Memory said, a failed fetch), its preview is, and the source line says so.
        /// </summary>
        public static PhotoItem FromMemory(MemoryEvent e, MemoryConnection memory, CompassMedia media)
        {
            int? generation = memory?.Generation;
            MediaLink link = e.ViewerLink;
            MediaLink preview = e.Preview != null && e.Preview != link ? e.Preview : null;
            var parts = new List<string> { "From your Memory" };
            if (!string.IsNullOrEmpty(e.SourceSystem)) parts.Add(e.SourceSystem);
            if (e.TimeUnknown) parts.Add("date unknown");
            else if (e.StartUtc.HasValue) parts.Add(e.StartUtc.Value.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture));
            if (e.IsVideo) parts.Add("a video: its poster frame");
            else if (e.OriginalTooBig && link != null && link == e.Preview) parts.Add(TooBigNote);
            string source = string.Join(" · ", parts);
            var item = new PhotoItem
            {
                Title = e.DisplayName,
                Source = source,
                Detail = e.LocationName,
            };
            item.Load = async cancel =>
            {
                if (memory == null || cancel.IsCancellationRequested || generation != memory.Generation) return null;
                Texture2D picture = await media.MemoryPictureAsync(memory, link, CompassMedia.ViewerPixels, cancel);
                if (cancel.IsCancellationRequested || generation != memory.Generation) return null;
                item.Source = source;
                if (picture != null || preview == null) return picture;
                picture = await media.MemoryPictureAsync(memory, preview, CompassMedia.ViewerPixels, cancel);
                if (picture != null) item.Source = source + " · " + PreviewNote;
                return picture;
            };
            return item;
        }

        /// <summary>A Wikipedia article's lead image, credited as Wikipedia asks, with the article's link.</summary>
        public static PhotoItem FromWikipedia(WikiSummary summary, CompassMedia media)
        {
            string link = summary.ShortPageUrl;
            return new PhotoItem
            {
                Title = summary.Title,
                Source = WikiSummary.Attribution + (string.IsNullOrEmpty(link) ? string.Empty : " · " + link),
                Detail = Shorten(summary.Extract, 220),
                Link = summary.PageUrl,
                Load = cancel => media.WikipediaPictureAsync(summary, CompassMedia.ViewerPixels, cancel),
            };
        }

        /// <summary>
        /// A Wikipedia article's lead image by the article's title: the summary is asked when the picture is, and the
        /// credit and link come from it.
        /// </summary>
        public static PhotoItem FromWikipediaTitle(string title, string language, CompassMedia media)
        {
            string lang = WikipediaGeoSearch.SafeLanguageCode(language);
            string path = (title ?? string.Empty).Trim().Replace(' ', '_');
            var item = new PhotoItem
            {
                Title = title,
                Source = WikiSummary.Attribution + " · " + lang + ".wikipedia.org/wiki/" + path,
                Link = "https://" + lang + ".wikipedia.org/wiki/" + Uri.EscapeDataString(path),
            };
            item.Load = async cancel =>
            {
                WikiSummary summary = await media.WikipediaSummaryAsync(title, language, cancel);
                if (summary == null) return null;
                PhotoItem full = FromWikipedia(summary, media);
                item.Title = full.Title;
                item.Source = full.Source;
                item.Detail = full.Detail;
                item.Link = full.Link ?? item.Link;
                return await full.Load(cancel);
            };
            return item;
        }

        internal static string Shorten(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max) return text;
            int cut = text.LastIndexOf(' ', max - 1);
            return text.Substring(0, cut > max / 2 ? cut : max - 1) + "…";
        }
    }

    /// <summary>
    /// The photo viewer: one picture across the panel, its source line under it, and Previous and Next through the
    /// pictures of a place or an event. A Wikipedia picture carries "Wikipedia, CC BY-SA" and its article's link, and
    /// Open article opens it in the browser.
    /// </summary>
    public sealed class PhotoViewer
    {
        private readonly CompassUi _ui;
        private List<PhotoItem> _items = new List<PhotoItem>();
        private string _title;
        private Action _back;
        private CancellationTokenSource _cancel;

        /// <summary>Opens a page in the system browser (tests replace it, so nothing opens).</summary>
        public static Action<string> OpenUrl = Application.OpenURL;

        public PhotoViewer(CompassUi ui) => _ui = ui;

        public int Index { get; private set; }
        public int Count => _items.Count;
        public PhotoItem Current => Index >= 0 && Index < _items.Count ? _items[Index] : null;

        internal void Clear()
        {
            _cancel?.Cancel();
            _cancel = null;
            _items = new List<PhotoItem>();
            _title = null;
            _back = null;
            Index = 0;
        }

        /// <summary>Shows <paramref name="items"/> from <paramref name="index"/>; Back runs <paramref name="back"/>.</summary>
        public void Show(string title, List<PhotoItem> items, int index, Action back)
        {
            _title = title;
            _items = items ?? new List<PhotoItem>();
            _back = back;
            Index = Mathf.Clamp(index, 0, Mathf.Max(0, _items.Count - 1));
            ShowCurrent();
        }

        public void Next() => Step(1);
        public void Previous() => Step(-1);

        private void Step(int by)
        {
            if (_items.Count == 0) return;
            Index = (Index + by + _items.Count) % _items.Count;
            ShowCurrent();
        }

        private void ShowCurrent()
        {
            _cancel?.Cancel();
            _cancel = new CancellationTokenSource();
            PhotoItem item = Current;
            var screen = new CompassUi.Screen
            {
                Title = _items.Count > 1
                    ? string.Format(CultureInfo.InvariantCulture, "{0} · {1} of {2}", _title, Index + 1, _items.Count)
                    : _title,
            };
            if (item == null)
            {
                screen.Body = "No photos here yet.";
            }
            else
            {
                screen.Body = item.Title + (string.IsNullOrEmpty(item.Detail) ? string.Empty : "\n" + item.Detail);
                screen.PictureExpected = true;
                screen.PictureLarge = true;
                screen.Caption = "Loading… · " + item.Source;
            }
            if (_items.Count > 1)
            {
                screen.Actions.Add(("Previous", Previous));
                screen.Actions.Add(("Next", Next));
            }
            if (item != null && !string.IsNullOrEmpty(item.Link)) screen.Actions.Add(("Open article", () => OpenUrl?.Invoke(item.Link)));
            screen.Actions.Add(("Back", () =>
            {
                _cancel?.Cancel();
                _back?.Invoke();
            }));
            _ui.Show(screen);
            if (item != null) LoadAsync(item, _ui.ScreenVersion, _cancel.Token).Forget();
        }

        private async Task LoadAsync(PhotoItem item, int version, CancellationToken cancel)
        {
            Texture2D picture = null;
            string problem = null;
            try
            {
                picture = item.Load != null ? await item.Load(cancel) : null;
                if (picture == null) problem = "This photo could not be loaded";
            }
            catch (Exception e)
            {
                problem = "This photo could not be loaded (" + e.GetType().Name + ")";
            }
            if (cancel.IsCancellationRequested || _ui.ScreenVersion != version) return;
            _ui.SetBody(item.Title + (string.IsNullOrEmpty(item.Detail) ? string.Empty : "\n" + item.Detail));
            _ui.SetPicture(picture);
            _ui.SetCaption(problem == null ? item.Source : problem + " · " + item.Source);
        }
    }
}
