using System;

namespace Companion.Capture
{
    /// A fixed-size ring of timestamped poses, written once per frame, from which the pose at a camera frame's time is
    /// interpolated: position linearly, rotation by slerp, and never across a gap longer than the limit, so a tracking
    /// dropout is not bridged by a guess. A port of Companion-Scan meta/'s PoseRingBuffer.interpolate. Use it only where
    /// the frame's timestamp and the pose samples are on one clock; otherwise take the pose at the time the frame is read.
    public sealed class PoseHistory
    {
        /// The Quest app's limit: two samples more than 50 ms apart are not interpolated between.
        public const long DefaultMaxGapNs = 50_000_000L;

        private readonly long[] _times;
        private readonly PoseF[] _poses;
        private long _count;

        public PoseHistory(int capacity = 512)
        {
            if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity), "must be at least 2");
            _times = new long[capacity];
            _poses = new PoseF[capacity];
        }

        public int Capacity => _times.Length;
        public int Count => (int)Math.Min(_count, _times.Length);

        /// The newest sample's time, or null when there is none.
        public long? NewestTimeNs => _count == 0 ? (long?)null : _times[Slot(_count - 1)];

        /// Adds a sample. Samples must arrive in increasing time; one that does not is dropped (false).
        public bool Add(long timeNs, PoseF pose)
        {
            if (_count > 0 && timeNs <= _times[Slot(_count - 1)]) return false;
            int slot = Slot(_count);
            _times[slot] = timeNs;
            _poses[slot] = pose;
            _count++;
            return true;
        }

        /// Forgets every sample (a tracking loss, or a new session).
        public void Clear()
        {
            _count = 0;
        }

        /// The pose at `timeNs`. False when the time is outside the history, or the samples either side are more than
        /// `maxGapNs` apart.
        public bool TryGetAt(long timeNs, out PoseF pose, long maxGapNs = DefaultMaxGapNs)
        {
            pose = default;
            if (_count == 0) return false;
            long oldest = Math.Max(0, _count - _times.Length);
            long newest = _count - 1;
            long tOld = _times[Slot(oldest)];
            long tNew = _times[Slot(newest)];
            if (timeNs < tOld || timeNs > tNew) return false;
            if (timeNs == tNew)
            {
                pose = _poses[Slot(newest)];
                return true;
            }

            long lo = oldest;
            long hi = newest;
            while (hi - lo > 1)
            {
                long mid = (lo + hi) >> 1;
                if (_times[Slot(mid)] <= timeNs) lo = mid;
                else hi = mid;
            }
            long t0 = _times[Slot(lo)];
            long t1 = _times[Slot(hi)];
            if (timeNs == t0)
            {
                pose = _poses[Slot(lo)];
                return true;
            }
            if (t1 - t0 > maxGapNs) return false;
            double alpha = (double)(timeNs - t0) / (t1 - t0);
            pose = PoseMath.Interpolate(_poses[Slot(lo)], _poses[Slot(hi)], alpha);
            return true;
        }

        private int Slot(long sequence)
        {
            return (int)(sequence % _times.Length);
        }
    }
}
