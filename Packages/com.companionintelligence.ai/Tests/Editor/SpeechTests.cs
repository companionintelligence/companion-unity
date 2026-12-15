using System;
using System.Linq;
using System.Text;
using Companion.AI.Json;
using Companion.AI.Net;
using Companion.Core.Net;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>Where speech goes (self-hosted by default, cloud only after the opt-in) and which credential goes with it.</summary>
    public class SpeechSettingsTests
    {
        private static readonly string[] NoHosts = new string[0];
        private static readonly string[] Lan = { "192.168.1.20" };
        private Sandbox _sandbox;
        private SpeechSettings _speech;

        [SetUp]
        public void SetUp()
        {
            _sandbox = new Sandbox();
            _speech = new SpeechSettings();
        }

        [TearDown] public void TearDown() => _sandbox.Dispose();

        [Test]
        public void TheDefault_IsSelfHosted_AndNeverACloudProvider()
        {
            Assert.AreEqual(SpeechProvider.SelfHosted, _speech.provider);
            Assert.IsFalse(_speech.cloudOptIn);
            Assert.AreEqual(EndpointStatus.NotConfigured, _speech.ResolveSttEndpoint(false, NoHosts).Status);
            Assert.AreEqual(EndpointStatus.NotConfigured, _speech.ResolveTtsEndpoint(false, NoHosts).Status);
            Assert.IsNull(_speech.UsableUrl(true, out string problem));
            StringAssert.Contains("Companion.Url.Speech", problem);
            Assert.IsFalse(_speech.RequiresApiKey);
            Assert.AreEqual("wav", _speech.ttsFormat, "WAV decodes in the app, with no temporary file");
        }

        [Test]
        public void SelfHosted_AppendsTheOpenAiCompatiblePaths()
        {
            _speech.selfHostedBaseUrl = "https://speech.example.ts.net:18000";
            Assert.AreEqual("https://speech.example.ts.net:18000/v1/audio/transcriptions", _speech.ResolveSttEndpoint(false, NoHosts).Url.ToString());
            Assert.AreEqual("https://speech.example.ts.net:18000/v1/audio/speech", _speech.ResolveTtsEndpoint(false, NoHosts).Url.ToString());

            _speech.selfHostedBaseUrl = "https://hub.example.lan/api";
            Assert.AreEqual("https://hub.example.lan/api/v1/audio/transcriptions", _speech.ResolveSttEndpoint(false, NoHosts).Url.ToString());
        }

        [Test]
        public void TheCloud_NeedsTheExplicitOptIn()
        {
            _speech.provider = SpeechProvider.Cloud;
            Assert.AreEqual(EndpointStatus.CloudNotOptedIn, _speech.ResolveSttEndpoint(false, NoHosts).Status);
            Assert.IsFalse(_speech.RequiresApiKey);

            _speech.cloudOptIn = true;
            var check = _speech.ResolveSttEndpoint(false, NoHosts);
            Assert.IsTrue(check.IsUsable);
            Assert.AreEqual("api.openai.com", check.Url.Host);
            Assert.IsTrue(_speech.RequiresApiKey);
        }

        [Test]
        public void LanHttp_OnlyInDevelopmentBuildsForAllowListedHosts()
        {
            _speech.selfHostedBaseUrl = "http://192.168.1.20:8000";
            Assert.AreEqual(EndpointStatus.CleartextBlocked, _speech.ResolveSttEndpoint(false, Lan).Status);
            Assert.AreEqual(EndpointStatus.CleartextBlocked, _speech.ResolveTtsEndpoint(true, NoHosts).Status);
            Assert.AreEqual("http://192.168.1.20:8000/v1/audio/transcriptions", _speech.ResolveSttEndpoint(true, Lan).Url.ToString());
        }

        [Test]
        public void ASelfHostedUrlThatIsACloudProvider_StillNeedsTheOptIn()
        {
            _speech.selfHostedBaseUrl = "https://api.openai.com";
            Assert.AreEqual(EndpointStatus.CloudNotOptedIn, _speech.ResolveSttEndpoint(false, NoHosts).Status);
        }

        [Test]
        public void TheProviderAndTheOptIn_ComeFromPlayerPrefs_UnderTheNewAndTheOldKeys()
        {
            _sandbox.Store.SetString("XRScan.SpeechProvider", "cloud");
            _sandbox.Store.SetString("XRScan.SpeechCloudOptIn", "true");
            Assert.AreEqual(SpeechProvider.Cloud, _speech.EffectiveProvider);
            Assert.IsTrue(_speech.EffectiveCloudOptIn);

            _sandbox.Store.SetString("Companion.AI.SpeechProvider", "selfhosted");
            _sandbox.Store.SetString("Companion.AI.SpeechCloudOptIn", "off");
            Assert.AreEqual(SpeechProvider.SelfHosted, _speech.EffectiveProvider);
            Assert.IsFalse(_speech.EffectiveCloudOptIn);
        }

        [Test]
        public void Credentials_AreOnlySentToTheirOwnProvider()
        {
            _sandbox.Store.SetString("Companion.AI.SpeechCloudApiKey", "placeholder-cloud-key");
            _sandbox.Store.SetString("Companion.AI.SpeechToken", "placeholder-hub-token");
            Assert.AreEqual("placeholder-hub-token", _speech.ResolveApiKey());
            _speech.provider = SpeechProvider.Cloud;
            Assert.AreEqual("placeholder-cloud-key", _speech.ResolveApiKey());
        }

        [Test]
        public void AnUnusableEndpoint_IsWarnedAboutOnce()
        {
            _speech.UsableUrl(true, out _);
            _speech.UsableUrl(true, out _);
            Assert.AreEqual(1, _sandbox.Warnings.Count);
        }
    }

    /// <summary>The speech requests on the wire: multipart audio in, JSON text out.</summary>
    public class SpeechClientTests
    {
        private const string Server = "https://speech.example.lan:18000";
        private Sandbox _sandbox;
        private SpeechSettings _speech;
        private FakeTransport _transport;
        private SpeechClient _client;

        [SetUp]
        public void SetUp()
        {
            _sandbox = new Sandbox();
            _speech = new SpeechSettings { selfHostedBaseUrl = Server };
            _transport = new FakeTransport();
            _client = new SpeechClient(_speech, _transport);
        }

        [TearDown] public void TearDown() => _sandbox.Dispose();

        private static byte[] Wav() => WavCodec.Encode(new float[1600], 1, 16000);

        [Test]
        public void Transcription_PostsTheWavAsMultipart_WithTheModel()
        {
            TranscriptionResult result = null;
            _client.Transcribe(Wav(), r => result = r);

            var request = _transport.Calls.Single().Request;
            Assert.AreEqual("POST", request.Method);
            Assert.AreEqual(Server + "/v1/audio/transcriptions", request.Url);
            StringAssert.StartsWith("multipart/form-data; boundary=", request.ContentType());
            string body = Encoding.ASCII.GetString(request.Body);
            StringAssert.Contains("name=\"file\"; filename=\"audio.wav\"\r\nContent-Type: audio/wav", body);
            StringAssert.Contains("name=\"model\"\r\n\r\nwhisper-1\r\n", body);
            StringAssert.Contains("RIFF", body);
            Assert.IsNull(request.Header("Authorization"), "no token unless the server needs one");

            _transport.Respond(_transport.Calls[0], 200, "{\"text\":\" What is on the table? \"}");
            Assert.IsTrue(result.IsSuccess);
            Assert.AreEqual("What is on the table?", result.Text);
        }

        [Test]
        public void ATokenIsSent_OnlyWhenTheServerNeedsOne()
        {
            _speech.selfHostedRequiresToken = true;
            TranscriptionResult result = null;
            _client.Transcribe(Wav(), r => result = r);
            CollectionAssert.IsEmpty(_transport.Calls, "no audio leaves without the token the server needs");
            StringAssert.Contains("token", result.Error);

            _sandbox.Store.SetString("Companion.AI.SpeechToken", "hub-token");
            _client.Transcribe(Wav(), r => result = r);
            Assert.AreEqual("Bearer hub-token", _transport.Calls.Single().Request.Header("Authorization"));
        }

        [TestCase(200L, "{\"text\":\"   \"}", "nothing was heard")]
        [TestCase(200L, "{\"error\":\"x\"}", "could not be read")]
        [TestCase(500L, "", "HTTP 500")]
        [TestCase(0L, "", "Cannot connect")]
        public void FailedTranscriptions_SayWhy(long status, string body, string reason)
        {
            TranscriptionResult result = null;
            _client.Transcribe(Wav(), r => result = r);
            _transport.Respond(_transport.Calls[0], status, body, status == 0 ? "Cannot connect to destination host" : status >= 400 ? "HTTP/1.1 500" : null);
            Assert.IsFalse(result.IsSuccess);
            StringAssert.Contains(reason, result.Error);
        }

        [Test]
        public void NothingIsSent_WithoutAServer_OrWithoutAudio()
        {
            TranscriptionResult result = null;
            _client.Transcribe(new byte[10], r => result = r);
            StringAssert.Contains("nothing was recorded", result.Error);

            _speech.selfHostedBaseUrl = "";
            _client.Transcribe(Wav(), r => result = r);
            StringAssert.Contains("unavailable", result.Error);
            Assert.IsFalse(_client.CanTranscribe(out string problem));
            Assert.IsNotEmpty(problem);
            CollectionAssert.IsEmpty(_transport.Calls);
        }

        [Test]
        public void Speech_PostsJson_AndReturnsTheAudio()
        {
            SynthesisResult result = null;
            _client.Synthesize("A cup.", r => result = r);

            var request = _transport.Calls.Single().Request;
            Assert.AreEqual(Server + "/v1/audio/speech", request.Url);
            Assert.AreEqual("application/json", request.ContentType());
            var body = JsonNode.Parse(request.BodyText());
            Assert.AreEqual("tts-1", body["model"].AsString);
            Assert.AreEqual("A cup.", body["input"].AsString);
            Assert.AreEqual("alloy", body["voice"].AsString);
            Assert.AreEqual("wav", body["response_format"].AsString);
            Assert.AreEqual(1.0, body["speed"].AsNumber);

            var wav = WavCodec.Encode(new[] { 0.5f, -0.5f }, 1, 24000);
            _transport.Complete(_transport.Calls[0], new HttpReply { Status = 200, Body = wav });
            Assert.IsTrue(result.IsSuccess);
            Assert.AreEqual("wav", result.Format);
            CollectionAssert.AreEqual(wav, result.Audio);
        }

        [Test]
        public void TimedSpeech_UsesHubContractAndSamplesTheAudioClock()
        {
            _speech.ttsPath = "/api/tts/timed";
            _speech.ttsVoice = "bf_emma";
            _speech.selfHostedRequiresToken = true;
            _sandbox.Store.SetString("Companion.AI.SpeechToken", "hub-token");
            SynthesisResult result = null;
            _client.Synthesize("A cup.", r => result = r);
            var call = _transport.Calls.Single();
            Assert.AreEqual(Server + "/api/tts/timed", call.Request.Url);
            Assert.AreEqual("Bearer hub-token", call.Request.Header("Authorization"));
            var body = JsonNode.Parse(call.Request.BodyText());
            Assert.AreEqual("A cup.", body["text"].AsString);
            Assert.AreEqual("bf_emma", body["voice"].AsString);
            Assert.AreEqual("wav", body["format"].AsString);

            var wav = Wav();
            _transport.Respond(call, 200, "{\"audio\":\"" + Convert.ToBase64String(wav) +
                "\",\"contentType\":\"audio/wav\",\"timings\":{\"visemes\":[\"sil\",\"PP\",\"KK\",\"sil\"]," +
                "\"vtimes\":[0,20,40,80],\"vdurations\":[20,20,40,20]}}");
            Assert.IsTrue(result.IsSuccess);
            CollectionAssert.AreEqual(wav, result.Audio);
            Assert.AreEqual(4, result.Timings.Count);
            var weights = new float[Visemes.Oculus.Count];
            result.Timings.Sample(400.0 / 16000, weights);
            Assert.AreEqual(1f, weights[1]);
            result.Timings.Sample(1120.0 / 16000, weights);
            Assert.AreEqual(1f, weights[5]);
            Assert.AreEqual(0f, weights[1]);
            result.Timings.Sample(1600.0 / 16000, weights);
            Assert.IsTrue(weights.All(w => w == 0f));
        }

        [TestCase("{}")]
        [TestCase("{\"visemes\":[\"PP\"],\"vtimes\":[],\"vdurations\":[20]}")]
        [TestCase("{\"visemes\":[\"xx\"],\"vtimes\":[0],\"vdurations\":[20]}")]
        [TestCase("{\"visemes\":[\"PP\"],\"vtimes\":[0],\"vdurations\":[-1]}")]
        [TestCase("{\"visemes\":[\"PP\",\"I\"],\"vtimes\":[10,0],\"vdurations\":[10,20]}")]
        public void InvalidTimings_KeepTheWavForAcousticFallback(string timings)
        {
            var wav = Wav();
            var result = SynthesisResult.FromTimedJson("{\"audio\":\"" + Convert.ToBase64String(wav) +
                "\",\"timings\":" + timings + "}");
            Assert.IsTrue(result.IsSuccess);
            CollectionAssert.AreEqual(wav, result.Audio);
            Assert.IsNull(result.Timings);
        }

        [TestCase("invalid")]
        [TestCase("{\"audio\":\"!\"}")]
        [TestCase("{}")]
        public void InvalidTimedAudio_FailsWithoutPlaying(string response)
        {
            Assert.IsFalse(SynthesisResult.FromTimedJson(response).IsSuccess);
        }

        [Test]
        public void Mp3_IsStillAvailable()
        {
            _speech.ttsFormat = "MP3";
            Assert.AreEqual("mp3", JsonNode.Parse(SpeechClient.BuildSpeechJson(_speech, "x"))["response_format"].AsString);
        }

        [Test]
        public void CloudSpeech_GoesOnlyToTheCloudEndpoint_WithTheCloudKey()
        {
            _speech.provider = SpeechProvider.Cloud;
            SynthesisResult result = null;
            _client.Synthesize("Hello.", r => result = r);
            CollectionAssert.IsEmpty(_transport.Calls, "no opt-in, no request");
            StringAssert.Contains("not opted in", result.Error);

            _speech.cloudOptIn = true;
            _client.Synthesize("Hello.", r => result = r);
            CollectionAssert.IsEmpty(_transport.Calls, "no key, no request");

            _sandbox.Store.SetString("Companion.AI.SpeechCloudApiKey", "cloud-key");
            _sandbox.Store.SetString("Companion.AI.SpeechToken", "hub-token");
            _client.Synthesize("Hello.", r => result = r);
            var request = _transport.Calls.Single().Request;
            Assert.AreEqual("https://api.openai.com/v1/audio/speech", request.Url);
            Assert.AreEqual("Bearer cloud-key", request.Header("Authorization"));
        }

        [Test]
        public void EmptySpeechOrAFailedServer_GiveNoAudio()
        {
            SynthesisResult result = null;
            _client.Synthesize("  ", r => result = r);
            Assert.IsFalse(result.IsSuccess);

            _client.Synthesize("Hi.", r => result = r);
            _transport.Respond(_transport.Calls[0], 200, "");
            StringAssert.Contains("no audio", result.Error);

            _client.Synthesize("Hi.", r => result = r);
            _transport.Respond(_transport.Calls[1], 503, "busy", "HTTP/1.1 503");
            StringAssert.Contains("HTTP 503", result.Error);
        }
    }

    /// <summary>WAV for the microphone's recording and for the spoken reply.</summary>
    public class WavCodecTests
    {
        [Test]
        public void Encode_WritesA16BitPcmHeader()
        {
            byte[] wav = WavCodec.Encode(new[] { 0f, 1f, -1f, 2f }, 1, 16000);
            Assert.AreEqual(44 + 8, wav.Length);
            Assert.AreEqual("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
            Assert.AreEqual(36 + 8, BitConverter.ToInt32(wav, 4));
            Assert.AreEqual("WAVEfmt ", Encoding.ASCII.GetString(wav, 8, 8));
            Assert.AreEqual(1, BitConverter.ToInt16(wav, 20), "PCM");
            Assert.AreEqual(1, BitConverter.ToInt16(wav, 22));
            Assert.AreEqual(16000, BitConverter.ToInt32(wav, 24));
            Assert.AreEqual(32000, BitConverter.ToInt32(wav, 28));
            Assert.AreEqual(16, BitConverter.ToInt16(wav, 34));
            Assert.AreEqual("data", Encoding.ASCII.GetString(wav, 36, 4));
            Assert.AreEqual(32767, BitConverter.ToInt16(wav, 46));
            Assert.AreEqual(-32767, BitConverter.ToInt16(wav, 48));
            Assert.AreEqual(32767, BitConverter.ToInt16(wav, 50), "clamped to 1");
        }

        [Test]
        public void ARoundTrip_KeepsTheSamples()
        {
            var samples = Enumerable.Range(0, 480).Select(i => (float)Math.Sin(i / 10.0) * 0.8f).ToArray();
            var audio = WavCodec.Decode(WavCodec.Encode(samples, 2, 24000), out string error);
            Assert.IsNull(error);
            Assert.AreEqual(2, audio.Channels);
            Assert.AreEqual(24000, audio.SampleRate);
            Assert.AreEqual(240, audio.Frames);
            for (int i = 0; i < samples.Length; i++) Assert.AreEqual(samples[i], audio.Samples[i], 1.0 / 16000);
            Assert.AreEqual(0.01, audio.DurationSeconds, 1e-9);
        }

        [Test]
        public void Decode_SkipsOtherChunks_AndAcceptsAStreamingSize()
        {
            byte[] wav = WavCodec.Encode(new[] { 0.25f, -0.25f }, 1, 24000);
            // Insert a LIST chunk (odd length, padded) between fmt and data, and mark data's size as streaming.
            var list = new byte[] { (byte)'L', (byte)'I', (byte)'S', (byte)'T', 3, 0, 0, 0, 1, 2, 3, 0 };
            var bytes = wav.Take(36).Concat(list).Concat(wav.Skip(36)).ToArray();
            BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(bytes, 36 + list.Length + 4);

            var audio = WavCodec.Decode(bytes, out string error);
            Assert.IsNull(error);
            Assert.AreEqual(2, audio.Samples.Length);
            Assert.AreEqual(0.25f, audio.Samples[0], 1e-3);
        }

        [Test]
        public void Decode_ReadsFloat32()
        {
            var bytes = WavCodec.Encode(new float[2], 1, 8000);
            BitConverter.GetBytes((short)3).CopyTo(bytes, 20);       // IEEE float
            BitConverter.GetBytes((short)32).CopyTo(bytes, 34);      // bits
            var data = BitConverter.GetBytes(0.5f);                  // one 4-byte sample in the 4 data bytes
            data.CopyTo(bytes, 44);
            var audio = WavCodec.Decode(bytes, out string error);
            Assert.IsNull(error);
            Assert.AreEqual(1, audio.Samples.Length);
            Assert.AreEqual(0.5f, audio.Samples[0]);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("ID3 this is an mp3")]
        [TestCase("RIFF....WAVE")]
        public void Decode_RefusesWhatIsNotAWav(string text)
        {
            byte[] bytes = text == null ? null : Encoding.ASCII.GetBytes(text);
            Assert.IsNull(WavCodec.Decode(bytes, out string error));
            Assert.IsNotEmpty(error);
        }
    }
}
