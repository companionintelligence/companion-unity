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
    /// A keyframe whose upload fails is kept on the device (KeyframeQueue) and sent again: between later keyframes, before
    /// the finalize, and at a later launch. A session is finalized only once its keyframes are all on the server, as the
    /// server counts them then. A withdrawal deletes the withdrawn scan's keyframes kept on the device, and none of them is
    /// sent after it.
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
        /// (profile.ArDepthImage) and kept with the picture, to place what the detector finds in it; null where there is
        /// none. An iPhone's goes up with its keyframe too (profile.SendsArDepth).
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
        /// The permission Start's request waits on (AwaitingPermission).
        private string _awaiting;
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
        /// True while sessions an earlier run left unfinalized are being finalized (RetryPendingFinalizes), and the client
        /// that finalizes them.
        private bool _retrying;
        private ScanServerClient _retryingOn;
        /// A retry was asked for while one ran (another server, or a sign-in): it runs once more when that one ends.
        private bool _retryAgain;

        /// The servers a loop asks again for the deletes withdrawals left unconfirmed there (ConfirmWithdrawals), each with
        /// the client it asks through.
        private readonly Dictionary<string, ScanServerClient> _confirming = new Dictionary<string, ScanServerClient>();
        /// The servers whose loop asks again, at once, for the deletes that wait for a sign-in too: the person signed in
        /// while it ran (RetryPendingNow).
        private readonly HashSet<string> _signedInOn = new HashSet<string>();
        /// Keyframes whose upload failed, kept on the device until the server takes them; made when first needed.
        private KeyframeQueue _queue;
        /// The keyframes waiting on the device across scans, as last counted (WaitingKeyframes).
        private int _waitingOnDevice;
        /// True while the last scan's waiting keyframes are being sent after Stop, and the scan then finalized.
        private bool _sendingWaiting;
        /// When an idle capture next tries the keyframes waiting on the device, on the active clock (ActiveNow).
        private double _nextWaitingTry;
        /// The server the try in progress last landed a keyframe kept on the device on, the scan it was of, and when
        /// (ActiveNow); null when none has landed since the try began, or one failed since. Start waits for a try only while
        /// it lands them (KeyframesLandingOn).
        private string _landedOn;
        private string _landedSession;
        private double _landedAt;
        /// The server that last refused a keyframe for want of a sign-in (401, 403), and the token it carried
        /// (ScanServerClient.TokenStamp): the idle tries there wait until the token or the server changes, a keyframe lands
        /// there, or the app is back in the foreground, and a scan recording there keeps its keyframes on the device
        /// meanwhile (HeldForSignIn). Each 401 opens the app's sign-in page (ScanServerClient.Unauthorized), and a try every
        /// WaitingRetrySeconds opened it again each time. Null: none refused.
        private string _refusedBy;
        private int _refusedStamp;
        /// While a scan's keyframes are held for a sign-in, when the frame loop next reads the token to see whether it changed
        /// (LookForSignIn), on the realtime clock: on an iPhone the token is read from the Keychain, so not every frame.
        private float _nextSignInLook;

        /// Seconds between two looks at the token while a scan's keyframes are held for a sign-in (HeldForSignIn).
        public const float SignInLookSeconds = 0.5f;

        /// Called with each keyframe as it is taken, before it is uploaded: the frame, its index, and the session id.
        public event Action<CapturedFrame, int, string> KeyframeCaptured;

        /// Called when the phase or the status line changes.
        public event Action Changed;

        /// Builds and uploads the scan before finalize (the perception package's DetectionPinner). Null: finalize sends `{}`.
        public IScanFinisher Finisher { get; set; }

        /// Permissions Start asks for after the profile's own, such as ones nobody answered before (the Scan app's room
        /// layout, asked for at launch), unless the camera's stopped it. The scan starts whatever they come to. Null, or
        /// null from it: none.
        public Func<IEnumerable<string>> AlsoAsk { get; set; }

        /// What Start's requests came to, for the profile's permissions and AlsoAsk's, before a session opens.
        public event Action<PermissionOutcome> PermissionsAnswered;

        public Phase CurrentPhase => _phase;
        /// The permission whose system prompt Start is waiting for (the camera's, or one of AlsoAsk's), the phase then
        /// Preparing; null otherwise.
        public string AwaitingPermission => _awaitingForTests ?? (_phase == Phase.Preparing ? _awaiting : null);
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
                // Not while the scan's keyframes wait on the device: the session is finalized once they are sent, and
                // a resave's finalize before that would leave the server counting fewer. Nor while an earlier scan's
                // go up (RetryPendingFinalizes): one upload at a time on a server.
                return HasScanToResave && !_resaving && !_uploadInFlight && !_sendingWaiting && !_retrying &&
                       (_gate == null || _gate.Waiting == 0) && client != null && client.IsUsable;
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

        /// Keyframes kept on this device because their upload failed, across scans: they go up when the server answers
        /// again. A scan with keyframes waiting is finalized once they are on the server.
        public int WaitingKeyframes => _waitingOnDevice;

        /// <summary>
        /// True while a scan records and its keyframes are kept on the device for a sign-in: its server refused one for want
        /// of a sign-in (401, 403), and the token the app would send is still the one refused. Each new keyframe is kept
        /// without a try and with no pause, and none kept is sent, so the server is not asked again with the token it refused
        /// (each 401 asked the app for the sign-in again) and the walk is not lost meanwhile: a 401 while recording paused
        /// capture for <see cref="UploadPolicy.FailurePauseSeconds"/> at each keyframe (review of the iOS clients, 2026-12-02,
        /// U-11). It ends when the token changes (a sign-in, or another token in Settings; looked at every
        /// <see cref="SignInLookSeconds"/>) or the app is back in the foreground, and the kept keyframes then go up between
        /// later ones; at Stop they go up before the finalize, or wait for the sign-in with it.
        /// </summary>
        public bool HeldForSignIn => _phase == Phase.Recording && Holds(_sessionClient ?? _client);

        /// Seconds from the end of one try to the start of the next, while the capture is idle, to send the keyframes
        /// waiting on the device. The app coming back to the foreground tries at once.
        public const float WaitingRetrySeconds = 30f;

        /// Tests only: the seconds between two idle tries, in place of WaitingRetrySeconds.
        internal static float? WaitingRetrySecondsForTests;

        private static float RetryInterval => WaitingRetrySecondsForTests ?? WaitingRetrySeconds;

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
            _gate = new KeyframeGate(new KeyframeSchedule(minIntervalSeconds, float.PositiveInfinity, minMoveMetres, minTurnDegrees),
                                     ScanServer.MaxKeyframesPerSession, FailurePauseSecondsForTests ?? UploadPolicy.FailurePauseSeconds);
            _depth?.Dispose();
            _depth = profile.EnvironmentDepth && cameraTransform != null
                ? EnvironmentDepthCapture.Create(cameraTransform.GetComponent<Camera>())
                : null;
            _arDepth?.Dispose();
            _arDepth = profile.ArDepthImage && cameraTransform != null
                ? ArDepthReader.Create(cameraTransform.GetComponent<Camera>(), profile.ArDepthSource)
                : null;
            _waitingOnDevice = Queue.Count();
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
            if (_sendingWaiting || _retrying)
            {
                // Keyframes kept on the device are going up (TryWaitingWhileIdle, RetryPendingFinalizes). While they land
                // on the server this scan would use, Start waits for them: the two scans' uploads would share it, and the
                // earlier scan is finalized once they are on it. A try that lands none (a server that does not answer
                // holds each keyframe for about a minute) or that sends to another server does not hold Start back: it is
                // stopped, and what it has not sent waits on the device for a later try.
                int left = KeyframesLandingOn(_client);
                if (left > 0)
                {
                    SetStatus("an earlier scan is still being sent to the server (" + left + (left == 1 ? " keyframe" : " keyframes") +
                              " to go); start once it is there");
                    return;
                }
                StopTries();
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
        /// until then, also after a restart. The scan's keyframes kept on the device (KeyframeQueue) are deleted at once,
        /// and none of them is sent after it.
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
            // Kept before anything is sent: a delete the network, a timeout, a job still running on the scan or the system
            // ending the app cuts off is asked again (review 2026-12-02, C-01). The uploaded scan goes first, as deleting it
            // also takes the sessions only it names. Kept before the rest below too: whatever of the scan a cut-off leaves
            // on the device, a kept withdrawal says it is never finalized nor sent (RetryPending, SendQueued).
            if (!local && !string.IsNullOrEmpty(target) && client != null && client.IsUsable)
            {
                if (!string.IsNullOrEmpty(glb)) KeepDelete(client, WithdrawnKind.Scan, glb, target);
                foreach (string copy in older) KeepDelete(client, WithdrawnKind.Scan, copy, target);
                KeepDelete(client, WithdrawnKind.Session, target, target);
            }
            // A withdrawn session is not finalized, now or at a later launch, and its keyframes kept on the device are
            // never sent: they are deleted now.
            if (!string.IsNullOrEmpty(target)) Pending.Remove(target);
            if (!string.IsNullOrEmpty(target) && !local && client != null)
            {
                int kept = Queue.RemoveSession(client.Address, target);
                if (kept > 0) Debug.Log("[scan] the " + kept + " keyframes of the withdrawn scan kept on this device are deleted");
                while (_gate != null && _gate.Waiting > 0) _gate.WaitingLost();
                _waitingOnDevice = Queue.Count();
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

        /// What the capture says while Start waits for the camera's prompt (CameraWaitingStatusFor adds where it may be).
        public const string CameraWaitingStatus = "waiting for the camera permission: allow the camera in the system's prompt";

        /// What the capture says when nobody answered the camera's prompt (CameraUnansweredStatusFor adds where it may be):
        /// not a refusal, so the next Start asks again.
        public const string CameraUnansweredStatus =
            "the camera permission was not answered (the prompt timed out or the system closed it), so the scan did not " +
            "start: press Start scan to be asked again";

        public static string CameraWaitingStatusFor(CaptureProfile profile) => WithPromptPlace(CameraWaitingStatus, profile);

        public static string CameraUnansweredStatusFor(CaptureProfile profile) => WithPromptPlace(CameraUnansweredStatus, profile);

        /// What the capture says while Start waits for a prompt of AlsoAsk's (with where it may be, as above).
        public const string PermissionWaitingStatus = "waiting for a permission: answer the system's prompt";

        /// <paramref name="text"/>, and on a device whose prompts may be out of sight, where they may be.
        public static string WithPromptPlace(string text, CaptureProfile profile) =>
            profile == null || string.IsNullOrEmpty(profile.PromptElsewhere) ? text : text + "; " + profile.PromptElsewhere;

        /// Whether the permission the profile's camera needs is among <paramref name="missing"/>.
        public static bool CameraAmong(CaptureProfile profile, ICollection<string> missing) =>
            profile != null && !string.IsNullOrEmpty(profile.CameraPermission) && missing != null && missing.Contains(profile.CameraPermission);

        private IEnumerator Setup(int run)
        {
            SetStatus("asking for permissions");
            bool cameraBefore = RuntimePermissions.IsGranted(CaptureProfile.HorizonHeadsetCamera);
            PermissionOutcome asked = null;
            yield return RuntimePermissions.Request(_profile.Permissions, o => asked = o, permission => AwaitPrompt(run, permission));
            bool uploads = _profile.UploadsKeyframes || placeholderFrames;
            bool noCamera = uploads && CameraAmong(_profile, asked.NotGranted);
            // The others only for a scan that goes on: without the camera none starts.
            IEnumerable<string> also = noCamera || run != _run ? null : AlsoAsk?.Invoke();
            if (also != null) yield return RuntimePermissions.Request(also, asked.Add, permission => AwaitPrompt(run, permission));
            _awaiting = null;
            PermissionsAnswered?.Invoke(asked);
            if (run != _run) yield break;
            if (asked.Refused.Count > 0) Debug.LogWarning("[scan] refused: " + string.Join(", ", asked.Refused));
            if (asked.Unanswered.Count > 0) Debug.LogWarning("[scan] not answered: " + string.Join(", ", asked.Unanswered));
            if (noCamera)
            {
                // No frames can come, so no session is opened: the person learns why rather than recording a scan that
                // sends nothing.
                _phase = Phase.Idle;
                SetStatus(CameraAmong(_profile, asked.Refused) ? CameraRefusedStatus : CameraUnansweredStatusFor(_profile));
                yield break;
            }
            // Meta's camera provider checks the headset camera permission once, when it starts, and the rig started it
            // before anyone asked. Granted just now, it gives no frames until it starts again.
            if (!cameraBefore && RuntimePermissions.IsGranted(CaptureProfile.HorizonHeadsetCamera)) RestartCamera();

            bool started = PrepareFrames(asked.NotGranted);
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

        /// Start waits for <paramref name="permission"/>'s prompt. AwaitingPermission and the status line say so, with where
        /// the prompt may be: an unseen one read as a frozen "Connecting…" on an XREAL Aura.
        private void AwaitPrompt(int run, string permission)
        {
            if (run != _run) return;
            _awaiting = permission;
            bool camera = Array.IndexOf(_profile.Permissions, permission) >= 0;
            SetStatus(camera ? CameraWaitingStatusFor(_profile) : WithPromptPlace(PermissionWaitingStatus, _profile));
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
        private bool PrepareFrames(List<string> missing)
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
                    if (missing.Contains(CaptureProfile.AndroidCamera))
                    {
                        _frames = null;
                        SetStatus("the camera permission was not granted");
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
            if (_phase == Phase.Idle) TryWaitingWhileIdle();
            if (_phase != Phase.Recording || _gate == null || _pose == null) return;
            if (_pause.IsAway) return; // no keyframes until the app is back
            float now = Time.realtimeSinceStartup;
            LookForSignIn(now);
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
            if (decision != GateDecision.Capture)
            {
                // Between keyframes, one kept on the device goes up in the upload's slot.
                if ((decision == GateDecision.NotDue || decision == GateDecision.NoPose) && _gate.Waiting > 0 && _local == null) SendOneWaiting();
                return;
            }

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
            byte[] arDepthPng = !withDepth && _profile.SendsArDepth ? ArDepthUpload(frame, ref context) : null;
            StartCoroutine(withDepth
                ? UploadWithDepth(sessionId, index, frame, epoch, context)
                : Upload(sessionId, index, frame.Jpeg, Meta(index, frame, epoch, context), arDepthPng));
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

        /// The depth map an iPhone or iPad with LiDAR sends with its keyframe (CaptureProfile.SendsArDepth): ARKit's scene
        /// depth of the picture's own frame. ARKit registers it to the camera image, so its view is the keyframe camera's
        /// (FrameDepth.RegisteredRecord), and it goes up as the PNG and `depth` record the Quest 3 and the Aura send. The
        /// map stays with the picture for placing tags either way. Null, with the record's depthMissing saying why, when
        /// the keyframe goes without one.
        private byte[] ArDepthUpload(CapturedFrame frame, ref KeyframeContext context)
        {
            if (frame.Depth == null)
            {
                context.DepthMissing = _arDepth == null ? "no depth reader: " + ArDepthReader.WhyNotCreated
                                     : _arDepth.Why ?? "no scene depth for this picture";
                return null;
            }
            KeyframeDepthRecord record = frame.Depth.RegisteredRecord(PoseConvention.ToRightHanded(frame.CameraPose), frame.Pinhole,
                                                                      frame.ImageTimestamp, out string why);
            if (record == null)
            {
                context.DepthMissing = why;
                return null;
            }
            byte[] png;
            try
            {
                png = frame.Depth.ToPng();
            }
            catch (Exception e)
            {
                context.DepthMissing = "the depth map could not be encoded: " + e.Message;
                return null;
            }
            context.Depth = record;
            return png;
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
            int run = _run;
            ScanServerClient client = _sessionClient ?? _client;
            if (Holds(client))
            {
                // Held for a sign-in (HeldForSignIn): kept on the device without a try, in the same step as the slot is freed.
                _uploadInFlight = false;
                HoldForSignIn(client, sessionId, index, jpeg, meta, depthPng);
                yield break;
            }
            ApiResult result = default;
            int stamp = client.TokenStamp;
            yield return client.UploadKeyframe(sessionId, index, jpeg, meta, r => result = r, depthPng);
            _uploadInFlight = false;
            NoteSignIn(client, stamp, result);
            // Withdrawn while this was in flight: nothing of it is kept. (Stop keeps the session until this has ended.)
            if (run != _run || sessionId != _sessionId) yield break;

            if (result.Ok)
            {
                _gate.UploadSucceeded();
                Changed?.Invoke();
                yield break;
            }
            // Kept on the device when the server may take it later: it goes up between later keyframes, or before the
            // finalize. In the same step as the slot is freed, so whoever sees the slot free sees it kept.
            bool kept = Keep(client, sessionId, index, jpeg, meta, depthPng, result.Status, out string why);
            if (kept && RefusesSignIn(result.Status))
            {
                // Refused for want of a sign-in: the scan goes on with no pause, its keyframes kept on the device until the
                // token changes (HeldForSignIn). The client has asked the app for the sign-in (ScanServerClient.Unauthorized).
                _gate.KeptForSignIn();
                SetStatus("keyframe " + index + ": " + result.Describe() + "; " + HeldLine);
                yield break;
            }
            _gate.UploadFailed(Time.realtimeSinceStartup, kept);
            SetStatus("keyframe " + index + ": " + result.Describe() + (kept ? "; kept on this device, to send again" : "; " + why) +
                      (_phase == Phase.Recording ? "; capture pauses " + UploadPolicy.FailurePauseSeconds + " s" : ""));
        }

        /// What the status says of a keyframe kept on the device for a sign-in (HeldForSignIn).
        private const string HeldLine = "kept on this device until the server takes your sign-in; the scan goes on";

        /// Keeps a keyframe held for a sign-in (HeldForSignIn) on the device without a try. One the device cannot keep
        /// (KeyframeQueue.MaxFrames, MaxBytes) is lost, and capture pauses as after a failed upload.
        private void HoldForSignIn(ScanServerClient client, string sessionId, int index, byte[] jpeg, string meta, byte[] depthPng)
        {
            // Kept as the refusal it waits on would keep it (KeyframeQueue.Keeps takes 401).
            if (Keep(client, sessionId, index, jpeg, meta, depthPng, 401, out string why))
            {
                _gate.KeptForSignIn();
                SetStatus("keyframe " + index + " " + HeldLine);
                return;
            }
            _gate.UploadFailed(Time.realtimeSinceStartup, false);
            SetStatus("keyframe " + index + ": " + why + (_phase == Phase.Recording ? "; capture pauses " + UploadPolicy.FailurePauseSeconds + " s" : ""));
        }

        /// Keeps a keyframe whose upload failed on the device, as it was to go up, when the server may take it later
        /// (KeyframeQueue.Keeps). False, with <paramref name="why"/>, when it is dropped: the server refused it, or the
        /// device keeps as many as it may (KeyframeQueue.MaxFrames, MaxBytes).
        private bool Keep(ScanServerClient client, string sessionId, int index, byte[] jpeg, string meta, byte[] depthPng, long status, out string why)
        {
            why = null;
            if (!KeyframeQueue.Keeps(status))
            {
                why = "the server refused it, so it is not sent again";
                return false;
            }
            if (!Queue.TryAdd(client.Address, sessionId, index, jpeg, meta, depthPng, out string problem))
            {
                why = "lost: " + problem;
                Debug.LogWarning("[scan] keyframe " + index + " is " + why);
                return false;
            }
            NoteWaiting(client, sessionId);
            return true;
        }

        /// What sending one keyframe kept on the device came to.
        private enum WaitingOutcome
        {
            /// The server has it now.
            Sent,
            /// It will never go: the server refused it, or its files could not be read. It is no longer kept.
            Lost,
            /// It failed again, and waits on.
            Failed,
        }

        /// Sends the oldest of this scan's keyframes kept on the device, in the upload's slot, while no keyframe is due; not
        /// while they are held for a sign-in (HeldForSignIn).
        private void SendOneWaiting()
        {
            ScanServerClient client = _sessionClient;
            if (client == null || Holds(client)) return;
            List<QueuedKeyframe> waiting = Queue.Keyframes(client.Address, _sessionId);
            if (waiting.Count == 0)
            {
                // Their files are gone: they stay failed.
                while (_gate.Waiting > 0) _gate.WaitingLost();
                _waitingOnDevice = Queue.Count();
                return;
            }
            _uploadInFlight = true;
            StartCoroutine(SendWaitingKeyframe(_run, _sessionId, client, waiting[0]));
        }

        private IEnumerator SendWaitingKeyframe(int run, string sessionId, ScanServerClient client, QueuedKeyframe keyframe)
        {
            WaitingOutcome outcome = WaitingOutcome.Failed;
            ApiResult result = default;
            yield return SendQueued(client, keyframe, (o, r) =>
            {
                outcome = o;
                result = r;
            });
            _uploadInFlight = false;
            NoteWaiting(client, sessionId);
            if (run != _run || sessionId != _sessionId) yield break; // withdrawn meanwhile
            switch (outcome)
            {
                case WaitingOutcome.Sent:
                    _gate.WaitingSent();
                    Changed?.Invoke();
                    break;
                case WaitingOutcome.Lost:
                    _gate.WaitingLost();
                    SetStatus("keyframe " + keyframe.Index + ", kept on this device, will not be sent: " + result.Describe());
                    break;
                default:
                    if (RefusesSignIn(result.Status))
                    {
                        // The token changed to one the server refuses too: held again, with no pause (HeldForSignIn).
                        SetStatus("keyframe " + keyframe.Index + ": " + result.Describe() + "; " + HeldLine);
                        break;
                    }
                    _gate.WaitingFailed(Time.realtimeSinceStartup);
                    SetStatus("keyframe " + keyframe.Index + ", kept on this device: " + result.Describe() + "; capture pauses " +
                              UploadPolicy.FailurePauseSeconds + " s");
                    break;
            }
        }

        /// Sends one keyframe kept on the device as it would have gone up, and forgets it once the server has it, or when
        /// it can never go (refused, its files unreadable, or its scan withdrawn: Withdrawals). A failure the queue keeps
        /// for (KeyframeQueue.Keeps) leaves it waiting. Nothing is written to the queue, so a keyframe of a withdrawn scan
        /// is not kept again.
        private IEnumerator SendQueued(ScanServerClient client, QueuedKeyframe keyframe, Action<WaitingOutcome, ApiResult> done)
        {
            if (Withdrawals.HasSession(keyframe.SessionId, client.Address))
            {
                // Its scan was withdrawn: never sent, whatever is left of it on the device.
                Queue.Remove(keyframe);
                done(WaitingOutcome.Lost, ApiResult.Refused("its scan was withdrawn"));
                yield break;
            }
            if (!Queue.TryRead(keyframe, out byte[] jpeg, out string meta, out byte[] depthPng, out string why))
            {
                Queue.Remove(keyframe);
                Debug.LogWarning("[scan] keyframe " + keyframe.Index + " of session " + keyframe.SessionId + " is lost: " + why);
                done(WaitingOutcome.Lost, ApiResult.Refused(why));
                yield break;
            }
            ApiResult result = default;
            int stamp = client.TokenStamp;
            yield return client.UploadKeyframe(keyframe.SessionId, keyframe.Index, jpeg, meta, r => result = r, depthPng);
            NoteSignIn(client, stamp, result);
            if (result.Ok || !KeyframeQueue.Keeps(result.Status))
            {
                Queue.Remove(keyframe);
                if (!result.Ok)
                {
                    Debug.LogWarning("[scan] keyframe " + keyframe.Index + " of session " + keyframe.SessionId + " was refused (" +
                                     result.Describe() + "), so it is no longer kept");
                }
                done(result.Ok ? WaitingOutcome.Sent : WaitingOutcome.Lost, result);
                yield break;
            }
            done(WaitingOutcome.Failed, result);
        }

        /// Sends <paramref name="sessionId"/>'s keyframes kept on the device, oldest first, until they are all on the server
        /// or one fails again, then calls back with how many still wait and the last failure. Each that lands leaves the
        /// queue at once, so a run cut off meanwhile loses none. It stops when the run changes (a withdrawal, a new scan):
        /// what is left waits. With <paramref name="counted"/>, the session is the gate's, and its counts follow while the
        /// gate is still the scan's (IsLastScan), the keyframe on its way when the run changed included.
        private IEnumerator SendWaiting(int run, ScanServerClient client, string sessionId, bool counted, Action<int, ApiResult> done)
        {
            ApiResult last = new ApiResult { Ok = true };
            foreach (QueuedKeyframe keyframe in Queue.Keyframes(client.Address, sessionId))
            {
                if (run != _run) break;
                WaitingOutcome outcome = WaitingOutcome.Failed;
                ApiResult result = default;
                yield return SendQueued(client, keyframe, (o, r) =>
                {
                    outcome = o;
                    result = r;
                });
                if (outcome == WaitingOutcome.Sent)
                {
                    _landedOn = client.Address;
                    _landedSession = sessionId;
                    _landedAt = ActiveNow;
                }
                else if (outcome == WaitingOutcome.Failed && _landedOn == client.Address)
                {
                    _landedOn = null;
                }
                if (counted && IsLastScan(sessionId) && outcome == WaitingOutcome.Sent) _gate.WaitingSent();
                if (counted && IsLastScan(sessionId) && outcome == WaitingOutcome.Lost) _gate.WaitingLost();
                if (outcome == WaitingOutcome.Sent) KeptKeyframeLandedForTests?.Invoke();
                if (run != _run) break;
                if (outcome == WaitingOutcome.Failed)
                {
                    last = result;
                    break;
                }
            }
            NoteWaiting(client, sessionId);
            done(Queue.Count(client.Address, sessionId), last);
        }

        /// Counts the keyframes waiting on the device again, and notes the session's own count in its pending record.
        private void NoteWaiting(ScanServerClient client, string sessionId)
        {
            if (client != null && !string.IsNullOrEmpty(sessionId))
            {
                Pending.SetQueued(sessionId, client.Address, Queue.Count(client.Address, sessionId), DateTime.UtcNow);
            }
            _waitingOnDevice = Queue.Count();
        }

        /// The status of a stopped scan whose keyframes wait on the device.
        private static string WaitingLine(int waiting, ApiResult last)
        {
            return "not finalized yet: " + waiting + (waiting == 1 ? " keyframe waits" : " keyframes wait") + " on this device for the server (" +
                   last.Describe() + "); they go up, and the scan is finalized, " +
                   (RefusesSignIn(last.Status) ? "once the server takes your sign-in" : "when the server answers again");
        }

        /// A server's answer for want of a sign-in: none (401), or one it does not take (403).
        private static bool RefusesSignIn(long status) => status == 401 || status == 403;

        /// Notes what an upload to <paramref name="client"/>'s server came to, sent with the token <paramref name="stamp"/>:
        /// a refusal for want of a sign-in holds the idle tries there (AwaitsSignIn) and the keyframes of a scan recording
        /// there (HeldForSignIn), and an upload that lands lets them go.
        private void NoteSignIn(ScanServerClient client, int stamp, ApiResult result)
        {
            if (RefusesSignIn(result.Status))
            {
                _refusedBy = client.Address;
                _refusedStamp = stamp;
            }
            else if (result.Ok && _refusedBy == client.Address)
            {
                _refusedBy = null;
            }
        }

        /// Whether <paramref name="client"/>'s server refused a keyframe for want of a sign-in, and the token it would send
        /// now is the one refused: another try would be refused too.
        private bool AwaitsSignIn(ScanServerClient client) =>
            _refusedBy != null && client != null && client.Address == _refusedBy && client.TokenStamp == _refusedStamp;

        /// Whether a scan recording on <paramref name="client"/>'s server keeps its keyframes on the device for a sign-in
        /// (HeldForSignIn): the server refused one for want of a sign-in, and the token has not been seen to change since.
        /// It reads no token (the frame loop asks every frame): LookForSignIn does, every SignInLookSeconds.
        private bool Holds(ScanServerClient client) => _refusedBy != null && client != null && client.Address == _refusedBy;

        /// While a scan's keyframes are held for a sign-in (HeldForSignIn), reads the token every SignInLookSeconds, and lets
        /// them go once it has changed: the next keyframe is tried, and those kept go up between later ones.
        private void LookForSignIn(float now)
        {
            ScanServerClient client = _sessionClient ?? _client;
            if (!Holds(client) || now < _nextSignInLook) return;
            _nextSignInLook = now + SignInLookSeconds;
            if (client.TokenStamp == _refusedStamp) return;
            _refusedBy = null;
            SetStatus("a new sign-in: the keyframes kept on this device go up between the next ones");
        }

        /// While the capture is idle, the keyframes waiting on the device are tried again now and then
        /// (WaitingRetrySeconds after the last try ended), and at once when the app is back: the last scan's, which is
        /// then finalized, or else an earlier scan's on this server (RetryPendingFinalizes). Not on a server that refused
        /// them for want of a sign-in, until the token changes (AwaitsSignIn).
        private void TryWaitingWhileIdle()
        {
            if (_waitingOnDevice == 0 || _pause.IsAway || ActiveNow < _nextWaitingTry) return;
            if (_sendingWaiting || _retrying || _resaving || _setupInFlight || _uploadInFlight) return;
            _nextWaitingTry = ActiveNow + RetryInterval;
            if (SendLastScansWaiting()) return;
            if (!AwaitsSignIn(_client)) RetryPendingFinalizes(true);
        }

        /// Starts sending the last scan's keyframes kept on the device, and then its finalize (FinishWaiting), when it has
        /// some, the capture is idle with nothing else going up, and its server has not refused them for want of a sign-in
        /// with the token it would send now (AwaitsSignIn). False when it does not start.
        private bool SendLastScansWaiting()
        {
            if (_phase != Phase.Idle || !isActiveAndEnabled || _pause.IsAway) return false;
            if (_sendingWaiting || _retrying || _resaving || _setupInFlight || _uploadInFlight) return false;
            ScanServerClient client = _sessionClient;
            if (_gate == null || _gate.Waiting == 0 || string.IsNullOrEmpty(_lastSessionId) || _lastWasLocal || client == null ||
                !client.IsUsable || AwaitsSignIn(client))
            {
                return false;
            }
            _sendingWaiting = true;
            StartCoroutine(FinishWaiting(_run, _lastSessionId, client));
            return true;
        }

        /// A try of the keyframes kept on the device begins on <paramref name="client"/>'s server: none has landed yet.
        private void TryStarted(ScanServerClient client)
        {
            _landedOn = null;
            RetryForTests?.Invoke(client.Address, true);
        }

        /// A try of the keyframes kept on the device has ended. The next idle try comes RetryInterval after this end,
        /// however long the try took: a server that does not answer holds each keyframe for about a minute (three
        /// attempts of UploadPolicy.UploadTimeoutSeconds), longer than the interval, and tries timed from their start
        /// would follow one another at once.
        private void TryEnded(ScanServerClient client)
        {
            _nextWaitingTry = Math.Max(_nextWaitingTry, ActiveNow + RetryInterval);
            RetryForTests?.Invoke(client.Address, false);
        }

        /// How many keyframes kept on the device the try in progress has still to send of the scan it is landing on
        /// <paramref name="client"/>'s server: one landed within UploadPolicy.DrainSeconds (the time Stop gives the last
        /// upload) and none failed since. 0 when no try is getting them through to that server.
        private int KeyframesLandingOn(ScanServerClient client)
        {
            if (client == null || _landedOn == null || _landedOn != client.Address || ActiveNow - _landedAt >= UploadPolicy.DrainSeconds) return 0;
            return Queue.Count(client.Address, _landedSession);
        }

        /// Stops the tries of the keyframes kept on the device for a new scan (StartScan): the upload on its way is cut off
        /// and stays kept, and the run that StartScan changes next stops the rest (SendWaiting). They wait on the device for
        /// a later try. A finalize whose keyframes are all on the server still goes (FinishWaiting, RetryPending).
        private void StopTries()
        {
            if (_sendingWaiting) _sessionClient?.CancelUploads();
            if (_retrying) _retryingOn?.CancelUploads();
            _landedOn = null;
            int kept = Queue.Count();
            if (kept > 0) Debug.Log("[scan] a new scan starts, so the " + kept + " keyframes kept on this device wait for a later try");
        }

        /// Whether <paramref name="sessionId"/> is still the scan the gate counts and LastFinalizeFailed describes: no scan
        /// has begun recording since it stopped (a Start may be opening one), and it is not being withdrawn.
        private bool IsLastScan(string sessionId) =>
            _sessionId == null && sessionId != null && _lastSessionId == sessionId && _phase != Phase.Withdrawing;

        /// Sends the last scan's keyframes kept on the device, then finalizes it as Stop would have, from its pending record
        /// (which names its model when one was uploaded). A new scan started meanwhile stops the keyframes (StopTries), and
        /// those left wait for a later try; once they are all on the server, the finalize goes even so, as RetryPending's
        /// does, so the scan is not left for the next launch.
        private IEnumerator FinishWaiting(int run, string sessionId, ScanServerClient client)
        {
            TryStarted(client);
            int left = 0;
            ApiResult last = default;
            yield return SendWaiting(run, client, sessionId, true, (l, r) =>
            {
                left = l;
                last = r;
            });
            if (IsLastScan(sessionId))
            {
                while (_gate.Waiting > left) _gate.WaitingLost(); // their files went
            }
            // Gone when the scan was withdrawn meanwhile, or finalized from elsewhere.
            PendingFinalize pending = Pending.All().Find(p => p.SessionId == sessionId && p.Server == client.Address);
            if (left > 0 || pending == null)
            {
                _sendingWaiting = false;
                TryEnded(client);
                if (left > 0 && run == _run) SetStatus(WaitingLine(left, last));
                RetryIfAsked();
                yield break;
            }

            ApiResult result = default;
            yield return client.FinalizeSession(sessionId, pending.FinalizeJson, r => result = r);
            _sendingWaiting = false;
            TryEnded(client);
            RetryIfAsked();
            bool tryAgain = Settle(sessionId, result, out _);
            if (IsLastScan(sessionId)) LastFinalizeFailed = !result.Ok;
            string again = tryAgain ? "; the app tries again when it next starts" : "";
            if (run != _run)
            {
                // A new scan has started (or the scan is being withdrawn): its status line is not this one's.
                Debug.Log("[scan] session " + sessionId + (result.Ok ? " is finalized, its keyframes kept on this device all on the server"
                                                                     : " is not finalized: " + result.Describe() + again));
                yield break;
            }
            SetStatus(result.Ok
                ? "finalized: session " + sessionId + ", " + _gate.Sent + " keyframes sent, the last of them after waiting on this device"
                : "finalize failed: " + result.Describe() + again);
        }

        /// Tests only: the queue's folder, in place of the one in the app's data folder. Set before the capture is
        /// configured.
        internal static string QueueFolderForTests;

        /// Tests only: the pause after a failed keyframe, in place of UploadPolicy.FailurePauseSeconds. Set before the
        /// capture is configured.
        internal static float? FailurePauseSecondsForTests;

        /// Tests only: the keyframes kept on the device.
        internal KeyframeQueue QueueForTests => Queue;

        /// Tests only: called with the server's address as a try of the keyframes kept on the device begins (true) and as
        /// it ends (false): the last scan's (FinishWaiting) or earlier scans' (RetryPending).
        internal event Action<string, bool> RetryForTests;

        /// Tests only: called as a keyframe kept on the device lands while they are sent again (SendWaiting: at Stop, in a
        /// try), before the next is sent.
        internal event Action KeptKeyframeLandedForTests;

        /// Keyframes whose upload failed, in the app's data folder (KeyframeQueue.FolderName).
        private KeyframeQueue Queue => _queue ?? (_queue = new KeyframeQueue(
            QueueFolderForTests ?? Path.Combine(Application.persistentDataPath, KeyframeQueue.FolderName), folderMade: ExcludeFromBackup));

        /// The queue's folder stays out of the device's backups (iCloud, a computer's): it holds camera frames on their way
        /// to the person's own server, which a backup would copy elsewhere. Set on the folder, it covers what is in it.
        private static void ExcludeFromBackup(string folder)
        {
#if UNITY_IOS && !UNITY_EDITOR
            UnityEngine.iOS.Device.SetNoBackupFlag(folder);
#endif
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
            if (_uploadInFlight)
            {
                // The keyframe still on its way is cut off. It is kept on the device (Upload), and goes up below with any
                // others before the finalize.
                client.CancelUploads();
                while (_uploadInFlight && run == _run) yield return null;
                if (run != _run) yield break;
            }
            _sessionId = null;
            ReleaseFrames();

            // The keyframes kept on the device go up first, oldest first: the server counts the keyframes it holds when
            // the session is finalized.
            int waiting = 0;
            ApiResult waitingResult = default;
            if (client != null && client.IsUsable && Queue.Count(client.Address, sessionId) > 0)
            {
                SetStatus("sending the keyframes kept on this device (" + Queue.Count(client.Address, sessionId) + ")");
                yield return SendWaiting(run, client, sessionId, true, (left, last) =>
                {
                    waiting = left;
                    waitingResult = last;
                });
                if (run != _run) yield break;
            }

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

            if (waiting > 0)
            {
                // Not finalized yet: the server would count the keyframes it holds without these. The record keeps the
                // finalize, naming the model, and says how many keyframes wait; once they are on the server it is sent
                // (TryWaitingWhileIdle while the app runs, RetryPendingFinalizes at a later launch).
                Remember(sessionId, client, PendingStage.Finalizing, finish);
                _phase = Phase.Idle;
                LastFinalizeFailed = true;
                _nextWaitingTry = ActiveNow + RetryInterval;
                SetStatus(WaitingLine(waiting, waitingResult) + (string.IsNullOrEmpty(finish.Status) ? "" : "; " + finish.Status));
                yield break;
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
        /// have ended, then 404. Configure and SetClient ask at once (a launch, a server set in Settings), and so does a
        /// sign-in (<paramref name="signedIn"/>, RetryPendingNow); a withdrawal that has just asked starts it with the
        /// wait. A delete that waits for a sign-in is asked only at once, or once the person signs in: asked again and
        /// again, its 401 could open the sign-in page every minute, over a scan. One loop runs per server: a sign-in while
        /// it runs ends its wait, and its next round asks for those too.
        private void ConfirmWithdrawals(ScanServerClient client, bool askedJustNow = false, bool signedIn = false)
        {
            if (client == null || !client.IsUsable || !isActiveAndEnabled) return;
            string server = client.Address;
            if (Withdrawals.On(server).Count == 0) return;
            if (_confirming.ContainsKey(server))
            {
                if (signedIn) _signedInOn.Add(server);
                return;
            }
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
                    if (Due(server, round, _signedInOn.Contains(server)).Count == 0) break;
                    double until = Time.realtimeSinceStartupAsDouble + PendingWithdrawalStore.RetrySeconds(round - 1);
                    while (Time.realtimeSinceStartupAsDouble < until && !_signedInOn.Contains(server)) yield return null;
                }
                List<PendingDelete> due = Due(server, round, _signedInOn.Remove(server));
                if (due.Count == 0) break;
                yield return SendDeletes(client, due, confirmed);
            }
            _confirming.Remove(server);
            _signedInOn.Remove(server);
            if (Withdrawals.On(server).Count > 0)
            {
                Debug.Log("[scan] a withdrawal's deletes on " + server + " wait for a sign-in: the app asks again when the person " +
                          "signs in, when it next starts, or when it is pointed at that server again");
            }
            else if (confirmed.Confirmed > 0 && confirmed.Refused.Count == 0)
            {
                string what = confirmed.ScansConfirmed == 0 ? "frames are" : confirmed.SessionsConfirmed == 0 ? "model is" : "frames and model are";
                ReportRetry("consent withdrawn: the server confirms now that the withdrawn scan's " + what + " deleted");
            }
            if (confirmed.Refused.Count > 0) ReportRetry(Refusal(confirmed));
            Changed?.Invoke();
        }

        /// The deletes on <paramref name="server"/> to ask for in round <paramref name="round"/>: every one in the first, and
        /// in a round after a sign-in (<paramref name="signedIn"/>), else those that do not wait for a sign-in.
        private static List<PendingDelete> Due(string server, int round, bool signedIn)
        {
            List<PendingDelete> due = Withdrawals.On(server);
            if (round > 0 && !signedIn) due.RemoveAll(PendingWithdrawalStore.WaitsForSignIn);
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
            // Back from the system's settings, perhaps with the network on again: keyframes waiting on the device are
            // tried at once. On a server that refused them for want of a sign-in they are tried once more, so its sign-in
            // page opens at most once each time the app is back.
            _nextWaitingTry = 0;
            _refusedBy = null;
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

        /// Tests only: <paramref name="frame"/> reaches the capture as a frame source hands one over, for the scan recording
        /// now. A phone's AR camera gives the Editor no frames, nor a tracked pose to take them at.
        internal void FrameForTests(CapturedFrame frame) => OnFrame(_sessionId, frame, null);

        /// Tests only: the last scan's finalize did not reach the server (<see cref="LastFinalizeFailed"/>), or it did, as a
        /// Stop leaves it, without a session or a server: the Scan app's panel shows NOT FINALIZED from it (G-4).
        internal void FinalizeFailedForTests(bool failed)
        {
            LastFinalizeFailed = failed;
            Changed?.Invoke();
        }

        /// Tests only: a changed scan is being sent again (<see cref="IsResaving"/>), or no longer, without sending
        /// anything: the Scan app's panel shows SAVING after Stop from it (G-4).
        internal void ResavingForTests(bool resaving)
        {
            _resaving = resaving;
            Changed?.Invoke();
        }

        /// Tests only: Start waits for the camera's prompt (<see cref="AwaitingPermission"/>, with the status line it gives),
        /// or no longer (the status line as it was), without asking for anything: with the app's test phase at Preparing,
        /// the Scan app's panel shows WAITING from it (G-1).
        internal void AwaitingCameraForTests(bool waiting)
        {
            if (waiting == (_awaitingForTests != null)) return;
            if (waiting)
            {
                _statusBeforeWaitForTests = Status;
                _awaitingForTests = _profile != null && _profile.Permissions.Length > 0 ? _profile.Permissions[0] : "camera";
                SetStatus(CameraWaitingStatusFor(_profile));
                return;
            }
            _awaitingForTests = null;
            SetStatus(_statusBeforeWaitForTests);
        }

        private string _awaitingForTests;
        private string _statusBeforeWaitForTests;

        /// True while a request is on its way to the server: a session opening, a keyframe, the scan's model, a finalize
        /// or a delete, and any other request the capture's clients have sent, whichever code sent it (they count them).
        private bool RequestInFlight =>
            _phase == Phase.Opening || _phase == Phase.Finalizing || _phase == Phase.Withdrawing || _uploadInFlight || _retrying ||
            _sendingWaiting || Sending(_client) || Sending(_sessionClient) || ConfirmingNow;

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
        /// launch finalizes it if this run cannot (suspended, ended by the system, offline), with how many of its
        /// keyframes wait on the device.
        private void Remember(string sessionId, ScanServerClient client, PendingStage stage, ScanFinish finish)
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
                QueuedFrames = Queue.Count(client.Address, sessionId),
            });
        }

        /// Settles the pending record of a finalize that was answered. True when it is kept, to be sent again at the next
        /// launch.
        private static bool Settle(string sessionId, ApiResult result, out PendingVerdict verdict)
        {
            verdict = PendingFinalizeStore.Verdict(result.Ok, result.Status);
            return Pending.Settle(sessionId, verdict);
        }

        /// Sends now what waits for a sign-in on the server the capture points at, as at a launch: the Scan app calls it
        /// when the person has signed in. A finalize refused for a sign-in (401, 403) waits without using up a try, the
        /// keyframes a server refused for one wait on the device without being tried (AwaitsSignIn), and a withdrawal's
        /// deletes refused for one are not asked again (PendingWithdrawalStore.WaitsForSignIn). The last scan's keyframes go
        /// up first, and it is finalized (FinishWaiting); then the scans earlier runs left (RetryPendingFinalizes), their
        /// keyframes first; and the deletes are asked for again (ConfirmWithdrawals). This run's own scans are otherwise
        /// left to Stop, as at every retry.
        public void RetryPendingNow()
        {
            ConfirmWithdrawals(_client, signedIn: true);
            // The idle tries of the keyframes kept on the device wait no longer, and a scan recording with its keyframes held
            // for the sign-in looks at the token at its next frame (LookForSignIn).
            _nextWaitingTry = 0;
            _nextSignInLook = 0f;
            if (_sendingWaiting || SendLastScansWaiting()) _retryAgain = true; // the earlier scans once the last one's are up
            else RetryPendingFinalizes();
        }

        /// Finalizes, on the server the capture points at now, the sessions an earlier run left unfinalized: it was
        /// suspended or ended before its finalize landed, or its keyframes still waited on the device. Their keyframes go
        /// up first. Configure (each launch), SetClient (another server) and RetryPendingNow (a sign-in) start it; a session
        /// on another server waits until the capture points there. Asked while a retry runs, it runs once more when that
        /// one ends, so a token or server that came meanwhile is used. With <paramref name="onlyWaiting"/> (an idle capture
        /// trying the keyframes on the device again), only the sessions with keyframes waiting are tried, so the others'
        /// finalizes are sent no more often than before.
        private void RetryPendingFinalizes(bool onlyWaiting = false)
        {
            if (_retrying)
            {
                // An idle try adds nothing to the retry under way, which sends the keyframes that wait too.
                if (!onlyWaiting) _retryAgain = true;
                return;
            }
            if (_client == null || !_client.IsUsable || !isActiveAndEnabled) return;
            if (Pending.All().Count == 0 && _waitingOnDevice == 0) return;
            _retrying = true;
            _retryingOn = _client;
            StartCoroutine(RetryPending(_client, onlyWaiting));
        }

        /// A new scan (StartScan) stops the keyframes' uploads (StopTries): those left wait for a later idle try. The
        /// finalizes go on, each one short request, so a session whose keyframes are all on the server is finalized now.
        private IEnumerator RetryPending(ScanServerClient client, bool onlyWaiting)
        {
            TryStarted(client);
            int run = _run;
            // A withdrawn session is never finalized, whatever record was left of it: the record goes here, and the
            // keyframes it kept on this device with the others nothing waits to finalize, below.
            foreach (PendingFinalize scan in Pending.All())
            {
                if (Withdrawals.HasSession(scan.SessionId, scan.Server)) Pending.Remove(scan.SessionId, scan.Server);
            }
            foreach (PendingFinalize dropped in Pending.Prune(DateTime.UtcNow))
            {
                int deleted = Queue.RemoveSession(dropped.Server, dropped.SessionId);
                Debug.LogWarning("[scan] gave up finalizing session " + dropped.SessionId + " on " + dropped.Server + ": " +
                                 (dropped.Attempts >= PendingFinalizeStore.MaxAttempts
                                     ? "the server failed " + dropped.Attempts + " tries"
                                     : "it waited " + PendingFinalizeStore.MaxAgeDays + " days for that server to take it") +
                                 (deleted > 0 ? "; the " + deleted + " keyframes it kept on this device are deleted" : ""));
            }
            // The keyframes of a scan on this server that nothing waits to finalize any more (withdrawn, finalized from
            // elsewhere, or dropped from the record) can never count: they are deleted.
            List<PendingFinalize> pending = Pending.All();
            int orphaned = Queue.RemoveSessionsExcept((server, id) =>
                server != client.Address || id == _sessionId || id == _lastSessionId || pending.Exists(p => p.SessionId == id && p.Server == server));
            if (orphaned > 0) Debug.Log("[scan] deleted " + orphaned + " keyframes kept on this device for scans nothing waits to finalize");
            _waitingOnDevice = Queue.Count();

            foreach (PendingFinalize scan in Pending.All())
            {
                // The server refused a keyframe for want of a sign-in, with the token it would get now: the others would be
                // refused too, and each refusal opens the app's sign-in page again. They wait for a sign-in.
                if (AwaitsSignIn(client)) break;
                // This run's own sessions are finalized by Stop, and its last one's waiting keyframes sent while it is idle.
                if (scan.Server != client.Address || scan.SessionId == _sessionId || scan.SessionId == _lastSessionId) continue;
                // A withdrawn session is never finalized, whatever record was left of it, nor its keyframes kept on the
                // device sent; one finalized or withdrawn since the list was read is not sent either.
                if (Withdrawals.HasSession(scan.SessionId, scan.Server))
                {
                    Pending.Remove(scan.SessionId, scan.Server);
                    Queue.RemoveSession(scan.Server, scan.SessionId);
                    _waitingOnDevice = Queue.Count();
                }
                if (Pending.Find(scan.SessionId) == null) continue;
                int waiting = Queue.Count(scan.Server, scan.SessionId);
                if (onlyWaiting && waiting == 0) continue;
                if (waiting > 0)
                {
                    // Only while the capture is idle: a scan that is opening or recording sends its own keyframes then (a
                    // retry that follows a change of server can begin while one does). These wait for an idle try.
                    if (_phase != Phase.Idle) continue;
                    // Its keyframes kept on the device go up first: the server counts the keyframes it holds when it finalizes.
                    int left = 0;
                    ApiResult last = default;
                    yield return SendWaiting(run, client, scan.SessionId, false, (l, r) =>
                    {
                        left = l;
                        last = r;
                    });
                    if (left > 0)
                    {
                        ReportRetry("a scan from last time (session " + scan.SessionId + ") is not finalized yet: " + left +
                                    (left == 1 ? " keyframe waits" : " keyframes wait") + " on this device for the server (" +
                                    (run != _run ? "left for later" : last.Describe()) + ")");
                        continue;
                    }
                    if (Pending.Find(scan.SessionId) == null) continue; // forgotten meanwhile
                }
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
            _retryingOn = null;
            // Keyframes that still wait are tried again a while from now, not at once.
            TryEnded(client);
            // Asked for meanwhile: another server (SetClient), or a sign-in whose token the requests above did not carry.
            RetryIfAsked();
        }

        /// Runs the retry asked for while a try of the keyframes kept on the device ran (RetryPendingNow while the last
        /// scan's went up, SetClient or a sign-in while a retry ran), once it has ended.
        private void RetryIfAsked()
        {
            if (!_retryAgain || _retrying) return;
            _retryAgain = false;
            RetryPendingFinalizes();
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
            _retryingOn = null;
            _sendingWaiting = false;
            _landedOn = null;
            ReleaseFrames();
            _local?.Dispose();
            _depth?.SetActive(false);
            _arDepth?.SetActive(false);
            _confirming.Clear();
            _signedInOn.Clear();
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
