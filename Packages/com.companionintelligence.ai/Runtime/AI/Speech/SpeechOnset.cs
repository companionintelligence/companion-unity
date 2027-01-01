using System;

namespace Companion.AI
{
    /// <summary>
    /// One load hint per recording after two consecutive 20 ms windows above the energy floor.
    /// Only inspects samples the microphone has written. Never trims or ends the recording.
    /// </summary>
    public sealed class SpeechOnset
    {
        private const float Floor = 0.012f;
        private readonly int _frames;
        private int _loud;

        public SpeechOnset(int frequency, int channels)
        {
            if (frequency < 50) throw new ArgumentOutOfRangeException(nameof(frequency));
            if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
            _frames = frequency / 50;
            Window = new float[checked(_frames * channels)];
        }

        public float[] Window { get; }
        public int Offset { get; private set; }
        public bool Available(int writtenFrames) => _loud < 2 && writtenFrames - Offset >= _frames;

        /// <summary>Consume one filled window of interleaved samples, advancing by frames, not samples.</summary>
        public bool Advance()
        {
            if (_loud == 2) return false;
            float energy = 0;
            foreach (float sample in Window) energy += sample * sample;
            Offset += _frames;
            _loud = energy >= Window.Length * Floor * Floor ? _loud + 1 : 0;
            return _loud == 2;
        }
    }
}
