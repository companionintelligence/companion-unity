using System;
using System.IO;
using System.Xml;
using Companion.Core.Devices;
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
            // Compass stores position and calibration preferences on the device. The launcher
            // owns the application attributes in the merged Android manifest.
            string launcher = Path.Combine(Path.GetDirectoryName(path), "launcher", "src", "main", "AndroidManifest.xml");
            if (!File.Exists(launcher)) throw new BuildFailedException("[Compass] Missing launcher manifest: " + launcher);
            File.WriteAllText(launcher, DisableBackup(File.ReadAllText(launcher)));

            string manifest = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifest))
            {
                Debug.LogWarning("[Compass] No AndroidManifest.xml at " + manifest + "; location permissions not added.");
                return;
            }
            var device = Companion.Build.BuildContext.Current?.Device ?? CompanionDevice.Unknown;
            string xml = AddLocationToManifest(File.ReadAllText(manifest));
            File.WriteAllText(manifest, AddScannerPermissions(xml, device));
            InstallScanner(path, device);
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
#endif
        }

        private const string AndroidNs = "http://schemas.android.com/apk/res/android";

        public static string DisableBackup(string xml)
        {
            var doc = new XmlDocument { PreserveWhitespace = true };
            doc.LoadXml(xml);
            var application = doc.SelectSingleNode("/manifest/application") as XmlElement;
            if (application == null) throw new ArgumentException("Missing launcher application element.");
            application.SetAttribute("allowBackup", AndroidNs, "false");
            return WriteManifest(doc);
        }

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

            return WriteManifest(doc);
        }

        public static string AddScannerPermissions(string xml, CompanionDevice device)
        {
            if (device != CompanionDevice.Quest3 && device != CompanionDevice.XrealAura) return xml;
            var doc = new XmlDocument { PreserveWhitespace = true };
            doc.LoadXml(xml);
            var root = doc.DocumentElement;
            string permission = device == CompanionDevice.Quest3
                ? "horizonos.permission.HEADSET_CAMERA" : "android.permission.CAMERA";
            if (!Has(root, "uses-permission", permission)) Append(doc, root, "uses-permission", permission, null);
            foreach (string feature in new[] { "android.hardware.camera", "android.hardware.camera.autofocus" })
                if (!Has(root, "uses-feature", feature)) Append(doc, root, "uses-feature", feature, "false");
            return WriteManifest(doc);
        }

        private static void InstallScanner(string path, CompanionDevice device)
        {
            string dest = Path.Combine(path, "src/main/java/com/companionintelligence/compass/CompassQrCamera.java");
            string gradle = Path.Combine(path, "build.gradle");
            const string dependency = "\ndependencies { implementation 'com.google.zxing:core:3.5.3' } // Compass QR\n";
            string script = File.ReadAllText(gradle).Replace(dependency, "");
            if (device == CompanionDevice.Quest3 || device == CompanionDevice.XrealAura)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy("tools/android/compass/CompassQrCamera.java", dest, true);
                script += dependency;
                string rules = Path.Combine(path, "proguard-unity.txt");
                const string keep = "-keep class com.companionintelligence.compass.CompassQrCamera { public static *; }";
                if (File.Exists(rules) && !File.ReadAllText(rules).Contains(keep)) File.AppendAllText(rules, "\n" + keep + "\n");
            }
            else if (File.Exists(dest)) File.Delete(dest);
            File.WriteAllText(gradle, script);
        }

        private static string WriteManifest(XmlDocument doc)
        {
            // A plain StringWriter is UTF-16, and XmlDocument writes that into the declaration; the file is written as UTF-8,
            // and Gradle's manifest merger then refuses to parse it (the first Android and Quest builds failed so).
            using (var writer = new Utf8StringWriter())
            {
                doc.Save(writer);
                return writer.ToString();
            }
        }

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
    }
}
