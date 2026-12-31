using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine.XR.OpenXR;

namespace Companion.Build.Tests
{
    public class BuildMatrixTests
    {
        [Test]
        public void OfflinePocketRequiresACompleteAvatarPackForThisPlatform()
        {
            var dir = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                void Install(string name)
                {
                    string path = Path.Combine(dir, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, "");
                }

                var avatar = BuildMatrix.Get(CompanionProduct.Avatar, CompanionDevice.Quest3);
                var scan = BuildMatrix.Get(CompanionProduct.Scan, CompanionDevice.Quest3);
                var mac = BuildMatrix.Get(CompanionProduct.Avatar, CompanionDevice.MacOS);
                CollectionAssert.AreEqual(avatar.Defines, CLI.PlayerDefines(avatar, dir));
                Assert.IsFalse(CLI.SkipPocketSplash(avatar, CLI.PlayerDefines(avatar, dir)));
                Install("Assets/StreamingAssets/Pocket/model.gguf");
                Assert.Throws<System.InvalidOperationException>(() => CLI.PlayerDefines(avatar, dir));
                Install("Assets/Apps/Avatar/Resources/PocketData/catalog.json");
                Install("Assets/Apps/Avatar/Plugins/Android/PocketDevice.aar");
                CollectionAssert.Contains(CLI.PlayerDefines(avatar, dir), "COMPANION_POCKET_DEVICE");
                Assert.IsTrue(CLI.SkipPocketSplash(avatar, CLI.PlayerDefines(avatar, dir)));
                Assert.IsFalse(CLI.SkipPocketSplash(scan, CLI.PlayerDefines(avatar, dir)));
                Assert.IsFalse(CLI.SkipPocketSplash(mac, CLI.PlayerDefines(avatar, dir)));
                CollectionAssert.DoesNotContain(CLI.PlayerDefines(avatar, dir), "COMPANION_POCKET_EARS");
                Install("Assets/Apps/Avatar/Resources/PocketData/offline-ear.txt");
                CollectionAssert.Contains(CLI.PlayerDefines(avatar, dir), "COMPANION_POCKET_EARS");
                Assert.Throws<System.InvalidOperationException>(() => CLI.PlayerDefines(scan, dir));
                Assert.Throws<System.InvalidOperationException>(() => CLI.PlayerDefines(mac, dir));
                Install("Assets/Apps/Avatar/Plugins/iOS/PocketVoice.mm");
                Assert.Throws<System.InvalidOperationException>(() => CLI.PlayerDefines(avatar, dir));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Test]
        public void PortalQrReaderDoesNotLeakWhenGradleProjectIsReused()
        {
            var dir = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string gradle = Path.Combine(dir, "build.gradle");
                string keep = Path.Combine(dir, "proguard-unity.txt");
                File.WriteAllText(gradle, "// project");
                File.WriteAllText(keep, "# rules");
                string plugin = Path.Combine(dir, "src/main/java/com/companionintelligence/pairing/PortalQrCamera.java");
                PortalQrReader.Install(dir, true);
                var first = File.ReadAllText(gradle);
                StringAssert.Contains("com.google.zxing:core:3.5.3", first);
                PortalQrReader.Install(dir, true);
                Assert.IsTrue(File.Exists(plugin));
                Assert.AreEqual(first, File.ReadAllText(gradle));
                StringAssert.Contains("PortalQrCamera", File.ReadAllText(keep));
                PortalQrReader.Install(dir, false);
                Assert.IsFalse(File.Exists(plugin));
                Assert.AreEqual("// project", File.ReadAllText(gradle));
                StringAssert.DoesNotContain("PortalQrCamera", File.ReadAllText(keep));
            }
            finally { Directory.Delete(dir, true); }
        }

        [TestCase("", false)]
        [TestCase("meta-data: name='pvr.app.id' value='777'", false)]
        [TestCase("meta-data: name='pvr.sdk.version' value=''", false)]
        [TestCase("meta-data: name='pxr.sdk.version_code' value='0'", false)]
        [TestCase("meta-data: name='pvr.sdk.version' value='XR Platform_3.4.0'", true)]
        [TestCase("meta-data: name='pxr.sdk.version_code' value='5150'", true)]
        public void PicoStore_RequiresAnSdkVersionFromTheIntegrationBuild(string sdkLine, bool valid)
        {
            var app = BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.Pico4Pro, XrRoute.PicoIntegration);
            var generic = BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.Pico4Pro, XrRoute.KhronosOpenXR);
            var manifest = ApkManifest.ParseBadging("package: name='" + app.ApplicationId + "'\nminSdkVersion:'29'\n" +
                                                  "meta-data: name='pvr.app.type' value='vr'\n" + sdkLine);
            Assert.AreEqual(valid, ManifestExpectations.For(app).Check(manifest).Count == 0);
            Assert.IsEmpty(ManifestExpectations.For(generic).Check(manifest));
        }

        [Test]
        public void PicoIntegration_UsesClassicActivityAndAdvancesOnlyTheCompassStoreCode()
        {
            foreach (var product in new[] { CompanionProduct.Compass, CompanionProduct.Scan, CompanionProduct.Avatar })
            {
                var pico = BuildMatrix.Create(product, CompanionDevice.Pico4Pro, XrRoute.PicoIntegration);
                Assert.AreEqual(product == CompanionProduct.Compass ? AndroidApplicationEntry.Activity : AndroidApplicationEntry.GameActivity,
                    PlayerConfigurator.AndroidEntry(pico));
                Assert.AreEqual(product == CompanionProduct.Compass ? 3 : 2, PlayerConfigurator.AndroidVersionCode(pico, 2));
                Assert.AreEqual(12, PlayerConfigurator.AndroidVersionCode(pico, 12));
            }
        }

        [TestCase(CompanionDevice.Pico4Pro, AndroidApplicationEntry.GameActivity)]
        [TestCase(CompanionDevice.Quest3, AndroidApplicationEntry.GameActivity)]
        [TestCase(CompanionDevice.XrealAura, AndroidApplicationEntry.GameActivity)]
        [TestCase(CompanionDevice.SteamFrame, AndroidApplicationEntry.GameActivity)]
        [TestCase(CompanionDevice.AndroidPhone, AndroidApplicationEntry.Activity)]
        public void OtherCompassAndroidProfiles_PreserveEntryAndVersion(CompanionDevice device, AndroidApplicationEntry expected)
        {
            var profile = BuildMatrix.Create(CompanionProduct.Compass, device, XrRoute.KhronosOpenXR);
            Assert.AreEqual(expected, PlayerConfigurator.AndroidEntry(profile));
            Assert.AreEqual(2, PlayerConfigurator.AndroidVersionCode(profile, 2));
        }

        [TestCase(CompanionProduct.Compass, CompanionDevice.Quest3, AndroidPreferredInstallLocation.Auto)]
        [TestCase(CompanionProduct.Compass, CompanionDevice.Pico4Pro, AndroidPreferredInstallLocation.PreferExternal)]
        [TestCase(CompanionProduct.Compass, CompanionDevice.SteamFrame, AndroidPreferredInstallLocation.PreferExternal)]
        [TestCase(CompanionProduct.Compass, CompanionDevice.XrealAura, AndroidPreferredInstallLocation.PreferExternal)]
        [TestCase(CompanionProduct.Compass, CompanionDevice.AndroidPhone, AndroidPreferredInstallLocation.PreferExternal)]
        [TestCase(CompanionProduct.Avatar, CompanionDevice.Quest3, AndroidPreferredInstallLocation.Auto)]
        [TestCase(CompanionProduct.Scan, CompanionDevice.Quest3, AndroidPreferredInstallLocation.Auto)]
        public void OnlyQuestBuilds_OverridePreferredInstallLocation(
            CompanionProduct product, CompanionDevice device, AndroidPreferredInstallLocation expected)
        {
            var profile = BuildMatrix.Get(product, device);
            Assert.AreEqual(expected, PlayerConfigurator.InstallLocation(profile, AndroidPreferredInstallLocation.PreferExternal));
            Assert.AreEqual(AndroidPreferredInstallLocation.Auto, PlayerConfigurator.InstallLocation(profile, AndroidPreferredInstallLocation.Auto));
        }

        [Test]
        public void ThereAreTwentyOneProfiles_OnePerProductAndDevice()
        {
            var all = BuildMatrix.All().ToList();
            Assert.AreEqual(21, all.Count);
            Assert.AreEqual(21, all.Select(p => p.Id).Distinct().Count());
            Assert.AreEqual(21, all.Select(p => p.ArtifactName).Distinct().Count());
        }

        [Test]
        public void ScanAndAvatarBuilds_ShowScanUnity_ScanSessions_AndAvatarUnity_EachWithItsIcon()
        {
            foreach (var profile in BuildMatrix.All().Where(p => p.Product == CompanionProduct.Scan))
            {
                bool viewer = profile.Device == CompanionDevice.MacOS;
                Assert.AreEqual(viewer ? "Scan Sessions" : "Scan Unity", profile.ProductName, profile.Id);
                Assert.AreEqual("Assets/Build/Icons/" + (viewer ? "scan-sessions" : "scan") + ".png", profile.IconPath, profile.Id);
                FileAssert.Exists(profile.IconPath);
            }
            foreach (var profile in BuildMatrix.All().Where(p => p.Product == CompanionProduct.Avatar))
            {
                Assert.AreEqual("Avatar Unity", profile.ProductName, profile.Id);
                Assert.AreEqual("Assets/Build/Icons/avatar.png", profile.IconPath, profile.Id);
                FileAssert.Exists(profile.IconPath);
            }
        }

        [Test]
        public void CompassBuilds_ShowCompassUnity_OnEveryDevice_WithItsIcon()
        {
            var compass = BuildMatrix.All().Where(p => p.Product == CompanionProduct.Compass).ToList();
            Assert.IsNotEmpty(compass);
            foreach (var profile in compass)
            {
                Assert.AreEqual("Compass Unity", profile.ProductName, profile.Id);
                Assert.AreEqual("Assets/Build/Icons/compass.png", profile.IconPath, profile.Id);
                FileAssert.Exists(profile.IconPath);
            }
        }

        [Test]
        public void ScanAvatarAndCompassIcons_AreArt_ThatProjectSetUpNeverReplaces()
        {
            Assert.IsTrue(IconMaker.HasArt(CompanionProduct.Scan));
            Assert.IsTrue(IconMaker.HasArt(CompanionProduct.Avatar));
            Assert.IsTrue(IconMaker.HasArt(CompanionProduct.Compass));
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
        [TestCase(CompanionDevice.SteamFrame, BuildTarget.Android, XrRoute.KhronosOpenXR, BuildMatrix.OpenXRLoader)]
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
        public void SteamFrame_UsesKhronosOpenXR_WithValveUtilitiesOnlyForCompass()
        {
            // Valve's Unity guide: Unity's OpenXR plugin on Android, with every Meta XR feature off.
            foreach (var product in new[] { CompanionProduct.Scan, CompanionProduct.Avatar, CompanionProduct.Compass })
            {
                var profile = BuildMatrix.Get(product, CompanionDevice.SteamFrame, development: true);
                Assert.AreEqual(XrRoute.KhronosOpenXR, profile.Route, profile.Id);
                Assert.AreEqual(BuildTarget.Android, profile.Target, profile.Id);
                CollectionAssert.AreEqual(new[] { BuildMatrix.OpenXRLoader }, profile.Loaders, profile.Id);
                Assert.IsEmpty(profile.FeatureSets, "no Meta or Android XR feature group");
                if (product == CompanionProduct.Compass)
                {
                    Assert.AreEqual("com.valvesoftware.openxr.utils", profile.Packages.Single().Name);
                    CollectionAssert.Contains(profile.Features, "com.valvesoftware.openxr.utils.frame_controller");
                    CollectionAssert.Contains(profile.Features, "com.valvesoftware.openxr.utils.validation");
                }
                else Assert.IsEmpty(profile.Packages, profile.Id);
                CollectionAssert.Contains(profile.Features, "com.unity.openxr.feature.input.oculustouch", profile.Id);
                CollectionAssert.DoesNotContain(profile.Features, "com.unity.openxr.feature.metaquest", profile.Id);
                CollectionAssert.DoesNotContain(profile.Features, BuildMatrix.MicrosoftHandInteractionFeature, profile.Id);
                Assert.IsEmpty(profile.FeatureSettings, profile.Id);
            }
        }

        [Test]
        public void SteamFrame_NamesItsApkAndDefines()
        {
            var profile = BuildMatrix.Get(CompanionProduct.Scan, CompanionDevice.SteamFrame);
            Assert.AreEqual("steamframe", profile.DeviceId);
            Assert.AreEqual("com.companionintelligence.scan.unity", profile.ApplicationId);
            Assert.AreEqual("companion-scan-steamframe.apk", profile.ArtifactName);
            CollectionAssert.AreEqual(new[] { "COMPANION_PRODUCT_SCAN", "COMPANION_DEVICE_STEAMFRAME" }, profile.Defines);
        }

        [Test]
        public void MetaXrSimulator_UsesStandaloneOpenXRAndQuestInputProfiles()
        {
            var profile = BuildMatrix.MetaXrSimulator(CompanionProduct.Avatar);
            Assert.AreEqual(BuildTarget.StandaloneOSX, profile.Target);
            Assert.AreEqual(XrRoute.KhronosOpenXR, profile.Route);
            CollectionAssert.AreEqual(new[] { BuildMatrix.OpenXRLoader }, profile.Loaders);
            CollectionAssert.Contains(profile.Features, "com.unity.openxr.feature.input.oculustouch");
            StringAssert.Contains("simulation only", profile.Notes.ToLowerInvariant());
        }

        [Test]
        public void OpenXR_IsMultiPassForTheEditorSimulator_AndSinglePassInstancedOnDevices()
        {
            // Single pass instanced draws no panels in the Meta XR Simulator on macOS (see XrConfigurator.RenderModeFor).
            Assert.AreEqual(OpenXRSettings.RenderMode.MultiPass, XrConfigurator.RenderModeFor(BuildTargetGroup.Standalone));
            Assert.AreEqual(OpenXRSettings.RenderMode.SinglePassInstanced, XrConfigurator.RenderModeFor(BuildTargetGroup.Android));
            // The committed settings too: tools/launch-xrsim-editor.sh opens the editor without configuring it first.
            Assert.AreEqual(OpenXRSettings.RenderMode.MultiPass,
                OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Standalone).renderMode);
            Assert.AreEqual(OpenXRSettings.RenderMode.SinglePassInstanced,
                OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android).renderMode);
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

        [Test]
        public void TryParse_AcceptsSteamFrame_AndListsItInTheUsage()
        {
            var args = new[] { "-product", "scan", "-device", "steamframe", "-out", "Builds/x" };
            Assert.IsTrue(CLI.TryParse(args, out var product, out var device, out _, out _, out _));
            Assert.AreEqual(CompanionProduct.Scan, product);
            Assert.AreEqual(CompanionDevice.SteamFrame, device);

            Assert.IsFalse(CLI.TryParse(new[] { "-product", "scan", "-device", "hololens", "-out", "x" }, out _, out _, out _, out _, out var usage));
            StringAssert.Contains("steamframe", usage);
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
        static readonly Dictionary<string, string> Given = new Dictionary<string, string> { ["ScanServer"] = "https://scan.example.test:5173" };

        [TestCase(BuildTarget.Android, "src/main/assets")]
        [TestCase(BuildTarget.iOS, "Data/Raw")]
        [TestCase(BuildTarget.StandaloneOSX, "Contents/Resources/Data/StreamingAssets")]
        public void TheFile_GoesWhereEachTargetsPlayerReadsItsStreamingAssets(BuildTarget target, string folder)
        {
            // Android: in the Gradle project's unityLibrary module, which the APK carries as assets/. iOS: in the Xcode
            // project, whose Data folder Xcode copies into the app (streamingAssetsPath is <app>/Data/Raw). macOS: in the app.
            Assert.AreEqual(folder.Replace('/', Path.DirectorySeparatorChar), BuildOverridesWriter.StreamingAssetsFolder(target));
        }

        [Test]
        public void OtherTargets_GetNoFile()
        {
            Assert.IsNull(BuildOverridesWriter.StreamingAssetsFolder(BuildTarget.StandaloneWindows64));
            Assert.IsNull(BuildOverridesWriter.StreamingAssetsFolder(BuildTarget.WebGL));
        }

        [Test]
        public void TheWriter_IsTheGradleHookAndThePostBuildStep()
        {
            // Unity calls only the callbacks a class declares. The other tests call the writer's steps themselves, so they
            // would pass without them, while every build shipped no file (review of #44, 2026-12-02).
            Assert.IsTrue(typeof(UnityEditor.Android.IPostGenerateGradleAndroidProject).IsAssignableFrom(typeof(BuildOverridesWriter)),
                          "Android: the Gradle project's assets");
            Assert.IsTrue(typeof(UnityEditor.Build.IPostprocessBuildWithReport).IsAssignableFrom(typeof(BuildOverridesWriter)),
                          "iOS and macOS: the player Unity wrote");
        }

        [Test]
        public void TheWriter_PutsAFileTheAppCanRead_AndABuildWithoutAddressesTakesItOut()
        {
            var folder = TempPath("companion-assets-");
            try
            {
                Assert.IsTrue(BuildOverridesWriter.Apply(folder, Given));
                string file = Path.Combine(folder, Companion.Core.Settings.BuildOverrides.FileName);
                Assert.IsTrue(Companion.Core.Settings.BuildOverrides.TryParse(File.ReadAllText(file), out var addresses, out var error), error);
                Assert.AreEqual("https://scan.example.test:5173", addresses["ScanServer"]);

                // Unity keeps the Gradle project: the next build without addresses must not ship this one's.
                Assert.IsTrue(BuildOverridesWriter.Apply(folder, new Dictionary<string, string>()));
                Assert.IsFalse(File.Exists(file));
                Assert.IsFalse(BuildOverridesWriter.Apply(folder, null), "nothing left to remove");
            }
            finally
            {
                Delete(folder);
            }
        }

        [Test]
        public void AnIosBuild_PutsTheFileIntoTheXcodeProject_AndItsRecordSaysSo()
        {
            var xcode = TempPath("companion-scan-ios-");
            try
            {
                Directory.CreateDirectory(Path.Combine(xcode, "Data"));
                Assert.IsTrue(BuildOverridesWriter.WriteIntoPlayer(BuildTarget.iOS, xcode, Given));
                // On 2026-12-02 an iOS Scan build made with -scanServerUrl carried the file here, as
                // Data/Raw/companion-build.json in its Xcode project and in the app Xcode built, and its record said
                // overridesInPackage true. That app was installed on an iPhone but not opened, so no device has read
                // the file yet.
                string file = Path.Combine(xcode, "Data", "Raw", Companion.Core.Settings.BuildOverrides.FileName);
                Assert.AreEqual("{\"version\":\"1\",\"ScanServer\":\"https://scan.example.test:5173\"}", File.ReadAllText(file));

                var record = Record(BuildTarget.iOS);
                record.CheckOverrides(BuildTarget.iOS, xcode, Given);
                Assert.IsTrue(record.overridesInPackage);
                Assert.AreEqual("Succeeded", record.result);
                CollectionAssert.IsEmpty(record.errors);
            }
            finally
            {
                Delete(xcode);
            }
        }

        [Test]
        public void AMacBuild_PutsTheFileIntoTheApp_AndSaysWhetherTheAppChanged()
        {
            var app = TempPath("companion-scan-macos-") + ".app";
            var untouched = TempPath("companion-scan-macos-") + ".app";
            try
            {
                Directory.CreateDirectory(Path.Combine(app, "Contents", "Resources", "Data"));
                Assert.IsTrue(BuildOverridesWriter.WriteIntoPlayer(BuildTarget.StandaloneOSX, app, Given));
                Assert.IsTrue(File.Exists(Path.Combine(app, "Contents", "Resources", "Data", "StreamingAssets",
                                                       Companion.Core.Settings.BuildOverrides.FileName)));

                // A build given no addresses leaves its app as Unity wrote it.
                Directory.CreateDirectory(Path.Combine(untouched, "Contents", "Resources", "Data"));
                Assert.IsFalse(BuildOverridesWriter.WriteIntoPlayer(BuildTarget.StandaloneOSX, untouched, null));
            }
            finally
            {
                Delete(app);
                Delete(untouched);
            }
        }

        [Test]
        public void ThePostBuildStep_LeavesAndroidToTheGradleHook_AndNeedsAPlayerToWriteInto()
        {
            var folder = TempPath("companion-output-");
            try
            {
                Directory.CreateDirectory(folder);
                // An APK is one file; its addresses went into the Gradle project before Gradle packed it.
                Assert.IsFalse(BuildOverridesWriter.WriteIntoPlayer(BuildTarget.Android, folder, Given));
                CollectionAssert.IsEmpty(Directory.GetFileSystemEntries(folder));
                // No Xcode project: nothing is written, and the record fails a build that left nothing.
                string missing = Path.Combine(folder, "companion-scan-ios");
                Assert.IsFalse(BuildOverridesWriter.WriteIntoPlayer(BuildTarget.iOS, missing, Given));
                Assert.IsFalse(Directory.Exists(missing));
            }
            finally
            {
                Delete(folder);
            }
        }

        [Test]
        public void ThePostBuildStep_SignsAgainOnlyAMacAppItChanged()
        {
            var output = TempPath("companion-output-");
            var signed = new List<string>();
            try
            {
                // Unity signed the app before the post-build step, so a file going in breaks the seal: signed again, once.
                string app = Path.Combine(output, "given.app");
                Directory.CreateDirectory(Path.Combine(app, "Contents", "Resources", "Data"));
                Assert.IsTrue(BuildOverridesWriter.AfterPlayerBuild(BuildTarget.StandaloneOSX, app, Given, signed.Add));
                CollectionAssert.AreEqual(new[] { app }, signed);

                // Taking out an earlier build's file breaks the seal too.
                string stale = Path.Combine(output, "stale.app");
                BuildOverridesWriter.Write(Path.Combine(stale, "Contents", "Resources", "Data", "StreamingAssets"), Given);
                signed.Clear();
                Assert.IsTrue(BuildOverridesWriter.AfterPlayerBuild(BuildTarget.StandaloneOSX, stale, null, signed.Add));
                CollectionAssert.AreEqual(new[] { stale }, signed);

                // An app the step left alone keeps Unity's signature.
                string untouched = Path.Combine(output, "untouched.app");
                Directory.CreateDirectory(Path.Combine(untouched, "Contents", "Resources", "Data"));
                signed.Clear();
                Assert.IsFalse(BuildOverridesWriter.AfterPlayerBuild(BuildTarget.StandaloneOSX, untouched, null, signed.Add));

                // Xcode signs the app it builds from the Xcode project; the APK's file went in before Gradle packed it.
                string xcode = Path.Combine(output, "companion-scan-ios");
                Directory.CreateDirectory(Path.Combine(xcode, "Data"));
                Assert.IsTrue(BuildOverridesWriter.AfterPlayerBuild(BuildTarget.iOS, xcode, Given, signed.Add));
                Assert.IsFalse(BuildOverridesWriter.AfterPlayerBuild(BuildTarget.Android, output, Given, signed.Add));
                CollectionAssert.IsEmpty(signed);
            }
            finally
            {
                Delete(output);
            }
        }

        [Test]
        public void AnAppThatCannotBeSignedAgain_FailsTheBuild()
        {
            // Unity only logs an exception from a post-build callback and reports the build as succeeded, so the step's
            // problem has to reach the record: a downloaded copy of the app would open as damaged.
            string app = Package(BuildTarget.StandaloneOSX, Given);
            BuildContext.PostBuildProblems.Clear();
            try
            {
                var signed = new List<string>();
                BuildOverridesWriter.SignAgain(app, signed.Add);
                CollectionAssert.AreEqual(new[] { app }, signed);
                CollectionAssert.IsEmpty(BuildContext.PostBuildProblems, "signed again");

                UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("Could not sign .* again"));
                BuildOverridesWriter.SignAgain(app, _ => throw new System.InvalidOperationException("the signer failed"));
                var record = Record(BuildTarget.StandaloneOSX);
                record.CheckPackage(Profile(BuildTarget.StandaloneOSX), BuildResult.Succeeded, app, Given, BuildContext.PostBuildProblems);
                Assert.IsTrue(record.overridesInPackage, "the file went in before the signing");
                Assert.AreEqual("Failed", record.result);
                StringAssert.Contains("the signer failed", record.errors.Single());

                // The build report may already carry the line the step logged: the record lists the problem once.
                var reported = Record(BuildTarget.StandaloneOSX);
                reported.errors = new[] { "[Companion.Build] " + BuildContext.PostBuildProblems.Single() };
                reported.CheckPackage(Profile(BuildTarget.StandaloneOSX), BuildResult.Succeeded, app, Given, BuildContext.PostBuildProblems);
                Assert.AreEqual("Failed", reported.result);
                Assert.AreEqual(1, reported.errors.Length);

                var signedRecord = Record(BuildTarget.StandaloneOSX);
                signedRecord.CheckPackage(Profile(BuildTarget.StandaloneOSX), BuildResult.Succeeded, app, Given, new string[0]);
                Assert.AreEqual("Succeeded", signedRecord.result);
            }
            finally
            {
                BuildContext.PostBuildProblems.Clear();
                Delete(app);
            }
        }

        [TestCase(BuildTarget.iOS)]
        [TestCase(BuildTarget.StandaloneOSX)]
        public void AFailedBuild_IsNotCheckedForAddresses(BuildTarget target)
        {
            // A failed build can leave a partial Xcode project or app. Unity ran no post-build step for it, so the file is
            // not there, and saying so would point away from the build's own errors.
            string partial = Package(target, null);
            try
            {
                var record = Record(target);
                record.result = "Failed";
                record.errors = new[] { "The player build failed." };
                record.CheckPackage(Profile(target), BuildResult.Failed, partial, Given, new string[0]);
                CollectionAssert.AreEqual(new[] { "The player build failed." }, record.errors);
                Assert.IsFalse(record.overridesInPackage);
            }
            finally
            {
                Delete(partial);
            }
        }

        [Test]
        public void AnAndroidBuild_IsCheckedOnlyAsAnApk()
        {
            // With Export Project ticked in the editor's build settings, which the builder does not set, an Android build is
            // a Gradle project folder. Reading that as an APK threw; it is left unchecked, as the builder always did.
            string apk = Package(BuildTarget.Android, Given);
            string exported = TempPath("companion-scan-quest3-");
            Directory.CreateDirectory(exported);
            try
            {
                var record = Record(BuildTarget.Android);
                record.CheckPackage(Profile(BuildTarget.Android), BuildResult.Succeeded, apk, Given, new string[0]);
                Assert.IsTrue(record.overridesInPackage);
                Assert.AreEqual("Succeeded", record.result);

                var project = Record(BuildTarget.Android);
                Assert.DoesNotThrow(() => project.CheckPackage(Profile(BuildTarget.Android), BuildResult.Succeeded, exported, Given, new string[0]));
                Assert.IsFalse(project.overridesInPackage);
                Assert.AreEqual("Succeeded", project.result);
            }
            finally
            {
                Delete(apk);
                Delete(exported);
            }
        }

        [Test]
        public void AFailedAddressCheck_StillRecordsTheXcodeProjectsPlugins()
        {
            // The plug-in check runs only while nothing has failed the build, so it comes before the address check.
            var compass = Profile(BuildTarget.iOS, CompanionProduct.Compass);
            string xcode = Package(BuildTarget.iOS, null);
            try
            {
                string pbxproj = Path.Combine(xcode, "Unity-iPhone.xcodeproj", "project.pbxproj");
                Directory.CreateDirectory(Path.GetDirectoryName(pbxproj));
                File.WriteAllText(pbxproj, "90E7A0BE0F8000EC471D5D5D /* CompanionGeoLocation.mm in Sources */\n" +
                                           "2F0C6B1E8D4A4F7B9E3A5C17 /* CompanionKeychain.mm in Sources */");
                var record = Record(compass);
                record.CheckPackage(compass, BuildResult.Succeeded, xcode, Given, new string[0]);
                CollectionAssert.AreEqual(new[] { "CompanionGeoLocation.mm" }, record.productPlugins);
                CollectionAssert.AreEqual(new[] { "Companion.Core.CoreRuntime.Install" }, record.startUp, "and its start-up methods");
                Assert.AreEqual("Failed", record.result);
                StringAssert.Contains("has no", record.errors.Single());
            }
            finally
            {
                Delete(xcode);
            }
        }

        [TestCase(BuildTarget.Android, true, true, "Succeeded")]
        [TestCase(BuildTarget.Android, true, false, "Failed")]
        [TestCase(BuildTarget.Android, false, false, "Succeeded")]
        [TestCase(BuildTarget.Android, false, true, "Failed")]
        [TestCase(BuildTarget.iOS, true, true, "Succeeded")]
        [TestCase(BuildTarget.iOS, true, false, "Failed")]
        [TestCase(BuildTarget.iOS, false, false, "Succeeded")]
        [TestCase(BuildTarget.iOS, false, true, "Failed")]
        [TestCase(BuildTarget.StandaloneOSX, true, true, "Succeeded")]
        [TestCase(BuildTarget.StandaloneOSX, true, false, "Failed")]
        [TestCase(BuildTarget.StandaloneOSX, false, false, "Succeeded")]
        [TestCase(BuildTarget.StandaloneOSX, false, true, "Failed")]
        public void TheRecord_FailsAPackageWhoseAddressesAreNotTheOnesItWasGiven(BuildTarget target, bool given, bool inPackage, string result)
        {
            string artifact = Package(target, inPackage ? Given : null);
            try
            {
                var record = Record(target);
                record.CheckOverrides(target, artifact, given ? Given : new Dictionary<string, string>());
                Assert.AreEqual(inPackage, record.overridesInPackage);
                // Given addresses but none in the package: the build would fall back to the committed server, as iPhone
                // builds did until 2026-12-02. None given but some in the package: an earlier build's file would decide where
                // frames go.
                Assert.AreEqual(result, record.result);
                Assert.AreEqual(result == "Failed" ? 1 : 0, record.errors.Length);
            }
            finally
            {
                Delete(artifact);
            }
        }

        [TestCase(BuildTarget.Android)]
        [TestCase(BuildTarget.iOS)]
        [TestCase(BuildTarget.StandaloneOSX)]
        public void TheRecord_FailsAPackageThatHoldsOtherAddresses(BuildTarget target)
        {
            // An earlier build's file, or one a step did not replace, would send frames to that build's server.
            string artifact = Package(target, new Dictionary<string, string> { ["ScanServer"] = "https://earlier.example.test:5173" });
            try
            {
                var record = Record(target);
                record.CheckOverrides(target, artifact, Given);
                Assert.IsTrue(record.overridesInPackage);
                Assert.AreEqual("Failed", record.result);
                StringAssert.Contains("other addresses", record.errors.Single());
            }
            finally
            {
                Delete(artifact);
            }
        }

        [Test]
        public void ATargetTheBuilderWritesNoFileFor_FailsOnlyWhenGivenAddresses()
        {
            var record = Record(BuildTarget.StandaloneOSX);
            record.CheckOverrides(BuildTarget.StandaloneWindows64, Path.GetTempPath(), new Dictionary<string, string>());
            Assert.AreEqual("Succeeded", record.result);

            record.CheckOverrides(BuildTarget.StandaloneWindows64, Path.GetTempPath(), Given);
            Assert.IsFalse(record.overridesInPackage);
            Assert.AreEqual("Failed", record.result);
            StringAssert.Contains("writes none", record.errors.Single());
        }

        static BuildProfile Profile(BuildTarget target, CompanionProduct product = CompanionProduct.Scan)
        {
            var device = target == BuildTarget.iOS ? CompanionDevice.IPhone
                : target == BuildTarget.StandaloneOSX ? CompanionDevice.MacOS
                : CompanionDevice.Quest3;
            return BuildMatrix.Create(product, device, XrRoute.KhronosOpenXR);
        }

        static CLI.BuildRecord Record(BuildTarget target) => Record(Profile(target));

        static CLI.BuildRecord Record(BuildProfile profile) => new CLI.BuildRecord(profile, false) { result = "Succeeded" };

        /// <summary>
        /// A stand-in for what a build leaves at its artifact path, holding the file with <paramref name="addresses"/> (no
        /// file for null): an APK (a zip), an Xcode project or a macOS app. The places are spelled out here rather than
        /// taken from <see cref="BuildOverridesWriter.StreamingAssetsFolder"/>, so the check is held to where each player reads.
        /// </summary>
        static string Package(BuildTarget target, Dictionary<string, string> addresses)
        {
            string name = Companion.Core.Settings.BuildOverrides.FileName;
            string text = addresses == null ? null : Companion.Core.Settings.BuildOverrides.ToJson(addresses);
            if (target == BuildTarget.Android)
            {
                string apk = TempPath("companion-apk-") + ".apk";
                using (var stream = File.Create(apk))
                using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
                {
                    zip.CreateEntry("classes.dex");
                    if (text != null)
                    {
                        using (var writer = new StreamWriter(zip.CreateEntry("assets/" + name).Open()))
                            writer.Write(text);
                    }
                }
                StartUpCodeTests.AddCore(apk);
                return apk;
            }
            string root = TempPath(target == BuildTarget.iOS ? "companion-scan-ios-" : "companion-scan-macos-");
            string folder = target == BuildTarget.iOS
                ? Path.Combine(root, "Data", "Raw")
                : Path.Combine(root, "Contents", "Resources", "Data", "StreamingAssets");
            Directory.CreateDirectory(folder);
            if (text != null) File.WriteAllText(Path.Combine(folder, name), text);
            if (target == BuildTarget.iOS) StartUpCodeTests.AddCore(root);
            return root;
        }

        static string TempPath(string prefix) => Path.Combine(Path.GetTempPath(), prefix + System.Guid.NewGuid().ToString("N"));

        static void Delete(string path)
        {
            if (File.Exists(path)) File.Delete(path);
            else if (Directory.Exists(path)) Directory.Delete(path, true);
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
            Assert.IsFalse(QuestKeyboardManifestPatcher.Declares(BuildMatrix.Get(CompanionProduct.Avatar, CompanionDevice.SteamFrame)));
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
        public void Patch_AddsTheImmersiveCategoryTheVrFlagAndHandsOnce()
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
                StringAssert.Contains("<uses-permission android:name=\"com.picovr.permission.HAND_TRACKING\" />", text);
                StringAssert.Contains("<meta-data android:name=\"handtracking\" android:value=\"1\" />", text);
                StringAssert.Contains("<meta-data android:name=\"controller\" android:value=\"1\" />", text, "PICO's plug-in leaves this out for hands only");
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

            foreach (var device in new[] { CompanionDevice.XrealAura, CompanionDevice.SteamFrame, CompanionDevice.AndroidPhone, CompanionDevice.IPhone, CompanionDevice.MacOS })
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
        public void ThePicosHands_AreXrHandsJointSubsystemToo()
        {
            foreach (CompanionProduct product in System.Enum.GetValues(typeof(CompanionProduct)))
            {
                var pico = BuildMatrix.Create(product, CompanionDevice.Pico4Pro, XrRoute.KhronosOpenXR);
                CollectionAssert.Contains(pico.Features, BuildMatrix.HandTrackingSubsystemFeature, pico.Id);
                CollectionAssert.DoesNotContain(pico.Features, BuildMatrix.MicrosoftHandInteractionFeature, pico.Id);
            }
        }

        [Test]
        public void ScanOnAura_HasPlanesAndRaycasts_NeverFaces()
        {
            var scan = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.XrealAura, XrRoute.KhronosOpenXR);
            CollectionAssert.Contains(scan.Features, "com.unity.openxr.feature.arfoundation-androidxr-plane");
            CollectionAssert.Contains(scan.Features, "com.unity.openxr.feature.arfoundation-androidxr-raycast");
            CollectionAssert.DoesNotContain(scan.Features, "com.unity.openxr.feature.arfoundation-androidxr-face");
        }

        [Test]
        public void SteamFrame_AsksForNoSceneUnderstandingOrCameraFeatures()
        {
            // Planes, raycasts and occlusion come from Meta's or Android XR's feature groups, and the Frame has neither.
            foreach (var product in new[] { CompanionProduct.Scan, CompanionProduct.Avatar, CompanionProduct.Compass })
            {
                var frame = BuildMatrix.Get(product, CompanionDevice.SteamFrame);
                Assert.IsEmpty(frame.Features.Where(f => f.Contains("arfoundation-meta") || f.Contains("androidxr") || f.Contains("meta-display")), frame.Id);
                Assert.IsEmpty(frame.FeatureSettings, frame.Id);
            }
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
        [TestCase("android.permission.RECORD_AUDIO")]
        [TestCase("android.permission.WRITE_SETTINGS")]
        [TestCase("com.pvr.tobactivate.permission.AUTH_CHECK")]
        public void CompassPicoStore_RejectsUnusedSdkPermissions(string permission)
        {
            var profile = BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.Pico4Pro, XrRoute.PicoIntegration);
            const string baseline = "package: name='com.companionintelligence.compass.unity'\nminSdkVersion:'29'\n" +
                "meta-data: name='pxr.sdk.version_code' value='5150'\nuses-permission: name='android.permission.INTERNET'\n" +
                "uses-permission: name='android.permission.ACCESS_FINE_LOCATION'\nuses-permission: name='android.permission.ACCESS_COARSE_LOCATION'\n";
            var expected = ManifestExpectations.For(profile);
            Assert.IsEmpty(expected.Check(ApkManifest.ParseBadging(baseline)));
            var problems = expected.Check(ApkManifest.ParseBadging(baseline + "uses-permission: name='" + permission + "'"));
            StringAssert.Contains(permission, problems.Single());
        }

        [Test]
        public void CompassPicoStore_StripsSettingsAndActivationOnlyOnTheIntegrationRoute()
        {
            CollectionAssert.AreEquivalent(new[] { "android.permission.RECORD_AUDIO", "android.permission.WRITE_SETTINGS",
                "com.pvr.tobactivate.permission.AUTH_CHECK" }, ProductPermissionPatcher.Removed(CompanionProduct.Compass, XrRoute.PicoIntegration));
            foreach (var route in new[] { XrRoute.KhronosOpenXR, XrRoute.MetaOpenXR, XrRoute.AndroidXR, XrRoute.ARCore })
                CollectionAssert.AreEqual(new[] { "android.permission.RECORD_AUDIO" }, ProductPermissionPatcher.Removed(CompanionProduct.Compass, route));
            CollectionAssert.AreEqual(new[] { "android.permission.RECORD_AUDIO" }, ProductPermissionPatcher.Removed(CompanionProduct.Scan, XrRoute.PicoIntegration));
            Assert.IsEmpty(ProductPermissionPatcher.Removed(CompanionProduct.Avatar, XrRoute.PicoIntegration));
        }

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

        [TestCase(CompanionDevice.Quest3)]
        [TestCase(CompanionDevice.XrealAura)]
        [TestCase(CompanionDevice.SteamFrame)]
        public void AvatarDeviceCodeSignIn_DoesNotClaimAnOidcCallbackIsRequired(CompanionDevice device)
        {
            var profile = BuildMatrix.Get(CompanionProduct.Avatar, device);
            var gaps = KnownGaps.For(profile, false, new[] { "Assets/Apps/Avatar/Scenes/Avatar.unity" });
            Assert.IsFalse(gaps.Any(g => g.Contains("shell value") || g.Contains("return scheme")),
                           string.Join("\n", gaps));
        }

        [Test]
        public void SteamFrameGaps_AreItsOwn_AndNameWhatTheScannerAndCompassLack()
        {
            var scan = KnownGaps.For(BuildMatrix.Get(CompanionProduct.Scan, CompanionDevice.SteamFrame), false,
                                     new[] { "Assets/Apps/Scan/Scenes/Scan.unity" }).ToArray();
            string all = string.Join("\n", scan);
            Assert.IsFalse(scan.Any(g => g.Contains("PICO")), all);
            Assert.IsTrue(scan.Any(g => g.Contains("Steam Frame Controller profile")), all);
            Assert.IsTrue(scan.Any(g => g.Contains("poses only") && g.Contains("nothing is uploaded")), all);
            Assert.IsTrue(scan.Any(g => g.Contains("not verified")), all);
            Assert.IsFalse(scan.Any(g => g.Contains("placeholder frames")), all);

            var compass = KnownGaps.For(BuildMatrix.Get(CompanionProduct.Compass, CompanionDevice.SteamFrame)).ToArray();
            Assert.IsTrue(compass.Any(g => g.Contains("manual position")), string.Join("\n", compass));
            Assert.IsFalse(compass.Any(g => g.Contains("poses only")), string.Join("\n", compass));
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
        const string CapturePlugin = "Packages/com.companionintelligence.capture/Plugins/iOS/CompanionCapture.mm";
        const string KeychainPlugin = "Packages/com.companionintelligence.core/Plugins/iOS/CompanionKeychain.mm";
        const string KeychainManifest = "Packages/com.companionintelligence.core/Plugins/iOS/CompanionKeychain.xcprivacy";
        const string KeystorePlugin = "Packages/com.companionintelligence.core/Plugins/Android/CompanionKeystore.java";

        static ProductPlugin Geo => ProductPlugins.ProductOnly.Single(p => p.Path == GeoPlugin);
        static ProductPlugin Capture => ProductPlugins.ProductOnly.Single(p => p.Path == CapturePlugin);
        static CommonPlugin Keychain => ProductPlugins.EveryProduct.Single(p => p.Path == KeychainPlugin);
        static CommonPlugin KeychainPrivacy => ProductPlugins.EveryProduct.Single(p => p.Path == KeychainManifest);
        static CommonPlugin Keystore => ProductPlugins.EveryProduct.Single(p => p.Path == KeystorePlugin);

        [Test]
        public void TheGeoPlugin_IsCompassOnly_OnIos()
        {
            Assert.AreEqual(CompanionProduct.Compass, Geo.Product);
            Assert.AreEqual(BuildTarget.iOS, Geo.Platform);
            CollectionAssert.AreEqual(new[] { "COMPANION_PRODUCT_COMPASS" }, Geo.Constraints);
            Assert.AreEqual("CompanionGeoLocation.mm", Geo.FileName);
        }

        [Test]
        public void TheCapturePlugin_IsScanOnly_OnIos()
        {
            // A scan's uploads get background time on an iPhone, and Start asks for the camera there (review 2026-12-02,
            // U-02 and U-03); the capture assembly that calls it is Scan's only.
            Assert.AreEqual(CompanionProduct.Scan, Capture.Product);
            Assert.AreEqual(BuildTarget.iOS, Capture.Platform);
            CollectionAssert.AreEqual(new[] { "COMPANION_PRODUCT_SCAN" }, Capture.Constraints);
            Assert.AreEqual("CompanionCapture.mm", Capture.FileName);
        }

        [Test]
        public void TheKeychainPlugin_IsEveryProducts_OnIos()
        {
            // Every product signs in, and on an iPhone keeps its tokens in the Keychain through it rather than in PlayerPrefs
            // (review 2026-12-02, U-05); core's IosKeychain, in every product's player, calls it.
            Assert.AreEqual(BuildTarget.iOS, Keychain.Platform);
            Assert.AreEqual("CompanionKeychain.mm", Keychain.FileName);
            CollectionAssert.DoesNotContain(ProductPlugins.ProductOnly.Select(p => p.Path).ToArray(), KeychainPlugin, "no product's own");
        }

        [Test]
        public void TheKeychainPlugin_HasNoDefineConstraint_IsIosOnly_AndLinksSecurity()
        {
            var keychain = (PluginImporter)AssetImporter.GetAtPath(KeychainPlugin);
            Assert.IsTrue(keychain.isNativePlugin);
            Assert.IsTrue(keychain.GetCompatibleWithPlatform(BuildTarget.iOS));
            Assert.IsFalse(keychain.GetCompatibleWithPlatform(BuildTarget.Android), "Android has its own: CompanionKeystore.java");
            Assert.IsFalse(keychain.GetCompatibleWithEditor());
            CollectionAssert.IsEmpty(keychain.DefineConstraints.Where(c => !string.IsNullOrWhiteSpace(c)), "every product's builds carry it");
            StringAssert.Contains("Security", keychain.GetPlatformData(BuildTarget.iOS, "FrameworkDependencies"),
                                  "SecItemCopyMatching and the rest are Security.framework's");
        }

        [Test]
        public void TheKeychainPluginsPrivacyManifest_IsEveryProducts_OnIos_AndMergedNotNamed()
        {
            // The plug-in reads this app's NSUserDefaults, a required-reason API that UnityFramework's own manifest does not
            // declare (review 2026-12-02, U-05): Unity merges this one into UnityFramework/PrivacyInfo.xcprivacy.
            Assert.AreEqual(BuildTarget.iOS, KeychainPrivacy.Platform);
            Assert.AreEqual("CompanionKeychain.xcprivacy", KeychainPrivacy.FileName);
            Assert.IsTrue(KeychainPrivacy.IsPrivacyManifest);
            Assert.IsFalse(Keychain.IsPrivacyManifest);
            CollectionAssert.DoesNotContain(ProductPlugins.ProductOnly.Select(p => p.Path).ToArray(), KeychainManifest, "no product's own");
        }

        [Test]
        public void TheKeychainPluginsPrivacyManifest_HasNoDefineConstraint_AndIsIosOnly()
        {
            var manifest = (PluginImporter)AssetImporter.GetAtPath(KeychainManifest);
            Assert.IsNotNull(manifest, "imported as a plug-in, which is what Unity merges");
            Assert.IsTrue(manifest.GetCompatibleWithPlatform(BuildTarget.iOS));
            Assert.IsFalse(manifest.GetCompatibleWithPlatform(BuildTarget.Android));
            Assert.IsFalse(manifest.GetCompatibleWithEditor());
            CollectionAssert.IsEmpty(manifest.DefineConstraints.Where(c => !string.IsNullOrWhiteSpace(c)), "every product's builds carry it");
        }

        [Test]
        public void TheKeystorePlugin_IsEveryProducts_OnAndroid()
        {
            // Every product signs in, and on Android (Quest, PICO, the Aura, phones) keeps its tokens sealed with an Android
            // Keystore key through it rather than in PlayerPrefs; core's AndroidKeystore, in every product's player, calls it.
            Assert.AreEqual(BuildTarget.Android, Keystore.Platform);
            Assert.AreEqual("CompanionKeystore.java", Keystore.FileName);
            Assert.IsFalse(Keystore.IsPrivacyManifest);
            CollectionAssert.DoesNotContain(ProductPlugins.ProductOnly.Select(p => p.Path).ToArray(), KeystorePlugin, "no product's own");
        }

        [Test]
        public void TheKeystorePlugin_HasNoDefineConstraint_AndIsAndroidOnly()
        {
            var keystore = (PluginImporter)AssetImporter.GetAtPath(KeystorePlugin);
            Assert.IsNotNull(keystore, "imported as a plug-in, which Unity copies into the Gradle project");
            Assert.IsTrue(keystore.isNativePlugin);
            Assert.IsTrue(keystore.GetCompatibleWithPlatform(BuildTarget.Android));
            Assert.IsFalse(keystore.GetCompatibleWithPlatform(BuildTarget.iOS));
            Assert.IsFalse(keystore.GetCompatibleWithPlatform(BuildTarget.StandaloneOSX));
            Assert.IsFalse(keystore.GetCompatibleWithEditor());
            CollectionAssert.IsEmpty(keystore.DefineConstraints.Where(c => !string.IsNullOrWhiteSpace(c)), "every product's builds carry it");
            StringAssert.Contains("not enabled for Android", ProductPlugins.Problem(Keystore, true, true, false, new string[0]));
            StringAssert.Contains("every product's builds need it", ProductPlugins.Problem(Keystore, true, true, true, new[] { "COMPANION_PRODUCT_COMPASS" }));
        }

        const string KeystoreClass = "Lcom/companionintelligence/core/CompanionKeystore;";
        const string UnityActivity = "Lcom/unity3d/player/UnityPlayerActivity;";

        /// <summary>A stand-in APK whose entries each hold a dex header and then one type descriptor.</summary>
        static string ApkWith(params string[] entriesAndDescriptors)
        {
            string apk = Path.Combine(Path.GetTempPath(), "companion-dex-" + System.Guid.NewGuid().ToString("N") + ".apk");
            using (var stream = File.Create(apk))
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
            {
                for (int i = 0; i + 1 < entriesAndDescriptors.Length; i += 2)
                {
                    byte[] bytes = System.Text.Encoding.ASCII.GetBytes("dex\n035\0" + entriesAndDescriptors[i + 1]);
                    using (var entry = zip.CreateEntry(entriesAndDescriptors[i]).Open())
                        entry.Write(bytes, 0, bytes.Length);
                }
            }
            return apk;
        }

        static CLI.BuildRecord QuestRecord() =>
            new CLI.BuildRecord(BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.Quest3, XrRoute.KhronosOpenXR), false) { result = "Succeeded" };

        [Test]
        public void ApkContents_FindsTheKeystoreClass_InAnyOfTheApksDexFiles()
        {
            // A large app's classes are split across classes.dex, classes2.dex and on; the plug-in's may land in any.
            string split = ApkWith("classes.dex", UnityActivity, "classes2.dex", KeystoreClass);
            string without = ApkWith("classes.dex", UnityActivity,
                                     "assets/classes3.dex", KeystoreClass, // a file the app carries, not one of its dex files
                                     "classes2.dex", "Lcom/companionintelligence/core/CompanionKeystore$Entry;"); // another class
            try
            {
                Assert.AreEqual("com.companionintelligence.core.CompanionKeystore", Companion.Core.Auth.AndroidKeystore.PluginClass);
                Assert.IsTrue(ApkContents.DexHasClass(split, Companion.Core.Auth.AndroidKeystore.PluginClass));
                Assert.IsFalse(ApkContents.DexHasClass(without, Companion.Core.Auth.AndroidKeystore.PluginClass));
            }
            finally
            {
                File.Delete(split);
                File.Delete(without);
            }
        }

        [Test]
        public void TheRecord_FailsAnApk_WithoutTheKeystorePlugin()
        {
            // Without it the app would keep its sign-in tokens in PlayerPrefs, and say so only in the device's log.
            string bundled = ApkWith("classes.dex", UnityActivity + KeystoreClass);
            string stripped = ApkWith("classes.dex", UnityActivity);
            try
            {
                var record = QuestRecord();
                record.CheckKeystorePlugin(bundled);
                Assert.AreEqual("Succeeded", record.result);
                Assert.AreEqual("bundled", record.keystorePlugin);
                CollectionAssert.IsEmpty(record.errors);

                var failed = QuestRecord();
                failed.CheckKeystorePlugin(stripped);
                Assert.AreEqual("Failed", failed.result);
                Assert.AreEqual("absent", failed.keystorePlugin);
                StringAssert.Contains("lacks core's Keystore plug-in", failed.errors.Single());
            }
            finally
            {
                File.Delete(bundled);
                File.Delete(stripped);
            }
        }

        [Test]
        public void EveryBuild_MeetsTheKeychainPluginsConstraints()
        {
            foreach (var plugin in ProductPlugins.EveryProduct)
            {
                var constraints = ((PluginImporter)AssetImporter.GetAtPath(plugin.Path)).DefineConstraints;
                foreach (var profile in BuildMatrix.All())
                    Assert.IsTrue(ProductPlugins.Meets(profile.Defines, constraints), plugin.FileName + ", " + profile.Id + " with " + string.Join(" ", profile.Defines));
            }
        }

        [Test]
        public void EveryProductOnlyPlugin_CarriesItsProductsDefineConstraint()
        {
            CollectionAssert.IsEmpty(ProductPlugins.ImportProblems(), "the import settings in the plug-ins' .meta files");

            var importer = (PluginImporter)AssetImporter.GetAtPath(GeoPlugin);
            Assert.IsTrue(importer.isNativePlugin);
            Assert.IsTrue(importer.GetCompatibleWithPlatform(BuildTarget.iOS));
            CollectionAssert.AreEqual(new[] { "COMPANION_PRODUCT_COMPASS" }, importer.DefineConstraints);

            var capture = (PluginImporter)AssetImporter.GetAtPath(CapturePlugin);
            Assert.IsTrue(capture.isNativePlugin);
            Assert.IsTrue(capture.GetCompatibleWithPlatform(BuildTarget.iOS));
            Assert.IsFalse(capture.GetCompatibleWithPlatform(BuildTarget.Android), "UIKit is iOS's only");
            CollectionAssert.AreEqual(new[] { "COMPANION_PRODUCT_SCAN" }, capture.DefineConstraints);
            StringAssert.Contains("AVFoundation", capture.GetPlatformData(BuildTarget.iOS, "FrameworkDependencies"),
                                  "AVCaptureDevice gives the camera's authorization");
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
        public void OnlyScanBuilds_MeetTheCapturePluginsConstraints()
        {
            var constraints = ((PluginImporter)AssetImporter.GetAtPath(CapturePlugin)).DefineConstraints;
            foreach (var profile in BuildMatrix.All())
            {
                Assert.AreEqual(profile.Product == CompanionProduct.Scan, ProductPlugins.Meets(profile.Defines, constraints),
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

        [Test]
        public void Problem_SaysWhatIsWrongWithTheImportSettingsOfAPluginEveryProductCarries()
        {
            Assert.IsNull(ProductPlugins.Problem(Keychain, true, true, true, new string[0]));
            Assert.IsNull(ProductPlugins.Problem(Keychain, true, true, true, new[] { "" }), "a blank constraint is none");
            StringAssert.Contains("every product's builds need it", ProductPlugins.Problem(Keychain, true, true, true, new[] { "COMPANION_PRODUCT_SCAN" }));
            StringAssert.Contains("not enabled for iOS", ProductPlugins.Problem(Keychain, true, true, false, new string[0]));
            StringAssert.Contains("not a native plug-in", ProductPlugins.Problem(Keychain, true, false, true, new string[0]));
            StringAssert.Contains("update ProductPlugins.EveryProduct", ProductPlugins.Problem(Keychain, false, false, false, null));

            // A privacy manifest is not code: whether Unity counts it native is not asked.
            Assert.IsNull(ProductPlugins.Problem(KeychainPrivacy, true, false, true, new string[0]));
            StringAssert.Contains("every product's builds need it", ProductPlugins.Problem(KeychainPrivacy, true, false, true, new[] { "COMPANION_PRODUCT_SCAN" }));
            StringAssert.Contains("not enabled for iOS", ProductPlugins.Problem(KeychainPrivacy, true, false, false, new string[0]));
        }

        const string WithGeo =
            "6C2251639E86A3BD78FFE210 /* CompanionGeoLocation.mm in Sources */ = {isa = PBXBuildFile; fileRef = 90E7A0BE0F8000EC471D5D5D /* CompanionGeoLocation.mm */; };";
        const string WithoutGeo =
            "5D7F19380E184069C583310F /* CoreMotion.framework in Frameworks */ = {isa = PBXBuildFile; fileRef = 8AD878CBF57B80A1B6B7961A /* CoreMotion.framework */; };";
        const string WithCapture =
            "3B9E0C1A7F264D58A1C0E2F4 /* CompanionCapture.mm in Sources */ = {isa = PBXBuildFile; fileRef = 6E1D4A2C9B8F4E07B3A5C6D8 /* CompanionCapture.mm */; };";
        const string WithKeychain =
            "2F0C6B1E8D4A4F7B9E3A5C17 /* CompanionKeychain.mm in Sources */ = {isa = PBXBuildFile; fileRef = 7A1E3C5B9D2F4E6A8B0C1D2E /* CompanionKeychain.mm */; };";

        /// <summary>
        /// The lines naming the product's own plug-ins in its Xcode project: the Keychain plug-in, which every product has,
        /// and the product's own (the avatar has none).
        /// </summary>
        static string Own(CompanionProduct product) =>
            WithKeychain + "\n" + (product == CompanionProduct.Compass ? WithGeo : product == CompanionProduct.Scan ? WithCapture : "");

        [TestCase(CompanionProduct.Scan)]
        [TestCase(CompanionProduct.Avatar)]
        public void TheXcodeProjectCheck_FailsAnotherProductThatCompilesTheGeoPlugin(CompanionProduct product)
        {
            StringAssert.Contains("names CompanionGeoLocation.mm", ProductPlugins.CheckXcodeProject(WithGeo + "\n" + Own(product), product).Single());
            CollectionAssert.AreEqual(new[] { "CompanionGeoLocation.mm" }, ProductPlugins.NamedIn(WithGeo));
            CollectionAssert.IsEmpty(ProductPlugins.CheckXcodeProject(WithoutGeo + "\n" + Own(product), product));
        }

        [Test]
        public void TheXcodeProjectCheck_FailsCompassWithoutItsPlugin()
        {
            CollectionAssert.IsEmpty(ProductPlugins.CheckXcodeProject(WithGeo + "\n" + WithKeychain, CompanionProduct.Compass));
            StringAssert.Contains("lacks its own plug-in", ProductPlugins.CheckXcodeProject(WithoutGeo + "\n" + WithKeychain, CompanionProduct.Compass).Single());
            CollectionAssert.IsEmpty(ProductPlugins.NamedIn(WithoutGeo));
        }

        [TestCase(CompanionProduct.Compass)]
        [TestCase(CompanionProduct.Avatar)]
        public void TheXcodeProjectCheck_FailsAnotherProductThatCompilesTheCapturePlugin(CompanionProduct product)
        {
            StringAssert.Contains("names CompanionCapture.mm",
                                  ProductPlugins.CheckXcodeProject(WithCapture + "\n" + Own(product), product).Single());
            CollectionAssert.AreEqual(new[] { "CompanionCapture.mm" }, ProductPlugins.NamedIn(WithCapture));
        }

        [Test]
        public void TheXcodeProjectCheck_FailsScanWithoutItsPlugin()
        {
            // Without it, Scan's player would not link: the capture assembly calls into it.
            CollectionAssert.IsEmpty(ProductPlugins.CheckXcodeProject(WithCapture + "\n" + WithKeychain, CompanionProduct.Scan));
            StringAssert.Contains("lacks its own plug-in CompanionCapture.mm",
                                  ProductPlugins.CheckXcodeProject(WithoutGeo + "\n" + WithKeychain, CompanionProduct.Scan).Single());
        }

        [TestCase(CompanionProduct.Scan)]
        [TestCase(CompanionProduct.Compass)]
        [TestCase(CompanionProduct.Avatar)]
        public void TheXcodeProjectCheck_WantsTheKeychainPluginInEveryProduct(CompanionProduct product)
        {
            // Without it no product's player would link: core's IosKeychain, in every product, calls into it.
            CollectionAssert.IsEmpty(ProductPlugins.CheckXcodeProject(Own(product), product), "every product may carry it");
            string without = Own(product).Replace(WithKeychain, WithoutGeo);
            StringAssert.Contains("lacks CompanionKeychain.mm, which every product's builds carry",
                                  ProductPlugins.CheckXcodeProject(without, product).Single());
            CollectionAssert.DoesNotContain(ProductPlugins.NamedIn(Own(product)), "CompanionKeychain.mm", "the record lists product-only plug-ins");
            StringAssert.DoesNotContain("CompanionKeychain.xcprivacy", Own(product), "Unity merges the manifest, so no project names it");
        }

        [Test]
        public void OnlyCompassHasALocationText()
        {
            StringAssert.StartsWith("Companion Compass", UsageText.Location(CompanionProduct.Compass));
            StringAssert.Contains("walking route, it sends your position", UsageText.Location(CompanionProduct.Compass));
            Assert.IsEmpty(UsageText.Location(CompanionProduct.Scan));
            Assert.IsEmpty(UsageText.Location(CompanionProduct.Avatar));
        }
    }
}
