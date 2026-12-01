using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Net;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>
    /// A Companion Scan server's sign-in routes, in memory, as an <see cref="IHttpTransport"/>: nothing is sent anywhere.
    /// It answers as the server does (Companion-Scan's device sign-in contract): <c>GET /authenticate/status</c>,
    /// <c>POST /authenticate/device/code</c>, <c>POST /authenticate/device/token</c> (pending until <see cref="Approve"/> or
    /// <see cref="Deny"/>) and <c>GET /authenticate/whoami</c> (200 for a token it issued and has not dropped, else 401).
    /// A test can put replies first in line for a route (<see cref="Enqueue"/>), hold every reply until it lets them go
    /// (<see cref="Hold"/>), and read every request it got (<see cref="Requests"/>). Used by the core's EditMode tests and by
    /// the apps' PlayMode tests.
    /// </summary>
    public sealed class FakeSignInServer : IHttpTransport
    {
        /// <summary>One request as the server saw it.</summary>
        public sealed class Request
        {
            public string Method;
            public string Url;
            public string Path;
            public string Body;
            /// <summary>The Authorization header, or null.</summary>
            public string Authorization;
            /// <summary>The test clock's time when it arrived (0 without a clock).</summary>
            public long AtMs;

            public override string ToString() => Method + " " + Path + " at " + AtMs + " ms";
        }

        public readonly List<Request> Requests = new List<Request>();

        /// <summary>What <c>GET /authenticate/status</c> says.</summary>
        public bool SignInEnabled = true;
        /// <summary>The user codes given out, in turn; the last one repeats.</summary>
        public readonly List<string> UserCodes = new List<string> { "WDJBMJHT", "BCDFGHJK", "LMNPQRST" };
        public int Interval = 5;
        public int ExpiresIn = 300;
        public string Email = "someone@example.org";
        public string Name = "Someone Example";
        /// <summary>The address the codes are approved at.</summary>
        public string VerificationUri = "https://scan.example.org:5173/authenticate/device";
        /// <summary>Stamps requests with the test's clock.</summary>
        public Func<long> Clock;
        /// <summary>While true, replies wait for <see cref="Release"/>.</summary>
        public bool Hold;

        private readonly Dictionary<string, Queue<Func<Request, HttpReply>>> _queued = new Dictionary<string, Queue<Func<Request, HttpReply>>>();
        private readonly List<KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>> _held = new List<KeyValuePair<TaskCompletionSource<HttpReply>, HttpReply>>();
        private readonly HashSet<string> _issued = new HashSet<string>();
        private string _currentDeviceCode;
        private int _codes;
        private int _tokens;
        private string _decision;

        /// <summary>How many codes it gave out.</summary>
        public int CodesGiven => _codes;
        /// <summary>The device code it gave out last (tests check it never shows).</summary>
        public string LastDeviceCode => _currentDeviceCode;
        /// <summary>The token it gave out last (tests check it never shows).</summary>
        public string LastToken { get; private set; }

        /// <summary>The person approves the code shown: the next poll gets a token.</summary>
        public void Approve() => _decision = "approve";

        /// <summary>The person declines the code: the next poll gets <c>access_denied</c>.</summary>
        public void Deny() => _decision = "deny";

        /// <summary>The server forgets every token (they expire): whoami says 401 from now on.</summary>
        public void DropTokens() => _issued.Clear();

        /// <summary>Puts a reply first in line for <paramref name="path"/> (such as <see cref="DeviceSignIn.TokenPath"/>).</summary>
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
                Path = PathOf(call.Url),
                Body = call.Body != null ? Encoding.UTF8.GetString(call.Body) : null,
                Authorization = call.Headers.TryGetValue("Authorization", out string auth) ? auth : null,
                AtMs = Clock != null ? Clock() : 0,
            };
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
            switch (request.Path)
            {
                case DeviceSignIn.StatusPath:
                    return Json(200, SignInEnabled ? "{\"enabled\":true}" : "{\"enabled\":false}");
                case DeviceSignIn.CodePath:
                {
                    if (!SignInEnabled) return Json(404, "{\"error\":\"not_found\"}");
                    string userCode = UserCodes[Math.Min(_codes, UserCodes.Count - 1)];
                    _codes++;
                    _currentDeviceCode = ("device-code-" + _codes + "-").PadRight(43, 'x');
                    _decision = null;
                    return Json(200, "{\"device_code\":\"" + _currentDeviceCode + "\",\"user_code\":\"" + userCode + "\",\"verification_uri\":\"" +
                                     VerificationUri + "\",\"verification_uri_complete\":\"" + VerificationUri + "?user_code=" + userCode +
                                     "\",\"expires_in\":" + ExpiresIn + ",\"interval\":" + Interval + "}");
                }
                case DeviceSignIn.TokenPath:
                {
                    if (_currentDeviceCode == null || request.Body == null || !request.Body.Contains("\"" + _currentDeviceCode + "\""))
                        return Json(400, "{\"error\":\"invalid_grant\"}");
                    if (_decision == "deny")
                    {
                        _currentDeviceCode = null;
                        return Json(400, "{\"error\":\"access_denied\"}");
                    }
                    if (_decision != "approve") return Json(400, "{\"error\":\"authorization_pending\"}");
                    _tokens++;
                    LastToken = "session-token-" + _tokens + "-for-tests";
                    _issued.Add(LastToken);
                    _currentDeviceCode = null;
                    _decision = null;
                    return Json(200, "{\"access_token\":\"" + LastToken + "\",\"token_type\":\"Bearer\",\"expires_in\":604800,\"email\":\"" + Email +
                                     "\",\"name\":" + (Name == null ? "null" : "\"" + Name + "\"") + "}");
                }
                case DeviceSignIn.WhoAmIPath:
                {
                    string token = request.Authorization != null && request.Authorization.StartsWith("Bearer ", StringComparison.Ordinal)
                        ? request.Authorization.Substring(7)
                        : null;
                    if (token == null || !_issued.Contains(token)) return Json(401, "{\"error\":\"unauthorized\"}");
                    return Json(200, "{\"sub\":\"user-1\",\"email\":\"" + Email + "\",\"name\":" + (Name == null ? "null" : "\"" + Name + "\"") + ",\"via\":\"device\"}");
                }
                default:
                    return Json(404, "{\"error\":\"not_found\"}");
            }
        }

        /// <summary>A reply with a JSON body.</summary>
        public static HttpReply Json(long status, string json, string retryAfter = null)
        {
            var reply = new HttpReply { Status = status, Text = json, Body = Encoding.UTF8.GetBytes(json ?? "") };
            if (status < 200 || status >= 300) reply.Error = "HTTP/1.1 " + status;
            if (retryAfter != null) reply.Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Retry-After"] = retryAfter };
            return reply;
        }

        /// <summary>An OAuth error reply: <c>{"error": …}</c> with <paramref name="status"/> (400 by default).</summary>
        public static HttpReply Error(string error, long status = 400) => Json(status, "{\"error\":\"" + error + "\"}");

        /// <summary>No answer at all: the connection failed.</summary>
        public static HttpReply NoAnswer() => new HttpReply { Status = 0, Error = "Cannot connect to destination host" };

        /// <summary>The URL's path, without the query.</summary>
        public static string PathOf(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri)) return url;
            return uri.AbsolutePath;
        }
    }
}
