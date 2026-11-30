using System;
using System.Collections.Generic;
using UnityEngine;

namespace Companion.Core.UI
{
    /// <summary>The kit's interface sounds.</summary>
    public enum UiSound
    {
        /// <summary>A button was pressed.</summary>
        Click,
        /// <summary>A panel appeared.</summary>
        Show,
        /// <summary>A panel went away.</summary>
        Hide,
        /// <summary>Something started (a scan): three notes up.</summary>
        Start,
        /// <summary>Something stopped: three notes down.</summary>
        Stop,
        /// <summary>A small step of progress (a keyframe landed): a soft tick.</summary>
        Tick,
        /// <summary>Something was found (new tagged objects): a bell.</summary>
        Found,
        /// <summary>A job finished well (the scan uploaded).</summary>
        Success,
        /// <summary>Worth a look, not broken (a connection came back, a reply was slow).</summary>
        Notice,
        /// <summary>Something failed.</summary>
        Error,
    }

    /// <summary>
    /// Short interface sounds, synthesized at start from a few sine notes with a soft attack and a decay, so the kit
    /// needs no audio assets (the rig and panels are made in code too). They play flat (not spatialized) from an
    /// <see cref="AudioSource"/> on the listener's object, quietly, and each sound has a minimum gap so a burst of events
    /// (keyframes, clicks) cannot pile up into noise.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class UiSounds : MonoBehaviour
    {
        public const int SampleRate = 44100;

        [Tooltip("Volume of every sound (0 turns them off).")]
        [Range(0f, 1f)] public float volume = 0.4f;

        private AudioSource _source;
        private readonly Dictionary<UiSound, float> _lastPlayed = new Dictionary<UiSound, float>();
        private static readonly Dictionary<UiSound, AudioClip> s_clips = new Dictionary<UiSound, AudioClip>();

        /// <summary>Sounds played since start (tests read it).</summary>
        public int Played { get; private set; }

        /// <summary>The last sound played, or null.</summary>
        public UiSound? Last { get; private set; }

        /// <summary>A sound was played (tests and logs listen).</summary>
        public event Action<UiSound> PlayedSound;

        /// <summary>Finds or adds the sound player on <paramref name="host"/> (the camera, which has the listener).</summary>
        public static UiSounds Ensure(GameObject host)
        {
            if (host == null) return null;
            var sounds = host.GetComponent<UiSounds>();
            return sounds != null ? sounds : host.AddComponent<UiSounds>();
        }

        private void Awake()
        {
            _source = gameObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
            _source.loop = false;
            _source.priority = 32;
        }

        /// <summary>Plays <paramref name="sound"/> unless the same one played less than its minimum gap ago.</summary>
        public bool Play(UiSound sound, float volumeScale = 1f)
        {
            float now = Time.unscaledTime;
            if (_lastPlayed.TryGetValue(sound, out float last) && now - last < MinGap(sound)) return false;
            _lastPlayed[sound] = now;
            Played++;
            Last = sound;
            PlayedSound?.Invoke(sound);
            if (_source == null || volume <= 0f) return true;
            _source.PlayOneShot(Clip(sound), Mathf.Clamp01(volume * volumeScale * Gain(sound)));
            return true;
        }

        /// <summary>The shortest time between two plays of one sound, in seconds.</summary>
        public static float MinGap(UiSound sound) => sound == UiSound.Tick ? 0.25f : sound == UiSound.Click ? 0.06f : 0.15f;

        private static float Gain(UiSound sound) => sound == UiSound.Tick ? 0.45f : 1f;

        /// <summary>The sound's clip, made the first time it is asked for.</summary>
        public static AudioClip Clip(UiSound sound)
        {
            if (s_clips.TryGetValue(sound, out AudioClip clip) && clip != null) return clip;
            float[] samples = Synthesize(sound, SampleRate);
            clip = AudioClip.Create("Companion " + sound, samples.Length, 1, SampleRate, false);
            clip.SetData(samples, 0);
            s_clips[sound] = clip;
            return clip;
        }

        /// <summary>One note: when it starts and how long it rings (seconds), its pitch (Hz), loudness and overtone.</summary>
        private readonly struct Note
        {
            public readonly float Start, Length, Hz, Gain, Overtone;

            public Note(float start, float length, float hz, float gain, float overtone = 0f)
            {
                Start = start;
                Length = length;
                Hz = hz;
                Gain = gain;
                Overtone = overtone;
            }
        }

        private static Note[] Notes(UiSound sound)
        {
            switch (sound)
            {
                case UiSound.Click: return new[] { new Note(0f, 0.045f, 1568f, 0.55f, 0.15f) };
                case UiSound.Show: return new[] { new Note(0f, 0.07f, 784f, 0.5f), new Note(0.06f, 0.09f, 1175f, 0.5f) };
                case UiSound.Hide: return new[] { new Note(0f, 0.07f, 1175f, 0.45f), new Note(0.06f, 0.09f, 784f, 0.45f) };
                case UiSound.Start:
                    return new[] { new Note(0f, 0.1f, 523f, 0.5f, 0.2f), new Note(0.09f, 0.1f, 659f, 0.5f, 0.2f), new Note(0.18f, 0.18f, 784f, 0.55f, 0.2f) };
                case UiSound.Stop:
                    return new[] { new Note(0f, 0.1f, 784f, 0.5f, 0.2f), new Note(0.09f, 0.1f, 659f, 0.5f, 0.2f), new Note(0.18f, 0.18f, 523f, 0.55f, 0.2f) };
                case UiSound.Tick: return new[] { new Note(0f, 0.03f, 2349f, 0.5f) };
                case UiSound.Found: return new[] { new Note(0f, 0.35f, 1319f, 0.45f, 0.35f), new Note(0.07f, 0.4f, 1976f, 0.3f, 0.2f) };
                case UiSound.Success:
                    return new[]
                    {
                        new Note(0f, 0.12f, 523f, 0.45f, 0.2f), new Note(0.1f, 0.12f, 659f, 0.45f, 0.2f),
                        new Note(0.2f, 0.12f, 784f, 0.45f, 0.2f), new Note(0.3f, 0.35f, 1047f, 0.5f, 0.25f),
                    };
                case UiSound.Notice: return new[] { new Note(0f, 0.12f, 880f, 0.45f, 0.1f), new Note(0.13f, 0.12f, 880f, 0.4f, 0.1f) };
                case UiSound.Error:
                    // Low and a little rough (strong overtone), twice: unmistakable without being harsh.
                    return new[] { new Note(0f, 0.14f, 233f, 0.55f, 0.6f), new Note(0.17f, 0.2f, 196f, 0.55f, 0.6f) };
                default: return new[] { new Note(0f, 0.05f, 1000f, 0.4f) };
            }
        }

        /// <summary>
        /// The sound's samples, mono, at <paramref name="sampleRate"/>: each note a sine (plus its octave, by its overtone)
        /// with a 4 ms attack and an exponential decay to silence, mixed, then kept within ±0.9.
        /// </summary>
        public static float[] Synthesize(UiSound sound, int sampleRate)
        {
            Note[] notes = Notes(sound);
            float end = 0f;
            foreach (Note n in notes) end = Mathf.Max(end, n.Start + n.Length);
            var samples = new float[Mathf.CeilToInt((end + 0.01f) * sampleRate)];
            const float attack = 0.004f;
            foreach (Note n in notes)
            {
                int first = Mathf.FloorToInt(n.Start * sampleRate);
                int count = Mathf.CeilToInt(n.Length * sampleRate);
                for (int i = 0; i < count && first + i < samples.Length; i++)
                {
                    float t = i / (float)sampleRate;
                    float envelope = Mathf.Min(1f, t / attack) * Mathf.Exp(-5f * t / n.Length) * (1f - t / n.Length);
                    float phase = 2f * Mathf.PI * n.Hz * t;
                    float wave = Mathf.Sin(phase) + n.Overtone * Mathf.Sin(2f * phase);
                    samples[first + i] += n.Gain * envelope * wave / (1f + n.Overtone);
                }
            }
            float peak = 0f;
            foreach (float s in samples) peak = Mathf.Max(peak, Mathf.Abs(s));
            if (peak > 0.9f)
            {
                float scale = 0.9f / peak;
                for (int i = 0; i < samples.Length; i++) samples[i] *= scale;
            }
            return samples;
        }
    }
}
