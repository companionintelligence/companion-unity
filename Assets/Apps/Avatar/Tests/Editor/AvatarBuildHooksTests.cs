using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Companion.Avatar.EditorTools;
using NUnit.Framework;
using UnityEditor;

namespace Companion.Avatar.Tests
{
    /// <summary>What <see cref="AvatarBuildHooks"/> puts into an iOS build of the avatar.</summary>
    public class AvatarBuildHooksTests
    {
        [Test]
        public void LaunchPromptsMatchThePlayerAndPreserveCatalogOrderAndUtf8()
        {
            string file = Path.GetTempFileName();
            try
            {
                const string catalog = @"{""characters"":[{""name"":""Zoë""},{""name"":""Kai""}]}";
                PocketModelPackaging.WriteLaunchPrompts(file, catalog);
                var lines = File.ReadAllLines(file);
                Assert.AreEqual(2, lines.Length);
                var names = new[] { "Zoë", "Kai" };
                for (int i = 0; i < lines.Length; i++)
                {
                    var bytes = System.Convert.FromBase64String(lines[i]);
                    Assert.LessOrEqual(bytes.Length, 4096);
                    Assert.AreEqual(PocketDeviceBrain.Prompt(names[i], ""), System.Text.Encoding.UTF8.GetString(bytes));
                }
            }
            finally { File.Delete(file); }
        }

        [Test]
        public void OfflineModelIsStoredOnceWithoutChangingOtherGradleSettings()
        {
            string file = Path.GetTempFileName();
            try
            {
                const string existing = "android { androidResources { noCompress += 'xyz' } }";
                File.WriteAllText(file, existing);
                PocketModelPackaging.KeepUncompressed(file);
                string first = File.ReadAllText(file);
                StringAssert.StartsWith(existing, first);
                StringAssert.Contains("noCompress += 'gguf'", first);
                StringAssert.Contains("noCompress += 'voskpack'", first);
                StringAssert.Contains("noCompress += 'dat'", first);
                PocketModelPackaging.KeepUncompressed(file);
                Assert.AreEqual(first, File.ReadAllText(file));
            }
            finally { File.Delete(file); }
        }

        [TestCase(null, "1")]
        [TestCase("  ", "1")]
        [TestCase(" 7 ", "7")]
        [TestCase("1.2.3", "1.2.3")]
        public void TheBuildNumber_ComesFromTheEnvironment_OrIsOne(string value, string expected)
        {
            Assert.IsTrue(AvatarBuildHooks.TryBuildNumber(value, out string number));
            Assert.AreEqual(expected, number);
        }

        [TestCase("seven")]
        [TestCase("1.2.3.4")]
        [TestCase("-1")]
        public void ABuildNumberAppleWouldRefuse_IsRefused(string value) =>
            Assert.IsFalse(AvatarBuildHooks.TryBuildNumber(value, out _));

        [Test]
        public void TheSpeakerSetting_IsStillWhereTheHookLooks()
        {
            // Unity gives it no scripting property, so the hook sets the serialized one by name.
            using (var settings = new SerializedObject(Unsupported.GetSerializedAssetInterfaceSingleton("PlayerSettings")))
            {
                SerializedProperty property = settings.FindProperty(AvatarBuildHooks.SpeakerSetting);
                Assert.IsNotNull(property, AvatarBuildHooks.SpeakerSetting);
                Assert.AreEqual(SerializedPropertyType.Boolean, property.propertyType);
            }
        }

        [Test]
        public void ThePrivacyManifest_DeclaresNoTracking_AndTheReasonForUserDefaults()
        {
            XElement root;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using (var reader = XmlReader.Create(AvatarBuildHooks.PrivacyManifest, settings))
                root = XDocument.Load(reader).Root.Element("dict");

            Assert.AreEqual("false", Value(root, "NSPrivacyTracking").Name.LocalName);
            CollectionAssert.IsEmpty(Value(root, "NSPrivacyTrackingDomains").Elements());
            XElement api = Value(root, "NSPrivacyAccessedAPITypes").Elements("dict").Single();
            Assert.AreEqual("NSPrivacyAccessedAPICategoryUserDefaults", Value(api, "NSPrivacyAccessedAPIType").Value);
            CollectionAssert.AreEqual(new[] { "CA92.1" },
                Value(api, "NSPrivacyAccessedAPITypeReasons").Elements("string").Select(e => e.Value).ToArray());
        }

        [TestCase("")]
        [TestCase("<uses-feature android:name=\"android.hardware.bluetooth\" />")]
        [TestCase("<uses-feature android:name=\"android.hardware.bluetooth\" android:required=\"true\" />")]
        public void AnAndroidBuild_DoesNotRequireBluetooth(string declared)
        {
            XNamespace android = "http://schemas.android.com/apk/res/android";
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "<manifest xmlns:android=\"" + android + "\"><uses-permission android:name=\"android.permission.BLUETOOTH\" />" +
                                        declared + "</manifest>");
                Assert.IsTrue(AvatarBluetoothPatcher.Patch(path));
                Assert.IsFalse(AvatarBluetoothPatcher.Patch(path), "a second time there is nothing to do");
                XElement root = XDocument.Load(path).Root;
                XElement feature = root.Elements("uses-feature").Single();
                Assert.AreEqual("android.hardware.bluetooth", (string)feature.Attribute(android + "name"));
                Assert.AreEqual("false", (string)feature.Attribute(android + "required"));
                Assert.AreEqual(1, root.Elements("uses-permission").Count(), "a Bluetooth headset can still be used");
            }
            finally
            {
                File.Delete(path);
            }
        }

        /// <summary>The element after the plist dictionary's <paramref name="key"/>.</summary>
        private static XElement Value(XElement dict, string key) =>
            dict.Elements("key").Single(k => k.Value == key).ElementsAfterSelf().First();
    }
}
