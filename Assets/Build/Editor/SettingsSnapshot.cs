using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// Keeps a build from changing the project's tracked settings. Before a build it copies
    /// <c>ProjectSettings/ProjectSettings.asset</c> and every file under <c>Assets/XR</c> and <c>Assets/Settings</c>
    /// (the URP assets, whose shader prefilter data URP rewrites for each build's platform). After the build it puts
    /// Player Settings back from that copy (through the serialized object, so the editor's in-memory settings match
    /// the file) and restores the assets, so <c>git status</c> stays clean.
    /// </summary>
    public sealed class SettingsSnapshot
    {
        const string PlayerSettingsPath = "ProjectSettings/ProjectSettings.asset";
        static readonly string[] Folders = { "Assets/XR", "Assets/Settings" };

        readonly string _dir;
        readonly List<string> _files = new List<string>();

        SettingsSnapshot(string dir)
        {
            _dir = dir;
        }

        public static SettingsSnapshot Take()
        {
            AssetDatabase.SaveAssets();
            var dir = Path.Combine("Library", "CompanionBuild", "snapshot");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var snapshot = new SettingsSnapshot(dir);
            Copy(PlayerSettingsPath, Path.Combine(dir, PlayerSettingsPath));
            foreach (var file in FilesUnder(Folders))
            {
                snapshot._files.Add(file);
                Copy(file, Path.Combine(dir, file));
            }
            return snapshot;
        }

        public void Restore()
        {
            // Player Settings: load the copy as a detached object and copy it over the live singleton.
            var copy = Path.Combine(_dir, PlayerSettingsPath);
            var loaded = InternalEditorUtility.LoadSerializedFileAndForget(copy);
            var saved = loaded != null ? loaded.FirstOrDefault(o => o is PlayerSettings) : null;
            var live = Unsupported.GetSerializedAssetInterfaceSingleton("PlayerSettings");
            if (saved != null && live != null)
            {
                EditorUtility.CopySerialized(saved, live);
                AssetDatabase.SaveAssets();
            }
            else
            {
                Debug.LogWarning("[Companion.Build] Could not reload Player Settings from the snapshot; ProjectSettings.asset may show build changes.");
            }
            if (loaded != null)
            {
                foreach (var o in loaded)
                {
                    if (o != null) UnityEngine.Object.DestroyImmediate(o);
                }
            }

            // Assets: put every file back and drop files the build created.
            var created = FilesUnder(Folders).Except(_files).ToList();
            foreach (var file in _files) Copy(Path.Combine(_dir, file), file);
            foreach (var file in created.Where(f => !f.EndsWith(".meta", StringComparison.Ordinal)))
                AssetDatabase.DeleteAsset(file);
            foreach (var file in created.Where(f => f.EndsWith(".meta", StringComparison.Ordinal) && File.Exists(f)))
                File.Delete(file);
            foreach (var file in _files.Where(f => !f.EndsWith(".meta", StringComparison.Ordinal)))
                AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceUpdate);
            AssetDatabase.Refresh();
        }

        /// <summary>Whether a snapshot holds the file at <paramref name="path"/> (relative to the project), so a build that
        /// changes it leaves it as it was.</summary>
        internal static bool Covers(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            path = path.Replace('\\', '/');
            return path == PlayerSettingsPath || Folders.Any(folder => path.StartsWith(folder + "/", StringComparison.Ordinal));
        }

        static IEnumerable<string> FilesUnder(IEnumerable<string> folders) =>
            folders.Where(Directory.Exists)
                .SelectMany(folder => Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                .Select(f => f.Replace('\\', '/'));

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to) ?? ".");
            File.Copy(from, to, true);
        }
    }
}
