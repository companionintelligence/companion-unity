using System;
using System.Collections.Generic;
using Companion.Core.Net;

namespace Companion.Core.Auth
{
    /// <summary>A sign-in this app started and is waiting on.</summary>
    [Serializable]
    public sealed class PendingSignIn
    {
        public string verifier;
        public string server;
        public long startedAtMs;
    }

    /// <summary>
    /// The session a finished sign-in gives: a bearer token for one server's origin, and the account it belongs to.
    /// A CI Portal sign-in (<see cref="PortalSignIn"/>) also keeps the refresh token that renews it, and when it runs out.
    /// Never log or show <see cref="token"/> or <see cref="refreshToken"/>.
    /// </summary>
    [Serializable]
    public sealed class ShellSession
    {
        public string token;
        public string server;
        public string email;
        /// <summary>The account's display name, or null when the server has none.</summary>
        public string name;
        /// <summary>The refresh token that renews <see cref="token"/>, or null when the server gave none. CI Portal's work once each.</summary>
        public string refreshToken;
        /// <summary>When <see cref="token"/> runs out, in Unix milliseconds on this device's clock; 0 when the server did not say.</summary>
        public long expiresAtUnixMs;
        /// <summary>The scope the token was granted (space-separated, such as <c>openid profile email</c>), or null.</summary>
        public string scope;

        /// <summary>A copy with another email and name: everything else, the tokens too, stays.</summary>
        internal ShellSession WithAccount(string newEmail, string newName) => new ShellSession
        {
            token = token,
            server = server,
            email = newEmail,
            name = newName,
            refreshToken = refreshToken,
            expiresAtUnixMs = expiresAtUnixMs,
            scope = scope,
        };
    }

    /// <summary>
    /// Where sign-in state is kept: <see cref="MemorySignInStore"/> in tests; on a device one per app and server origin, as
    /// <see cref="SignInStores"/> chooses: <see cref="KeychainSignInStore"/> on an iPhone (the session in the iOS Keychain)
    /// and on Android (the session sealed with an Android Keystore key), <see cref="SettingsSignInStore"/> elsewhere (on the
    /// settings store: PlayerPrefs, plain text). See the package README.
    /// </summary>
    public interface ISignInStore
    {
        PendingSignIn Pending { get; set; }
        ShellSession Session { get; set; }
        List<string> SeenCodes { get; set; }
    }

    /// <summary>In-memory store for tests.</summary>
    public sealed class MemorySignInStore : ISignInStore
    {
        public PendingSignIn Pending { get; set; }
        public ShellSession Session { get; set; }
        public List<string> SeenCodes { get; set; } = new List<string>();
    }

    /// <summary>
    /// Companion Account sign-in through a Companion server, as Companion-Scan's Quest app does it
    /// (<c>QuestSignIn.kt</c>) and against the same routes (<c>server/portal_auth.ts</c>):
    /// <list type="number">
    /// <item><see cref="Begin"/> makes a PKCE pair, keeps the verifier, and returns the address to open in the
    /// system browser: <c>GET &lt;server&gt;/authenticate/oidc?shell=&lt;shell&gt;&amp;challenge=&lt;S256&gt;</c>.</item>
    /// <item>The server runs the CI Portal sign-in, then redirects to <c>&lt;scheme&gt;://auth?code=&lt;code&gt;</c>.</item>
    /// <item><see cref="TakeReturn"/> checks that link and gives the exchange to send:
    /// <c>POST &lt;server&gt;/authenticate/shell/exchange {code, verifier}</c>.</item>
    /// <item><see cref="CompleteExchange"/> reads the reply <c>{token, email, name}</c> and keeps the token.</item>
    /// </list>
    /// The server decides the return link from <c>shell</c>, never from the request, so each app needs its shell
    /// value registered on the server. Not yet run against a server.
    /// </summary>
    public sealed class ShellSignIn
    {
        /// <summary>A sign-in that has not come back within this long is abandoned.</summary>
        public const long PendingTtlMs = 10 * 60_000L;

        /// <summary>How many of the latest return codes are remembered.</summary>
        public const int CodesKept = 10;

        /// <summary>The exchange a return asks for.</summary>
        public readonly struct Exchange
        {
            public EndpointUrl Server { get; }
            public string Code { get; }
            public string Verifier { get; }
            public string Path => "/authenticate/shell/exchange";

            public Exchange(EndpointUrl server, string code, string verifier)
            {
                Server = server;
                Code = code;
                Verifier = verifier;
            }

            /// <summary>The request body, <c>{"code":…,"verifier":…}</c>.</summary>
            public string BodyJson() => MiniJson.Object(("code", Code), ("verifier", Verifier));
        }

        public enum Outcome { Ignored, SignedIn, Failed }

        private readonly ISignInStore _store;
        private readonly Func<long> _clockMs;

        public string Shell { get; }
        public string ReturnScheme { get; }

        public ShellSignIn(ISignInStore store, string shell, string returnScheme, Func<long> clockMs = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            Shell = shell;
            ReturnScheme = returnScheme;
            _clockMs = clockMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        /// <summary>Starts a sign-in to <paramref name="server"/> and returns the address to open in the browser.</summary>
        public string Begin(EndpointUrl server, Pkce? pkce = null)
        {
            var pair = pkce ?? Pkce.Create();
            _store.Pending = new PendingSignIn { verifier = pair.Verifier, server = server.ToString(), startedAtMs = _clockMs() };
            return SignInUrl(server, Shell, pair.Challenge);
        }

        /// <summary>True while a sign-in this app started is waiting for the browser to hand back.</summary>
        public bool Waiting()
        {
            var pending = _store.Pending;
            return pending != null && _clockMs() - pending.startedAtMs <= PendingTtlMs;
        }

        /// <summary>
        /// Checks a link handed to the app. Returns false, changing nothing, for a link that is not a return for a
        /// sign-in this app started: another scheme, no code of the right shape, a code seen before, or no sign-in
        /// waiting. Otherwise it ends the pending sign-in and gives the exchange to send.
        /// </summary>
        public bool TakeReturn(string url, out Exchange exchange)
        {
            exchange = default;
            var code = SignInReturn.CodeOf(url, ReturnScheme);
            if (code == null || SeenBefore(code)) return false;
            var pending = _store.Pending;
            if (pending == null) return false;
            _store.Pending = null;
            if (_clockMs() - pending.startedAtMs > PendingTtlMs) return false;
            if (!EndpointUrl.TryParse(pending.server, out var server, out _)) return false;
            exchange = new Exchange(server, code, pending.verifier);
            return true;
        }

        /// <summary>Reads the server's reply to an exchange. Signed in only once a token is kept.</summary>
        public Outcome CompleteExchange(Exchange exchange, long httpStatus, string body, out string message)
        {
            MiniJson.TryGetString(body, "token", out var token);
            MiniJson.TryGetString(body, "email", out var email);
            MiniJson.TryGetString(body, "error", out var error);

            if (httpStatus < 200 || httpStatus >= 300 || string.IsNullOrWhiteSpace(token))
            {
                string why = string.IsNullOrEmpty(error) ? string.Empty : ": " + Truncate(error, 200);
                message = "The sign-in did not finish (HTTP " + httpStatus + ")" + why;
                return Outcome.Failed;
            }
            _store.Session = new ShellSession { token = token, server = exchange.Server.ToString(), email = email };
            message = email ?? string.Empty;
            return Outcome.SignedIn;
        }

        /// <summary>The server path that starts a sign-in, with the app's PKCE challenge.</summary>
        public static string SignInUrl(EndpointUrl server, string shell, string challenge) =>
            server.Combine("/authenticate/oidc") + "?shell=" + Uri.EscapeDataString(shell ?? string.Empty) +
            "&challenge=" + Uri.EscapeDataString(challenge ?? string.Empty);

        private bool SeenBefore(string code)
        {
            var seen = _store.SeenCodes ?? new List<string>();
            bool before = seen.Contains(code);
            var next = new List<string> { code };
            foreach (var c in seen)
            {
                if (c != code && next.Count < CodesKept) next.Add(c);
            }
            _store.SeenCodes = next;
            return before;
        }

        private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
    }
}
