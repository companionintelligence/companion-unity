// ArCpuImageFrameSource without a device (review 2026-12-02): a phone's hold after it turns (U-18), on an orientation and
// a clock the test sets in place of Screen.orientation and Unity's time, and the running camera configuration found in
// the runtime's list (U-07). The AR camera here has no XR loader behind it, so it stays enabled with no camera subsystem
// (its OnEnable only warns), and TryBeginCapture's next check after the hold is "the camera subsystem is not running".
// The frames themselves need a device (the package README's device checks 2 and 22). In the iPhone category, as the
// iPhone review's fixes: tools/gate.sh runs them.

using System;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using Object = UnityEngine.Object;

namespace Companion.Capture.Tests.PlayMode
{
    [Category("iPhone")]
    public class ArCpuImageFrameSourceTests
    {
        private const string Held = "keyframes wait a moment: the phone turned";
        private const string NoSubsystem = "the camera subsystem is not running";

        private GameObject _camera;

        [TearDown]
        public void TearDown()
        {
            if (_camera != null) Object.Destroy(_camera);
            _camera = null;
        }

        // An AR camera with no XR loader: enabled, with no subsystem. AddComponent adds the Camera it needs.
        private ARCameraManager ArCamera()
        {
            _camera = new GameObject("AR camera without a runtime");
            return _camera.AddComponent<ARCameraManager>();
        }

        private static bool Capture(ArCpuImageFrameSource source)
        {
            return source.TryBeginCapture(PoseF.Identity, default, (frame, error) => Assert.Fail("no frame comes without a camera subsystem"));
        }

        /// The turn seen when a keyframe is asked for: none is taken for half a second, the log says so once, and the
        /// gate is told (DisplayTurned).
        [Test]
        public void WhileAPhoneTurns_ItTakesNoKeyframe()
        {
            DisplayOrientation orientation = DisplayOrientation.Portrait;
            double now = 10;
            int turns = 0;
            using (var source = new ArCpuImageFrameSource(ArCamera(), true) { Orientation = () => orientation, Clock = () => now })
            {
                source.DisplayTurned += () => turns++;
                Assert.IsTrue(source.Start());
                Assert.IsTrue(source.IsReady);
                source.Pump();
                Assert.IsFalse(Capture(source));
                Assert.AreEqual(NoSubsystem, source.Status, "held the way the scan began: no wait");

                orientation = DisplayOrientation.LandscapeLeft;
                now = 10.25;
                LogAssert.Expect(LogType.Log, "[scan] the phone turned (Portrait to LandscapeLeft): keyframes wait 0.5 s");
                Assert.IsFalse(Capture(source));
                Assert.AreEqual(Held, source.Status, "the frame it turned on");
                Assert.AreEqual(1, turns);

                now = 10.5;
                source.Pump();
                Assert.IsFalse(Capture(source));
                Assert.AreEqual(Held, source.Status);

                now = 10.75;
                Assert.IsFalse(Capture(source));
                Assert.AreEqual(NoSubsystem, source.Status, "half a second after the turn: the next check");
                Assert.AreEqual(1, turns, "one turn, told once");
            }
        }

        /// The source notes the orientation at every Pump, so the wait runs from the frame the phone turned on, though no
        /// keyframe was asked for then.
        [Test]
        public void ATurnSeenAtPump_HoldsTheNextKeyframe()
        {
            DisplayOrientation orientation = DisplayOrientation.Portrait;
            double now = 10;
            int turns = 0;
            using (var source = new ArCpuImageFrameSource(ArCamera(), true) { Orientation = () => orientation, Clock = () => now })
            {
                source.DisplayTurned += () => turns++;
                source.Start();
                source.Pump();
                orientation = DisplayOrientation.LandscapeRight;
                now = 10.25;
                LogAssert.Expect(LogType.Log, "[scan] the phone turned (Portrait to LandscapeRight): keyframes wait 0.5 s");
                source.Pump();
                Assert.AreEqual(1, turns);

                now = 10.625;
                Assert.IsFalse(Capture(source));
                Assert.AreEqual(Held, source.Status);
                now = 10.75;
                Assert.IsFalse(Capture(source));
                Assert.AreEqual(NoSubsystem, source.Status);
                Assert.AreEqual(1, turns);
            }
        }

        /// A headset's camera is mounted upright whatever the screen says: it never waits, and tells no turn.
        [Test]
        public void AHeadset_NeverHolds()
        {
            DisplayOrientation orientation = DisplayOrientation.Portrait;
            int turns = 0;
            using (var source = new ArCpuImageFrameSource(ArCamera(), false) { Orientation = () => orientation, Clock = () => 0 })
            {
                source.DisplayTurned += () => turns++;
                source.Start();
                source.Pump();
                orientation = DisplayOrientation.LandscapeLeft;
                source.Pump();
                Assert.IsFalse(Capture(source));
                Assert.AreEqual(NoSubsystem, source.Status);
                Assert.AreEqual(0, turns);
            }
        }

        [Test]
        public void WithoutAnArCamera_NothingStarts()
        {
            using (var source = new ArCpuImageFrameSource(null, true))
            {
                Assert.IsFalse(source.Start());
                Assert.AreEqual("no AR Camera Manager in the rig", source.Status);
                Assert.IsFalse(source.TryBeginCapture(PoseF.Identity, default, (frame, error) => Assert.Fail("no frame without a camera")));
                source.Pump();
            }
        }

        // ARKit's formats on a recent iPhone, each at 60 then 30 fps, as AR Foundation lists them (FrameSize's tests
        // list the same).
        private static NativeArray<XRCameraConfiguration> ArKitFormats()
        {
            var formats = new[]
            {
                Running(1920, 1440, 60), Running(1920, 1440, 30),
                Running(1920, 1080, 60), Running(1920, 1080, 30),
                Running(1280, 720, 60), Running(1280, 720, 30),
                Running(3840, 2880, 30),
            };
            return new NativeArray<XRCameraConfiguration>(formats, Allocator.Temp);
        }

        private static XRCameraConfiguration Running(int width, int height, int rate)
        {
            return new XRCameraConfiguration(IntPtr.Zero, new Vector2Int(width, height), rate);
        }

        /// The configuration the runtime runs is found in its list by size and frame rate, else by size: this decides
        /// whether ARKit's 1920 x 1440 is kept as it runs (CameraConfigurationChoice).
        [Test]
        public void TheRunningConfiguration_IsFoundBySizeThenFrameRate()
        {
            using (NativeArray<XRCameraConfiguration> formats = ArKitFormats())
            {
                Assert.AreEqual(1, ArCpuImageFrameSource.CurrentIndex(formats, Running(1920, 1440, 30)), "1920 x 1440 at 30 fps");
                Assert.AreEqual(0, ArCpuImageFrameSource.CurrentIndex(formats, Running(1920, 1440, 60)));
                Assert.AreEqual(6, ArCpuImageFrameSource.CurrentIndex(formats, Running(3840, 2880, 60)), "listed only at 30 fps: its size");
                Assert.AreEqual(-1, ArCpuImageFrameSource.CurrentIndex(formats, Running(1440, 1080, 30)), "not listed");
                Assert.AreEqual(-1, ArCpuImageFrameSource.CurrentIndex(formats, null), "the runtime says none");
                Assert.AreEqual(4, ArCpuImageFrameSource.CurrentIndex(formats, new XRCameraConfiguration(IntPtr.Zero, new Vector2Int(1280, 720))),
                                "no frame rate said: the first of its size");
            }
        }
    }
}
