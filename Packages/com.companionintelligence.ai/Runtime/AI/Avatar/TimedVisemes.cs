using System;
using Companion.AI.Json;

namespace Companion.AI
{
    /// <summary>Oculus mouth targets in the clock of the accompanying WAV, independent of the renderer's frame rate.</summary>
    public sealed class TimedVisemes
    {
        private readonly int[] _shapes;
        private readonly double[] _starts;
        private readonly double[] _ends;

        private TimedVisemes(int count)
        {
            _shapes = new int[count];
            _starts = new double[count];
            _ends = new double[count];
        }

        public int Count => _shapes.Length;
        public double EndSeconds => _ends[Count - 1];

        /// <summary>Reject malformed tracks while retaining plain audio playback and acoustic lip sync.</summary>
        public static TimedVisemes Read(JsonNode timings)
        {
            var shapes = timings?["visemes"];
            var times = timings?["vtimes"];
            var durations = timings?["vdurations"];
            if (shapes == null || !shapes.IsArray || shapes.Count < 1 || shapes.Count > 4096 ||
                times == null || !times.IsArray || times.Count != shapes.Count ||
                durations == null || !durations.IsArray || durations.Count != shapes.Count) return null;
            var track = new TimedVisemes(shapes.Count);
            bool voiced = false;
            for (int i = 0; i < track.Count; i++)
            {
                string id = shapes[i]?.AsString;
                int shape = -1;
                for (int j = 0; j < Visemes.Oculus.Count; j++)
                    if (string.Equals("viseme_" + id, Visemes.Oculus[j], StringComparison.OrdinalIgnoreCase))
                    {
                        shape = j;
                        break;
                    }
                double start = (times[i]?.AsNumber ?? -1) / 1000;
                double duration = (durations[i]?.AsNumber ?? -1) / 1000;
                if (shape < 0 || !(start >= 0) || !(duration > 0) || !(start + duration <= 600) ||
                    (i > 0 && start < track._starts[i - 1])) return null;
                track._shapes[i] = shape;
                track._starts[i] = start;
                track._ends[i] = start + duration;
                voiced |= shape != 0;
            }
            return voiced ? track : null;
        }

        /// <summary>30ms overlap, quicker closures on P/B/M. The caller reuses a 15-element buffer.</summary>
        public void Sample(double seconds, float[] weights)
        {
            Array.Clear(weights, 0, weights.Length);
            if (seconds < 0 || seconds >= EndSeconds) return;
            for (int i = 0; i < Count; i++)
            {
                double start = _starts[i];
                if (start > seconds + .030) break;
                int shape = _shapes[i];
                if (shape == 0) continue;
                double ramp = shape == 1 ? .015 : .030;
                double end = shape == 1 ? Math.Max(_ends[i], start + .035) : _ends[i];
                double value = Math.Min(1, Math.Min(1 + (seconds - start) / ramp, 1 + (end - seconds) / ramp));
                if (value > weights[shape]) weights[shape] = (float)value;
            }
        }
    }
}
