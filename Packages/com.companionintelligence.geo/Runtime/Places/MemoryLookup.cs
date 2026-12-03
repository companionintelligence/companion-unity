using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Geo.Json;

namespace Companion.Geo.Places
{
    /// <summary>A Companion Memory the CI Portal lists for the signed-in person.</summary>
    public sealed class PortalMemory
    {
        public PortalMemory(string url, string name, string resource, bool selfHosted)
        {
            Url = url;
            Name = name;
            Resource = resource;
            SelfHosted = selfHosted;
        }

        /// <summary>
        /// Memory's gateway, an origin with no path: GraphQL at <c>{Url}/api/graphql</c>
        /// (<see cref="CiServerMemories.GatewayGraphqlUrl"/>), photos at <c>{Url}/static</c>.
        /// </summary>
        public string Url { get; }

        /// <summary>The name of the device it runs on, for the account page; null when the Portal gave none.</summary>
        public string Name { get; }

        /// <summary><c>urn:ci:device:&lt;id&gt;</c>: the audience of a token addressed to this Memory.</summary>
        public string Resource { get; }

        /// <summary>A Memory the person runs themselves (the Portal's <c>source: "self-hosted"</c>), not on a Hub.</summary>
        public bool SelfHosted { get; }
    }

    /// <summary>What a look-up of the person's Memory came to: the Memory, or why there is none.</summary>
    public sealed class MemoryLookupResult
    {
        private MemoryLookupResult(PortalMemory memory, string error, int listed, bool unauthorized)
        {
            Memory = memory;
            Error = error;
            Listed = listed;
            Unauthorized = unauthorized;
        }

        /// <summary>The Memory the sign-in is for; null when none was found.</summary>
        public PortalMemory Memory { get; }

        /// <summary>Why there is none, in words for the account page; null when found. Never holds a token.</summary>
        public string Error { get; }

        /// <summary>How many Memories the Portal listed.</summary>
        public int Listed { get; }

        /// <summary>The Portal refused the token (HTTP 401): sign in again.</summary>
        public bool Unauthorized { get; }

        public bool Ok => Memory != null;

        public static MemoryLookupResult Found(PortalMemory memory, int listed) => new MemoryLookupResult(memory, null, listed, false);

        public static MemoryLookupResult Failed(string error, int listed = 0, bool unauthorized = false) =>
            new MemoryLookupResult(null, error ?? "The CI Portal did not say where your Memory is.", listed, unauthorized);
    }

    /// <summary>
    /// Where the person's Companion Memory is, from the CI Portal: <c>GET {portal}/api/users/me/apps?slug=ci-memory&amp;include=self-hosted</c>
    /// with the sign-in's access token as <c>Authorization: Bearer</c> answers
    /// <c>{"apps":[{"slug","url","deviceName","deviceSlug","resource","source"?,"scope"?}]}</c>, every Memory the person has
    /// (on a Hub, and those they run themselves). The one the token is for is the entry whose <c>resource</c> is the
    /// token's <c>urn:ci:device:&lt;id&gt;</c> audience: the Memory the person picked while approving the sign-in. Its
    /// <c>url</c> is Memory's gateway (<see cref="PortalMemory.Url"/>). The app sends the request; this builds and reads it.
    /// </summary>
    public static class MemoryLookup
    {
        public const string AppsPath = "/api/users/me/apps";

        /// <summary>The Portal's slug for Companion Memory; the list needs one.</summary>
        public const string MemorySlug = "ci-memory";

        /// <summary>The audience prefix of a token addressed to one Memory (core's PortalSignIn.MemoryAudiencePrefix).</summary>
        public const string AudiencePrefix = "urn:ci:device:";

        /// <summary><c>{portal}/api/users/me/apps?slug=ci-memory&amp;include=self-hosted</c>.</summary>
        public static string AppsUrl(string portalUrl) =>
            (portalUrl ?? string.Empty).TrimEnd('/') + AppsPath + "?slug=" + MemorySlug + "&include=self-hosted";

        /// <summary>
        /// The Memory a sign-in addressed to <paramref name="audience"/> may read, from the Portal's answer to
        /// <see cref="AppsUrl"/>; or why there is none.
        /// </summary>
        public static MemoryLookupResult Parse(string json, string audience)
        {
            if (string.IsNullOrEmpty(audience) || !audience.StartsWith(AudiencePrefix, StringComparison.Ordinal))
                return MemoryLookupResult.Failed(NoMemoryPicked);
            if (!JsonText.TryParse(json ?? string.Empty, out JsonNode root, out string parseError))
                return MemoryLookupResult.Failed("The CI Portal's answer was not JSON: " + parseError);
            IReadOnlyList<JsonNode> apps = root["apps"].Items;
            if (root["apps"].IsMissing)
                return MemoryLookupResult.Failed("The CI Portal's answer had no list of apps.");
            foreach (JsonNode app in apps)
            {
                if (!string.Equals(CiServerMemories.NonEmpty(app["resource"].AsString())?.Trim(), audience, StringComparison.Ordinal)) continue;
                string url = CiServerMemories.NormalizeServerUrl(app["url"].AsString());
                if (url == null)
                    return MemoryLookupResult.Failed("The CI Portal lists your Memory with no address it can be reached at. Is it online?", apps.Count);
                string name = CiServerMemories.NonEmpty(app["deviceName"].AsString()) ?? CiServerMemories.NonEmpty(app["deviceSlug"].AsString());
                return MemoryLookupResult.Found(new PortalMemory(url, name?.Trim(), audience, app["source"].AsString() == "self-hosted"), apps.Count);
            }
            return MemoryLookupResult.Failed(apps.Count == 0
                ? "The CI Portal lists no Memory for this account."
                : "The Memory this sign-in is for is not among the " + apps.Count.ToString(CultureInfo.InvariantCulture) +
                  " the CI Portal lists for this account. Sign in again and pick it.", apps.Count);
        }

        /// <summary>The words for a sign-in that names no Memory: the person picked none while approving.</summary>
        public const string NoMemoryPicked = "This sign-in is not for a Memory. Sign in again and pick your Memory on the CI Portal's page.";

        /// <summary>
        /// Why the Portal's list could not be had, from an HTTP failure: its <c>{"error","code"}</c> answer when it gave one,
        /// or the status, or the network's reason.
        /// </summary>
        public static MemoryLookupResult Refused(long status, string body, string networkError)
        {
            if (status == 0)
                return MemoryLookupResult.Failed("Could not reach the CI Portal" + (string.IsNullOrEmpty(networkError) ? "." : ": " + networkError));
            string reason = null;
            if (!string.IsNullOrEmpty(body) && JsonText.TryParse(body, out JsonNode root, out _))
                reason = CiServerMemories.NonEmpty(root["error"].AsString()) ?? CiServerMemories.NonEmpty(root["message"].AsString());
            string what = "The CI Portal answered HTTP " + status.ToString(CultureInfo.InvariantCulture) + (reason == null ? "." : " (" + reason + ").");
            return status == 401
                ? MemoryLookupResult.Failed("The CI Portal no longer accepts this sign-in. Sign in again.", 0, true)
                : MemoryLookupResult.Failed(what);
        }
    }
}
