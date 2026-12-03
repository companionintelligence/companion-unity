using System;

namespace Companion.Capture
{
    /// Where the step at the start of a scan stands (DepthStartStep).
    public enum DepthStepState
    {
        /// No step: no scan records, or its keyframes carry no depth (a headset, an iPhone, a scan kept on the device).
        None,
        /// The person is asked to move the device slowly from side to side while ARCore's depth is measured.
        Moving,
        /// Depth is measured: tags are placed from it.
        Ready,
        /// No measured depth after DepthStartStep.SlowAfterSeconds. The scan goes on, and the step still watches for it.
        Slow,
    }

    /// The step at the start of a scan on a phone or tablet: the person moves the device slowly from side to side until
    /// ARCore's depth covers enough of the view (FrameDepth.ReadyShare). ARCore works depth out from the camera's motion,
    /// so a device held still gets none: on a Galaxy Tab S9 Ultra the first measured map came 2 to 10 s after Start. The
    /// scan records meanwhile, and only the detector waits for depth (DetectorDepthWait, in the perception package). After
    /// SlowAfterSeconds without it the step says depth is slow here, and still turns Ready if depth comes later.
    public sealed class DepthStartStep
    {
        /// How long the step asks for movement before it says depth is slow here, seconds: the detector's own limit.
        public const float SlowAfterSeconds = 15f;

        private float _startedAt = float.NaN;

        public DepthStepState State { get; private set; } = DepthStepState.None;

        /// How much of the newest depth map was measured when the step last looked, 0 to 1.
        public double Share { get; private set; }

        /// How long after Begin depth was measured, seconds; NaN until it is.
        public float ReadyAfter { get; private set; } = float.NaN;

        /// Whether the step still watches the depth: Moving or Slow.
        public bool Watching => State == DepthStepState.Moving || State == DepthStepState.Slow;

        /// A scan starts at <paramref name="now"/> (seconds, monotonic): the step runs where its keyframes should carry
        /// depth, and not otherwise.
        public void Begin(float now, bool depthExpected)
        {
            State = depthExpected ? DepthStepState.Moving : DepthStepState.None;
            Share = 0;
            ReadyAfter = float.NaN;
            _startedAt = now;
        }

        /// The newest depth map's measured share at <paramref name="now"/>, 0 to 1 (0 with no map). True when the state
        /// changed.
        public bool Observe(float now, double measuredShare)
        {
            if (!Watching) return false;
            Share = double.IsNaN(measuredShare) ? 0 : Math.Max(0, Math.Min(1, measuredShare));
            if (Share >= FrameDepth.ReadyShare)
            {
                State = DepthStepState.Ready;
                ReadyAfter = now - _startedAt;
                return true;
            }
            if (State == DepthStepState.Moving && now - _startedAt >= SlowAfterSeconds)
            {
                State = DepthStepState.Slow;
                return true;
            }
            return false;
        }

        /// The scan ended: no step.
        public void End()
        {
            State = DepthStepState.None;
        }
    }
}
