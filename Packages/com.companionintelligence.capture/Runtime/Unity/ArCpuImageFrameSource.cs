using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Companion.Capture
{
    /// Camera frames from AR Foundation's CPU image: ARCore and ARKit on phones, and Meta OpenXR's passthrough camera on
    /// Quest 3 (the left camera; it needs "Camera Image Support" on the Meta Quest: Camera feature, and API 32).
    ///
    /// The image is converted to RGBA at the size the web client sends (long edge 1280, FrameSize.FitLongEdge), turned
    /// upright for the way a phone is held (FrameOrientation.CpuImageRotationDegrees; a headset's camera is taken as
    /// mounted upright, which its device check confirms), and encoded off the main thread. Its intrinsics are the
    /// runtime's, rescaled and turned with the pixels.
    public sealed class ArCpuImageFrameSource : IFrameSource
    {
        private readonly ARCameraManager _camera;
        private readonly bool _phone;
        private readonly int _quality;
        private readonly int _maxLongEdge;
        private readonly FrameEncoder _encoder = new FrameEncoder();
        private bool _started;
        private bool _configured;
        private double _lastImageTimestamp = double.NaN;
        private float _nextWarning;
        private bool _reportedFirst;
        private bool _listening;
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
            return true;
        }

        /// The frame events carry the runtime's frame timestamp, which the CPU image call does not: the latest one is
        /// recorded with the next keyframe.
        private void OnCameraFrame(ARCameraFrameEventArgs args)
        {
            if (args.timestampNs.HasValue) _lastFrameTimestampNs = args.timestampNs.Value;
        }

        public bool TryBeginCapture(PoseF cameraPose, PoseSource poseSource, Action<CapturedFrame, string> done)
        {
            _encoder.Pump();
            if (!IsReady || _encoder.Busy) return false;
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

            if (!_camera.TryAcquireLatestCpuImage(out XRCpuImage image))
            {
                Warn("no CPU image yet (on Quest: is Camera Image Support on, and the headset camera permission granted?)");
                return false;
            }

            Color32[] pixels;
            int width;
            int height;
            int sourceWidth;
            int sourceHeight;
            double imageTimestamp;
            long? frameTimestampNs = _lastFrameTimestampNs;
            int rotation = _phone ? FrameOrientation.CpuImageRotationDegrees(CurrentOrientation()) : 0;
            FrameDepth depth = null;
            try
            {
                if (image.timestamp == _lastImageTimestamp) return false; // the same frame as last time
                _lastImageTimestamp = image.timestamp;
                imageTimestamp = image.timestamp;
                if (!image.FormatSupported(TextureFormat.RGBA32))
                {
                    Status = "the CPU image (" + image.format + ") cannot be converted to RGBA32";
                    return false;
                }

                // The depth of the same moment, read before the picture is converted so it is the one nearest it.
                if (Depth != null) depth = Depth.ReadFor(image.width, image.height, image.timestamp, rotation);

                sourceWidth = image.width;
                sourceHeight = image.height;
                FrameDimensions fitted = FrameSize.FitLongEdge(sourceWidth, sourceHeight, _maxLongEdge);
                var conversion = new XRCpuImage.ConversionParams(image, TextureFormat.RGBA32, XRCpuImage.Transformation.None)
                {
                    outputDimensions = new Vector2Int(fitted.Width, fitted.Height),
                };
                width = fitted.Width;
                height = fitted.Height;
                int size = image.GetConvertedDataSize(conversion);
                using (var buffer = new NativeArray<byte>(size, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                {
                    image.Convert(conversion, buffer);
                    pixels = buffer.Reinterpret<Color32>(1).ToArray();
                }
            }
            catch (Exception e)
            {
                Status = "the CPU image could not be converted: " + e.Message;
                return false;
            }
            finally
            {
                image.Dispose();
            }

            PinholeIntrinsics? pinhole = RuntimePinhole(sourceWidth, sourceHeight, width, height, rotation);
            if (!_reportedFirst)
            {
                _reportedFirst = true;
                Debug.Log("[scan] CPU image " + sourceWidth + "x" + sourceHeight + " -> " + width + "x" + height +
                          ", turned " + rotation + "°, intrinsics " + (pinhole.HasValue ? pinhole.Value.ToString() : "none"));
            }

            double timestampMs = Time.realtimeSinceStartupAsDouble * 1000.0;
            long capturedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            bool queued = _encoder.TryEncode(pixels, width, height, true, rotation, false, _quality, (jpeg, w, h, error) =>
            {
                if (jpeg == null)
                {
                    done(null, error);
                    return;
                }
                // The record describes the upright frame: SourceWidth/Height are the converted frame's, turned.
                int uprightSourceWidth = rotation % 180 == 0 ? sourceWidth : sourceHeight;
                int uprightSourceHeight = rotation % 180 == 0 ? sourceHeight : sourceWidth;
                FrameIntrinsics intrinsics = pinhole.HasValue
                    ? FrameIntrinsics.FromPinhole(pinhole.Value, uprightSourceWidth, uprightSourceHeight, IntrinsicsSource.Runtime)
                    : FrameIntrinsics.FromFieldOfView(60f, w, h, uprightSourceWidth, uprightSourceHeight);
                Status = "frames " + w + "x" + h + (pinhole.HasValue ? "" : " (no intrinsics: 60° assumed)");
                done(new CapturedFrame(jpeg, intrinsics, pinhole, cameraPose, poseSource, timestampMs, capturedAt)
                {
                    ImageTimestamp = imageTimestamp,
                    FrameTimestampNs = frameTimestampNs,
                    // Meta OpenXR's CPU image is the left passthrough camera; a phone's is its one camera.
                    Camera = _phone ? null : "left",
                    Depth = depth,
                }, null);
            });
            return queued;
        }

        /// The runtime's intrinsics in the converted, upright frame's grid; null when the runtime gives none.
        private PinholeIntrinsics? RuntimePinhole(int sourceWidth, int sourceHeight, int width, int height, int rotation)
        {
            if (!_camera.TryGetIntrinsics(out XRCameraIntrinsics k)) return null;
            int kw = k.resolution.x > 0 ? k.resolution.x : sourceWidth;
            int kh = k.resolution.y > 0 ? k.resolution.y : sourceHeight;
            var pinhole = new PinholeIntrinsics(k.focalLength.x, k.focalLength.y, k.principalPoint.x, k.principalPoint.y, kw, kh);
            if (!pinhole.IsValid) return null;
            // The intrinsics are given for the runtime's image size (the CPU image's on ARCore and ARKit); rescale to the
            // converted frame, then turn with the pixels.
            return pinhole.ScaledTo(width, height).Rotated(rotation);
        }

        /// Asks once for the camera configuration whose image is closest above the web client's long edge, where the
        /// runtime lets configurations be chosen (ARCore's default CPU image can be 640 x 480).
        private void ChooseConfiguration()
        {
            if (_configured) return;
            _configured = true;
            XRCameraSubsystem subsystem = _camera.subsystem;
            if (subsystem == null || !subsystem.subsystemDescriptor.supportsCameraConfigurations) return;
            try
            {
                using (NativeArray<XRCameraConfiguration> configurations = _camera.GetConfigurations(Allocator.Temp))
                {
                    if (configurations.Length == 0) return;
                    var sizes = new List<FrameDimensions>(configurations.Length);
                    foreach (XRCameraConfiguration c in configurations) sizes.Add(new FrameDimensions(c.width, c.height));
                    int pick = FrameSize.PickConfiguration(sizes, _maxLongEdge);
                    if (pick < 0) return;
                    XRCameraConfiguration chosen = configurations[pick];
                    if (_camera.currentConfiguration.HasValue && _camera.currentConfiguration.Value.Equals(chosen)) return;
                    _camera.currentConfiguration = chosen;
                    Debug.Log("[scan] camera configuration " + chosen.width + "x" + chosen.height + " of " + configurations.Length);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the camera configuration could not be set: " + e.Message);
            }
        }

        private static DisplayOrientation CurrentOrientation()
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

        public void Pump()
        {
            _encoder.Pump();
        }

        public void Dispose()
        {
            _started = false;
            if (_listening && _camera != null) _camera.frameReceived -= OnCameraFrame;
            _listening = false;
        }
    }
}
