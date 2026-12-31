using System.IO;
using System.IO.Compression;
using System.Linq;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEditor.Build.Reporting;

namespace Companion.Build.Tests
{
    /// <summary>
    /// The builder's comparison of a finished package's start-up list with its compiled code, on made-up packages.
    /// <c>tools/test_start_up_assemblies.py</c> looks for the cause in the sources.
    /// </summary>
    public class StartUpCodeTests
    {
        // Assembly, namespace, class and method, as Unity 6000.6 lists them in RuntimeInitializeOnLoads.json.
        const string Core = "Companion.Core|Companion.Core|CoreRuntime|Install";
        const string SpaceSetup = "Companion.Capture.Quest|Companion.Capture|MetaQuestExtras|Register";

        /// <summary>
        /// Adds a start-up list and IL2CPP's names of the compiled code to a package, where a player keeps them: below
        /// <c>assets/bin</c> in an APK or app bundle, in an Xcode project's own folder. Null leaves a file out.
        /// </summary>
        static void Add(string package, string[] listed, string[] compiled)
        {
            string list = listed == null ? null : "{\"root\":[" + string.Join(",", listed.Select(m => m.Split('|')).Select(m =>
                "{\"assemblyName\":\"" + m[0] + "\",\"nameSpace\":\"" + m[1] + "\",\"className\":\"" + m[2] + "\",\"methodName\":\"" + m[3] +
                "\",\"loadTypes\":4,\"isUnityClass\":false}")) + "]}";
            string names = compiled == null ? null : "mscorlib.dll\0" + string.Join("\0", compiled) + "\0Object\0";
            foreach (var (path, text) in new[] { ("Data/RuntimeInitializeOnLoads.json", list), ("Data/Managed/Metadata/global-metadata.dat", names) })
            {
                if (text == null) continue;
                if (File.Exists(package))
                {
                    using (var zip = ZipFile.Open(package, ZipArchiveMode.Update))
                    using (var writer = new StreamWriter(zip.CreateEntry("assets/bin/" + path).Open()))
                        writer.Write(text);
                    continue;
                }
                string file = Path.Combine(package, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, text);
            }
        }

        /// <summary>Gives a made-up package the start-up code that every app has, for the tests of the builder's other checks.</summary>
        internal static void AddCore(string package) => Add(package, new[] { Core }, new[] { "Companion.Core.dll", "CoreRuntime" });

        static CLI.BuildRecord Check(string[] listed, string[] compiled)
        {
            var quest = BuildMatrix.Get(CompanionProduct.Scan, CompanionDevice.Quest3);
            string apk = Path.Combine(Path.GetTempPath(), "companion-start-up-" + System.Guid.NewGuid().ToString("N") + ".apk");
            using (var zip = ZipFile.Open(apk, ZipArchiveMode.Create)) zip.CreateEntry("classes.dex");
            try
            {
                Add(apk, listed, compiled);
                var record = new CLI.BuildRecord(quest, false) { result = "Succeeded" };
                record.CheckPackage(quest, BuildResult.Succeeded, apk, null, new string[0]);
                return record;
            }
            finally
            {
                File.Delete(apk);
            }
        }

        [Test]
        public void ABuildWhoseStartUpCodeWasStripped_Fails()
        {
            // Scan's Quest release of 2026-12-30: listed, but the whole assembly was gone. Part of another name is not the name.
            var record = Check(new[] { SpaceSetup, Core }, new[] { "Companion.Core.dll", "CoreRuntime", "Companion.Capture.dll", "MetaQuestExtrasX" });
            Assert.AreEqual("Failed", record.result);
            StringAssert.Contains("Companion.Capture.MetaQuestExtras.Register", record.errors.Single());
            StringAssert.Contains("nothing else uses Companion.Capture.Quest, add [assembly: AlwaysLinkAssembly]", record.errors.Single());
            CollectionAssert.AreEqual(new[] { "Companion.Core.CoreRuntime.Install" }, record.startUp);
        }

        [Test]
        public void ABuildWithAllItsStartUpCode_Succeeds()
        {
            // Another package's method may be stripped: Scan uses no glTFast.
            var record = Check(new[] { SpaceSetup, Core, "glTFast||Jobs/Registration|EarlyInit" },
                               new[] { "Companion.Core.dll", "CoreRuntime", "Companion.Capture.Quest.dll", "MetaQuestExtras" });
            CollectionAssert.IsEmpty(record.errors);
            Assert.AreEqual("Succeeded", record.result);
            CollectionAssert.AreEqual(new[] { "Companion.Capture.MetaQuestExtras.Register", "Companion.Core.CoreRuntime.Install" }, record.startUp);

            // A class inside another is compiled under its own name.
            Assert.AreEqual("Succeeded", Check(new[] { "Companion.Core|Companion.Core|Outer/Inner|Install" }, new[] { "Companion.Core.dll", "Inner" }).result);
        }

        [Test]
        public void APackageThatCannotBeChecked_FailsTheBuild()
        {
            // Were the files elsewhere or written another way after a Unity update, the check would pass for nothing.
            var names = new[] { "Companion.Core.dll", "CoreRuntime" };
            StringAssert.Contains("no RuntimeInitializeOnLoads.json", Check(null, names).errors.Single());
            StringAssert.Contains("that names one of ours", Check(new[] { "glTFast||Registration|EarlyInit" }, names).errors.Single());
            StringAssert.Contains("no global-metadata.dat", Check(new[] { Core }, null).errors.Single());
        }

        [TestCase("", "RuntimeInitializeOnLoads.json is not written as expected")]
        [TestCase("not a list", "RuntimeInitializeOnLoads.json cannot be read")]
        [TestCase("{\"root\":[{\"className\":\"CoreRuntime\",\"methodName\":\"Install\"}]}", "RuntimeInitializeOnLoads.json is not written as expected")]
        [TestCase("{\"root\":[{\"assemblyName\":\"Companion.Core\",\"methodName\":\"Install\"}]}", "RuntimeInitializeOnLoads.json is not written as expected")]
        [TestCase(null, "")] // a cut-off package, which .NET describes in its own words
        public void AnUnreadablePackageOrList_FailsTheBuildAndSaysWhy(string list, string reason)
        {
            string apk = Path.Combine(Path.GetTempPath(), "companion-start-up-" + System.Guid.NewGuid().ToString("N") + ".apk");
            try
            {
                using (var zip = ZipFile.Open(apk, ZipArchiveMode.Create))
                using (var writer = new StreamWriter(zip.CreateEntry("assets/bin/Data/RuntimeInitializeOnLoads.json").Open()))
                    writer.Write(list ?? "{}");
                if (list == null) File.WriteAllBytes(apk, File.ReadAllBytes(apk).Take(40).ToArray());

                var record = new CLI.BuildRecord(BuildMatrix.Get(CompanionProduct.Scan, CompanionDevice.Quest3), false) { result = "Succeeded" };
                Assert.DoesNotThrow(() => record.CheckStartUp(apk), "the checks after this one still run");
                Assert.AreEqual("Failed", record.result);
                StringAssert.StartsWith("The package's start-up methods could not be checked: " + reason, record.errors.Single());
            }
            finally
            {
                File.Delete(apk);
            }
        }
    }
}
