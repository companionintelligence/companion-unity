using System.IO;
using System.Linq;
using Companion.AI;
using Companion.AI.Avatar;
using Companion.AI.Json;
using Companion.AI.Unity;
using Companion.Avatar.EditorTools;
using Companion.Core.XR;
using Companion.AI.Net;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Companion.Avatar.Tests
{
    /// <summary>
    /// The scene the Avatar builds ship (Assets/Apps/Avatar/Scenes/Avatar.unity): every component is there and wired, the
    /// avatar is the companion model with lip sync on its face, and the config ships no server address.
    /// </summary>
    public class AvatarSceneTests
    {
        private static T Single<T>(UnityEngine.SceneManagement.Scene scene) where T : Component
        {
            var found = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true)).ToList();
            Assert.AreEqual(1, found.Count, "one " + typeof(T).Name + " in the scene");
            return found[0];
        }

        private static Object Field(Object target, string name)
        {
            using (var serialized = new SerializedObject(target))
            {
                var property = serialized.FindProperty(name);
                Assert.IsNotNull(property, target.GetType().Name + "." + name);
                return property.objectReferenceValue;
            }
        }

        [Test]
        public void TheBuildUsesTheAvatarScene()
        {
            Assert.IsTrue(File.Exists(AvatarSceneBuilder.SceneListPath), AvatarSceneBuilder.SceneListPath);
            Assert.AreEqual(AvatarSceneBuilder.ScenePath, File.ReadAllLines(AvatarSceneBuilder.SceneListPath).First(l => l.Trim().Length > 0 && !l.StartsWith("#")).Trim());
        }

        [Test]
        public void TheScene_IsWired()
        {
            var scene = EditorSceneManager.OpenScene(AvatarSceneBuilder.ScenePath, OpenSceneMode.Additive);
            try
            {
                Single<CompanionRig>(scene);
                var app = Single<AvatarApp>(scene);
                var runner = Single<ConversationRunner>(scene);
                var backend = Single<LanguageModelBackend>(scene);
                var stt = Single<SpeechToText>(scene);
                var player = Single<SpeechPlayer>(scene);
                var rig = Single<AvatarRig>(scene);
                var lipSync = Single<AvatarLipSync>(scene);
                var settings = Single<AvatarSettingsPanel>(scene);

                Assert.AreSame(runner, Field(app, "conversation"));
                Assert.AreSame(rig, Field(app, "avatar"));
                Assert.AreSame(lipSync, Field(app, "lipSync"));
                Assert.AreSame(settings, Field(app, "settings"));
                Assert.AreEqual(AvatarImportMaterialsWriter.AssetPath, AssetDatabase.GetAssetPath(Field(app, "importMaterials")),
                    "the scene holds the shaders of downloaded avatars, so the build carries them");
                Assert.AreSame(backend, Field(runner, "languageModel"));
                Assert.AreSame(stt, Field(runner, "speechToText"));
                Assert.AreSame(player, Field(runner, "speechPlayer"));
                Assert.AreSame(backend, Field(settings, "languageModel"));

                var config = (AiConfig)Field(app, "config");
                Assert.IsNotNull(config);
                Assert.AreSame(config.llm, Field(backend, "config"));
                Assert.AreSame(config.voice, Field(stt, "config"));
                Assert.AreSame(config.voice, Field(player, "config"));

                // The avatar is the companion model, and lip sync reads the speech's own AudioSource and drives its Face.
                var root = (Transform)Field(rig, "avatarRoot");
                Assert.IsNotNull(root);
                var source = PrefabUtility.GetCorrespondingObjectFromSource(root.gameObject);
                Assert.AreEqual(AvatarSceneBuilder.ModelPath, source != null ? AssetDatabase.GetAssetPath(source) : "<not a model instance>");
                Assert.AreSame(player.GetComponent<AudioSource>(), Field(lipSync, "audioSource"));
                var face = (SkinnedMeshRenderer)Field(lipSync, "faceRenderer");
                Assert.IsNotNull(face);
                Assert.AreEqual("Face", face.name);
#if COMPANION_ULIPSYNC
                var profile = Field(lipSync, "profile");
                Assert.IsNotNull(profile, "phoneme lip sync has uLipSync's female sample profile");
                Assert.AreEqual(AvatarLipSyncProfile.ProfilePath, AssetDatabase.GetAssetPath(profile));

                // uLipSync itself reads the speech's AudioSource, so it sits next to it, with the same profile saved.
                var phonemes = Single<uLipSync.uLipSync>(scene);
                Assert.AreSame(player.gameObject, phonemes.gameObject);
                Assert.AreSame(profile, phonemes.profile, "uLipSync has the profile when it is enabled");
                var shapes = Single<uLipSync.uLipSyncBlendShape>(scene);
                Assert.AreSame(face, shapes.skinnedMeshRenderer);
                lipSync.Configure(player.Source, face);
                Assert.IsTrue(lipSync.UsesPhonemes);
                CollectionAssert.AreEquivalent(new[] { "A", "I", "U", "E", "O" },
                    shapes.blendShapes.Select(shape => shape.phoneme),
                    "the pinned profile has five voiced channels and a rest channel");
#endif
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void TheOrb_ReadsTheSpeechAndStaysOffUntilChosen()
        {
            var scene = EditorSceneManager.OpenScene(AvatarSceneBuilder.ScenePath, OpenSceneMode.Additive);
            try
            {
                var app = Single<AvatarApp>(scene);
                var orb = Single<OrbAvatar>(scene);
                var player = Single<SpeechPlayer>(scene);
                Assert.AreSame(orb, Field(app, "orb"));
                Assert.AreSame(player.GetComponent<AudioSource>(), Field(orb, "voice"), "the orb reads the speech's own AudioSource");
                Assert.AreEqual(AvatarSceneBuilder.OrbShaderPath, AssetDatabase.GetAssetPath(Field(orb, "shader")),
                    "the scene holds the shader, so the build carries it");
                Assert.IsFalse(orb.gameObject.activeSelf, "the model shows until Settings chooses the orb");
                Assert.AreSame(player.transform, orb.transform.parent, "the orb moves with the avatar");
                Assert.AreEqual(OrbAvatar.DefaultHeight, orb.transform.localPosition.y, 1e-4);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void TheOrbShader_Compiles()
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(AvatarSceneBuilder.OrbShaderPath);
            Assert.IsNotNull(shader, AvatarSceneBuilder.OrbShaderPath);
            Assert.IsFalse(ShaderUtil.ShaderHasError(shader), string.Join("\n", ShaderUtil.GetShaderMessages(shader).Select(m => m.message)));
            Assert.IsTrue(shader.isSupported);
        }

        [Test]
        public void TheOrb_BuildsItsPartsAndAnswersTheVoice()
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(AvatarSceneBuilder.OrbShaderPath);
            var host = new GameObject("Orb under test");
            try
            {
                var orb = host.AddComponent<OrbAvatar>();
                orb.Configure(shader, null);
                orb.EnsureBuilt();
                Assert.IsTrue(orb.IsBuilt);
                CollectionAssert.AreEquivalent(new[] { "Halo", "Ball", "Rings", "Motes" },
                    host.GetComponentsInChildren<MeshRenderer>(true).Select(r => r.name).ToArray());

                for (int i = 0; i < 120; i++) orb.Tick(new OrbInput { Status = OrbMood.Idle }, 1f / 60f);
                float restGlow = orb.Frame.Glow;
                Assert.AreEqual(0, orb.Frame.RingCount);
                var ball = host.transform.Find("Float/Ball");
                float restSize = ball.localScale.x;

                for (int i = 0; i < 30; i++) orb.Tick(new OrbInput { Status = OrbMood.Speaking, Speaking = true, Energy = 0.8f }, 1f / 60f);
                Assert.Greater(orb.Frame.Glow, restGlow);
                Assert.Greater(orb.Frame.RingCount, 0, "a voice sends a ring out");
                Assert.Greater(ball.localScale.x, restSize, "the ball swells with the voice");
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void TheOrb_IsDrawnBeforeAPanelInTheRoom()
        {
            // A panel in the room writes no depth, so only the order keeps the orb behind it: the sorting order first, then the
            // material's queue. On a Quest 3 the orb was painted over the notice and over Settings (2026-12-30).
            var host = new GameObject("Orb under test");
            var panel = new GameObject("Panel under test", typeof(Canvas));
            try
            {
                var orb = host.AddComponent<OrbAvatar>();
                orb.Configure(AssetDatabase.LoadAssetAtPath<Shader>(AvatarSceneBuilder.OrbShaderPath), null);
                orb.EnsureBuilt();
                var parts = host.GetComponentsInChildren<MeshRenderer>(true);
                CollectionAssert.AreEqual(new[] { "Halo", "Ball", "Rings", "Motes" },
                    parts.OrderBy(part => part.sortingOrder).ThenBy(part => part.sharedMaterial.renderQueue).Select(part => part.name).ToArray(),
                    "the glow first, then the ball, the rings and the motes over it");

                var canvas = panel.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                foreach (var part in parts)
                {
                    Assert.Less(part.sortingOrder, canvas.sortingOrder, part.name);
                    Assert.Less(part.sharedMaterial.renderQueue, Canvas.GetDefaultCanvasMaterial().renderQueue, part.name);
                }
            }
            finally
            {
                Object.DestroyImmediate(panel);
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void TheApp_BuildsOnlyIntoTheAvatarPlayer()
        {
            // The app uses the ai package's Unity and avatar assemblies. Only Companion Avatar's player carries those (they
            // hold the Microphone class and uLipSync), so the app builds only there, and in the editor.
            var asmdef = JsonNode.Parse(File.ReadAllText(AvatarSceneBuilder.AppFolder + "/Scripts/Companion.Avatar.App.asmdef"));
            CollectionAssert.AreEqual(new[] { "UNITY_EDITOR || COMPANION_PRODUCT_AVATAR" },
                asmdef["defineConstraints"].Items.Select(c => c.AsString).ToArray());
        }

        [Test]
        public void TheConfig_ShipsNoServerAddress_AndKeepsTheContextWindow()
        {
            // The repo is public and every install has its own servers: each address is typed in Settings (which opens by
            // itself until one is usable), or comes from PlayerPrefs or the environment.
            var config = AssetDatabase.LoadAssetAtPath<AiConfig>(AvatarSceneBuilder.AiPath);
            Assert.IsNotNull(config);
            var llm = config.llm.settings;
            var speech = config.voice.settings;
            Assert.AreEqual(string.Empty, llm.endpoint, "no LLM server is committed");
            Assert.AreEqual(string.Empty, llm.host);
            Assert.AreEqual(string.Empty, speech.selfHostedBaseUrl, "no speech server is committed");
            Assert.IsTrue(config.openSettingsWhenUnconfigured, "the app asks for the addresses itself");
            Assert.AreEqual(4096, llm.ContextLength);
            Assert.AreEqual(4096, llm.SafetyContextLength);
            Assert.AreEqual(LlmSettings.DefaultSafetyModel, llm.safetyModel);
            Assert.AreEqual(SpeechProvider.SelfHosted, speech.provider);
            Assert.IsFalse(speech.cloudOptIn);
            CollectionAssert.IsEmpty(config.devCleartextHosts, "no plain-HTTP host ships");
            Assert.AreEqual(ReplyReporting.DefaultDestination, config.replyReportDestination);
        }
    }
}
