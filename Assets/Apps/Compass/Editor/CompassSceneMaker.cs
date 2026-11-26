using System.IO;
using Companion.Core.Settings;
using Companion.Core.XR;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Companion.Apps.Compass.Editor
{
    /// <summary>
    /// Makes Compass's scene and settings assets from code, so they are the same on every machine and a merge never has
    /// to resolve scene YAML by hand. The scene holds one GameObject with core's rig and <see cref="CompassApp"/>, which
    /// builds the rest at start. Run from the menu, or in batch mode:
    /// <code>Unity -batchmode -quit -projectPath . -executeMethod Companion.Apps.Compass.Editor.CompassSceneMaker.MakeAll</code>
    /// </summary>
    public static class CompassSceneMaker
    {
        public const string ScenePath = "Assets/Apps/Compass/Scenes/Compass.unity";
        public const string SettingsPath = "Assets/Apps/Compass/Settings/CompassSettings.asset";
        public const string EndpointsPath = "Assets/Apps/Compass/Settings/CompassEndpoints.asset";

        [MenuItem("Companion/Compass/Make scene and settings")]
        public static void MakeAll()
        {
            CompassSettings settings = MakeSettings();
            MakeScene(settings);
            AssetDatabase.SaveAssets();
            Debug.Log("[Compass] Scene and settings are at " + ScenePath + " and " + SettingsPath + ".");
        }

        private static CompassSettings MakeSettings()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
            var endpoints = AssetDatabase.LoadAssetAtPath<ServiceEndpoints>(EndpointsPath);
            if (endpoints == null)
            {
                // The user's own CI-Server has no default: it is theirs to enter (Memory stays empty).
                endpoints = ServiceEndpoints.CreateEmpty();
                AssetDatabase.CreateAsset(endpoints, EndpointsPath);
            }
            var settings = AssetDatabase.LoadAssetAtPath<CompassSettings>(SettingsPath);
            if (settings == null)
            {
                settings = ScriptableObject.CreateInstance<CompassSettings>();
                AssetDatabase.CreateAsset(settings, SettingsPath);
            }
            settings.endpoints = endpoints;
            EditorUtility.SetDirty(settings);
            return settings;
        }

        private static void MakeScene(CompassSettings settings)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("Compass");
            root.AddComponent<CompanionRig>();
            var app = root.AddComponent<CompassApp>();
            app.settings = settings;
            EditorSceneManager.SaveScene(scene, ScenePath);
        }
    }
}
