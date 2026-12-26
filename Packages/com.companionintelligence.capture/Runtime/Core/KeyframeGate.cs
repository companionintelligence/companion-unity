using System;

namespace Companion.Capture
{
    /// Why KeyframeGate.Check did or did not let a keyframe through.
    public enum GateDecision
    {
        /// Take a frame now, with the index and epoch the gate hands out.
        Capture,
        /// No session is recording.
        NotRecording,
        /// The last upload has not finished; only one is in flight at a time.
        UploadInFlight,
        /// An upload failed a moment ago; capture waits out UploadPolicy.FailurePauseSeconds.
        Paused,
        /// The session holds as many keyframes as the server takes (MaxKeyframes): finalize it.
        LimitReached,
        /// There is no tracked pose this frame.
        NoPose,
        /// Tracked, but not far enough or long enough from the last keyframe.
        NotDue,
    }

    /// The per-frame decision of the capture loop, without the engine: whether this frame becomes a keyframe, and the
    /// index and epoch it gets. The rules are the Aura scaffold's AuraScanController.Update, which follows the web client
    /// (src/capture/keyframes.ts): one upload in flight, a pause after a failed upload, the server's keyframe limit, the
    /// epoch moving on after a tracking loss, and the keyframe schedule.
    public sealed class KeyframeGate
    {
        private readonly KeyframeSchedule _schedule;
        private readonly TrackingEpochs _epochs = new TrackingEpochs();
        private readonly int _maxKeyframes;
        private readonly float _failurePause;
        private bool _recording;
        private PoseF? _pending;
        private float _pendingTime;
        private int _imageEpoch;
        private double _lastTimestampMs;
        private double? _lastImageSeconds;
        private float _pausedUntil = float.NegativeInfinity;

        public KeyframeGate(KeyframeSchedule schedule, int maxKeyframes = ScanServer.MaxKeyframesPerSession,
                            float failurePauseSeconds = UploadPolicy.FailurePauseSeconds)
        {
            _schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
            if (maxKeyframes <= 0) throw new ArgumentOutOfRangeException(nameof(maxKeyframes));
            if (!(failurePauseSeconds >= 0f)) throw new ArgumentOutOfRangeException(nameof(failurePauseSeconds));
            _maxKeyframes = maxKeyframes;
            _failurePause = failurePauseSeconds;
        }

        /// The index the next keyframe gets.
        public int NextIndex { get; private set; }
        /// The tracking stretch the poses are in.
        public int Epoch => _epochs.Current;
        /// Keyframes the server took, those sent again after waiting on the device included.
        public int Sent { get; private set; }
        /// Keyframes that are not on the server: those waiting on the device to be sent again (Waiting), and those lost.
        public int Failed { get; private set; }
        /// Of Failed, the keyframes kept on the device to be sent again (ScanCapture's KeyframeQueue).
        public int Waiting { get; private set; }
        /// Frames the gate let through that the source could not deliver.
        public int Unavailable { get; private set; }
        public bool IsRecording => _recording;

        /// Starts a session: index 0, epoch 0, no counts, and the next tracked frame is captured.
        public void Begin()
        {
            _recording = true;
            NextIndex = 0;
            Sent = 0;
            Failed = 0;
            Waiting = 0;
            Unavailable = 0;
            _pausedUntil = float.NegativeInfinity;
            _schedule.Reset();
            _epochs.Reset();
            _pending = null;
            _imageEpoch = -1;
            _lastTimestampMs = -1;
            _lastImageSeconds = null;
        }

        /// Stops recording; Check answers NotRecording until the next Begin.
        public void End()
        {
            _recording = false;
        }

        /// The decision for a frame at `now` (seconds, monotonic). `tracked` and `pose` are the frame's pose sample, which
        /// is offered to the epoch tracker whatever the decision, so a loss is seen even while uploads are busy.
        public GateDecision Check(float now, bool uploadInFlight, bool tracked, PoseF pose)
        {
            if (!(now >= 0) || float.IsInfinity(now)) return _recording ? GateDecision.NoPose : GateDecision.NotRecording;
            TrackingVerdict verdict = _epochs.Offer(tracked && PoseMath.IsRigid(pose), pose, now);
            if (verdict == TrackingVerdict.AcceptedAfterLoss || verdict == TrackingVerdict.AcceptedAfterJump)
            {
                // The new stretch may sit in a new coordinate frame, so distances from the last keyframe mean nothing.
                _schedule.Reset();
                _pending = null;
            }

            if (!_recording) return GateDecision.NotRecording;
            if (uploadInFlight) return GateDecision.UploadInFlight;
            if (now < _pausedUntil) return GateDecision.Paused;
            if (NextIndex >= _maxKeyframes) return GateDecision.LimitReached;
            if (verdict == TrackingVerdict.Rejected) return GateDecision.NoPose;
            if (!_schedule.IsDue(now, pose)) return GateDecision.NotDue;
            _pending = pose;
            _pendingTime = now;
            return GateDecision.Capture;
        }

        /// The tracking origin moved (a recentre): the epoch moves on and distances from the last keyframe no longer count,
        /// as after a tracking loss.
        public void OriginChanged(float now)
        {
            _epochs.OriginChanged(now);
            _schedule.Reset();
            _pending = null;
        }

        /// A phone's screen turned (ArCpuImageFrameSource.DisplayTurned): the AR camera's pose turns with it, which is no
        /// tracking discontinuity, so the epoch stays (TrackingEpochs.DisplayTurned). The schedule is left alone: the
        /// pose's turn makes the next keyframe due, and the phone takes it once its hold after the turn is over.
        public void DisplayTurned(float now)
        {
            _epochs.DisplayTurned(now);
        }

        /// The app's clock must advance throughout a session. The image clock can restart within
        /// a new tracking epoch. Neither a dropped callback nor a duplicate uses an index.
        public bool TryTakeImageIndex(int epoch, double timestampMs, double? imageSeconds, out int index)
        {
            index = -1;
            if (!_recording || NextIndex >= _maxKeyframes || epoch != Epoch ||
                !(timestampMs >= 0 && timestampMs > _lastTimestampMs) || double.IsInfinity(timestampMs) ||
                (imageSeconds.HasValue && (!(imageSeconds.Value >= 0) || double.IsInfinity(imageSeconds.Value) ||
                 (epoch == _imageEpoch && imageSeconds <= _lastImageSeconds)))) return false;

            if (epoch != _imageEpoch) _lastImageSeconds = null;
            _imageEpoch = epoch;
            if (imageSeconds.HasValue) _lastImageSeconds = imageSeconds;
            _lastTimestampMs = timestampMs;
            index = TakeIndex();
            return true;
        }

        /// Hands out the index for the frame Check let through. Call once per Capture decision, after the frame was taken.
        public int TakeIndex()
        {
            if (_pending.HasValue) _schedule.Record(_pendingTime, _pending.Value);
            _pending = null;
            return NextIndex++;
        }

        /// Leave the last delivered view in place and retry when the next tracked sample is due.
        public void FrameUnavailable()
        {
            Unavailable++;
            _pending = null;
        }

        public void UploadSucceeded()
        {
            Sent++;
        }

        /// A keyframe failed after its retries: capture pauses, as the web client goes offline for a while.
        public void UploadFailed(float now)
        {
            UploadFailed(now, false);
        }

        /// A keyframe failed after its retries, and <paramref name="kept"/> says whether it waits on the device to be sent
        /// again. Capture pauses either way.
        public void UploadFailed(float now, bool kept)
        {
            Failed++;
            if (kept) Waiting++;
            _pausedUntil = now + _failurePause;
        }

        /// A keyframe kept on the device for a sign-in: its server refused one for want of a sign-in (401, 403), and this
        /// one waits on the device, tried or not, until the person signs in. Capture goes on without the pause: a try with
        /// the same token would be refused the same way, so the walk is kept on the device meanwhile (review of the iOS
        /// clients, 2026-12-02, U-11).
        public void KeptForSignIn()
        {
            Failed++;
            Waiting++;
        }

        /// A keyframe that waited on the device reached the server.
        public void WaitingSent()
        {
            if (Waiting > 0)
            {
                Waiting--;
                Failed--;
            }
            Sent++;
        }

        /// A keyframe that waited on the device will not be sent (the server refused it, or its files are gone): it stays
        /// failed.
        public void WaitingLost()
        {
            if (Waiting > 0) Waiting--;
        }

        /// Sending a keyframe that waited on the device failed again: capture pauses, as after a failed upload.
        public void WaitingFailed(float now)
        {
            _pausedUntil = now + _failurePause;
        }
    }
}
