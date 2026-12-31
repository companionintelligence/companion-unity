using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Companion.Geo.Places;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// The places around the user from Wikipedia GeoSearch, Overpass (OpenStreetMap, in Compass's three parts) and the
    /// user's own CI-Server memories. Each source, and each Overpass part, keeps its last good answer when a refresh
    /// fails, as Compass does, so one busy server never blanks the world; so do the memories' places and pins, asked for
    /// apart (one may be refused while the other is not) and reported as one source, "Memories". Overpass gets at most two
    /// queries in flight, each asked of its servers in turn until one answers, and Compass's backoff when none does.
    /// Wikipedia and Overpass are asked around a rounded position (<see cref="Rounded"/>), the user's own server around the
    /// exact one.
    /// </summary>
    public sealed class PlaceFeed
    {
        private readonly Dictionary<string, List<Place>> _lastGood = new Dictionary<string, List<Place>>();
        private readonly Dictionary<string, string> _status = new Dictionary<string, string>();
        private readonly OverpassBackoff _backoff = new OverpassBackoff();
        // The Overpass server that answered last: asked first, so a server that is down costs its timeout once, not per query.
        private int _overpassServer;
        private int _memoryGeneration = -1;
        private int _positionGeneration;
        private Task _refresh;
        // The refresh owed to settings changed while another ran, and where it is centred.
        private Task _followUp;
        private GeoPoint _followUpCentre;

        /// <summary>The radius asked of Overpass, metres (Wikipedia's is capped at 10 km).</summary>
        public double RadiusM { get; set; } = 5000;

        public string Language { get; set; } = "en";

        /// <summary>Set to show the user's own memories; null leaves them out.</summary>
        public MemoryConnection Memory { get; set; }

        /// <summary>Memories newer than this; null for all of them.</summary>
        public DateTime? MemoriesSinceUtc { get; set; }

        /// <summary>Memories older than this; null for up to now.</summary>
        public DateTime? MemoriesUntilUtc { get; set; }

        /// <summary>The kinds of memory to ask for ("photo", "visited"); null for every kind.</summary>
        public IReadOnlyCollection<string> MemoryEventTypes { get; set; }

        public bool UseWikipedia { get; set; } = true;
        public bool UseOverpass { get; set; } = true;

        /// <summary>The OpenStreetMap parts to ask for (all three unless a filter says otherwise).</summary>
        public IReadOnlyCollection<Overpass.Part> OverpassParts { get; set; } = Overpass.Parts;

        /// <summary>The Overpass servers to ask, in turn (<see cref="Overpass.Servers"/> unless set, as tests do).</summary>
        public IReadOnlyList<string> OverpassServers { get; set; } = Overpass.Servers;

        /// <summary>Where the last refresh was centred.</summary>
        public GeoPoint? LastCentre { get; private set; }

        public DateTime LastRefreshUtc { get; private set; }

        public bool IsRefreshing => _refresh != null && !_refresh.IsCompleted;

        /// <summary>Advances as individual answers are accepted, even while another layer is still loading.</summary>
        public uint ResultsVersion { get; private set; }

        /// <summary>Raised on Unity's main thread when a refresh has finished.</summary>
        public event Action Changed;

        /// <summary>Every source's last good places, merged by id.</summary>
        public List<Place> Places()
        {
            var byId = new Dictionary<string, Place>();
            foreach (List<Place> list in _lastGood.Values)
            {
                foreach (Place p in list)
                {
                    if (Overpass.WithinAmenityRadius(p, LastCentre, RadiusM)) byId[p.Id] = p;
                }
            }
            return byId.Values.ToList();
        }

        /// <summary>
        /// Places from somewhere other than the feed's own sources (an app's own list, a test), kept as
        /// <paramref name="source"/>'s last good answer and shown with the others; <see cref="Changed"/> is raised.
        /// </summary>
        public void Put(string source, IEnumerable<Place> places)
        {
            if (string.IsNullOrEmpty(source)) throw new ArgumentException("a source name is needed", nameof(source));
            Store(source, places != null ? places.ToList() : new List<Place>());
            Changed?.Invoke();
        }

        /// <summary>One line per source: how many places, or why none.</summary>
        public string Describe() => string.Join("; ", _status.Select(kv => kv.Key + ": " + kv.Value));

        /// <summary>
        /// The short form for a status line: each source's count or why it failed, the OpenStreetMap layers as one source,
        /// and none of the sources named in <paramref name="leaveOut"/> (an app's own entries, such as a selected place).
        /// </summary>
        public string DescribeShort(params string[] leaveOut) => Summarize(_status, leaveOut);

        private const string OpenStreetMap = "OpenStreetMap";

        /// <summary>
        /// <see cref="DescribeShort"/> over any status entries (source name → a count, or "failed (why)…"):
        /// "Memories 54 · Wikipedia 50 · OpenStreetMap failed (Request timeout)". Layers that failed alike are named once;
        /// "OpenStreetMap 12, buildings failed (…)" when some answered.
        /// </summary>
        public static string Summarize(IEnumerable<KeyValuePair<string, string>> status, ICollection<string> leaveOut = null)
        {
            var order = new List<string>();
            var families = new Dictionary<string, List<(string layer, string value)>>();
            foreach (KeyValuePair<string, string> kv in status)
            {
                if (leaveOut != null && leaveOut.Contains(kv.Key)) continue;
                bool layer = kv.Key.StartsWith(OpenStreetMap + " ", StringComparison.Ordinal);
                string family = layer ? OpenStreetMap : kv.Key;
                if (!families.TryGetValue(family, out List<(string, string)> members))
                {
                    families[family] = members = new List<(string, string)>();
                    order.Add(family);
                }
                members.Add((layer ? kv.Key.Substring(OpenStreetMap.Length + 1) : kv.Key, kv.Value ?? string.Empty));
            }

            var parts = new List<string>();
            foreach (string family in order)
            {
                List<(string layer, string value)> members = families[family];
                if (members.Count == 1 && members[0].layer == family)
                {
                    parts.Add(family + " " + members[0].value);
                    continue;
                }
                var answered = members.Where(m => !IsFailure(m.value)).ToList();
                var segments = new List<string>();
                if (answered.Count > 0) segments.Add(answered.Sum(m => LeadingCount(m.value)).ToString(CultureInfo.InvariantCulture));
                foreach (IGrouping<string, (string layer, string value)> failure in members.Where(m => IsFailure(m.value)).GroupBy(m => m.value))
                {
                    List<string> layers = failure.Select(m => m.layer).ToList();
                    segments.Add(layers.Count == members.Count ? failure.Key : JoinAnd(layers) + " " + failure.Key);
                }
                parts.Add(family + " " + string.Join(", ", segments));
            }
            return string.Join(" · ", parts);
        }

        private static bool IsFailure(string value) => value.StartsWith("failed", StringComparison.Ordinal);

        private static int LeadingCount(string value)
        {
            int n = 0, i = 0;
            while (i < value.Length && char.IsDigit(value[i])) n = n * 10 + (value[i++] - '0');
            return n;
        }

        private static string JoinAnd(List<string> parts) =>
            parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[parts.Count - 1];

        /// <summary>Whether the user has moved far enough, or long enough has passed, for a new refresh.</summary>
        public bool NeedsRefresh(GeoPoint here, double moveM = 500, double maxAgeMinutes = 15)
        {
            if (IsRefreshing) return false;
            if (!LastCentre.HasValue) return true;
            if ((DateTime.UtcNow - LastRefreshUtc).TotalMinutes > maxAgeMinutes) return true;
            return Geodesy.HaversineDistanceM(LastCentre.Value, here) > moveM;
        }

        /// <summary>Starts a refresh unless one is running; the returned task finishes with it.</summary>
        public Task RefreshAsync(GeoPoint centre, CancellationToken cancel = default)
        {
            if (IsRefreshing) return _refresh;
            LastCentre = centre;
            LastRefreshUtc = DateTime.UtcNow;
            _refresh = RunAsync(centre, cancel);
            return _refresh;
        }

        /// <summary>
        /// A refresh with the settings as they are now, after a change (a filter, the Memory's key): it starts at once, or,
        /// while a refresh started with the old settings runs, once more as soon as that one ends. Asked again meanwhile, it
        /// still runs once, at the newest centre. The task finishes with the refresh that uses the new settings.
        /// <see cref="RefreshAsync"/> alone handed back the running refresh, so a change made during it was never asked
        /// for (code review, 2026-12-02).
        /// </summary>
        public Task RefreshAfterChangeAsync(GeoPoint centre, CancellationToken cancel = default)
        {
            if (!IsRefreshing) return RefreshAsync(centre, cancel);
            _followUpCentre = centre;
            if (_followUp == null || _followUp.IsCompleted) _followUp = FollowUpAsync(_refresh, cancel);
            return _followUp;
        }

        private async Task FollowUpAsync(Task running, CancellationToken cancel)
        {
            int position = _positionGeneration;
            try
            {
                await running;
            }
            catch (Exception)
            {
                // That refresh's own failure is for whoever awaits it; this one runs regardless.
            }
            // A change made while this follow-up's own refresh runs is owed another one after it.
            if (position != _positionGeneration) return;
            _followUp = null;
            if (cancel.IsCancellationRequested) return;
            // A refresh started after the change (by anyone) already uses the new settings: it is the one to wait for.
            await RefreshAsync(_followUpCentre, cancel);
        }

        private async Task RunAsync(GeoPoint centre, CancellationToken cancel)
        {
            var tasks = new List<Task>();
            if (UseWikipedia) tasks.Add(WikipediaAsync(centre, cancel));
            if (UseOverpass && OverpassParts != null && OverpassParts.Count > 0) tasks.Add(OverpassAsync(centre, cancel));
            if (Memory == null || !Memory.IsConfigured || Memory.Generation != _memoryGeneration)
            {
                // No memories to show, or another Memory or sign-in: what the old one read goes.
                ForgetMemories();
                _memoryGeneration = Memory?.Generation ?? -1;
            }
            if (Memory != null && Memory.IsConfigured) tasks.Add(MemoriesAsync(centre, cancel));
            await Task.WhenAll(tasks);
            Changed?.Invoke();
        }

        /// <summary>
        /// Where the public services are asked around: the position to three decimals, within 80 m of the true one, which is
        /// enough to list what is near.
        /// </summary>
        internal static GeoPoint Rounded(GeoPoint here) =>
            new GeoPoint(Math.Round(here.LatitudeDeg, 3), Math.Round(here.LongitudeDeg, 3), 0);

        private async Task WikipediaAsync(GeoPoint here, CancellationToken cancel)
        {
            GeoPoint centre = Rounded(here);
            int position = _positionGeneration;
            string url = WikipediaGeoSearch.BuildUrl(centre.LatitudeDeg, centre.LongitudeDeg, Math.Min(RadiusM * 2, WikipediaGeoSearch.MaxRadiusM),
                WikipediaGeoSearch.DefaultLimit, Language);
            WebReply reply = await GeoWeb.GetAsync(url, cancel);
            if (position != _positionGeneration) return;
            if (!reply.Ok)
            {
                Keep("Wikipedia", reply.Describe());
                return;
            }
            PlaceResult result = WikipediaGeoSearch.Parse(reply.Body, Language);
            if (!result.Ok) Keep("Wikipedia", result.Error);
            else Store("Wikipedia", result.Places);
        }

        private async Task OverpassAsync(GeoPoint here, CancellationToken cancel)
        {
            GeoPoint centre = Rounded(here);
            int position = _positionGeneration;
            if (_backoff.IsBlocked(DateTime.UtcNow))
            {
                Keep("OpenStreetMap", "Overpass is busy; asking again after " +
                                      _backoff.BlockedUntilUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture));
                return;
            }
            var queue = new Queue<Overpass.Part>(Overpass.Parts.Where(p => OverpassParts.Contains(p)));
            int failed = 0;
            bool busy = false;
            var workers = new List<Task>();
            for (int w = 0; w < Overpass.MaxQueriesInFlight; w++)
            {
                workers.Add(Worker());
            }
            await Task.WhenAll(workers);
            if (position == _positionGeneration) _backoff.OnRefresh(busy, failed, DateTime.UtcNow);

            async Task Worker()
            {
                while (queue.Count > 0)
                {
                    Overpass.Part part = queue.Dequeue();
                    string key = "OpenStreetMap " + part.ToString().ToLowerInvariant();
                    string query = Overpass.BuildQuery(part, centre.LatitudeDeg, centre.LongitudeDeg, RadiusM);
                    (PlaceResult result, bool unanswered) = await AskOverpassAsync(query, cancel, position);
                    if (position != _positionGeneration) return;
                    if (result.Ok)
                    {
                        Store(key, result.Places);
                        continue;
                    }
                    failed++;
                    if (unanswered) busy = true;
                    Keep(key, result.Error);
                }
            }
        }

        /// <summary>
        /// One part's query, asked of <see cref="OverpassServers"/> in turn from the one that answered last until one answers
        /// with places. A server that gives no answer, says it is busy, fails (5xx) or answers with nothing to read hands the
        /// query on to the next. Any other refusal (a 400, for the query itself) would be the same everywhere, so it is not
        /// asked again. <c>unanswered</c> is true when no server answered, which is when the feed backs off.
        /// </summary>
        private async Task<(PlaceResult result, bool unanswered)> AskOverpassAsync(string query, CancellationToken cancel, int position)
        {
            IReadOnlyList<string> servers = OverpassServers != null && OverpassServers.Count > 0 ? OverpassServers : Overpass.Servers;
            int first = _overpassServer < servers.Count ? _overpassServer : 0;
            var failures = new List<string>();
            for (int i = 0; i < servers.Count && !cancel.IsCancellationRequested; i++)
            {
                int server = (first + i) % servers.Count;
                WebReply reply = await GeoWeb.PostAsync(servers[server], query, "text/plain; charset=utf-8", cancel,
                    timeoutSeconds: Overpass.TimeoutSeconds);
                if (position != _positionGeneration) return (PlaceResult.Failed("position changed"), false);
                if (reply.Ok)
                {
                    PlaceResult result = Overpass.Parse(reply.Body);
                    if (result.Ok)
                    {
                        _overpassServer = server;
                        return (result, false);
                    }
                    failures.Add(result.Error);
                    continue;
                }
                if (reply.NetworkError == null && !Overpass.IsBusyStatus(reply.Status) && reply.Status < 500)
                    return (PlaceResult.Failed(reply.Describe()), false);
                failures.Add(reply.Describe());
            }
            return (PlaceResult.Failed(NoServerAnswered(failures, servers.Count)), true);
        }

        /// <summary>"Request timeout" from one server; "no server answered: Request timeout; HTTP 504" from several.</summary>
        private static string NoServerAnswered(List<string> failures, int servers)
        {
            if (failures.Count == 0) return "cancelled";
            string why = string.Join("; ", failures.Distinct());
            return servers > 1 ? "no server answered: " + why : why;
        }

        /// <summary>The source the user's memories are reported as.</summary>
        public const string MemoriesSource = "Memories";

        // The memories' places and pins keep their last good answers apart, under names no status line shows.
        private const string MemoryPlaces = "Memories: places";
        private const string MemoryPins = "Memories: pins";

        /// <summary>
        /// Drops the memories shown and their status, as when the user signs out or picks another Memory: what the old
        /// credentials read is not shown under the new ones. <see cref="Changed"/> is raised.
        /// </summary>
        public void ForgetMemories()
        {
            bool had = _lastGood.Remove(MemoryPlaces) | _lastGood.Remove(MemoryPins) | _status.Remove(MemoriesSource);
            if (had) Changed?.Invoke();
        }

        /// <summary>Forget nearby places and pending lookups based on a former account's paired position.</summary>
        public void ForgetPosition()
        {
            _positionGeneration++;
            _followUp = null;
            _followUpCentre = default;
            LastCentre = null;
            _lastGood.Clear();
            _status.Clear();
            Changed?.Invoke();
        }

        private async Task MemoriesAsync(GeoPoint centre, CancellationToken cancel)
        {
            int position = _positionGeneration;
            MemoryConnection memory = Memory;
            int generation = memory.Generation;
            Task<MemoriesResult> placesAsked = memory.PlacesNearAsync(centre.LatitudeDeg, centre.LongitudeDeg, RadiusM, cancel);
            Task<MemoriesResult> pinsAsked = memory.PinsAsync(centre.LatitudeDeg, centre.LongitudeDeg, RadiusM, MemoriesSinceUtc, MemoriesUntilUtc,
                MemoryEventTypes, cancel);
            MemoriesResult places = await placesAsked;
            MemoriesResult pins = await pinsAsked;
            // Signed out, or another Memory, while the answers were out: they belong to credentials no longer used.
            if (position != _positionGeneration || memory != Memory || generation != memory.Generation || !memory.IsConfigured) return;
            _status[MemoriesSource] = DescribeMemories(places, pins);
        }

        /// <summary>Keeps each half that answered and says how the memories stand: "54", "12; pins failed (why)".</summary>
        private string DescribeMemories(MemoriesResult places, MemoriesResult pins)
        {
            bool placesAnswered = KeepHalf(MemoryPlaces, places);
            bool pinsAnswered = KeepHalf(MemoryPins, pins);
            int shown = Count(MemoryPlaces) + Count(MemoryPins);
            string count = shown.ToString(CultureInfo.InvariantCulture);
            if (placesAnswered && pinsAnswered)
            {
                return pins.Truncated
                    ? count + " (the newest " + pins.Places.Count.ToString(CultureInfo.InvariantCulture) + " of " +
                      pins.TotalPins.ToString(CultureInfo.InvariantCulture) + " pins)"
                    : count;
            }
            if (!placesAnswered && !pinsAnswered)
            {
                string why = places.Error == pins.Error ? places.Error : places.Error + "; " + pins.Error;
                return "failed (" + why + ")" + (shown > 0 ? "; showing the last " + count : string.Empty);
            }
            bool placesFailed = !placesAnswered;
            int kept = Count(placesFailed ? MemoryPlaces : MemoryPins);
            return count + "; " + (placesFailed ? "places" : "pins") + " failed (" + (placesFailed ? places.Error : pins.Error) + ")" +
                   (kept > 0 ? ", showing the last " + kept.ToString(CultureInfo.InvariantCulture) : string.Empty);
        }

        /// <summary>True, keeping the places, when the half answered (in part, at least); false, keeping its last good answer, when not.</summary>
        private bool KeepHalf(string half, MemoriesResult result)
        {
            if (!result.Ok && result.Places.Count == 0) return false;
            _lastGood[half] = result.Places;
            ResultsVersion++;
            return true;
        }

        private int Count(string source) => _lastGood.TryGetValue(source, out List<Place> kept) ? kept.Count : 0;

        private void Store(string source, List<Place> places)
        {
            _lastGood[source] = places;
            ResultsVersion++;
            _status[source] = places.Count.ToString(CultureInfo.InvariantCulture);
        }

        private void Keep(string source, string why)
        {
            _status[source] = _lastGood.TryGetValue(source, out List<Place> kept)
                ? "failed (" + why + "); showing the last " + kept.Count
                : "failed (" + why + ")";
        }
    }
}
