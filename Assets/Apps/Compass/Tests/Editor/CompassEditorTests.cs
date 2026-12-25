using Companion.Apps.Compass.Editor;
using Companion.Geo;
using Companion.Core.Devices;
using Companion.Geo.Unity;
using NUnit.Framework;

namespace Companion.Apps.Compass.Tests
{
    public class CompassEditorTests
    {
        private const string Manifest =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\" package=\"com.unity3d.player\">\n" +
            "  <uses-permission android:name=\"android.permission.CAMERA\" />\n" +
            "  <application android:label=\"x\" />\n" +
            "</manifest>\n";

        [Test]
        public void ScannerPermissionIsScopedToTheTwoSupportedHeadsets()
        {
            const string empty = "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\"><application /></manifest>";
            string quest = CompassBuildHooks.AddScannerPermissions(empty, CompanionDevice.Quest3);
            string aura = CompassBuildHooks.AddScannerPermissions(empty, CompanionDevice.XrealAura);
            StringAssert.Contains("horizonos.permission.HEADSET_CAMERA", quest);
            StringAssert.DoesNotContain("android.permission.CAMERA", quest);
            StringAssert.Contains("android.permission.CAMERA", aura);
            StringAssert.DoesNotContain("HEADSET_CAMERA", aura);
            StringAssert.Contains("android.hardware.camera\" android:required=\"false\"", aura);
            Assert.AreEqual(quest, CompassBuildHooks.AddScannerPermissions(quest, CompanionDevice.Quest3));
            foreach (var target in new[] { CompanionDevice.SteamFrame, CompanionDevice.Pico4Pro, CompanionDevice.AndroidPhone })
                Assert.AreEqual(empty, CompassBuildHooks.AddScannerPermissions(empty, target));
        }

        [Test]
        public void LauncherDisablesBackupWithoutChangingOtherAttributes()
        {
            foreach (var input in new[] { Manifest, Manifest.Replace("<application ", "<application android:allowBackup=\"true\" ") })
            {
                var once = CompassBuildHooks.DisableBackup(input);
                StringAssert.Contains("android:allowBackup=\"false\"", once);
                StringAssert.Contains("android:label=\"x\"", once);
                StringAssert.Contains("encoding=\"utf-8\"", once);
                Assert.AreEqual(once, CompassBuildHooks.DisableBackup(once));
            }
        }

        [Test]
        public void MissingLauncherApplicationFailsTheBuild()
        {
            Assert.Throws<System.ArgumentException>(() => CompassBuildHooks.DisableBackup("<manifest />"));
        }

        [Test]
        public void TheManifestGetsLocationPermissionsAndOptionalFeaturesOnce()
        {
            string once = CompassBuildHooks.AddLocationToManifest(Manifest);
            StringAssert.Contains("<uses-permission android:name=\"android.permission.ACCESS_FINE_LOCATION\"", once);
            StringAssert.Contains("<uses-permission android:name=\"android.permission.ACCESS_COARSE_LOCATION\"", once);
            StringAssert.Contains("<uses-feature android:name=\"android.hardware.location.gps\" android:required=\"false\"", once);
            StringAssert.Contains("<uses-feature android:name=\"android.hardware.sensor.compass\" android:required=\"false\"", once);
            Assert.Less(once.IndexOf("ACCESS_FINE_LOCATION", System.StringComparison.Ordinal), once.IndexOf("<application", System.StringComparison.Ordinal),
                "permissions go before <application>");
            string twice = CompassBuildHooks.AddLocationToManifest(once);
            Assert.AreEqual(once, twice, "running it again changes nothing");
        }

        [Test]
        public void TheManifestIsWrittenAsTheUtf8ItSaysItIs()
        {
            // The hook writes the result with File.WriteAllText (UTF-8). A declaration of utf-16 there made Gradle's
            // manifest merger fail on the first Android and Quest builds, so read it back the way Gradle does: as bytes.
            string text = CompassBuildHooks.AddLocationToManifest(Manifest);
            StringAssert.Contains("encoding=\"utf-8\"", text);
            StringAssert.DoesNotContain("utf-16", text);
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "compass-manifest-" + System.Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                System.IO.File.WriteAllText(path, text);
                var doc = new System.Xml.XmlDocument();
                doc.Load(path);
                Assert.AreEqual("manifest", doc.DocumentElement.Name);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        [Test]
        public void ALaunchPositionIsLatLonAndAnOptionalAccuracy()
        {
            Assert.IsTrue(FixedLocationSource.TryParse("37.8047,-122.443", out GeoPoint p, out double accuracy));
            Assert.AreEqual(37.8047, p.LatitudeDeg);
            Assert.AreEqual(-122.443, p.LongitudeDeg);
            Assert.AreEqual(15, accuracy, "the default accuracy");
            Assert.IsTrue(FixedLocationSource.TryParse(" 37.8 , -122.4 , 40 ", out _, out accuracy));
            Assert.AreEqual(40, accuracy);
            Assert.IsFalse(FixedLocationSource.TryParse("91,0", out _, out _));
            Assert.IsFalse(FixedLocationSource.TryParse("0,181", out _, out _));
            Assert.IsFalse(FixedLocationSource.TryParse("1,2,-5", out _, out _));
            Assert.IsFalse(FixedLocationSource.TryParse(null, out _, out _));
        }

        [Test]
        public void CommandLineValuesFollowTheirName()
        {
            string[] args = { "Compass", "-compassPosition", "1,2", "-memoryUrl" };
            Assert.AreEqual("1,2", LaunchOptions.CommandLine(args, "-compassPosition"));
            Assert.IsNull(LaunchOptions.CommandLine(args, "-memoryUrl"), "a name with nothing after it");
            Assert.IsNull(LaunchOptions.CommandLine(null, "-x"));
        }

        [Test]
        public void GeoWebSplitsAnUrlWithoutTouchingItsQuery()
        {
            GeoWeb.Split("https://en.wikipedia.org/w/api.php?gscoord=1%7C2&x=y", out string origin, out string rest);
            Assert.AreEqual("https://en.wikipedia.org", origin);
            Assert.AreEqual("/w/api.php?gscoord=1%7C2&x=y", rest);
            GeoWeb.Split("https://memory.example:8443", out origin, out rest);
            Assert.AreEqual("https://memory.example:8443", origin);
            Assert.AreEqual(string.Empty, rest);
            GeoWeb.Split("https://h.example?q=1", out origin, out rest);
            Assert.AreEqual("https://h.example", origin);
            Assert.AreEqual("/?q=1", rest);
        }
    }
}
