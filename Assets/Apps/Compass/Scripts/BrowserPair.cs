using System;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace Companion.Apps.Compass
{
    // A scan only fills in the existing device grant in the signed-in browser.
    // The device keeps polling the same grant. It never follows a scanned URL.
    internal sealed class BrowserPair
    {
        private const string Plugin = "com.companionintelligence.compass.CompassQrCamera";
        private const string ScanFailed = "Camera unavailable. Enter the letters in your browser.";
        private string _code;
        private bool _camera;
        private UnityWebRequest _request;
        private float _deadline;
        public string Message { get; private set; }
        public bool Active => _camera || _request != null || _waiting;
        private bool _waiting;
        private int _generation;

        public static bool Supported(string origin)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && (COMPANION_DEVICE_QUEST3 || COMPANION_DEVICE_AURA)
            return IsPortal(origin);
#else
            return false;
#endif
        }

        internal static bool IsPortal(string origin) =>
            string.Equals(origin?.TrimEnd('/'), CompassPortal.PublicAddress, StringComparison.OrdinalIgnoreCase);

        internal static string LinkBody(string ticket, string code)
        {
            if (!Guid.TryParseExact(ticket, "D", out var id) || id.ToString("D") != ticket ||
                ticket[14] != '4' || !"89ab".Contains(ticket[19].ToString())) return null;
            string letters = code?.Replace("-", "");
            if (letters == null || letters.Length != 8) return null;
            foreach (char letter in letters) if ("ABCDEFGHJKMNPQRSTVWXYZ".IndexOf(letter) < 0) return null;
            return "{\"ticket\":\"" + ticket + "\",\"user_code\":\"" + letters + "\"}";
        }

        public void Begin(string code)
        {
            Reset();
            _code = code;
#if UNITY_ANDROID && !UNITY_EDITOR
#if COMPANION_DEVICE_QUEST3
            const bool quest = true;
            const string permission = "horizonos.permission.HEADSET_CAMERA";
#else
            const bool quest = false;
            const string permission = "android.permission.CAMERA";
#endif
            int generation = _generation;
            void Open(string ignored)
            {
                if (generation != _generation) return;
                _waiting = false;
                try
                {
                    using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                    using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                    using var reader = new AndroidJavaClass(Plugin);
                    reader.CallStatic("start", activity, quest);
                    _camera = true;
                    _deadline = Time.realtimeSinceStartup + 32;
                    Message = "Look at the browser QR. Frames stay on this headset.";
                }
                catch (AndroidJavaException) { Message = ScanFailed; }
            }
            if (Permission.HasUserAuthorizedPermission(permission)) Open(permission);
            else
            {
                _waiting = true;
                _deadline = Time.realtimeSinceStartup + 60;
                Message = "Allow camera access or enter the letters in your browser.";
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionGranted += Open;
                callbacks.PermissionDenied += _ => {
                    if (generation == _generation) { _waiting = false; Message = ScanFailed; }
                };
                Permission.RequestUserPermission(permission, callbacks);
            }
#endif
        }

        public void CheckCode(string code)
        {
            if (_code != null && _code != code) Reset();
        }

        public void Tick()
        {
            if (_request != null)
            {
                if (!_request.isDone) return;
                bool linked = _request.result == UnityWebRequest.Result.Success && _request.responseCode == 200 &&
                    _request.downloadHandler.text.Trim() == "{\"linked\":true}";
                _request.Dispose();
                _request = null;
                Message = linked ? "Match these letters in your browser. Choose Memory and approve."
                    : "QR read. Request a fresh QR or enter the letters manually.";
                return;
            }
            if (!Active) return;
            if (Time.realtimeSinceStartup >= _deadline) { Reset(); Message = "Scan timed out. Try again."; return; }
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!_camera) return;
            try
            {
                using var reader = new AndroidJavaClass(Plugin);
                string value = reader.CallStatic<string>("poll");
                if (value == "waiting") return;
                StopCamera();
                string body = LinkBody(value, _code);
                if (body == null) { Message = value == "timeout" ? "No QR found. Move closer and retry." : ScanFailed; return; }
                Debug.Log("[Compass] Browser pairing QR decoded locally. Camera closed.");
                _request = new UnityWebRequest(CompassPortal.PublicAddress + "/api/auth/device/qr/link", "POST")
                {
                    uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body)),
                    downloadHandler = new DownloadHandlerBuffer(),
                    timeout = 10,
                    redirectLimit = 0
                };
                _request.SetRequestHeader("Content-Type", "application/json");
                _request.SendWebRequest();
                Message = "QR read. Connecting to Portal…";
            }
            catch (AndroidJavaException) { Reset(); Message = ScanFailed; }
#endif
        }

        private void StopCamera()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!_camera) return;
            _camera = false;
            try { using var reader = new AndroidJavaClass(Plugin); reader.CallStatic("stop"); }
            catch (AndroidJavaException) { /* Native timeout still closes the camera. */ }
#endif
        }

        public void Pause()
        {
            // The Android permission sheet itself can briefly pause Unity.
            if (!_waiting) Reset();
        }

        public void Reset()
        {
            ++_generation;
            _waiting = false;
            StopCamera();
            _request?.Abort();
            _request?.Dispose();
            _request = null;
            _code = null;
            Message = null;
        }
    }
}
