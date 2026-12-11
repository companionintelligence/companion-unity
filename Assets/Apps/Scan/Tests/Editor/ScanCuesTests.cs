using System.Collections.Generic;
using Companion.Capture;
using Companion.Core.UI;
using Companion.Perception;
using NUnit.Framework;

namespace Companion.Apps.Scan.Tests
{
    /// The scan's cues: each is a change between two snapshots, heard once.
    public class ScanCuesTests
    {
        private static ScanSnapshot Idle(bool? server = true) => new ScanSnapshot { Phase = ScanCapture.Phase.Idle, ServerReachable = server };

        private static ScanSnapshot Recording(int sent = 0, int failed = 0, int objects = 0) => new ScanSnapshot
        {
            Phase = ScanCapture.Phase.Recording, Sent = sent, Failed = failed, Objects = objects, ServerReachable = true,
        };

        [Test]
        public void TheFirstSnapshot_IsQuiet_UnlessTheServerIsAlreadyUnreachable()
        {
            CollectionAssert.IsEmpty(new ScanCues().Observe(Idle()));
            CollectionAssert.AreEqual(new[] { ScanCue.ServerLost }, new ScanCues().Observe(Idle(server: false)));
        }

        [Test]
        public void AWholeScan_StartsSendsFindsStopsAndUploads()
        {
            var cues = new ScanCues();
            var heard = new List<ScanCue>();
            heard.AddRange(cues.Observe(Idle()));
            heard.AddRange(cues.Observe(new ScanSnapshot { Phase = ScanCapture.Phase.Opening, ServerReachable = true }));
            heard.AddRange(cues.Observe(Recording()));
            heard.AddRange(cues.Observe(Recording(sent: 1)));
            heard.AddRange(cues.Observe(Recording(sent: 1)));
            heard.AddRange(cues.Observe(Recording(sent: 2, objects: 3)));
            heard.AddRange(cues.Observe(new ScanSnapshot { Phase = ScanCapture.Phase.Finalizing, Sent = 2, Objects = 3, ServerReachable = true }));
            heard.AddRange(cues.Observe(new ScanSnapshot
            {
                Phase = ScanCapture.Phase.Finalizing, Sent = 2, Objects = 3, Export = DetectionPinner.ExportStep.Uploading, ServerReachable = true,
            }));
            heard.AddRange(cues.Observe(new ScanSnapshot
            {
                Phase = ScanCapture.Phase.Idle, Sent = 2, Objects = 3, Export = DetectionPinner.ExportStep.Uploaded, ServerReachable = true,
            }));
            CollectionAssert.AreEqual(new[]
            {
                ScanCue.ScanStarted, ScanCue.KeyframeSent, ScanCue.KeyframeSent, ScanCue.ObjectsFound, ScanCue.ScanStopped, ScanCue.ScanUploaded,
            }, heard);
        }

        [Test]
        public void Failures_AreHeard_OncePerNewFailure()
        {
            var cues = new ScanCues();
            cues.Observe(Recording());
            CollectionAssert.AreEqual(new[] { ScanCue.KeyframeFailed }, cues.Observe(Recording(failed: 1)));
            CollectionAssert.IsEmpty(cues.Observe(Recording(failed: 1)), "the same failure is not heard twice");
            var tagging = Recording(failed: 1);
            tagging.TaggingFailures = 1;
            CollectionAssert.AreEqual(new[] { ScanCue.TaggingFailed }, cues.Observe(tagging));
        }

        [Test]
        public void KeyframesHeldForASignIn_AreHeardOnce_AtTheRefusalThatStartsTheHold()
        {
            var cues = new ScanCues();
            cues.Observe(Recording(sent: 2));
            var refused = Recording(sent: 2, failed: 1);
            refused.HeldForSignIn = true;
            CollectionAssert.AreEqual(new[] { ScanCue.KeyframeFailed }, cues.Observe(refused), "the refusal is heard");
            for (int kept = 2; kept <= 4; kept++)
            {
                var held = Recording(sent: 2, failed: kept);
                held.HeldForSignIn = true;
                CollectionAssert.IsEmpty(cues.Observe(held), "a keyframe kept while held is not heard: " + kept);
            }
            CollectionAssert.AreEqual(new[] { ScanCue.KeyframeSent }, cues.Observe(Recording(sent: 3, failed: 4)), "signed in: the next one goes up");
            CollectionAssert.AreEqual(new[] { ScanCue.KeyframeFailed }, cues.Observe(Recording(sent: 3, failed: 5)),
                                      "a failure after the hold is heard again");
        }

        [Test]
        public void AStartThatOpensNoSession_IsHeardAsAFailure()
        {
            var cues = new ScanCues();
            cues.Observe(Idle());
            cues.Observe(new ScanSnapshot { Phase = ScanCapture.Phase.Preparing, ServerReachable = true });
            CollectionAssert.AreEqual(new[] { ScanCue.CouldNotStart }, cues.Observe(Idle()));
        }

        [Test]
        public void AStartThatWithdrawCancels_IsNotHeardAsAFailure()
        {
            var cues = new ScanCues();
            cues.Observe(Idle());
            cues.Observe(new ScanSnapshot { Phase = ScanCapture.Phase.Opening, ServerReachable = true });
            var cancelled = Idle();
            cancelled.StartCancelled = true;
            CollectionAssert.AreEqual(new[] { ScanCue.Withdrawn }, cues.Observe(cancelled));
            CollectionAssert.IsEmpty(cues.Observe(cancelled));
        }

        [Test]
        public void TheServer_LostAndBack()
        {
            var cues = new ScanCues();
            cues.Observe(Idle());
            CollectionAssert.AreEqual(new[] { ScanCue.ServerLost }, cues.Observe(Idle(server: false)));
            CollectionAssert.AreEqual(new[] { ScanCue.ServerBack }, cues.Observe(Idle(server: true)));
            CollectionAssert.IsEmpty(cues.Observe(Idle(server: null)), "not knowing is not news");
        }

        [Test]
        public void ANewSession_RestartsTheCounts_WithoutCues()
        {
            var cues = new ScanCues();
            cues.Observe(Recording(sent: 40, objects: 9));
            cues.Observe(new ScanSnapshot { Phase = ScanCapture.Phase.Finalizing, Sent = 40, Objects = 9, ServerReachable = true });
            cues.Observe(Idle());
            CollectionAssert.AreEqual(new[] { ScanCue.ScanStarted }, cues.Observe(Recording()));
        }

        [Test]
        public void Withdrawing_AndAnUploadThatFailed_AreHeard()
        {
            var cues = new ScanCues();
            cues.Observe(Recording(sent: 3));
            CollectionAssert.AreEqual(new[] { ScanCue.Withdrawn }, cues.Observe(new ScanSnapshot { Phase = ScanCapture.Phase.Withdrawing, Sent = 3, ServerReachable = true }));
            var failed = new ScanSnapshot { Phase = ScanCapture.Phase.Idle, Export = DetectionPinner.ExportStep.Failed, ServerReachable = true };
            CollectionAssert.AreEqual(new[] { ScanCue.ScanUploadFailed }, cues.Observe(failed));
        }

        [Test]
        public void ASessionThatWasNotFinalized_IsHeardOnce()
        {
            var cues = new ScanCues();
            cues.Observe(new ScanSnapshot { Phase = ScanCapture.Phase.Finalizing, Export = DetectionPinner.ExportStep.Uploaded, ServerReachable = true });
            var notFinalized = new ScanSnapshot { Phase = ScanCapture.Phase.Idle, Export = DetectionPinner.ExportStep.Uploaded, FinalizeFailed = true, ServerReachable = true };
            CollectionAssert.AreEqual(new[] { ScanCue.FinalizeFailed }, cues.Observe(notFinalized));
            CollectionAssert.IsEmpty(cues.Observe(notFinalized));
            Assert.AreEqual(UiSound.Error, ScanFeedback.Sound(ScanCue.FinalizeFailed));
        }

        [Test]
        public void DepthMeasuredAtTheStart_IsHeardOnce_WhileRecording()
        {
            var cues = new ScanCues();
            cues.Observe(Idle());
            CollectionAssert.AreEqual(new[] { ScanCue.ScanStarted }, cues.Observe(Recording()), "the step starts with the scan, silently");
            var ready = Recording(sent: 1);
            ready.DepthReady = true;
            CollectionAssert.AreEqual(new[] { ScanCue.DepthReady, ScanCue.KeyframeSent }, cues.Observe(ready));
            CollectionAssert.IsEmpty(cues.Observe(ready), "heard once");

            // Stopping ends the step; the next scan's step is heard again when its own depth is measured.
            cues.Observe(new ScanSnapshot { Phase = ScanCapture.Phase.Finalizing, Sent = 1, ServerReachable = true });
            cues.Observe(Idle());
            cues.Observe(Recording());
            var again = Recording();
            again.DepthReady = true;
            CollectionAssert.AreEqual(new[] { ScanCue.DepthReady }, cues.Observe(again));
            Assert.AreEqual(UiSound.Success, ScanFeedback.Sound(ScanCue.DepthReady));
        }

        [Test]
        public void DepthReady_OutsideAScan_IsNotNews()
        {
            var cues = new ScanCues();
            cues.Observe(Idle());
            var stale = new ScanSnapshot { Phase = ScanCapture.Phase.Finalizing, DepthReady = true, ServerReachable = true };
            CollectionAssert.IsEmpty(cues.Observe(stale));
        }

        [TestCase(ScanCue.ScanStarted, UiSound.Start)]
        [TestCase(ScanCue.ScanStopped, UiSound.Stop)]
        [TestCase(ScanCue.KeyframeSent, UiSound.Tick)]
        [TestCase(ScanCue.ObjectsFound, UiSound.Found)]
        [TestCase(ScanCue.ScanUploaded, UiSound.Success)]
        [TestCase(ScanCue.DepthReady, UiSound.Success)]
        [TestCase(ScanCue.KeyframeFailed, UiSound.Error)]
        [TestCase(ScanCue.ScanUploadFailed, UiSound.Error)]
        [TestCase(ScanCue.ServerLost, UiSound.Error)]
        [TestCase(ScanCue.ServerBack, UiSound.Notice)]
        public void EachCue_HasItsSound(ScanCue cue, UiSound sound)
        {
            Assert.AreEqual(sound, ScanFeedback.Sound(cue));
        }
    }

    /// The Scan server's /health, as the status panel reads it.
    public class ScanServerHealthTests
    {
        [Test]
        public void AHealthyReply_IsReachable_WithItsModel()
        {
            var health = new ScanServerHealth();
            health.Apply(new ApiResult
            {
                Ok = true, Status = 200,
                Body = "{\"status\":\"ok\",\"model\":\"qwen3-vl:4b\",\"modelReady\":true,\"mode\":\"ollama\",\"engineLoadState\":\"ready\",\"uptimeMs\":5}",
            }, 85);
            Assert.AreEqual(ScanServerHealth.State.Reachable, health.Current);
            Assert.AreEqual("qwen3-vl:4b", health.Model);
            Assert.AreEqual("connected, 85 ms · qwen3-vl:4b ready", health.Describe());
        }

        [Test]
        public void NoAnswer_IsUnreachable_AndSaysWhy()
        {
            var health = new ScanServerHealth();
            health.Apply(new ApiResult { Ok = false, Status = 0, Error = "Cannot resolve destination host" }, 3);
            Assert.AreEqual(ScanServerHealth.State.Unreachable, health.Current);
            StringAssert.Contains("Cannot resolve destination host", health.Describe());
        }

        [Test]
        public void AnErrorStatus_OrSomeOtherPage_IsRefused()
        {
            var health = new ScanServerHealth();
            health.Apply(new ApiResult { Ok = false, Status = 502, Error = "Bad Gateway" }, 20);
            Assert.AreEqual(ScanServerHealth.State.Refused, health.Current);
            health.Apply(new ApiResult { Ok = true, Status = 200, Body = "<html>sign in</html>" }, 20);
            Assert.AreEqual(ScanServerHealth.State.Refused, health.Current, "a proxy's page is not the server's health");
        }

        [Test]
        public void AModelStillLoading_IsSaid()
        {
            var health = new ScanServerHealth();
            health.Apply(new ApiResult { Ok = true, Status = 200, Body = "{\"status\":\"ok\",\"model\":\"m\",\"engineLoadState\":\"loading\"}" }, 9);
            StringAssert.EndsWith("m loading", health.Describe());
        }
    }
}
