using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Companion.Capture
{
    /// Turns frames upright and encodes them as JPEG off the main thread (ImageConversion.EncodeArrayToJPG is
    /// thread-safe), and hands the result back on the main thread. One per frame source; pump it from Update.
    ///
    /// Two kinds of frame come in. TryEncode takes Color32 pixels a source has already scaled (WebCamTexture, the
    /// generated frames). TryEncodePixels takes a camera image's RGBA32 bytes, in a buffer the encoder keeps
    /// (PixelBuffer), and averages them down on the worker (FrameResampler): AR Foundation's CPU image, whose keyframes
    /// then allocate nothing but their JPEG.
    public sealed class FrameEncoder
    {
        private readonly ConcurrentQueue<Action> _completed = new ConcurrentQueue<Action>();
        private readonly ReusableBuffer _pixels = new ReusableBuffer();
        private readonly FrameResampler _resampler = new FrameResampler();
        private int _inFlight;

        /// Encodes now and then: at most one job at a time, so a slow encode never piles up frames.
        public bool Busy => _inFlight > 0;

        /// The buffers and weight tables the camera-image path has made. The first frame of a size makes them; the frames
        /// of that size after it make none.
        public int BufferAllocations => _pixels.Allocations + _resampler.Allocations;

        /// Turns `pixels` (top-down when `topDown`, else bottom-up texture rows) upright and encodes them. `then` gets the
        /// JPEG, its size and the rows' turn, or null and a reason, on the main thread at the next Pump.
        public bool TryEncode(Color32[] pixels, int width, int height, bool topDown, int rotationDegrees, bool mirrored,
                              int quality, Action<byte[], int, int, string> then)
        {
            if (Busy) return false;
            _inFlight++;
            Task.Run(() =>
            {
                byte[] jpeg = null;
                int w = 0;
                int h = 0;
                string error = null;
                try
                {
                    Color32[] rows = topDown
                        ? FrameOrientation.TopDownToTextureRows(pixels, width, height, rotationDegrees, out w, out h)
                        : FrameOrientation.TextureRowsUpright(pixels, width, height, rotationDegrees, mirrored, out w, out h);
                    jpeg = ImageConversion.EncodeArrayToJPG(rows, GraphicsFormat.R8G8B8A8_SRGB, (uint)w, (uint)h, 0, quality);
                    if (jpeg == null || jpeg.Length == 0) error = "the JPEG encoder returned nothing";
                }
                catch (Exception e)
                {
                    error = e.GetType().Name + ": " + e.Message;
                }
                _completed.Enqueue(() =>
                {
                    _inFlight--;
                    then(error == null ? jpeg : null, w, h, error);
                });
            });
            return true;
        }

        /// The buffer for a camera image of `width` x `height` in RGBA32 (4 bytes a pixel, rows from the top), to fill and
        /// hand to TryEncodePixels: the same array as last time while the size stays the same. Not while Busy: the worker
        /// is reading it.
        public byte[] PixelBuffer(int width, int height)
        {
            if (Busy) throw new InvalidOperationException("the encoder is still reading the last frame");
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "the size must be positive");
            return _pixels.Get(checked(width * height * 4));
        }

        /// Encodes `pixels` (from PixelBuffer: `width` x `height` RGBA32, rows from the top) on a worker thread: averages
        /// them down to `scaledWidth` x `scaledHeight` (FrameResampler), turns them clockwise by `rotationDegrees` and
        /// encodes the JPEG. `then` gets the JPEG and its upright size, or null and a reason, on the main thread at the
        /// next Pump. Until then the buffer is the worker's: nothing may write to it.
        public bool TryEncodePixels(byte[] pixels, int width, int height, int scaledWidth, int scaledHeight, int rotationDegrees,
                                    int quality, Action<byte[], int, int, string> then)
        {
            if (Busy) return false;
            if (pixels == null) throw new ArgumentNullException(nameof(pixels));
            _inFlight++;
            Task.Run(() =>
            {
                byte[] jpeg = null;
                int w = 0;
                int h = 0;
                string error = null;
                try
                {
                    byte[] rows = _resampler.Resample(pixels, width, height, scaledWidth, scaledHeight, rotationDegrees, out w, out h);
                    jpeg = ImageConversion.EncodeArrayToJPG(rows, GraphicsFormat.R8G8B8A8_SRGB, (uint)w, (uint)h, 0, quality);
                    if (jpeg == null || jpeg.Length == 0) error = "the JPEG encoder returned nothing";
                }
                catch (Exception e)
                {
                    error = e.GetType().Name + ": " + e.Message;
                }
                _completed.Enqueue(() =>
                {
                    _inFlight--;
                    then(error == null ? jpeg : null, w, h, error);
                });
            });
            return true;
        }

        /// Runs the finished jobs' callbacks. Call from the main thread every frame.
        public void Pump()
        {
            while (_completed.TryDequeue(out Action action)) action();
        }
    }
}
