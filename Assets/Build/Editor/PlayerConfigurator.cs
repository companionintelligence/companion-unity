using System;
using System.Globalization;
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
            product == CompanionProduct.Compass ? "Companion Compass uses your location to place your places and memories around you." : string.Empty;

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

        /// <summary>Google Play asks phone apps and their updates for target API 36 (Android 16).</summary>
        public const int PhoneTargetSdk = 36;

        /// <summary>The highest version code Google Play takes.</summary>
        public const int MaxVersionCode = 2100000000;

        public static void Apply(BuildProfile profile, bool development)
        {
            PlayerSettings.companyName = "Companion Intelligence";
            PlayerSettings.productName = profile.ProductName;
            PlayerSettings.SetApplicationIdentifier(profile.NamedTarget, profile.ApplicationId);
            PlayerSettings.colorSpace = ColorSpace.Linear;
            // Release builds refuse plain http at Unity's own transport too, not only in CleartextPolicy.
            PlayerSettings.insecureHttpOption = development ? InsecureHttpOption.DevelopmentOnly : InsecureHttpOption.NotAllowed;

            var icon = AssetDatabase.LoadAssetAtPath<Texture2D>(profile.IconPath);
            if (icon != null) PlayerSettings.SetIcons(NamedBuildTarget.Unknown, new[] { icon }, IconKind.Any);
            else Debug.LogWarning("[Companion.Build] No icon at " + profile.IconPath + "; run Companion.Build.CLI.Setup.");

            switch (profile.Target)
            {
                case BuildTarget.Android: ApplyAndroid(profile); break;
                case BuildTarget.iOS: ApplyIos(profile, development); break;
                case BuildTarget.StandaloneOSX: ApplyMac(profile); break;
            }
        }

        static void ApplyAndroid(BuildProfile profile)
        {
            var target = NamedBuildTarget.Android;
            var traits = profile.Traits;
            PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            int? versionCode = VersionCode(Environment.GetEnvironmentVariable(IosProject.BuildNumberVariable));
            if (versionCode.HasValue) PlayerSettings.Android.bundleVersionCode = versionCode.Value;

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
                default:
                    // ARCore itself needs API 24, but Unity 6.5 and later build for API 26 and up and raise a lower value
                    // ("Minimum supported Android API level is 26", seen in a 6000.6.10f1 build on 2026-11-30).
                    SetSdk(26, PhoneTargetSdk);
                    break;
            }

            if (traits.IsHeadset)
            {
                PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
                PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.GameActivity;
                PlayerSettings.stereoRenderingPath = StereoRenderingPath.Instancing;
                PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            }
            else
            {
                // ARCore's camera background is best trodden on OpenGL ES 3 with the classic activity.
                PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
                PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.Activity;
                AllowAllOrientations();
            }
        }

        /// <summary>
        /// An Android build's version code from <see cref="IosProject.BuildNumberVariable"/> (<c>-buildNumber</c>), or null
        /// without one, when Player Settings' own stays. Throws, failing the build, on anything but a whole number from 1 to
        /// <see cref="MaxVersionCode"/>: a store takes each code once, so a number dropped in silence would repeat one.
        /// </summary>
        internal static int? VersionCode(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int code) && code >= 1 && code <= MaxVersionCode)
                return code;
            throw new InvalidOperationException(IosProject.BuildNumberVariable + " (" + CLI.BuildNumberArgument + ") must be a whole " +
                                                "number from 1 to " + MaxVersionCode + " for an Android build, not '" + value.Trim() + "'.");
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
            // CFBundleVersion: the given build number, else Player Settings' own (0 in this project).
            string number = Environment.GetEnvironmentVariable(IosProject.BuildNumberVariable);
            if (!string.IsNullOrWhiteSpace(number))
            {
                if (!IosProject.IsVersion(number))
                    throw new InvalidOperationException(IosProject.BuildNumberVariable + " must be one to three numbers that are not all " +
                                                        "zero for a macOS build, not '" + number.Trim() + "'.");
                PlayerSettings.macOS.buildNumber = number.Trim();
            }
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
