using System;

namespace Companion.AI
{
    /// <summary>What the companion is doing, as the orb shows it.</summary>
    public enum OrbMood
    {
        Loading,
        Idle,
        Listening,
        Thinking,
        Speaking
    }

    /// <summary>One frame's signals for <see cref="OrbMotion.Step"/>.</summary>
    public struct OrbInput
    {
        /// <summary>What the companion is doing.</summary>
        public OrbMood Status;
        /// <summary>The voice is sounding now.</summary>
        public bool Speaking;
        /// <summary>Vocal energy, 0..1. Ignored unless <see cref="Speaking"/>.</summary>
        public float Energy;
        /// <summary>High-band energy, 0..1: fricatives and sibilants, which add glitter. Ignored unless <see cref="Speaking"/>.</summary>
        public float High;
        /// <summary>No floating, no rings, a slower swirl. The glow still answers the voice.</summary>
        public bool ReducedMotion;
    }

    /// <summary>
    /// The look <see cref="OrbMotion.Step"/> returns. It is reused from frame to frame: read it before the next step.
    /// </summary>
    public sealed class OrbFrame
    {
        /// <summary>Size of the ball; 1 at rest.</summary>
        public float Scale = 1f;
        /// <summary>Brightness of the ball and its halo; about 0.3 to 2.</summary>
        public float Glow;
        /// <summary>Brightness of the filaments; about 0.1 to 1.7.</summary>
        public float Churn;
        /// <summary>The smoothed voice, 0..1. Heats the centre.</summary>
        public float Voice;
        /// <summary>Extra glitter from the voice's high band, 0..1.</summary>
        public float Sparkle;
        /// <summary>Filament flow phase. The shader animates on phases, not on time, so a change of speed never jumps.</summary>
        public float Flow;
        /// <summary>Mote orbit phase.</summary>
        public float Orbit;
        /// <summary>Vertical float offset, metres.</summary>
        public float Lift;
        /// <summary>Sideways float offset, metres.</summary>
        public float Drift;
        /// <summary>Strength of the orb's light, 0..1.</summary>
        public float Light;
        /// <summary>Live speech rings, oldest first: <see cref="RingAge"/>[i] runs 0 to 1, <see cref="RingStrength"/>[i] is 0..1.</summary>
        public int RingCount;
        public readonly float[] RingAge = new float[OrbMotion.MaxRings];
        public readonly float[] RingStrength = new float[OrbMotion.MaxRings];
    }

    /// <summary>
    /// How the orb avatar moves: what the conversation and the voice do to it, frame by frame. A port of companion-avatar's
    /// <c>orbMotion.ts</c> with the same numbers, so the orb behaves the same on the web and in the Unity apps.
    /// <para>At rest it floats and breathes slowly. While it listens its filaments brighten and it breathes faster. While it
    /// thinks the filaments race and the motes spin. While it speaks it swells and glows with the voice, and a syllable
    /// onset sends a ring out from the ball, at most one every <see cref="RingMinGap"/> seconds.</para>
    /// Engine-free, so the behaviour is tested outside Unity too.
    /// </summary>
    public sealed class OrbMotion
    {
        /// <summary>At most this many rings are alive at once; a new one replaces the oldest.</summary>
        public const int MaxRings = 6;
        /// <summary>Seconds from a ring leaving the ball to its fading out.</summary>
        public const float RingLife = 1.1f;
        /// <summary>The longest step taken, in seconds. The first frame after a pause must not jump.</summary>
        public const float MaxStep = 0.1f;
        /// <summary>Seconds between rings, at least, and at most while the voice holds.</summary>
        public const float RingMinGap = 0.4f;
        public const float RingMaxGap = 0.6f;

        private const float Tau = (float)(Math.PI * 2.0);
        private const float MoodEase = 0.35f;
        private const float VoiceAttack = 30f;
        private const float VoiceRelease = 7f;
        private const float OnsetFollow = 3f;
        private const float RingOnset = 0.1f;
        private const float RingFloor = 0.12f;
        private const float FloatPeriod = 3.6f;
        private const float FloatHeight = 0.012f;
        private const float FloatSway = 0.004f;
        private const float VoiceSwell = 0.16f;
        private const float ReducedVoiceSwell = 0.04f;
        private const float PokeFlash = 0.6f;
        private const float PokeFade = 1.5f;
        private const float PhaseWrap = 4096f;

        /// <summary>The settled look of a mood: brightness, flow, filaments, orbit speed and breathing.</summary>
        private struct Mood
        {
            public float Glow, Swirl, Churn, Spin, BreathRate, BreathDepth;

            public Mood(float glow, float swirl, float churn, float spin, float breathRate, float breathDepth)
            {
                Glow = glow;
                Swirl = swirl;
                Churn = churn;
                Spin = spin;
                BreathRate = breathRate;
                BreathDepth = breathDepth;
            }
        }

        private static Mood MoodOf(OrbMood mood)
        {
            switch (mood)
            {
                case OrbMood.Loading: return new Mood(0.4f, 0.25f, 0.15f, 0.25f, 0.2f, 0.015f);
                case OrbMood.Listening: return new Mood(0.95f, 0.7f, 0.8f, 0.3f, 0.6f, 0.035f);
                case OrbMood.Thinking: return new Mood(0.85f, 1.9f, 0.6f, 1.8f, 0.4f, 0.015f);
                case OrbMood.Speaking: return new Mood(1f, 0.9f, 0.55f, 0.8f, 0.33f, 0.01f);
                default: return new Mood(0.8f, 0.45f, 0.35f, 0.45f, 0.24f, 0.025f);
            }
        }

        private Mood _mood = MoodOf(OrbMood.Idle);
        private float _voice, _slowVoice, _sparkle, _breath, _float, _flow, _orbit, _flash;
        private float _sinceRing = float.PositiveInfinity;
        private bool _reducedMotion;
        private readonly OrbFrame _frame = new OrbFrame();

        public OrbMotion()
        {
            _frame.Glow = _mood.Glow;
            _frame.Churn = _mood.Churn;
        }

        /// <summary>The last frame stepped.</summary>
        public OrbFrame Frame => _frame;

        /// <summary>Advance by <paramref name="dt"/> seconds.</summary>
        public OrbFrame Step(OrbInput input, float dt)
        {
            float h = float.IsNaN(dt) || float.IsInfinity(dt) ? 0f : Math.Min(MaxStep, Math.Max(0f, dt));
            _reducedMotion = input.ReducedMotion;

            float energy = input.Speaking ? Unit(input.Energy) : 0f;
            float high = input.Speaking ? Unit(input.High) : 0f;
            _voice = Follow(_voice, energy, energy > _voice ? VoiceAttack : VoiceRelease, h);
            _slowVoice = Follow(_slowVoice, energy, OnsetFollow, h);
            _sparkle = Follow(_sparkle, high, high > _sparkle ? VoiceAttack : VoiceRelease, h);

            var target = MoodOf(input.Speaking ? OrbMood.Speaking : input.Status);
            float ease = 1f - MathF.Exp(-h / MoodEase);
            _mood.Glow += (target.Glow - _mood.Glow) * ease;
            _mood.Swirl += (target.Swirl - _mood.Swirl) * ease;
            _mood.Churn += (target.Churn - _mood.Churn) * ease;
            _mood.Spin += (target.Spin - _mood.Spin) * ease;
            _mood.BreathRate += (target.BreathRate - _mood.BreathRate) * ease;
            _mood.BreathDepth += (target.BreathDepth - _mood.BreathDepth) * ease;

            float calm = input.ReducedMotion ? 0.5f : 1f;
            _breath = (_breath + h * Tau * _mood.BreathRate) % Tau;
            _float = (_float + h * Tau / FloatPeriod) % (2f * Tau);
            _flow = (_flow + h * (_mood.Swirl + 0.6f * _voice) * calm) % PhaseWrap;
            _orbit = (_orbit + h * (_mood.Spin + 0.8f * _voice) * calm) % PhaseWrap;
            _flash = Math.Max(0f, _flash - h * PokeFade);

            AgeRings(h);
            _sinceRing += h;
            if (!input.ReducedMotion && input.Speaking && _voice > RingFloor && _sinceRing >= RingMinGap)
            {
                bool onset = energy - _slowVoice > RingOnset;
                if (onset || _sinceRing >= RingMaxGap) Emit(0.35f + 0.65f * _voice);
            }

            float breathing = MathF.Sin(_breath);
            _frame.Scale = input.ReducedMotion
                ? 1f + ReducedVoiceSwell * _voice
                : 1f + breathing * _mood.BreathDepth + VoiceSwell * _voice;
            _frame.Glow = _mood.Glow * (1f + 0.12f * breathing) + 0.35f * _voice + _flash;
            _frame.Churn = _mood.Churn + 0.6f * _voice + 0.4f * _sparkle;
            _frame.Voice = _voice;
            _frame.Sparkle = _sparkle;
            _frame.Flow = _flow;
            _frame.Orbit = _orbit;
            _frame.Lift = input.ReducedMotion ? 0f : FloatHeight * MathF.Sin(_float);
            _frame.Drift = input.ReducedMotion ? 0f : FloatSway * MathF.Sin(_float * 0.5f + 1f);
            _frame.Light = Unit(0.3f * _frame.Glow + 0.5f * _voice);
            return _frame;
        }

        /// <summary>The user touched the orb: a flash, and a ring unless reduced motion is on.</summary>
        public void Poke()
        {
            _flash = PokeFlash;
            if (!_reducedMotion) Emit(0.8f);
        }

        private void Emit(float strength)
        {
            var f = _frame;
            if (f.RingCount >= MaxRings)
            {
                for (int i = 1; i < MaxRings; i++)
                {
                    f.RingAge[i - 1] = f.RingAge[i];
                    f.RingStrength[i - 1] = f.RingStrength[i];
                }
                f.RingCount = MaxRings - 1;
            }
            f.RingAge[f.RingCount] = 0f;
            f.RingStrength[f.RingCount] = Unit(strength);
            f.RingCount++;
            _sinceRing = 0f;
        }

        private void AgeRings(float dt)
        {
            var f = _frame;
            int kept = 0;
            for (int i = 0; i < f.RingCount; i++)
            {
                float age = f.RingAge[i] + dt / RingLife;
                if (age >= 1f) continue;
                f.RingAge[kept] = age;
                f.RingStrength[kept] = f.RingStrength[i];
                kept++;
            }
            f.RingCount = kept;
        }

        private static float Unit(float value) =>
            float.IsNaN(value) || float.IsInfinity(value) ? 0f : Math.Min(1f, Math.Max(0f, value));

        /// <summary>Move toward a target at a rate per second, over dt seconds. Frame-rate independent.</summary>
        private static float Follow(float value, float target, float rate, float dt) =>
            value + (target - value) * (1f - MathF.Exp(-rate * dt));
    }
}
