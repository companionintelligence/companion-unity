using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Companion.Build
{
    /// <summary>A native plug-in that ships only in one product's builds, on one platform.</summary>
    public readonly struct ProductPlugin
    {
        /// <summary>The plug-in's asset path, such as <c>Packages/com.companionintelligence.geo/Plugins/iOS/CompanionGeoLocation.mm</c>.</summary>
        public string Path { get; }
        public CompanionProduct Product { get; }
        public BuildTarget Platform { get; }

        public ProductPlugin(string path, CompanionProduct product, BuildTarget platform)
        {
            Path = path;
            Product = product;
            Platform = platform;
        }

        /// <summary>The file name, as the Xcode project Unity writes names the file.</summary>
        public string FileName => System.IO.Path.GetFileName(Path);

        /// <summary>The define constraint the plug-in must carry: its product's define, and nothing else.</summary>
        public string[] Constraints => new[] { DeviceCatalog.ProductDefine(Product) };

        public override string ToString() => Path + " (" + DeviceCatalog.ProductName(Product) + ", " + Platform + ")";
    }

    /// <summary>
    /// Native plug-ins that ship only in one product's builds: the native side of <see cref="ProductAssemblyFilter"/>.
    /// Today those are Compass's CoreLocation and CoreMotion plug-in and Scan's UIKit and AVFoundation plug-in, which
    /// gives a scan's uploads background time and asks for the camera before a session opens. Compiled into Scan or
    /// Avatar, Compass's would put location API calls into binaries that never use location, and Apple asks for a
    /// location purpose string from any binary that calls those APIs. Scan's is called by the capture assembly, which
    /// only Scan's builds compile.
    /// <para>
    /// Each plug-in carries its product's define (<c>COMPANION_PRODUCT_COMPASS</c>) as a define constraint in its import
    /// settings (its <c>.meta</c>). When Unity collects the native plug-ins for a player
    /// (<c>BeeBuildPostprocessor.GetNativePluginsMatchingDefineConstraints</c>), it leaves out any whose constraints the
    /// build's defines do not meet, and the builder passes the product define through <c>extraScriptingDefines</c>. The
    /// assembly that calls the plug-in (<c>Companion.Geo.Unity</c>) has the same constraint, so a player without the
    /// plug-in has nothing that calls it. Nothing is changed for a build, so switching products leaves git clean.
    /// </para>
    /// <para>
    /// Two checks keep it so: <see cref="ProductPluginGuard"/> stops any build when a plug-in has lost its constraint,
    /// and <see cref="CheckXcodeProject"/> reads the Xcode project of every iOS build (the build record fails on a
    /// problem). <c>tools/check-isolation.py</c> checks the artifacts of a matrix or gate run the same way.
    /// </para>
    /// </summary>
    public static class ProductPlugins
    {
        public static readonly IReadOnlyList<ProductPlugin> ProductOnly = new[]
        {
            // Compass's location and heading sources on iOS; Companion.Geo.Unity's IosSources calls it.
            new ProductPlugin("Packages/com.companionintelligence.geo/Plugins/iOS/CompanionGeoLocation.mm", CompanionProduct.Compass, BuildTarget.iOS),
            // Scan's background time for a scan's requests, its camera authorization and the thermal state on iOS;
            // BackgroundTask, RuntimePermissions and DeviceStatus (Companion.Capture.Runtime) call it.
            new ProductPlugin("Packages/com.companionintelligence.capture/Plugins/iOS/CompanionCapture.mm", CompanionProduct.Scan, BuildTarget.iOS),
        };

        /// <summary>
        /// Whether a build with <paramref name="defines"/> meets <paramref name="constraints"/>, read as Unity reads a
        /// plug-in's or an assembly definition's define constraints: every constraint must hold; within one constraint,
        /// <c>||</c> separates alternatives, and <c>!</c> before a symbol means it must not be defined.
        /// </summary>
        public static bool Meets(IEnumerable<string> defines, IEnumerable<string> constraints)
        {
            var defined = new HashSet<string>(defines ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            foreach (var constraint in constraints ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(constraint)) continue;
                bool holds = constraint.Split(new[] { "||" }, StringSplitOptions.None)
                    .Select(term => term.Trim())
                    .Any(term => term.StartsWith("!", StringComparison.Ordinal)
                        ? !defined.Contains(term.Substring(1).Trim())
                        : defined.Contains(term));
                if (!holds) return false;
            }
            return true;
        }

        /// <summary>
        /// What is wrong with one plug-in's import settings, or null when nothing is: it must exist as a native plug-in,
        /// be enabled for its platform, and carry exactly its product's define constraint.
        /// </summary>
        internal static string Problem(ProductPlugin plugin, bool found, bool native, bool onPlatform, string[] constraints)
        {
            if (!found) return plugin.Path + " is not a plug-in in this project. If it moved, update ProductPlugins.ProductOnly.";
            if (!native) return plugin.Path + " is not a native plug-in.";
            if (!onPlatform) return plugin.Path + " is not enabled for " + plugin.Platform + ", so not even " + DeviceCatalog.ProductName(plugin.Product) + " would get it.";
            var have = constraints ?? new string[0];
            if (!have.SequenceEqual(plugin.Constraints, StringComparer.Ordinal))
                return plugin.Path + " has the define constraints [" + string.Join(", ", have) + "], not [" + string.Join(", ", plugin.Constraints) +
                       "], so other products' builds would get it too. Set them in its import settings (the .meta file).";
            return null;
        }

        /// <summary>The problems with every product-only plug-in's import settings in this project; empty when all are right.</summary>
        public static List<string> ImportProblems()
        {
            var problems = new List<string>();
            foreach (var plugin in ProductOnly)
            {
                var importer = AssetImporter.GetAtPath(plugin.Path) as PluginImporter;
                string problem = importer == null
                    ? Problem(plugin, false, false, false, null)
                    : Problem(plugin, true, importer.isNativePlugin, importer.GetCompatibleWithPlatform(plugin.Platform), importer.DefineConstraints);
                if (problem != null) problems.Add(problem);
            }
            return problems;
        }

        /// <summary>
        /// The problems with the <c>project.pbxproj</c> Unity wrote for <paramref name="product"/>'s iOS build: another
        /// product's plug-in named in it, or one of its own missing. Empty when it is right.
        /// </summary>
        public static List<string> CheckXcodeProject(string pbxproj, CompanionProduct product)
        {
            var problems = new List<string>();
            foreach (var plugin in ProductOnly.Where(p => p.Platform == BuildTarget.iOS))
            {
                bool named = (pbxproj ?? string.Empty).IndexOf(plugin.FileName, StringComparison.Ordinal) >= 0;
                if (plugin.Product != product && named)
                    problems.Add("The " + DeviceCatalog.ProductName(product) + " Xcode project names " + plugin.FileName + ", which only " +
                                 DeviceCatalog.ProductName(plugin.Product) + " builds may carry.");
                else if (plugin.Product == product && !named)
                    problems.Add("The " + DeviceCatalog.ProductName(product) + " Xcode project lacks its own plug-in " + plugin.FileName +
                                 ": was the product define passed to the build?");
            }
            return problems;
        }

        /// <summary>The product-only plug-ins the <c>project.pbxproj</c> names, by file name.</summary>
        public static string[] NamedIn(string pbxproj) =>
            ProductOnly.Where(p => p.Platform == BuildTarget.iOS && (pbxproj ?? string.Empty).IndexOf(p.FileName, StringComparison.Ordinal) >= 0)
                .Select(p => p.FileName).ToArray();
    }

    /// <summary>
    /// Stops a build when a product-only plug-in has lost its define constraint (a reset in the Inspector, a rewritten
    /// <c>.meta</c>), before Unity would copy it into every product's build. It checks on every platform, so the
    /// gate's default Android build catches it too.
    /// </summary>
    public sealed class ProductPluginGuard : IPreprocessBuildWithReport
    {
        public int callbackOrder => -900;

        public void OnPreprocessBuild(BuildReport report)
        {
            var problems = ProductPlugins.ImportProblems();
            if (problems.Count > 0)
                throw new BuildFailedException("Product-only plug-ins are not set up: " + string.Join(" ", problems));
        }
    }
}
