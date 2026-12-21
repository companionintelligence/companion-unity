using System;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using Companion.Core.Devices;
using NUnit.Framework;

namespace Companion.Build.Tests
{
    public class JuneStoreBuildTests
    {
        static BuildProfile Profile(CompanionDevice target) =>
            BuildMatrix.Create(CompanionProduct.Avatar, target, XrRoute.KhronosOpenXR, false);

        [TestCase(CompanionDevice.Quest3, false)]
        [TestCase(CompanionDevice.Pico4Pro, false)]
        [TestCase(CompanionDevice.SteamFrame, false)]
        [TestCase(CompanionDevice.XrealAura, true)]
        public void OnlyPlaySharesTheMobileId(CompanionDevice target, bool play)
        {
            var profile = Profile(target);
            var build = new JuneStoreBuild(profile, false, false, "600003");
            Assert.AreEqual(play, build.Bundle);
            Assert.AreEqual(play ? "com.companionintelligence.avatar" : "com.companionintelligence.avatar.unity", build.Id);
            Assert.AreEqual("com.companionintelligence.avatar.unity", profile.ApplicationId);
            Assert.AreEqual(600003, build.Code);
        }

        [TestCase(CompanionDevice.Quest3)]
        [TestCase(CompanionDevice.XrealAura)]
        public void DevicePreviewIsASideBySideApkWithoutRecordAudio(CompanionDevice target)
        {
            var profile = Profile(target);
            var preview = new JuneStoreBuild(profile, false, false, "120001", true);
            Assert.IsTrue(preview.Preview);
            Assert.IsFalse(preview.Bundle);
            Assert.AreEqual("com.companionintelligence.avatar.unity.june12qa", preview.Id);
            Assert.AreNotEqual(profile.ApplicationId, preview.Id);
            Assert.AreNotEqual(profile.ApplicationId + ".juneqa", preview.Id);
            var sample = $"package: name='{preview.Id}' versionCode='120001' versionName='1.2'\n" +
                "minSdkVersion:'32'\nuses-permission: name='android.permission.INTERNET'\n" +
                "uses-feature: name='android.software.xr.api.openxr'";
            var manifest = ApkManifest.ParseBadging(sample);
            var gate = ManifestExpectations.For(profile, true, true);
            preview.CheckIdentity(manifest);
            Assert.IsEmpty(gate.Check(manifest));
            Assert.IsNotEmpty(ManifestExpectations.For(profile, true).Check(manifest));
            Assert.IsNotEmpty(gate.Check(ApkManifest.ParseBadging(sample +
                "\nuses-permission: name='android.permission.RECORD_AUDIO'")));
            Assert.Throws<InvalidDataException>(() =>
                new JuneStoreBuild(profile, false, false, "120001").CheckIdentity(manifest));
        }

        [Test]
        public void PreviewDoesNotOptInOtherProductProfiles()
        {
            foreach (var target in new[] { CompanionDevice.SteamFrame, CompanionDevice.Pico4Pro, CompanionDevice.AndroidPhone })
                Assert.Throws<ArgumentException>(() => new JuneStoreBuild(Profile(target), false, false, "120001", true));
        }

        [Test]
        public void RejectsDevelopmentOverridesAndPhone()
        {
            var profile = Profile(CompanionDevice.Quest3);
            Assert.Throws<ArgumentException>(() => new JuneStoreBuild(profile, true, false, "1"));
            Assert.Throws<ArgumentException>(() => new JuneStoreBuild(profile, false, true, "1"));
            Assert.Throws<ArgumentException>(() => new JuneStoreBuild(Profile(CompanionDevice.AndroidPhone), false, false, "1"));
            foreach (var value in new[] { null, "", "-1", "0", "1.2", "2100000001" })
                Assert.Throws<ArgumentException>(() => new JuneStoreBuild(profile, false, false, value));
        }

        [Test]
        public void BundleManifestRequiresOpenXrAndAudio()
        {
            var expected = ManifestExpectations.For(Profile(CompanionDevice.XrealAura), true);
            var xml = XElement.Parse(@"<manifest xmlns:a='http://schemas.android.com/apk/res/android' package='com.companionintelligence.avatar'>
                <uses-sdk a:minSdkVersion='30' a:targetSdkVersion='36'/>
                <uses-feature a:name='android.software.xr.api.openxr'/>
                <uses-feature a:name='android.hardware.xr.input.controller' a:required='false'/>
                <uses-permission a:name='android.permission.INTERNET'/>
                <uses-permission a:name='android.permission.RECORD_AUDIO'/></manifest>");
            var manifest = ApkManifest.ParseBundleXml(xml);
            Assert.AreEqual(36, manifest.TargetSdk);
            Assert.IsEmpty(expected.Check(manifest));
            xml.Element("uses-feature").Remove();
            Assert.IsNotEmpty(expected.Check(ApkManifest.ParseBundleXml(xml)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ChecksFinalIdentityAndDebugFlag(bool bundle)
        {
            var build = new JuneStoreBuild(Profile(bundle ? CompanionDevice.XrealAura : CompanionDevice.Quest3), false, false, "42");
            ApkManifest Parse(string id, string version, string code, bool debug = false)
            {
                if (!bundle)
                    return ApkManifest.ParseBadging($"package: name='{id}' versionCode='{code}' versionName='{version}'" +
                        (debug ? "\napplication-debuggable" : ""));
                return ApkManifest.ParseBundleXml(XElement.Parse(
                    $"<manifest xmlns:a='http://schemas.android.com/apk/res/android' package='{id}' a:versionName='{version}' a:versionCode='{code}'>" +
                    (debug ? "<application a:debuggable='true'/>" : "<application/>") + "</manifest>"));
            }
            build.CheckIdentity(Parse(build.Id, "1.2", "42"));
            Assert.Throws<InvalidDataException>(() => build.CheckIdentity(Parse(build.Id + ".qa", "1.2", "42")));
            Assert.Throws<InvalidDataException>(() => build.CheckIdentity(Parse(build.Id, "1.1", "42")));
            Assert.Throws<InvalidDataException>(() => build.CheckIdentity(Parse(build.Id, "1.2", "41")));
            Assert.Throws<InvalidDataException>(() => build.CheckIdentity(Parse(build.Id, "1.2", "42", true)));
            Assert.Throws<InvalidDataException>(() => build.CheckIdentity(ApkManifest.ParseBadging($"package: name='{build.Id}'")));
        }

        static void Add(ZipArchive zip, string name, string content)
        {
            using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write(content);
        }

        [TestCase(".apk", "assets/")]
        [TestCase(".aab", "base/assets/")]
        public void PrivateReplayAndLoopbackFailEvenAcrossReadBoundaries(string suffix, string prefix)
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + suffix);
            try
            {
                foreach (var payload in new[] { "safe", "JuneQA", "SubmitFixture", "http://127.0.0.1:15430/pool", "numbered", "duplicate", "traversal" })
                {
                    using (var file = File.Create(path))
                    using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                    {
                        Add(zip, prefix + JuneStoreBuild.Notice, File.ReadAllText(JuneStoreBuild.NoticeSource));
                        Add(zip, prefix + "bin/Data/globalgamemanagers", "NightShift.unity");
                        if (payload == "numbered") Add(zip, prefix + "voices/12.WAV", "private");
                        if (payload == "duplicate") Add(zip, prefix + "bin/Data/globalgamemanagers", "NightShift.unity");
                        if (payload == "traversal") Add(zip, prefix + "../voices/test.wav", "private");
                        Add(zip, prefix + "bin/Data/Managed/Metadata/global-metadata.dat", new string('x', 32765) + payload);
                    }
                    if (payload == "safe") JuneStoreBuild.CheckArchive(path);
                    else Assert.Throws<InvalidDataException>(() => JuneStoreBuild.CheckArchive(path));
                }
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    }
}
