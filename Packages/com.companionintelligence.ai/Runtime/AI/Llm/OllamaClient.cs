using System;
using System.Collections.Generic;
using Companion.Net;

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
    /// The language model on an Ollama server, over the HTTP seam: <c>/api/generate</c> for replies and <c>/api/tags</c>
    /// for the model list. Every request goes to the endpoint <see cref="LlmSettings.ResolveEndpoint()"/> allows, and none
    /// is sent while it is unusable. One question at a time. Ported from companion-agent-unity's <c>OllamaBackend</c>.
    /// </summary>
    public sealed class OllamaClient : ILanguageModel
    {
        private readonly LlmSettings _settings;
        private readonly IHttpTransport _transport;
        private IHttpCall _pending;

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

        public bool Ask(string prompt, string[] imagesBase64, Action<LlmReply> done)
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
            var request = HttpRequest.PostJson(baseUrl + OllamaProtocol.GeneratePath,
                OllamaProtocol.BuildGenerateJson(_settings, prompt, imagesBase64), _settings.requestTimeoutSeconds);

            var holder = new CallHolder();
            _pending = holder;
            holder.Inner = _transport.Send(request, response =>
            {
                if (ReferenceEquals(_pending, holder)) _pending = null;
                done(OllamaProtocol.ReadGenerateReply(model, response));
            });
            if (holder.Inner != null && holder.Inner.IsDone && ReferenceEquals(_pending, holder)) _pending = null;
            return true;
        }

        /// <summary>Stops the question that is out, if any; its callback reports the cancellation.</summary>
        public void Cancel()
        {
            var pending = _pending;
            _pending = null;
            pending?.Abort();
        }

        /// <summary>Seconds a warm-up may take: loading a 7B model from disk on a busy server.</summary>
        public const float WarmUpTimeoutSeconds = 120f;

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

            var loads = new[]
            {
                new KeyValuePair<string, string>(baseUrl + OllamaProtocol.GeneratePath,
                    OllamaProtocol.BuildLoadJson(_settings.Model, _settings.ContextLength, false)),
                new KeyValuePair<string, string>(baseUrl + OllamaProtocol.ChatPath,
                    OllamaProtocol.BuildLoadJson(_settings.SafetyModel, _settings.SafetyContextLength, true)),
            };
            var models = new[] { _settings.Model, _settings.SafetyModel };
            var problems = new List<string>();
            int open = loads.Length;
            for (int i = 0; i < loads.Length; i++)
            {
                string model = models[i];
                _transport.Send(HttpRequest.PostJson(loads[i].Key, loads[i].Value, WarmUpTimeoutSeconds), response =>
                {
                    if (!response.IsSuccess)
                    {
                        var reply = OllamaProtocol.ReadGenerateReply(model, response);
                        problems.Add(reply.IsSuccess ? model + ": " + response.Describe() : reply.Error);
                    }
                    if (--open == 0) done?.Invoke(problems.Count == 0 ? null : string.Join(" ", problems));
                });
            }
        }

        /// <summary>Reads the server's model list (<c>GET /api/tags</c>), at most 15 seconds.</summary>
        public IHttpCall ListModels(Action<ModelListResult> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            string baseUrl = BaseUrl(out string problem);
            if (baseUrl == null)
            {
                done(new ModelListResult(null, problem));
                return CompletedCall.Instance;
            }

            float timeout = Math.Min(15f, Math.Max(1f, _settings.requestTimeoutSeconds));
            return _transport.Send(HttpRequest.Get(OllamaProtocol.TagsUrl(baseUrl), timeout), response =>
            {
                if (!response.IsSuccess)
                {
                    done(new ModelListResult(null, response.Describe()));
                    return;
                }
                var names = OllamaModelList.Parse(response.Text);
                done(names != null
                    ? new ModelListResult(names, null)
                    : new ModelListResult(null, "the server did not answer with an Ollama model list"));
            });
        }

        // Lets Cancel reach a call that the transport returns only after Send.
        private sealed class CallHolder : IHttpCall
        {
            public IHttpCall Inner;
            public bool IsDone => Inner == null || Inner.IsDone;
            public void Abort() => Inner?.Abort();
        }
    }
}
