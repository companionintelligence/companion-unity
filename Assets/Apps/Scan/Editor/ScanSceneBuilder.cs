using System.IO;
using Companion.Core.Settings;
using Companion.Core.XR;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Companion.Apps.Scan.Editor
{
    /// Writes the Scan app's scene, its server addresses and its scene list. Run it from the menu (Companion > Scan >
    /// Write the Scan scene) or headless:
    ///
    ///   Unity -batchmode -quit -projectPath . -executeMethod Companion.Apps.Scan.Editor.ScanSceneBuilder.Build
    ///
    /// The builder (Companion.Build.CLI) then builds Assets/Apps/Scan/build-scenes.txt's scenes for `-product scan`.
    public static class ScanSceneBuilder
    {
        public const string AppFolder = "Assets/Apps/Scan";
        public const string ScenePath = AppFolder + "/Scenes/Scan.unity";
        public const string EndpointsPath = AppFolder + "/Settings/ScanEndpoints.asset";
        public const string SceneListPath = AppFolder + "/build-scenes.txt";

        /// The kit's detection service. PlayerPrefs and the environment override it. The asset names no Scan server, since
        /// the repository is public: it is typed in Settings, or comes from the environment or a build's -scanServerUrl.
        public const string DetectionUrl = "https://beta-glass.capybara-ulmer.ts.net:8010";

        [MenuItem("Companion/Scan/Write the Scan scene")]
        public static void Build()
        {
            ServiceEndpoints endpoints = WriteEndpoints();
            WriteScene(endpoints);
            File.WriteAllText(SceneListPath,
                "# The Scan app's scenes, for Companion.Build.CLI (the first is the start scene).\n" + ScenePath + "\n");
            AssetDatabase.ImportAsset(SceneListPath);
            AssetDatabase.SaveAssets();
            Debug.Log("[scan] wrote " + ScenePath + ", " + EndpointsPath + " and " + SceneListPath);
        }

        private static ServiceEndpoints WriteEndpoints()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(EndpointsPath) ?? AppFolder);
            var endpoints = AssetDatabase.LoadAssetAtPath<ServiceEndpoints>(EndpointsPath);
            if (endpoints == null)
            {
                endpoints = ScriptableObject.CreateInstance<ServiceEndpoints>();
                AssetDatabase.CreateAsset(endpoints, EndpointsPath);
            }
            endpoints.SetAssetValue(CompanionService.ScanServer, string.Empty);
            endpoints.SetAssetValue(CompanionService.Detection, DetectionUrl);
            EditorUtility.SetDirty(endpoints);
            AssetDatabase.SaveAssets();
            return endpoints;
        }

        private static void WriteScene(ServiceEndpoints endpoints)
        {
            string previous = SceneManager.GetActiveScene().path;
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var light = new GameObject("Directional Light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1f;
            light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            new GameObject("Companion Rig").AddComponent<CompanionRig>();
            var app = new GameObject("Companion Scan").AddComponent<ScanApp>();
            app.endpoints = endpoints;

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath) ?? AppFolder);
            EditorSceneManager.SaveScene(scene, ScenePath);
            if (!string.IsNullOrEmpty(previous) && File.Exists(previous)) EditorSceneManager.OpenScene(previous);
        }
    }
}
