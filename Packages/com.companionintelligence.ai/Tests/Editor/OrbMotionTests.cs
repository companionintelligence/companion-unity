using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>
    /// The orb avatar's motion (<see cref="OrbMotion"/>), with the same cases as companion-avatar's
    /// <c>orbMotion.node.test.ts</c>, so the web and Unity orbs are held to the same behaviour.
    /// </summary>
    public class OrbMotionTests
    {
        private const float FrameTime = 1f / 60f;

        private struct Snapshot
        {
            public float Scale, Glow, Churn, Voice, Flow, Lift, Drift, Light;
            public int Rings;
            public float[] Ages, Strengths;
        }

        private static OrbInput Silent(OrbMood status = OrbMood.Idle, bool reducedMotion = false) =>
            new OrbInput { Status = status, ReducedMotion = reducedMotion };

        private static OrbInput Voice(float energy, bool reducedMotion = false) =>
            new OrbInput { Status = OrbMood.Speaking, Speaking = true, Energy = energy, High = energy / 2f, ReducedMotion = reducedMotion };

        /// <summary>Syllables: loud for 0.15 s, quiet for 0.15 s.</summary>
        private static OrbInput Syllables(float t, bool reducedMotion = false) =>
            Voice((int)Math.Floor(t / 0.15f + 1e-4f) % 2 == 0 ? 0.8f : 0.08f, reducedMotion);

        private static List<Snapshot> Run(OrbMotion motion, float seconds, Func<float, OrbInput> input)
        {
            var frames = new List<Snapshot>();
            int count = (int)Math.Round(seconds / FrameTime);
            for (int i = 0; i < count; i++)
            {
                var f = motion.Step(input(i * FrameTime), FrameTime);
                frames.Add(new Snapshot
                {
                    Scale = f.Scale, Glow = f.Glow, Churn = f.Churn, Voice = f.Voice, Flow = f.Flow, Lift = f.Lift,
                    Drift = f.Drift, Light = f.Light, Rings = f.RingCount,
                    Ages = f.RingAge.Take(f.RingCount).ToArray(), Strengths = f.RingStrength.Take(f.RingCount).ToArray()
                });
            }
            return frames;
        }

        private static Snapshot Settled(OrbMotion motion, OrbMood status) => Run(motion, 3f, _ => Silent(status)).Last();

        private static float Mean(IEnumerable<Snapshot> frames, Func<Snapshot, float> pick) => frames.Average(pick);

        [Test]
        public void FloatsAndBreathesAtRestWithNoRings()
        {
            var frames = Run(new OrbMotion(), 8f, _ => Silent());
            foreach (var frame in frames)
            {
                Assert.AreEqual(0, frame.Rings);
                Assert.LessOrEqual(Math.Abs(frame.Scale - 1f), 0.03f);
                Assert.LessOrEqual(Math.Abs(frame.Lift), 0.012f + 1e-6f);
            }
            Assert.Greater(frames.Max(f => f.Lift) - frames.Min(f => f.Lift), 0.02f);
        }

        [Test]
        public void RingsOnSyllablesWhileItSpeaksNeverMoreThanSix()
        {
            var motion = new OrbMotion();
            int emitted = 0;
            var frames = Run(motion, 3f, t => Syllables(t));
            foreach (var frame in frames)
            {
                Assert.LessOrEqual(frame.Rings, OrbMotion.MaxRings);
                emitted += frame.Ages.Count(age => age == 0f);
            }
            // Ten syllables in three seconds; rings at least 0.4 s apart, so about every other syllable rings.
            Assert.GreaterOrEqual(emitted, 5);
            Assert.LessOrEqual(emitted, 9);
            Assert.Greater(frames.Last().Rings, 0);
        }

        [Test]
        public void RingsFadeOutOnceTheVoiceStops()
        {
            var motion = new OrbMotion();
            Run(motion, 1f, t => Syllables(t));
            var after = Run(motion, OrbMotion.RingLife + 0.05f, _ => Silent());
            Assert.AreEqual(0, after.Last().Rings);
            for (int i = 0; i < after[0].Rings; i++)
            {
                Assert.Greater(after[0].Ages[i], 0f);
                Assert.Less(after[0].Ages[i], 1f);
                Assert.Greater(after[0].Strengths[i], 0f);
                Assert.LessOrEqual(after[0].Strengths[i], 1f);
            }
        }

        [Test]
        public void RisesWithASyllableAtOnceAndFallsBackOverATenthOfASecond()
        {
            var motion = new OrbMotion();
            var loud = Run(motion, 0.1f, _ => Voice(1f)).Last();
            Assert.Greater(loud.Voice, 0.9f);
            Assert.Greater(loud.Scale, 1.12f);
            var quiet = Run(motion, 0.1f, _ => Silent(OrbMood.Speaking)).Last();
            Assert.Greater(quiet.Voice, 0.3f);
            Assert.Less(quiet.Voice, 0.7f);
            Assert.Less(Run(motion, 1f, _ => Silent(OrbMood.Speaking)).Last().Voice, 0.01f);
        }

        [Test]
        public void IsBrighterWhileItSpeaksThanAtRest()
        {
            var rest = Run(new OrbMotion(), 4f, _ => Silent()).Skip(120).ToList();
            var motion = new OrbMotion();
            Run(motion, 1f, _ => Voice(0.7f));
            var speaking = Run(motion, 2f, _ => Voice(0.7f));
            Assert.Greater(Mean(speaking, f => f.Glow), Mean(rest, f => f.Glow) + 0.3f);
            Assert.Greater(Mean(speaking, f => f.Light), Mean(rest, f => f.Light));
        }

        [Test]
        public void RacesItsFilamentsWhileThinkingAndBrightensThemWhileListening()
        {
            var idle = new OrbMotion();
            var thinking = new OrbMotion();
            float idleStart = Settled(idle, OrbMood.Idle).Flow;
            float thinkingStart = Settled(thinking, OrbMood.Thinking).Flow;
            float idleFlow = Run(idle, 1f, _ => Silent(OrbMood.Idle)).Last().Flow - idleStart;
            float thinkingFlow = Run(thinking, 1f, _ => Silent(OrbMood.Thinking)).Last().Flow - thinkingStart;
            Assert.Greater(thinkingFlow, 3f * idleFlow);
            Assert.Greater(Settled(new OrbMotion(), OrbMood.Listening).Churn, Settled(new OrbMotion(), OrbMood.Idle).Churn + 0.3f);
        }

        [Test]
        public void UnderReducedMotionItNeitherFloatsNorRingsAndTheGlowStillAnswers()
        {
            var motion = new OrbMotion();
            var rest = Run(motion, 4f, _ => Silent(OrbMood.Idle, true)).Skip(120).ToList();
            foreach (var frame in Run(motion, 2f, t => Syllables(t, true)))
            {
                Assert.AreEqual(0, frame.Rings);
                Assert.AreEqual(0f, frame.Lift);
                Assert.AreEqual(0f, frame.Drift);
                Assert.LessOrEqual(frame.Scale, 1.04f + 1e-6f);
            }
            var speaking = Run(motion, 2f, _ => Voice(0.8f, true));
            Assert.Greater(Mean(speaking, f => f.Glow), Mean(rest, f => f.Glow) + 0.3f);
        }

        [Test]
        public void TakesALongFrameAsOneShortStep()
        {
            var motion = new OrbMotion();
            float before = Settled(motion, OrbMood.Idle).Flow;
            float after = motion.Step(Silent(OrbMood.Thinking), 30f).Flow;
            Assert.LessOrEqual(after - before, OrbMotion.MaxStep * 2f + 1e-6f);
            Assert.Greater(after - before, 0f);
        }

        [Test]
        public void TakesBadReadingsAsSilence()
        {
            var motion = new OrbMotion();
            var frames = Run(motion, 1f, _ => new OrbInput
            {
                Status = OrbMood.Speaking, Speaking = true, Energy = float.NaN, High = float.PositiveInfinity
            });
            foreach (var frame in frames)
            {
                Assert.AreEqual(0f, frame.Voice);
                Assert.AreEqual(0, frame.Rings);
                Assert.IsFalse(float.IsNaN(frame.Glow) || float.IsInfinity(frame.Glow));
            }
            Assert.Greater(motion.Step(Silent(), float.NaN).Scale, 0f);
        }

        [Test]
        public void FlashesAndRingsWhenTouchedAndOnlyFlashesUnderReducedMotion()
        {
            var motion = new OrbMotion();
            float rest = Settled(motion, OrbMood.Idle).Glow;
            motion.Poke();
            var touched = motion.Step(Silent(), FrameTime);
            Assert.AreEqual(1, touched.RingCount);
            Assert.Greater(touched.Glow, rest + 0.4f);

            var calm = new OrbMotion();
            Run(calm, 3f, _ => Silent(OrbMood.Idle, true));
            calm.Poke();
            var calmTouched = calm.Step(Silent(OrbMood.Idle, true), FrameTime);
            Assert.AreEqual(0, calmTouched.RingCount);
            Assert.Greater(calmTouched.Glow, rest + 0.4f);
        }
    }
}
