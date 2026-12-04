using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Companion.Core.Devices;
using NUnit.Framework;

namespace Companion.Build.Tests
{
    /// <summary>What the pipelines ask of the builder: app bundles, version codes, and the builds it refuses.</summary>
    public class PipelineBuildTests
    {
        static BuildProfile Profile(CompanionDevice device, XrRoute picoRoute = XrRoute.KhronosOpenXR) =>
            BuildMatrix.Create(CompanionProduct.Scan, device, picoRoute);

        [TestCase(CompanionDevice.XrealAura)]
        [TestCase(CompanionDevice.AndroidPhone)]
        public void GooglePlaysDevices_CanBuildAnAppBundle(CompanionDevice device)
        {
            var profile = Profile(device);
            Assert.IsTrue(CLI.TryParseAppBundle(new[] { "-appBundle" }, profile, out bool appBundle, out string error), error);
            Assert.IsTrue(appBundle);
            Assert.AreEqual("companion-scan-" + profile.DeviceId + ".aab", profile.AppBundleName);
        }

        [TestCase(CompanionDevice.Quest3)]
        [TestCase(CompanionDevice.Pico4Pro)]
        [TestCase(CompanionDevice.IPhone)]
        [TestCase(CompanionDevice.MacOS)]
        public void TheOtherDevices_RefuseAnAppBundle(CompanionDevice device)
        {
            Assert.IsFalse(CLI.TryParseAppBundle(new[] { "-APPBUNDLE" }, Profile(device), out _, out string error));
            StringAssert.Contains("-appBundle", error);
        }

        [Test]
        public void WithoutTheArgument_ThereIsNoAppBundle()
        {
            Assert.IsTrue(CLI.TryParseAppBundle(new[] { "-product", "scan" }, Profile(CompanionDevice.Quest3), out bool appBundle, out _));
            Assert.IsFalse(appBundle);
        }

        [Test]
        public void AVersionCode_IsTheGivenWholeNumber_OrTheProjectsOwn()
        {
            Assert.IsNull(PlayerConfigurator.VersionCode(null));
            Assert.IsNull(PlayerConfigurator.VersionCode("  "));
            Assert.AreEqual(512, PlayerConfigurator.VersionCode(" 512 "));
            Assert.AreEqual(PlayerConfigurator.MaxVersionCode, PlayerConfigurator.VersionCode("2100000000"));
        }

        [TestCase("0")]
        [TestCase("-1")]
        [TestCase("1.2")]
        [TestCase("2100000001")]
        [TestCase("seven")]
        public void AVersionCodeAStoreRefuses_StopsTheBuild(string value)
        {
            Assert.Throws<InvalidOperationException>(() => PlayerConfigurator.VersionCode(value));
        }

        [Test]
        public void ThePicoIntegrationSdk_IsRefusedOnUnity66_AndTheKhronosRouteIsNot()
        {
            var integration = Profile(CompanionDevice.Pico4Pro, XrRoute.PicoIntegration);
            string refusal = BuildRefusals.For(integration, "6000.6.10f1");
            Assert.IsNotNull(refusal);
            StringAssert.Contains("GetInstanceID", refusal);
            StringAssert.Contains(BuildMatrix.PicoRouteVariable, refusal);
            Assert.IsNull(BuildRefusals.For(integration, "6000.5.3f1"));
            Assert.IsNull(BuildRefusals.For(Profile(CompanionDevice.Pico4Pro), "6000.6.10f1"));
            Assert.IsNull(BuildRefusals.For(Profile(CompanionDevice.Quest3), "6000.6.10f1"));
        }

        [TestCase("6000.6.10f1", true)]
        [TestCase("6000.7.0a1", true)]
        [TestCase("7000.0.0f1", true)]
        [TestCase("6000.5.9f1", false)]
        [TestCase("2022.3.1f1", false)]
        [TestCase("unknown", false)]
        public void UnityVersions_CompareByMajorAndMinor(string version, bool atLeast) =>
            Assert.AreEqual(atLeast, BuildRefusals.UnityAtLeast(version, 6000, 6));

        [Test]
        public void ModuleTypes_AreFoundByName_AndMissingOnesAreNull()
        {
            Assert.IsNotNull(EditorModules.Find("UnityEditor.EditorUserBuildSettings"));
            Assert.IsNull(EditorModules.Find("UnityEditor.NoModuleHasThisType"));
        }

        [Test]
        public void AnAppBundle_IsReadAsItsBaseModulesProtoApk()
        {
            string folder = Path.Combine(Path.GetTempPath(), "companion-bundle-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string bundle = Path.Combine(folder, "app.aab");
                WriteZip(bundle, ("BundleConfig.pb", "config"), ("base/manifest/AndroidManifest.xml", "manifest"),
                         ("base/resources.pb", "resources"), ("base/assets/data", "data"));
                string apk = Path.Combine(folder, "proto.apk");
                ApkContents.WriteBaseAsProtoApk(bundle, apk);
                using (var stream = File.OpenRead(apk))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    CollectionAssert.AreEquivalent(new[] { "AndroidManifest.xml", "resources.pb" }, zip.Entries.Select(e => e.FullName));
                    Assert.AreEqual("manifest", Text(zip.GetEntry("AndroidManifest.xml")));
                    Assert.AreEqual("resources", Text(zip.GetEntry("resources.pb")));
                }

                string empty = Path.Combine(folder, "empty.aab");
                WriteZip(empty, ("BundleConfig.pb", "config"));
                Assert.Throws<InvalidDataException>(() => ApkContents.WriteBaseAsProtoApk(empty, Path.Combine(folder, "no.apk")));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        static void WriteZip(string path, params (string Name, string Text)[] entries)
        {
            using (var stream = File.Create(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var (name, text) in entries)
                {
                    using (var writer = new StreamWriter(zip.CreateEntry(name).Open()))
                        writer.Write(text);
                }
            }
        }

        static string Text(ZipArchiveEntry entry)
        {
            using (var reader = new StreamReader(entry.Open()))
                return reader.ReadToEnd();
        }
    }
}
