using System.Collections.Generic;
using Companion.AI.Net;
using Companion.Core.Net;

namespace Companion.AI
{
    /// <summary>
    /// The ai package's whole configuration, engine-free: the language model, speech, the development plain-HTTP hosts,
    /// the model names the settings panel offers before the server's list is known, and where reports go. The Unity
    /// layer's config asset builds one around its own <see cref="LlmSettings"/> and <see cref="SpeechSettings"/> objects,
    /// so a change to either shows here at once. Ported from companion-agent-unity's <c>CompanionConfig</c> (f49ab18),
    /// without the vision server, which is the perception package's.
    /// </summary>
    public sealed class AiConfiguration
    {
        public AiConfiguration(LlmSettings llm, SpeechSettings speech)
        {
            Llm = llm;
            Speech = speech;
        }

        public LlmSettings Llm { get; }
        public SpeechSettings Speech { get; }

        /// <summary>LAN hosts that may use plain http:// in development builds; release builds ignore it.</summary>
        public List<string> DevCleartextHosts { get; set; } = new List<string>();

        /// <summary>The model names the panel cycles through until the server's own list is read.</summary>
        public List<string> LlmModelChoices { get; set; } = new List<string> { "llava:7b" };

        /// <summary>A mailto: address (the default) or an https:// endpoint that takes a JSON POST.</summary>
        public string ReplyReportDestination { get; set; } = ReplyReporting.DefaultDestination;

        /// <summary>Open the settings panel at start-up while the LLM or speech server is not usable.</summary>
        public bool OpenSettingsWhenUnconfigured { get; set; } = true;

        public string ResolveReplyReportDestination() => ReplyReporting.ResolveDestination(ReplyReportDestination);

        /// <summary>Applies the transport policy for the build type; returns the rejected (non-LAN) entries.</summary>
        public List<string> ApplyTransportPolicy(bool isDevelopmentBuild)
        {
            if (!isDevelopmentBuild)
            {
                CleartextPolicy.ClearDevAllowlist();
                return new List<string>();
            }
            return CleartextPolicy.SetDevAllowlist(DevCleartextHosts);
        }

        /// <summary>True while the LLM or the speech-to-text endpoint is unusable (unset or blocked by policy).</summary>
        public bool NeedsSetup(bool isDevelopmentBuild, IEnumerable<string> devAllowlist)
        {
            if (Llm == null || Speech == null) return true;
            return !Llm.ResolveEndpoint(isDevelopmentBuild, devAllowlist).IsUsable
                   || !Speech.ResolveSttEndpoint(isDevelopmentBuild, devAllowlist).IsUsable;
        }

        /// <summary>One line per backend for the start-up log (endpoints only; never keys or tokens).</summary>
        public List<string> DescribeEndpoints(bool isDevelopmentBuild, IEnumerable<string> devAllowlist)
        {
            var lines = new List<string>
            {
                "LLM: " + (Llm != null ? Llm.ResolveEndpoint(isDevelopmentBuild, devAllowlist).ToString() : "no LLM settings") +
                (Llm != null ? ", model " + Llm.Model + ", reply check " + Llm.SafetyModel + ", num_ctx " + Llm.ContextLength : string.Empty),
            };
            if (Speech != null)
            {
                lines.Add("Speech-to-text (" + Speech.EffectiveProvider + "): " + Speech.ResolveSttEndpoint(isDevelopmentBuild, devAllowlist));
                lines.Add("Text-to-speech (" + Speech.EffectiveProvider + "): " + Speech.ResolveTtsEndpoint(isDevelopmentBuild, devAllowlist));
            }
            else
            {
                lines.Add("Speech: no speech settings");
            }
            return lines;
        }
    }
}
