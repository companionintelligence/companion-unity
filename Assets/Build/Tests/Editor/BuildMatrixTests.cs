using System.IO;
using System.Linq;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEditor;

namespace Companion.Build.Tests
{
    public class BuildMatrixTests
    {
        [Test]
        public void ThereAreEighteenProfiles_OnePerProductAndDevice()
        {
            var all = BuildMatrix.All().ToList();
            Assert.AreEqual(18, all.Count);
            Assert.AreEqual(18, all.Select(p => p.Id).Distinct().Count());
            Assert.AreEqual(18, all.Select(p => p.ArtifactName).Distinct().Count());
        }

        [Test]
        public void AppIds_AreOnePerProduct()
        {
            foreach (var group in BuildMatrix.All().GroupBy(p => p.Product))
            {
                var ids = group.Select(p => p.ApplicationId).Distinct().ToArray();
                Assert.AreEqual(1, ids.Length);
                Assert.AreEqual("com.companionintelligence." + DeviceCatalog.ProductId(group.Key) + ".unity", ids[0]);
            }
        }

        [TestCase(CompanionDevice.Quest3, BuildTarget.Android, XrRoute.MetaOpenXR, BuildMatrix.OpenXRLoader)]
        [TestCase(CompanionDevice.XrealAura, BuildTarget.Android, XrRoute.AndroidXR, BuildMatrix.OpenXRLoader)]
        [TestCase(CompanionDevice.AndroidPhone, BuildTarget.Android, XrRoute.ARCore, BuildMatrix.ARCoreLoader)]
        [TestCase(CompanionDevice.IPhone, BuildTarget.iOS, XrRoute.ARKit, BuildMatrix.ARKitLoader)]
        public void Devices_MapToTheirTargetAndLoader(CompanionDevice device, BuildTarget target, XrRoute route, string loader)
        {
            var profile = BuildMatrix.Create(CompanionProduct.Scan, device, XrRoute.KhronosOpenXR);
            Assert.AreEqual(target, profile.Target);
            Assert.AreEqual(route, profile.Route);
            CollectionAssert.AreEqual(new[] { loader }, profile.Loaders);
        }

        [Test]
        public void MacOS_HasNoXr()
        {
            var profile = BuildMatrix.Create(CompanionProduct.Avatar, CompanionDevice.MacOS, XrRoute.KhronosOpenXR);
            Assert.AreEqual(BuildTarget.StandaloneOSX, profile.Target);
            Assert.IsEmpty(profile.Loaders);
            Assert.AreEqual("companion-avatar-macos.app", profile.ArtifactName);
        }

        [Test]
        public void Pico_HasTwoRoutes_AndOnlyTheIntegrationRouteAddsPicosSdk()
        {
            var khronos = BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.Pico4Pro, XrRoute.KhronosOpenXR);
            Assert.AreEqual(XrRoute.KhronosOpenXR, khronos.Route);
            Assert.IsEmpty(khronos.Packages);
            Assert.IsEmpty(khronos.FeatureSets, "no vendor feature group on the Khronos route");

            var integration = BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.Pico4Pro, XrRoute.PicoIntegration);
            Assert.AreEqual(BuildMatrix.PicoIntegrationSdk.Name, integration.Packages.Single().Name);
            CollectionAssert.AreEqual(new[] { BuildMatrix.PicoLoader }, integration.Loaders);
            StringAssert.Contains("e0740bf309b26a0b9adae33c506514569bfe5d38", BuildMatrix.PicoIntegrationSdk.Source, "pinned to release_3.4.0");
        }

        [Test]
        public void Quest_KeepsTheMetaGroupsRequiredFeatures()
        {
            var quest = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            CollectionAssert.Contains(quest.Features, "com.unity.openxr.feature.metaquest");
            CollectionAssert.Contains(quest.Features, "com.unity.openxr.feature.compositionlayers");
            CollectionAssert.Contains(quest.Features, "com.unity.openxr.feature.arfoundation-meta-camera");
            CollectionAssert.DoesNotContain(quest.Features, "com.unity.openxr.feature.arfoundation-meta-anchor");
        }

        [Test]
        public void Aura_LeavesOutFaces()
        {
            var aura = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.XrealAura, XrRoute.KhronosOpenXR);
            CollectionAssert.DoesNotContain(aura.Features, "com.unity.openxr.feature.arfoundation-androidxr-face");
            CollectionAssert.Contains(aura.Features, "com.unity.openxr.feature.androidxr-support");
        }

        [Test]
        public void Defines_NameTheProductAndDevice()
        {
            var profile = BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.XrealAura, XrRoute.KhronosOpenXR);
            CollectionAssert.AreEqual(new[] { "COMPANION_PRODUCT_COMPASS", "COMPANION_DEVICE_AURA" }, profile.Defines);
        }

        [Test]
        public void Scenes_UseTheProductsListWhenThereIsOne()
        {
            var root = Path.Combine(Path.GetTempPath(), "companion-build-tests-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                var profile = BuildMatrix.Create(CompanionProduct.Avatar, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
                CollectionAssert.AreEqual(new[] { "Assets/Build/Scenes/AvatarMinimal.unity" }, profile.Scenes(root));

                var list = Path.Combine(root, BuildMatrix.ProductSceneListPath(CompanionProduct.Avatar));
                Directory.CreateDirectory(Path.GetDirectoryName(list));
                File.WriteAllText(list, "# start scene first\nAssets/Apps/Avatar/Scenes/Avatar.unity\n\nAssets/Apps/Avatar/Scenes/Settings.unity\n");
                CollectionAssert.AreEqual(new[] { "Assets/Apps/Avatar/Scenes/Avatar.unity", "Assets/Apps/Avatar/Scenes/Settings.unity" },
                                          profile.Scenes(root));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }

    public class CliTests
    {
        [Test]
        public void TryParse_ReadsTheContract()
        {
            var args = new[] { "Unity", "-batchmode", "-executeMethod", "Companion.Build.CLI.Build", "-product", "Scan",
                               "-device", "pico4pro", "-out", "Builds/x", "-development" };
            Assert.IsTrue(CLI.TryParse(args, out var product, out var device, out var outDir, out bool development, out _));
            Assert.AreEqual(CompanionProduct.Scan, product);
            Assert.AreEqual(CompanionDevice.Pico4Pro, device);
            Assert.IsTrue(Path.IsPathRooted(outDir));
            Assert.IsTrue(development);
        }

        [TestCase("-product", "scan", "-device", "hololens", "-out", "x")]
        [TestCase("-product", "notes", "-device", "ios", "-out", "x")]
        [TestCase("-product", "scan", "-device", "ios")]
        public void TryParse_RejectsBadArguments(params string[] args)
        {
            Assert.IsFalse(CLI.TryParse(args, out _, out _, out _, out _, out var usage));
            StringAssert.Contains("Usage", usage);
        }
    }

    public class VendorPackageTests
    {
        const string Manifest = "{\n  \"dependencies\": {\n    \"com.unity.xr.openxr\": \"1.19.0\",\n    \"com.unity.modules.xr\": \"1.0.0\"\n  }\n}\n";

        [Test]
        public void AddThenRemove_GivesBackTheManifest()
        {
            var added = VendorPackages.AddDependency(Manifest, "com.unity.xr.picoxr", "https://example.org/pico.git#abc");
            Assert.IsTrue(VendorPackages.InManifest(added, "com.unity.xr.picoxr"));
            StringAssert.Contains("\"com.unity.xr.picoxr\": \"https://example.org/pico.git#abc\",", added);
            Assert.AreEqual(Manifest, VendorPackages.RemoveDependency(added, "com.unity.xr.picoxr"));
        }

        [Test]
        public void RemovingTheLastEntry_LeavesValidJson()
        {
            var removed = VendorPackages.RemoveDependency(Manifest, "com.unity.modules.xr");
            StringAssert.DoesNotContain(",\n  }", removed);
            StringAssert.Contains("\"com.unity.xr.openxr\": \"1.19.0\"\n  }", removed);
        }
    }

    public class PicoManifestTests
    {
        [Test]
        public void Patch_AddsTheImmersiveCategoryAndVrFlagOnce()
        {
            var path = Path.Combine(Path.GetTempPath(), "companion-manifest-" + System.Guid.NewGuid().ToString("N") + ".xml");
            File.WriteAllText(path,
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\">\n" +
                "  <application>\n" +
                "    <activity android:name=\"com.unity3d.player.UnityPlayerGameActivity\">\n" +
                "      <intent-filter>\n" +
                "        <action android:name=\"android.intent.action.MAIN\" />\n" +
                "        <category android:name=\"android.intent.category.LAUNCHER\" />\n" +
                "      </intent-filter>\n" +
                "    </activity>\n" +
                "  </application>\n" +
                "</manifest>\n");
            try
            {
                Assert.IsTrue(PicoManifestPatcher.Patch(path));
                var text = File.ReadAllText(path);
                StringAssert.Contains(PicoManifestPatcher.ImmersiveHmd, text);
                StringAssert.Contains("pvr.app.type", text);
                Assert.IsFalse(PicoManifestPatcher.Patch(path), "a second patch changes nothing");
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
