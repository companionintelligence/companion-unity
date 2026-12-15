using System;
using System.Threading;
using Companion.AI.Json;
using Companion.AI.Net;
using Companion.Core.Net;

namespace Companion.AI
{
    /// <summary>What speech-to-text heard, or why there is nothing.</summary>
    public sealed class TranscriptionResult
    {
        private TranscriptionResult(string text, string error) { Text = text ?? string.Empty; Error = error; }

        public string Text { get; }
        public string Error { get; }
        public bool IsSuccess => Error == null;

        public static TranscriptionResult Ok(string text) => new TranscriptionResult(text?.Trim(), null);
        public static TranscriptionResult Failed(string error) => new TranscriptionResult(null, string.IsNullOrWhiteSpace(error) ? "no transcription" : error.Trim());
    }

    /// <summary>The spoken reply: audio bytes in the requested format, or why there are none.</summary>
    public sealed class SynthesisResult
    {
        private SynthesisResult(byte[] audio, string format, string error, TimedVisemes timings = null)
        {
            Audio = audio; Format = format; Error = error; Timings = timings;
        }

        public TimedVisemes Timings { get; }

        public byte[] Audio { get; }

        /// <summary>"wav" or "mp3", as requested.</summary>
        public string Format { get; }

        public string Error { get; }
        public bool IsSuccess => Error == null;

        public static SynthesisResult Ok(byte[] audio, string format) => new SynthesisResult(audio, format, null);
        public static SynthesisResult FromTimedJson(string json)
        {
            var root = JsonNode.TryParse(json, out _);
            string encoded = root?["audio"]?.AsString;
            if (string.IsNullOrWhiteSpace(encoded)) return Failed("timed speech has no audio");
            try
            {
                var bytes = Convert.FromBase64String(encoded);
                return new SynthesisResult(bytes, "wav", null, TimedVisemes.Read(root["timings"]));
            }
            catch (FormatException) { return Failed("invalid timed speech audio"); }
        }

        public static SynthesisResult Failed(string error) => new SynthesisResult(null, null, string.IsNullOrWhiteSpace(error) ? "no audio" : error.Trim());
    }

    /// <summary>
    /// The OpenAI-style speech API over the HTTP seam: <c>POST /v1/audio/transcriptions</c> (multipart: the WAV as
    /// <c>file</c>, plus <c>model</c>) and <c>POST /v1/audio/speech</c> (JSON: model, input, voice, response_format,
    /// speed). It sends only to the endpoints <see cref="SpeechSettings"/> allows: nothing while the self-hosted server is
    /// unset, and nothing to a cloud provider without the opt-in. The credential goes only to the provider it belongs to.
    /// Ported from companion-agent-unity's <c>CloudWhisperStt</c> and <c>CloudTts</c> (f49ab18).
    /// </summary>
    public sealed class SpeechClient
    {
        private readonly SpeechSettings _settings;
        private readonly IHttpTransport _transport;

        public SpeechClient(SpeechSettings settings, IHttpTransport transport)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public SpeechSettings Settings => _settings;

        /// <summary>True when speech-to-text may send audio now.</summary>
        public bool CanTranscribe(out string problem) => _settings.UsableUrl(true, out problem) != null && HasKeyIfNeeded(out problem);

        /// <summary>
        /// Sends a WAV recording to <c>/v1/audio/transcriptions</c>. <paramref name="done"/> runs once, on the thread that
        /// completes the transport's task; a cancelled request reports that it was cancelled.
        /// </summary>
        public void Transcribe(byte[] wav, Action<TranscriptionResult> done, CancellationToken cancellation = default)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            if (wav == null || wav.Length <= 44)
            {
                done(TranscriptionResult.Failed("nothing was recorded"));
                return;
            }

            string url = _settings.UsableUrl(true, out string problem);
            if (url == null || !HasKeyIfNeeded(out problem))
            {
                done(TranscriptionResult.Failed("speech-to-text is unavailable: " + problem));
                return;
            }

            var form = new MultipartForm()
                .AddFile("file", "audio.wav", "audio/wav", wav)
                .AddField("model", _settings.sttModel)
                .AddField("response_format", "json");
            var call = AiHttp.Post(url, form.ToBytes(), form.ContentType, _settings.requestTimeoutSeconds)
                .WithBearer(_settings.ResolveApiKey());
            AiHttp.Send(_transport, call, cancellation, reply =>
                Deliver(done, cancellation.IsCancellationRequested ? TranscriptionResult.Failed("cancelled") : ReadTranscription(reply)));
        }

        /// <summary>
        /// Asks <c>/v1/audio/speech</c> to say <paramref name="text"/>. <paramref name="done"/> runs once, on the thread that
        /// completes the transport's task; a cancelled request reports that it was cancelled.
        /// </summary>
        public void Synthesize(string text, Action<SynthesisResult> done, CancellationToken cancellation = default)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            if (string.IsNullOrWhiteSpace(text))
            {
                done(SynthesisResult.Failed("nothing to say"));
                return;
            }

            string url = _settings.UsableUrl(false, out string problem);
            if (url == null || !HasKeyIfNeeded(out problem))
            {
                done(SynthesisResult.Failed("text-to-speech is unavailable: " + problem));
                return;
            }

            string format = _settings.WantsWav ? "wav" : "mp3";
            bool timed = _settings.EffectiveProvider == SpeechProvider.SelfHosted && _settings.ttsPath == "/api/tts/timed";
            string body = timed ? new JsonWriter().BeginObject()
                .Property("text", text)
                .Property("voice", _settings.EffectiveTtsVoice)
                .Property("format", "wav")
                .EndObject().ToString() : BuildSpeechJson(_settings, text);
            var call = AiHttp.PostJson(url, body, _settings.requestTimeoutSeconds)
                .WithBearer(_settings.ResolveApiKey());
            AiHttp.Send(_transport, call, cancellation, reply =>
            {
                if (cancellation.IsCancellationRequested) Deliver(done, SynthesisResult.Failed("cancelled"));
                else if (!reply.IsSuccess) Deliver(done, SynthesisResult.Failed("text-to-speech failed (" + AiHttp.Describe(reply) + ")"));
                else if (timed) Deliver(done, SynthesisResult.FromTimedJson(AiHttp.TextOf(reply)));
                else if (reply.Body == null || reply.Body.Length == 0) Deliver(done, SynthesisResult.Failed("the speech server sent no audio"));
                else Deliver(done, SynthesisResult.Ok(reply.Body, format));
            });
        }

        // A callback that throws must not vanish with its task: log it.
        private static void Deliver<T>(Action<T> done, T value)
        {
            try { done(value); }
            catch (Exception e) { Companion.Core.CoreLog.Warning("[SpeechClient] A callback failed: " + e); }
        }

        /// <summary>The <c>/v1/audio/speech</c> body.</summary>
        public static string BuildSpeechJson(SpeechSettings settings, string text) =>
            new JsonWriter().BeginObject()
                .Property("model", settings.ttsModel)
                .Property("input", text ?? string.Empty)
                .Property("voice", settings.EffectiveTtsVoice)
                .Property("response_format", settings.WantsWav ? "wav" : "mp3")
                .Property("speed", 1f)
                .EndObject().ToString();

        /// <summary>Reads a transcription answer: <c>{"text": ...}</c>.</summary>
        public static TranscriptionResult ReadTranscription(HttpReply response)
        {
            if (response == null) return TranscriptionResult.Failed("no answer");
            if (!response.IsSuccess) return TranscriptionResult.Failed("transcription failed (" + AiHttp.Describe(response) + ")");
            var root = JsonNode.TryParse(AiHttp.TextOf(response), out _);
            string text = root?["text"]?.AsString;
            if (text == null) return TranscriptionResult.Failed("the speech server's answer could not be read");
            if (string.IsNullOrWhiteSpace(text)) return TranscriptionResult.Failed("nothing was heard");
            return TranscriptionResult.Ok(text);
        }

        private bool HasKeyIfNeeded(out string problem)
        {
            if (_settings.RequiresApiKey && string.IsNullOrEmpty(_settings.ResolveApiKey()))
            {
                problem = _settings.EffectiveProvider == SpeechProvider.Cloud
                    ? "the cloud speech API key is not set"
                    : "the speech server's token is not set";
                return false;
            }
            problem = null;
            return true;
        }
    }
}
