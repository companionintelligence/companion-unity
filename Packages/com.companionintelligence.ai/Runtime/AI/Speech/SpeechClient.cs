using System;
using Companion.Json;
using Companion.Net;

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
        private SynthesisResult(byte[] audio, string format, string error) { Audio = audio; Format = format; Error = error; }

        public byte[] Audio { get; }

        /// <summary>"wav" or "mp3", as requested.</summary>
        public string Format { get; }

        public string Error { get; }
        public bool IsSuccess => Error == null;

        public static SynthesisResult Ok(byte[] audio, string format) => new SynthesisResult(audio, format, null);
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

        public IHttpCall Transcribe(byte[] wav, Action<TranscriptionResult> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            if (wav == null || wav.Length <= 44)
            {
                done(TranscriptionResult.Failed("nothing was recorded"));
                return CompletedCall.Instance;
            }

            string url = _settings.UsableUrl(true, out string problem);
            if (url == null || !HasKeyIfNeeded(out problem))
            {
                done(TranscriptionResult.Failed("speech-to-text is unavailable: " + problem));
                return CompletedCall.Instance;
            }

            var form = new MultipartForm()
                .AddFile("file", "audio.wav", "audio/wav", wav)
                .AddField("model", _settings.sttModel)
                .AddField("response_format", "json");
            var request = new HttpRequest("POST", url)
                .WithBody(form.ToBytes(), form.ContentType)
                .WithTimeout(_settings.requestTimeoutSeconds)
                .WithBearer(_settings.ResolveApiKey());

            return _transport.Send(request, response => done(ReadTranscription(response)));
        }

        public IHttpCall Synthesize(string text, Action<SynthesisResult> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            if (string.IsNullOrWhiteSpace(text))
            {
                done(SynthesisResult.Failed("nothing to say"));
                return CompletedCall.Instance;
            }

            string url = _settings.UsableUrl(false, out string problem);
            if (url == null || !HasKeyIfNeeded(out problem))
            {
                done(SynthesisResult.Failed("text-to-speech is unavailable: " + problem));
                return CompletedCall.Instance;
            }

            string format = _settings.WantsWav ? "wav" : "mp3";
            var request = HttpRequest.PostJson(url, BuildSpeechJson(_settings, text), _settings.requestTimeoutSeconds)
                .WithBearer(_settings.ResolveApiKey());

            return _transport.Send(request, response =>
            {
                if (!response.IsSuccess)
                {
                    done(SynthesisResult.Failed("text-to-speech failed (" + response.Describe() + ")"));
                    return;
                }
                if (response.Body.Length == 0)
                {
                    done(SynthesisResult.Failed("the speech server sent no audio"));
                    return;
                }
                done(SynthesisResult.Ok(response.Body, format));
            });
        }

        /// <summary>The <c>/v1/audio/speech</c> body.</summary>
        public static string BuildSpeechJson(SpeechSettings settings, string text) =>
            new JsonWriter().BeginObject()
                .Property("model", settings.ttsModel)
                .Property("input", text ?? string.Empty)
                .Property("voice", settings.ttsVoice)
                .Property("response_format", settings.WantsWav ? "wav" : "mp3")
                .Property("speed", 1f)
                .EndObject().ToString();

        /// <summary>Reads a transcription answer: <c>{"text": ...}</c>.</summary>
        public static TranscriptionResult ReadTranscription(HttpResponse response)
        {
            if (response == null) return TranscriptionResult.Failed("no answer");
            if (!response.IsSuccess) return TranscriptionResult.Failed("transcription failed (" + response.Describe() + ")");
            var root = JsonNode.TryParse(response.Text, out _);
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
