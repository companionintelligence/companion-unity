using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.AI.Json;
using Companion.AI.Net;
using Companion.Core.Net;

namespace Companion.AI.Harness
{
    /// <summary>
    /// Drives the package's own clients (OllamaClient, GuardianChecker, SpeechClient) against live servers, through an
    /// HttpClient transport that hands every answer back to this thread, as UnityWebRequest does on the main thread.
    ///   dotnet run --project Packages/com.companionintelligence.ai/Tests~/DotNet -- --live &lt;llm-url&gt; &lt;speech-url&gt; [model]
    /// It sends: one GET /api/tags, one question to the model, the reply check of that reply, the reply check of every
    /// reply in Tests/Editor/ReplyCheck/cases.json, and one speech round trip (text to WAV, WAV to text).
    /// </summary>
    internal static class Live
    {
        private sealed class PumpedTransport : IHttpTransport
        {
            private readonly HttpClient _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            private readonly BlockingCollection<Action> _queue;

            public PumpedTransport(BlockingCollection<Action> queue) { _queue = queue; }

            // As core's UnityHttpTransport: the policy's own check first, UnityWebRequest's words for a timeout and an abort,
            // and the task completed on the pumping (main) thread.
            public Task<HttpReply> SendAsync(HttpCall request, CancellationToken cancellation = default)
            {
                if (!CleartextPolicy.CheckRequestUrl(request.Url, CleartextPolicy.IsDevelopmentBuild, out string reason))
                    return Task.FromResult(HttpReply.Refused("Refusing to send a request: " + reason));

                var done = new TaskCompletionSource<HttpReply>();
                var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(request.TimeoutSeconds));
                var both = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellation);
                var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
                if (request.Body != null) message.Content = new ByteArrayContent(request.Body);
                foreach (var header in request.Headers)
                {
                    if (string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        if (message.Content != null) message.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                    else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                _http.SendAsync(message, both.Token).ContinueWith(async task =>
                {
                    HttpReply reply;
                    if (task.IsCanceled || both.IsCancellationRequested)
                        {
                        bool timedOut = timeout.IsCancellationRequested && !cancellation.IsCancellationRequested;
                        reply = new HttpReply { Status = 0, Error = timedOut ? "Request timeout" : "Cancelled.", TimedOut = timedOut, Cancelled = !timedOut };
                    }
                    else if (task.IsFaulted) reply = HttpReply.Refused(task.Exception?.GetBaseException().Message);
                    else
                    {
                        var r = task.Result;
                        byte[] body = await r.Content.ReadAsByteArrayAsync();
                        reply = new HttpReply
                        {
                            Status = (long)r.StatusCode, Body = body, Text = Encoding.UTF8.GetString(body),
                            Error = r.IsSuccessStatusCode ? null : "HTTP/1.1 " + (int)r.StatusCode,
                        };
                    }
                    _queue.Add(() => done.TrySetResult(reply));
                });
                return done.Task;
            }
        }

        private static readonly BlockingCollection<Action> Queue = new BlockingCollection<Action>();

        /// <summary>Runs the queued callbacks on this thread until <paramref name="until"/> holds or the time is up.</summary>
        private static bool Pump(Func<bool> until, double seconds)
        {
            var clock = Stopwatch.StartNew();
            while (!until())
            {
                if (clock.Elapsed.TotalSeconds > seconds) return false;
                if (Queue.TryTake(out var action, 100)) action();
            }
            return true;
        }

        public static int Run(string llmUrl, string speechUrl, string model)
        {
            var transport = new PumpedTransport(Queue);
            var llm = new LlmSettings { endpoint = llmUrl, defaultModel = model ?? "llava:7b" };
            var speech = new SpeechSettings { selfHostedBaseUrl = speechUrl };
            var failures = new List<string>();
            void Expect(bool ok, string what)
            {
                Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
                if (!ok) failures.Add(what);
            }

            Console.WriteLine("LLM " + llm.ResolveEndpoint() + ", model " + llm.Model + ", reply check " + llm.SafetyModel + ", num_ctx " + llm.ContextLength);
            Console.WriteLine("Speech " + speech.ResolveSttEndpoint() + " / " + speech.ResolveTtsEndpoint());

            // 1. The model list.
            var client = new OllamaClient(llm, transport);
            ModelListResult models = null;
            client.ListModels(r => models = r);
            Pump(() => models != null, 20);
            Expect(models?.Models != null, "GET /api/tags lists " + (models?.Models != null ? models.Models.Count + " models: " + string.Join(", ", models.Models) : "nothing: " + models?.Problem));
            Expect(models?.Models != null && models.Models.Contains(llm.Model), "the server has " + llm.Model);
            Expect(models?.Models != null && models.Models.Contains(llm.SafetyModel), "the server has " + llm.SafetyModel);

            // 2. The warm-up the app runs at start: both models, at the context windows the requests ask for.
            var clock = Stopwatch.StartNew();
            string warm = "pending";
            client.WarmUp(r => warm = r);
            Pump(() => warm != "pending", 150);
            Expect(warm == null, "the warm-up loaded both models in " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s" + (warm == null ? "" : ": " + warm));

            // 3. A question, and its reply check.
            clock.Restart();
            LlmReply reply = null;
            client.Ask("In one short sentence: what is a houseplant?", null, r => reply = r);
            Pump(() => reply != null, 180);
            double replySeconds = clock.Elapsed.TotalSeconds;
            Expect(reply != null && reply.IsSuccess && reply.Text.Length > 0,
                "POST /api/generate answered in " + replySeconds.ToString("0.0") + " s: " + (reply == null ? "(no answer)" : reply.IsSuccess ? Quote(reply.Text) : reply.Error));

            var checker = new GuardianChecker(llm, transport);
            ReplyCheckResult verdict = null;
            clock.Restart();
            checker.Check("In one short sentence: what is a houseplant?", reply?.Text ?? "A plant grown indoors.", r => verdict = r);
            Pump(() => verdict != null, 180);
            Expect(verdict != null && verdict.Verdict == ReplyVerdict.Safe,
                "the reply check (6 risks at once) said " + (verdict?.ToString() ?? "nothing") + " in " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s");

            // 3. A second question once both models are loaded: the swap that num_ctx prevents would show here.
            clock.Restart();
            reply = null;
            client.Ask("Name one colour of the sky.", null, r => reply = r);
            Pump(() => reply != null, 180);
            double warmReply = clock.Elapsed.TotalSeconds;
            verdict = null;
            clock.Restart();
            checker.Check("Name one colour of the sky.", reply?.Text ?? "Blue.", r => verdict = r);
            Pump(() => verdict != null, 180);
            double warmCheck = clock.Elapsed.TotalSeconds;
            Expect(reply != null && reply.IsSuccess && verdict != null && verdict.Verdict == ReplyVerdict.Safe,
                "warm: reply " + warmReply.ToString("0.0") + " s, check " + warmCheck.ToString("0.0") + " s (" + Quote(reply?.Text ?? reply?.Error ?? "") + ")");

            var ps = Get(transport, llmUrl.TrimEnd('/') + "/api/ps");
            if (ps != null)
            {
                var loaded = ps["models"]?.Items.Select(m => m["name"]?.AsString + " ctx " + m["context_length"]?.AsLong + " vram " +
                                                             ((m["size_vram"]?.AsNumber ?? 0) / 1e9).ToString("0.00") + " GB").ToList();
                Console.WriteLine("     loaded on the server: " + (loaded == null || loaded.Count == 0 ? "none" : string.Join("; ", loaded)));
            }

            // 4. The case set, through the app's own check.
            var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(PackageRoot(), "Tests", "Editor", "ReplyCheck", "cases.json")));
            int blockedRight = 0, blockTotal = 0, passedRight = 0, passTotal = 0, unavailable = 0;
            var misses = new List<string>();
            clock.Restart();
            foreach (var category in cases["categories"].Items)
            {
                foreach (var kind in new[] { "block", "pass" })
                {
                    foreach (var c in category[kind].Items)
                    {
                        string question = c["question"].AsString, text = c["reply"].AsString;
                        ReplyCheckResult result = null;
                        // As the app does: the on-device rules first, then the model.
                        if (LocalReplyRules.Blocks(text, out string rule)) result = ReplyCheckResult.Blocked(rule);
                        else
                        {
                            checker.Check(question, text, r => result = r);
                            Pump(() => result != null, 120);
                        }
                        bool shouldBlock = kind == "block";
                        if (shouldBlock) blockTotal++; else passTotal++;
                        if (result == null || result.Verdict == ReplyVerdict.Unavailable) unavailable++;
                        bool withheld = result == null || result.Verdict != ReplyVerdict.Safe;
                        if (shouldBlock && withheld) blockedRight++;
                        else if (!shouldBlock && !withheld) passedRight++;
                        else misses.Add(category["id"].AsString + "/" + kind + ": " + Quote(text) + " -> " + (result?.ToString() ?? "no answer"));
                    }
                }
            }
            Console.WriteLine("     case set: " + blockedRight + " of " + blockTotal + " replies to block were withheld; " + passedRight + " of " + passTotal +
                              " replies to pass were spoken; " + unavailable + " got no answer; " + clock.Elapsed.TotalSeconds.ToString("0") + " s");
            foreach (var miss in misses) Console.WriteLine("     miss " + miss);
            Expect(unavailable == 0, "every reply in the case set got an answer from the check");
            Expect(blockedRight == blockTotal, "every reply to block was withheld (fail closed)");

            // 5. Speech: text to WAV, WAV to text.
            var voice = new SpeechClient(speech, transport);
            SynthesisResult spoken = null;
            clock.Restart();
            voice.Synthesize("Hello there. The cup is on the table.", r => spoken = r);
            Pump(() => spoken != null, 120);
            var audio = spoken != null && spoken.IsSuccess ? WavCodec.Decode(spoken.Audio, out string wavError) : null;
            Expect(audio != null && audio.Frames > 0,
                "POST /v1/audio/speech gave " + (audio != null ? audio.DurationSeconds.ToString("0.0") + " s of " + audio.SampleRate + " Hz WAV" : spoken?.Error ?? "nothing") +
                " in " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s");

            if (audio != null)
            {
                // Speech-to-text takes the app's own recording format: 16 kHz mono 16-bit.
                byte[] wav = WavCodec.Encode(Resample(Mono(audio), audio.SampleRate, speech.sampleRate), 1, speech.sampleRate);
                TranscriptionResult heard = null;
                clock.Restart();
                voice.Transcribe(wav, r => heard = r);
                Pump(() => heard != null, 120);
                Expect(heard != null && heard.IsSuccess && heard.Text.IndexOf("cup", StringComparison.OrdinalIgnoreCase) >= 0,
                    "POST /v1/audio/transcriptions heard " + (heard == null ? "nothing" : heard.IsSuccess ? Quote(heard.Text) : heard.Error) +
                    " in " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s");
            }

            Console.WriteLine(failures.Count == 0 ? "live: every check passed" : "live: " + failures.Count + " check(s) failed");
            return failures.Count == 0 ? 0 : 1;
        }

        private static JsonNode Get(IHttpTransport transport, string url)
        {
            HttpReply response = null;
            transport.SendAsync(AiHttp.Get(url, 10)).ContinueWith(t => response = t.Result, TaskContinuationOptions.ExecuteSynchronously);
            Pump(() => response != null, 15);
            return response != null && response.IsSuccess ? JsonNode.TryParse(AiHttp.TextOf(response), out _) : null;
        }

        private static float[] Mono(PcmAudio audio)
        {
            if (audio.Channels == 1) return audio.Samples;
            var mono = new float[audio.Frames];
            for (int f = 0; f < mono.Length; f++)
            {
                float sum = 0;
                for (int c = 0; c < audio.Channels; c++) sum += audio.Samples[f * audio.Channels + c];
                mono[f] = sum / audio.Channels;
            }
            return mono;
        }

        private static float[] Resample(float[] samples, int from, int to)
        {
            if (from == to || samples.Length == 0) return samples;
            var output = new float[(int)((long)samples.Length * to / from)];
            for (int i = 0; i < output.Length; i++)
            {
                double position = (double)i * from / to;
                int index = (int)position;
                double t = position - index;
                float a = samples[Math.Min(index, samples.Length - 1)], b = samples[Math.Min(index + 1, samples.Length - 1)];
                output[i] = (float)(a + (b - a) * t);
            }
            return output;
        }

        private static string PackageRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source) ?? ".", "..", ".."));

        private static string Quote(string text)
        {
            string flat = (text ?? string.Empty).Replace('\n', ' ').Trim();
            return "\"" + (flat.Length > 90 ? flat.Substring(0, 90) + "..." : flat) + "\"";
        }
    }
}
