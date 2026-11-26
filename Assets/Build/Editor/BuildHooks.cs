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

        public static string[] Removed(CompanionProduct product) =>
            product == CompanionProduct.Avatar ? new string[0] : new[] { "android.permission.RECORD_AUDIO" };

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var profile = BuildContext.Current;
            if (profile == null) return;
            var remove = Removed(profile.Product);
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
    /// Quest development builds carry Meta XR Operator. On Horizon OS v205 and later its full tool set needs the
    /// experimental-features flag declared in the manifest (Meta's "Using Meta XR Operator with Meta Quest" page);
    /// the headset's own <c>debug.oculus.experimentalEnabled</c> property still has to be on.
    /// </summary>
    public sealed class QuestOperatorManifestPatcher : IPostGenerateGradleAndroidProject
    {
        const string Android = "http://schemas.android.com/apk/res/android";
        public const string ExperimentalFeature = "com.oculus.experimental.enabled";

        public int callbackOrder => 1000;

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
    /// The PICO build on the Khronos route has no vendor plug-in to write its manifest, so this adds what PICO OS
    /// looks for: the Khronos immersive-HMD launcher category and PICO's <c>pvr.app.type</c> = <c>vr</c> flag.
    /// </summary>
    public sealed class PicoManifestPatcher : IPostGenerateGradleAndroidProject
    {
        const string Android = "http://schemas.android.com/apk/res/android";
        public const string ImmersiveHmd = "org.khronos.openxr.intent.category.IMMERSIVE_HMD";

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
            if (application != null && !application.Elements("meta-data").Any(m => (string)m.Attribute(android + "name") == "pvr.app.type"))
            {
                application.Add(new XElement("meta-data", new XAttribute(android + "name", "pvr.app.type"), new XAttribute(android + "value", "vr")));
                changed = true;
            }

            if (changed)
            {
                doc.Save(manifestPath);
                Debug.Log("[Companion.Build] Added the PICO launcher category and pvr.app.type to " + manifestPath);
            }
            return changed;
        }
    }
}
