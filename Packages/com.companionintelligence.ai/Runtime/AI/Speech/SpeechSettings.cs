using System;
using System.Collections.Generic;
using Companion.Core;
using Companion.AI.Net;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.AI
{
    /// <summary>Where speech audio (speech-to-text) and reply text (text-to-speech) are processed.</summary>
    public enum SpeechProvider
    {
        /// <summary>Default: infrastructure you run (the Companion speech service or any OpenAI-compatible server).</summary>
        SelfHosted = 0,

        /// <summary>A third-party cloud provider. Requires the explicit opt-in.</summary>
        Cloud = 1
    }

    /// <summary>
    /// Endpoints and settings of server-backed speech.
    /// <para><b>Privacy by default:</b> speech goes to a <b>self-hosted</b> OpenAI-compatible server (Speaches,
    /// faster-whisper-server, Kokoro, Piper...) at <c>{base}/v1/audio/transcriptions</c> and <c>{base}/v1/audio/speech</c>.
    /// A third-party cloud provider is used only when <see cref="provider"/> is Cloud <b>and</b> the explicit
    /// <see cref="cloudOptIn"/> is set (here or from the settings panel). A "self-hosted" URL that points at a known cloud
    /// provider is treated as cloud, too.</para>
    /// <para>Resolution order for every value: PlayerPrefs, then the environment, then this object. Transport follows
    /// <see cref="CleartextPolicy"/>. Keys and tokens are never serialized. Ported from companion-agent-unity's
    /// <c>VoiceConfig</c> (f49ab18).</para>
    /// </summary>
    [Serializable]
    public sealed class SpeechSettings
    {
        public const string ServiceName = "speech";

        /// <summary>SelfHosted (default) keeps audio on infrastructure you run. Cloud works only with the opt-in below.</summary>
        public SpeechProvider provider = SpeechProvider.SelfHosted;

        /// <summary>Explicit opt-in to send audio and text to a third-party cloud speech provider. Off by default.</summary>
        public bool cloudOptIn = false;

        /// <summary>
        /// Base URL of the self-hosted OpenAI-compatible speech server. Include any API prefix the server uses; the paths
        /// below are appended.
        /// </summary>
        public string selfHostedBaseUrl = "";

        public string sttPath = "/v1/audio/transcriptions";
        public string ttsPath = "/v1/audio/speech";

        /// <summary>Send a bearer token (<see cref="AiKeys.SpeechToken"/>) to the self-hosted server.</summary>
        public bool selfHostedRequiresToken = false;

        /// <summary>Only used when the provider is Cloud and the cloud opt-in is on.</summary>
        public string cloudSttEndpoint = "https://api.openai.com/v1/audio/transcriptions";

        /// <summary>Only used when the provider is Cloud and the cloud opt-in is on.</summary>
        public string cloudTtsEndpoint = "https://api.openai.com/v1/audio/speech";

        /// <summary>OpenAI-compatible model and voice names. Speaches maps whisper-1, tts-1 and alloy to its own models.</summary>
        public string sttModel = "whisper-1";
        public string ttsModel = "tts-1";
        public string ttsVoice = "alloy";

        /// <summary>Selected TTS voice after the user's settings override.</summary>
        public string EffectiveTtsVoice => ConfigOverrides.GetOverride(AiKeys.SpeechVoice) ?? ttsVoice;

        /// <summary>Response audio format: wav (decoded in the app, no temporary file) or mp3.</summary>
        public string ttsFormat = "wav";

        /// <summary>Recording sample rate (Hz), the longest recording (s) and the request timeout (s).</summary>
        public int sampleRate = 16000;
        public int maxRecordingLength = 10;
        public float requestTimeoutSeconds = 30f;

        [NonSerialized] private string _lastWarning;

        /// <summary>Provider after the PlayerPrefs override ("selfhosted" or "cloud").</summary>
        public SpeechProvider EffectiveProvider
        {
            get
            {
                var value = ConfigOverrides.GetOverride(AiKeys.SpeechProvider);
                if (value == null) return provider;
                switch (value.Trim().ToLowerInvariant())
                {
                    case "cloud": return SpeechProvider.Cloud;
                    case "selfhosted": case "self-hosted": case "local": return SpeechProvider.SelfHosted;
                    default: return provider;
                }
            }
        }

        /// <summary>Cloud opt-in after the PlayerPrefs override.</summary>
        public bool EffectiveCloudOptIn => ConfigOverrides.GetBoolOverride(AiKeys.SpeechCloudOptIn) ?? cloudOptIn;

        /// <summary>True when the reply audio is WAV (anything but "mp3").</summary>
        public bool WantsWav => !string.Equals((ttsFormat ?? string.Empty).Trim(), "mp3", StringComparison.OrdinalIgnoreCase);

        public EndpointCheck ResolveSttEndpoint() => ResolveSttEndpoint(CleartextPolicy.IsDevelopmentBuild, CleartextPolicy.DevAllowlist);

        public EndpointCheck ResolveSttEndpoint(bool isDevelopmentBuild, IEnumerable<string> devAllowlist) =>
            Resolve(true, isDevelopmentBuild, devAllowlist);

        public EndpointCheck ResolveTtsEndpoint() => ResolveTtsEndpoint(CleartextPolicy.IsDevelopmentBuild, CleartextPolicy.DevAllowlist);

        public EndpointCheck ResolveTtsEndpoint(bool isDevelopmentBuild, IEnumerable<string> devAllowlist) =>
            Resolve(false, isDevelopmentBuild, devAllowlist);

        /// <summary>
        /// True when the active provider needs a key or token: an opted-in cloud provider, or a self-hosted server set to
        /// require a token. Cloud without the opt-in never gets a request at all, so it needs no key.
        /// </summary>
        public bool RequiresApiKey => EffectiveProvider == SpeechProvider.Cloud ? EffectiveCloudOptIn : selfHostedRequiresToken;

        /// <summary>
        /// The credential for the active provider only: the cloud API key is never sent to the self-hosted server, and the
        /// self-hosted token is never sent to a cloud provider.
        /// </summary>
        public string ResolveApiKey()
        {
            string value = EffectiveProvider == SpeechProvider.Cloud
                ? SecretSettings.GetOverride(AiKeys.SpeechCloudApiKey) ?? ConfigOverrides.GetEnvironment(AiKeys.SpeechCloudApiKey)
                : SecretSettings.GetOverride(AiKeys.SpeechToken) ?? ConfigOverrides.GetEnvironment(AiKeys.SpeechToken);
            return value ?? string.Empty;
        }

        /// <summary>The self-hosted base URL after overrides (may be empty).</summary>
        public string ResolveSelfHostedBaseUrl(out string source) => ConfigOverrides.Resolve(AiKeys.SpeechUrl, selfHostedBaseUrl, out source);

        /// <summary>The usable URL of one direction, or null with a warning logged once per distinct reason.</summary>
        public string UsableUrl(bool speechToText, out string problem)
        {
            var check = speechToText ? ResolveSttEndpoint() : ResolveTtsEndpoint();
            if (check.IsUsable)
            {
                _lastWarning = null;
                problem = null;
                return check.Url.ToString();
            }

            problem = check.Message;
            string warning = "[Speech] " + (speechToText ? "speech-to-text" : "text-to-speech") + " endpoint unavailable: " + check.Message;
            if (warning != _lastWarning)
            {
                _lastWarning = warning;
                CoreLog.Warning(warning);
            }
            return null;
        }

        private EndpointCheck Resolve(bool stt, bool isDevelopmentBuild, IEnumerable<string> devAllowlist)
        {
            bool optedIn = EffectiveCloudOptIn;

            if (EffectiveProvider == SpeechProvider.Cloud)
            {
                if (!optedIn)
                    return EndpointCheck.Fail(EndpointStatus.CloudNotOptedIn, "cloud",
                        "Cloud speech is selected but not opted in; audio stays on the device. Enable the cloud opt-in " +
                        "(settings panel) or switch back to the self-hosted speech server.");

                string cloudUrl = stt ? cloudSttEndpoint : cloudTtsEndpoint;
                return CleartextPolicy.Evaluate(cloudUrl, isDevelopmentBuild, devAllowlist, "cloud (opted in)");
            }

            string baseUrl = ResolveSelfHostedBaseUrl(out string source);
            var check = CleartextPolicy.Evaluate(baseUrl, isDevelopmentBuild, devAllowlist, source);
            if (check.Status == EndpointStatus.NotConfigured)
                return EndpointCheck.Fail(EndpointStatus.NotConfigured, source,
                    "No self-hosted speech server configured. Set it in the settings panel, PlayerPrefs '" +
                    AiKeys.SpeechUrl.PrefsKey + "', env " + AiKeys.SpeechUrl.EnvKey + " or the VoiceConfig asset.");
            if (!check.IsUsable) return check;

            if (CloudProviderHosts.IsKnownCloudHost(check.Url.Host) && !optedIn)
                return EndpointCheck.Fail(EndpointStatus.CloudNotOptedIn, source,
                    check.Url.Host + " is a third-party cloud provider, not a self-hosted server. Enable the cloud " +
                    "speech opt-in to use it.", check.Url);

            return check.WithPath(stt ? sttPath : ttsPath);
        }
    }
}
