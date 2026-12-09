using System;
using System.IO;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.XR;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.XR.ARFoundation;

namespace Companion.Build
{
    /// <summary>
    /// One-time, idempotent project set-up: the URP renderers AR Foundation needs, the XR settings assets (with no
    /// active loader: each build assigns its own), baseline Player Settings, the product icons and the minimal scenes.
    /// Run it with <c>-executeMethod Companion.Build.CLI.Setup</c>; builds also make sure of the icons and scenes.
    /// </summary>
    public static class ProjectSetup
    {
        static readonly string[] Renderers = { "Assets/Settings/Mobile_Renderer.asset", "Assets/Settings/PC_Renderer.asset" };
        static readonly string[] PipelineAssets = { "Assets/Settings/Mobile_RPAsset.asset", "Assets/Settings/PC_RPAsset.asset" };

        public static void Run()
        {
            ConfigureRenderers();
            ConfigureBaselinePlayerSettings();
            ConfigureXrAssets();
            EnsureAssets(overwrite: false);
            AssetDatabase.SaveAssets();
            Debug.Log("[Companion.Build] Project set-up done.");
        }

        /// <summary>
        /// Icons and minimal scenes, made when missing (or always, with <paramref name="overwrite"/>). Scan's and Avatar's
        /// icons are art, not placeholders, so a placeholder never replaces one.
        /// </summary>
        public static void EnsureAssets(bool overwrite)
        {
            foreach (var product in DeviceCatalog.Products)
            {
                var iconPath = "Assets/Build/Icons/" + DeviceCatalog.ProductId(product) + ".png";
                if ((overwrite && !HasArtIcon(product)) || !File.Exists(iconPath)) IconMaker.Write(product, iconPath);
                var scenePath = BuildMatrix.MinimalScenePath(product);
                if (overwrite || !File.Exists(scenePath)) MakeMinimalScene(product, scenePath);
            }
        }

        /// <summary>Whether the product's icon is drawn by its own repository, not <see cref="IconMaker"/>.</summary>
        static bool HasArtIcon(CompanionProduct product) => product == CompanionProduct.Scan || product == CompanionProduct.Avatar;

        /// <summary>AR Foundation draws the phone camera feed through a URP renderer feature.</summary>
        static void ConfigureRenderers()
        {
            foreach (var path in Renderers)
            {
                var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (data == null) { Debug.LogWarning("[Companion.Build] No URP renderer at " + path); continue; }
                // SSAO is costly on headsets and phones (OpenXR's validation warns about it); the template's PC renderer
                // has it, and the desktop test builds do not need it.
                foreach (var ssao in data.rendererFeatures.Where(f => f != null && f.GetType().Name == "ScreenSpaceAmbientOcclusion").ToList())
                {
                    data.rendererFeatures.Remove(ssao);
                    AssetDatabase.RemoveObjectFromAsset(ssao);
                    UnityEngine.Object.DestroyImmediate(ssao, true);
                    data.SetDirty();
                    EditorUtility.SetDirty(data);
                    Debug.Log("[Companion.Build] Removed SSAO from " + path);
                }
                if (data.rendererFeatures.Any(f => f is ARBackgroundRendererFeature)) continue;
                var feature = ScriptableObject.CreateInstance<ARBackgroundRendererFeature>();
                feature.name = "ARBackgroundRendererFeature";
                AssetDatabase.AddObjectToAsset(feature, data);
                data.rendererFeatures.Add(feature);
                data.SetDirty();
                EditorUtility.SetDirty(data);
                Debug.Log("[Companion.Build] Added the AR background renderer feature to " + path);
            }
            foreach (var path in PipelineAssets)
            {
                var asset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(path);
                if (asset == null) continue;
                // Passthrough needs the camera's alpha to reach the compositor; HDR buffers and post effects get in
                // the way on Quest (Meta OpenXR's graphics settings page), and phones gain nothing from HDR here.
                if (path.Contains("Mobile") && asset.supportsHDR)
                {
                    asset.supportsHDR = false;
                    EditorUtility.SetDirty(asset);
                }
            }
        }

        static void ConfigureBaselinePlayerSettings()
        {
            PlayerSettings.companyName = "Companion Intelligence";
            PlayerSettings.productName = "Companion";
            PlayerSettings.colorSpace = ColorSpace.Linear;
            foreach (var target in new[] { NamedBuildTarget.Android, NamedBuildTarget.iOS, NamedBuildTarget.Standalone })
            {
                if (PlayerSettings.GetApplicationIdentifier(target) != "com.companionintelligence.unity")
                    PlayerSettings.SetApplicationIdentifier(target, "com.companionintelligence.unity");
            }
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.iOS, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.insecureHttpOption = InsecureHttpOption.NotAllowed;
        }

        /// <summary>XR Plug-in Management for Android, iOS and desktop, and the OpenXR feature list, all inactive.</summary>
        static void ConfigureXrAssets()
        {
            foreach (var group in new[] { BuildTargetGroup.Android, BuildTargetGroup.iOS, BuildTargetGroup.Standalone })
            {
                var manager = XrConfigurator.EnsureManager(group);
                var general = XrConfigurator.EnsureGeneralSettings().SettingsForBuildTarget(group);
                general.InitManagerOnStart = false;
                EditorUtility.SetDirty(general);
                EditorUtility.SetDirty(manager);
            }
            FeatureHelpers.RefreshFeatures(BuildTargetGroup.Android);

            var arcore = UnityEditor.XR.ARCore.ARCoreSettings.GetOrCreateSettings();
            arcore.requirement = UnityEditor.XR.ARCore.ARCoreSettings.Requirement.Required;
            // Depth optional: "Required" (the enum's first value, so the default) makes the manifest require
            // com.google.ar.core.depth, and Google Play then hides the apps from ARCore phones without depth. No app
            // needs depth yet; one that does should ask the core session for a per-product setting.
            arcore.depth = UnityEditor.XR.ARCore.ARCoreSettings.Requirement.Optional;
            EditorUtility.SetDirty(arcore);
            var arkit = UnityEditor.XR.ARKit.ARKitSettings.GetOrCreateSettings();
            arkit.requirement = UnityEditor.XR.ARKit.ARKitSettings.Requirement.Required;
            EditorUtility.SetDirty(arkit);
        }

        /// <summary>The minimal scene: a light, the rig and the product's info panel.</summary>
        public static void MakeMinimalScene(CompanionProduct product, string path)
        {
            var previous = SceneManager.GetActiveScene().path;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var light = new GameObject("Directional Light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1f;
            light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            new GameObject("Companion Rig").AddComponent<CompanionRig>();
            var info = new GameObject("Product Info").AddComponent<ProductInfoPanel>();
            info.product = product;

            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? "Assets");
            EditorSceneManager.SaveScene(scene, path);
            Debug.Log("[Companion.Build] Wrote " + path);
            if (!string.IsNullOrEmpty(previous) && File.Exists(previous)) EditorSceneManager.OpenScene(previous);
        }
    }
}
