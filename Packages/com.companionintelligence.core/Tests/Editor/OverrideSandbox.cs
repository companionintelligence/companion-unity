using System;
using System.Collections.Generic;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.Core.Tests
{
    /// <summary>
    /// Isolates the static override sources: an in-memory PlayerPrefs store and a fake environment, so the tests
    /// never read or write the real PlayerPrefs or depend on the machine's environment variables.
    /// </summary>
    internal sealed class OverrideSandbox : IDisposable
    {
        public readonly MemorySettingsStore Store = new MemorySettingsStore();
        public readonly Dictionary<string, string> Environment = new Dictionary<string, string>();

        public OverrideSandbox()
        {
            ConfigOverrides.Store = Store;
            ConfigOverrides.EnvironmentReader = key => Environment.TryGetValue(key, out var value) ? value : null;
            CleartextPolicy.ClearDevAllowlist();
        }

        public void Dispose()
        {
            ConfigOverrides.ResetToDefaults();
            CleartextPolicy.ClearDevAllowlist();
        }
    }
}
