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
    /// the conversation loop, the app and its settings panel. The config assets name no server (the repo is public): the
    /// LLM and speech addresses are typed in the settings panel, or come from PlayerPrefs or the environment.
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

        [MenuItem("Companion/Avatar/Rebuild scene")]
        public static void BuildFromMenu() => Build();

        /// <summary>The batch-mode entry point.</summary>
        public static void Build() => CreateScene(false);

        [MenuItem("Companion/Avatar/Build Night Shift")]
        public static void BuildNightShift() => CreateScene(true);

        public static void RebuildAndCheckNightShift()
        {
            BuildNightShift();
            CheckNightShift();
        }

        // Open the saved scene to catch broken prefab or clip references after a clean import.
        public static void CheckNightShift()
        {
            EditorSceneManager.OpenScene(AppFolder + "/Scenes/NightShift.unity");
            var room = Object.FindAnyObjectByType<TapeRoom>();
            var avatar = Object.FindAnyObjectByType<AvatarRig>();
            if (!room || !avatar || !room.welcome || !room.tapes || !room.screen ||
                !room.GetComponent<AudioSource>().clip || !room.GetComponentInParent<SpeechPlayer>())
                throw new System.Exception("Missing Night Shift rig or audio.");
            avatar.EnsureAvatar();
            if (!avatar.Face || !avatar.Head || !avatar.HasBodyBones || avatar.Face.sharedMesh.blendShapeCount < 67)
                throw new System.Exception("Incomplete Night Shift character.");
            int reels = 0;
            foreach (Transform t in room.GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("Rotor") && t.parent.name.StartsWith("Axle")) reels++;
            if (reels != 12 || room.welcome.length < 1f || room.tapes.length < 1f || room.screen.length < 1f)
                throw new System.Exception("Incomplete Night Shift tour.");
            int opaque = 0, glass = 0;
            foreach (var renderer in room.GetComponentsInChildren<MeshRenderer>(true))
            {
                var material = renderer.sharedMaterial;
                var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                if (!mesh || !mesh.HasVertexAttribute(VertexAttribute.Color) ||
                    !material || material.shader.name != "Companion/Avatar/Tape Room" ||
                    ShaderUtil.ShaderHasError(material.shader))
                    throw new System.Exception("Missing baked lighting on " + renderer.name);
                if (material.renderQueue == (int)RenderQueue.Transparent) glass++;
                else opaque++;
            }
            if (opaque != reels + 1 || glass != 1)
                throw new System.Exception("Night Shift needs the room, its glazing and twelve moving spindles.");
            var key = avatar.GetComponentInChildren<Light>();
            if (!key || Vector3.Dot(key.transform.forward, avatar.transform.forward) > -.5f)
                throw new System.Exception("Night Shift key must light the front of the operator.");
            Debug.Log("Night Shift reopened with the body, 67 facial controls, 12 reels and four audio clips.");

            string output = System.Environment.GetEnvironmentVariable("AVATAR_NIGHT_SHIFT_PREVIEW");
            if (string.IsNullOrEmpty(output)) return;
            var camera = new GameObject("Preview Camera").AddComponent<Camera>();
            var render = RenderTexture.GetTemporary(1152, 720, 24);
            var image = new Texture2D(render.width, render.height, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try
            {
                camera.transform.SetPositionAndRotation(avatar.transform.position + new Vector3(0, 1.4f, 1.28f),
                    Quaternion.LookRotation(Vector3.back));
                camera.fieldOfView = 60f;
                camera.nearClipPlane = .03f;
                camera.targetTexture = render;
                camera.Render();
                camera.Render();
                RenderTexture.active = render;
                image.ReadPixels(new Rect(0, 0, render.width, render.height), 0, 0);
                image.Apply();
                File.WriteAllBytes(output, image.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(render);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(image);
            }
        }

        // Imported shader variants can render the untextured cabinets and face nearly black on Metal.
        // Read the stage lighting from COLOR_0. June keeps a live URP key and a hair cutout.
        private static void ApplyBayFinishes(GameObject stage)
        {
            const string folder = AppFolder + "/Bay07/Finishes";
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder(AppFolder + "/Bay07", "Finishes");
            var baked = Shader.Find("Companion/Avatar/Tape Room");
            var skin = Shader.Find("Universal Render Pipeline/Simple Lit");
            if (!baked || !skin) throw new System.Exception("Night Shift requires Tape Room and URP Simple Lit.");
            foreach (var renderer in stage.GetComponentsInChildren<Renderer>(true))
            {
                var slots = renderer.sharedMaterials;
                for (int i = 0; i < slots.Length; i++)
                {
                    var source = slots[i];
                    string id = source.name;
                    bool glass = id == "Bay_Glass";
                    bool isStage = glass || id == "Bay_Irradiance";
                    if (!isStage && !id.StartsWith("f007_")) continue;
                    string path = folder + "/" + id + ".mat";
                    var finish = AssetDatabase.LoadAssetAtPath<Material>(path);
                    if (!finish)
                    {
                        finish = new Material(isStage ? baked : skin) { name = id };
                        AssetDatabase.CreateAsset(finish, path);
                    }
                    finish.shader = isStage ? baked : skin;
                    if (isStage)
                    {
                        finish.SetFloat("_DstBlend", (float)(glass ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
                        finish.SetFloat("_ZWrite", glass ? 0f : 1f);
                        finish.renderQueue = (int)(glass ? RenderQueue.Transparent : RenderQueue.Geometry);
                    }
                    else
                    {
                        finish.SetFloat("_Smoothness", .24f);
                        var map = source.HasProperty("baseColorTexture") ? source.GetTexture("baseColorTexture") : source.mainTexture;
                        if (!map) throw new System.Exception("Missing operator map on " + id);
                        finish.SetTexture("_BaseMap", map);
                        finish.SetTexture("_MainTex", map);
                        finish.SetColor("_SpecColor", new Color(.036f, .036f, .036f));
                        Debug.Log("June texture " + id + " -> " + map.name);
                        if (id == "f007_opacity")
                        {
                            finish.SetFloat("_AlphaClip", 1f);
                            finish.SetFloat("_Cutoff", .45f);
                            finish.SetFloat("_Cull", (float)CullMode.Off);
                            finish.EnableKeyword("_ALPHATEST_ON");
                            finish.SetOverrideTag("RenderType", "TransparentCutout");
                            finish.renderQueue = (int)RenderQueue.AlphaTest;
                        }
                    }
                    EditorUtility.SetDirty(finish);
                    slots[i] = finish;
                }
                renderer.sharedMaterials = slots;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            AssetDatabase.SaveAssets();
        }

        private static void CreateScene(bool tour)
        {
            const string bay = AppFolder + "/Bay07/";
            string folder = tour ? bay : ConfigFolder + "/";
            string path = tour ? AppFolder + "/Scenes/NightShift.unity" : ScenePath;
            Directory.CreateDirectory(ConfigFolder);
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            AssetDatabase.Refresh();

            // The scene first: opening a new scene unloads assets nothing references, and a reference to an unloaded
            // asset reads as null through SerializedProperty, so the config assets are made or loaded after it.
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var llm = LoadOrCreate<LlmConfig>(tour ? folder + "JuneLlm.asset" : LlmPath);
            llm.settings.endpoint = string.Empty;
            llm.settings.priorTurns = tour ? 3 : 0;
            llm.settings.defaultModel = tour ? "qwen4:35b-a3b" : "llava:7b";
            if (tour) llm.settings.systemPrompt = "You are June, an AI guide on the night shift in Bay 07, a fictional 1976 computer room. Give warm, accurate answers in one or two short sentences. The room contains six twin-reel tape drives, two green monitors and amber status lamps. Never claim to operate real hardware.";
            EditorUtility.SetDirty(llm);

            var voice = LoadOrCreate<VoiceConfig>(tour ? folder + "JuneVoice.asset" : VoicePath);
            voice.settings.selfHostedBaseUrl = string.Empty;
            if (tour)
            {
                voice.settings.ttsVoice = "bf_emma";
                voice.settings.ttsPath = "/api/tts/timed";
            }
            EditorUtility.SetDirty(voice);

            var ai = LoadOrCreate<AiConfig>(tour ? folder + "JuneAI.asset" : AiPath);
            ai.llm = llm;
            ai.voice = voice;
            ai.llmModelChoices.Clear();
            if (tour) ai.llmModelChoices.Add("qwen4:35b-a3b");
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
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(tour ? bay + "June.glb" : ModelPath);
            if (model == null) Debug.LogError("[AvatarSceneBuilder] " + ModelPath + " did not import as a model (is glTFast installed?).");
            else
            {
                // A prefab instance of the model asset, so the scene follows the model when it is regenerated.
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(model, avatarObject.transform);
                instance.name = model.name;
                SetPrivate(avatar, "avatarRoot", instance.transform);
                avatar.EnsureAvatar();
            }
            if (tour)
            {
                if (!avatar.HasBodyBones || avatar.Head == null || avatar.Face == null ||
                    avatar.Face.sharedMesh.blendShapeCount < 67)
                    throw new System.Exception("June needs her head, body and all 67 facial controls. " + avatar.Status);
                var set = AssetDatabase.LoadAssetAtPath<GameObject>(bay + "bay07.glb");
                var room = (GameObject)PrefabUtility.InstantiatePrefab(set, avatarObject.transform);
                room.name = "Bay 07";
                room.transform.localRotation = Quaternion.Euler(0, -11f, 0);
                // The stage faces local +Z. Keep the key on the operator when the rig is recentered.
                light.transform.SetParent(avatarObject.transform, false);
                light.transform.localRotation = Quaternion.Euler(28f, 154f, 0f);
                light.color = new Color(1f, .95f, .87f);
                light.intensity = 1.55f;
                ApplyBayFinishes(avatarObject);
                var bed = room.AddComponent<AudioSource>();
                bed.clip = AssetDatabase.LoadAssetAtPath<AudioClip>(bay + "bay07.wav");
                bed.loop = true;
                bed.playOnAwake = false;
                bed.volume = .22f;
                var transport = room.AddComponent<TapeRoom>();
                transport.welcome = AssetDatabase.LoadAssetAtPath<AudioClip>(bay + "JuneWelcome.wav");
                transport.tapes = AssetDatabase.LoadAssetAtPath<AudioClip>(bay + "JuneTapes.wav");
                transport.screen = AssetDatabase.LoadAssetAtPath<AudioClip>(bay + "JuneScreen.wav");
                if (!transport.welcome || !transport.tapes || !transport.screen)
                    throw new System.Exception("June needs all three recorded tour clips.");
                int reels = 0;
                foreach (Transform t in room.GetComponentsInChildren<Transform>(true))
                    if (t.name.StartsWith("Rotor") && t.parent.name.StartsWith("Axle")) reels++;
                if (reels != 12 || !bed.clip) throw new System.Exception("Check Bay 07 reels and audio. Reels " + reels);
                Debug.Log("June ready. " + avatar.Status + ", 67 facial controls, 12 reels and room audio.");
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
            bodyMotion.Presenter = tour;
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

            if (tour)
            {
                var distance = new SerializedObject(app);
                distance.FindProperty("avatarDistance").floatValue = 2.75f;
                distance.ApplyModifiedPropertiesWithoutUndo();
            }
            if (!EditorSceneManager.SaveScene(scene, path)) throw new System.Exception("Could not save " + path);
            if (tour) { Debug.Log("Night Shift saved " + path); return; }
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
