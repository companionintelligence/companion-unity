using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>The profile being built by <see cref="CLI"/>, for the build callbacks. Null for other builds.</summary>
    public static class BuildContext
    {
        public static BuildProfile Current { get; internal set; }

        /// <summary>True while <see cref="CLI"/> makes a development build.</summary>
        public static bool Development { get; internal set; }

        /// <summary>
        /// The server addresses this build was asked to use, by service name (<c>-scanServerUrl</c>): written into the
        /// player's streaming assets as <see cref="Companion.Core.Settings.BuildOverrides.FileName"/>. Empty for none.
        /// </summary>
        public static IReadOnlyDictionary<string, string> Overrides { get; internal set; } = new Dictionary<string, string>();

        /// <summary>
        /// What went wrong in a post-build step, such as a macOS app that could not be signed again. Unity only logs an
        /// exception from a post-build callback and still reports the build as succeeded, so the steps list their problems
        /// here and <see cref="CLI"/> fails the build record for each. <see cref="CLI"/> empties it when a build starts and
        /// when it ends.
        /// </summary>
        internal static List<string> PostBuildProblems { get; } = new List<string>();
    }

    /// <summary>Local-only QR reader for Portal device grants. Unity reuses Gradle output across products.</summary>
    public sealed class PortalQrReader : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 55;
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var profile = BuildContext.Current;
            Install(path, profile != null && IsIn(profile));
        }

        /// <summary>Which builds carry the reader, and with it ZXing.</summary>
        internal static bool IsIn(BuildProfile profile) =>
            (profile.Product == CompanionProduct.Scan || profile.Product == CompanionProduct.Compass) &&
            (profile.Device == CompanionDevice.Quest3 || profile.Device == CompanionDevice.XrealAura);

        internal static void Install(string path, bool enabled)
        {
            string root = Path.Combine(path, "src/main/java/com/companionintelligence");
            string legacy = Path.Combine(root, "compass/CompassQrCamera.java");
            if (File.Exists(legacy)) File.Delete(legacy);
            string dest = Path.Combine(root, "pairing/PortalQrCamera.java");
            string gradle = Path.Combine(path, "build.gradle");
            const string dependency = "\ndependencies { implementation 'com.google.zxing:core:3.5.3' } // ";
            string script = File.ReadAllText(gradle).Replace(dependency + "Compass QR\n", "").Replace(dependency + "Portal QR\n", "");
            string rules = Path.Combine(path, "proguard-unity.txt");
            const string keep = "-keep class com.companionintelligence.pairing.PortalQrCamera { public static *; }";
            if (File.Exists(rules))
            {
                string previous = File.ReadAllText(rules);
                string next = previous.Replace("-keep class com.companionintelligence.compass.CompassQrCamera { public static *; }", "");
                if (!enabled) next = next.Replace(keep, "");
                else if (!next.Contains(keep)) next += "\n" + keep + "\n";
                if (next != previous) File.WriteAllText(rules, next);
            }
            if (enabled)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy("tools/android/pairing/PortalQrCamera.java", dest, true);
                script += dependency + "Portal QR\n";
            }
            else if (File.Exists(dest)) File.Delete(dest);
            File.WriteAllText(gradle, script);
        }
    }

    /// <summary>Keep Valve's BSD notice with the APK that includes its OpenXR utilities.</summary>
    public sealed class ValveOpenXRNotice : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 60;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var profile = BuildContext.Current;
            if (profile == null) return;
            string assets = Path.Combine(path, BuildOverridesWriter.StreamingAssetsFolder(BuildTarget.Android));
            string destination = Path.Combine(assets, "Valve-OpenXR-LICENSE.txt");
            if (!profile.Packages.Any(p => p.Name == BuildMatrix.ValveOpenXR.Name))
            {
                // Unity can reuse a generated Gradle project across targets.
                if (File.Exists(destination)) File.Delete(destination);
                return;
            }
            var package = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()
                .Single(p => p.name == BuildMatrix.ValveOpenXR.Name);
            Directory.CreateDirectory(assets);
            File.Copy(Path.Combine(package.resolvedPath, "LICENSE.md"), destination, true);
        }
    }

    /// <summary>
    /// Writes the build's addresses (<see cref="BuildContext.Overrides"/>) where the player reads its streaming assets, so
    /// a test build points at the test server while every committed asset stays as it is. The app reads the file at start
    /// (<c>BuildOverridesFile</c>), after the in-app setting. Each target has its own step, and all of them write through
    /// <see cref="Apply"/>:
    /// <list type="bullet">
    /// <item>Android: the Gradle project's assets, once Unity has generated the project; Gradle packs them into the APK.
    /// Unity keeps the Gradle project between builds, so a build given no addresses removes the file an earlier build
    /// wrote.</item>
    /// <item>iOS: the Xcode project's <c>Data/Raw</c>, after Unity has written the project; Xcode copies <c>Data</c> into
    /// the app. Until 2026-12-02 only Android builds got the file, and an iPhone test build used the committed server.</item>
    /// <item>macOS: the app's <c>Contents/Resources/Data/StreamingAssets</c>, after Unity has written the app. Unity signs
    /// the app (ad hoc) inside the player build, before the post-build callbacks, so the app is signed again once the file
    /// is in. When it cannot be, the build fails (<see cref="BuildContext.PostBuildProblems"/>).</item>
    /// </list>
    /// The builder's record then checks that the package holds the addresses the build was given, and fails the build when
    /// it does not (<c>CLI.BuildRecord.CheckOverrides</c>).
    /// </summary>
    public sealed class BuildOverridesWriter : IPostGenerateGradleAndroidProject, IPostprocessBuildWithReport
    {
        public int callbackOrder => 1200;

        public void OnPostGenerateGradleAndroidProject(string path) =>
            Apply(Path.Combine(path, StreamingAssetsFolder(BuildTarget.Android)), Addresses);

        public void OnPostprocessBuild(BuildReport report) =>
            AfterPlayerBuild(report.summary.platform, report.summary.outputPath, Addresses, app => SignAgain(app, CodeSignWithUnity));

        /// <summary>
        /// The post-build step: <see cref="WriteIntoPlayer"/>, then <paramref name="sign"/> for a macOS app it changed.
        /// An Xcode project needs no signing here, since Xcode signs the app it builds. True when the player changed.
        /// </summary>
        internal static bool AfterPlayerBuild(BuildTarget target, string output, IReadOnlyDictionary<string, string> addresses,
                                              Action<string> sign)
        {
            if (!WriteIntoPlayer(target, output, addresses)) return false;
            if (target == BuildTarget.StandaloneOSX) sign(output);
            return true;
        }

        /// <summary>The addresses <see cref="CLI"/> was given for this build; none for a build it did not start.</summary>
        static IReadOnlyDictionary<string, string> Addresses => BuildContext.Current != null ? BuildContext.Overrides : null;

        /// <summary>
        /// The folder the player of <paramref name="target"/> reads as its streaming assets
        /// (<c>Application.streamingAssetsPath</c>), relative to what the build step gets: the Gradle project's
        /// <c>unityLibrary</c> module for Android (the APK's <c>assets/</c>), the Xcode project for iOS (the app's
        /// <c>Data/Raw</c>), the app for macOS. Null for a target the builder writes no file for.
        /// </summary>
        internal static string StreamingAssetsFolder(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.Android: return Path.Combine("src", "main", "assets");
                case BuildTarget.iOS: return Path.Combine("Data", "Raw");
                case BuildTarget.StandaloneOSX: return Path.Combine("Contents", "Resources", "Data", "StreamingAssets");
                default: return null;
            }
        }

        /// <summary>
        /// Puts the file into the iOS or macOS player Unity wrote at <paramref name="output"/> (the Xcode project, the app),
        /// or takes out one an earlier build left there. True when it changed the player's files;
        /// false for other targets (Android's file went in with the Gradle project) and when nothing is at
        /// <paramref name="output"/> (the build record fails a build that left nothing).
        /// </summary>
        internal static bool WriteIntoPlayer(BuildTarget target, string output, IReadOnlyDictionary<string, string> addresses)
        {
            if (target != BuildTarget.iOS && target != BuildTarget.StandaloneOSX) return false;
            if (string.IsNullOrEmpty(output) || !Directory.Exists(output))
            {
                if (addresses != null && addresses.Count > 0)
                    Debug.LogWarning("[Companion.Build] No " + target + " player at " + output + " to write the build's addresses into.");
                return false;
            }
            return Apply(Path.Combine(output, StreamingAssetsFolder(target)), addresses);
        }

        /// <summary>
        /// Writes the file into <paramref name="folder"/> when there are addresses, else deletes one an earlier build left
        /// there. True when the folder changed.
        /// </summary>
        internal static bool Apply(string folder, IReadOnlyDictionary<string, string> addresses)
        {
            if (addresses == null || addresses.Count == 0)
            {
                if (!RemoveStale(folder)) return false;
                Debug.Log("[Companion.Build] Removed an earlier build's " + Companion.Core.Settings.BuildOverrides.FileName + " from " + folder);
                return true;
            }
            string written = Write(folder, addresses);
            Debug.Log("[Companion.Build] Wrote the build's addresses (" + string.Join(", ", addresses.Keys) + ") to " + written);
            return true;
        }

        /// <summary>
        /// Signs a macOS app again after its streaming assets changed. Unity signs the app (ad hoc) inside the player build,
        /// so a file added in a post-build callback is outside the bundle's seal: <c>codesign --verify</c> reports it, and
        /// macOS calls a downloaded copy damaged. When <paramref name="codeSign"/> fails, the problem goes into
        /// <see cref="BuildContext.PostBuildProblems"/> and fails the build, since Unity would only log the exception.
        /// </summary>
        internal static void SignAgain(string app, Action<string> codeSign)
        {
            try
            {
                codeSign(app);
                Debug.Log("[Companion.Build] Signed " + app + " again (ad hoc) after changing its streaming assets");
            }
            catch (Exception e)
            {
                string problem = "Could not sign " + app + " again after changing its streaming assets (" + CLI.FirstLine(e.Message) +
                                 "), so its signature no longer covers its files; run codesign --force --sign - on it.";
                BuildContext.PostBuildProblems.Add(problem);
                Debug.LogError("[Companion.Build] " + problem);
            }
        }

        /// <summary>
        /// Unity's own ad-hoc signing of a macOS app, the one its player build uses. Every Mac editor compiles it in
        /// (Unity references the macOS build support for any target there); another editor only when it started with the
        /// macOS target.
        /// </summary>
        internal static void CodeSignWithUnity(string app)
        {
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            UnityEditor.OSXStandalone.MacOSCodeSigning.CodeSignAppBundle(app);
#else
            throw new PlatformNotSupportedException("this editor signs macOS apps only when it starts with -buildTarget StandaloneOSX");
#endif
        }

        /// <summary>Writes the file into <paramref name="assetsFolder"/> and returns its path.</summary>
        internal static string Write(string assetsFolder, IEnumerable<KeyValuePair<string, string>> addresses)
        {
            Directory.CreateDirectory(assetsFolder);
            string file = Path.Combine(assetsFolder, Companion.Core.Settings.BuildOverrides.FileName);
            File.WriteAllText(file, Companion.Core.Settings.BuildOverrides.ToJson(addresses));
            return file;
        }

        /// <summary>Deletes the file from <paramref name="assetsFolder"/>; true when there was one.</summary>
        internal static bool RemoveStale(string assetsFolder)
        {
            string file = Path.Combine(assetsFolder, Companion.Core.Settings.BuildOverrides.FileName);
            if (!File.Exists(file)) return false;
            File.Delete(file);
            return true;
        }
    }

    /// <summary>
    /// Quest builds of the apps that take typing declare Horizon OS's system keyboard
    /// (<c>oculus.software.overlay_keyboard</c>, not required), so TouchScreenKeyboard and uGUI input fields can show it:
    /// Scan for the server's address and a tag's name, Avatar for its servers' addresses in Settings, Compass for a
    /// position typed by hand. Until 2026-12-01 only Scan declared it, and Avatar's address fields had no keyboard.
    /// </summary>
    public sealed class QuestKeyboardManifestPatcher : IPostGenerateGradleAndroidProject
    {
        const string Android = "http://schemas.android.com/apk/res/android";
        public const string OverlayKeyboard = "oculus.software.overlay_keyboard";

        // After the Meta XR Core SDK's manifest step (OVRGradleGeneration, 99999) in development builds: that step removes
        // the keyboard feature unless the SDK's own project config asks for it.
        public int callbackOrder => QuestHandTrackingManifestPatcher.AfterMetaSdk;

        /// <summary>Whether a build declares the system keyboard: a Quest build of an app that takes typing.</summary>
        public static bool Declares(BuildProfile profile) =>
            profile != null && profile.Device == CompanionDevice.Quest3 && TakesTyping(profile.Product);

        /// <summary>The apps with a text field or the system keyboard somewhere in them.</summary>
        public static bool TakesTyping(CompanionProduct product) =>
            product == CompanionProduct.Scan || product == CompanionProduct.Avatar || product == CompanionProduct.Compass;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            if (!Declares(BuildContext.Current)) return;
            var manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (File.Exists(manifestPath)) Patch(manifestPath);
        }

        internal static bool Patch(string manifestPath)
        {
            XNamespace android = Android;
            var doc = XDocument.Load(manifestPath);
            var root = doc.Root;
            if (root == null) return false;
            if (root.Elements("uses-feature").Any(e => (string)e.Attribute(android + "name") == OverlayKeyboard)) return false;
            root.Add(new XElement("uses-feature", new XAttribute(android + "name", OverlayKeyboard), new XAttribute(android + "required", "false")));
            doc.Save(manifestPath);
            Debug.Log("[Companion.Build] Declared " + OverlayKeyboard + " in " + manifestPath);
            return true;
        }
    }

    /// <summary>
    /// Fails a release build whose Player Settings allow plain http everywhere. UnityWebRequest on Android ignores
    /// the network security config, so this setting and <c>CleartextPolicy</c> are what keep release builds on HTTPS.
    /// Ported in spirit from companion-agent-unity's <c>UnityHttpBuildGuard</c>.
    /// </summary>
    public sealed class HttpBuildGuard : IPreprocessBuildWithReport
    {
        public int callbackOrder => -1000;

        public void OnPreprocessBuild(BuildReport report)
        {
            bool development = (report.summary.options & BuildOptions.Development) != 0;
            if (!development && PlayerSettings.insecureHttpOption == InsecureHttpOption.AlwaysAllowed)
                throw new BuildFailedException("Release builds must not allow plain http: set Player Settings > " +
                                               "Allow downloads over HTTP to \"Not allowed\" (the builder does this).");
        }
    }

    /// <summary>
    /// Keeps permissions a product does not use out of its Android builds. uLipSync (the avatar's lip sync) is in the
    /// shared project and uses Unity's Microphone class, so Unity adds RECORD_AUDIO to every Android build; Scan and
    /// Compass do not record audio, so their app manifest removes it (<c>tools:node="remove"</c> wins the manifest merge).
    /// </summary>
    public sealed class ProductPermissionPatcher : IPostGenerateGradleAndroidProject
    {
        const string Android = "http://schemas.android.com/apk/res/android";
        const string Tools = "http://schemas.android.com/tools";

        public int callbackOrder => 1100;

        public static string[] Removed(CompanionProduct product, XrRoute route = XrRoute.None)
        {
            if (product == CompanionProduct.Avatar) return new string[0];
            // PXR adds WRITE_SETTINGS and its enterprise activation library adds AUTH_CHECK.
            // Compass uses neither system settings writes nor enterprise device activation.
            if (product == CompanionProduct.Compass && route == XrRoute.PicoIntegration)
                return new[] { ManifestExpectations.RecordAudio, "android.permission.WRITE_SETTINGS", "com.pvr.tobactivate.permission.AUTH_CHECK" };
            return new[] { ManifestExpectations.RecordAudio };
        }

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var profile = BuildContext.Current;
            if (profile == null) return;
            var remove = Removed(profile.Product, profile.Route);
            if (remove.Length == 0) return;
            var root = Directory.GetParent(path)?.FullName ?? path;
            var launcher = Path.Combine(root, "launcher", "src", "main", "AndroidManifest.xml");
            if (File.Exists(launcher)) Patch(launcher, remove);
        }

        internal static bool Patch(string manifestPath, string[] permissions)
        {
            XNamespace android = Android;
            XNamespace tools = Tools;
            var doc = XDocument.Load(manifestPath);
            var manifest = doc.Root;
            if (manifest == null) return false;
            if (manifest.Attribute(XNamespace.Xmlns + "tools") == null) manifest.Add(new XAttribute(XNamespace.Xmlns + "tools", Tools));
            bool changed = false;
            foreach (var permission in permissions)
            {
                var existing = manifest.Elements("uses-permission").FirstOrDefault(e => (string)e.Attribute(android + "name") == permission);
                if (existing != null && (string)existing.Attribute(tools + "node") == "remove") continue;
                existing?.Remove();
                manifest.AddFirst(new XElement("uses-permission", new XAttribute(android + "name", permission), new XAttribute(tools + "node", "remove")));
                changed = true;
            }
            if (changed)
            {
                doc.Save(manifestPath);
                Debug.Log("[Companion.Build] Removed " + string.Join(", ", permissions) + " from " + manifestPath);
            }
            return changed;
        }
    }

    /// <summary>
    /// Keeps every product's files out of Android's backups. Unless an app opts out, Android copies its files, Scan's
    /// waiting camera frames and kept scans among them, to the person's cloud backup and to a new phone; Quest's Cloud
    /// Backup is the same Auto Backup. <c>allowBackup="false"</c> stops the cloud copy, but some Android 12 and later phones
    /// still transfer such an app's files to a new phone, so data extraction rules leave every folder out as well. The
    /// launcher module owns the merged manifest's application attributes. Until 2026-12-30 only Compass opted out.
    /// </summary>
    public sealed class BackupManifestPatcher : IPostGenerateGradleAndroidProject
    {
        const string Android = "http://schemas.android.com/apk/res/android";
        internal const string RulesName = "companion_data_extraction_rules";

        /// <summary>Every place of an app's Android can copy. A domain with no rule is copied whole.</summary>
        internal static readonly string[] Domains =
        {
            "root", "file", "database", "sharedpref", "external",
            "device_root", "device_file", "device_database", "device_sharedpref",
        };

        // After every SDK's own manifest step, so none of them turns it on again.
        public int callbackOrder => QuestHandTrackingManifestPatcher.AfterMetaSdk;

        public void OnPostGenerateGradleAndroidProject(string path) =>
            Patch(Path.Combine(Directory.GetParent(path)?.FullName ?? path, "launcher", "src", "main"));

        /// <summary>Opts the app out in the launcher module's <paramref name="main"/> folder. Throws, which stops the build, when
        /// there is no manifest there to do it in.</summary>
        internal static void Patch(string main)
        {
            var manifestPath = Path.Combine(main, "AndroidManifest.xml");
            if (!File.Exists(manifestPath)) throw new BuildFailedException("No launcher manifest at " + manifestPath + " to turn Android's backup off in.");
            XNamespace android = Android;
            var doc = XDocument.Load(manifestPath);
            var application = doc.Root?.Element("application");
            if (application == null) throw new BuildFailedException(manifestPath + " has no application element to turn Android's backup off in.");
            application.SetAttributeValue(android + "allowBackup", "false");
            application.SetAttributeValue(android + "dataExtractionRules", "@xml/" + RulesName);
            doc.Save(manifestPath);

            var nothing = Domains.Select(d => new XElement("exclude", new XAttribute("domain", d), new XAttribute("path", "."))).ToArray();
            var rules = new XElement("data-extraction-rules", new XElement("cloud-backup", nothing), new XElement("device-transfer", nothing));
            var folder = Path.Combine(main, "res", "xml");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, RulesName + ".xml"), rules.ToString());
            Debug.Log("[Companion.Build] Kept the app's files out of Android's backups and device transfers in " + manifestPath);
        }
    }

    /// <summary>
    /// Quest development builds carry Meta XR Operator. On Horizon OS v205 and later its full tool set needs the
    /// experimental-features flag declared in the manifest (Meta's "Using Meta XR Operator with Meta Quest" page);
    /// the headset's own <c>debug.oculus.experimentalEnabled</c> property still has to be on.
    /// </summary>
    public sealed class QuestOperatorManifestPatcher : IPostGenerateGradleAndroidProject
    {
        const string Android = "http://schemas.android.com/apk/res/android";
        public const string ExperimentalFeature = "com.oculus.experimental.enabled";

        public int callbackOrder => QuestHandTrackingManifestPatcher.AfterMetaSdk;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var profile = BuildContext.Current;
            if (profile == null || profile.Device != CompanionDevice.Quest3 || !BuildContext.Development) return;
            var manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (File.Exists(manifestPath)) Patch(manifestPath);
        }

        internal static bool Patch(string manifestPath)
        {
            XNamespace android = Android;
            var doc = XDocument.Load(manifestPath);
            var root = doc.Root;
            if (root == null) return false;
            if (root.Elements("uses-feature").Any(e => (string)e.Attribute(android + "name") == ExperimentalFeature)) return false;
            root.Add(new XElement("uses-feature", new XAttribute(android + "name", ExperimentalFeature),
                                  new XAttribute(android + "required", "false")));
            doc.Save(manifestPath);
            Debug.Log("[Companion.Build] Declared " + ExperimentalFeature + " for XR Operator in " + manifestPath);
            return true;
        }
    }

    /// <summary>
    /// Keeps hand tracking in Quest manifests. Release builds get <c>com.oculus.permission.HAND_TRACKING</c> and the
    /// <c>oculus.software.handtracking</c> feature from XR Hands' OpenXR features. Development builds also carry the Meta
    /// XR Core SDK (for XR Operator), whose manifest step runs last (OVRGradleGeneration, order 99999) and removes both
    /// unless its own project config says "controllers and hands": the headset then offers the app no hands at all. This
    /// runs after that step and puts them back (the feature not required, as the release build has it).
    /// </summary>
    public sealed class QuestHandTrackingManifestPatcher : IPostGenerateGradleAndroidProject
    {
        const string Android = "http://schemas.android.com/apk/res/android";
        public const string HandTrackingPermission = "com.oculus.permission.HAND_TRACKING";
        public const string HandTrackingFeature = "oculus.software.handtracking";
        /// <summary>After the Meta XR Core SDK's own manifest step (99999).</summary>
        public const int AfterMetaSdk = 100000;

        public int callbackOrder => AfterMetaSdk;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var profile = BuildContext.Current;
            if (profile == null || profile.Device != CompanionDevice.Quest3) return;
            var manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (File.Exists(manifestPath)) Patch(manifestPath);
        }

        internal static bool Patch(string manifestPath)
        {
            XNamespace android = Android;
            var doc = XDocument.Load(manifestPath);
            var root = doc.Root;
            if (root == null) return false;
            bool changed = false;
            if (!root.Elements("uses-permission").Any(e => (string)e.Attribute(android + "name") == HandTrackingPermission))
            {
                root.Add(new XElement("uses-permission", new XAttribute(android + "name", HandTrackingPermission)));
                changed = true;
            }
            if (!root.Elements("uses-feature").Any(e => (string)e.Attribute(android + "name") == HandTrackingFeature))
            {
                root.Add(new XElement("uses-feature", new XAttribute(android + "name", HandTrackingFeature),
                                      new XAttribute(android + "required", "false")));
                changed = true;
            }
            if (!changed) return false;
            doc.Save(manifestPath);
            Debug.Log("[Companion.Build] Declared hand tracking (" + HandTrackingPermission + ", " + HandTrackingFeature + ") in " + manifestPath);
            return true;
        }
    }

    /// <summary>
    /// The PICO build on the Khronos route has no vendor plug-in to write its manifest, so this adds what PICO OS
    /// looks for: the Khronos immersive-HMD launcher category, PICO's <c>pvr.app.type</c> = <c>vr</c> flag, and hands beside
    /// controllers, in the entries PICO's own OpenXR plug-in writes for them (PICOModifyAndroidManifest).
    /// </summary>
    public sealed class PicoManifestPatcher : IPostGenerateGradleAndroidProject
    {
        const string Android = "http://schemas.android.com/apk/res/android";
        public const string ImmersiveHmd = "org.khronos.openxr.intent.category.IMMERSIVE_HMD";
        public const string HandTrackingPermission = "com.picovr.permission.HAND_TRACKING";
        static readonly (string name, string value)[] MetaData = { ("pvr.app.type", "vr"), ("handtracking", "1"), ("controller", "1") };

        public int callbackOrder => 1000;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var profile = BuildContext.Current;
            if (profile == null || profile.Device != CompanionDevice.Pico4Pro || profile.Route != XrRoute.KhronosOpenXR) return;

            // path is unityLibrary; the launcher activity is declared in one of the two modules' manifests.
            var root = Directory.GetParent(path)?.FullName ?? path;
            foreach (var manifestPath in new[]
                     {
                         Path.Combine(path, "src", "main", "AndroidManifest.xml"),
                         Path.Combine(root, "launcher", "src", "main", "AndroidManifest.xml"),
                     })
            {
                if (File.Exists(manifestPath)) Patch(manifestPath);
            }
        }

        internal static bool Patch(string manifestPath)
        {
            XNamespace android = Android;
            var doc = XDocument.Load(manifestPath);
            bool changed = false;

            foreach (var filter in doc.Descendants("intent-filter"))
            {
                bool launcher = filter.Elements("category").Any(c => (string)c.Attribute(android + "name") == "android.intent.category.LAUNCHER");
                if (!launcher) continue;
                if (filter.Elements("category").Any(c => (string)c.Attribute(android + "name") == ImmersiveHmd)) continue;
                filter.Add(new XElement("category", new XAttribute(android + "name", ImmersiveHmd)));
                changed = true;
            }

            var application = doc.Root?.Element("application");
            foreach (var (name, value) in MetaData)
            {
                if (application == null || application.Elements("meta-data").Any(m => (string)m.Attribute(android + "name") == name)) continue;
                application.Add(new XElement("meta-data", new XAttribute(android + "name", name), new XAttribute(android + "value", value)));
                changed = true;
            }
            if (application != null && !doc.Root.Elements("uses-permission").Any(p => (string)p.Attribute(android + "name") == HandTrackingPermission))
            {
                doc.Root.Add(new XElement("uses-permission", new XAttribute(android + "name", HandTrackingPermission)));
                changed = true;
            }

            if (changed)
            {
                doc.Save(manifestPath);
                Debug.Log("[Companion.Build] Added the PICO launcher category, pvr.app.type and hands to " + manifestPath);
            }
            return changed;
        }
    }
}
