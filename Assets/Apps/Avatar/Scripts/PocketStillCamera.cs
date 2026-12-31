using System.Collections;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace Companion.Avatar
{
    // Captures exactly one still on a user gesture. Asking a question needs a second
    // gesture, with the captured pixels visible. No file, camera analytics or upload.
    [DisallowMultipleComponent]
    public sealed class PocketStillCamera : MonoBehaviour
    {
        WebCamTexture _camera;
        int _request;
        public Texture2D Still { get; private set; }
        public string Message { get; private set; } = "";
        public bool Busy { get; private set; }

        public void Capture()
        {
            if (Busy || !isActiveAndEnabled || !Application.isFocused) return;
            Clear();
            Busy = true;
            Message = "Waiting for camera permission…";
            StartCoroutine(Take(_request));
        }

        IEnumerator Take(int ticket)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(Permission.Camera))
            {
                var callbacks = new PermissionCallbacks();
                bool done = false;
                callbacks.PermissionGranted += _ => done = true;
                callbacks.PermissionDenied += _ => done = true;
                Permission.RequestUserPermission(Permission.Camera, callbacks);
                double timeout = Time.realtimeSinceStartupAsDouble + 30;
                while (!done && ticket == _request && Time.realtimeSinceStartupAsDouble < timeout) yield return null;
            }
            bool allowed = Permission.HasUserAuthorizedPermission(Permission.Camera);
#else
            yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
            bool allowed = Application.HasUserAuthorization(UserAuthorization.WebCam);
#endif
            if (ticket != _request) yield break;
            try
            {
                if (!allowed || WebCamTexture.devices.Length == 0)
                {
                    Message = "Camera unavailable. Check camera access, then try again.";
                    yield break;
                }
                Message = "Taking one photo…";
                _camera = new WebCamTexture(640, 480, 15);
                _camera.Play();
                double deadline = Time.realtimeSinceStartupAsDouble + 8;
                while (ticket == _request && Time.realtimeSinceStartupAsDouble < deadline)
                {
                    if (_camera.didUpdateThisFrame && _camera.width > 16 && _camera.height > 16)
                    {
                        Still = Snapshot(_camera.GetPixels32(), _camera.width, _camera.height,
                            _camera.videoRotationAngle, _camera.videoVerticallyMirrored);
                        Message = "Review the photo. Only Send photo shares it with the local bridge.";
                        yield break;
                    }
                    yield return null;
                }
                if (ticket == _request) Message = "No frame received. Try again.";
            }
            finally
            {
                if (ticket == _request) Release();
            }
        }

        internal static Texture2D Snapshot(Color32[] pixels, int width, int height, int angle, bool flip)
        {
            float scale = Mathf.Min(1, 512f / Mathf.Max(width, height));
            int w = Mathf.Max(1, Mathf.RoundToInt(width * scale));
            int h = Mathf.Max(1, Mathf.RoundToInt(height * scale));
            bool swap = angle == 90 || angle == 270;
            int outWidth = swap ? h : w;
            var output = new Color32[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sx = x * width / w;
                int sy = y * height / h;
                if (flip) sy = height - 1 - sy;
                int dx = angle == 90 ? y : angle == 180 ? w - 1 - x : angle == 270 ? h - 1 - y : x;
                int dy = angle == 90 ? w - 1 - x : angle == 180 ? h - 1 - y : angle == 270 ? x : y;
                output[dy * outWidth + dx] = pixels[sy * width + sx];
            }
            var image = new Texture2D(outWidth, swap ? w : h, TextureFormat.RGB24, false);
            image.SetPixels32(output);
            image.Apply(false);
            return image;
        }

        void Release()
        {
            if (_camera) { _camera.Stop(); Destroy(_camera); }
            _camera = null;
            Busy = false;
        }

        public void Clear()
        {
            ++_request;
            StopAllCoroutines();
            Release();
            if (Still) Destroy(Still);
            Still = null;
            Message = "";
        }

        void OnApplicationFocus(bool focused) { if (!focused) Clear(); }
        void OnApplicationPause(bool paused) { if (paused) Clear(); }
        void OnDisable() => Clear();
    }
}
