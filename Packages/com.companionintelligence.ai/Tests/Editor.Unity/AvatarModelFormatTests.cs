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

        [TestCase(404, "This avatar is not available: its file is no longer on the server.")]
        [TestCase(410, "This avatar is not available: its file is no longer on the server.")]
        [TestCase(503, "This avatar is not available: the server refused its file (error 503).")]
        [TestCase(0, "This avatar is not available right now: its file could not be downloaded. Check the connection and the link, then try again.")]
        public void AFailedDownload_SaysThatTheAvatarIsNotAvailable(long status, string expected) =>
            Assert.AreEqual(expected, AvatarModelUrlLoader.DownloadProblem(status));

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
