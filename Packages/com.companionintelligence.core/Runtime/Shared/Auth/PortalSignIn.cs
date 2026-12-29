using System;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.Core.Auth
{
    /// <summary>What the last renewal of a <see cref="PortalSignIn"/>'s access token came to, for the sign-in kept now.</summary>
    public enum TokenRenewal
    {
        /// <summary>No renewal for this sign-in yet (or it was signed out).</summary>
        None,
        /// <summary>The last renewal gave a new access token and refresh token.</summary>
        Renewed,
        /// <summary>
        /// No answer, or 408, 429 or 5xx: both tokens are kept, and the renewal is tried again after
        /// <see cref="PortalSignIn.RetryAfterFailureSeconds"/>. A transient failure, not a reason to sign in again.
        /// </summary>
        Unreachable,
        /// <summary>CI Portal refused the refresh token (<c>invalid_grant</c> or <c>invalid_client</c>): both tokens were dropped. Sign in again.</summary>
        SignInNeeded,
        /// <summary>Another refusal, or a 200 without a token: both tokens are kept, and the renewal is tried again later.</summary>
        Failed,
    }

    /// <summary>
    /// A CI Portal sign-in for Companion Memory calls: the device grant (RFC 8628) through a <see cref="DeviceSignIn"/> set up
    /// for the Portal (<see cref="DeviceSignInEndpoints.Portal"/>), and the access token's renewal with its refresh token
    /// (RFC 6749 section 6). Engine-free. The Portal's routes, under its origin:
    /// <list type="bullet">
    /// <item><c>POST /api/auth/device/code {client_id, scope: "openid profile email", device_name, device_platform}</c> →
    /// <c>{device_code, user_code, verification_uri, verification_uri_complete, expires_in, interval}</c>; 400
    /// <c>invalid_client</c> or <c>invalid_scope</c>, 429 with <c>Retry-After</c>. There is no status route: the Portal
    /// always signs in.</item>
    /// <item><c>POST /api/auth/device/token {grant_type, device_code, client_id}</c> → 200 <c>{access_token (a JWT),
    /// token_type: "Bearer", expires_in, refresh_token, scope}</c>, or 400 <c>authorization_pending</c>, <c>slow_down</c>,
    /// <c>access_denied</c>, <c>expired_token</c> or <c>invalid_grant</c>.</item>
    /// <item><c>POST /api/auth/oauth2/token</c>, form-encoded <c>grant_type=refresh_token&amp;refresh_token=…&amp;client_id=…</c>
    /// (a public client: no secret) → 200 with a new access token and a new refresh token; 401 <c>invalid_grant</c> or
    /// <c>invalid_client</c> when the refresh token was used, ran out or was revoked, or the Memory picked for it is no
    /// longer the person's.</item>
    /// </list>
    /// <para><b>The tokens</b> are kept per Portal origin and app (client id) in the store <see cref="SignInStores"/> gives:
    /// the iOS Keychain on an iPhone, the Android Keystore on Android, PlayerPrefs (plain text) on macOS and in the Editor.
    /// Each refresh token works once: a renewal keeps the
    /// new pair before the new access token is handed out, only one renewal runs at a time (callers who need one meanwhile
    /// wait for the same answer), and a caller who stops waiting does not abort it, since the Portal may already have spent
    /// the old refresh token. The access token is renewed when it has <see cref="RefreshMarginSeconds"/> left, on this
    /// device's wall clock.
    /// Its email, name and audience are read from its claims, without checking its signature: Companion Memory checks it.</para>
    /// <para><b>Driving it.</b> The page drives <see cref="SignIn"/> (Begin, NewCode, Cancel, the code and its QR address);
    /// <see cref="Tick"/> runs each frame while a code is shown; <see cref="SignOut"/> drops both tokens. Memory calls use
    /// <see cref="GetAccessTokenAsync"/> and, after a 401, <see cref="RenewAfterUnauthorizedAsync(string, CancellationToken)"/>.
    /// Call everything from the main thread. A reply is handled, and the task given out completes, on the thread that
    /// completes the request: the main thread with UnityHttpTransport, at once for a test's completed task. Nothing moves to
    /// the thread pool, since the store is PlayerPrefs or a keychain. No token is ever logged or put in a message.</para>
    /// </summary>
    public sealed class PortalSignIn : IBearerTokenSource
    {
        public const string CodePath = "/api/auth/device/code";
        public const string TokenPath = "/api/auth/device/token";
        public const string RefreshPath = "/api/auth/oauth2/token";
        /// <summary>The scope the code request asks for: who the person is, for the Memory calls and the page.</summary>
        public const string DefaultScope = "openid profile email";
        public const string RefreshTokenGrantType = "refresh_token";
        /// <summary>How a Memory the person picked when approving appears in the access token's <c>aud</c>: <c>urn:ci:device:&lt;id&gt;</c>.</summary>
        public const string MemoryAudiencePrefix = "urn:ci:device:";
        /// <summary>An access token with less than this left is renewed before it is handed out.</summary>
        public const int RefreshMarginSeconds = 60;
        /// <summary>After a failed renewal (the tokens kept), the next one waits this long.</summary>
        public const int RetryAfterFailureSeconds = 10;
        /// <summary>A renewal's timeout: longer than other requests, since an answer lost after the Portal spent the refresh token means signing in again.</summary>
        public const int RefreshTimeoutSeconds = 30;

        /// <summary>What one renewal came to, for the callers waiting on it.</summary>
        private enum Outcome { Renewed, Unreachable, SignInNeeded, Failed, Superseded, NotTried }

        private readonly IHttpTransport _transport;
        private readonly ISignInStore _store;
        private readonly Func<long> _unixTimeMs;
        private readonly string _logPrefix;
        private Task<Outcome> _renewal;
        // The last renewal's outcome, and the refresh token of the sign-in it is about (null when that sign-in ended).
        private TokenRenewal _lastRenewal;
        private string _lastRenewalFor;
        private string _lastMessage = string.Empty;
        private long _retryAtUnixMs;
        // The token MemoryAudience was last read from, and what it was.
        private string _audienceOf;
        private string _audience;

        /// <summary>
        /// A Portal sign-in for <paramref name="clientId"/> (<see cref="DeviceClientIds"/>) on the Portal at
        /// <paramref name="portal"/>, keeping its tokens on <paramref name="settings"/> under the Portal's origin and the
        /// client id (null: on the device's own, as <see cref="SignInStores.For"/> gives it: the Keychain on an iPhone, the
        /// Android Keystore on Android, <see cref="ConfigOverrides.Store"/> elsewhere, PlayerPrefs in the player). An
        /// invalid address keeps nothing
        /// and reports <see cref="DeviceSignInProblem.NoServer"/>. <paramref name="clockMs"/> is a monotonic clock for the
        /// code's polls (a Stopwatch's by default); <paramref name="unixTimeMs"/> the wall clock in Unix milliseconds for the
        /// tokens' expiry (the system's by default).
        /// </summary>
        public PortalSignIn(IHttpTransport transport, ISettingsStore settings, string clientId, EndpointUrl portal,
                            string deviceName, string devicePlatform, Func<long> clockMs = null, Func<long> unixTimeMs = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            if (string.IsNullOrWhiteSpace(clientId)) throw new ArgumentException("A client id is needed.", nameof(clientId));
            _unixTimeMs = unixTimeMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            _store = SignInStores.For(settings, clientId.Trim(), portal) ?? new MemorySignInStore();
            SignIn = new DeviceSignIn(transport, _store, clientId, portal, deviceName, devicePlatform, clockMs, DeviceSignInEndpoints.Portal, _unixTimeMs);
            SignIn.Changed += () => Changed?.Invoke();
            _logPrefix = "[portal sign-in] " + SignIn.ClientId + ": ";
        }

        /// <summary>The sign-in with a code, for the page: Begin, NewCode, Cancel, the code, its QR address and the state.</summary>
        public DeviceSignIn SignIn { get; }

        public string ClientId => SignIn.ClientId;

        /// <summary>The Portal this signs in to; invalid when the app has no usable address.</summary>
        public EndpointUrl Portal => SignIn.Server;

        /// <summary>The Portal's origin (<c>https://host:port</c>), which the tokens are kept for.</summary>
        public string Origin => SignIn.Origin;

        /// <summary>True while a sign-in is kept for this Portal and app (its access token may have run out: it is renewed when asked for).</summary>
        public bool HasSession => SignIn.HasToken;

        /// <summary>The account's email and name, from the access token's claims.</summary>
        public string Email => SignIn.Email;

        /// <summary>For continuity checks across a renewal only. Services still verify the token.
        /// Null without a subject. Never print or persist this identifier.</summary>
        public string Subject
        {
            get
            {
                string claims = JwtClaims.PayloadJson(SignIn.AccessToken);
                return claims != null && MiniJson.TryGetString(claims, "sub", out string sub) ? sub : null;
            }
        }

        public string Name => SignIn.Name;

        /// <summary>Who is signed in, for the page (<see cref="DeviceSignIn.Account"/>).</summary>
        public string Account => SignIn.Account;

        /// <summary>The scope the Portal granted (space-separated), or null.</summary>
        public string Scope => _store.Session?.scope;

        /// <summary>When the access token runs out, in Unix milliseconds on this device's clock; 0 when unknown or signed out.</summary>
        public long AccessTokenExpiresAtUnixMs => _store.Session?.expiresAtUnixMs ?? 0;

        /// <summary>
        /// The Companion Memory this sign-in may read: the access token's <c>urn:ci:device:&lt;id&gt;</c> audience, there when the
        /// person picked one of their Memories while approving; null when they picked none (or signed out). A Memory refuses a
        /// token addressed to no Memory, so null means "sign in again and pick a Memory".
        /// </summary>
        public string MemoryAudience
        {
            get
            {
                string token = _store.Session?.token;
                if (string.IsNullOrEmpty(token)) return null;
                if (!string.Equals(token, _audienceOf, StringComparison.Ordinal))
                {
                    _audience = MemoryAudienceOf(token);
                    _audienceOf = token;
                }
                return _audience;
            }
        }

        /// <summary>The picked Memory's device id (the part after <see cref="MemoryAudiencePrefix"/>: a Hub device id, or a self-hosted <c>sh-</c> id), or null.</summary>
        public string MemoryDeviceId => MemoryAudience?.Substring(MemoryAudiencePrefix.Length);

        /// <summary>True while a renewal is out.</summary>
        public bool Renewing => _renewal != null && !_renewal.IsCompleted;

        /// <summary>What the last renewal of the kept sign-in came to: <see cref="TokenRenewal.None"/> until one has run.</summary>
        public TokenRenewal LastRenewal
        {
            get
            {
                if (_lastRenewal == TokenRenewal.SignInNeeded) return HasSession ? TokenRenewal.None : TokenRenewal.SignInNeeded;
                string refreshToken = _store.Session?.refreshToken;
                return refreshToken != null && string.Equals(refreshToken, _lastRenewalFor, StringComparison.Ordinal) ? _lastRenewal : TokenRenewal.None;
            }
        }

        /// <summary>A line for the page about the last renewal when it failed; empty otherwise. Never holds a token.</summary>
        public string RenewalMessage => LastRenewal == TokenRenewal.None || LastRenewal == TokenRenewal.Renewed ? string.Empty : _lastMessage;

        /// <summary>Raised when the sign-in changes (<see cref="DeviceSignIn.Changed"/>) and after each renewal.</summary>
        public event Action Changed;

        /// <summary>Call often (each frame) while a code may be shown: it sends the polls.</summary>
        public void Tick() => SignIn.Tick();

        /// <summary>
        /// Forgets both tokens kept for this Portal and app and stops anything under way. The Portal is not called: the
        /// tokens it issued run out on their own (no revocation route is used). A renewal still out has its answer dropped.
        /// </summary>
        public void SignOut()
        {
            Record(TokenRenewal.None, null, string.Empty, 0);
            SignIn.SignOut();
        }

        // ── Bearer for Memory calls ──────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// The access token for <c>Authorization: Bearer</c> on Companion Memory calls. One with more than
        /// <see cref="RefreshMarginSeconds"/> left comes at once, with no request; otherwise it is renewed first (one renewal
        /// for every caller waiting). Null when signed out, or when the token has run out and the renewal failed: then
        /// <see cref="LastRenewal"/> says whether to sign in again (<see cref="TokenRenewal.SignInNeeded"/>) or try later. A
        /// token that has not run out yet is handed out even when its renewal failed. Cancelling
        /// <paramref name="cancellationToken"/> ends this caller's wait (an OperationCanceledException); the renewal goes on.
        /// </summary>
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            ShellSession session = _store.Session;
            if (session == null || string.IsNullOrEmpty(session.token)) return Task.FromResult<string>(null);
            if (!DueForRenewal(session, _unixTimeMs())) return Task.FromResult(session.token);
            if (session.refreshToken == null) return Task.FromResult(UsableToken());
            return Then(Wait(Renew(), cancellationToken), _ => UsableToken());
        }

        /// <summary>The access token kept now, unless it has run out.</summary>
        private string UsableToken()
        {
            ShellSession session = _store.Session;
            if (session == null || string.IsNullOrEmpty(session.token)) return null;
            return HasRunOut(session, _unixTimeMs()) ? null : session.token;
        }

        /// <summary>A Memory call came back 401: renews the access token once. See <see cref="IBearerTokenSource.RenewAfterUnauthorizedAsync"/>.</summary>
        public Task<bool> RenewAfterUnauthorizedAsync(CancellationToken cancellationToken = default) =>
            RenewAfterUnauthorizedAsync(null, cancellationToken);

        /// <summary>
        /// A Memory call sent with <paramref name="refusedToken"/> came back 401. True at once when the kept token is another
        /// one by now (renewed, or signed in again since): retry with it. Otherwise one renewal, shared with any under way:
        /// true when it gave a new token; false when the Portal could not be reached (the tokens are kept), or refused the
        /// refresh token (<c>invalid_grant</c>: both tokens are dropped and the sign-in is Idle with
        /// <see cref="DeviceSignInProblem.SessionEnded"/>), or there is nothing to renew with.
        /// </summary>
        public Task<bool> RenewAfterUnauthorizedAsync(string refusedToken, CancellationToken cancellationToken = default)
        {
            ShellSession session = _store.Session;
            if (session == null || string.IsNullOrEmpty(session.token)) return Task.FromResult(false);
            if (refusedToken != null && !string.Equals(session.token, refusedToken, StringComparison.Ordinal)) return Task.FromResult(true);
            if (session.refreshToken == null) return Task.FromResult(false);
            string refused = session.token;
            return Then(Wait(Renew(), cancellationToken), outcome =>
            {
                if (outcome == Outcome.Renewed) return HasSession;
                if (outcome != Outcome.Superseded) return false;
                // Signed out or in again while the renewal was out: a token other than the refused one is worth the retry.
                string now = _store.Session?.token;
                return !string.IsNullOrEmpty(now) && !string.Equals(now, refused, StringComparison.Ordinal);
            });
        }

        // ── Renewal ──────────────────────────────────────────────────────────────────────────────────────────────────

        private static bool DueForRenewal(ShellSession session, long nowUnixMs) =>
            session.expiresAtUnixMs > 0 && nowUnixMs >= session.expiresAtUnixMs - RefreshMarginSeconds * 1000L;

        private static bool HasRunOut(ShellSession session, long nowUnixMs) =>
            session.expiresAtUnixMs > 0 && nowUnixMs >= session.expiresAtUnixMs;

        /// <summary>The renewal under way, or a new one for the sign-in kept now: never two at once.</summary>
        private Task<Outcome> Renew()
        {
            if (_renewal != null && !_renewal.IsCompleted) return _renewal;
            ShellSession session = _store.Session;
            if (session == null || string.IsNullOrEmpty(session.refreshToken)) return Task.FromResult(Outcome.NotTried);
            // Waiting out a failure of this very refresh token: no request yet.
            if (_unixTimeMs() < _retryAtUnixMs && string.Equals(session.refreshToken, _lastRenewalFor, StringComparison.Ordinal))
                return Task.FromResult(Outcome.NotTried);
            Task<Outcome> renewal = RenewOnce(session.refreshToken);
            // A reply that came at once (a test's transport) has already been handled.
            if (!renewal.IsCompleted) _renewal = renewal;
            return renewal;
        }

        private Task<Outcome> RenewOnce(string refreshToken)
        {
            HttpCall call = HttpCall.PostForm(Portal.Combine(RefreshPath), ("grant_type", RefreshTokenGrantType),
                                              ("refresh_token", refreshToken), ("client_id", ClientId));
            call.TimeoutSeconds = RefreshTimeoutSeconds;
            Log("renewing the access token");
            return Then(Send(call), reply =>
            {
                Outcome outcome = Take(reply, refreshToken);
                // Raised once the outcome is kept, so a handler that asks for the token again sees it. A dropped sign-in
                // was raised by SignIn already.
                if (outcome != Outcome.SignInNeeded && outcome != Outcome.Superseded) Changed?.Invoke();
                return outcome;
            });
        }

        private Outcome Take(HttpReply reply, string presented)
        {
            long now = _unixTimeMs();
            ShellSession current = _store.Session;
            if (current == null || !string.Equals(current.refreshToken, presented, StringComparison.Ordinal))
            {
                Log("a renewal came back after the sign-in changed; its answer is dropped");
                return Outcome.Superseded;
            }
            if (reply.Status == 200 && !reply.Cancelled && !reply.TimedOut)
            {
                if (!TokenReply.TryRead(reply.Text, now, out string token, out string refreshToken, out long expiresAtUnixMs, out string scope))
                    return Fail(TokenRenewal.Failed, presented, "The CI Portal's answer to renewing your sign-in was not usable. It is kept.", now);
                string claims = JwtClaims.PayloadJson(token);
                // Kept before the token is handed out: the presented refresh token is spent, and the new one is the only way back.
                _store.Session = new ShellSession
                {
                    token = token,
                    server = current.server,
                    email = MiniJson.TryGetString(claims, "email", out string email) ? email : current.email,
                    name = MiniJson.TryGetString(claims, "name", out string name) ? name : current.name,
                    // RFC 6749 section 6: without a new refresh token, the one presented stays good.
                    refreshToken = refreshToken ?? presented,
                    expiresAtUnixMs = expiresAtUnixMs,
                    scope = scope ?? current.scope,
                };
                SignIn.MarkVerified();
                Record(TokenRenewal.Renewed, refreshToken ?? presented, string.Empty, 0);
                Log("the access token was renewed" + (expiresAtUnixMs > 0 ? " (good for " + (expiresAtUnixMs - now) / 1000 + " s)" : string.Empty));
                return Outcome.Renewed;
            }
            MiniJson.TryGetString(reply.Text, "error", out string error);
            if ((reply.Status == 400 || reply.Status == 401) && (error == "invalid_grant" || error == "invalid_client"))
            {
                Record(TokenRenewal.SignInNeeded, null, "Your sign-in has ended. Sign in again.", 0);
                Log("the Portal refused the refresh token (" + error + "); the sign-in is dropped");
                SignIn.EndSession();
                return Outcome.SignInNeeded;
            }
            bool transient = reply.Status == 0 || reply.Status == 408 || reply.Status == 429 || reply.Status >= 500 || reply.TimedOut || reply.Cancelled;
            return transient
                ? Fail(TokenRenewal.Unreachable, presented, "Couldn't reach the CI Portal to renew your sign-in (" + DeviceSignIn.Describe(reply) + "). It is kept.", now)
                : Fail(TokenRenewal.Failed, presented, "The CI Portal refused to renew your sign-in (" + DeviceSignIn.Describe(reply) + "). It is kept.", now);
        }

        private Outcome Fail(TokenRenewal what, string presented, string message, long nowUnixMs)
        {
            Record(what, presented, message, nowUnixMs + RetryAfterFailureSeconds * 1000L);
            Log("renewing failed (" + what + "); both tokens are kept");
            return what == TokenRenewal.Unreachable ? Outcome.Unreachable : Outcome.Failed;
        }

        private void Record(TokenRenewal what, string refreshToken, string message, long retryAtUnixMs)
        {
            _lastRenewal = what;
            _lastRenewalFor = refreshToken;
            _lastMessage = message ?? string.Empty;
            _retryAtUnixMs = retryAtUnixMs;
        }

        // ── Tasks ────────────────────────────────────────────────────────────────────────────────────────────────────
        // Nothing here awaits: every step runs on the thread that completed the step before it (the main thread with
        // UnityHttpTransport, at once for a completed task), as DeviceSignIn's replies do. An await, even with
        // ConfigureAwait(false), would move the rest to the thread pool under Unity's SynchronizationContext, and the
        // settings store (PlayerPrefs) and the Changed handlers are main-thread only.

        /// <summary>
        /// Sends <paramref name="call"/> with no cancellation: a renewal, once sent, is always read to the end. A transport
        /// that throws, or a task that fails, gives a reply with status 0.
        /// </summary>
        private Task<HttpReply> Send(HttpCall call)
        {
            Task<HttpReply> task;
            try
            {
                task = _transport.SendAsync(call, CancellationToken.None);
            }
            catch (Exception e)
            {
                return Task.FromResult(HttpReply.Refused(e.GetBaseException().Message));
            }
            if (task == null) return Task.FromResult(HttpReply.Refused("No reply."));
            return task.ContinueWith(t => DeviceSignIn.ReplyOf(t), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        /// <summary>
        /// <paramref name="next"/> of <paramref name="task"/>'s result, run on the thread that completes it (at once when it
        /// has); a cancelled or failed task passes its cancellation or exception on.
        /// </summary>
        private static Task<TResult> Then<T, TResult>(Task<T> task, Func<T, TResult> next)
        {
            var done = new TaskCompletionSource<TResult>();
            task.ContinueWith(t =>
            {
                if (t.IsCanceled)
                {
                    done.TrySetCanceled();
                    return;
                }
                if (t.IsFaulted)
                {
                    done.TrySetException(t.Exception.InnerExceptions);
                    return;
                }
                try
                {
                    done.TrySetResult(next(t.Result));
                }
                catch (Exception e)
                {
                    done.TrySetException(e);
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return done.Task;
        }

        /// <summary>
        /// <paramref name="task"/>, or a task cancelled as soon as <paramref name="cancellationToken"/> is: cancelling ends the
        /// wait and leaves <paramref name="task"/> running.
        /// </summary>
        private static Task<T> Wait<T>(Task<T> task, CancellationToken cancellationToken)
        {
            if (task.IsCompleted || !cancellationToken.CanBeCanceled) return task;
            var waited = new TaskCompletionSource<T>();
            CancellationTokenRegistration registration = cancellationToken.Register(() => waited.TrySetCanceled(cancellationToken));
            task.ContinueWith(t =>
            {
                registration.Dispose();
                if (t.IsCanceled) waited.TrySetCanceled();
                else if (t.IsFaulted) waited.TrySetException(t.Exception.InnerExceptions);
                else waited.TrySetResult(t.Result);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return waited.Task;
        }

        // ── Claims ───────────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// The <c>urn:ci:device:&lt;id&gt;</c> audience of a CI Portal access token (its <c>aud</c> is the client id alone, or
        /// <c>[client id, urn:ci:device:&lt;id&gt;]</c> when the person picked a Memory); null when it has none or is not a JWT.
        /// The signature is not checked.
        /// </summary>
        public static string MemoryAudienceOf(string accessToken)
        {
            foreach (string audience in JwtClaims.Audiences(JwtClaims.PayloadJson(accessToken)))
            {
                if (audience != null && audience.Length > MemoryAudiencePrefix.Length && audience.StartsWith(MemoryAudiencePrefix, StringComparison.Ordinal))
                    return audience;
            }
            return null;
        }

        private void Log(string what) => CoreLog.Info(_logPrefix + what);
    }
}
