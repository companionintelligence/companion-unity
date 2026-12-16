using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Companion.Geo.History;
using Companion.Geo.Places;
using Companion.Geo.Unity;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// The Filters pages: what each filter is set to, and a page for each (sources, categories, radius, the memories' time
    /// range and their kinds). A filter that is on shows a check mark. Every change is kept at once
    /// (<see cref="CompassFilters"/>) and the world follows it.
    /// </summary>
    public sealed class FiltersPages
    {
        private readonly CompassUi _ui;
        private readonly CompassFilters _filters;
        private readonly MemoryConnection _memory;
        private readonly Action _home;
        private List<string> _kinds;
        private string _kindsNote;
        private bool _kindsLoading;
        private int _shownVersion = -1;
        private bool _onKinds;
        private const int KindsPerPage = 12;
        private int _kindsPage;

        public FiltersPages(CompassUi ui, CompassFilters filters, MemoryConnection memory, Action home)
        {
            _ui = ui;
            _filters = filters;
            _memory = memory;
            _home = home;
        }

        /// <summary>The kinds of memory Memory has (null until asked).</summary>
        public IReadOnlyList<string> Kinds => _kinds;

        internal void ForgetKinds()
        {
            _kinds = null;
            _kindsPage = 0;
            _kindsNote = null;
            _kindsLoading = false;
            _onKinds = false;
        }

        internal Action OpenLayers { get; set; }

        public void ShowFilters()
        {
            _onKinds = false;
            var screen = new CompassUi.Screen { Title = "Filters", Body = _ui.Headset ? _filters.Describe() : _filters.Describe() + "\n" + _filters.Attribution() + "." };
            screen.List.Add(("Sources", ShowSources));
            screen.List.Add(("Categories", ShowCategories));
            screen.List.Add(("Radius: " + CompassFilters.RadiusName(_filters.RadiusKm), ShowRadius));
            screen.List.Add(("Memories from: " + _filters.TimeName(), ShowTime));
            screen.List.Add(("Kinds of memory", ShowKinds));
            if (OpenLayers != null) screen.List.Add(("Sky & transport", OpenLayers));
            screen.Actions.Add(("Show everything", () =>
            {
                _filters.Reset();
                ShowFilters();
            }));
            screen.Actions.Add(("Back", _home));
            Show(screen);
        }

        public void ShowSources()
        {
            _onKinds = false;
            var screen = new CompassUi.Screen
            {
                Title = "Sources",
                Body = "Pick what Compass labels. Each source's credit stays on the status line while it is on.",
            };
            foreach (CompassFilters.Source source in Enum.GetValues(typeof(CompassFilters.Source)))
            {
                CompassFilters.Source s = source;
                if (_filters.Has(s)) screen.Checked.Add(screen.List.Count);
                screen.List.Add((CompassFilters.Name(s), () =>
                {
                    _filters.Toggle(s);
                    ShowSources();
                }));
            }
            screen.Actions.Add(("Back", ShowFilters));
            Show(screen);
        }

        public void ShowCategories()
        {
            _onKinds = false;
            var screen = new CompassUi.Screen { Title = "Categories", Body = "Pick the kinds of place to label." };
            foreach (string category in PlaceCategories.All)
            {
                string c = category;
                if (_filters.ShowsCategory(c)) screen.Checked.Add(screen.List.Count);
                // Each row shows its category's icon and colour, as the labels wear them: the filter is also the legend.
                screen.ListCategories[screen.List.Count] = c;
                screen.List.Add((CompassFilters.CategoryName(c), () =>
                {
                    _filters.ToggleCategory(c);
                    ShowCategories();
                }));
            }
            screen.Actions.Add(("All", () =>
            {
                _filters.ShowAllCategories();
                ShowCategories();
            }));
            screen.Actions.Add(("Back", ShowFilters));
            Show(screen);
        }

        public void ShowRadius()
        {
            _onKinds = false;
            var screen = new CompassUi.Screen { Title = "Radius", Body = "Label the places within this distance, and ask the sources this far around you." };
            foreach (double km in CompassFilters.RadiiKm)
            {
                double radius = km;
                if (Math.Abs(_filters.RadiusKm - radius) < 1e-9) screen.Checked.Add(screen.List.Count);
                screen.List.Add((CompassFilters.RadiusName(radius), () =>
                {
                    _filters.SetRadius(radius);
                    ShowRadius();
                }));
            }
            screen.Actions.Add(("Back", ShowFilters));
            Show(screen);
        }

        public void ShowTime()
        {
            _onKinds = false;
            var screen = new CompassUi.Screen
            {
                Title = "Memories from",
                Body = "Show memories from this time. A day picked in History (Only this day) is kept here too. Places you know stay.",
            };
            var ranges = new List<(CompassFilters.TimeRange range, string name)>
            {
                (CompassFilters.TimeRange.Any, "Any time"), (CompassFilters.TimeRange.Year, "The past year"),
                (CompassFilters.TimeRange.Month, "The past month"), (CompassFilters.TimeRange.Week, "The past week"),
                (CompassFilters.TimeRange.Day, "The past day"),
            };
            if (_filters.CustomStartUtc.HasValue)
            {
                ranges.Add((CompassFilters.TimeRange.Custom, "History: " + TimeOfCustom()));
            }
            foreach (var (range, name) in ranges)
            {
                CompassFilters.TimeRange r = range;
                if (_filters.MemoriesFrom == r) screen.Checked.Add(screen.List.Count);
                screen.List.Add((name, () =>
                {
                    _filters.SetMemoriesFrom(r);
                    ShowTime();
                }));
            }
            screen.Actions.Add(("Back", ShowFilters));
            Show(screen);
        }

        private string TimeOfCustom()
        {
            CompassFilters.TimeRange was = _filters.MemoriesFrom;
            // TimeName describes the custom range whichever range is in use.
            return was == CompassFilters.TimeRange.Custom ? _filters.TimeName() : CustomName();
        }

        private string CustomName() => _filters.CustomStartUtc.Value.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

        public void ShowKinds()
        {
            _onKinds = true;
            if (_kinds == null && !_kindsLoading && _kindsNote == null && _memory.IsConfigured) LoadKindsAsync().Forget();
            var screen = new CompassUi.Screen { Title = "Kinds of memory" };
            if (!_memory.IsConfigured)
            {
                screen.Body = "The kinds come from your Memory: set it in Settings.";
            }
            else if (_kinds == null)
            {
                screen.Body = _kindsLoading || _kindsNote == null ? "Asking your Memory which kinds it has…" : _kindsNote;
                if (_kindsNote != null) screen.Actions.Add(("Refresh", () =>
                {
                    _kindsNote = null;
                    ShowKinds();
                }));
            }
            else
            {
                screen.Body = _kinds.Count == 0 ? "Your Memory has no kinds of event yet." : "Pick the kinds of memory to show.";
                int pages = (_kinds.Count + KindsPerPage - 1) / KindsPerPage;
                if (pages > 1) screen.Body += $" Page {_kindsPage + 1} of {pages}.";
                foreach (string kind in _kinds.Skip(_kindsPage * KindsPerPage).Take(KindsPerPage))
                {
                    string k = kind;
                    if (_filters.ShowsEventType(k)) screen.Checked.Add(screen.List.Count);
                    screen.List.Add((SearchPages.Short(k, 22), () =>
                    {
                        _filters.ToggleEventType(k, _kinds);
                        ShowKinds();
                    }));
                }
                if (_kindsPage > 0) screen.Actions.Add(("Previous", () => { _kindsPage--; ShowKinds(); }));
                if (_kindsPage + 1 < pages) screen.Actions.Add(("Next", () => { _kindsPage++; ShowKinds(); }));
            }
            screen.Actions.Add(("All", () =>
            {
                _filters.ShowAllEventTypes();
                ShowKinds();
            }));
            screen.Actions.Add(("Back", ShowFilters));
            Show(screen);
        }

        private async Task LoadKindsAsync()
        {
            int generation = _memory.Generation;
            _kindsLoading = true;
            MemoryAnswer<List<string>> answer = await _memory.EventTypesAsync();
            if (generation != _memory.Generation) return;
            _kindsLoading = false;
            if (answer.HasValue) _kinds = answer.Value;
            else if (answer.IsUnauthenticated) _kindsNote = MemoryWords.Refused(_memory);
            // A Portal sign-in reads history, not the list of kinds (eventTypes is outside its scope): the time filters still apply.
            else if (answer.IsForbidden && _memory.UsesPortalSignIn) _kindsNote = MemoryWords.OutsideTheSignIn("The list of kinds");
            else _kindsNote = "Your Memory did not answer: " + answer.Error;
            if (_onKinds && _ui.ScreenVersion == _shownVersion) ShowKinds();
        }

        private void Show(CompassUi.Screen screen)
        {
            _ui.Show(screen);
            _shownVersion = _ui.ScreenVersion;
        }
    }
}
