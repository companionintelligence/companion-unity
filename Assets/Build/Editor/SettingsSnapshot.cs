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
    /// <c>ProjectSettings/ProjectSettings.asset</c> and every asset under <c>Assets/XR</c>; after the build it puts
    /// Player Settings back from that copy (through the serialized object, so the editor's in-memory settings match
    /// the file) and restores the XR assets, so <c>git status</c> stays clean.
    /// </summary>
    public sealed class SettingsSnapshot
    {
        const string PlayerSettingsPath = "ProjectSettings/ProjectSettings.asset";
        const string XrFolder = "Assets/XR";

        readonly string _dir;
        readonly List<string> _xrFiles = new List<string>();
        readonly bool _xrFolderExisted;

        SettingsSnapshot(string dir)
        {
            _dir = dir;
            _xrFolderExisted = Directory.Exists(XrFolder);
        }

        public static SettingsSnapshot Take()
        {
            AssetDatabase.SaveAssets();
            var dir = Path.Combine("Library", "CompanionBuild", "snapshot");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var snapshot = new SettingsSnapshot(dir);
            Copy(PlayerSettingsPath, Path.Combine(dir, PlayerSettingsPath));
            if (snapshot._xrFolderExisted)
            {
                foreach (var file in Directory.GetFiles(XrFolder, "*", SearchOption.AllDirectories))
                {
                    var path = file.Replace('\\', '/');
                    snapshot._xrFiles.Add(path);
                    Copy(path, Path.Combine(dir, path));
                }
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

            // XR assets: put every file back and drop files the build created.
            var created = Directory.Exists(XrFolder)
                ? Directory.GetFiles(XrFolder, "*", SearchOption.AllDirectories).Select(f => f.Replace('\\', '/')).Except(_xrFiles).ToList()
                : new List<string>();
            foreach (var file in _xrFiles) Copy(Path.Combine(_dir, file), file);
            foreach (var file in created.Where(f => !f.EndsWith(".meta", StringComparison.Ordinal)))
                AssetDatabase.DeleteAsset(file);
            foreach (var file in created.Where(f => f.EndsWith(".meta", StringComparison.Ordinal) && File.Exists(f))) File.Delete(file);
            foreach (var file in _xrFiles.Where(f => !f.EndsWith(".meta", StringComparison.Ordinal)))
                AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceUpdate);
            AssetDatabase.Refresh();
        }

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to) ?? ".");
            File.Copy(from, to, true);
        }
    }
}
