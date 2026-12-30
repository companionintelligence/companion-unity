using System;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace Companion.Core.Auth
{
    // A scan only fills in the existing device grant in the signed-in browser.
    // The device keeps polling the same grant. It never follows a scanned URL.
    public sealed class BrowserPair
    {
        private const string Portal = "https://hub.ci.computer";
        private readonly bool _forScan;
        public BrowserPair(bool forScan = true) => _forScan = forScan;
        public bool Linked { get; private set; }

        private const string Plugin = "com.companionintelligence.pairing.PortalQrCamera";
        private const string ScanFailed = "Camera unavailable. Enter the letters in your browser.";
        private string _code;
        private bool _camera;
        private UnityWebRequest _request;
        private float _deadline;
        public string Message { get; private set; }
        public bool Active => _camera || _request != null || _waiting;
        public bool Reading { get; private set; }
        public bool Linking => _request != null;
        // The native reader scans for 30 seconds. Unity allows two more for the final status.
        private const int CameraSeconds = 30, PollGrace = 2;
        public int SecondsToRead => _camera ? Mathf.Max(0, Mathf.CeilToInt(_deadline - PollGrace - Time.realtimeSinceStartup)) : 0;
#if UNITY_EDITOR
        // The editor exercises the same timeout and cancellation as the native camera.
        public Action<string> CameraForTests;

        public void LinkForTests()
        {
            if (CameraForTests == null || !Reading) throw new InvalidOperationException();
            StopCamera();
            Linked = true;
        }
#endif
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
            string.Equals(origin?.TrimEnd('/'), Portal, StringComparison.OrdinalIgnoreCase);

        internal static string LinkBody(string ticket, string code, bool forScan = true)
        {
            if (ticket == null || ticket.Length != 36 || !Guid.TryParseExact(ticket, "D", out var id) || id.ToString("D") != ticket ||
                ticket[14] != '4' || !"89ab".Contains(ticket[19].ToString())) return null;
            string letters = Letters(code);
            if (letters == null) return null;
            string client = forScan ? "\"client_id\":\"companion-unity-scan\"," : "";
            return "{" + client + "\"ticket\":\"" + ticket + "\",\"user_code\":\"" + letters + "\"}";
        }

        private static string Letters(string code)
        {
            string letters = code != null && code.Length == 9 && code[4] == '-' ? code.Remove(4, 1) : code;
            if (letters == null || letters.Length != 8) return null;
            foreach (char letter in letters) if ("ABCDEFGHJKMNPQRSTVWXYZ".IndexOf(letter) < 0) return null;
            return letters;
        }

        public void Begin(string code)
        {
            Reset();
            if (Letters(code) == null)
            {
                Message = "Request a new sign-in code.";
                return;
            }
            _code = code;
#if UNITY_EDITOR
            if (CameraForTests != null)
            {
                _camera = true;
                _deadline = Time.realtimeSinceStartup + CameraSeconds + PollGrace;
                FirstFrame();
                CameraForTests(code);
            }
#elif UNITY_ANDROID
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
                    reader.CallStatic("start", activity, quest, _forScan);
                    _camera = true;
                    _deadline = Time.realtimeSinceStartup + CameraSeconds + PollGrace;
                    Debug.Log("[Account] Portal QR camera requested.");
                    Message = "Camera frames stay on this headset.";
                }
                catch (AndroidJavaException)
                {
                    Debug.LogWarning("[Account] Portal QR camera unavailable.");
                    Message = ScanFailed;
                }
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

        private void FirstFrame()
        {
            if (Reading) return;
            Reading = true;
            Debug.Log("[Account] Portal QR receiving frames.");
            Message = _forScan ? "You can lower your hand. Hold still with the full QR in view. Photos stay on this headset." :
                "Look at the browser QR. Frames stay on this headset.";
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
                Linked = linked;
                Debug.Log(linked ? "[Account] Portal QR linked. Awaiting approval." : "[Account] Portal QR link failed.");
                Message = linked ? (_forScan ? "Match the letters on your computer. Choose your Scan server and approve." :
                        "Match these letters in your browser. Choose Memory and approve.")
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
                if (value == "reading") { FirstFrame(); return; }
                bool hadFrames = Reading;
                StopCamera();
                string body = LinkBody(value, _code, _forScan);
                if (body == null)
                {
                    Debug.Log(value == "timeout" && hadFrames ? "[Account] Portal QR timed out with frames." :
                        value == "other" ? "[Account] Portal QR wrong application." : "[Account] Portal QR camera unavailable.");
                    Message = value == "timeout" && hadFrames ? "No QR found. Choose New QR code on your computer and try again." :
                        value == "other" && _forScan ? "That QR is for Compass. Choose Scan on your computer." : ScanFailed;
                    return;
                }
                Debug.Log("[Account] Browser pairing QR decoded locally. Camera closed.");
                _request = new UnityWebRequest(Portal + "/api/auth/device/qr/link", "POST")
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
            if (!_camera) return;
            _camera = false;
            Reading = false;
#if UNITY_ANDROID && !UNITY_EDITOR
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
            Linked = false;
            StopCamera();
            _request?.Abort();
            _request?.Dispose();
            _request = null;
            _code = null;
            Message = null;
        }
    }
}
