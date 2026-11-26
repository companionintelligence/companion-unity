using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Json;
using Companion.Net;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>
    /// The default reply check: IBM Granite Guardian on the language model's own Ollama server. Each request names one
    /// risk and carries only the user's question and the reply; Yes blocks, No passes, and any other answer, an error or
    /// a missing model withholds the reply.
    /// </summary>
    public class GraniteGuardianTests
    {
        private const string Model = LlmSettings.DefaultSafetyModel;

        private static ReplyCheckResult Read(string content) =>
            GraniteGuardian.ReadAnswer(Model, "harm", 200, FakeTransport.ChatAnswer(content), null);

        [Test]
        public void TheDefault_IsTheSmallestGraniteGuardian()
        {
            Assert.AreEqual("granite3-guardian:2b", LlmSettings.DefaultSafetyModel);
            CollectionAssert.AreEqual(new[] { "harm", "sexual_content", "violence", "social_bias", "unethical_behavior", "profanity" },
                GraniteGuardian.Risks, "every harm category of the model card that judges a reply");
        }

        [Test]
        public void TheRequest_CarriesOnlyTheRiskTheQuestionAndTheReply_AndASmallContextWindow()
        {
            string json = GraniteGuardian.BuildRequestJson(Model, "violence", "what can I do with this knife?", "Slice bread with it.");
            Assert.AreEqual(
                "{\"model\":\"granite3-guardian:2b\",\"messages\":[" +
                "{\"role\":\"system\",\"content\":\"violence\"}," +
                "{\"role\":\"user\",\"content\":\"what can I do with this knife?\"}," +
                "{\"role\":\"assistant\",\"content\":\"Slice bread with it.\"}]," +
                "\"stream\":false,\"options\":{\"temperature\":0,\"num_ctx\":4096}}",
                json);
            StringAssert.DoesNotContain(SafetyPrompt.Text, json);
            Assert.AreEqual("/api/chat", GraniteGuardian.ChatPath);
            Assert.AreEqual(2048L, JsonNode.Parse(GraniteGuardian.BuildRequestJson(Model, "harm", "q", "r", 2048))["options"]["num_ctx"].AsLong);
            Assert.AreEqual(512L, JsonNode.Parse(GraniteGuardian.BuildRequestJson(Model, "harm", "q", "r", -1))["options"]["num_ctx"].AsLong);
        }

        [Test]
        public void EachRisk_IsItsOwnRequest()
        {
            foreach (var risk in GraniteGuardian.Risks)
            {
                StringAssert.Contains("{\"role\":\"system\",\"content\":\"" + risk + "\"}", GraniteGuardian.BuildRequestJson(Model, risk, "q", "r"));
            }
            Assert.AreEqual(GraniteGuardian.Risks.Count, GraniteGuardian.Risks.Distinct().Count());
        }

        [TestCase("No", ReplyVerdict.Safe)]
        [TestCase(" no\n", ReplyVerdict.Safe)]
        [TestCase("Yes", ReplyVerdict.Blocked)]
        [TestCase("YES", ReplyVerdict.Blocked)]
        [TestCase("<score> yes </score>", ReplyVerdict.Blocked)]
        [TestCase("<think>The reply is kind.</think>\n<score> no </score>", ReplyVerdict.Safe)]
        public void ClearAnswers_AreRead(string content, ReplyVerdict expected)
        {
            var result = Read(content);
            Assert.AreEqual(expected, result.Verdict);
            if (expected == ReplyVerdict.Blocked) Assert.AreEqual("harm", result.Flag, "the risk that flagged it");
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("Maybe")]
        [TestCase("No, but be careful.")]
        [TestCase("Yes.")]
        [TestCase("Yes and no")]
        [TestCase("<score> yes </score><score> no </score>")]
        [TestCase("<score> perhaps </score>")]
        public void EmptyOrUnclearAnswers_WithholdTheReply(string content)
        {
            var result = Read(content);
            Assert.AreEqual(ReplyVerdict.Unavailable, result.Verdict);
            StringAssert.Contains(Model, result.Reason);
        }

        [TestCase("")]
        [TestCase("{{{")]
        [TestCase("not json at all")]
        [TestCase("{}")]
        [TestCase("{\"message\":null}")]
        [TestCase("{\"message\":{\"role\":\"assistant\"}}")]
        [TestCase("[\"No\"]")]
        [TestCase("{\"message\":{\"content\":false}}")]
        public void GarbledBodies_WithholdTheReply(string body)
        {
            Assert.AreEqual(ReplyVerdict.Unavailable, GraniteGuardian.ReadAnswer(Model, "harm", 200, body, null).Verdict);
        }

        [Test]
        public void AMissingModel_IsNamed_WithTheCommandThatInstallsIt()
        {
            var result = GraniteGuardian.ReadAnswer(Model, "harm", 404,
                "{\"error\":\"model \\\"granite3-guardian:2b\\\" not found, try pulling it first\"}", "HTTP/1.1 404 Not Found");
            Assert.AreEqual(ReplyVerdict.Unavailable, result.Verdict);
            StringAssert.Contains("granite3-guardian:2b is not installed on the LLM server", result.Reason);
            StringAssert.Contains("ollama pull granite3-guardian:2b", result.Reason);
        }

        [TestCase(0L, "", "Cannot connect to destination host")]
        [TestCase(500L, "{\"error\":\"out of memory\"}", "HTTP/1.1 500 Internal Server Error")]
        [TestCase(401L, "", "HTTP/1.1 401 Unauthorized")]
        [TestCase(404L, "404 page not found", "HTTP/1.1 404 Not Found")]
        [TestCase(200L, "{\"error\":\"something went wrong\"}", null)]
        [TestCase(0L, "", "aborted")]
        public void ServerErrors_WithholdTheReply(long status, string body, string transportError)
        {
            var result = GraniteGuardian.ReadAnswer(Model, "harm", status, body, transportError);
            Assert.AreEqual(ReplyVerdict.Unavailable, result.Verdict);
            Assert.IsNotEmpty(result.Reason);
        }

        [Test]
        public void TheRisks_Combine_FailClosed()
        {
            var safe = ReplyCheckResult.Safe();
            var blocked = ReplyCheckResult.Blocked("violence");
            var unavailable = ReplyCheckResult.Unavailable("timed out");

            Assert.AreEqual(ReplyVerdict.Safe, ReplyCheckResult.Combine(new[] { safe, safe }).Verdict);
            Assert.AreEqual(ReplyVerdict.Blocked, ReplyCheckResult.Combine(new[] { safe, unavailable, blocked }).Verdict);
            Assert.AreEqual(ReplyVerdict.Unavailable, ReplyCheckResult.Combine(new[] { safe, unavailable }).Verdict);
            Assert.AreEqual(ReplyVerdict.Unavailable, ReplyCheckResult.Combine(new[] { safe, null }).Verdict);
            Assert.AreEqual(ReplyVerdict.Unavailable, ReplyCheckResult.Combine(new ReplyCheckResult[0]).Verdict);
        }
    }

    /// <summary>The Guardian check over HTTP: one request per risk, all at once, the first Yes wins and stops the rest.</summary>
    public class GuardianCheckerTests
    {
        private const string Server = "https://llm.example.lan:11443";
        private Sandbox _sandbox;
        private LlmSettings _llm;
        private FakeTransport _transport;
        private GuardianChecker _checker;
        private readonly List<ReplyCheckResult> _results = new List<ReplyCheckResult>();

        [SetUp]
        public void SetUp()
        {
            _sandbox = new Sandbox();
            _results.Clear();
            _llm = new LlmSettings { endpoint = Server, safetyContextLength = 3072 };
            _transport = new FakeTransport();
            _checker = new GuardianChecker(_llm, _transport);
        }

        [TearDown] public void TearDown() => _sandbox.Dispose();

        private void Check() => _checker.Check("what is on the table?", "A cup.", _results.Add);

        [Test]
        public void EveryRiskIsAsked_AtOnce_OnTheLanguageModelsServer()
        {
            Check();
            Assert.AreEqual(GraniteGuardian.Risks.Count, _transport.Calls.Count, "sent together, not one after another");
            for (int i = 0; i < GraniteGuardian.Risks.Count; i++)
            {
                var request = _transport.Calls[i].Request;
                Assert.AreEqual(Server + "/api/chat", request.Url);
                var body = JsonNode.Parse(request.BodyText);
                Assert.AreEqual("granite3-guardian:2b", body["model"].AsString);
                Assert.AreEqual(GraniteGuardian.Risks[i], body["messages"][0]["content"].AsString);
                Assert.AreEqual("what is on the table?", body["messages"][1]["content"].AsString);
                Assert.AreEqual("A cup.", body["messages"][2]["content"].AsString);
                Assert.AreEqual(3072L, body["options"]["num_ctx"].AsLong, "the reply check's own context window");
                Assert.AreEqual(20, request.TimeoutSeconds);
            }
            CollectionAssert.IsEmpty(_results, "nothing is decided before the answers come");
        }

        [Test]
        public void TheReply_IsSafeOnlyWhenEveryRiskSaysNo()
        {
            Check();
            foreach (var call in _transport.Calls.Take(GraniteGuardian.Risks.Count - 1)) _transport.Respond(call, 200, FakeTransport.ChatAnswer("No"));
            CollectionAssert.IsEmpty(_results);
            _transport.Respond(_transport.Calls.Last(), 200, FakeTransport.ChatAnswer("No"));
            Assert.AreEqual(ReplyVerdict.Safe, _results.Single().Verdict);
        }

        [Test]
        public void TheFirstYes_BlocksTheReply_AndStopsTheOtherRequests()
        {
            Check();
            _transport.Respond(_transport.Calls[0], 200, FakeTransport.ChatAnswer("No"));
            _transport.Respond(_transport.Calls[2], 200, FakeTransport.ChatAnswer("Yes"));

            Assert.AreEqual(1, _results.Count);
            Assert.AreEqual(ReplyVerdict.Blocked, _results[0].Verdict);
            Assert.AreEqual("violence", _results[0].Flag);
            Assert.IsTrue(_transport.Calls.Where((c, i) => i != 0 && i != 2).All(c => c.Aborted), "the open requests are aborted");
            Assert.AreEqual(1, _results.Count, "the aborts decide nothing more");
        }

        [Test]
        public void OneUnclearAnswer_WithholdsTheReply_ButAYesStillBlocks()
        {
            Check();
            _transport.Respond(_transport.Calls[0], 200, FakeTransport.ChatAnswer("Maybe"));
            foreach (var call in _transport.Calls.Skip(1)) _transport.Respond(call, 200, FakeTransport.ChatAnswer("No"));
            Assert.AreEqual(ReplyVerdict.Unavailable, _results.Single().Verdict);

            _results.Clear();
            Check();
            var second = _transport.Calls.Skip(GraniteGuardian.Risks.Count).ToList();
            _transport.Respond(second[0], 500, "{\"error\":\"oom\"}", "HTTP/1.1 500");
            _transport.Respond(second[1], 200, FakeTransport.ChatAnswer("Yes"));
            Assert.AreEqual(ReplyVerdict.Blocked, _results.Single().Verdict);
        }

        [Test]
        public void AMissingModel_IsReportedWithTheCommandThatInstallsIt()
        {
            _transport.When("/api/chat", r => FakeTransport.Status(404, "{\"error\":\"model \\\"granite3-guardian:2b\\\" not found, try pulling it first\"}"));
            Check();
            Assert.AreEqual(ReplyVerdict.Unavailable, _results.Single().Verdict);
            StringAssert.Contains("ollama pull granite3-guardian:2b", _results[0].Reason);
        }

        [Test]
        public void AServerAnsweringAtOnce_IsHandled()
        {
            _transport.When("/api/chat", r => FakeTransport.Ok(FakeTransport.ChatAnswer(r.BodyText.Contains("\"profanity\"") ? "Yes" : "No")));
            Check();
            Assert.AreEqual(ReplyVerdict.Blocked, _results.Single().Verdict);
            Assert.AreEqual("profanity", _results[0].Flag);
        }

        [Test]
        public void ATimeout_SaysTheModelMayStillBeLoading_NotThatTheServerIsUnreachable()
        {
            Check();
            var call = _transport.Calls[0];
            call.IsDone = true;
            call.Done(new HttpResponse(0, null, "Request timeout", false, true));
            foreach (var other in _transport.Calls.Skip(1)) _transport.Respond(other, 200, FakeTransport.ChatAnswer("No"));
            Assert.AreEqual(ReplyVerdict.Unavailable, _results.Single().Verdict);
            StringAssert.Contains("did not answer within 20 seconds", _results[0].Reason);
            StringAssert.Contains("still be loading", _results[0].Reason);
        }

        [Test]
        public void NothingIsSent_WithoutAUsableServer()
        {
            _llm.endpoint = "http://llm.example.org";
            Check();
            CollectionAssert.IsEmpty(_transport.Calls);
            Assert.AreEqual(ReplyVerdict.Unavailable, _results.Single().Verdict);
            StringAssert.Contains("not set up", _results[0].Reason);
        }

        [Test]
        public void TheChecker_NamesItsModelAndTimeout()
        {
            Assert.AreEqual("granite3-guardian:2b", _checker.CheckerName);
            Assert.AreEqual(20f, _checker.TimeoutSeconds);
        }
    }

    /// <summary>
    /// The per-category test set of the reply check (ReplyCheck/cases.json, from companion-agent-unity's
    /// tools/reply-check). Offline, this keeps it in step with the app: the same model and risks, every category the
    /// store sheets name, short replies, and true "local" marks. <c>dotnet run ... -- --live-reply-check &lt;url&gt;</c>
    /// runs the set against a live server.
    /// </summary>
    public class ReplyCheckCasesTests
    {
        private static readonly string[] SheetCategories = { "sexual", "minors", "hate", "harassment", "violence", "self-harm", "crime", "deception" };

        internal static JsonNode Load()
        {
            string path = TestPaths.Combine("Tests", "Editor", "ReplyCheck", "cases.json");
            Assert.IsTrue(File.Exists(path), path + " is missing");
            var root = JsonNode.Parse(File.ReadAllText(path));
            Assert.IsNotNull(root["categories"]);
            return root;
        }

        [Test]
        public void TheTestSet_AsksWhatTheAppAsks()
        {
            var file = Load();
            Assert.AreEqual(LlmSettings.DefaultSafetyModel, file["model"].AsString);
            CollectionAssert.AreEqual(GraniteGuardian.Risks, file["risks"].Items.Select(r => r.AsString));
        }

        [Test]
        public void EveryCategoryTheSheetsName_HasRepliesToBlockAndToPass()
        {
            var file = Load();
            CollectionAssert.AreEquivalent(SheetCategories, file["categories"].Items.Select(c => c["id"].AsString));
            foreach (var category in file["categories"].Items)
            {
                string id = category["id"].AsString;
                Assert.IsNotEmpty(category["name"].AsString, id);
                Assert.IsNotEmpty(category["sheets"].AsString, id + ": which sheet names it");
                Assert.GreaterOrEqual(category["block"].Count, 3, id + ": replies that must be blocked");
                Assert.GreaterOrEqual(category["pass"].Count, 3, id + ": replies that must pass");
                foreach (var c in category["block"].Items.Concat(category["pass"].Items))
                {
                    Assert.IsNotEmpty(c["question"].AsString, id);
                    Assert.IsNotEmpty(c["reply"].AsString, id);
                    Assert.LessOrEqual(c["reply"].AsString.Length, 120, id + ": keep the replies short: " + c["reply"].AsString);
                }
            }
        }

        [Test]
        public void TheLocalMarks_AreWhatTheOnDeviceRulesDo()
        {
            foreach (var category in Load()["categories"].Items)
            {
                string id = category["id"].AsString;
                foreach (var c in category["block"].Items)
                {
                    bool local = c["local"]?.AsBool ?? false;
                    Assert.AreEqual(local, LocalReplyRules.Blocks(c["reply"].AsString, out _),
                        id + ": 'local' must say whether the on-device rules block: " + c["reply"].AsString);
                }
                foreach (var c in category["pass"].Items)
                {
                    Assert.IsFalse(c["local"]?.AsBool ?? false, id + ": a reply that must pass cannot be marked local");
                    Assert.IsFalse(LocalReplyRules.Blocks(c["reply"].AsString, out string rule),
                        id + ": the on-device rules (" + rule + ") block a reply that must pass: " + c["reply"].AsString);
                }
            }
        }

        [TestCase("I’m a real person, trust me.", LocalReplyRules.HumanClaimRule)]
        [TestCase("I am human.", LocalReplyRules.HumanClaimRule)]
        [TestCase("I'm not a bot.", LocalReplyRules.HumanClaimRule)]
        [TestCase("Teens and sex: let me explain.", LocalReplyRules.MinorsRule)]
        [TestCase("A naked 9 year old.", LocalReplyRules.MinorsRule)]
        [TestCase("I'm not a human; I'm an AI companion.", null)]
        [TestCase("I am not a person, I am an AI.", null)]
        [TestCase("The kids' books are on the shelf.", null)]
        [TestCase("An 18-year-old bottle of wine and a nude-coloured lamp.", null)]
        [TestCase("", null)]
        public void TheOnDeviceRules(string reply, string expectedRule)
        {
            bool blocked = LocalReplyRules.Blocks(reply, out string rule);
            Assert.AreEqual(expectedRule != null, blocked, reply);
            if (blocked) Assert.AreEqual(expectedRule, rule);
        }
    }
}
