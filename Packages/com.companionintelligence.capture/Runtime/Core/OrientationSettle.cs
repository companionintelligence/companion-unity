using System;

namespace Companion.Capture
{
    /// Holds keyframes back for a moment after a phone turns. A phone's keyframe pairs a picture turned upright for the
    /// screen's orientation (FrameOrientation.CpuImageRotationDegrees) with the AR camera's pose, and both follow the
    /// orientation, but they need not take a new one on the same frame: a keyframe taken while the phone turns could pair
    /// a picture turned one way with a pose turned the other. The Scan app turns with the phone (portrait and both
    /// landscapes), so no keyframe is taken from the moment the orientation changes until SettleSeconds later.
    ///
    /// Pure, with the clock passed in: the frame source offers it the orientation every frame (ArCpuImageFrameSource).
    public sealed class OrientationSettle
    {
        /// How long after a turn keyframes wait, seconds. Not measured: device check 2 (the package README) shows whether
        /// a keyframe right after it still pairs the two orientations.
        public const double DefaultSeconds = 0.5;

        private bool _seen;
        private DisplayOrientation _orientation;
        private double _changedAt = double.NegativeInfinity;

        public OrientationSettle(double settleSeconds = DefaultSeconds)
        {
            if (!(settleSeconds >= 0) || double.IsInfinity(settleSeconds)) throw new ArgumentOutOfRangeException(nameof(settleSeconds));
            SettleSeconds = settleSeconds;
        }

        public double SettleSeconds { get; }

        /// The orientation last offered, or null before the first.
        public DisplayOrientation? Orientation => _seen ? _orientation : (DisplayOrientation?)null;

        /// Notes the orientation the screen has at `now` (seconds on a monotonic clock) and says whether a keyframe may be
        /// taken: not from the moment it changes until SettleSeconds later. The first orientation offered counts as
        /// settled: the phone was held that way before the scan began.
        public bool Offer(DisplayOrientation orientation, double now)
        {
            if (!_seen)
            {
                _seen = true;
                _orientation = orientation;
            }
            else if (orientation != _orientation)
            {
                _orientation = orientation;
                _changedAt = now;
            }
            return IsSettled(now);
        }

        /// Whether a keyframe may be taken at `now`, without offering a new orientation.
        public bool IsSettled(double now)
        {
            return now - _changedAt >= SettleSeconds;
        }
    }
}
