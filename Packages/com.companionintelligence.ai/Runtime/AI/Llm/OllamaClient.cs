using System;
using System.Collections.Generic;
using System.Threading;
using Companion.Core;
using Companion.AI.Net;
using Companion.Core.Net;

namespace Companion.AI
{
    /// <summary>The server's model list, or why it could not be read.</summary>
    public sealed class ModelListResult
    {
        public ModelListResult(List<string> models, string problem)
        {
            Models = models;
            Problem = models == null ? (string.IsNullOrWhiteSpace(problem) ? "no answer" : problem.Trim()) : null;
        }

        /// <summary>Every model name the server listed, or null when the list could not be read.</summary>
        public List<string> Models { get; }

        public string Problem { get; }
    }

    /// <summary>
    /// The language model on an Ollama server, over the core package's HTTP seam: <c>/api/generate</c> for replies and
    /// <c>/api/tags</c> for the model list. Every request goes to the endpoint <see cref="LlmSettings.ResolveEndpoint()"/>
    /// allows, and none is sent while it is unusable. One question at a time. Callbacks run on the thread that completes
    /// the transport's task (<see cref="AiHttp"/>). Ported from companion-agent-unity's <c>OllamaBackend</c>.
    /// </summary>
    public sealed class OllamaClient : IChatLanguageModel
    {
        /// <summary>Seconds a warm-up may take: loading a 7B model from disk on a busy server.</summary>
        public const float WarmUpTimeoutSeconds = 120f;

        private readonly LlmSettings _settings;
        private readonly IHttpTransport _transport;
        private CancellationTokenSource _pending;

        public OllamaClient(LlmSettings settings, IHttpTransport transport)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public LlmSettings Settings => _settings;

        public bool IsBusy => _pending != null;

        public string ModelName => _settings.Model;

        /// <summary>The base URL requests go to, or null with the reason when the endpoint is unusable.</summary>
        public string BaseUrl(out string problem)
        {
            var check = _settings.ResolveEndpoint();
            if (!check.IsUsable)
            {
                problem = check.Message;
                return null;
            }
            problem = null;
            return check.Url.ToString();
        }

        public int PriorTurns => _settings.priorTurns;
        public string SessionScope => BaseUrl(out _) + "\n" + ModelName;

        public bool Ask(string prompt, string[] imagesBase64, Action<LlmReply> done) =>
            Send(prompt, imagesBase64, null, done);

        public bool AskChat(string prompt, IReadOnlyList<AiReply> history, Action<LlmReply> done) =>
            Send(prompt, null, history ?? throw new ArgumentNullException(nameof(history)), done);

        private bool Send(string prompt, string[] imagesBase64, IReadOnlyList<AiReply> history, Action<LlmReply> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            if (_pending != null) return false;

            string baseUrl = BaseUrl(out string problem);
            if (baseUrl == null)
            {
                done(LlmReply.Failed("the LLM server is not set up: " + problem));
                return true;
            }

            string model = _settings.Model;
            bool chat = history != null;
            string path = chat ? OllamaProtocol.ChatPath : OllamaProtocol.GeneratePath;
            string json = chat ? OllamaProtocol.BuildChatJson(_settings, prompt, history)
                               : OllamaProtocol.BuildGenerateJson(_settings, prompt, imagesBase64);
            var call = AiHttp.PostJson(baseUrl + path, json, _settings.requestTimeoutSeconds);
            var pending = new CancellationTokenSource();
            _pending = pending;
            AiHttp.Send(_transport, call, pending.Token, reply =>
            {
                if (ReferenceEquals(_pending, pending)) _pending = null;
                Deliver(done, pending.IsCancellationRequested
                    ? LlmReply.Failed("the request was cancelled.")
                    : OllamaProtocol.ReadGenerateReply(model, reply, chat));
            });
            return true;
        }

        /// <summary>Stops the question that is out, if any; its callback reports the cancellation.</summary>
        public void Cancel()
        {
            var pending = _pending;
            _pending = null;
            pending?.Cancel();
        }

        /// <summary>
        /// Loads the language model and the reply check's model on the server, each at the context window its requests ask
        /// for, so the first question does not wait for both loads and its check does not time out (on 2026-11-25 the first
        /// check after a cold start ran past its 20 s). Both requests go out at once. <paramref name="done"/> gets null when
        /// both models are loaded, or the reasons they are not. Nothing is sent while the endpoint is unusable.
        /// </summary>
        public void WarmUp(Action<string> done)
        {
            string baseUrl = BaseUrl(out string problem);
            if (baseUrl == null)
            {
                done?.Invoke("the LLM server is not set up: " + problem);
                return;
            }
            string model = _settings.Model, safety = _settings.SafetyModel;
            var replies = new HttpReply[2];
            int open = 2;
            void Loaded(int index, HttpReply reply)
            {
                replies[index] = reply;
                if (--open > 0) return;
                var problems = new List<string>();
                Note(model, replies[0], problems);
                Note(safety, replies[1], problems);
                Deliver(done, problems.Count == 0 ? null : string.Join(" ", problems));
            }

            AiHttp.Send(_transport, AiHttp.PostJson(baseUrl + OllamaProtocol.GeneratePath,
                OllamaProtocol.BuildLoadJson(model, _settings.ContextLength, false), WarmUpTimeoutSeconds), CancellationToken.None,
                reply => Loaded(0, reply));
            AiHttp.Send(_transport, AiHttp.PostJson(baseUrl + OllamaProtocol.ChatPath,
                OllamaProtocol.BuildLoadJson(safety, _settings.SafetyContextLength, true), WarmUpTimeoutSeconds), CancellationToken.None,
                reply => Loaded(1, reply));
        }

        private static void Note(string model, HttpReply reply, List<string> problems)
        {
            if (reply.IsSuccess) return;
            var read = OllamaProtocol.ReadGenerateReply(model, reply);
            problems.Add(read.IsSuccess ? model + ": " + AiHttp.Describe(reply) : read.Error);
        }

        /// <summary>Reads the server's model list (<c>GET /api/tags</c>), at most 15 seconds.</summary>
        public void ListModels(Action<ModelListResult> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            string baseUrl = BaseUrl(out string problem);
            if (baseUrl == null)
            {
                done(new ModelListResult(null, problem));
                return;
            }
            float timeout = Math.Min(15f, Math.Max(1f, _settings.requestTimeoutSeconds));
            AiHttp.Send(_transport, AiHttp.Get(OllamaProtocol.TagsUrl(baseUrl), timeout), CancellationToken.None, reply =>
            {
                if (!reply.IsSuccess)
                {
                    Deliver(done, new ModelListResult(null, AiHttp.Describe(reply)));
                    return;
                }
                var names = OllamaModelList.Parse(AiHttp.TextOf(reply));
                Deliver(done, names != null
                    ? new ModelListResult(names, null)
                    : new ModelListResult(null, "the server did not answer with an Ollama model list"));
            });
        }

        // A callback that throws must not vanish with its task: log it.
        private static void Deliver<T>(Action<T> done, T value)
        {
            try { done?.Invoke(value); }
            catch (Exception e) { CoreLog.Warning("[OllamaClient] A callback failed: " + e); }
        }
    }
}
