using System;

namespace Companion.AI
{
    /// <summary>
    /// The language model as the conversation loop sees it: one question at a time, a reply or a reason. The default is
    /// <see cref="OllamaClient"/>; tests and other backends (a Companion server, a cloud model) implement it too.
    /// </summary>
    public interface ILanguageModel
    {
        /// <summary>True while a question is out; <see cref="Ask"/> refuses another meanwhile.</summary>
        bool IsBusy { get; }

        /// <summary>The model that writes the replies (a report names it); empty when unknown.</summary>
        string ModelName { get; }

        /// <summary>
        /// Sends <paramref name="prompt"/> (and, for a vision request, base64 JPEG or PNG images) and calls
        /// <paramref name="done"/> once, on the main thread. Returns false, without calling <paramref name="done"/>, while
        /// another question is out.
        /// </summary>
        bool Ask(string prompt, string[] imagesBase64, Action<LlmReply> done);
    }
}
