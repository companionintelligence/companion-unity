using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Companion.Core.Settings;
using Companion.Geo.Places;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// What Compass shows: which sources (the user's memories, Wikipedia, and OpenStreetMap's nature, infrastructure and
    /// buildings), which categories (<see cref="SelectionOptions.Categories"/>), how far (0.5 to 20 km), which memories
    /// (a time range, and kinds of event). Kept in the shared settings store (<see cref="ConfigOverrides.Store"/>:
    /// PlayerPrefs on a device), so they last between launches.
    /// </summary>
    public sealed class CompassFilters
    {
        public const string SourcesKey = "Companion.Compass.Filter.Sources";
        public const string CategoriesKey = "Companion.Compass.Filter.Categories";
        public const string RadiusKey = "Companion.Compass.Filter.RadiusKm";
        public const string MemoriesFromKey = "Companion.Compass.Filter.MemoriesFrom";
        public const string EventTypesKey = "Companion.Compass.Filter.EventTypes";

        /// <summary>The settings keys the filters use, all of them.</summary>
        public static readonly IReadOnlyList<string> Keys = new[] { SourcesKey, CategoriesKey, RadiusKey, MemoriesFromKey, EventTypesKey };

        public enum Source
        {
            Memories,
            Wikipedia,
            OsmNature,
            OsmInfrastructure,
            OsmBuildings,
        }

        public enum TimeRange
        {
            Any,
            Year,
            Month,
            Week,
            Day,
            /// <summary>A range from History (a day picked there).</summary>
            Custom,
        }

        /// <summary>The radii offered, kilometres.</summary>
        public static readonly IReadOnlyList<double> RadiiKm = new[] { 0.5, 1, 2, 5, 10, 20 };

        public const double MinRadiusKm = 0.5, MaxRadiusKm = 20;

        /// <summary>The OpenStreetMap categories each part carries (Overpass's classification).</summary>
        public static readonly IReadOnlyDictionary<Source, string[]> OsmCategories = new Dictionary<Source, string[]>
        {
            { Source.OsmNature, new[] { PlaceCategories.Mountains, PlaceCategories.Lakes, PlaceCategories.Parks } },
            { Source.OsmInfrastructure, new[] { PlaceCategories.Cities, PlaceCategories.Airports, PlaceCategories.Medical } },
            { Source.OsmBuildings, new[] { PlaceCategories.Buildings, PlaceCategories.History } },
        };

        private readonly HashSet<Source> _sources = new HashSet<Source>((Source[])Enum.GetValues(typeof(Source)));

        public CompassFilters(double defaultRadiusKm = 5)
        {
            DefaultRadiusKm = ClampRadius(defaultRadiusKm);
            RadiusKm = DefaultRadiusKm;
        }

        public double DefaultRadiusKm { get; }

        public IReadOnlyCollection<Source> Sources => _sources;

        /// <summary>The categories shown; null shows them all.</summary>
        public HashSet<string> Categories { get; private set; }

        public double RadiusKm { get; private set; }

        public double RadiusM => RadiusKm * 1000;

        public TimeRange MemoriesFrom { get; private set; } = TimeRange.Any;

        /// <summary>The range History gave (<see cref="TimeRange.Custom"/>), UTC.</summary>
        public DateTime? CustomStartUtc { get; private set; }
        public DateTime? CustomEndUtc { get; private set; }

        /// <summary>The kinds of memory shown ("photo", "visited", …); null shows them all.</summary>
        public HashSet<string> EventTypes { get; private set; }

        /// <summary>Raised when anything changes, after it is saved.</summary>
        public event Action Changed;

        // ---- Changes ---------------------------------------------------------------------------------------------------

        public bool Has(Source source) => _sources.Contains(source);

        public void Toggle(Source source)
        {
            if (!_sources.Remove(source)) _sources.Add(source);
            Commit();
        }

        /// <summary>Turns one service's sources on or off together (OpenStreetMap has three).</summary>
        public void Set(bool on, params Source[] sources)
        {
            foreach (Source source in sources)
            {
                if (on) _sources.Add(source);
                else _sources.Remove(source);
            }
            Commit();
        }

        public bool ShowsCategory(string category) => Categories == null || Categories.Contains(category);

        public void ToggleCategory(string category)
        {
            if (Categories == null) Categories = new HashSet<string>(PlaceCategories.All, StringComparer.Ordinal);
            if (!Categories.Remove(category)) Categories.Add(category);
            if (PlaceCategories.All.All(Categories.Contains)) Categories = null;
            Commit();
        }

        public void ShowAllCategories()
        {
            Categories = null;
            Commit();
        }

        public void SetRadius(double km)
        {
            RadiusKm = ClampRadius(km);
            Commit();
        }

        public void SetMemoriesFrom(TimeRange range)
        {
            MemoriesFrom = range == TimeRange.Custom && !CustomStartUtc.HasValue ? TimeRange.Any : range;
            Commit();
        }

        /// <summary>Memories from a range History picked (a day): <see cref="TimeRange.Custom"/>.</summary>
        public void SetCustomRange(DateTime startUtc, DateTime endUtc)
        {
            CustomStartUtc = startUtc.ToUniversalTime();
            CustomEndUtc = endUtc.ToUniversalTime();
            MemoriesFrom = TimeRange.Custom;
            Commit();
        }

        public bool ShowsEventType(string type) => EventTypes == null || (type != null && EventTypes.Contains(type));

        /// <summary>Turns a kind of memory on or off among <paramref name="known"/> (all of them on again is no filter).</summary>
        public void ToggleEventType(string type, IReadOnlyCollection<string> known)
        {
            if (EventTypes == null) EventTypes = new HashSet<string>(known ?? new string[0], StringComparer.Ordinal);
            if (!EventTypes.Remove(type)) EventTypes.Add(type);
            if (known != null && known.All(EventTypes.Contains)) EventTypes = null;
            Commit();
        }

        public void ShowAllEventTypes()
        {
            EventTypes = null;
            Commit();
        }

        // A chosen day and event types belong to the previous Memory. Keep the general display preferences.
        internal bool ForgetMemory()
        {
            if (EventTypes == null && !CustomStartUtc.HasValue) return false;
            EventTypes = null;
            CustomStartUtc = null;
            CustomEndUtc = null;
            if (MemoriesFrom == TimeRange.Custom) MemoriesFrom = TimeRange.Any;
            Commit();
            return true;
        }

        /// <summary>Every filter back to showing everything, at the default radius.</summary>
        public void Reset()
        {
            foreach (Source s in Enum.GetValues(typeof(Source))) _sources.Add(s);
            Categories = null;
            RadiusKm = DefaultRadiusKm;
            MemoriesFrom = TimeRange.Any;
            CustomStartUtc = null;
            CustomEndUtc = null;
            EventTypes = null;
            Commit();
        }

        // ---- What they let through ------------------------------------------------------------------------------------------

        /// <summary>The start of the memories' time range, UTC; null for any time.</summary>
        public DateTime? MemoriesSinceUtc(DateTime nowUtc)
        {
            switch (MemoriesFrom)
            {
                case TimeRange.Year: return nowUtc.AddYears(-1);
                case TimeRange.Month: return nowUtc.AddMonths(-1);
                case TimeRange.Week: return nowUtc.AddDays(-7);
                case TimeRange.Day: return nowUtc.AddDays(-1);
                case TimeRange.Custom: return CustomStartUtc;
                default: return null;
            }
        }

        /// <summary>The end of the memories' time range, UTC; null for up to now.</summary>
        public DateTime? MemoriesUntilUtc => MemoriesFrom == TimeRange.Custom ? CustomEndUtc : null;

        /// <summary>The Overpass parts to ask for.</summary>
        public IReadOnlyCollection<Overpass.Part> OverpassParts
        {
            get
            {
                var parts = new List<Overpass.Part>();
                if (Has(Source.OsmNature)) parts.Add(Overpass.Part.Nature);
                if (Has(Source.OsmInfrastructure)) parts.Add(Overpass.Part.Infrastructure);
                if (Has(Source.OsmBuildings)) parts.Add(Overpass.Part.Buildings);
                return parts;
            }
        }

        /// <summary>
        /// Whether a place gets through: its source (an OpenStreetMap place by its part's categories), its category, and a
        /// memory's time and kind. Places the user knows (not events) have no time, so a time range leaves them in.
        /// </summary>
        public bool Accepts(Place place, DateTime nowUtc)
        {
            if (place == null) return false;
            switch (place.Source)
            {
                case PlaceSource.Memory:
                    if (!Has(Source.Memories)) return false;
                    break;
                case PlaceSource.Wikipedia:
                    if (!Has(Source.Wikipedia)) return false;
                    break;
                case PlaceSource.OpenStreetMap:
                    Source? part = OsmPartOf(place.Category);
                    if (part.HasValue && !Has(part.Value)) return false;
                    break;
            }
            if (!ShowsCategory(place.Category)) return false;
            return MatchesMemoryFilters(place, nowUtc);
        }

        internal bool MatchesMemoryFilters(Place place, DateTime nowUtc)
        {
            if (place.Source == PlaceSource.Memory && IsEvent(place))
            {
                DateTime? since = MemoriesSinceUtc(nowUtc), until = MemoriesUntilUtc;
                if ((since.HasValue || until.HasValue) && !place.WhenUtc.HasValue) return false;
                if (since.HasValue && place.WhenUtc.Value < since.Value) return false;
                if (until.HasValue && place.WhenUtc.Value >= until.Value) return false;
                if (EventTypes != null && !ShowsEventType(place.Kind)) return false;
            }
            return true;
        }

        /// <summary>A memory that is an event (from mapPins or search), rather than a place the user knows.</summary>
        public static bool IsEvent(Place place) => place.Id.StartsWith("ciserver_event_", StringComparison.Ordinal);

        public static Source? OsmPartOf(string category)
        {
            foreach (KeyValuePair<Source, string[]> part in OsmCategories)
            {
                if (part.Value.Contains(category)) return part.Key;
            }
            return null;
        }

        // ---- Words ------------------------------------------------------------------------------------------------------

        public static string Name(Source source)
        {
            switch (source)
            {
                case Source.Memories: return "Memories";
                case Source.Wikipedia: return "Wikipedia";
                case Source.OsmNature: return "OSM nature";
                case Source.OsmInfrastructure: return "OSM infrastructure";
                default: return "Buildings and local services";
            }
        }

        public static string CategoryName(string category)
        {
            switch (category)
            {
                case PlaceCategories.Memories: return "Memories";
                case PlaceCategories.Wikipedia: return "Wikipedia";
                case PlaceCategories.Mountains: return "Peaks";
                case PlaceCategories.Lakes: return "Lakes";
                case PlaceCategories.Cities: return "Towns";
                case PlaceCategories.Parks: return "Parks";
                case PlaceCategories.History: return "Historic";
                case PlaceCategories.Medical: return "Hospitals";
                case PlaceCategories.Airports: return "Airports";
                case PlaceCategories.Buildings: return "Buildings";
                default: return category;
            }
        }

        public string TimeName()
        {
            switch (MemoriesFrom)
            {
                case TimeRange.Year: return "the past year";
                case TimeRange.Month: return "the past month";
                case TimeRange.Week: return "the past week";
                case TimeRange.Day: return "the past day";
                case TimeRange.Custom:
                    return CustomStartUtc.HasValue
                        ? CustomStartUtc.Value.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture) +
                          (CustomEndUtc.HasValue && (CustomEndUtc.Value - CustomStartUtc.Value).TotalHours > 24.5
                              ? " to " + CustomEndUtc.Value.ToLocalTime().AddSeconds(-1).ToString("d MMM yyyy", CultureInfo.InvariantCulture)
                              : string.Empty)
                        : "a range from History";
                default: return "any time";
            }
        }

        public static string RadiusName(double km) =>
            km < 1 ? (km * 1000).ToString("0", CultureInfo.InvariantCulture) + " m" : km.ToString("0.#", CultureInfo.InvariantCulture) + " km";

        /// <summary>One line per filter, for the Filters page.</summary>
        public string Describe()
        {
            var lines = new List<string>
            {
                "Sources: " + (_sources.Count == 5 ? "all" : _sources.Count == 0 ? "none" : string.Join(", ", _sources.OrderBy(s => s).Select(Name))),
                "Categories: " + (Categories == null ? "all" : Categories.Count == 0 ? "none" : string.Join(", ", PlaceCategories.All.Where(Categories.Contains).Select(CategoryName))),
                "Within " + RadiusName(RadiusKm),
                "Memories from " + TimeName() + (EventTypes == null ? string.Empty : ", kinds: " + (EventTypes.Count == 0 ? "none" : string.Join(", ", EventTypes.OrderBy(t => t)))),
            };
            return string.Join("\n", lines);
        }

        /// <summary>
        /// The credit the places ask for (ODbL for OpenStreetMap; Wikipedia's CC BY-SA): every source that is on, and the
        /// source of every place on show whatever the filters say (<paramref name="shown"/>). A selected place keeps its pin
        /// and Search lists every place fetched, so an OpenStreetMap place could show with the layers off and no credit
        /// (code review, 2026-12-02).
        /// </summary>
        public string Attribution(IEnumerable<PlaceSource> shown = null)
        {
            bool wikipedia = Has(Source.Wikipedia), osm = OverpassParts.Count > 0, memory = Has(Source.Memories);
            if (shown != null)
            {
                foreach (PlaceSource source in shown)
                {
                    if (source == PlaceSource.Wikipedia) wikipedia = true;
                    else if (source == PlaceSource.OpenStreetMap) osm = true;
                    else if (source == PlaceSource.Memory) memory = true;
                }
            }
            var parts = new List<string>();
            if (wikipedia) parts.Add("Wikipedia");
            if (osm) parts.Add("© OpenStreetMap contributors");
            if (memory) parts.Add("your Memory");
            return parts.Count == 0 ? "No place sources on (Filters)" : "Places from " + JoinAnd(parts);
        }

        private static string JoinAnd(List<string> parts) =>
            parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[parts.Count - 1];

        // ---- Keeping them ---------------------------------------------------------------------------------------------------

        /// <summary>The filters kept in the settings store, or these defaults where there are none (or they do not parse).</summary>
        public void Load()
        {
            string sources = ConfigOverrides.GetOverride(SourcesKey);
            if (sources != null)
            {
                _sources.Clear();
                foreach (string s in Split(sources))
                {
                    if (Enum.TryParse(s, true, out Source parsed)) _sources.Add(parsed);
                }
                if (sources.Trim() == "none") _sources.Clear();
            }
            string categories = ConfigOverrides.GetOverride(CategoriesKey);
            Categories = categories == null ? null : new HashSet<string>(Split(categories).Where(c => PlaceCategories.All.Contains(c)), StringComparer.Ordinal);
            if (categories != null && categories.Trim() == "none") Categories = new HashSet<string>(StringComparer.Ordinal);
            if (double.TryParse(ConfigOverrides.GetOverride(RadiusKey), NumberStyles.Float, CultureInfo.InvariantCulture, out double km)) RadiusKm = ClampRadius(km);
            string from = ConfigOverrides.GetOverride(MemoriesFromKey);
            if (from != null)
            {
                string[] parts = from.Split('|');
                if (Enum.TryParse(parts[0], true, out TimeRange range)) MemoriesFrom = range;
                if (range == TimeRange.Custom && parts.Length == 3 && TryIso(parts[1], out DateTime start) && TryIso(parts[2], out DateTime end))
                {
                    CustomStartUtc = start;
                    CustomEndUtc = end;
                }
                else if (range == TimeRange.Custom)
                {
                    MemoriesFrom = TimeRange.Any;
                }
            }
            string types = ConfigOverrides.GetOverride(EventTypesKey);
            EventTypes = types == null ? null : new HashSet<string>(Split(types), StringComparer.Ordinal);
            if (types != null && types.Trim() == "none") EventTypes = new HashSet<string>(StringComparer.Ordinal);
        }

        private void Commit()
        {
            bool all = _sources.Count == Enum.GetValues(typeof(Source)).Length;
            ConfigOverrides.SetOverride(SourcesKey, all ? null : _sources.Count == 0 ? "none" : string.Join(",", _sources.OrderBy(s => s)));
            ConfigOverrides.SetOverride(CategoriesKey, Categories == null ? null : Categories.Count == 0 ? "none" : string.Join(",", Categories.OrderBy(c => c, StringComparer.Ordinal)));
            ConfigOverrides.SetOverride(RadiusKey, Math.Abs(RadiusKm - DefaultRadiusKm) < 1e-9 ? null : RadiusKm.ToString("R", CultureInfo.InvariantCulture));
            ConfigOverrides.SetOverride(MemoriesFromKey, MemoriesFrom == TimeRange.Any ? null
                : MemoriesFrom == TimeRange.Custom ? "Custom|" + Iso(CustomStartUtc.Value) + "|" + Iso(CustomEndUtc ?? CustomStartUtc.Value.AddDays(1))
                : MemoriesFrom.ToString());
            ConfigOverrides.SetOverride(EventTypesKey, EventTypes == null ? null : EventTypes.Count == 0 ? "none" : string.Join(",", EventTypes.OrderBy(t => t, StringComparer.Ordinal)));
            Changed?.Invoke();
        }

        private static IEnumerable<string> Split(string text) =>
            text.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0 && s != "none");

        private static double ClampRadius(double km) => double.IsNaN(km) ? 5 : Math.Max(MinRadiusKm, Math.Min(MaxRadiusKm, km));

        private static string Iso(DateTime utc) => utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        private static bool TryIso(string text, out DateTime utc)
        {
            bool ok = DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
            if (ok) utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            return ok;
        }
    }
}
