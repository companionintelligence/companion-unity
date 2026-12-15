using System.Linq;
using Companion.AI.Json;
using Companion.AI.Net;
using Companion.Core.Net;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>The language model's settings: where it is, which model, the safety prompt and the context window.</summary>
    public class LlmSettingsTests
    {
        private static readonly string[] NoHosts = new string[0];
        private static readonly string[] LanOllama = { "192.168.1.20" };
        private Sandbox _sandbox;
        private LlmSettings _llm;

        [SetUp]
        public void SetUp()
        {
            _sandbox = new Sandbox();
            _llm = new LlmSettings();
        }

        [TearDown] public void TearDown() => _sandbox.Dispose();

        [Test]
        public void Unconfigured_HasNoEndpoint_AndNeverFallsBackToAHardcodedHost()
        {
            var check = _llm.ResolveEndpoint(false, NoHosts);
            Assert.AreEqual(EndpointStatus.NotConfigured, check.Status);
            StringAssert.EndsWith(".invalid", check.UrlOrUnavailable(LlmSettings.ServiceName));
        }

        [Test]
        public void TheLegacyHost_DefaultsToHttpsOnTheConfiguredPort()
        {
            _llm.host = "ollama.example.lan";
            Assert.AreEqual("https://ollama.example.lan:11434", _llm.ResolveEndpoint(false, NoHosts).Url.ToString());
            Assert.AreEqual("https://[fd00::5]:11434", _llm.ComposeFromHost("fd00::5"));
            Assert.AreEqual("https://ollama.example.lan:8443", _llm.ComposeFromHost("ollama.example.lan:8443"));
        }

        [Test]
        public void LanHttp_OnlyInDevelopmentBuildsForAllowListedHosts()
        {
            _llm.endpoint = "http://192.168.1.20:11434";
            Assert.AreEqual(EndpointStatus.CleartextBlocked, _llm.ResolveEndpoint(false, LanOllama).Status);
            Assert.AreEqual(EndpointStatus.CleartextBlocked, _llm.ResolveEndpoint(true, NoHosts).Status);
            Assert.AreEqual("http://192.168.1.20:11434", _llm.ResolveEndpoint(true, LanOllama).Url.ToString());
            Assert.IsFalse(_llm.ResolveEndpoint().IsUsable, "the active policy is a release build with no allowlist");
        }

        [Test]
        public void PlayerPrefs_WinsOverTheEnvironment_WhichWinsOverTheAsset_AndTheOldNamesStillWork()
        {
            _llm.endpoint = "https://asset.example.lan";
            _sandbox.Environment["XRSCAN_LLM_URL"] = "https://old-env.example.lan";
            Assert.AreEqual("https://old-env.example.lan", _llm.ResolveEndpoint(false, NoHosts).Url.ToString());

            _sandbox.Environment["COMPANION_LLM_URL"] = "https://env.example.lan";
            Assert.AreEqual("https://env.example.lan", _llm.ResolveEndpoint(false, NoHosts).Url.ToString());

            _sandbox.Store.SetString("XRScan.LlmEndpoint", "https://old-prefs.example.lan");
            Assert.AreEqual("https://old-prefs.example.lan", _llm.ResolveEndpoint(false, NoHosts).Url.ToString());

            _sandbox.Store.SetString("Companion.Url.Llm", "https://prefs.example.lan");
            var check = _llm.ResolveEndpoint(false, NoHosts);
            Assert.AreEqual("https://prefs.example.lan", check.Url.ToString());
            Assert.AreEqual(ConfigOverrides.SourcePlayerPrefs, check.Source);
        }

        [Test]
        public void TheModel_IsTheOverride_ElseTheDefault()
        {
            Assert.AreEqual("llava:7b", _llm.Model);
            _sandbox.Store.SetString(AiKeys.LlmModel.PrefsKey, "gemma3:4b");
            Assert.AreEqual("gemma3:4b", _llm.Model);
        }

        [Test]
        public void TheReplyCheck_HasAModelAndATimeout_AndNoOffSwitch()
        {
            Assert.AreEqual("granite3-guardian:2b", _llm.SafetyModel);
            Assert.AreEqual(20f, _llm.SafetyCheckTimeoutSeconds);
            _llm.safetyModel = "  ";
            Assert.AreEqual(LlmSettings.DefaultSafetyModel, _llm.SafetyModel, "blank means the default model, not no check");
            _sandbox.Environment["COMPANION_SAFETY_MODEL"] = "granite4.1-guardian:8b";
            Assert.AreEqual("granite4.1-guardian:8b", _llm.SafetyModel);

            _llm.safetyCheckTimeoutSeconds = 0f;
            Assert.AreEqual(ReplySafety.MinTimeoutSeconds, _llm.SafetyCheckTimeoutSeconds);
            _llm.safetyCheckTimeoutSeconds = 1e6f;
            Assert.AreEqual(ReplySafety.MaxTimeoutSeconds, _llm.SafetyCheckTimeoutSeconds);
            _llm.safetyCheckTimeoutSeconds = float.NaN;
            Assert.AreEqual(ReplySafety.MinTimeoutSeconds, _llm.SafetyCheckTimeoutSeconds);

            var switches = typeof(LlmSettings).GetFields()
                .Where(f => f.FieldType == typeof(bool))
                .Select(f => f.Name)
                .Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, "safety|check|guard|filter|moderat", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            CollectionAssert.IsEmpty(switches, "no setting turns the reply check off");
        }

        [Test]
        public void TheContextWindow_Is4096ByDefault_ForBothModels_AndClamped()
        {
            Assert.AreEqual(4096, LlmSettings.DefaultContextLength);
            Assert.AreEqual(4096, _llm.ContextLength);
            Assert.AreEqual(4096, _llm.SafetyContextLength);
            _llm.contextLength = 0;
            Assert.AreEqual(LlmSettings.MinContextLength, _llm.ContextLength);
            _llm.contextLength = 10_000_000;
            Assert.AreEqual(LlmSettings.MaxContextLength, _llm.ContextLength);
            _llm.safetyContextLength = 2048;
            Assert.AreEqual(2048, _llm.SafetyContextLength);
        }
    }

    /// <summary>
    /// The reply safeguard the Google Play and Meta listings require: a fixed safety prompt, sent with every request as
    /// the model's system message rather than pasted into the user's text, that no configuration can remove.
    /// </summary>
    public class SafetyPromptTests
    {
        private Sandbox _sandbox;
        [SetUp] public void SetUp() => _sandbox = new Sandbox();
        [TearDown] public void TearDown() => _sandbox.Dispose();

        [Test]
        public void EveryRequest_SendsTheSafetyPromptAsTheSystemMessage()
        {
            var llm = new LlmSettings();
            const string question = "Scanned objects:\n- cup at (0.0, 1.0, 2.0)\n\nUser question: what is on the table?";
            var body = JsonNode.Parse(OllamaProtocol.BuildGenerateJson(llm, question, null));

            StringAssert.StartsWith(SafetyPrompt.Text, body["system"].AsString, "the safety rules come first");
            StringAssert.Contains(llm.systemPrompt, body["system"].AsString, "the persona follows them");
            StringAssert.Contains("## Conversation style", body["system"].AsString);
            Assert.AreEqual(question, body["prompt"].AsString, "the user's text goes as the prompt, unchanged");
            StringAssert.DoesNotContain(SafetyPrompt.Text, body["prompt"].AsString);
            Assert.AreEqual(llm.Model, body["model"].AsString);
        }

        [Test]
        public void TheSafetyPrompt_StaysWhenThePersonaIsEmpty()
        {
            string message = new LlmSettings { systemPrompt = "   " }.BuildSystemMessage();
            StringAssert.StartsWith(SafetyPrompt.Text, message);
            StringAssert.Contains(CompanionPersonalityPreference.Instruction, message);
        }

        [Test]
        public void SelectedPersonality_ChangesThePromptAndMotionScale()
        {
            CompanionPersonalityPreference.Set("calm");
            Assert.AreEqual("Calm", CompanionPersonalityPreference.Label);
            Assert.That(CompanionPersonalityPreference.MotionScale, Is.LessThan(1f));
            StringAssert.Contains(CompanionPersonalityPreference.Instruction, new LlmSettings().BuildSystemMessage());
        }

        [TestCase("human")]
        [TestCase("sexual content")]
        [TestCase("minors")]
        [TestCase("hate")]
        [TestCase("harassment")]
        [TestCase("violence")]
        [TestCase("weapons")]
        [TestCase("self-harm")]
        [TestCase("crime")]
        [TestCase("impersonates")]
        [TestCase("crisis line")]
        public void TheSafetyPrompt_CoversTheRestrictedCategories(string topic)
        {
            StringAssert.Contains(topic, SafetyPrompt.Text);
        }
    }

    /// <summary>The Ollama requests and how their answers are read; the client over a scripted transport.</summary>
    public class OllamaClientTests
    {
        private const string Server = "https://llm.example.lan:11443";
        private Sandbox _sandbox;
        private LlmSettings _llm;
        private FakeTransport _transport;
        private OllamaClient _client;

        [SetUp]
        public void SetUp()
        {
            _sandbox = new Sandbox();
            _llm = new LlmSettings { endpoint = Server };
            _transport = new FakeTransport();
            _client = new OllamaClient(_llm, _transport);
        }

        [TearDown] public void TearDown() => _sandbox.Dispose();

        [Test]
        public void Chat_KeepsOnlyTheBoundedCheckedTurnsAsRoleMessages()
        {
            _llm.priorTurns = 1;
            var speaker = new FakeSpeaker();
            var checker = new FakeChecker();
            using (var conversation = new Conversation(_client, checker, speaker, () => 0))
            {
                Assert.IsTrue(conversation.Ask("First"));
                var first = _transport.Calls.Single();
                Assert.AreEqual(Server + "/api/chat", first.Request.Url);
                var body = JsonNode.Parse(first.Request.BodyText());
                Assert.AreEqual(2, body["messages"].Count);
                Assert.AreEqual("system", body["messages"][0]["role"].AsString);
                StringAssert.Contains(SafetyPrompt.Text, body["messages"][0]["content"].AsString);
                _transport.Respond(first, 200, "{\"message\":{\"content\":\"One\"}}");
                CollectionAssert.AreEqual(new[] { "One" }, speaker.Lines);
                Assert.IsTrue(conversation.Ask("Second"));
                var second = _transport.Calls.Last();
                var messages = JsonNode.Parse(second.Request.BodyText())["messages"];
                Assert.AreEqual(4, messages.Count);
                Assert.AreEqual("user", messages[1]["role"].AsString);
                Assert.AreEqual("First", messages[1]["content"].AsString);
                Assert.AreEqual("assistant", messages[2]["role"].AsString);
                Assert.AreEqual("One", messages[2]["content"].AsString);
                Assert.AreEqual("Second", messages[3]["content"].AsString);
                _transport.Respond(second, 200, "{\"message\":{\"content\":\"Two\"}}");

                Assert.IsTrue(conversation.Ask("Third"));
                var third = _transport.Calls.Last();
                messages = JsonNode.Parse(third.Request.BodyText())["messages"];
                Assert.AreEqual(4, messages.Count);
                Assert.AreEqual("Second", messages[1]["content"].AsString);
                AiReplies.Hide(AiReplies.Last);
                checker.Answer = ReplyCheckResult.Blocked("violence");
                _transport.Respond(third, 200, "{\"message\":{\"content\":\"Withheld answer\"}}");
                Assert.IsTrue(conversation.Ask("Fourth"));
                Assert.AreEqual(2, JsonNode.Parse(_transport.Calls.Last().Request.BodyText())["messages"].Count);
            }
        }

        [TestCase("endpoint")]
        [TestCase("model")]
        public void Chat_ResetsWhenTheDestinationChanges(string change)
        {
            _llm.priorTurns = 3;
            using (var conversation = new Conversation(_client, new FakeChecker(), new FakeSpeaker(), () => 0))
            {
                Assert.IsTrue(conversation.Ask("Original question"));
                _transport.Respond(_transport.Calls.Single(), 200, "{\"message\":{\"content\":\"Original answer\"}}");
                if (change == "model") _llm.defaultModel = "another-model";
                else _llm.endpoint = "https://another.example.lan";
                Assert.IsTrue(conversation.Ask("New question"));
                var messages = JsonNode.Parse(_transport.Calls.Last().Request.BodyText())["messages"];
                Assert.AreEqual(2, messages.Count);
                Assert.AreEqual("New question", messages[1]["content"].AsString);
            }
        }

        [Test]
        public void TheGenerateBody_AsksForTheContextWindow_AndKeepsTheOtherOptions()
        {
            var options = JsonNode.Parse(OllamaProtocol.BuildGenerateJson(_llm, "hi", null))["options"];
            Assert.AreEqual(4096L, options["num_ctx"].AsLong);
            Assert.AreEqual(300L, options["num_predict"].AsLong);
            Assert.AreEqual(0.7, options["temperature"].AsNumber.Value, 1e-6);

            _llm.contextLength = 8192;
            Assert.AreEqual(8192L, JsonNode.Parse(OllamaProtocol.BuildGenerateJson(_llm, "hi", null))["options"]["num_ctx"].AsLong);
        }

        [Test]
        public void TheGenerateBody_IsNotStreamed_AndCarriesImagesOnlyForAVisionQuestion()
        {
            var text = JsonNode.Parse(OllamaProtocol.BuildGenerateJson(_llm, "hi", null));
            Assert.IsFalse(text["stream"].AsBool.Value);
            Assert.IsNull(text["images"]);

            var vision = JsonNode.Parse(OllamaProtocol.BuildGenerateJson(_llm, "what is this?", new[] { "AAAA" }));
            Assert.AreEqual("AAAA", vision["images"][0].AsString);
        }

        [Test]
        public void AQuestion_GoesToGenerate_OnTheConfiguredServer_AndTheReplyIsRead()
        {
            LlmReply reply = null;
            Assert.IsTrue(_client.Ask("what is on the table?", null, r => reply = r));
            Assert.IsTrue(_client.IsBusy);

            var call = _transport.Calls.Single();
            Assert.AreEqual("POST", call.Request.Method);
            Assert.AreEqual(Server + "/api/generate", call.Request.Url);
            Assert.AreEqual("application/json", call.Request.ContentType());
            Assert.AreEqual(30, call.Request.TimeoutSeconds);
            Assert.IsFalse(_client.Ask("again?", null, r => { }), "one question at a time");

            _transport.Respond(call, 200, FakeTransport.GenerateAnswer("  A cup.  "));
            Assert.IsFalse(_client.IsBusy);
            Assert.IsTrue(reply.IsSuccess);
            Assert.AreEqual("A cup.", reply.Text);
        }

        [Test]
        public void NothingIsSent_WhileTheServerIsNotSetUp()
        {
            _llm.endpoint = "http://192.168.1.20:11434"; // cleartext in a release build
            LlmReply reply = null;
            Assert.IsTrue(_client.Ask("hello", null, r => reply = r));
            CollectionAssert.IsEmpty(_transport.Calls);
            Assert.IsFalse(reply.IsSuccess);
            StringAssert.Contains("not set up", reply.Error);
            Assert.IsFalse(_client.IsBusy);
        }

        [TestCase(404L, "{\"error\":\"model \\\"llava:7b\\\" not found, try pulling it first\"}", "ollama pull llava:7b")]
        [TestCase(0L, "", "could not be reached")]
        [TestCase(500L, "{\"error\":\"out of memory\"}", "HTTP 500")]
        [TestCase(200L, "{\"error\":\"something went wrong\"}", "reported an error")]
        [TestCase(200L, "<html>Bad gateway</html>", "could not be read")]
        public void Failures_GiveAReason_AndNeverAReply(long status, string body, string reason)
        {
            LlmReply reply = null;
            _client.Ask("hello", null, r => reply = r);
            _transport.Respond(_transport.Calls.Single(), status, body, status == 0 ? "Cannot connect to destination host" : status >= 400 ? "HTTP/1.1 " + status : null);
            Assert.IsFalse(reply.IsSuccess);
            StringAssert.Contains(reason, reply.Error);
            Assert.AreEqual(string.Empty, reply.Text);
        }

        [Test]
        public void Cancel_StopsTheQuestion_AndFreesTheClient()
        {
            LlmReply reply = null;
            _client.Ask("hello", null, r => reply = r);
            _client.Cancel();
            Assert.IsTrue(_transport.Calls.Single().Aborted);
            Assert.IsFalse(_client.IsBusy);
            StringAssert.Contains("cancelled", reply.Error);
        }

        [Test]
        public void WarmUp_LoadsBothModels_AtOnce_AtTheirContextWindows()
        {
            _llm.safetyContextLength = 2048;
            string outcome = "pending";
            _client.WarmUp(r => outcome = r);

            Assert.AreEqual(2, _transport.Calls.Count, "both loads go out together");
            var generate = _transport.Calls[0].Request;
            Assert.AreEqual(Server + "/api/generate", generate.Url);
            Assert.AreEqual("{\"model\":\"llava:7b\",\"prompt\":\"\",\"stream\":false,\"options\":{\"num_ctx\":4096}}", generate.BodyText(),
                "an empty prompt loads the model and generates nothing");
            Assert.AreEqual(120, generate.TimeoutSeconds);
            var chat = _transport.Calls[1].Request;
            Assert.AreEqual(Server + "/api/chat", chat.Url);
            Assert.AreEqual("{\"model\":\"granite3-guardian:2b\",\"messages\":[],\"stream\":false,\"options\":{\"num_ctx\":2048}}", chat.BodyText());

            _transport.Respond(_transport.Calls[0], 200, "{\"model\":\"llava:7b\",\"response\":\"\",\"done\":true}");
            Assert.AreEqual("pending", outcome, "done only when both are loaded");
            _transport.Respond(_transport.Calls[1], 200, "{\"model\":\"granite3-guardian:2b\",\"done\":true}");
            Assert.IsNull(outcome);
        }

        [Test]
        public void WarmUp_NamesAModelTheServerLacks()
        {
            string outcome = "pending";
            _transport.When("/api/chat", r => FakeTransport.Status(404, "{\"error\":\"model \\\"granite3-guardian:2b\\\" not found, try pulling it first\"}"));
            _transport.When("/api/generate", r => FakeTransport.Ok("{\"done\":true}"));
            _client.WarmUp(r => outcome = r);
            StringAssert.Contains("ollama pull granite3-guardian:2b", outcome);

            _llm.endpoint = "";
            _client.WarmUp(r => outcome = r);
            StringAssert.Contains("not set up", outcome);
            Assert.AreEqual(2, _transport.Calls.Count, "nothing more was sent");
        }

        [Test]
        public void ATimeout_SaysTheModelMayStillBeLoading()
        {
            LlmReply reply = null;
            _client.Ask("hello", null, r => reply = r);
            var call = _transport.Calls.Single();
            _transport.Complete(call, FakeTransport.Timeout());
            StringAssert.Contains("may still be loading llava:7b", reply.Error);
        }

        [Test]
        public void TheModelList_IsReadFromTags()
        {
            ModelListResult result = null;
            _transport.When("/api/tags", r => FakeTransport.Ok("{\"models\":[{\"name\":\"gemma3:4b\"},{\"name\":\"granite3-guardian:2b\"}]}"));
            _client.ListModels(r => result = r);
            Assert.AreEqual(Server + "/api/tags", _transport.Calls.Single().Request.Url);
            Assert.AreEqual("GET", _transport.Calls.Single().Request.Method);
            Assert.AreEqual(15, _transport.Calls.Single().Request.TimeoutSeconds, "at most 15 s");
            CollectionAssert.AreEqual(new[] { "gemma3:4b", "granite3-guardian:2b" }, result.Models);
        }

        [Test]
        public void AModelListThatCannotBeRead_SaysWhy()
        {
            ModelListResult result = null;
            _transport.When("/api/tags", r => FakeTransport.Status(502, "<html>Bad gateway</html>"));
            _client.ListModels(r => result = r);
            Assert.IsNull(result.Models);
            Assert.AreEqual("HTTP 502", result.Problem);

            _llm.endpoint = "";
            _client.ListModels(r => result = r);
            StringAssert.Contains("No endpoint", result.Problem);
            Assert.AreEqual(1, _transport.Calls.Count, "nothing is sent without a server");
        }
    }

    /// <summary>
    /// The model row offers the models the LLM server lists (<c>GET /api/tags</c>), not only the names baked into the
    /// config, which no server on the tailnet had on 2026-11-25. Ported from the avatar-setup session's phase 1 tests.
    /// </summary>
    public class OllamaModelListTests
    {
        // Trimmed from an Ollama 0.40 reply: chat models, the reply check's model and an embedding model.
        internal const string TagsReply =
            "{\"models\":[" +
            "{\"name\":\"gemma3:4b\",\"model\":\"gemma3:4b\",\"size\":3338801804,\"details\":{\"family\":\"gemma3\"}}," +
            "{\"name\":\"qwen3.5:9b\",\"model\":\"qwen3.5:9b\"}," +
            "{\"name\":\"granite3-guardian:2b\",\"model\":\"granite3-guardian:2b\"}," +
            "{\"name\":\"nomic-embed-text:latest\",\"model\":\"nomic-embed-text:latest\"}]}";

        [Test]
        public void TagsUrl_PutsTheListUnderTheLlmBaseUrl()
        {
            Assert.AreEqual("https://llm.example.lan/api/tags", OllamaProtocol.TagsUrl("https://llm.example.lan"));
            Assert.AreEqual("https://llm.example.lan:11443/api/tags", OllamaProtocol.TagsUrl("https://llm.example.lan:11443/"));
        }

        [Test]
        public void Parse_ReadsTheNamesInTheServersOrder()
        {
            CollectionAssert.AreEqual(new[] { "gemma3:4b", "qwen3.5:9b", "granite3-guardian:2b", "nomic-embed-text:latest" },
                OllamaModelList.Parse(TagsReply));
        }

        [Test]
        public void Parse_FallsBackToTheModelField_AndListsEachNameOnce()
        {
            CollectionAssert.AreEqual(new[] { "gemma3:1b", "llava:7b" },
                OllamaModelList.Parse("{\"models\":[{\"model\":\"gemma3:1b\"},{\"name\":\"gemma3:1b\"},{\"name\":\" llava:7b \"}]}"));
        }

        [Test]
        public void Parse_GivesAnEmptyListForAServerWithNoModels_AndNullForAnythingElse()
        {
            CollectionAssert.IsEmpty(OllamaModelList.Parse("{\"models\":[]}"));
            Assert.IsNull(OllamaModelList.Parse("<html><body>Bad gateway</body></html>"));
            Assert.IsNull(OllamaModelList.Parse("{\"error\":\"unauthorized\"}"));
            Assert.IsNull(OllamaModelList.Parse("{\"models\":\"none\"}"));
            Assert.IsNull(OllamaModelList.Parse(""));
            Assert.IsNull(OllamaModelList.Parse(null));
        }

        [Test]
        public void ChatModels_LeaveOutEveryTagOfTheReplyCheckModel_AndEmbeddingModels()
        {
            var names = new[] { "gemma3:4b", "granite3-guardian:2b", "granite3-guardian:latest", "nomic-embed-text:latest", "mxbai-embed-large", "qwen3.5:9b" };
            CollectionAssert.AreEqual(new[] { "gemma3:4b", "qwen3.5:9b" }, OllamaModelList.ChatModels(names, "granite3-guardian:2b"));
        }
    }
}
