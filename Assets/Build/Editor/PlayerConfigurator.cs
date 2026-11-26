using System;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;

namespace Companion.Build
{
    /// <summary>Player Settings for one build: ids, name, icon, and each platform's SDK, graphics and permissions.</summary>
    public static class PlayerConfigurator
    {
        /// <summary>The Apple team that signs iOS builds, from the environment. Without it Xcode asks for one.</summary>
        public const string AppleTeamVariable = "COMPANION_IOS_TEAM_ID";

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
                case BuildTarget.iOS: ApplyIos(profile); break;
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
                    // Android XR devices run Android 14; the Aura scaffold used 30 as the minimum.
                    SetSdk(30, 0);
                    break;
                default:
                    // ARCore needs API 24.
                    SetSdk(24, 0);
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

        static void ApplyIos(BuildProfile profile)
        {
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.iOS, ScriptingImplementation.IL2CPP);
            PlayerSettings.iOS.targetOSVersionString = "16.0";
            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
            PlayerSettings.iOS.targetDevice = iOSTargetDevice.iPhoneAndiPad;
            PlayerSettings.iOS.cameraUsageDescription = profile.ProductName + " uses the camera to place things in your room.";
            PlayerSettings.iOS.locationUsageDescription = profile.ProductName + " uses your location to place things around you.";
            PlayerSettings.iOS.microphoneUsageDescription = profile.ProductName + " uses the microphone when you talk to it.";
            PlayerSettings.iOS.appleEnableAutomaticSigning = true;
            var team = Environment.GetEnvironmentVariable(AppleTeamVariable);
            if (!string.IsNullOrWhiteSpace(team)) PlayerSettings.iOS.appleDeveloperTeamID = team.Trim();
            AllowAllOrientations();
        }

        static void ApplyMac(BuildProfile profile)
        {
            // The Mac IL2CPP module is not installed here; Mono builds the desktop test app.
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        }
    }
}
