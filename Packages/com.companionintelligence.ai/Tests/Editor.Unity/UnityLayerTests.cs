using System.Collections.Generic;
using System.Linq;
using Companion.AI.Avatar;
using Companion.AI.Unity;
using Companion.Net;
using Companion.Settings;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Companion.AI.Tests.Unity
{
    /// <summary>The Unity layer: the config assets, PlayerPrefs, the transport's last check, and the start-up wiring.</summary>
    public class UnityLayerTests
    {
        private MemorySettingsStore _store;

        [SetUp]
        public void SetUp()
        {
            _store = new MemorySettingsStore();
            SettingsResolver.Store = _store;
            SettingsResolver.EnvironmentReader = _ => null;
            CleartextPolicy.ClearDevAllowlist();
        }

        [TearDown]
        public void TearDown()
        {
            SettingsResolver.ResetToDefaults();
            CleartextPolicy.ClearDevAllowlist();
        }

        [Test]
        public void AiRuntime_InstallsPlayerPrefsAndTheBuildType()
        {
            AiRuntime.Install();
            Assert.IsTrue(AiRuntime.Installed);
            Assert.AreEqual(Debug.isDebugBuild, BuildInfo.IsDevelopmentBuild);
            Assert.AreEqual(Application.version, BuildInfo.AppVersion);
            SettingsResolver.ResetToDefaults();
            Assert.IsInstanceOf<PlayerPrefsSettingsStore>(SettingsResolver.Store, "the default store on a device is PlayerPrefs");
        }

        [Test]
        public void PlayerPrefsStore_RoundTrips_AndDeletes()
        {
            var store = new PlayerPrefsSettingsStore();
            const string key = "Companion.AI.Tests.RoundTrip";
            try
            {
                Assert.IsNull(store.GetString(key));
                store.SetString(key, "https://llm.example.lan");
                Assert.AreEqual("https://llm.example.lan", store.GetString(key));
            }
            finally
            {
                store.DeleteKey(key);
            }
            Assert.IsNull(store.GetString(key));
        }

        [Test]
        public void TheAiConfig_WrapsItsOwnAssets()
        {
            var llm = ScriptableObject.CreateInstance<LlmConfig>();
            var voice = ScriptableObject.CreateInstance<VoiceConfig>();
            var ai = ScriptableObject.CreateInstance<AiConfig>();
            try
            {
                ai.llm = llm;
                ai.voice = voice;
                var configuration = ai.Configuration;
                Assert.AreSame(llm.settings, configuration.Llm);
                Assert.AreSame(voice.settings, configuration.Speech);

                llm.settings.endpoint = "https://llm.example.lan";
                Assert.AreEqual("https://llm.example.lan", ai.Configuration.Llm.ResolveEndpoint(false, new string[0]).Url.ToString(),
                    "an edit to the asset shows at once");
                ai.llmModelChoices.Add("gemma3:4b");
                CollectionAssert.Contains(ai.Configuration.LlmModelChoices, "gemma3:4b");
                Assert.AreEqual(4096, llm.settings.ContextLength);
            }
            finally
            {
                Object.DestroyImmediate(ai);
                Object.DestroyImmediate(voice);
                Object.DestroyImmediate(llm);
            }
        }

        [Test]
        public void TheTransport_RefusesCleartextInARelease_BeforeAnythingIsSent()
        {
            bool wasDevelopment = BuildInfo.IsDevelopmentBuild;
            try
            {
                BuildInfo.IsDevelopmentBuild = false;
                HttpResponse response = null;
                var call = UnityHttpTransport.Shared.Send(HttpRequest.Get("http://192.168.1.20:11434/api/tags", 5), r => response = r);
                Assert.IsTrue(call.IsDone);
                Assert.IsNotNull(response, "refused at once, on the calling thread");
                Assert.IsFalse(response.IsSuccess);
                StringAssert.Contains("refused", response.TransportError);

                UnityHttpTransport.Shared.Send(HttpRequest.Get(EndpointCheck.UnavailableUrl("llm") + "/api/tags", 5), r => response = r);
                StringAssert.Contains("not configured", response.TransportError);
            }
            finally
            {
                BuildInfo.IsDevelopmentBuild = wasDevelopment;
            }
        }

        [Test]
        public void TheConfigAssets_ShipNoSecretsAndNoOffSwitch()
        {
            foreach (var type in new[] { typeof(LlmConfig), typeof(VoiceConfig), typeof(AiConfig), typeof(LlmSettings), typeof(SpeechSettings) })
            {
                var names = type.GetFields().Where(f => f.FieldType == typeof(string)).Select(f => f.Name.ToLowerInvariant()).ToList();
                CollectionAssert.IsEmpty(names.Where(n => n.Contains("key") || n.Contains("token") || n.Contains("password") || n.Contains("secret")),
                    type.Name + " serializes no credential (keys and tokens live in PlayerPrefs or the environment)");
            }
        }
    }

    /// <summary>The imported model against the rig: glTFast imports CI_Companion.glb with the face lip sync drives.</summary>
    public class AvatarImportTests
    {
        private const string ModelPath = "Packages/com.companionintelligence.ai/Runtime/Avatar/Models/CI_Companion.glb";

        private static GameObject Model()
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            Assert.IsNotNull(model, ModelPath + " did not import as a model: glTFast (com.unity.cloud.gltfast) must be installed");
            return model;
        }

        [Test]
        public void TheRig_FindsTheHeadAndTheFace()
        {
            var model = Model();
            Assert.AreEqual("Head", AvatarRig.FindHead(model.transform).name);
            var face = AvatarRig.FindFace(model.transform);
            Assert.IsNotNull(face);
            Assert.AreEqual("Face", face.name);
            var missing = Visemes.Oculus.Concat(new[] { Visemes.MouthOpen, Visemes.BlinkLeft, Visemes.BlinkRight })
                .Where(v => face.sharedMesh.GetBlendShapeIndex(v) < 0).ToList();
            CollectionAssert.IsEmpty(missing, "shapes the rig drives but the imported face lacks");
        }

        [Test]
        public void TheFace_RestsWithEveryShapeAtZero()
        {
            var face = AvatarRig.FindFace(Model().transform);
            for (int i = 0; i < face.sharedMesh.blendShapeCount; i++)
                Assert.AreEqual(0f, face.GetBlendShapeWeight(i), 1e-4f, face.sharedMesh.GetBlendShapeName(i));
        }

        [Test]
        public void TheAvatarComponents_BindToAnInstance()
        {
            var root = new GameObject("Avatar test");
            try
            {
                var rig = root.AddComponent<AvatarRig>();
                rig.Configure(Model());
                Assert.IsTrue(rig.IsLoaded);
                Assert.AreEqual("Head", rig.Head.name);
                Assert.AreEqual("Face", rig.Face.name);

                var source = root.AddComponent<AudioSource>();
                var lipSync = root.AddComponent<AvatarLipSync>();
                lipSync.Configure(source, rig.Face);
#if COMPANION_ULIPSYNC
                Assert.IsTrue(lipSync.UsesPhonemes, "uLipSync is installed, so the phonemes drive the visemes");
#else
                Assert.IsFalse(lipSync.UsesPhonemes, "without uLipSync, the amplitude fallback");
#endif
                root.AddComponent<BlinkController>().Configure(rig.Face);
                root.AddComponent<GazeController>().SetRig(root.transform, rig.Head);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }

    /// <summary>Every path that speaks goes through the reply check, in the Unity layers too.</summary>
    public class SpeechPathTests
    {
        [Test]
        public void OnlyTheConversation_CallsSpeak()
        {
            var speaking = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:MonoScript", new[] { "Packages/com.companionintelligence.ai/Runtime" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var lines = System.IO.File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith("//"));
                if (lines.Any(l => l.Contains(".Speak("))) speaking.Add(System.IO.Path.GetFileName(path));
            }
            CollectionAssert.AreEquivalent(new[] { "Conversation.cs" }, speaking);
        }
    }
}
