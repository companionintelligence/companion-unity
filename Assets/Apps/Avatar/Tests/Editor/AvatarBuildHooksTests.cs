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

        /// <summary>The element after the plist dictionary's <paramref name="key"/>.</summary>
        private static XElement Value(XElement dict, string key) =>
            dict.Elements("key").Single(k => k.Value == key).ElementsAfterSelf().First();
    }
}
