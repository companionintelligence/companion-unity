using System;
using Companion.AI.Net;
using Companion.Core.Net;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// The language model and its reply check as a component: an <see cref="OllamaClient"/> and a
    /// <see cref="GuardianChecker"/> on the same server, both over <see cref="UnityHttpTransport"/>, configured by an
    /// <see cref="LlmConfig"/>. At start (optionally on speech), and whenever <see cref="Reconnect"/> runs (a new server or model), it loads both
    /// models at their context windows, so the first question does not wait for the loads and its check does not time out.
    /// A server that cannot be reached is tried again until it can (<see cref="WarmUpRetry"/>).
    /// </summary>
    public sealed class LanguageModelBackend : MonoBehaviour, ILanguageModel, IReplyChecker
    {
        [SerializeField] private LlmConfig config;
        [Tooltip("Load both models on the server at start.")]
        [SerializeField] private bool warmUpOnStart = true;

        [Tooltip("Wait for speech instead of loading both models at launch. Overrides Warm Up On Start.")]
        [SerializeField] private bool warmUpOnSpeech;
        public bool WarmUpOnSpeech => warmUpOnSpeech;

        private OllamaClient _client;
        private GuardianChecker _checker;
        private IHttpTransport _transport;
        private WarmUpRetry _warmUp;
        private bool _paused;

        /// <summary>
        /// Raised with <see cref="WarmUpProblem"/> when it changes, and when the first warm-up on a server has begun. A
        /// repeated try that fails for the same reason does not raise it.
        /// </summary>
        public event Action<string> WarmedUp;

        /// <summary>Null after a successful warm-up, the reason after a failed one, "not yet" before the first.</summary>
        public string WarmUpProblem => WarmUp.Problem;

        /// <summary>The first warm-up on this server is out. It can take two minutes while the server loads its models.</summary>
        public bool IsWarmingUp => WarmUp.IsFirstTry;

        public LlmConfig Config => config;
        public LlmSettings Settings => config != null ? config.settings : null;

        /// <summary>Wires the component from code (tests, or an app that builds its scene at runtime).</summary>
        public void Configure(LlmConfig llmConfig, IHttpTransport transport = null)
        {
            config = llmConfig;
            _transport = transport;
            _client = null;
            _checker = null;
            if (_warmUp != null) _warmUp.Changed -= OnWarmUp; // a late answer of the old server says nothing about the new one
            _warmUp = null;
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

        private WarmUpRetry WarmUp
        {
            get
            {
                if (_warmUp == null)
                {
                    _warmUp = new WarmUpRetry(LoadBoth, () => Time.realtimeSinceStartupAsDouble);
                    _warmUp.Changed += OnWarmUp;
                }
                return _warmUp;
            }
        }

        private void Awake()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-companionLoadOnSpeech") >= 0)
                warmUpOnSpeech = true;
        }

        private void Start()
        {
            if (warmUpOnStart && !warmUpOnSpeech) Reconnect();
        }

        internal void OnSpeech()
        {
            if (warmUpOnSpeech) WarmUp.OnSpeech();
        }

        private void Update() => _warmUp?.Tick();

        private void OnApplicationFocus(bool focused)
        {
            if (focused) _warmUp?.Hurry(false);
        }

        // Unity also calls this once at the start, with false; only a real pause is a sleep.
        private void OnApplicationPause(bool paused)
        {
            if (_paused && !paused) _warmUp?.Hurry(true);
            _paused = paused;
        }

        /// <summary>Loads both models on the (possibly new) server; see <see cref="WarmedUp"/>.</summary>
        public void Reconnect() => WarmUp.Restart();

        private void LoadBoth(Action<string> done)
        {
            var client = Client;
            if (client == null) done("no LlmConfig");
            else client.WarmUp(done);
        }

        private void OnWarmUp()
        {
            string problem = _warmUp.Problem;
            if (problem == null) Debug.Log("[LanguageModel] " + config.settings.Model + " and " + config.settings.SafetyModel + " are loaded on " + config.settings.ResolveHost() + ".");
            else if (problem != WarmUpRetry.NotYet) Debug.LogWarning("[LanguageModel] Warm-up: " + problem);
            WarmedUp?.Invoke(problem);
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
            var warmUp = WarmUp;
            int server = warmUp.Server;
            checker.Check(question, reply, result =>
            {
                // A verdict on the language model's reply: both models are loaded, whatever the last warm-up said.
                if (result.Verdict != ReplyVerdict.Unavailable) warmUp.Answered(server);
                done?.Invoke(result);
            });
        }

        private void OnDestroy() => _client?.Cancel();
    }
}
