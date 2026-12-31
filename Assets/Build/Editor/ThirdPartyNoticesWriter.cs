using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.Settings;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// Writes the licence notices of what a product carries by others into its package, where Settings > Licences reads them
    /// (<see cref="ThirdPartyNotices"/>): the licences ask that they go with every copy. Each text is read from the code
    /// itself or from its package, so it is the one of the version that is built, and a build stops when one is missing.
    /// <para>Add an entry to <see cref="All"/> with each new piece of third-party code or content, as well as to
    /// THIRD_PARTY_NOTICES.md. Of Unity's engine and packages only the libraries by others are listed.</para>
    /// </summary>
    public sealed class ThirdPartyNoticesWriter : IPostGenerateGradleAndroidProject, IPostprocessBuildWithReport
    {
        internal sealed class Notice
        {
            public readonly string Name;
            /// <summary>Which builds carry it.</summary>
            public readonly Func<BuildProfile, bool> IsIn;
            /// <summary>
            /// The files with its notice, in this project or a package. Of a C# file only the first comment counts.
            /// </summary>
            public readonly string[] Files;

            public Notice(string name, Func<BuildProfile, bool> isIn, params string[] files)
            {
                Name = name;
                IsIn = isIn;
                Files = files;
            }

            public string Text => string.Join("\n\n", Files.Select(Read));

            static string Read(string file)
            {
                string path = FileUtil.GetPhysicalPath(file);
                if (!File.Exists(path)) throw new BuildFailedException("The licence notice " + file + " is missing (ThirdPartyNoticesWriter.All).");
                string text = File.ReadAllText(path).Replace("\r\n", "\n");
                if (file.EndsWith(".cs", StringComparison.Ordinal)) text = FirstComment(text);
                text = text.Trim();
                if (text.Length == 0) throw new BuildFailedException("The licence notice " + file + " is empty (ThirdPartyNoticesWriter.All).");
                return text;
            }

            static string FirstComment(string source)
            {
                int from = source.IndexOf("/*", StringComparison.Ordinal), to = source.IndexOf("*/", StringComparison.Ordinal);
                if (from < 0 || to < from) return string.Empty;
                return string.Join("\n", source.Substring(from + 2, to - from - 2).Split('\n').Select(l => l.Trim().TrimStart('*').Trim()));
            }
        }

        static bool IsAvatar(BuildProfile p) => p.Product == CompanionProduct.Avatar;
        static bool IsCompass(BuildProfile p) => p.Product == CompanionProduct.Compass;

        /// <summary>Unity's GameActivity comes with AndroidX's libraries, and those with Kotlin's. The classic activity needs none.</summary>
        static bool HasGameActivity(BuildProfile p) =>
            p.Target == BuildTarget.Android && PlayerConfigurator.AndroidEntry(p) == AndroidApplicationEntry.GameActivity;

        /// <summary>
        /// In Settings' order. UniVRM is in every product: its shaders are in a Resources folder, which Unity never leaves out.
        /// </summary>
        internal static readonly Notice[] All =
        {
            new Notice("Astronomy Engine", IsCompass, "Assets/Apps/Compass/Scripts/Layers/Vendor/astronomy.cs"),
            new Notice("SGP4", IsCompass, "Assets/Apps/Compass/Scripts/Layers/Vendor/SGP4-LICENSE.txt"),
            new Notice("IAU Catalog of Star Names", IsCompass, "Assets/Apps/Compass/Scripts/Layers/StarNames-NOTICE.txt"),
            new Notice("uLipSync", IsAvatar, "Packages/com.hecomi.ulipsync/LICENSE.md"),
            new Notice("Microsoft Rocketbox", IsAvatar, "Assets/Apps/Avatar/Bay07/NOTICE.txt"),
            new Notice("UniVRM", _ => true, "Packages/com.vrmc.gltf/LICENSE.md", "Packages/com.vrmc.univrm/LICENSE.md"),
            new Notice("MToon", IsAvatar, "Packages/com.vrmc.univrm/MToon/LICENSE"),
            new Notice("Unity glTFast", IsAvatar, "Packages/com.unity.cloud.gltfast/LICENSE.md"),
            new Notice("QR Code generator", _ => true, "Packages/com.companionintelligence.core/Runtime/Shared/Qr/QrCode.cs"),
            new Notice("ZXing", PortalQrReader.IsIn, "tools/android/pairing/ZXing-LICENSE.txt", "tools/android/pairing/ZXing-NOTICE.txt"),
            new Notice("AndroidX and Kotlin", HasGameActivity, "tools/android/java-libraries/NOTICE.txt", "tools/android/java-libraries/Apache-2.0.txt"),
            new Notice("Newtonsoft.Json", p => !IsAvatar(p), "Packages/com.unity.nuget.newtonsoft-json/Third Party Notices.md"),
            new Notice("OpenXR loader", p => p.Loaders.Contains(BuildMatrix.OpenXRLoader), "Packages/com.unity.xr.openxr/Third Party Notices.md"),
            new Notice("Google ARCore", p => p.Loaders.Contains(BuildMatrix.ARCoreLoader), "Packages/com.unity.xr.arcore/Third Party Notices.md"),
            new Notice("Valve OpenXR Utilities", p => p.Packages.Any(v => v.Name == BuildMatrix.ValveOpenXR.Name),
                       "Packages/" + BuildMatrix.ValveOpenXR.Name + "/LICENSE.md"),
        };

        internal static IEnumerable<Notice> For(BuildProfile profile) => All.Where(n => n.IsIn(profile));

        /// <summary>The file's text for this build.</summary>
        internal static string TextFor(BuildProfile profile) =>
            string.Join("\n\n", For(profile).Select(n => ThirdPartyNotices.Heading + n.Name + "\n\n" + n.Text)) + "\n";

        // Before BuildOverridesWriter, which may sign a macOS app again after its own file.
        public int callbackOrder => 1190;

        public void OnPostGenerateGradleAndroidProject(string path) =>
            Write(Path.Combine(path, BuildOverridesWriter.StreamingAssetsFolder(BuildTarget.Android)), BuildContext.Current);

        public void OnPostprocessBuild(BuildReport report)
        {
            BuildTarget target = report.summary.platform;
            string player = report.summary.outputPath;
            if (BuildContext.Current == null || (target != BuildTarget.iOS && target != BuildTarget.StandaloneOSX) || !Directory.Exists(player)) return;
            Write(Path.Combine(player, BuildOverridesWriter.StreamingAssetsFolder(target)), BuildContext.Current);
            if (target == BuildTarget.StandaloneOSX) BuildOverridesWriter.SignAgain(player, BuildOverridesWriter.CodeSignWithUnity);
        }

        /// <summary>
        /// Writes the build's notices into <paramref name="folder"/>, over those of an earlier build: Unity uses a generated
        /// Gradle project again for the next product. A build the builder did not start (<paramref name="profile"/> null) gets none.
        /// </summary>
        internal static void Write(string folder, BuildProfile profile)
        {
            string file = Path.Combine(folder, ThirdPartyNotices.FileName);
            if (profile == null)
            {
                if (File.Exists(file)) File.Delete(file);
                return;
            }
            Directory.CreateDirectory(folder);
            File.WriteAllText(file, TextFor(profile));
        }
    }
}
