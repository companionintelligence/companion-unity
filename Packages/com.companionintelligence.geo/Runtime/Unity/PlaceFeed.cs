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
    /// fails, as Compass does, so one busy server never blanks the world. Overpass gets at most two queries in flight and
    /// Compass's backoff when it is busy.
    /// </summary>
    public sealed class PlaceFeed
    {
        private readonly Dictionary<string, List<Place>> _lastGood = new Dictionary<string, List<Place>>();
        private readonly Dictionary<string, string> _status = new Dictionary<string, string>();
        private readonly OverpassBackoff _backoff = new OverpassBackoff();
        private Task _refresh;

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

        /// <summary>Where the last refresh was centred.</summary>
        public GeoPoint? LastCentre { get; private set; }

        public DateTime LastRefreshUtc { get; private set; }

        public bool IsRefreshing => _refresh != null && !_refresh.IsCompleted;

        /// <summary>Raised on Unity's main thread when a refresh has finished.</summary>
        public event Action Changed;

        /// <summary>Every source's last good places, merged by id.</summary>
        public List<Place> Places()
        {
            var byId = new Dictionary<string, Place>();
            foreach (List<Place> list in _lastGood.Values)
            {
                foreach (Place p in list) byId[p.Id] = p;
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

        private async Task RunAsync(GeoPoint centre, CancellationToken cancel)
        {
            var tasks = new List<Task>();
            if (UseWikipedia) tasks.Add(WikipediaAsync(centre, cancel));
            if (UseOverpass && OverpassParts != null && OverpassParts.Count > 0) tasks.Add(OverpassAsync(centre, cancel));
            if (Memory != null && Memory.IsConfigured) tasks.Add(MemoriesAsync(centre, cancel));
            await Task.WhenAll(tasks);
            Changed?.Invoke();
        }

        private async Task WikipediaAsync(GeoPoint centre, CancellationToken cancel)
        {
            string url = WikipediaGeoSearch.BuildUrl(centre.LatitudeDeg, centre.LongitudeDeg, Math.Min(RadiusM * 2, WikipediaGeoSearch.MaxRadiusM),
                WikipediaGeoSearch.DefaultLimit, Language);
            WebReply reply = await GeoWeb.GetAsync(url, cancel);
            if (!reply.Ok)
            {
                Keep("Wikipedia", reply.Describe());
                return;
            }
            PlaceResult result = WikipediaGeoSearch.Parse(reply.Body, Language);
            if (!result.Ok) Keep("Wikipedia", result.Error);
            else Store("Wikipedia", result.Places);
        }

        private async Task OverpassAsync(GeoPoint centre, CancellationToken cancel)
        {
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
            _backoff.OnRefresh(busy, failed, DateTime.UtcNow);

            async Task Worker()
            {
                while (queue.Count > 0)
                {
                    Overpass.Part part = queue.Dequeue();
                    string key = "OpenStreetMap " + part.ToString().ToLowerInvariant();
                    string query = Overpass.BuildQuery(part, centre.LatitudeDeg, centre.LongitudeDeg, RadiusM);
                    WebReply reply = await GeoWeb.PostAsync(Overpass.Endpoint, query, "text/plain; charset=utf-8", cancel);
                    if (!reply.Ok)
                    {
                        failed++;
                        if (reply.NetworkError != null || Overpass.IsBusyStatus(reply.Status)) busy = true;
                        Keep(key, reply.Describe());
                        continue;
                    }
                    PlaceResult result = Overpass.Parse(reply.Body);
                    if (!result.Ok)
                    {
                        failed++;
                        busy = true;
                        Keep(key, result.Error);
                    }
                    else
                    {
                        Store(key, result.Places);
                    }
                }
            }
        }

        private async Task MemoriesAsync(GeoPoint centre, CancellationToken cancel)
        {
            MemoriesResult result = await Memory.MemoriesAsync(centre.LatitudeDeg, centre.LongitudeDeg, RadiusM, MemoriesSinceUtc, MemoriesUntilUtc,
                MemoryEventTypes, cancel);
            if (!result.Ok && result.Places.Count == 0)
            {
                Keep("Memories", result.Error);
                return;
            }
            Store("Memories", result.Places);
            if (result.Truncated)
            {
                _status["Memories"] = result.Places.Count + " (the newest " + CiServerMemories.PinLimit + " of " + result.TotalPins + " pins)";
            }
        }

        private void Store(string source, List<Place> places)
        {
            _lastGood[source] = places;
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
