using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
#if UNITY_IOS
using UnityEditor.iOS.Xcode;
#endif

namespace Companion.Avatar.EditorTools
{
    /// <summary>
    /// What an iOS build of Companion Avatar needs beyond the builder's settings (all three apps build from one project, so
    /// the other two get none of this):
    /// <list type="bullet">
    /// <item>sound from the loudspeaker once the microphone is used: Player Settings' "Force iOS Speakers When Recording".
    /// It has no scripting property, and without it iOS can play a recording app's replies from the earpiece;</item>
    /// <item>a build number, which App Store Connect takes once per version: <see cref="BuildNumberVariable"/> in the
    /// builder's environment, else <see cref="FirstBuildNumber"/>. The version is the project's
    /// (<c>PlayerSettings.bundleVersion</c>);</item>
    /// <item>Info.plist: <c>ITSAppUsesNonExemptEncryption</c> false (the app encrypts only with the system's HTTPS), and why
    /// it may reach the local network (a server the user sets can be on it);</item>
    /// <item>the app's own privacy manifest, <see cref="PrivacyManifest"/>, beside Unity's two for its engine.</item>
    /// </list>
    /// A build is the avatar's when its application id is the avatar's. The builder puts Player Settings back afterwards.
    /// </summary>
    public sealed class AvatarBuildHooks : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public const string ApplicationId = "com.companionintelligence.avatar.unity";
        public const string BuildNumberVariable = "COMPANION_BUILD_NUMBER";
        public const string FirstBuildNumber = "1";
        /// <summary>The serialized Player Setting's name, as in ProjectSettings.asset.</summary>
        public const string SpeakerSetting = "Force IOS Speakers When Recording";
        public const string PrivacyManifest = "Assets/Apps/Avatar/Editor/iOS/PrivacyInfo.xcprivacy";
        public const string EncryptionKey = "ITSAppUsesNonExemptEncryption";
        public const string LocalNetworkKey = "NSLocalNetworkUsageDescription";

        public const string LocalNetworkUsage =
            "Companion Avatar connects to the language model and speech servers you set, which may be on your local network.";

        public int callbackOrder => 60;

        public static bool IsAvatarIosBuild(BuildTarget target) =>
            target == BuildTarget.iOS && PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.iOS) == ApplicationId;

        /// <summary>
        /// The build number for <paramref name="value"/> (the environment's): <see cref="FirstBuildNumber"/> when unset.
        /// False when it is not one to three numbers with periods between them, which is all Apple takes.
        /// </summary>
        public static bool TryBuildNumber(string value, out string number)
        {
            number = string.IsNullOrWhiteSpace(value) ? FirstBuildNumber : value.Trim();
            return Regex.IsMatch(number, @"^[0-9]+(\.[0-9]+){0,2}$");
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            if (!IsAvatarIosBuild(report.summary.platform)) return;
            if (!TryBuildNumber(Environment.GetEnvironmentVariable(BuildNumberVariable), out string number))
                throw new BuildFailedException(BuildNumberVariable + " must be one to three numbers, such as 7 or 1.2.0.");
            PlayerSettings.iOS.buildNumber = number;
            using (var settings = new SerializedObject(Unsupported.GetSerializedAssetInterfaceSingleton("PlayerSettings")))
            {
                SerializedProperty speaker = settings.FindProperty(SpeakerSetting);
                if (speaker == null) throw new BuildFailedException("Player Settings has no \"" + SpeakerSetting + "\" in this editor.");
                speaker.boolValue = true;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }
            Debug.Log("[Avatar] iOS " + PlayerSettings.bundleVersion + " (" + number + "): " + SpeakerSetting + " is on.");
        }

        public void OnPostprocessBuild(BuildReport report)
        {
#if UNITY_IOS
            if (!IsAvatarIosBuild(report.summary.platform)) return;
            string export = report.summary.outputPath;
            string plistPath = Path.Combine(export, "Info.plist");
            if (!File.Exists(plistPath)) return; // the build failed before it exported
            var plist = new PlistDocument();
            plist.ReadFromFile(plistPath);
            plist.root.SetBoolean(EncryptionKey, false);
            plist.root.SetString(LocalNetworkKey, LocalNetworkUsage);
            plist.WriteToFile(plistPath);

            // Into the app target's resources, so it is at the root of the .app, where Apple reads it.
            const string inExport = "MainApp/PrivacyInfo.xcprivacy";
            File.Copy(PrivacyManifest, Path.Combine(export, inExport), true);
            string projectPath = PBXProject.GetPBXProjectPath(export);
            var project = new PBXProject();
            project.ReadFromFile(projectPath);
            string app = project.GetUnityMainTargetGuid();
            string file = project.AddFile(inExport, inExport, PBXSourceTree.Source);
            project.AddFileToBuildSection(app, project.GetResourcesBuildPhaseByTarget(app), file);
            project.WriteToFile(projectPath);
            Debug.Log("[Avatar] Added the privacy manifest, " + EncryptionKey + " and " + LocalNetworkKey + " to " + export + ".");
#endif
        }
    }

    /// <summary>
    /// Says in an Android build of the avatar that Bluetooth is welcome but not needed. Unity declares the BLUETOOTH
    /// permission with its microphone support, for a headset's microphone and speakers, and Android then takes Bluetooth
    /// for hardware the app requires: a store would not offer the app to a device without it. The microphone in the device
    /// is enough to talk, or typing.
    /// </summary>
    public sealed class AvatarBluetoothPatcher : IPostGenerateGradleAndroidProject
    {
        public const string Feature = "android.hardware.bluetooth";
        private const string Android = "http://schemas.android.com/apk/res/android";

        public int callbackOrder => 1100;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            if (PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android) != AvatarBuildHooks.ApplicationId) return;
            string manifest = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (File.Exists(manifest) && Patch(manifest)) Debug.Log("[Avatar] Declared " + Feature + " as not required.");
        }

        /// <summary>Declares the feature as not required; false when the manifest says so already.</summary>
        public static bool Patch(string manifestPath)
        {
            XNamespace android = Android;
            XDocument manifest = XDocument.Load(manifestPath);
            XElement feature = manifest.Root.Elements("uses-feature").FirstOrDefault(e => (string)e.Attribute(android + "name") == Feature);
            if (feature != null && (string)feature.Attribute(android + "required") == "false") return false;
            if (feature == null)
            {
                feature = new XElement("uses-feature", new XAttribute(android + "name", Feature));
                manifest.Root.Add(feature);
            }
            feature.SetAttributeValue(android + "required", "false");
            manifest.Save(manifestPath);
            return true;
        }
    }

    // The Android app packages the final APK, so configure the launcher as well as Unity's library.
    public sealed class PocketModelPackaging : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 1110;
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string launch = Path.Combine(path, "src", "main", "assets", "Pocket", "launch.txt");
            // A Gradle export can be reused for a later player without Pocket.
            if (File.Exists(launch)) File.Delete(launch);
            if (!File.Exists("Assets/StreamingAssets/Pocket/model.gguf")) return;
            string catalog = "Assets/Apps/Avatar/Resources/PocketData/catalog.json";
            if (File.Exists(catalog)) WriteLaunchPrompts(launch, File.ReadAllText(catalog));
            foreach (var folder in new[] { path, Path.Combine(path, "..", "launcher") })
            {
                var gradle = Path.Combine(folder, "build.gradle");
                if (File.Exists(gradle)) KeepUncompressed(gradle);
            }
        }

        // Signed APK assets contain only the shipped persona prompts. One Base64
        // line per catalog index preserves UTF-8 and embedded line breaks exactly.
        public static void WriteLaunchPrompts(string output, string catalog)
        {
            var people = JsonUtility.FromJson<PocketAvatarClient.Catalog>(catalog)?.characters;
            if (people == null || people.Length == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            var utf8 = new System.Text.UTF8Encoding(false);
            File.WriteAllLines(output, people.Select(person =>
                Convert.ToBase64String(utf8.GetBytes(PocketDeviceBrain.Prompt(person.name, "")))), utf8);
        }

        public static void KeepUncompressed(string gradle)
        {
            string current = File.ReadAllText(gradle);
            // IL2CPP reads global-metadata.dat before managed code can run. Keep the
            // metadata available directly from the APK alongside the local models.
            foreach (var extension in new[] { "gguf", "voskpack", "dat" })
            {
                string setting = "android { androidResources { noCompress += '" + extension + "' } }";
                if (!current.Contains(setting))
                    File.AppendAllText(gradle, "\n" + setting + "\n");
            }
        }
    }
}
