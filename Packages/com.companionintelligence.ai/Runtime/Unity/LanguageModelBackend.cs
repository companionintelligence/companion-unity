using System;
using Companion.AI.Net;
using Companion.Core.Net;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// The language model and its reply check as a component: an <see cref="OllamaClient"/> and a
    /// <see cref="GuardianChecker"/> on the same server, both over <see cref="UnityHttpTransport"/>, configured by an
    /// <see cref="LlmConfig"/>. At start, and whenever <see cref="Reconnect"/> runs (a new server or model), it loads both
    /// models at their context windows, so the first question does not wait for the loads and its check does not time out.
    /// </summary>
    public sealed class LanguageModelBackend : MonoBehaviour, IChatLanguageModel, IReplyChecker
    {
        [SerializeField] private LlmConfig config;
        [Tooltip("Load both models on the server at start.")]
        [SerializeField] private bool warmUpOnStart = true;

        private OllamaClient _client;
        private GuardianChecker _checker;
        private IHttpTransport _transport;

        /// <summary>Raised after a warm-up: null when both models are loaded, else why not.</summary>
        public event Action<string> WarmedUp;

        /// <summary>Null after a successful warm-up, the reason after a failed one, "not yet" before the first.</summary>
        public string WarmUpProblem { get; private set; } = "not yet";

        public LlmConfig Config => config;
        public LlmSettings Settings => config != null ? config.settings : null;

        /// <summary>Wires the component from code (tests, or an app that builds its scene at runtime).</summary>
        public void Configure(LlmConfig llmConfig, IHttpTransport transport = null)
        {
            config = llmConfig;
            _transport = transport;
            _client = null;
            _checker = null;
        }

        private OllamaClient Client
        {
            get
            {
                if (_client == null && config != null) _client = new OllamaClient(config.settings, _transport ?? AiRuntime.Transport);
                return _client;
            }
        }

        private GuardianChecker Checker
        {
            get
            {
                if (_checker == null && config != null) _checker = new GuardianChecker(config.settings, _transport ?? AiRuntime.Transport);
                return _checker;
            }
        }

        private void Start()
        {
            if (warmUpOnStart) Reconnect();
        }

        /// <summary>Loads both models on the (possibly new) server; see <see cref="WarmedUp"/>.</summary>
        public void Reconnect()
        {
            var client = Client;
            if (client == null)
            {
                WarmUpProblem = "no LlmConfig";
                WarmedUp?.Invoke(WarmUpProblem);
                return;
            }
            client.WarmUp(problem =>
            {
                WarmUpProblem = problem;
                if (problem == null) Debug.Log("[LanguageModel] " + config.settings.Model + " and " + config.settings.SafetyModel + " are loaded on " + config.settings.ResolveHost() + ".");
                else Debug.LogWarning("[LanguageModel] Warm-up: " + problem);
                WarmedUp?.Invoke(problem);
            });
        }

        /// <summary>Reads the server's model list for the settings panel.</summary>
        public void ListModels(Action<ModelListResult> done)
        {
            var client = Client;
            if (client == null)
            {
                done?.Invoke(new ModelListResult(null, "no LlmConfig"));
                return;
            }
            client.ListModels(done);
        }

        public int PriorTurns => Client?.PriorTurns ?? 0;
        public string SessionScope => Client?.SessionScope;

        public bool AskChat(string prompt, System.Collections.Generic.IReadOnlyList<AiReply> history, Action<LlmReply> done)
        {
            var client = Client;
            if (client == null) return Ask(prompt, null, done);
            return client.AskChat(prompt, history, done);
        }

        // ILanguageModel
        public bool IsBusy => _client != null && _client.IsBusy;
        public string ModelName => config != null ? config.settings.Model : string.Empty;

        public bool Ask(string prompt, string[] imagesBase64, Action<LlmReply> done)
        {
            var client = Client;
            if (client == null)
            {
                done?.Invoke(LlmReply.Failed("the language model has no LlmConfig."));
                return true;
            }
            return client.Ask(prompt, imagesBase64, done);
        }

        /// <summary>A camera frame as the base64 JPEG a vision request carries.</summary>
        public static string EncodeImage(Texture2D image, int quality = 75) =>
            image == null ? null : Convert.ToBase64String(image.EncodeToJPG(Mathf.Clamp(quality, 1, 100)));

        // IReplyChecker
        public string CheckerName => config != null ? config.settings.SafetyModel : LlmSettings.DefaultSafetyModel;

        public float TimeoutSeconds =>
            config != null ? config.settings.SafetyCheckTimeoutSeconds : ReplySafety.ClampTimeout(LlmSettings.DefaultSafetyCheckTimeoutSeconds);

        public void Check(string question, string reply, Action<ReplyCheckResult> done)
        {
            var checker = Checker;
            if (checker == null)
            {
                done?.Invoke(ReplyCheckResult.Unavailable("the reply check has no LlmConfig."));
                return;
            }
            checker.Check(question, reply, done);
        }

        internal void CancelQuestion() => _client?.Cancel();

        private void OnDestroy() => CancelQuestion();
    }
}
