using System.IO;
using System.Linq;
using Companion.AI;
using Companion.AI.Avatar;
using Companion.AI.Json;
using Companion.AI.Unity;
using Companion.Avatar.EditorTools;
using Companion.Core.XR;
using Companion.AI.Net;
using Companion.Core.Net;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Companion.Avatar.Tests
{
    /// <summary>
    /// The scene the Avatar builds ship (Assets/Apps/Avatar/Scenes/Avatar.unity): every component is there and wired, the
    /// avatar is the companion model with lip sync on its face, and the config presets the tailnet servers over https.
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
                Assert.AreEqual(Visemes.PhonemeMap.Count, shapes.blendShapes.Count, "every phoneme drives a viseme");
#endif
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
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
        public void TheConfig_PresetsTheTailnetServers_OverHttps_WithTheContextWindow()
        {
            var config = AssetDatabase.LoadAssetAtPath<AiConfig>(AvatarSceneBuilder.AiPath);
            Assert.IsNotNull(config);
            var llm = config.llm.settings;
            var speech = config.voice.settings;
            Assert.AreEqual(AvatarSceneBuilder.LlmServer, llm.endpoint);
            Assert.AreEqual(AvatarSceneBuilder.SpeechServer, speech.selfHostedBaseUrl);
            Assert.IsTrue(CleartextPolicy.Evaluate(llm.endpoint, false, new string[0], "test").IsUsable, "a release build reaches it");
            Assert.IsTrue(CleartextPolicy.Evaluate(speech.selfHostedBaseUrl, false, new string[0], "test").IsUsable);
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
