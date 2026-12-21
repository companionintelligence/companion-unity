using System;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// The conversation loop in a scene: what <see cref="SpeechToText"/> hears goes to the <see cref="Conversation"/>
    /// (the language model, then the reply check), and only a checked reply, or a fixed line, reaches the
    /// <see cref="SpeechPlayer"/>. It ticks the reply check's deadline every frame. Typed questions use <see cref="Ask"/>.
    /// </summary>
    public sealed class ConversationRunner : MonoBehaviour
    {
        [SerializeField] private LanguageModelBackend languageModel;
        [SerializeField] private SpeechToText speechToText;
        [SerializeField] private SpeechPlayer speechPlayer;

        [Tooltip("Optional: a component that implements ISceneContext and describes the room to the model.")]
        [SerializeField] private MonoBehaviour sceneContext;

        private Conversation _conversation;

        /// <summary>Raised when the conversation's state, the microphone's or the speaker's changes.</summary>
        public event Action Changed;

        /// <summary>The user's latest question, as heard or typed.</summary>
        public string LastQuestion { get; private set; } = string.Empty;

        public ConversationState State => _conversation != null ? _conversation.State : ConversationState.Idle;
        public bool IsListening => speechToText != null && speechToText.State == SpeechToText.Phase.Listening;
        public bool IsTranscribing => speechToText != null && speechToText.State == SpeechToText.Phase.Transcribing;
        public bool IsSpeaking => speechPlayer != null && speechPlayer.IsSpeaking;

        public LanguageModelBackend LanguageModel => languageModel;
        public SpeechToText SpeechToText => speechToText;
        public SpeechPlayer SpeechPlayer => speechPlayer;

        public void Configure(LanguageModelBackend llm, SpeechToText stt, SpeechPlayer player, MonoBehaviour scene = null)
        {
            Unwire();
            languageModel = llm;
            speechToText = stt;
            speechPlayer = player;
            sceneContext = scene;
            if (isActiveAndEnabled) Wire();
        }

        private void OnEnable() => Wire();
        private void OnDisable() => Unwire();

        private void Wire()
        {
            if (_conversation != null || languageModel == null) return;
            _conversation = new Conversation(languageModel, languageModel, speechPlayer, () => Time.realtimeSinceStartupAsDouble,
                sceneContext as ISceneContext);
            _conversation.StateChanged += RaiseChanged;
            if (speechToText != null)
            {
                speechToText.Transcribed += OnHeard;
                speechToText.StateChanged += OnMicrophone;
            }
            if (speechPlayer != null)
            {
                speechPlayer.Started += RaiseChanged;
                speechPlayer.Finished += RaiseChanged;
            }
        }

        private void Unwire()
        {
            if (_conversation == null) return;
            _conversation.StateChanged -= RaiseChanged;
            _conversation.Dispose();
            _conversation = null;
            if (speechToText != null)
            {
                speechToText.Transcribed -= OnHeard;
                speechToText.StateChanged -= OnMicrophone;
            }
            if (speechPlayer != null)
            {
                speechPlayer.Started -= RaiseChanged;
                speechPlayer.Finished -= RaiseChanged;
            }
            // Disposal invalidates callbacks first. A component can outlive the
            // runner, and a cancellation can call back before it returns.
            if (languageModel != null) languageModel.CancelQuestion();
            if (speechToText != null) speechToText.Discard();
            if (speechPlayer != null && speechPlayer.IsSpeaking) speechPlayer.Stop();
        }

        private void Update() => _conversation?.Tick();

        /// <summary>Push to talk: the control went down.</summary>
        public void BeginTalking()
        {
            // OnMicrophone interrupts the reply once capture actually starts.
            // Permission denial and releasing early must leave playback alone.
            if (_conversation != null && speechToText != null) speechToText.StartListening();
        }

        /// <summary>Push to talk: the control came up.</summary>
        public void EndTalking() => speechToText?.StopListening();

        /// <summary>A typed question (desktop, or a phone's keyboard). False while the model is still answering.</summary>
        public bool Ask(string question)
        {
            if (_conversation == null || string.IsNullOrWhiteSpace(question)) return false;
            bool sent = _conversation.Ask(question);
            if (sent)
            {
                LastQuestion = question.Trim();
                RaiseChanged();
            }
            return sent;
        }

        /// <summary>Invalidate callbacks before cancellation, which can complete synchronously.</summary>
        public void Interrupt()
        {
            InterruptReply();
            speechToText?.Discard();
            RaiseChanged();
        }

        private void InterruptReply()
        {
            _conversation?.Interrupt();
            languageModel?.CancelQuestion();
        }

        private void OnHeard(string text)
        {
            if (!Ask(text)) UserNotices.Post("The companion is still answering; ask again in a moment.");
        }

        private void OnMicrophone(SpeechToText.Phase phase)
        {
            // An earlier model response must not start speaking into the new
            // recording. Wait for capture to start so denial keeps the pending turn.
            if (phase == SpeechToText.Phase.Listening) InterruptReply();
            RaiseChanged();
        }

        private void RaiseChanged() => Changed?.Invoke();
    }
}
