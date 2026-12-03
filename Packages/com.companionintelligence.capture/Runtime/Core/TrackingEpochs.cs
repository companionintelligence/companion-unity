using System;

namespace Companion.Capture
{
    /// What TrackingEpochs made of a pose sample.
    public enum TrackingVerdict
    {
        /// Tracked; usable.
        Accepted,
        /// Tracked again after a loss; usable, and the epoch moved on.
        AcceptedAfterLoss,
        /// Tracked, but further from the last sample than a head or phone moves in that time; usable, and the epoch moved on.
        AcceptedAfterJump,
        /// Not tracked, or not a usable pose.
        Rejected,
    }

    /// The keyframe `epoch`: which stretch of tracking a pose is in. Frames of one session with different epochs may not
    /// share one coordinate frame, and the server treats them so (server/register/session_priors.ts picks one epoch).
    ///
    /// The epoch moves on when tracking comes back after a loss (the web client's tracking reset, src/ar/frame-epoch.ts),
    /// and when two tracked samples less than 100 ms apart differ by more than 0.30 m or 25°, faster than a head moves:
    /// the Quest app's EpochTracker and the Aura probe's TrackingGate (Companion-Scan meta/ and android-xr/probe), with
    /// their numbers. A jump within 500 ms of the last change is the same discontinuity settling, so it does not move the
    /// epoch again. A phone's screen turning turns its AR camera's pose with it, which is no discontinuity: for a moment
    /// after one only a jump in position counts (DisplayTurned). Times are seconds on one monotonic clock.
    public sealed class TrackingEpochs
    {
        /// Only samples less than this far apart are compared for a jump.
        public const double JumpWindowSeconds = 0.100;
        /// The web's FRAME_JUMP_TRANSLATION_M.
        public const double JumpMetres = 0.30;
        /// A device number, not the web's 8° of predicted yaw: raw poses one display frame apart.
        public const double JumpDegrees = 25.0;
        /// The web's FRAME_JUMP_REFRACTORY_MS.
        public const double RefractorySeconds = 0.500;
        /// How long after a phone's screen turns only a jump in position moves the epoch on: the hold in which the phone
        /// takes no keyframe anyway.
        public const double DisplayTurnSeconds = OrientationSettle.DefaultSeconds;

        private bool _trackedBefore;
        private bool _lostSinceLastAccepted;
        private bool _hasLast;
        private PoseF _last;
        private double _lastTime;
        private bool _hasChange;
        private double _lastChange;
        private double _displayTurnUntil = double.NegativeInfinity;

        /// The current epoch: 0 until the first discontinuity.
        public int Current { get; private set; }

        /// Starts again at epoch 0, as at the start of a session.
        public void Reset()
        {
            Current = 0;
            _trackedBefore = false;
            _lostSinceLastAccepted = false;
            _hasLast = false;
            _hasChange = false;
            _displayTurnUntil = double.NegativeInfinity;
        }

        /// Takes one pose sample at `timeSeconds`.
        public TrackingVerdict Offer(bool tracked, PoseF pose, double timeSeconds)
        {
            if (!tracked || !PoseMath.IsUsable(pose))
            {
                if (_trackedBefore) _lostSinceLastAccepted = true;
                return TrackingVerdict.Rejected;
            }

            TrackingVerdict verdict = TrackingVerdict.Accepted;
            if (_lostSinceLastAccepted)
            {
                Bump(timeSeconds);
                verdict = TrackingVerdict.AcceptedAfterLoss;
            }
            else if (_hasLast && Jumped(pose, timeSeconds) &&
                     !(_hasChange && timeSeconds - _lastChange < RefractorySeconds))
            {
                Bump(timeSeconds);
                verdict = TrackingVerdict.AcceptedAfterJump;
            }

            _trackedBefore = true;
            _lostSinceLastAccepted = false;
            _hasLast = true;
            _last = pose;
            _lastTime = timeSeconds;
            return verdict;
        }

        /// The runtime moved the tracking origin (the person recentred, or the headset re-localised): poses after this
        /// are in another frame, so the epoch moves on, and the next sample is not compared with one from before.
        public void OriginChanged(double timeSeconds)
        {
            Bump(timeSeconds);
            _hasLast = false;
            _lostSinceLastAccepted = false;
        }

        /// A phone's screen turned at `timeSeconds`, portrait to landscape or back. AR Foundation hands the screen's
        /// orientation to the runtime, and the AR camera's pose it gives back turns with the screen: a quarter or half turn
        /// about the view axis from one frame to the next, though the phone did not move, which IsJump would take for a
        /// discontinuity. For DisplayTurnSeconds after it, only a jump in position moves the epoch on. Read from AR
        /// Foundation's code, not yet seen on a phone: the package README's device check 2 looks for it.
        public void DisplayTurned(double timeSeconds)
        {
            _displayTurnUntil = timeSeconds + DisplayTurnSeconds;
        }

        /// True when two poses `dtSeconds` apart differ by more than a head moves in that time.
        public static bool IsJump(PoseF previous, PoseF next, double dtSeconds)
        {
            if (!(dtSeconds > 0) || dtSeconds > JumpWindowSeconds) return false;
            if (PoseMath.DistanceMetres(previous, next) > JumpMetres) return true;
            return PoseMath.AngleDegrees(previous, next) > JumpDegrees;
        }

        // Whether `pose` at `timeSeconds` jumped from the last sample: IsJump, or in position only while a display turn is
        // fresh.
        private bool Jumped(PoseF pose, double timeSeconds)
        {
            double dt = timeSeconds - _lastTime;
            if (timeSeconds >= _displayTurnUntil) return IsJump(_last, pose, dt);
            return dt > 0 && dt <= JumpWindowSeconds && PoseMath.DistanceMetres(_last, pose) > JumpMetres;
        }

        private void Bump(double timeSeconds)
        {
            Current++;
            _hasChange = true;
            _lastChange = timeSeconds;
        }
    }
}
