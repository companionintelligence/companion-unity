// WebCamTexture is compiled only into the builds that use it: the Aura's and the Editor. Unity adds the CAMERA permission
// and the camera features to any Android player whose scripts use WebCamTexture, and its webcam code to any iOS player,
// so without this guard the PICO build, which never opens a camera, would declare one.
#if UNITY_EDITOR || COMPANION_DEVICE_AURA
#define COMPANION_WEBCAM
#endif

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Companion.Capture
{
    /// Camera frames through Unity's WebCamTexture, which is Camera2 on Android: the XREAL Aura's camera 0, which Unity's
    /// Android XR camera subsystem does not expose (it has no image capture). The Aura probe found camera 0 at 30 Hz and
    /// 1920 × 1080 through Camera2; whether WebCamTexture lists it is the Aura's device check 1 (package README).
    ///
    /// From the Aura scaffold's WebCamFrameSource, with three changes: frames are turned the right way
    /// (FrameOrientation.TextureRowsUpright), they are encoded off the main thread, and the intrinsics come from the
    /// camera's Camera2 characteristics (a calibration, else the focal-length estimate) instead of a fixed 60°.
    ///
    /// Only Aura builds and the Editor have it (see the top of this file); elsewhere Start says so and returns false.
    public sealed class WebCamFrameSource : IFrameSource
    {
        private readonly int _requestedWidth;
        private readonly int _requestedHeight;
        private readonly int _requestedFps;
        private readonly int _quality;
        private readonly int _maxLongEdge;
        private readonly float _assumedFovY;
        private readonly FrameEncoder _encoder = new FrameEncoder();
#if COMPANION_WEBCAM
        private WebCamTexture _webcam;
        private bool _reported;
#endif
        private Camera2Facts _facts;

        public WebCamFrameSource(int requestedWidth = 1920, int requestedHeight = 1080, int requestedFps = 30,
                                 int jpegQuality = FrameSize.JpegQuality, int maxLongEdgePx = FrameSize.MaxLongEdgePx,
                                 float assumedFovYDegrees = 60f)
        {
            _requestedWidth = requestedWidth;
            _requestedHeight = requestedHeight;
            _requestedFps = requestedFps;
            _quality = Mathf.Clamp(jpegQuality, 1, 100);
            _maxLongEdge = Math.Max(16, maxLongEdgePx);
            _assumedFovY = assumedFovYDegrees;
        }

        /// True in the builds that have the WebCamTexture route: the Aura's and the Editor.
        public static bool InThisBuild
        {
            get
            {
#if COMPANION_WEBCAM
                return true;
#else
                return false;
#endif
            }
        }

        public string Name { get; private set; } = "WebCamTexture";
#if COMPANION_WEBCAM
        public bool IsReady => _webcam != null && _webcam.isPlaying;
#else
        public bool IsReady => false;
#endif
        public string Status { get; private set; } = "not started";
        public FrameEncoder Encoder => _encoder;

        /// The Camera2 facts of the opened camera, when they could be read (null off Android).
        public Camera2Facts Facts => _facts;

        /// Starts the first back-facing camera (on the Aura, camera 0). False when the device lists no camera.
        public bool Start()
        {
#if !COMPANION_WEBCAM
            Status = "no camera route in this build: WebCamTexture is compiled into Aura builds and the Editor only";
            return false;
#else
            WebCamDevice[] devices = WebCamTexture.devices;
            if (devices == null || devices.Length == 0)
            {
                Status = "no camera: WebCamTexture lists none (see the Aura's device check 1)";
                return false;
            }
            int pick = 0;
            for (int i = 0; i < devices.Length; i++)
            {
                if (!devices[i].isFrontFacing)
                {
                    pick = i;
                    break;
                }
            }
            string name = devices[pick].name;
            _webcam = new WebCamTexture(name, _requestedWidth, _requestedHeight, _requestedFps);
            _webcam.Play();
            Name = "WebCamTexture " + name;
            List<Camera2Facts> all = Camera2Facts.ReadAll();
            _facts = Camera2Facts.ForWebCamName(all, name);
            Debug.Log("[scan] camera " + name + " of " + devices.Length + ", requested " + _requestedWidth + "x" + _requestedHeight +
                      " at " + _requestedFps + " Hz; Camera2: " + (_facts != null ? _facts.Describe() : "no facts"));
            Status = "camera " + name + " starting";
            return true;
#endif
        }

        public bool TryBeginCapture(PoseF cameraPose, PoseSource poseSource, Action<CapturedFrame, string> done)
        {
            _encoder.Pump();
#if !COMPANION_WEBCAM
            return false;
#else
            if (!IsReady || _encoder.Busy || !_webcam.didUpdateThisFrame) return false;

            int width = _webcam.width;
            int height = _webcam.height;
            Color32[] pixels = _webcam.GetPixels32();
            if (width <= 16 || height <= 16 || pixels.Length != width * height) return false; // the 16 x 16 placeholder before the first frame

            int rotation = _webcam.videoRotationAngle;
            bool mirrored = _webcam.videoVerticallyMirrored;
            if (!_reported)
            {
                _reported = true;
                Debug.Log("[scan] frame " + width + "x" + height + ", rotation " + rotation + ", mirrored " + mirrored);
            }

            // Downscale on the main thread is not possible without a texture, so the camera's own size is requested and
            // the long edge is fitted by a nearest-neighbour pick here, before the encoder turns it.
            FrameDimensions fitted = FrameSize.FitLongEdge(width, height, _maxLongEdge);
            Color32[] scaled = fitted.Width == width && fitted.Height == height ? pixels : Downscale(pixels, width, height, fitted);

            PinholeIntrinsics? pinhole = null;
            IntrinsicsSource source = IntrinsicsSource.AssumedFieldOfView;
            if (_facts != null)
            {
                IntrinsicsSource chosen = _facts.StreamIntrinsics(width, height, out PinholeIntrinsics streamK);
                if (chosen != IntrinsicsSource.None)
                {
                    source = chosen;
                    pinhole = streamK.ScaledTo(fitted.Width, fitted.Height).Rotated(rotation);
                }
            }

            double timestampMs = Time.realtimeSinceStartupAsDouble * 1000.0;
            long capturedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            int sourceWidth = rotation % 180 == 0 ? width : height;
            int sourceHeight = rotation % 180 == 0 ? height : width;
            return _encoder.TryEncode(scaled, fitted.Width, fitted.Height, false, rotation, mirrored, _quality, (jpeg, w, h, error) =>
            {
                if (jpeg == null)
                {
                    done(null, error);
                    return;
                }
                FrameIntrinsics intrinsics = pinhole.HasValue
                    ? FrameIntrinsics.FromPinhole(pinhole.Value, sourceWidth, sourceHeight, source)
                    : FrameIntrinsics.FromFieldOfView(_assumedFovY, w, h, sourceWidth, sourceHeight);
                Status = "frames " + w + "x" + h + " (" + KeyframeRecord.IntrinsicsSourceName(intrinsics.Source) + ")";
                done(new CapturedFrame(jpeg, intrinsics, pinhole, cameraPose, poseSource, timestampMs, capturedAt), null);
            });
#endif
        }

        /// Nearest-neighbour downscale of bottom-up rows (each output row samples the source row it falls in).
        private static Color32[] Downscale(Color32[] source, int width, int height, FrameDimensions target)
        {
            var result = new Color32[target.Width * target.Height];
            for (int y = 0; y < target.Height; y++)
            {
                int sy = Math.Min(height - 1, (int)((y + 0.5) * height / target.Height));
                for (int x = 0; x < target.Width; x++)
                {
                    int sx = Math.Min(width - 1, (int)((x + 0.5) * width / target.Width));
                    result[y * target.Width + x] = source[sy * width + sx];
                }
            }
            return result;
        }

        public void Pump()
        {
            _encoder.Pump();
        }

        public void Dispose()
        {
#if COMPANION_WEBCAM
            if (_webcam != null)
            {
                _webcam.Stop();
                UnityEngine.Object.Destroy(_webcam);
                _webcam = null;
            }
#endif
        }
    }

    /// Generated JPEGs, for testing the upload path without a camera. The frames show no room, so a scan made with them
    /// cannot be reconstructed: use them only to check connectivity, sign-in and the keyframe contract.
    public sealed class PlaceholderFrameSource : IFrameSource
    {
        private readonly int _width;
        private readonly int _height;
        private readonly int _quality;
        private readonly FrameEncoder _encoder = new FrameEncoder();
        private int _index;

        public PlaceholderFrameSource(int width = 1280, int height = 720, int jpegQuality = FrameSize.JpegQuality)
        {
            _width = Math.Max(16, width);
            _height = Math.Max(16, height);
            _quality = Mathf.Clamp(jpegQuality, 1, 100);
        }

        public string Name => "placeholder frames";
        public bool IsReady => true;
        public string Status => "generated frames: they show no room";
        public FrameEncoder Encoder => _encoder;

        public bool Start()
        {
            return true;
        }

        public bool TryBeginCapture(PoseF cameraPose, PoseSource poseSource, Action<CapturedFrame, string> done)
        {
            _encoder.Pump();
            if (_encoder.Busy) return false;
            var pixels = new Color32[_width * _height];
            byte blue = (byte)(_index++ * 37 % 256);
            for (int i = 0; i < pixels.Length; i++)
            {
                int x = i % _width;
                int y = i / _width;
                pixels[i] = new Color32((byte)(x * 255 / (_width - 1)), (byte)(y * 255 / (_height - 1)), blue, 255);
            }
            PinholeIntrinsics pinhole = PinholeIntrinsics.FromFovY(60, _width, _height);
            double timestampMs = Time.realtimeSinceStartupAsDouble * 1000.0;
            long capturedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return _encoder.TryEncode(pixels, _width, _height, false, 0, false, _quality, (jpeg, w, h, error) =>
            {
                if (jpeg == null)
                {
                    done(null, error);
                    return;
                }
                FrameIntrinsics intrinsics = FrameIntrinsics.FromFieldOfView(60f, w, h, w, h);
                done(new CapturedFrame(jpeg, intrinsics, pinhole, cameraPose, poseSource, timestampMs, capturedAt), null);
            });
        }

        public void Pump()
        {
            _encoder.Pump();
        }

        public void Dispose()
        {
        }
    }
}
