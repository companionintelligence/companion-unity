using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// What comes with one of the editor's build-support modules, read by name: code that names such a type compiles only
    /// in an editor with its module, and the images that test the project and build it for iOS and macOS have no Android
    /// module.
    /// </summary>
    internal static class EditorModules
    {
        /// <summary>A type from any loaded assembly, or null when no module brings it.</summary>
        public static Type Find(string fullName) =>
            AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName)).FirstOrDefault(t => t != null);

        public static PropertyInfo StaticProperty(string type, string property) =>
            Find(type)?.GetProperty(property, BindingFlags.Public | BindingFlags.Static);

        /// <summary>The Android SDK Unity builds with; null without the Android module.</summary>
        public static string AndroidSdkRoot() =>
            StaticProperty("UnityEditor.Android.AndroidExternalToolsSettings", "sdkRootPath")?.GetValue(null) as string;
    }

    /// <summary>
    /// The editor's own choices for a build (user settings, which <see cref="SettingsSnapshot"/> does not hold): an app
    /// bundle or an APK, and the macOS app's CPU. A build sets them for itself and puts them back.
    /// </summary>
    internal sealed class UserBuildChoices
    {
        /// <summary>The macOS app's CPU on every host: Apple silicon, as the apps have been built and tried so far.</summary>
        public const string MacArchitecture = "ARM64";

        readonly bool _appBundle = EditorUserBuildSettings.buildAppBundle;
        PropertyInfo _mac;
        object _macBefore;

        public void Apply(BuildProfile profile, bool appBundle)
        {
            if (profile.Target == BuildTarget.Android) EditorUserBuildSettings.buildAppBundle = appBundle;
            if (profile.Target != BuildTarget.StandaloneOSX) return;
            var mac = EditorModules.StaticProperty("UnityEditor.OSXStandalone.UserBuildSettings", "architecture");
            if (mac == null || !mac.CanWrite)
            {
                Debug.LogWarning("[Companion.Build] This editor has no macOS architecture setting; the app gets the editor's choice.");
                return;
            }
            _macBefore = mac.GetValue(null);
            mac.SetValue(null, Enum.Parse(mac.PropertyType, MacArchitecture));
            _mac = mac;
        }

        public void Restore()
        {
            EditorUserBuildSettings.buildAppBundle = _appBundle;
            _mac?.SetValue(null, _macBefore);
        }
    }
}
