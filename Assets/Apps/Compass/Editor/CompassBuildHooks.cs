using System;
using System.IO;
using System.Xml;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
#if UNITY_IOS
using UnityEditor.iOS.Xcode;
#endif

namespace Companion.Apps.Compass.Editor
{
    /// <summary>
    /// What a Compass build needs that the other apps must not get, since all three build from one project:
    /// <list type="bullet">
    /// <item>Android: the location permissions, and the location and compass features marked not required, so the app
    /// installs on headsets that have neither (Android XR refuses an app that requires GPS);</item>
    /// <item>iOS: CoreLocation and CoreMotion, and the location usage string if the builder has not set one (Scan and
    /// Avatar neither link them nor need the string).</item>
    /// </list>
    /// A build is Compass's when its application id is Compass's (the builder sets one per product).
    /// <para>The geo package's iOS plug-in, <c>Plugins/iOS/CompanionGeoLocation.mm</c>, is not added here: its import
    /// settings carry the define constraint <c>COMPANION_PRODUCT_COMPASS</c>, so Unity puts it only into builds with
    /// Compass's product define (core's <c>Companion.Build.ProductPlugins</c> lists it and checks every iOS build). An
    /// include-in-build delegate registered from <c>EditorApplication.delayCall</c> used to do this, and the Scan and
    /// Avatar iOS projects built from 220983f still compiled the plug-in: nothing makes the delayed call run before a
    /// batch-mode build, and Unity's iOS build picks native plug-ins by platform and define constraints.</para>
    /// </summary>
    public sealed class CompassBuildHooks : IPreprocessBuildWithReport, IPostGenerateGradleAndroidProject, IPostprocessBuildWithReport
    {
        public const string ApplicationId = "com.companionintelligence.compass.unity";

        public const string LocationUsage =
            "Companion Compass uses your location to put labels on the places and memories around you. It is not sent anywhere but the services that answer what is near you.";

        public int callbackOrder => 50;

        public static bool IsCompassBuild(BuildTarget target)
        {
            var group = BuildPipeline.GetBuildTargetGroup(target);
            string id = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.FromBuildTargetGroup(group));
            return string.Equals(id, ApplicationId, StringComparison.Ordinal);
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            if (!IsCompassBuild(report.summary.platform)) return;
            string what;
            switch (report.summary.platform)
            {
                case BuildTarget.Android: what = "adding the location permissions and the optional location and compass features"; break;
                case BuildTarget.iOS: what = "linking CoreLocation and CoreMotion, and adding the location usage string if missing (the geo plug-in comes in by its define constraint)"; break;
                default: what = "nothing to add on this platform"; break;
            }
            Debug.Log("[Compass] Compass build for " + report.summary.platform + ": " + what + ".");
        }

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            if (!IsCompassBuild(BuildTarget.Android)) return;
            string manifest = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifest))
            {
                Debug.LogWarning("[Compass] No AndroidManifest.xml at " + manifest + "; location permissions not added.");
                return;
            }
            string patched = AddLocationToManifest(File.ReadAllText(manifest));
            File.WriteAllText(manifest, AddAccountCallbackToManifest(patched));
        }

        public void OnPostprocessBuild(BuildReport report)
        {
#if UNITY_IOS
            if (report.summary.platform != BuildTarget.iOS || !IsCompassBuild(BuildTarget.iOS)) return;
            string plistPath = Path.Combine(report.summary.outputPath, "Info.plist");
            if (!File.Exists(plistPath)) return;
            var plist = new PlistDocument();
            plist.ReadFromFile(plistPath);
            if (!plist.root.values.ContainsKey("NSLocationWhenInUseUsageDescription"))
                plist.root.SetString("NSLocationWhenInUseUsageDescription", LocationUsage);
            plist.WriteToFile(plistPath);

            string projectPath = PBXProject.GetPBXProjectPath(report.summary.outputPath);
            var project = new PBXProject();
            project.ReadFromFile(projectPath);
            string framework = project.GetUnityFrameworkTargetGuid();
            project.AddFrameworkToProject(framework, "CoreLocation.framework", false);
            project.AddFrameworkToProject(framework, "CoreMotion.framework", false);
            project.WriteToFile(projectPath);

            AddAccountCallbackToPlist(plistPath);
#endif
        }

        private const string AndroidNs = "http://schemas.android.com/apk/res/android";

        /// <summary>
        /// The manifest with ACCESS_FINE_LOCATION and ACCESS_COARSE_LOCATION, and the GPS, network-location and compass
        /// features declared not required. Idempotent: an entry that is there already is left alone.
        /// </summary>
        public static string AddLocationToManifest(string xml)
        {
            var doc = new XmlDocument { PreserveWhitespace = true };
            doc.LoadXml(xml);
            XmlElement root = doc.DocumentElement;
            if (root == null || root.Name != "manifest") throw new ArgumentException("not an AndroidManifest.xml");

            foreach (string permission in new[] { "android.permission.ACCESS_FINE_LOCATION", "android.permission.ACCESS_COARSE_LOCATION" })
            {
                if (!Has(root, "uses-permission", permission)) Append(doc, root, "uses-permission", permission, null);
            }
            foreach (string feature in new[] { "android.hardware.location", "android.hardware.location.gps", "android.hardware.location.network", "android.hardware.sensor.compass" })
            {
                if (!Has(root, "uses-feature", feature)) Append(doc, root, "uses-feature", feature, "false");
            }

            // A plain StringWriter is UTF-16, and XmlDocument writes that into the declaration; the file is written as UTF-8,
            // and Gradle's manifest merger then refuses to parse it (the first Android and Quest builds failed so).
            using (var writer = new Utf8StringWriter())
            {
                doc.Save(writer);
                return writer.ToString();
            }
        }

        /// <summary>Adds the exact Companion Compass OIDC callback to the launch activity, idempotently.</summary>
        public static string AddAccountCallbackToManifest(string xml)
        {
            var doc = new XmlDocument { PreserveWhitespace = true };
            doc.LoadXml(xml);
            XmlElement root = doc.DocumentElement;
            XmlElement application = null;
            foreach (XmlNode node in root.ChildNodes)
                if (node is XmlElement child && child.Name == "application") application = child;
            if (application == null) throw new ArgumentException("AndroidManifest.xml has no application element");

            XmlElement launchActivity = null;
            foreach (XmlNode node in application.ChildNodes)
            {
                if (!(node is XmlElement element) || (element.Name != "activity" && element.Name != "activity-alias")) continue;
                foreach (XmlNode filterNode in element.ChildNodes)
                {
                    if (!(filterNode is XmlElement filter) || filter.Name != "intent-filter") continue;
                    bool main = false;
                    bool launcher = false;
                    foreach (XmlNode entry in filter.ChildNodes)
                    {
                        if (!(entry is XmlElement item)) continue;
                        if (item.Name == "action" && item.GetAttribute("name", AndroidNs) == "android.intent.action.MAIN") main = true;
                        if (item.Name == "category" && item.GetAttribute("name", AndroidNs) == "android.intent.category.LAUNCHER") launcher = true;
                    }
                    if (main && launcher) launchActivity = element;
                }
            }
            if (launchActivity == null) throw new ArgumentException("AndroidManifest.xml has no launcher activity");

            foreach (XmlNode filterNode in launchActivity.ChildNodes)
            {
                if (!(filterNode is XmlElement filter) || filter.Name != "intent-filter") continue;
                foreach (XmlNode dataNode in filter.ChildNodes)
                {
                    if (!(dataNode is XmlElement data) || data.Name != "data") continue;
                    if (data.GetAttribute("scheme", AndroidNs) == "companion" &&
                        data.GetAttribute("host", AndroidNs) == "oidc" &&
                        data.GetAttribute("path", AndroidNs) == "/callback") return WriteUtf8(doc);
                }
            }

            XmlElement callback = doc.CreateElement("intent-filter");
            AddAndroidEntry(doc, callback, "action", "android.intent.action.VIEW");
            AddAndroidEntry(doc, callback, "category", "android.intent.category.DEFAULT");
            AddAndroidEntry(doc, callback, "category", "android.intent.category.BROWSABLE");
            XmlElement callbackData = doc.CreateElement("data");
            callbackData.Attributes.Append(AndroidAttribute(doc, "scheme", "companion"));
            callbackData.Attributes.Append(AndroidAttribute(doc, "host", "oidc"));
            callbackData.Attributes.Append(AndroidAttribute(doc, "path", "/callback"));
            callback.AppendChild(callbackData);
            launchActivity.AppendChild(callback);
            return WriteUtf8(doc);
        }

#if UNITY_IOS
        private static void AddAccountCallbackToPlist(string plistPath)
        {
            var plist = new PlistDocument();
            plist.ReadFromFile(plistPath);
            PlistElementArray urlTypes;
            if (plist.root.values.TryGetValue("CFBundleURLTypes", out PlistElement existing)) urlTypes = existing.AsArray();
            else urlTypes = plist.root.CreateArray("CFBundleURLTypes");

            foreach (PlistElement element in urlTypes.values)
            {
                PlistElementDict dict = element.AsDict();
                if (!dict.values.TryGetValue("CFBundleURLSchemes", out PlistElement schemesElement)) continue;
                foreach (PlistElement scheme in schemesElement.AsArray().values)
                    if (scheme.AsString() == "companion") return;
            }

            PlistElementDict urlType = urlTypes.AddDict();
            urlType.SetString("CFBundleURLName", ApplicationId);
            urlType.CreateArray("CFBundleURLSchemes").AddString("companion");
            plist.WriteToFile(plistPath);
        }
#endif

        private sealed class Utf8StringWriter : StringWriter
        {
            public override System.Text.Encoding Encoding => new System.Text.UTF8Encoding(false);
        }

        private static bool Has(XmlElement root, string element, string name)
        {
            foreach (XmlNode node in root.ChildNodes)
            {
                if (node is XmlElement e && e.Name == element && e.GetAttribute("name", AndroidNs) == name) return true;
            }
            return false;
        }

        private static XmlAttribute AndroidAttribute(XmlDocument doc, string localName, string value)
        {
            XmlAttribute a = doc.CreateAttribute("android", localName, AndroidNs);
            a.Value = value;
            return a;
        }

        private static void Append(XmlDocument doc, XmlElement root, string element, string name, string required)
        {
            XmlElement e = doc.CreateElement(element);
            e.Attributes.Append(AndroidAttribute(doc, "name", name));
            if (required != null) e.Attributes.Append(AndroidAttribute(doc, "required", required));
            XmlNode application = null;
            foreach (XmlNode node in root.ChildNodes)
            {
                if (node is XmlElement child && child.Name == "application") application = child;
            }
            // Before <application>, where Android expects them.
            if (application != null) root.InsertBefore(e, application);
            else root.AppendChild(e);
        }

        private static void AddAndroidEntry(XmlDocument doc, XmlElement parent, string element, string name)
        {
            XmlElement entry = doc.CreateElement(element);
            entry.Attributes.Append(AndroidAttribute(doc, "name", name));
            parent.AppendChild(entry);
        }

        private static string WriteUtf8(XmlDocument doc)
        {
            using (var writer = new Utf8StringWriter())
            {
                doc.Save(writer);
                return writer.ToString();
            }
        }
    }
}
