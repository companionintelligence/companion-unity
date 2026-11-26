using System.Linq;
using System.Threading;
using Companion.Core.Net;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    public class SettingKeyTests
    {
        static readonly SettingKey Llm = new SettingKey("Companion.Url.Llm", "COMPANION_LLM_URL", "XRScan.LlmBaseUrl", "XRSCAN_LLM_URL");

        [Test]
        public void Resolve_ReadsCurrentNamesBeforeOldOnes()
        {
            using (var sandbox = new OverrideSandbox())
            {
                var warnings = new System.Collections.Generic.List<string>();
                CoreLog.WarningWriter = warnings.Add;
                try
                {
                    sandbox.Environment["XRSCAN_LLM_URL"] = "https://old.example.org";
                    Assert.AreEqual("https://old.example.org", ConfigOverrides.Resolve(Llm, "https://asset.example.org", out var source));
                    Assert.AreEqual(ConfigOverrides.SourceEnvironment, source);
                    ConfigOverrides.Resolve(Llm, null, out _);
                    Assert.AreEqual(1, warnings.Count, "one warning per old variable");
                    StringAssert.Contains("COMPANION_LLM_URL", warnings[0]);

                    sandbox.Environment["COMPANION_LLM_URL"] = "https://new.example.org";
                    Assert.AreEqual("https://new.example.org", ConfigOverrides.Resolve(Llm, null, out _));

                    sandbox.Store.SetString("XRScan.LlmBaseUrl", "https://old-prefs.example.org");
                    Assert.AreEqual("https://old-prefs.example.org", ConfigOverrides.Resolve(Llm, null, out source));
                    Assert.AreEqual(ConfigOverrides.SourcePlayerPrefs, source);
                }
                finally
                {
                    CoreLog.WarningWriter = null;
                }
            }
        }

        [Test]
        public void SetAndClear_AlsoDeleteTheOldKey()
        {
            using (var sandbox = new OverrideSandbox())
            {
                sandbox.Store.SetString("XRScan.LlmBaseUrl", "https://old.example.org");
                ConfigOverrides.SetOverride(Llm, "https://new.example.org");
                Assert.IsNull(sandbox.Store.GetString("XRScan.LlmBaseUrl"));
                Assert.AreEqual("https://new.example.org", sandbox.Store.GetString("Companion.Url.Llm"));

                sandbox.Store.SetString("XRScan.LlmBaseUrl", "https://old.example.org");
                ConfigOverrides.ClearOverrides(new[] { Llm });
                Assert.AreEqual(0, sandbox.Store.Count, "a reset cannot bring an old value back");
            }
        }

        [Test]
        public void Migrate_MovesOldValues_NewerWins_AndIsIdempotent()
        {
            var store = new MemorySettingsStore();
            var speech = new SettingKey("Companion.Url.Speech", "COMPANION_SPEECH_URL", "XRScan.SpeechUrl");
            store.SetString("XRScan.LlmBaseUrl", " https://old.example.org ");
            store.SetString("Companion.Url.Speech", "https://kept.example.org");
            store.SetString("XRScan.SpeechUrl", "https://stale.example.org");

            CollectionAssert.AreEqual(new[] { "Companion.Url.Llm" }, SettingsMigration.Migrate(new[] { Llm, speech }, store));
            Assert.AreEqual("https://old.example.org", store.GetString("Companion.Url.Llm"));
            Assert.AreEqual("https://kept.example.org", store.GetString("Companion.Url.Speech"), "a newer value wins");
            CollectionAssert.AreEquivalent(new[] { "Companion.Url.Llm", "Companion.Url.Speech" }, store.Keys.ToArray());
            Assert.AreEqual(1, store.Saves);

            Assert.IsEmpty(SettingsMigration.Migrate(new[] { Llm, speech }, store));
            Assert.AreEqual(1, store.Saves, "nothing to move, nothing saved");
        }

        [Test]
        public void HttpReply_TimeoutsAndCancellationsAreNotSuccesses()
        {
            Assert.IsTrue(new HttpReply { Status = 200 }.IsSuccess);
            Assert.IsFalse(new HttpReply { Status = 200, TimedOut = true }.IsSuccess);
            Assert.IsFalse(new HttpReply { Status = 0, Cancelled = true }.IsSuccess);
        }

        [Test]
        public void UnityHttpTransport_AnAlreadyCancelledCallReportsCancelled()
        {
            using (var source = new CancellationTokenSource())
            {
                source.Cancel();
                var task = new UnityHttpTransport().SendAsync(HttpCall.Get("https://example.org/"), source.Token);
                Assert.IsTrue(task.IsCompleted);
                Assert.IsTrue(task.Result.Cancelled);
                Assert.IsFalse(task.Result.TimedOut);
            }
        }
    }
}
