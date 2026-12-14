using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Devices;

namespace Companion.Build
{
    /// <summary>
    /// The 21 builds: three products on seven devices. Each device has one XR route; the products differ only in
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

        /// <summary>
        /// XR Hands' joint subsystem (<c>HandTracking.featureId2</c>). Its old id, <c>…input.handtracking</c>, is the OpenXR
        /// package's Microsoft Hand Interaction profile since OpenXR 1.19, so a list that named it got no hand joints, no
        /// Meta hand aim and no HAND_TRACKING permission.
        /// </summary>
        public const string HandTrackingSubsystemFeature = "com.unity.openxr.feature.input.handtrackingsubsystem";

        /// <summary>The OpenXR package's Microsoft Hand Interaction profile: what <c>…input.handtracking</c> names in OpenXR 1.19.</summary>
        public const string MicrosoftHandInteractionFeature = "com.unity.openxr.feature.input.handtracking";

        static readonly string[] QuestFeatures =
        {
            "com.unity.openxr.feature.metaquest",
            "com.unity.openxr.feature.compositionlayers",
            "com.unity.openxr.feature.arfoundation-meta-session",
            "com.unity.openxr.feature.arfoundation-meta-camera",
            "com.unity.openxr.feature.input.oculustouch",
            "com.unity.openxr.feature.input.metaquestplus",
            "com.unity.openxr.feature.input.handinteraction",
            HandTrackingSubsystemFeature,
            "com.unity.openxr.feature.input.metahandtrackingaim",
        };

        /// <summary>
        /// The Aura: Android XR's support and session features, and hands. The Hand Interaction profile gives each hand its
        /// aim and pinch (the rig's rays), and Google's permission list asks no permission for it. XR Hands' joint
        /// subsystem and Meta's hand aim (the palm-up menu pinch) need HAND_TRACKING, which Android XR's manifest step adds
        /// for the joint subsystem and the app asks for at start (Companion.Capture's CaptureProfile). Hand features make
        /// <c>android.hardware.xr.input.hand_tracking</c> a required feature, which the Aura's puck reports. The Khronos
        /// Simple profile names no extension, so it adds no controller requirement. The see-through feature keeps the
        /// glasses from opening the app as VR with dimmed lenses (<see cref="SeeThroughFeature"/>).
        /// </summary>
        static readonly string[] AuraFeatures =
        {
            "com.unity.openxr.feature.androidxr-support",
            "com.unity.openxr.feature.arfoundation-androidxr-session",
            "com.unity.openxr.feature.input.handinteraction",
            "com.unity.openxr.feature.input.khrsimpleprofile",
            HandTrackingSubsystemFeature,
            "com.unity.openxr.feature.input.metahandtrackingaim",
            SeeThroughFeature,
        };

        /// <summary>
        /// The project's own OpenXR feature that asks for the additive blend mode on see-through glasses
        /// (Companion.Core.OpenXR's <c>SeeThroughDisplayFeature</c>). Without it Unity OpenXR takes the Aura runtime's first
        /// mode, opaque, and the Aura dims its lenses as for VR.
        /// </summary>
        public const string SeeThroughFeature = Companion.Core.OpenXR.SeeThroughDisplayFeature.FeatureId;

        public const string AndroidXrPlaneFeature = "com.unity.openxr.feature.arfoundation-androidxr-plane";
        public const string AndroidXrRaycastFeature = "com.unity.openxr.feature.arfoundation-androidxr-raycast";
        public const string AndroidXrOcclusionFeature = "com.unity.openxr.feature.arfoundation-androidxr-occlusion";
        /// <summary>
        /// Android XR's camera feature. The Aura build leaves it off. With it on and no AR Camera Manager running, it sets
        /// the opaque blend mode, which dims the Aura's lenses. Its only uses are passthrough, light estimation and
        /// dimming; it has no camera images (Unity's Android XR docs: no image capture).
        /// </summary>
        public const string AndroidXrCameraFeature = "com.unity.openxr.feature.arfoundation-androidxr-camera";

        /// <summary>
        /// Meta XR Core's own OpenXR feature. With the Meta SDK installed it supplies the OpenXR loader (OVRPlugin's), and
        /// Unity OpenXR then leaves its Khronos loader out; with the feature off both loaders reach Gradle, which stops
        /// on two <c>libopenxr_loader.so</c>. companion-scan-unity runs the same pair this way.
        /// </summary>
        public const string MetaXrFeature = "com.meta.openxr.feature.metaxr";

        public const string MetaCameraFeature = "com.unity.openxr.feature.arfoundation-meta-camera";
        public const string MetaPlaneFeature = "com.unity.openxr.feature.arfoundation-meta-plane";
        public const string MetaOcclusionFeature = "com.unity.openxr.feature.arfoundation-meta-occlusion";
        public const string MetaSessionFeature = "com.unity.openxr.feature.arfoundation-meta-session";
        public const string MetaRaycastFeature = "com.unity.openxr.feature.arfoundation-meta-raycast";
        public const string MetaBoundingBoxFeature = "com.unity.openxr.feature.arfoundation-meta-bounding-boxes";
        public const string MetaMeshFeature = "com.unity.openxr.feature.arfoundation-meta-mesh";

        /// <summary>
        /// The Editor-only feature that lets Unity's Meta providers read Meta XR Simulator's room (Companion.Build.XrSimulator).
        /// Only <see cref="MetaXrSimulatorRoom"/> lists it. No device or release build may have it on
        /// (<see cref="Companion.Build.XrSimulator.SimulatorRoomBuildGuard"/>).
        /// </summary>
        public const string SimulatorRoomFeatureId = Companion.Build.XrSimulator.SimulatorRoomFeature.FeatureId;

        /// <summary>
        /// What one product adds on one device. The scanner needs scene data and pins: planes and raycasts on Quest and
        /// on the Aura, and the Quest's CPU camera images (Meta OpenXR then adds the headset camera permissions). On Quest
        /// it also reads all of Space Setup (its bounding boxes and room mesh), keeps environment depth available, reads
        /// the display's refresh rates, and hears the runtime's performance notifications. The other apps leave these off,
        /// so their builds don't ask for scene or camera permissions they don't use.
        /// </summary>
        public static IEnumerable<string> ProductFeatures(CompanionProduct product, CompanionDevice device)
        {
            if (product != CompanionProduct.Scan) yield break;
            switch (device)
            {
                case CompanionDevice.Quest3:
                    yield return MetaPlaneFeature;
                    yield return "com.unity.openxr.feature.arfoundation-meta-raycast";
                    yield return "com.unity.openxr.feature.arfoundation-meta-bounding-boxes";
                    yield return "com.unity.openxr.feature.arfoundation-meta-mesh";
                    yield return MetaOcclusionFeature;
                    yield return "com.unity.openxr.feature.meta-display-utilities";
                    yield return "com.unity.openxr.feature.extension.performance_settings";
                    break;
                case CompanionDevice.XrealAura:
                    // Planes add SCENE_UNDERSTANDING_COARSE. Raycasts (depth hits as well as planes) and occlusion add
                    // SCENE_UNDERSTANDING_FINE. Occlusion is the environment depth that a keyframe carries, as on Quest. The
                    // app asks for all of them before its scene managers start. Never Android XR: Faces, which asks for
                    // eye and face tracking.
                    yield return AndroidXrPlaneFeature;
                    yield return AndroidXrRaycastFeature;
                    yield return AndroidXrOcclusionFeature;
                    break;
            }
        }

        public static IEnumerable<FeatureSetting> ProductFeatureSettings(CompanionProduct product, CompanionDevice device)
        {
            if (product != CompanionProduct.Scan || device != CompanionDevice.Quest3) yield break;
            // CPU images from the Quest's passthrough camera: without this the camera subsystem reports
            // SupportNotRequested and the scanner gets poses only. Needs minimum API 32, which the Quest profile sets.
            yield return new FeatureSetting(MetaCameraFeature, "cameraImageSupportEnabled", true);
            // Space Setup's own planes (XR_FB_scene): walls, floor, ceiling, door and window frames, table tops and couch
            // seats. The room-mesh provider gives finer walls but no furniture or openings, which the schematic map needs.
            // Named here, so a change of the package's default cannot change what a scan records.
            yield return FeatureSetting.Enum(MetaPlaneFeature, "m_PlaneProviderType", "XrFbScene");
            // The environment depth each keyframe carries (Companion.Capture.EnvironmentDepthCapture) leaves the person's
            // hands out: a hand held up in front of the lens reads as an object half a metre away. Where the runtime cannot
            // remove hands, the feature logs it and the setting does nothing.
            yield return new FeatureSetting(MetaOcclusionFeature, "m_EnableHandRemoval", true);
        }

        /// <summary>What reads a room in the simulator, as on a Scan build for Quest (no camera: the simulator offers none).</summary>
        static readonly string[] SimulatorRoomFeatures =
        {
            MetaSessionFeature,
            MetaPlaneFeature,
            MetaBoundingBoxFeature,
            MetaMeshFeature,
            MetaRaycastFeature,
            SimulatorRoomFeatureId,
        };

        static readonly string[] KhronosFeatures =
        {
            "com.unity.openxr.feature.input.khrsimpleprofile",
            "com.unity.openxr.feature.input.oculustouch",
            "com.unity.openxr.feature.input.handinteraction",
            "com.unity.openxr.feature.input.handtracking",
        };

        // Valve OpenXR Utilities 1.1.0 is resolved only for Compass on Steam Frame. Keep the Touch fallback
        // Valve exposes on Lepton, without enabling the Meta Quest feature group or its loader.
        public static readonly VendorPackage ValveOpenXR = new VendorPackage(
            "com.valvesoftware.openxr.utils",
            "https://github.com/ValveSoftware/Unity.git?path=com.valvesoftware.openxr.utils#7e842352310fc2cb458ac6b127ce1afc233173a1");
        static readonly string[] SteamFrameFeatures = { "com.unity.openxr.feature.input.oculustouch" };
        static readonly string[] CompassFrameFeatures =
        {
            "com.valvesoftware.openxr.utils.frame_controller",
            "com.valvesoftware.openxr.utils.validation",
        };

        /// <summary>
        /// The Quest 3's eye buffers: render scale 1.25 with 4x MSAA. Scale 1.0 is the runtime's default 1680x1760 per eye,
        /// below the display's own 2064x2208 (Meta: about 1.23 matches it), so 1.25 gives 2100x2200, about 56% more pixels
        /// than 1.0. Before this every Quest build ran at the URP mobile asset's 0.8 (1344x1408: 0.64 of the default's
        /// pixels, and under the Store's 85% floor, VRC.Quest.Performance.4) with no MSAA, so text, rays and pins looked soft
        /// and jagged. MSAA is cheap on the Quest's tiled GPU: the samples stay on chip and, with Meta Quest Support's
        /// Optimize Buffer Discards, need no memory. The scanner draws little (passthrough is the compositor's), so its
        /// GPU time stays well inside the 13.9 ms of a 72 Hz frame.
        /// </summary>
        public static readonly RenderQuality QuestRender = new RenderQuality(1.25f, 4);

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

        /// <summary>
        /// Standalone OpenXR profile for running the Unity Editor under Meta XR Simulator. It uses standard OpenXR
        /// controller and hand profiles while BuildIdentity selects the Quest 3 rig through an explicit editor env var.
        /// This profile is for simulation only and is not part of the release build matrix.
        /// </summary>
        public static BuildProfile MetaXrSimulator(CompanionProduct product) =>
            new BuildProfile(product, CompanionDevice.MacOS, XrRoute.KhronosOpenXR, new[] { OpenXRLoader }, null,
                KhronosFeatures, null, "Meta XR Simulator editor profile (simulation only): Standalone OpenXR with Quest 3 input profiles.");

        /// <summary>
        /// <see cref="MetaXrSimulator"/> and what reads the simulator's room: Meta's session, planes, bounding boxes, mesh and
        /// raycasts, with Space Setup's plane provider as on a Quest, and <see cref="SimulatorRoomFeatureId"/>, without which
        /// Unity's Meta providers report no plane or volume there. Simulation only, like the profile it extends.
        /// With <paramref name="metaXrFeature"/> it also lists <see cref="MetaXrFeature"/>, the Core SDK's own OpenXR feature,
        /// which XR Operator needs to register its tools (<see cref="XrConfigurator.ApplyMetaXrSimulatorRoom"/> asks for it
        /// only when the SDK is installed, since a listed feature that is not installed stops the configuration).
        /// </summary>
        public static BuildProfile MetaXrSimulatorRoom(CompanionProduct product, bool metaXrFeature = false) =>
            new BuildProfile(product, CompanionDevice.MacOS, XrRoute.KhronosOpenXR, new[] { OpenXRLoader }, null,
                KhronosFeatures.Concat(SimulatorRoomFeatures).Concat(metaXrFeature ? new[] { MetaXrFeature } : new string[0]), null,
                "Meta XR Simulator editor profile with the simulator's room (simulation only): Quest 3 input profiles, Meta's " +
                "session, planes, bounding boxes, mesh and raycasts, and the Editor-only room feature.",
                new[] { FeatureSetting.Enum(MetaPlaneFeature, "m_PlaneProviderType", "XrFbScene") });

        public static BuildProfile Create(CompanionProduct product, CompanionDevice device, XrRoute picoRoute, bool development = false)
        {
            switch (device)
            {
                case CompanionDevice.Quest3:
                    return new BuildProfile(product, device, XrRoute.MetaOpenXR, new[] { OpenXRLoader }, new[] { MetaFeatureSet },
                        QuestFeatures.Concat(ProductFeatures(product, device)).Concat(development ? new[] { MetaXrFeature } : new string[0]),
                        development ? new[] { MetaXrCoreSdk } : null,
                        development
                            ? "Meta Quest feature group: session and passthrough, Touch controllers and hands. Development: Meta XR Core SDK 209 with XR Operator."
                            : "Meta Quest feature group: session and passthrough, Touch controllers and hands. No Meta SDK, so no XR Operator.",
                        ProductFeatureSettings(product, device), QuestRender);
                case CompanionDevice.Pico4Pro:
                    if (picoRoute == XrRoute.PicoIntegration)
                        return new BuildProfile(product, device, XrRoute.PicoIntegration, new[] { PicoLoader }, null, null,
                            new[] { PicoIntegrationSdk }, "PICO Integration SDK 3.4.0, installed for this build only.");
                    return new BuildProfile(product, device, XrRoute.KhronosOpenXR, new[] { OpenXRLoader }, null,
                        KhronosFeatures, null, "OpenXR with the Khronos loader and standard profiles; no PICO code.");
                case CompanionDevice.XrealAura:
                    return new BuildProfile(product, device, XrRoute.AndroidXR, new[] { OpenXRLoader }, new[] { AndroidXRFeatureSet },
                        AuraFeatures.Concat(ProductFeatures(product, device)), null,
                        "Android XR feature group: support and session, hand interaction and joints, the additive blend mode " +
                        "(never Faces, which can crash the Aura).");
                case CompanionDevice.SteamFrame:
                    if (product == CompanionProduct.Compass)
                        return new BuildProfile(product, device, XrRoute.KhronosOpenXR, new[] { OpenXRLoader }, null,
                            SteamFrameFeatures.Concat(CompassFrameFeatures), new[] { ValveOpenXR },
                            "Steam Frame controllers and Lepton validation with Unity OpenXR and the Khronos loader.");
                    return new BuildProfile(product, device, XrRoute.KhronosOpenXR, new[] { OpenXRLoader }, null,
                        SteamFrameFeatures.Concat(ProductFeatures(product, device)), null,
                        "OpenXR with the Khronos loader and the Oculus Touch profile; Valve's Android route through Lepton, no vendor SDK.",
                        ProductFeatureSettings(product, device));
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

        /// <summary>All 21 release profiles, products in matrix order, then devices.</summary>
        public static IEnumerable<BuildProfile> All() =>
            DeviceCatalog.Products.SelectMany(p => DeviceCatalog.BuildDevices.Select(d => Get(p, d)));

        /// <summary>Every vendor package any route can add: a build removes those its own route does not use.</summary>
        public static IEnumerable<VendorPackage> AllVendorPackages() => new[] { PicoIntegrationSdk, MetaXrCoreSdk, ValveOpenXR };

        public static string AppFolder(CompanionProduct product) => "Assets/Apps/" + product;

        /// <summary>A product's own scene list: one scene path per line, the first is the start scene.</summary>
        public static string ProductSceneListPath(CompanionProduct product) => AppFolder(product) + "/build-scenes.txt";

        /// <summary>The core session's minimal scene: the rig and an info panel.</summary>
        public static string MinimalScenePath(CompanionProduct product) => "Assets/Build/Scenes/" + product + "Minimal.unity";
    }
}
