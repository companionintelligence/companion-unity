using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using Companion.Core.Devices;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEditor;

namespace Companion.Build.Tests
{
    /// <summary>Every package carries the licence notices of what is in it by others (<see cref="ThirdPartyNoticesWriter"/>).</summary>
    public class ThirdPartyNoticesTests
    {
        string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "companion-notices-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void TearDown() => Directory.Delete(_folder, true);

        static BuildProfile Profile(CompanionProduct product, CompanionDevice device) => BuildMatrix.Create(product, device, XrRoute.KhronosOpenXR);

        static string[] Names(string text) => ThirdPartyNotices.Parse(text).Select(n => n.Key).ToArray();

        [TestCase(CompanionProduct.Compass, CompanionDevice.Quest3, "Astronomy Engine|SGP4|IAU Catalog of Star Names|UniVRM|QR Code generator|ZXing|AndroidX and Kotlin|Newtonsoft.Json|OpenXR loader",
                  "Don Cross|unencumbered|CC BY|ousttrue|Project Nayuki|Apache License|The Android Open Source Project|JetBrains|Barcode4J|James Newton-King|OpenXR-SDK-Source")]
        [TestCase(CompanionProduct.Compass, CompanionDevice.AndroidPhone, "Astronomy Engine|SGP4|IAU Catalog of Star Names|UniVRM|QR Code generator|Newtonsoft.Json|Google ARCore",
                  "Don Cross|Google ARCore Client Library")]
        [TestCase(CompanionProduct.Scan, CompanionDevice.XrealAura, "UniVRM|QR Code generator|ZXing|AndroidX and Kotlin|Newtonsoft.Json|OpenXR loader", "Project Nayuki|Barcode4J")]
        [TestCase(CompanionProduct.Compass, CompanionDevice.Pico4Pro, "Astronomy Engine|SGP4|IAU Catalog of Star Names|UniVRM|QR Code generator|AndroidX and Kotlin|Newtonsoft.Json|OpenXR loader",
                  "The Android Open Source Project|Kotlin Programming Language contributors|END OF TERMS AND CONDITIONS")]
        [TestCase(CompanionProduct.Scan, CompanionDevice.IPhone, "UniVRM|QR Code generator|Newtonsoft.Json", "Project Nayuki")]
        [TestCase(CompanionProduct.Avatar, CompanionDevice.Quest3, "uLipSync|Microsoft Rocketbox|UniVRM|MToon|Unity glTFast|QR Code generator|AndroidX and Kotlin|OpenXR loader",
                  "hecomi|Copyright (c) 2020 Microsoft|ousttrue|VRM Consortium|Masataka SUMI|Unity glTFast authors|Project Nayuki")]
        public void AProduct_CarriesTheNoticesOfWhatIsInIt(CompanionProduct product, CompanionDevice device, string names, string words)
        {
            // The step as Unity runs it, in a Gradle project that still has another product's file.
            string assets = Path.Combine(_folder, "src", "main", "assets"), file = Path.Combine(assets, ThirdPartyNotices.FileName);
            Directory.CreateDirectory(assets);
            File.WriteAllText(file, "==== Another product's\n\nText");
            try
            {
                BuildContext.Current = Profile(product, device);
                new ThirdPartyNoticesWriter().OnPostGenerateGradleAndroidProject(_folder);
            }
            finally
            {
                BuildContext.Current = null;
            }
            string text = File.ReadAllText(file);
            CollectionAssert.AreEqual(names.Split('|'), Names(text));
            foreach (string word in words.Split('|')) StringAssert.Contains(word, text);
            StringAssert.DoesNotContain("using System", text, "of a source file only its notice");

            new ThirdPartyNoticesWriter().OnPostGenerateGradleAndroidProject(_folder);
            Assert.IsFalse(File.Exists(file), "a build that the builder did not start carries no other build's notices");
        }

        [Test]
        public void EveryNotice_CanBeRead_AndEveryPackageFromElsewhereHasOne()
        {
            foreach (var notice in ThirdPartyNoticesWriter.All.Where(n => !n.Files.Any(f => f.Contains(BuildMatrix.ValveOpenXR.Name))))
                Assert.IsNotEmpty(notice.Text, notice.Name);
            // Packages from a Git address come from others; one publisher's share a notice.
            string manifest = File.ReadAllText("Packages/manifest.json");
            var others = Regex.Matches(manifest, "\"(com\\.[^.\"]+\\.)[^\"]*\"\\s*:\\s*\"https:").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToArray();
            Assert.GreaterOrEqual(others.Length, 2);
            foreach (string publisher in others)
                Assert.IsTrue(ThirdPartyNoticesWriter.All.Any(n => n.Files.Any(f => f.StartsWith("Packages/" + publisher))), "no notice for " + publisher + "*");
        }

        [TestCase(BuildTarget.Android, "assets/")]
        [TestCase(BuildTarget.Android, "base/assets/", Description = "an app bundle")]
        [TestCase(BuildTarget.iOS, null)]
        public void TheRecord_FailsAPackageWithoutItsNotices(BuildTarget target, string entry)
        {
            var profile = Profile(CompanionProduct.Compass, target == BuildTarget.iOS ? CompanionDevice.IPhone : CompanionDevice.AndroidPhone);
            var none = new CLI.BuildRecord(profile, false) { result = "Succeeded" };
            none.CheckNotices(profile, Package(target, entry, null));
            Assert.AreEqual("Failed", none.result);
            StringAssert.Contains(ThirdPartyNotices.FileName, none.errors.Single());

            var others = new CLI.BuildRecord(profile, false) { result = "Succeeded" };
            others.CheckNotices(profile, Package(target, entry, ThirdPartyNoticesWriter.TextFor(Profile(CompanionProduct.Avatar, profile.Device))));
            Assert.AreEqual("Failed", others.result, "another product's");

            var record = new CLI.BuildRecord(profile, false) { result = "Succeeded" };
            record.CheckNotices(profile, Package(target, entry, ThirdPartyNoticesWriter.TextFor(profile)));
            Assert.AreEqual("Succeeded", record.result, string.Join(" ", record.errors));
            CollectionAssert.Contains(record.notices, "Astronomy Engine");
        }

        string Package(BuildTarget target, string entry, string text)
        {
            string path = Path.Combine(_folder, System.Guid.NewGuid().ToString("N"));
            if (target == BuildTarget.iOS)
            {
                string folder = Path.Combine(path, BuildOverridesWriter.StreamingAssetsFolder(target));
                Directory.CreateDirectory(folder);
                if (text != null) File.WriteAllText(Path.Combine(folder, ThirdPartyNotices.FileName), text);
                return path;
            }
            using (var stream = File.Create(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry(text == null ? "other" : entry + ThirdPartyNotices.FileName).Open()))
                writer.Write(text);
            return path;
        }
    }
}
