using System.Collections.Generic;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Core.Tests
{
    /// <summary>
    /// A build's own server addresses (companion-build.json in its streaming assets): the file's shape, and where the
    /// address stands in the resolution order: after PlayerPrefs and the environment, before the committed asset.
    /// </summary>
    public class BuildOverridesTests
    {
        private ServiceEndpoints _asset;

        [SetUp]
        public void SetUp() => _asset = ScriptableObject.CreateInstance<ServiceEndpoints>();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_asset);

        [Test]
        public void TheFile_ReadsBack()
        {
            string json = BuildOverrides.ToJson(new Dictionary<string, string> { ["ScanServer"] = " https://scan.example.org:5173 " });
            StringAssert.Contains("\"version\":\"1\"", json);
            Assert.IsTrue(BuildOverrides.TryParse(json, out Dictionary<string, string> addresses, out string error), error);
            Assert.AreEqual("https://scan.example.org:5173", addresses["ScanServer"]);
            Assert.AreEqual(1, addresses.Count);
        }

        [TestCase("", "empty")]
        [TestCase("{\"ScanServer\":\"https://scan.example.org\"}", "no version")]
        [TestCase("{\"version\":\"2\",\"ScanServer\":\"https://scan.example.org\"}", "version 2")]
        [TestCase("{\"version\":\"1\",\"ScanServer\":\"not a url\"}", "ScanServer")]
        public void AFileThatIsNotThisOne_IsRefused(string json, string why)
        {
            Assert.IsFalse(BuildOverrides.TryParse(json, out Dictionary<string, string> addresses, out string error));
            StringAssert.Contains(why, error);
            Assert.IsEmpty(addresses);
        }

        [Test]
        public void UnknownServicesAndKeys_AreRefusedWhenWritten_AndIgnoredWhenRead()
        {
            Assert.Throws<System.ArgumentException>(() => BuildOverrides.ToJson(new Dictionary<string, string> { ["Elsewhere"] = "https://x.example.org" }));
            Assert.Throws<System.ArgumentException>(() => BuildOverrides.ToJson(new Dictionary<string, string> { ["ScanServer"] = "ftp://x.example.org" }));
            Assert.IsTrue(BuildOverrides.TryParse("{\"version\":\"1\",\"note\":\"hi\",\"Detection\":\"https://d.example.org:8010\"}",
                                                  out Dictionary<string, string> addresses, out _));
            CollectionAssert.AreEquivalent(new[] { "Detection" }, addresses.Keys);
        }

        [Test]
        public void TheBuildsAddress_ComesAfterTheAppSettingAndTheEnvironment_BeforeTheAsset()
        {
            using (var sandbox = new OverrideSandbox())
            {
                _asset.SetAssetValue(CompanionService.ScanServer, "https://committed.example.org:5173");
                ServiceEndpoints built = _asset.WithBuildValues(new Dictionary<string, string> { ["ScanServer"] = "https://test.example.org:5173" });
                Assert.AreEqual("https://committed.example.org:5173", _asset.AssetValue(CompanionService.ScanServer), "the committed asset is not changed");
                Assert.AreEqual("https://test.example.org:5173/", built.Resolve(CompanionService.ScanServer, false).Url.ToString().TrimEnd('/') + "/");

                sandbox.Environment["COMPANION_SCAN_SERVER_URL"] = "https://env.example.org";
                StringAssert.Contains("env.example.org", built.Resolve(CompanionService.ScanServer, false).Url.ToString());

                sandbox.Store.SetString(ServiceEndpoints.PrefsKey(CompanionService.ScanServer), "https://typed.example.org");
                var check = built.Resolve(CompanionService.ScanServer, false);
                StringAssert.Contains("typed.example.org", check.Url.ToString(), "what a person typed in the app comes first");
                Assert.AreEqual(ConfigOverrides.SourcePlayerPrefs, check.Source);
                Object.DestroyImmediate(built);
            }
        }

        [TestCase("http://127.0.0.1:47920")]
        [TestCase("http://192.168.1.20:8000")]
        [TestCase("http://scan.local:8000")]
        public void ADevelopmentBuild_UsesItsOwnPlainHttpAddress_OnTheLocalNetwork(string url)
        {
            using (new OverrideSandbox())
            {
                ServiceEndpoints built = _asset.WithBuildValues(new Dictionary<string, string> { ["ScanServer"] = url });
                var check = built.Resolve(CompanionService.ScanServer, true);
                Assert.IsTrue(check.IsUsable, check.Message);
                StringAssert.StartsWith(url, check.Url.ToString());
                Assert.IsEmpty(_asset.devCleartextHosts, "the committed asset's list is not changed");
                Object.DestroyImmediate(built);
            }
        }

        [Test]
        public void ADevelopmentBuild_StillRefusesPlainHttp_OffTheLocalNetwork_OrToAnotherLocalHost()
        {
            using (var sandbox = new OverrideSandbox())
            {
                ServiceEndpoints offLan = _asset.WithBuildValues(new Dictionary<string, string> { ["ScanServer"] = "http://scan.example.org:8000" });
                Assert.IsFalse(offLan.Resolve(CompanionService.ScanServer, true).IsUsable, "off the local network");
                Assert.IsEmpty(offLan.devCleartextHosts);
                Object.DestroyImmediate(offLan);

                ServiceEndpoints built = _asset.WithBuildValues(new Dictionary<string, string> { ["ScanServer"] = "http://127.0.0.1:47920" });
                sandbox.Store.SetString(ServiceEndpoints.PrefsKey(CompanionService.ScanServer), "http://192.168.1.30:8000");
                Assert.IsFalse(built.Resolve(CompanionService.ScanServer, true).IsUsable,
                    "only the build's own host is allowed, not another local address someone types");
                Object.DestroyImmediate(built);
            }
        }

        [Test]
        public void ARelease_StillRefusesPlainHttp_WhateverTheBuildSays()
        {
            using (new OverrideSandbox())
            {
                ServiceEndpoints built = _asset.WithBuildValues(new Dictionary<string, string> { ["ScanServer"] = "http://scan.example.org:8000" });
                Assert.IsFalse(built.Resolve(CompanionService.ScanServer, false).IsUsable);
                Object.DestroyImmediate(built);
            }
        }
    }
}
