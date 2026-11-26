using Companion.Apps.Compass.Editor;
using Companion.Geo;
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
