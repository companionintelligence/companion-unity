using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Companion.AI.Json;
using Companion.AI.Permissions;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>
    /// The shipped avatar against the rig: the face mesh lip sync binds to, the visemes it drives, the head bone gaze
    /// uses, and the model's provenance. Read from the .glb itself, so it runs without importing the model.
    /// </summary>
    public class AvatarModelTests
    {
        internal static string ModelPath => TestPaths.Combine("Runtime", "Avatar", "Models", "CI_Companion.glb");

        private static GlbInfo Companion()
        {
            Assert.IsTrue(File.Exists(ModelPath), ModelPath + " is missing");
            var info = GlbInfo.Read(File.ReadAllBytes(ModelPath), out string error);
            Assert.IsNotNull(info, error);
            return info;
        }

        private static List<string> FaceShapes()
        {
            var meshes = Companion().MeshTargets();
            int face = Visemes.PickFaceMesh(meshes.Select(m => new KeyValuePair<string, int>(m.Key, m.Value.Count)).ToList());
            Assert.GreaterOrEqual(face, 0, "no mesh with blend shapes");
            Assert.AreEqual("Face", meshes[face].Key, "lip sync binds to the Face mesh");
            return meshes[face].Value;
        }

        [Test]
        public void TheFace_CarriesAllFifteenOculusVisemes_AndTheFallbackAndBlinkShapes()
        {
            var shapes = FaceShapes();
            CollectionAssert.IsSubsetOf(Visemes.Oculus, shapes);
            CollectionAssert.IsSubsetOf(Visemes.LipSyncShapes, shapes);
            CollectionAssert.Contains(shapes, Visemes.MouthOpen, "the amplitude fallback");
            CollectionAssert.Contains(shapes, Visemes.JawOpen);
            CollectionAssert.Contains(shapes, Visemes.BlinkLeft);
            CollectionAssert.Contains(shapes, Visemes.BlinkRight);
        }

        [Test]
        public void TheRig_HasAHeadBone_AndOnlyTheFaceHasShapes()
        {
            var info = Companion();
            CollectionAssert.Contains(info.NodeNames(), "Head");
            Assert.AreEqual(1, info.MeshTargets().Count(m => m.Value.Count > 0));
        }

        [Test]
        public void TheModel_IsOurs_AndNotReadyPlayerMe()
        {
            var info = Companion();
            StringAssert.Contains("LifeScope INC", info.Copyright);
            StringAssert.DoesNotContain("Ready Player Me", info.Copyright);
            StringAssert.DoesNotContain("Ready Player Me", info.Generator);
            Assert.AreEqual("2.0", info.Version);
        }

        [Test]
        public void ThePhonemeMap_UsesSixDistinctVisemes()
        {
            Assert.AreEqual(6, Visemes.PhonemeMap.Count);
            Assert.AreEqual(6, Visemes.PhonemeMap.Select(p => p.Value).Distinct().Count());
            CollectionAssert.IsSubsetOf(Visemes.LipSyncShapes, Visemes.Oculus);
        }

        [Test]
        public void FacialChannels_ResolveReadyPlayerMeAndVrmStyleAliases()
        {
            var names = new[] { "Fcl_EYE_Close_L", "vrc.v_aa", "ih", "vrc.v_ou", "Fcl_EYE_Close_R" };
            Assert.AreEqual(0, Visemes.FindShapeIndex(names, Visemes.BlinkLeft));
            Assert.AreEqual(1, Visemes.FindShapeIndex(names, "viseme_aa"));
            Assert.AreEqual(2, Visemes.FindShapeIndex(names, "viseme_I"));
            Assert.AreEqual(3, Visemes.FindShapeIndex(names, "viseme_U"));
            Assert.AreEqual(4, Visemes.FindShapeIndex(names, Visemes.BlinkRight));
            Assert.AreEqual(-1, Visemes.FindShapeIndex(names, "viseme_FF"));
        }

        [Test]
        public void PickFaceMesh_PrefersAFaceOrHeadName_ThenTheMostShapes()
        {
            var meshes = new List<KeyValuePair<string, int>>
            {
                new KeyValuePair<string, int>("Body", 0),
                new KeyValuePair<string, int>("EyeLeft", 52),
                new KeyValuePair<string, int>("Wolf3D_Head", 52),
                new KeyValuePair<string, int>("Teeth", 60),
            };
            Assert.AreEqual(2, Visemes.PickFaceMesh(meshes));
            meshes.RemoveAt(2);
            Assert.AreEqual(2, Visemes.PickFaceMesh(meshes), "no named face: the most shapes");
            Assert.AreEqual(-1, Visemes.PickFaceMesh(new List<KeyValuePair<string, int>> { new KeyValuePair<string, int>("Body", 0) }));
        }

        [Test]
        public void GlbInfo_RefusesWhatIsNotAGlb()
        {
            Assert.IsNull(GlbInfo.Read(new byte[] { 1, 2, 3 }, out string error));
            Assert.IsNotEmpty(error);
            var bytes = File.ReadAllBytes(ModelPath);
            System.Array.Resize(ref bytes, bytes.Length - 1);
            Assert.IsNull(GlbInfo.Read(bytes, out error), "a cut file");
        }
    }

    /// <summary>The rename away from the scanner's names, with the old names still read and migrated.</summary>
    public class NamingTests
    {
        private static readonly Regex Current = new Regex(@"^Companion\.(AI|Url)\.[A-Za-z]+$");
        private static readonly Regex CurrentEnv = new Regex(@"^COMPANION_[A-Z_]+$");

        [Test]
        public void EveryKey_HasACompanionName_AndNoNewNameSaysScan()
        {
            foreach (var key in AiKeys.All)
            {
                if (key.PrefsKey != null) StringAssert.IsMatch(Current.ToString(), key.PrefsKey);
                if (key.EnvKey != null) StringAssert.IsMatch(CurrentEnv.ToString(), key.EnvKey);
                StringAssert.DoesNotContain("XRScan", (key.PrefsKey ?? "") + (key.EnvKey ?? ""));
                StringAssert.DoesNotContain("XRSCAN", (key.PrefsKey ?? "") + (key.EnvKey ?? ""));
            }
        }

        [Test]
        public void EveryOldNameOfTheAvatar_IsStillRead()
        {
            // The PlayerPrefs keys and environment variables companion-agent-unity f49ab18 read for the LLM, speech, the
            // AI notice and reports. The vision server's (XRScan.ServerBaseUrl, XRScan.ServerApiToken, XRSCAN_SERVER_URL,
            // XRSCAN_SERVER_TOKEN) belong to the perception package.
            var oldPrefs = new[]
            {
                "XRScan.LlmEndpoint", "XRScan.LlmHost", "XRScan.LlmModel", "XRScan.SpeechBaseUrl", "XRScan.SpeechProvider",
                "XRScan.SpeechCloudOptIn", "XRScan.VoiceApiKey", "XRScan.SpeechToken", "XRScan.AiNoticeAcknowledged",
            };
            var oldEnv = new[]
            {
                "XRSCAN_LLM_URL", "XRSCAN_LLM_HOST", "XRSCAN_LLM_MODEL", "XRSCAN_SAFETY_MODEL", "XRSCAN_SPEECH_URL",
                "XRSCAN_VOICE_API_KEY", "XRSCAN_SPEECH_TOKEN", "XRSCAN_REPORT_DESTINATION",
            };
            CollectionAssert.AreEquivalent(oldPrefs, AiKeys.All.Where(k => k.LegacyPrefsKey != null).Select(k => k.LegacyPrefsKey));
            CollectionAssert.AreEquivalent(oldEnv, AiKeys.All.Where(k => k.LegacyEnvKey != null).Select(k => k.LegacyEnvKey));
        }

        [Test]
        public void TheMigration_MovesEveryOldAvatarKey()
        {
            using (var sandbox = new Sandbox())
            {
                foreach (var key in AiKeys.All.Where(k => k.LegacyPrefsKey != null)) sandbox.Store.SetString(key.LegacyPrefsKey, "v-" + key.PrefsKey);
                var moved = SettingsMigration.Migrate(AiKeys.All);
                Assert.AreEqual(AiKeys.All.Count(k => k.LegacyPrefsKey != null), moved.Count);
                Assert.IsFalse(sandbox.Store.Keys.Any(k => k.StartsWith("XRScan.")), "no old key is left");
                foreach (var key in AiKeys.All.Where(k => k.LegacyPrefsKey != null))
                    Assert.AreEqual("v-" + key.PrefsKey, sandbox.Store.GetString(key.PrefsKey));
            }
        }

        [Test]
        public void ThePanelKeys_AreAllKnownKeys_AndResetKeepsTheNotice()
        {
            CollectionAssert.IsSubsetOf(AiKeys.PanelKeys, AiKeys.All);
            CollectionAssert.DoesNotContain(AiKeys.PanelKeys, AiKeys.AiNoticeAcknowledged);
        }
    }

    /// <summary>Asking for a permission when a feature first needs it. Ported from companion-agent-unity's PermissionTrackerTests.</summary>
    public class PermissionTrackerTests
    {
        private const string Mic = AppPermissions.Microphone;
        private FakePermissionService _service;
        private double _now;
        private PermissionTracker _tracker;

        [SetUp]
        public void SetUp()
        {
            _service = new FakePermissionService();
            _now = 0;
            _tracker = new PermissionTracker(_service, () => _now);
        }

        [Test]
        public void WithoutARuntimePermissionModel_EverythingIsGrantedWithoutAPrompt()
        {
            _service.UsesRuntimePermissions = false;
            PermissionState? result = null;
            _tracker.Ensure(Mic, s => result = s);
            Assert.AreEqual(PermissionState.Granted, result);
            Assert.IsEmpty(_service.Requests);
        }

        [Test]
        public void FirstUse_PromptsOnce_AndConcurrentCallersShareThePrompt()
        {
            var results = new List<PermissionState>();
            _tracker.Ensure(Mic, results.Add);
            _tracker.Ensure(Mic, results.Add);
            Assert.AreEqual(1, _service.Requests.Count);
            Assert.AreEqual(PermissionState.Requesting, _tracker.GetState(Mic));
            Assert.IsEmpty(results);
            _service.Answer(Mic, PermissionState.Granted);
            CollectionAssert.AreEqual(new[] { PermissionState.Granted, PermissionState.Granted }, results);
            Assert.IsTrue(_tracker.IsGranted(Mic));
        }

        [Test]
        public void PlainDenial_IsReported_AndAskedAgainOnNextUse()
        {
            PermissionState? result = null;
            _tracker.Ensure(Mic, s => result = s);
            _service.Answer(Mic, PermissionState.Denied);
            Assert.AreEqual(PermissionState.Denied, result);
            _tracker.Ensure(Mic, null);
            Assert.AreEqual(2, _service.Requests.Count);
            StringAssert.Contains("voice questions are off", PermissionTracker.Describe(Mic, PermissionState.Denied));
        }

        [Test]
        public void PermanentDenial_IsNeverPromptedAgain()
        {
            _tracker.Ensure(Mic, null);
            _service.Answer(Mic, PermissionState.DeniedPermanently);
            PermissionState? result = null;
            _tracker.Ensure(Mic, s => result = s);
            Assert.AreEqual(PermissionState.DeniedPermanently, result);
            Assert.AreEqual(1, _service.Requests.Count);
            StringAssert.Contains("Settings", PermissionTracker.Describe(Mic, PermissionState.DeniedPermanently));
        }

        [Test]
        public void PermissionGrantedLaterInSystemSettings_ResolvesWithoutAPrompt()
        {
            _tracker.Ensure(Mic, null);
            _service.Answer(Mic, PermissionState.DeniedPermanently);
            _service.Granted.Add(Mic);
            PermissionState? result = null;
            _tracker.Ensure(Mic, s => result = s);
            Assert.AreEqual(PermissionState.Granted, result);
            Assert.AreEqual(1, _service.Requests.Count);
        }

        [Test]
        public void DismissedPrompt_CountsAsAPlainDenial()
        {
            PermissionState? result = null;
            _tracker.Ensure(Mic, s => result = s);
            _service.Answer(Mic, PermissionState.NotRequested);
            Assert.AreEqual(PermissionState.Denied, result);
        }

        [Test]
        public void UnansweredPrompt_IsShownAgainOnlyAfterTheTimeout()
        {
            _tracker.Ensure(Mic, null);
            _now = PermissionTracker.RequestTimeoutSeconds / 2;
            _tracker.Ensure(Mic, null);
            Assert.AreEqual(1, _service.Requests.Count);
            _now = PermissionTracker.RequestTimeoutSeconds + 1;
            _tracker.Ensure(Mic, null);
            Assert.AreEqual(2, _service.Requests.Count);
        }

        [Test]
        public void AppsCanNameTheirOwnPermissions()
        {
            AppPermissions.Register("test.permission.CAMERA", "Camera", "scanning is off");
            StringAssert.Contains("scanning is off", PermissionTracker.Describe("test.permission.CAMERA", PermissionState.Denied));
            Assert.AreEqual("unknown.permission", AppPermissions.DisplayName("unknown.permission"));
        }
    }

    /// <summary>
    /// Every path that speaks or shows model text goes through the reply check, and every request goes through the HTTP
    /// seam. These read the package's sources, as companion-agent-unity's ReplyCheckTests and TransportGateTests did.
    /// </summary>
    public class SourceRulesTests
    {
        private static IEnumerable<KeyValuePair<string, string>> Sources(string folder)
        {
            string root = TestPaths.Combine("Runtime", folder);
            foreach (var file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                yield return new KeyValuePair<string, string>(file.Substring(root.Length + 1).Replace('\\', '/'), WithoutCommentLines(File.ReadAllText(file)));
            }
        }

        // Comment lines (// and ///) name types in prose; the rules are about code.
        private static string WithoutCommentLines(string source) =>
            string.Join("\n", source.Split('\n').Where(line => !line.TrimStart().StartsWith("//")));

        private static SortedSet<string> Matching(string folder, string pattern) =>
            new SortedSet<string>(Sources(folder).Where(s => Regex.IsMatch(s.Value, pattern)).Select(s => s.Key));

        [Test]
        public void OnlyTheConversation_SpeaksModelText_AndOnlyFromTheSafeBranch()
        {
            CollectionAssert.AreEquivalent(new[] { "Conversation/Conversation.cs" }, Matching("AI", @"\.Speak\("));
            string conversation = File.ReadAllText(TestPaths.Combine("Runtime", "AI", "Conversation", "Conversation.cs"));
            var spoken = new SortedSet<string>(Regex.Matches(conversation, @"\.Speak\((?<arg>[^;]*)\);").Cast<Match>().Select(m => m.Groups["arg"].Value.Trim()));
            CollectionAssert.AreEquivalent(new[] { "ModelUnavailableLine", "ReplySafety.BlockedLine", "ReplySafety.UnavailableLine", "reply" }, spoken);
            StringAssert.Contains("_gate.Submit(", conversation);
            CollectionAssert.AreEquivalent(new[] { "Conversation/Conversation.cs" }, Matching("AI", @"AiReplies\.Record\("));
        }

        [Test]
        public void TheEngineFreeCode_SendsOnlyThroughTheCoreHttpSeam()
        {
            CollectionAssert.IsEmpty(Matching("AI", @"HttpClient|WebRequest|TcpClient|Socket\b|WebClient"));
            CollectionAssert.AreEquivalent(new[] { "Llm/OllamaClient.cs", "Safety/GuardianChecker.cs", "Speech/SpeechClient.cs" },
                Matching("AI", @"AiHttp\.Send\(_transport"), "every client sends through AiHttp, on core's IHttpTransport");
            CollectionAssert.AreEquivalent(new[] { "Net/AiHttp.cs" }, Matching("AI", @"transport\.SendAsync\("),
                "only AiHttp calls the transport itself, so every failure becomes a reply");
            CollectionAssert.IsEmpty(Matching("AI", @"\bawait\b|\basync\s"),
                "no await: on Unity's main thread its continuation leaves the main thread or waits a frame (see AiHttp)");
        }

        /// <summary>The define constraint that keeps an assembly out of every player but Companion Avatar's.</summary>
        public const string AvatarOnly = "UNITY_EDITOR || COMPANION_PRODUCT_AVATAR";

        // Calls into Unity's Microphone class or the microphone permission, and uLipSync's types. Code lines only.
        private const string MicrophoneOrLipSync = @"(?<![\w.])Microphone\.|UserAuthorization\.Microphone|Permission\.Microphone|\buLipSync\.";

        [Test]
        public void TheMicrophoneAndULipSync_BuildOnlyIntoTheAvatarPlayer()
        {
            // Every other product's player must leave out the Microphone class and uLipSync. With the Microphone class in a
            // player, iOS asks for a microphone usage text (an App Review question for an app with no voice feature) and
            // Android adds RECORD_AUDIO. So an assembly whose code uses either, or that references one that does, compiles
            // only in the editor and in Avatar builds. The engine-free Companion.AI uses neither and stays open to every
            // product.
            string runtime = TestPaths.Combine("Runtime");
            var assemblies = Directory.GetFiles(runtime, "*.asmdef", SearchOption.AllDirectories).Select(path =>
            {
                var asmdef = JsonNode.Parse(File.ReadAllText(path));
                string folder = Path.GetDirectoryName(path).Substring(runtime.Length + 1).Replace('\\', '/');
                return new
                {
                    Name = asmdef["name"].AsString,
                    References = asmdef["references"].Items.Select(r => r.AsString).ToList(),
                    Constraints = asmdef["defineConstraints"] == null ? new List<string>() : asmdef["defineConstraints"].Items.Select(c => c.AsString).ToList(),
                    Uses = Matching(folder, MicrophoneOrLipSync).Count > 0,
                };
            }).ToList();

            var avatarOnly = new SortedSet<string>(assemblies.Where(a => a.Uses || a.References.Contains("uLipSync.Runtime")).Select(a => a.Name));
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var a in assemblies.Where(a => !avatarOnly.Contains(a.Name) && a.References.Any(avatarOnly.Contains)))
                {
                    avatarOnly.Add(a.Name);
                    grew = true;
                }
            }

            CollectionAssert.AreEquivalent(new[] { "Companion.AI.Avatar", "Companion.AI.Unity" }, avatarOnly);
            foreach (var a in assemblies)
            {
                if (avatarOnly.Contains(a.Name)) CollectionAssert.AreEqual(new[] { AvatarOnly }, a.Constraints, a.Name);
                else CollectionAssert.IsEmpty(a.Constraints, a.Name + " is open to every product");
            }
        }

        [Test]
        public void TheEngineFreeAssembly_HasNoEngineReference_AndReferencesOnlyCoresSharedAssembly()
        {
            string asmdef = File.ReadAllText(TestPaths.Combine("Runtime", "AI", "Companion.AI.asmdef"));
            StringAssert.Contains("\"noEngineReferences\": true", asmdef);
            StringAssert.Contains("\"Companion.Core.Shared\"", asmdef);
            CollectionAssert.IsEmpty(Matching("AI", @"using UnityEngine|using UnityEditor"));
            Assert.IsFalse(Directory.Exists(TestPaths.Combine("Runtime", "Shared")), "the interim Companion.Shared is gone: core's is the one");
        }
    }
}
