using System;
using System.Threading;
using System.Threading.Tasks;
using Companion.Geo.Places;
using UnityEngine.Networking;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// The user's CI-Server (Companion Memory): its address and credentials, and the GraphQL calls the geo package makes
    /// to it. Credentials are an API key (sent as <c>x-api-key</c>; CI-Server's GraphQL wants one with the Read-only
    /// capability and no scopes) or a sign-in token from a username and password (<c>Authorization: Bearer</c>, renewed
    /// from the login held in memory when it expires: it lasts five minutes). Nothing here is stored: the app decides
    /// where an API key lives, and a password stays in memory only.
    /// </summary>
    public sealed class MemoryConnection
    {
        private string _token;
        private string _username;
        private string _password;
        private Task<bool> _signIn;

        public MemoryConnection(string serverUrl, string apiKey = null)
        {
            ServerUrl = CiServerMemories.NormalizeServerUrl(serverUrl);
            ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        }

        /// <summary>Null when the address was not an absolute http(s) URL.</summary>
        public string ServerUrl { get; }

        public string ApiKey { get; }

        public bool IsConfigured => ServerUrl != null && (ApiKey != null || _username != null);

        /// <summary>What the last call found: "connected", "session expired", "refused: ...".</summary>
        public string Status { get; private set; } = "not used yet";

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
        public async Task<MemoriesResult> MemoriesAsync(double latDeg, double lonDeg, double radiusM, DateTime? sinceUtc, CancellationToken cancel = default)
        {
            WebReply reply = await GraphqlAsync(CiServerMemories.BuildMemoriesRequest(latDeg, lonDeg, radiusM, sinceUtc), cancel);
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

        /// <summary>A GraphQL POST with the credentials; one renewal and retry on a 401 when a login is held.</summary>
        private async Task<WebReply> GraphqlAsync(string body, CancellationToken cancel)
        {
            if (ServerUrl == null) return new WebReply(0, null, "no CI-Server address");
            WebReply reply = await GeoWeb.PostAsync(CiServerMemories.GraphqlUrl(ServerUrl), body, "application/json", cancel, Authorize);
            if (reply.Status == 401 && _username != null && await RenewAsync(cancel))
            {
                reply = await GeoWeb.PostAsync(CiServerMemories.GraphqlUrl(ServerUrl), body, "application/json", cancel, Authorize);
            }
            if (reply.Status == 401) Status = "session expired";
            else if (reply.NetworkError != null) Status = "unreachable: " + reply.NetworkError;
            return reply;
        }

        private void Authorize(UnityWebRequest request)
        {
            if (ApiKey != null) request.SetRequestHeader("x-api-key", ApiKey);
            if (_token != null) request.SetRequestHeader("Authorization", "Bearer " + _token);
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
                "application/json", cancel, r => r.SetRequestHeader("X-CSRF-Token", csrfToken));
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
