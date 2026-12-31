using System.Collections.Generic;
using Companion.Core.Settings;

namespace Companion.AI
{
    /// <summary>
    /// Every PlayerPrefs key and environment variable of the ai package, with the names companion-agent-unity used before
    /// the rename (<c>XRScan.*</c> and <c>XRSCAN_*</c>). The old names are still read, and the old PlayerPrefs keys are
    /// moved to the new ones at start-up (<see cref="SettingsMigration"/>, run by the Unity layer).
    /// <para>The LLM and speech addresses use the names of the core package's <c>ServiceEndpoints</c>
    /// (<c>Companion.Url.Llm</c>, <c>COMPANION_LLM_URL</c>; <c>Companion.Url.Speech</c>, <c>COMPANION_SPEECH_URL</c>), so an
    /// address set through either is the one both read.</para>
    /// </summary>
    public static class AiKeys
    {
        public static readonly SettingKey LlmEndpoint =
            new SettingKey("Companion.Url.Llm", "COMPANION_LLM_URL", "XRScan.LlmEndpoint", "XRSCAN_LLM_URL");

        /// <summary>Legacy host-only form, combined with the port and scheme of <see cref="LlmSettings"/>.</summary>
        public static readonly SettingKey LlmHost =
            new SettingKey("Companion.AI.LlmHost", "COMPANION_LLM_HOST", "XRScan.LlmHost", "XRSCAN_LLM_HOST");

        public static readonly SettingKey LlmModel =
            new SettingKey("Companion.AI.LlmModel", "COMPANION_LLM_MODEL", "XRScan.LlmModel", "XRSCAN_LLM_MODEL");

        /// <summary>Environment only: another reply-check model (Editor, desktop and CI runs).</summary>
        public static readonly SettingKey SafetyModel =
            new SettingKey(null, "COMPANION_SAFETY_MODEL", null, "XRSCAN_SAFETY_MODEL");

        public static readonly SettingKey SpeechUrl =
            new SettingKey("Companion.Url.Speech", "COMPANION_SPEECH_URL", "XRScan.SpeechBaseUrl", "XRSCAN_SPEECH_URL");

        /// <summary>"selfhosted" or "cloud".</summary>
        public static readonly SettingKey SpeechProvider =
            new SettingKey("Companion.AI.SpeechProvider", null, "XRScan.SpeechProvider");

        /// <summary>"true" or "false".</summary>
        public static readonly SettingKey SpeechCloudOptIn =
            new SettingKey("Companion.AI.SpeechCloudOptIn", null, "XRScan.SpeechCloudOptIn");

        /// <summary>The cloud speech provider's API key, sent only to that provider after the opt-in. See <see cref="Secrets"/>.</summary>
        public static readonly SettingKey SpeechCloudApiKey =
            new SettingKey("Companion.AI.SpeechCloudApiKey", "COMPANION_SPEECH_API_KEY", "XRScan.VoiceApiKey", "XRSCAN_VOICE_API_KEY");

        /// <summary>An optional bearer token for the self-hosted speech server. See <see cref="Secrets"/>.</summary>
        public static readonly SettingKey SpeechToken =
            new SettingKey("Companion.AI.SpeechToken", "COMPANION_SPEECH_TOKEN", "XRScan.SpeechToken", "XRSCAN_SPEECH_TOKEN");

        /// <summary>OpenAI-compatible TTS voice selected in Companion settings.</summary>
        public static readonly SettingKey SpeechVoice =
            new SettingKey("Companion.AI.SpeechVoice", null);

        /// <summary>Conversation and motion personality selected in Companion settings.</summary>
        public static readonly SettingKey Personality =
            new SettingKey("Companion.AI.Personality", null);

        /// <summary>Records that the user has seen and closed the first-run AI notice (<see cref="AiDisclosure"/>).</summary>
        public static readonly SettingKey AiNoticeAcknowledged =
            new SettingKey("Companion.AI.AiNoticeAcknowledged", null, "XRScan.AiNoticeAcknowledged");

        /// <summary>Environment only: where "report a reply" sends (<see cref="ReplyReporting"/>).</summary>
        public static readonly SettingKey ReportDestination =
            new SettingKey(null, "COMPANION_REPORT_DESTINATION", null, "XRSCAN_REPORT_DESTINATION");

        /// <summary>Every key, for the start-up migration.</summary>
        public static readonly IReadOnlyList<SettingKey> All = new[]
        {
            LlmEndpoint, LlmHost, LlmModel, SafetyModel, SpeechUrl, SpeechProvider, SpeechCloudOptIn, SpeechCloudApiKey,
            SpeechToken, SpeechVoice, Personality, AiNoticeAcknowledged, ReportDestination,
        };

        /// <summary>
        /// The secrets: read through the core package's <see cref="Companion.Core.Auth.SecretSettings"/>, which keeps them in the
        /// iOS Keychain or sealed by the Android Keystore, not in PlayerPrefs.
        /// </summary>
        public static readonly IReadOnlyList<SettingKey> Secrets = new[] { SpeechCloudApiKey, SpeechToken };

        /// <summary>The keys the settings panel writes, secrets included, so "Reset to defaults" forgets them all.</summary>
        public static readonly IReadOnlyList<SettingKey> PanelKeys = new[]
        {
            LlmEndpoint, LlmHost, LlmModel, SpeechUrl, SpeechProvider, SpeechCloudOptIn, SpeechCloudApiKey, SpeechToken,
            SpeechVoice, Personality,
        };
    }
}
