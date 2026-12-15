using System.Collections.Generic;
using Companion.AI;
using Companion.AI.Unity;
using UnityEngine;

namespace Companion.Avatar
{
    // Each transport has one motor driving a pair of reels. The room follows recentering.
    public sealed class TapeRoom : MonoBehaviour
    {
        public bool motion = true;
        readonly List<Transform> rotors = new List<Transform>();
        public AudioClip welcome, tapes, screen;
        AudioSource bed;
        AudioSource speech;
        ConversationRunner conversation;
        AudioClip preview;
        float volume;
        public bool RoomSound => bed && bed.isPlaying;

        // Only these three packaged clips can be previewed. All live turns still use ConversationRunner.
        public bool PlayTour(int choice)
        {
            if (!speech || Busy() || speech.isPlaying) return false;
            preview = choice == 0 ? welcome : choice == 1 ? tapes : screen;
            if (!preview) return false;
            speech.clip = preview;
            speech.Play();
            return true;
        }

        bool Busy() => conversation && (conversation.IsListening || conversation.IsTranscribing ||
            conversation.IsSpeaking || conversation.State != ConversationState.Idle);

        void Awake()
        {
            bed = GetComponent<AudioSource>();
            volume = bed ? bed.volume : 0f;
            var player = GetComponentInParent<SpeechPlayer>();
            speech = player ? player.Source : null;
            conversation = FindAnyObjectByType<ConversationRunner>();
            foreach (var t in GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("Rotor") && t.parent.name.StartsWith("Axle")) rotors.Add(t);
        }
        public void SetAmbience(bool enabled)
        {
            if (!bed) return;
            if (enabled) bed.Play();
            else bed.Stop();
        }
        void Update()
        {
            if (preview && speech)
            {
                if (speech.clip != preview) preview = null;
                else if (Busy() || !speech.isPlaying)
                {
                    speech.Stop();
                    speech.clip = null;
                    preview = null;
                }
            }
            if (bed) bed.volume = Mathf.MoveTowards(bed.volume,
                speech && speech.isPlaying ? volume * .25f : volume, Time.unscaledDeltaTime * .7f);
            if (KeyboardShortcut()) SetAmbience(!bed.isPlaying);
            if (!motion) return;
            for (int i = 0; i < rotors.Count; i++)
            {
                float phase = Time.time * .86f + (i / 2) * 2.1f;
                float spin = Mathf.Max(0f, Mathf.Sin(phase)) * (1.7f + .25f * (i % 2));
                rotors[i].Rotate(0f, 0f, spin * Mathf.Rad2Deg * Mathf.Min(Time.deltaTime, .08f));
            }
        }
        bool KeyboardShortcut()
        {
            var keys = UnityEngine.InputSystem.Keyboard.current;
            return bed && keys != null && keys.altKey.isPressed && keys.mKey.wasPressedThisFrame;
        }
    }
}
