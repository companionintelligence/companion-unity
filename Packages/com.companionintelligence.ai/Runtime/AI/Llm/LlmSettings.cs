using System;
using System.Collections.Generic;
using Companion.AI.Net;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.AI
{
    /// <summary>
    /// Connection and generation settings of the language model (Ollama). The Unity layer's <c>LlmConfig</c> asset holds
    /// one; tests build one directly.
    /// <para>The endpoint is never hard-coded in the package. Resolution order: PlayerPrefs (the in-app settings panel),
    /// then the environment, then this object; at each level a full URL wins over the legacy host field.
    /// <b>https is the default scheme.</b> Plain http:// (a LAN Ollama on :11434) is accepted only in development builds
    /// for hosts on the development allowlist; see <see cref="CleartextPolicy"/>.</para>
    /// <para>Ported from companion-agent-unity's <c>LlmConfig</c> (f49ab18), with the context window
    /// (<see cref="contextLength"/>) the avatar-setup session added on 2026-11-25.</para>
    /// </summary>
    [Serializable]
    public sealed class LlmSettings
    {
        public const string ServiceName = "llm";

        /// <summary>
        /// The reply check's model: IBM Granite Guardian 3.0 2B (Apache-2.0), the smallest Granite Guardian in the Ollama
        /// library (https://ollama.com/library/granite3-guardian, tags 2b = latest, 2.7 GB, and 8b; model card
        /// https://huggingface.co/ibm-granite/granite-guardian-3.0-2b).
        /// </summary>
        public const string DefaultSafetyModel = "granite3-guardian:2b";

        public const float DefaultSafetyCheckTimeoutSeconds = 20f;

        public const string DefaultPersona =
            "You are a helpful spatial companion embodied in the user's room. Answer briefly about the room and the objects you can see.";

        /// <summary>
        /// The context window every Ollama request asks for (<c>options.num_ctx</c>), in tokens. Without it Ollama uses its
        /// server-wide OLLAMA_CONTEXT_LENGTH. Measured on a server where that was 32768, llava:7b alone took 8.06 GB of a
        /// 10 GB graphics card, so the language model and the reply check's model unloaded each other on every reply: 37 s
        /// for a first reply and 42 s for its check (2026-11-25). At 4096 they take 4.9 GB and 3.0 GB, both stay loaded,
        /// and a warm reply and its check take about a second.
        /// </summary>
        public const int DefaultContextLength = 4096;

        public const int MinContextLength = 512;
        public const int MaxContextLength = 131072;

        /// <summary>LLM endpoint URL, e.g. https://ollama.example.lan or https://hub.example.lan/ollama. A bare host defaults to https.</summary>
        public string endpoint = "";

        /// <summary>Legacy alternative to <see cref="endpoint"/>: a host name or IP, combined with the port and scheme below.</summary>
        public string host = "";

        public int port = 11434;

        /// <summary>Scheme for the host/port form. Keep it on (https) unless a development build talks to an allow-listed LAN host.</summary>
        public bool useHttps = true;

        /// <summary>Default model (a model on your own Ollama). The settings panel, PlayerPrefs or the environment override it.</summary>
        public string defaultModel = "llava:7b";

        /// <summary>
        /// The companion's persona. Every request sends the fixed <see cref="SafetyPrompt"/> first and this after it,
        /// together as the model's system message; emptying this never drops the safety prompt.
        /// </summary>
        public string systemPrompt = DefaultPersona;

        public int maxTokens = 300;
        public float temperature = 0.7f;
        public float requestTimeoutSeconds = 30f;

        /// <summary>
        /// The model that checks every reply before it is shown or spoken, on the same Ollama server as the language model
        /// (pull it there: ollama pull granite3-guardian:2b). A reply it flags, or that it cannot judge (missing model, error,
        /// timeout), is withheld. Blank means the default; no setting turns the check off.
        /// </summary>
        public string safetyModel = DefaultSafetyModel;

        /// <summary>Seconds the check of one reply may take (all its requests together) before the reply is withheld. Clamped to 1..120.</summary>
        public float safetyCheckTimeoutSeconds = DefaultSafetyCheckTimeoutSeconds;

        /// <summary>
        /// Tokens of context Ollama keeps for the language model, sent with every /api/generate request. 4096 holds the
        /// safety prompt (about 180 tokens), the persona, the scene context, the question, a camera image (up to about 2,900
        /// tokens for llava:7b) and the reply. A longer prompt is cut by the server. Clamped to 512..131072.
        /// </summary>
        public int contextLength = DefaultContextLength;

        /// <summary>Opt in to text chat with the last 1–4 approved exchanges, in memory for this conversation only.</summary>
        public int priorTurns;

        /// <summary>Tokens of context for the reply check (risk name, question and reply only). Clamped to 512..131072.</summary>
        public int safetyContextLength = DefaultContextLength;

        /// <summary>The effective model: PlayerPrefs, then the environment, then <see cref="defaultModel"/>. Read per request.</summary>
        public string Model => ConfigOverrides.Resolve(AiKeys.LlmModel, defaultModel, out _);

        /// <summary>The effective safety model: the environment, then this object, then <see cref="DefaultSafetyModel"/>.</summary>
        public string SafetyModel
        {
            get
            {
                string value = ConfigOverrides.Resolve(AiKeys.SafetyModel, safetyModel, out _);
                return string.IsNullOrWhiteSpace(value) ? DefaultSafetyModel : value.Trim();
            }
        }

        /// <summary>The effective timeout of one reply check, in seconds.</summary>
        public float SafetyCheckTimeoutSeconds => ReplySafety.ClampTimeout(safetyCheckTimeoutSeconds);

        /// <summary>The effective context window of the language model's requests, in tokens.</summary>
        public int ContextLength => ClampContextLength(contextLength);

        /// <summary>The effective context window of the reply check's requests, in tokens.</summary>
        public int SafetyContextLength => ClampContextLength(safetyContextLength);

        /// <summary>A context window Ollama accepts and a headset can hold.</summary>
        public static int ClampContextLength(int tokens) =>
            tokens < MinContextLength ? MinContextLength : tokens > MaxContextLength ? MaxContextLength : tokens;

        /// <summary>The system message: fixed safety rules, configured role, and selected conversation style.</summary>
        public string BuildSystemMessage()
        {
            string message = string.IsNullOrWhiteSpace(systemPrompt)
                ? SafetyPrompt.Text
                : SafetyPrompt.Text + "\n\n" + systemPrompt.Trim();
            return message + "\n\n## Conversation style\n" + CompanionPersonalityPreference.Instruction;
        }

        /// <summary>Effective endpoint under the current build type and allowlist.</summary>
        public EndpointCheck ResolveEndpoint() => ResolveEndpoint(CleartextPolicy.IsDevelopmentBuild, CleartextPolicy.DevAllowlist);

        /// <summary>Effective endpoint under an explicit build type and allowlist (testable).</summary>
        public EndpointCheck ResolveEndpoint(bool isDevelopmentBuild, IEnumerable<string> devAllowlist)
        {
            string raw = ResolveRaw(out string source);
            return CleartextPolicy.Evaluate(raw, isDevelopmentBuild, devAllowlist, source);
        }

        /// <summary>Host of the effective endpoint (for display); "(not configured)" when none parses.</summary>
        public string ResolveHost()
        {
            var check = ResolveEndpoint();
            return check.Url.IsValid ? check.Url.Host : "(not configured)";
        }

        private string ResolveRaw(out string source)
        {
            string value = ConfigOverrides.GetOverride(AiKeys.LlmEndpoint);
            if (value != null) { source = ConfigOverrides.SourcePlayerPrefs; return value; }
            value = ConfigOverrides.GetOverride(AiKeys.LlmHost);
            if (value != null) { source = ConfigOverrides.SourcePlayerPrefs; return ComposeFromHost(value); }

            value = ConfigOverrides.GetEnvironment(AiKeys.LlmEndpoint);
            if (value != null) { source = ConfigOverrides.SourceEnvironment; return value; }
            value = ConfigOverrides.GetEnvironment(AiKeys.LlmHost);
            if (value != null) { source = ConfigOverrides.SourceEnvironment; return ComposeFromHost(value); }

            source = ConfigOverrides.SourceAsset;
            if (!string.IsNullOrWhiteSpace(endpoint)) return endpoint.Trim();
            if (!string.IsNullOrWhiteSpace(host)) return ComposeFromHost(host);
            return string.Empty;
        }

        /// <summary>
        /// Builds a URL from the legacy host form. A value that already carries a scheme is used as-is; otherwise the scheme
        /// comes from <see cref="useHttps"/> and the port from <see cref="port"/> unless the value names its own port.
        /// </summary>
        public string ComposeFromHost(string hostValue)
        {
            if (string.IsNullOrWhiteSpace(hostValue)) return string.Empty;
            string h = hostValue.Trim();
            if (h.IndexOf("://", StringComparison.Ordinal) >= 0) return h;

            bool bareIpv6 = !h.StartsWith("[", StringComparison.Ordinal) && h.IndexOf(':') != h.LastIndexOf(':');
            if (bareIpv6) h = "[" + h + "]";

            bool hasPort = h.StartsWith("[", StringComparison.Ordinal)
                ? h.IndexOf("]:", StringComparison.Ordinal) > 0
                : h.IndexOf(':') >= 0;

            string scheme = useHttps ? "https" : "http";
            return scheme + "://" + h + (hasPort || port <= 0 ? string.Empty : ":" + port);
        }
    }

    /// <summary>One shared preference for conversational tone and avatar motion.</summary>
    public static class CompanionPersonalityPreference
    {
        private sealed class Option
        {
            public string Id;
            public string Label;
            public string Instruction;
            public float MotionScale;
        }

        private static readonly Option[] Options =
        {
            new Option { Id = "friendly", Label = "Friendly", Instruction = "Use a warm, approachable tone. Be encouraging without being overly familiar.", MotionScale = 1f },
            new Option { Id = "energetic", Label = "Energetic", Instruction = "Use an upbeat, lively tone and concise sentences. Keep enthusiasm grounded.", MotionScale = 1.28f },
            new Option { Id = "calm", Label = "Calm", Instruction = "Use a calm, patient tone and measured pacing.", MotionScale = 0.72f },
            new Option { Id = "professional", Label = "Professional", Instruction = "Use a polished, respectful tone. Lead with useful facts and restrained humor.", MotionScale = 0.86f },
            new Option { Id = "playful", Label = "Playful", Instruction = "Use light wit when the context invites it. Keep accuracy and respect first.", MotionScale = 1.16f },
            new Option { Id = "thoughtful", Label = "Thoughtful", Instruction = "Use a reflective, considerate tone. Surface useful nuance without overexplaining.", MotionScale = 0.8f },
        };

        public static string Current
        {
            get
            {
                string value = ConfigOverrides.GetOverride(AiKeys.Personality);
                for (int i = 0; i < Options.Length; i++) if (Options[i].Id == value) return value;
                return "friendly";
            }
        }

        public static string Label => Find(Current).Label;
        public static string Instruction => Find(Current).Instruction;
        public static float MotionScale => Find(Current).MotionScale;

        public static void Cycle(int step)
        {
            int index = Array.FindIndex(Options, option => option.Id == Current);
            int next = (Math.Max(0, index) + step) % Options.Length;
            if (next < 0) next += Options.Length;
            ConfigOverrides.SetOverride(AiKeys.Personality, Options[next].Id);
        }

        public static void Set(string id)
        {
            if (Array.Exists(Options, option => option.Id == id))
                ConfigOverrides.SetOverride(AiKeys.Personality, id);
        }

        private static Option Find(string id) => Array.Find(Options, option => option.Id == id) ?? Options[0];
    }
}
