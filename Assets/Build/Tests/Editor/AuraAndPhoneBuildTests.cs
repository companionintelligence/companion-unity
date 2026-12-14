using System.Linq;
using Companion.Core.Devices;
using Companion.Core.OpenXR;
using NUnit.Framework;
using UnityEngine.XR.OpenXR.NativeTypes;

namespace Companion.Build.Tests
{
    /// <summary>The XREAL Aura (Android XR) and Android phone (ARCore) builds: their XR set-up and the manifest checks.</summary>
    public class AuraAndPhoneBuildTests
    {
        static BuildProfile Aura(CompanionProduct product = CompanionProduct.Scan) =>
            BuildMatrix.Create(product, CompanionDevice.XrealAura, XrRoute.KhronosOpenXR, development: true);

        static BuildProfile Phone(CompanionProduct product = CompanionProduct.Scan) =>
            BuildMatrix.Create(product, CompanionDevice.AndroidPhone, XrRoute.KhronosOpenXR, development: true);

        [Test]
        public void TheAurasHands_AreXrHandsJoints_AndTheHandProfile_NotMicrosoftsProfile()
        {
            var aura = Aura(CompanionProduct.Avatar);
            CollectionAssert.Contains(aura.Features, BuildMatrix.HandTrackingSubsystemFeature, "XR Hands joints: Android XR adds HAND_TRACKING for them");
            CollectionAssert.Contains(aura.Features, "com.unity.openxr.feature.input.handinteraction", "the rays' aim and pinch");
            CollectionAssert.Contains(aura.Features, "com.unity.openxr.feature.input.metahandtrackingaim", "the palm-up menu pinch");
            CollectionAssert.DoesNotContain(aura.Features, BuildMatrix.MicrosoftHandInteractionFeature,
                                            "in OpenXR 1.19 that id is the Microsoft Hand Interaction profile");
        }

        [TestCase(CompanionProduct.Scan)]
        [TestCase(CompanionProduct.Avatar)]
        [TestCase(CompanionProduct.Compass)]
        public void EveryAuraBuild_AsksForTheSeeThroughBlendMode(CompanionProduct product)
        {
            var aura = Aura(product);
            CollectionAssert.Contains(aura.Features, BuildMatrix.SeeThroughFeature);
            Assert.AreEqual(SeeThroughDisplayFeature.FeatureId, BuildMatrix.SeeThroughFeature);
            CollectionAssert.DoesNotContain(aura.Features, BuildMatrix.AndroidXrCameraFeature,
                                            "Android XR's camera feature sets opaque while no AR Camera Manager runs, which dims the lenses");
            Assert.AreEqual(aura.Features.Count, aura.Features.Distinct().Count(), "each feature once");
        }

        [Test]
        public void NoOtherHeadset_GetsTheSeeThroughFeature()
        {
            foreach (var device in new[] { CompanionDevice.Quest3, CompanionDevice.Pico4Pro, CompanionDevice.SteamFrame })
            {
                var profile = BuildMatrix.Create(CompanionProduct.Scan, device, XrRoute.KhronosOpenXR, development: true);
                CollectionAssert.DoesNotContain(profile.Features, BuildMatrix.SeeThroughFeature, device.ToString());
            }
        }

        [Test]
        public void TheSeeThroughFeature_AsksOnlyFromOpaque()
        {
            Assert.IsTrue(SeeThroughDisplayFeature.ShouldAsk(XrEnvironmentBlendMode.Opaque), "opaque dims the Aura's lenses");
            Assert.IsFalse(SeeThroughDisplayFeature.ShouldAsk(XrEnvironmentBlendMode.Additive));
            Assert.IsFalse(SeeThroughDisplayFeature.ShouldAsk(XrEnvironmentBlendMode.AlphaBlend), "alpha blend is see-through too");
            Assert.AreEqual(XrEnvironmentBlendMode.Additive, SeeThroughDisplayFeature.Wanted);
        }

        [Test]
        public void ScanOnAura_ReadsDepth_ThroughAndroidXrsOcclusion()
        {
            var scan = Aura();
            CollectionAssert.Contains(scan.Features, BuildMatrix.AndroidXrOcclusionFeature);
            CollectionAssert.Contains(scan.Features, BuildMatrix.AndroidXrPlaneFeature);
            CollectionAssert.Contains(scan.Features, BuildMatrix.AndroidXrRaycastFeature);
            CollectionAssert.DoesNotContain(Aura(CompanionProduct.Compass).Features, BuildMatrix.AndroidXrOcclusionFeature,
                                            "the other apps ask for no scene understanding");
        }

        [Test]
        public void ThePhone_RunsArCore_WithNoOpenXrFeatures()
        {
            var phone = Phone();
            Assert.AreEqual(XrRoute.ARCore, phone.Route);
            CollectionAssert.AreEqual(new[] { BuildMatrix.ARCoreLoader }, phone.Loaders);
            Assert.IsEmpty(phone.Features);
            Assert.IsEmpty(phone.Packages, "no vendor SDK on phones");
            Assert.AreEqual("companion-scan-android.apk", phone.ArtifactName);
            Assert.AreEqual("companion-scan-aura.apk", Aura().ArtifactName);
        }

        // As aapt2 36 prints it for the Aura build: minSdkVersion, and the features in an indented feature group.
        const string AuraBadging =
            "package: name='com.companionintelligence.scan.unity' versionCode='1' versionName='0.1.0' platformBuildVersionName='16' compileSdkVersion='36'\n" +
            "minSdkVersion:'30'\n" +
            "targetSdkVersion:'36'\n" +
            "uses-permission: name='android.permission.INTERNET'\n" +
            "uses-permission: name='android.permission.CAMERA'\n" +
            "uses-permission: name='android.permission.SCENE_UNDERSTANDING_COARSE'\n" +
            "uses-permission: name='android.permission.SCENE_UNDERSTANDING_FINE'\n" +
            "uses-permission: name='android.permission.HAND_TRACKING'\n" +
            "uses-permission: name='org.khronos.openxr.permission.OPENXR'\n" +
            "application-label:'Companion Scan'\n" +
            "launchable-activity: name='com.unity3d.player.UnityPlayerGameActivity'  label='' icon=''\n" +
            "feature-group: label=''\n" +
            "  uses-feature: name='android.software.xr.api.openxr'\n" +
            "  uses-feature: name='android.hardware.xr.input.hand_tracking'\n" +
            "  uses-feature-not-required: name='android.hardware.camera'\n" +
            "  uses-feature: name='android.hardware.vulkan.version' version='4198400'\n" +
            "  uses-implied-feature: name='android.hardware.screen.landscape' reason='one or more activities have specified a landscape orientation'\n" +
            "native-code: 'arm64-v8a'\n";

        [Test]
        public void Badging_IsParsed()
        {
            var manifest = ApkManifest.ParseBadging(AuraBadging.Replace("\n", "\r\n"));
            Assert.IsTrue(manifest.IsRead);
            Assert.AreEqual("com.companionintelligence.scan.unity", manifest.PackageName);
            Assert.AreEqual(30, manifest.MinSdk);
            Assert.AreEqual(36, manifest.TargetSdk);
            Assert.AreEqual("com.unity3d.player.UnityPlayerGameActivity", manifest.LaunchableActivity);
            Assert.AreEqual(6, manifest.Permissions.Count);
            CollectionAssert.AreEqual(new[] { "android.software.xr.api.openxr", "android.hardware.xr.input.hand_tracking", "android.hardware.vulkan.version" },
                                      manifest.RequiredFeatures, "an implied feature's reason line is not a feature of its own");
            CollectionAssert.AreEqual(new[] { "android.hardware.camera" }, manifest.OptionalFeatures);
            StringAssert.Contains("minSdk 30, targetSdk 36", manifest.Describe());
            Assert.IsFalse(ApkManifest.ParseBadging("").IsRead, "no aapt2: nothing read");
            Assert.AreEqual(24, ApkManifest.ParseBadging("package: name='x'\nsdkVersion:'24'\n").MinSdk, "the older aapt's name for it");
        }

        [Test]
        public void TheAurasManifest_PassesWhenItHasWhatTheScannerAsksFor()
        {
            var expected = ManifestExpectations.For(Aura());
            CollectionAssert.IsEmpty(expected.Check(ApkManifest.ParseBadging(AuraBadging)));
        }

        [Test]
        public void TheAurasManifest_FailsOnAMissingPermission_AControllerRequirement_OrATooHighMinSdk()
        {
            var expected = ManifestExpectations.For(Aura());
            string broken = AuraBadging.Replace("uses-permission: name='android.permission.HAND_TRACKING'\n", "")
                                       .Replace("minSdkVersion:'30'", "minSdkVersion:'35'") +
                            "uses-feature: name='android.hardware.xr.input.controller'\n" +
                            "uses-permission: name='android.permission.RECORD_AUDIO'\n";
            var problems = expected.Check(ApkManifest.ParseBadging(broken));
            CollectionAssert.Contains(problems, "missing permission android.permission.HAND_TRACKING");
            CollectionAssert.Contains(problems, "unexpected permission android.permission.RECORD_AUDIO");
            Assert.IsTrue(problems.Any(p => p.StartsWith("feature android.hardware.xr.input.controller is required")), string.Join("; ", problems));
            CollectionAssert.Contains(problems, "minSdk 35 is above 34", "XREAL's Android Studio guide says 35; the puck is API 34");
        }

        [Test]
        public void ThePhonesManifest_NeedsTheCamera_AndArCore_AndNoXrPermissions()
        {
            var expected = ManifestExpectations.For(Phone());
            string phone =
                "package: name='com.companionintelligence.scan.unity'\n" +
                "minSdkVersion:'26'\n" +
                "targetSdkVersion:'36'\n" +
                "uses-permission: name='android.permission.INTERNET'\n" +
                "uses-permission: name='android.permission.CAMERA'\n" +
                "uses-feature: name='android.hardware.camera.ar'\n" +
                "uses-feature: name='android.hardware.camera'\n";
            CollectionAssert.IsEmpty(expected.Check(ApkManifest.ParseBadging(phone)));
            var problems = expected.Check(ApkManifest.ParseBadging(phone.Replace("uses-feature: name='android.hardware.camera.ar'\n", "") +
                                                                    "uses-permission: name='android.permission.HAND_TRACKING'\n"));
            CollectionAssert.Contains(problems, "feature android.hardware.camera.ar is not declared as required");
            CollectionAssert.Contains(problems, "unexpected permission android.permission.HAND_TRACKING");
            Assert.AreEqual(26, ManifestExpectations.For(Phone()).MaxMinSdk, "Unity 6.5 and later build for API 26 and up");
        }

        [Test]
        public void AnUnreadManifest_FailsOnlyAProfileWithExpectations()
        {
            CollectionAssert.IsNotEmpty(ManifestExpectations.For(Aura()).Check(ApkManifest.ParseBadging("")));
            var quest = BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.Quest3, XrRoute.KhronosOpenXR);
            Assert.IsTrue(ManifestExpectations.For(quest).IsEmpty, "the Quest's manifest is checked by its own patchers, not here");
            Assert.IsTrue(ManifestExpectations.For(Aura(CompanionProduct.Avatar)).IsEmpty);
            CollectionAssert.IsEmpty(ManifestExpectations.For(quest).Check(ApkManifest.ParseBadging("")));
        }

        [Test]
        public void TheBuildRecord_FailsABuildWhoseManifestMissesSomething()
        {
            var record = new CLI.BuildRecord(Aura(), true) { result = "Succeeded" };
            record.CheckManifest(ApkManifest.ParseBadging(AuraBadging), ManifestExpectations.For(Aura()));
            Assert.AreEqual("Succeeded", record.result);
            Assert.AreEqual(30, record.minSdk);
            Assert.AreEqual(36, record.targetSdk);
            CollectionAssert.Contains(record.requiredFeatures, "android.software.xr.api.openxr");

            var failed = new CLI.BuildRecord(Aura(), true) { result = "Succeeded" };
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("Manifest: missing permission android.permission.CAMERA"));
            failed.CheckManifest(ApkManifest.ParseBadging(AuraBadging.Replace("uses-permission: name='android.permission.CAMERA'\n", "")),
                                 ManifestExpectations.For(Aura()));
            Assert.AreEqual("Failed", failed.result);
            CollectionAssert.Contains(failed.errors, "Manifest: missing permission android.permission.CAMERA");
        }

        [Test]
        public void KnownGaps_SayWhatTheAuraAndPhoneScanBuildsLack()
        {
            var aura = KnownGaps.For(Aura(), true, new[] { "Assets/Apps/Scan/Scenes/Scan.unity" }).ToArray();
            Assert.IsTrue(aura.Any(g => g.Contains("WebCamTexture")), string.Join("\n", aura));
            Assert.IsTrue(aura.Any(g => g.Contains("additive blend mode")));
            var phone = KnownGaps.For(Phone(), true, new[] { "Assets/Apps/Scan/Scenes/Scan.unity" }).ToArray();
            Assert.IsTrue(phone.Any(g => g.Contains("keyframes carry no depth; ARCore's depth image is read on the device only")), string.Join("\n", phone));
            Assert.IsTrue(phone.Any(g => g.Contains("back button")), string.Join("\n", phone));
        }

        // The iPhone has its own list. ARCore's depth is not its gap: an iPhone record gave the ARCore reason for its missing
        // depth (review of #44, 2026-12-02). An iPhone with LiDAR sends depth and a room mesh, and every iPhone its thermal
        // state, so the list says that, not that they are not read.
        [Test]
        public void KnownGaps_OfAnIPhoneScanBuild_SayDepthAndTheRoomMeshNeedLidar()
        {
            var iphone = KnownGaps.For(BuildMatrix.Create(CompanionProduct.Scan, CompanionDevice.IPhone, XrRoute.KhronosOpenXR, development: true),
                                       true, new[] { "Assets/Apps/Scan/Scenes/Scan.unity" }).ToArray();
            string all = string.Join("\n", iphone);
            Assert.IsTrue(iphone.Any(g => g.Contains("LiDAR") && g.Contains("scene depth") && g.Contains("not yet checked on a device")), all);
            Assert.IsTrue(iphone.Any(g => g.Contains("LiDAR") && g.Contains("4:3 camera image") && g.Contains("depthMissing")),
                          "ARKit's depth map goes only with a 4:3 picture:\n" + all);
            Assert.IsTrue(iphone.Any(g => g.Contains("thermal state") && g.Contains("no thermal headroom")), all);
            Assert.IsFalse(iphone.Any(g => g.Contains("no depth on phones")), "an iPhone with LiDAR sends depth:\n" + all);
            Assert.IsFalse(iphone.Any(g => g.Contains("are not read")), "a LiDAR iPhone's depth and mesh are read:\n" + all);
            Assert.IsFalse(iphone.Any(g => g.Contains("ARCore")), "ARCore's depth is not an iPhone's gap:\n" + all);
            Assert.IsFalse(iphone.Any(g => g.Contains("back button")), "Android's back button is not an iPhone's gap:\n" + all);
        }

        // Version 3 of the consent gives a phone its own words (Scan's ScanConsentTests), so a phone build's record no longer
        // lists the consent's headset wording as a gap; the iPhone has its own list.
        [TestCase(CompanionDevice.AndroidPhone)]
        [TestCase(CompanionDevice.IPhone)]
        public void KnownGaps_OfAPhoneScanBuild_NoLongerListTheConsentWording(CompanionDevice device)
        {
            var phone = KnownGaps.For(BuildMatrix.Create(CompanionProduct.Scan, device, XrRoute.KhronosOpenXR, development: true),
                                      true, new[] { "Assets/Apps/Scan/Scenes/Scan.unity" }).ToArray();
            Assert.IsTrue(phone.Any(g => g.StartsWith("Scan: ")), "the phone's Scan gaps are listed:\n" + string.Join("\n", phone));
            Assert.IsFalse(phone.Any(g => g.Contains("consent")), string.Join("\n", phone));
        }
    }
}
