using System;
using System.Collections.Generic;
using Companion.Diagnostics;
using Companion.Net;
using Companion.Settings;

namespace Companion.AI.Tests
{
    /// <summary>
    /// Isolates the static setting sources: an in-memory PlayerPrefs store and a fake environment, so the tests never read
    /// or write the real PlayerPrefs or depend on the machine's environment variables. It also resets the transport policy
    /// (release build, empty allowlist), the shared reply state and the log sinks, and keeps the warnings for checks.
    /// </summary>
    internal sealed class Sandbox : IDisposable
    {
        public readonly MemorySettingsStore Store = new MemorySettingsStore();
        public readonly Dictionary<string, string> Environment = new Dictionary<string, string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Infos = new List<string>();

        public Sandbox()
        {
            SettingsResolver.ResetToDefaults();
            SettingsResolver.Store = Store;
            SettingsResolver.EnvironmentReader = key => Environment.TryGetValue(key, out var value) ? value : null;
            CleartextPolicy.ClearDevAllowlist();
            BuildInfo.IsDevelopmentBuild = false;
            Log.WarningSink = Warnings.Add;
            Log.InfoSink = Infos.Add;
            AiReplies.Clear();
            ReplySafety.Clear();
        }

        public void Dispose()
        {
            SettingsResolver.ResetToDefaults();
            CleartextPolicy.ClearDevAllowlist();
            BuildInfo.IsDevelopmentBuild = false;
            Log.WarningSink = null;
            Log.InfoSink = null;
            AiReplies.Clear();
            ReplySafety.Clear();
        }
    }
}
