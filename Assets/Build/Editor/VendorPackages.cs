using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Companion.Core.Devices;
using UnityEditor;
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

        /// <summary>
        /// Folders whose files are listed before a vendor build. Meta XR Core, for one, writes its settings into
        /// <c>Assets/Oculus</c>, <c>Assets/Resources</c> and <c>Assets/StreamingAssets</c> as it imports; Resources ship
        /// in every build, so whatever the SDK added goes again when its build ends (tools/build.sh does the same when a
        /// run fails before the builder can).
        /// </summary>
        static readonly string[] InventoryRoots = { "Assets", "ProjectSettings" };
        const string InventoryName = "inventory.txt";
        const string CommitName = "commit.txt";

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
            string commit = null;
            // A backup is good only while the manifest still holds the vendor package it was taken for. With none there, a
            // backup found here is left over from a run that never cleaned up: take a fresh one.
            if (!File.Exists(backup) || !HoldsVendorPackage(File.ReadAllText(ManifestPath)))
            {
                File.Copy(ManifestPath, backup, true);
                if (File.Exists(LockPath)) File.Copy(LockPath, Path.Combine(BackupDir, "packages-lock.json"), true);
                File.WriteAllLines(Path.Combine(BackupDir, InventoryName), Inventory());
                commit = CLI.CommitOf(Directory.GetCurrentDirectory());
            }

            var manifest = File.ReadAllText(ManifestPath);
            var wanted = new HashSet<string>(profile.Packages.Select(p => p.Name));
            foreach (var package in BuildMatrix.AllVendorPackages())
            {
                if (!wanted.Contains(package.Name)) manifest = RemoveDependency(manifest, package.Name);
            }
            foreach (var package in profile.Packages)
            {
                if (InManifest(manifest, package.Name)) continue;
                string source = profile.Product == CompanionProduct.Compass && package.Name == BuildMatrix.PicoIntegrationSdk.Name
                    ? PreparePicoSdk()
                    : package.Source;
                manifest = AddDependency(manifest, package.Name, source);
            }
            File.WriteAllText(ManifestPath, manifest);
            // Last: a manifest younger than this file was changed by somebody else.
            if (commit != null) File.WriteAllText(Path.Combine(BackupDir, CommitName), commit);
        }

        // The optional SpatialAudio editor in PICO 3.4 calls GetInstanceID(), removed in Unity 6.6.
        // Check out the pinned SDK without that module. The PXR runtime and manifest processor are unchanged.
        static string PreparePicoSdk()
        {
            string[] pin = BuildMatrix.PicoIntegrationSdk.Source.Split('#');
            // Unity refuses file: dependencies under Library. Keep this versioned checkout in ignored build scratch.
            string path = Path.Combine(".utmp", "pico-" + pin[1]);
            Directory.CreateDirectory(path);
            void Git(string args)
            {
                var start = new System.Diagnostics.ProcessStartInfo("git", args)
                {
                    WorkingDirectory = Path.GetFullPath(path),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                start.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
                using (var git = System.Diagnostics.Process.Start(start))
                {
                    git.WaitForExit();
                    if (git.ExitCode != 0) throw new InvalidOperationException("Could not stage the PICO Integration SDK: git " + args);
                }
            }
            Git("init -q");
            Git("fetch --depth 1 " + pin[0] + " " + pin[1]);
            Git("checkout " + pin[1] + " -- . :(exclude)SpatialAudio :(exclude)SpatialAudio.meta");
            return "file:../" + path.Replace('\\', '/');
        }

        /// <summary>Puts the committed manifest and lock file back, if a vendor build changed them.</summary>
        public static bool RestoreIfChanged()
        {
            var backup = Path.Combine(BackupDir, "manifest.json");
            if (!File.Exists(backup)) return false;
            if (!HoldsVendorPackage(File.ReadAllText(ManifestPath)))
            {
                // Left over from a failed run whose manifest was already put back. Restoring it, or deleting what is new
                // since its inventory, would undo later work.
                Directory.Delete(BackupDir, true);
                Debug.Log("[Companion.Build] Discarded a stale package backup; the manifest and project files are left as they are.");
                return false;
            }
            File.Copy(backup, ManifestPath, true);
            var lockBackup = Path.Combine(BackupDir, "packages-lock.json");
            if (File.Exists(lockBackup)) File.Copy(lockBackup, LockPath, true);
            var inventory = Path.Combine(BackupDir, InventoryName);
            if (File.Exists(inventory)) RemoveCreatedFiles(new HashSet<string>(File.ReadAllLines(inventory)));
            Directory.Delete(BackupDir, true);
            Debug.Log("[Companion.Build] Put Packages/manifest.json back; Unity resolves the committed package set when it next starts.");
            return true;
        }

        /// <summary>
        /// What <see cref="CLI.CommitOf"/> said before the builder put a vendor SDK into the manifest. Null when it holds none,
        /// or when the project was changed after that: an interrupted build leaves the SDK in the manifest for the next one.
        /// </summary>
        internal static string CommitBefore()
        {
            var file = Path.Combine(BackupDir, CommitName);
            if (!File.Exists(file) || !HoldsVendorPackage(File.ReadAllText(ManifestPath))) return null;
            DateTime prepared = File.GetLastWriteTimeUtc(file), editorStarted = DateTime.UtcNow.AddSeconds(-EditorApplication.timeSinceStartup);
            var changed = CLI.ChangedFiles(Directory.GetCurrentDirectory());
            return changed == null || changed.Any(f => !IsTheBuilders(f, prepared, editorStarted)) ? null : File.ReadAllText(file);
        }

        /// <summary>
        /// Whether a changed file is the vendor build's own work: the manifest as <see cref="Prepare"/> left it, its lock file, and
        /// what the SDK writes as this editor imports it. A deleted file never is.
        /// </summary>
        internal static bool IsTheBuilders(string file, DateTime prepared, DateTime editorStarted)
        {
            if (file == LockPath) return true;
            DateTime written = File.GetLastWriteTimeUtc(file);
            return written >= editorStarted || (file == ManifestPath && written <= prepared);
        }

        static bool HoldsVendorPackage(string manifestJson) =>
            BuildMatrix.AllVendorPackages().Any(p => InManifest(manifestJson, p.Name));

        /// <summary>Every file under the roots, and every folder as "path/".</summary>
        static IEnumerable<string> Inventory() =>
            InventoryRoots.Where(Directory.Exists).SelectMany(root =>
                    Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                        .Concat(Directory.GetDirectories(root, "*", SearchOption.AllDirectories).Select(d => d + "/")))
                .Select(f => f.Replace('\\', '/'));

        /// <summary>Deletes the files, then the folders, that were not there when the inventory was taken.</summary>
        static void RemoveCreatedFiles(HashSet<string> before)
        {
            var now = Inventory().ToList();
            var created = now.Where(f => !f.EndsWith("/", StringComparison.Ordinal) && !before.Contains(f)).ToList();
            foreach (var file in created) File.Delete(file);
            foreach (var dir in now.Where(d => d.EndsWith("/", StringComparison.Ordinal) && !before.Contains(d))
                         .Select(d => d.TrimEnd('/'))
                         .OrderByDescending(d => d.Length))
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            // No AssetDatabase.Refresh here: while the SDK is still loaded, a refresh lets its editor code write its
            // settings again (Meta's ImmersiveDebuggerSettings did). The next editor start, without the SDK, imports the
            // project as it now is.
            if (created.Count > 0)
                Debug.Log("[Companion.Build] Removed " + created.Count + " file(s) the vendor SDK wrote into the project: " +
                          string.Join(", ", created.Where(f => !f.EndsWith(".meta", StringComparison.Ordinal)).Take(12)));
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
