using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.PackageManager;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// Vendor SDKs that clash, or that their licence keeps out of the repo, are in <c>Packages/manifest.json</c> only
    /// for the length of their own device's build. Unity resolves packages when it starts, so a build that needs a
    /// different package set changes the manifest and asks to be run again (exit code 3); <c>tools/build.sh</c> does that
    /// by itself. The run that builds puts the manifest and lock file back afterwards, so the next run starts from
    /// the committed package set.
    /// </summary>
    public static class VendorPackages
    {
        const string ManifestPath = "Packages/manifest.json";
        const string LockPath = "Packages/packages-lock.json";
        static readonly string BackupDir = Path.Combine("Library", "CompanionBuild", "packages");

        /// <summary>True when the manifest holds the profile's vendor packages and no other vendor's.</summary>
        public static bool IsReady(BuildProfile profile, out string[] add, out string[] remove)
        {
            var manifest = File.ReadAllText(ManifestPath);
            add = profile.Packages.Where(p => !InManifest(manifest, p.Name)).Select(p => p.Name).ToArray();
            var wanted = new HashSet<string>(profile.Packages.Select(p => p.Name));
            remove = BuildMatrix.AllVendorPackages().Where(p => !wanted.Contains(p.Name) && InManifest(manifest, p.Name))
                .Select(p => p.Name).ToArray();
            return add.Length == 0 && remove.Length == 0;
        }

        /// <summary>
        /// Rewrites the manifest for the profile, after keeping the committed one (and its lock file) once. Takes
        /// effect when Unity next starts.
        /// </summary>
        public static void Prepare(BuildProfile profile)
        {
            Directory.CreateDirectory(BackupDir);
            var backup = Path.Combine(BackupDir, "manifest.json");
            if (!File.Exists(backup))
            {
                File.Copy(ManifestPath, backup, true);
                if (File.Exists(LockPath)) File.Copy(LockPath, Path.Combine(BackupDir, "packages-lock.json"), true);
            }

            var manifest = File.ReadAllText(ManifestPath);
            var wanted = new HashSet<string>(profile.Packages.Select(p => p.Name));
            foreach (var package in BuildMatrix.AllVendorPackages())
            {
                if (!wanted.Contains(package.Name)) manifest = RemoveDependency(manifest, package.Name);
            }
            foreach (var package in profile.Packages)
            {
                if (!InManifest(manifest, package.Name)) manifest = AddDependency(manifest, package.Name, package.Source);
            }
            File.WriteAllText(ManifestPath, manifest);
        }

        /// <summary>Puts the committed manifest and lock file back, if a vendor build changed them.</summary>
        public static bool RestoreIfChanged()
        {
            var backup = Path.Combine(BackupDir, "manifest.json");
            if (!File.Exists(backup)) return false;
            File.Copy(backup, ManifestPath, true);
            var lockBackup = Path.Combine(BackupDir, "packages-lock.json");
            if (File.Exists(lockBackup)) File.Copy(lockBackup, LockPath, true);
            Directory.Delete(BackupDir, true);
            Debug.Log("[Companion.Build] Put Packages/manifest.json back; Unity resolves the committed package set when it next starts.");
            return true;
        }

        public static bool IsInstalled(string packageName) =>
            UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().Any(p => p.name == packageName);

        internal static bool InManifest(string manifestJson, string packageName) =>
            Regex.IsMatch(manifestJson, "\"" + Regex.Escape(packageName) + "\"\\s*:");

        internal static string AddDependency(string manifestJson, string name, string source)
        {
            var match = Regex.Match(manifestJson, "\"dependencies\"\\s*:\\s*\\{");
            if (!match.Success) throw new InvalidOperationException("Packages/manifest.json has no dependencies block.");
            int at = match.Index + match.Length;
            return manifestJson.Substring(0, at) + "\n    \"" + name + "\": \"" + source + "\"," + manifestJson.Substring(at);
        }

        internal static string RemoveDependency(string manifestJson, string name)
        {
            var line = new Regex("^\\s*\"" + Regex.Escape(name) + "\"\\s*:\\s*\"[^\"]*\"\\s*,?\\s*\\r?\\n", RegexOptions.Multiline);
            var result = line.Replace(manifestJson, string.Empty);
            // A removed last entry can leave a trailing comma before the closing brace.
            return Regex.Replace(result, ",(\\s*\\})", "$1");
        }
    }
}
