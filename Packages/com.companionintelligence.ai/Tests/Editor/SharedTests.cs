using System;
using System.Linq;
using System.Text;
using Companion.Json;
using Companion.Net;
using Companion.Settings;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>The JSON writer and reader that replace JsonUtility in the engine-free code.</summary>
    public class JsonTests
    {
        [Test]
        public void TheWriter_WritesCompactJsonInCallOrder()
        {
            string json = new JsonWriter().BeginObject()
                .Property("a", "x\"y\\z\n")
                .Property("n", 3)
                .Property("f", 0.7f)
                .Property("t", true)
                .Name("list").BeginArray().String("p").Null().Number(1.5).EndArray()
                .Name("o").BeginObject().EndObject()
                .EndObject().ToString();
            Assert.AreEqual("{\"a\":\"x\\\"y\\\\z\\n\",\"n\":3,\"f\":0.7,\"t\":true,\"list\":[\"p\",null,1.5],\"o\":{}}", json);
        }

        [Test]
        public void TheWriter_EscapesControlCharactersAndLineSeparators()
        {
            Assert.AreEqual("\"\\u0001\\t\\u2028\"", JsonWriter.Quote("\u0001\t\u2028"));
            Assert.AreEqual("0", new JsonWriter().Number(float.NaN).ToString(), "a NaN never reaches a server as NaN");
        }

        [Test]
        public void TheWriter_RefusesUnbalancedOutput()
        {
            Assert.Throws<InvalidOperationException>(() => new JsonWriter().BeginObject().ToString());
            Assert.Throws<InvalidOperationException>(() => new JsonWriter().EndArray());
        }

        [Test]
        public void TheReader_ReadsNestedValues()
        {
            var root = JsonNode.Parse("{\"models\":[{\"name\":\"a:1\",\"size\":42},{\"name\":\"b\"}],\"ok\":true,\"x\":null,\"u\":\"\\u00e9\\ud83d\\ude00\"}");
            Assert.AreEqual("a:1", root["models"][0]["name"].AsString);
            Assert.AreEqual(42L, root["models"][0]["size"].AsLong);
            Assert.AreEqual(2, root["models"].Count);
            Assert.IsTrue(root["ok"].AsBool.Value);
            Assert.IsTrue(root["x"].IsNull);
            Assert.AreEqual("é\U0001F600", root["u"].AsString);
            Assert.IsNull(root["missing"]);
            Assert.IsNull(root["models"][5]);
            Assert.IsNull(root["ok"].AsString, "a typed getter of the wrong type gives null");
        }

        [Test]
        public void TheReader_RoundTripsTheWriter()
        {
            string text = new JsonWriter().BeginObject().Property("s", "line\r\nquote\" tab\t").Property("n", -12.25f).EndObject().ToString();
            var root = JsonNode.Parse(text);
            Assert.AreEqual("line\r\nquote\" tab\t", root["s"].AsString);
            Assert.AreEqual(-12.25, root["n"].AsNumber);
        }

        [TestCase("")]
        [TestCase("{")]
        [TestCase("{\"a\":}")]
        [TestCase("[1,]")]
        [TestCase("{\"a\":1}x")]
        [TestCase("{'a':1}")]
        [TestCase("01")]
        [TestCase("\"unterminated")]
        [TestCase("<html>Bad gateway</html>")]
        [TestCase("{\"a\":\"\u0001\"}")]
        public void TheReader_RefusesWhatIsNotJson(string text)
        {
            Assert.IsNull(JsonNode.TryParse(text, out string error));
            Assert.IsNotEmpty(error);
        }

        [Test]
        public void TheReader_LimitsNesting()
        {
            string deep = new string('[', JsonNode.MaxDepth + 2) + new string(']', JsonNode.MaxDepth + 2);
            Assert.IsNull(JsonNode.TryParse(deep, out string error));
            StringAssert.Contains("deeply", error);
        }
    }

    /// <summary>Where settings come from, and the move from the XRScan names.</summary>
    public class SettingsResolverTests
    {
        private static readonly SettingKey Key = new SettingKey("Companion.Test.Url", "COMPANION_TEST_URL", "XRScan.TestUrl", "XRSCAN_TEST_URL");
        private Sandbox _sandbox;

        [SetUp] public void SetUp() => _sandbox = new Sandbox();
        [TearDown] public void TearDown() => _sandbox.Dispose();

        [Test]
        public void PlayerPrefs_WinsOverTheEnvironment_WhichWinsOverTheAsset()
        {
            _sandbox.Store.SetString(Key.PrefsKey, " https://prefs.example.lan ");
            _sandbox.Environment[Key.EnvKey] = "https://env.example.lan";
            Assert.AreEqual("https://prefs.example.lan", SettingsResolver.Resolve(Key, "https://asset.example.lan", out string source));
            Assert.AreEqual(SettingsResolver.SourcePlayerPrefs, source);

            _sandbox.Store.DeleteKey(Key.PrefsKey);
            Assert.AreEqual("https://env.example.lan", SettingsResolver.Resolve(Key, "https://asset.example.lan", out source));
            Assert.AreEqual(SettingsResolver.SourceEnvironment, source);

            _sandbox.Environment.Clear();
            Assert.AreEqual("https://asset.example.lan", SettingsResolver.Resolve(Key, " https://asset.example.lan ", out source));
            Assert.AreEqual(SettingsResolver.SourceAsset, source);
            Assert.AreEqual(string.Empty, SettingsResolver.Resolve(Key, "  ", out _));
        }

        [Test]
        public void TheOldNames_StillWork_AfterTheNewOnes()
        {
            _sandbox.Store.SetString(Key.LegacyPrefsKey, "https://old-prefs.example.lan");
            Assert.AreEqual("https://old-prefs.example.lan", SettingsResolver.GetOverride(Key), "a value the migration has not moved yet");
            _sandbox.Store.SetString(Key.PrefsKey, "https://new-prefs.example.lan");
            Assert.AreEqual("https://new-prefs.example.lan", SettingsResolver.GetOverride(Key), "the new key wins");

            _sandbox.Environment[Key.LegacyEnvKey] = "https://old-env.example.lan";
            Assert.AreEqual("https://old-env.example.lan", SettingsResolver.GetEnvironment(Key));
            Assert.AreEqual(1, _sandbox.Warnings.Count(w => w.Contains("XRSCAN_TEST_URL") && w.Contains("COMPANION_TEST_URL")),
                "the old variable is named, with its replacement");
            SettingsResolver.GetEnvironment(Key);
            Assert.AreEqual(1, _sandbox.Warnings.Count, "warned once");

            _sandbox.Environment[Key.EnvKey] = "https://new-env.example.lan";
            Assert.AreEqual("https://new-env.example.lan", SettingsResolver.GetEnvironment(Key));
        }

        [Test]
        public void SettingAValue_RemovesTheOldKey_SoItCannotComeBack()
        {
            _sandbox.Store.SetString(Key.LegacyPrefsKey, "https://old.example.lan");
            SettingsResolver.SetOverride(Key, "https://new.example.lan");
            Assert.IsNull(_sandbox.Store.GetString(Key.LegacyPrefsKey));
            SettingsResolver.SetOverride(Key, " ");
            Assert.IsNull(SettingsResolver.GetOverride(Key), "cleared, and the old value is gone too");
        }

        [Test]
        public void ClearingOverrides_RemovesTheOldKeysToo()
        {
            _sandbox.Store.SetString(Key.PrefsKey, "a");
            _sandbox.Store.SetString(Key.LegacyPrefsKey, "b");
            SettingsResolver.ClearOverrides(new[] { Key });
            Assert.AreEqual(0, _sandbox.Store.Count);
        }

        [Test]
        public void TheMigration_MovesOldValues_KeepsNewerOnes_AndRunsOnce()
        {
            var other = new SettingKey("Companion.Test.Model", null, "XRScan.TestModel");
            _sandbox.Store.SetString(Key.LegacyPrefsKey, "https://old.example.lan");
            _sandbox.Store.SetString(other.LegacyPrefsKey, "old-model");
            _sandbox.Store.SetString(other.PrefsKey, "new-model");

            var moved = SettingsMigration.Migrate(new[] { Key, other });

            CollectionAssert.AreEqual(new[] { Key.PrefsKey }, moved);
            Assert.AreEqual("https://old.example.lan", _sandbox.Store.GetString(Key.PrefsKey));
            Assert.AreEqual("new-model", _sandbox.Store.GetString(other.PrefsKey), "a value under the new key wins");
            Assert.IsNull(_sandbox.Store.GetString(Key.LegacyPrefsKey));
            Assert.IsNull(_sandbox.Store.GetString(other.LegacyPrefsKey));
            Assert.AreEqual(1, _sandbox.Store.Saves);

            CollectionAssert.IsEmpty(SettingsMigration.Migrate(new[] { Key, other }));
            Assert.AreEqual(1, _sandbox.Store.Saves, "a second run writes nothing");
        }

        [TestCase("1", true)] [TestCase("TRUE", true)] [TestCase("yes", true)] [TestCase("on", true)]
        [TestCase("0", false)] [TestCase("false", false)] [TestCase("no", false)] [TestCase("Off", false)]
        [TestCase("maybe", null)] [TestCase(null, null)]
        public void Booleans_AreParsedStrictly(string text, bool? expected)
        {
            Assert.AreEqual(expected, SettingsResolver.ParseBool(text));
        }

        [Test]
        public void AThrowingEnvironment_ReadsAsUnset()
        {
            SettingsResolver.EnvironmentReader = _ => throw new System.Security.SecurityException("sandboxed");
            Assert.IsNull(SettingsResolver.GetEnvironment(Key));
        }
    }

    /// <summary>The HTTPS-only policy (ported from companion-agent-unity's EndpointPolicyTests) and the transport's last check.</summary>
    public class EndpointPolicyTests
    {
        private static readonly string[] NoHosts = new string[0];

        [Test]
        public void TryParse_BareHostDefaultsToHttps()
        {
            Assert.IsTrue(EndpointUrl.TryParse("Ollama.Example.LAN:11434", out var url, out _));
            Assert.AreEqual("https", url.Scheme);
            Assert.AreEqual("ollama.example.lan", url.Host);
            Assert.AreEqual(11434, url.Port);
            Assert.AreEqual("https://ollama.example.lan:11434", url.ToString());
        }

        [TestCase("ftp://files.example.lan")]
        [TestCase("https://user:pw@llm.example.lan")]
        [TestCase("https://llm.example.lan/?key=1")]
        [TestCase("https://llm.example.lan/#top")]
        [TestCase("   ")]
        public void TryParse_RejectsUnsafeOrUnusableInput(string raw)
        {
            Assert.IsFalse(EndpointUrl.TryParse(raw, out _, out var error));
            Assert.IsNotEmpty(error);
        }

        [Test]
        public void TryParse_KeepsBasePathAndBracketsIpv6()
        {
            Assert.IsTrue(EndpointUrl.TryParse("http://[fd00::5]:8080/api/", out var url, out _));
            Assert.AreEqual("fd00::5", url.Host);
            Assert.AreEqual("/api", url.Path);
            Assert.AreEqual("http://[fd00::5]:8080/api", url.ToString());
            Assert.AreEqual("http://[fd00::5]:8080/api/v1/audio/speech", url.Combine("v1/audio/speech"));
        }

        [Test]
        public void TheTailnetServers_Parse()
        {
            Assert.IsTrue(EndpointUrl.TryParse("https://beta-red.capybara-ulmer.ts.net:11443", out var llm, out _));
            Assert.AreEqual("https://beta-red.capybara-ulmer.ts.net:11443/api/generate", llm.Combine("/api/generate"));
            Assert.IsTrue(CleartextPolicy.Evaluate("beta-red.capybara-ulmer.ts.net:18000", false, NoHosts, "test").IsUsable);
        }

        [Test]
        public void Https_IsAllowedInEveryBuild()
        {
            var check = CleartextPolicy.Evaluate("https://llm.example.org", false, NoHosts, "test");
            Assert.IsTrue(check.IsUsable);
            Assert.AreEqual("https://llm.example.org", check.Url.ToString());
        }

        [Test]
        public void Http_IsBlockedInReleaseBuilds_EvenForAnAllowListedLanHost()
        {
            var check = CleartextPolicy.Evaluate("http://192.168.1.20:11434", false, new[] { "192.168.1.20" }, "test");
            Assert.AreEqual(EndpointStatus.CleartextBlocked, check.Status);
            Assert.IsFalse(check.IsUsable);
            StringAssert.Contains(".invalid", check.UrlOrUnavailable("llm"));
        }

        [Test]
        public void Http_InDevelopmentBuilds_NeedsTheExplicitAllowlist()
        {
            Assert.AreEqual(EndpointStatus.CleartextBlocked, CleartextPolicy.Evaluate("http://192.168.1.20:11434", true, NoHosts, "test").Status);
            var allowed = CleartextPolicy.Evaluate("http://192.168.1.20:11434", true, new[] { "192.168.1.20" }, "test");
            Assert.IsTrue(allowed.IsUsable);
            Assert.AreEqual("http://192.168.1.20:11434", allowed.Url.ToString());
        }

        [Test]
        public void Http_ToAPublicHost_IsBlockedEvenWhenListed()
        {
            Assert.AreEqual(EndpointStatus.CleartextBlocked,
                CleartextPolicy.Evaluate("http://llm.example.org", true, new[] { "llm.example.org" }, "test").Status);
        }

        [TestCase("localhost", true)]
        [TestCase("127.0.0.1", true)]
        [TestCase("10.1.2.3", true)]
        [TestCase("172.16.0.1", true)]
        [TestCase("172.32.0.1", false)]
        [TestCase("192.168.0.9", true)]
        [TestCase("169.254.1.1", true)]
        [TestCase("100.64.0.1", false)]
        [TestCase("8.8.8.8", false)]
        [TestCase("fd12::1", true)]
        [TestCase("2001:4860::1", false)]
        [TestCase("hub.local", true)]
        [TestCase("nas", true)]
        [TestCase("example.com", false)]
        [TestCase("beta-red.capybara-ulmer.ts.net", false)]
        [TestCase("1.2.3", false)]
        public void IsLanHost(string host, bool expected)
        {
            Assert.AreEqual(expected, CleartextPolicy.IsLanHost(host));
        }

        [Test]
        public void Sanitize_KeepsNormalizedLanHostsAndRejectsPublicOnes()
        {
            var kept = CleartextPolicy.Sanitize(new[] { "http://192.168.1.20:11434", "HUB.LOCAL", "example.com", "192.168.1.20", " " }, out var rejected);
            CollectionAssert.AreEqual(new[] { "192.168.1.20", "hub.local" }, kept);
            CollectionAssert.AreEqual(new[] { "example.com" }, rejected);
        }

        [Test]
        public void Apply_UsesTheAllowlistOnlyInDevelopmentBuilds()
        {
            try
            {
                var rejected = CleartextPolicy.Apply(new[] { "192.168.1.20", "llm.example.org" }, true);
                CollectionAssert.AreEqual(new[] { "192.168.1.20" }, CleartextPolicy.DevAllowlist);
                CollectionAssert.AreEqual(new[] { "llm.example.org" }, rejected);
                CleartextPolicy.Apply(new[] { "192.168.1.20" }, false);
                Assert.AreEqual(0, CleartextPolicy.DevAllowlist.Count);
            }
            finally
            {
                CleartextPolicy.ClearDevAllowlist();
            }
        }

        [TestCase("api.openai.com", true)]
        [TestCase("speech.googleapis.com", true)]
        [TestCase("openai.com.example.lan", false)]
        [TestCase("hub.local", false)]
        public void CloudProviderHosts_AreRecognized(string host, bool expected)
        {
            Assert.AreEqual(expected, CloudProviderHosts.IsKnownCloudHost(host));
        }

        [TestCase("https://beta-red.capybara-ulmer.ts.net:11443/api/generate", false, true)]
        [TestCase("http://192.168.1.20:11434/api/generate", true, true)]
        [TestCase("http://192.168.1.20:11434/api/generate", false, false)]
        [TestCase("http://llm.example.org/api/generate", true, false)]
        [TestCase("https://llm.endpoint-unavailable.invalid/api/generate", false, false)]
        [TestCase("https://user:pw@llm.example.org/", false, false)]
        [TestCase("file:///etc/passwd", true, false)]
        [TestCase("not a url", false, false)]
        public void TheTransportGuard_SendsOnlyWhatThePolicyAllows(string url, bool development, bool allowed)
        {
            Assert.AreEqual(allowed, TransportGuard.Allows(url, development, new[] { "192.168.1.20" }, out string reason), reason);
            if (!allowed) Assert.IsNotEmpty(reason);
        }
    }

    /// <summary>The multipart body speech-to-text sends.</summary>
    public class MultipartFormTests
    {
        [Test]
        public void TheBody_HasEachPartAndTheClosingBoundary()
        {
            var form = new MultipartForm("XyZ")
                .AddFile("file", "audio.wav", "audio/wav", new byte[] { 1, 2, 3 })
                .AddField("model", "whisper-1");
            byte[] body = form.ToBytes();
            Assert.AreEqual("multipart/form-data; boundary=XyZ", form.ContentType);

            string head = Encoding.UTF8.GetString(body, 0, body.Length);
            StringAssert.StartsWith("--XyZ\r\nContent-Disposition: form-data; name=\"file\"; filename=\"audio.wav\"\r\nContent-Type: audio/wav\r\n\r\n", head);
            StringAssert.Contains("\u0001\u0002\u0003\r\n--XyZ\r\nContent-Disposition: form-data; name=\"model\"\r\n\r\nwhisper-1\r\n", head);
            StringAssert.EndsWith("--XyZ--\r\n", head);
            Assert.Throws<InvalidOperationException>(() => form.AddField("late", "x"));
        }

        [Test]
        public void HeaderValues_CannotBreakOutOfTheirQuotes()
        {
            string body = Encoding.UTF8.GetString(new MultipartForm("b").AddField("a\"\r\nX-Evil: 1", "v").ToBytes());
            StringAssert.DoesNotContain("\r\nX-Evil", body);
        }

        [Test]
        public void ARandomBoundary_IsUsedByDefault()
        {
            Assert.AreNotEqual(new MultipartForm().Boundary, new MultipartForm().Boundary);
        }
    }

    /// <summary>Requests carry what the clients put in them.</summary>
    public class HttpRequestTests
    {
        [Test]
        public void Timeouts_AreWholeSecondsOfAtLeastOne()
        {
            Assert.AreEqual(1, HttpRequest.Get("https://a", 0f).TimeoutSeconds);
            Assert.AreEqual(1, HttpRequest.Get("https://a", float.NaN).TimeoutSeconds);
            Assert.AreEqual(21, HttpRequest.Get("https://a", 20.2f).TimeoutSeconds);
        }

        [Test]
        public void ABlankToken_AddsNoHeader()
        {
            Assert.IsNull(HttpRequest.Get("https://a", 5).WithBearer("").Header("Authorization"));
            Assert.AreEqual("Bearer t0k", HttpRequest.Get("https://a", 5).WithBearer("t0k").Header("authorization"));
        }

        [Test]
        public void Responses_SayWhyTheyFailed()
        {
            Assert.IsTrue(FakeTransport.Ok("{}").IsSuccess);
            Assert.AreEqual("HTTP 502", FakeTransport.Status(502, "").Describe());
            Assert.AreEqual("Cannot connect to destination host", FakeTransport.Unreachable().Describe());
            Assert.AreEqual("cancelled", new HttpResponse(0, null, "aborted", true).Describe());
        }
    }
}
