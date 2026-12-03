using System;

namespace Companion.Capture
{
    /// Where ArCpuImageFrameSource has AR Foundation convert a camera image to RGBA: off the main thread
    /// (XRCpuImage.ConvertAsync, collected at a later Pump) while that works, else on it (XRCpuImage.Convert) for the
    /// rest of the scan. Pure, with the clock passed in.
    ///
    /// - A runtime without ConvertAsync (it throws NotSupportedException) converts on the main thread from the first
    ///   keyframe.
    /// - A conversion that fails, takes longer than TimeoutSeconds, or gives data that cannot be read drops its
    ///   keyframe. FailuresToFallBack of those in a row move the conversion to the main thread; one that works starts the
    ///   count again. One is not enough: an AR session interruption can fail a conversion, and a scan that gave up on
    ///   ConvertAsync for it would convert on the main thread to its end.
    /// - A conversion's time is counted at each Pump, and a gap of more than MaxStepSeconds between two counts as
    ///   MaxStepSeconds: Unity's clock goes on while the app is suspended or stalls, and that time is not the
    ///   conversion's.
    public sealed class ConversionPolicy
    {
        /// Failed conversions in a row after which images are converted on the main thread.
        public const int DefaultFailuresToFallBack = 3;
        /// How long a conversion may take before its keyframe is dropped, seconds of the app's running time.
        public const double DefaultTimeoutSeconds = 2.0;
        /// The most one Pump adds to a conversion's time, seconds: a quarter of a second, several frames even at a slow
        /// frame rate.
        public const double MaxStepSeconds = 0.25;

        private bool _running;
        private double _age;
        private double _lastSeen;

        public ConversionPolicy(int failuresToFallBack = DefaultFailuresToFallBack, double timeoutSeconds = DefaultTimeoutSeconds)
        {
            if (failuresToFallBack < 1) throw new ArgumentOutOfRangeException(nameof(failuresToFallBack));
            if (!(timeoutSeconds > 0) || double.IsInfinity(timeoutSeconds)) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
            FailuresToFallBack = failuresToFallBack;
            TimeoutSeconds = timeoutSeconds;
        }

        public int FailuresToFallBack { get; }
        public double TimeoutSeconds { get; }

        /// True while images are converted off the main thread.
        public bool OffMainThread { get; private set; } = true;

        /// The conversions that failed since the last one that worked.
        public int FailuresInARow { get; private set; }

        /// The time the conversion in flight has taken so far, as TimedOut counts it; 0 when none is in flight.
        public double Age => _running ? _age : 0;

        /// A conversion off the main thread started at `now`, seconds on a monotonic clock.
        public void Started(double now)
        {
            _running = true;
            _age = 0;
            _lastSeen = now;
        }

        /// Whether the conversion in flight has taken longer than TimeoutSeconds by `now`. Call it at each Pump while the
        /// conversion is not done: each call adds the time since the last, up to MaxStepSeconds.
        public bool TimedOut(double now)
        {
            if (!_running) return false;
            double step = now - _lastSeen;
            _lastSeen = now;
            if (step > 0) _age += Math.Min(step, MaxStepSeconds);
            return _age >= TimeoutSeconds;
        }

        /// The conversion gave its image: the failures start again from none.
        public void Succeeded()
        {
            _running = false;
            FailuresInARow = 0;
        }

        /// The conversion failed, took too long, or its data could not be read, and its keyframe is dropped. True when
        /// this failure moves the conversion to the main thread: the FailuresToFallBack-th in a row.
        public bool Failed()
        {
            _running = false;
            FailuresInARow++;
            if (!OffMainThread || FailuresInARow < FailuresToFallBack) return false;
            OffMainThread = false;
            return true;
        }

        /// The runtime has no conversion off the main thread: images are converted on it from now on. True when this
        /// moved it there.
        public bool NotSupported()
        {
            _running = false;
            if (!OffMainThread) return false;
            OffMainThread = false;
            return true;
        }
    }
}
