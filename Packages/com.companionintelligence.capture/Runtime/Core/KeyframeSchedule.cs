using System;

namespace Companion.Capture
{
    /// Decides when a keyframe is worth sending: at most one per MinIntervalSeconds, and then only when the device has moved
    /// or turned enough, or when MaxIntervalSeconds has passed. The defaults are the web client's (1.2 s, 0.30 m, 20 degrees,
    /// Companion-Scan src/capture/keyframes.ts), and there is no maximum interval by default, as the web client has none.
    public sealed class KeyframeSchedule
    {
        private readonly float _minInterval;
        private readonly float _maxInterval;
        private readonly float _minMove;
        private readonly float _minTurnDegrees;
        private bool _hasLast;
        private float _lastTime;
        private PoseF _last;

        public KeyframeSchedule(float minIntervalSeconds = 1.2f, float maxIntervalSeconds = float.PositiveInfinity,
                                float minMoveMetres = 0.30f, float minTurnDegrees = 20f)
        {
            if (!(minIntervalSeconds >= 0f)) throw new ArgumentOutOfRangeException(nameof(minIntervalSeconds));
            if (!(maxIntervalSeconds >= minIntervalSeconds)) throw new ArgumentOutOfRangeException(nameof(maxIntervalSeconds));
            if (!(minMoveMetres >= 0f)) throw new ArgumentOutOfRangeException(nameof(minMoveMetres));
            if (!(minTurnDegrees >= 0f)) throw new ArgumentOutOfRangeException(nameof(minTurnDegrees));
            _minInterval = minIntervalSeconds;
            _maxInterval = maxIntervalSeconds;
            _minMove = minMoveMetres;
            _minTurnDegrees = minTurnDegrees;
        }

        /// Whether to capture a frame at `time` (seconds on a monotonic clock) with `pose`. When it returns true, the frame
        /// is remembered as the last one. A caller that then fails to capture should call Reset.
        public bool ShouldCapture(float time, PoseF pose)
        {
            if (!_hasLast) return Record(time, pose);
            float elapsed = time - _lastTime;
            if (elapsed < _minInterval) return false;
            if (elapsed >= _maxInterval) return Record(time, pose);
            if (DistanceMetres(pose, _last) >= _minMove || AngleDegrees(pose, _last) >= _minTurnDegrees)
            {
                return Record(time, pose);
            }
            return false;
        }

        /// Forgets the last frame, so the next call captures. Called at the start of each session.
        public void Reset()
        {
            _hasLast = false;
        }

        private bool Record(float time, PoseF pose)
        {
            _hasLast = true;
            _lastTime = time;
            _last = pose;
            return true;
        }

        public static float DistanceMetres(PoseF a, PoseF b)
        {
            return PoseMath.DistanceMetres(a, b);
        }

        public static float AngleDegrees(PoseF a, PoseF b)
        {
            return PoseMath.AngleDegrees(a, b);
        }
    }
}
