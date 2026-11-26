using System;
using Companion.Net;

namespace Companion.AI
{
    /// <summary>
    /// The default reply check: IBM Granite Guardian (<see cref="LlmSettings.SafetyModel"/>) on the language model's own
    /// Ollama server judges each reply for every risk in <see cref="GraniteGuardian.Risks"/>, one request each, all sent at
    /// once. The first Yes blocks the reply and aborts the other requests; the reply is safe only when every answer is No;
    /// anything else withholds it (<see cref="ReplyCheckResult.Combine"/>). The deadline is the <see cref="ReplyGate"/>'s;
    /// each request also times out on its own after <see cref="TimeoutSeconds"/>.
    /// </summary>
    public sealed class GuardianChecker : IReplyChecker
    {
        private readonly LlmSettings _settings;
        private readonly IHttpTransport _transport;

        public GuardianChecker(LlmSettings settings, IHttpTransport transport)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public string CheckerName => _settings.SafetyModel;

        public float TimeoutSeconds => _settings.SafetyCheckTimeoutSeconds;

        public void Check(string question, string reply, Action<ReplyCheckResult> done)
        {
            if (done == null) return;
            var endpoint = _settings.ResolveEndpoint();
            if (!endpoint.IsUsable)
            {
                done(ReplyCheckResult.Unavailable("the LLM server is not set up yet (" + endpoint.Message + ")."));
                return;
            }

            string url = endpoint.Url.Combine(GraniteGuardian.ChatPath);
            string model = _settings.SafetyModel;
            int contextLength = _settings.SafetyContextLength;
            var risks = GraniteGuardian.Risks;
            var run = new Run(risks.Count, done);

            for (int i = 0; i < risks.Count && !run.Finished; i++)
            {
                int index = i;
                string risk = risks[i];
                string json = GraniteGuardian.BuildRequestJson(model, risk, question, reply, contextLength);
                var call = _transport.Send(HttpRequest.PostJson(url, json, TimeoutSeconds), response =>
                    run.Answer(index, response.TimedOut
                        ? ReplyCheckResult.Unavailable(model + " did not answer within " + Seconds(TimeoutSeconds) +
                                                       " seconds; the LLM server may still be loading it.")
                        : GraniteGuardian.ReadAnswer(model, risk, response.Status, response.Text,
                            response.IsSuccess ? null : response.TransportError ?? response.Describe())));
                run.Track(index, call);
            }
        }

        private static string Seconds(float seconds) => seconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The requests of one check. Every answer arrives on the main thread, so it needs no lock.</summary>
        private sealed class Run
        {
            private readonly ReplyCheckResult[] _results;
            private readonly IHttpCall[] _calls;
            private readonly Action<ReplyCheckResult> _done;
            private int _open;

            public Run(int count, Action<ReplyCheckResult> done)
            {
                _results = new ReplyCheckResult[count];
                _calls = new IHttpCall[count];
                _open = count;
                _done = done;
            }

            public bool Finished { get; private set; }

            /// <summary>Keeps the call so a Yes can abort it; a call that comes back after the run finished is aborted at once.</summary>
            public void Track(int index, IHttpCall call)
            {
                _calls[index] = call;
                if (Finished && _results[index] == null && call != null && !call.IsDone) call.Abort();
            }

            public void Answer(int index, ReplyCheckResult result)
            {
                if (Finished || _results[index] != null) return;
                _results[index] = result ?? ReplyCheckResult.Unavailable(null);
                _open--;

                if (_results[index].Verdict == ReplyVerdict.Blocked) Finish(_results[index]);
                else if (_open == 0) Finish(ReplyCheckResult.Combine(_results));
            }

            private void Finish(ReplyCheckResult result)
            {
                Finished = true;
                for (int i = 0; i < _calls.Length; i++)
                {
                    // The requests a Yes made unnecessary.
                    if (_results[i] == null && _calls[i] != null && !_calls[i].IsDone) _calls[i].Abort();
                }
                _done(result);
            }
        }
    }
}
