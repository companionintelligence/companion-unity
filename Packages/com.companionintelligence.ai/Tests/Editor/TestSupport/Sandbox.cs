using System;
using System.Collections.Generic;
using Companion.AI.Diagnostics;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.AI.Tests
{
    /// <summary>
    /// Isolates the static setting sources: an in-memory PlayerPrefs store and a fake environment, so the tests never read
    /// or write the real PlayerPrefs or depend on the machine's environment variables. It also resets the transport policy
    /// (release build, empty allowlist), the shared reply state and the log sinks, and keeps the warnings for checks.
    /// </summary>
    internal sealed class Sandbox : IDisposable
    {
        public readonly TestStore Store = new TestStore();
        public readonly Dictionary<string, string> Environment = new Dictionary<string, string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Infos = new List<string>();
        private readonly Func<bool> _development;

        public Sandbox()
        {
            _development = CleartextPolicy.DevelopmentBuildReader;
            ConfigOverrides.Store = Store;
            ConfigOverrides.EnvironmentReader = key => key != null && Environment.TryGetValue(key, out var value) ? value : null;
            CleartextPolicy.ClearDevAllowlist();
            CleartextPolicy.DevelopmentBuildReader = () => false;
            AiSettings.ResetWarnings();
            Log.WarningSink = Warnings.Add;
            Log.InfoSink = Infos.Add;
            AiReplies.Clear();
            ReplySafety.Clear();
        }

        public void Dispose()
        {
            ConfigOverrides.ResetToDefaults();
            CleartextPolicy.ClearDevAllowlist();
            CleartextPolicy.DevelopmentBuildReader = _development;
            AiSettings.ResetWarnings();
            Log.WarningSink = null;
            Log.InfoSink = null;
            AiReplies.Clear();
            ReplySafety.Clear();
        }
    }
}
