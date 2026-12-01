using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Net;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>
    /// CI Portal's device sign-in and token renewal, in memory, as an <see cref="IHttpTransport"/>: nothing is sent
    /// anywhere. It answers as the Portal does (the slice 4 contract): <c>POST /api/auth/device/code</c> (JSON; a known
    /// client and supported scopes only), <c>POST /api/auth/device/token</c> (pending until <see cref="Approve"/> or
    /// <see cref="Deny"/>) and <c>POST /api/auth/oauth2/token</c> (the form-encoded refresh grant: each refresh token works
    /// once; a used, unknown or revoked one gets 401 <c>invalid_grant</c>). Access tokens are JWTs with the Portal's
    /// claims (<c>sub</c>, <c>aud</c>, <c>azp</c>, <c>client_id</c>, <c>scope</c>, <c>jti</c>, <c>iat</c>, <c>exp</c>,
    /// <c>email</c>, <c>email_verified</c>, <c>name</c>, <c>ci_appliance_binding</c>) and a signature nothing checks.
    /// A test can put replies first in line for a route (<see cref="Enqueue"/>), hold every reply until it lets them go
    /// (<see cref="Hold"/>), and read every request (<see cref="Requests"/>). For the core's EditMode tests and the apps'
    /// PlayMode tests.
    /// </summary>
    public sealed class FakePortal : IHttpTransport
    {
        /// <summary>One request as the Portal saw it.</summary>
        public sealed class Request
        {
            public string Method;
            public string Url;
            public string Path;
            public string Body;
            /// <summary>The Content-Type header, or null.</summary>
            public string ContentType;
            /// <summary>The Authorization header, or null.</summary>
            public string Authorization;
            /// <summary>Whether the caller could cancel it (a renewal must not be).</summary>
            public bool Cancellable;
            /// <summary>The test clock's time when it arrived (0 without a clock).</summary>
            public long AtMs;
            /// <summary>A form-encoded body's fields; empty for another body.</summary>
            public readonly Dictionary<string, string> Form = new Dictionary<string, string>(StringComparer.Ordinal);

            public override string ToString() => Method + " " + Path + " at " + AtMs + " ms";
        }

        public readonly List<Request> Requests = new List<Request>();
        /// <summary>The clients the device grant is open to.</summary>
        public readonly HashSet<string> Clients = new HashSet<string> { DeviceClientIds.Scan, DeviceClientIds.Compass, DeviceClientIds.Avatar };
        /// <summary>The scopes the Portal supports; any other in a code request gets <c>invalid_scope</c>.</summary>
        public readonly HashSet<string> Scopes = new HashSet<string> { "openid", "profile", "email", "offline_access" };
        /// <summary>The user codes given out, in turn; the last one repeats.</summary>
        public readonly List<string> UserCodes = new List<string> { "WDJBMJHT", "BCDFGHJK", "LMNPQRST" };
        public int Interval = 5;
        public int CodeExpiresIn = 300;
        public int AccessTokenExpiresIn = 3600;
        public string Subject = "user-1";
        public string Email = "someone@example.org";
        public string Name = "Someone Example";
        /// <summary>The Memory the person picks while approving (its device id), or null for none: it joins the token's <c>aud</c>.</summary>
        public string PickedMemory;
        public string VerificationUri = "https://portal.example.org/device";
        /// <summary>The test's clock in Unix milliseconds: stamps requests and gives the tokens' <c>iat</c> and <c>exp</c>.</summary>
        public Func<long> Clock;
        /// <summary>While true, replies wait for <see cref="Release"/>.</summary>
        public bool Hold;

        private readonly Dictionary<string, Queue<Func<Request, HttpReply>>> _queued = new Dictionary<string, Queue<Func<Request, HttpReply>>>();
        private readonly List<KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>> _held = new List<KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>>();
        // Live refresh tokens: the client, scope and Memory each was issued for.
        private readonly Dictionary<string, Grant> _refreshTokens = new Dictionary<string, Grant>(StringComparer.Ordinal);
        private readonly List<string> _secrets = new List<string>();
        private string _deviceCode;
        private Grant _pending;
        private string _decision;
        private int _codes;
        private int _tokens;

        private sealed class Grant
        {
            public string Client;
            public string Scope;
            public string Memory;
        }

        /// <summary>How many codes it gave out.</summary>
        public int CodesGiven => _codes;
        /// <summary>How many access tokens it gave out, at sign-in and renewal.</summary>
        public int TokensGiven => _tokens;
        /// <summary>The device code it gave out last.</summary>
        public string LastDeviceCode { get; private set; }
        /// <summary>The access token it gave out last.</summary>
        public string LastAccessToken { get; private set; }
        /// <summary>The refresh token it gave out last.</summary>
        public string LastRefreshToken { get; private set; }
        /// <summary>Every device code, access token and refresh token it gave out: tests check none shows in a log or a message.</summary>
        public IReadOnlyList<string> Secrets => _secrets;

        /// <summary>The person approves the code shown (for <see cref="PickedMemory"/>): the next poll gets the tokens.</summary>
        public void Approve() => _decision = "approve";

        /// <summary>The person declines the code: the next poll gets <c>access_denied</c>.</summary>
        public void Deny() => _decision = "deny";

        /// <summary>Every refresh token stops working (revoked, or the picked Memory is no longer the person's): renewals get 401 <c>invalid_grant</c>.</summary>
        public void RevokeRefreshTokens() => _refreshTokens.Clear();

        /// <summary>Whether <paramref name="refreshToken"/> would still renew.</summary>
        public bool IsLive(string refreshToken) => refreshToken != null && _refreshTokens.ContainsKey(refreshToken);

        /// <summary>Puts a reply first in line for <paramref name="path"/> (such as <see cref="PortalSignIn.RefreshPath"/>).</summary>
        public void Enqueue(string path, HttpReply reply) => Enqueue(path, _ => reply);

        public void Enqueue(string path, Func<Request, HttpReply> reply)
        {
            if (!_queued.TryGetValue(path, out Queue<Func<Request, HttpReply>> queue)) _queued[path] = queue = new Queue<Func<Request, HttpReply>>();
            queue.Enqueue(reply);
        }

        /// <summary>Lets every held reply go, in the order the requests came.</summary>
        public void Release()
        {
            var held = new List<KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>>(_held);
            _held.Clear();
            foreach (KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply> pair in held) pair.Key.TrySetResult(pair.Value);
        }

        /// <summary>Replies held now.</summary>
        public int HeldCount => _held.Count;

        /// <summary>The requests to one route.</summary>
        public List<Request> To(string path) => Requests.FindAll(r => r.Path == path);

        public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested) return Task.FromResult(new HttpReply { Status = 0, Error = "Cancelled.", Cancelled = true });
            var request = new Request
            {
                Method = call.Method,
                Url = call.Url,
                Path = FakeSignInServer.PathOf(call.Url),
                Body = call.Body != null ? Encoding.UTF8.GetString(call.Body) : null,
                ContentType = call.Headers.TryGetValue("Content-Type", out string type) ? type : null,
                Authorization = call.Headers.TryGetValue("Authorization", out string auth) ? auth : null,
                Cancellable = cancellationToken.CanBeCanceled,
                AtMs = Clock != null ? Clock() : 0,
            };
            if (request.ContentType == "application/x-www-form-urlencoded" && request.Body != null)
            {
                foreach (string pair in request.Body.Split('&'))
                {
                    int eq = pair.IndexOf('=');
                    if (eq > 0) request.Form[Uri.UnescapeDataString(pair.Substring(0, eq))] = Uri.UnescapeDataString(pair.Substring(eq + 1));
                }
            }
            Requests.Add(request);
            HttpReply reply = _queued.TryGetValue(request.Path, out Queue<Func<Request, HttpReply>> queue) && queue.Count > 0
                ? queue.Dequeue()(request)
                : Answer(request);
            if (!Hold) return Task.FromResult(reply);
            var pending = new TaskCompletionSource<HttpReply>();
            _held.Add(new KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>(pending, reply));
            return pending.Task;
        }

        private HttpReply Answer(Request request)
        {
            if (request.Method != "POST") return Json(404, "{\"error\":\"not_found\"}");
            switch (request.Path)
            {
                case PortalSignIn.CodePath:
                {
                    string client = JsonField(request.Body, "client_id");
                    if (client == null || !Clients.Contains(client)) return Error("invalid_client");
                    string scope = JsonField(request.Body, "scope") ?? "openid";
                    foreach (string one in scope.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!Scopes.Contains(one)) return Error("invalid_scope");
                    }
                    string userCode = UserCodes[Math.Min(_codes, UserCodes.Count - 1)];
                    _codes++;
                    _deviceCode = ("portal-device-code-" + _codes + "-").PadRight(43, 'x');
                    LastDeviceCode = _deviceCode;
                    _secrets.Add(_deviceCode);
                    _pending = new Grant { Client = client, Scope = scope };
                    _decision = null;
                    return Json(200, "{\"device_code\":" + Quote(_deviceCode) + ",\"user_code\":" + Quote(userCode) + ",\"verification_uri\":" +
                                     Quote(VerificationUri) + ",\"verification_uri_complete\":" + Quote(VerificationUri + "?user_code=" + userCode) +
                                     ",\"expires_in\":" + CodeExpiresIn + ",\"interval\":" + Interval + "}");
                }
                case PortalSignIn.TokenPath:
                {
                    if (JsonField(request.Body, "grant_type") != DeviceSignIn.DeviceCodeGrantType) return Error("unsupported_grant_type");
                    if (_deviceCode == null || JsonField(request.Body, "device_code") != _deviceCode) return Error("invalid_grant");
                    if (JsonField(request.Body, "client_id") != _pending.Client) return Error("invalid_grant");
                    if (_decision == "deny")
                    {
                        _deviceCode = null;
                        return Error("access_denied");
                    }
                    if (_decision != "approve") return Error("authorization_pending");
                    _deviceCode = null;
                    _decision = null;
                    _pending.Memory = PickedMemory;
                    return Tokens(_pending);
                }
                case PortalSignIn.RefreshPath:
                {
                    if (request.ContentType != "application/x-www-form-urlencoded") return Error("invalid_request");
                    request.Form.TryGetValue("grant_type", out string grantType);
                    request.Form.TryGetValue("refresh_token", out string refreshToken);
                    request.Form.TryGetValue("client_id", out string client);
                    if (grantType != PortalSignIn.RefreshTokenGrantType) return Error("unsupported_grant_type");
                    if (refreshToken == null || !_refreshTokens.TryGetValue(refreshToken, out Grant grant)) return Error("invalid_grant", 401);
                    if (client != grant.Client) return Error("invalid_client", 401);
                    // Rotation: the presented refresh token is spent, whatever happens to the answer.
                    _refreshTokens.Remove(refreshToken);
                    return Tokens(grant);
                }
                default:
                    return Json(404, "{\"error\":\"not_found\"}");
            }
        }

        /// <summary>A token endpoint's answer: a new JWT and a new refresh token for <paramref name="grant"/>.</summary>
        private HttpReply Tokens(Grant grant)
        {
            _tokens++;
            long iat = (Clock != null ? Clock() : 0) / 1000;
            var claims = new StringBuilder("{");
            claims.Append("\"sub\":").Append(Quote(Subject));
            claims.Append(",\"aud\":").Append(grant.Memory == null ? Quote(grant.Client) : "[" + Quote(grant.Client) + "," + Quote(PortalSignIn.MemoryAudiencePrefix + grant.Memory) + "]");
            if (grant.Memory != null) claims.Append(",\"azp\":").Append(Quote(grant.Client));
            claims.Append(",\"client_id\":").Append(Quote(grant.Client));
            claims.Append(",\"scope\":").Append(Quote(grant.Scope));
            claims.Append(",\"jti\":").Append(Quote("jti-" + _tokens));
            claims.Append(",\"iat\":").Append(iat);
            claims.Append(",\"exp\":").Append(iat + AccessTokenExpiresIn);
            if ((" " + grant.Scope + " ").Contains(" email ")) claims.Append(",\"email\":").Append(Quote(Email)).Append(",\"email_verified\":true");
            if ((" " + grant.Scope + " ").Contains(" profile ")) claims.Append(",\"name\":").Append(Name == null ? "null" : Quote(Name));
            claims.Append(",\"ci_appliance_binding\":1}");
            LastAccessToken = Jwt(claims.ToString());
            LastRefreshToken = RefreshTokenNumber(_tokens);
            _refreshTokens[LastRefreshToken] = grant;
            _secrets.Add(LastAccessToken);
            _secrets.Add(LastRefreshToken);
            return Json(200, "{\"access_token\":" + Quote(LastAccessToken) + ",\"token_type\":\"Bearer\",\"expires_in\":" + AccessTokenExpiresIn +
                             ",\"refresh_token\":" + Quote(LastRefreshToken) + ",\"scope\":" + Quote(grant.Scope) + "}");
        }

        /// <summary>A refresh token of the Portal's shape: 32 letters.</summary>
        private static string RefreshTokenNumber(int n)
        {
            var letters = new StringBuilder("refreshtokenfortests");
            foreach (char digit in n.ToString(System.Globalization.CultureInfo.InvariantCulture)) letters.Append((char)('A' + (digit - '0')));
            while (letters.Length < 32) letters.Append('Z');
            return letters.ToString(0, 32);
        }

        /// <summary>A JWT (JWS compact) with <paramref name="payloadJson"/> as its claims and a signature nothing checks.</summary>
        public static string Jwt(string payloadJson) =>
            Base64Url("{\"alg\":\"RS256\",\"typ\":\"JWT\",\"kid\":\"fake-portal\"}") + "." + Base64Url(payloadJson) + "." + Base64Url("not a signature");

        public static string Base64Url(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>A JSON string literal.</summary>
        public static string Quote(string value)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in value ?? string.Empty)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        /// <summary>A string field of a flat JSON body (no escapes in its value), or null.</summary>
        private static string JsonField(string json, string key)
        {
            if (json == null) return null;
            Match match = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"([^\"\\\\]*)\"");
            return match.Success ? match.Groups[1].Value : null;
        }

        /// <summary>A reply with a JSON body.</summary>
        public static HttpReply Json(long status, string json, string retryAfter = null) => FakeSignInServer.Json(status, json, retryAfter);

        /// <summary>An OAuth error reply: <c>{"error": …}</c> with <paramref name="status"/> (400 by default).</summary>
        public static HttpReply Error(string error, long status = 400) => FakeSignInServer.Error(error, status);

        /// <summary>No answer at all: the connection failed.</summary>
        public static HttpReply NoAnswer() => FakeSignInServer.NoAnswer();
    }
}
