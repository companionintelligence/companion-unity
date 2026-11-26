using System;
using System.Threading;
using System.Threading.Tasks;
using Companion.AI.Diagnostics;
using Companion.AI.Net;
using Companion.Core.Net;

namespace Companion.AI
{
    /// <summary>
    /// The default reply check: IBM Granite Guardian (<see cref="LlmSettings.SafetyModel"/>) on the language model's own
    /// Ollama server judges each reply for every risk in <see cref="GraniteGuardian.Risks"/>, one request each, all sent at
    /// once. The first Yes blocks the reply and cancels the other requests; the reply is safe only when every answer is No;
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
            float timeout = TimeoutSeconds;
            var risks = GraniteGuardian.Risks;
            var run = new Run(risks.Count, done);

            for (int i = 0; i < risks.Count && !run.Finished; i++)
            {
                string json = GraniteGuardian.BuildRequestJson(model, risks[i], question, reply, contextLength);
                _ = AskAsync(run, i, risks[i], model, AiHttp.PostJson(url, json, timeout), timeout);
            }
        }

        private async Task AskAsync(Run run, int index, string risk, string model, HttpCall call, float timeout)
        {
            var reply = await AiHttp.SendAsync(_transport, call, run.Token).ConfigureAwait(false);
            run.Answer(index, AiHttp.TimedOut(reply)
                ? ReplyCheckResult.Unavailable(model + " did not answer within " +
                                               timeout.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) +
                                               " seconds; the LLM server may still be loading it.")
                : GraniteGuardian.ReadAnswer(model, risk, reply.Status, AiHttp.TextOf(reply),
                    reply.IsSuccess ? null : (string.IsNullOrWhiteSpace(reply.Error) ? AiHttp.Describe(reply) : reply.Error)));
        }

        /// <summary>The requests of one check. Every answer arrives on the transport's (main) thread, so it needs no lock.</summary>
        private sealed class Run
        {
            private readonly ReplyCheckResult[] _results;
            private readonly Action<ReplyCheckResult> _done;
            private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
            private int _open;

            public Run(int count, Action<ReplyCheckResult> done)
            {
                _results = new ReplyCheckResult[count];
                _open = count;
                _done = done;
            }

            public bool Finished { get; private set; }

            public CancellationToken Token => _cancel.Token;

            public void Answer(int index, ReplyCheckResult result)
            {
                if (Finished || _results[index] != null) return; // after the decision: a cancelled request's answer
                _results[index] = result ?? ReplyCheckResult.Unavailable(null);
                _open--;

                if (_results[index].Verdict == ReplyVerdict.Blocked) Finish(_results[index]);
                else if (_open == 0) Finish(ReplyCheckResult.Combine(_results));
            }

            private void Finish(ReplyCheckResult result)
            {
                Finished = true;
                _cancel.Cancel(); // the requests a Yes made unnecessary
                try { _done(result); }
                catch (Exception e) { Log.Warning("[GuardianChecker] The check's callback failed: " + e); }
            }
        }
    }
}
