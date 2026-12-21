using System;
using Companion.AI.Json;
using Companion.AI.Net;
using Companion.Core.Net;

namespace Companion.AI
{
    /// <summary>What the language model answered: its text, or why there is none.</summary>
    public sealed class LlmReply
    {
        private LlmReply(string text, string error)
        {
            Text = text ?? string.Empty;
            Error = error;
        }

        /// <summary>The reply, trimmed; empty when there is none.</summary>
        public string Text { get; }

        /// <summary>Why there is no reply, as the user is told; null on success.</summary>
        public string Error { get; }

        public bool IsSuccess => Error == null;

        public static LlmReply Ok(string text) => new LlmReply(text == null ? string.Empty : text.Trim(), null);

        public static LlmReply Failed(string error) =>
            new LlmReply(null, string.IsNullOrWhiteSpace(error) ? "the language model gave no answer." : error.Trim());
    }

    /// <summary>
    /// The Ollama requests the avatar makes and how their answers are read, free of networking so the bodies are testable.
    /// <para><c>POST /api/generate</c>: the safety prompt and persona as <c>system</c>, the user's text as <c>prompt</c>,
    /// images as base64 for a vision request, and <c>options</c> with <c>num_predict</c>, <c>temperature</c> and
    /// <c>num_ctx</c> (<see cref="LlmSettings.ContextLength"/>), so the server does not load the model at its own larger
    /// default and evict the reply check's model.</para>
    /// </summary>
    public static class OllamaProtocol
    {
        public const string GeneratePath = "/api/generate";
        public const string ChatPath = "/api/chat";
        public const string TagsPath = "/api/tags";

        /// <summary>Role-separated chat. Scene context goes only with the current question.</summary>
        public static string BuildChatJson(LlmSettings settings, string prompt, System.Collections.Generic.IReadOnlyList<AiReply> history)
        {
            var w = new JsonWriter().BeginObject()
                .Property("model", settings.Model)
                .Property("stream", false)
                .Name("messages").BeginArray()
                .BeginObject().Property("role", "system").Property("content", settings.BuildSystemMessage()).EndObject();
            foreach (var turn in history)
            {
                if (turn.Hidden) continue;
                w.BeginObject().Property("role", "user").Property("content", turn.Question).EndObject();
                w.BeginObject().Property("role", "assistant").Property("content", turn.Reply).EndObject();
            }
            return w.BeginObject().Property("role", "user").Property("content", prompt ?? string.Empty).EndObject()
                .EndArray().Name("options").BeginObject()
                    .Property("num_predict", settings.maxTokens)
                    .Property("temperature", settings.temperature)
                    .Property("num_ctx", settings.ContextLength)
                .EndObject().EndObject().ToString();
        }

        /// <summary>The <c>/api/generate</c> body.</summary>
        public static string BuildGenerateJson(LlmSettings settings, string prompt, string[] imagesBase64)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var w = new JsonWriter().BeginObject()
                .Property("model", settings.Model)
                .Property("system", settings.BuildSystemMessage())
                .Property("prompt", prompt ?? string.Empty)
                .Property("stream", false)
                .Name("options").BeginObject()
                    .Property("num_predict", settings.maxTokens)
                    .Property("temperature", settings.temperature)
                    .Property("num_ctx", settings.ContextLength)
                .EndObject();
            if (imagesBase64 != null && imagesBase64.Length > 0) w.StringArray("images", imagesBase64);
            return w.EndObject().ToString();
        }

        /// <summary>
        /// Reads a <c>/api/generate</c> answer. A model the server lacks is named with the command that installs it; any other
        /// failure gives a short reason. The reply text is never logged here.
        /// </summary>
        public static LlmReply ReadGenerateReply(string model, HttpReply response, bool chat = false)
        {
            if (response == null) return LlmReply.Failed("the LLM server gave no answer.");
            var body = JsonNode.TryParse(AiHttp.TextOf(response), out _);
            string serverError = body?["error"]?.AsString;

            if (serverError != null && serverError.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0)
                return LlmReply.Failed(model + " is not installed on the LLM server. Install it there: ollama pull " + model);
            if (AiHttp.TimedOut(response)) return LlmReply.Failed("the LLM server did not answer in time; it may still be loading " + model + ".");
            if (response.Status == 0) return LlmReply.Failed("the LLM server could not be reached (" + (string.IsNullOrWhiteSpace(response.Error) ? "no answer" : response.Error.Trim()) + ").");
            if (!response.IsSuccess) return LlmReply.Failed("the LLM server refused the request (HTTP " + response.Status + ").");
            if (serverError != null) return LlmReply.Failed("the LLM server reported an error running " + model + ".");

            string text = chat ? body?["message"]?["content"]?.AsString : body?["response"]?.AsString;
            if (text == null) return LlmReply.Failed("the LLM server's answer could not be read.");
            return LlmReply.Ok(text);
        }

        /// <summary>
        /// A request that only loads <paramref name="model"/> (an empty prompt, or no messages, generates nothing) with the
        /// context window later requests ask for. Loading it at another size would make the first real request reload it.
        /// </summary>
        public static string BuildLoadJson(string model, int contextLength, bool chat)
        {
            var w = new JsonWriter().BeginObject().Property("model", model ?? string.Empty);
            if (chat) w.Name("messages").BeginArray().EndArray();
            else w.Property("prompt", string.Empty);
            return w.Property("stream", false)
                .Name("options").BeginObject().Property("num_ctx", LlmSettings.ClampContextLength(contextLength)).EndObject()
                .EndObject().ToString();
        }

        /// <summary>The model list's URL under an LLM base URL, with or without a trailing slash.</summary>
        public static string TagsUrl(string baseUrl) => (baseUrl ?? string.Empty).TrimEnd('/') + TagsPath;
    }
}
