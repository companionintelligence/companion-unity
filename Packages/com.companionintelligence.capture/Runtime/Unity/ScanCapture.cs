using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Companion.Core.Settings;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.ARFoundation;

namespace Companion.Capture
{
    /// Runs one room scan on any device. Start opens a Scan server session; while the device moves, a posed keyframe goes
    /// up whenever it has moved or turned enough; Stop lets a Finisher upload the scan's GLB and sidecar, then finalizes
    /// the session naming that GLB, and Withdraw deletes the session's frames (and the uploaded scan) on the server. Where
    /// the device gives no camera frames (CaptureProfile.UploadsKeyframes is false), the poses are kept on the device
    /// instead (LocalSessionRecorder).
    /// Leaving the app pauses the walk, and a long absence ends it (PausePolicy); a session this run could not finalize
    /// is finalized at the next launch (PendingFinalizeStore). Each delete a withdrawal sends is kept until the server
    /// confirms it, and asked again meanwhile, in this run and after a restart (PendingWithdrawalStore).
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

        [Header("Camera path")]
        [Tooltip("Seconds between two samples of the camera path the scan's GLB draws.")]
        public float pathIntervalSeconds = 0.25f;

        [Header("Leaving the app")]
        [Tooltip("Seconds the app may be away (Control Center, a call, the screen locked) before the walk ends. Not measured.")]
        public float pauseGraceSeconds = (float)PausePolicy.GraceSeconds;

        /// The most camera path samples kept: about 80 minutes at four a second.
        public const int MaxPathSamples = 20000;

        private CaptureProfile _profile;
        private ScanServerClient _client;
        /// The server the current or last session lives on. Stop finalizes and Withdraw deletes there, whatever the
        /// settings point at by then: SetClient only changes where the next scan goes.
        private ScanServerClient _sessionClient;
        private Transform _cameraTransform;
        private ARCameraManager _cameraManager;
        private IFrameSource _frames;
        /// The headset's environment depth, read once per keyframe while a scan records (profile.EnvironmentDepth); null
        /// where there is none.
        private EnvironmentDepthCapture _depth;
        /// A phone's or tablet's environment depth, read once per keyframe while a scan records
        /// (profile.ArDepthImage) and kept on the device, to place what the detector finds in that picture; null where
        /// there is none.
        private ArDepthReader _arDepth;
        /// The step at the start of a scan that asks for movement until depth is measured; it looks at the newest map
        /// five times a second.
        private readonly DepthStartStep _depthStep = new DepthStartStep();
        private float _nextDepthLook;
        private DevicePose _pose;
        private KeyframeGate _gate;
        private LocalSessionRecorder _local;
        private KeyframeContext _context;
        private LensFacts _lens;
        private Phase _phase = Phase.Idle;
        /// Bumped by Start and by Withdraw, so a coroutine that has been overtaken knows to stop.
        private int _run;
        private bool _setupInFlight;
        private bool _captureInFlight;
        private bool _uploadInFlight;
        /// True while a changed scan is being sent again (ResaveScan).
        private bool _resaving;
        /// Earlier copies of the last scan that a resave could not delete on the server: a withdrawal deletes them too.
        private readonly List<string> _olderGlbs = new List<string>();
        private int _pendingEpoch;
        private PoseF _pendingHead;
        private string _pendingTracking;
        private string _sessionId;
        private string _lastSessionId;
        private string _lastGlbFilename;
        private bool _lastWasLocal;
        private readonly List<PoseF> _path = new List<PoseF>();
        private float _nextPathSample;
        private readonly List<XRInputSubsystem> _inputs = new List<XRInputSubsystem>();
        private float _nextInputScan;
        private volatile bool _originChanged;
        /// When the app left the foreground, and the clock that stands still while it is away.
        private readonly PausePolicy _pause = new PausePolicy();
        /// The session that was recording when the app left, if one was: only that walk can end for the time away.
        private string _sessionAtPause;
        private bool _keepingAwake;
        /// True while sessions an earlier run left unfinalized are being finalized (RetryPendingFinalizes).
        private bool _retrying;
        /// A retry was asked for while one ran (another server, or a sign-in): it runs once more when that one ends.
        private bool _retryAgain;

        /// The servers a loop asks again for the deletes withdrawals left unconfirmed there (ConfirmWithdrawals), each with
        /// the client it asks through.
        private readonly Dictionary<string, ScanServerClient> _confirming = new Dictionary<string, ScanServerClient>();

        /// Called with each keyframe as it is taken, before it is uploaded: the frame, its index, and the session id.
        public event Action<CapturedFrame, int, string> KeyframeCaptured;

        /// Called when the phase or the status line changes.
        public event Action Changed;

        /// Builds and uploads the scan before finalize (the perception package's DetectionPinner). Null: finalize sends `{}`.
        public IScanFinisher Finisher { get; set; }

        public Phase CurrentPhase => _phase;
        public CaptureProfile Profile => _profile;
        public KeyframeGate Gate => _gate;
        public IFrameSource Frames => _frames;
        public string SessionId => _sessionId ?? _lastSessionId;
        public bool IsLocal => (_local != null && _sessionId != null) || _lastWasLocal;
        public string Status { get; private set; } = "";
        public string FramesStatus => _frames != null ? _frames.Name + ": " + _frames.Status : "no frames";
        public string ServerAddress => _client != null ? _client.Address : "no server";
        public ScanServerClient Client => _client;
        public PoseSource RecordedPoseSource => _pose != null ? _pose.PoseSource : PoseSource.Head;
        public bool CanWithdraw => _phase == Phase.Opening || _phase == Phase.Recording || _phase == Phase.Finalizing || _lastSessionId != null;

        /// True from Stop until the next Start or a withdrawal, once the last scan is finished on a server: it can be sent
        /// again with changes (ResaveScan). It does not say the server answers now (CanResave does).
        public bool HasScanToResave =>
            _phase == Phase.Idle && !_setupInFlight && !string.IsNullOrEmpty(_lastSessionId) && !_lastWasLocal && Finisher != null &&
            (_sessionClient ?? _client) != null;

        /// True while a changed scan is being sent again.
        public bool IsResaving => _resaving;

        /// Whether this scan's keyframes should carry a depth map: a phone or tablet whose depth reader runs, on a device AR
        /// Foundation does not say lacks depth (ArDepthReader.DepthExpected). The detector then waits for a keyframe whose
        /// map is measured (DetectorDepthWait, in the perception package).
        public bool KeyframesCarryDepth => _arDepth != null && _arDepth.DepthExpected;

        /// The step at the start of a scan where keyframes carry depth (DepthStartStep): Moving while the person is asked
        /// to move the device slowly from side to side, then Ready once depth is measured, or Slow when it has not come.
        public DepthStepState DepthStep => _depthStep.State;

        /// How much of the newest depth map the step last saw measured, 0 to 1.
        public double DepthStepShare => _depthStep.Share;

        /// Whether ResaveScan would start now: a scan to send, nothing else uploading, and a server that can be reached.
        public bool CanResave
        {
            get
            {
                ScanServerClient client = _sessionClient ?? _client;
                return HasScanToResave && !_resaving && !_uploadInFlight && client != null && client.IsUsable;
            }
        }
        /// The scan GLB the last session uploaded, until consent is withdrawn.
        public string LastGlbFilename => _lastGlbFilename;
        /// True when the last scan's finalize did not reach the server: its keyframes (and model) are there, but the
        /// session is not marked finished and does not name its model. False after one that did, while a scan records, and
        /// once the scan is withdrawn.
        public bool LastFinalizeFailed { get; private set; }
        /// What Settings say while a withdrawal's deletes wait for their server to confirm them (PendingWithdrawalStore.Describe);
        /// null once every server has. Until then nothing says the scan is deleted.
        public string WithdrawalStatus => PendingWithdrawalStore.Describe(Withdrawals.All(), _client != null ? _client.Address : null);
        /// The camera's path through the current or last walk, Unity's convention: sampled every pathIntervalSeconds while
        /// tracked, and at every keyframe.
        public IReadOnlyList<PoseF> CameraPath => _path;
        /// How many times the tracking origin moved during this walk (each starts a new epoch).
        public int OriginChanges { get; private set; }
        /// True while the capture keeps the screen on: from Start until it is idle again, except while the app is away.
        public bool KeepsScreenAwake => _keepingAwake;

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
            // The keyframes' and the device details' temperature, only where the profile says the device reads it.
            DeviceStatus.ReadsThermalState = profile.ThermalState;
            _gate = new KeyframeGate(new KeyframeSchedule(minIntervalSeconds, float.PositiveInfinity, minMoveMetres, minTurnDegrees));
            _depth?.Dispose();
            _depth = profile.EnvironmentDepth && cameraTransform != null
                ? EnvironmentDepthCapture.Create(cameraTransform.GetComponent<Camera>())
                : null;
            _arDepth?.Dispose();
            _arDepth = profile.ArDepthImage && cameraTransform != null
                ? ArDepthReader.Create(cameraTransform.GetComponent<Camera>())
                : null;
            SetStatus(profile.Summary);
            RetryPendingFinalizes();
            ConfirmWithdrawals(_client);
        }

        /// Points the capture at another Scan server (the settings panel). Only while idle; the next scan uses it. A finished
        /// scan that can still be withdrawn stays with the server it ran on: Withdraw deletes it there.
        public bool SetClient(ScanServerClient client)
        {
            if (_phase != Phase.Idle || _setupInFlight) return false;
            _client = client;
            RetryPendingFinalizes();
            ConfirmWithdrawals(_client);
            Changed?.Invoke();
            return true;
        }

        /// Starts a scan. Pressing Start is the person's yes: frames go to the server until Stop or Withdraw, or until the
        /// app has been away longer than pauseGraceSeconds. While the app is away none are taken.
        public void StartScan()
        {
            if (_profile == null || _phase != Phase.Idle || _setupInFlight) return;
            if (_uploadInFlight || _resaving)
            {
                SetStatus(_resaving ? "your changes are still being sent to the scan; try again in a moment"
                                    : "the last upload is still finishing; try again in a moment");
                return;
            }
            _phase = Phase.Preparing;
            _setupInFlight = true;
            _run++;
            StartCoroutine(Open(_run));
        }

        /// Ends the walk. The last upload gets up to UploadPolicy.DrainSeconds of the app's running time to land, the
        /// Finisher uploads the scan, then the session is finalized.
        public void StopScan()
        {
            if (_phase != Phase.Recording) return;
            _phase = Phase.Finalizing;
            _gate.End();
            _depthStep.End();
            _depth?.SetActive(false);
            if (_arDepth != null)
            {
                if (_arDepth.Active) Debug.Log("[scan] " + _arDepth.Summary);
                _arDepth.SetActive(false);
            }
            if (_pose != null && _pose.UnsetPoses > 0)
            {
                Debug.Log("[scan] the AR camera had no pose yet in " + _pose.UnsetPoses +
                          " frames while its session said it was tracking: no keyframe was taken with one");
            }
            _lastSessionId = _sessionId;
            _lastWasLocal = _local != null;
            Changed?.Invoke();
            StartCoroutine(Finalize(_run, _sessionId));
        }

        /// Withdraws consent: nothing more is sent, the keyframe upload in flight is cancelled, and the session's frames, and
        /// the scans uploaded from it, are deleted on the server (or the recording on the device). A scan upload whose body
        /// is all sent is let finish (ScanServerClient.CancelUploads): the server may have stored the scan, under a name
        /// only the reply carries, and the scan is deleted by that name once it comes back. The session's delete takes the
        /// scans made from the session too, and waits for such an upload to end, so a scan whose reply never came goes as
        /// well (review 2026-12-02, C-01). Each delete is kept until the server confirms it (Withdrawals), and asked again
        /// until then, also after a restart.
        public void WithdrawConsent()
        {
            if (_phase == Phase.Idle && _lastSessionId == null) return;
            _run++;
            string target = _sessionId ?? _lastSessionId;
            bool local = (_local != null && _sessionId != null) || _lastWasLocal;
            string glb = _lastGlbFilename;
            string[] older = _olderGlbs.ToArray();
            _olderGlbs.Clear();
            _lastGlbFilename = null;
            _resaving = false;
            // A withdrawn scan is not finalized, so a finalize of it that failed no longer matters.
            LastFinalizeFailed = false;
            // The session's own server, not the one the settings name now: the server may have changed since Stop.
            ScanServerClient client = _sessionClient ?? _client;
            _sessionId = null;
            _lastSessionId = target;
            _gate?.End();
            _depthStep.End();
            _depth?.SetActive(false);
            _arDepth?.SetActive(false);
            client?.CancelUploads();
            ReleaseFrames();
            _phase = Phase.Withdrawing;
            // A withdrawn session is not finalized, now or at a later launch.
            if (!string.IsNullOrEmpty(target)) Pending.Remove(target);
            // Kept before anything is sent: a delete the network, a timeout, a job still running on the scan or the system
            // ending the app cuts off is asked again (review 2026-12-02, C-01). The uploaded scan goes first, as deleting it
            // also takes the sessions only it names.
            if (!local && !string.IsNullOrEmpty(target) && client != null && client.IsUsable)
            {
                if (!string.IsNullOrEmpty(glb)) KeepDelete(client, WithdrawnKind.Scan, glb, target);
                foreach (string copy in older) KeepDelete(client, WithdrawnKind.Scan, copy, target);
                KeepDelete(client, WithdrawnKind.Session, target, target);
            }
            // Said at once, so the press is answered before the delete is; Delete says how it went.
            SetStatus(string.IsNullOrEmpty(target)
                ? "consent withdrawn: nothing had been sent"
                : local ? "withdrawing consent: deleting the recording on the device…"
                : "withdrawing consent: deleting this scan's frames and model on the server…");
            StartCoroutine(Delete(_run, target, local, glb, client));
        }

        private IEnumerator Open(int run)
        {
            yield return Setup(run);
            _setupInFlight = false;
            Changed?.Invoke();
        }

        /// What the capture says when Start found the camera permission refused.
        public const string CameraRefusedStatus =
            "the camera permission was refused, so there are no camera frames to send: allow the camera for this app in " +
            "the system settings, then start again";

        /// Whether the permission the profile's camera needs is among the refused ones.
        public static bool CameraRefused(CaptureProfile profile, ICollection<string> refused) =>
            profile != null && !string.IsNullOrEmpty(profile.CameraPermission) && refused != null && refused.Contains(profile.CameraPermission);

        private IEnumerator Setup(int run)
        {
            SetStatus("asking for permissions");
            bool cameraBefore = RuntimePermissions.IsGranted(CaptureProfile.HorizonHeadsetCamera);
            List<string> refused = null;
            yield return RuntimePermissions.Request(_profile.Permissions, r => refused = r);
            if (run != _run) yield break;
            if (refused != null && refused.Count > 0)
            {
                Debug.LogWarning("[scan] refused: " + string.Join(", ", refused));
            }
            bool uploads = _profile.UploadsKeyframes || placeholderFrames;
            if (uploads && CameraRefused(_profile, refused))
            {
                // No frames can come, so no session is opened: the person learns why rather than recording a scan that
                // sends nothing.
                _phase = Phase.Idle;
                SetStatus(CameraRefusedStatus);
                yield break;
            }
            // Meta's camera provider checks the headset camera permission once, when it starts, and the rig started it
            // before anyone asked. Granted just now, it gives no frames until it starts again.
            if (!cameraBefore && RuntimePermissions.IsGranted(CaptureProfile.HorizonHeadsetCamera)) RestartCamera();

            bool started = PrepareFrames(refused ?? new List<string>());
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
                BeginRecording(_local.SessionId, null);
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
                if (!string.IsNullOrEmpty(sessionId)) yield return WithdrawLate(client, WithdrawnKind.Session, sessionId, sessionId, "the session opened as consent was withdrawn");
                yield break;
            }
            if (!result.Ok || string.IsNullOrEmpty(sessionId))
            {
                ReleaseFrames();
                _phase = Phase.Idle;
                SetStatus("could not open a session: " + result.Describe());
                yield break;
            }
            BeginRecording(sessionId, client);
            SetStatus("recording: session " + sessionId);
            if (_depthStep.State == DepthStepState.Moving)
            {
                SetStatus("move the device slowly from side to side: depth is measured from the movement, and tags wait for it");
            }
        }

        /// Stops and starts the AR camera manager so its provider checks its permission again. On Quest this takes the
        /// passthrough layer down and up again, a flicker of a frame.
        private void RestartCamera()
        {
            if (_cameraManager == null || !_cameraManager.enabled) return;
            _cameraManager.enabled = false;
            _cameraManager.enabled = true;
            Debug.Log("[scan] restarted the camera after the headset camera permission was granted");
        }

        /// Starts recording session <paramref name="sessionId"/> on <paramref name="client"/>'s server (null for a session
        /// kept on the device).
        private void BeginRecording(string sessionId, ScanServerClient client)
        {
            _sessionId = sessionId;
            _sessionClient = client;
            // Kept until the session is finalized or withdrawn: a later launch finalizes it if this run cannot.
            Remember(sessionId, client, PendingStage.Recording, default);
            _lastSessionId = null;
            _lastGlbFilename = null;
            _lastWasLocal = false;
            LastFinalizeFailed = false;
            _path.Clear();
            _nextPathSample = 0f;
            OriginChanges = 0;
            _originChanged = false;
            _gate.Begin();
            _depth?.SetActive(client != null);
            _arDepth?.SetActive(client != null);
            _depthStep.Begin(Time.realtimeSinceStartup, KeyframesCarryDepth);
            _nextDepthLook = 0f;
            _phase = Phase.Recording;
        }

        /// The step at the start of the scan changed: say so on the screen and in the log.
        private void DepthStepChanged()
        {
            string share = Mathf.RoundToInt((float)_depthStep.Share * 100f) + "%";
            if (_depthStep.State == DepthStepState.Ready)
            {
                Debug.Log("[scan] depth was measured " + _depthStep.ReadyAfter.ToString("0.0", CultureInfo.InvariantCulture) +
                          " s after Start, over " + share + " of the view");
                SetStatus("depth measured: tags are placed from it");
            }
            else if (_depthStep.State == DepthStepState.Slow)
            {
                Debug.Log("[scan] no measured depth " + DepthStartStep.SlowAfterSeconds.ToString("0", CultureInfo.InvariantCulture) +
                          " s after Start (the newest map " + share + " measured)");
                SetStatus("depth is slow here: keep moving slowly; tags may be less exact until it comes");
            }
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
            _lens = null;
            FrameSourceKind kind = placeholderFrames ? FrameSourceKind.Placeholder : _profile.Frames;
            switch (kind)
            {
                case FrameSourceKind.ArCpuImage:
                    _frames = new ArCpuImageFrameSource(_cameraManager, _profile.Pose == PoseSourceKind.ArCamera, jpegQuality, maxLongEdgePx)
                    {
                        Depth = _arDepth,
                    };
                    if (_profile.UsesLensPose)
                    {
                        Camera2Facts left = Camera2Facts.QuestLeftPassthrough(Camera2Facts.ReadAll());
                        if (left != null)
                        {
                            headFromCamera = left.HeadFromCamera(out lensKnown);
                            _lens = Lens(left);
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
                        _lens = Lens(webcam.Facts);
                    }
                    break;
                case FrameSourceKind.Placeholder:
                    _frames = new PlaceholderFrameSource(1280, 720, jpegQuality);
                    break;
                default:
                    _frames = null;
                    break;
            }
            if (_frames is ArCpuImageFrameSource cpuImageFrames) cpuImageFrames.DisplayTurned += OnDisplayTurned;
            if (_frames != null && kind != FrameSourceKind.WebCam) started = _frames.Start();
            _pose = new DevicePose(_cameraTransform, _profile, headFromCamera, lensKnown);
            Debug.Log("[scan] " + _profile.Summary + "; frames: " + (_frames != null ? _frames.Name + (started ? "" : " (did not start: " + _frames.Status + ")") : "none") +
                      "; pose: " + KeyframeRecord.PoseSourceName(_pose.PoseSource));
            return started;
        }

        /// A phone's screen turned: the AR camera's pose turns with the screen, which is no tracking discontinuity, so the
        /// epoch stays (KeyframeGate.DisplayTurned). The frame source sees the turn at its Pump, which Update runs before
        /// the gate's check.
        private void OnDisplayTurned()
        {
            _gate?.DisplayTurned(Time.realtimeSinceStartup);
        }

        private static LensFacts Lens(Camera2Facts facts)
        {
            return new LensFacts
            {
                CameraId = facts.Id,
                Translation = facts.LensPoseTranslation,
                Rotation = facts.LensPoseRotation,
                Reference = facts.LensPoseReference,
                Calibration = facts.IntrinsicCalibration,
                MetaSource = facts.MetaCameraSource,
                MetaPosition = facts.MetaPosition,
            };
        }

        private void Update()
        {
            // Finished frames reach OnFrame from here, whatever the phase: one that lands after Stop is dropped there.
            _frames?.Pump();
            WatchTrackingOrigin();
            KeepScreenAwake(_phase != Phase.Idle && !_pause.IsAway);
            if (_phase != Phase.Recording || _gate == null || _pose == null) return;
            if (_pause.IsAway) return; // no keyframes until the app is back
            float now = Time.realtimeSinceStartup;
            if (_originChanged)
            {
                _originChanged = false;
                OriginChanges++;
                _gate.OriginChanged(now);
                SetStatus("the tracking origin moved (recentred): keyframes from here are epoch " + _gate.Epoch);
            }
            if (_depthStep.Watching && _arDepth != null && now >= _nextDepthLook)
            {
                _nextDepthLook = now + 0.2f;
                if (_depthStep.Observe(now, _arDepth.MeasuredShareNow())) DepthStepChanged();
            }
            if (!_pose.TryGetCameraPose(out PoseF pose, out PoseF head, out bool tracked)) tracked = false;
            if (tracked && now >= _nextPathSample)
            {
                _nextPathSample = now + Mathf.Max(0.05f, pathIntervalSeconds);
                AddPathSample(pose);
            }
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
                AddPathSample(pose);
                return;
            }

            if (_frames == null)
            {
                _gate.FrameUnavailable();
                return;
            }
            string sessionId = _sessionId;
            _pendingEpoch = _gate.Epoch;
            _pendingHead = head;
            _pendingTracking = _pose.TrackingStateName();
            _captureInFlight = true;
            if (!_frames.TryBeginCapture(pose, _pose.PoseSource, (frame, error) => OnFrame(sessionId, frame, error)))
            {
                _captureInFlight = false;
                _gate.FrameUnavailable();
            }
        }

        private void AddPathSample(PoseF pose)
        {
            if (_path.Count >= MaxPathSamples || !PoseMath.IsUsable(pose)) return;
            _path.Add(pose);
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
            AddPathSample(frame.CameraPose);
            KeyframeContext context = FrameContext(frame);
            int epoch = _pendingEpoch;
            _uploadInFlight = true;
            bool withDepth = _depth != null && _depth.HasFrame;
            if (!withDepth && _profile.EnvironmentDepth)
            {
                context.DepthMissing = _depth == null ? "no depth reader: " + EnvironmentDepthCapture.WhyNotCreated : _depth.WhyNoFrame;
            }
            StartCoroutine(withDepth
                ? UploadWithDepth(sessionId, index, frame, epoch, context)
                : Upload(sessionId, index, frame.Jpeg, Meta(index, frame, epoch, context)));
            KeyframeCaptured?.Invoke(frame, index, sessionId);
        }

        private static string Meta(int index, CapturedFrame frame, int epoch, KeyframeContext context)
        {
            return KeyframeRecord.ToJson(index, frame.TimestampMs, frame.CapturedAtMs, epoch,
                                         PoseConvention.ToRightHanded(frame.CameraPose), frame.Intrinsics, context);
        }

        /// Reads the depth map of the moment (a frame or two later than the image, at its own pose, which the record
        /// says), then uploads the keyframe with it. A capture that gives no depth sends the keyframe as before.
        private IEnumerator UploadWithDepth(string sessionId, int index, CapturedFrame frame, int epoch, KeyframeContext context)
        {
            byte[] png = null;
            KeyframeDepthRecord record = null;
            yield return _depth.Capture((p, r) =>
            {
                png = p;
                record = r;
            });
            if (record != null && png != null) context.Depth = record;
            else
            {
                context.DepthMissing = _depth.Problem ?? "the depth capture gave nothing";
                Debug.LogWarning("[scan] keyframe " + index + " goes without depth: " + context.DepthMissing);
            }
            yield return Upload(sessionId, index, frame.Jpeg, Meta(index, frame, epoch, context), context.Depth != null ? png : null);
        }

        /// The keyframe's own facts beside the session's: which camera, its timestamps, the head pose before the lens
        /// offset, the lens, tracking, and the battery and heat.
        private KeyframeContext FrameContext(CapturedFrame frame)
        {
            KeyframeContext context = _context.WithPoseSource(frame.PoseSource);
            context.Camera = frame.Camera;
            context.ImageTimestamp = frame.ImageTimestamp;
            context.FrameTimestampNs = frame.FrameTimestampNs;
            if (_profile.Pose == PoseSourceKind.XrHead && PoseMath.IsUsable(_pendingHead)) context.HeadPose = PoseConvention.ToRightHanded(_pendingHead);
            context.Lens = _lens;
            context.TrackingState = _pendingTracking;
            return DeviceStatus.Apply(context);
        }

        private IEnumerator Upload(string sessionId, int index, byte[] jpeg, string meta, byte[] depthPng = null)
        {
            ApiResult result = default;
            yield return _client.UploadKeyframe(sessionId, index, jpeg, meta, r => result = r, depthPng);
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

            // The active clock stands still while the app is away, so a suspension does not use up the drain.
            double deadline = ActiveNow + UploadPolicy.DrainSeconds;
            while ((_uploadInFlight || _captureInFlight) && run == _run && ActiveNow < deadline) yield return null;
            if (run != _run) yield break; // withdrawn meanwhile: the withdrawal deletes the session

            // The server this session lives on, whatever the settings point at by the time the finisher is done.
            ScanServerClient client = _sessionClient ?? _client;
            if (_uploadInFlight) client.CancelUploads();
            _sessionId = null;
            ReleaseFrames();

            var finish = new ScanFinish();
            if (Finisher != null && client != null && client.IsUsable)
            {
                SetStatus("uploading the scan's model");
                Remember(sessionId, client, PendingStage.Finishing, default);
                bool finished = false;
                IEnumerator work = null;
                try
                {
                    work = Finisher.Finish(sessionId, client, f =>
                    {
                        finish = f;
                        finished = true;
                    });
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
                if (work != null) yield return work;
                if (run != _run)
                {
                    // Withdrawn while the finisher ran: the withdrawal could not name a scan that landed meanwhile.
                    if (finished && !string.IsNullOrEmpty(finish.GlbFilename))
                    {
                        yield return WithdrawLate(client, WithdrawnKind.Scan, finish.GlbFilename, sessionId, "the scan uploaded as consent was withdrawn");
                    }
                    else
                    {
                        // No name came back, yet the server may have stored the scan: its reply was cut off, or the upload
                        // was stopped as its last bytes went. The session's delete, asked again now that the upload has
                        // ended, takes the scans made from the session too.
                        yield return WithdrawLate(client, WithdrawnKind.Session, sessionId, sessionId, UnnamedUploadWhat);
                    }
                    yield break;
                }
                if (!finished) finish = new ScanFinish { Status = "the scan's model was not uploaded" };
                _lastGlbFilename = finish.GlbFilename;
            }

            // Cut off from here on, the next launch sends this finalize again; one that lands forgets it (the client does).
            Remember(sessionId, client, PendingStage.Finalizing, finish);
            ApiResult result = default;
            yield return client.FinalizeSession(sessionId, ScanServer.FinalizeJson(finish.GlbFilename, finish.DetectionCount, finish.PoseCount),
                                                r => result = r);
            if (run != _run) yield break;
            bool tryAgain = Settle(sessionId, result, out _);

            _phase = Phase.Idle;
            LastFinalizeFailed = !result.Ok;
            string sent = "finalized: session " + sessionId + ", " + _gate.Sent + " keyframes sent";
            if (!string.IsNullOrEmpty(finish.Status)) sent += "; " + finish.Status;
            SetStatus(result.Ok ? sent : "finalize failed: " + result.Describe() + (string.IsNullOrEmpty(finish.Status) ? "" : "; " + finish.Status) +
                                         (tryAgain ? "; the app tries again when it next starts" : ""));
        }

        /// Sends the last scan again with the changes made since Stop (TagBook.Resavable): the Finisher builds and uploads
        /// it anew, the session is finalized naming the new copy, and only then is the earlier copy deleted. So the server
        /// holds one copy, and a step that fails leaves the scan as it was. An earlier copy that cannot be deleted is
        /// remembered, and a withdrawal deletes it too.
        public void ResaveScan()
        {
            if (!CanResave) return;
            _resaving = true;
            SetStatus("sending your changes: building the scan again");
            StartCoroutine(Resave(_run, _lastSessionId, _sessionClient ?? _client));
        }

        private IEnumerator Resave(int run, string sessionId, ScanServerClient client)
        {
            string previous = _lastGlbFilename;
            var finish = new ScanFinish();
            bool finished = false;
            IEnumerator work = null;
            try
            {
                work = Finisher.Finish(sessionId, client, f =>
                {
                    finish = f;
                    finished = true;
                });
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            if (work != null) yield return work;
            bool hasNew = finished && !string.IsNullOrEmpty(finish.GlbFilename);
            if (run != _run)
            {
                // Withdrawn meanwhile: the withdrawal could not name a copy that landed after it, and one that came back with
                // no name may be on the server all the same (Finalize says why).
                _resaving = false;
                if (hasNew) yield return WithdrawLate(client, WithdrawnKind.Scan, finish.GlbFilename, sessionId, "the scan uploaded as consent was withdrawn");
                else yield return WithdrawLate(client, WithdrawnKind.Session, sessionId, sessionId, UnnamedUploadWhat);
                yield break;
            }
            if (!hasNew)
            {
                _resaving = false;
                SetStatus("your changes are kept on this device, but the scan was not sent again" +
                          (string.IsNullOrEmpty(finish.Status) ? "" : ": " + finish.Status));
                yield break;
            }

            ApiResult result = default;
            yield return client.FinalizeSession(sessionId, ScanServer.FinalizeJson(finish.GlbFilename, finish.DetectionCount, finish.PoseCount),
                                                r => result = r);
            if (run != _run)
            {
                _resaving = false;
                yield return WithdrawLate(client, WithdrawnKind.Scan, finish.GlbFilename, sessionId, "the scan uploaded as consent was withdrawn");
                yield break;
            }
            if (!result.Ok)
            {
                // The new copy names no session yet, so it goes, and the earlier copy stays as it was.
                yield return DeleteLateScan(client, finish.GlbFilename, "a changed copy the session could not name");
                _resaving = false;
                SetStatus("your changes are kept on this device, but the session could not be updated: " + result.Describe());
                yield break;
            }

            _lastGlbFilename = finish.GlbFilename;
            LastFinalizeFailed = false;
            string status = "your changes are saved in the scan";
            if (!string.IsNullOrEmpty(previous) && previous != finish.GlbFilename)
            {
                // Listed before it is deleted, so a withdrawal that comes meanwhile deletes it too.
                _olderGlbs.Add(previous);
                ApiResult removed = default;
                yield return client.DeleteScan(previous, r => removed = r);
                if (removed.Ok || removed.Status == 404) _olderGlbs.Remove(previous);
                else status += "; the earlier copy is still on the server (" + removed.Describe() + ")";
            }
            _resaving = false;
            if (run == _run) SetStatus(status);
        }

        /// Deletes a copy a resave uploaded and then could not finalize the session to name: nothing names it, and the
        /// earlier copy stays the scan. Asked once; a withdrawal's deletes go through Withdrawals instead.
        private IEnumerator DeleteLateScan(ScanServerClient client, string glbFilename, string uploadedAs)
        {
            ApiResult result = default;
            yield return client.DeleteScan(glbFilename, r => result = r);
            if (result.Ok || result.Status == 404) Debug.Log("[scan] the scan uploaded as " + uploadedAs + " is deleted on the server");
            else SetStatus("the scan uploaded as " + uploadedAs + " was not deleted: " + result.Describe());
        }

        /// Deletes the withdrawn session's frames, and the scans made from it, on <paramref name="client"/>: the server the
        /// session ran on. WithdrawConsent kept each delete (Withdrawals); this asks for each once and says how it went, and
        /// ConfirmWithdrawals asks again for what the server did not confirm. Only a delete the server confirmed (200 or
        /// 404) is said to be done.
        private IEnumerator Delete(int run, string sessionId, bool local, string glbFilename, ScanServerClient client)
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
                else if (client != null && client.IsUsable)
                {
                    // A scan upload whose body is all sent was let finish (CancelUploads). The deletes wait for it to end,
                    // so the session's, which takes the scans made from the session too, finds the scan the server stored,
                    // whether or not the reply comes back. Kept meanwhile, they are sent at the next launch if the app ends.
                    while (client.ScanUploadLanding) yield return null;
                    var round = new DeleteRound();
                    yield return SendDeletes(client, Withdrawals.On(client.Address).FindAll(d => d.SessionId == sessionId), round);
                    bool waits = Withdrawals.HasSession(sessionId, client.Address);
                    if (round.Refused.Count > 0)
                    {
                        SetStatus(Refusal(round) + (waits ? "; the app asks again for the rest" : ""));
                    }
                    else if (waits)
                    {
                        SetStatus("consent withdrawn: nothing more is sent, but the server has not confirmed the delete yet, so the app asks " +
                                  "again until it does, also after a restart. Last answer: " + NotYet(round.Last));
                    }
                    else
                    {
                        SetStatus(string.IsNullOrEmpty(glbFilename) && round.ScansConfirmed == 0
                            ? "consent withdrawn: the session's frames are deleted on the server"
                            : "consent withdrawn: the session's frames and the scan's model are deleted on the server");
                    }
                    ConfirmWithdrawals(client, true);
                }
                else if (client != null)
                {
                    SetStatus("the delete could not be sent: " + client.Problem);
                }
            }
            if (run != _run) yield break;

            _lastSessionId = null;
            _lastWasLocal = false;
            _sessionClient = null;
            _phase = Phase.Idle;
            Changed?.Invoke();
        }

        /// What WithdrawLate says of a session's delete asked again after a withdrawn scan's upload ended with no name.
        private const string UnnamedUploadWhat = "any model stored from the withdrawn session";

        /// Deletes what a withdrawal could not name when it ran (a scan a finisher uploaded meanwhile, a session that opened
        /// meanwhile, the session again when a scan's upload ended with no name) as it deletes its own: kept until the
        /// server confirms it, and asked again until then.
        private IEnumerator WithdrawLate(ScanServerClient client, WithdrawnKind kind, string name, string sessionId, string what)
        {
            if (client == null || !client.IsUsable)
            {
                SetStatus(what + " could not be deleted: " + (client != null ? client.Problem : "no server"));
                yield break;
            }
            KeepDelete(client, kind, name, sessionId);
            var round = new DeleteRound();
            yield return SendDeletes(client, Withdrawals.On(client.Address).FindAll(d => d.Kind == kind && d.Name == name), round);
            if (round.Confirmed > 0) Debug.Log("[scan] " + what + " is deleted on the server");
            else if (round.Refused.Count > 0) SetStatus(Refusal(round));
            else SetStatus("the server has not confirmed yet that " + what + " is gone, so the app asks again until it does, also after " +
                           "a restart. Last answer: " + NotYet(round.Last));
            ConfirmWithdrawals(client, true);
        }

        /// Keeps a withdrawal's delete of <paramref name="name"/> on <paramref name="client"/>'s server until the server
        /// confirms it.
        private static void KeepDelete(ScanServerClient client, WithdrawnKind kind, string name, string sessionId)
        {
            var delete = new PendingDelete { Kind = kind, Name = name, Server = client.Address, SessionId = sessionId, SavedAtUtc = DateTime.UtcNow };
            foreach (PendingDelete dropped in Withdrawals.Put(delete))
            {
                Debug.LogWarning("[scan] more withdrawals wait than the app keeps (" + PendingWithdrawalStore.MaxDeletes + "), so it no longer asks " +
                                 dropped.Server + " to delete " + dropped.Name);
            }
        }

        /// What a round of a withdrawal's deletes came to (SendDeletes).
        private sealed class DeleteRound
        {
            /// Uploaded scans the server confirmed deleted (200 or 404).
            public int ScansConfirmed;
            /// Sessions whose frames the server confirmed deleted.
            public int SessionsConfirmed;
            /// The last answer that did not confirm a delete.
            public ApiResult Last;
            /// The deletes the server refused, as the status names them. They are not asked again.
            public readonly List<string> Refused = new List<string>();

            public int Confirmed => ScansConfirmed + SessionsConfirmed;
        }

        /// Asks <paramref name="client"/>'s server once for each of <paramref name="deletes"/>, in their order, and keeps what
        /// each answer means (Withdrawals). One that gets no answer ends the round: the server is not reached, and each of
        /// the rest would wait out its timeout for nothing.
        private IEnumerator SendDeletes(ScanServerClient client, List<PendingDelete> deletes, DeleteRound round)
        {
            foreach (PendingDelete delete in deletes)
            {
                ApiResult result = default;
                if (delete.Kind == WithdrawnKind.Scan) yield return client.DeleteScan(delete.Name, r => result = r);
                // With the scans made from the session: one stored after its upload's reply was lost has no name to ask for.
                else yield return client.DeleteSession(delete.Name, r => result = r, withScans: true);
                DeleteVerdict verdict = PendingWithdrawalStore.Verdict(result.Ok, result.Status);
                Withdrawals.Settle(delete, verdict, result.Status);
                if (verdict == DeleteVerdict.Done)
                {
                    if (delete.Kind == WithdrawnKind.Scan) round.ScansConfirmed++;
                    else round.SessionsConfirmed++;
                }
                else if (verdict == DeleteVerdict.Refused)
                {
                    string refused = (delete.Kind == WithdrawnKind.Scan ? "the scan " : "the frames of session ") + delete.Name + " (" + result.Describe() + ")";
                    round.Refused.Add(refused);
                    Debug.LogWarning("[scan] the server refused the delete of " + refused + "; it is not asked again");
                }
                else
                {
                    round.Last = result;
                }
                Changed?.Invoke();
                if (result.Status <= 0) yield break;
            }
        }

        /// Asks <paramref name="client"/>'s server again, with a growing wait (PendingWithdrawalStore.RetrySeconds), for the
        /// deletes withdrawals left unconfirmed there, until it has confirmed them all: 202 until the jobs using the scan
        /// have ended, then 404. Configure and SetClient ask at once (a launch, a server set in Settings); a withdrawal that
        /// has just asked starts it with the wait. A delete that waits for a sign-in is asked only at once: asked again and
        /// again, its 401 could open the sign-in page every minute, over a scan. One loop runs per server.
        private void ConfirmWithdrawals(ScanServerClient client, bool askedJustNow = false)
        {
            if (client == null || !client.IsUsable || !isActiveAndEnabled) return;
            string server = client.Address;
            if (_confirming.ContainsKey(server) || Withdrawals.On(server).Count == 0) return;
            _confirming[server] = client;
            StartCoroutine(Confirm(client, server, askedJustNow));
        }

        private IEnumerator Confirm(ScanServerClient client, string server, bool askedJustNow)
        {
            var confirmed = new DeleteRound();
            for (int round = askedJustNow ? 1 : 0; ; round++)
            {
                if (round > 0)
                {
                    if (Due(server, round).Count == 0) break;
                    yield return new WaitForSecondsRealtime(PendingWithdrawalStore.RetrySeconds(round - 1));
                }
                List<PendingDelete> due = Due(server, round);
                if (due.Count == 0) break;
                yield return SendDeletes(client, due, confirmed);
            }
            _confirming.Remove(server);
            if (Withdrawals.On(server).Count > 0)
            {
                Debug.Log("[scan] a withdrawal's deletes on " + server + " wait for a sign-in: the app asks again when it next starts, " +
                          "or when it is pointed at that server again");
            }
            else if (confirmed.Confirmed > 0 && confirmed.Refused.Count == 0)
            {
                string what = confirmed.ScansConfirmed == 0 ? "frames are" : confirmed.SessionsConfirmed == 0 ? "model is" : "frames and model are";
                ReportRetry("consent withdrawn: the server confirms now that the withdrawn scan's " + what + " deleted");
            }
            if (confirmed.Refused.Count > 0) ReportRetry(Refusal(confirmed));
            Changed?.Invoke();
        }

        /// The deletes on <paramref name="server"/> to ask for in round <paramref name="round"/>: every one in the first, then
        /// those that do not wait for a sign-in.
        private static List<PendingDelete> Due(string server, int round)
        {
            List<PendingDelete> due = Withdrawals.On(server);
            if (round > 0) due.RemoveAll(PendingWithdrawalStore.WaitsForSignIn);
            return due;
        }

        /// Why the server has not confirmed a delete, from its last answer.
        private static string NotYet(ApiResult result) =>
            result.Status == 202 ? "HTTP 202: it deletes them once the jobs using them have ended" : result.Describe();

        /// The status line for deletes the server refused: they are not asked again, and nothing says they are gone.
        private static string Refusal(DeleteRound round) =>
            "the server refused the delete of " + string.Join(" and ", round.Refused) + ", so the withdrawal is not confirmed";

        /// Recentring moves the tracking origin, and with it the frame the poses are in: the input subsystems say so.
        /// They are looked up now and then (they exist once XR has started), and the event only sets a flag that Update reads.
        private void WatchTrackingOrigin()
        {
            if (Time.realtimeSinceStartup < _nextInputScan) return;
            _nextInputScan = Time.realtimeSinceStartup + 2f;
            var found = new List<XRInputSubsystem>();
            SubsystemManager.GetSubsystems(found);
            foreach (XRInputSubsystem input in found)
            {
                if (_inputs.Contains(input)) continue;
                input.trackingOriginUpdated += OnTrackingOriginUpdated;
                _inputs.Add(input);
            }
        }

        private void OnTrackingOriginUpdated(XRInputSubsystem input)
        {
            _originChanged = true;
        }

        /// Leaving the app pauses the walk: back within pauseGraceSeconds, the same session goes on; away longer, the walk
        /// ends as Stop ends it (PausePolicy). iOS and Android stop the player loop while the app is away, so that end
        /// comes when the app is back, and a run the system ends meanwhile leaves its session to the next launch
        /// (RetryPendingFinalizes). While away the screen may sleep, and on iOS a request in flight gets background time
        /// to land (BackgroundTask).
        private void OnApplicationPause(bool paused)
        {
            if (paused)
            {
                if (!_pause.IsAway) _sessionAtPause = _phase == Phase.Recording ? _sessionId : null;
                _pause.Leave(DateTime.UtcNow, Time.realtimeSinceStartupAsDouble);
                KeepScreenAwake(false);
                if (RequestInFlight) BackgroundTask.Begin("Companion Scan upload");
                return;
            }
            if (!_pause.IsAway) return; // Unity's call as the component starts
            double away = _pause.Return(DateTime.UtcNow, Time.realtimeSinceStartupAsDouble);
            BackgroundTask.End();
            // Only the walk that was recording when the app left ends for the time away. One that began meanwhile, where the
            // player loop runs while paused (the Editor), lost none.
            if (_phase != Phase.Recording || _sessionId != _sessionAtPause) return;
            if (PausePolicy.EndsWalk(away, pauseGraceSeconds))
            {
                SetStatus("the app was away for " + Mathf.RoundToInt((float)away) + " s, longer than a scan waits (" +
                          Mathf.RoundToInt(pauseGraceSeconds) + " s), so the scan ends with the frames it sent");
                StopScan();
            }
            else if (away >= 1.0)
            {
                SetStatus("back after " + Mathf.RoundToInt((float)away) + " s: the scan goes on (session " + _sessionId + ")");
            }
        }

        /// Tests only: the app pausing and coming back, as Unity reports it.
        internal void PauseForTests(bool paused) => OnApplicationPause(paused);

        /// Tests only: a frame is being taken or a keyframe uploaded.
        internal bool KeyframeInFlightForTests => _captureInFlight || _uploadInFlight;

        /// True while a request is on its way to the server: a session opening, a keyframe, the scan's model, a finalize
        /// or a delete, and any other request the capture's clients have sent, whichever code sent it (they count them).
        private bool RequestInFlight =>
            _phase == Phase.Opening || _phase == Phase.Finalizing || _phase == Phase.Withdrawing || _uploadInFlight || _retrying ||
            Sending(_client) || Sending(_sessionClient) || ConfirmingNow;

        private static bool Sending(ScanServerClient client) => client != null && client.RequestsInFlight > 0;

        /// True while a withdrawal's delete asked again (ConfirmWithdrawals) is in flight, on whichever server.
        private bool ConfirmingNow
        {
            get
            {
                foreach (ScanServerClient client in _confirming.Values)
                {
                    if (Sending(client)) return true;
                }
                return false;
            }
        }

        /// The player's clock less the time the app was away.
        private double ActiveNow => _pause.ActiveSeconds(Time.realtimeSinceStartupAsDouble);

        /// Tests only: gets what would be written to Screen.sleepTimeout, in its place.
        internal static Action<int> SleepTimeoutForTests;

        /// Keeps the screen on (Screen.sleepTimeout NeverSleep) or leaves it to the system's setting, Auto-Lock on an
        /// iPhone. A scan is hands-off for long stretches, and a phone that locks itself pauses the app. Written only when
        /// it changes.
        private void KeepScreenAwake(bool awake)
        {
            if (awake == _keepingAwake) return;
            _keepingAwake = awake;
            int timeout = awake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
            if (SleepTimeoutForTests != null) SleepTimeoutForTests(timeout);
            else Screen.sleepTimeout = timeout;
        }

        /// The settings key (PlayerPrefs on a device) that holds the sessions not yet finalized.
        internal const string PendingFinalizeKey = "Companion.Capture.PendingFinalize";

        /// The sessions this app opened and has not finalized, in the settings store as it is at each call: PlayerPrefs on
        /// a device, memory in tests.
        internal static readonly PendingFinalizeStore Pending = new PendingFinalizeStore(
            () => ConfigOverrides.Store.GetString(PendingFinalizeKey),
            text =>
            {
                ISettingsStore store = ConfigOverrides.Store;
                if (string.IsNullOrEmpty(text)) store.DeleteKey(PendingFinalizeKey);
                else store.SetString(PendingFinalizeKey, text);
                store.Save();
            });

        /// The settings key (PlayerPrefs on a device) that holds the deletes withdrawals asked for and the servers have not
        /// confirmed.
        internal const string PendingWithdrawalKey = "Companion.Capture.PendingWithdrawal";

        /// The deletes withdrawals asked for that the servers have not confirmed, in the settings store as it is at each
        /// call: PlayerPrefs on a device, memory in tests.
        internal static readonly PendingWithdrawalStore Withdrawals = new PendingWithdrawalStore(
            () => ConfigOverrides.Store.GetString(PendingWithdrawalKey),
            text =>
            {
                ISettingsStore store = ConfigOverrides.Store;
                if (string.IsNullOrEmpty(text)) store.DeleteKey(PendingWithdrawalKey);
                else store.SetString(PendingWithdrawalKey, text);
                store.Save();
            });

        /// Keeps what is left to do for <paramref name="sessionId"/> on <paramref name="client"/>'s server, so a later
        /// launch finalizes it if this run cannot (suspended, ended by the system, offline).
        private static void Remember(string sessionId, ScanServerClient client, PendingStage stage, ScanFinish finish)
        {
            if (string.IsNullOrEmpty(sessionId) || client == null || !client.IsUsable) return;
            Pending.Put(new PendingFinalize
            {
                SessionId = sessionId,
                Server = client.Address,
                Stage = stage,
                GlbFilename = finish.GlbFilename,
                DetectionCount = finish.DetectionCount,
                PoseCount = finish.PoseCount,
                SavedAtUtc = DateTime.UtcNow,
            });
        }

        /// Settles the pending record of a finalize that was answered. True when it is kept, to be sent again at the next
        /// launch.
        private static bool Settle(string sessionId, ApiResult result, out PendingVerdict verdict)
        {
            verdict = PendingFinalizeStore.Verdict(result.Ok, result.Status);
            return Pending.Settle(sessionId, verdict);
        }

        /// Finalizes now what earlier runs left waiting on the server the capture points at, as at a launch: the Scan app
        /// calls it when the person has signed in, since a finalize refused for a sign-in (401, 403) waits without using up
        /// a try. This run's own scans are left to Stop, as at every retry.
        public void RetryPendingNow() => RetryPendingFinalizes();

        /// Finalizes, on the server the capture points at now, the sessions an earlier run left unfinalized: it was
        /// suspended or ended before its finalize landed. Configure (each launch), SetClient (another server) and
        /// RetryPendingNow (a sign-in) start it; a session on another server waits until the capture points there. Asked
        /// while a retry runs, it runs once more when that one ends, so a token or server that came meanwhile is used.
        private void RetryPendingFinalizes()
        {
            if (_retrying)
            {
                _retryAgain = true;
                return;
            }
            if (_client == null || !_client.IsUsable || !isActiveAndEnabled || Pending.All().Count == 0) return;
            _retrying = true;
            StartCoroutine(RetryPending(_client));
        }

        private IEnumerator RetryPending(ScanServerClient client)
        {
            foreach (PendingFinalize dropped in Pending.Prune(DateTime.UtcNow))
            {
                Debug.LogWarning("[scan] gave up finalizing session " + dropped.SessionId + " on " + dropped.Server + ": " +
                                 (dropped.Attempts >= PendingFinalizeStore.MaxAttempts
                                     ? "the server failed " + dropped.Attempts + " tries"
                                     : "it waited " + PendingFinalizeStore.MaxAgeDays + " days for that server to take it"));
            }
            foreach (PendingFinalize scan in Pending.All())
            {
                // This run's own sessions are finalized by Stop.
                if (scan.Server != client.Address || scan.SessionId == _sessionId || scan.SessionId == _lastSessionId) continue;
                // A withdrawn session is never finalized, whatever record was left of it; one finalized or withdrawn since the
                // list was read is not sent either.
                if (Withdrawals.HasSession(scan.SessionId, scan.Server)) Pending.Remove(scan.SessionId, scan.Server);
                if (Pending.Find(scan.SessionId) == null) continue;
                ApiResult result = default;
                yield return client.FinalizeSession(scan.SessionId, scan.FinalizeJson, r => result = r);
                if (result.Ok)
                {
                    // The client has forgotten the session already: a finalize that lands leaves nothing pending.
                    ReportRetry("a scan the app could not finalize last time is finalized now: session " + scan.SessionId +
                                (scan.Stage == PendingStage.Finishing ? " (its model's upload was cut off, so it names none)" : ""));
                    continue;
                }
                if (Pending.Find(scan.SessionId) == null) continue; // forgotten meanwhile
                bool kept = Settle(scan.SessionId, result, out PendingVerdict verdict);
                if (verdict == PendingVerdict.Gone)
                {
                    Debug.Log("[scan] session " + scan.SessionId + " is no longer on the server: nothing to finalize");
                }
                else
                {
                    ReportRetry("a scan from last time (session " + scan.SessionId + ") is not finalized: " + result.Describe() +
                                (kept ? "; the app tries again at its next launch or sign-in" : "; given up"));
                }
            }
            _retrying = false;
            // Asked for meanwhile: another server (SetClient), or a sign-in whose token the requests above did not carry.
            bool again = _retryAgain;
            _retryAgain = false;
            if (again) RetryPendingFinalizes();
        }

        /// What a retry at launch did: on the status line while the capture is idle, else in the log only. A failed finalize
        /// of this run's last scan keeps the line: the app shows it with that scan.
        private void ReportRetry(string text)
        {
            if (_phase == Phase.Idle && !LastFinalizeFailed) SetStatus(text);
            else Debug.Log("[scan] " + text);
        }

        private void OnDisable()
        {
            KeepScreenAwake(false);
            BackgroundTask.End();
            _retrying = false;
            _retryAgain = false;
            ReleaseFrames();
            _local?.Dispose();
            _depth?.SetActive(false);
            _arDepth?.SetActive(false);
            _confirming.Clear();
        }

        private void OnDestroy()
        {
            _depth?.Dispose();
            _depth = null;
            _arDepth?.Dispose();
            _arDepth = null;
            foreach (XRInputSubsystem input in _inputs)
            {
                if (input != null) input.trackingOriginUpdated -= OnTrackingOriginUpdated;
            }
            _inputs.Clear();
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
