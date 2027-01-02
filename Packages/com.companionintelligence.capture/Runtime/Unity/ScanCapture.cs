using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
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
    /// A scan model whose upload failed, or that a cut-off walk left, is read back from the device (Models) and sent by the
    /// app, before its session is finalized naming it (SendModel).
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
        private double _depthGuideReset;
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
        /// When the changes the resave under way, or the last one, sends were made (UTC): as it was asked for, or before
        /// (ResaveScan). They count as made then, however long it takes (PendingFinalize.ChangedAtUtc).
        private DateTime _resaveChangedUtc;
        /// The Finisher kept that resave's copy on the device (KeepModel).
        private bool _resaveKept;
        /// Copies of a scan on the server besides the one named as its current one (an earlier copy a delete has not
        /// confirmed gone, one its session still names), each with the session it is of: a withdrawal of that scan deletes
        /// them too, and no other scan's.
        private readonly List<(string SessionId, string Name)> _olderGlbs = new List<(string, string)>();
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
        /// What the app gave up, and kept keyframes it could not send, since the last Start: said with the status line until
        /// the next one (ShowStatus).
        private readonly GivenUpLines _givenUp = new GivenUpLines();
        /// The latest status line without that, the session whose giving up the line states itself, and whether the line
        /// refuses a Start, so it goes first (SetStatus).
        private string _line = "";
        private string _saidOf;
        private bool _refusesStart;

        /// The servers a loop asks again for the deletes withdrawals left unconfirmed there (ConfirmWithdrawals), each with
        /// the client it asks through.
        private readonly Dictionary<string, ScanServerClient> _confirming = new Dictionary<string, ScanServerClient>();
        /// The servers whose loop asks again at once, for every delete (PendingWithdrawalStore.AskedLater): while it ran the
        /// person signed in (RetryPendingNow) or set that server again (SetClient), or the app came back to the foreground.
        private readonly HashSet<string> _askEveryOne = new HashSet<string>();
        /// The sessions opened for a start Withdraw cancelled (Setup): no frame was ever sent to one, so no model can be made
        /// from it, and what is said of its delete speaks of no scan.
        private readonly HashSet<string> _unusedSessions = new HashSet<string>();
        /// The sessions whose delete a server from before ?withScans=1 confirmed in this run (FramesOnly): what is
        /// confirmed of them later still says that a model made from them may be left.
        private readonly HashSet<string> _framesOnlySessions = new HashSet<string>();
        /// The sessions whose delete a server confirmed in this run, with the scans made from them (SendDeletes): only of these
        /// may anything say that they are deleted.
        private readonly HashSet<string> _deletedSessions = new HashSet<string>();
        /// The sessions withdrawn in this run: no model of theirs is recorded or sent (KeepModel, SendModel).
        private readonly HashSet<string> _withdrawnThisRun = new HashSet<string>();
        /// Reads the models kept on the device (Models).
        private IScanModels _models;
        /// The sessions whose model is being sent (SendModel), and those a failed send of the model, or of the keyframes
        /// waiting on the device, has counted a try against in this run.
        private readonly HashSet<string> _sendingModels = new HashSet<string>();
        private readonly HashSet<string> _countedModelTries = new HashSet<string>();
        private readonly HashSet<string> _countedKeyframeTries = new HashSet<string>();
        /// The models whose send failed in this run: how often, and when each goes next (ActiveNow). A try sends the whole
        /// model, so one that keeps failing goes less and less often. A sign-in (RetryPendingNow), another server
        /// (SetClient), a new copy of it (KeepModel) and the next launch send it at once.
        private readonly Dictionary<string, (int Failures, double Next)> _modelBackoff = new Dictionary<string, (int, double)>();
        /// The longest wait between two sends of a model that keeps failing, in idle tries' intervals: 30 minutes.
        private const int ModelBackoffIntervals = 60;
        /// When an idle capture next reads the records for a model that waits (ModelWaiting), on the active clock.
        private double _nextOwedLook;
        /// Keyframes whose upload failed, kept on the device until the server takes them; made when first needed.
        private KeyframeQueue _queue;
        /// The keyframes waiting on the device across scans, as last counted (WaitingKeyframes).
        private int _waitingOnDevice;
        /// True while the last scan's waiting keyframes are being sent after Stop, and the scan then finalized.
        private bool _sendingWaiting;
        /// When an idle capture next tries the keyframes waiting on the device, on the active clock (ActiveNow).
        private double _nextWaitingTry;
        /// A changed copy of the last scan kept since the last try of it began (KeepChangedModel): the next one comes at once.
        private bool _changedModelKept;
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

        /// The frame, its index and session for live detection. Aura dispatches the upload first.
        public event Action<CapturedFrame, int, string> KeyframeCaptured;

        /// Live, acknowledged headset depth only. No replay of the offline queue. Read samples synchronously
        /// without retaining them. The sequence identifies the sensor view even on runtimes without timestamps.
        public event Action<KeyframeDepthRecord, ushort[], int, int> DepthAccepted;

        /// Only an observation made after an explicit retry can satisfy the live guide.
        /// This does not cancel any upload or affect depth stored with queued frames.
        public void RestartDepthReview() => _depthGuideReset = Time.realtimeSinceStartupAsDouble;

        /// Called when the phase or the status line changes.
        public event Action Changed;

        /// Builds and uploads the scan before finalize (the perception package's DetectionPinner). Null: finalize sends `{}`.
        public IScanFinisher Finisher { get; set; }

        /// Reads the scans' models kept on the device that the server does not hold (PendingFinalize.ModelFile): the
        /// perception package's DetectionPinner. Setting another one sends what waits. Set before Configure, whose retry
        /// pass then sends the models earlier runs left.
        public IScanModels Models
        {
            get => _models;
            set
            {
                if (ReferenceEquals(_models, value)) return;
                _models = value;
                // Only what waits: after Configure's pass, a full one would try each finalize a second time.
                if (value != null) RetryPendingFinalizes(true);
            }
        }

        /// Whether the keyframes and models kept on the device may go to a server, by its address, and earlier scans be
        /// finalized there: the Scan app answers false for one the person withdrew from, until scanning is allowed for it
        /// again. Kept meanwhile, they go once it answers true. Null: yes. Set before Configure, which starts the first
        /// try.
        public Func<string, bool> SendingAllowed { get; set; }

        /// Whether a held scan (HeldScans) may be given up for its age now. The Scan app answers false while a sign-in is kept
        /// and its Scan server is not in use yet: the capture points at another server meanwhile, where the person's own scans
        /// count as held, and each of those is tried before its age ends it. Null: yes. Set before Configure.
        public Func<bool> HeldMayEnd { get; set; }

        /// What waits on the device for <paramref name="server"/> may go to it again after being held (SendingAllowed):
        /// its time to go up counts from now, however long it was held.
        public void SendingResumes(string server) => Pending.Defer(s => s == server, DateTime.UtcNow);

        private bool MaySend(ScanServerClient client) =>
            client != null && client.OwnerCurrent && (SendingAllowed == null || SendingAllowed(client.Address));

        /// Records that the model <paramref name="modelFile"/> of <paramref name="sessionId"/>, kept on the device, is owed to
        /// the session's server, with the counts the finalize naming it reports: the app sends it and finalizes the session
        /// when it can (SendModel). DetectionPinner calls it once it has written the model, before it uploads it, and as it
        /// keeps a walk still being recorded. A finished scan sent again with changes (ResaveScan) is pending again from here
        /// on, so its changes go later when this upload fails or the app ends meanwhile. Nothing is recorded for a session
        /// withdrawn in this run, or any other that is not pending.
        public void KeepModel(string sessionId, string modelFile, int? detections, int? poses)
        {
            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(modelFile) || _withdrawnThisRun.Contains(sessionId)) return;
            bool resaved = _resaving && sessionId == _lastSessionId;
            PendingFinalize pending = resaved ? PendingAgain(sessionId, _sessionClient ?? _client, _resaveChangedUtc) : Pending.Find(sessionId);
            if (pending == null) return;
            if (Owe(pending, modelFile, detections, poses) && resaved) _resaveKept = true;
        }

        /// Whether KeepChangedModel would record a changed copy of <paramref name="sessionId"/>'s model now: it is the last
        /// finished scan, on a server that can be used, not withdrawn and not being sent again.
        public bool CanKeepChangedModel(string sessionId)
        {
            ScanServerClient client = _sessionClient ?? _client;
            return HasScanToResave && !_resaving && sessionId == _lastSessionId && client.IsUsable && !Withdrawn(client, sessionId);
        }

        /// KeepModel for a change made to the last finished scan while ResaveScan cannot run (CanResave): what waits on the
        /// device is going up (IsSendingKept), the scan's own keyframes wait for their next try, or the server may not be
        /// sent to (SendingAllowed). The copy is owed to the scan's server and sent as any kept model is. A session already
        /// finalized is pending again (PendingAgain). The change was made at <paramref name="changedAtUtc"/>, or now when that
        /// is null. False when nothing was recorded (CanKeepChangedModel).
        public bool KeepChangedModel(string sessionId, string modelFile, int? detections, int? poses, DateTime? changedAtUtc = null)
        {
            if (string.IsNullOrEmpty(modelFile) || !CanKeepChangedModel(sessionId)) return false;
            if (!Owe(PendingAgain(sessionId, _sessionClient ?? _client, changedAtUtc ?? DateTime.UtcNow), modelFile, detections, poses))
                return false;
            // Sent as soon as nothing else is going up: right after the try under way (TryEnded).
            _changedModelKept = true;
            _nextWaitingTry = 0;
            return true;
        }

        /// The pending record of the last finished scan <paramref name="sessionId"/> on <paramref name="client"/>'s server, for
        /// a change to it made at <paramref name="changedAtUtc"/>. A session with nothing left to send has none: it gets one
        /// with the copy the server has, which says that the session names it (unless its finalize failed for good). The
        /// caller writes it.
        private PendingFinalize PendingAgain(string sessionId, ScanServerClient client, DateTime changedAtUtc)
        {
            PendingFinalize pending = Pending.Find(sessionId);
            if (pending == null || pending.Server != client.Address)
            {
                pending = new PendingFinalize
                {
                    SessionId = sessionId, Server = client.Address, Owner = client.QueueOwner, Stage = PendingStage.Finalizing, GlbFilename = _lastGlbFilename,
                    Named = LastFinalizeFailed ? null : _lastGlbFilename ?? "",
                    StartedAtUtc = Withdrawable.Find(sessionId)?.StartedAtUtc ?? DateTime.UtcNow,
                    SavedAtUtc = DateTime.UtcNow, QueuedFrames = Queue.Count(client.Address, sessionId),
                };
            }
            pending.ChangedAtUtc = changedAtUtc;
            return pending;
        }

        /// The model of <paramref name="sessionId"/> kept on the device that its server does not have yet; null when none.
        public string OwedModel(string sessionId) => string.IsNullOrEmpty(sessionId) ? null : Pending.Find(sessionId)?.ModelFile;

        private bool Owe(PendingFinalize pending, string modelFile, int? detections, int? poses)
        {
            pending.ModelFile = modelFile;
            pending.DetectionCount = detections;
            pending.PoseCount = poses;
            pending.SavedAtUtc = DateTime.UtcNow;
            pending.Attempts = 0;
            if (!Pending.TryPut(pending)) return false;
            _modelBackoff.Remove(pending.SessionId);
            _givenUp.Forget(pending.SessionId); // the newer copy goes: what was said given up of the session no longer holds
            return true;
        }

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
        private bool _trackedPose;
        /// True only for a measured camera pose in the current, uninterrupted tracking frame.
        public bool HasCurrentTracking => _trackedPose && !_originChanged && !_pause.IsAway;
        public IFrameSource Frames => _frames;
        public string SessionId => _sessionId ?? _lastSessionId;
        public bool IsLocal => (_local != null && _sessionId != null) || _lastWasLocal;
        public string Status { get; private set; } = "";
        /// What the app has given up since the last Start, and kept keyframes it could not send, in words: for a caller that
        /// shows words of its own in Status's place. Status carries it too: in front, except after a refusal of Start, and
        /// without what its own line states. "" when there is nothing, and while a scan runs.
        public string GivenUp => _phase == Phase.Idle ? _givenUp.ToString(null) : "";
        public string FramesStatus => _frames != null ? _frames.Name + ": " + _frames.Status : "no frames";
        public string ServerAddress => _client != null ? _client.Address : "no server";
        public ScanServerClient Client => _client;
        public PoseSource RecordedPoseSource => _pose != null ? _pose.PoseSource : PoseSource.Head;
        public bool CanWithdraw => _phase == Phase.Preparing || _phase == Phase.Opening || _phase == Phase.Recording ||
                                   _phase == Phase.Finalizing || _lastSessionId != null || EarlierScan() != null;

        /// The session of the scan Withdraw would delete now, this run's or an earlier one's (EarlierScan). Null for none, and
        /// while a new scan starts, when Withdraw cancels only that start.
        public string WithdrawTarget =>
            _phase == Phase.Preparing || _phase == Phase.Opening ? null : _sessionId ?? _lastSessionId ?? EarlierScan()?.SessionId;

        /// Whether Withdraw would now delete a scan of an earlier run (EarlierScan), and when that one began (UTC), or null
        /// when its record does not say.
        public bool WithdrawsEarlierScan(out DateTime? beganUtc)
        {
            PendingFinalize earlier = EarlierScan();
            beganUtc = earlier?.StartedAtUtc;
            return earlier != null;
        }

        /// The newest scan of an earlier run that Withdraw can delete while there is none of this run: one that still has
        /// something to send (Pending), or one a finalize landed for with no scan recorded since (Withdrawable). Only what the
        /// sign-in in use may send to the server in use, as only that can be deleted there. Null when there is none, and
        /// while the capture is not idle.
        private PendingFinalize EarlierScan()
        {
            if (_phase != Phase.Idle || _sessionId != null || _lastSessionId != null || _client == null || !_client.IsUsable) return null;
            List<PendingFinalize> scans = Pending.All();
            scans.AddRange(Withdrawable.All());
            return PendingFinalizeStore.Newest(scans.FindAll(scan =>
                _client.CanResume(scan) && !_withdrawnThisRun.Contains(scan.SessionId) && !Withdrawals.HasSession(scan.SessionId, scan.Server)));
        }

        /// True once a Withdraw has cancelled a new scan that was still starting (CancelStart), until the next Start.
        public bool StartCancelled { get; private set; }

        /// True while a cancelled start is still ending (its permission prompt is open, or the session it opened is being
        /// deleted): until it has ended, the scan before it cannot be sent again (HasScanToResave).
        public bool CancelledStartEnding => StartCancelled && _setupInFlight;

        /// True from Stop until the next Start or a withdrawal, once the last scan is finished on a server: it can be sent
        /// again with changes (ResaveScan). It does not say the server answers now (CanResave does).
        public bool HasScanToResave =>
            _phase == Phase.Idle && !_setupInFlight && !string.IsNullOrEmpty(_lastSessionId) && !_lastWasLocal && Finisher != null &&
            (_sessionClient ?? _client) != null;

        /// True while a changed scan is being sent again.
        public bool IsResaving => _resaving;

        /// True while keyframes or models kept on the device are being sent, the last scan's or earlier ones':
        /// ResaveScan waits for it.
        public bool IsSendingKept => _sendingWaiting || _retrying;

        /// True when the last scan could be sent again but its server may not be sent to (SendingAllowed).
        public bool ResaveWithheld => HasScanToResave && !MaySend(_sessionClient ?? _client);

        /// True when the last scan could be sent again but its server refused an upload for want of a sign-in, and the token
        /// it would get now is the one it refused: what waits on the device for it is not tried before a sign-in.
        public bool ResaveAwaitsSignIn => HasScanToResave && AwaitsSignIn(_sessionClient ?? _client);

        /// Whether this scan's keyframes should carry a depth map: a phone or tablet whose depth reader runs, on a device AR
        /// Foundation does not say lacks depth (ArDepthReader.DepthExpected). The detector then waits for a keyframe whose
        /// map is measured (DetectorDepthWait, in the perception package).
        public bool KeyframesCarryDepth => _arDepth != null && _arDepth.DepthExpected;

        /// The step at the start of a scan where keyframes carry depth (DepthStartStep): Moving while the person is asked
        /// to move the device slowly from side to side, then Ready once depth is measured, or Slow when it has not come.
        public DepthStepState DepthStep => _depthStep.State;

        /// How much of the newest depth map the step last saw measured, 0 to 1.
        public double DepthStepShare => _depthStep.Share;

        /// Whether ResaveScan would start now: a scan to send, nothing else uploading, and a server that can be reached
        /// and may be sent to.
        public bool CanResave
        {
            get
            {
                ScanServerClient client = _sessionClient ?? _client;
                // Not while the scan's keyframes wait on the device: the session is finalized once they are sent, and
                // a resave's finalize before that would leave the server counting fewer. Nor while an earlier scan's
                // go up (RetryPendingFinalizes): one upload at a time on a server.
                return HasScanToResave && !_resaving && !_uploadInFlight && !_sendingWaiting && !_retrying &&
                       (_gate == null || _gate.Waiting == 0) && client != null && client.IsUsable && MaySend(client);
            }
        }
        /// The server of the scan Withdraw would delete: the current one, or the last that went to a server. Null before
        /// one, and for a recording kept on the device.
        public string LastScanServer => SessionId == null ? EarlierScan()?.Server : IsLocal ? null : (_sessionClient ?? _client)?.Address;
        /// The scan GLB the last session uploaded, until consent is withdrawn.
        public string LastGlbFilename => _lastGlbFilename;
        /// True while the last scan is not finalized: its finalize did not reach the server, or waits for keyframes or its
        /// model kept on the device. The session does not name its model, and is not marked finished unless Stop finalized it
        /// without one. False once a finalize lands, while a scan records, and once the scan is withdrawn. Changes to a
        /// finalized scan are LastChangesWait's.
        public bool LastFinalizeFailed { get; private set; }
        /// True while the last scan is finalized and changes to it (ResaveScan, KeepChangedModel) are not in it yet: their
        /// copy waits on the device (OwedModel), or is on the server and the finalize that names it failed. The app sends what
        /// is missing later, and the scan on the server is as it was until then. False when the session was finalized without
        /// a model: then the server has no scan to change (PendingFinalize.HasChanges). Reads the pending records at each call.
        public bool LastChangesWait =>
            _sessionId == null && !_lastWasLocal && !string.IsNullOrEmpty(_lastSessionId) && Pending.Find(_lastSessionId)?.HasChanges == true;
        /// What Settings say while a withdrawal's deletes wait for their server to confirm them (PendingWithdrawalStore.Describe);
        /// null once every server has. Until then nothing says the scan is deleted. Those of the sign-in in use, and those the
        /// app asks the server in use for, are named with their server. The others wait for another sign-in or server, and are
        /// only counted (DescribeHeld).
        public string WithdrawalStatus
        {
            get
            {
                if (_client == null) return null;
                List<PendingDelete> all = Withdrawals.All();
                string named = PendingWithdrawalStore.Describe(all.FindAll(IsNamed), _client.Address, _confirming.ContainsKey);
                string held = PendingWithdrawalStore.DescribeHeld(all.FindAll(d => !IsNamed(d)));
                return named == null || held == null ? named ?? held : named + "\n" + held;
            }
        }

        /// True while a delete is kept that the sign-in in use may ask for. The others that WithdrawalStatus counts wait for
        /// another one.
        public bool WithdrawalWaits => _client != null && Withdrawals.All().Exists(IsNamed);

        private bool IsNamed(PendingDelete delete) => _client.OwnerCurrent &&
            (delete.Owner == _client.QueueOwner || (delete.Server == _client.Address && MayAsk(_client, delete)));
        /// The camera's path through the current or last walk, Unity's convention: sampled every pathIntervalSeconds while
        /// tracked, and at every keyframe.
        public IReadOnlyList<PoseF> CameraPath => _path;
        /// How many times the tracking origin moved during this walk (each starts a new epoch).
        public int OriginChanges { get; private set; }
        /// True while the capture keeps the screen on: from Start until it is idle again, except while the app is away.
        public bool KeepsScreenAwake => _keepingAwake;

        /// Keyframes kept on this device because their upload failed, across scans: they go up when the server answers
        /// again. A scan with keyframes waiting is finalized once they are on the server. Not those of held scans
        /// (HeldUploads), which wait for something else.
        public int WaitingKeyframes
        {
            get
            {
                if (_waitingOnDevice == 0) return 0;
                int waiting = _waitingOnDevice;
                foreach (PendingFinalize scan in HeldScans()) waiting -= scan.QueuedFrames;
                return Math.Max(0, waiting);
            }
        }

        /// The scans on the device that may not be sent as the app is set up now: they were made with another sign-in, or for
        /// another Scan server. The scan recording now is not among them.
        private List<PendingFinalize> HeldScans() =>
            _client == null ? new List<PendingFinalize>() : Pending.All().FindAll(scan => scan.SessionId != _sessionId && !_client.CanResume(scan));

        /// That scans are held on the device (HeldScans), for the panel; null when none is. Generic wording only. A later user
        /// must not see a previous user's identity or session details.
        public string HeldUploads => ScanQueueOwner.HeldLine(HeldScans().Count);

        /// What sends the held scans, for Settings: a line for each way. Null when none is held.
        public string HeldScansStatus =>
            _client == null ? null : ScanQueueOwner.DescribeHeld(HeldScans().ConvertAll(scan => scan.Owner), _client.QueueOwner);

        /// How many held scans DeleteHeldScans would delete now. Not the last scan of this run, which Withdraw deletes, and
        /// none while a scan starts, records or ends.
        public int DeletableHeldScans => DeletableHeldSessions.Count;

        /// The sessions of those scans.
        public List<string> DeletableHeldSessions =>
            _phase == Phase.Idle && !_setupInFlight
                ? HeldScans().FindAll(scan => scan.SessionId != _lastSessionId).ConvertAll(scan => scan.SessionId) : new List<string>();

        /// Deletes the held scans from the device (DeletableHeldScans): their keyframes, models and records, which make room for
        /// new scans. Nothing is asked of a server: each can hold another person's scan, and what it has of one stays there. Its
        /// own sign-in can still withdraw that (Withdrawable). Returns how many were deleted: one whose files cannot be stays held.
        public int DeleteHeldScans()
        {
            if (DeletableHeldScans == 0) return 0;
            int deleted = 0;
            foreach (PendingFinalize scan in HeldScans().FindAll(scan => scan.SessionId != _lastSessionId))
            {
                try
                {
                    string folder = ScanServer.IsFolderName(scan.SessionId) ? SessionFolder(scan.SessionId) : null;
                    if (folder != null && Directory.Exists(folder)) Directory.Delete(folder, true);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[scan] the files of a held scan on the device could not be deleted: " + e.Message);
                    continue;
                }
                // A failed removal must remain visible to the person trying to delete it.
                if (!Queue.TryRemoveSession(scan.Server, scan.SessionId)) continue;
                KeepWithdrawable(scan, scan.GlbFilename);
                Pending.Remove(scan.SessionId, scan.Server);
                _givenUp.Forget(scan.SessionId);
                deleted++;
            }
            _waitingOnDevice = Queue.Count();
            ShowStatus();
            return deleted;
        }

        /// The folder on the device with what a scan keeps there: its files, or a recording (LocalSessionRecorder).
        internal static string SessionFolder(string sessionId) =>
            Path.Combine(SessionsRootForTests ?? ScanFolders.Sessions, sessionId);

        /// Tests only: the folder that holds the scans' folders, in place of the persistent data folder's.
        internal static string SessionsRootForTests;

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
            _gate = new KeyframeGate(new KeyframeSchedule(minIntervalSeconds, float.PositiveInfinity, minMoveMetres, minTurnDegrees,
                                                           skipImmediateReturns: profile.Frames != FrameSourceKind.None),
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

        /// Whether SetClient takes another server now: while idle, and once a cancelled start has ended.
        public bool CanSetClient => _phase == Phase.Idle && !_setupInFlight;

        /// Points the capture at another Scan server (the settings panel). Only while idle (CanSetClient); the next scan
        /// uses it. A finished scan that can still be withdrawn stays with the server it ran on: Withdraw deletes it there.
        public bool SetClient(ScanServerClient client)
        {
            if (!CanSetClient) return false;
            _client = client;
            _modelBackoff.Clear();
            RetryPendingFinalizes();
            ConfirmWithdrawals(_client, everyOne: true);
            Changed?.Invoke();
            return true;
        }

        /// Starts a scan. Pressing Start is the person's yes: frames go to the server until Stop or Withdraw, or until the
        /// app has been away longer than pauseGraceSeconds. While the app is away none are taken.
        public void StartScan()
        {
            if (_profile == null || _phase != Phase.Idle) return;
            // A refusal comes before what was given up: a phone cuts a long message, and Start would seem to do nothing.
            if (_setupInFlight)
            {
                // A cancelled start still waits for its permission prompt, or for the session it opened to be deleted.
                SetStatus("the cancelled start is still ending; try again in a moment", refusesStart: true);
                return;
            }
            if (_uploadInFlight || _resaving)
            {
                SetStatus(_resaving ? "your changes are still being sent to the scan; try again in a moment"
                                    : "the last upload is still finishing; try again in a moment", refusesStart: true);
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
                              " to go); start once it is there", refusesStart: true);
                    return;
                }
                StopTries();
            }
            _givenUp.Clear(); // the status line has said it
            _phase = Phase.Preparing;
            _setupInFlight = true;
            StartCancelled = false;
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

        /// Withdraws consent. Of this run's scan, the one running or the last; without one, of the newest scan an earlier run left
        /// (EarlierScan): the app may be finishing it by itself, or have finished it, and each further withdrawal takes the
        /// next. The others stay on the device and on their server.
        ///
        /// Nothing more is sent, the keyframe upload in flight is cancelled, and the session's frames, and
        /// the scans uploaded from it, are deleted on the server (or the recording on the device). A scan upload whose body
        /// is all sent is let finish (ScanServerClient.CancelUploads): the server may have stored the scan, under a name
        /// only the reply carries, and the scan is deleted by that name once it comes back. The session's delete takes the
        /// scans made from the session too, and waits for such an upload to end, so a scan whose reply never came goes as
        /// well (review 2026-12-02, C-01). Each delete is kept until the server confirms it (Withdrawals), and asked again
        /// until then, also after a restart. The scan's keyframes kept on the device (KeyframeQueue) are deleted at once,
        /// and none of them is sent after it. While a new scan is still starting (Preparing or Opening) it cancels only that
        /// start (CancelStart), and the scan before it stays.
        public void WithdrawConsent()
        {
            if (_phase == Phase.Preparing || _phase == Phase.Opening)
            {
                CancelStart();
                return;
            }
            string target = WithdrawTarget;
            if (_phase == Phase.Idle && target == null) return;
            _run++;
            bool local = (_local != null && _sessionId != null) || _lastWasLocal;
            string glb = _lastGlbFilename;
            List<string> older = _olderGlbs.FindAll(o => o.SessionId == target).ConvertAll(o => o.Name);
            _olderGlbs.RemoveAll(o => o.SessionId == target);
            bool earlier = _sessionId == null && _lastSessionId == null;
            if (earlier)
            {
                // An earlier run's: only its records name the copies the server may have.
                foreach (PendingFinalize record in new[] { Pending.Find(target), Withdrawable.Find(target) })
                {
                    if (record != null) older.AddRange(record.Copies.FindAll(copy => !older.Contains(copy)));
                }
                glb = older.Count > 0 ? older[older.Count - 1] : null;
                older.Remove(glb);
            }
            if (!string.IsNullOrEmpty(target)) _withdrawnThisRun.Add(target);
            _givenUp.Forget(target); // the withdrawal speaks of the scan from here on
            _lastGlbFilename = null;
            _resaving = false;
            // A withdrawn scan is not finalized, so a finalize of it that failed no longer matters.
            LastFinalizeFailed = false;
            // The session's own server, not the one the settings name now: the server may have changed since Stop.
            ScanServerClient client = earlier ? _client : _sessionClient ?? _client;
            _sessionId = null;
            _lastSessionId = target;
            _gate?.End();
            _depthStep.End();
            _depth?.SetActive(false);
            _arDepth?.SetActive(false);
            client?.CancelUploads();
            // A retry under way may send an earlier scan with another client, for the server the settings name now.
            if (_retrying && _retryingOn != client) _retryingOn?.CancelUploads();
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
            if (!string.IsNullOrEmpty(target))
            {
                Pending.Remove(target);
                Withdrawable.Remove(target);
            }
            if (!string.IsNullOrEmpty(target) && !local && client != null)
            {
                int kept = Queue.RemoveSession(client.Address, target);
                if (kept > 0) Debug.Log("[scan] the " + kept + " keyframes of the withdrawn scan kept on this device are deleted");
                while (_gate != null && _gate.Waiting > 0) _gate.WaitingLost();
                _waitingOnDevice = Queue.Count();
            }
            // Said at once, so the press is answered before the delete is; Delete says how it went. The server is asked only
            // with the sign-in the scan was made with.
            SetStatus(string.IsNullOrEmpty(target)
                ? "consent withdrawn: nothing had been sent"
                : local ? "withdrawing consent: deleting the recording on the device…"
                : client != null && !client.OwnerCurrent ? "withdrawing consent: nothing more is sent…"
                : "withdrawing consent: deleting this scan's frames and model on the server…");
            StartCoroutine(Delete(_run, target, local, glb, client));
        }

        /// Withdraw while a new scan is still starting cancels that start alone: nothing of it was sent, and the scan before
        /// it, its files on the device and what waits to be sent of it stay as they are. It never enters Phase.Withdrawing,
        /// which would delete that scan's files on the device. Setup stops where it is, and a session that opens all the
        /// same is deleted.
        private void CancelStart()
        {
            _run++;
            _awaiting = null;
            ReleaseFrames();
            _phase = Phase.Idle;
            StartCancelled = true;
            SetStatus("the new scan was cancelled before it started" + (_lastSessionId != null ? "; the scan before it is unchanged" : ""));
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
                Debug.Log("[scan] recording poses on the device (no camera frames here): " + _local.Folder);
                SetStatus("recording where the headset goes. It stays on this headset");
                yield break;
            }

            if (_client == null || !_client.IsUsable)
            {
                ReleaseFrames();
                _phase = Phase.Idle;
                SetStatus("no Scan server: " + (_client != null ? _client.Problem : "not configured"));
                yield break;
            }

            if (!_client.OwnerCurrent || !Pending.CanBegin(_client.QueueOwner))
            {
                ReleaseFrames();
                _phase = Phase.Idle;
                SetStatus(!_client.OwnerCurrent ? ScanQueueOwner.Held
                    : "Scan queue full: " + PendingFinalizeStore.MaxScans + " scans wait on this device. " +
                      (HeldScans().Exists(scan => scan.SessionId != _lastSessionId) // not DeletableHeldScans: this start is not over yet
                          ? "Settings say what sends the held ones, and can delete them."
                          : "Start again once one of them is sent, or withdraw one."));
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
                // Cancelled while the session was being opened (CancelStart): it is deleted as soon as it exists.
                ReleaseFrames();
                if (!string.IsNullOrEmpty(sessionId))
                {
                    _unusedSessions.Add(sessionId);
                    yield return WithdrawLate(client, WithdrawnKind.Session, sessionId, sessionId, "the session opened for the cancelled scan");
                }
                yield break;
            }
            if (!result.Ok || string.IsNullOrEmpty(sessionId))
            {
                ReleaseFrames();
                _phase = Phase.Idle;
                SetStatus("could not open a session: " + result.Describe());
                yield break;
            }
            if (!client.OwnerCurrent || !Pending.CanBegin(client.QueueOwner, sessionId) || Withdrawals.HasSession(sessionId, client.Address))
            {
                ReleaseFrames();
                _phase = Phase.Idle;
                SetStatus(ScanQueueOwner.Held);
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
            // The finished scans before it stay on their server from here on: Withdraw is this one's.
            if (client != null) Withdrawable.RemoveAll(scan => client.Owns(scan.Owner));
            _lastSessionId = null;
            _lastGlbFilename = null;
            _lastWasLocal = false;
            LastFinalizeFailed = false;
            _path.Clear();
            _nextPathSample = 0f;
            OriginChanges = 0;
            _originChanged = false;
            _trackedPose = false;
            _gate.Begin();
            _depthGuideReset = Time.realtimeSinceStartupAsDouble;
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
#if UNITY_EDITOR
            FrameSourceKind kind = placeholderFrames ? FrameSourceKind.Placeholder : _profile.Frames;
#else
            FrameSourceKind kind = _profile.Frames;
#endif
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
#if UNITY_EDITOR
                case FrameSourceKind.Placeholder:
                    _frames = new PlaceholderFrameSource(1280, 720, jpegQuality);
                    break;
#endif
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
            if (_local?.Problem != null)
            {
                // Nothing more can be written of a recording kept on the device: the walk ends, and says why (Finalize).
                StopScan();
                return;
            }
            float now = Time.realtimeSinceStartup;
            LookForSignIn(now);
            if (_originChanged)
            {
                _originChanged = false;
                OriginChanges++;
                _depthGuideReset = Time.realtimeSinceStartupAsDouble;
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
            if (_depth != null && !_trackedPose) _depthGuideReset = Time.realtimeSinceStartupAsDouble;
            _trackedPose = tracked && PoseMath.IsRigid(pose);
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
            if (_path.Count >= MaxPathSamples || !PoseMath.IsRigid(pose)) return;
            _path.Add(pose);
        }

        private void OnFrame(string sessionId, CapturedFrame frame, string error)
        {
            if (sessionId != _sessionId) return; // a late callback cannot clear another session's encoder slot
            _captureInFlight = false;
            if (_phase != Phase.Recording || _local != null) return;
            if (frame == null)
            {
                _gate.FrameUnavailable();
                if (!string.IsNullOrEmpty(error)) Debug.LogWarning("[scan] frame: " + error);
                return;
            }
            if (!KeyframeRecord.ValidSample(frame.TimestampMs, frame.CapturedAtMs, frame.CameraPose) ||
                !frame.Intrinsics.Matches(frame.Pinhole) || !FrameSize.MatchesJpeg(frame.Jpeg, frame.Width, frame.Height) ||
                !_gate.TryTakeImageIndex(_pendingEpoch, frame.TimestampMs, frame.ImageTimestamp, out int index))
            {
                _gate.FrameUnavailable();
                return; // keep invalid or stale frames out of uploads, retries and detection
            }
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
            // On Aura a slow detector used to get the only picture before the upload even started.
            // Give reconstruction priority without waiting for an HTTP reply to start detection.
            Action dispatched = null;
            if (_profile.DeviceId == "aura")
            {
                dispatched = () =>
                {
                    if (index == 0) Debug.Log("[scan] first Aura keyframe upload dispatched");
                    if (_phase == Phase.Recording && sessionId == _sessionId && !_pause.IsAway &&
                        !_originChanged && _gate.Epoch == epoch)
                        KeyframeCaptured?.Invoke(frame, index, sessionId);
                };
            }
            StartCoroutine(withDepth
                ? UploadWithDepth(sessionId, index, frame, epoch, context, dispatched)
                : Upload(sessionId, index, frame.Jpeg, Meta(index, frame, epoch, context), arDepthPng, dispatched));
            if (dispatched == null) KeyframeCaptured?.Invoke(frame, index, sessionId);
        }

        private static string Meta(int index, CapturedFrame frame, int epoch, KeyframeContext context)
        {
            return KeyframeRecord.ToJson(index, frame.TimestampMs, frame.CapturedAtMs, epoch,
                                         PoseConvention.ToRightHanded(frame.CameraPose), frame.Intrinsics, context);
        }

        /// Reads the depth map of the moment (a frame or two later than the image, at its own pose, which the record
        /// says), then uploads the keyframe with it. A capture that gives no depth sends the keyframe as before.
        private IEnumerator UploadWithDepth(string sessionId, int index, CapturedFrame frame, int epoch, KeyframeContext context, Action dispatched)
        {
            byte[] png = null;
            KeyframeDepthRecord record = null;
            string unavailable = null;
            ushort[] samples = null;
            int sequence = 0;
            double observedAt = _depth.LastFrameTime;
            IEnumerator read = _depth.Capture((p, r) =>
            {
                png = p;
                record = r;
            }, (values, serial) => { samples = values; sequence = serial; });
            yield return _profile.DeviceId == "aura"
                ? EnvironmentDepthCapture.BoundedReadback(read, () => Time.realtimeSinceStartupAsDouble, why => unavailable = why)
                : read;
            if (sessionId != _sessionId)
            {
                _uploadInFlight = false;
                yield break;
            }
            if (unavailable == null && record != null && record.IsValid && png != null && png.Length > 0 && epoch == _gate.Epoch && !_originChanged)
                context.Depth = record;
            else
            {
                context.DepthMissing = unavailable ?? _depth.Problem ?? "no valid depth view for this tracking epoch";
                Debug.LogWarning("[scan] keyframe " + index + " goes without depth: " + context.DepthMissing);
            }
            yield return Upload(sessionId, index, frame.Jpeg, Meta(index, frame, epoch, context), context.Depth != null ? png : null, dispatched,
                () =>
                {
                    // A slow upload remains saved, but a delayed or pre-reset observation cannot steer the wearer.
                    if (context.Depth != null && samples != null && _phase == Phase.Recording && HasCurrentTracking &&
                        _gate.Epoch == epoch && observedAt > _depthGuideReset && Time.realtimeSinceStartupAsDouble - observedAt <= 2)
                        DepthAccepted?.Invoke(record, samples, sequence, epoch);
                });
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
            if (record == null || !record.IsValid)
            {
                context.DepthMissing = why ?? "invalid scene depth view";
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

        private IEnumerator Upload(string sessionId, int index, byte[] jpeg, string meta, byte[] depthPng = null, Action dispatched = null, Action accepted = null)
        {
            // Withdrawn since the picture was taken (UploadWithDepth reads the depth map first): neither sent nor kept.
            if (sessionId != _sessionId)
            {
                _uploadInFlight = false;
                yield break;
            }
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
            yield return client.UploadKeyframe(sessionId, index, jpeg, meta, r => result = r, depthPng, dispatched);
            _uploadInFlight = false;
            NoteSignIn(client, stamp, result);
            // Withdrawn while this was in flight: nothing of it is kept. (Stop keeps the session until this has ended.)
            if (run != _run || sessionId != _sessionId) yield break;

            if (result.Ok)
            {
                _gate.UploadSucceeded();
                try { accepted?.Invoke(); }
                catch (Exception e) { Debug.LogException(e); }
                Changed?.Invoke();
                yield break;
            }
            // Kept on the device when the server may take it later: it goes up between later keyframes, or before the
            // finalize. In the same step as the slot is freed, so whoever sees the slot free sees it kept.
            bool kept = Keep(client, sessionId, index, jpeg, meta, depthPng, result, out string why);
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
            if (Keep(client, sessionId, index, jpeg, meta, depthPng, new ApiResult { Status = 401 }, out string why))
            {
                _gate.KeptForSignIn();
                SetStatus("keyframe " + index + " " + HeldLine);
                return;
            }
            _gate.UploadFailed(Time.realtimeSinceStartup, false);
            SetStatus("keyframe " + index + ": " + why + (_phase == Phase.Recording ? "; capture pauses " + UploadPolicy.FailurePauseSeconds + " s" : ""));
        }

        /// Keeps a keyframe whose upload failed on the device, as it was to go up, when the server may take it later
        /// (KeyframeQueue.Keeps, from the upload's <paramref name="answer"/>). False, with <paramref name="why"/>, when it is
        /// dropped: the server refused it, or the device keeps as many as it may (KeyframeQueue.MaxFrames, MaxBytes).
        private bool Keep(ScanServerClient client, string sessionId, int index, byte[] jpeg, string meta, byte[] depthPng, ApiResult answer, out string why)
        {
            why = null;
            if (!KeyframeQueue.Keeps(answer.Status, answer.Body))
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
        /// for (KeyframeQueue.Keeps) leaves it waiting, but not a 413 while the server itself is there (AskAfterTooLarge).
        /// Nothing is written to the queue, so a keyframe of a withdrawn scan is not kept again.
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
            bool keeps = KeyframeQueue.Keeps(result.Status, result.Body);
            if (keeps && result.Status == ScanServer.TooLarge)
            {
                // The keyframes behind one that can never go would wait for ever.
                yield return AskAfterTooLarge(client, keyframe.SessionId, (never, found) =>
                {
                    keeps = !never;
                    if (RefusesSignIn(found.Status)) result = found; // the sign-in is what it waits for now
                });
            }
            if (result.Ok || !keeps)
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

        /// Asks <paramref name="client"/>'s server for <paramref name="sessionId"/> after something of that session was answered
        /// with a 413 that is not in the server's own words (ScanServer.TooLarge), and calls back with whether it can never go.
        /// It cannot when the server itself answers now, that it has the session or that it has not: a proxy in front of it
        /// would refuse the same body each time. Something else at the address says nothing of it. Asked after the 413, not
        /// before what it answers, as the address may have changed hands meanwhile.
        private IEnumerator AskAfterTooLarge(ScanServerClient client, string sessionId, Action<bool, ApiResult> done)
        {
            ApiResult found = default;
            int stamp = client.TokenStamp;
            yield return client.GetSession(sessionId, r => found = r);
            bool has = found.Ok && ScanServer.IsSessionRecord(found.Body, sessionId);
            if (has || RefusesSignIn(found.Status)) NoteSignIn(client, stamp, found);
            done(has || ScanServer.IsSessionNotFound(found.Status, found.Body), found);
        }

        /// Sends <paramref name="sessionId"/>'s keyframes kept on the device, oldest first, until they are all on the server
        /// or one fails again, then calls back with how many still wait and the last failure. Each that lands leaves the
        /// queue at once, so a run cut off meanwhile loses none. It stops when the run changes (a withdrawal, a new scan):
        /// what is left waits. With <paramref name="counted"/>, the session is the gate's, and its counts follow while the
        /// gate is still the scan's (IsLastScan), the keyframe on its way when the run changed included.
        /// <paramref name="lost"/> is called for each keyframe that is deleted unsent (SendQueued).
        private IEnumerator SendWaiting(int run, ScanServerClient client, string sessionId, bool counted, Action<int, ApiResult> done,
                                        Action lost = null)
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
                if (outcome == WaitingOutcome.Lost) lost?.Invoke();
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
                   last.Describe() + "); they go up, and the scan is finalized, " + WhenTaken(last.Status);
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

        /// While the capture is idle, the keyframes and models waiting on the device are tried again now and then
        /// (WaitingRetrySeconds after the last try ended), and at once when the app is back (a model whose send keeps
        /// failing still waits out its backoff, BackOffModel): the last scan's, which is then finalized, or else an
        /// earlier scan's on this server (RetryPendingFinalizes). Not on a server that refused them for want of a
        /// sign-in, until the token changes (AwaitsSignIn).
        private void TryWaitingWhileIdle()
        {
            if (_pause.IsAway || ActiveNow < _nextWaitingTry) return;
            if (_sendingWaiting || _retrying || _resaving || _setupInFlight || _uploadInFlight) return;
            if (_waitingOnDevice == 0 && !ModelWaiting()) return;
            _nextWaitingTry = ActiveNow + RetryInterval;
            if (SendLastScansWaiting()) return;
            if (!AwaitsSignIn(_client)) RetryPendingFinalizes(true);
        }

        /// Whether a model waits on the device that a try would send now: the last scan's, or one of a session on the server
        /// the capture points at, its next send due (BackOffModel) and its server one that may be sent to
        /// (SendingAllowed). The records are read at most once a second, as an idle capture asks every frame.
        private bool ModelWaiting()
        {
            if (_models == null || ActiveNow < _nextOwedLook) return false;
            _nextOwedLook = ActiveNow + 1.0;
            if (!_lastWasLocal && MaySend(_sessionClient) && !BacksOff(_lastSessionId) && Owed(_lastSessionId, _sessionClient) != null)
            {
                return true;
            }
            if (_client == null || !_client.IsUsable || !MaySend(_client)) return false;
            return Pending.All().Exists(p => _client.CanResume(p) && !string.IsNullOrEmpty(p.ModelFile) && !BacksOff(p.SessionId));
        }

        /// Starts sending the last scan's keyframes and model kept on the device, and then its finalize (FinishWaiting),
        /// when it has some, the capture is idle with nothing else going up, and its server has not refused them for want of
        /// a sign-in with the token it would send now (AwaitsSignIn) and may be sent to (SendingAllowed). False when it does
        /// not start.
        private bool SendLastScansWaiting()
        {
            if (_phase != Phase.Idle || !isActiveAndEnabled || _pause.IsAway) return false;
            if (_sendingWaiting || _retrying || _resaving || _setupInFlight || _uploadInFlight) return false;
            ScanServerClient client = _sessionClient;
            if (_gate == null || string.IsNullOrEmpty(_lastSessionId) || _lastWasLocal || client == null || !client.IsUsable ||
                AwaitsSignIn(client) || !MaySend(client))
            {
                return false;
            }
            if (_gate.Waiting == 0 && (_models == null || Owed(_lastSessionId, client) == null || BacksOff(_lastSessionId))) return false;
            _sendingWaiting = true;
            _changedModelKept = false; // a copy kept before this try goes with it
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
        /// would follow one another at once. A changed copy kept while it ran (KeepChangedModel) goes at once, once.
        private void TryEnded(ScanServerClient client)
        {
            _nextWaitingTry = _changedModelKept ? 0 : Math.Max(_nextWaitingTry, ActiveNow + RetryInterval);
            // A retry asked for while this one ran comes next (RetryIfAsked) and leaves the last scan's copy to the idle
            // try, so its end must not put that off.
            if (!_retryAgain) _changedModelKept = false;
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

        /// Sends the last scan's keyframes kept on the device and the model it owes (SendModel), then finalizes it as Stop
        /// would have, from its pending record (which names its model once the server holds it). A new scan started
        /// meanwhile stops the uploads (StopTries), and what is left waits for a later try; once the keyframes and the model
        /// are on the server, the finalize goes even so, as RetryPending's does, so the scan is not left for the next launch.
        private IEnumerator FinishWaiting(int run, string sessionId, ScanServerClient client)
        {
            TryStarted(client);
            // The gate is this scan's until the run changes, and what is said of it below is said only before that.
            int sentBefore = _gate.Sent;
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
            ModelSend model = ModelSend.Nothing;
            ApiResult modelAnswer = default;
            // The session names a copy of the scan already: only changes to it wait here (LastChangesWait).
            PendingFinalize before = Pending.Find(sessionId);
            bool changes = before?.HasChanges == true;
            if (left == 0 && Owed(sessionId, client) != null)
            {
                yield return SendModel(client, sessionId, (m, r) =>
                {
                    model = m;
                    modelAnswer = r;
                });
            }
            string goneLine = "session " + sessionId + " is no longer on the server, so its model is not sent; it stays on this device";
            if (model == ModelSend.SessionGone)
            {
                // What is given up is kept (_givenUp), as a later retry's line replaces the one below. A withdrawn scan's
                // record is gone already: the withdrawal speaks of it.
                PendingFinalize had = Pending.Find(sessionId);
                if (had != null) _givenUp.Whole(had, goneLine);
                Pending.Remove(sessionId, client.Address);
            }
            // Gone when the scan was withdrawn meanwhile, finalized from elsewhere, its session is not on the server, or the
            // changed copy of a finalized one was given up (PendingFinalize.NothingLeft).
            PendingFinalize pending = Pending.All().Find(p => p.SessionId == sessionId && p.Server == client.Address);
            // A newer copy kept while the model went up (KeepChangedModel) goes at the next try, and the finalize after it.
            // So does the finalize of a server the person has withdrawn from meanwhile (SendingAllowed).
            bool newer = model != ModelSend.Later && !string.IsNullOrEmpty(pending?.ModelFile);
            if (GaveUp(model) && !newer)
            {
                // Beside Stop's copy on the server, what is given up is a change to it.
                bool toCopy = changes || !string.IsNullOrEmpty(pending?.GlbFilename);
                // After a new Start "the scan's" would be read as the new one's, so the line names the scan.
                string line = run != _run && before != null
                    ? GivenUpModel(before, model, modelAnswer.Describe())
                    : GivenUpLine(toCopy ? "your changes" : "the scan's model", toCopy, model, modelAnswer.Describe());
                _givenUp.Model(sessionId, line);
                // Said before the finalize, which may take its whole time: a Start meanwhile would leave it unsaid.
                if (run == _run) SetStatus(line, sessionId);
            }
            // After a new Start that was cancelled, nothing else would draw what was just given up.
            if (run != _run && (GaveUp(model) || model == ModelSend.SessionGone)) ShowStatus();
            if (left > 0 || pending == null || model == ModelSend.Later || newer || !MaySend(client))
            {
                _sendingWaiting = false;
                TryEnded(client);
                if (run == _run && left > 0) SetStatus(WaitingLine(left, last));
                else if (run == _run && model == ModelSend.Later)
                {
                    // A finalized scan's change waits here too (KeepChangedModel), and the model of one finalized without any.
                    bool finalized = pending?.Named != null;
                    SetStatus((changes ? "your changes wait" : (finalized ? "" : "not finalized yet: ") + "the scan's model waits") +
                              " on this device for the server (" + modelAnswer.Describe() + "); the app sends " +
                              (changes ? "them " : finalized ? "it " : "it, and finalizes the scan, ") + WhenTaken(modelAnswer.Status));
                }
                else if (run == _run && model == ModelSend.SessionGone)
                {
                    LastFinalizeFailed = false;
                    SetStatus(goneLine, sessionId);
                }
                RetryIfAsked();
                yield break;
            }

            ApiResult result = default;
            string earlier = null;
            yield return client.FinalizeSession(sessionId, pending.FinalizeJson, r =>
            {
                result = r;
                // At once, not when this ends: a change kept while the earlier copy is deleted is one to a finalized scan.
                if (r.Ok && IsLastScan(sessionId)) LastFinalizeFailed = false;
            }, (copy, became, answer) => earlier = NoteReplaced(earlier, copy, became, answer));
            _sendingWaiting = false;
            TryEnded(client);
            RetryIfAsked();
            // A copy kept while the finalize, or the earlier copy's delete, was on its way stays owed, whatever the answer.
            bool more = Owed(sessionId, client) != null;
            // Refused, out of its tries or its session gone, the finalize is given up. Not once a withdrawal has taken the
            // record: it speaks of the scan then.
            bool recorded = !more && Pending.Find(sessionId) != null;
            PendingVerdict verdict = PendingVerdict.Done;
            bool tryAgain = !more && Settle(sessionId, result, out verdict);
            bool finalizeGivenUp = recorded && !tryAgain && !result.Ok;
            // A session that names a copy of the scan already goes on doing so.
            if (IsLastScan(sessionId)) LastFinalizeFailed = !result.Ok && !changes;
            string again = AtTheNextStart(client, tryAgain);
            if (run != _run)
            {
                // A new scan has started (or the scan is being withdrawn): its status line is not this one's. A finalize
                // given up is still kept and said, naming the scan, as nothing says it later.
                if (finalizeGivenUp)
                {
                    // With its model, if that was given up too: this line takes the model's place (GivenUpLines.Whole).
                    _givenUp.Whole(pending, (verdict == PendingVerdict.TryAgain ? GivenUpWhole(pending, 0)
                                                                               : NotFinalized(pending, result, verdict, false)) +
                                            WithoutIt(model, pending));
                    ShowStatus();
                }
                Debug.Log("[scan] session " + sessionId + (result.Ok ? " is finalized, what it kept on this device all on the server" + earlier
                                                                     : " is not finalized: " + result.Describe() + again));
                yield break;
            }
            // Said of a failed finalize too, as nothing says it later. Not with a copy kept since, which holds those changes.
            string givenUp = more || !GaveUp(model) ? ""
                           : changes ? "; the last of them " + NotSent(model, "stay")
                           : string.IsNullOrEmpty(pending.GlbFilename) ? "; the scan's model " + NotSent(model, "stays")
                           : "; your changes to it " + NotSent(model, "stay"); // Stop's copy is there
            string said;
            if (changes)
            {
                string these = more ? MoreWait : YourChanges;
                said = (result.Ok ? ChangesLine(these, earlier) : NotUpdated(these, result, again)) + givenUp + earlier;
            }
            else
            {
                int lost = _gate.Failed; // none of the scan's keyframes waits any more
                string waited = (_gate.Sent > sentBefore ? ", the last of them after waiting on this device" : "") +
                                (lost > 0 ? "; " + lost + (lost == 1 ? " keyframe" : " keyframes") + " could not be sent" : "") +
                                (model == ModelSend.Sent ? "; the scan's model went up after waiting on this device" : "");
                said = (result.Ok
                    ? "finalized: session " + sessionId + ", " + _gate.Sent + " keyframes sent" + waited
                    : "finalize failed: " + result.Describe() + again) + givenUp + earlier;
            }
            // Kept as other give-ups are: a later retry's line replaces the one for changes.
            if (finalizeGivenUp) _givenUp.Whole(pending, said);
            SetStatus(said, finalizeGivenUp || givenUp.Length > 0 ? sessionId : null); // the line states it
        }

        private const string YourChanges = "your changes";

        /// In place of YourChanges, when a newer copy was kept on the device while these went up (KeepChangedModel): it goes at
        /// the next try, and what is said of these is not true of it. Said first, as a phone cuts a long message short.
        private const string MoreWait = "your last changes are kept on this device, and go to the server next; those before them";

        /// What the status says when a changed copy with <paramref name="these"/> (YourChanges, MoreWait) is on the server and
        /// the finalize that names it failed, with <paramref name="again"/> for when it goes again (AtTheNextStart).
        private static string NotUpdated(string these, ApiResult result, string again) =>
            these + " are uploaded, but the session could not be updated: " + result.Describe() + again;

        /// What the status says of a failed finalize on <paramref name="client"/>'s server: when the app sends it again, or
        /// nothing unless it does. A launch asks only the server the settings name, which may be another one by now.
        private string AtTheNextStart(ScanServerClient client, bool tryAgain) =>
            !tryAgain ? "" : "; the app tries again when it next starts" + (client.Address == ServerAddress ? "" : ", pointed at that server");

        /// What the status says of an earlier copy that stays because the server does not have the one a finalize has just
        /// named (ReplacedCopy.NewerGone).
        private const string NewerCopyGone = "; the server no longer has the changed copy, so the earlier one stays";

        /// What the status says of <paramref name="these"/> (YourChanges, MoreWait), changes to a scan whose finalize landed,
        /// given what it says of the copy they replace (<paramref name="earlier"/>: NoteReplaced).
        private static string ChangesLine(string these, string earlier) =>
            these + (earlier == NewerCopyGone ? " are not in the scan" : " are saved in the scan");

        /// Whether <paramref name="model"/> says that the app gives the model up.
        private static bool GaveUp(ModelSend model) => model == ModelSend.GivenUp || model == ModelSend.Unreadable;

        /// What the status says of a model given up after naming it: where it is now, unless the device cannot read it.
        /// <paramref name="stay"/> is "stay" or "stays".
        private static string NotSent(ModelSend model, string stay) =>
            "could not be sent" + (model == ModelSend.Unreadable ? "" : ", and " + stay + " on this device");

        /// What the status says when a model is given up and leaves nothing to finalize: <paramref name="what"/> could not be
        /// sent, and <paramref name="why"/>. With <paramref name="changes"/>, the server has the scan as it was before them.
        private static string GivenUpLine(string what, bool changes, ModelSend model, string why) =>
            what + " could not be sent (" + why + ")" +
            (model == ModelSend.Unreadable ? "" : changes ? " and stay on this device" : " and stays on this device") +
            (changes ? "; the scan on the server stays as it was" : "");

        /// Notes what <paramref name="became"/> of a copy of a scan that a finalize replaced, with the answer to its
        /// <paramref name="delete"/> if one was sent (ScanServerClient.FinalizeSession). One that is gone is no longer listed
        /// for a withdrawal (SetLastCopy). Returns what the status says of those that stay, this one and what
        /// <paramref name="said"/> says of any before it; null while none does.
        private string NoteReplaced(string said, string copy, ReplacedCopy became, ApiResult delete)
        {
            if (became == ReplacedCopy.NewerGone) return NewerCopyGone;
            if (became == ReplacedCopy.NewerUnknown) return "; the server did not say whether it has the changed copy, so the earlier one stays";
            if (became == ReplacedCopy.Stays)
            {
                return said == null ? "; the earlier copy stays on the server too: delete it there if you do not need it"
                                    : "; earlier copies stay on the server too: delete them there if you do not need them";
            }
            if (PendingWithdrawalStore.Verdict(WithdrawnKind.Scan, delete.Ok, delete.Status, delete.Body) == DeleteVerdict.Done)
            {
                Unlist(copy);
                return said;
            }
            // That one goes by itself: what is said of another stays.
            if (delete.Status == 202) return said == null ? GoesAfterJobs : said == GoesAfterJobs ? AllGoAfterJobs : said;
            return "; " + (said == null ? "the earlier copy is" : "earlier copies are") + " still on the server (" + NotYet(delete) + ")";
        }

        /// What the status says of an earlier copy whose delete the server took and runs later (202), and of several.
        private const string GoesAfterJobs = "; the server deletes the earlier copy once the jobs using it have ended";
        private const string AllGoAfterJobs = "; the server deletes the earlier copies once the jobs using them have ended";

        /// What SendModel came to.
        private enum ModelSend
        {
            /// The session owes no model (any more): finalize it as its record says.
            Nothing,
            /// The server holds the model now.
            Sent,
            /// Not sent yet: it is tried again later, and the finalize waits for it.
            Later,
            /// The app gives it up: finalize without it, unless the session is finalized already (PendingFinalize.NothingLeft).
            /// It stays on the device.
            GivenUp,
            /// As GivenUp, for a model the device cannot read back.
            Unreadable,
            /// The session is not on the server, or was withdrawn: there is nothing to finalize.
            SessionGone,
        }

        /// Sends the model <paramref name="sessionId"/> owes (PendingFinalize.ModelFile) to <paramref name="client"/>'s
        /// server, so the finalize that follows can name it; an earlier copy the record named is replaced once that finalize
        /// lands (PendingFinalizeStore.TakeReplaced). The session is asked for first: a scan of a session the server no longer
        /// has, or one withdrawn, is not sent. A model the server will not take (ServerRefusesModel, or a 413 from something in
        /// front of it: AskAfterTooLarge), one that cannot be read, or one whose sends have failed in
        /// PendingFinalizeStore.MaxAttempts runs of the app, is given up and the session finalized without it, unless it is
        /// finalized already; its files stay on the device. A failure that counts as a try (5xx, 408, 429) counts once a run,
        /// so a server down for a while does not use up the tries, and each failed send puts the next one off for longer
        /// (BackOffModel).
        private IEnumerator SendModel(ScanServerClient client, string sessionId, Action<ModelSend, ApiResult> done)
        {
            if (Owed(sessionId, client) == null)
            {
                done(ModelSend.Nothing, default);
                yield break;
            }
            // One upload of a session's model at a time.
            if (_models == null || !_sendingModels.Add(sessionId))
            {
                done(ModelSend.Later, ApiResult.Refused(_models == null ? "the model cannot be read yet" : "it is being sent already"));
                yield break;
            }
            try
            {
                int stamp = client.TokenStamp;
                int run = _run;
                ApiResult found = default;
                yield return client.GetSession(sessionId, r => found = r);
                if (found.Ok && !ScanServer.IsSessionRecord(found.Body, sessionId))
                {
                    // Something else answers at the address (the web front's index.html, say): no model goes there.
                    found.Ok = false;
                    found.Error = "the reply is not the session's record: is this the Scan server's address?";
                }
                NoteSignIn(client, stamp, found);
                if (Withdrawn(client, sessionId) || ScanServer.IsSessionNotFound(found.Status, found.Body))
                {
                    done(ModelSend.SessionGone, found);
                    yield break;
                }
                // The server's own failure to answer this uses up a try as a failed send does (below): else nothing would
                // end a model whose session it cannot tell of, nor its scan's finalize.
                if (!found.Ok && run == _run && Owed(sessionId, client) != null &&
                    PendingFinalizeStore.Verdict(false, found.Status, found.Body) == PendingVerdict.TryAgain)
                {
                    BackOffModel(sessionId);
                    if (WasLastModelTry(sessionId))
                    {
                        done(ModelSend.GivenUp, found);
                        yield break;
                    }
                }
                // Not while a scan opens or records: its own keyframes go up then. Nor once what reads the model is gone.
                if (!found.Ok || _phase != Phase.Idle || _models == null || !MaySend(client))
                {
                    done(ModelSend.Later, found);
                    yield break;
                }
                PendingFinalize owed = Owed(sessionId, client);
                if (owed == null)
                {
                    done(ModelSend.Nothing, found);
                    yield break;
                }
                string model = owed.ModelFile;
                bool read = _models.TryRead(sessionId, model, out byte[] glb, out string sidecar) && glb != null && glb.Length > 0;
                if (!read || glb.LongLength > ScanServer.MaxScanBytes)
                {
                    string why = read ? "larger than the server takes" : "the copy on this device cannot be read";
                    Debug.LogWarning("[scan] the model " + model + " of session " + sessionId + " is given up: " + why);
                    ForgetModel(sessionId);
                    done(read ? ModelSend.GivenUp : ModelSend.Unreadable, ApiResult.Refused(why));
                    yield break;
                }
                ApiResult result = default;
                string stored = null;
                stamp = client.TokenStamp;
                run = _run;
                yield return client.UploadScan(glb, model, sidecar, (r, f) =>
                {
                    result = r;
                    stored = f;
                }, sessionId);
                NoteSignIn(client, stamp, result);
                if (Withdrawn(client, sessionId))
                {
                    // Withdrawn while it went up: as with a finisher's upload (Finalize).
                    if (!string.IsNullOrEmpty(stored))
                    {
                        yield return WithdrawLate(client, WithdrawnKind.Scan, stored, sessionId, "the scan uploaded as consent was withdrawn");
                    }
                    else yield return WithdrawLate(client, WithdrawnKind.Session, sessionId, sessionId, UnnamedUploadWhat);
                    done(ModelSend.SessionGone, result);
                    yield break;
                }
                if (result.Ok)
                {
                    ModelStored(client, sessionId, model, stored);
                    done(ModelSend.Sent, result);
                    yield break;
                }
                bool refused = ServerRefusesModel(result.Status, result.Body);
                if (!refused && result.Status == ScanServer.TooLarge)
                {
                    yield return AskAfterTooLarge(client, sessionId, (never, after) =>
                    {
                        refused = never;
                        if (RefusesSignIn(after.Status)) result = after; // the sign-in is what it waits for now
                    });
                }
                // A newer copy kept meanwhile (KeepChangedModel) is the one owed now: this answer says nothing of it.
                bool current = Owed(sessionId, client)?.ModelFile == model;
                if (current && refused)
                {
                    Debug.LogWarning("[scan] the server will not take the model of session " + sessionId + " (" + result.Describe() +
                                     "): it is given up, and stays on this device");
                    ForgetModel(sessionId);
                    done(ModelSend.GivenUp, result);
                    yield break;
                }
                // A new scan or a withdrawal cuts the upload off, which is no failure of the server's: no try is counted.
                if (!current || run != _run)
                {
                    done(ModelSend.Later, result);
                    yield break;
                }
                // A sign-in's refusal waits for the sign-in instead (AwaitsSignIn).
                if (!RefusesSignIn(result.Status)) BackOffModel(sessionId);
                // Whoever gave this answer, the server was there for this try (it answered for the session), so it counts.
                if (PendingFinalizeStore.FailedForNow(result.Status) && WasLastModelTry(sessionId))
                {
                    done(ModelSend.GivenUp, result);
                    yield break;
                }
                done(ModelSend.Later, result);
            }
            finally
            {
                _sendingModels.Remove(sessionId);
            }
        }

        /// Counts a failed try against the model <paramref name="sessionId"/> owes, one in a run of the app at most. True when
        /// that was its last one, and it is given up.
        private bool WasLastModelTry(string sessionId)
        {
            if (!_countedModelTries.Add(sessionId) || Pending.SettleModel(sessionId, DateTime.UtcNow)) return false;
            Debug.LogWarning("[scan] gave up sending the model of session " + sessionId + " after " + PendingFinalizeStore.MaxAttempts +
                             " failed tries: it stays on this device");
            return true;
        }

        /// The server holds the model <paramref name="model"/> of <paramref name="sessionId"/> as <paramref name="stored"/>: the
        /// pending record names it, the last scan's withdrawal deletes it by that name, and Models hears. A copy the record
        /// named before is replaced once a finalize names its successor (ScanServerClient.FinalizeSession). A record that owes
        /// a newer copy by now (KeepChangedModel) names this one too, until the newer one takes its place the same way.
        private void ModelStored(ScanServerClient client, string sessionId, string model, string stored)
        {
            PendingFinalize pending = Pending.Find(sessionId);
            if (pending != null && pending.Server == client.Address && !string.IsNullOrEmpty(pending.ModelFile))
            {
                if (!string.IsNullOrEmpty(pending.GlbFilename) && pending.GlbFilename != stored)
                {
                    pending.Replaced = new List<string>(pending.Replaced ?? new List<string>()) { pending.GlbFilename };
                }
                pending.GlbFilename = stored;
                if (pending.ModelFile == model)
                {
                    pending.ModelFile = null;
                    pending.Attempts = 0;
                    pending.SavedAtUtc = DateTime.UtcNow;
                }
                Pending.Put(pending);
            }
            _modelBackoff.Remove(sessionId);
            if (sessionId == _lastSessionId) SetLastCopy(stored);
            try
            {
                _models?.Uploaded(sessionId, model, stored);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        /// The pending record of <paramref name="sessionId"/> on <paramref name="client"/>'s server while its model waits on
        /// the device; null otherwise.
        private static PendingFinalize Owed(string sessionId, ScanServerClient client)
        {
            if (string.IsNullOrEmpty(sessionId) || client == null) return null;
            PendingFinalize pending = Pending.Find(sessionId);
            return client.CanResume(pending) && !string.IsNullOrEmpty(pending.ModelFile) ? pending : null;
        }

        /// The model owed for <paramref name="sessionId"/> is not sent any more: the session is finalized without it, unless
        /// it is finalized already. The model's files stay on the device.
        private static void ForgetModel(string sessionId) => Pending.ForgetModel(sessionId, DateTime.UtcNow);

        /// The server's own answer to a model's upload that it will not take it, however often it is sent
        /// (ScanServer.RefusesUpload): never a 404, which is no answer of that route's. A finisher uploads without asking for
        /// the session first, so a 413 in other words leaves its model owed, for SendModel to find out.
        private static bool ServerRefusesModel(long status, string body) => status != 404 && ScanServer.RefusesUpload(status, body);

        /// Whether the next send of <paramref name="sessionId"/>'s model is still some way off (BackOffModel).
        private bool BacksOff(string sessionId) =>
            sessionId != null && _modelBackoff.TryGetValue(sessionId, out var wait) && ActiveNow < wait.Next;

        /// Puts the next send of a model that failed off by twice the last wait, up to ModelBackoffIntervals of the idle
        /// tries' interval.
        private void BackOffModel(string sessionId)
        {
            _modelBackoff.TryGetValue(sessionId, out var wait);
            int failures = wait.Failures + 1;
            _modelBackoff[sessionId] = (failures, ActiveNow + RetryInterval * Math.Min(Math.Pow(2, failures), ModelBackoffIntervals));
        }

        /// Whether consent for <paramref name="sessionId"/> has been withdrawn: in this run, or with a delete still kept.
        private bool Withdrawn(ScanServerClient client, string sessionId) =>
            _withdrawnThisRun.Contains(sessionId) || Withdrawals.HasSession(sessionId, client.Address);

        /// When what waits is tried again, after an answer of <paramref name="status"/>.
        private static string WhenTaken(long status) => RefusesSignIn(status) ? "once the server takes your sign-in" : "when the server answers again";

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

        /// Keyframes whose upload failed, in the app's data folder, or a phone's internal storage (ScanFolders).
        private static string QueueFolder => QueueFolderForTests ?? ScanFolders.Queue;

        private KeyframeQueue Queue => _queue ?? (_queue = new KeyframeQueue(QueueFolder, folderMade: ExcludeFromBackup)
        {
            // What is held back from a server (SendingAllowed) takes none of another's room.
            SetAside = server => SendingAllowed != null && !SendingAllowed(server),
        });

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
                string problem = _local.Problem;
                _local = null;
                _sessionId = null;
                ReleaseFrames();
                _phase = Phase.Idle;
                Debug.Log("[scan] " + count + " poses kept on the device in " + folder);
                SetStatus(problem == null ? "the scan is kept on this headset"
                    : "the recording could not be written to the end (" + problem + "): is the device's storage full? What was written is kept.");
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
                int stamp = client.TokenStamp;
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
                // A model the server will not take is not sent again: the session is finalized without it.
                if (ServerRefusesModel(finish.UploadStatus, finish.UploadBody)) ForgetModel(sessionId);
                else if (string.IsNullOrEmpty(finish.GlbFilename) && finish.UploadStatus != 0)
                {
                    NoteSignIn(client, stamp, new ApiResult { Status = finish.UploadStatus });
                }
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

            if (string.IsNullOrEmpty(finish.GlbFilename) && client != null && client.IsUsable && Owed(sessionId, client) != null)
            {
                // The model waits on the device: the finalize that names it goes once the server has it (FinishWaiting while
                // the app runs, RetryPendingFinalizes at a later launch).
                Remember(sessionId, client, PendingStage.Finalizing, finish);
                _phase = Phase.Idle;
                LastFinalizeFailed = true;
                _nextWaitingTry = ActiveNow + RetryInterval;
                SetStatus("not finalized yet: " + (string.IsNullOrEmpty(finish.Status) ? "the scan's model was not uploaded" : finish.Status) +
                          "; the app sends the scan's model, and finalizes the scan, " + WhenTaken(finish.UploadStatus));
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
                                         AtTheNextStart(client, tryAgain));
        }

        /// Sends the last scan again with the changes made since Stop (TagBook.Resavable): the Finisher builds and uploads
        /// it anew, the session is finalized naming the new copy, and only then is the earlier copy deleted. A step that
        /// fails leaves the session as it was and the changes to be sent later (LastChangesWait): a model the server has not
        /// taken goes when it answers again, if the Finisher kept it (KeepModel), and a finalize that failed goes at the next
        /// launch. The earlier copy is deleted then too, but not more than PendingFinalizeStore.ReplaceMinutes after the
        /// change: the server goes on holding both. The change was made at <paramref name="changedAtUtc"/> (one that waited for
        /// an earlier resave), or now when that is null. What the server refuses for good is not sent again, and the scan stays
        /// as it was. An earlier copy that stays is remembered while the app runs, and a withdrawal of the scan deletes it
        /// too; one a later launch replaces is asked to go once, and stays on the server if that fails.
        public void ResaveScan(DateTime? changedAtUtc = null)
        {
            if (!CanResave) return;
            _resaving = true;
            _resaveChangedUtc = changedAtUtc ?? DateTime.UtcNow;
            _resaveKept = false;
            SetStatus("sending your changes: building the scan again");
            StartCoroutine(Resave(_run, _lastSessionId, _sessionClient ?? _client));
        }

        private IEnumerator Resave(int run, string sessionId, ScanServerClient client)
        {
            string previous = _lastGlbFilename;
            // The session's record from before this change, when it has one: it is not finalized yet (Stop's upload or finalize
            // did not land), or an earlier change to it is still to be sent or named. A finalized session with nothing left to
            // send has none, and is pending again only once its changed copy is on the device (KeepModel) or the server.
            PendingFinalize earlier = Pending.Find(sessionId);
            if (earlier != null && earlier.Server != client.Address) earlier = null;
            int stamp = client.TokenStamp;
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
                string why = string.IsNullOrEmpty(finish.Status) ? "" : ": " + finish.Status;
                if (ServerRefusesModel(finish.UploadStatus, finish.UploadBody))
                {
                    ForgetResavedCopy(sessionId, client, earlier);
                    // A model the session owed before is released with the changed copy, and one it was still to name is the
                    // last now: nothing else would finalize the session before the next launch, so it is finalized now, as
                    // Stop does.
                    PendingFinalize released = earlier == null ? null : Pending.Find(sessionId);
                    if (released != null && released.Server == client.Address && string.IsNullOrEmpty(released.ModelFile))
                    {
                        ApiResult answer = default;
                        string replaced = null;
                        yield return client.FinalizeSession(sessionId, released.FinalizeJson, r => answer = r,
                                                            (copy, became, deleted) => replaced = NoteReplaced(replaced, copy, became, deleted));
                        if (run != _run)
                        {
                            _resaving = false;
                            yield break;
                        }
                        bool tryAgain = Settle(sessionId, answer, out _);
                        LastFinalizeFailed = !answer.Ok && !released.HasChanges;
                        if (!answer.Ok)
                        {
                            why += (released.HasChanges ? "; the session could not be updated: " : "; the session is not finalized: ") +
                                   answer.Describe() + AtTheNextStart(client, tryAgain);
                        }
                        why += replaced;
                    }
                }
                _resaving = false;
                PendingFinalize owed = Owed(sessionId, client);
                if (owed != null)
                {
                    if (finish.UploadStatus != 0) NoteSignIn(client, stamp, new ApiResult { Status = finish.UploadStatus });
                    _nextWaitingTry = ActiveNow + RetryInterval;
                    why += (owed.ModelFile != earlier?.ModelFile ? "; the app sends them " : "; the app sends the scan's model ") +
                           WhenTaken(finish.UploadStatus);
                }
                SetStatus(NotInTheScan("the scan was not sent again" + why));
                yield break;
            }

            // The session is to name the new copy from here on, so the next launch finalizes it if this run cannot. The change
            // does not count as made now: the app may have been away for hours while the copy went up, and the copy it
            // replaces have been worked with on the server meanwhile.
            PendingFinalize again = PendingAgain(sessionId, client, _resaveChangedUtc);
            Pending.Put(again);
            Remember(sessionId, client, PendingStage.Finalizing, finish);
            // As Owe does, also for a copy the device could not keep: the newer one is up, so what was said given up of the
            // session no longer holds.
            _givenUp.Forget(sessionId);
            stamp = client.TokenStamp;
            ApiResult result = default;
            bool named = false;
            string left = null;
            yield return client.FinalizeSession(sessionId, ScanServer.FinalizeJson(finish.GlbFilename, finish.DetectionCount, finish.PoseCount), r =>
            {
                result = r;
                if (!r.Ok || run != _run) return;
                // At once, not when this ends: a withdrawal while the earlier copy is deleted deletes both by name.
                named = true;
                SetLastCopy(finish.GlbFilename);
                LastFinalizeFailed = false;
            }, (copy, became, answer) => left = NoteReplaced(left, copy, became, answer));
            if (run != _run)
            {
                _resaving = false;
                if (!named)
                {
                    yield return WithdrawLate(client, WithdrawnKind.Scan, finish.GlbFilename, sessionId, "the scan uploaded as consent was withdrawn");
                }
                yield break;
            }
            PendingVerdict verdict = PendingFinalizeStore.Verdict(result.Ok, result.Status, result.Body);
            bool gone = verdict == PendingVerdict.Gone;
            // The new copy stays, for the next launch to name, unless the server refuses that for good and has another copy
            // of the scan.
            if (!result.Ok && !gone && (string.IsNullOrEmpty(previous) || verdict != PendingVerdict.Refused))
            {
                SetLastCopy(finish.GlbFilename);
                NoteSignIn(client, stamp, result);
                bool tryAgain = Settle(sessionId, result, out _);
                // Finalized without a model before, the session names none of the scan's copies yet.
                if (!again.HasChanges) LastFinalizeFailed = true;
                _resaving = false;
                SetStatus(NotUpdated(YourChanges, result, AtTheNextStart(client, tryAgain)));
                yield break;
            }
            if (!result.Ok)
            {
                // No session names the new copy, so it goes, and the earlier copy stays as it was (it is the same one when the
                // server took the upload for a repeat). A session the server no longer has (deleted there) is not finalized
                // again either.
                if (gone)
                {
                    Pending.Remove(sessionId, client.Address);
                    LastFinalizeFailed = false;
                }
                else ForgetResavedCopy(sessionId, client, earlier);
                if (finish.GlbFilename != previous)
                {
                    // Before the delete: a withdrawal during it deletes what the device kept.
                    _models?.NotOnServer(sessionId);
                    yield return DeleteLateScan(run, client, finish.GlbFilename, "a changed copy the session could not name");
                    if (run != _run) yield break; // withdrawn meanwhile: that ended the resave, and what it says stays
                }
                _resaving = false;
                SetStatus(NotInTheScan(gone ? "session " + sessionId + " is no longer on the server, so its scan is not updated"
                                            : "the session could not be updated: " + result.Describe()));
                yield break;
            }

            _resaving = false;
            SetStatus(ChangesLine(YourChanges, left) + left);
        }

        /// What the status says when a resave has not put the changes in the scan, with <paramref name="why"/>: they are on the
        /// device only if its Finisher kept them (KeepModel), and in memory alone otherwise.
        private string NotInTheScan(string why) =>
            (_resaveKept ? "your changes are kept on this device, but " : "your changes are not saved yet, and ") + why;

        /// The copy of the last scan to name from now on is <paramref name="stored"/>. The one before it is listed, for a
        /// withdrawal of the scan to delete too, until it is known to be gone (Unlist).
        private void SetLastCopy(string stored)
        {
            if (!string.IsNullOrEmpty(_lastGlbFilename) && _lastGlbFilename != stored) _olderGlbs.Add((_lastSessionId, _lastGlbFilename));
            _lastGlbFilename = stored;
            Unlist(stored);
        }

        /// Takes <paramref name="name"/> off the copies a withdrawal deletes besides the current one: it is gone, or it is
        /// the current one.
        private void Unlist(string name) => _olderGlbs.RemoveAll(o => o.Name == name);

        /// A resave's copy the server will not take, or one the session could not name and that is not kept (Resave): the
        /// pending record goes back to the model it named before the resave (<paramref name="earlier"/>), owing none. A
        /// session with no record then (null), or with nothing left to do (PendingFinalize.NothingLeft), is finalized, and is
        /// not pending any more.
        private static void ForgetResavedCopy(string sessionId, ScanServerClient client, PendingFinalize earlier)
        {
            if (earlier == null)
            {
                Pending.Remove(sessionId, client.Address);
                return;
            }
            PendingFinalize now = Pending.Find(earlier.SessionId);
            // As it was: nothing of the resave is recorded.
            if (now == null || (now.GlbFilename == earlier.GlbFilename && now.ModelFile == earlier.ModelFile)) return;
            now.GlbFilename = earlier.GlbFilename;
            now.Replaced = earlier.Replaced;
            // The time and the count were the owed model's, not those of the copy the record names (PendingFinalizeStore.Release).
            now.ChangedAtUtc = string.IsNullOrEmpty(earlier.ModelFile) ? earlier.ChangedAtUtc : null;
            now.DetectionCount = string.IsNullOrEmpty(earlier.ModelFile) || string.IsNullOrEmpty(earlier.GlbFilename) ? earlier.DetectionCount : null;
            now.PoseCount = earlier.PoseCount;
            now.ModelFile = null;
            if (now.NothingLeft) Pending.Remove(now.SessionId, now.Server);
            else Pending.Put(now);
        }

        /// Deletes a copy a resave uploaded and then could not finalize the session to name: nothing names it, and the
        /// earlier copy stays the scan. Asked once; a withdrawal's deletes go through Withdrawals instead.
        private IEnumerator DeleteLateScan(int run, ScanServerClient client, string glbFilename, string uploadedAs)
        {
            ApiResult result = default;
            yield return client.DeleteScan(glbFilename, r => result = r);
            DeleteVerdict verdict = PendingWithdrawalStore.Verdict(WithdrawnKind.Scan, result.Ok, result.Status, result.Body);
            if (verdict == DeleteVerdict.Done) Debug.Log("[scan] the scan uploaded as " + uploadedAs + " is deleted on the server");
            // Withdrawn meanwhile: the session's delete takes this copy too, and what the withdrawal says stays.
            else if (run != _run) Debug.Log("[scan] the scan uploaded as " + uploadedAs + " was not deleted by its name: " + NotYet(result));
            else SetStatus("the scan uploaded as " + uploadedAs + " was not deleted: " + NotYet(result));
        }

        /// Deletes the withdrawn session's frames, and the scans made from it, on <paramref name="client"/>: the server the
        /// session ran on. WithdrawConsent kept each delete (Withdrawals); this asks for each once and says how it went, and
        /// ConfirmWithdrawals asks again for what the server did not confirm. Only a delete the delete route itself confirmed
        /// is said to be done.
        private IEnumerator Delete(int run, string sessionId, bool local, string glbFilename, ScanServerClient client)
        {
            if (!string.IsNullOrEmpty(sessionId))
            {
                if (local)
                {
                    _local?.End(_profile.DeviceId);
                    string folder = _local != null ? _local.Folder : SessionFolder(sessionId);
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
                    yield return SendDeletes(client, DeletesFor(client).FindAll(d => d.SessionId == sessionId), round);
                    // Every delete still kept, those included that may not be asked for as another sign-in is in use now.
                    List<PendingDelete> left = Withdrawals.On(client.Address).FindAll(d => d.SessionId == sessionId);
                    bool waits = left.Count > 0;
                    if (round.Refused.Count > 0)
                    {
                        SetStatus(Refusal(round) + (waits ? "; the app asks again for the rest" : ""));
                    }
                    else if (waits && !client.OwnerCurrent)
                    {
                        SetStatus("consent withdrawn: nothing more is sent, but " +
                                  (round.Asked == 0 ? "nothing of this scan is deleted on the Scan server yet"
                                                    : "the Scan server has not confirmed yet that this scan is deleted") +
                                  ". The app asks for the delete once " + ScanQueueOwner.Returns(client.QueueOwner));
                    }
                    else if (waits)
                    {
                        SetStatus("consent withdrawn: nothing more is sent, but the server has not confirmed the delete yet, so the app asks " +
                                  "again " + WhenAsked(client, left) + ". Last answer: " + NotYet(round.Last));
                    }
                    else if (_framesOnlySessions.Contains(sessionId))
                    {
                        SetStatus(FramesOnlyLine(round.ScansConfirmed > 0));
                    }
                    else if (!_deletedSessions.Contains(sessionId))
                    {
                        SetStatus("consent withdrawn: nothing more is sent, but the server did not confirm that this scan is deleted");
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
            ShowStatus(); // with what was given up while this one was being withdrawn
        }

        /// What is said of a withdrawal whose session delete deleted the frames and did not say whether a model made from
        /// them is left (DeleteVerdict.FramesOnly): <paramref name="scanDeleted"/> when the uploaded scan was confirmed
        /// deleted by its name.
        private static string FramesOnlyLine(bool scanDeleted) =>
            scanDeleted
                ? "consent withdrawn: the session's frames and its uploaded model are deleted on the server; this server is " +
                  "too old to say whether another model made from them is left"
                : "consent withdrawn: the session's frames are deleted on the server; this server is too old to say whether a " +
                  "model made from them is left";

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
            yield return SendDeletes(client, DeletesFor(client).FindAll(d => d.Kind == kind && d.Name == name), round);
            // A scan deleted by its name is gone, whatever its session's delete left unsaid (SendDeletes).
            if (kind == WithdrawnKind.Session && round.FramesOnly > 0) SetStatus("the server is too old to say whether " + what + " is gone");
            else if (round.Confirmed > 0) Debug.Log("[scan] " + what + " is deleted on the server");
            else if (round.Refused.Count > 0) SetStatus(Refusal(round));
            else if (!client.OwnerCurrent)
            {
                SetStatus("the server has not confirmed yet that " + what + " is gone. The app asks for the delete once " +
                          ScanQueueOwner.Returns(client.QueueOwner));
            }
            else SetStatus("the server has not confirmed yet that " + what + " is gone, so the app asks again " +
                           WhenAsked(client, DeletesFor(client).FindAll(d => d.Kind == kind && d.Name == name)) +
                           ". Last answer: " + NotYet(round.Last));
            ConfirmWithdrawals(client, true);
        }

        /// When the app asks <paramref name="client"/>'s server, which a withdrawn scan ran on, again for
        /// <paramref name="deletes"/> (PendingWithdrawalStore.WhenAsked): the settings may name another server by now. Said
        /// where it then goes on asking (ConfirmWithdrawals).
        private string WhenAsked(ScanServerClient client, List<PendingDelete> deletes) =>
            PendingWithdrawalStore.WhenAsked(deletes, client.Address, _client != null ? _client.Address : null, true);

        /// Keeps a withdrawal's delete of <paramref name="name"/> on <paramref name="client"/>'s server until the server
        /// confirms it.
        private static void KeepDelete(ScanServerClient client, WithdrawnKind kind, string name, string sessionId)
        {
            var delete = new PendingDelete { Kind = kind, Name = name, Server = client.Address, Owner = client.QueueOwner, SessionId = sessionId, SavedAtUtc = DateTime.UtcNow };
            foreach (PendingDelete dropped in Withdrawals.Put(delete))
            {
                Debug.LogWarning("[scan] more withdrawals wait than the app keeps (" + PendingWithdrawalStore.MaxDeletes + "), so it no longer asks " +
                                 dropped.Server + " to delete " + dropped.Name);
            }
        }

        /// What a round of a withdrawal's deletes came to (SendDeletes).
        private sealed class DeleteRound
        {
            /// Uploaded scans the server confirmed deleted (the delete route's own 200 or 404).
            public int ScansConfirmed;
            /// Sessions whose frames the server confirmed deleted.
            public int SessionsConfirmed;
            /// The sessions among them whose server did not say whether a model made from them is left (FramesOnly), and
            /// the deletes of such a session confirmed later (_framesOnlySessions).
            public int FramesOnly;
            /// The sessions among them opened for a cancelled start, which held no frame (_unusedSessions).
            public int Unused;
            /// The last answer that did not confirm a delete.
            public ApiResult Last;
            /// The deletes the server refused, as the status names them. They are not asked again.
            public readonly List<string> Refused = new List<string>();
            /// The deletes that were sent, whatever came back. Not one stopped on the device (ApiResult.Unsent).
            public int Asked;

            public int Confirmed => ScansConfirmed + SessionsConfirmed;
        }

        /// Asks <paramref name="client"/>'s server once for each of <paramref name="deletes"/>, in their order, and keeps what
        /// each answer means (Withdrawals). One that gets no answer ends the round: the server is not reached, and each of
        /// the rest would wait out its timeout for nothing. Those that would wait for the person (AskedLater) have not been
        /// asked then, so they count as not answered, and the next round asks for them too (Due).
        private IEnumerator SendDeletes(ScanServerClient client, List<PendingDelete> deletes, DeleteRound round)
        {
            for (int i = 0; i < deletes.Count; i++)
            {
                PendingDelete delete = deletes[i];
                ApiResult result = default;
                if (delete.Kind == WithdrawnKind.Scan) yield return client.DeleteScan(delete.Name, r => result = r);
                // With the scans made from the session: one stored after its upload's reply was lost has no name to ask for.
                else yield return client.DeleteSession(delete.Name, r => result = r, withScans: true);
                if (!result.Unsent) round.Asked++;
                DeleteVerdict verdict = PendingWithdrawalStore.Verdict(delete.Kind, result.Ok, result.Status, result.Body);
                // No frame went to a cancelled start's session, so no model can be made from it: its frames are all of it.
                bool unused = delete.Kind == WithdrawnKind.Session && _unusedSessions.Contains(delete.Name);
                if (unused && verdict == DeleteVerdict.FramesOnly) verdict = DeleteVerdict.Done;
                Withdrawals.Settle(delete, verdict, result.Status);
                if (verdict == DeleteVerdict.Done)
                {
                    if (delete.Kind == WithdrawnKind.Scan) round.ScansConfirmed++;
                    else
                    {
                        round.SessionsConfirmed++;
                        _deletedSessions.Add(delete.Name);
                    }
                    if (unused) round.Unused++;
                    // The session's delete left unsaid whether a model is left, and that still holds.
                    if (delete.ModelMayBeLeft || _framesOnlySessions.Contains(delete.SessionId)) round.FramesOnly++;
                }
                else if (verdict == DeleteVerdict.FramesOnly)
                {
                    // In this run by this set, and after a restart by the mark on the session's other deletes.
                    _framesOnlySessions.Add(delete.SessionId);
                    Withdrawals.MarkModelMayBeLeft(delete.SessionId, client.Address);
                    round.SessionsConfirmed++;
                    round.FramesOnly++;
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
                bool cut = result.Status <= 0;
                for (int rest = i + 1; cut && rest < deletes.Count; rest++)
                {
                    if (PendingWithdrawalStore.AskedLater(deletes[rest])) Withdrawals.Settle(deletes[rest], DeleteVerdict.TryAgain, 0);
                }
                Changed?.Invoke();
                if (cut) yield break;
            }
        }

        /// Asks <paramref name="client"/>'s server again, with a growing wait (PendingWithdrawalStore.RetrySeconds), for the
        /// deletes withdrawals left unconfirmed there, until it has confirmed them all: 202 until the jobs using the scan
        /// have ended, then 404. Configure asks at once (a launch), and so do a server set in Settings (SetClient), a
        /// sign-in (RetryPendingNow) and the app coming back to the foreground, with <paramref name="everyOne"/>; a
        /// withdrawal that has just asked starts it with the wait. A delete that waits for a sign-in is asked only at once
        /// (PendingWithdrawalStore.AskedLater): asked again and again, its 401 could open the sign-in page every minute, over
        /// a scan. So is one answered by something other than the delete itself, which would only be answered so again. One
        /// loop runs per server: with <paramref name="everyOne"/> while it runs, its wait ends, and its next round asks for
        /// those too.
        private void ConfirmWithdrawals(ScanServerClient client, bool askedJustNow = false, bool everyOne = false)
        {
            if (client == null || !client.IsUsable || !isActiveAndEnabled) return;
            string server = client.Address;
            if (DeletesFor(client).Count == 0) return;
            if (_confirming.ContainsKey(server))
            {
                if (everyOne) _askEveryOne.Add(server);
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
                    if (Due(client, round, _askEveryOne.Contains(server)).Count == 0) break;
                    double until = Time.realtimeSinceStartupAsDouble + PendingWithdrawalStore.RetrySeconds(round - 1);
                    while (Time.realtimeSinceStartupAsDouble < until && !_askEveryOne.Contains(server)) yield return null;
                }
                List<PendingDelete> due = Due(client, round, _askEveryOne.Remove(server));
                if (due.Count == 0) break;
                yield return SendDeletes(client, due, confirmed);
            }
            _confirming.Remove(server);
            _askEveryOne.Remove(server);
            if (!client.OwnerCurrent && _client != null && _client != client && _client.Address == server)
                ConfirmWithdrawals(_client, everyOne: true);
            if (Withdrawals.On(server).Exists(d => MayAsk(client, d)))
            {
                Debug.Log("[scan] a withdrawal's deletes on " + server + " wait for a sign-in, or were answered by something other " +
                          "than the delete itself: the app asks again when it is back in the foreground, when the person signs in, " +
                          "when it next starts, or when it is pointed at that server again");
            }
            else if (confirmed.Confirmed > 0 && confirmed.Refused.Count == 0)
            {
                // A cancelled start's session held no frame, so what is said of its delete speaks of no scan.
                if (confirmed.Confirmed == confirmed.Unused)
                {
                    ReportRetry("the server confirms now that the session opened for the cancelled scan is deleted");
                }
                else if (confirmed.FramesOnly > 0)
                {
                    ReportRetry(FramesOnlyLine(confirmed.ScansConfirmed > 0));
                }
                else
                {
                    int sessions = confirmed.SessionsConfirmed - confirmed.Unused;
                    string what = confirmed.ScansConfirmed == 0 ? "frames are" : sessions == 0 ? "model is" : "frames and model are";
                    ReportRetry("consent withdrawn: the server confirms now that the withdrawn scan's " + what + " deleted");
                }
            }
            if (confirmed.Refused.Count > 0) ReportRetry(Refusal(confirmed));
            Changed?.Invoke();
        }

        // A withdrawal can outlive its original session and its queued photos. It still belongs to that account.
        private static List<PendingDelete> DeletesFor(ScanServerClient client) =>
            client.OwnerCurrent ? Withdrawals.On(client.Address).FindAll(d => MayAsk(client, d)) : new List<PendingDelete>();

        /// Whether <paramref name="client"/>, with its sign-in in use, asks its server for <paramref name="delete"/>, kept there:
        /// its own, one it takes over (ScanServerClient.Owns), or one kept before deletes noted an owner. Nobody else would ask
        /// for such a one. The server deletes a scan only for a sign-in that may, so it refuses the others, and the delete stays.
        private static bool MayAsk(ScanServerClient client, PendingDelete delete) => string.IsNullOrEmpty(delete.Owner) || client.Owns(delete.Owner);

        /// The deletes for <paramref name="client"/> to ask for in round <paramref name="round"/>: every one in the first, and
        /// with <paramref name="everyOne"/>, else those that neither wait for a sign-in nor were answered by something other
        /// than the delete itself (PendingWithdrawalStore.AskedLater).
        private static List<PendingDelete> Due(ScanServerClient client, int round, bool everyOne)
        {
            List<PendingDelete> due = DeletesFor(client);
            if (round > 0 && !everyOne) due.RemoveAll(PendingWithdrawalStore.AskedLater);
            return due;
        }

        /// Why the server has not confirmed a delete, from its last answer.
        private static string NotYet(ApiResult result)
        {
            if (result.Status == 202) return "HTTP 202: it deletes them once the jobs using them have ended";
            if (result.Ok || result.Status == 404 ||
                PendingWithdrawalStore.Verdict(WithdrawnKind.Scan, false, result.Status, result.Body) == DeleteVerdict.Unconfirmed)
            {
                return "an answer that was not the delete's own (HTTP " + result.Status + "): the server may be too old to delete " +
                       "it, or something else answers at its address";
            }
            return result.Describe();
        }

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
                _trackedPose = false;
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
            // So are a withdrawal's deletes, those included that are not asked for over and over. A withdrawal still running
            // asks for its own, once the scan's upload has ended (Delete).
            if (_phase != Phase.Withdrawing) ConfirmWithdrawals(_client, everyOne: true);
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
        /// Tests only: a keyframe that reaches its upload now, as one whose depth map was read meanwhile does
        /// (UploadWithDepth, which needs a headset).
        internal IEnumerator UploadForTests(string sessionId, int index, byte[] jpeg, string meta) =>
            Upload(sessionId, index, jpeg, meta);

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

        /// The settings key (PlayerPrefs on a device) that holds the sessions a finalize is still to be sent for.
        internal const string PendingFinalizeKey = "Companion.Capture.PendingFinalize";

        /// The sessions this app opened and has not finalized, and those whose scan has changed since, in the settings store
        /// as it is at each call: PlayerPrefs on a device, memory in tests.
        internal static readonly PendingFinalizeStore Pending = new PendingFinalizeStore(
            () => ConfigOverrides.Store.GetString(PendingFinalizeKey),
            text =>
            {
                ISettingsStore store = ConfigOverrides.Store;
                if (string.IsNullOrEmpty(text)) store.DeleteKey(PendingFinalizeKey);
                else store.SetString(PendingFinalizeKey, text);
                store.Save();
            },
            (server, id) => new KeyframeQueue(QueueFolder).HasFrameFiles(server, id));

        /// The settings key (PlayerPrefs on a device) that holds the scans with nothing left to send that Withdraw can still
        /// delete.
        internal const string WithdrawableKey = "Companion.Capture.Withdrawable";

        /// The scans with nothing left to send that Withdraw can still delete on their server, also after a restart: each until
        /// it is withdrawn, or another scan of the same sign-in records (BeginRecording). Kept as Pending's are, with nothing to
        /// send in them.
        internal static readonly PendingFinalizeStore Withdrawable = new PendingFinalizeStore(
            () => ConfigOverrides.Store.GetString(WithdrawableKey),
            text =>
            {
                ISettingsStore store = ConfigOverrides.Store;
                if (string.IsNullOrEmpty(text)) store.DeleteKey(WithdrawableKey);
                else store.SetString(WithdrawableKey, text);
                store.Save();
            });

        /// Keeps <paramref name="scan"/>, a pending record about to go, in Withdrawable: its frames are on its server, and so is
        /// the copy <paramref name="named"/>, if any. Null, or a scan withdrawn meanwhile: nothing is kept.
        internal static void KeepWithdrawable(PendingFinalize scan, string named)
        {
            if (scan == null || Withdrawals.HasSession(scan.SessionId, scan.Server)) return;
            // Full, the oldest makes room, whosever it is: Withdraw is for the last scan first.
            List<PendingFinalize> kept = Withdrawable.All();
            if (kept.Count >= PendingFinalizeStore.MaxScans && !kept.Exists(s => s.SessionId == scan.SessionId))
            {
                Withdrawable.Remove(kept[0].SessionId);
            }
            List<string> copies = scan.Copies;
            Withdrawable.Put(new PendingFinalize
            {
                SessionId = scan.SessionId, Server = scan.Server, Owner = scan.Owner, Stage = PendingStage.Finalizing, GlbFilename = named,
                Replaced = copies.FindAll(copy => copy != named), StartedAtUtc = scan.StartedAtUtc, SavedAtUtc = scan.SavedAtUtc,
            });
        }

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
        /// keyframes wait on the device. What <paramref name="finish"/> leaves unsaid stays as recorded before, a model
        /// still owed among it, until <paramref name="finish"/> names a model the server holds.
        private void Remember(string sessionId, ScanServerClient client, PendingStage stage, ScanFinish finish)
        {
            if (string.IsNullOrEmpty(sessionId) || client == null || !client.IsUsable) return;
            PendingFinalize earlier = Pending.Find(sessionId);
            if (earlier != null && earlier.Server != client.Address) earlier = null;
            // A copy the record named gives way to a new one once a finalize lands (FinalizeSession).
            List<string> replaced = earlier?.Replaced;
            if (!string.IsNullOrEmpty(finish.GlbFilename) && !string.IsNullOrEmpty(earlier?.GlbFilename) &&
                earlier.GlbFilename != finish.GlbFilename)
            {
                replaced = new List<string>(replaced ?? new List<string>()) { earlier.GlbFilename };
            }
            Pending.Put(new PendingFinalize
            {
                SessionId = sessionId,
                Server = client.Address,
                Owner = client.QueueOwner,
                Stage = stage,
                GlbFilename = finish.GlbFilename ?? earlier?.GlbFilename,
                Replaced = replaced,
                ChangedAtUtc = earlier?.ChangedAtUtc,
                Named = earlier?.Named,
                ModelFile = string.IsNullOrEmpty(finish.GlbFilename) ? earlier?.ModelFile : null,
                DetectionCount = finish.DetectionCount ?? earlier?.DetectionCount,
                PoseCount = finish.PoseCount ?? earlier?.PoseCount,
                StartedAtUtc = earlier?.StartedAtUtc ?? DateTime.UtcNow,
                SavedAtUtc = DateTime.UtcNow,
                QueuedFrames = Queue.Count(client.Address, sessionId),
            });
        }

        /// Settles the pending record of a finalize that was answered (PendingFinalizeStore.Verdict). True when it is kept, to
        /// be sent again at the next launch.
        private static bool Settle(string sessionId, ApiResult result, out PendingVerdict verdict)
        {
            verdict = PendingFinalizeStore.Verdict(result.Ok, result.Status, result.Body);
            PendingFinalize scan = Pending.Find(sessionId);
            bool kept = Pending.Settle(sessionId, verdict);
            // Given up, but the server has its frames.
            if (!kept && verdict != PendingVerdict.Gone) KeepWithdrawable(scan, scan?.GlbFilename);
            return kept;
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
            _modelBackoff.Clear(); // a sign-in may be what a model's sends waited for
            ConfirmWithdrawals(_client, everyOne: true);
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
        /// trying what waits on the device again), only the sessions with keyframes or a model waiting are tried, so the
        /// others' finalizes are sent no more often than before.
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
        /// What waits for this server is sent before any of it is given up (GaveUpWaiting, GaveUpAfterKeyframeTries).
        private IEnumerator RetryPending(ScanServerClient client, bool onlyWaiting)
        {
            TryStarted(client);
            int run = _run;
            // A withdrawn session is never finalized, whatever record was left of it: the record goes here, and the
            // keyframes it kept on this device with the others nothing waits to finalize, below.
            foreach (PendingFinalize scan in Pending.All())
            {
                if (!client.OwnerCurrent || !client.Owns(scan.Owner)) continue;
                if (Withdrawals.HasSession(scan.SessionId, scan.Server)) Pending.Remove(scan.SessionId, scan.Server);
            }
            if (!onlyWaiting) SayWhatWaits(client);
            // What waits for a server that may not be sent to (SendingAllowed) is not given up for its age meanwhile.
            Func<string, bool> allowed = SendingAllowed;
            if (allowed != null) Pending.Defer(server => !allowed(server), DateTime.UtcNow);
            var modelsGivenUp = new List<PendingFinalize>();
            // What is given up is said at once and kept (SayGivenUp), as this try may not come to it again and no later one
            // knows of it.
            bool Own(PendingFinalize scan) => client.OwnerCurrent && client.Owns(scan.Owner);
            bool heldMayEnd = HeldMayEnd == null || HeldMayEnd();
            List<PendingFinalize> droppedScans = Pending.Prune(DateTime.UtcNow, client.Address, modelsGivenUp, Own,
                scan => heldMayEnd && client.OwnerCurrent && !Own(scan) && scan.SessionId != _sessionId && scan.SessionId != _lastSessionId);
            foreach (PendingFinalize dropped in droppedScans)
            {
                int deleted = Queue.RemoveSession(dropped.Server, dropped.SessionId);
                KeepWithdrawable(dropped, dropped.GlbFilename);
                Debug.LogWarning("[scan] gave up finalizing session " + dropped.SessionId + " on " + dropped.Server + ": " +
                                 (dropped.Attempts >= PendingFinalizeStore.MaxAttempts
                                     ? "the server failed " + dropped.Attempts + " tries"
                                     : "it waited " + PendingFinalizeStore.MaxUnansweredDays +
                                       " days for a server or a sign-in the app does not use") +
                                 (deleted > 0 ? "; the " + deleted + " keyframes it kept on this device are deleted" : ""));
                _givenUp.Whole(dropped, Own(dropped) ? GivenUpWhole(dropped, deleted) : GivenUpHeld(deleted));
            }
            foreach (PendingFinalize scan in modelsGivenUp)
            {
                Debug.LogWarning("[scan] gave up sending the model of session " + scan.SessionId + " on " + scan.Server +
                                 " (it waited too long or failed too often): it stays on this device, and the session is finalized " +
                                 "without it unless it is already");
                _givenUp.Model(scan.SessionId, Own(scan) ? GivenUpModel(scan, ModelSend.GivenUp, WaitedTooLong) : GivenUpHeldModel);
            }
            if (droppedScans.Count + modelsGivenUp.Count > 0) SayGivenUp();
            // The keyframes of a scan that nothing waits to finalize any more (withdrawn, finalized from elsewhere, or
            // dropped from the record, on whichever server) can never count: they are deleted.
            List<PendingFinalize> pending = Pending.All();
            int orphaned = Queue.RemoveSessionsExcept((server, id) =>
                id == _sessionId || id == _lastSessionId || pending.Exists(p => p.SessionId == id && p.Server == server));
            if (orphaned > 0) Debug.Log("[scan] deleted " + orphaned + " keyframes kept on this device for scans nothing waits to finalize");
            _waitingOnDevice = Queue.Count();

            foreach (PendingFinalize scan in Pending.All())
            {
                // The server refused a keyframe for want of a sign-in, with the token it would get now: the others would be
                // refused too, and each refusal opens the app's sign-in page again. They wait for a sign-in.
                if (AwaitsSignIn(client)) break;
                // This run's own sessions are finalized by Stop, and its last one's waiting keyframes sent while it is idle.
                if (!client.CanResume(scan) || scan.SessionId == _sessionId || scan.SessionId == _lastSessionId) continue;
                // A withdrawn session is never finalized, whatever record was left of it, nor its keyframes kept on the
                // device sent; one finalized or withdrawn since the list was read is not sent either.
                if (Withdrawals.HasSession(scan.SessionId, scan.Server))
                {
                    Pending.Remove(scan.SessionId, scan.Server);
                    Queue.RemoveSession(scan.Server, scan.SessionId);
                    _waitingOnDevice = Queue.Count();
                }
                // As it is now: the turns before this one yielded, and the record may have changed meanwhile.
                PendingFinalize now = Pending.Find(scan.SessionId);
                if (!client.CanResume(now)) continue;
                ModelSend model = modelsGivenUp.Exists(s => s.SessionId == scan.SessionId) ? ModelSend.GivenUp : ModelSend.Nothing;
                int waiting = Queue.Count(scan.Server, scan.SessionId);
                if (waiting < now.QueuedFrames)
                {
                    // Fewer wait than the record says, their files gone (a restored backup leaves them out): what follows
                    // has all its tries.
                    NoteWaiting(client, scan.SessionId);
                    now = Pending.Find(scan.SessionId);
                    if (now == null) continue;
                }
                bool owes = !string.IsNullOrEmpty(now.ModelFile);
                if (onlyWaiting && waiting == 0 && !owes) continue;
                // Only while the capture is idle: a scan that is opening or recording sends its own keyframes then (a retry
                // that follows a change of server can begin while one does). These wait for an idle try, and those of a
                // server that may not be sent to (SendingAllowed) wait on the device.
                if ((waiting > 0 || owes) && (_phase != Phase.Idle || !MaySend(client))) continue;
                if (waiting > 0)
                {
                    // Its keyframes kept on the device go up first: the server counts the keyframes it holds when it finalizes.
                    int left = 0, lost = 0;
                    ApiResult last = default;
                    yield return SendWaiting(run, client, scan.SessionId, false, (l, r) =>
                    {
                        left = l;
                        last = r;
                    }, () => lost++);
                    if (lost > 0 && !Withdrawn(client, scan.SessionId))
                    {
                        // Refused or unreadable, and deleted: nothing else says it.
                        _givenUp.Lost(scan.SessionId, lost);
                        SayGivenUp();
                    }
                    if (Withdrawn(client, scan.SessionId)) continue; // meanwhile: what the withdrawal says stays
                    if (left > 0)
                    {
                        // As it is now: it is not as old once some of its keyframes have gone up (SetQueued).
                        PendingFinalize still = Pending.Find(scan.SessionId);
                        if (run == _run && still != null &&
                            (GaveUpAfterKeyframeTries(still, last) || GaveUpWaiting(still, last, ofKeyframes: true)))
                        {
                            SayGivenUp();
                            if (string.IsNullOrEmpty(still.ModelFile)) continue;
                            model = ModelSend.GivenUp; // its keyframes wait on
                        }
                        ReportRetry("a scan from last time (session " + scan.SessionId + ") is not finalized yet: " + left +
                                    (left == 1 ? " keyframe waits" : " keyframes wait") + " on this device for the server (" +
                                    (run != _run ? "left for later" : last.Describe()) + ")" + WithoutIt(model, now),
                                    GaveUp(model) ? scan.SessionId : null);
                        continue;
                    }
                }
                now = Pending.Find(scan.SessionId);
                if (now == null) continue; // forgotten meanwhile
                // The session names a copy of the scan already: only changes to it are sent here.
                bool changes = now.HasChanges;
                if (!string.IsNullOrEmpty(now.ModelFile))
                {
                    // Sent once the app can read it (Models), the upload of it on its way has ended, and its next send is
                    // due (BackOffModel). Not while a resave uploads: the client's one upload slot is its, so a
                    // withdrawal would no longer cancel or wait for it.
                    if (_models == null || _sendingModels.Contains(scan.SessionId) || _resaving || BacksOff(scan.SessionId)) continue;
                    ApiResult answer = default;
                    yield return SendModel(client, scan.SessionId, (m, r) =>
                    {
                        model = m;
                        answer = r;
                    });
                    if (model == ModelSend.SessionGone)
                    {
                        Pending.Remove(scan.SessionId, scan.Server);
                        Queue.RemoveSession(scan.Server, scan.SessionId);
                        _waitingOnDevice = Queue.Count();
                        // Withdrawn meanwhile: what the withdrawal says stays.
                        if (Withdrawn(client, scan.SessionId)) continue;
                        string unsent = LastTime(now) + " could not be sent, as " + NoLongerThere + "; " +
                                        (changes ? "they stay" : "it stays") + " on this device";
                        _givenUp.Whole(now, unsent);
                        SayGivenUp();
                        ReportRetry(unsent, scan.SessionId);
                        continue;
                    }
                    if (model == ModelSend.Later)
                    {
                        PendingFinalize still = Owed(scan.SessionId, client);
                        if (run != _run || still == null || !GaveUpWaiting(still, answer))
                        {
                            ReportRetry(LastTime(now) + (changes ? " still wait" : " still waits") + " on this device for the server (" +
                                        answer.Describe() + "); the app sends " + (changes ? "them " : "it ") + WhenTaken(answer.Status));
                            continue;
                        }
                        model = ModelSend.GivenUp;
                    }
                    // Refused, unreadable or out of its tries (SendModel).
                    else if (GaveUp(model)) _givenUp.Model(scan.SessionId, GivenUpModel(now, model, answer.Describe()));
                    if (GaveUp(model)) SayGivenUp(); // before the finalize goes out, which may take a while
                    now = Pending.Find(scan.SessionId);
                    // Given up with nothing left to finalize (PendingFinalize.NothingLeft), or forgotten meanwhile.
                    if (now == null) continue;
                    // A newer copy kept meanwhile goes at the next try, and the finalize after it.
                    if (!string.IsNullOrEmpty(now.ModelFile)) continue;
                }
                // Nor does a finalize go to a server that may not be sent to (SendingAllowed): its record stays.
                if (!MaySend(client) || !client.CanResume(now)) continue;
                ApiResult result = default;
                string earlier = null;
                yield return client.FinalizeSession(scan.SessionId, now.FinalizeJson, r => result = r,
                                                    (copy, became, deleted) => earlier = NoteReplaced(earlier, copy, became, deleted));
                if (Withdrawn(client, scan.SessionId)) continue;
                if (result.Ok)
                {
                    // The client has forgotten the session already: a finalize that lands leaves nothing pending.
                    ReportRetry((changes
                        ? "the changes to a scan from last time are " + (earlier == NewerCopyGone ? "not in it" : "saved now") + ": session " + scan.SessionId
                        : now.Stage == PendingStage.Recording && !string.IsNullOrEmpty(now.GlbFilename)
                        ? "a walk cut off last time is saved as a scan now: session " + scan.SessionId
                        : "a scan from last time is finalized now: session " + scan.SessionId +
                          (now.Stage == PendingStage.Finishing && string.IsNullOrEmpty(now.GlbFilename) && !GaveUp(model)
                              ? " (its model's upload was cut off, so it names none)"
                              : "")) + WithoutIt(model, now) + earlier, GaveUp(model) ? scan.SessionId : null);
                    continue;
                }
                if (Pending.Find(scan.SessionId) == null) continue; // forgotten meanwhile
                bool kept = Settle(scan.SessionId, result, out PendingVerdict verdict);
                if (kept && run == _run && GaveUpWaiting(Pending.Find(scan.SessionId), result))
                {
                    SayGivenUp();
                    continue;
                }
                string failed = NotFinalized(now, result, verdict, kept);
                if (!kept)
                {
                    // Its record is gone (out of its tries, refused, or no session to finalize): kept, as the next record's
                    // line replaces this one at once.
                    _givenUp.Whole(now, (verdict == PendingVerdict.TryAgain ? GivenUpWhole(now, 0) : failed) + WithoutIt(model, now));
                    SayGivenUp();
                }
                ReportRetry(failed + WithoutIt(model, now), !kept || GaveUp(model) ? scan.SessionId : null);
            }
            _retrying = false;
            _retryingOn = null;
            // Keyframes that still wait are tried again a while from now, not at once.
            TryEnded(client);
            // Asked for meanwhile: another server (SetClient), or a sign-in whose token the requests above did not carry.
            RetryIfAsked();
        }

        /// Says, before anything of it goes out, which scans of earlier runs the app now finishes on
        /// <paramref name="client"/>'s server by itself, and that Withdraw stops that (EarlierScan). Not once this run has a
        /// scan, as Withdraw is for that one then.
        private void SayWhatWaits(ScanServerClient client)
        {
            PendingFinalize first = EarlierScan();
            List<PendingFinalize> scans = Pending.All().FindAll(client.CanResume);
            if (first == null || scans.Count == 0 || !MaySend(client)) return;
            ReportRetry(scans.Count == 1 && scans[0].SessionId == first.SessionId
                ? "a scan from last time is not finished: the app sends the rest of it when the server answers. Withdraw deletes it instead"
                : (scans.Count == 1 ? "a scan from last time is not finished: the app sends the rest of it"
                                    : scans.Count + " scans from last time are not finished: the app sends the rest of them") +
                  " when the server answers. Withdraw deletes the scans from last time one by one, the newest first");
        }

        /// What the model owed for <paramref name="scan"/>, which an earlier run left, is, as RetryPending reports it.
        private static string LastTime(PendingFinalize scan) =>
            (scan.HasChanges ? "the changes to" : "the model of") + " a scan from last time (session " + scan.SessionId + ")";

        /// What the status says of a failed finalize of <paramref name="scan"/>, an earlier scan by now, with
        /// <paramref name="result"/> and its <paramref name="verdict"/>; <paramref name="kept"/> when it is sent again.
        private static string NotFinalized(PendingFinalize scan, ApiResult result, PendingVerdict verdict, bool kept)
        {
            bool gone = verdict == PendingVerdict.Gone;
            return (!scan.HasChanges ? "a scan from last time (session " + scan.SessionId + ") could not be finalized: "
                    : gone ? LastTime(scan) + " were uploaded, but " // that copy may have been deleted with the session, or not
                    : LastTime(scan) + " are uploaded, but the session could not be updated: ") +
                   (gone ? NoLongerThere : result.Describe() + (kept ? "; the app tries again at its next launch or sign-in" : "; given up"));
        }

        /// Gives up what <paramref name="scan"/>, as its record was just before, has waited too long to send, after a try
        /// that <paramref name="answer"/> stopped short of its server (PendingFinalizeStore.GiveUpAfterTry). False when the
        /// answer gives up nothing, as one made on this device does: nothing went out, so it was no try. With
        /// <paramref name="ofKeyframes"/> the try was its waiting keyframes', and the log says so: a model owed had none.
        private bool GaveUpWaiting(PendingFinalize scan, ApiResult answer, bool ofKeyframes = false)
        {
            if (answer.Unsent) return false;
            if (!Pending.GiveUpAfterTry(scan.SessionId, answer.Ok, answer.Status, answer.Body, DateTime.UtcNow)) return false;
            GiveUp(scan, "it waited too long, and " + (ofKeyframes ? "the last try of its waiting keyframes" : "its last try") + " got " +
                         answer.Describe() + (ofKeyframes ? ModelFirst(scan) : ""));
            return true;
        }

        /// What the log adds when the model <paramref name="scan"/> owes is given up for what became of its keyframes.
        private static string ModelFirst(PendingFinalize scan) =>
            string.IsNullOrEmpty(scan.ModelFile) ? "" : ", so its model is given up first, without a try of its own";

        /// Counts a try against <paramref name="scan"/> for a send of its waiting keyframes that the server itself failed
        /// (PendingFinalizeStore.SettleKeyframes), one in a run of the app at most. True when that was its last one, and it
        /// is given up.
        private bool GaveUpAfterKeyframeTries(PendingFinalize scan, ApiResult answer)
        {
            if (_countedKeyframeTries.Contains(scan.SessionId) ||
                !Pending.SettleKeyframes(scan.SessionId, answer.Ok, answer.Status, answer.Body, DateTime.UtcNow, out bool last))
            {
                return false;
            }
            _countedKeyframeTries.Add(scan.SessionId);
            if (!last) return false;
            GiveUp(scan, "the server failed " + PendingFinalizeStore.MaxAttempts + " tries of its waiting keyframes, the last with " +
                         answer.Describe() + ModelFirst(scan));
            return true;
        }

        /// What a try has given up of <paramref name="scan"/>, as its record was just before: its model alone when it owed
        /// one, else the scan whole, whose keyframes kept on this device are deleted here. It is kept to be said (SayGivenUp),
        /// and <paramref name="why"/> goes to the log.
        private void GiveUp(PendingFinalize scan, string why)
        {
            why = " on " + scan.Server + ": " + why;
            if (!string.IsNullOrEmpty(scan.ModelFile))
            {
                Debug.LogWarning("[scan] gave up sending the model of session " + scan.SessionId + why + "; it stays on this device");
                _givenUp.Model(scan.SessionId, GivenUpModel(scan, ModelSend.GivenUp, WaitedTooLong));
                return;
            }
            int deleted = Queue.RemoveSession(scan.Server, scan.SessionId);
            _waitingOnDevice = Queue.Count();
            KeepWithdrawable(scan, scan.GlbFilename);
            Debug.LogWarning("[scan] gave up finalizing session " + scan.SessionId + why +
                             (deleted > 0 ? "; the " + deleted + " keyframes it kept on this device are deleted" : ""));
            _givenUp.Whole(scan, GivenUpWhole(scan, deleted));
        }

        /// What the status says of <paramref name="scan"/> given up whole, with the <paramref name="deleted"/> keyframes it
        /// kept on this device.
        private static string GivenUpWhole(PendingFinalize scan, int deleted) =>
            (scan.HasChanges ? LastTime(scan) + " are uploaded, but the session could not be updated ("
                             : "a scan from last time (session " + scan.SessionId + ") could not be finalized (") +
            WaitedTooLong + "); given up" + WithKeyframes(deleted);

        private static string WithKeyframes(int deleted) =>
            deleted == 0 ? "" : deleted == 1 ? ", and the keyframe it kept on this device is deleted"
                                             : ", and the " + deleted + " keyframes it kept on this device are deleted";

        /// What the status says of a held scan given up for its age (HeldScans). It may be another person's: nothing names it.
        private static string GivenUpHeld(int deleted) =>
            "a scan held on this device waited more than " + PendingFinalizeStore.MaxUnansweredDays +
            " days for its sign-in or Scan server; given up" + WithKeyframes(deleted);

        /// The same of a held scan's model given up alone.
        private static readonly string GivenUpHeldModel =
            "the model of a scan held on this device waited more than " + PendingFinalizeStore.MaxUnansweredDays +
            " days for its sign-in or Scan server; given up, it stays on this device";

        /// What the status says of the model <paramref name="scan"/> owed given up alone, for <paramref name="why"/>: with a
        /// copy on the server that is still to be named, what is given up is a change to that one.
        private static string GivenUpModel(PendingFinalize scan, ModelSend model, string why) =>
            !string.IsNullOrEmpty(scan.GlbFilename) && Pending.Find(scan.SessionId) != null
                ? "the last changes to a scan from last time (session " + scan.SessionId + ") could not be sent (" + why + ")" +
                  (model == ModelSend.Unreadable ? "" : " and stay on this device")
                : GivenUpLine(LastTime(scan), scan.HasChanges, model, why);

        /// What was given up, as one status line: the first in full and how many more. The scans given up whole come first,
        /// those not finalized yet before those with changes, then the models given up alone; then the kept keyframes that
        /// were deleted unsent.
        private sealed class GivenUpLines
        {
            private readonly List<(string SessionId, string Line)> _whole = new List<(string, string)>();
            /// Stays: the scan's record stays, to be finalized without the model.
            private readonly List<(string SessionId, string Line, bool Stays)> _models = new List<(string, string, bool)>();
            private readonly Dictionary<string, int> _lost = new Dictionary<string, int>();
            private int _unfinalized;

            public void Whole(PendingFinalize scan, string line)
            {
                _models.RemoveAll(m => m.SessionId == scan.SessionId); // its model goes with it
                _whole.Insert(scan.HasChanges ? _whole.Count : _unfinalized++, (scan.SessionId, line));
            }

            public void Model(string sessionId, string line) => _models.Add((sessionId, line, Pending.Find(sessionId) != null));

            /// Takes back what was said of <paramref name="sessionId"/> (not its lost keyframes, which stay lost).
            public void Forget(string sessionId)
            {
                int at = _whole.FindIndex(w => w.SessionId == sessionId);
                if (at >= 0)
                {
                    if (at < _unfinalized) _unfinalized--;
                    _whole.RemoveAt(at);
                }
                _models.RemoveAll(m => m.SessionId == sessionId);
            }

            public void Lost(string sessionId, int keyframes) =>
                _lost[sessionId] = keyframes + (_lost.TryGetValue(sessionId, out int before) ? before : 0);

            public void Clear()
            {
                _whole.Clear();
                _models.Clear();
                _lost.Clear();
                _unfinalized = 0;
            }

            /// The line, without what was given up of <paramref name="except"/>; "" when there is nothing to say.
            public string ToString(string except)
            {
                var lines = new List<(string Line, bool Stays)>();
                foreach (var whole in _whole)
                {
                    if (whole.SessionId != except) lines.Add((whole.Line, false));
                }
                foreach (var model in _models)
                {
                    if (model.SessionId != except) lines.Add((model.Line, model.Stays));
                }
                var text = new StringBuilder();
                if (lines.Count > 0)
                {
                    text.Append(lines[0].Line);
                    int stay = 0;
                    for (int i = 1; i < lines.Count; i++)
                    {
                        if (lines[i].Stays) stay++;
                    }
                    int gone = lines.Count - 1 - stay;
                    if (gone > 0)
                    {
                        text.Append("; what " + gone + " more " + (gone == 1 ? "scan" : "scans") + " still had to send is given up too");
                    }
                    if (stay > 0)
                    {
                        text.Append(stay == 1 ? "; the model of 1 more scan is given up too" : "; the models of " + stay + " more scans are given up too");
                    }
                }
                int keyframes = 0;
                string only = null;
                foreach (KeyValuePair<string, int> lost in _lost)
                {
                    keyframes += lost.Value;
                    only = lost.Key;
                }
                if (keyframes > 0)
                {
                    text.Append((text.Length > 0 ? "; " : "") + keyframes + (keyframes == 1 ? " keyframe of " : " keyframes of ") +
                                (_lost.Count == 1 ? "a scan from last time (session " + only + ")" : _lost.Count + " scans from last time") +
                                " could not be sent");
                }
                return text.ToString();
            }
        }

        /// What RetryPending adds to what it says of <paramref name="scan"/> when the scan's owed model was given up before its
        /// finalize (<paramref name="model"/>): nothing says it later.
        private static string WithoutIt(ModelSend model, PendingFinalize scan) =>
            !GaveUp(model) ? ""
            : scan.HasChanges ? "; the last of them " + NotSent(model, "stay")
            : string.IsNullOrEmpty(scan.GlbFilename) ? "; its model " + NotSent(model, "stays")
            : "; the changes to it " + NotSent(model, "stay");

        /// Why nothing of a session is sent or finalized that the server answers "Session not found" for.
        private const string NoLongerThere = "the session is no longer on the server";

        /// Why what is left to its age or its tries is given up (PendingFinalizeStore.Prune, GiveUpAfterTry,
        /// SettleKeyframes), as RetryPending reports it.
        private const string WaitedTooLong = "waited too long, or failed too often";

        /// Runs the retry asked for while a try of the keyframes kept on the device ran (RetryPendingNow while the last
        /// scan's went up, SetClient or a sign-in while a retry ran), once it has ended.
        private void RetryIfAsked()
        {
            if (!_retryAgain || _retrying) return;
            _retryAgain = false;
            RetryPendingFinalizes();
        }

        /// What a retry at launch did: on the status line while the capture is idle, else in the log only. A failed finalize
        /// of this run's last scan keeps the line: the app shows it with that scan. <paramref name="saidOf"/>: the session
        /// whose giving up <paramref name="text"/> states itself.
        private void ReportRetry(string text, string saidOf = null)
        {
            if (_phase == Phase.Idle && !LastFinalizeFailed) SetStatus(text, saidOf);
            else Debug.Log("[scan] " + text);
        }

        /// Says on the status line what a retry has just given up, on its own, or before the line a failed finalize of this
        /// run's last scan keeps (ReportRetry). While a scan runs it waits for the capture to be idle again (ShowStatus).
        private void SayGivenUp()
        {
            if (_phase != Phase.Idle) return;
            if (!LastFinalizeFailed)
            {
                _line = "";
                _saidOf = null; // it goes with its line: a line that stays still states that scan
            }
            _refusesStart = false; // what is given up now is the news
            ShowStatus();
        }

        private void OnDisable()
        {
            KeepScreenAwake(false);
            BackgroundTask.End();
            _retrying = false;
            _retryAgain = false;
            _retryingOn = null;
            _sendingWaiting = false;
            _sendingModels.Clear();
            _landedOn = null;
            ReleaseFrames();
            _local?.Dispose();
            _depth?.SetActive(false);
            _arDepth?.SetActive(false);
            _confirming.Clear();
            _askEveryOne.Clear();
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

        private void SetStatus(string status, string saidOf = null, bool refusesStart = false)
        {
            _line = status ?? "";
            _saidOf = saidOf;
            _refusesStart = refusesStart;
            ShowStatus();
        }

        /// Status is the latest line, after what was given up (_givenUp) while the capture is idle: that first, as a phone
        /// cuts a long message short, except before a refusal of Start, which answers the person.
        private void ShowStatus()
        {
            string givenUp = _phase == Phase.Idle ? _givenUp.ToString(_saidOf) : "";
            Status = givenUp.Length == 0 ? _line
                     : _line.Length == 0 ? givenUp
                     : _refusesStart ? _line + "; " + givenUp : givenUp + "; " + _line;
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
