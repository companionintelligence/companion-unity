using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Companion.Geo.History;
using Companion.Geo.Places;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// The user's CI-Server (Companion Memory): its address and credentials, and the GraphQL calls the geo package makes
    /// to it. Credentials are an API key (sent as <c>x-api-key</c>; CI-Server's GraphQL wants one with the Read-only
    /// capability and no scopes) or a sign-in token from a username and password (<c>Authorization: Bearer</c>, renewed
    /// from the login held in memory when it expires: it lasts five minutes). Nothing here is stored or logged: the app
    /// decides where an API key lives, and a password stays in memory only.
    /// <para>Media links (photos) are fetched from the server's <c>/static</c> route with no credentials at all, as Memory
    /// requires, and re-signed with <c>refreshMediaUrls</c> once they are old (<see cref="MediaLinks"/>).</para>
    /// </summary>
    public sealed class MemoryConnection
    {
        private string _token;
        private string _username;
        private string _password;
        private Task<bool> _signIn;

        public MemoryConnection(string serverUrl, string apiKey = null) => Configure(serverUrl, apiKey);

        /// <summary>Null when the address was not an absolute http(s) URL.</summary>
        public string ServerUrl { get; private set; }

        public string ApiKey { get; private set; }

        public bool IsConfigured => ServerUrl != null && (ApiKey != null || _username != null);

        /// <summary>What the last call found: "connected", "session expired", "refused: ...".</summary>
        public string Status { get; private set; } = "not used yet";

        /// <summary>The clock media links are dated by (tests move it on to see a link re-signed).</summary>
        public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        /// <summary>
        /// A new address or key (typed in the app's settings): every user of this connection uses them from the next call.
        /// A blank key leaves none; an unusable address leaves the connection unconfigured.
        /// </summary>
        public void Configure(string serverUrl, string apiKey)
        {
            string url = CiServerMemories.NormalizeServerUrl(serverUrl);
            string key = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
            if (url != ServerUrl || key != ApiKey) Status = "not used yet";
            ServerUrl = url;
            ApiKey = key;
        }

        /// <summary>Keeps a login in memory and signs in with it now.</summary>
        public Task<bool> SignInAsync(string username, string password, CancellationToken cancel = default)
        {
            _username = username;
            _password = password;
            return RenewAsync(cancel);
        }

        public void SignOut()
        {
            _username = null;
            _password = null;
            _token = null;
            Status = "signed out";
        }

        /// <summary>Places and memories around a point (Compass's query).</summary>
        public Task<MemoriesResult> MemoriesAsync(double latDeg, double lonDeg, double radiusM, DateTime? sinceUtc, CancellationToken cancel = default) =>
            MemoriesAsync(latDeg, lonDeg, radiusM, sinceUtc, null, null, cancel);

        /// <summary>Places and memories around a point, the memories within a time range and of the given kinds (null: all).</summary>
        public async Task<MemoriesResult> MemoriesAsync(double latDeg, double lonDeg, double radiusM, DateTime? sinceUtc, DateTime? untilUtc,
            IEnumerable<string> eventTypes, CancellationToken cancel = default)
        {
            WebReply reply = await GraphqlAsync(CiServerMemories.BuildMemoriesRequest(latDeg, lonDeg, radiusM, sinceUtc, CiServerMemories.PlaceLimit,
                CiServerMemories.PinLimit, untilUtc, eventTypes), cancel);
            if (!reply.Ok && reply.Body == null) return new MemoriesResult(null, 0, false, "CI-Server: " + reply.Describe(), null);
            MemoriesResult result = CiServerMemories.ParseMemories(reply.Body, ServerUrl);
            Status = result.Ok ? "connected" : result.IsUnauthenticated ? "session expired" : "refused: " + result.Error;
            return result;
        }

        /// <summary>The newest point of the user's own position trail since a time, if there is one.</summary>
        public async Task<(bool found, GeoPoint point, DateTime endUtc, string error)> LatestPositionAsync(DateTime sinceUtc, CancellationToken cancel = default)
        {
            WebReply reply = await GraphqlAsync(CiServerMemories.BuildLatestPositionRequest(sinceUtc), cancel);
            if (reply.Body == null) return (false, default, default, "CI-Server: " + reply.Describe());
            bool found = CiServerMemories.TryParseLatestPosition(reply.Body, out GeoPoint point, out DateTime end, out _, out string error);
            Status = error == null ? "connected" : "refused: " + error;
            return (found, point, end, error);
        }

        // ---- History (Companion Memory's search, timeline and trail) ---------------------------------------------------

        /// <summary>Days with events, newest first, from <paramref name="firstDay"/> to <paramref name="lastDay"/> inclusive.</summary>
        public Task<MemoryAnswer<List<ActivityDay>>> ActivityDaysAsync(DateTime firstDay, DateTime lastDay, CancellationToken cancel = default) =>
            QueryAsync(MemoryHistory.BuildActivityDaysRequest(firstDay, lastDay), MemoryHistory.ParseActivityDays, cancel);

        /// <summary>Events with a location between two instants, in time order; <paramref name="after"/> continues a page.</summary>
        public Task<MemoryAnswer<EventPage>> EventsBetweenAsync(DateTime startUtc, DateTime endUtc, string after, int first = MemoryHistory.PageSize,
            CancellationToken cancel = default)
        {
            DateTime issued = UtcNow();
            return QueryAsync(MemoryHistory.BuildDayEventsRequest(startUtc, endUtc, after, first), json => MemoryHistory.ParseEvents(json, issued), cancel);
        }

        /// <summary>The newest <paramref name="first"/> events with a location between two instants, newest first.</summary>
        public Task<MemoryAnswer<EventPage>> NewestEventsBetweenAsync(DateTime startUtc, DateTime endUtc, int first = MemoryHistory.PageSize,
            CancellationToken cancel = default)
        {
            DateTime issued = UtcNow();
            return QueryAsync(MemoryHistory.BuildDayEventsRequest(startUtc, endUtc, null, first, newestFirst: true),
                json => MemoryHistory.ParseEvents(json, issued), cancel);
        }

        /// <summary>Events near a point, newest first, and the places the user knows there ("Here, before").</summary>
        public Task<MemoryAnswer<HereBefore>> HereBeforeAsync(GeoPoint here, double radiusM = MemoryHistory.HereBeforeRadiusM, CancellationToken cancel = default)
        {
            DateTime issued = UtcNow();
            return QueryAsync(MemoryHistory.BuildHereBeforeRequest(here.LatitudeDeg, here.LongitudeDeg, radiusM),
                json => MemoryHistory.ParseHereBefore(json, issued), cancel);
        }

        /// <summary>Events with a place matching words, near a point, Memory's best matches first.</summary>
        public Task<MemoryAnswer<EventPage>> SearchAsync(string query, GeoPoint here, double radiusM, DateTime? sinceUtc = null, DateTime? untilUtc = null,
            IEnumerable<string> eventTypes = null, int first = 20, CancellationToken cancel = default)
        {
            DateTime issued = UtcNow();
            return QueryAsync(MemoryHistory.BuildSearchRequest(query, here.LatitudeDeg, here.LongitudeDeg, radiusM, sinceUtc, untilUtc, eventTypes, first),
                json => MemoryHistory.ParseEvents(json, issued), cancel);
        }

        /// <summary>The kinds of event the user's Memory has ("photo", "visited", …).</summary>
        public Task<MemoryAnswer<List<string>>> EventTypesAsync(CancellationToken cancel = default) =>
            QueryAsync(MemoryHistory.BuildEventTypesRequest(), MemoryHistory.ParseEventTypes, cancel);

        /// <summary>One event with its media (a map pin carries none).</summary>
        public Task<MemoryAnswer<MemoryEvent>> EventAsync(string id, CancellationToken cancel = default)
        {
            DateTime issued = UtcNow();
            return QueryAsync(MemoryHistory.BuildEventRequest(id), json => MemoryHistory.ParseEvent(json, issued), cancel);
        }

        /// <summary>The user's trail between two instants, at most <see cref="MemoryHistory.MaxTrailPoints"/> points.</summary>
        public Task<MemoryAnswer<Trail>> TrailAsync(DateTime startUtc, DateTime endUtc, int maxPoints = MemoryHistory.MaxTrailPoints,
            CancellationToken cancel = default) =>
            QueryAsync(MemoryHistory.BuildTrailRequest(startUtc, endUtc, maxPoints), MemoryHistory.ParseTrail, cancel);

        /// <summary>Fresh signatures for links that ran out, in order (null where the file is gone).</summary>
        public Task<MemoryAnswer<List<string>>> RefreshMediaUrlsAsync(IReadOnlyList<string> links, CancellationToken cancel = default) =>
            QueryAsync(MemoryHistory.BuildRefreshMediaRequest(links), MemoryHistory.ParseRefreshedLinks, cancel);

        /// <summary>
        /// A photo's bytes. The link is re-signed first when it is old, and once more if the server refuses it (a signature
        /// that ran out early, or a clock that is off). Fetched with no <c>Authorization</c> or key: Memory's static route
        /// refuses any request that carries credentials, and they have no business there.
        /// </summary>
        public async Task<WebReply> MediaAsync(MediaLink link, CancellationToken cancel = default)
        {
            if (link == null) return new WebReply(0, null, "no media link");
            if (MediaLinks.NeedsResign(link.IssuedUtc, UtcNow())) await ResignAsync(link, cancel);
            string url = MediaLinks.Resolve(ServerUrl, link.Value);
            if (url == null) return new WebReply(0, null, "the media link cannot be fetched from here");
            WebReply reply = await GeoWeb.GetBytesAsync(url, cancel);
            if ((reply.Status == 401 || reply.Status == 403) && await ResignAsync(link, cancel))
            {
                url = MediaLinks.Resolve(ServerUrl, link.Value);
                if (url != null) reply = await GeoWeb.GetBytesAsync(url, cancel);
            }
            return reply;
        }

        /// <summary>Re-signs one link in place; false when Memory would not (the file is gone, or the key is refused).</summary>
        private async Task<bool> ResignAsync(MediaLink link, CancellationToken cancel)
        {
            DateTime now = UtcNow();
            MemoryAnswer<List<string>> fresh = await RefreshMediaUrlsAsync(new[] { link.Value }, cancel);
            if (!fresh.HasValue || fresh.Value.Count == 0 || string.IsNullOrEmpty(fresh.Value[0])) return false;
            link.Resigned(fresh.Value[0], now);
            return true;
        }

        private async Task<MemoryAnswer<T>> QueryAsync<T>(string body, Func<string, MemoryAnswer<T>> parse, CancellationToken cancel)
        {
            if (!IsConfigured) return MemoryAnswer<T>.Failed(ServerUrl == null ? "no Memory address set" : "no Memory key set");
            WebReply reply = await GraphqlAsync(body, cancel);
            if (reply.Body == null) return MemoryAnswer<T>.Failed("Memory: " + reply.Describe(), reply.Status == 401 ? "UNAUTHENTICATED" : null);
            MemoryAnswer<T> answer = parse(reply.Body);
            if (!answer.HasValue && answer.Error == null && !reply.Ok) answer = MemoryAnswer<T>.Failed("Memory: " + reply.Describe());
            if (reply.Status == 401 && answer.ErrorCode == null) answer = new MemoryAnswer<T>(answer.Value, answer.Error ?? "Memory: HTTP 401", "UNAUTHENTICATED");
            Status = answer.Ok ? "connected" : answer.IsUnauthenticated ? "key refused" : "refused: " + answer.Error;
            return answer;
        }

        /// <summary>A GraphQL POST with the credentials; one renewal and retry on a 401 when a login is held.</summary>
        private async Task<WebReply> GraphqlAsync(string body, CancellationToken cancel)
        {
            if (ServerUrl == null) return new WebReply(0, null, "no CI-Server address");
            WebReply reply = await GeoWeb.PostAsync(CiServerMemories.GraphqlUrl(ServerUrl), body, "application/json", cancel, Credentials());
            if (reply.Status == 401 && _username != null && await RenewAsync(cancel))
            {
                reply = await GeoWeb.PostAsync(CiServerMemories.GraphqlUrl(ServerUrl), body, "application/json", cancel, Credentials());
            }
            if (reply.Status == 401) Status = "session expired";
            else if (reply.NetworkError != null) Status = "unreachable: " + reply.NetworkError;
            return reply;
        }

        private Dictionary<string, string> Credentials()
        {
            var headers = new Dictionary<string, string>();
            if (ApiKey != null) headers["x-api-key"] = ApiKey;
            if (_token != null) headers["Authorization"] = "Bearer " + _token;
            return headers;
        }

        /// <summary>CI-Server's own sign-in: GET /authenticate/csrf, then POST /authenticate with the token as X-CSRF-Token.</summary>
        private Task<bool> RenewAsync(CancellationToken cancel)
        {
            if (_signIn != null && !_signIn.IsCompleted) return _signIn;
            _signIn = RenewOnceAsync(cancel);
            return _signIn;
        }

        private async Task<bool> RenewOnceAsync(CancellationToken cancel)
        {
            if (ServerUrl == null || _username == null) return false;
            WebReply csrf = await GeoWeb.GetAsync(ServerUrl + CiServerMemories.CsrfPath, cancel);
            if (!csrf.Ok || !CiServerMemories.TryParseCsrfToken(csrf.Body, out string csrfToken))
            {
                Status = "could not prepare sign-in: " + csrf.Describe();
                return false;
            }
            WebReply login = await GeoWeb.PostAsync(ServerUrl + CiServerMemories.LoginPath, CiServerMemories.BuildLoginBody(_username, _password),
                "application/json", cancel, new Dictionary<string, string> { { "X-CSRF-Token", csrfToken } });
            if (login.Status == 401)
            {
                // The server refused the login itself: trying it again would only feed its throttle.
                _username = null;
                _password = null;
                _token = null;
                Status = "invalid username or password";
                return false;
            }
            if (!login.Ok || !CiServerMemories.TryParseAccessToken(login.Body, out string token))
            {
                Status = "sign-in failed: " + login.Describe();
                return false;
            }
            _token = token;
            Status = "signed in";
            return true;
        }
    }
}
