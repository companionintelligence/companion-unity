using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Companion.Geo;
using Companion.Geo.History;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// History in Compass, from the user's Companion Memory: the days with events in the last
    /// <see cref="MemoryHistory.HistoryDays"/> days; a day's events with a place, in time order, a page at a time; an
    /// event's card (title, time, place, source and thumbnail); "Here, before" (memories within
    /// <see cref="MemoryHistory.HereBeforeRadiusM"/> m, newest first, and the places the user knows there); the trail
    /// for a time window, drawn on the ground (<see cref="TrailRibbon"/>) with its events as pins; and photos from the
    /// events and from Wikipedia's articles near the user.
    /// <para>Each day's answer is kept in memory until Refresh. Everything goes through <see cref="MemoryConnection"/>,
    /// with the Companion Account's sign-in or the read-only key from Settings or the launch options; nothing here stores or
    /// shows a key or a token.</para>
    /// </summary>
    public sealed class HistoryPages
    {
        /// <summary>The list shows this many entries at a time (four rows of two).</summary>
        public const int PerPage = 8;

        /// <summary>The place feed's source for the pins of the trail's events.</summary>
        public const string FeedSource = "History";

        /// <summary>"Photos here" takes Wikipedia's articles this close, at most <see cref="WikipediaPhotos"/> of them.</summary>
        public const double WikipediaPhotoRadiusM = 1000;
        public const int WikipediaPhotos = 5;

        private enum Page
        {
            None,
            Days,
            Day,
            Event,
            HereBefore,
            Photos,
            Trail,
        }

        private sealed class DayEvents
        {
            public readonly List<MemoryEvent> Events = new List<MemoryEvent>();
            public string Cursor;
            public bool HasMore = true;
            public bool Loading;
            public bool Asked;
            public string Error;
        }

        private readonly CompassUi _ui;
        private readonly MemoryConnection _memory;
        private readonly GeoSession _session;
        private readonly PlaceFeed _feed;
        private readonly CompassMedia _media;
        private readonly PhotoViewer _viewer;
        private readonly TrailRibbon _ribbon;
        private readonly Action _home;
        private readonly Action _settings;
        private readonly Action<Place> _showOnGround;
        private readonly Action<DateTime, DateTime> _onlyThisDay;

        private Page _page;
        private int _shownVersion = -1;

        private List<ActivityDay> _days;
        private string _daysError;
        private bool _daysLoading;
        private int _daysRequest;
        private int _daysPage;

        private readonly Dictionary<DateTime, DayEvents> _dayEvents = new Dictionary<DateTime, DayEvents>();
        private DateTime _day;
        private int _eventsPage;

        // The last answer, where it was asked and its partial error: it is "here" only while the user is still there.
        private HereBefore _here;
        private GeoPoint? _hereAt;
        private string _hereError;
        private bool _hereLoading;
        private int _hereRequest;
        private int _herePage;
        // Why the last ask failed, and where: it is not asked again there by itself (Refresh asks again).
        private string _hereFailure;
        private GeoPoint? _hereFailedAt;

        private string _trailNote;
        private int _trailRequest;

        public HistoryPages(CompassUi ui, MemoryConnection memory, GeoSession session, PlaceFeed feed, CompassMedia media, PhotoViewer viewer,
            TrailRibbon ribbon, Action home, Action settings, Action<Place> showOnGround = null, Action<DateTime, DateTime> onlyThisDay = null)
        {
            _showOnGround = showOnGround;
            _onlyThisDay = onlyThisDay;
            _ui = ui;
            _memory = memory;
            _session = session;
            _feed = feed;
            _media = media;
            _viewer = viewer;
            _ribbon = ribbon;
            _home = home;
            _settings = settings;
        }

        /// <summary>Today, as the device's clock and time zone have it (tests leave it).</summary>
        public Func<DateTime> Today = () => DateTime.Today;

        /// <summary>The days the History page has (null until Memory answered).</summary>
        public IReadOnlyList<ActivityDay> Days => _days;

        /// <summary>The trail's state, as the History and Trail pages say it.</summary>
        public string TrailNote => _trailNote;

        public TrailRibbon Ribbon => _ribbon;

        /// <summary>Forgets every answer (Refresh): the next page asks Memory again.</summary>
        public void ForgetAnswers()
        {
            _daysRequest++;
            _daysLoading = false;
            _days = null;
            _daysError = null;
            _dayEvents.Clear();
            ForgetHere();
        }

        private void ForgetHere()
        {
            _hereRequest++;
            _hereLoading = false;
            _here = null;
            _hereAt = null;
            _hereError = null;
            _hereFailure = null;
            _hereFailedAt = null;
        }

        // ---- The days ----------------------------------------------------------------------------------------------------

        public void ShowHistory()
        {
            if (!_memory.IsConfigured)
            {
                ShowNotConfigured();
                return;
            }
            if (_days == null && !_daysLoading && _daysError == null) LoadDaysAsync().Forget();

            var screen = new CompassUi.Screen { Title = "History" };
            var lines = new List<string>();
            if (_days == null)
            {
                lines.Add(_daysLoading
                    ? "Asking your Memory about the last " + MemoryHistory.HistoryDays + " days…"
                    : "Your Memory did not answer: " + _daysError);
            }
            else
            {
                lines.Add(_days.Count == 0
                    ? "No events in your Memory in the last " + MemoryHistory.HistoryDays + " days."
                    : "Days with events in the last " + MemoryHistory.HistoryDays + " days. Pick one to see where you were.");
                if (_daysError != null) lines.Add("Part of the answer failed: " + _daysError);
                int pages = PageCount(_days.Count);
                _daysPage = Mathf.Clamp(_daysPage, 0, pages - 1);
                foreach (ActivityDay day in _days.Skip(_daysPage * PerPage).Take(PerPage))
                {
                    ActivityDay d = day;
                    screen.List.Add((d.Date.ToString("ddd d MMM", CultureInfo.InvariantCulture) + " · " + Count(d.Count, "event"), () =>
                    {
                        _eventsPage = 0;
                        ShowDay(d.Date);
                    }));
                }
                if (pages > 1) lines.Add(string.Format(CultureInfo.InvariantCulture, "Page {0} of {1}, newest first.", _daysPage + 1, pages));
            }
            if (_trailNote != null) lines.Add(_trailNote);
            screen.Body = string.Join("\n", lines);

            screen.Actions.Add(("Here, before", () =>
            {
                _herePage = 0;
                ShowHereBefore();
            }));
            screen.Actions.Add(("Trail", ShowTrail));
            if (_days != null && _daysPage > 0) screen.Actions.Add(("Newer", () =>
            {
                _daysPage--;
                ShowHistory();
            }));
            if (_days != null && _daysPage < PageCount(_days.Count) - 1) screen.Actions.Add(("Older", () =>
            {
                _daysPage++;
                ShowHistory();
            }));
            screen.Actions.Add(("Refresh", () =>
            {
                ForgetAnswers();
                ShowHistory();
            }));
            screen.Actions.Add(("Back", Leave));
            Show(Page.Days, screen);
        }

        private void ShowNotConfigured()
        {
            var screen = new CompassUi.Screen
            {
                Title = "History",
                Body = MemoryWords.NotConfigured,
            };
            screen.Actions.Add(("Settings", _settings));
            screen.Actions.Add(("Back", Leave));
            Show(Page.Days, screen);
        }

        private async Task LoadDaysAsync()
        {
            int request = ++_daysRequest;
            _daysLoading = true;
            DateTime today = Today().Date;
            MemoryAnswer<List<ActivityDay>> answer = await _memory.ActivityDaysAsync(today.AddDays(-(MemoryHistory.HistoryDays - 1)), today);
            if (request != _daysRequest) return;
            _daysLoading = false;
            if (answer.HasValue)
            {
                _days = answer.Value;
                _daysError = answer.Error;
            }
            else
            {
                _daysError = Explain(answer);
            }
            if (Still(Page.Days)) ShowHistory();
        }

        // ---- A day's events ------------------------------------------------------------------------------------------------

        public void ShowDay(DateTime day)
        {
            _day = day.Date;
            DayEvents cache = DayCache(_day);
            if (!cache.Asked && !cache.Loading) LoadDayAsync(_day).Forget();

            var screen = new CompassUi.Screen { Title = _day.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture) };
            var lines = new List<string>();
            if (!cache.Asked || (cache.Loading && cache.Events.Count == 0))
            {
                lines.Add("Asking your Memory for this day's places…");
            }
            else if (cache.Events.Count == 0)
            {
                lines.Add(cache.Error != null ? "Your Memory did not answer: " + cache.Error : "None of this day's events has a place.");
            }
            else
            {
                lines.Add(Count(cache.Events.Count, "event") + (cache.HasMore ? " so far" : string.Empty) + " with a place, in time order.");
                if (cache.Error != null) lines.Add("The next page failed: " + cache.Error);
            }
            int pages = PageCount(cache.Events.Count);
            _eventsPage = Mathf.Clamp(_eventsPage, 0, pages - 1);
            foreach (MemoryEvent e in cache.Events.Skip(_eventsPage * PerPage).Take(PerPage))
            {
                MemoryEvent ev = e;
                screen.List.Add((TimeOfDay(ev) + " · " + Short(ev.DisplayName, 26), () => ShowEvent(ev, () => ShowDay(_day), cache.Events)));
            }
            if (pages > 1) lines.Add(string.Format(CultureInfo.InvariantCulture, "Page {0} of {1}.", _eventsPage + 1, pages));
            if (_trailNote != null) lines.Add(_trailNote);
            screen.Body = string.Join("\n", lines);

            DateTime start = _day;
            screen.Actions.Add(("Trail of the day", () => DrawTrail("this day", start.ToUniversalTime(), start.AddDays(1).ToUniversalTime(),
                () => DayCache(start).Events, ShowDayAgain)));
            if (_eventsPage > 0) screen.Actions.Add(("Earlier", () =>
            {
                _eventsPage--;
                ShowDay(_day);
            }));
            bool lastLoadedPage = _eventsPage >= pages - 1;
            if (!lastLoadedPage) screen.Actions.Add(("Later", () =>
            {
                _eventsPage++;
                ShowDay(_day);
            }));
            else if (cache.Asked && cache.HasMore && cache.Events.Count > 0 && !cache.Loading) screen.Actions.Add(("More", () =>
            {
                LoadDayAsync(_day, advance: true).Forget();
            }));
            if (cache.Asked && cache.HasMore && cache.Events.Count == 0 && cache.Error != null && !cache.Loading) screen.Actions.Add(("Try again", () =>
            {
                LoadDayAsync(_day).Forget();
                ShowDay(_day);
            }));
            if (_onlyThisDay != null) screen.Actions.Add(("Only this day", () =>
            {
                // The Filters' memories, from local midnight to the next: the world shows this day's memories only.
                _onlyThisDay(start.ToUniversalTime(), start.AddDays(1).ToUniversalTime());
                _trailNote = "The world shows this day's memories only (Filters > Memories from).";
                ShowDay(_day);
            }));
            screen.Actions.Add(("Back", ShowHistory));
            Show(Page.Day, screen);
        }

        private void ShowDayAgain() => ShowDay(_day);

        private DayEvents DayCache(DateTime day)
        {
            if (!_dayEvents.TryGetValue(day.Date, out DayEvents cache))
            {
                cache = new DayEvents();
                _dayEvents[day.Date] = cache;
            }
            return cache;
        }

        /// <summary>The day's next page of events, from local midnight to the next.</summary>
        private async Task LoadDayAsync(DateTime day, bool advance = false)
        {
            DayEvents cache = DayCache(day);
            if (cache.Loading || (cache.Asked && !cache.HasMore)) return;
            cache.Loading = true;
            int before = cache.Events.Count;
            MemoryAnswer<EventPage> answer = await _memory.EventsBetweenAsync(day.ToUniversalTime(), day.AddDays(1).ToUniversalTime(), cache.Cursor);
            if (!_dayEvents.TryGetValue(day.Date, out DayEvents current) || cache != current) return;
            cache.Loading = false;
            cache.Asked = true;
            if (answer.HasValue)
            {
                cache.Events.AddRange(answer.Value.Events.Where(e => cache.Events.All(k => k.Id != e.Id)));
                cache.Cursor = answer.Value.EndCursor;
                cache.HasMore = answer.Value.HasNextPage && answer.Value.EndCursor != null;
                cache.Error = answer.Error;
            }
            else
            {
                // HasMore stays as it was, so the same page can be asked again (Try again, More). One failed page used to
                // end the day until Refresh, which forgets every day (code review, 2026-12-02).
                cache.Error = Explain(answer);
            }
            if (advance && cache.Events.Count > before) _eventsPage = before / PerPage;
            if (Still(Page.Day) && _day == day.Date) ShowDay(day);
        }

        // ---- An event's card -----------------------------------------------------------------------------------------------

        /// <summary>
        /// An event's card: what, when, where and from which source, with its thumbnail. Photos opens the viewer on its
        /// picture, with the other pictures of <paramref name="siblings"/> (the day's or the place's) before and after it.
        /// </summary>
        public void ShowEvent(MemoryEvent e, Action back, IReadOnlyList<MemoryEvent> siblings = null)
        {
            var screen = new CompassUi.Screen { Title = Short(e.DisplayName, 40), Body = Describe(e) };
            if (e.HasPicture)
            {
                screen.PictureExpected = true;
                screen.Actions.Add(("Photos", () => ShowEventPhotos(e, siblings, () => ShowEvent(e, back, siblings))));
            }
            Place pin = e.ToPlace(_memory.ServerUrl);
            if (pin != null && _showOnGround != null) screen.Actions.Add(("Show on the ground", () => _showOnGround(pin)));
            screen.Actions.Add(("Back", back));
            Show(Page.Event, screen);
            if (e.HasPicture) LoadThumbnailAsync(e, _ui.ScreenVersion).Forget();
        }

        private async Task LoadThumbnailAsync(MemoryEvent e, int version)
        {
            Texture2D picture = await _media.MemoryPictureAsync(_memory, e.ThumbnailLink, CompassMedia.ThumbnailPixels);
            if (_ui.ScreenVersion == version) _ui.SetPicture(picture);
        }

        /// <summary>The card's text: when, where (and how far from here), from which source.</summary>
        public string Describe(MemoryEvent e)
        {
            var lines = new List<string>();
            if (e.TimeUnknown || !e.StartUtc.HasValue)
            {
                lines.Add("When: date unknown");
            }
            else
            {
                DateTime start = e.StartUtc.Value.ToLocalTime();
                string when = start.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture);
                if (e.EndUtc.HasValue && e.EndUtc.Value > e.StartUtc.Value)
                {
                    DateTime end = e.EndUtc.Value.ToLocalTime();
                    when += end.Date == start.Date ? "–" + end.ToString("HH:mm", CultureInfo.InvariantCulture)
                                                   : " to " + end.ToString("d MMM, HH:mm", CultureInfo.InvariantCulture);
                }
                lines.Add("When: " + when);
            }
            string where = e.LocationName;
            if (e.HasLocation)
            {
                string at = string.Format(CultureInfo.InvariantCulture, "{0:0.00000}, {1:0.00000}", e.LatitudeDeg.Value, e.LongitudeDeg.Value);
                where = string.IsNullOrEmpty(where) ? at : where;
                GeoPoint? here = _session.DevicePosition;
                if (here.HasValue)
                {
                    double d = Geodesy.HaversineDistanceM(here.Value.LatitudeDeg, here.Value.LongitudeDeg, e.LatitudeDeg.Value, e.LongitudeDeg.Value);
                    where += " (" + Geodesy.FormatDistance(d) + " from here)";
                }
            }
            lines.Add("Where: " + (string.IsNullOrEmpty(where) ? "no place" : where));
            var from = new List<string>();
            if (!string.IsNullOrEmpty(e.SourceSystem)) from.Add(e.SourceSystem);
            if (!string.IsNullOrEmpty(e.EventType)) from.Add(e.EventType);
            lines.Add("Source: " + (from.Count > 0 ? string.Join(" · ", from) : "your Memory"));
            if (e.IsVideo) lines.Add("A video: the picture is its poster frame.");
            return string.Join("\n", lines);
        }

        private void ShowEventPhotos(MemoryEvent e, IReadOnlyList<MemoryEvent> siblings, Action back)
        {
            List<MemoryEvent> withPictures = (siblings ?? new[] { e }).Where(s => s.HasPicture).ToList();
            if (!withPictures.Contains(e)) withPictures.Insert(0, e);
            List<PhotoItem> items = withPictures.Select(s => PhotoItem.FromMemory(s, _memory, _media)).ToList();
            _page = Page.Photos;
            _viewer.Show("Photos", items, withPictures.IndexOf(e), back);
        }

        // ---- Here, before ----------------------------------------------------------------------------------------------------

        private static string KnownPlaces(List<NearPlace> places) => string.Join(", ", places.Select(p =>
            p.Name + (double.IsNaN(p.DistanceM) ? string.Empty : " (" + Geodesy.FormatDistance(p.DistanceM) + ")")));

        public void ShowHereBefore()
        {
            if (!_memory.IsConfigured)
            {
                ShowNotConfigured();
                return;
            }
            GeoPoint? here = _session.DevicePosition;
            var screen = new CompassUi.Screen { Title = "Here, before" };
            if (!here.HasValue)
            {
                screen.Body = "Compass needs your position first: Position.";
                screen.Actions.Add(("Back", ShowHistory));
                Show(Page.HereBefore, screen);
                return;
            }
            // Asked again once the user has moved on, but not again where it just failed: the failure shows the page again,
            // and a Memory that keeps failing would be asked at every frame.
            if (HereAt(here.Value) == null && !_hereLoading && !FailedAt(here.Value)) LoadHereAsync(here.Value).Forget();
            // Read after asking: the answer can be in already.
            HereBefore known = HereAt(here.Value);
            bool failedHere = FailedAt(here.Value);

            var lines = new List<string>();
            if (known == null)
            {
                lines.Add(failedHere && !_hereLoading ? "Your Memory did not answer: " + _hereFailure : "Asking your Memory about this place…");
            }
            else
            {
                List<MemoryEvent> events = known.Events.Events;
                lines.Add(events.Count == 0
                    ? "No memories within " + Geodesy.FormatDistance(MemoryHistory.HereBeforeRadiusM) + " of here."
                    : "Memories within " + Geodesy.FormatDistance(MemoryHistory.HereBeforeRadiusM) + " of here, newest first" +
                      (known.Events.TotalCount > events.Count ? " (the newest " + events.Count + " of " + known.Events.TotalCount + ")" : "") + ".");
                // Memory's placesNear can answer with a place farther than the radius (its own area reaches here): such a
                // place is "nearby", not "here", or the page said "within 200m" and listed Marina Green 515 m away.
                var knownHere = known.Places.Where(p => double.IsNaN(p.DistanceM) || p.DistanceM <= MemoryHistory.HereBeforeRadiusM).Take(3).ToList();
                var knownNearby = known.Places.Where(p => !double.IsNaN(p.DistanceM) && p.DistanceM > MemoryHistory.HereBeforeRadiusM).Take(3).ToList();
                if (knownHere.Count > 0) lines.Add("Places you know here: " + KnownPlaces(knownHere) + ".");
                if (knownNearby.Count > 0) lines.Add((knownHere.Count > 0 ? "Nearby: " : "Places you know nearby: ") + KnownPlaces(knownNearby) + ".");
                if (_hereError != null) lines.Add("Part of the answer failed: " + _hereError);
                int pages = PageCount(events.Count);
                _herePage = Mathf.Clamp(_herePage, 0, pages - 1);
                foreach (MemoryEvent e in events.Skip(_herePage * PerPage).Take(PerPage))
                {
                    MemoryEvent ev = e;
                    screen.List.Add((DateOf(ev) + " · " + Short(ev.DisplayName, 22), () => ShowEvent(ev, ShowHereBefore, events)));
                }
                if (pages > 1) lines.Add(string.Format(CultureInfo.InvariantCulture, "Page {0} of {1}.", _herePage + 1, pages));
            }
            screen.Body = string.Join("\n", lines);

            screen.Actions.Add(("Photos here", ShowPhotosHere));
            if (known != null && _herePage > 0) screen.Actions.Add(("Newer", () =>
            {
                _herePage--;
                ShowHereBefore();
            }));
            if (known != null && _herePage < PageCount(known.Events.Events.Count) - 1) screen.Actions.Add(("Older", () =>
            {
                _herePage++;
                ShowHereBefore();
            }));
            screen.Actions.Add(("Refresh", () =>
            {
                ForgetHere();
                ShowHereBefore();
            }));
            screen.Actions.Add(("Back", ShowHistory));
            Show(Page.HereBefore, screen);
        }

        /// <summary>The last answer when it was asked for where the user is now (within half the radius), else null.</summary>
        private HereBefore HereAt(GeoPoint here) => _here != null && _hereAt.HasValue && Near(_hereAt.Value, here) ? _here : null;

        /// <summary>Whether the last ask failed for where the user is now.</summary>
        private bool FailedAt(GeoPoint here) => _hereFailedAt.HasValue && Near(_hereFailedAt.Value, here);

        private static bool Near(GeoPoint a, GeoPoint b) => Geodesy.HaversineDistanceM(a, b) <= MemoryHistory.HereBeforeRadiusM / 2;

        private async Task LoadHereAsync(GeoPoint here)
        {
            int request = ++_hereRequest;
            _hereLoading = true;
            MemoryAnswer<HereBefore> answer = await _memory.HereBeforeAsync(here);
            if (request != _hereRequest) return;
            _hereLoading = false;
            if (answer.HasValue)
            {
                _here = answer.Value;
                _hereAt = here;
                _hereError = answer.Error;
                _hereFailure = null;
                _hereFailedAt = null;
            }
            else
            {
                // The last answer keeps the place it was asked for. Moved here on a failure, the old place's memories read
                // as "within 200m of here", and it was never asked again (code review, 2026-12-02).
                _hereFailure = Explain(answer);
                _hereFailedAt = here;
            }
            if (Still(Page.HereBefore)) ShowHereBefore();
        }

        /// <summary>
        /// The photos of this place: Memory's pictures from "Here, before", then the lead images of the nearest Wikipedia
        /// articles within <see cref="WikipediaPhotoRadiusM"/>, each with its credit and link.
        /// </summary>
        public void ShowPhotosHere()
        {
            var screen = new CompassUi.Screen { Title = "Photos here", Body = "Gathering photos from your Memory" + (_media.UseWikipedia ? " and Wikipedia…" : "…") };
            screen.Actions.Add(("Back", ShowHereBefore));
            Show(Page.Photos, screen);
            GatherPhotosAsync(_ui.ScreenVersion).Forget();
        }

        private async Task GatherPhotosAsync(int version)
        {
            var items = new List<PhotoItem>();
            GeoPoint? here = _session.DevicePosition;
            // Only an answer for where the user is now: another place's photos are not "here".
            HereBefore known = here.HasValue ? HereAt(here.Value) : null;
            if (known != null)
                items.AddRange(known.Events.Events.Where(e => e.HasPicture).Select(e => PhotoItem.FromMemory(e, _memory, _media)));
            if (here.HasValue && _media.UseWikipedia)
            {
                List<Place> articles = _feed.Places()
                    .Where(p => p.Source == PlaceSource.Wikipedia)
                    .Select(p => (place: p, distance: Geodesy.HaversineDistanceM(here.Value.LatitudeDeg, here.Value.LongitudeDeg, p.LatitudeDeg, p.LongitudeDeg)))
                    .Where(p => p.distance <= WikipediaPhotoRadiusM)
                    .OrderBy(p => p.distance)
                    .Take(WikipediaPhotos)
                    .Select(p => p.place)
                    .ToList();
                WikiSummary[] summaries = await Task.WhenAll(articles.Select(a => _media.WikipediaSummaryAsync(a.Name, _feed.Language)));
                items.AddRange(summaries.Where(s => s != null && !string.IsNullOrEmpty(s.ThumbnailUrl)).Select(s => PhotoItem.FromWikipedia(s, _media)));
            }
            if (_ui.ScreenVersion != version) return;
            if (items.Count == 0)
            {
                var none = new CompassUi.Screen { Title = "Photos here", Body = "No photos near here yet: none of your memories here has one, and " +
                    (_media.UseWikipedia ? "no Wikipedia article nearby has a picture." : "Wikipedia is off.") };
                none.Actions.Add(("Back", ShowHereBefore));
                Show(Page.Photos, none);
                return;
            }
            _page = Page.Photos;
            _viewer.Show("Photos here", items, 0, ShowHereBefore);
        }

        // ---- The trail --------------------------------------------------------------------------------------------------------

        public void ShowTrail()
        {
            var screen = new CompassUi.Screen { Title = "Your trail" };
            var lines = new List<string>
            {
                "Pick a time to draw where you went, on the ground around you, from your Memory's position history (at most " +
                MemoryHistory.MaxTrailPoints.ToString("N0", CultureInfo.InvariantCulture) + " points).",
            };
            if (_trailNote != null) lines.Add(_trailNote);
            screen.Body = string.Join("\n", lines);
            foreach (var (label, span) in new[]
                     {
                         ("Last hour", TimeSpan.FromHours(1)), ("Last 24 hours", TimeSpan.FromHours(24)), ("Last 7 days", TimeSpan.FromDays(7)),
                         ("Last 30 days", TimeSpan.FromDays(30)),
                     })
            {
                string what = label.ToLowerInvariant();
                TimeSpan s = span;
                screen.List.Add((label, () =>
                {
                    DateTime end = DateTime.UtcNow;
                    DrawTrail(what, end - s, end, null, ShowTrail);
                }));
            }
            if (_ribbon != null && _ribbon.IsShown) screen.Actions.Add(("Hide trail", () =>
            {
                HideTrail();
                ShowTrail();
            }));
            screen.Actions.Add(("Back", ShowHistory));
            Show(Page.Trail, screen);
        }

        public void HideTrail()
        {
            _trailRequest++;
            _ribbon?.Hide();
            _feed.Put(FeedSource, new List<Place>());
            _trailNote = null;
        }

        /// <summary>
        /// Asks for the trail between two instants and draws it; the window's events with a place become pins (those of
        /// <paramref name="events"/> when given, else the newest page of them).
        /// </summary>
        private void DrawTrail(string what, DateTime startUtc, DateTime endUtc, Func<List<MemoryEvent>> events, Action reshow)
        {
            if (!_memory.IsConfigured)
            {
                ShowNotConfigured();
                return;
            }
            HideTrail();
            _trailNote = "Asking your Memory for your trail for " + what + "…";
            reshow();
            DrawTrailAsync(what, startUtc, endUtc, events, reshow, _ui.ScreenVersion, _trailRequest).Forget();
        }

        private async Task DrawTrailAsync(string what, DateTime startUtc, DateTime endUtc, Func<List<MemoryEvent>> events,
            Action reshow, int version, int request)
        {
            MemoryAnswer<Trail> answer = await _memory.TrailAsync(startUtc, endUtc);
            if (request != _trailRequest) return;
            if (!answer.HasValue)
            {
                _trailNote = "Your trail for " + what + " could not be had: " + Explain(answer);
            }
            else if (answer.Value.Points.Count < 2)
            {
                _trailNote = "Your Memory has no trail for " + what + ".";
            }
            else
            {
                // Publish the line and pins together, only for the latest window and sign-in.
                List<MemoryEvent> pins = events?.Invoke();
                string pinError = null;
                if (pins == null || pins.Count == 0)
                {
                    MemoryAnswer<EventPage> page = await _memory.NewestEventsBetweenAsync(startUtc, endUtc);
                    if (request != _trailRequest) return;
                    pins = page.HasValue ? page.Value.Events : new List<MemoryEvent>();
                    if (!page.HasValue) pinError = " Event pins unavailable: " + Explain(page);
                }
                Trail trail = answer.Value;
                _ribbon?.Show(trail.Points);
                _trailNote = string.Format(CultureInfo.InvariantCulture, "Showing your trail for {0}: {1:N0} points{2}{3}.", what, trail.Points.Count,
                    trail.BucketSeconds > 0 ? ", each " + Duration(trail.BucketSeconds) : string.Empty,
                    trail.Truncated ? " (there were more than one page holds)" : string.Empty);
                if (!_session.Estimate.IsPlaced) _trailNote += " It shows once Compass has your position and north.";
                _trailNote += pinError;
                _feed.Put(FeedSource, pins.Select(e => e.ToPlace(_memory.ServerUrl)).Where(p => p != null).ToList());
            }
            if (_ui.ScreenVersion == version) reshow();
        }

        // ---- Helpers -----------------------------------------------------------------------------------------------------------

        /// <summary>Leaves History for Home.</summary>
        private void Leave()
        {
            _page = Page.None;
            _home?.Invoke();
        }

        private void Show(Page page, CompassUi.Screen screen)
        {
            _page = page;
            _ui.Show(screen);
            _shownVersion = _ui.ScreenVersion;
        }

        /// <summary>True while the panel still shows the page an answer was for (nothing else was opened since).</summary>
        private bool Still(Page page) => _page == page && _ui.ScreenVersion == _shownVersion;

        private string Explain<T>(MemoryAnswer<T> answer) => MemoryWords.Explain(answer, _memory);

        private static int PageCount(int count) => Mathf.Max(1, (count + PerPage - 1) / PerPage);

        private static string Count(int n, string what) =>
            n.ToString("N0", CultureInfo.InvariantCulture) + " " + what + (n == 1 ? string.Empty : "s");

        private static string TimeOfDay(MemoryEvent e) =>
            e.TimeUnknown || !e.StartUtc.HasValue ? "--:--" : e.StartUtc.Value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        private static string DateOf(MemoryEvent e) =>
            e.TimeUnknown || !e.StartUtc.HasValue ? "Date unknown" : e.StartUtc.Value.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);

        private static string Duration(int seconds)
        {
            if (seconds < 120) return seconds + " s";
            if (seconds < 7200) return (seconds / 60) + " min";
            return (seconds / 3600) + " h";
        }

        internal static string Short(string text, int max) =>
            string.IsNullOrEmpty(text) || text.Length <= max ? text : text.Substring(0, max - 1) + "…";
    }
}
