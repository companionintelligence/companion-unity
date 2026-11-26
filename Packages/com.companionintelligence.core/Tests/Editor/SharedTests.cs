using Companion.Core.Net;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    public class SharedTests
    {
        [Test]
        public void MiniJson_WritesEscapedStringFields()
        {
            Assert.AreEqual("{\"code\":\"a\\\"b\",\"n\":null}", MiniJson.Object(("code", "a\"b"), ("n", null)));
            Assert.AreEqual("\"line\\nbreak\\u0001\"", MiniJson.Quote("line\nbreak\u0001"));
        }

        [TestCase("{\"token\":\"t1\",\"email\":\"a@b.c\"}", "token", true, "t1")]
        [TestCase("{ \"user\": {\"token\": \"inner\"}, \"token\" : \"outer\" }", "token", true, "outer")]
        [TestCase("{\"list\":[1,\"x\",{\"a\":[]}],\"token\":\"\\u0041\\/b\"}", "token", true, "A/b")]
        [TestCase("{\"token\":12}", "token", false, null)]
        [TestCase("{\"other\":\"x\"}", "token", false, null)]
        [TestCase("not json", "token", false, null)]
        [TestCase("{\"token\":\"unterminated", "token", false, null)]
        [TestCase("", "token", false, null)]
        public void MiniJson_ReadsOneTopLevelString(string json, string key, bool found, string expected)
        {
            Assert.AreEqual(found, MiniJson.TryGetString(json, key, out var value));
            Assert.AreEqual(expected, value);
        }

        [TestCase("https://example.org/x?q=1", false, true)]
        [TestCase("http://example.org/x", true, false)]
        [TestCase("http://192.168.1.5:8080/x", true, true)]
        [TestCase("http://192.168.1.5:8080/x", false, false)]
        [TestCase("ftp://192.168.1.5/x", true, false)]
        [TestCase("/relative", true, false)]
        public void CheckRequestUrl_ReleaseNeverSendsHttp(string url, bool development, bool allowed)
        {
            Assert.AreEqual(allowed, CleartextPolicy.CheckRequestUrl(url, development, out var reason));
            if (!allowed) Assert.IsNotEmpty(reason);
        }

        [Test]
        public void DevelopmentBuildReader_DefaultsToReleaseRulesWhenCleared()
        {
            var previous = CleartextPolicy.DevelopmentBuildReader;
            try
            {
                CleartextPolicy.DevelopmentBuildReader = null;
                Assert.IsFalse(CleartextPolicy.IsDevelopmentBuild);
                CleartextPolicy.DevelopmentBuildReader = () => true;
                Assert.IsTrue(CleartextPolicy.IsDevelopmentBuild);
            }
            finally
            {
                CleartextPolicy.DevelopmentBuildReader = previous;
            }
        }

        [Test]
        public void TheEditorInstallsPlayerPrefsAsTheDefaultStore()
        {
            ConfigOverrides.ResetToDefaults();
            Assert.IsInstanceOf<PlayerPrefsSettingsStore>(ConfigOverrides.Store);
            Assert.IsTrue(CleartextPolicy.IsDevelopmentBuild, "the Editor counts as a development build");
        }

        [Test]
        public void UnityHttpTransport_RefusesPlainHttpInReleaseBuilds()
        {
            var previous = CleartextPolicy.DevelopmentBuildReader;
            try
            {
                CleartextPolicy.DevelopmentBuildReader = () => false;
                var task = new UnityHttpTransport().SendAsync(HttpCall.Get("http://192.168.1.5/detect"));
                Assert.IsTrue(task.IsCompleted, "a refused request returns at once, without a request");
                Assert.AreEqual(0, task.Result.Status);
                StringAssert.Contains("Release builds never send plain http", task.Result.Error);
            }
            finally
            {
                CleartextPolicy.DevelopmentBuildReader = previous;
            }
        }
    }
}
