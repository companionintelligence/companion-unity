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
    /// epoch again. Times are seconds on one monotonic clock.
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

        private bool _trackedBefore;
        private bool _lostSinceLastAccepted;
        private bool _hasLast;
        private PoseF _last;
        private double _lastTime;
        private bool _hasChange;
        private double _lastChange;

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
            else if (_hasLast && IsJump(_last, pose, timeSeconds - _lastTime) &&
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

        /// True when two poses `dtSeconds` apart differ by more than a head moves in that time.
        public static bool IsJump(PoseF previous, PoseF next, double dtSeconds)
        {
            if (!(dtSeconds > 0) || dtSeconds > JumpWindowSeconds) return false;
            if (PoseMath.DistanceMetres(previous, next) > JumpMetres) return true;
            return PoseMath.AngleDegrees(previous, next) > JumpDegrees;
        }

        private void Bump(double timeSeconds)
        {
            Current++;
            _hasChange = true;
            _lastChange = timeSeconds;
        }
    }
}
