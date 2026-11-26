using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Devices;

namespace Companion.Build
{
    /// <summary>
    /// The 18 builds: three products on six devices. Each device has one XR route; the products differ only in
    /// their scenes, ids, name and icon. PICO has two routes (see <see cref="PicoRoute"/>).
    /// </summary>
    public static class BuildMatrix
    {
        public const string OpenXRLoader = "UnityEngine.XR.OpenXR.OpenXRLoader";
        public const string ARCoreLoader = "UnityEngine.XR.ARCore.ARCoreLoader";
        public const string ARKitLoader = "UnityEngine.XR.ARKit.ARKitLoader";
        public const string PicoLoader = "Unity.XR.PXR.PXR_Loader";

        public const string MetaFeatureSet = "com.unity.openxr.featureset.meta";
        public const string AndroidXRFeatureSet = "com.unity.openxr.featureset.android";

        /// <summary>
        /// PICO's Integration SDK 3.4.0 (2026-03-25), at the commit of its tag <c>release_3.4.0</c>. Its licence
        /// forbids reproducing it without PICO's written permission, so it is never committed: a PICO build on that
        /// route installs it from GitHub and removes it again.
        /// </summary>
        public static readonly VendorPackage PicoIntegrationSdk = new VendorPackage(
            "com.unity.xr.picoxr",
            "https://github.com/Pico-Developer/PICO-Unity-Integration-SDK.git#e0740bf309b26a0b9adae33c506514569bfe5d38");

        /// <summary>
        /// Meta XR Core SDK 209.0.0, from Unity's registry, for Quest development builds only. It carries Meta XR
        /// Operator: Meta's build processor bundles the Operator's OpenXR API layer into Android development builds and
        /// leaves it out of release builds. Release Quest builds do not get the SDK at all.
        /// </summary>
        public static readonly VendorPackage MetaXrCoreSdk = new VendorPackage("com.meta.xr.sdk.core", "209.0.0");

        /// <summary>The environment variable that picks the PICO route: <c>khronos</c> (default) or <c>integration</c>.</summary>
        public const string PicoRouteVariable = "COMPANION_PICO_ROUTE";

        static readonly string[] QuestFeatures =
        {
            "com.unity.openxr.feature.metaquest",
            "com.unity.openxr.feature.compositionlayers",
            "com.unity.openxr.feature.arfoundation-meta-session",
            "com.unity.openxr.feature.arfoundation-meta-camera",
            "com.unity.openxr.feature.input.oculustouch",
            "com.unity.openxr.feature.input.metaquestplus",
            "com.unity.openxr.feature.input.handinteraction",
            "com.unity.openxr.feature.input.handtracking",
            "com.unity.openxr.feature.input.metahandtrackingaim",
        };

        static readonly string[] AuraFeatures =
        {
            "com.unity.openxr.feature.androidxr-support",
            "com.unity.openxr.feature.arfoundation-androidxr-session",
            "com.unity.openxr.feature.input.handinteraction",
            "com.unity.openxr.feature.input.khrsimpleprofile",
            "com.unity.openxr.feature.input.handtracking",
        };

        static readonly string[] KhronosFeatures =
        {
            "com.unity.openxr.feature.input.khrsimpleprofile",
            "com.unity.openxr.feature.input.oculustouch",
            "com.unity.openxr.feature.input.handinteraction",
            "com.unity.openxr.feature.input.handtracking",
        };

        /// <summary>The PICO route this run uses.</summary>
        public static XrRoute PicoRoute
        {
            get
            {
                var value = Environment.GetEnvironmentVariable(PicoRouteVariable);
                return string.Equals(value?.Trim(), "integration", StringComparison.OrdinalIgnoreCase)
                    ? XrRoute.PicoIntegration
                    : XrRoute.KhronosOpenXR;
            }
        }

        public static BuildProfile Get(CompanionProduct product, CompanionDevice device, bool development = false) =>
            Create(product, device, PicoRoute, development);

        public static BuildProfile Create(CompanionProduct product, CompanionDevice device, XrRoute picoRoute, bool development = false)
        {
            switch (device)
            {
                case CompanionDevice.Quest3:
                    return new BuildProfile(product, device, XrRoute.MetaOpenXR, new[] { OpenXRLoader }, new[] { MetaFeatureSet },
                        QuestFeatures, development ? new[] { MetaXrCoreSdk } : null,
                        development
                            ? "Meta Quest feature group: session and passthrough only, Touch controllers and hands. Development: Meta XR Core SDK 209 with XR Operator."
                            : "Meta Quest feature group: session and passthrough only, Touch controllers and hands. No Meta SDK, so no XR Operator.");
                case CompanionDevice.Pico4Pro:
                    if (picoRoute == XrRoute.PicoIntegration)
                        return new BuildProfile(product, device, XrRoute.PicoIntegration, new[] { PicoLoader }, null, null,
                            new[] { PicoIntegrationSdk }, "PICO Integration SDK 3.4.0, installed for this build only.");
                    return new BuildProfile(product, device, XrRoute.KhronosOpenXR, new[] { OpenXRLoader }, null,
                        KhronosFeatures, null, "OpenXR with the Khronos loader and standard profiles; no PICO code.");
                case CompanionDevice.XrealAura:
                    return new BuildProfile(product, device, XrRoute.AndroidXR, new[] { OpenXRLoader }, new[] { AndroidXRFeatureSet },
                        AuraFeatures, null, "Android XR feature group: support and session only (Faces can crash the Aura).");
                case CompanionDevice.AndroidPhone:
                    return new BuildProfile(product, device, XrRoute.ARCore, new[] { ARCoreLoader }, null, null, null,
                        "AR Foundation with ARCore.");
                case CompanionDevice.IPhone:
                    return new BuildProfile(product, device, XrRoute.ARKit, new[] { ARKitLoader }, null, null, null,
                        "AR Foundation with ARKit.");
                case CompanionDevice.MacOS:
                    return new BuildProfile(product, device, XrRoute.None, null, null, null, null,
                        "Desktop test build: no XR.");
                default:
                    throw new ArgumentException("Not a build device: " + device);
            }
        }

        /// <summary>All 18 release profiles, products in matrix order, then devices.</summary>
        public static IEnumerable<BuildProfile> All() =>
            DeviceCatalog.Products.SelectMany(p => DeviceCatalog.BuildDevices.Select(d => Get(p, d)));

        /// <summary>Every vendor package any route can add: a build removes those its own route does not use.</summary>
        public static IEnumerable<VendorPackage> AllVendorPackages() => new[] { PicoIntegrationSdk, MetaXrCoreSdk };

        public static string AppFolder(CompanionProduct product) => "Assets/Apps/" + product;

        /// <summary>A product's own scene list: one scene path per line, the first is the start scene.</summary>
        public static string ProductSceneListPath(CompanionProduct product) => AppFolder(product) + "/build-scenes.txt";

        /// <summary>The core session's minimal scene: the rig and an info panel.</summary>
        public static string MinimalScenePath(CompanionProduct product) => "Assets/Build/Scenes/" + product + "Minimal.unity";
    }
}
