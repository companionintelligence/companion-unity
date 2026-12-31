using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Companion.Core.Devices;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// What Meta's store asks of a Quest app's manifest and Unity does not write: <c>android:excludeFromRecents="true"</c> on
    /// the activity that starts the app (https://developers.meta.com/horizon/resources/publish-mobile-manifest/, checks
    /// VRC.Quest.Packaging.1 and .4). No Quest build had it until 2026-12-30. The finished APK is read again, for this and for
    /// the install location that <see cref="PlayerConfigurator"/> sets, so a miss fails the build and not the upload.
    /// </summary>
    public sealed class QuestStoreManifest : IPostGenerateGradleAndroidProject, IPostprocessBuildWithReport
    {
        const string Android = "http://schemas.android.com/apk/res/android";
        const string Launcher = "android.intent.category.LAUNCHER";

        // After the Meta XR Core SDK's manifest step, which development builds have.
        public int callbackOrder => QuestHandTrackingManifestPatcher.AfterMetaSdk;

        static bool IsQuestBuild => BuildContext.Current != null && BuildContext.Current.Device == CompanionDevice.Quest3;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            if (!IsQuestBuild) return;
            // path is unityLibrary; the launcher activity is declared in one of the two modules' manifests.
            var root = Directory.GetParent(path)?.FullName ?? path;
            foreach (var module in new[] { path, Path.Combine(root, "launcher") })
            {
                var manifestPath = Path.Combine(module, "src", "main", "AndroidManifest.xml");
                if (File.Exists(manifestPath)) Patch(manifestPath);
            }
        }

        internal static bool Patch(string manifestPath)
        {
            XNamespace android = Android;
            var doc = XDocument.Load(manifestPath);
            var starts = doc.Descendants("activity")
                .Where(a => a.Descendants("category").Any(c => (string)c.Attribute(android + "name") == Launcher) &&
                            (string)a.Attribute(android + "excludeFromRecents") != "true")
                .ToArray();
            if (starts.Length == 0) return false;
            foreach (var activity in starts) activity.SetAttributeValue(android + "excludeFromRecents", "true");
            doc.Save(manifestPath);
            Debug.Log("[Companion.Build] Kept the start activity out of the recent apps, as Meta's store asks, in " + manifestPath);
            return true;
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            string apk = report.summary.outputPath;
            // An app bundle has its manifest in another form.
            if (!IsQuestBuild || !apk.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || !File.Exists(apk)) return;
            foreach (string missing in Missing(ManifestTree(apk)))
            {
                string problem = "Meta's store would refuse the APK: " + missing + ".";
                BuildContext.PostBuildProblems.Add(problem);
                Debug.LogError("[Companion.Build] " + problem);
            }
        }

        /// <summary>What the manifest of a Quest APK, as <c>aapt2 dump xmltree</c> prints it, lacks for Meta's store.</summary>
        internal static IEnumerable<string> Missing(string manifestTree)
        {
            if (string.IsNullOrEmpty(manifestTree))
            {
                yield return "its manifest could not be read (is aapt2 in the Android SDK's build-tools?)";
                yield break;
            }
            if (!Regex.IsMatch(manifestTree, @":installLocation\(0x[0-9a-fA-F]+\)=0\s")) yield return "android:installLocation is not auto";
            // Each part is one activity with what is in it, and what follows up to the next activity.
            var starts = manifestTree.Split(new[] { "E: activity" }, StringSplitOptions.None).Skip(1)
                .Where(a => a.Contains('"' + Launcher + '"')).ToArray();
            if (starts.Length == 0 || !starts.All(a => Regex.IsMatch(a, @":excludeFromRecents\(0x[0-9a-fA-F]+\)=true\s")))
                yield return "android:excludeFromRecents is not true on the activity that starts the app";
        }

        static string ManifestTree(string apk)
        {
            string tools = Path.Combine(AndroidExternalToolsSettings.sdkRootPath ?? string.Empty, "build-tools");
            if (!Directory.Exists(tools)) return null;
            string name = ApkContents.Aapt2FileName(Application.platform == RuntimePlatform.WindowsEditor);
            string aapt2 = Directory.GetDirectories(tools).OrderByDescending(d => d, StringComparer.Ordinal)
                .Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
            return aapt2 == null ? null : IosProject.Run(aapt2, "dump xmltree --file AndroidManifest.xml \"" + apk + "\"", tools, 60000, out _);
        }
    }
}
