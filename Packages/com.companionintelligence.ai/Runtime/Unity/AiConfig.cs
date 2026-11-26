using System.Collections.Generic;
using Companion.AI.Net;
using Companion.Core.Net;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// The ai package's configuration for one app: its LLM and voice assets, the development plain-HTTP hosts, the model
    /// names the settings panel offers before it has read the server's list, and where reports go
    /// (<see cref="AiConfiguration"/>).
    /// </summary>
    [CreateAssetMenu(fileName = "AiConfig", menuName = "Companion/AI/AI Config")]
    public sealed class AiConfig : ScriptableObject
    {
        public LlmConfig llm;
        public VoiceConfig voice;

        [Tooltip("LAN hosts (IP or local name) that may use plain http:// in development builds. Release builds ignore it " +
                 "and allow https only. Entries that are not on the local network are rejected.")]
        public List<string> devCleartextHosts = new List<string>();

        [Tooltip("Model names the settings panel cycles through until it has read the server's own list (/api/tags).")]
        public List<string> llmModelChoices = new List<string> { "llava:7b" };

        [Tooltip("Open the settings panel at start-up while the LLM or speech server is not usable.")]
        public bool openSettingsWhenUnconfigured = true;

        [Tooltip("Where Report sends a reply: a mailto: address (the default, the published support address) or an https:// " +
                 "endpoint that takes a JSON POST. COMPANION_REPORT_DESTINATION overrides it in the Editor and on desktop.")]
        public string replyReportDestination = ReplyReporting.DefaultDestination;

        private AiConfiguration _configuration;

        /// <summary>
        /// The engine-free view of this asset. It wraps the assets' own settings objects, so an edit to them shows at once;
        /// the lists are read again on every call.
        /// </summary>
        public AiConfiguration Configuration
        {
            get
            {
                var llmSettings = llm != null ? llm.settings : null;
                var speechSettings = voice != null ? voice.settings : null;
                if (_configuration == null || _configuration.Llm != llmSettings || _configuration.Speech != speechSettings)
                    _configuration = new AiConfiguration(llmSettings, speechSettings);
                _configuration.DevCleartextHosts = devCleartextHosts ?? new List<string>();
                _configuration.LlmModelChoices = llmModelChoices ?? new List<string>();
                _configuration.OpenSettingsWhenUnconfigured = openSettingsWhenUnconfigured;
                _configuration.ReplyReportDestination = replyReportDestination;
                return _configuration;
            }
        }

        /// <summary>Applies the development allowlist (development builds) or clears it (release); logs rejected hosts.</summary>
        public void ApplyTransportPolicy()
        {
            var rejected = Configuration.ApplyTransportPolicy(CleartextPolicy.IsDevelopmentBuild);
            if (rejected.Count > 0)
                Debug.LogWarning("[AiConfig] Ignored plain-HTTP hosts that are not on the local network: " + string.Join(", ", rejected), this);
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CleartextPolicy.Sanitize(devCleartextHosts, out var rejected);
            if (rejected.Count > 0)
                Debug.LogWarning("[AiConfig] Ignoring plain-HTTP hosts that are not on the local network: " + string.Join(", ", rejected), this);
        }
#endif
    }
}
