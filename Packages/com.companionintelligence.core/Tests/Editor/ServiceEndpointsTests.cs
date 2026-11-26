using Companion.Core.Net;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Core.Tests
{
    public class ServiceEndpointsTests
    {
        private ServiceEndpoints _asset;

        [SetUp]
        public void SetUp() => _asset = ScriptableObject.CreateInstance<ServiceEndpoints>();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_asset);

        [TestCase(CompanionService.ScanServer, "Companion.Url.ScanServer", "COMPANION_SCAN_SERVER_URL")]
        [TestCase(CompanionService.Llm, "Companion.Url.Llm", "COMPANION_LLM_URL")]
        [TestCase(CompanionService.AvatarProxy, "Companion.Url.AvatarProxy", "COMPANION_AVATAR_PROXY_URL")]
        public void Keys(CompanionService service, string prefs, string env)
        {
            Assert.AreEqual(prefs, ServiceEndpoints.PrefsKey(service));
            Assert.AreEqual(env, ServiceEndpoints.EnvKey(service));
        }

        [Test]
        public void Resolve_UsesTheOverrideOrder_AndTheTransportPolicy()
        {
            using (var sandbox = new OverrideSandbox())
            {
                _asset.SetAssetValue(CompanionService.ScanServer, "https://scan.example.org:5173");
                var check = _asset.Resolve(CompanionService.ScanServer, false);
                Assert.IsTrue(check.IsUsable);
                Assert.AreEqual(ConfigOverrides.SourceAsset, check.Source);

                sandbox.Environment["COMPANION_SCAN_SERVER_URL"] = "http://192.168.1.4:5173";
                check = _asset.Resolve(CompanionService.ScanServer, false);
                Assert.AreEqual(EndpointStatus.CleartextBlocked, check.Status, "release builds never send plain http");

                _asset.devCleartextHosts.Add("192.168.1.4");
                check = _asset.Resolve(CompanionService.ScanServer, true);
                Assert.IsTrue(check.IsUsable, "development builds may reach an allow-listed LAN host");
                Assert.AreEqual(ConfigOverrides.SourceEnvironment, check.Source);
            }
        }

        [Test]
        public void Resolve_UnsetServiceIsNotConfigured()
        {
            using (new OverrideSandbox())
            {
                Assert.AreEqual(EndpointStatus.NotConfigured, _asset.Resolve(CompanionService.Memory, false).Status);
            }
        }

        [Test]
        public void HttpsRequests_RefuseAnUnusableEndpoint()
        {
            var blocked = CleartextPolicy.Evaluate("http://example.org", false, new string[0], "test");
            Assert.Throws<System.InvalidOperationException>(() => HttpsRequests.UrlFor(blocked, "/detect"));
            var ok = CleartextPolicy.Evaluate("https://example.org/api", false, new string[0], "test");
            Assert.AreEqual("https://example.org/api/detect", HttpsRequests.UrlFor(ok, "detect"));
        }
    }
}
