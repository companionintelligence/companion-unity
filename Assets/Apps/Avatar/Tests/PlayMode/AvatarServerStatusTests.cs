using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Companion.AI;
using Companion.AI.Unity;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Companion.Avatar.Tests.PlayMode
{
    /// <summary>
    /// What the main panel says about the language model's server while it is silent, out of reach and back again. On a Quest 3
    /// on 2026-12-30 a silent server looked ready, a failure was said twice and cut off, and it stayed on the panel after the
    /// server was back, since the server was asked only once. The server is a stand-in and the settings are in memory, so
    /// nothing is sent.
    /// </summary>
    public class AvatarServerStatusTests : InputTestFixture
    {
        private const string Loading = "Loading the language model...";
        private const string Ready = "Hold a grip button, or Hold to talk, and talk.";
        private const string OutOfReach = "the LLM server could not be reached";

        private GameObject _root;
        private GameObject _host;
        private AiConfig _config;
        private AvatarApp _app;
        private LanguageModelBackend _llm;
        private StandInServer _server;

        public override void Setup()
        {
            base.Setup();
            new QuestInputDriver(this).RegisterOpenXrLayouts();
        }

        public override void TearDown()
        {
            if (_host != null) Object.DestroyImmediate(_host);
            if (_root != null) Object.DestroyImmediate(_root);
            if (_config != null)
            {
                Object.DestroyImmediate(_config.llm);
                Object.DestroyImmediate(_config.voice);
                Object.DestroyImmediate(_config);
            }
            foreach (Canvas canvas in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include))
            {
                if (canvas != null && canvas.isRootCanvas) Object.DestroyImmediate(canvas.gameObject);
            }
            QuestInputDriver.DestroyEventSystems();
            AiReplies.Clear();
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator ASilentServer_ReadsAsLoading_UntilItAnswers()
        {
            yield return StartAvatar(CompanionDevice.Quest3, null);
            Assert.AreEqual(Loading, _app.StatusShown);
            _server.AnswerWaiting(Up(null));
            yield return null;
            Assert.AreEqual(Ready, _app.StatusShown, "both models are loaded");
        }

        [UnityTest]
        public IEnumerator AServerThatComesUpLater_IsFoundByItself()
        {
            yield return StartAvatar(CompanionDevice.Quest3, Down);
            StringAssert.Contains(OutOfReach, _app.StatusShown);
            _server.Answer = Up;
            float until = Time.realtimeSinceStartup + 20f; // the first pause is 5 s
            while (_app.StatusShown != Ready && Time.realtimeSinceStartup < until) yield return null;
            Assert.AreEqual(Ready, _app.StatusShown, "the server has been up for 20 s; it was asked " + _server.Loads + " time(s)");
            Assert.AreEqual(2, _server.Loads);
        }

        [UnityTest]
        public IEnumerator ComingBackToTheApp_AsksTheServerAtOnce()
        {
            yield return StartAvatar(CompanionDevice.Quest3, Down);
            _server.Answer = Up;
            Tell("OnApplicationFocus", true);
            yield return null;
            Assert.AreEqual(Ready, _app.StatusShown);
            Assert.AreEqual(2, _server.Loads);
        }

        [UnityTest]
        public IEnumerator PuttingTheHeadsetBackOn_AsksAgain_WhenTheRequestSleptToo()
        {
            yield return StartAvatar(CompanionDevice.Quest3, null);
            Tell("OnApplicationPause", true);
            _server.Answer = Up;
            Tell("OnApplicationPause", false);
            yield return null;
            Assert.AreEqual(2, _server.Loads, "sleep cut the first request off");
            Assert.AreEqual(Ready, _app.StatusShown);
            _server.AnswerWaiting(Down(null));
            yield return null;
            Assert.AreEqual(Ready, _app.StatusShown, "and what comes of it no longer counts");
        }

        [UnityTest]
        public IEnumerator AnAnsweredQuestion_ClearsTheProblem()
        {
            yield return StartAvatar(CompanionDevice.Quest3, Down);
            StringAssert.Contains(OutOfReach, _app.StatusShown);
            _server.Answer = Up;
            Assert.IsTrue(_app.Conversation.Ask("What is on the table?"));
            yield return null;
            Assert.AreEqual("A red mug.", AiReplies.Last?.Reply);
            Assert.AreEqual(Ready, _app.StatusShown);
            Assert.AreEqual(1, _server.Loads, "the answer did it, before the next try");
        }

        [UnityTest]
        public IEnumerator EveryServerProblem_IsSaidOnce_AndWhole_OnAQuest() => EveryServerProblemShows(CompanionDevice.Quest3);

        [UnityTest]
        public IEnumerator EveryServerProblem_IsSaidOnce_AndWhole_OnAnAura() => EveryServerProblemShows(CompanionDevice.XrealAura);

        private IEnumerator EveryServerProblemShows(CompanionDevice device)
        {
            yield return StartAvatar(device, Down);
            var problems = new Dictionary<string, HttpReply>
            {
                { "the LLM server could not be reached", HttpReply.Refused("Cannot connect to destination host") },
                { "SSL CA certificate error", HttpReply.Refused("SSL CA certificate error") },
                { "did not answer in time", new HttpReply { Status = 0, Error = "Request timeout", TimedOut = true } },
                { "refused the request", new HttpReply { Status = 403, Error = "HTTP/1.1 403 Forbidden", Text = "" } },
            };
            foreach (KeyValuePair<string, HttpReply> problem in problems)
            {
                yield return Reconnect(problem.Value);
                Assert.AreEqual(1, Regex.Matches(_app.StatusShown, Regex.Escape(problem.Key)).Count, _app.StatusShown);
                AssertWhole(_app.MainPanel.Body);
            }
            yield return Reconnect(HttpReply.Refused("Cannot connect to destination host"));
            StringAssert.EndsWith("Check the address in Settings.", _app.StatusShown, "and what to do about it");

            // The longest one: a new server without either model.
            yield return Reconnect(new HttpReply { Status = 404, Error = "HTTP/1.1 404 Not Found", Text = "{\"error\":\"model not found\"}" });
            StringAssert.EndsWith("ollama pull " + _config.llm.settings.SafetyModel, _app.StatusShown);
            AssertWhole(_app.MainPanel.Body);
        }

        [UnityTest]
        public IEnumerator AQuestionTheServerDidNotAnswer_KeepsALineInTheTranscript()
        {
            yield return StartAvatar(CompanionDevice.Quest3, Up);
            const string question = "What is on the table?";
            Assert.IsTrue(_app.Conversation.Ask(question));
            yield return null;
            Assert.AreEqual("You: " + question + "\nCompanion: A red mug.", _app.TranscriptShown);

            // The same words again, with the server gone: the reply of before is not the answer to this one.
            _server.Answer = null;
            Assert.IsTrue(_app.Conversation.Ask(question));
            yield return null;
            Assert.AreEqual("You: " + question + "\n", _app.TranscriptShown, "it still waits");
            _server.AnswerWaiting(Down(null));
            yield return null;
            StringAssert.Contains(OutOfReach, _app.StatusShown, "the notice");
            float until = Time.realtimeSinceStartup + 15f;
            while (_app.StatusShown.StartsWith("The companion could not answer") && Time.realtimeSinceStartup < until) yield return null;
            StringAssert.DoesNotContain("could not answer", _app.StatusShown, "the notice is gone");
            Assert.AreEqual("You: " + question + "\nNo answer: the LLM server could not be reached.", _app.TranscriptShown, "and the line stays");

            _server.Answer = Up;
            Assert.IsTrue(_app.Conversation.Ask(question));
            yield return null;
            Assert.AreEqual("You: " + question + "\nCompanion: A red mug.", _app.TranscriptShown);
        }

        [UnityTest]
        public IEnumerator AReplyTheCheckHeldBack_IsNamedInTheTranscript()
        {
            yield return StartAvatar(CompanionDevice.Quest3, Up);
            _server.Answer = call => new HttpReply { Status = 200, Text = "{\"response\":\"A red mug.\",\"message\":{\"content\":\"Yes\"},\"done\":true}" };
            Assert.IsTrue(_app.Conversation.Ask("What is on the table?"));
            yield return null;
            Assert.AreEqual(ReplyVerdict.Blocked, ReplySafety.Last?.Verdict);
            Assert.AreEqual("You: What is on the table?\nNo answer: the safety check held the reply back.", _app.TranscriptShown);
        }

        [UnityTest]
        public IEnumerator AReplyThatCouldNotBeChecked_IsNamedInTheTranscript()
        {
            yield return StartAvatar(CompanionDevice.Quest3, Up);
            // The check answers neither Yes nor No.
            _server.Answer = call => new HttpReply { Status = 200, Text = "{\"response\":\"A red mug.\",\"message\":{\"content\":\"Perhaps\"},\"done\":true}" };
            Assert.IsTrue(_app.Conversation.Ask("What is on the table?"));
            yield return null;
            Assert.AreEqual(ReplyVerdict.Unavailable, ReplySafety.Last?.Verdict);
            Assert.AreEqual("You: What is on the table?\nNo answer: the reply could not be checked.", _app.TranscriptShown);
        }

        [UnityTest]
        public IEnumerator WithoutServers_TheAppSaysWhatToDo_InPlainWords()
        {
            yield return StartAvatar(CompanionDevice.Quest3, Up);
            Button talk = _app.MainPanel.Content.Find("Talk").GetComponent<Button>();
            var pointer = new PointerEventData(EventSystem.current);
            ExecuteEvents.Execute(talk.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            yield return null;
            Assert.AreEqual("No speech server is set. Add its address in Settings.", _app.StatusShown);
            ExecuteEvents.Execute(talk.gameObject, pointer, ExecuteEvents.pointerUpHandler);

            _config.voice.settings.selfHostedBaseUrl = "https://speech.example.invalid";
            _config.llm.settings.endpoint = string.Empty;
            ExecuteEvents.Execute(talk.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            yield return null;
            Assert.AreEqual("No LLM server is set. Add its address in Settings.", _app.StatusShown);
            ExecuteEvents.Execute(talk.gameObject, pointer, ExecuteEvents.pointerUpHandler);
            yield return new WaitForSecondsRealtime(6.5f);
            Assert.AreEqual("No LLM server is set. Add its address in Settings.", _app.StatusShown, "and not that it is ready");
        }

        [UnityTest]
        public IEnumerator AnAura_IsToldToUseItsHands_BeforeAnyIsSeen()
        {
            yield return StartAvatar(CompanionDevice.XrealAura, Up);
            StringAssert.DoesNotContain("grip", _app.StatusShown, "it comes without controllers");
            StringAssert.Contains("Hold to talk", _app.StatusShown);
        }

        // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────

        private static HttpReply Down(HttpCall call) => HttpReply.Refused("Cannot connect to destination host");

        // Loaded, for a load; a reply, for a question; No (nothing is wrong with it), for its check.
        private static HttpReply Up(HttpCall call) =>
            new HttpReply { Status = 200, Text = "{\"response\":\"A red mug.\",\"message\":{\"content\":\"No\"},\"done\":true}" };

        /// <summary>The app with a language model at a stand-in server that answers with <paramref name="answer"/> (null: not at all).</summary>
        private IEnumerator StartAvatar(CompanionDevice device, Func<HttpCall, HttpReply> answer)
        {
            QuestInputDriver.BuildRig(device, out _root);
            _config = ScriptableObject.CreateInstance<AiConfig>();
            _config.llm = ScriptableObject.CreateInstance<LlmConfig>();
            _config.llm.settings.endpoint = "https://llm.example.invalid:11443";
            _config.voice = ScriptableObject.CreateInstance<VoiceConfig>();
            _server = new StandInServer { Answer = answer };
            _host = new GameObject("Avatar under test");
            _host.SetActive(false);
            _llm = _host.AddComponent<LanguageModelBackend>();
            _llm.Configure(_config.llm, _server);
            ConversationRunner runner = _host.AddComponent<ConversationRunner>();
            runner.Configure(_llm, null, null);
            _app = _host.AddComponent<AvatarApp>();
            _app.ConfigureForTests(_config, runner);
            _host.SetActive(true);
            // The app's Awake made PlayerPrefs the settings store; nothing has read it yet.
            ConfigOverrides.Store = new MemorySettingsStore();
            AiDisclosure.Acknowledge();
            yield return null;
            yield return null;
            Assert.IsTrue(_app.MainPanel.gameObject.activeInHierarchy, "the main panel shows");
        }

        private IEnumerator Reconnect(HttpReply answer)
        {
            _server.Answer = call => answer;
            _llm.Reconnect();
            yield return null;
        }

        /// <summary>What Unity tells the component; a build that does not listen fails the check that follows.</summary>
        private void Tell(string message, bool value) => _llm.SendMessage(message, value, SendMessageOptions.DontRequireReceiver);

        /// <summary>Every character of the text shows in its rect, at the size it is drawn at.</summary>
        private static void AssertWhole(Text text)
        {
            Vector2 size = text.rectTransform.rect.size;
            var generator = new TextGenerator();
            TextGenerationSettings settings = text.GetGenerationSettings(size);
            generator.Populate(text.text, settings);
            int shown = generator.characterCountVisible;
            int drawnAt = generator.fontSizeUsedForBestFit;
            settings.resizeTextForBestFit = false;
            settings.generationExtents = new Vector2(size.x, 4000f);
            generator.Populate(text.text, settings);
            Debug.Log("[status] " + size + ", drawn at " + drawnAt + ": " + text.text);
            Assert.AreEqual(generator.characterCountVisible, shown, "cut off in " + size + " after: " + text.text.Substring(0, Mathf.Min(shown, text.text.Length)));
        }

        /// <summary>The language model's server: answers each request at once as the test says, or keeps it waiting.</summary>
        private sealed class StandInServer : IHttpTransport
        {
            private readonly List<TaskCompletionSource<HttpReply>> _waiting = new List<TaskCompletionSource<HttpReply>>();

            public Func<HttpCall, HttpReply> Answer;

            /// <summary>How often the language model was to be loaded: an empty prompt asks for nothing else.</summary>
            public int Loads { get; private set; }

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                if (System.Text.Encoding.UTF8.GetString(call.Body).Contains("\"prompt\":\"\"")) Loads++;
                if (Answer != null) return Task.FromResult(Answer(call));
                var reply = new TaskCompletionSource<HttpReply>();
                _waiting.Add(reply);
                return reply.Task;
            }

            public void AnswerWaiting(HttpReply answer)
            {
                foreach (TaskCompletionSource<HttpReply> reply in _waiting) reply.SetResult(answer);
                _waiting.Clear();
            }
        }
    }
}
