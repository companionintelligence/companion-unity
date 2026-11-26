using System;
using System.Collections.Generic;
using System.Text;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.AI.Tests
{
    /// <summary>An in-memory PlayerPrefs for the tests, which also says which keys it holds and how often it was saved.</summary>
    internal sealed class TestStore : ISettingsStore
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

        public int Count => _values.Count;
        public IEnumerable<string> Keys => _values.Keys;
        public int Saves { get; private set; }

        public string GetString(string key) => key != null && _values.TryGetValue(key, out var v) ? v : null;
        public void SetString(string key, string value) => _values[key] = value ?? string.Empty;
        public void DeleteKey(string key) { if (key != null) _values.Remove(key); }
        public void Save() => Saves++;
    }

    /// <summary>What a test reads off a request on the core package's seam.</summary>
    internal static class HttpCallReading
    {
        public static string BodyText(this HttpCall call) => call.Body == null ? string.Empty : Encoding.UTF8.GetString(call.Body);
        public static string Header(this HttpCall call, string name) => call.Headers.TryGetValue(name, out var value) ? value : null;
        public static string ContentType(this HttpCall call) => call.Header("Content-Type");
    }
}
