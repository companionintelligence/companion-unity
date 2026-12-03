using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Net;

namespace Companion.Core.Auth
{
    /// <summary>Where a <see cref="DeviceSignIn"/> is.</summary>
    public enum DeviceSignInState
    {
        /// <summary>Not signed in, and nothing under way.</summary>
        Idle,
        /// <summary>Talking to the server: its sign-in status, a new code, or whether a kept sign-in still holds.</summary>
        Checking,
        /// <summary>The server needs no sign-in (<c>{"enabled": false}</c>, or the code route answered 404).</summary>
        NotNeeded,
        /// <summary>A code to approve on another device: <see cref="DeviceSignIn.UserCode"/>, its addresses and expiry.</summary>
        ShowingCode,
        /// <summary>A token is kept for this server: <see cref="DeviceSignIn.Email"/> and <see cref="DeviceSignIn.Name"/>.</summary>
        SignedIn,
        /// <summary>Something went wrong: <see cref="DeviceSignIn.Problem"/> and <see cref="DeviceSignIn.Message"/> say what.</summary>
        Failed,
        /// <summary>The code ran out before it was approved.</summary>
        Expired,
        /// <summary>The person declined the sign-in.</summary>
        Denied,
    }

    /// <summary>Why a <see cref="DeviceSignIn"/> failed, or the note an <see cref="DeviceSignInState.Idle"/> state carries.</summary>
    public enum DeviceSignInProblem
    {
        None,
        /// <summary>The app has no usable address for the server (the Scan server, or CI Portal).</summary>
        NoServer,
        /// <summary>No answer, or a status other than 200: the server could not be reached.</summary>
        Unreachable,
        /// <summary>
        /// No code sign-in there: the server answered 200 with something other than a sign-in status (a web page), or a
        /// server that always signs in (no status route, as CI Portal) answered 404 for the code.
        /// </summary>
        NotSupported,
        /// <summary>429: too many sign-in attempts; <see cref="DeviceSignIn.RetryAtMs"/> says when to try again.</summary>
        TooManyRequests,
        /// <summary>503 <c>temporarily_unavailable</c>.</summary>
        Unavailable,
        /// <summary>400 <c>invalid_client</c>: the server does not know this app's client id.</summary>
        InvalidClient,
        /// <summary>400 <c>invalid_request</c>.</summary>
        InvalidRequest,
        /// <summary>The token route said <c>invalid_grant</c>: the code is not (or no longer) valid there.</summary>
        InvalidGrant,
        /// <summary>Another refusal from the server.</summary>
        Refused,
        /// <summary>A 200 reply without what it must carry.</summary>
        BadReply,
        /// <summary>Not a failure: the kept sign-in was refused (401 or 403), so it was dropped. Comes with Idle.</summary>
        SessionEnded,
        /// <summary>Not a failure: the person signed out. Comes with Idle.</summary>
        SignedOut,
        /// <summary>
        /// The server is https, but the address it gave to sign in at is plain http, so the code is not shown. A Scan server
        /// behind its proxy without APP_BASE_URL gave <c>http://localhost:8000/…</c> (review of the iOS clients, 2026-12-02,
        /// C-02).
        /// </summary>
        InsecureAddress,
    }

    /// <summary>The sign-in client ids of the Unity apps, as the Scan server and CI Portal know them.</summary>
    public static class DeviceClientIds
    {
        public const string Scan = "companion-unity-scan";
        public const string Compass = "companion-unity-compass";
        public const string Avatar = "companion-unity-avatar";
    }

    /// <summary>
    /// "Sign in with a code" for a Companion Account: the OAuth device authorization grant (RFC 8628) a Companion Scan
    /// server serves, as a state machine with no Unity in it. The server's routes:
    /// <list type="bullet">
    /// <item><c>GET /authenticate/status</c> → <c>{"enabled": bool}</c>. False: no sign-in is needed there.</item>
    /// <item><c>POST /authenticate/device/code {client_id, device_name, device_platform}</c> → <c>{device_code, user_code,
    /// verification_uri, verification_uri_complete, expires_in, interval}</c>. From an https server, a plain-http address is
    /// refused (<see cref="DeviceSignInProblem.InsecureAddress"/>).</item>
    /// <item><c>POST /authenticate/device/token {grant_type, device_code, client_id}</c> → 200 <c>{access_token, token_type,
    /// expires_in, email, name}</c>, or 400 <c>authorization_pending</c>, <c>slow_down</c>, <c>access_denied</c>,
    /// <c>expired_token</c> or <c>invalid_grant</c>.</item>
    /// <item><c>GET /authenticate/whoami</c> with the token → 200 <c>{sub, email, name, via}</c> while it is valid; 401 or 403
    /// when it is not.</item>
    /// </list>
    /// <para><b>Driving it.</b> <see cref="Begin"/> when the sign-in page opens, <see cref="NewCode"/>, <see cref="Cancel"/>,
    /// <see cref="SignOut"/>, and <see cref="Tick"/> often (each frame): it sends a poll when one is due and notices the
    /// code's expiry. Polls go no faster than the server's interval, measured from the previous poll's reply; <c>slow_down</c>
    /// adds 5 s for the rest of that code; a poll with no answer is tried again on the same interval while the code lives.
    /// Replies are handled when the transport's task completes: on the main thread in Unity, at once for a test's
    /// completed task.</para>
    /// <para>The token is kept in the <see cref="ISignInStore"/> given (one per app and server origin); signing out drops it.
    /// The server keeps no list to revoke. <see cref="ValidateStoredSession"/> checks a kept token with whoami at start.
    /// Neither the device code nor the token is ever logged or put in <see cref="Message"/>.</para>
    /// <para><b>Other servers.</b> The routes above and the wording ("Scan server") are <see cref="DeviceSignInEndpoints.ScanServer"/>,
    /// the default. <see cref="DeviceSignInEndpoints.Portal"/> signs in to CI Portal instead (<see cref="PortalSignIn"/> wraps
    /// it): no status request, a scope in the code request, no whoami. A token reply's <c>refresh_token</c>,
    /// <c>expires_in</c> (kept as a time on the wall clock) and <c>scope</c> are kept when it has them, and the email and
    /// name come from the access token's claims when the reply has neither field.</para>
    /// </summary>
    public sealed class DeviceSignIn
    {
        public const string StatusPath = "/authenticate/status";
        public const string CodePath = "/authenticate/device/code";
        public const string TokenPath = "/authenticate/device/token";
        public const string WhoAmIPath = "/authenticate/whoami";
        public const string DeviceCodeGrantType = "urn:ietf:params:oauth:grant-type:device_code";

        /// <summary>The interval when the server names none (RFC 8628, section 3.2).</summary>
        public const int DefaultIntervalSeconds = 5;
        /// <summary>What <c>slow_down</c> adds to the interval, for the rest of the code.</summary>
        public const int SlowDownSeconds = 5;
        /// <summary>The shortest interval taken, whatever the server says.</summary>
        public const int MinIntervalSeconds = 1;
        /// <summary>The longest device name and platform sent.</summary>
        public const int MaxDeviceFieldLength = 64;
        /// <summary>The wait after a 429 that names none.</summary>
        public const int DefaultRetryAfterSeconds = 10;
        /// <summary>Each request's timeout.</summary>
        public const int RequestTimeoutSeconds = 15;

        private readonly IHttpTransport _transport;
        private readonly ISignInStore _store;
        private readonly Func<long> _clockMs;
        private readonly Func<long> _unixTimeMs;
        private readonly string _logPrefix;
        private CancellationTokenSource _cancel = new CancellationTokenSource();
        // Bumped by Cancel, NewCode, SignOut and every new flow: a reply to an older request is dropped.
        private int _generation;
        private bool _pollInFlight;
        // Never logged, never shown.
        private string _deviceCode;
        private long _nextPollAtMs;
        private bool? _enabled;
        private bool _unauthorizedInFlight;

        /// <summary>
        /// A client for <paramref name="clientId"/> on <paramref name="server"/>, keeping its token in <paramref name="store"/>
        /// (one for this app and server; null keeps it in memory only, as for an app with no server address).
        /// <paramref name="clockMs"/> is a monotonic clock in milliseconds (a Stopwatch's by default), for polls and the
        /// code's expiry. <paramref name="endpoints"/> are the server's routes and name (null: a Companion Scan server's,
        /// <see cref="DeviceSignInEndpoints.ScanServer"/>). <paramref name="unixTimeMs"/> is the wall clock in Unix
        /// milliseconds (the system's by default), for the token's expiry, which is kept across restarts.
        /// </summary>
        public DeviceSignIn(IHttpTransport transport, ISignInStore store, string clientId, EndpointUrl server,
                            string deviceName, string devicePlatform, Func<long> clockMs = null,
                            DeviceSignInEndpoints endpoints = null, Func<long> unixTimeMs = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _store = store ?? new MemorySignInStore();
            if (string.IsNullOrWhiteSpace(clientId)) throw new ArgumentException("A client id is needed.", nameof(clientId));
            ClientId = clientId.Trim();
            Server = server;
            DeviceName = Field(deviceName);
            DevicePlatform = Field(devicePlatform);
            _clockMs = clockMs ?? MonotonicMs;
            _unixTimeMs = unixTimeMs ?? UnixTimeMs;
            Endpoints = endpoints ?? DeviceSignInEndpoints.ScanServer;
            _logPrefix = "[sign-in] " + ClientId + (Endpoints == DeviceSignInEndpoints.ScanServer ? string.Empty : " (" + Endpoints.ServerLabel + ")") + ": ";
            // A server without a status route always signs in.
            if (Endpoints.StatusPath == null) _enabled = true;
            if (!server.IsValid)
            {
                // Said quietly: an app without a Scan server address is not an error until someone opens the page.
                State = DeviceSignInState.Failed;
                Problem = DeviceSignInProblem.NoServer;
                Message = NoServerMessage;
            }
            else if (HasToken)
            {
                State = DeviceSignInState.SignedIn;
            }
        }

        public string ClientId { get; }
        /// <summary>The server this signs in to (the Scan server, or CI Portal). Invalid when the app has no usable address.</summary>
        public EndpointUrl Server { get; }
        /// <summary>The server's routes and what the messages call it: <see cref="DeviceSignInEndpoints.ScanServer"/> by default.</summary>
        public DeviceSignInEndpoints Endpoints { get; }
        /// <summary>The server's origin (<c>https://host:port</c>), which the token is kept for.</summary>
        public string Origin => SettingsSignInStore.OriginOf(Server);
        /// <summary>What the code request names the device as, trimmed to 64 characters.</summary>
        public string DeviceName { get; }
        public string DevicePlatform { get; }

        public DeviceSignInState State { get; private set; } = DeviceSignInState.Idle;
        public DeviceSignInProblem Problem { get; private set; }
        /// <summary>A line for the page: what is happening or what went wrong. Never holds the device code or the token.</summary>
        public string Message { get; private set; } = string.Empty;

        /// <summary>The code to approve, as the server gave it (such as <c>WDJBMJHT</c>); null unless a code was given.</summary>
        public string UserCode { get; private set; }
        /// <summary>The code in groups of four for reading aloud and typing: <c>WDJB-MJHT</c>.</summary>
        public string GroupedCode => GroupCode(UserCode);
        /// <summary>Where to approve it: <c>https://host/authenticate/device</c>.</summary>
        public string VerificationUri { get; private set; }
        /// <summary>The same with the code in it, for the QR code; <see cref="VerificationUri"/> when the server sent none.</summary>
        public string VerificationUriComplete { get; private set; }
        /// <summary>When the code runs out, on this client's clock.</summary>
        public long ExpiresAtMs { get; private set; }
        /// <summary>Seconds between polls now: the server's interval, plus 5 for each <c>slow_down</c>.</summary>
        public int IntervalSeconds { get; private set; } = DefaultIntervalSeconds;
        /// <summary>When the next poll goes, on this client's clock.</summary>
        public long NextPollAtMs => _nextPollAtMs;
        /// <summary>Polls sent for the current code.</summary>
        public int Polls { get; private set; }
        /// <summary>After a 429, when a new code may be asked for; 0 otherwise.</summary>
        public long RetryAtMs { get; private set; }
        /// <summary>True once whoami (or a sign-in in this run) confirmed the kept token.</summary>
        public bool Verified { get; private set; }

        /// <summary>
        /// The server's answer to its sign-in status, once asked: true, false, or null (not asked, or no answer). Always
        /// true for a server without a status route (<see cref="DeviceSignInEndpoints.StatusPath"/> null).
        /// </summary>
        public bool? Enabled => _enabled;

        /// <summary>True while a token is kept for this server.</summary>
        public bool HasToken => !string.IsNullOrEmpty(_store.Session?.token);
        /// <summary>The kept token, for <c>Authorization: Bearer</c> on this server only; null when signed out. Never log or show it.</summary>
        public string AccessToken
        {
            get
            {
                string token = _store.Session?.token;
                return string.IsNullOrEmpty(token) ? null : token;
            }
        }
        public string Email => _store.Session?.email;
        public string Name => _store.Session?.name;
        /// <summary>Who is signed in, for the page: the name and the email, or whichever the server gave.</summary>
        public string Account
        {
            get
            {
                ShellSession session = _store.Session;
                if (session == null) return string.Empty;
                bool name = !string.IsNullOrWhiteSpace(session.name), email = !string.IsNullOrWhiteSpace(session.email);
                if (name && email) return session.name + " (" + session.email + ")";
                return name ? session.name : email ? session.email : "your Companion Account";
            }
        }

        /// <summary>Seconds until the code runs out (0 once it has, or when no code is shown).</summary>
        public int SecondsLeft
        {
            get
            {
                if (State != DeviceSignInState.ShowingCode) return 0;
                long left = ExpiresAtMs - _clockMs();
                return left <= 0 ? 0 : (int)((left + 999) / 1000);
            }
        }

        /// <summary>True while a request of the main flow (status, code, poll or whoami) is out.</summary>
        public bool Busy => State == DeviceSignInState.Checking || _pollInFlight;

        /// <summary>Whether <see cref="NewCode"/> would ask for one now (a server is set and no 429 wait is running).</summary>
        public bool CanAskForCode => Server.IsValid && State != DeviceSignInState.Checking && State != DeviceSignInState.NotNeeded &&
                                     _clockMs() >= RetryAtMs;

        /// <summary>Raised after every change of state, code, interval or account (on the thread that completed the reply).</summary>
        public event Action Changed;

        // ── What the page does ───────────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// The page opened: signed in already, it stays so (checking the token first if that has not been done in this
        /// run and the server has whoami); a code already shown stays shown; otherwise it asks the server whether sign-in
        /// is on (when it has a status route), and for a code.
        /// </summary>
        public void Begin()
        {
            if (!Server.IsValid)
            {
                SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.NoServer, NoServerMessage);
                return;
            }
            if (State == DeviceSignInState.Checking || State == DeviceSignInState.ShowingCode) return;
            if (HasToken)
            {
                if (!Verified && Endpoints.WhoAmIPath != null) ValidateStoredSession();
                else SetState(DeviceSignInState.SignedIn, string.Empty);
                return;
            }
            StartFlow(skipStatus: false);
        }

        /// <summary>Drops the code shown (if any) and asks for a new one.</summary>
        public void NewCode()
        {
            if (!Server.IsValid)
            {
                SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.NoServer, NoServerMessage);
                return;
            }
            long now = _clockMs();
            if (now < RetryAtMs)
            {
                SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.TooManyRequests, TooManyMessage(RetryAtMs - now));
                return;
            }
            StartFlow(skipStatus: _enabled == true);
        }

        /// <summary>Stops whatever is under way: no more polls. Signed in, it stays signed in; otherwise Idle.</summary>
        public void Cancel()
        {
            Abandon();
            if (HasToken) SetState(DeviceSignInState.SignedIn, string.Empty);
            else SetProblem(DeviceSignInState.Idle, DeviceSignInProblem.None, string.Empty);
        }

        /// <summary>Forgets the token kept for this server (the server keeps nothing to revoke) and stops anything under way.</summary>
        public void SignOut()
        {
            Abandon();
            _store.Session = null;
            Verified = false;
            Log("signed out");
            SetProblem(DeviceSignInState.Idle, DeviceSignInProblem.SignedOut, "Signed out.");
        }

        /// <summary>Call often (each frame). While a code is shown it sends the next poll when it is due, and ends at the code's expiry.</summary>
        public void Tick()
        {
            if (State != DeviceSignInState.ShowingCode) return;
            long now = _clockMs();
            if (now >= ExpiresAtMs)
            {
                Expire();
                return;
            }
            if (_pollInFlight || now < _nextPollAtMs) return;
            Poll(_generation);
        }

        /// <summary>
        /// Checks a kept token with whoami (the app does this at start): 200 keeps it, and the account's name and email are
        /// brought up to date; 401 or 403 drops it (Idle, <see cref="DeviceSignInProblem.SessionEnded"/>); no answer keeps it
        /// unverified, since the server may only be out of reach. A server without whoami
        /// (<see cref="DeviceSignInEndpoints.WhoAmIPath"/> null) has nothing to check it with: the token stays as it is.
        /// </summary>
        public void ValidateStoredSession()
        {
            if (!Server.IsValid || !HasToken || Endpoints.WhoAmIPath == null) return;
            int generation = NextFlow();
            string token = AccessToken;
            SetState(DeviceSignInState.Checking, "Checking your sign-in…");
            Send(HttpCall.Get(Server.Combine(Endpoints.WhoAmIPath)).WithBearer(token), reply =>
            {
                if (generation != _generation) return;
                switch (ReadWhoAmI(reply, token))
                {
                    case WhoAmI.Valid:
                        Verified = true;
                        Log("the kept sign-in holds");
                        SetState(DeviceSignInState.SignedIn, string.Empty);
                        break;
                    case WhoAmI.Refused:
                        Log("the kept sign-in was refused; it is dropped");
                        SetProblem(DeviceSignInState.Idle, DeviceSignInProblem.SessionEnded, "Your sign-in has ended. Sign in again.");
                        break;
                    default:
                        Verified = false;
                        SetState(DeviceSignInState.SignedIn, "Couldn't check your sign-in (" + Describe(reply) + "). It is kept.");
                        break;
                }
            });
        }

        /// <summary>
        /// A Scan-server request came back 401. Says through <paramref name="needsSignIn"/> whether to show the sign-in page:
        /// with a token kept, whoami decides (a refused token is dropped, and then yes); without one, yes when the server
        /// says sign-in is on. No while another such check is out, or when the server cannot be asked.
        /// <para>A server without whoami cannot check a kept token: the answer is no, at once (CI Portal's tokens are renewed
        /// instead, <see cref="PortalSignIn.RenewAfterUnauthorizedAsync(string, CancellationToken)"/>). A server without a status
        /// route always signs in: with no token kept, the answer is yes, at once.</para>
        /// </summary>
        public void HandleUnauthorized(Action<bool> needsSignIn)
        {
            if (needsSignIn == null) throw new ArgumentNullException(nameof(needsSignIn));
            if (!Server.IsValid || _unauthorizedInFlight)
            {
                needsSignIn(false);
                return;
            }
            if (HasToken ? Endpoints.WhoAmIPath == null : Endpoints.StatusPath == null)
            {
                needsSignIn(!HasToken);
                return;
            }
            _unauthorizedInFlight = true;
            if (HasToken)
            {
                string token = AccessToken;
                Send(HttpCall.Get(Server.Combine(Endpoints.WhoAmIPath)).WithBearer(token), reply =>
                {
                    _unauthorizedInFlight = false;
                    bool wasCurrent = AccessToken == token;
                    WhoAmI answer = ReadWhoAmI(reply, token);
                    // Only the token that was checked ends: one signed in since then stays, and needs no prompt.
                    bool ended = answer == WhoAmI.Refused && wasCurrent;
                    if (ended)
                    {
                        Abandon();
                        Log("a request was refused and so was the kept sign-in; it is dropped");
                        SetProblem(DeviceSignInState.Idle, DeviceSignInProblem.SessionEnded, "Your sign-in has ended. Sign in again.");
                    }
                    needsSignIn(ended);
                }, cancellable: false);
                return;
            }
            Send(HttpCall.Get(Server.Combine(Endpoints.StatusPath)), reply =>
            {
                _unauthorizedInFlight = false;
                bool known = TryReadStatus(reply, out bool enabled, out _, out _);
                if (known) _enabled = enabled;
                needsSignIn(known && enabled);
            }, cancellable: false);
        }

        // ── The flow ─────────────────────────────────────────────────────────────────────────────────────────────────

        private void StartFlow(bool skipStatus)
        {
            int generation = NextFlow();
            if (skipStatus || Endpoints.StatusPath == null)
            {
                RequestCode(generation);
                return;
            }
            SetState(DeviceSignInState.Checking, "Checking the " + Label + "…");
            Send(HttpCall.Get(Server.Combine(Endpoints.StatusPath)), reply =>
            {
                if (generation != _generation) return;
                if (!TryReadStatus(reply, out bool enabled, out DeviceSignInProblem problem, out string why))
                {
                    _enabled = null;
                    SetProblem(DeviceSignInState.Failed, problem, why);
                    return;
                }
                _enabled = enabled;
                if (!enabled)
                {
                    Log("the server needs no sign-in");
                    SetProblem(DeviceSignInState.NotNeeded, DeviceSignInProblem.None, "This " + Label + " needs no sign-in.");
                    return;
                }
                RequestCode(generation);
            });
        }

        private void RequestCode(int generation)
        {
            SetState(DeviceSignInState.Checking, "Getting a code…");
            string body = Endpoints.Scope == null
                ? MiniJson.Object(("client_id", ClientId), ("device_name", DeviceName), ("device_platform", DevicePlatform))
                : MiniJson.Object(("client_id", ClientId), ("scope", Endpoints.Scope), ("device_name", DeviceName), ("device_platform", DevicePlatform));
            Send(HttpCall.PostJson(Server.Combine(Endpoints.CodePath), body), reply =>
            {
                if (generation != _generation) return;
                long now = _clockMs();
                if (reply.Status == 200 && !reply.Cancelled && !reply.TimedOut)
                {
                    TakeCode(reply.Text, now);
                    return;
                }
                MiniJson.TryGetString(reply.Text, "error", out string error);
                switch (reply.Status)
                {
                    case 404:
                        if (Endpoints.StatusPath == null)
                        {
                            // A server that always signs in has the route: a 404 is another server at this address.
                            SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.NotSupported, "The " + Label + " has no sign-in with a code at this address: is the address right?");
                            return;
                        }
                        _enabled = false;
                        SetProblem(DeviceSignInState.NotNeeded, DeviceSignInProblem.None, "This " + Label + " needs no sign-in.");
                        return;
                    case 429:
                        RetryAtMs = now + RetryAfterSeconds(reply) * 1000L;
                        SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.TooManyRequests, TooManyMessage(RetryAtMs - now));
                        return;
                    case 503:
                        SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.Unavailable, "Sign-in is not available on the " + Label + " right now. Try again later.");
                        return;
                    case 400:
                        if (error == "invalid_client")
                            SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.InvalidClient, "The " + Label + " does not know this app (" + ClientId + ").");
                        else if (error == "invalid_request")
                            SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.InvalidRequest, "The " + Label + " refused the request for a code (invalid_request).");
                        else
                            SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.Refused, "The " + Label + " refused to give a code (" + Describe(reply) + ").");
                        return;
                }
                SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.Unreachable, "Couldn't get a code from the " + Label + " (" + Describe(reply) + ").");
            });
        }

        private void TakeCode(string json, long now)
        {
            MiniJson.TryGetString(json, "device_code", out string deviceCode);
            MiniJson.TryGetString(json, "user_code", out string userCode);
            MiniJson.TryGetString(json, "verification_uri", out string uri);
            MiniJson.TryGetString(json, "verification_uri_complete", out string complete);
            bool hasExpiry = MiniJson.TryGetNumber(json, "expires_in", out double expiresIn);
            bool hasInterval = MiniJson.TryGetNumber(json, "interval", out double interval);
            if (string.IsNullOrEmpty(deviceCode) || string.IsNullOrWhiteSpace(userCode) || userCode.Length > 32 ||
                !IsWebAddress(uri) || !hasExpiry || expiresIn < 1)
            {
                SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.BadReply, "The " + Label + "'s code was not usable.");
                return;
            }
            // An https server's sign-in page is https too. A plain-http address would carry the sign-in in the clear, and the
            // one a Scan server gives from behind its proxy without APP_BASE_URL, http://localhost:8000/…, no phone can open
            // (review of the iOS clients, 2026-12-02, C-02).
            string plain = !Server.IsHttps ? null : IsPlainHttp(uri) ? uri : IsPlainHttp(complete) ? complete : null;
            if (plain != null)
            {
                // Without its query: verification_uri_complete carries the code.
                string shown = Truncate(new Uri(plain.Trim()).GetLeftPart(UriPartial.Path), 120);
                Log("the code's address to sign in at is plain http: " + shown);
                SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.InsecureAddress,
                           "The " + Label + " gave a sign-in address that is not https (" + shown + "), so this app does not show it. " +
                           "Its owner sets the address it gives: APP_BASE_URL on a Companion Scan server.");
                return;
            }
            _deviceCode = deviceCode;
            UserCode = userCode.Trim();
            VerificationUri = uri.Trim();
            VerificationUriComplete = IsWebAddress(complete) ? complete.Trim() : VerificationUri;
            IntervalSeconds = Math.Max(MinIntervalSeconds, hasInterval ? (int)Math.Ceiling(Math.Min(interval, 3600)) : DefaultIntervalSeconds);
            ExpiresAtMs = now + (long)(Math.Min(expiresIn, 86400) * 1000);
            _nextPollAtMs = now + IntervalSeconds * 1000L;
            Polls = 0;
            Log("a code is shown (expires in " + (int)expiresIn + " s, polls every " + IntervalSeconds + " s)");
            SetProblem(DeviceSignInState.ShowingCode, DeviceSignInProblem.None, "Approve this code on your phone.");
        }

        private void Poll(int generation)
        {
            _pollInFlight = true;
            Polls++;
            string body = MiniJson.Object(("grant_type", DeviceCodeGrantType), ("device_code", _deviceCode), ("client_id", ClientId));
            Send(HttpCall.PostJson(Server.Combine(Endpoints.TokenPath), body), reply =>
            {
                if (generation != _generation) return;
                _pollInFlight = false;
                if (State != DeviceSignInState.ShowingCode) return;
                long now = _clockMs();
                if (reply.Status == 200 && !reply.Cancelled && !reply.TimedOut)
                {
                    TakeToken(reply.Text);
                    return;
                }
                MiniJson.TryGetString(reply.Text, "error", out string error);
                if (reply.Status >= 400 && reply.Status < 500 && !string.IsNullOrEmpty(error))
                {
                    switch (error)
                    {
                        case "authorization_pending":
                            Wait(now, IntervalSeconds);
                            return;
                        case "slow_down":
                            IntervalSeconds += SlowDownSeconds;
                            Log("slow_down: polls every " + IntervalSeconds + " s now");
                            Wait(now, IntervalSeconds);
                            Changed?.Invoke();
                            return;
                        case "access_denied":
                            EndCode();
                            Log("the sign-in was declined");
                            SetProblem(DeviceSignInState.Denied, DeviceSignInProblem.None, "The sign-in was declined. Get a new code to try again.");
                            return;
                        case "expired_token":
                            Expire();
                            return;
                        case "invalid_grant":
                            EndCode();
                            SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.InvalidGrant, "The " + Label + " no longer takes this code. Get a new code to try again.");
                            return;
                        case "invalid_client":
                            EndCode();
                            SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.InvalidClient, "The " + Label + " does not know this app (" + ClientId + ").");
                            return;
                        case "invalid_request":
                        case "unsupported_grant_type":
                            EndCode();
                            SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.InvalidRequest, "The " + Label + " refused the sign-in request (" + error + ").");
                            return;
                    }
                }
                // No answer, a server error or a 429: try again on the same interval while the code lives.
                if (now >= ExpiresAtMs)
                {
                    Expire();
                    return;
                }
                int wait = IntervalSeconds;
                if (reply.Status == 429) wait = Math.Max(wait, RetryAfterSeconds(reply));
                Wait(now, wait);
            });
        }

        private void TakeToken(string json)
        {
            if (!TokenReply.TryRead(json, _unixTimeMs(), out string token, out string refreshToken, out long expiresAtUnixMs, out string scope))
            {
                EndCode();
                SetProblem(DeviceSignInState.Failed, DeviceSignInProblem.BadReply, "The " + Label + "'s sign-in reply was not usable.");
                return;
            }
            // The reply's email and name when it has the fields (a null too, as a Scan server sends it); else the access
            // token's claims (CI Portal's reply has neither, its JWT has both).
            bool hasEmail = MiniJson.TryGetStringOrNull(json, "email", out string email);
            bool hasName = MiniJson.TryGetStringOrNull(json, "name", out string name);
            if (!hasEmail || !hasName)
            {
                string claims = JwtClaims.PayloadJson(token);
                if (!hasEmail) MiniJson.TryGetString(claims, "email", out email);
                if (!hasName) MiniJson.TryGetString(claims, "name", out name);
            }
            EndCode();
            _store.Session = new ShellSession
            {
                token = token,
                server = Origin,
                email = email,
                name = name,
                refreshToken = refreshToken,
                expiresAtUnixMs = expiresAtUnixMs,
                scope = scope,
            };
            Verified = true;
            Log("signed in" + (refreshToken != null ? " (with a refresh token)" : string.Empty));
            SetProblem(DeviceSignInState.SignedIn, DeviceSignInProblem.None, string.Empty);
        }

        private void Wait(long now, int seconds)
        {
            _nextPollAtMs = now + Math.Max(MinIntervalSeconds, seconds) * 1000L;
        }

        private void Expire()
        {
            EndCode();
            Log("the code expired");
            SetProblem(DeviceSignInState.Expired, DeviceSignInProblem.None, "The code expired. Get a new code to try again.");
        }

        /// <summary>Forgets the device code: no more polls for it.</summary>
        private void EndCode()
        {
            _deviceCode = null;
            _pollInFlight = false;
        }

        /// <summary>A new flow: earlier replies are dropped and their requests aborted.</summary>
        private int NextFlow()
        {
            Abandon();
            return _generation;
        }

        private void Abandon()
        {
            _generation++;
            EndCode();
            CancellationTokenSource old = _cancel;
            _cancel = new CancellationTokenSource();
            try
            {
                old.Cancel();
            }
            catch (AggregateException e)
            {
                Log("cancelling a request threw " + e.GetBaseException().GetType().Name);
            }
            old.Dispose();
        }

        // ── Replies ──────────────────────────────────────────────────────────────────────────────────────────────────

        private enum WhoAmI { Valid, Refused, Unknown }

        private WhoAmI ReadWhoAmI(HttpReply reply, string token)
        {
            if (reply.Status == 200 && !reply.Cancelled && !reply.TimedOut)
            {
                // The token may have changed while whoami was out (signed out, or signed in again): only that one is updated.
                ShellSession session = _store.Session;
                if (session != null && session.token == token)
                {
                    // A field that is there (a null name too) replaces the kept one; one that is missing leaves it.
                    bool hasEmail = MiniJson.TryGetStringOrNull(reply.Text, "email", out string email);
                    bool hasName = MiniJson.TryGetStringOrNull(reply.Text, "name", out string name);
                    if ((hasEmail && email != session.email) || (hasName && name != session.name))
                    {
                        // Only the account changes: a refresh token, expiry and scope kept with the token stay.
                        _store.Session = session.WithAccount(hasEmail ? email : session.email, hasName ? name : session.name);
                    }
                }
                return WhoAmI.Valid;
            }
            if (reply.Status == 401 || reply.Status == 403)
            {
                ShellSession session = _store.Session;
                if (session != null && session.token == token) _store.Session = null;
                Verified = false;
                return WhoAmI.Refused;
            }
            return WhoAmI.Unknown;
        }

        private bool TryReadStatus(HttpReply reply, out bool enabled, out DeviceSignInProblem problem, out string why)
        {
            enabled = false;
            if (reply.Status != 200 || reply.Cancelled || reply.TimedOut)
            {
                problem = DeviceSignInProblem.Unreachable;
                why = "Couldn't reach the " + Label + " (" + Describe(reply) + ").";
                return false;
            }
            if (!MiniJson.TryGetBool(reply.Text, "enabled", out enabled))
            {
                problem = DeviceSignInProblem.NotSupported;
                why = "The " + Label + " did not say whether it signs in with a code: is the address right, and the server up to date?";
                return false;
            }
            problem = DeviceSignInProblem.None;
            why = null;
            return true;
        }

        private static int RetryAfterSeconds(HttpReply reply)
        {
            string value = reply.Header("Retry-After");
            if (!string.IsNullOrWhiteSpace(value) && int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds) && seconds > 0)
                return Math.Min(seconds, 3600);
            return DefaultRetryAfterSeconds;
        }

        /// <summary>What a failed reply was, for a message: "HTTP 503", "HTTP 400: invalid_request", or the transport's error.</summary>
        internal static string Describe(HttpReply reply)
        {
            if (reply.Cancelled) return "cancelled";
            if (reply.TimedOut) return "no answer in time";
            if (reply.Status > 0)
            {
                MiniJson.TryGetString(reply.Text, "error", out string error);
                return "HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(error) ? string.Empty : ": " + Truncate(error, 60));
            }
            return string.IsNullOrEmpty(reply.Error) ? "no answer" : Truncate(reply.Error, 120);
        }

        // ── Sending ──────────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Sends <paramref name="call"/> and hands its reply to <paramref name="handle"/>: at once when the task is already
        /// complete, else when it completes (on the main thread with UnityHttpTransport). A transport that throws, or a
        /// task that fails, gives a reply with status 0.
        /// </summary>
        private void Send(HttpCall call, Action<HttpReply> handle, bool cancellable = true)
        {
            call.TimeoutSeconds = RequestTimeoutSeconds;
            Task<HttpReply> task;
            try
            {
                task = _transport.SendAsync(call, cancellable ? _cancel.Token : CancellationToken.None);
            }
            catch (Exception e)
            {
                task = Task.FromResult(HttpReply.Refused(e.Message));
            }
            if (task == null) task = Task.FromResult(HttpReply.Refused("No reply."));
            if (task.IsCompleted)
            {
                handle(ReplyOf(task));
                return;
            }
            task.ContinueWith(t => handle(ReplyOf(t)), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        internal static HttpReply ReplyOf(Task<HttpReply> task)
        {
            if (task.Status == TaskStatus.RanToCompletion && task.Result != null) return task.Result;
            if (task.IsCanceled) return new HttpReply { Status = 0, Error = "Cancelled.", Cancelled = true };
            return HttpReply.Refused(task.Exception != null ? task.Exception.GetBaseException().Message : "No reply.");
        }

        // ── State ────────────────────────────────────────────────────────────────────────────────────────────────────

        private void SetState(DeviceSignInState state, string message)
        {
            State = state;
            Problem = DeviceSignInProblem.None;
            Message = message ?? string.Empty;
            Changed?.Invoke();
        }

        private void SetProblem(DeviceSignInState state, DeviceSignInProblem problem, string message)
        {
            State = state;
            Problem = problem;
            Message = message ?? string.Empty;
            if (state == DeviceSignInState.Failed) Log("failed: " + problem);
            Changed?.Invoke();
        }

        /// <summary>What the messages call the server: "Scan server", "CI Portal".</summary>
        private string Label => Endpoints.ServerLabel;

        private string NoServerMessage => "Sign-in needs a " + Label + " address, and this app has none set.";

        private static string TooManyMessage(long waitMs)
        {
            long seconds = Math.Max(1, (waitMs + 999) / 1000);
            return "Too many sign-in attempts. Try again in " + seconds.ToString(CultureInfo.InvariantCulture) + " s.";
        }

        private void Log(string what) => CoreLog.Info(_logPrefix + what);

        // ── For PortalSignIn ─────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// The kept sign-in was refused where it is renewed (CI Portal said <c>invalid_grant</c>): drops it, both tokens, and
        /// goes Idle with <see cref="DeviceSignInProblem.SessionEnded"/>, as a refused whoami does. A code being asked for or
        /// shown for a new sign-in carries on.
        /// </summary>
        internal void EndSession()
        {
            _store.Session = null;
            Verified = false;
            Log("the kept sign-in was refused; it is dropped");
            if (State == DeviceSignInState.ShowingCode || State == DeviceSignInState.Checking)
            {
                Changed?.Invoke();
                return;
            }
            Abandon();
            SetProblem(DeviceSignInState.Idle, DeviceSignInProblem.SessionEnded, "Your sign-in has ended. Sign in again.");
        }

        /// <summary>The server took the kept sign-in again (CI Portal renewed its token): it is <see cref="Verified"/>.</summary>
        internal void MarkVerified() => Verified = true;

        // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>A code in groups of four (<c>WDJBMJHT</c> → <c>WDJB-MJHT</c>), after dropping the spaces and dashes it had.</summary>
        public static string GroupCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return string.Empty;
            var plain = new StringBuilder(code.Length);
            foreach (char c in code)
            {
                if (c != '-' && c != ' ' && !char.IsWhiteSpace(c)) plain.Append(char.ToUpperInvariant(c));
            }
            var grouped = new StringBuilder(plain.Length + plain.Length / 4);
            for (int i = 0; i < plain.Length; i++)
            {
                if (i > 0 && i % 4 == 0) grouped.Append('-');
                grouped.Append(plain[i]);
            }
            return grouped.ToString();
        }

        /// <summary>A device name or platform as sent: trimmed, at most 64 characters, never a half surrogate pair.</summary>
        public static string Field(string value)
        {
            string trimmed = (value ?? string.Empty).Trim();
            if (trimmed.Length <= MaxDeviceFieldLength) return trimmed;
            int cut = MaxDeviceFieldLength;
            if (char.IsHighSurrogate(trimmed[cut - 1])) cut--;
            return trimmed.Substring(0, cut).TrimEnd();
        }

        /// <summary>An absolute http(s) address.</summary>
        private static bool IsWebAddress(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri uri)) return false;
            return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp;
        }

        private static bool IsPlainHttp(string value) =>
            !string.IsNullOrWhiteSpace(value) && Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri uri) && uri.Scheme == Uri.UriSchemeHttp;

        private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

        private static long MonotonicMs() => (long)(Stopwatch.GetTimestamp() * TicksToMs);

        private static long UnixTimeMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }
}
