using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Android;

namespace Companion.Build.Tests
{
    /// <summary>
    /// Nothing an Android app of this project keeps may leave the device in a cloud backup or a transfer to a new phone:
    /// Scan's waiting camera frames, its kept scans and Compass's positions are among it.
    /// </summary>
    public class BackupTests
    {
        static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

        // Unity 6000.6's own launcher manifest, with the attributes an app of this project gets.
        const string Launcher =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\" xmlns:tools=\"http://schemas.android.com/tools\" android:installLocation=\"preferExternal\">\n" +
            "  <application android:label=\"@string/app_name\" android:icon=\"@mipmap/app_icon\" />\n" +
            "</manifest>\n";

        /// <summary>A generated Gradle project's two modules, as the build hooks get them.</summary>
        static string GradleProject(string launcher = Launcher)
        {
            string dir = Path.Combine(Path.GetTempPath(), "companion-gradle-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(dir, "unityLibrary", "src", "main"));
            Directory.CreateDirectory(Path.Combine(dir, "launcher", "src", "main"));
            File.WriteAllText(Path.Combine(dir, "unityLibrary", "build.gradle"), "// project\n");
            File.WriteAllText(Path.Combine(dir, "unityLibrary", "src", "main", "AndroidManifest.xml"),
                              "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\"><application /></manifest>");
            if (launcher != null) File.WriteAllText(LauncherManifest(dir), launcher);
            return dir;
        }

        static string LauncherManifest(string project) => Path.Combine(project, "launcher", "src", "main", "AndroidManifest.xml");

        /// <summary>Runs the builder's own Gradle steps in their order, as a build of <paramref name="profile"/> does.</summary>
        static void RunTheGradleSteps(BuildProfile profile, string project)
        {
            var steps = TypeCache.GetTypesDerivedFrom<IPostGenerateGradleAndroidProject>()
                .Where(t => t.Assembly == typeof(BuildContext).Assembly && !t.IsAbstract)
                .Select(t => (IPostGenerateGradleAndroidProject)Activator.CreateInstance(t))
                .OrderBy(s => s.callbackOrder);
            BuildContext.Current = profile;
            try
            {
                foreach (var step in steps) step.OnPostGenerateGradleAndroidProject(Path.Combine(project, "unityLibrary"));
            }
            finally
            {
                BuildContext.Current = null;
            }
        }

        [Test]
        public void EveryProduct_KeepsItsFilesOutOfBackupsAndTransfers(
            [Values(CompanionProduct.Scan, CompanionProduct.Avatar, CompanionProduct.Compass)] CompanionProduct product,
            [Values(CompanionDevice.Quest3, CompanionDevice.XrealAura, CompanionDevice.AndroidPhone)] CompanionDevice device)
        {
            string project = GradleProject();
            try
            {
                RunTheGradleSteps(BuildMatrix.Create(product, device, XrRoute.KhronosOpenXR), project);
                var application = XDocument.Load(LauncherManifest(project)).Root.Element("application");
                Assert.AreEqual("false", (string)application.Attribute(Android + "allowBackup"), "Android backs an app up unless it says no");
                Assert.AreEqual("@string/app_name", (string)application.Attribute(Android + "label"), "the other attributes stay");
                string rules = (string)application.Attribute(Android + "dataExtractionRules");
                StringAssert.StartsWith("@xml/", rules, "allowBackup alone does not stop every Android 12 phone's transfer to a new one");

                var sections = XDocument.Load(Path.Combine(project, "launcher", "src", "main", "res", "xml", rules.Substring(5) + ".xml")).Root;
                Assert.AreEqual("data-extraction-rules", sections.Name.LocalName);
                foreach (string section in new[] { "cloud-backup", "device-transfer" })
                {
                    var rulesOf = sections.Element(section).Elements().ToList();
                    CollectionAssert.AreEquivalent(new[]
                    {
                        "root", "file", "database", "sharedpref", "external", // external: persistentDataPath, where Scan keeps its files
                        "device_root", "device_file", "device_database", "device_sharedpref",
                    }, rulesOf.Select(e => (string)e.Attribute("domain")), section);
                    Assert.IsTrue(rulesOf.All(e => e.Name.LocalName == "exclude" && (string)e.Attribute("path") == "."), section);
                }
            }
            finally
            {
                Directory.Delete(project, true);
            }
        }

        [Test]
        public void AReusedGradleProject_StaysTheSame_AndAnSdksYesIsTurnedOver()
        {
            string project = GradleProject(Launcher.Replace("<application ", "<application android:allowBackup=\"true\" "));
            try
            {
                string main = Path.Combine(project, "launcher", "src", "main");
                BackupManifestPatcher.Patch(main);
                string once = File.ReadAllText(LauncherManifest(project));
                StringAssert.Contains("android:allowBackup=\"false\"", once);
                StringAssert.Contains("encoding=\"utf-8\"", once, "Gradle refuses a manifest that says utf-16");
                BackupManifestPatcher.Patch(main);
                Assert.AreEqual(once, File.ReadAllText(LauncherManifest(project)), "Unity keeps the Gradle project between builds");
            }
            finally
            {
                Directory.Delete(project, true);
            }
        }

        [Test]
        public void ALauncherWithNothingToPatch_StopsTheBuild()
        {
            foreach (string launcher in new[] { null, "<manifest />" })
            {
                string project = GradleProject(launcher);
                try
                {
                    Assert.Throws<UnityEditor.Build.BuildFailedException>(() => BackupManifestPatcher.Patch(Path.Combine(project, "launcher", "src", "main")));
                }
                finally
                {
                    Directory.Delete(project, true);
                }
            }
        }

        // As aapt2 36 prints an APK's manifest (dump xmltree).
        const string Tree =
            "N: android=http://schemas.android.com/apk/res/android (line=2)\n" +
            "  E: manifest (line=2)\n" +
            "    A: http://schemas.android.com/apk/res/android:versionCode(0x0101021b)=1\n" +
            "      E: application (line=66)\n" +
            "        A: http://schemas.android.com/apk/res/android:label(0x01010001)=@0x7f100000\n" +
            "        A: http://schemas.android.com/apk/res/android:allowBackup(0x01010280)=false\n" +
            "        A: http://schemas.android.com/apk/res/android:dataExtractionRules(0x0101063e)=@0x7f110001\n";

        static IEnumerable<TestCaseData> Trees()
        {
            yield return new TestCaseData(Tree, null).SetName("off");
            yield return new TestCaseData(Tree.Replace("allowBackup(0x01010280)=false", "allowBackup(0x01010280)=true"), "allowBackup is true").SetName("on");
            yield return new TestCaseData(Tree.Replace("        A: http://schemas.android.com/apk/res/android:allowBackup(0x01010280)=false\n", ""),
                                          "allowBackup is not set").SetName("left to Android's default");
            yield return new TestCaseData(Tree.Substring(0, Tree.IndexOf("        A: http://schemas.android.com/apk/res/android:dataExtractionRules", StringComparison.Ordinal)),
                                          "dataExtractionRules is not set").SetName("off for the cloud only");
            yield return new TestCaseData(null, "could not be read").SetName("no aapt2");
        }

        [TestCaseSource(nameof(Trees))]
        public void TheRecord_FailsAnApkThatAndroidMayCopy(string tree, string problem)
        {
            var record = new CLI.BuildRecord(BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR), false) { result = "Succeeded" };
            record.CheckBackup(tree);
            Assert.AreEqual(problem == null ? "Succeeded" : "Failed", record.result);
            Assert.AreEqual(problem == null ? "off" : "allowed", record.backup);
            if (problem == null) CollectionAssert.IsEmpty(record.errors);
            else StringAssert.Contains(problem, record.errors.Single());
        }
    }
}
