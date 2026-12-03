using System;

namespace Companion.Perception.Detection
{
    /// <summary>
    /// Which keyframes the detector looks at where keyframes carry a depth map (a phone or tablet): one whose map is
    /// measured, so what it finds there is placed from what the camera saw (<see cref="DepthPlacement"/>). ARCore's depth
    /// starts with the scan, and its first maps hold no measurements. On a Galaxy Tab S9 Ultra the first measured map came
    /// 2 to 5 s after Start in one scan and 9 to 10 s in another, and the detector, which always looked at the first
    /// keyframe, placed that picture's tags on planes or at a guessed distance. So while the keyframe on offer has a map
    /// less than <see cref="DepthPlacement.MinMeasuredShare"/> measured, the detector waits for the next one, for at most
    /// <see cref="MaxWaitSeconds"/>; then it takes the keyframe on offer without. Only the detector waits: the scan takes
    /// and sends its keyframes as before. Where no depth is expected (a headset, an iPhone, a scan kept on the device),
    /// the detector never waits.
    /// </summary>
    public sealed class DetectorDepthWait
    {
        /// <summary>
        /// How long, at most, the detector waits for a keyframe with a measured map, seconds, counted from the first
        /// keyframe it passed over: longer than the slowest start seen on the tablet, about 10 s after Start.
        /// </summary>
        public const float MaxWaitSeconds = 15f;

        private readonly float _maxWait;
        private float _since = float.NaN;
        private int _passedOver;

        public DetectorDepthWait(float maxWaitSeconds = MaxWaitSeconds)
        {
            if (!(maxWaitSeconds >= 0f)) throw new ArgumentOutOfRangeException(nameof(maxWaitSeconds));
            _maxWait = maxWaitSeconds;
        }

        /// <summary>How many keyframes the detector passed over for want of depth before its last look.</summary>
        public int PassedOver { get; private set; }

        /// <summary>How long the detector had waited at its last look, seconds: 0 when it did not wait.</summary>
        public float Waited { get; private set; }

        /// <summary>Whether the last look went without depth because the wait ran out.</summary>
        public bool RanOut { get; private set; }

        /// <summary>A new session: nothing is waited for, and nothing was.</summary>
        public void Reset()
        {
            _since = float.NaN;
            _passedOver = 0;
            PassedOver = 0;
            Waited = 0f;
            RanOut = false;
        }

        /// <summary>
        /// Whether the detector, free to look, looks at the keyframe on offer at <paramref name="now"/> (seconds,
        /// monotonic). <paramref name="depthExpected"/> says whether keyframes here carry depth, and
        /// <paramref name="measuredShare"/> how much of this keyframe's map holds a measurement, 0 to 1 (0 with no map).
        /// Ask only when the detector could look, so the wait counts from the first keyframe it passed over.
        /// </summary>
        public bool ShouldLook(float now, bool depthExpected, double measuredShare)
        {
            if (!depthExpected || measuredShare >= DepthPlacement.MinMeasuredShare || _maxWait <= 0f)
            {
                Look(now, false);
                return true;
            }
            if (float.IsNaN(_since)) _since = now;
            if (now - _since >= _maxWait)
            {
                Look(now, true);
                return true;
            }
            _passedOver++;
            return false;
        }

        private void Look(float now, bool ranOut)
        {
            PassedOver = _passedOver;
            Waited = float.IsNaN(_since) ? 0f : now - _since;
            RanOut = ranOut;
            _since = float.NaN;
            _passedOver = 0;
        }
    }
}
