using System;
using System.Linq;
using System.Reflection;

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
}
