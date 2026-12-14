using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Geo.History;
using Companion.Geo.Places;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// The user's CI-Server (Companion Memory): its address and credentials, and the GraphQL calls the geo package makes
    /// to it. Credentials are one of:
    /// <list type="bullet">
    /// <item>an API key typed in (sent as <c>x-api-key</c>; CI-Server's GraphQL wants one with the Read-only capability and
    /// no scopes), to an address typed in, where GraphQL is at <c>{address}/graphql</c>;</item>
    /// <item>a sign-in token from a username and password (<c>Authorization: Bearer</c>, renewed from the login held in
    /// memory when it expires: it lasts five minutes);</item>
    /// <item>a CI Portal sign-in (<see cref="UseBearer"/>): the person's access token from an
    /// <see cref="IBearerTokenSource"/> (core's PortalSignIn) as <c>Authorization: Bearer</c>, to the Memory's gateway the
    /// Portal lists, where GraphQL is at <c>{address}/api/graphql</c>. Memory reads such a token with its read-only
    /// <c>history</c> scope: <c>mapPins</c> and <c>eventTypes</c> are refused (FORBIDDEN), so the pins then come from
    /// <c>search</c> (<see cref="PinsAsync"/>).</item>
    /// </list>
    /// Nothing here is stored or logged: the app decides where an API key lives, a password stays in memory only, and a
    /// Portal token is asked of its source before each call.
    /// <para>Media links (photos) are fetched from the server's <c>/static</c> route with no credentials at all, as Memory
    /// requires, and re-signed with <c>refreshMediaUrls</c> once they are old (<see cref="MediaLinks"/>).</para>
    /// <para>Use from Unity's main thread: the calls complete there.</para>
    /// </summary>
    public sealed class MemoryConnection
    {
        private string _token;
        private string _username;
        private string _password;
        private Task<bool> _signIn;
        private IBearerTokenSource _bearer;

        /// <summary>A Portal token Memory refused even after a renewal: not renewed again until another token comes.</summary>
        private string _refusedToken;

        /// <summary>Memory refused <c>mapPins</c> to these credentials (FORBIDDEN): the pins come from search until they change.</summary>
        private bool _pinsBySearch;

        /// <summary>Moves on with every change of address or credentials, so an answer to the old ones teaches nothing about the new.</summary>
        private int _generation;

        /// <summary>The last Portal call found no token to send (signed out, or a renewal that failed).</summary>
        private bool _noToken;

        public MemoryConnection(string serverUrl, string apiKey = null) => Configure(serverUrl, apiKey);

        /// <summary>Null when the address was not an absolute http(s) URL.</summary>
        public string ServerUrl { get; private set; }

        public string ApiKey { get; private set; }

        /// <summary>True while the credentials are a CI Portal sign-in (<see cref="UseBearer"/>), not a key or a login.</summary>
        public bool UsesPortalSignIn => _bearer != null;

        /// <summary>Where GraphQL is asked: behind the gateway for a Memory the Portal lists, at the API for an address typed in.</summary>
        public string GraphqlUrl =>
            ServerUrl == null ? null : _bearer != null ? CiServerMemories.GatewayGraphqlUrl(ServerUrl) : CiServerMemories.GraphqlUrl(ServerUrl);

        /// <summary>True once Memory has refused <c>mapPins</c> to these credentials, so the pins come from search.</summary>
        public bool PinsBySearch => _pinsBySearch;

        /// <summary>Changes with every change of address or credentials: an answer asked before it changed belongs to the old ones.</summary>
        public int Generation => _generation;

        private static WebReply Superseded => new WebReply(0, null, "Memory changed");

        public bool IsConfigured => ServerUrl != null && (ApiKey != null || _username != null || _bearer != null);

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
            if (url != ServerUrl || key != ApiKey || _bearer != null || _username != null) Forget();
            ServerUrl = url;
            ApiKey = key;
            _bearer = null;
        }

        /// <summary>
        /// A CI Portal sign-in: Memory's gateway as the Portal lists it (<c>{address}/api/graphql</c> for GraphQL) and the
        /// source of the person's access token, asked before each call and renewed once when Memory refuses one. Any key or
        /// login is dropped; <see cref="Configure"/> goes back to them. An unusable address leaves the connection unconfigured.
        /// </summary>
        public void UseBearer(string gatewayUrl, IBearerTokenSource bearer)
        {
            string url = CiServerMemories.NormalizeServerUrl(gatewayUrl);
            if (url != ServerUrl || bearer != _bearer || ApiKey != null || _username != null) Forget();
            ServerUrl = url;
            ApiKey = null;
            _username = null;
            _password = null;
            _token = null;
            _bearer = bearer;
        }

        /// <summary>New credentials or a new address: nothing learnt from the old ones holds.</summary>
        private void Forget()
        {
            _generation++;
            _username = _password = _token = null;
            _signIn = null;
            Status = "not used yet";
            _refusedToken = null;
            _pinsBySearch = false;
        }

        /// <summary>Keeps a login in memory and signs in with it now.</summary>
        public Task<bool> SignInAsync(string username, string password, CancellationToken cancel = default)
        {
            Forget();
            _bearer = null;
            _username = username;
            _password = password;
            return RenewAsync(cancel);
        }

        public void SignOut()
        {
            Forget();
            Status = "signed out";
        }

        /// <summary>Places and memories around a point (Compass's query).</summary>
        public Task<MemoriesResult> MemoriesAsync(double latDeg, double lonDeg, double radiusM, DateTime? sinceUtc, CancellationToken cancel = default) =>
            MemoriesAsync(latDeg, lonDeg, radiusM, sinceUtc, null, null, cancel);

        /// <summary>
        /// Places and memories around a point, the memories within a time range and of the given kinds (null: all): the
        /// places (<see cref="PlacesNearAsync"/>) and the pins (<see cref="PinsAsync"/>) asked for side by side, so a refusal
        /// of one leaves the other.
        /// </summary>
        public async Task<MemoriesResult> MemoriesAsync(double latDeg, double lonDeg, double radiusM, DateTime? sinceUtc, DateTime? untilUtc,
            IEnumerable<string> eventTypes, CancellationToken cancel = default)
        {
            int generation = _generation;
            Task<MemoriesResult> places = PlacesNearAsync(latDeg, lonDeg, radiusM, cancel);
            Task<MemoriesResult> pins = PinsAsync(latDeg, lonDeg, radiusM, sinceUtc, untilUtc, eventTypes, cancel);
            MemoriesResult result = MemoriesResult.Combine(await places, await pins);
            if (generation != _generation) return new MemoriesResult(null, 0, false, "Memory changed", null);
            SetStatus(result);
            return result;
        }

        /// <summary>The places the user knows around a point (<c>placesNear</c>), in a document of their own.</summary>
        public async Task<MemoriesResult> PlacesNearAsync(double latDeg, double lonDeg, double radiusM, CancellationToken cancel = default)
        {
            int generation = _generation;
            MemoriesResult result = Read(await GraphqlAsync(CiServerMemories.BuildPlacesRequest(latDeg, lonDeg, radiusM), cancel), CiServerMemories.ParseMemories);
            if (generation == _generation) SetStatus(result);
            return result;
        }

        /// <summary>
        /// The user's memories with a location in the box around a point, newest first, within a time range and of the given
        /// kinds (null: all). From <c>mapPins</c> (up to <see cref="CiServerMemories.PinLimit"/>) unless Memory refuses it to
        /// these credentials (FORBIDDEN, as under a Portal sign-in's history scope): then from <c>search</c> (up to
        /// <see cref="CiServerMemories.PinSearchLimit"/>), remembered until the credentials change.
        /// </summary>
        public async Task<MemoriesResult> PinsAsync(double latDeg, double lonDeg, double radiusM, DateTime? sinceUtc, DateTime? untilUtc,
            IEnumerable<string> eventTypes, CancellationToken cancel = default)
        {
            int generation = _generation;
            MemoriesResult result;
            if (!_pinsBySearch)
            {
                result = Read(await GraphqlAsync(CiServerMemories.BuildPinsRequest(latDeg, lonDeg, radiusM, sinceUtc, untilUtc, eventTypes), cancel),
                    CiServerMemories.ParseMemories);
                if (generation != _generation) return result;
                if (!result.IsForbidden || result.Places.Count > 0)
                {
                    SetStatus(result);
                    return result;
                }
                _pinsBySearch = true;
            }
            result = Read(await GraphqlAsync(CiServerMemories.BuildPinsSearchRequest(latDeg, lonDeg, radiusM, sinceUtc, untilUtc, eventTypes), cancel),
                CiServerMemories.ParsePinsSearch);
            if (generation == _generation) SetStatus(result);
            return result;
        }

        /// <summary>A memories answer, or why there is none: a refused token is UNAUTHENTICATED whether Memory said so with 401 or in the body.</summary>
        private MemoriesResult Read(WebReply reply, Func<string, string, MemoriesResult> parse)
        {
            if (reply.Body == null)
                return new MemoriesResult(null, 0, false, NoAnswer(reply), reply.Status == 401 ? "UNAUTHENTICATED" : null);
            MemoriesResult result = parse(reply.Body, ServerUrl);
            if (!reply.Ok && result.Places.Count == 0 && result.ErrorCode == null)
                result = new MemoriesResult(null, 0, false, NoAnswer(reply), reply.Status == 401 ? "UNAUTHENTICATED" : null);
            return result;
        }

        /// <summary>
        /// Why a call has nothing to read, for the status line: "CI-Server: HTTP 502", or, when the request reached no
        /// server, the address it was sent to. "CI-Server: Cannot resolve destination host" alone left out which name has no
        /// DNS record, and on 2026-12-05 that name was the whole story: the CI Portal listed a Private VPN Memory under a
        /// public name that was never published.
        /// </summary>
        private string NoAnswer(WebReply reply)
        {
            if (reply.NetworkError == null || !Uri.TryCreate(ServerUrl ?? string.Empty, UriKind.Absolute, out Uri server))
                return "CI-Server: " + reply.Describe();
            return "CI-Server at " + server.Authority + ": " + reply.NetworkError;
        }

        private void SetStatus(MemoriesResult result) =>
            Status = result.Ok ? "connected" : result.IsUnauthenticated ? RefusedSignIn : "refused: " + result.Error;

        /// <summary>What <see cref="Status"/> says when Memory refuses the credentials (or there were none to send).</summary>
        private string RefusedSignIn =>
            _bearer != null ? _noToken ? "signed out" : "sign-in refused" : ApiKey != null && _username == null ? "key refused" : "session expired";

        /// <summary>The newest point of the user's own position trail since a time, if there is one.</summary>
        public async Task<(bool found, GeoPoint point, DateTime endUtc, string error)> LatestPositionAsync(DateTime sinceUtc, CancellationToken cancel = default)
        {
            WebReply reply = await GraphqlAsync(CiServerMemories.BuildLatestPositionRequest(sinceUtc), cancel);
            if (reply.Body == null) return (false, default, default, NoAnswer(reply));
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

        /// <summary>
        /// Events at a place whose name holds <paramref name="words"/>, within <paramref name="radiusM"/> of a point, newest
        /// first: Memory is asked for a page of the name's matches wherever they are, and those near enough are kept
        /// (<see cref="MemoryHistory.BuildSearchRequest"/> says why).
        /// </summary>
        public Task<MemoryAnswer<EventPage>> SearchAsync(string words, GeoPoint here, double radiusM, DateTime? sinceUtc = null, DateTime? untilUtc = null,
            IEnumerable<string> eventTypes = null, int first = 20, CancellationToken cancel = default)
        {
            DateTime issued = UtcNow();
            return QueryAsync(MemoryHistory.BuildSearchRequest(words, sinceUtc, untilUtc, eventTypes),
                json => MemoryHistory.WithinRadius(MemoryHistory.ParseEvents(json, issued), here.LatitudeDeg, here.LongitudeDeg, radiusM, first), cancel);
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
            int generation = _generation;
            if (link == null) return new WebReply(0, null, "no media link");
            if (MediaLinks.NeedsResign(link.IssuedUtc, UtcNow())) await ResignAsync(link, cancel);
            if (generation != _generation) return Superseded;
            string url = MediaLinks.Resolve(ServerUrl, link.Value);
            if (url == null) return new WebReply(0, null, "the media link cannot be fetched from here");
            WebReply reply = await GeoWeb.GetBytesAsync(url, cancel);
            if (generation != _generation) return Superseded;
            if ((reply.Status == 401 || reply.Status == 403) && await ResignAsync(link, cancel))
            {
                if (generation != _generation) return Superseded;
                url = MediaLinks.Resolve(ServerUrl, link.Value);
                if (url != null) reply = await GeoWeb.GetBytesAsync(url, cancel);
            }
            return generation == _generation ? reply : Superseded;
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
            Status = answer.Ok ? "connected" : answer.IsUnauthenticated ? RefusedSignIn : "refused: " + answer.Error;
            return answer;
        }

        /// <summary>
        /// A GraphQL POST with the credentials. With a Portal sign-in, see <see cref="BearerGraphqlAsync"/>; with a login,
        /// one renewal and retry on a 401.
        /// </summary>
        private async Task<WebReply> GraphqlAsync(string body, CancellationToken cancel)
        {
            if (ServerUrl == null) return new WebReply(0, null, "no CI-Server address");
            if (_bearer != null) return await BearerGraphqlAsync(_bearer, GraphqlUrl, body, cancel);
            int generation = _generation;
            WebReply reply = await GeoWeb.PostAsync(CiServerMemories.GraphqlUrl(ServerUrl), body, "application/json", cancel, Credentials());
            if (generation != _generation) return Superseded;
            if (reply.Status == 401 && _username != null && await RenewAsync(cancel))
            {
                reply = await GeoWeb.PostAsync(CiServerMemories.GraphqlUrl(ServerUrl), body, "application/json", cancel, Credentials());
            }
            if (generation != _generation) return Superseded;
            if (reply.Status == 401) Status = "session expired";
            else if (reply.NetworkError != null) Status = "unreachable: " + reply.NetworkError;
            return reply;
        }

        /// <summary>
        /// A GraphQL POST with the Portal sign-in's token as <c>Authorization: Bearer</c> and nothing else. When Memory refuses
        /// the token (HTTP 401, or an UNAUTHENTICATED error in a 200 answer, as Memory gives it), asks the source for one
        /// renewal and retries once with the new token. A token still refused after that is not renewed again: the next
        /// call with it gets the refusal at once, so a Memory that will not take the person's tokens never spends the
        /// Portal's one-time refresh tokens call after call. No token (signed out) sends nothing and answers 401.
        /// </summary>
        private async Task<WebReply> BearerGraphqlAsync(IBearerTokenSource bearer, string url, string body, CancellationToken cancel)
        {
            int generation = _generation;
            string token = await TokenAsync(bearer, cancel);
            if (generation != _generation) return Superseded;
            _noToken = token == null;
            if (token == null)
            {
                if (cancel.IsCancellationRequested) return new WebReply(0, null, "cancelled");
                Status = "signed out";
                return new WebReply(401, null, "not signed in to the CI Portal");
            }
            WebReply reply = await GeoWeb.PostAsync(url, body, "application/json", cancel, Bearer(token));
            if (generation != _generation) return Superseded;
            if (Unauthorized(reply) && !string.Equals(token, _refusedToken, StringComparison.Ordinal))
            {
                bool renewed;
                try
                {
                    renewed = await bearer.RenewAfterUnauthorizedAsync(token, cancel);
                }
                catch (OperationCanceledException)
                {
                    return reply;
                }
                if (generation != _generation) return Superseded;
                string fresh = renewed ? await TokenAsync(bearer, cancel) : null;
                if (generation != _generation) return Superseded;
                if (fresh != null)
                {
                    token = fresh;
                    reply = await GeoWeb.PostAsync(url, body, "application/json", cancel, Bearer(token));
                }
                if (generation != _generation) return Superseded;
                if (Unauthorized(reply)) _refusedToken = token;
            }
            if (Unauthorized(reply)) Status = "sign-in refused";
            else if (reply.NetworkError != null) Status = "unreachable: " + reply.NetworkError;
            return reply;
        }

        /// <summary>The source's token, or null when it has none or the wait was cancelled.</summary>
        private static async Task<string> TokenAsync(IBearerTokenSource bearer, CancellationToken cancel)
        {
            try
            {
                string token = await bearer.GetAccessTokenAsync(cancel);
                return string.IsNullOrEmpty(token) ? null : token;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        /// <summary>Memory refused the credentials: HTTP 401, or (as it answers GraphQL) an UNAUTHENTICATED error with HTTP 200.</summary>
        private static bool Unauthorized(WebReply reply) =>
            reply.Status == 401 || (reply.Body != null && CiServerMemories.SaysUnauthenticated(reply.Body));

        private static Dictionary<string, string> Bearer(string token) =>
            new Dictionary<string, string> { { "Authorization", "Bearer " + token } };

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
            int generation = _generation;
            WebReply csrf = await GeoWeb.GetAsync(ServerUrl + CiServerMemories.CsrfPath, cancel);
            if (generation != _generation) return false;
            if (!csrf.Ok || !CiServerMemories.TryParseCsrfToken(csrf.Body, out string csrfToken))
            {
                Status = "could not prepare sign-in: " + csrf.Describe();
                return false;
            }
            WebReply login = await GeoWeb.PostAsync(ServerUrl + CiServerMemories.LoginPath, CiServerMemories.BuildLoginBody(_username, _password),
                "application/json", cancel, new Dictionary<string, string> { { "X-CSRF-Token", csrfToken } });
            if (generation != _generation) return false;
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
