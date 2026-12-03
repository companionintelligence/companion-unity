using Companion.AI.Avatar;
using NUnit.Framework;

namespace Companion.AI.Tests.Unity
{
    public class AvatarModelFormatTests
    {
        [TestCase("https://avatars.example/test.glb", AvatarModelFormat.GltfBinary)]
        [TestCase("https://avatars.example/test.GLB?version=3", AvatarModelFormat.GltfBinary)]
        [TestCase("https://avatars.example/test.vrm", AvatarModelFormat.Vrm)]
        [TestCase("https://avatars.example/test.VRM?download=1", AvatarModelFormat.Vrm)]
        public void AcceptsHttpsGlbAndVrmSources(string url, AvatarModelFormat expected)
        {
            Assert.IsTrue(AvatarModelSourcePreference.TryValidateUrl(url, false, out var actual, out var message), message);
            Assert.AreEqual(expected, actual);
        }

        [TestCase("http://avatars.example/test.glb")]
        [TestCase("https://avatars.example/test.gltf")]
        [TestCase("https://avatars.example/test.fbx")]
        [TestCase("not a URL")]
        public void RejectsInsecureOrUnsupportedSources(string url)
        {
            Assert.IsFalse(AvatarModelSourcePreference.TryValidateUrl(url, false, out _, out _));
        }

        [Test]
        public void AllowsLocalFixturePathsOnlyInTheEditor()
        {
            const string url = "file:///tmp/avatar-fixture.vrm";
            Assert.IsTrue(AvatarModelSourcePreference.TryValidateUrl(url, true, out var format, out _));
            Assert.AreEqual(AvatarModelFormat.Vrm, format);
            Assert.IsFalse(AvatarModelSourcePreference.TryValidateUrl(url, false, out _, out _));
        }
    }
}
