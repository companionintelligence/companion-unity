using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Companion.Capture
{
    /// Turns frames upright and encodes them as JPEG off the main thread (ImageConversion.EncodeArrayToJPG is
    /// thread-safe), and hands the result back on the main thread. One per frame source; pump it from Update.
    public sealed class FrameEncoder
    {
        private readonly ConcurrentQueue<Action> _completed = new ConcurrentQueue<Action>();
        private int _inFlight;

        /// Encodes now and then: at most one job at a time, so a slow encode never piles up frames.
        public bool Busy => _inFlight > 0;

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

        /// Runs the finished jobs' callbacks. Call from the main thread every frame.
        public void Pump()
        {
            while (_completed.TryDequeue(out Action action)) action();
        }
    }
}
