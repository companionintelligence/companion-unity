using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace Companion.Capture
{
    /// Runs one room scan on any device. Start opens a Scan server session; while the device moves, a posed keyframe goes
    /// up whenever it has moved or turned enough; Stop finalizes the session, and Withdraw deletes its frames on the
    /// server. Where the device gives no camera frames (CaptureProfile.UploadsKeyframes is false), the poses are kept on
    /// the device instead (LocalSessionRecorder).
    ///
    /// The session logic is the Aura scaffold's AuraScanController, with the per-frame rules in KeyframeGate and the UI
    /// left to the app (it calls StartScan, StopScan and WithdrawConsent, and reads Phase, Status and the gate's counts).
    public sealed class ScanCapture : MonoBehaviour
    {
        public enum Phase { Idle, Preparing, Opening, Recording, Finalizing, Withdrawing }

        [Header("Keyframe trigger (as Companion-Scan src/capture/keyframes.ts)")]
        public float minIntervalSeconds = 1.2f;
        public float minMoveMetres = 0.30f;
        public float minTurnDegrees = 20f;

        [Header("Frames")]
        [Tooltip("Send generated JPEGs instead of camera frames. Tests the upload path only: those frames show no room.")]
        public bool placeholderFrames;
        [Range(1, 100)] public int jpegQuality = FrameSize.JpegQuality;
        public int maxLongEdgePx = FrameSize.MaxLongEdgePx;
        [Tooltip("The field of view written when a camera reports no intrinsics. Not measured.")]
        public float assumedFovYDegrees = 60f;

        private CaptureProfile _profile;
        private ScanServerClient _client;
        private Transform _cameraTransform;
        private ARCameraManager _cameraManager;
        private IFrameSource _frames;
        private DevicePose _pose;
        private KeyframeGate _gate;
        private LocalSessionRecorder _local;
        private KeyframeContext _context;
        private Phase _phase = Phase.Idle;
        /// Bumped by Start and by Withdraw, so a coroutine that has been overtaken knows to stop.
        private int _run;
        private bool _setupInFlight;
        private bool _captureInFlight;
        private bool _uploadInFlight;
        private int _pendingEpoch;
        private string _sessionId;
        private string _lastSessionId;
        private bool _lastWasLocal;

        /// Called with each keyframe as it is taken, before it is uploaded: the frame, its index, and the session id.
        public event Action<CapturedFrame, int, string> KeyframeCaptured;

        /// Called when the phase or the status line changes.
        public event Action Changed;

        public Phase CurrentPhase => _phase;
        public CaptureProfile Profile => _profile;
        public KeyframeGate Gate => _gate;
        public IFrameSource Frames => _frames;
        public string SessionId => _sessionId ?? _lastSessionId;
        public bool IsLocal => (_local != null && _sessionId != null) || _lastWasLocal;
        public string Status { get; private set; } = "";
        public string FramesStatus => _frames != null ? _frames.Name + ": " + _frames.Status : "no frames";
        public string ServerAddress => _client != null ? _client.Address : "no server";
        public PoseSource RecordedPoseSource => _pose != null ? _pose.PoseSource : PoseSource.Head;
        public bool CanWithdraw => _phase == Phase.Opening || _phase == Phase.Recording || _phase == Phase.Finalizing || _lastSessionId != null;

        /// Sets what the capture runs on. Call before StartScan; the app calls it once it has built the rig.
        public void Configure(CaptureProfile profile, ScanServerClient client, Transform cameraTransform, ARCameraManager cameraManager)
        {
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            _client = client;
            _cameraTransform = cameraTransform;
            _cameraManager = cameraManager;
            _context = new KeyframeContext
            {
                // ARCore, ARKit and OpenXR give metres by contract; the Editor's mouse-look camera does not.
                ScaleMode = profile.DeviceId == "editor" ? null : KeyframeContext.NativeMetric,
                Device = profile.DeviceId,
                HasPoseSource = true,
                WriteIntrinsicsSource = true,
            };
            _gate = new KeyframeGate(new KeyframeSchedule(minIntervalSeconds, float.PositiveInfinity, minMoveMetres, minTurnDegrees));
            SetStatus(profile.Summary);
        }

        /// Starts a scan. Pressing Start is the person's yes: frames go to the server until Stop, Withdraw or the app pauses.
        public void StartScan()
        {
            if (_profile == null || _phase != Phase.Idle || _setupInFlight) return;
            if (_uploadInFlight)
            {
                SetStatus("the last upload is still finishing; try again in a moment");
                return;
            }
            _phase = Phase.Preparing;
            _setupInFlight = true;
            _run++;
            StartCoroutine(Open(_run));
        }

        /// Ends the walk. The last upload gets up to UploadPolicy.DrainSeconds to land, then the session is finalized.
        public void StopScan()
        {
            if (_phase != Phase.Recording) return;
            _phase = Phase.Finalizing;
            _gate.End();
            _lastSessionId = _sessionId;
            _lastWasLocal = _local != null;
            Changed?.Invoke();
            StartCoroutine(Finalize(_run, _sessionId));
        }

        /// Withdraws consent: nothing more is sent, the upload in flight is cancelled, and the session's frames are deleted
        /// on the server (or the recording on the device).
        public void WithdrawConsent()
        {
            if (_phase == Phase.Idle && _lastSessionId == null) return;
            _run++;
            string target = _sessionId ?? _lastSessionId;
            bool local = (_local != null && _sessionId != null) || _lastWasLocal;
            _sessionId = null;
            _lastSessionId = target;
            _gate?.End();
            _client?.CancelUploads();
            ReleaseFrames();
            _phase = Phase.Withdrawing;
            Changed?.Invoke();
            StartCoroutine(Delete(_run, target, local));
        }

        private IEnumerator Open(int run)
        {
            yield return Setup(run);
            _setupInFlight = false;
            Changed?.Invoke();
        }

        private IEnumerator Setup(int run)
        {
            SetStatus("asking for permissions");
            List<string> refused = null;
            yield return RuntimePermissions.Request(_profile.Permissions, r => refused = r);
            if (run != _run) yield break;
            if (refused != null && refused.Count > 0)
            {
                Debug.LogWarning("[scan] refused: " + string.Join(", ", refused));
            }

            bool started = PrepareFrames(refused ?? new List<string>());
            bool uploads = _profile.UploadsKeyframes || placeholderFrames;
            if (uploads && (_frames == null || !started))
            {
                string why = _frames != null ? _frames.Status : "this device gives no camera frames";
                ReleaseFrames();
                _phase = Phase.Idle;
                SetStatus("no camera frames: " + why);
                yield break;
            }

            if (!uploads)
            {
                _local = new LocalSessionRecorder();
                if (!_local.Begin(_profile.DeviceId, out string error))
                {
                    _local = null;
                    _phase = Phase.Idle;
                    SetStatus(error);
                    yield break;
                }
                BeginRecording(_local.SessionId);
                SetStatus("recording poses on the device (no camera frames here): " + _local.Folder);
                yield break;
            }

            if (_client == null || !_client.IsUsable)
            {
                ReleaseFrames();
                _phase = Phase.Idle;
                SetStatus("no Scan server: " + (_client != null ? _client.Problem : "not configured"));
                yield break;
            }

            _phase = Phase.Opening;
            SetStatus("opening a session on " + _client.Address);
            ApiResult result = default;
            string sessionId = null;
            ScanServerClient client = _client;
            yield return client.CreateSession((r, id) =>
            {
                result = r;
                sessionId = id;
            });
            if (run != _run)
            {
                // Withdrawn while the session was being opened: its frames are deleted as soon as it exists.
                ReleaseFrames();
                if (!string.IsNullOrEmpty(sessionId)) yield return client.DeleteSession(sessionId, _ => { });
                yield break;
            }
            if (!result.Ok || string.IsNullOrEmpty(sessionId))
            {
                ReleaseFrames();
                _phase = Phase.Idle;
                SetStatus("could not open a session: " + result.Describe());
                yield break;
            }
            BeginRecording(sessionId);
            SetStatus("recording: session " + sessionId);
        }

        private void BeginRecording(string sessionId)
        {
            _sessionId = sessionId;
            _lastSessionId = null;
            _lastWasLocal = false;
            _gate.Begin();
            _phase = Phase.Recording;
        }

        /// The frame source and the pose reader for this device. The lens pose comes from Camera2 where it is reported
        /// (the Quest's left passthrough camera); elsewhere the pose is the head's or the AR camera's. Starts the source
        /// once, and says whether it started.
        private bool PrepareFrames(List<string> refused)
        {
            bool started = false;
            ReleaseFrames();
            PoseF headFromCamera = PoseF.Identity;
            bool lensKnown = false;
            FrameSourceKind kind = placeholderFrames ? FrameSourceKind.Placeholder : _profile.Frames;
            switch (kind)
            {
                case FrameSourceKind.ArCpuImage:
                    _frames = new ArCpuImageFrameSource(_cameraManager, _profile.Pose == PoseSourceKind.ArCamera, jpegQuality, maxLongEdgePx);
                    if (_profile.UsesLensPose)
                    {
                        Camera2Facts left = Camera2Facts.QuestLeftPassthrough(Camera2Facts.ReadAll());
                        if (left != null)
                        {
                            headFromCamera = left.HeadFromCamera(out lensKnown);
                            Debug.Log("[scan] passthrough camera: " + left.Describe());
                        }
                        else
                        {
                            Debug.LogWarning("[scan] no Camera2 facts for the left passthrough camera: the pose is the head's");
                        }
                    }
                    break;
                case FrameSourceKind.WebCam:
                    if (refused.Contains(CaptureProfile.AndroidCamera))
                    {
                        _frames = null;
                        SetStatus("the camera permission was refused");
                        break;
                    }
                    var webcam = new WebCamFrameSource(1920, 1080, 30, jpegQuality, maxLongEdgePx, assumedFovYDegrees);
                    _frames = webcam;
                    started = webcam.Start();
                    if (started && webcam.Facts != null && _profile.UsesLensPose)
                    {
                        headFromCamera = webcam.Facts.HeadFromCamera(out lensKnown);
                    }
                    break;
                case FrameSourceKind.Placeholder:
                    _frames = new PlaceholderFrameSource(1280, 720, jpegQuality);
                    break;
                default:
                    _frames = null;
                    break;
            }
            if (_frames != null && kind != FrameSourceKind.WebCam) started = _frames.Start();
            _pose = new DevicePose(_cameraTransform, _profile, headFromCamera, lensKnown);
            Debug.Log("[scan] " + _profile.Summary + "; frames: " + (_frames != null ? _frames.Name + (started ? "" : " (did not start: " + _frames.Status + ")") : "none") +
                      "; pose: " + KeyframeRecord.PoseSourceName(_pose.PoseSource));
            return started;
        }

        private void Update()
        {
            // Finished frames reach OnFrame from here, whatever the phase: one that lands after Stop is dropped there.
            _frames?.Pump();
            if (_phase != Phase.Recording || _gate == null || _pose == null) return;
            float now = Time.realtimeSinceStartup;
            if (!_pose.TryGetCameraPose(out PoseF pose, out bool tracked)) tracked = false;
            GateDecision decision = _gate.Check(now, _uploadInFlight || _captureInFlight, tracked, pose);
            if (decision == GateDecision.LimitReached)
            {
                SetStatus("the session reached the server's keyframe limit, so it was finalized");
                StopScan();
                return;
            }
            if (decision != GateDecision.Capture) return;

            if (_local != null)
            {
                int index = _gate.TakeIndex();
                _local.Append(KeyframeRecord.ToPoseJson(index, Time.realtimeSinceStartupAsDouble * 1000.0,
                                                        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _gate.Epoch,
                                                        PoseConvention.ToRightHanded(pose), _context.WithPoseSource(_pose.PoseSource)));
                return;
            }

            if (_frames == null)
            {
                _gate.FrameUnavailable();
                return;
            }
            string sessionId = _sessionId;
            _pendingEpoch = _gate.Epoch;
            _captureInFlight = true;
            if (!_frames.TryBeginCapture(pose, _pose.PoseSource, (frame, error) => OnFrame(sessionId, frame, error)))
            {
                _captureInFlight = false;
                _gate.FrameUnavailable();
            }
        }

        private void OnFrame(string sessionId, CapturedFrame frame, string error)
        {
            _captureInFlight = false;
            if (sessionId != _sessionId || _phase != Phase.Recording) return; // stopped or withdrawn meanwhile
            if (frame == null)
            {
                _gate.FrameUnavailable();
                if (!string.IsNullOrEmpty(error)) Debug.LogWarning("[scan] frame: " + error);
                return;
            }
            int index = _gate.TakeIndex();
            string meta = KeyframeRecord.ToJson(index, frame.TimestampMs, frame.CapturedAtMs, _pendingEpoch,
                                                PoseConvention.ToRightHanded(frame.CameraPose), frame.Intrinsics,
                                                _context.WithPoseSource(frame.PoseSource));
            _uploadInFlight = true;
            StartCoroutine(Upload(sessionId, index, frame.Jpeg, meta));
            KeyframeCaptured?.Invoke(frame, index, sessionId);
        }

        private IEnumerator Upload(string sessionId, int index, byte[] jpeg, string meta)
        {
            ApiResult result = default;
            yield return _client.UploadKeyframe(sessionId, index, jpeg, meta, r => result = r);
            _uploadInFlight = false;
            if (sessionId != _sessionId) yield break; // stopped or withdrawn while this was in flight

            if (result.Ok)
            {
                _gate.UploadSucceeded();
                Changed?.Invoke();
            }
            else
            {
                _gate.UploadFailed(Time.realtimeSinceStartup);
                SetStatus("keyframe " + index + ": " + result.Describe() + "; capture pauses " + UploadPolicy.FailurePauseSeconds + " s");
            }
        }

        private IEnumerator Finalize(int run, string sessionId)
        {
            if (_local != null)
            {
                _local.End(_profile.DeviceId);
                string folder = _local.Folder;
                int count = _local.Count;
                _local = null;
                _sessionId = null;
                ReleaseFrames();
                _phase = Phase.Idle;
                SetStatus(count + " poses kept on the device in " + folder);
                yield break;
            }

            float deadline = Time.realtimeSinceStartup + UploadPolicy.DrainSeconds;
            while ((_uploadInFlight || _captureInFlight) && run == _run && Time.realtimeSinceStartup < deadline) yield return null;
            if (run != _run) yield break; // withdrawn meanwhile: the withdrawal deletes the session

            if (_uploadInFlight) _client.CancelUploads();
            _sessionId = null;
            ReleaseFrames();
            ApiResult result = default;
            yield return _client.FinalizeSession(sessionId, r => result = r);
            if (run != _run) yield break;

            _phase = Phase.Idle;
            SetStatus(result.Ok ? "finalized: session " + sessionId + ", " + _gate.Sent + " keyframes sent" : "finalize failed: " + result.Describe());
        }

        private IEnumerator Delete(int run, string sessionId, bool local)
        {
            if (!string.IsNullOrEmpty(sessionId))
            {
                if (local)
                {
                    _local?.End(_profile.DeviceId);
                    string folder = _local != null ? _local.Folder : Path.Combine(Application.persistentDataPath, "scan-sessions", sessionId);
                    _local = null;
                    try
                    {
                        if (Directory.Exists(folder)) Directory.Delete(folder, true);
                        SetStatus("consent withdrawn: the recording on the device is deleted");
                    }
                    catch (Exception e)
                    {
                        SetStatus("the recording could not be deleted: " + e.Message);
                    }
                }
                else if (_client != null)
                {
                    ApiResult result = default;
                    yield return _client.DeleteSession(sessionId, r => result = r);
                    SetStatus(result.Ok || result.Status == 404
                        ? "consent withdrawn: the session's frames are deleted on the server"
                        : "the server did not confirm the delete: " + result.Describe());
                }
            }
            if (run != _run) yield break;

            _lastSessionId = null;
            _lastWasLocal = false;
            _phase = Phase.Idle;
            Changed?.Invoke();
        }

        private void OnApplicationPause(bool paused)
        {
            // Leaving the app ends the walk, so the session is finalized with the frames it holds.
            if (paused) StopScan();
        }

        private void OnDisable()
        {
            ReleaseFrames();
            _local?.Dispose();
        }

        private void ReleaseFrames()
        {
            _frames?.Dispose();
            _frames = null;
            _captureInFlight = false;
        }

        private void SetStatus(string status)
        {
            Status = status ?? "";
            Debug.Log("[scan] " + Status);
            Changed?.Invoke();
        }
    }

    internal static class KeyframeContextExtensions
    {
        public static KeyframeContext WithPoseSource(this KeyframeContext context, PoseSource source)
        {
            context.PoseSource = source;
            context.HasPoseSource = true;
            return context;
        }
    }
}
