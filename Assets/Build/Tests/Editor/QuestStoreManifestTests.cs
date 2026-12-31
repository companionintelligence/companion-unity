using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Companion.Core.Devices;
using NUnit.Framework;

namespace Companion.Build.Tests
{
    /// <summary>
    /// What Meta's store asks of a Quest app's manifest and Unity leaves out. The APKs of 2026-12-30 had neither: aapt2 showed
    /// installLocation 2 and no excludeFromRecents on the start activity.
    /// </summary>
    public class QuestStoreManifestTests
    {
        static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

        // The unityLibrary module's manifest as Unity 6.6 writes it, cut to what matters here, with a second activity.
        const string Library = @"<?xml version=""1.0"" encoding=""utf-8""?>
<manifest xmlns:android=""http://schemas.android.com/apk/res/android"">
  <application>
    <activity android:name=""com.unity3d.player.UnityPlayerGameActivity"" android:launchMode=""singleTask"">
      <intent-filter>
        <category android:name=""android.intent.category.LAUNCHER"" />
        <action android:name=""android.intent.action.MAIN"" />
      </intent-filter>
    </activity>
    <activity android:name=""com.example.Other"" />
  </application>
</manifest>";

        string _root;

        [SetUp]
        public void MakeProject()
        {
            _root = Path.Combine(Path.GetTempPath(), "companion-quest-store-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.GetDirectoryName(ManifestPath));
            File.WriteAllText(ManifestPath, Library);
        }

        [TearDown]
        public void Clean()
        {
            BuildContext.Current = null;
            Directory.Delete(_root, true);
        }

        string ManifestPath => Path.Combine(_root, "unityLibrary", "src", "main", "AndroidManifest.xml");

        string[] KeptOutOfRecents() => XDocument.Load(ManifestPath).Descendants("activity")
            .Where(a => (string)a.Attribute(Android + "excludeFromRecents") == "true").Select(a => (string)a.Attribute(Android + "name")).ToArray();

        [Test]
        public void EveryQuestBuild_KeepsItsStartActivityOutOfTheRecentApps([Values] CompanionProduct product, [Values] bool development)
        {
            BuildContext.Current = BuildMatrix.Get(product, CompanionDevice.Quest3, development);
            new QuestStoreManifest().OnPostGenerateGradleAndroidProject(Path.Combine(_root, "unityLibrary"));
            CollectionAssert.AreEqual(new[] { "com.unity3d.player.UnityPlayerGameActivity" }, KeptOutOfRecents());
            Assert.IsFalse(QuestStoreManifest.Patch(ManifestPath), "a second patch changes nothing");
        }

        [Test]
        public void OtherBuilds_StayInTheRecentApps()
        {
            BuildContext.Current = BuildMatrix.Get(CompanionProduct.Avatar, CompanionDevice.AndroidPhone);
            new QuestStoreManifest().OnPostGenerateGradleAndroidProject(Path.Combine(_root, "unityLibrary"));
            Assert.AreEqual(Library, File.ReadAllText(ManifestPath));
        }

        [Test]
        public void TheStep_RunsAfterTheMetaSdksManifestStep() => Assert.Greater(new QuestStoreManifest().callbackOrder, 99999);

        // Lines of the Avatar's release APK of 2026-12-30, as aapt2 dump xmltree prints them.
        static string Tree(string installLocation, string startActivity) => @"  E: manifest (line=2)
    A: http://schemas.android.com/apk/res/android:installLocation(0x010102b7)=" + installLocation + @"
      E: application (line=80)
          E: activity (line=118)
            A: http://schemas.android.com/apk/res/android:exported(0x01010010)=true" + startActivity + @"
              E: intent-filter (line=128)
                  E: category (line=129)
                    A: http://schemas.android.com/apk/res/android:name(0x01010003)=""android.intent.category.LAUNCHER"" (Raw: ""android.intent.category.LAUNCHER"")
          E: provider (line=159)
";

        const string Excluded = "\n            A: http://schemas.android.com/apk/res/android:excludeFromRecents(0x01010017)=true";

        [Test]
        public void AFinishedApk_ThatMetasStoreWouldRefuse_IsFound()
        {
            CollectionAssert.IsEmpty(QuestStoreManifest.Missing(Tree("0", Excluded)));
            Assert.AreEqual(2, QuestStoreManifest.Missing(Tree("2", "")).Count(), "the APK of 2026-12-30");
            StringAssert.Contains("installLocation", QuestStoreManifest.Missing(Tree("2", Excluded)).Single());
            StringAssert.Contains("excludeFromRecents", QuestStoreManifest.Missing(Tree("0", "")).Single());
            // On another activity it does not count.
            string elsewhere = Tree("0", "") + "          E: activity (line=170)" + Excluded + "\n";
            StringAssert.Contains("excludeFromRecents", QuestStoreManifest.Missing(elsewhere).Single());
            StringAssert.Contains("could not be read", QuestStoreManifest.Missing(null).Single());
        }
    }
}
