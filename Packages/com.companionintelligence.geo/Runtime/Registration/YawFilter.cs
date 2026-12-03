using System;

namespace Companion.Geo.Registration
{
    /// <summary>
    /// A one-state Kalman filter on a circle, for a yaw in degrees: each measurement moves the estimate by the gain
    /// times the shortest turn to it, and the variance grows with time between them (a tracking frame's yaw drifts, and
    /// a compass's bias wanders). A measurement more than <see cref="GateSigmas"/> standard deviations away is refused,
    /// unless refusals keep coming: then the filter starts again from the measurement, since its own estimate is the
    /// likelier one to be wrong.
    /// </summary>
    public sealed class YawFilter
    {
        private double _yawDeg;
        private double _varianceDeg2;
        private double _timeS;
        private int _refusals;

        /// <summary>How fast the variance grows between measurements, deg^2 per second.</summary>
        public double ProcessNoiseDeg2PerS { get; set; } = 0.02;

        /// <summary>A measurement further away than this many standard deviations is refused.</summary>
        public double GateSigmas { get; set; } = 3;

        /// <summary>After this many refusals in a row the filter restarts from the next measurement.</summary>
        public int RestartAfterRefusals { get; set; } = 15;

        public bool HasValue { get; private set; }

        /// <summary>The estimate, [-180, 180).</summary>
        public double YawDeg => _yawDeg;

        public double SigmaDeg => HasValue ? Math.Sqrt(_varianceDeg2) : double.PositiveInfinity;

        /// <summary>
        /// The sigma of the last measurement taken, degrees. <see cref="SigmaDeg"/> shrinks as if measurements were
        /// independent, but a compass's share most of their error (the local field, its calibration), so against an
        /// independent north such as an aim the estimate is worth no more than one of them.
        /// </summary>
        public double LastMeasurementSigmaDeg { get; private set; } = double.PositiveInfinity;

        /// <summary>Accepted and refused measurements since the last reset, for diagnostics.</summary>
        public int Accepted { get; private set; }
        public int Refused { get; private set; }

        public void Reset()
        {
            HasValue = false;
            _refusals = 0;
            Accepted = 0;
            Refused = 0;
            LastMeasurementSigmaDeg = double.PositiveInfinity;
        }

        /// <summary>The variance at a later time, without a measurement.</summary>
        public double SigmaAt(double timeS)
        {
            if (!HasValue) return double.PositiveInfinity;
            double dt = Math.Max(0, timeS - _timeS);
            return Math.Sqrt(_varianceDeg2 + ProcessNoiseDeg2PerS * dt);
        }

        /// <summary>Takes a measurement; returns false when it was refused.</summary>
        public bool Update(double measuredDeg, double sigmaDeg, double timeS)
        {
            if (double.IsNaN(measuredDeg) || double.IsInfinity(measuredDeg) || !(sigmaDeg > 0) || double.IsInfinity(sigmaDeg))
            {
                return false;
            }
            double r = sigmaDeg * sigmaDeg;
            if (!HasValue)
            {
                Start(measuredDeg, sigmaDeg, timeS);
                return true;
            }

            double p = _varianceDeg2 + ProcessNoiseDeg2PerS * Math.Max(0, timeS - _timeS);
            double innovation = Angles.Delta(_yawDeg, measuredDeg);
            if (Math.Abs(innovation) > GateSigmas * Math.Sqrt(p + r))
            {
                _refusals++;
                Refused++;
                if (_refusals >= RestartAfterRefusals)
                {
                    Start(measuredDeg, sigmaDeg, timeS);
                    return true;
                }
                return false;
            }

            double k = p / (p + r);
            _yawDeg = Angles.Wrap180(_yawDeg + k * innovation);
            _varianceDeg2 = (1 - k) * p;
            _timeS = Math.Max(_timeS, timeS);
            _refusals = 0;
            LastMeasurementSigmaDeg = sigmaDeg;
            Accepted++;
            return true;
        }

        private void Start(double yawDeg, double sigmaDeg, double timeS)
        {
            _yawDeg = Angles.Wrap180(yawDeg);
            _varianceDeg2 = sigmaDeg * sigmaDeg;
            LastMeasurementSigmaDeg = sigmaDeg;
            _timeS = timeS;
            _refusals = 0;
            HasValue = true;
            Accepted++;
        }
    }
}
