using System;
using System.Collections.Generic;
using Companion.Core;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.AI.Tests
{
    /// <summary>
    /// Isolates the static setting sources: an in-memory PlayerPrefs store and a fake environment, so the tests never read
    /// or write the real PlayerPrefs or depend on the machine's environment variables. It also resets the transport policy
    /// (release build, empty allowlist), the shared reply state and the log, keeps the warnings for checks, and puts the
    /// previous log writers and build-type reader back afterwards.
    /// </summary>
    internal sealed class Sandbox : IDisposable
    {
        public readonly MemorySettingsStore Store = new MemorySettingsStore();
        public readonly Dictionary<string, string> Environment = new Dictionary<string, string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Infos = new List<string>();
        private readonly Func<bool> _development;
        private readonly Action<string> _info;
        private readonly Action<string> _warning;

        public Sandbox()
        {
            _development = CleartextPolicy.DevelopmentBuildReader;
            _info = CoreLog.InfoWriter;
            _warning = CoreLog.WarningWriter;
            ConfigOverrides.ResetToDefaults(); // also forgets which old variables were warned about
            ConfigOverrides.Store = Store;
            ConfigOverrides.EnvironmentReader = key => key != null && Environment.TryGetValue(key, out var value) ? value : null;
            CleartextPolicy.ClearDevAllowlist();
            CleartextPolicy.DevelopmentBuildReader = () => false;
            CoreLog.WarningWriter = Warnings.Add;
            CoreLog.InfoWriter = Infos.Add;
            AiReplies.Clear();
            ReplySafety.Clear();
        }

        public void Dispose()
        {
            ConfigOverrides.ResetToDefaults();
            CleartextPolicy.ClearDevAllowlist();
            CleartextPolicy.DevelopmentBuildReader = _development;
            CoreLog.WarningWriter = _warning;
            CoreLog.InfoWriter = _info;
            AiReplies.Clear();
            ReplySafety.Clear();
        }
    }
}
