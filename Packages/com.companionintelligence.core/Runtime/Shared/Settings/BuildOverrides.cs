using System;
using System.Collections.Generic;

namespace Companion.Core.Settings
{
    /// <summary>
    /// The server addresses a build was made to use. The builder takes them from its command line (<c>-scanServerUrl</c>)
    /// and writes them into the player's streaming assets as <see cref="FileName"/>; the app reads the file at start and
    /// uses each address in place of the committed asset's value. PlayerPrefs (the in-app settings) and the environment
    /// still come first, so a person can point a test build elsewhere, and nothing committed changes for a test build.
    /// </summary>
    /// <remarks>
    /// The file is one flat JSON object: <c>{"version": "1", "ScanServer": "https://..."}</c>, keyed by the
    /// <c>CompanionService</c> name. Addresses are checked here only for shape; the transport policy
    /// (<c>CleartextPolicy</c>) still decides what a build may call, so a release build refuses plain http whatever
    /// the file says.
    /// </remarks>
    public static class BuildOverrides
    {
        /// <summary>The file's name in the streaming assets.</summary>
        public const string FileName = "companion-build.json";

        /// <summary>The file format's version.</summary>
        public const string Version = "1";

        /// <summary>The service names a file may set (the <c>CompanionService</c> names).</summary>
        public static readonly IReadOnlyList<string> Services = Array.AsReadOnly(new[]
        {
            "ScanServer", "Detection", "Llm", "Speech", "AvatarProxy", "Portal", "Memory",
        });

        /// <summary>The file's text for the given addresses, by service name. Throws for an unknown name or an unusable address.</summary>
        public static string ToJson(IEnumerable<KeyValuePair<string, string>> addresses)
        {
            var fields = new List<(string key, string value)> { ("version", Version) };
            if (addresses != null)
            {
                foreach (KeyValuePair<string, string> pair in addresses)
                {
                    if (!IsService(pair.Key)) throw new ArgumentException("not a service name: " + pair.Key);
                    if (!IsUsableUrl(pair.Value, out string why)) throw new ArgumentException(pair.Key + ": " + why);
                    fields.Add((pair.Key, pair.Value.Trim()));
                }
            }
            return MiniJson.Object(fields.ToArray());
        }

        /// <summary>
        /// Reads a file's addresses by service name. False, with the reason, when the text is not this file (no
        /// version, another version) or an address in it is not a usable URL; unknown keys are ignored.
        /// </summary>
        public static bool TryParse(string json, out Dictionary<string, string> addresses, out string error)
        {
            addresses = new Dictionary<string, string>(StringComparer.Ordinal);
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "empty";
                return false;
            }
            if (!MiniJson.TryGetString(json, "version", out string version))
            {
                error = "no version: not a " + FileName;
                return false;
            }
            if (version != Version)
            {
                error = "version " + version + ", expected " + Version;
                return false;
            }
            foreach (string service in Services)
            {
                if (!MiniJson.TryGetString(json, service, out string url)) continue;
                if (!IsUsableUrl(url, out string why))
                {
                    error = service + ": " + why;
                    addresses.Clear();
                    return false;
                }
                addresses[service] = url.Trim();
            }
            return true;
        }

        /// <summary>True for an absolute http or https URL with a host; the reason otherwise.</summary>
        public static bool IsUsableUrl(string url, out string reason)
        {
            reason = null;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri uri))
            {
                reason = "not an absolute URL";
                return false;
            }
            if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            {
                reason = "the scheme must be https (or http for a development build)";
                return false;
            }
            if (string.IsNullOrEmpty(uri.Host))
            {
                reason = "no host";
                return false;
            }
            return true;
        }

        /// <summary>A description of an address for logs and build records that leaves the host out: "https, port 5173".</summary>
        public static string DescribeWithoutHost(string url)
        {
            if (!Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out Uri uri)) return "not a URL";
            return uri.Scheme + ", port " + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static bool IsService(string name)
        {
            foreach (string service in Services)
            {
                if (string.Equals(service, name, StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }
}
