using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Companion.Core.Net
{
    /// An app-specific Sentry project. There is deliberately no API accepting log text or stack traces.
    public sealed class DiagnosticTarget
    {
        public enum Failure { Error, Exception, Assertion }

        private static readonly Regex Dsn = new Regex(
            @"\Ahttps://([a-f0-9]{32})@(o[0-9]+\.ingest(?:\.(?:us|de))?\.sentry\.io)/([1-9][0-9]*)\z");

        private readonly string _product;
        private readonly HashSet<Failure> _attempted = new HashSet<Failure>();
        public string Endpoint { get; }
        public string ConsentKey { get; }

        private DiagnosticTarget(string product, Match match)
        {
            _product = product;
            string host = match.Groups[2].Value;
            string project = match.Groups[3].Value;
            ConsentKey = "companion.diagnostics.v1." + product + "." + host + "." + project;
            Endpoint = "https://" + host + "/api/" + project + "/envelope/?sentry_version=7&sentry_key=" + match.Groups[1].Value;
        }

        public static DiagnosticTarget Parse(string product, string dsn)
        {
            if (product != "scan" && product != "avatar" && product != "compass") return null;
            if (string.IsNullOrEmpty(dsn) || dsn.Length > 200) return null;
            Match match = Dsn.Match(dsn);
            return match.Success ? new DiagnosticTarget(product, match) : null;
        }

        // The Play Android XR bundle uses the existing Avatar listing. Never enable private previews.
        public bool AcceptsPackage(string identifier) =>
            identifier == "com.companionintelligence." + _product + ".unity" ||
            (_product == "avatar" && identifier == "com.companionintelligence.avatar");

        /// Main thread only. One attempt per category per launch, even across consent changes.
        public string Envelope(bool consent, Failure failure)
        {
            if (!consent) return null;
            string code;
            switch (failure)
            {
                case Failure.Error: code = "error"; break;
                case Failure.Exception: code = "exception"; break;
                case Failure.Assertion: code = "assertion"; break;
                default: return null;
            }
            if (!_attempted.Add(failure)) return null;
            string id = Guid.NewGuid().ToString("N");
            string when = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            return "{\"event_id\":\"" + id + "\"}\n{\"type\":\"event\"}\n" +
                   "{\"event_id\":\"" + id + "\",\"timestamp\":" + when +
                   ",\"level\":\"error\",\"platform\":\"csharp\",\"message\":\"" +
                   _product + ".unity." + code + "\"}\n";
        }
    }
}
