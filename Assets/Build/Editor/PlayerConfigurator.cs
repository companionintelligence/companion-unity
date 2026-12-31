using System;
using System.IO;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;

namespace Companion.Build
{
    /// <summary>
    /// The iOS permission texts, per product. Each app's session owns its wording: send changes to the core session.
    /// ARKit needs the camera text in every product, since the AR camera runs whatever the app does with it.
    /// </summary>
    public static class UsageText
    {
        public static string Camera(CompanionProduct product)
        {
            switch (product)
            {
                case CompanionProduct.Scan: return "Companion Scan uses the camera to capture the room you scan and send it to your Scan server.";
                case CompanionProduct.Avatar: return "Companion Avatar uses the camera to show your companion in your room.";
                case CompanionProduct.Compass: return "Companion Compass uses the camera to show places and memories around you.";
                default: return "This app uses the camera for augmented reality.";
            }
        }

        /// <summary>
        /// Compass's only. Location code reaches only Compass's players: the geo package's location sources
        /// (Companion.Geo.Unity) and its iOS plug-in carry the Compass product define as a constraint (see
        /// ProductPlugins), and no product uses Unity's own location service (UNITY_USES_LOCATION is 0 in every Xcode
        /// project). So Scan and Avatar carry no location purpose string.
        /// </summary>
        public static string Location(CompanionProduct product) =>
            product == CompanionProduct.Compass
                ? "Companion Compass uses your location to label the places and memories around you. It sends a rounded position to Wikipedia " +
                  "and OpenStreetMap to find places, and your position to your own Memory if you connect one. If you ask for a walking " +
                  "route, it sends your position and the destination to a routing service."
                : string.Empty;

        /// <summary>
        /// The avatar's only. The other apps leave the microphone out of their players (see ProductAssemblyFilter), so
        /// they carry no microphone purpose string; if code that uses the microphone reaches them, Unity stops the iOS or
        /// macOS build and says so.
        /// </summary>
        public static string Microphone(CompanionProduct product) =>
            product == CompanionProduct.Avatar ? "Companion Avatar uses the microphone when you talk to your companion." : string.Empty;
    }

    /// <summary>Player Settings for one build: ids, name, icon, and each platform's SDK, graphics and permissions.</summary>
    public static class PlayerConfigurator
    {
        /// <summary>The Apple team that signs iOS builds, from the environment. Without it Xcode asks for one.</summary>
        public const string AppleTeamVariable = "COMPANION_IOS_TEAM_ID";

        public static void Apply(BuildProfile profile, bool development, ReleaseOptions release = null)
        {
            if (release?.VersionName != null) PlayerSettings.bundleVersion = release.VersionName;
            PlayerSettings.companyName = "Companion Intelligence";
            PlayerSettings.productName = profile.ProductName;
            PlayerSettings.SetApplicationIdentifier(profile.NamedTarget, profile.ApplicationId);
            PlayerSettings.colorSpace = ColorSpace.Linear;
            // Release builds refuse plain http at Unity's own transport too, not only in CleartextPolicy.
            PlayerSettings.insecureHttpOption = development ? InsecureHttpOption.DevelopmentOnly : InsecureHttpOption.NotAllowed;

            var icon = AssetDatabase.LoadAssetAtPath<Texture2D>(profile.IconPath);
            if (icon != null)
            {
                PlayerSettings.SetIcons(NamedBuildTarget.Unknown, new[] { icon }, IconKind.Any);
                // Android does not use the default icon: see AdaptiveIcon.
                if (profile.Target == BuildTarget.Android) AdaptiveIcon.Apply(profile.IconPath, icon);
            }
            else Debug.LogWarning("[Companion.Build] No icon at " + profile.IconPath + "; run Companion.Build.CLI.Setup.");

            switch (profile.Target)
            {
                case BuildTarget.Android: ApplyAndroid(profile, release?.VersionCode); break;
                case BuildTarget.iOS: ApplyIos(profile, development); break;
                case BuildTarget.StandaloneOSX: ApplyMac(profile); break;
            }
        }

        // Horizon rejects both the project's preferExternal default and an omitted installLocation, for every app
        // (https://developers.meta.com/horizon/resources/publish-mobile-manifest/). The other stores ask for no value.
        internal static AndroidPreferredInstallLocation InstallLocation(BuildProfile profile, AndroidPreferredInstallLocation current) =>
            profile.Device == CompanionDevice.Quest3
                ? AndroidPreferredInstallLocation.Auto
                : current;

        // PICO Integration 3.4.0 rejects GameActivity in its Unity 2023.1+ build validator.
        internal static AndroidApplicationEntry AndroidEntry(BuildProfile profile) =>
            profile.Traits.IsHeadset && !(profile.Product == CompanionProduct.Compass && profile.Route == XrRoute.PicoIntegration)
                ? AndroidApplicationEntry.GameActivity
                : AndroidApplicationEntry.Activity;

        // The previous Compass store candidate used code 2. Keep a higher code of the project's, and take -versionCode as given.
        internal static int AndroidVersionCode(BuildProfile profile, int current, int? given = null) =>
            given ?? (profile.Product == CompanionProduct.Compass && profile.Route == XrRoute.PicoIntegration
                ? Math.Max(current, 3)
                : current);

        static void ApplyAndroid(BuildProfile profile, int? versionCode)
        {
            var target = NamedBuildTarget.Android;
            var traits = profile.Traits;
            PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.Android.applicationEntry = AndroidEntry(profile);
            PlayerSettings.Android.bundleVersionCode = AndroidVersionCode(profile, PlayerSettings.Android.bundleVersionCode, versionCode);
            PlayerSettings.Android.preferredInstallLocation = InstallLocation(profile, PlayerSettings.Android.preferredInstallLocation);
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);

            switch (profile.Device)
            {
                case CompanionDevice.Quest3:
                    // The Meta Horizon Store asks for target API 34 exactly.
                    SetSdk(32, 34);
                    break;
                case CompanionDevice.Pico4Pro:
                    // PICO OS 5 is Android 10 (API 29).
                    SetSdk(29, 34);
                    break;
                case CompanionDevice.XrealAura:
                    // The Aura's puck runs Android 14 (API 34, read over adb on 2026-11-24). Android XR's validation wants at
                    // least 26 on Unity 6.5 and later, and Google's Unity set-up page asks for 24, for the OpenXR loader.
                    // XREAL's Android Studio guide says minSdk 35, which would not install on an API 34 puck, so the
                    // minimum stays at 30, as in the Aura scaffold. The target is the newest installed SDK.
                    SetSdk(30, 0);
                    // Unity's Android XR set-up: a resizeable activity, so system dialogs such as permission prompts can
                    // show. Run Without Focus is needed too: without it, a Tracked Pose Driver (the rig's head and hands)
                    // can lock content to the head when the app loses focus.
                    PlayerSettings.Android.resizeableActivity = true;
                    PlayerSettings.runInBackground = true;
                    break;
                case CompanionDevice.SteamFrame:
                    // Valve's Unity guide: a minimum of Android 10 (API 29) or 11 (API 30), and Automatic as the target.
                    SetSdk(29, 0);
                    break;
                default:
                    // ARCore itself needs API 24, but Unity 6.5 and later build for API 26 and up and raise a lower value
                    // ("Minimum supported Android API level is 26", seen in a 6000.6.10f1 build on 2026-11-30).
                    SetSdk(26, 0);
                    break;
            }

            if (traits.IsHeadset)
            {
                PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
                PlayerSettings.stereoRenderingPath = StereoRenderingPath.Instancing;
                PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            }
            else
            {
                // ARCore's camera background is best trodden on OpenGL ES 3 with the classic activity.
                PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
                AllowAllOrientations();
            }
        }

        static void SetSdk(int min, int target)
        {
            PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)min;
            PlayerSettings.Android.targetSdkVersion = target == 0 ? AndroidSdkVersions.AndroidApiLevelAuto : (AndroidSdkVersions)target;
        }

        static void AllowAllOrientations()
        {
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            PlayerSettings.allowedAutorotateToPortrait = true;
            PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true;
            PlayerSettings.allowedAutorotateToLandscapeRight = true;
        }

        static void ApplyIos(BuildProfile profile, bool development)
        {
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.iOS, ScriptingImplementation.IL2CPP);
            PlayerSettings.iOS.targetOSVersionString = IosProject.MinimumVersion;
            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
            PlayerSettings.iOS.targetDevice = iOSTargetDevice.iPhoneAndiPad;
            PlayerSettings.iOS.cameraUsageDescription = UsageText.Camera(profile.Product);
            PlayerSettings.iOS.locationUsageDescription = UsageText.Location(profile.Product);
            PlayerSettings.iOS.microphoneUsageDescription = UsageText.Microphone(profile.Product);
            PlayerSettings.iOS.appleEnableAutomaticSigning = true;
            var team = Environment.GetEnvironmentVariable(AppleTeamVariable);
            if (!string.IsNullOrWhiteSpace(team)) PlayerSettings.iOS.appleDeveloperTeamID = team.Trim();
            ApplyIosVersion(development);
            AllowAllOrientations();
        }

        /// <summary>
        /// The version is the project's (Player Settings' bundleVersion, the same for the three apps); the build number is
        /// <see cref="IosProject.BuildNumberVariable"/>, else the project's commit count (<see cref="IosProject.TryVersionAndNumber"/>).
        /// Until 2026-12-02 every iPhone build was number 0. Throws, failing the build, on a version or number Apple refuses,
        /// or on a release build with no number to give; a development build without one is number 1, with a warning.
        /// </summary>
        static void ApplyIosVersion(bool development)
        {
            string version = PlayerSettings.bundleVersion;
            string root = Directory.GetParent(Application.dataPath)?.FullName ?? Directory.GetCurrentDirectory();
            string gitProblem = null;
            bool ok = IosProject.TryVersionAndNumber(version, Environment.GetEnvironmentVariable(IosProject.BuildNumberVariable),
                                                     () => IosProject.CommitCount(root, out gitProblem), development,
                                                     out string number, out string error, out string warning);
            if (gitProblem != null) Debug.LogWarning("[Companion.Build] Could not count the project's commits for the build number: " + gitProblem);
            if (!ok) throw new InvalidOperationException(error);
            if (warning != null) Debug.LogWarning("[Companion.Build] " + warning);
            PlayerSettings.iOS.buildNumber = number;
            // The avatar's own iOS step sets its build number from the same variable, else 1. Set here for the rest of this run
            // (CLI puts it back afterwards), it writes this number too.
            Environment.SetEnvironmentVariable(IosProject.BuildNumberVariable, number);
            Debug.Log("[Companion.Build] iOS " + IosProject.MinimumVersion + " and later, version " + version + " (" + number + ")");
        }

        static void ApplyMac(BuildProfile profile)
        {
            // The Mac IL2CPP module is not installed here; Mono builds the desktop test app.
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            // Player code that touches the camera or the microphone needs the texts, or the macOS build stops. Only the
            // avatar's player has microphone code.
            SetMacUsage("cameraUsageDescription", UsageText.Camera(profile.Product));
            SetMacUsage("microphoneUsageDescription", UsageText.Microphone(profile.Product));
        }

        static void SetMacUsage(string property, string text)
        {
            var info = typeof(PlayerSettings.macOS).GetProperty(property, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (info != null && info.CanWrite) info.SetValue(null, text);
            else Debug.LogWarning("[Companion.Build] PlayerSettings.macOS has no " + property + " in this editor.");
        }
    }
}
