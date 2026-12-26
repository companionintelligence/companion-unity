// The capture loop without the engine: the keyframe gate (the Aura scaffold's Update rules), tracking epochs (the Quest
// app's EpochTracker and the probe's TrackingGate), and the pose history frames are paired with.

using System;
using NUnit.Framework;
using static Companion.Capture.Tests.TestMath;

namespace Companion.Capture.Tests
{
    public class KeyframeGateTests
    {
        private static KeyframeGate Recording(int maxKeyframes = 2000)
        {
            var gate = new KeyframeGate(new KeyframeSchedule(), maxKeyframes);
            gate.Begin();
            return gate;
        }

        [Test]
        public void BeforeBegin_NothingIsRecording()
        {
            var gate = new KeyframeGate(new KeyframeSchedule());
            Assert.AreEqual(GateDecision.NotRecording, gate.Check(0f, false, true, Still()));
        }

        [Test]
        public void TheFirstTrackedFrame_IsCaptured_WithIndexZeroAndEpochZero()
        {
            KeyframeGate gate = Recording();
            Assert.AreEqual(GateDecision.Capture, gate.Check(0f, false, true, Still()));
            Assert.AreEqual(0, gate.TakeIndex());
            Assert.AreEqual(0, gate.Epoch);
            Assert.AreEqual(1, gate.NextIndex);
        }

        [Test]
        public void WhileAnUploadIsInFlight_NothingIsCaptured()
        {
            KeyframeGate gate = Recording();
            Assert.AreEqual(GateDecision.UploadInFlight, gate.Check(0f, true, true, Still()));
            Assert.AreEqual(GateDecision.Capture, gate.Check(0.1f, false, true, Still()), "it captures once the upload is done");
        }

        [Test]
        public void WithoutATrackedPose_NothingIsCaptured()
        {
            KeyframeGate gate = Recording();
            Assert.AreEqual(GateDecision.NoPose, gate.Check(0f, false, false, Still()));
            Assert.AreEqual(GateDecision.NoPose, gate.Check(0.1f, false, true, new PoseF(float.NaN, 0, 0, 0, 0, 0, 1)), "a NaN pose is no pose");
        }

        [Test]
        public void AfterAKeyframe_TheScheduleDecides()
        {
            KeyframeGate gate = Recording();
            Assert.AreEqual(GateDecision.Capture, gate.Check(0f, false, true, Still()));
            gate.TakeIndex();
            Assert.AreEqual(GateDecision.NotDue, gate.Check(0.5f, false, true, At(1f, 0, 0)), "inside 1.2 s");
            Assert.AreEqual(GateDecision.NotDue, gate.Check(1.3f, false, true, At(0.1f, 0, 0)), "under 0.30 m");
            Assert.AreEqual(GateDecision.Capture, gate.Check(1.4f, false, true, At(0.4f, 0, 0)));
            Assert.AreEqual(1, gate.TakeIndex());
        }

        [Test]
        public void AFailedUpload_PausesCaptureForTenSeconds()
        {
            KeyframeGate gate = Recording();
            gate.Check(0f, false, true, Still());
            gate.TakeIndex();
            gate.UploadFailed(1f);
            Assert.AreEqual(1, gate.Failed);
            Assert.AreEqual(GateDecision.Paused, gate.Check(5f, false, true, At(5f, 0, 0)));
            Assert.AreEqual(GateDecision.Paused, gate.Check(10.9f, false, true, At(5f, 0, 0)));
            Assert.AreEqual(GateDecision.Capture, gate.Check(11f, false, true, At(5f, 0, 0)), "and resumes when the pause is over");
        }

        // A keyframe whose upload failed is kept on the device and sent again (review 2026-12-02, U-12): it counts as
        // failed while it waits, and as sent once the server has it.

        [Test]
        public void AKeyframeKeptOnTheDevice_Waits_AndCountsAsSentOnceTheServerHasIt()
        {
            KeyframeGate gate = Recording();
            gate.Check(0f, false, true, Still());
            gate.TakeIndex();
            gate.UploadFailed(1f, true);
            gate.UploadFailed(1f, false);
            Assert.AreEqual(2, gate.Failed);
            Assert.AreEqual(1, gate.Waiting, "only the kept one waits");
            Assert.AreEqual(GateDecision.Paused, gate.Check(5f, false, true, At(5f, 0, 0)), "a kept keyframe pauses capture too");

            gate.WaitingSent();
            Assert.AreEqual(0, gate.Waiting);
            Assert.AreEqual(1, gate.Failed, "the one dropped is still lost");
            Assert.AreEqual(1, gate.Sent);
        }

        [Test]
        public void AKeyframeThatWaitedAndIsRefused_StaysFailed()
        {
            KeyframeGate gate = Recording();
            gate.UploadFailed(0f, true);
            gate.WaitingLost();
            Assert.AreEqual(0, gate.Waiting);
            Assert.AreEqual(1, gate.Failed);
            Assert.AreEqual(0, gate.Sent);
            gate.WaitingLost();
            Assert.AreEqual(0, gate.Waiting, "never below none");
        }

        [Test]
        public void AKeyframeFromAnEarlierRun_SentNow_CountsOnlyAsSent()
        {
            // The app was relaunched: what waited was counted by the run before.
            KeyframeGate gate = Recording();
            gate.WaitingSent();
            Assert.AreEqual(1, gate.Sent);
            Assert.AreEqual(0, gate.Failed);
            Assert.AreEqual(0, gate.Waiting);
        }

        [Test]
        public void SendingAKeptKeyframeFailingAgain_PausesCapture_AndChangesNoCount()
        {
            KeyframeGate gate = Recording();
            gate.Check(0f, false, true, Still());
            gate.TakeIndex();
            gate.UploadFailed(0f, true);
            Assert.AreEqual(GateDecision.Capture, gate.Check(10f, false, true, At(5f, 0, 0)));
            gate.TakeIndex();
            gate.WaitingFailed(10.5f);
            Assert.AreEqual(GateDecision.Paused, gate.Check(20.4f, false, true, At(10f, 0, 0)));
            Assert.AreEqual(GateDecision.Capture, gate.Check(20.5f, false, true, At(10f, 0, 0)));
            Assert.AreEqual(1, gate.Failed);
            Assert.AreEqual(1, gate.Waiting);
        }

        [Test]
        public void AKeyframeKeptForASignIn_Waits_WithoutPausingCapture()
        {
            // A 401 while recording paused capture for ten seconds at each keyframe (review 2026-12-02, U-11). Kept for a
            // sign-in, a keyframe waits like any kept one, and the walk goes on.
            KeyframeGate gate = Recording();
            gate.Check(0f, false, true, Still());
            gate.TakeIndex();
            gate.KeptForSignIn();
            Assert.AreEqual(1, gate.Failed);
            Assert.AreEqual(1, gate.Waiting);
            Assert.AreEqual(GateDecision.Capture, gate.Check(1.4f, false, true, At(0.4f, 0, 0)), "no pause: the schedule decides");

            gate.WaitingSent();
            Assert.AreEqual(0, gate.Waiting);
            Assert.AreEqual(0, gate.Failed);
            Assert.AreEqual(1, gate.Sent, "sent once signed in");
        }

        [Test]
        public void TheServersLimit_StopsCapture()
        {
            KeyframeGate gate = Recording(maxKeyframes: 2);
            gate.Check(0f, false, true, Still());
            gate.TakeIndex();
            gate.Check(2f, false, true, At(1, 0, 0));
            gate.TakeIndex();
            Assert.AreEqual(GateDecision.LimitReached, gate.Check(4f, false, true, At(2, 0, 0)));
        }

        [Test]
        public void TheDefaultLimit_IsTheServers()
        {
            Assert.AreEqual(2000, ScanServer.MaxKeyframesPerSession);
            KeyframeGate gate = Recording();
            for (int i = 0; i < 2000; i++) gate.TakeIndex();
            Assert.AreEqual(GateDecision.LimitReached, gate.Check(0f, false, true, Still()));
        }

        [Test]
        public void TrackingComingBack_MovesTheEpochOn_AndCapturesAtOnce()
        {
            KeyframeGate gate = Recording();
            Assert.AreEqual(GateDecision.Capture, gate.Check(0f, false, true, Still()));
            gate.TakeIndex();
            Assert.AreEqual(GateDecision.NoPose, gate.Check(0.5f, false, false, Still()), "lost");
            Assert.AreEqual(GateDecision.Capture, gate.Check(0.6f, false, true, Still()),
                            "back: the last keyframe's pose may be in another frame, so the next one is taken now");
            Assert.AreEqual(1, gate.Epoch);
        }

        [Test]
        public void ALossDuringAnUpload_IsStillSeen()
        {
            KeyframeGate gate = Recording();
            gate.Check(0f, false, true, Still());
            gate.TakeIndex();
            Assert.AreEqual(GateDecision.UploadInFlight, gate.Check(0.2f, true, false, Still()));
            Assert.AreEqual(GateDecision.UploadInFlight, gate.Check(0.4f, true, true, Still()));
            Assert.AreEqual(1, gate.Epoch, "the loss was seen while the upload was in flight");
        }

        [Test]
        public void AFailedImage_DoesNotEraseTheLastDeliveredView()
        {
            var gate = Recording();
            Assert.AreEqual(GateDecision.Capture, gate.Check(0, false, true, Still()));
            gate.TakeIndex();
            Assert.AreEqual(GateDecision.Capture, gate.Check(1.3f, false, true, At(0.4f, 0, 0)));
            gate.FrameUnavailable();
            Assert.AreEqual(GateDecision.NotDue, gate.Check(1.6f, false, true, Still()), "a repeat of the first camera");
            Assert.AreEqual(GateDecision.Capture, gate.Check(1.9f, false, true, At(0.4f, 0, 0)));
            Assert.AreEqual(1, gate.TakeIndex());
        }

        [Test]
        public void OnlyFiniteRigidPosesAndForwardClocks_EnterTheSchedule()
        {
            var gate = Recording();
            var distorted = Still();
            distorted.Qw = 1.1f;
            Assert.AreEqual(GateDecision.NoPose, gate.Check(0, false, true, distorted));
            Assert.AreEqual(GateDecision.NoPose, gate.Check(float.NaN, false, true, Still()));
            Assert.AreEqual(GateDecision.Capture, gate.Check(1, false, true, Still()));
            Assert.IsTrue(gate.TryTakeImageIndex(0, 1000, 5, out int first));
            Assert.AreEqual(0, first);
            Assert.IsFalse(gate.TryTakeImageIndex(0, 999, 6, out _));
            Assert.IsFalse(gate.TryTakeImageIndex(0, 1100, 5, out _));
            Assert.IsFalse(gate.TryTakeImageIndex(0, 1200, 4, out _));
            Assert.IsFalse(gate.TryTakeImageIndex(0, 1300, double.NaN, out _));
            Assert.IsFalse(gate.TryTakeImageIndex(0, double.PositiveInfinity, 6, out _));
            Assert.IsTrue(gate.TryTakeImageIndex(0, 1400, null, out _), "webcam without image timestamp");
            Assert.IsFalse(gate.TryTakeImageIndex(0, 1500, 5, out _), "missing source time cannot mask a repeat");
            gate.OriginChanged(2);
            Assert.IsFalse(gate.TryTakeImageIndex(0, 2100, 7, out _), "late callback from the previous origin");
            Assert.IsTrue(gate.TryTakeImageIndex(1, 2200, 1, out int next), "source clock restarted");
            Assert.AreEqual(2, next);
            gate.End();
            Assert.IsFalse(gate.TryTakeImageIndex(1, 2300, 2, out _));
            gate.Begin();
            Assert.IsTrue(gate.TryTakeImageIndex(0, 10, 1, out int fresh));
            Assert.AreEqual(0, fresh);
        }

        [Test]
        public void AFrameTheSourceCouldNotDeliver_IsTriedAgainNextFrame()
        {
            KeyframeGate gate = Recording();
            Assert.AreEqual(GateDecision.Capture, gate.Check(0f, false, true, Still()));
            gate.FrameUnavailable();
            Assert.AreEqual(1, gate.Unavailable);
            Assert.AreEqual(0, gate.NextIndex, "no index was used");
            Assert.AreEqual(GateDecision.Capture, gate.Check(0.05f, false, true, Still()));
        }

        [Test]
        public void Begin_StartsAgainFromZero()
        {
            KeyframeGate gate = Recording();
            gate.Check(0f, false, true, Still());
            gate.TakeIndex();
            gate.UploadSucceeded();
            gate.Check(0.5f, false, false, Still());
            gate.Check(0.6f, false, true, Still());
            gate.UploadFailed(0.6f, true);
            gate.End();
            Assert.AreEqual(GateDecision.NotRecording, gate.Check(1f, false, true, Still()));

            gate.Begin();
            Assert.AreEqual(0, gate.NextIndex);
            Assert.AreEqual(0, gate.Epoch);
            Assert.AreEqual(0, gate.Sent);
            Assert.AreEqual(0, gate.Failed);
            Assert.AreEqual(0, gate.Waiting);
            Assert.AreEqual(GateDecision.Capture, gate.Check(1.1f, false, true, Still()), "no pause carried over");
        }

        [Test]
        public void BadArguments_AreRefused()
        {
            Assert.Throws<ArgumentNullException>(() => new KeyframeGate(null));
            Assert.Throws<ArgumentOutOfRangeException>(() => new KeyframeGate(new KeyframeSchedule(), 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new KeyframeGate(new KeyframeSchedule(), 10, -1f));
        }
    }

    public class TrackingEpochsTests
    {
        [Test]
        public void SteadyTracking_StaysInEpochZero()
        {
            var epochs = new TrackingEpochs();
            for (int i = 0; i < 100; i++)
            {
                Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, At(i * 0.01f, 0, 0), i * 0.011));
            }
            Assert.AreEqual(0, epochs.Current);
        }

        [Test]
        public void ALossBeforeTheFirstSample_IsNotADiscontinuity()
        {
            var epochs = new TrackingEpochs();
            Assert.AreEqual(TrackingVerdict.Rejected, epochs.Offer(false, Still(), 0));
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, Still(), 0.1));
            Assert.AreEqual(0, epochs.Current);
        }

        [Test]
        public void TrackingBackAfterALoss_MovesTheEpochOn()
        {
            var epochs = new TrackingEpochs();
            epochs.Offer(true, Still(), 0);
            Assert.AreEqual(TrackingVerdict.Rejected, epochs.Offer(false, Still(), 0.1));
            Assert.AreEqual(TrackingVerdict.AcceptedAfterLoss, epochs.Offer(true, Still(), 0.2));
            Assert.AreEqual(1, epochs.Current);
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, Still(), 0.3));
        }

        [Test]
        public void AJumpFasterThanAHeadMoves_MovesTheEpochOn_OnceInItsRefractoryTime()
        {
            var epochs = new TrackingEpochs();
            epochs.Offer(true, Still(), 0);
            Assert.AreEqual(TrackingVerdict.AcceptedAfterJump, epochs.Offer(true, At(0.5f, 0, 0), 0.011), "0.5 m in 11 ms");
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, At(1.0f, 0, 0), 0.022), "the same discontinuity settling");
            Assert.AreEqual(1, epochs.Current);
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, At(1.0f, 0, 0), 0.55), "steady again");
            Assert.AreEqual(TrackingVerdict.AcceptedAfterJump, epochs.Offer(true, At(1.5f, 0, 0), 0.6), "a new one after 500 ms");
            Assert.AreEqual(2, epochs.Current);
        }

        [Test]
        public void AFastTurn_IsAJump_ButASlowOneIsNot()
        {
            Assert.IsTrue(TrackingEpochs.IsJump(Still(), Yaw(30), 0.011), "30° in one frame");
            Assert.IsFalse(TrackingEpochs.IsJump(Still(), Yaw(20), 0.011), "20° in one frame is a quick turn of the head");
            Assert.IsFalse(TrackingEpochs.IsJump(Still(), At(1, 0, 0), 0.2), "samples 200 ms apart are not compared");
            Assert.IsFalse(TrackingEpochs.IsJump(Still(), At(1, 0, 0), 0), "nor samples at one time");
        }

        [Test]
        public void Reset_StartsAgainAtZero()
        {
            var epochs = new TrackingEpochs();
            epochs.Offer(true, Still(), 0);
            epochs.Offer(false, Still(), 0.1);
            epochs.Offer(true, Still(), 0.2);
            epochs.Reset();
            Assert.AreEqual(0, epochs.Current);
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, At(3, 0, 0), 0.21), "no jump is measured across a reset");
        }
    }

    public class PoseHistoryTests
    {
        private const long Ms = 1_000_000L;

        [Test]
        public void ATimeBetweenTwoSamples_IsInterpolated()
        {
            var history = new PoseHistory();
            history.Add(0, Still());
            var turned = new PoseF(1, 0, 0, Yaw(40).Qx, Yaw(40).Qy, Yaw(40).Qz, Yaw(40).Qw);
            history.Add(20 * Ms, turned);
            Assert.IsTrue(history.TryGetAt(5 * Ms, out PoseF pose));
            Assert.AreEqual(0.25, pose.X, 1e-6);
            Assert.AreEqual(10.0, PoseMath.AngleDegrees(Still(), pose), 1e-3);
        }

        [Test]
        public void ASampleTime_GivesThatSample()
        {
            var history = new PoseHistory();
            history.Add(0, At(1, 0, 0));
            history.Add(10 * Ms, At(2, 0, 0));
            Assert.IsTrue(history.TryGetAt(0, out PoseF first));
            Assert.AreEqual(1f, first.X);
            Assert.IsTrue(history.TryGetAt(10 * Ms, out PoseF last));
            Assert.AreEqual(2f, last.X);
        }

        [Test]
        public void OutsideTheHistory_OrAcrossAGap_ThereIsNoPose()
        {
            var history = new PoseHistory();
            Assert.IsFalse(history.TryGetAt(0, out _), "empty");
            history.Add(10 * Ms, Still());
            history.Add(20 * Ms, Still());
            history.Add(100 * Ms, Still());
            Assert.IsFalse(history.TryGetAt(5 * Ms, out _), "before the oldest");
            Assert.IsFalse(history.TryGetAt(101 * Ms, out _), "after the newest");
            Assert.IsFalse(history.TryGetAt(50 * Ms, out _), "an 80 ms gap is not bridged");
            Assert.IsTrue(history.TryGetAt(50 * Ms, out _, 100 * Ms), "unless the caller allows it");
        }

        [Test]
        public void SamplesOutOfOrder_AreDropped()
        {
            var history = new PoseHistory();
            Assert.IsTrue(history.Add(10, Still()));
            Assert.IsFalse(history.Add(10, Still()));
            Assert.IsFalse(history.Add(5, Still()));
            Assert.AreEqual(1, history.Count);
            Assert.AreEqual(10L, history.NewestTimeNs);
        }

        [Test]
        public void TheRing_KeepsTheNewestSamples()
        {
            var history = new PoseHistory(4);
            for (int i = 0; i < 10; i++) history.Add(i * Ms, At(i, 0, 0));
            Assert.AreEqual(4, history.Count);
            Assert.IsFalse(history.TryGetAt(5 * Ms, out _), "overwritten");
            Assert.IsTrue(history.TryGetAt(6 * Ms, out PoseF oldest));
            Assert.AreEqual(6f, oldest.X);
            Assert.IsTrue(history.TryGetAt(8 * Ms + Ms / 2, out PoseF between));
            Assert.AreEqual(8.5, between.X, 1e-5);
        }

        [Test]
        public void Clear_ForgetsEverything()
        {
            var history = new PoseHistory();
            history.Add(1, Still());
            history.Clear();
            Assert.AreEqual(0, history.Count);
            Assert.IsNull(history.NewestTimeNs);
            Assert.IsTrue(history.Add(0, Still()), "a time before the old samples is accepted after a clear");
        }

        [Test]
        public void ATinyRing_IsRefused()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new PoseHistory(1));
        }
    }
}
