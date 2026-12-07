using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Capture;
using Companion.Core.Auth;
using Companion.Core.Net;

namespace Companion.Apps.Scan
{
    /// <summary>A Scan server the CI Portal lists for the signed-in person.</summary>
    internal sealed class PortalScanServer
    {
        internal PortalScanServer(string url, string name, string resource, string reach, bool selfHosted,
                                  ScanServerCheck check = ScanServerCheck.NotAsked)
        {
            Url = url;
            Name = name;
            Resource = resource;
            Reach = reach ?? string.Empty;
            SelfHosted = selfHosted;
            Check = check;
        }

        /// <summary>The server's address as the Portal gives it, read as an endpoint (scheme, host, port; no trailing slash).</summary>
        internal string Url { get; }

        /// <summary>The name of the device it runs on, for Settings; null when the Portal gave none.</summary>
        internal string Name { get; }

        /// <summary><c>urn:ci:device:&lt;id&gt;</c>: the audience of a sign-in addressed to this server's device.</summary>
        internal string Resource { get; }

        /// <summary>How a client reaches <see cref="Url"/>: <c>public</c> or <c>tailnet</c>; empty when the Portal did not say.</summary>
        internal string Reach { get; }

        /// <summary>A Scan server the person runs themselves (the Portal's <c>source: "self-hosted"</c>), not on a Hub.</summary>
        internal bool SelfHosted { get; }

        /// <summary>What the server said when asked who the sign-in is (<see cref="ScanServerFinder.FirstThatAnswersAsync"/>).</summary>
        internal ScanServerCheck Check { get; }

        /// <summary>The same server, with what it said.</summary>
        internal PortalScanServer With(ScanServerCheck check) => new PortalScanServer(Url, Name, Resource, Reach, SelfHosted, check);
    }

    /// <summary>
    /// What a Scan server said to <c>GET /authenticate/whoami</c> with the sign-in's token, as the shells read it
    /// (Companion-Scan's checkScanServer): it takes the sign-in, it has sign-in off and needs none, it answered but does
    /// not take this token, it answered but does not let this account in, or nothing answered.
    /// </summary>
    internal enum ScanServerCheck
    {
        /// <summary>Not asked: the server came from the Portal's list alone.</summary>
        NotAsked,
        /// <summary>200 naming who the token is (<c>sub</c> or <c>email</c>).</summary>
        Accepted,
        /// <summary>404: the server registers its sign-in routes only with sign-in on (server/portal_auth.ts).</summary>
        Open,
        /// <summary>401, or a 200 that is another page (a proxy's own sign-in page, say).</summary>
        Refused,
        /// <summary>403: whoami names no reason (the account's email, an allowlist or the app).</summary>
        NotAllowed,
        /// <summary>No answer, a timeout, or another status (a proxy's 502 for a server that is off).</summary>
        NoAnswer,
    }

    /// <summary>What a look-up of the person's Scan server came to: the server, or why there is none.</summary>
    internal sealed class ScanServerLookup
    {
        private ScanServerLookup(PortalScanServer server, IReadOnlyList<PortalScanServer> candidates, string error, int listed, bool unauthorized,
                                 bool transient, bool silent)
        {
            Server = server;
            Candidates = candidates ?? (server != null ? new[] { server } : Array.Empty<PortalScanServer>());
            Error = error;
            Listed = listed;
            Unauthorized = unauthorized;
            Transient = transient;
            Silent = silent;
        }

        /// <summary>The Scan server the sign-in is for; null when none was found.</summary>
        internal PortalScanServer Server { get; }

        /// <summary>
        /// Every entry for the sign-in's device that this device may reach, best first (<see cref="Server"/> is the first):
        /// the ones <see cref="ScanServerFinder.FirstThatAnswersAsync"/> asks in turn. Empty when none was found.
        /// </summary>
        internal IReadOnlyList<PortalScanServer> Candidates { get; }

        /// <summary>Why there is none, in words for Settings; null when found. Never holds a token.</summary>
        internal string Error { get; }

        /// <summary>How many Scan servers the Portal listed.</summary>
        internal int Listed { get; }

        /// <summary>The Portal refused the sign-in (HTTP 401, after one renewal): sign in again.</summary>
        internal bool Unauthorized { get; }

        /// <summary>
        /// No answer came, for a reason that may pass by itself: from the Portal about the person's Scan servers (no
        /// network, a timeout, 408, 429 or 5xx, a reply that was not the Portal's JSON, such as a Wi-Fi sign-in page, or no
        /// token to ask with because its renewal failed), or from every server it listed (<see cref="Silent"/>). False when
        /// the Portal answered with none to use (none listed, none usable, a refusal): asking again soon would get the same
        /// answer.
        /// </summary>
        internal bool Transient { get; }

        /// <summary>
        /// The Portal listed Scan servers for the sign-in's device, but none gave an answer about the sign-in from here
        /// (<see cref="ScanServerFinder.FirstThatAnswersAsync"/>): none answered at all (a device off the person's tailnet,
        /// or servers that are off), or one answered only with an HTTP error, such as a 500 or a proxy's 502. That may last,
        /// so Start does not wait for the look-up to be asked again while it has an address to fall back to
        /// (ScanApp.WaitsForAccountServer); it is asked again in the background, as <see cref="Transient"/> says.
        /// </summary>
        internal bool Silent { get; }

        internal bool Ok => Server != null;

        internal static ScanServerLookup Found(PortalScanServer server, int listed, IReadOnlyList<PortalScanServer> candidates = null) =>
            new ScanServerLookup(server, candidates, null, listed, false, false, false);

        internal static ScanServerLookup Failed(string error, int listed = 0, bool unauthorized = false, bool transient = false, bool silent = false) =>
            new ScanServerLookup(null, null, error ?? "The CI Portal did not say where your Scan server is.", listed, unauthorized, transient, silent);
    }

    /// <summary>
    /// What a look-up of the person's Memory came to (<see cref="ScanServerFinder.FindMemoryAsync"/>): its name, or that the
    /// Portal lists none this device can reach for the sign-in, or why the Portal gave no list.
    /// </summary>
    internal sealed class MemoryLookup
    {
        private MemoryLookup(string name, string problem, bool answered, bool unauthorized, bool transient)
        {
            Name = name;
            Problem = problem;
            Answered = answered;
            Unauthorized = unauthorized;
            Transient = transient;
        }

        /// <summary>The name of the device the Memory runs on (else its slug, else its address's host); null when none was found.</summary>
        internal string Name { get; }

        /// <summary>
        /// Why the Memory listed for the sign-in's device cannot be reached from here (only on its own computer, or no
        /// address), when the Portal answered; why the Portal gave no list, when it did not. Null when found, and when the
        /// Portal lists none for the device. Never holds a token.
        /// </summary>
        internal string Problem { get; }

        /// <summary>The Portal answered with its list: a Memory, or none.</summary>
        internal bool Answered { get; }

        internal bool Unauthorized { get; }

        /// <summary>The Portal gave no list for a reason that may pass by itself (as <see cref="ScanServerLookup.Transient"/>).</summary>
        internal bool Transient { get; }

        internal bool Found => Name != null;

        internal static MemoryLookup Of(string name) => new MemoryLookup(name, null, true, false, false);

        /// <summary>The Portal lists no Memory for the sign-in's device (<paramref name="why"/> null), or only one this device cannot reach.</summary>
        internal static MemoryLookup None(string why = null) => new MemoryLookup(null, why, true, false, false);

        internal static MemoryLookup NoList(ScanServerLookup failed) =>
            new MemoryLookup(null, failed.Error, false, failed.Unauthorized, failed.Transient);
    }

    /// <summary>
    /// Finds the person's Scan server through the CI Portal they signed in to (LOGIN-01): <c>GET
    /// {portal}/api/users/me/apps?slug=ci-web-xr-scan&amp;include=self-hosted</c> with the sign-in's access token as
    /// <c>Authorization: Bearer</c> answers <c>{"apps":[{"slug","url","deviceName","deviceSlug","resource","reach","source"?,
    /// "scope"?}]}</c>: the Scan servers on the person's Hubs and those they run themselves. A device app's token lists
    /// only the device it is addressed to. The server the sign-in is for is the entry whose <c>resource</c> is the token's
    /// <c>urn:ci:device:&lt;id&gt;</c> audience, the one the person picked while approving the code; its <c>url</c> is where
    /// Scan sends its sessions, keyframes and scans, with the same token. An entry whose <c>reach</c> is
    /// <c>this-machine</c> answers only on the computer it runs on, so it is no use to a headset or a phone. Of several
    /// entries for that device, one reached from anywhere (<c>public</c>) comes before one on the person's tailnet, as
    /// the sign-in contract's look-up asks (LOGIN-01, 2026-12-04); the Portal lists one today.
    /// <para>Before Scan switches to one, <see cref="FirstThatAnswersAsync"/> asks each in that order who the sign-in is
    /// (<c>GET /authenticate/whoami</c>, 8 s), as the shells do, and takes the first that answers: a Quest that is not on
    /// the person's tailnet, or a public address that is down, is passed over rather than sent every scan.</para>
    /// <para>The same list for <c>slug=ci-memory</c> names the person's Memory (<see cref="FindMemoryAsync"/>), ranked the
    /// same way, as the shells show it ("Memory: &lt;name&gt;"). With a device app's token the Portal lists only the device
    /// the sign-in is addressed to, so that is the Memory on the same Hub, if it has one.</para>
    /// <para>As geo's PortalMemoryFinder finds a Memory for Compass: the request goes through the transport given (core's
    /// UnityHttpTransport in the app, with its transport policy), and a 401 gets one renewal and one retry, as
    /// <see cref="IBearerTokenSource"/> asks. Call from Unity's main thread; the token is never logged or put in a message.</para>
    /// </summary>
    internal static class ScanServerFinder
    {
        internal const string AppsPath = "/api/users/me/apps";

        /// <summary>The Portal's slug for Companion Scan; the list needs one.</summary>
        internal const string ScanSlug = "ci-web-xr-scan";

        /// <summary>The Portal's slug for Companion Memory (geo's MemoryLookup.MemorySlug, the shells' MEMORY_APP_SLUG).</summary>
        internal const string MemorySlug = "ci-memory";

        /// <summary>The <c>reach</c> of a server that answers only on the computer it runs on.</summary>
        internal const string ThisMachine = "this-machine";

        /// <summary>The <c>reach</c> of an address on the person's tailnet only.</summary>
        internal const string Tailnet = "tailnet";

        /// <summary>The words for a sign-in that names no device: the person picked no Scan server while approving.</summary>
        internal const string NoServerPicked = "This sign-in is not for a Scan server. Sign in again and pick yours on the CI Portal's page.";

        /// <summary>What comes before the transport policy's reason when every address listed is one this device may not use.</summary>
        internal const string CannotUse = "Your Companion Account lists a Scan server this device cannot use: ";

        /// <summary>Each question to a Scan server gets this long, as the shells' (CHECK_TIMEOUT_MS).</summary>
        internal const int ProbeTimeoutSeconds = 8;

        internal const string Stopped = "Stopped.";

        /// <summary><c>{portal}/api/users/me/apps?slug=ci-web-xr-scan&amp;include=self-hosted</c>; empty without a Portal.</summary>
        internal static string AppsUrl(EndpointUrl portal) => ListUrl(portal, ScanSlug);

        /// <summary><c>{portal}/api/users/me/apps?slug=ci-memory&amp;include=self-hosted</c>; empty without a Portal.</summary>
        internal static string MemoryUrl(EndpointUrl portal) => ListUrl(portal, MemorySlug);

        private static string ListUrl(EndpointUrl portal, string slug) =>
            portal.IsValid ? portal.Combine(AppsPath) + "?slug=" + slug + "&include=self-hosted" : string.Empty;

        /// <summary>
        /// Asks the Portal at <paramref name="portal"/> for the Scan server a sign-in addressed to <paramref name="audience"/>
        /// may use, with <paramref name="bearer"/>'s token. Never throws for a failed request: the result says why.
        /// </summary>
        internal static async Task<ScanServerLookup> FindAsync(IHttpTransport transport, EndpointUrl portal, IBearerTokenSource bearer, string audience,
                                                              CancellationToken cancel = default)
        {
            if (string.IsNullOrEmpty(audience)) return ScanServerLookup.Failed(NoServerPicked);
            (string text, ScanServerLookup failed) = await ListAsync(transport, portal, bearer, AppsUrl(portal), cancel);
            return failed ?? Parse(text, audience);
        }

        /// <summary>
        /// Asks the Portal at <paramref name="portal"/> for the person's Memory on the device a sign-in addressed to
        /// <paramref name="audience"/> is for, with <paramref name="bearer"/>'s token, as <see cref="FindAsync"/> asks for the
        /// Scan server. Never throws for a failed request.
        /// </summary>
        internal static async Task<MemoryLookup> FindMemoryAsync(IHttpTransport transport, EndpointUrl portal, IBearerTokenSource bearer, string audience,
                                                                CancellationToken cancel = default)
        {
            if (string.IsNullOrEmpty(audience)) return MemoryLookup.NoList(ScanServerLookup.Failed(NoServerPicked));
            (string text, ScanServerLookup failed) = await ListAsync(transport, portal, bearer, MemoryUrl(portal), cancel);
            return failed != null ? MemoryLookup.NoList(failed) : ParseMemory(text, audience);
        }

        /// <summary>
        /// The text of the Portal's answer to <paramref name="url"/>, asked with <paramref name="bearer"/>'s token (one renewal
        /// and one retry after a 401); or, when there is none, why (<see cref="Refused"/>).
        /// </summary>
        private static async Task<(string text, ScanServerLookup failed)> ListAsync(IHttpTransport transport, EndpointUrl portal, IBearerTokenSource bearer,
                                                                                    string url, CancellationToken cancel)
        {
            if (transport == null || bearer == null || !portal.IsValid) return (null, ScanServerLookup.Failed("No CI Portal to ask."));
            string token = await TokenAsync(bearer, cancel);
            // No token while signed in: the access token ran out and its renewal failed (no network at the start, say). The
            // renewal is tried again, so this may pass by itself.
            if (token == null) return (null, ScanServerLookup.Failed(cancel.IsCancellationRequested ? Stopped : "Not signed in to the CI Portal.", 0, true, true));
            HttpReply reply = await SendAsync(transport, HttpCall.Get(url).WithBearer(token), cancel);
            if (reply.Status == 401 && !cancel.IsCancellationRequested)
            {
                bool renewed;
                try
                {
                    renewed = await bearer.RenewAfterUnauthorizedAsync(token, cancel);
                }
                catch (OperationCanceledException)
                {
                    renewed = false;
                }
                string fresh = renewed ? await TokenAsync(bearer, cancel) : null;
                if (fresh != null) reply = await SendAsync(transport, HttpCall.Get(url).WithBearer(fresh), cancel);
            }
            if (reply.Cancelled || cancel.IsCancellationRequested) return (null, ScanServerLookup.Failed(Stopped, 0, false, true));
            string text = TextOf(reply);
            if (!reply.IsSuccess) return (null, Refused(reply.TimedOut ? 0 : reply.Status, text, reply.TimedOut ? "timed out" : reply.Error));
            return (text, null);
        }

        /// <summary>
        /// The Scan server a sign-in addressed to <paramref name="audience"/> may use, from the Portal's answer to
        /// <see cref="AppsUrl"/>; or why there is none.
        /// </summary>
        internal static ScanServerLookup Parse(string json, string audience)
        {
            if (string.IsNullOrEmpty(audience) || !audience.StartsWith(PortalSignIn.MemoryAudiencePrefix, StringComparison.Ordinal))
                return ScanServerLookup.Failed(NoServerPicked);
            if (!TryReadApps(json, out List<object> apps, out ScanServerLookup failed)) return failed;
            List<PortalScanServer> ranked = Ranked(apps, audience, "Scan server", out string refusal);
            if (ranked.Count > 0) return ScanServerLookup.Found(ranked[0], apps.Count, ranked);
            if (refusal != null) return ScanServerLookup.Failed(refusal, apps.Count);
            return ScanServerLookup.Failed(apps.Count == 0
                ? "The CI Portal lists no Scan server for this account."
                : "The Scan server this sign-in is for is not among the " + apps.Count.ToString(CultureInfo.InvariantCulture) +
                  " the CI Portal lists for this account. Sign in again and pick it.", apps.Count);
        }

        /// <summary>
        /// The Memory on the device a sign-in addressed to <paramref name="audience"/> is for, from the Portal's answer to
        /// <see cref="MemoryUrl"/>, ranked as the Scan servers are; or why there is none. Its name is the device's (else its
        /// slug, else its address's host, as the shells name it).
        /// </summary>
        internal static MemoryLookup ParseMemory(string json, string audience)
        {
            if (string.IsNullOrEmpty(audience) || !audience.StartsWith(PortalSignIn.MemoryAudiencePrefix, StringComparison.Ordinal))
                return MemoryLookup.NoList(ScanServerLookup.Failed(NoServerPicked));
            if (!TryReadApps(json, out List<object> apps, out ScanServerLookup failed)) return MemoryLookup.NoList(failed);
            List<PortalScanServer> ranked = Ranked(apps, audience, "Memory", out string refusal);
            if (ranked.Count > 0)
            {
                PortalScanServer best = ranked[0];
                string host = EndpointUrl.TryParse(best.Url, out EndpointUrl url, out _) ? url.Host : best.Url;
                return MemoryLookup.Of(best.Name ?? host);
            }
            return MemoryLookup.None(refusal);
        }

        /// <summary>The Portal's <c>apps</c> list, or why its answer has none.</summary>
        private static bool TryReadApps(string json, out List<object> apps, out ScanServerLookup failed)
        {
            apps = null;
            failed = null;
            // A 200 that is not JSON is not the Portal's answer: a Wi-Fi network's sign-in page, say, until it is passed.
            if (!JsonText.TryParse(json ?? string.Empty, out object parsed, out string parseError))
            {
                failed = ScanServerLookup.Failed("The CI Portal's answer was not JSON: " + parseError, 0, false, true);
                return false;
            }
            if (!(parsed is Dictionary<string, object> root) || !root.TryGetValue("apps", out object listed) || !(listed is List<object> list))
            {
                failed = ScanServerLookup.Failed("The CI Portal's answer had no list of apps.");
                return false;
            }
            apps = list;
            return true;
        }

        /// <summary>
        /// The entries of <paramref name="apps"/> on the device <paramref name="audience"/> names that this device may reach,
        /// best first: reached from anywhere (<c>public</c>), then on the person's tailnet, then a way not named, each in the
        /// Portal's order; never one that answers only on its own computer. <paramref name="refusal"/> says why the first
        /// entry on the device that could not be used could not (<paramref name="what"/> names it: "Scan server").
        /// </summary>
        private static List<PortalScanServer> Ranked(List<object> apps, string audience, string what, out string refusal)
        {
            var byRank = new[] { new List<PortalScanServer>(), new List<PortalScanServer>(), new List<PortalScanServer>() };
            refusal = null;
            foreach (object item in apps)
            {
                if (!(item is Dictionary<string, object> app)) continue;
                if (!string.Equals(Text(app, "resource"), audience, StringComparison.Ordinal)) continue;
                string name = Text(app, "deviceName") ?? Text(app, "deviceSlug");
                string on = name != null ? " (" + name + ")" : string.Empty;
                string raw = Text(app, "url");
                if (raw == null || !EndpointUrl.TryParse(raw, out EndpointUrl url, out _))
                {
                    if (refusal == null) refusal = "The CI Portal lists your " + what + on + " with no address it can be reached at. Is it online?";
                    continue;
                }
                string reach = Text(app, "reach");
                if (reach == ThisMachine)
                {
                    if (refusal == null)
                        refusal = "Your " + what + on + " answers only on the computer it runs on, so this device cannot reach it." +
                                  (what == "Scan server" ? " Let it answer on your network, or type its address in Settings." : string.Empty);
                    continue;
                }
                byRank[ReachRank(reach)].Add(new PortalScanServer(url.ToString(), name, audience, reach, Text(app, "source") == "self-hosted"));
            }
            var ranked = new List<PortalScanServer>(byRank[0]);
            ranked.AddRange(byRank[1]);
            ranked.AddRange(byRank[2]);
            return ranked;
        }

        /// <summary>
        /// Of the Scan servers <paramref name="found"/> lists for the sign-in's device (best first), the first that answers
        /// <c>GET {url}/authenticate/whoami</c> with the sign-in's token within <see cref="ProbeTimeoutSeconds"/>, as the
        /// shells ask (Companion-Scan's checkScanServer): any answer of the server's own counts (it takes the sign-in, has
        /// sign-in off, does not take this token, or does not let this account in), and what it said is kept
        /// (<see cref="PortalScanServer.Check"/>). An address <paramref name="unusable"/> gives a reason for (the transport
        /// policy: no token over plain http to the internet) is never asked. When none answers, there is no server to use,
        /// and the words say why (<see cref="Unanswered"/>): an HTTP status that one sent instead, or, when none sent any, that
        /// a server listed only on the person's tailnet is one this device most likely cannot reach. That may pass by itself
        /// (the device joins the tailnet, the server comes back), so it is asked again soon
        /// (<see cref="ScanServerLookup.Transient"/>, and <see cref="ScanServerLookup.Silent"/>). A lookup that found nothing
        /// comes back as it was.
        /// </summary>
        internal static async Task<ScanServerLookup> FirstThatAnswersAsync(IHttpTransport transport, ScanServerLookup found, IBearerTokenSource bearer,
                                                                          Func<string, string> unusable = null, CancellationToken cancel = default)
        {
            if (found == null || !found.Ok || transport == null || bearer == null) return found;
            string token = await TokenAsync(bearer, cancel);
            if (token == null) return ScanServerLookup.Failed(cancel.IsCancellationRequested ? Stopped : "Not signed in to the CI Portal.", found.Listed, true, true);
            string cannotUse = null;
            var silent = new List<PortalScanServer>();
            // What each of those got: the HTTP status it sent instead of an answer about the sign-in (a 500, a proxy's 502),
            // or 0 when nothing came (no connection, or nothing within ProbeTimeoutSeconds).
            var statuses = new List<long>();
            foreach (PortalScanServer candidate in found.Candidates)
            {
                string why = unusable?.Invoke(candidate.Url);
                if (why != null)
                {
                    if (cannotUse == null) cannotUse = why;
                    continue;
                }
                HttpCall call = HttpCall.Get(candidate.Url + ScanServer.WhoAmIPath).WithBearer(token);
                call.TimeoutSeconds = ProbeTimeoutSeconds;
                HttpReply reply = await SendAsync(transport, call, cancel);
                if (reply.Cancelled || cancel.IsCancellationRequested) return ScanServerLookup.Failed(Stopped, 0, false, true);
                ScanServerCheck check = CheckOf(reply);
                if (check != ScanServerCheck.NoAnswer) return ScanServerLookup.Found(candidate.With(check), found.Listed, found.Candidates);
                silent.Add(candidate);
                statuses.Add(reply.TimedOut ? 0 : reply.Status);
            }
            if (silent.Count == 0) return ScanServerLookup.Failed(CannotUse + cannotUse, found.Listed);
            return ScanServerLookup.Failed(Unanswered(silent, statuses, cannotUse != null), found.Listed, false, true, true);
        }

        /// <summary>
        /// Why none of the addresses asked (<paramref name="silent"/>, best first) gave an answer about the sign-in, from what
        /// each got (<paramref name="statuses"/>: an HTTP status, or 0 for none). The first that got a status is named with
        /// it: this device reached that address, so the tailnet is not why. A 502 to 504 is most often a proxy's, in front of
        /// a server that is off. Only when none got any status, and every address asked was on the person's tailnet
        /// (<paramref name="someNotAsked"/> false: none was passed over as one this device may not use), is this device
        /// most likely not on the tailnet.
        /// </summary>
        internal static string Unanswered(IReadOnlyList<PortalScanServer> silent, IReadOnlyList<long> statuses, bool someNotAsked)
        {
            for (int i = 0; i < silent.Count; i++)
            {
                long status = statuses[i];
                if (status <= 0) continue;
                string answered = "Your Scan server" + On(silent[i]) + " answered HTTP " + status.ToString(CultureInfo.InvariantCulture) + " from here";
                return status >= 502 && status <= 504
                    ? answered + ": the server is off, or the proxy in front of it cannot reach it."
                    : answered + " instead of checking your sign-in.";
            }
            bool tailnetOnly = !someNotAsked;
            foreach (PortalScanServer server in silent) tailnetOnly &= server.Reach == Tailnet;
            return tailnetOnly
                ? "Your Scan server" + On(silent[0]) + " is listed only on your tailnet, and it did not answer: this device is not on your tailnet, or the server is off."
                : "Your Scan server" + On(silent[0]) + " is listed, but it did not answer from here.";
        }

        /// <summary>" (name)" for a server the Portal names; empty when it gives no name.</summary>
        private static string On(PortalScanServer server) => server.Name != null ? " (" + server.Name + ")" : string.Empty;

        /// <summary>What a Scan server's answer to whoami says (<see cref="ScanServerCheck"/>), as the shells read it.</summary>
        internal static ScanServerCheck CheckOf(HttpReply reply)
        {
            if (reply == null || reply.Status == 0 || reply.TimedOut || reply.Cancelled) return ScanServerCheck.NoAnswer;
            if (reply.Status >= 200 && reply.Status < 300)
            {
                // A Scan server answers with who the token is ({sub, email, name, via}). Another page in its place, such as a
                // proxy's own sign-in page that the request was sent on to, is not a yes.
                bool who = JsonText.TryParse(TextOf(reply) ?? string.Empty, out object parsed, out _) && parsed is Dictionary<string, object> answer &&
                           (Text(answer, "sub") != null || Text(answer, "email") != null);
                return who ? ScanServerCheck.Accepted : ScanServerCheck.Refused;
            }
            switch (reply.Status)
            {
                case 404: return ScanServerCheck.Open;
                case 403: return ScanServerCheck.NotAllowed;
                case 401: return ScanServerCheck.Refused;
                default: return ScanServerCheck.NoAnswer;
            }
        }

        /// <summary>
        /// Why the Portal's list could not be had, from an HTTP failure: its <c>{"error"}</c> answer when it gave one, or the
        /// status, or the network's reason. No answer, 408, 429 and 5xx may pass by themselves (Transient), as core's
        /// PortalSignIn counts them for a renewal.
        /// </summary>
        internal static ScanServerLookup Refused(long status, string body, string networkError)
        {
            if (status == 0)
                return ScanServerLookup.Failed("Could not reach the CI Portal" + (string.IsNullOrEmpty(networkError) ? "." : ": " + networkError), 0, false, true);
            if (status == 401) return ScanServerLookup.Failed("The CI Portal no longer accepts this sign-in. Sign in again.", 0, true);
            string reason = null;
            if (!string.IsNullOrEmpty(body) && JsonText.TryParse(body, out object parsed, out _) && parsed is Dictionary<string, object> answer)
                reason = Text(answer, "error") ?? Text(answer, "message");
            bool transient = status == 408 || status == 429 || status >= 500;
            return ScanServerLookup.Failed("The CI Portal answered HTTP " + status.ToString(CultureInfo.InvariantCulture) + (reason == null ? "." : " (" + reason + ")."),
                                           0, false, transient);
        }

        /// <summary>Which way of reaching a server comes first: from anywhere, then the person's tailnet, then a way not named.</summary>
        private static int ReachRank(string reach) => reach == "public" ? 0 : reach == Tailnet ? 1 : 2;

        /// <summary>A string field, trimmed; null when it is missing, not a string, or blank.</summary>
        private static string Text(Dictionary<string, object> json, string key)
        {
            if (!json.TryGetValue(key, out object value) || !(value is string text)) return null;
            text = text.Trim();
            return text.Length > 0 ? text : null;
        }

        private static string TextOf(HttpReply reply) => reply.Text ?? (reply.Body != null ? Encoding.UTF8.GetString(reply.Body) : null);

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

        /// <summary>The transport's reply; a transport that throws or gives no task is a reply with status 0.</summary>
        private static async Task<HttpReply> SendAsync(IHttpTransport transport, HttpCall call, CancellationToken cancel)
        {
            try
            {
                Task<HttpReply> sending = transport.SendAsync(call, cancel);
                HttpReply reply = sending != null ? await sending : null;
                return reply ?? HttpReply.Refused("No reply.");
            }
            catch (OperationCanceledException)
            {
                return new HttpReply { Status = 0, Error = Stopped, Cancelled = true };
            }
            catch (Exception e)
            {
                return HttpReply.Refused(e.GetBaseException().Message);
            }
        }
    }
}
