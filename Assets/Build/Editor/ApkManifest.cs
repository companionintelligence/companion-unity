using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Companion.Core.Devices;

namespace Companion.Build
{
    /// <summary>
    /// What an APK's manifest declares, as <c>aapt2 dump badging</c> prints it: the SDK levels, the permissions, and the
    /// features it requires or only uses. The builder reads it after an Android build, records it, and checks it against
    /// <see cref="ManifestExpectations"/>.
    /// </summary>
    public sealed class ApkManifest
    {
        public string PackageName { get; private set; }
        public int? VersionCode { get; private set; }
        public string VersionName { get; private set; }
        public bool Debuggable { get; private set; }
        public int? MinSdk { get; private set; }
        public int? TargetSdk { get; private set; }
        public string LaunchableActivity { get; private set; }
        public bool HasPicoSdkVersion { get; private set; }
        public List<string> Permissions { get; } = new List<string>();
        /// <summary>Features the APK requires (<c>uses-feature</c>, required true).</summary>
        public List<string> RequiredFeatures { get; } = new List<string>();
        /// <summary>Features the APK uses but does not require (<c>uses-feature-not-required</c>).</summary>
        public List<string> OptionalFeatures { get; } = new List<string>();

        /// <summary>True when badging was read: an empty manifest means aapt2 was not found or failed.</summary>
        public bool IsRead => PackageName != null;

        public bool Requires(string feature) => RequiredFeatures.Contains(feature);

        internal static ApkManifest ParseBundleXml(XElement root)
        {
            XNamespace android = "http://schemas.android.com/apk/res/android";
            var sdk = root.Element("uses-sdk");
            var result = new ApkManifest
            {
                PackageName = (string)root.Attribute("package"),
                VersionCode = (int?)root.Attribute(android + "versionCode"),
                VersionName = (string)root.Attribute(android + "versionName"),
                Debuggable = (bool?)root.Element("application")?.Attribute(android + "debuggable") ?? false,
                MinSdk = (int?)sdk?.Attribute(android + "minSdkVersion"),
                TargetSdk = (int?)sdk?.Attribute(android + "targetSdkVersion")
            };
            foreach (var permission in root.Elements("uses-permission"))
                AddOnce(result.Permissions, (string)permission.Attribute(android + "name"));
            foreach (var feature in root.Elements("uses-feature"))
                AddOnce((bool?)feature.Attribute(android + "required") == false ? result.OptionalFeatures : result.RequiredFeatures,
                        (string)feature.Attribute(android + "name"));
            return result;
        }

        /// <summary>Parses <c>aapt2 dump badging</c> output.</summary>
        public static ApkManifest ParseBadging(string text)
        {
            var manifest = new ApkManifest();
            foreach (string raw in (text ?? string.Empty).Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("package:", StringComparison.Ordinal))
                {
                    manifest.PackageName = Quoted(line, "name");
                    manifest.VersionName = Quoted(line, "versionName");
                    if (int.TryParse(Quoted(line, "versionCode"), out int version)) manifest.VersionCode = version;
                }
                else if (line.StartsWith("application-debuggable", StringComparison.Ordinal)) manifest.Debuggable = true;
                // aapt2 prints minSdkVersion; the older aapt printed sdkVersion.
                else if (line.StartsWith("minSdkVersion:", StringComparison.Ordinal) || line.StartsWith("sdkVersion:", StringComparison.Ordinal))
                    manifest.MinSdk = Number(line);
                else if (line.StartsWith("targetSdkVersion:", StringComparison.Ordinal)) manifest.TargetSdk = Number(line);
                else if (line.StartsWith("launchable-activity:", StringComparison.Ordinal)) manifest.LaunchableActivity = Quoted(line, "name");
                else if (line.StartsWith("meta-data:", StringComparison.Ordinal))
                {
                    string name = Quoted(line, "name");
                    string value = Quoted(line, "value");
                    if ((name == "pvr.sdk.version" && !string.IsNullOrWhiteSpace(value)) ||
                        (name == "pxr.sdk.version_code" && int.TryParse(value, out int code) && code > 0))
                        manifest.HasPicoSdkVersion = true;
                }
                else if (line.StartsWith("uses-permission:", StringComparison.Ordinal)) AddOnce(manifest.Permissions, Quoted(line, "name"));
                else if (line.StartsWith("uses-feature-not-required:", StringComparison.Ordinal)) AddOnce(manifest.OptionalFeatures, Quoted(line, "name"));
                else if (line.StartsWith("uses-feature:", StringComparison.Ordinal)) AddOnce(manifest.RequiredFeatures, Quoted(line, "name"));
            }
            return manifest;
        }

        /// <summary>One line per part, for the build record and the log.</summary>
        public string Describe() =>
            "minSdk " + (MinSdk?.ToString() ?? "?") + ", targetSdk " + (TargetSdk?.ToString() ?? "?") + "; " +
            Permissions.Count + " permissions; requires " + (RequiredFeatures.Count == 0 ? "no features" : string.Join(", ", RequiredFeatures)) +
            (OptionalFeatures.Count == 0 ? "" : "; uses " + string.Join(", ", OptionalFeatures));

        static void AddOnce(List<string> list, string value)
        {
            if (!string.IsNullOrEmpty(value) && !list.Contains(value)) list.Add(value);
        }

        /// <summary>The value of <c>key='value'</c> on a badging line, or null.</summary>
        internal static string Quoted(string line, string key)
        {
            string marker = key + "='";
            int start = line.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0) return null;
            start += marker.Length;
            int end = line.IndexOf('\'', start);
            return end < 0 ? null : line.Substring(start, end - start);
        }

        static int? Number(string line)
        {
            int colon = line.IndexOf(':');
            string value = colon < 0 ? line : line.Substring(colon + 1);
            value = value.Trim().Trim('\'');
            return int.TryParse(value, out int n) ? n : (int?)null;
        }
    }

    /// <summary>
    /// What one build's manifest must declare and must not, so a build whose manifest would stop its own features on the
    /// device fails at build time. These checks cover Scan on the Aura and Android phones, and Compass with PICO Integration.
    /// </summary>
    public sealed class ManifestExpectations
    {
        public const string Camera = "android.permission.CAMERA";
        public const string Internet = "android.permission.INTERNET";
        public const string RecordAudio = "android.permission.RECORD_AUDIO";
        public const string SceneCoarse = "android.permission.SCENE_UNDERSTANDING_COARSE";
        public const string SceneFine = "android.permission.SCENE_UNDERSTANDING_FINE";
        public const string HandTracking = "android.permission.HAND_TRACKING";
        public const string OpenXrPermission = "org.khronos.openxr.permission.OPENXR";
        public const string OpenXrFeature = "android.software.xr.api.openxr";
        public const string ControllerFeature = "android.hardware.xr.input.controller";
        public const string HandTrackingFeature = "android.hardware.xr.input.hand_tracking";
        public const string ArCoreFeature = "android.hardware.camera.ar";

        /// <summary>The Aura's puck runs Android 14 (API 34), read over adb on 2026-11-24.</summary>
        public const int AuraApiLevel = 34;

        /// <summary>The phones' minSdk: the lowest Unity 6.5 and later build for.</summary>
        public const int PhoneMinSdk = 26;

        public string[] Permissions { get; private set; } = new string[0];
        public string[] AbsentPermissions { get; private set; } = new string[0];
        public string[] RequiredFeatures { get; private set; } = new string[0];
        /// <summary>Features that may be declared, but not as required: the device lacks them, or the app copes without.</summary>
        public string[] NotRequiredFeatures { get; private set; } = new string[0];
        /// <summary>The highest minSdk at which the APK still installs on the device, or null for no limit.</summary>
        public int? MaxMinSdk { get; private set; }
        public bool RequirePicoSdkVersion { get; private set; }

        public bool IsEmpty => Permissions.Length == 0 && AbsentPermissions.Length == 0 && RequiredFeatures.Length == 0 &&
                               NotRequiredFeatures.Length == 0 && MaxMinSdk == null && !RequirePicoSdkVersion;

        public static ManifestExpectations None => new ManifestExpectations();

        public static ManifestExpectations For(BuildProfile profile, bool juneStore = false, bool preview = false)
        {
            if (profile?.Product == CompanionProduct.Compass && profile.Route == XrRoute.PicoIntegration)
                return new ManifestExpectations
                {
                    MaxMinSdk = 29,
                    RequirePicoSdkVersion = true,
                    AbsentPermissions = ProductPermissionPatcher.Removed(profile.Product, profile.Route),
                };
            if (juneStore && profile?.Product == CompanionProduct.Avatar)
            {
                bool aura = profile.Device == CompanionDevice.XrealAura;
                return new ManifestExpectations
                {
                    Permissions = preview ? new[] { Internet } : new[] { Internet, RecordAudio },
                    AbsentPermissions = preview ? new[] { RecordAudio } : Array.Empty<string>(),
                    RequiredFeatures = aura ? new[] { OpenXrFeature } : Array.Empty<string>(),
                    NotRequiredFeatures = aura ? new[] { ControllerFeature, ArCoreFeature } : Array.Empty<string>(),
                    MaxMinSdk = aura ? (int?)AuraApiLevel : null
                };
            }
            if (profile == null || profile.Product != CompanionProduct.Scan) return None;
            switch (profile.Device)
            {
                case CompanionDevice.XrealAura:
                    return new ManifestExpectations
                    {
                        // CAMERA: WebCamTexture (camera 0). Scene understanding: planes, raycasts, depth. HAND_TRACKING: XR
                        // Hands. Each is a runtime permission the app asks for; an undeclared one is refused without asking.
                        Permissions = new[] { Camera, Internet, SceneCoarse, SceneFine, HandTracking, OpenXrPermission },
                        // The scanner records no audio; it does not track eyes or faces; it is not a Quest build.
                        AbsentPermissions = new[]
                        {
                            RecordAudio, "android.permission.EYE_TRACKING_COARSE", "android.permission.EYE_TRACKING_FINE",
                            "android.permission.FACE_TRACKING", "com.oculus.permission.USE_SCENE", "horizonos.permission.HEADSET_CAMERA",
                        },
                        RequiredFeatures = new[] { OpenXrFeature },
                        // The Aura has no XR controllers, eye or face tracking, and no ARCore. It is not known to declare
                        // android.hardware.camera; its features list a front camera.
                        NotRequiredFeatures = new[]
                        {
                            ControllerFeature, "android.hardware.xr.input.eye_tracking", "android.hardware.xr.input.face_tracking",
                            ArCoreFeature, "android.hardware.camera", "android.hardware.camera.autofocus",
                        },
                        MaxMinSdk = AuraApiLevel,
                    };
                case CompanionDevice.AndroidPhone:
                    return new ManifestExpectations
                    {
                        Permissions = new[] { Camera, Internet },
                        AbsentPermissions = new[] { RecordAudio, SceneCoarse, SceneFine, HandTracking, OpenXrPermission, "com.oculus.permission.USE_SCENE" },
                        // ARCore is set to Required (Assets/XR/Settings/ARCoreSettings.asset): the AR camera feature is required.
                        RequiredFeatures = new[] { ArCoreFeature },
                        NotRequiredFeatures = new[] { OpenXrFeature, HandTrackingFeature, ControllerFeature },
                        // Unity 6.5 and later build for API 26 and up (ARCore alone would allow 24): Android 8.0.
                        MaxMinSdk = PhoneMinSdk,
                    };
                default:
                    return None;
            }
        }

        /// <summary>The ways <paramref name="manifest"/> misses these expectations; empty when it meets them.</summary>
        public List<string> Check(ApkManifest manifest)
        {
            var problems = new List<string>();
            if (IsEmpty) return problems;
            if (manifest == null || !manifest.IsRead)
            {
                problems.Add("the APK's manifest could not be read (is aapt2 in the Android SDK's build-tools?)");
                return problems;
            }
            foreach (string p in Permissions.Where(p => !manifest.Permissions.Contains(p)))
                problems.Add("missing permission " + p);
            foreach (string p in AbsentPermissions.Where(p => manifest.Permissions.Contains(p)))
                problems.Add("unexpected permission " + p);
            foreach (string f in RequiredFeatures.Where(f => !manifest.Requires(f)))
                problems.Add("feature " + f + " is not declared as required");
            foreach (string f in NotRequiredFeatures.Where(manifest.Requires))
                problems.Add("feature " + f + " is required, but the device lacks it or the app copes without it");
            if (MaxMinSdk.HasValue && (!manifest.MinSdk.HasValue || manifest.MinSdk.Value > MaxMinSdk.Value))
                problems.Add("minSdk " + (manifest.MinSdk?.ToString() ?? "unknown") + " is above " + MaxMinSdk.Value);
            if (RequirePicoSdkVersion && !manifest.HasPicoSdkVersion)
                problems.Add("PICO Integration did not provide pvr.sdk.version or pxr.sdk.version_code");
            return problems;
        }
    }
}
