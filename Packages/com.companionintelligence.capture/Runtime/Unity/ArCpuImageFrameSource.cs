using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Companion.Capture
{
    /// Camera frames from AR Foundation's CPU image: ARCore and ARKit on phones, and Meta OpenXR's passthrough camera on
    /// Quest 3 (the left camera; it needs "Camera Image Support" on the Meta Quest: Camera feature, and API 32).
    ///
    /// The runtime converts the whole image to RGBA32 off the main thread (XRCpuImage.ConvertAsync, collected at Pump;
    /// ConversionPolicy says when the conversion moves to the main thread instead), into a buffer the encoder keeps. A
    /// worker then averages it down to the size the web client sends (long edge 1280, FrameSize.FitLongEdge), turns it
    /// upright for the way a phone is held (FrameOrientation.CpuImageRotationDegrees; a headset's camera is taken as
    /// mounted upright, which its device check confirms) and encodes it (FrameEncoder). Its intrinsics are the runtime's,
    /// rescaled and turned with the pixels (CpuImageFrame).
    ///
    /// The camera configuration is chosen when the source starts, before the scan's session is opened
    /// (CameraConfigurationChoice, with FrameSize.PickConfiguration: the sensor's aspect, then the smallest image that
    /// reaches the long edge). A phone holds its keyframes for a moment after it turns (OrientationSettle), and says so in
    /// the log and to DisplayTurned.
    public sealed class ArCpuImageFrameSource : IFrameSource
    {
        /// The vertical field of view a frame is recorded with when the runtime gives no intrinsics, degrees.
        private const float AssumedFovYDeg = 60f;
        private const string OnMainThreadFromNow = "camera images are converted on the main thread from now on";

        private readonly ARCameraManager _camera;
        private readonly bool _phone;
        private readonly int _quality;
        private readonly int _maxLongEdge;
        private readonly FrameEncoder _encoder = new FrameEncoder();
        private readonly OrientationSettle _settle = new OrientationSettle();
        private readonly CameraConfigurationChoice _configuration = new CameraConfigurationChoice();
        private readonly ConversionPolicy _conversions = new ConversionPolicy();
        private bool _started;
        private PendingFrame _pending;
        private double _lastImageTimestamp = double.NaN;
        private float _nextWarning;
        private bool _reportedFirst;
        private bool _listening;
        private int _cameraFrames;
        private long? _lastFrameTimestampNs;

        public ArCpuImageFrameSource(ARCameraManager camera, bool phone, int jpegQuality = FrameSize.JpegQuality,
                                     int maxLongEdgePx = FrameSize.MaxLongEdgePx)
        {
            _camera = camera;
            _phone = phone;
            _quality = Mathf.Clamp(jpegQuality, 1, 100);
            _maxLongEdge = Math.Max(16, maxLongEdgePx);
            Name = phone ? "AR Foundation CPU image (phone)" : "AR Foundation CPU image (headset passthrough camera)";
        }

        public string Name { get; }
        public bool IsReady => _started && _camera != null && _camera.isActiveAndEnabled;
        public string Status { get; private set; } = "not started";

        /// The encoder's main-thread half; ScanCapture pumps it every frame.
        public FrameEncoder Encoder => _encoder;

        /// Reads the depth map each keyframe carries, on a phone or tablet whose profile has one
        /// (CaptureProfile.ArDepthImage); null elsewhere.
        public ArDepthReader Depth { get; set; }

        /// The screen's orientation, which a phone's frames are turned for: Screen.orientation, unless a test sets another.
        public Func<DisplayOrientation> Orientation { get; set; } = ScreenOrientationNow;

        /// Seconds on a monotonic clock, for the hold after a turn and the waits: Unity's real time, unless a test sets
        /// another.
        public Func<double> Clock { get; set; } = () => Time.realtimeSinceStartupAsDouble;

        /// Called on the main thread when a phone's screen turns (not for the orientation it starts in, and never on a
        /// headset). The AR camera's pose turns with the screen, which ScanCapture tells the keyframe gate is no tracking
        /// discontinuity (KeyframeGate.DisplayTurned).
        public event Action DisplayTurned;

        public bool Start()
        {
            if (_camera == null)
            {
                Status = "no AR Camera Manager in the rig";
                return false;
            }
            if (!_camera.enabled) _camera.enabled = true;
            if (!_listening)
            {
                _camera.frameReceived += OnCameraFrame;
                _listening = true;
            }
            _started = true;
            Status = "waiting for the first camera image";
            // Now, before ScanCapture opens the session, when the runtime already runs (it starts with the app's AR
            // session); else at the first Pump it runs at. Keyframes wait for it either way.
            ChooseConfiguration();
            return true;
        }

        /// The frame events carry the runtime's frame timestamp, which the CPU image call does not: the latest one is
        /// recorded with the next keyframe.
        private void OnCameraFrame(ARCameraFrameEventArgs args)
        {
            _cameraFrames++;
            if (args.timestampNs.HasValue) _lastFrameTimestampNs = args.timestampNs.Value;
        }

        public bool TryBeginCapture(PoseF cameraPose, PoseSource poseSource, Action<CapturedFrame, string> done)
        {
            _encoder.Pump();
            if (!IsReady || _encoder.Busy || _pending != null) return false;
            int rotation = 0;
            if (_phone)
            {
                DisplayOrientation orientation = Orientation();
                if (!OfferOrientation(orientation))
                {
                    Status = "keyframes wait a moment: the phone turned";
                    return false;
                }
                rotation = FrameOrientation.CpuImageRotationDegrees(orientation);
            }
            XRCameraSubsystem subsystem = _camera.subsystem;
            if (subsystem == null || !subsystem.running)
            {
                Warn("the camera subsystem is not running");
                return false;
            }
            if (!subsystem.subsystemDescriptor.supportsCameraImage)
            {
                Status = "this runtime gives no camera image (supportsCameraImage is false)";
                return false;
            }
            ChooseConfiguration();
            if (!_configuration.Chosen)
            {
                Status = "waiting for the runtime's camera configurations";
                return false;
            }

            if (!_camera.TryAcquireLatestCpuImage(out XRCpuImage image))
            {
                Warn("no CPU image yet (on Quest: is Camera Image Support on, and the headset camera permission granted?)");
                return false;
            }

            var frame = new PendingFrame
            {
                CameraPose = cameraPose,
                PoseSource = poseSource,
                Done = done,
                FrameTimestampNs = _lastFrameTimestampNs,
            };
            byte[] pixels = null;
            try
            {
                if (image.timestamp == _lastImageTimestamp) return false; // the same frame as last time
                _lastImageTimestamp = image.timestamp;
                frame.ImageTimestamp = image.timestamp;
                if (!image.FormatSupported(TextureFormat.RGBA32))
                {
                    Status = "the CPU image (" + image.format + ") cannot be converted to RGBA32";
                    return false;
                }
                if (WaitingForSwitch(image.width, image.height)) return false;

                frame.Plan = CpuImageFrame.For(image.width, image.height, rotation, _maxLongEdge);
                frame.Pinhole = frame.Plan.JpegPinhole(RuntimePinhole(image.width, image.height));

                // The depth of the same moment, read before the picture is converted so it is the one nearest it.
                if (Depth != null) frame.Depth = Depth.ReadFor(image.width, image.height, image.timestamp, rotation);

                FrameDimensions converted = frame.Plan.Converted;
                var conversion = new XRCpuImage.ConversionParams(image, TextureFormat.RGBA32, XRCpuImage.Transformation.None)
                {
                    outputDimensions = new Vector2Int(converted.Width, converted.Height),
                };
                if (!(_conversions.OffMainThread && TryConvertAsync(image, conversion, frame))) pixels = ConvertNow(image, conversion, converted);
            }
            catch (Exception e)
            {
                Status = "the CPU image could not be converted: " + e.Message;
                return false;
            }
            finally
            {
                // A conversion in flight goes on without the image (AR Foundation's XRCpuImage.ConvertAsync).
                image.Dispose();
            }

            frame.TimestampMs = Time.realtimeSinceStartupAsDouble * 1000.0;
            frame.CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (!_reportedFirst)
            {
                _reportedFirst = true;
                Debug.Log("[scan] CPU image " + frame.Plan.Image + ", converted at " + frame.Plan.Converted +
                          (frame.Converting ? " off" : " on") + " the main thread, averaged down to " + frame.Plan.Scaled +
                          ", turned " + rotation + "°, intrinsics " + (frame.Pinhole.HasValue ? frame.Pinhole.Value.ToString() : "none"));
            }
            if (frame.Converting)
            {
                _pending = frame;
                return true;
            }
            return Encode(frame, pixels);
        }

        // Starts the runtime's conversion off the main thread. False where the runtime has none: the source converts on
        // the main thread from then on.
        private bool TryConvertAsync(XRCpuImage image, XRCpuImage.ConversionParams conversion, PendingFrame frame)
        {
            try
            {
                frame.Conversion = image.ConvertAsync(conversion);
            }
            catch (NotSupportedException e)
            {
                if (_conversions.NotSupported())
                {
                    Debug.LogWarning("[scan] this runtime has no XRCpuImage.ConvertAsync (" + e.Message + "): " + OnMainThreadFromNow);
                }
                return false;
            }
            catch (Exception e)
            {
                // A conversion that cannot start fails like one that ends badly; its keyframe is dropped (TryBeginCapture).
                CountFailure("XRCpuImage.ConvertAsync threw " + e.GetType().Name + ": " + e.Message);
                throw;
            }
            frame.Converting = true;
            _conversions.Started(Clock());
            return true;
        }

        // Converts on the main thread, straight into the encoder's buffer.
        private byte[] ConvertNow(XRCpuImage image, XRCpuImage.ConversionParams conversion, FrameDimensions size)
        {
            byte[] pixels = _encoder.PixelBuffer(size.Width, size.Height);
            int bytes = image.GetConvertedDataSize(conversion);
            if (bytes != pixels.Length) throw new InvalidOperationException("the converted image is " + bytes + " bytes, not " + pixels.Length);
            GCHandle pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                image.Convert(conversion, pin.AddrOfPinnedObject(), pixels.Length);
            }
            finally
            {
                pin.Free();
            }
            return pixels;
        }

        // Hands a finished conversion to the encoder, or drops its keyframe when it failed, took too long, or its data
        // cannot be read. Each of those counts towards converting on the main thread (ConversionPolicy).
        private void PumpConversion()
        {
            PendingFrame frame = _pending;
            if (frame == null) return;
            XRCpuImage.AsyncConversionStatus status = frame.Conversion.status;
            bool working = status == XRCpuImage.AsyncConversionStatus.Pending || status == XRCpuImage.AsyncConversionStatus.Processing;
            if (working && !_conversions.TimedOut(Clock())) return;
            _pending = null;

            byte[] pixels = null;
            string error = null;
            try
            {
                if (working)
                {
                    error = "the runtime's conversion of the CPU image took over " +
                            _conversions.TimeoutSeconds.ToString(CultureInfo.InvariantCulture) + " s";
                }
                else if (status != XRCpuImage.AsyncConversionStatus.Ready)
                {
                    error = "the runtime's conversion of the CPU image ended " + status;
                }
                else
                {
                    FrameDimensions size = frame.Plan.Converted;
                    pixels = _encoder.PixelBuffer(size.Width, size.Height);
                    NativeArray<byte> data = frame.Conversion.GetData<byte>();
                    if (data.Length < pixels.Length) error = "the converted image is " + data.Length + " bytes, not " + pixels.Length;
                    else NativeArray<byte>.Copy(data, 0, pixels, 0, pixels.Length);
                }
            }
            catch (Exception e)
            {
                error = "the converted CPU image could not be read: " + e.Message;
            }
            finally
            {
                frame.Conversion.Dispose();
            }

            if (error != null)
            {
                Status = error;
                CountFailure(error);
                frame.Done(null, error);
                return;
            }
            _conversions.Succeeded();
            if (!Encode(frame, pixels)) frame.Done(null, "the encoder was still busy");
        }

        // Counts one failed conversion off the main thread, and says so in the log when it moves them to the main thread
        // (ConversionPolicy.Failed).
        private void CountFailure(string error)
        {
            if (!_conversions.Failed()) return;
            Debug.LogWarning("[scan] the CPU image's conversion off the main thread failed " + _conversions.FailuresInARow +
                             " times in a row (the last: " + error + "): " + OnMainThreadFromNow);
        }

        private bool Encode(PendingFrame frame, byte[] pixels)
        {
            CpuImageFrame plan = frame.Plan;
            return _encoder.TryEncodePixels(pixels, plan.Converted.Width, plan.Converted.Height, plan.Scaled.Width, plan.Scaled.Height,
                                            plan.RotationDegrees, _quality, (jpeg, w, h, error) => Finish(frame, jpeg, w, h, error));
        }

        private void Finish(PendingFrame frame, byte[] jpeg, int width, int height, string error)
        {
            if (jpeg == null)
            {
                frame.Done(null, error);
                return;
            }
            // The record describes the upright JPEG; its source size is the camera image's, turned (CpuImageFrame.Record).
            FrameIntrinsics intrinsics = frame.Plan.Record(frame.Pinhole, AssumedFovYDeg);
            Status = "frames " + width + "x" + height + (frame.Pinhole.HasValue ? "" : " (no intrinsics: 60° assumed)");
            frame.Done(new CapturedFrame(jpeg, intrinsics, frame.Pinhole, frame.CameraPose, frame.PoseSource, frame.TimestampMs,
                                         frame.CapturedAtMs)
            {
                ImageTimestamp = frame.ImageTimestamp,
                FrameTimestampNs = frame.FrameTimestampNs,
                // Meta OpenXR's CPU image is the left passthrough camera; a phone's is its one camera.
                Camera = _phone ? null : "left",
                Depth = frame.Depth,
            }, null);
        }

        /// The runtime's intrinsics, for the image size it gives them for (the CPU image's on ARCore and ARKit); null
        /// when it gives none. CpuImageFrame.JpegPinhole takes them to the JPEG's grid.
        private PinholeIntrinsics? RuntimePinhole(int imageWidth, int imageHeight)
        {
            if (!_camera.TryGetIntrinsics(out XRCameraIntrinsics k)) return null;
            int kw = k.resolution.x > 0 ? k.resolution.x : imageWidth;
            int kh = k.resolution.y > 0 ? k.resolution.y : imageHeight;
            return new PinholeIntrinsics(k.focalLength.x, k.focalLength.y, k.principalPoint.x, k.principalPoint.y, kw, kh);
        }

        /// Asks once for the camera configuration CameraConfigurationChoice picks, where the runtime lets one be chosen
        /// (ARCore's default CPU image can be 640 x 480; ARKit's is its 4:3 1920 x 1440 on recent iPhones, which it
        /// keeps). Only while no image is held: ARCore refuses a change while one is.
        private void ChooseConfiguration()
        {
            if (_configuration.Chosen || _pending != null || _camera == null) return;
            XRCameraSubsystem subsystem = _camera.subsystem;
            if (subsystem == null || !subsystem.running) return;
            if (!subsystem.subsystemDescriptor.supportsCameraConfigurations)
            {
                _configuration.NoChoice();
                return;
            }
            try
            {
                using (NativeArray<XRCameraConfiguration> configurations = _camera.GetConfigurations(Allocator.Temp))
                {
                    List<FrameDimensions> sizes = Sizes(configurations, null);
                    int current = CurrentIndex(configurations, _camera.currentConfiguration);
                    switch (_configuration.Choose(sizes, current, _cameraFrames > 0, _maxLongEdge, out int pick))
                    {
                        case ConfigurationStep.NoneListed:
                            Debug.Log("[scan] the runtime lists no camera configurations: keyframes are taken at the size it gives");
                            break;
                        case ConfigurationStep.Keep:
                            Debug.Log("[scan] camera configuration kept: " + Describe(configurations, current));
                            break;
                        case ConfigurationStep.Switch:
                            XRCameraConfiguration chosen = configurations[pick];
                            _camera.currentConfiguration = chosen;
                            _configuration.Asked(sizes[pick], Clock());
                            Debug.Log("[scan] camera configuration " + Describe(chosen) + " asked for, of " + Describe(configurations, current));
                            break;
                    }
                }
            }
            catch (Exception e)
            {
                _configuration.NoChoice();
                Debug.LogWarning("[scan] the camera configuration could not be set: " + e.Message);
            }
        }

        /// The configuration the runtime runs, `running`, as an index into the ones it lists (FrameSize.RunningIndex): the
        /// same size and frame rate, else the same size. -1 when it says none or it is not listed.
        internal static int CurrentIndex(NativeArray<XRCameraConfiguration> configurations, XRCameraConfiguration? running)
        {
            if (!running.HasValue) return -1;
            var rates = new List<int?>(configurations.Length);
            List<FrameDimensions> sizes = Sizes(configurations, rates);
            return FrameSize.RunningIndex(sizes, rates, new FrameDimensions(running.Value.width, running.Value.height), running.Value.framerate);
        }

        // The configurations' sizes, and their frame rates into `rates` when it is given.
        private static List<FrameDimensions> Sizes(NativeArray<XRCameraConfiguration> configurations, List<int?> rates)
        {
            var sizes = new List<FrameDimensions>(configurations.Length);
            foreach (XRCameraConfiguration c in configurations)
            {
                sizes.Add(new FrameDimensions(c.width, c.height));
                rates?.Add(c.framerate);
            }
            return sizes;
        }

        private static string Describe(XRCameraConfiguration c)
        {
            return c.width + "x" + c.height + (c.framerate.HasValue ? "@" + c.framerate.Value : "");
        }

        private static string Describe(NativeArray<XRCameraConfiguration> configurations, int current)
        {
            var text = new StringBuilder();
            for (int i = 0; i < configurations.Length; i++)
            {
                if (i > 0) text.Append(", ");
                text.Append(Describe(configurations[i]));
                if (i == current) text.Append(" (running)");
            }
            return text.ToString();
        }

        // After another configuration was asked for, skips the images of another size until its own come, for up to
        // CameraConfigurationChoice.SwitchWaitSeconds, so no keyframe is taken in the middle of the switch.
        private bool WaitingForSwitch(int width, int height)
        {
            FrameDimensions? target = _configuration.SwitchingTo;
            switch (_configuration.Check(new FrameDimensions(width, height), Clock()))
            {
                case ConfigurationWait.Skip:
                    Status = "waiting for the camera to switch to " + target;
                    return true;
                case ConfigurationWait.GaveUp:
                    Debug.LogWarning("[scan] the camera still gives " + width + "x" + height + " images, not the " + target +
                                     " asked for: keyframes go on at that size");
                    return false;
                default:
                    return false;
            }
        }

        // Offers the screen's orientation to the hold after a turn, and says whether a keyframe may be taken. A turn is
        // logged as it is seen, once, and told to DisplayTurned.
        private bool OfferOrientation(DisplayOrientation orientation)
        {
            DisplayOrientation? before = _settle.Orientation;
            bool settled = _settle.Offer(orientation, Clock());
            if (before.HasValue && before.Value != orientation)
            {
                Debug.Log("[scan] the phone turned (" + before.Value + " to " + orientation + "): keyframes wait " +
                          _settle.SettleSeconds.ToString(CultureInfo.InvariantCulture) + " s");
                DisplayTurned?.Invoke();
            }
            return settled;
        }

        private static DisplayOrientation ScreenOrientationNow()
        {
            switch (Screen.orientation)
            {
                case ScreenOrientation.PortraitUpsideDown:
                    return DisplayOrientation.PortraitUpsideDown;
                case ScreenOrientation.LandscapeLeft:
                    return DisplayOrientation.LandscapeLeft;
                case ScreenOrientation.LandscapeRight:
                    return DisplayOrientation.LandscapeRight;
                default:
                    return DisplayOrientation.Portrait;
            }
        }

        private void Warn(string status)
        {
            Status = status;
            if (Time.realtimeSinceStartup < _nextWarning) return;
            _nextWarning = Time.realtimeSinceStartup + 10f;
            Debug.LogWarning("[scan] " + status);
        }

        /// Runs the encoder's finished jobs, collects a finished conversion, notes a phone's orientation for the hold
        /// after a turn, and asks for the camera configuration once the runtime runs. ScanCapture calls it every frame.
        public void Pump()
        {
            _encoder.Pump();
            if (_phone) OfferOrientation(Orientation());
            if (!_started) return;
            PumpConversion();
            ChooseConfiguration();
        }

        public void Dispose()
        {
            _started = false;
            if (_listening && _camera != null) _camera.frameReceived -= OnCameraFrame;
            _listening = false;
            // A conversion in flight is the runtime's until it is disposed; its keyframe goes with the source.
            if (_pending != null)
            {
                _pending.Conversion.Dispose();
                _pending = null;
            }
        }

        /// One keyframe between TryBeginCapture and its callback: what was read with the image, and the conversion the
        /// runtime runs for it.
        private sealed class PendingFrame
        {
            public CpuImageFrame Plan;
            /// The runtime's pinhole in the JPEG's grid, or null.
            public PinholeIntrinsics? Pinhole;
            public PoseF CameraPose;
            public PoseSource PoseSource;
            public Action<CapturedFrame, string> Done;
            public double TimestampMs;
            public long CapturedAtMs;
            public double ImageTimestamp;
            public long? FrameTimestampNs;
            public FrameDepth Depth;
            public XRCpuImage.AsyncConversion Conversion;
            public bool Converting;
        }
    }
}
