using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Companion.Core.UI;
using Companion.Geo;
using Companion.Geo.History;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Search and a place's card. A search matches the names of the places around the user (every source the feed has,
    /// whatever the filters show) and asks the user's Memory for events at places of that name (<c>search(places)</c>,
    /// within the filters' radius, time range and kinds). Each result says how far the place is and in which direction;
    /// picking one selects it (its pin is highlighted, the guide arrow turns to it) and opens its card. The card has the place's source,
    /// distance, bearing and picture, and actions for alignment, photos and clearing the selection.
    /// </summary>
    public sealed class SearchPages
    {
        public const int PerPage = 8;
        public const int MemoryResults = 20;

        /// <summary>A search result: a place, where it is from here, and how well its name matched.</summary>
        public sealed class Result
        {
            public Place Place;
            public double DistanceM;
            public double BearingDeg;
            /// <summary>3 the whole name, 2 its start, 1 a word's start, 0 a Memory result (Memory ranks those).</summary>
            public int Match;
            public bool FromMemory;
        }

        internal WalkingPages Walks { get; set; }
        private readonly CompassUi _ui;
        private readonly MemoryConnection _memory;
        private readonly GeoSession _session;
        private readonly PlaceFeed _feed;
        private readonly IEnumerable<PlaceLabel> _pins;
        private readonly CompassFilters _filters;
        private readonly CompassMedia _media;
        private readonly PhotoViewer _viewer;
        private readonly SystemKeyboard _keyboard;
        private Keyboard _hardware;
        private Action<char> _typed;
        private Action _submit, _delete, _redraw;
        private int _typingVersion = -1;

        internal void EndTyping()
        {
            if (_hardware != null && _typed != null) _hardware.onTextInput -= _typed;
            _hardware = null;
            _typed = null;
            _submit = _delete = _redraw = null;
            _typingVersion = -1;
        }

        internal void TickTyping()
        {
            if (_typed == null) return;
            if (_typingVersion != _ui.ScreenVersion) { EndTyping(); return; }
            var keyboard = !_ui.Minimised && Application.isFocused && !_keyboard.IsOpen ? Keyboard.current : null;
            if (keyboard != _hardware)
            {
                if (_hardware != null) _hardware.onTextInput -= _typed;
                _hardware = keyboard;
                if (keyboard != null) keyboard.onTextInput += _typed;
            }
            if (keyboard == null) return;
            if (keyboard.backspaceKey.wasPressedThisFrame) _delete();
            if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame) _submit();
        }
        private readonly Action _home;
        private readonly Action<Place> _select;
        private readonly Action _clear;
        private readonly Action<Place> _aim;

        private string _query;
        private readonly List<Result> _results = new List<Result>();
        private bool _memoryLoading;
        private int _request;
        private string _memoryNote;
        private int _page;
        private int _shownVersion = -1;
        private int _cardVersion = -1;
        private bool _cardPlaced;
        private string _cardDetails;
        private bool _onResults;

        internal SearchPages(CompassUi ui, MemoryConnection memory, GeoSession session, PlaceFeed feed, CompassFilters filters, CompassMedia media,
            PhotoViewer viewer, SystemKeyboard keyboard, Action home, Action<Place> select, Action clear, Action<Place> aim,
            IEnumerable<PlaceLabel> pins)
        {
            _ui = ui;
            _memory = memory;
            _session = session;
            _feed = feed;
            _pins = pins;
            _filters = filters;
            _media = media;
            _viewer = viewer;
            _keyboard = keyboard;
            _home = home;
            _select = select;
            _clear = clear;
            _aim = aim;
        }

        public string Query => _query;
        public IReadOnlyList<Result> Results => _results;

        /// <summary>The results while their page is on screen (they are credited in the status line); none otherwise.</summary>
        public IReadOnlyList<Result> ShownResults => _onResults && _ui.ScreenVersion == _shownVersion ? (IReadOnlyList<Result>)_results : NoResults;

        private static readonly Result[] NoResults = new Result[0];

        internal void ForgetResults()
        {
            EndTyping();
            _request++;
            _query = null;
            _results.Clear();
            _memoryNote = null;
            _memoryLoading = false;
            _onResults = false;
            _cardVersion = -1;
            _cardDetails = null;
            _page = 0;
            if (_keyboard.Field == "search") _keyboard.Close();
        }

        public void Open()
        {
            if (!_ui.Headset) Begin();
            else if (string.IsNullOrEmpty(_query)) ShowLetters();
            else ShowResults();
        }

        /// <summary>Use the system keyboard only when requested on a headset.</summary>
        public void Begin() => Begin(_query);

        private void Begin(string draft)
        {
            EndTyping();
            ShowResults();
            int version = _ui.ScreenVersion;
            if (!_keyboard.Open("search", draft ?? string.Empty, TouchScreenKeyboardType.Search, false, "Search places and memories",
                text => { if (_ui.ScreenVersion == version) Run(text); },
                text => { if (_ui.ScreenVersion == version) Preview(text); }))
            {
                if (_ui.Headset) ShowLetters(draft);
                else
                {
                    _memoryNote = "Keyboard unavailable. Choose Letters or Type to retry.";
                    ShowResults();
                }
            }
        }

        /// <summary>Searches for <paramref name="query"/>: the places around at once, then the user's Memory.</summary>
        public void Run(string query)
        {
            ForgetResults();
            _query = query == null ? null : query.Trim();
            if (string.IsNullOrEmpty(_query))
            {
                ShowResults();
                return;
            }
            GeoPoint? here = _session.DevicePosition;
            if (here.HasValue) _results.AddRange(LocalResults(here.Value));
            if (_memory.IsConfigured && here.HasValue)
            {
                _memoryLoading = true;
                SearchMemoryAsync(_query, here.Value).Forget();
            }
            else if (!_memory.IsConfigured && !_ui.Headset)
            {
                _memoryNote = "Your memories are not searched: set your Memory in Settings.";
            }
            ShowResults();
        }

        // Local labels can come from cached or still-loading feeds. Search hidden sources too, but apply
        // the same distance, time and Memory-kind limits to these results as to a live Memory query.
        private IEnumerable<Result> LocalResults(GeoPoint here, string query = null)
        {
            DateTime now = DateTime.UtcNow;
            return MatchPlaces(_feed.Places().Where(p => _filters.MatchesMemoryFilters(p, now)), query ?? _query, here)
                .Where(r => r.DistanceM <= _filters.RadiusM);
        }

        internal void RefreshLocalResults()
        {
            if (_typingVersion == _ui.ScreenVersion) { _redraw?.Invoke(); return; }
            if (_keyboard.Field == "search" || !_onResults || _ui.ScreenVersion != _shownVersion || string.IsNullOrEmpty(_query)) return;
            GeoPoint? here = _session.DevicePosition;
            if (!here.HasValue) return;
            var local = LocalResults(here.Value).ToList();
            var ids = new HashSet<string>(local.Select(r => r.Place.Id), StringComparer.Ordinal);
            local.AddRange(_results.Where(r => r.FromMemory && ids.Add(r.Place.Id)));
            _results.Clear();
            _results.AddRange(local);
            ShowResults();
        }

        public void ShowResults()
        {
            _onResults = true;
            var screen = new CompassUi.Screen { Title = string.IsNullOrEmpty(_query) ? "Search" : "Search: " + Short(_query, 28) };
            var lines = new List<string>();
            GeoPoint? here = _session.DevicePosition;
            if (string.IsNullOrEmpty(_query))
            {
                lines.Add(_ui.Headset ? "Choose Letters to search for a place or a memory."
                    : "Search the places around you and your memories by name: Type opens the keyboard.");
            }
            else if (!here.HasValue)
            {
                lines.Add("Compass needs your position to search around you: Position.");
            }
            else
            {
                lines.Add(_results.Count == 0
                    ? (_memoryLoading ? "Searching…" : "Nothing called that within " + CompassFilters.RadiusName(_filters.RadiusKm) + ".")
                    : Count(_results.Count) + (_memoryLoading ? " so far" : string.Empty) + (_ui.Headset ? " nearby" : ", nearest and best matches first. Pick one to see it."));
            }
            if (_memoryNote != null) lines.Add(_memoryNote);
            int pages = Mathf.Max(1, (_results.Count + PerPage - 1) / PerPage);
            _page = Mathf.Clamp(_page, 0, pages - 1);
            if (_ui.Headset && _results.Count <= 4) screen.ListColumns = 1;
            foreach (Result r in _results.Skip(_page * PerPage).Take(PerPage))
            {
                Result result = r;
                if (_ui.Headset && screen.ListColumns == 1)
                    screen.ListCategories[screen.List.Count] = result.Place.Category;
                screen.List.Add((Short(result.Place.Name, 16) + " · " + Where(result), () =>
                {
                    _select(result.Place);
                    ShowCard(result.Place, ShowResults);
                }));
            }
            if (pages > 1) lines.Add(string.Format(CultureInfo.InvariantCulture, "Page {0} of {1}.", _page + 1, pages));
            screen.Body = string.Join("\n", lines);

            if (!_ui.Headset || SystemKeyboard.IsSupported) screen.Actions.Add(("Type", Begin));
            screen.Actions.Add(("Letters", ShowLetters));
            if (_page > 0) screen.Actions.Add(("Previous", () =>
            {
                _page--;
                ShowResults();
            }));
            if (_page < pages - 1) screen.Actions.Add(("Next", () =>
            {
                _page++;
                ShowResults();
            }));
            screen.Actions.Add(("Back", () =>
            {
                _onResults = false;
                _home();
            }));
            _ui.Show(screen);
            _shownVersion = _ui.ScreenVersion;
        }

        // A headset can advertise a keyboard but never display its overlay. Keep a ray-operated
        // alternative available even when the platform reported success. Nothing is sent until Find.
        // Preview only already-loaded places. Memory receives a query only on explicit submission.
        private void Preview(string draft)
        {
            var here = _session.DevicePosition;
            string line = "Type a name or place · Find to search";
            if (here.HasValue && !string.IsNullOrWhiteSpace(draft))
            {
                var matches = LocalResults(here.Value, draft).Take(2).ToList();
                line = matches.Count == 0 ? "No nearby match yet · Find to search" :
                    string.Join("    ", matches.Select(m => Short(m.Place.Name, 16) + " · " + Geodesy.FormatDistance(m.DistanceM)));
            }
            string tail = draft ?? string.Empty;
            if (tail.Length > 35) tail = "…" + tail.Substring(StringInfo.ParseCombiningCharacters(tail).Last(i => i <= tail.Length - 32));
            _ui.SetBody(tail + "▏\n" + line);
        }

        private void ShowLetters() => ShowLetters(_query);

        private void ShowLetters(string text)
        {
            EndTyping();
            _keyboard.Close();
            _request++;
            _memoryLoading = false;
            _onResults = false;
            string draft = text ?? string.Empty;
            var screen = new CompassUi.Screen
            {
                Title = _ui.Headset && !_memory.IsConfigured ? "Search places" : "Search places and memories",
                ListColumns = 10, Primary = "Find",
            };
            void Draw() => Preview(draft);
            void Add(string value)
            {
                if (draft.Length + value.Length > 64) return;
                draft += value;
                Draw();
            }
            void Delete()
            {
                if (draft.Length == 0) return;
                int[] starts = StringInfo.ParseCombiningCharacters(draft);
                draft = draft.Substring(0, starts[starts.Length - 1]);
                Draw();
            }
            foreach (char key in "1234567890QWERTYUIOPASDFGHJKL'ZXCVBNM-.,")
                screen.List.Add((key.ToString(), () => Add(char.ToLowerInvariant(key).ToString())));
            screen.Actions.Add(("Space", () => Add(" ")));
            screen.Actions.Add(("Delete", Delete));
            screen.Actions.Add(("Clear", () => { draft = string.Empty; Draw(); }));
            if (SystemKeyboard.IsSupported) screen.Actions.Add(("Type", () => Begin(draft)));
            screen.Actions.Add(("Cancel", () =>
            {
                EndTyping();
                if (_ui.Headset && string.IsNullOrEmpty(_query)) _home();
                else ShowResults();
            }));
            screen.Actions.Add(("Find", () => Run(draft)));
            _ui.Show(screen);
            _typingVersion = _ui.ScreenVersion;
            _redraw = Draw;
            _delete = Delete;
            _submit = () => Run(draft);
            _typed = c =>
            {
                if (_ui.ScreenVersion == _typingVersion && !_ui.Minimised && !_keyboard.IsOpen &&
                    Application.isFocused && !char.IsControl(c)) Add(c.ToString());
            };
            Draw();
        }

        private async Task SearchMemoryAsync(string query, GeoPoint here)
        {
            int request = _request;
            DateTime now = DateTime.UtcNow;
            MemoryAnswer<EventPage> answer = await _memory.SearchAsync(query, here, _filters.RadiusM, _filters.MemoriesSinceUtc(now), _filters.MemoriesUntilUtc,
                _filters.EventTypes, MemoryResults);
            if (request != _request) return;
            _memoryLoading = false;
            if (answer.HasValue)
            {
                foreach (MemoryEvent e in answer.Value.Events)
                {
                    Place place = e.ToPlace(_memory.ServerUrl);
                    if (place == null || _results.Any(r => r.Place.Id == place.Id)) continue;
                    _results.Add(new Result
                    {
                        Place = place,
                        DistanceM = Geodesy.HaversineDistanceM(here.LatitudeDeg, here.LongitudeDeg, place.LatitudeDeg, place.LongitudeDeg),
                        BearingDeg = Geodesy.BearingDeg(here.LatitudeDeg, here.LongitudeDeg, place.LatitudeDeg, place.LongitudeDeg),
                        FromMemory = true,
                    });
                }
                if (answer.Error != null) _memoryNote = "Part of your Memory's answer failed: " + answer.Error;
            }
            else
            {
                _memoryNote = answer.IsUnauthenticated ? MemoryWords.Refused(_memory) : "Your Memory did not answer: " + answer.Error;
            }
            if (_onResults && _ui.ScreenVersion == _shownVersion) ShowResults();
        }

        /// <summary>
        /// The places whose name has every word of <paramref name="query"/> at the start of one of its words, best match
        /// first (the whole name, then its start, then any word's start), then nearest.
        /// </summary>
        public static List<Result> MatchPlaces(IEnumerable<Place> places, string query, GeoPoint here)
        {
            string[] words = Words(query);
            var results = new List<Result>();
            if (words.Length == 0) return results;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Place p in PlaceSelection.Deduplicate(places))
            {
                if (!seen.Add(p.Id)) continue;
                int match = Match(p.Name, words);
                if (match == 0) continue;
                results.Add(new Result
                {
                    Place = p,
                    Match = match,
                    DistanceM = Geodesy.HaversineDistanceM(here.LatitudeDeg, here.LongitudeDeg, p.LatitudeDeg, p.LongitudeDeg),
                    BearingDeg = Geodesy.BearingDeg(here.LatitudeDeg, here.LongitudeDeg, p.LatitudeDeg, p.LongitudeDeg),
                });
            }
            return results.OrderByDescending(r => r.Match).ThenBy(r => r.DistanceM).ToList();
        }

        private static int Match(string name, string[] words)
        {
            string[] nameWords = Words(name);
            if (nameWords.Length == 0) return 0;
            foreach (string w in words)
            {
                if (!nameWords.Any(n => n.StartsWith(w, StringComparison.Ordinal))) return 0;
            }
            string joinedName = string.Join(" ", nameWords), joinedQuery = string.Join(" ", words);
            if (joinedName == joinedQuery) return 3;
            if (joinedName.StartsWith(joinedQuery, StringComparison.Ordinal)) return 2;
            return 1;
        }

        /// <summary>Lower-case words of letters and digits, accents removed ("Café" matches "cafe").</summary>
        public static string[] Words(string text)
        {
            if (string.IsNullOrEmpty(text)) return new string[0];
            string decomposed = text.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
                if (category == UnicodeCategory.NonSpacingMark) continue;
                sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }
            return sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        // ---- A place's card ---------------------------------------------------------------------------------------------

        /// <summary>A place's card: what and where it is, its picture, and what to do with it.</summary>
        public void ShowCard(Place place, Action back)
        {
            _onResults = false;
            GeoPoint? here = _session.DevicePosition;
            var lines = new List<string> { SourceName(place) };
            if (here.HasValue)
            {
                double d = Geodesy.HaversineDistanceM(here.Value.LatitudeDeg, here.Value.LongitudeDeg, place.LatitudeDeg, place.LongitudeDeg);
                double b = Geodesy.BearingDeg(here.Value.LatitudeDeg, here.Value.LongitudeDeg, place.LatitudeDeg, place.LongitudeDeg);
                lines.Add(string.Format(CultureInfo.InvariantCulture, "{0} to the {1} ({2:0}°)", Geodesy.FormatDistance(d), CompassPoint(b), b));
            }
            if (!string.IsNullOrEmpty(place.Description) && place.Description != SourceName(place)) lines.Add(place.Description);
            if (_ui.Headset && place.AltitudeM.HasValue)
                lines.Add($"Elevation {place.AltitudeM.Value:0} m");
            _cardDetails = string.Join("\n", lines);
            _cardPlaced = _session.Estimate.IsPlaced;
            // The category's icon in its colour before the name, as on the place's card in the world.
            var screen = new CompassUi.Screen
            {
                Title = Short(place.Name, 40), Body = CardBody(), TitleIcon = PlaceStyle.Icon(place.Category),
                TitleIconColour = PlaceStyle.Colour(place.Category),
            };
            bool picture = place.Source == PlaceSource.Wikipedia || (place.Source == PlaceSource.Memory && CompassFilters.IsEvent(place) && _memory.IsConfigured);
            if (picture) screen.PictureExpected = true;
            if (_ui.Headset)
            {
                screen.Primary = GuideAction;
                screen.Actions.Add((GuideAction, () =>
                {
                    if (_session.Estimate.IsPlaced) _ui.Minimised = true;
                    else _home();
                }));
            }
            if (_ui.Headset)
            {
                if (Walks != null && WalkingPages.Public(place))
                    screen.Actions.Add(("Walk", () => Walks.Open(place, () => ShowCard(place, back))));
                screen.Actions.Add(("Nearby", () => ShowNearby(place, back)));
                screen.Actions.Add(("Details", () => ShowDetails(place, back)));
            }
            if (picture) screen.Actions.Add(("Photos", () => ShowPhotos(place, () => ShowCard(place, back))));
            if (_aim != null) screen.Actions.Add((_ui.Headset ? "Calibrate" : "Aim here", () => _aim(place)));
            screen.Actions.Add(("Clear", () =>
            {
                _clear();
                back();
            }));
            screen.Actions.Add(("Back", back));
            _ui.Show(screen);
            _cardVersion = _ui.ScreenVersion;
            if (picture) LoadCardPictureAsync(place, _ui.ScreenVersion).Forget();
        }

        private void ShowDetails(Place place, Action back, int offset = 0)
        {
            var details = new List<string> { SourceName(place) };
            if (!string.IsNullOrWhiteSpace(place.Description)) details.Add(Short(place.Description, 54));
            void Detail(string key, string value)
            {
                if (!string.IsNullOrWhiteSpace(value)) details.Add(key + "  " + Short(value.Replace('<', '‹').Replace('>', '›'), 44));
            }
            Detail("Address", place.Address);
            Detail("Hours", place.OpeningHours);
            Detail("Wheelchair", place.Wheelchair);
            Detail("Entry fee", place.Fee);
            Detail("Operator", place.Operator);
            var here = _session.DevicePosition;
            if (here.HasValue)
            {
                double distance = Geodesy.HaversineDistanceM(here.Value.LatitudeDeg, here.Value.LongitudeDeg, place.LatitudeDeg, place.LongitudeDeg);
                double bearing = Geodesy.BearingDeg(here.Value.LatitudeDeg, here.Value.LongitudeDeg, place.LatitudeDeg, place.LongitudeDeg);
                details.Add($"Direct distance  {Geodesy.FormatDistance(distance)}  ·  {CompassPoint(bearing)} {bearing:000}°");
                if (_session.ViewerBearingDeg is double view)
                {
                    float turn = Mathf.DeltaAngle((float)view, (float)bearing);
                    details.Add(Mathf.Abs(turn) < 6 ? "Straight ahead" : $"Turn {Mathf.Abs(turn):0}° {(turn > 0 ? "right" : "left")}");
                }
            }
            if (place.AltitudeM.HasValue) details.Add($"Elevation  {place.AltitudeM.Value:0} m");
            if (place.LowConfidence) details.Add("Original date unknown");
            else if (place.WhenUtc.HasValue) details.Add(place.WhenUtc.Value.ToLocalTime().ToString("d MMM yyyy HH:mm"));
            details.Add(string.Format(CultureInfo.InvariantCulture, "{0:F5}°,  {1:F5}°", place.LatitudeDeg, place.LongitudeDeg));
            var screen = new CompassUi.Screen { Title = Short(place.Name, 34), Body = string.Join("\n", details.Skip(offset).Take(6)) };
            if (offset > 0) screen.Actions.Add(("Previous", () => ShowDetails(place, back, offset - 6)));
            if (details.Count > offset + 6) screen.Actions.Add(("More", () => ShowDetails(place, back, offset + 6)));
            if (Walks != null && WalkingPages.Public(place))
                screen.Actions.Add(("Walk", () => Walks.Open(place, () => ShowDetails(place, back, offset))));
            screen.Actions.Add(("Back", () => ShowCard(place, back)));
            _ui.Show(screen);
        }

        // Compare locally visible places from the card, without disclosing a private pin to a routing service.
        private void ShowNearby(Place centre, Action back)
        {
            var screen = new CompassUi.Screen { Title = "Near " + Short(centre.Name, 26), ListColumns = 1 };
            var close = _pins
                .Where(label => label && label.isActiveAndEnabled && label.Place != null && label.Place.Id != centre.Id)
                .Select(label => label.Place)
                .Select(p => new { Place = p, Metres = Geodesy.HaversineDistanceM(centre.LatitudeDeg, centre.LongitudeDeg, p.LatitudeDeg, p.LongitudeDeg) })
                .OrderBy(item => item.Metres).ThenBy(item => item.Place.Id, StringComparer.Ordinal).Take(4);
            foreach (var other in close)
            {
                var target = other.Place;
                screen.ListCategories[screen.List.Count] = target.Category;
                screen.List.Add((Short(target.Name, 23) + " · " + Geodesy.FormatDistance(other.Metres), () =>
                {
                    _select(target);
                    ShowCard(target, back);
                }));
            }
            screen.Body = screen.List.Count == 0 ? "No other visible places. Try a wider radius in Filters." :
                "Straight-line distance from " + Short(centre.Name, 32);
            screen.Actions.Add(("Back", () => ShowCard(centre, back)));
            _ui.Show(screen);
        }

        private string GuideAction => _cardPlaced ? "Follow guide" : "Align on Home";

        private string CardBody() => _ui.Headset && _cardPlaced ? _cardDetails : _cardDetails + (_cardPlaced
            ? "\nThe arrow below your view points to it."
            : "\nSet your position and find north on Home to see the guide arrow.");

        // A recenter or a new fix can change placement while the card stays open. Keep the photo and actions intact.
        internal void UpdateGuideHint()
        {
            if (_cardVersion != _ui.ScreenVersion)
            {
                _cardDetails = null;
                return;
            }
            if (_cardPlaced == _session.Estimate.IsPlaced) return;
            var guide = _ui.Headset ? _ui.Actions.Find(GuideAction) : null;
            _cardPlaced = _session.Estimate.IsPlaced;
            if (guide != null)
            {
                guide.name = GuideAction;
                guide.GetComponent<IconButton>().SetLabel(GuideAction);
            }
            _ui.SetBody(CardBody());
        }

        private async Task LoadCardPictureAsync(Place place, int version)
        {
            Texture2D picture = null;
            if (place.Source == PlaceSource.Wikipedia)
            {
                WikiSummary summary = await _media.WikipediaSummaryAsync(place.Name, _feed.Language);
                picture = summary != null ? await _media.WikipediaPictureAsync(summary, CompassMedia.ThumbnailPixels) : null;
            }
            else
            {
                MemoryEvent e = await EventOf(place);
                if (_ui.ScreenVersion != version) return;
                if (e != null && e.HasPicture) picture = await _media.MemoryPictureAsync(_memory, e.ThumbnailLink, CompassMedia.ThumbnailPixels);
            }
            if (_ui.ScreenVersion == version) _ui.SetPicture(picture);
        }

        /// <summary>A memory pin's event, with its media (a map pin carries none).</summary>
        private async Task<MemoryEvent> EventOf(Place place)
        {
            const string prefix = "ciserver_event_";
            if (!place.Id.StartsWith(prefix, StringComparison.Ordinal)) return null;
            MemoryAnswer<MemoryEvent> answer = await _memory.EventAsync(place.Id.Substring(prefix.Length));
            return answer.HasValue ? answer.Value : null;
        }

        private void ShowPhotos(Place place, Action back)
        {
            var items = new List<PhotoItem>();
            if (place.Source == PlaceSource.Wikipedia)
            {
                items.Add(PhotoItem.FromWikipediaTitle(place.Name, _feed.Language, _media));
            }
            else
            {
                var item = new PhotoItem { Title = place.Name, Source = "From your Memory" };
                item.Load = async cancel =>
                {
                    MemoryEvent e = await EventOf(place);
                    if (cancel.IsCancellationRequested || e == null || !e.HasPicture) return null;
                    PhotoItem full = PhotoItem.FromMemory(e, _memory, _media);
                    item.Source = full.Source;
                    item.Detail = full.Detail;
                    return await full.Load(cancel);
                };
                items.Add(item);
            }
            _viewer.Show("Photos", items, 0, back);
        }

        // ---- Words ---------------------------------------------------------------------------------------------------------

        private static string Where(Result r) => Geodesy.FormatDistance(r.DistanceM) + " " + CompassPoint(r.BearingDeg);

        public static string SourceName(Place place)
        {
            switch (place.Source)
            {
                case PlaceSource.Memory: return CompassFilters.IsEvent(place) ? "A memory" : "A place you know";
                case PlaceSource.Wikipedia: return "Wikipedia";
                case PlaceSource.OpenStreetMap: return "OpenStreetMap · " + CompassFilters.CategoryName(place.Category);
                default: return "Your list";
            }
        }

        /// <summary>The 16-point compass name of a bearing: N, NNE, NE, …</summary>
        public static string CompassPoint(double bearingDeg)
        {
            string[] points = { "N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW" };
            int i = (int)Math.Floor(((bearingDeg % 360 + 360) % 360 + 11.25) / 22.5) % 16;
            return points[i];
        }

        private static string Count(int n) => n + (n == 1 ? " result" : " results");

        internal static string Short(string text, int max) =>
            string.IsNullOrEmpty(text) || text.Length <= max ? text : text.Substring(0, max - 1) + "…";
    }
}
