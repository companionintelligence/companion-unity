using System.IO;
using Companion.AI.Avatar;
using Companion.AI.Unity;
using Companion.Core.XR;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Companion.Avatar.EditorTools
{
    /// <summary>
    /// Builds Companion Avatar's config assets and its scene, so both are made by code and can be rebuilt the same way:
    ///   Unity -batchmode -quit -projectPath . -executeMethod Companion.Avatar.EditorTools.AvatarSceneBuilder.Build
    /// or Companion > Avatar > Rebuild scene. The scene has the core rig (built for the device at start), the avatar
    /// (<c>CI_Companion.glb</c> with lip sync, gaze, blinks and conversation-state body motion, and the Green Orb that Settings can show in its place),
    /// the language model and its reply check, speech in and out,
    /// the conversation loop, the app and its settings panel. The config assets preset the tailnet servers from the repo
    /// README; the settings panel, PlayerPrefs and the environment override them.
    /// </summary>
    public static class AvatarSceneBuilder
    {
        public const string AppFolder = "Assets/Apps/Avatar";
        public const string ScenePath = AppFolder + "/Scenes/Avatar.unity";
        public const string ConfigFolder = AppFolder + "/Config";
        public const string LlmPath = ConfigFolder + "/AvatarLlm.asset";
        public const string VoicePath = ConfigFolder + "/AvatarVoice.asset";
        public const string AiPath = ConfigFolder + "/AvatarAi.asset";
        public const string ModelPath = "Packages/com.companionintelligence.ai/Runtime/Avatar/Models/CI_Companion.glb";
        public const string OrbShaderPath = "Packages/com.companionintelligence.ai/Runtime/Avatar/Shaders/CompanionOrb.shader";
        public const string SceneListPath = AppFolder + "/build-scenes.txt";

        public const string LlmServer = "https://beta-red.capybara-ulmer.ts.net:11443";
        public const string SpeechServer = "https://beta-red.capybara-ulmer.ts.net:18000";

        [MenuItem("Companion/Avatar/Rebuild scene")]
        public static void BuildFromMenu() => Build();

        /// <summary>The batch-mode entry point.</summary>
        public static void Build()
        {
            Directory.CreateDirectory(ConfigFolder);
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            AssetDatabase.Refresh();

            // The scene first: opening a new scene unloads assets nothing references, and a reference to an unloaded
            // asset reads as null through SerializedProperty, so the config assets are made or loaded after it.
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var llm = LoadOrCreate<LlmConfig>(LlmPath);
            llm.settings.endpoint = LlmServer;
            llm.settings.defaultModel = "llava:7b";
            EditorUtility.SetDirty(llm);

            var voice = LoadOrCreate<VoiceConfig>(VoicePath);
            voice.settings.selfHostedBaseUrl = SpeechServer;
            EditorUtility.SetDirty(voice);

            var ai = LoadOrCreate<AiConfig>(AiPath);
            ai.llm = llm;
            ai.voice = voice;
            ai.llmModelChoices.Clear();
            ai.llmModelChoices.Add("llava:7b");
            ai.llmModelChoices.Add("gemma3:4b");
            EditorUtility.SetDirty(ai);
            AssetDatabase.SaveAssets();

            var light = new GameObject("Light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.55f, 0.58f, 0.6f);

            var rig = new GameObject("Companion Rig").AddComponent<CompanionRig>();

            // The avatar: the model, with lip sync, gaze and blinks. Its speech plays from its own AudioSource.
            var avatarObject = new GameObject("Avatar");
            var avatar = avatarObject.AddComponent<AvatarRig>();
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (model == null) Debug.LogError("[AvatarSceneBuilder] " + ModelPath + " did not import as a model (is glTFast installed?).");
            else
            {
                // A prefab instance of the model asset, so the scene follows the model when it is regenerated.
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(model, avatarObject.transform);
                instance.name = model.name;
                SetPrivate(avatar, "avatarRoot", instance.transform);
                avatar.EnsureAvatar();
            }
            var source = avatarObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0.8f;
            source.minDistance = 1.5f;
            var player = avatarObject.AddComponent<SpeechPlayer>();
            player.Configure(voice);
            var lipSync = avatarObject.AddComponent<AvatarLipSync>();
#if COMPANION_ULIPSYNC
            // The profile goes on before Configure, which adds the uLipSync component and hands it the profile, so the
            // scene saves it there too and uLipSync sizes its buffers for it when it is enabled.
            if (!AvatarLipSyncProfile.Apply(lipSync, AvatarLipSyncProfile.Load()))
                Debug.LogWarning("[AvatarSceneBuilder] The avatar has no uLipSync profile (" + AvatarLipSyncProfile.ProfilePath + ").");
#endif
            lipSync.Configure(source, avatar.Face);
            var gaze = avatarObject.AddComponent<GazeController>();
            gaze.SetRig(avatarObject.transform, avatar.Head);
            var blink = avatarObject.AddComponent<BlinkController>();
            blink.Configure(avatar.Face);
            var bodyMotion = avatarObject.AddComponent<AvatarBodyMotion>();

            // The Green Orb: the other avatar, chosen in Settings. It floats where a head would be, reads the same
            // AudioSource, and stays off until it is chosen. The scene's reference to the shader carries it into the build.
            var orbShader = AssetDatabase.LoadAssetAtPath<Shader>(OrbShaderPath);
            if (orbShader == null) throw new System.InvalidOperationException("[AvatarSceneBuilder] " + OrbShaderPath + " did not import as a shader.");
            var orbObject = new GameObject("Orb");
            orbObject.transform.SetParent(avatarObject.transform, false);
            orbObject.transform.localPosition = new Vector3(0f, OrbAvatar.DefaultHeight, 0f);
            var orb = orbObject.AddComponent<OrbAvatar>();
            orb.Configure(orbShader, source);
            orbObject.SetActive(false);

            // The intelligence: the language model and its reply check, speech-to-text, and the loop that joins them.
            var companion = new GameObject("Companion");
            var backend = companion.AddComponent<LanguageModelBackend>();
            backend.Configure(llm);
            var stt = companion.AddComponent<SpeechToText>();
            stt.Configure(voice);
            var runner = companion.AddComponent<ConversationRunner>();
            SetPrivate(runner, "languageModel", backend);
            SetPrivate(runner, "speechToText", stt);
            SetPrivate(runner, "speechPlayer", player);
            bodyMotion.Configure(avatar, runner);

            var appObject = new GameObject("Avatar App");
            var settings = appObject.AddComponent<AvatarSettingsPanel>();
            settings.Configure(ai, backend);
            var app = appObject.AddComponent<AvatarApp>();
            SetPrivate(app, "config", ai);
            SetPrivate(app, "conversation", runner);
            SetPrivate(app, "avatar", avatar);
            SetPrivate(app, "lipSync", lipSync);
            SetPrivate(app, "gaze", gaze);
            SetPrivate(app, "blink", blink);
            SetPrivate(app, "bodyMotion", bodyMotion);
            SetPrivate(app, "orb", orb);
            SetPrivate(app, "settings", settings);

            EditorSceneManager.SaveScene(scene, ScenePath);
            File.WriteAllText(SceneListPath, ScenePath + "\n");
            AssetDatabase.Refresh();
            Debug.Log("[AvatarSceneBuilder] Wrote " + ScenePath + ", " + SceneListPath + " and the config assets in " + ConfigFolder + ".");
        }

        private static T LoadOrCreate<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset != null) return asset;
            asset = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
            return asset;
        }

        private static void SetPrivate(Object target, string field, Object value)
        {
            if (value == null)
            {
                // A batch build must not save a scene with a missing reference; this fails the run instead.
                throw new System.InvalidOperationException("[AvatarSceneBuilder] " + target.GetType().Name + "." + field + " would be saved as null.");
            }
            using (var serialized = new SerializedObject(target))
            {
                var property = serialized.FindProperty(field);
                if (property == null)
                {
                    Debug.LogError("[AvatarSceneBuilder] " + target.GetType().Name + " has no field " + field + ".");
                    return;
                }
                property.objectReferenceValue = value;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }
    }
}
