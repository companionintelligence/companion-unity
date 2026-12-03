using System;
using System.Collections.Generic;
using Companion.Core.Net;
using UnityEngine;

namespace Companion.Core.Settings
{
    /// <summary>The servers the Companion apps call. All of them are HTTPS on the tailnet.</summary>
    public enum CompanionService
    {
        /// <summary>The Scan server: capture sessions and keyframes.</summary>
        ScanServer,
        /// <summary>Detection, <c>POST /detect</c>.</summary>
        Detection,
        /// <summary>The LLM (Ollama).</summary>
        Llm,
        /// <summary>Speech, OpenAI-style <c>/v1/audio/*</c>.</summary>
        Speech,
        /// <summary>The avatar proxy, <c>/api/chat</c>.</summary>
        AvatarProxy,
        /// <summary>CI Portal, the OIDC issuer for sign-in.</summary>
        Portal,
        /// <summary>CI-Server (Companion Memory).</summary>
        Memory,
    }

    /// <summary>
    /// The server addresses an app uses. Each one resolves through <see cref="ConfigOverrides"/>: a PlayerPrefs
    /// override (<see cref="PrefsKey"/>), then an environment variable (<see cref="EnvKey"/>), then the value on
    /// this asset. Every address then goes through <see cref="CleartextPolicy"/>, so a release build never sends a
    /// request over plain http.
    /// <para>An app references its own asset from its scene (Resources would put every app's asset in every build).
    /// The asset holds addresses only: tokens and keys are runtime settings and never go in an asset.</para>
    /// </summary>
    [CreateAssetMenu(fileName = "ServiceEndpoints", menuName = "Companion/Service Endpoints")]
    public sealed class ServiceEndpoints : ScriptableObject
    {
        [Serializable]
        public struct Entry
        {
            public CompanionService service;
            [Tooltip("https:// address. Empty means not configured. PlayerPrefs and the environment override it.")]
            public string url;
        }

        [Tooltip("Default addresses for this app.")]
        public List<Entry> endpoints = new List<Entry>();

        [Tooltip("LAN hosts that development builds may reach over plain http. Release builds ignore this list.")]
        public List<string> devCleartextHosts = new List<string>();

        /// <summary>PlayerPrefs key of a service's address, such as <c>Companion.Url.ScanServer</c>.</summary>
        public static string PrefsKey(CompanionService service) => "Companion.Url." + service;

        /// <summary>Environment variable of a service's address, such as <c>COMPANION_SCAN_SERVER_URL</c>.</summary>
        public static string EnvKey(CompanionService service) => "COMPANION_" + UpperSnake(service.ToString()) + "_URL";

        /// <summary>The address on this asset, or empty.</summary>
        public string AssetValue(CompanionService service)
        {
            foreach (var entry in endpoints)
            {
                if (entry.service == service) return entry.url ?? string.Empty;
            }
            return string.Empty;
        }

        /// <summary>Sets the address on this asset (Editor tooling and tests).</summary>
        public void SetAssetValue(CompanionService service, string url)
        {
            for (int i = 0; i < endpoints.Count; i++)
            {
                if (endpoints[i].service != service) continue;
                endpoints[i] = new Entry { service = service, url = url };
                return;
            }
            endpoints.Add(new Entry { service = service, url = url });
        }

        /// <summary>The service's endpoint under the running build's transport policy.</summary>
        public EndpointCheck Resolve(CompanionService service) =>
            Resolve(service, CleartextPolicy.IsDevelopmentBuild);

        /// <summary>The service's endpoint for a build of the given type, with this asset's cleartext allowlist.</summary>
        public EndpointCheck Resolve(CompanionService service, bool isDevelopmentBuild)
        {
            string raw = ConfigOverrides.Resolve(PrefsKey(service), EnvKey(service), AssetValue(service), out var source);
            return CleartextPolicy.Evaluate(raw, isDevelopmentBuild, devCleartextHosts, source);
        }

        /// <summary>A default instance with no addresses, for code that runs without an asset.</summary>
        public static ServiceEndpoints CreateEmpty()
        {
            var instance = CreateInstance<ServiceEndpoints>();
            instance.name = "ServiceEndpoints (empty)";
            return instance;
        }

        /// <summary>
        /// A copy of this asset whose values are replaced by a build's addresses (<see cref="BuildOverrides"/>, keyed by
        /// <see cref="CompanionService"/> name), so the order becomes PlayerPrefs, then the environment, then the build's
        /// address, then the committed value. This asset is not changed. Unknown names are ignored.
        /// </summary>
        public ServiceEndpoints WithBuildValues(IReadOnlyDictionary<string, string> addresses)
        {
            var copy = Instantiate(this);
            copy.name = name + " (with the build's addresses)";
            if (addresses == null) return copy;
            foreach (CompanionService service in (CompanionService[])Enum.GetValues(typeof(CompanionService)))
            {
                if (addresses.TryGetValue(service.ToString(), out string url) && !string.IsNullOrWhiteSpace(url))
                {
                    copy.SetAssetValue(service, url.Trim());
                    AllowTheBuildsOwnHost(copy, url.Trim());
                }
            }
            return copy;
        }

        /// <summary>
        /// A plain-http address the build itself was given (<c>-scanServerUrl</c>, which the builder accepts for
        /// development builds only) counts as allowlisted when it is on the local network: someone chose it for this
        /// build, as they would by adding it to <see cref="devCleartextHosts"/>. Without this a development build refused
        /// the very address it was built for, with the list empty. A release build still refuses plain http whatever
        /// the list says (<see cref="CleartextPolicy.Evaluate"/>), and a host off the local network is never added.
        /// </summary>
        private static void AllowTheBuildsOwnHost(ServiceEndpoints copy, string url)
        {
            if (!EndpointUrl.TryParse(url, out EndpointUrl parsed, out _) || parsed.IsHttps) return;
            if (!CleartextPolicy.IsLanHost(parsed.Host)) return;
            if (copy.devCleartextHosts == null) copy.devCleartextHosts = new List<string>();
            if (!copy.devCleartextHosts.Contains(parsed.Host)) copy.devCleartextHosts.Add(parsed.Host);
        }

        internal static string UpperSnake(string pascal)
        {
            var sb = new System.Text.StringBuilder(pascal.Length + 8);
            for (int i = 0; i < pascal.Length; i++)
            {
                char c = pascal[i];
                if (i > 0 && char.IsUpper(c) && !char.IsUpper(pascal[i - 1])) sb.Append('_');
                sb.Append(char.ToUpperInvariant(c));
            }
            return sb.ToString();
        }
    }
}
