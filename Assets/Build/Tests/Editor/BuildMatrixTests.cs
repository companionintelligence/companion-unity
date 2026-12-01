using System.Collections.Generic;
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

        [Test]
        public void TheScanServer_ComesFromTheArgument_ElseTheEnvironment()
        {
            var args = new[] { "-product", "scan", "-scanServerUrl", " https://scan.example.test:5173 " };
            Assert.IsTrue(CLI.TryParseOverrides(args, _ => "https://other.example.test", false, out var overrides, out var error), error);
            Assert.AreEqual("https://scan.example.test:5173", overrides["ScanServer"], "the argument wins, trimmed");

            Assert.IsTrue(CLI.TryParseOverrides(new string[0], name => name == CLI.ScanServerUrlVariable ? "https://env.example.test" : null, false,
                                                out overrides, out error), error);
            Assert.AreEqual("https://env.example.test", overrides["ScanServer"]);

            Assert.IsTrue(CLI.TryParseOverrides(new string[0], _ => null, false, out overrides, out error));
            Assert.IsEmpty(overrides, "no address: the committed asset applies");
        }

        [TestCase("ftp://scan.example.test", false, "scheme")]
        [TestCase("scan.example.test:5173", false, "")]
        [TestCase("http://scan.example.test:8000", false, "plain http")]
        public void ABadAddress_StopsTheBuild(string url, bool development, string why)
        {
            Assert.IsFalse(CLI.TryParseOverrides(new[] { "-scanServerUrl", url }, _ => null, development, out _, out var error));
            StringAssert.Contains(CLI.ScanServerUrlArgument, error);
            StringAssert.Contains(why, error);
        }

        [Test]
        public void PlainHttp_IsForDevelopmentBuildsOnly()
        {
            Assert.IsTrue(CLI.TryParseOverrides(new[] { "-scanServerUrl", "http://scan.example.test:8000" }, _ => null, true, out var overrides, out _));
            Assert.AreEqual("http://scan.example.test:8000", overrides["ScanServer"]);
        }
    }

    public class BuildOverridesTests
    {
        [Test]
        public void TheWriter_PutsAFileTheAppCanRead_IntoTheGradleAssets()
        {
            var folder = Path.Combine(Path.GetTempPath(), "companion-assets-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                string file = BuildOverridesWriter.Write(folder, new Dictionary<string, string> { ["ScanServer"] = "https://scan.example.test:5173" });
                Assert.AreEqual(Companion.Core.Settings.BuildOverrides.FileName, Path.GetFileName(file));
                Assert.IsTrue(Companion.Core.Settings.BuildOverrides.TryParse(File.ReadAllText(file), out var addresses, out var error), error);
                Assert.AreEqual("https://scan.example.test:5173", addresses["ScanServer"]);

                // Unity keeps the Gradle project: the next build without addresses must not ship this one's.
                Assert.IsTrue(BuildOverridesWriter.RemoveStale(folder));
                Assert.IsFalse(File.Exists(file));
                Assert.IsFalse(BuildOverridesWriter.RemoveStale(folder), "nothing left to remove");
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [TestCase(true, true, "Succeeded")]
        [TestCase(true, false, "Failed")]
        [TestCase(false, false, "Succeeded")]
        [TestCase(false, true, "Failed")]
        public void TheRecord_FailsAnApkWhoseAddressesAreNotTheOnesItWasGiven(bool given, bool inApk, string result)
        {
            var path = Path.Combine(Path.GetTempPath(), "companion-apk-" + System.Guid.NewGuid().ToString("N") + ".apk");
            try
            {
                using (var stream = File.Create(path))
                using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
                {
                    zip.CreateEntry("classes.dex");
                    if (inApk) zip.CreateEntry("assets/" + Companion.Core.Settings.BuildOverrides.FileName);
                }
                var record = new CLI.BuildRecord(BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR), false)
                {
                    result = "Succeeded",
                };
                record.CheckOverrides(path, given);
                Assert.AreEqual(inApk, record.overridesInApk);
                // Given addresses but none in the APK: the build would fall back to the committed server. None given but
                // some in the APK: an earlier build's file would decide where frames go.
                Assert.AreEqual(result, record.result);
                Assert.AreEqual(result == "Failed" ? 1 : 0, record.errors.Length);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Test]
        public void TheDescription_LeavesTheHostOut()
        {
            Assert.AreEqual("https, port 5173", Companion.Core.Settings.BuildOverrides.DescribeWithoutHost("https://scan.example.test:5173"));
            Assert.AreEqual("https, port 443", Companion.Core.Settings.BuildOverrides.DescribeWithoutHost("https://scan.example.test"));
        }

        [Test]
        public void QuestBuildsOfTheAppsThatType_DeclareTheSystemKeyboard()
        {
            // Avatar's LLM and speech addresses are typed in Settings, Compass's position on its Position page.
            foreach (var product in new[] { CompanionProduct.Scan, CompanionProduct.Avatar, CompanionProduct.Compass })
            {
                Assert.IsTrue(QuestKeyboardManifestPatcher.Declares(BuildMatrix.Get(product, CompanionDevice.Quest3)), product + " on Quest 3");
                Assert.IsTrue(QuestKeyboardManifestPatcher.Declares(BuildMatrix.Get(product, CompanionDevice.Quest3, development: true)),
                              product + " on Quest 3, development");
            }
            // Other devices bring their own keyboard, or none: the Horizon OS feature means nothing there.
            Assert.IsFalse(QuestKeyboardManifestPatcher.Declares(BuildMatrix.Get(CompanionProduct.Avatar, CompanionDevice.AndroidPhone)));
            Assert.IsFalse(QuestKeyboardManifestPatcher.Declares(BuildMatrix.Get(CompanionProduct.Avatar, CompanionDevice.XrealAura)));
            Assert.IsFalse(QuestKeyboardManifestPatcher.Declares(null), "not a builder's build");
        }

        [Test]
        public void QuestScanBuilds_DeclareTheSystemKeyboardOnce()
        {
            var path = Path.Combine(Path.GetTempPath(), "companion-keyboard-manifest-" + System.Guid.NewGuid().ToString("N") + ".xml");
            File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\">\n  <application />\n</manifest>\n");
            try
            {
                Assert.IsTrue(QuestKeyboardManifestPatcher.Patch(path));
                string text = File.ReadAllText(path);
                StringAssert.Contains(QuestKeyboardManifestPatcher.OverlayKeyboard, text);
                StringAssert.Contains("android:required=\"false\"", text);
                Assert.IsFalse(QuestKeyboardManifestPatcher.Patch(path), "a second patch changes nothing");
            }
            finally
            {
                File.Delete(path);
            }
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

namespace Companion.Build.Tests
{
    public class XrOperatorTests
    {
        [Test]
        public void OnlyQuestDevelopmentBuildsGetTheMetaSdk()
        {
            var development = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR, development: true);
            Assert.AreEqual("com.meta.xr.sdk.core", development.Packages.Single().Name);
            Assert.AreEqual("209.0.0", development.Packages.Single().Source);

            var release = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            Assert.IsEmpty(release.Packages, "release Quest builds carry no Meta SDK, so no XR Operator");

            foreach (var device in new[] { CompanionDevice.XrealAura, CompanionDevice.AndroidPhone, CompanionDevice.IPhone, CompanionDevice.MacOS })
                Assert.IsEmpty(BuildMatrix.Create(CompanionProduct.Scan, device, XrRoute.KhronosOpenXR, development: true).Packages);
        }

        [Test]
        public void TheMetaSdkIsAVendorPackage_SoOtherBuildsRemoveIt()
        {
            CollectionAssert.Contains(BuildMatrix.AllVendorPackages().Select(p => p.Name).ToArray(), "com.meta.xr.sdk.core");
        }

        [Test]
        public void ApkContents_FindsTheOperatorLayer()
        {
            var path = Path.Combine(Path.GetTempPath(), "companion-apk-" + System.Guid.NewGuid().ToString("N") + ".apk");
            try
            {
                using (var stream = File.Create(path))
                using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
                {
                    zip.CreateEntry("assets/openxr/1/api_layers/implicit.d/XrApiLayer_METAX_operator.json");
                    zip.CreateEntry("classes.dex");
                }
                Assert.IsTrue(ApkContents.HasEntryContaining(path, CLI.XrOperatorLayerName));
                Assert.IsFalse(ApkContents.HasEntryContaining(path, "libpico"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void Aapt2_IsAnExeOnWindows()
        {
            // Without the .exe the record listed no permissions on a Windows build machine.
            Assert.AreEqual("aapt2.exe", ApkContents.Aapt2FileName(true));
            Assert.AreEqual("aapt2", ApkContents.Aapt2FileName(false));
        }

        [Test]
        public void QuestManifest_KeepsHandTracking_AfterTheMetaSdkRemovedIt()
        {
            var path = Path.Combine(Path.GetTempPath(), "companion-quest-hands-" + System.Guid.NewGuid().ToString("N") + ".xml");
            File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\">\n  <application />\n</manifest>\n");
            try
            {
                Assert.IsTrue(QuestHandTrackingManifestPatcher.Patch(path));
                string text = File.ReadAllText(path);
                StringAssert.Contains("com.oculus.permission.HAND_TRACKING", text);
                StringAssert.Contains("oculus.software.handtracking", text);
                StringAssert.Contains("android:required=\"false\"", text);
                Assert.IsFalse(QuestHandTrackingManifestPatcher.Patch(path), "a second patch changes nothing");
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void QuestManifestPatchers_RunAfterTheMetaSdksManifestStep()
        {
            // OVRGradleGeneration (Meta XR Core SDK, development builds) patches the manifest at callback order 99999.
            Assert.Greater(new QuestHandTrackingManifestPatcher().callbackOrder, 99999);
            Assert.Greater(new QuestKeyboardManifestPatcher().callbackOrder, 99999);
            Assert.Greater(new QuestOperatorManifestPatcher().callbackOrder, 99999);
        }

        [Test]
        public void QuestManifest_DeclaresTheExperimentalFeatureOnce()
        {
            var path = Path.Combine(Path.GetTempPath(), "companion-quest-manifest-" + System.Guid.NewGuid().ToString("N") + ".xml");
            File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\">\n  <application />\n</manifest>\n");
            try
            {
                Assert.IsTrue(QuestOperatorManifestPatcher.Patch(path));
                StringAssert.Contains("com.oculus.experimental.enabled", File.ReadAllText(path));
                StringAssert.Contains("android:required=\"false\"", File.ReadAllText(path));
                Assert.IsFalse(QuestOperatorManifestPatcher.Patch(path));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}

namespace Companion.Build.Tests
{
    public class ProductFeatureTests
    {
        [Test]
        public void ScanOnQuest_HasPlanesRaycastsAndCameraImages()
        {
            var scan = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            CollectionAssert.Contains(scan.Features, "com.unity.openxr.feature.arfoundation-meta-plane");
            CollectionAssert.Contains(scan.Features, "com.unity.openxr.feature.arfoundation-meta-raycast");
            var setting = scan.FeatureSettings.Single(s => s.FeatureId == BuildMatrix.MetaCameraFeature);
            Assert.AreEqual("cameraImageSupportEnabled", setting.Member);
            Assert.IsTrue(setting.Value);
            Assert.IsFalse(setting.IsEnum);
        }

        [Test]
        public void ScanOnQuest_ReadsAllOfSpaceSetup_AndTheHeadsetsState()
        {
            var scan = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            foreach (var id in new[]
                     {
                         "com.unity.openxr.feature.arfoundation-meta-bounding-boxes",
                         "com.unity.openxr.feature.arfoundation-meta-mesh",
                         "com.unity.openxr.feature.arfoundation-meta-occlusion",
                         "com.unity.openxr.feature.meta-display-utilities",
                         "com.unity.openxr.feature.extension.performance_settings",
                     })
            {
                CollectionAssert.Contains(scan.Features, id);
            }
            Assert.AreEqual(scan.Features.Count, scan.Features.Distinct().Count(), "each feature once");
            CollectionAssert.DoesNotContain(scan.Features, "com.unity.openxr.feature.arfoundation-meta-anchor", "no anchors: they add IMPORT_EXPORT_IOT_MAP_DATA");
        }

        [Test]
        public void ScanOnQuest_NamesSpaceSetupsPlaneProvider()
        {
            var scan = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            var provider = scan.FeatureSettings.Single(s => s.Member == "m_PlaneProviderType");
            Assert.AreEqual(BuildMatrix.MetaPlaneFeature, provider.FeatureId);
            Assert.IsTrue(provider.IsEnum);
            Assert.AreEqual("XrFbScene", provider.EnumValue);
            StringAssert.EndsWith("m_PlaneProviderType = XrFbScene", provider.ToString());
            Assert.AreEqual(3, scan.FeatureSettings.Count, "camera images, Space Setup's planes and hand removal");
        }

        [Test]
        public void ScanOnQuest_LeavesHandsOutOfTheEnvironmentDepth()
        {
            var scan = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            CollectionAssert.Contains(scan.Features, BuildMatrix.MetaOcclusionFeature);
            var removal = scan.FeatureSettings.Single(s => s.Member == "m_EnableHandRemoval");
            Assert.AreEqual(BuildMatrix.MetaOcclusionFeature, removal.FeatureId);
            Assert.IsTrue(removal.Value);
            Assert.IsFalse(removal.IsEnum);
        }

        [Test]
        public void TheEnumValue_IsNamedFromItsType_AndAWrongNameIsRefused()
        {
            Assert.AreEqual(UnityEngine.XR.OpenXR.Features.Meta.PlaneProviderType.XrFbScene,
                            XrConfigurator.EnumValue(typeof(UnityEngine.XR.OpenXR.Features.Meta.PlaneProviderType), "XrFbScene"));
            var e = Assert.Throws<System.InvalidOperationException>(() =>
                XrConfigurator.EnumValue(typeof(UnityEngine.XR.OpenXR.Features.Meta.PlaneProviderType), "Nope"));
            StringAssert.Contains("XrMetaSpatialEntityRoomMesh", e.Message, "the choices are named");
            Assert.Throws<System.ArgumentException>(() => FeatureSetting.Enum("x", "m", ""));
        }

        [Test]
        public void TheQuestsHands_AreXrHandsJointSubsystem_NotMicrosoftsProfile()
        {
            var quest = BuildMatrix.Create(CompanionProduct.Avatar, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            CollectionAssert.Contains(quest.Features, BuildMatrix.HandTrackingSubsystemFeature);
            CollectionAssert.DoesNotContain(quest.Features, BuildMatrix.MicrosoftHandInteractionFeature,
                                            "in OpenXR 1.19 that id is the Microsoft Hand Interaction profile");
            Assert.AreEqual(UnityEngine.XR.Hands.OpenXR.HandTracking.featureId2, BuildMatrix.HandTrackingSubsystemFeature);
        }

        [Test]
        public void ScanOnAura_HasPlanesAndRaycasts_NeverFaces()
        {
            var scan = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.XrealAura, XrRoute.KhronosOpenXR);
            CollectionAssert.Contains(scan.Features, "com.unity.openxr.feature.arfoundation-androidxr-plane");
            CollectionAssert.Contains(scan.Features, "com.unity.openxr.feature.arfoundation-androidxr-raycast");
            CollectionAssert.DoesNotContain(scan.Features, "com.unity.openxr.feature.arfoundation-androidxr-face");
        }

        [TestCase(CompanionProduct.Avatar)]
        [TestCase(CompanionProduct.Compass)]
        public void TheOtherApps_LeaveSceneAndCameraFeaturesOff(CompanionProduct product)
        {
            var quest = BuildMatrix.Create(product, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            CollectionAssert.DoesNotContain(quest.Features, "com.unity.openxr.feature.arfoundation-meta-plane");
            Assert.IsEmpty(quest.FeatureSettings);
            var aura = BuildMatrix.Create(product, CompanionDevice.XrealAura, XrRoute.KhronosOpenXR);
            CollectionAssert.DoesNotContain(aura.Features, "com.unity.openxr.feature.arfoundation-androidxr-plane");
        }

        [Test]
        public void QuestDevelopmentBuilds_UseMetasOwnOpenXrFeatureForTheLoader()
        {
            var development = BuildMatrix.Create(CompanionProduct.Avatar, CompanionDevice.Quest3, XrRoute.KhronosOpenXR, development: true);
            CollectionAssert.Contains(development.Features, BuildMatrix.MetaXrFeature);
            var release = BuildMatrix.Create(CompanionProduct.Avatar, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            CollectionAssert.DoesNotContain(release.Features, BuildMatrix.MetaXrFeature, "the feature only exists with the Meta SDK");
        }

        [Test]
        public void UsageTexts_ArePerProduct()
        {
            Assert.AreEqual("Companion Scan uses the camera to capture the room you scan and send it to your Scan server.",
                            UsageText.Camera(CompanionProduct.Scan));
            Assert.AreNotEqual(UsageText.Camera(CompanionProduct.Scan), UsageText.Camera(CompanionProduct.Compass));
            StringAssert.StartsWith("Companion Compass", UsageText.Location(CompanionProduct.Compass));
        }
    }
}

namespace Companion.Build.Tests
{
    public class ProductPermissionTests
    {
        [Test]
        public void ScanAndCompass_RemoveRecordAudio_TheAvatarKeepsIt()
        {
            CollectionAssert.AreEqual(new[] { "android.permission.RECORD_AUDIO" }, ProductPermissionPatcher.Removed(CompanionProduct.Scan));
            CollectionAssert.AreEqual(new[] { "android.permission.RECORD_AUDIO" }, ProductPermissionPatcher.Removed(CompanionProduct.Compass));
            Assert.IsEmpty(ProductPermissionPatcher.Removed(CompanionProduct.Avatar));
        }

        [Test]
        public void Patch_AddsAToolsRemoveEntryOnce()
        {
            var path = Path.Combine(Path.GetTempPath(), "companion-launcher-" + System.Guid.NewGuid().ToString("N") + ".xml");
            File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\">\n  <application />\n</manifest>\n");
            try
            {
                Assert.IsTrue(ProductPermissionPatcher.Patch(path, new[] { "android.permission.RECORD_AUDIO" }));
                var text = File.ReadAllText(path);
                StringAssert.Contains("xmlns:tools=\"http://schemas.android.com/tools\"", text);
                StringAssert.Contains("tools:node=\"remove\"", text);
                Assert.IsFalse(ProductPermissionPatcher.Patch(path, new[] { "android.permission.RECORD_AUDIO" }));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}

namespace Companion.Build.Tests
{
    public class KnownGapsTests
    {
        [Test]
        public void TheSceneLine_FollowsTheScenesUsed()
        {
            var profile = BuildMatrix.Create(CompanionProduct.Avatar, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            StringAssert.StartsWith("Minimal scene only", KnownGaps.For(profile).First());
            var own = KnownGaps.For(profile, false, new[] { "Assets/Apps/Avatar/Scenes/Avatar.unity" }).First();
            StringAssert.Contains("Assets/Apps/Avatar/build-scenes.txt", own);
            StringAssert.Contains("Avatar.unity", own);
        }
    }
}

namespace Companion.Build.Tests
{
    public class ProductAssemblyFilterTests
    {
        static readonly string[] Player = { "Library/Bee/Companion.Core.dll", "Library/Bee/uLipSync.Runtime.dll", "Library/Bee/Companion.AI.dll" };

        [Test]
        public void ScanAndCompass_LeaveULipSyncOut_WhenNothingUsesIt()
        {
            var kept = ProductAssemblyFilter.Filter(Player, CompanionProduct.Compass, _ => new string[0], out var removed, out var warnings);
            CollectionAssert.AreEqual(new[] { "uLipSync.Runtime" }, removed);
            Assert.IsFalse(kept.Any(a => a.Contains("uLipSync")));
            Assert.IsEmpty(warnings);
        }

        [Test]
        public void TheAvatarKeepsIt()
        {
            var kept = ProductAssemblyFilter.Filter(Player, CompanionProduct.Avatar, _ => new string[0], out var removed, out _);
            Assert.IsEmpty(removed);
            Assert.AreEqual(3, kept.Length);
        }

        [Test]
        public void AnAssemblyThatStillReferencesIt_KeepsIt_WithAWarning()
        {
            var kept = ProductAssemblyFilter.Filter(Player, CompanionProduct.Scan,
                name => name == "Companion.AI" ? new[] { "uLipSync.Runtime" } : new string[0], out var removed, out var warnings);
            Assert.IsEmpty(removed);
            Assert.AreEqual(3, kept.Length);
            StringAssert.Contains("Companion.AI references it", warnings.Single());
        }

        [Test]
        public void OnlyTheAvatarHasAMicrophoneText()
        {
            Assert.IsNotEmpty(UsageText.Microphone(CompanionProduct.Avatar));
            Assert.IsEmpty(UsageText.Microphone(CompanionProduct.Scan));
            Assert.IsEmpty(UsageText.Microphone(CompanionProduct.Compass));
        }
    }
}

namespace Companion.Build.Tests
{
    public class ProductPluginTests
    {
        const string GeoPlugin = "Packages/com.companionintelligence.geo/Plugins/iOS/CompanionGeoLocation.mm";

        static ProductPlugin Geo => ProductPlugins.ProductOnly.Single(p => p.Path == GeoPlugin);

        [Test]
        public void TheGeoPlugin_IsCompassOnly_OnIos()
        {
            Assert.AreEqual(CompanionProduct.Compass, Geo.Product);
            Assert.AreEqual(BuildTarget.iOS, Geo.Platform);
            CollectionAssert.AreEqual(new[] { "COMPANION_PRODUCT_COMPASS" }, Geo.Constraints);
            Assert.AreEqual("CompanionGeoLocation.mm", Geo.FileName);
        }

        [Test]
        public void EveryProductOnlyPlugin_CarriesItsProductsDefineConstraint()
        {
            CollectionAssert.IsEmpty(ProductPlugins.ImportProblems(), "the import settings in the plug-ins' .meta files");

            var importer = (PluginImporter)AssetImporter.GetAtPath(GeoPlugin);
            Assert.IsTrue(importer.isNativePlugin);
            Assert.IsTrue(importer.GetCompatibleWithPlatform(BuildTarget.iOS));
            CollectionAssert.AreEqual(new[] { "COMPANION_PRODUCT_COMPASS" }, importer.DefineConstraints);
        }

        [Test]
        public void OnlyCompassBuilds_MeetTheGeoPluginsConstraints()
        {
            var constraints = ((PluginImporter)AssetImporter.GetAtPath(GeoPlugin)).DefineConstraints;
            foreach (var profile in BuildMatrix.All())
            {
                Assert.AreEqual(profile.Product == CompanionProduct.Compass, ProductPlugins.Meets(profile.Defines, constraints),
                                profile.Id + " with " + string.Join(" ", profile.Defines));
            }
        }

        [Test]
        public void Meets_ReadsConstraintsAsUnityDoes()
        {
            var compassIos = new[] { "COMPANION_PRODUCT_COMPASS", "COMPANION_DEVICE_IOS" };
            Assert.IsTrue(ProductPlugins.Meets(compassIos, new string[0]), "no constraints");
            Assert.IsTrue(ProductPlugins.Meets(compassIos, new[] { "COMPANION_PRODUCT_COMPASS" }));
            Assert.IsFalse(ProductPlugins.Meets(new[] { "COMPANION_PRODUCT_SCAN", "COMPANION_DEVICE_IOS" }, new[] { "COMPANION_PRODUCT_COMPASS" }));
            Assert.IsTrue(ProductPlugins.Meets(compassIos, new[] { "UNITY_EDITOR || COMPANION_PRODUCT_COMPASS" }), "|| is or");
            Assert.IsFalse(ProductPlugins.Meets(compassIos, new[] { "COMPANION_PRODUCT_COMPASS", "COMPANION_DEVICE_AURA" }), "every constraint must hold");
            Assert.IsFalse(ProductPlugins.Meets(compassIos, new[] { "!COMPANION_DEVICE_IOS" }), "! is not");
            Assert.IsTrue(ProductPlugins.Meets(compassIos, new[] { "!COMPANION_DEVICE_AURA" }));
        }

        [Test]
        public void Problem_SaysWhatIsWrongWithTheImportSettings()
        {
            Assert.IsNull(ProductPlugins.Problem(Geo, true, true, true, new[] { "COMPANION_PRODUCT_COMPASS" }));
            StringAssert.Contains("other products' builds would get it", ProductPlugins.Problem(Geo, true, true, true, new string[0]));
            StringAssert.Contains("other products' builds would get it",
                                  ProductPlugins.Problem(Geo, true, true, true, new[] { "UNITY_EDITOR || COMPANION_PRODUCT_COMPASS" }));
            StringAssert.Contains("not enabled for iOS", ProductPlugins.Problem(Geo, true, true, false, new[] { "COMPANION_PRODUCT_COMPASS" }));
            StringAssert.Contains("not a plug-in", ProductPlugins.Problem(Geo, false, false, false, null));
        }

        const string WithGeo =
            "6C2251639E86A3BD78FFE210 /* CompanionGeoLocation.mm in Sources */ = {isa = PBXBuildFile; fileRef = 90E7A0BE0F8000EC471D5D5D /* CompanionGeoLocation.mm */; };";
        const string WithoutGeo =
            "5D7F19380E184069C583310F /* CoreMotion.framework in Frameworks */ = {isa = PBXBuildFile; fileRef = 8AD878CBF57B80A1B6B7961A /* CoreMotion.framework */; };";

        [TestCase(CompanionProduct.Scan)]
        [TestCase(CompanionProduct.Avatar)]
        public void TheXcodeProjectCheck_FailsAnotherProductThatCompilesTheGeoPlugin(CompanionProduct product)
        {
            StringAssert.Contains("names CompanionGeoLocation.mm", ProductPlugins.CheckXcodeProject(WithGeo, product).Single());
            CollectionAssert.AreEqual(new[] { "CompanionGeoLocation.mm" }, ProductPlugins.NamedIn(WithGeo));
            CollectionAssert.IsEmpty(ProductPlugins.CheckXcodeProject(WithoutGeo, product));
        }

        [Test]
        public void TheXcodeProjectCheck_FailsCompassWithoutItsPlugin()
        {
            CollectionAssert.IsEmpty(ProductPlugins.CheckXcodeProject(WithGeo, CompanionProduct.Compass));
            StringAssert.Contains("lacks its own plug-in", ProductPlugins.CheckXcodeProject(WithoutGeo, CompanionProduct.Compass).Single());
            CollectionAssert.IsEmpty(ProductPlugins.NamedIn(WithoutGeo));
        }

        [Test]
        public void OnlyCompassHasALocationText()
        {
            StringAssert.StartsWith("Companion Compass", UsageText.Location(CompanionProduct.Compass));
            Assert.IsEmpty(UsageText.Location(CompanionProduct.Scan));
            Assert.IsEmpty(UsageText.Location(CompanionProduct.Avatar));
        }
    }
}
