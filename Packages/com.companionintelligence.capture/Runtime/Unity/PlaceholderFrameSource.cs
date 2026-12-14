// Generated JPEGs for the Editor's upload path, without a camera. The whole file is compiled only into the Editor
// (UNITY_EDITOR): a player has no placeholder source, so no device can send generated frames to a Scan server.
#if UNITY_EDITOR
using System;
using UnityEngine;

namespace Companion.Capture
{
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
#endif
