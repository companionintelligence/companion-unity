using System;
using Companion.Core;

namespace Companion.AI
{
    /// <summary>Says text aloud (the text-to-speech component) and stops.</summary>
    public interface ISpeaker
    {
        void Speak(string text);
        void Stop();
    }

    /// <summary>Optional grounding for the model: what the app knows about the room (pins from the perception package).</summary>
    public interface ISceneContext
    {
        /// <summary>A short description of the scene, or empty for none.</summary>
        string BuildContext();
    }

    /// <summary>Where the conversation stands, for UI.</summary>
    public enum ConversationState
    {
        Idle,

        /// <summary>A question is with the language model.</summary>
        Thinking,

        /// <summary>A reply waits for its safety check.</summary>
        Checking
    }

    /// <summary>How the model's text becomes the prompt: the scene context first, then the user's question.</summary>
    public static class PromptBuilder
    {
        public static string Build(string question, string sceneContext)
        {
            string q = question ?? string.Empty;
            return string.IsNullOrWhiteSpace(sceneContext) ? q : sceneContext.Trim() + "\n\nUser question: " + q;
        }
    }

    /// <summary>
    /// The voice question-and-answer loop, engine-free: a question goes to the language model (with the scene context),
    /// the reply goes through the reply check, and only then is it spoken.
    /// <para>Every reply passes the check before it is spoken or recorded (<see cref="ReplyGate"/>): the on-device rules,
    /// then the <see cref="IReplyChecker"/> (by default Granite Guardian on the same server), with only the user's
    /// question and the reply. A flagged reply is replaced by <see cref="ReplySafety.BlockedLine"/>; a reply the check
    /// cannot judge (error, timeout, missing model, unreadable answer, no checker at all) by
    /// <see cref="ReplySafety.UnavailableLine"/>, which points to Settings. A withheld reply is never spoken, shown,
    /// logged or kept.</para>
    /// <para>Each reply that passes is recorded in <see cref="AiReplies"/> with its question and model, so the user can
    /// report it; a reply the user hides stops being spoken. One question goes to the model at a time: a question asked
    /// while it is still answering is not sent, so a reply is never checked or recorded with a question it did not
    /// answer. Ported from companion-agent-unity's <c>ConversationOrchestrator</c> (f49ab18).</para>
    /// </summary>
    public sealed class Conversation : IDisposable
    {
        /// <summary>Said when the language model cannot answer (fixed text, never model output).</summary>
        public const string ModelUnavailableLine = "I can't reach my language model right now. Open Settings to see why.";

        private readonly ILanguageModel _llm;
        private readonly ISpeaker _speaker;
        private readonly ISceneContext _scene;
        private readonly ReplyGate _gate;
        private readonly System.Collections.Generic.List<AiReply> _history = new System.Collections.Generic.List<AiReply>();
        private string _scope;
        private bool _disposed;
        private int _epoch;

        /// <param name="checker">The reply check; null withholds every reply.</param>
        /// <param name="clock">Seconds, for the check's deadline (real time in the app; tests pass their own).</param>
        public Conversation(ILanguageModel llm, IReplyChecker checker, ISpeaker speaker, Func<double> clock, ISceneContext scene = null)
        {
            _llm = llm ?? throw new ArgumentNullException(nameof(llm));
            _speaker = speaker;
            _scene = scene;
            _gate = new ReplyGate(checker, clock ?? throw new ArgumentNullException(nameof(clock)));
            AiReplies.HideRequested += StopSpeakingHiddenReply;
        }

        public IReplyChecker Checker => _gate.Checker;

        /// <summary>True while a reply waits for its check.</summary>
        public bool IsCheckingReply => _gate.IsChecking;

        public ConversationState State =>
            _gate.IsChecking ? ConversationState.Checking : _llm.IsBusy ? ConversationState.Thinking : ConversationState.Idle;

        /// <summary>Raised when <see cref="State"/> may have changed.</summary>
        public event Action StateChanged;

        /// <summary>
        /// Sends the user's question to the model, one at a time. Returns false, sending nothing, while the model is still
        /// answering, so the reply that comes is checked and recorded with the question it answers.
        /// </summary>
        public bool Ask(string question, string[] imagesBase64 = null)
        {
            if (_disposed || string.IsNullOrWhiteSpace(question)) return false;
            if (_llm.IsBusy)
            {
                CoreLog.Info("[Conversation] The model is still answering the last question; this one was not sent.");
                return false;
            }

            string q = question.Trim();
            string prompt = PromptBuilder.Build(q, _scene?.BuildContext());
            var chat = _llm as IChatLanguageModel;
            bool useChat = chat != null && chat.PriorTurns > 0 && (imagesBase64 == null || imagesBase64.Length == 0);
            string scope = useChat ? chat.SessionScope : null;
            if (scope == null || scope != _scope) _history.Clear();
            _scope = scope;
            int limit = useChat ? Math.Min(4, chat.PriorTurns) : 0;
            _history.RemoveAll(turn => turn.Hidden);
            while (_history.Count > limit) _history.RemoveAt(0);
            // The previous reply may still be waiting for its verdict. Invalidate
            // it before dispatch, since the next model can call back synchronously.
            _gate.CancelPending();
            int epoch = _epoch;
            void OnReply(LlmReply reply)
            {
                if (epoch == _epoch) HandleReply(q, reply, useChat ? scope : null);
            }
            bool sent = useChat
                ? chat.AskChat(prompt, _history, OnReply)
                : _llm.Ask(prompt, imagesBase64, OnReply);
            StateChanged?.Invoke();
            return sent;
        }

        /// <summary>Withholds a reply whose check has run out of time. Call it every frame.</summary>
        public void Tick()
        {
            bool checking = _gate.IsChecking;
            _gate.Tick();
            if (checking && !_gate.IsChecking) StateChanged?.Invoke();
        }

        /// <summary>Discard the interrupted turn while keeping completed conversation history.</summary>
        public void Interrupt()
        {
            if (_disposed) return;
            _epoch++;
            _gate.CancelPending();
            _speaker?.Stop();
            StateChanged?.Invoke();
        }

        private void HandleReply(string question, LlmReply reply, string scope)
        {
            if (_disposed) return;
            if (reply == null || !reply.IsSuccess)
            {
                string why = reply?.Error ?? "no answer";
                CoreLog.Warning("[Conversation] No reply: " + why);
                _speaker?.Speak(ModelUnavailableLine);
                UserNotices.Post("The companion could not answer: " + why);
                StateChanged?.Invoke();
                return;
            }
            if (string.IsNullOrWhiteSpace(reply.Text))
            {
                CoreLog.Info("[Conversation] The model sent an empty reply; nothing to say.");
                StateChanged?.Invoke();
                return;
            }

            string model = _llm.ModelName;
            string text = reply.Text;
            _gate.Submit(question, text, result => Deliver(question, text, model, result, scope));
            StateChanged?.Invoke();
        }

        private void Deliver(string question, string reply, string model, ReplyCheckResult result, string scope)
        {
            if (_disposed) return;
            ReplySafety.Record(result);
            switch (result.Verdict)
            {
                case ReplyVerdict.Safe:
                    var turn = new AiReply(question, reply, model);
                    AiReplies.Record(turn);
                    if (scope != null && scope == _scope && _llm is IChatLanguageModel chat &&
                        chat.SessionScope == scope && chat.PriorTurns > 0 && question.Length + reply.Length <= 1024)
                    {
                        while (_history.Count >= Math.Min(4, chat.PriorTurns)) _history.RemoveAt(0);
                        _history.Add(turn);
                    }
                    _speaker?.Speak(reply);
                    break;

                case ReplyVerdict.Blocked:
                    CoreLog.Info("[Conversation] Reply withheld: flagged by " + result.Flag + ".");
                    _speaker?.Speak(ReplySafety.BlockedLine);
                    break;

                default:
                    CoreLog.Warning("[Conversation] Reply withheld: the safety check is unavailable (" + result.Reason + ")");
                    _speaker?.Speak(ReplySafety.UnavailableLine);
                    UserNotices.Post(ReplySafety.UnavailableNotice(result));
                    break;
            }
            StateChanged?.Invoke();
        }

        private void StopSpeakingHiddenReply(AiReply reply) => _speaker?.Stop();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _history.Clear();
            AiReplies.HideRequested -= StopSpeakingHiddenReply;
        }
    }
}
