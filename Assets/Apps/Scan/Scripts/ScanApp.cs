using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Capture;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using Companion.Perception.Detection;
using Companion.Perception.Facts;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace Companion.Apps.Scan
{
    /// The Companion Scan app: capture a room and send it to the Scan server. One component in the scene, beside the
    /// CompanionRig. At start it reads the build's server address (a test build's, from its streaming assets), asks for
    /// the room's scene permission, and only then adds the scene managers to the rig (planes and raycasts, and on Quest
    /// Space Setup's bounding boxes and room mesh), so Meta's providers start with the permission. It adds the capture
    /// (ScanCapture), tagging and pins (DetectionPinner) and the scene recorder, and a world-space panel to drive them:
    /// scanning, consent, the server's address, Space Setup, and a person's tags (select a pin to open its tag sheet, where
    /// its type and fields are set, it is confirmed or deleted: ScanApp.TagSheet.cs; "Add tag" places one where a
    /// controller ray points). A
    /// scan's own tags change only while it records, since Stop uploads them; Space Setup objects at any time. On macOS it
    /// shows the session viewer instead: the desktop build has no camera to scan with.
    ///
    /// On headsets the panel hovers above a hand (HandPanelAnchor), not in front of the person: a controller's grip shows
    /// it above that hand, hides it, or moves it over; with tracked hands, the palm-up pinch. Its main page is the scan's
    /// state at a glance (ScanStatusView: the server's health, keyframes, tagging, the room, the upload), and the scan's
    /// main events sound and pulse the controllers (ScanFeedback). The desktop keeps the panel in front.
    ///
    /// On phones and tablets the camera view is what is being scanned, so the panel is on the screen, not in the world
    /// (BuildPhonePanel): the main actions in a bar along the screen's lower edge, the scan's state in a small chip at the
    /// top (ScanPhoneDock), and the other pages full size only while they are open.
    public sealed partial class ScanApp : MonoBehaviour
    {
        [Tooltip("The Scan server and detection addresses (Companion Core settings: PlayerPrefs, then env, then the build's address, then this asset).")]
        public ServiceEndpoints endpoints;
        [Tooltip("In the Editor, send generated frames: the Editor has no AR camera.")]
        public bool placeholderFramesInEditor = true;
        [Tooltip("Draw the planes the XR runtime finds: a faint fill, and on see-through glasses small dots, where a fill would cover the room.")]
        public bool showPlanes = true;
        [Tooltip("Draw Space Setup's room mesh as a faint surface.")]
        public bool showRoomMesh;

        private const string ScanTokenKey = "Companion.Token.ScanServer";
        private const string ScanTokenEnv = "COMPANION_SCAN_SERVER_TOKEN";
        private const string DetectTokenKey = "Companion.Token.Detection";
        private const string DetectTokenEnv = "COMPANION_DETECTION_TOKEN";

        /// What signing in does in Scan, on the sign-in page. The sign-in is the CI Portal's (LOGIN-01): it finds the person's
        /// Scan server (ScanServerFinder) and goes with every request there, and only there.
        internal const string AccountPurpose = "Scan finds your Scan server through your Companion Account and sends this sign-in with every " +
                                               "request to it: sessions, keyframes, scans, the session list and deletes.";

        /// The CI Portal Scan signs in to when no setting, environment or build names one: core's default too
        /// (CompanionAccount.UsePortalServerOf).
        internal const string DefaultPortal = "https://hub.ci.computer";

        /// Where a Scan server the Companion Account lists comes from, as Settings says it.
        internal const string FromAccount = "your Companion Account";

        /// Tests only: the CI Portal's transport for finding the Scan server (an in-memory Portal), set before the app
        /// starts. The sign-in's own requests go through CompanionAccount.TransportForTests.
        internal static IHttpTransport PortalTransportForTests;

        private static IHttpTransport s_portalTransport;

        /// On headsets with two hand rays the panel grows upward from the same wrist clearance.
        public static readonly Vector2 HandPanelSize = new Vector2(300f, 312f);
        private static readonly Vector2 CompactPanelSize = new Vector2(300f, 260f);
        private bool _tallWrist;
        // Keep Quest's dedicated setup and withdrawal controls in their original places.
        // Pose-only headsets have neither an upload nor the photo evidence needed by Ask.
        private bool HasQuestToolsRow => _tallWrist && _profile?.DeviceId == "quest3";

        /// Metres between the grip and the hand panel's lower edge on headsets. Core's anchor puts it 7 cm up; the owner
        /// found that "too high" and asked for it closer to the hand (2026-12-05), so Scan sets 2 cm, as Scan for Quest does.
        public const float PanelLift = 0.02f;
        /// Metres the hand panel's centre sits beyond the hand, away from the head. Core's default is 8 cm, from the
        /// owner's 2026-11-29 "10 cm farther from my body"; on 2026-12-05 the owner chose 3 cm, as Scan for Quest uses, to
        /// bring the panel closer to the hand. It now sits about 5 cm nearer the eyes, so it reads a little larger.
        public const float PanelOutward = 0.03f;

        /// The desktop panel, in millimetres, read from about 80 cm. Phones had it too, until it was seen to cover most of
        /// the camera view (about 58 by 52 degrees at 80 cm; in portrait wider than the view): they dock to the screen now.
        public static readonly Vector2 WidePanelSize = new Vector2(900f, 780f);

        /// Seconds between health checks of the Scan server: often while nothing else talks to it, rarely while a scan's
        /// keyframes show the connection anyway.
        private const float HealthEveryIdle = 10f;
        private const float HealthEveryRecording = 30f;

        /// Tests only: no /health requests from a test run.
        internal static bool HealthChecksOffForTests;

        /// Tests only: the device has a LiDAR scanner (true: scene depth and meshing) or none (false), in place of what the
        /// AR runtime says (ArSensing). Null: the runtime is asked. Read when the app starts.
        internal static bool? LidarForTests;

        /// The button grid (canvas units): a button's height, the tag page's quick-label height, the gap between buttons
        /// across and up, the label size, the icon size and the corner radius; and the height of the row that holds a
        /// page's main action (Start scan, Allow, a tag page's Done), which is the bottom row.
        internal readonly struct Layout
        {
            public readonly float Button;
            public readonly float Small;
            public readonly float Gap;
            public readonly int Font;
            public readonly float Icon;
            public readonly float Corner;
            public readonly float Primary;

            public Layout(float button, float small, float gap, int font, float icon, float corner, float primary = 0f)
            {
                Button = button;
                Small = small;
                Gap = gap;
                Font = font;
                Icon = icon;
                Corner = corner;
                Primary = Mathf.Max(button, primary);
            }

            /// Meta's height for a headset's primary controls: 60 dp, where 1 dp is 1 mm seen from a metre away.
            public const float PrimaryDp = 60f;

            /// The desktop panel's: 60 mm buttons read from 80 cm.
            public static Layout Wide => new Layout(60f, 52f, 12f, 26, 36f, 12f);
            /// The pages on a phone's screen, in dp: 52 dp buttons, 48 dp quick labels (Android and Material ask for at
            /// least 48 dp targets; they were 44 until G5 of the Scan parity review, 2026-12-04), 8 dp between them, and
            /// Material's button sizes, 13 sp labels and 18 dp icons, so the tag page's four columns (83 dp each on a phone
            /// held upright) keep "Confirm" and "window" on one line.
            public static Layout Phone => new Layout(52f, 48f, 8f, 13, 18f, 12f);
            /// The hand panel's, read from about 55 cm and touched with a fingertip: 30 mm buttons (3.1 degrees; Meta asks
            /// for at least 2.5 to 3 degrees and 22 mm for hands), 26 mm quick labels, 12 mm between targets (Meta's
            /// minimum spacing for hand tracking), 9 mm labels and 13 mm icons (Meta's 24 dp icon at that distance). The
            /// main action's row is 33 mm: Meta's 60 dp for primary controls at that distance (it was 30 mm, about 55 dp,
            /// until G5 of the Scan parity review).
            public static Layout Handheld => new Layout(30f, 26f, 12f, 9, 13f, 6f, PrimaryDp * PanelStyle.HandheldDistance);
        }

        /// The button grid of each page: the rows' heights from the bottom, and the columns. The tag pages have a row of
        /// buttons and, above it, as many rows of fields or choices as the page shows now (ScanApp.TagSheet.cs). The row
        /// with the page's main action (Start scan, Allow, Done) is <see cref="Layout.Primary"/> high.
        private float[] RowHeights(Mode mode)
        {
            if (IsTagPage(mode))
            {
                var rows = new float[1 + PageRows(mode)];
                rows[0] = _layout.Primary;
                for (int i = 1; i < rows.Length; i++) rows[i] = _layout.Small;
                return rows;
            }
            switch (mode)
            {
                case Mode.Main:
                    return HasQuestToolsRow ? new[] { _layout.Primary, _layout.Button, _layout.Button }
                                           : new[] { _layout.Primary, _layout.Button };
                case Mode.Ask:
                    return new[] { _layout.Primary, _layout.Button };
                case Mode.Consent:
                    return new[] { _layout.Primary };
                case Mode.Models:
                    return new[] { _layout.Primary, _layout.Button, _layout.Button, _layout.Button };
                case Mode.Settings:
                    return _localSettings ? new[] { _layout.Button, _layout.Button } : new[] { _layout.Button, _layout.Button, _layout.Button };
                case Mode.Place:
                    // Back, No Place and More; above them a Place a row (ScanApp.Place.cs).
                    return new[] { _layout.Button, _layout.Small, _layout.Small };
                default:
                    return new[] { _layout.Button };
            }
        }

        // The rule for a person's tags (TagBook.Recording and TagBook.Resavable): the scan's own tags are uploaded at Stop and
        // dropped at the next Start. They are added while it records, and changed while it records and after Stop, when the
        // changed scan is sent again (ScanCapture.ResaveScan); Space Setup objects stay from scan to scan.
        private const string TagRule = "Tags are added while a scan records, and changed until the next scan starts; Space Setup objects at any time.";
        private const string NotRecording = "not changed: this scan's tags are fixed (it was withdrawn, or is kept only on this device). Start a scan to tag again.";
        private const string NotChangedSaving = "not changed: the scan is being saved. Try again when it has finished.";

        /// The panel's pages. Status is the phone's: the full status rows, opened from the dock's chip. Account is core's
        /// sign-in page (AccountPage), opened from Settings or when the Scan server asks for a sign-in. Tag is a tag's
        /// sheet; TagType, TagField, TagAdd and TagNewType are the pages it opens (ScanApp.TagSheet.cs). Help is how to use
        /// the app on this device (ScanApp.Help.cs). Moving is a headset's ray moving a tag, from the sheet's Move
        /// (ScanApp.TagSheet.cs). Place is where the scans go on the Scan server and where the last one is on Earth
        /// (ScanApp.Place.cs).
        private enum Mode { Main, Consent, Settings, Tag, Placing, Status, Account, TagType, TagField, TagAdd, TagNewType, Help, Moving, Place, Ask, Models, FloorSync, Connection, Licences }

        private CompanionRig _rig;
        private DeviceTraits _traits;
        private CaptureProfile _profile;
        private ServiceEndpoints _endpoints;
        private bool _serverFromBuild;
        private string _buildProblem;
        private ScanCapture _capture;
        private DetectionPinner _pinner;
        private SceneGraphRecorder _scene;
        private ARPlaneManager _planes;
        private ARRaycastManager _raycasts;
        private ARBoundingBoxManager _boxes;
        private ARMeshManager _meshes;
        /// True where the room mesh is built only while a scan records (an iPhone or iPad with LiDAR), and whether it is
        /// being built now (RoomMeshFollowsTheScan).
        private bool _meshWhileRecording;
        private bool _meshing;
        private WorldPanel _panel;
        private HandPanelAnchor _anchor;
        internal const string MenuHandKey = "scan.aura.menuHand";
        private Button _switchHand;
        private PanelHand? _pendingWrist;
        private const float SwitchHandWidth = 63f;
        private ScanPhoneDock _dock;
        private ScanStatusView _status;
        private ScanFeedback _feedback;
        private CompanionAccount _account;
        /// Tells a sign-in made now from the account's other changes (OnAccountChanged).
        private SignInWatch _signInWatch;
        private AccountPage _accountPage;
        /// The Scan server the Companion Account's Portal lists for the sign-in (FindAccountServerAsync) and its address
        /// under the transport policy; null while there is none to use, and then _accountServerProblem may say why.
        private PortalScanServer _accountServer;
        private EndpointCheck _accountServerCheck;
        private string _accountServerProblem;
        /// The person's Memory on the device the sign-in is for, as the last look-up found it (FindAccountServerAsync; null
        /// until one answered), and that device's name from the Portal's list of Scan servers, for Settings (MemoryLine).
        private MemoryLookup _memory;
        private string _signInDevice;
        /// The sign-in the account's Scan server was last looked up for (its audience, or NoAudience), the look-up under way,
        /// and whether one is.
        private string _lookedUpFor;
        private string _lookedUpOwner;
        private CancellationTokenSource _lookup;
        private bool _findingServer;
        /// After a look-up that found no Scan server to use, the same sign-in's is looked up again (FindAccountServerAgain):
        /// at _lookupAgainAt (Time.unscaledTime) while _lookupAgain; at once when the access token has changed since
        /// (_lookupTokenStamp: a renewal, or a new sign-in for the same server); when the app comes back; and at Start after
        /// a look-up the Portal gave no answer to (_lookupGotNoAnswer), or whose servers gave none about the sign-in
        /// (_lookupWasSilent) when there is no address to fall back to. _noAnswersInARow lengthens the wait (LookupWait).
        /// The last look-up started at _lookupStartedAt and ended at _lookupEndedAt, for Start (WaitsForAccountServer).
        /// Without this, a look-up made offline, or answered 503, left the typed address in use until the next launch.
        private bool _lookupAgain;
        private float _lookupAgainAt;
        private int _noAnswersInARow;
        private bool _lookupGotNoAnswer;
        private bool _lookupWasSilent;
        private int _lookupTokenStamp;
        private float _lookupStartedAt;
        private float _lookupEndedAt;
        /// The Scan server the capture's client was made for (NewScanClient), the device a sign-in must be addressed to for
        /// its token to go there (null: a typed or built-in server, which gets no Portal token), and the token its requests
        /// carry. The client changes only between scans (FollowScanServer); _serverChangeWaits while a change waits.
        private EndpointCheck _clientServer;
        private string _clientResource;
        private bool ClientFromAccount => _clientResource != null;
        private Func<string> _clientToken;
        /// The client NewScanClient made last, which the capture and tagging use: a refusal reported by an earlier one is
        /// for a server no longer in use (OnScanServerUnauthorized).
        private ScanServerClient _client;
        private bool _serverChangeWaits;
        /// A 401 from the account's Scan server renewed the sign-in once (RenewAfterRefusalAsync): the token that gave, so a
        /// 401 for it too renews no more. _renewing while a renewal is out.
        private string _tokenAfterRenewal;
        private bool _renewing;
        /// A sign-in the Scan server asked for while a scan recorded on a phone: the dock's chip asks for it, and the sign-in
        /// page opens once the scan has stopped (AskForSignInAtStop).
        private bool _signInAtStop;
        private readonly ScanServerHealth _health = new ScanServerHealth();
        private bool _checkHealthNow;
        private Layout _layout = Layout.Wide;
        private float _recordingSince = -1f;
        private int _seenSent;
        private int _seenFailed;
        private float _lastUploadOk = -1f;
        private float _lastUploadFailed = -1f;
        // The keyframes taken this scan at the last refresh, when the last one was taken (or the scan started), and how many
        // the camera could not deliver by then: a camera that gives nothing shows as more misses and no new keyframe.
        private int _seenTaken;
        private float _lastFrameAt = -1f;
        private int _unavailableAtFrame;
        private ScanCapture.Phase _seenPhase = ScanCapture.Phase.Idle;
        private readonly Dictionary<Mode, List<Button>> _buttons = new Dictionary<Mode, List<Button>>();
        private Button _start;
        private Button _stop;
        private Button _withdraw;
        private AuraWrist _wrist;
        private Button _consentToggle;
        private bool _consentExpanded;
        private Button _detect;
        private Button _addTag;
        private Button _spaceSetup;
        private Button _deleteTag;
        // Settings' middle rows, which move to make room for the detection address (LayoutSettings).
        private Button _backend;
        private Button _resetServer;
        private Button _accountEntry;
        private Button _editDetection;
        private Button _clearDetection;
        private Mode _mode = Mode.Main;
        private string _tagKey;
        private bool _confirmDelete;
        /// While Withdraw is armed by a first press (OnWithdraw), the time by which the second must come; -1 when it is not.
        private float _withdrawArmedUntil = -1f;
        /// What the panel says while Withdraw is armed for a scan of an earlier run; null when it is for one of this run.
        private string _withdrawEarlierNotice;
        /// The scan the first press asked about (ScanCapture.WithdrawTarget): the second deletes no other one.
        private string _withdrawArmedFor;
        /// "Delete held" (RefreshDeleteHeld): null until a held scan is there to delete, when its first press stops waiting for a
        /// second, and what the panel says meanwhile.
        private Button _deleteHeld;
        private float _deleteHeldArmedUntil = -1f;
        private string _deleteHeldNotice;
        /// The held scans its first press asked about: the second deletes none besides.
        private List<string> _deleteHeldArmedFor;
        /// Withdraw was armed while a new scan was still starting, when it cancels only that start (ArmWithdraw, Refresh).
        private bool _withdrawArmedWhileStarting;
        /// When tag changes were last made while the scan was being sent again (UTC): they follow it (SendTagChanges). Null
        /// when none wait for that.
        private DateTime? _resendAfterSave;
        private string _notice = "";
        /// The notice that tag changes are kept on this device (SendTagChanges), while something holds them (FollowKeptChanges).
        private string _keptNotice;
        /// The notice that changes made while the scan is being sent again follow it (SendTagChanges), until it has ended.
        private const string AfterSaveNotice = "your changes will be sent when the scan has finished saving";
        private TouchScreenKeyboard _keyboard;
        private Action<string> _keyboardDone;
        private bool _keyboardAllowsEmpty;
        // The room's permissions (CaptureProfile.ScenePermissions) not granted: those refused, and those whose prompt
        // nobody answered, which Start asks for again. _askingForRoom while the launch's request waits.
        private readonly HashSet<string> _roomRefused = new HashSet<string>();
        private readonly HashSet<string> _roomUnanswered = new HashSet<string>();
        private bool _askingForRoom;
        private bool _sceneManagersStarted;
        private bool _sceneCaptureRequested;
        private float _nextRefresh;

        public ScanCapture Capture => _capture;
        public DetectionPinner Pinner => _pinner;
        /// The panel, its hand anchor (headsets only), its status view, the server's health and the cue player: tests read them.
        public WorldPanel Panel => _panel;
        public HandPanelAnchor Anchor => _anchor;
        public ScanStatusView Status => _status;
        public ScanServerHealth Health => _health;
        public ScanFeedback Feedback => _feedback;
        /// The phone's screen dock (null on headsets and the desktop): tests read it.
        internal ScanPhoneDock Dock => _dock;
        /// The Companion Account on the Scan server, and its sign-in page: tests read them.
        internal CompanionAccount Account => _account;
        internal AccountPage AccountPage => _accountPage;

        private bool PosesOnly => _profile != null && _capture != null && !_profile.UploadsKeyframes && !_capture.placeholderFrames;

        /// True when Tagging is /detect on a device that sends photos: they may go to the detection service too (Detect can
        /// be turned on during a scan), so the consent page says so and names it. Tagging is not kept between launches:
        /// each starts on /infer.
        private bool OnDetect => !PosesOnly && _pinner != null && _pinner.backend == DetectionPinner.Backend.Detect;

        /// The scan's phase as the panel shows it: the capture's, or the one a test set (<see cref="SetPhaseForTests"/>).
        private ScanCapture.Phase Phase => _phaseForTests ?? _capture.CurrentPhase;
        private ScanCapture.Phase? _phaseForTests;

        /// Phones and tablets: a flat screen, no hand rays, AR through AR Foundation. Their panel is on the screen.
        internal static bool UsesScreenLayout(bool hasRays, DeviceTraits traits) =>
            !hasRays && !traits.IsHeadset && traits.Display == DisplayKind.Screen && traits.UsesArFoundation;

        private IEnumerator Start()
        {
            _rig = CompanionRig.Instance != null ? CompanionRig.Instance : FindAnyObjectByType<CompanionRig>();
            if (_rig == null) _rig = new GameObject("Companion Rig").AddComponent<CompanionRig>();
            while (!_rig.IsBuilt) yield return null;
            _traits = _rig.Traits;
            if (endpoints == null)
            {
                Debug.LogWarning("[scan] no ServiceEndpoints asset on ScanApp: addresses come from PlayerPrefs or the environment only");
                endpoints = ServiceEndpoints.CreateEmpty();
            }

            // A test build carries its server's address in its streaming assets: it stands in for the committed asset's.
            Dictionary<string, string> buildAddresses = null;
            yield return BuildOverridesFile.Load((addresses, problem) =>
            {
                buildAddresses = addresses;
                _buildProblem = problem;
            });
            _serverFromBuild = buildAddresses != null && buildAddresses.ContainsKey(CompanionService.ScanServer.ToString());
            _endpoints = buildAddresses != null && buildAddresses.Count > 0 ? endpoints.WithBuildValues(buildAddresses) : endpoints;
            if (_serverFromBuild)
            {
                Debug.Log("[scan] the build sets the Scan server (" + BuildOverrides.DescribeWithoutHost(buildAddresses[CompanionService.ScanServer.ToString()]) +
                          "); the in-app setting still comes first");
            }
            if (_buildProblem != null) Debug.LogWarning("[scan] " + _buildProblem);

            // The Companion Account: a CI Portal sign-in as companion-unity-scan, as Compass and Avatar sign in (LOGIN-01),
            // renewed as it runs out (CompanionAccount). The Portal lists the person's Scan server for it, and its token goes
            // with every request there (FollowAccount, NewScanClient); an address typed in Settings or built in is the
            // fallback, and gets no Portal token.
            _account = CompanionAccount.Attach(gameObject, DeviceClientIds.Scan, AccountPurpose);
            _account.SetPortalServer(PortalAddress());

            // What the device measures besides the camera decides an iPhone's profile: with LiDAR, its keyframes carry
            // ARKit's scene depth and the scan records its room mesh.
            DeviceSensing sensing = LidarForTests.HasValue ? new DeviceSensing(LidarForTests.Value, LidarForTests.Value) : ArSensing.Read();
            _profile = CaptureProfile.ForDeviceId(_traits.Id, sensing);
            Debug.Log("[scan] " + BuildIdentity.Describe() + "; " + _profile.Summary);
            if (_traits.Device == CompanionDevice.MacOS)
            {
                var viewer = gameObject.AddComponent<SessionViewer>();
                viewer.Show(NewScanClient(), _rig, _traits);
                yield break;
            }

            XrPerformanceLog.Start();
            _capture = gameObject.AddComponent<ScanCapture>();
            _capture.placeholderFrames = Application.isEditor && placeholderFramesInEditor;
            ScanServerClient client = NewScanClient();
            // What waits on the device for a server the person withdrew from stays there until scanning is allowed for it again.
            _capture.SendingAllowed = server => !ScanConsent.IsHeld(server);
            _capture.HeldMayEnd = HeldScansMayEnd;
            // The pinner reads the models earlier runs left: set before Configure, whose retry pass then sends them.
            _pinner = gameObject.AddComponent<DetectionPinner>();
            _capture.Models = _pinner;
            _capture.Configure(_profile, client, _rig.Camera != null ? _rig.Camera.transform : null, _rig.CameraManager);
            _capture.AlsoAsk = RoomToAskAtStart;
            _capture.PermissionsAnswered += OnStartPermissions;
            // From here a sign-in finalizes what earlier runs left waiting for one (OnAccountChanged).
            DeviceSignIn signIn = _account.SignIn;
            _signInWatch = new SignInWatch(signIn, signIn != null ? signIn.State : DeviceSignInState.Idle, signIn != null && signIn.HasToken);
            _account.Changed += OnAccountChanged;

            _scene = gameObject.AddComponent<SceneGraphRecorder>();
            _scene.Changed += RefreshSoon;
            _pinner.Configure(_capture, new InferClient(client), NewDetectionClient(), null, null, _scene, _rig.Camera, UiTheme.For(_traits.Display));
            _pinner.detect = _profile.UploadsKeyframes || _capture.placeholderFrames;
            _pinner.ReportedPermissions = _profile.Permissions.Concat(_profile.ScenePermissions).ToArray();
            _pinner.PinSelected += OnPinSelected;
            // On a phone or tablet (and with the Editor's mouse) a pin held for a second follows the finger. A headset's
            // rays select pins, and move one from its tag sheet's Move (G21).
            _pinner.holdToMove = _rig.LeftRay == null && _rig.RightRay == null;
            _pinner.MoveStarted += OnPinMoveStarted;
            _pinner.MoveEnded += OnPinMoveEnded;
            _pinner.Changed += RefreshSoon;

            BuildPanel();
            if (_dock != null) _back = new PhoneBack();
            _feedback = new ScanFeedback(_rig, this);
            _capture.Changed += NoteRecording;
            _capture.DepthAccepted += InspectDepth;
            _capture.Changed += Refresh;
            Refresh();
            StartCoroutine(WatchServerHealth());
            // A sign-in kept from an earlier run looks its Scan server up now.
            FollowAccount();

            // The room's scene model needs its permission before its managers start: Meta's providers check it once.
            if (_profile.ScenePermissions.Length > 0)
            {
                string asking = ScanCapture.WithPromptPlace(
                    "asking for access to the room's layout" + (_traits.Device == CompanionDevice.Quest3 ? " (Space Setup)" : ""), _profile);
                _notice = asking;
                _askingForRoom = true;
                Refresh();
                PermissionOutcome asked = null;
                yield return RuntimePermissions.Request(_profile.ScenePermissions, o => asked = o);
                _askingForRoom = false;
                TakeRoomAnswers(asked);
                // Not over what a Start pressed meanwhile said.
                if (_notice == asking) _notice = RoomNotice();
            }
            StartSceneManagers();
            _pinner.RoomSetupOffered = XrPlatform.Extras != null && XrPlatform.Extras.CanRequestSceneCapture;
            Refresh();
        }

        /// A client for the Scan server to use now (CurrentServer). The Scan server the Companion Account lists gets the
        /// account's access token, read at each request (a renewal, or a sign-in during a scan, reaches its next keyframe),
        /// and only while the sign-in is still addressed to that server's device. An address typed or built in gets the
        /// configured token (Companion.Token.ScanServer), else none, as before sign-in existed: never the Portal's token,
        /// which is for the server the person picked. A 401 may renew the sign-in or open the sign-in page.
        private ScanServerClient NewScanClient()
        {
            EndpointCheck server = CurrentServer();
            string resource = _accountServer != null ? _accountServer.Resource : null;
            CompanionAccount account = _account;
            string configured = Token(ScanTokenKey, ScanTokenEnv);
            Func<string> token = resource != null ? () => AccountToken(account, resource) ?? "" : (Func<string>)(() => configured);
            string Owner()
            {
                PortalSignIn portal = account != null ? account.Portal : null;
                // A server typed or built in gets the configured token whoever is signed in, so a scan for it belongs to that
                // token alone: signing in or out changes nothing for it.
                if (resource == null) return ScanQueueOwner.Configured(configured);
                return portal != null && portal.MemoryAudience == resource
                    ? ScanQueueOwner.Portal(portal.Origin, portal.Subject, resource) : null;
            }
            // Such a client takes over what earlier versions kept for its server: with no owner noted (until 2026-12-29), or
            // under the account signed in at the time (until 2026-12-30), which has to be signed in for it. An account's takes
            // over nothing.
            bool Inherits(string owner)
            {
                if (resource != null) return false;
                if (string.IsNullOrEmpty(owner)) return true;
                PortalSignIn portal = account != null ? account.Portal : null;
                return portal != null && portal.HasSession &&
                       owner == ScanQueueOwner.Portal(portal.Origin, portal.Subject, "direct." + ScanQueueOwner.Configured(configured));
            }
            var client = new ScanServerClient(server, token, Owner, Inherits);
            // Each refusal names its client: one from a client replaced since says nothing of the server in use now.
            client.Unauthorized += refusal => OnScanServerUnauthorized(client, refusal);
            _client = client;
            _clientServer = server;
            _clientResource = resource;
            _clientToken = token;
            return client;
        }

        /// The Scan server to use now: the one the Companion Account's Portal lists for the sign-in, when it found a usable
        /// one; otherwise the address typed in Settings, the environment's or the build's (the fallback).
        private EndpointCheck CurrentServer() => _accountServer != null ? _accountServerCheck : _endpoints.Resolve(CompanionService.ScanServer);

        /// The account's access token while its sign-in is addressed to the device <paramref name="resource"/> names; null
        /// otherwise (signed out, or signed in again for another server). Never log it.
        private static string AccountToken(CompanionAccount account, string resource)
        {
            PortalSignIn portal = account != null ? account.Portal : null;
            if (portal == null || !portal.HasSession || !string.Equals(portal.MemoryAudience, resource, StringComparison.Ordinal)) return null;
            return portal.SignIn.AccessToken;
        }

        /// The CI Portal the account signs in to: Companion.Url.Portal (PlayerPrefs), COMPANION_PORTAL_URL, the build's or
        /// this app's asset, else DefaultPortal; each under the transport policy.
        private EndpointCheck PortalAddress()
        {
            EndpointCheck check = _endpoints.Resolve(CompanionService.Portal);
            return check.Status != EndpointStatus.NotConfigured
                ? check
                : CleartextPolicy.Evaluate(DefaultPortal, CleartextPolicy.IsDevelopmentBuild, _endpoints.devCleartextHosts, ConfigOverrides.SourceAsset);
        }

        private IHttpTransport PortalTransport => PortalTransportForTests ?? (s_portalTransport ?? (s_portalTransport = new UnityHttpTransport()));

        /// Tests only: the token the capture's requests carry now (empty or null for none). Never log it.
        internal string ScanServerTokenForTests => _clientToken?.Invoke();

        /// Tests only: where the capture's requests go now, and whether that is the Scan server the account lists.
        internal string ScanServerForTests => _clientServer.IsUsable ? _clientServer.Url.ToString() : null;
        internal bool ScanServerFromAccountForTests => ClientFromAccount;

        /// Tests only: why the Companion Account gives no Scan server to use (null when it gives one, or is signed out).
        internal string AccountServerProblemForTests => _accountServerProblem;

        /// Tests only: a change of Scan server waits for the scan to end (FollowScanServer).
        internal bool ServerChangeWaitsForTests => _serverChangeWaits;

        /// Tests only: seconds until the account's Scan server is looked up again after a look-up that found none
        /// (LookAgainLater); -1 while none waits.
        internal float LookupAgainInForTests => LookupWaits ? _lookupAgainAt - Time.unscaledTime : -1f;

        /// Tests only: the look-up's clocks move on <paramref name="seconds"/>, as if that long had passed: the wait for the
        /// next look-up, and the times Start reads (WaitsForAccountServer). Update looks up again when the wait is over.
        internal void LookupTimePassesForTests(float seconds)
        {
            _lookupAgainAt -= seconds;
            _lookupStartedAt -= seconds;
            _lookupEndedAt -= seconds;
        }

        /// Tests only: the app comes back to the front (OnApplicationPause).
        internal void ResumeForTests() => OnApplicationPause(false);

        /// Tests only: the Scan server's health as the panel shows it; a test gives it an answer (Apply), since the tests
        /// send no /health request (HealthChecksOffForTests).
        internal ScanServerHealth HealthForTests => _health;

        private static string Token(string prefsKey, string envKey)
        {
            return ConfigOverrides.Resolve(prefsKey, envKey, "", out _) ?? "";
        }

        /// Adds the scene managers to the XR Origin: planes and raycasts everywhere there is AR, on Quest Space Setup's
        /// bounding boxes, and the room mesh exactly where the capture profile records one, the devices whose consent words
        /// name it (CaptureProfile.RoomMesh): Quest 3's from Space Setup, and an iPhone's or iPad's with LiDAR, built only
        /// while a scan records. Then the recorder listens to them and the pinner casts its rays through them.
        private void StartSceneManagers()
        {
            Transform originTransform = _rig.Origin != null ? _rig.Origin.transform : _rig.transform;
            if (_traits.Stack != XrStack.None && _rig.Origin != null)
            {
                GameObject origin = _rig.Origin.gameObject;
                _planes = origin.GetComponent<ARPlaneManager>();
                if (_planes == null)
                {
                    _planes = origin.AddComponent<ARPlaneManager>();
                    _planes.planePrefab = PlanePrefab(PlaneLookFor(showPlanes, _traits.Display));
                }
                _raycasts = origin.GetComponent<ARRaycastManager>();
                if (_raycasts == null) _raycasts = origin.AddComponent<ARRaycastManager>();
                if (_traits.Device == CompanionDevice.Quest3)
                {
                    _boxes = origin.GetComponent<ARBoundingBoxManager>();
                    if (_boxes == null) _boxes = origin.AddComponent<ARBoundingBoxManager>();
                }
                if (_profile.RoomMesh && _profile.Sensing.Meshing)
                {
                    // An iPhone or iPad with LiDAR: ARKit's scene reconstruction meshes the room while a scan records
                    // (RoomMeshFollowsTheScan), and the scan's sidecar carries the mesh as its room mesh, as the Quest 3's.
                    _meshes = origin.GetComponentInChildren<ARMeshManager>(true);
                    if (_meshes == null) _meshes = AddMeshManager(origin, showRoomMesh, false);
                    else _meshes.enabled = false;
                    _meshWhileRecording = true;
                }
                else if (_profile.RoomMesh)
                {
                    // Quest 3: Space Setup's room mesh, there from the start.
                    _meshes = origin.GetComponentInChildren<ARMeshManager>(true);
                    if (_meshes == null) _meshes = AddMeshManager(origin, showRoomMesh);
                }
            }
            _scene.Attach(_planes, _boxes, _meshes);
            _pinner.SetProbe(new SceneProbe(_raycasts, _planes, originTransform, _traits.IsHeadset), _planes);
            _sceneManagersStarted = true;
        }

        // ── The room's permissions ───────────────────────────────────────────────────────────────────────────────────

        /// What the panel says when the room's permissions were refused, and when nobody answered their prompts (with where
        /// a prompt may be, ScanCapture.WithPromptPlace).
        internal const string RoomRefusedNotice =
            "no access to the room's layout: walls, furniture and the room mesh stay empty " +
            "(allow spatial data for Scan Unity in the headset's settings, then come back)";
        internal const string RoomUnansweredNotice =
            "the room layout permission was not answered, so walls and furniture stay empty for now: Start scan asks again";

        /// The room's permissions Start asks for after the camera's: all not refused. A prompt nobody answered at launch,
        /// or one the launch's request still waits for, is so answered before the scan records rather than during it.
        private IEnumerable<string> RoomToAskAtStart() => _profile.ScenePermissions.Where(p => !_roomRefused.Contains(p));

        private void OnStartPermissions(PermissionOutcome asked)
        {
            // A Start the camera's permission stopped: the capture's status says why, over anything Start had to say.
            if (ScanCapture.CameraAmong(_profile, asked.NotGranted)) _notice = "";
            // Granted now: the scene managers that started without it take it.
            if (TakeRoomAnswers(asked) && _sceneManagersStarted) RestartSceneManagers(true);
            Refresh();
        }

        /// Records what a request came to for the room's permissions; true when one that was missing is granted now.
        private bool TakeRoomAnswers(PermissionOutcome asked)
        {
            bool newlyGranted = false;
            foreach (string permission in _profile.ScenePermissions)
            {
                if (asked.Granted.Contains(permission))
                {
                    newlyGranted |= _roomRefused.Remove(permission) | _roomUnanswered.Remove(permission);
                }
                else if (asked.Refused.Contains(permission))
                {
                    _roomUnanswered.Remove(permission);
                    _roomRefused.Add(permission);
                }
                else if (asked.Unanswered.Contains(permission) && !_roomRefused.Contains(permission))
                {
                    _roomUnanswered.Add(permission);
                }
            }
            return newlyGranted;
        }

        /// What the panel says once the room's permissions were asked for: nothing when all are granted.
        private string RoomNotice()
        {
            if (_roomRefused.Count > 0) return RoomRefusedNotice;
            return _roomUnanswered.Count > 0 ? ScanCapture.WithPromptPlace(RoomUnansweredNotice, _profile) : "";
        }

        /// Starts the scene managers again, so their providers read Space Setup afresh (after the person ran it), or, with
        /// <paramref name="newGrant"/>, start with a scene permission granted since: Meta's providers take it only when
        /// they start, and its raycaster does not start without it.
        private void RestartSceneManagers(bool newGrant)
        {
            foreach (Behaviour manager in new Behaviour[] { _planes, _boxes, _meshes, newGrant ? _raycasts : null })
            {
                if (manager == null || !manager.enabled) continue;
                manager.enabled = false;
                manager.enabled = true;
            }
            Debug.Log("[scan] restarted the scene managers " + (newGrant ? "with the room's layout allowed" : "after Space Setup"));
        }

        // ── The panel ────────────────────────────────────────────────────────────────────────────────────────────────

        /// The panel: above a hand on headsets with hand rays (read from about 55 cm, pressed by touch or by ray), in front
        /// on phones and the desktop (the wide panel). Every button has an icon. Each page keeps its buttons in a grid at the
        /// bottom (Meta's hands guidance puts the controls used most in the lower half, within easy reach), its text
        /// above, and a way back in the bottom-left corner:
        /// <list type="bullet">
        /// <item>Main: Start or Stop (the same place), Add tag, Detect; above them Settings, Space Setup, Withdraw. Withdraw
        /// is in the far corner from Settings, with Space Setup between them (an empty place where there is no Space
        /// Setup): a press meant for Settings must not land on it. It takes two presses as well (OnWithdraw).
        /// Quest's third row keeps Ask, AI model and Sync clear of those actions. Aura uses Details.</item>
        /// <item>Consent: Allow, Not now.</item>
        /// <item>Settings: Back, Type address, Use build's; above them the tagging service, across the panel (on /detect,
        /// beside Detection address and Clear); above that Companion Account and Place.</item>
        /// <item>Tag: Done, Move, Confirm, Delete (and More when its fields need a second page); above them the tag's fields,
        /// a row each, and the pages they open (ScanApp.TagSheet.cs). Move arms the ray: the Moving page, with Back.</item>
        /// <item>Placing: Cancel.</item>
        /// <item>Place (ScanApp.Place.cs): Back, No Place, More; above them two of the Scan server's Places.</item>
        /// <item>Help (ScanApp.Help.cs): Done, Previous, Next on the wrist. Main and Settings offer Help in the title band, left
        /// of the badge: neither page's grid has a free place on every headset.</item>
        /// </list>
        /// Phones and tablets get the screen layout instead (<see cref="BuildPhonePanel"/>).
        private void BuildPanel()
        {
            bool handheld = _rig.LeftRay != null && _rig.RightRay != null;
            if (UsesScreenLayout(_rig.LeftRay != null || _rig.RightRay != null, _traits))
            {
                BuildPhonePanel();
                return;
            }
            _layout = handheld ? Layout.Handheld : Layout.Wide;
            bool aura = handheld && _profile?.DeviceId == "aura";
            _tallWrist = handheld && _traits.IsHeadset;
            Vector2 size = _tallWrist ? HandPanelSize : handheld ? CompactPanelSize : WidePanelSize;
            _panel = WorldPanel.CreateWithTheme("Companion Scan", size, AuraWrist.Palette, _rig.Camera,
                                       _tallWrist ? AuraWrist.Style : handheld ? PanelStyle.Handheld : PanelStyle.Wide);
            if (_tallWrist)
            {
                _panel.Body.lineSpacing = 1.23f;
                _layout = new Layout(30f, 26f, 12f, 10, 14f, 6f, 33f);
            }
            _panel.transform.SetParent(transform, false);
            _panel.distance = _traits.IsHeadset ? 1.2f : 0.8f;
            if (handheld)
            {
                PanelHand preferred = _tallWrist && ConfigOverrides.Store.GetString(MenuHandKey) == "right" ? PanelHand.Right : PanelHand.Left;
                _anchor = HandPanelAnchor.Attach(_panel, _rig, preferred, shown: true);
                // Scan's own placement, closer to the hand than core's default (see PanelLift and PanelOutward). The anchor
                // reads both every frame, so the panel settles there within its follow time.
                _anchor.lift = PanelLift;
                _anchor.outward = PanelOutward;
            }
            // Moving or hiding the hand panel is something else than the second press: an armed Withdraw is put back. While
            // the ray moves a tag (G21), a grip (or the hand's menu gesture) cancels the move: the tag stays where it was.
            if (_anchor != null) _anchor.Toggled += (hand, shown) =>
            {
                if (_mode == Mode.Moving && _pinner.CancelMove())
                {
                    // The grip ends the move rather than hiding the panel: the tag's sheet shows where the panel was.
                    _anchor.Reveal();
                    return;
                }
                bool put = DisarmWithdraw();
                if (StopAsking() || put || _switchHand != null) Refresh();
            };
            UiTheme theme = _panel.Theme;
            if (aura)
            {
                _start = Add(Mode.Main, "Start", "Start scan", UiIcon.Record, ButtonTone.Primary, theme, 0, 0, 3, OnStart);
                _stop = Add(Mode.Main, "Stop", "Stop & save", UiIcon.Stop, ButtonTone.Danger, theme, 0, 0, 3, OnStop);
                _addTag = Add(Mode.Main, "AddTag", "Add tag", UiIcon.TagAdd, ButtonTone.Normal, theme, 0, 1, 3, OnAddTag);
                _detect = Add(Mode.Main, "Detect", "Detect", UiIcon.Detect, ButtonTone.Normal, theme, 0, 2, 3, ToggleDetect);
                Button settings = Add(Mode.Main, "Settings", "Settings", UiIcon.Settings, ButtonTone.Normal, theme, 1, 1, 3, () => Show(Mode.Settings));
                Button details = Add(Mode.Main, "Details", "Details", UiIcon.Room, ButtonTone.Normal, theme, 1, 2, 3, () => Show(Mode.Status));
                Add(Mode.Status, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Main));
                _spaceSetup = Add(Mode.Status, "SpaceSetup", "Space Setup", UiIcon.Room, ButtonTone.Normal, theme, 0, 1, 3, OnSpaceSetup);
                // Use the same safety palette on first render, confirmation and disarming.
                _withdraw = Add(Mode.Status, "Withdraw", "Withdraw", UiIcon.Withdraw, ButtonTone.Caution, _panel.Theme, 0, 2, 3, OnWithdraw);
                _status = ScanStatusView.Create(_panel, ButtonsTop(Mode.Status), spacious: true, rightInset: PanelAnchorInset);
                _wrist = new AuraWrist(_panel, ButtonsTop(Mode.Main), _layout.Gap, _start, _stop, settings, details, _addTag, _detect);
                BuildFloorSync(theme);
                settings.gameObject.AddComponent<AuraTouchAction>();
                details.gameObject.AddComponent<AuraTouchAction>();
            }
            else
            {
                _start = Add(Mode.Main, "Start", "Start scan", UiIcon.Record, ButtonTone.Primary, theme, 0, 0, 3, OnStart);
                _stop = Add(Mode.Main, "Stop", "Stop scan", UiIcon.Stop, ButtonTone.Danger, theme, 0, 0, 3, OnStop);
                _addTag = Add(Mode.Main, "AddTag", "Add tag", UiIcon.TagAdd, ButtonTone.Normal, theme, 0, 1, 3, OnAddTag);
                _detect = Add(Mode.Main, "Detect", "Detect: on", UiIcon.Detect, ButtonTone.Normal, theme, 0, 2, 3, ToggleDetect);
                // Settings and Withdraw at the row's two ends.
                Add(Mode.Main, "Settings", "Settings", UiIcon.Settings, ButtonTone.Normal, theme, 1, 0, 3, () => Show(Mode.Settings));
                _spaceSetup = Add(Mode.Main, "SpaceSetup", "Space Setup", UiIcon.Room, ButtonTone.Normal, theme, 1, 1, 3, OnSpaceSetup);
                _withdraw = Add(Mode.Main, "Withdraw", "Withdraw", UiIcon.Withdraw, ButtonTone.Caution, _panel.Theme, 1, 2, 3, OnWithdraw);
                _status = ScanStatusView.Create(_panel, ButtonsTop(Mode.Main), spacious: _tallWrist && !HasQuestToolsRow, rightInset: PanelAnchorInset);
                if (HasQuestToolsRow) BuildFloorSync(theme);
            }
            if (_anchor != null) AddPanelAnchor(theme);
            if (_tallWrist) AddHandSwitch(theme);
            AddHelpButton(Mode.Main, theme);

            AddConsentPage(theme);
            _localSettings = _tallWrist && PosesOnly;
            if (_localSettings) AddLocalSettings(theme);
            else
            {
                Add(Mode.Settings, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Main));
                Add(Mode.Settings, "EditServer", aura ? "Edit server" : "Type address", UiIcon.Keyboard, ButtonTone.Normal, theme, 0, 1, 3, OnEditServer);
                _resetServer = Add(Mode.Settings, "ResetServer", aura ? "Default" : "Use build's", UiIcon.Reset, ButtonTone.Normal, theme, 0, 2, 3, OnResetServer);
                _backend = Add(Mode.Settings, "Backend", "Tagging: /infer", UiIcon.Swap, ButtonTone.Normal, theme, 1, 0, 3, ToggleBackend, 3);
                AddDetectionButtons(theme);
                AddHelpButton(Mode.Settings, theme);
                AddAccountPage(theme);
                BuildCompanion(theme);
                // Settings' top row: Companion Account over two columns, and Place, where the scans go (G20).
                AddPlaceEntry(Mode.Settings, 2, 2);
                if (_tallWrist && _chooseModel != null) BuildWristSettings(theme);
            }
            AddTagPage(theme);
            AddHelpPage(theme);
            AddPlacePage(theme);
            Add(Mode.Placing, "Cancel", "Cancel", UiIcon.Close, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Main));
            if (_tallWrist) ScanSurface.Finish(_panel);
            Show(Mode.Main);
        }

        // One control stays in the same corner across every page, including sign-in, Help and consent.
        // Its hit area lives in the header, outside the rows reserved for scan actions.
        private float PanelAnchorSide => Mathf.Min(_layout.Small + 2f, _panel.Style.TitleBand - 1f);
        private float PanelAnchorInset => _anchor == null ? 0f : PanelAnchorSide + 7f;

        // The label names the destination, including when this panel is pinned in the room.
        private void AddHandSwitch(UiTheme theme)
        {
            _switchHand = WorldUi.AddButton(_panel.Content, "SwitchHand", "", theme, 9, UiIcon.Swap, ButtonTone.Normal, 11f, _layout.Corner);
            var rect = (RectTransform)_switchHand.transform;
            rect.anchorMin = rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(1f, 0.5f);
            rect.sizeDelta = new Vector2(SwitchHandWidth, PanelAnchorSide);
            rect.anchoredPosition = new Vector2(-(_status.BadgeWidth + _layout.Gap + PanelAnchorInset), _panel.Style.TitleBand * 0.5f);
            _switchHand.gameObject.AddComponent<AuraTouchAction>();
            _switchHand.onClick.AddListener(() => _pendingWrist = _anchor.Hand == PanelHand.Left ? PanelHand.Right : PanelHand.Left);
        }

        private void MoveMenuTo(PanelHand hand)
        {
            // Summon also unpins and provides a reachable front fallback while tracking catches up.
            DisarmWithdraw();
            _anchor.Summon(hand);
            var store = ConfigOverrides.Store;
            store.SetString(MenuHandKey, hand == PanelHand.Right ? "right" : "left");
            store.Save();
            Refresh();
        }

        private void AddPanelAnchor(UiTheme theme)
        {
            float band = _panel.Style.TitleBand;
            float side = PanelAnchorSide;
            Button button = WorldUi.AddButton(_panel.Content, "PanelAnchor", "", theme, _layout.Font, UiIcon.Anchor,
                                              ButtonTone.Normal, side * 0.72f, _layout.Corner);
            var rect = (RectTransform)button.transform;
            rect.anchorMin = rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(1f, 0.5f);
            rect.sizeDelta = new Vector2(side, side);
            rect.anchoredPosition = new Vector2(0f, band * 0.5f);
            var visual = button.GetComponent<IconButton>();
            visual.Layout();
            Image check = WorldUi.AddIcon(rect, "Anchored", UiIcon.Check, theme.PrimaryText, side * 0.34f);
            check.rectTransform.anchorMin = check.rectTransform.anchorMax = Vector2.one;
            check.rectTransform.anchoredPosition = new Vector2(-side * 0.19f, -side * 0.20f);
            check.enabled = false;
            if (_wrist != null)
            {
                // The empty header margins give the fingertip a 41 x 34 mm target.
                button.image.raycastPadding = new Vector4(-5f, -3f, -8f, -3f);
                button.gameObject.AddComponent<AuraTouchAction>();
            }
            button.onClick.AddListener(() =>
            {
                if (_wrist != null && _anchor.Pinned) _pendingWrist = _anchor.Hand;
                else _anchor.SetPinned(!_anchor.Pinned);
            });
            _anchor.PinChanged += pinned =>
            {
                if (Debug.isDebugBuild) Debug.Log(XrInputDiagnostics.Tag + (pinned ? " menu locked" : " menu released"));
                ButtonTone tone = pinned ? ButtonTone.Primary : ButtonTone.Normal;
                button.colors = WorldUi.Colors(theme.FillFor(tone));
                visual.Icon.color = theme.InkFor(tone);
                check.enabled = pinned;
                bool disarmed = DisarmWithdraw();
                if (disarmed || _mode == Mode.Help || _mode == Mode.Main) Refresh();
            };
        }

        /// The detection service's address and Clear, beside the tagging service while that is /detect (LayoutSettings).
        /// The service has no default and no build setting, so this is how a phone or headset gets its address.
        private void AddDetectionButtons(UiTheme theme)
        {
            _editDetection = Add(Mode.Settings, "EditDetection", "Detection address", UiIcon.Keyboard, ButtonTone.Normal, theme, 1, 1, 3, OnEditDetection);
            _clearDetection = Add(Mode.Settings, "ClearDetection", "Clear", UiIcon.Close, ButtonTone.Normal, theme, 1, 2, 3, OnClearDetection);
        }

        /// Settings' middle rows for the tagging service. On /detect the tagging service shares its row with the detection
        /// address's buttons, and a phone's Withdraw moves up beside Companion Account to make the room: a row more would
        /// take the page's text from the hand panel and from a phone held sideways.
        private void LayoutSettings()
        {
            if (_localSettings) return;
            bool detect = _pinner.backend == DetectionPinner.Backend.Detect;
            bool phone = _dock != null;
            _editDetection.gameObject.SetActive(detect);
            _clearDetection.gameObject.SetActive(detect);
            if (_settingsRows != null) { LayoutWristSettings(detect); return; }
            // "Delete held", while it shows, is beside Companion Account on a phone. Elsewhere that row can hold Ask AI and Place
            // already, so it ends the tagging service's row, on /detect in the place of the address's Clear.
            bool held = _deleteHeld != null && _deleteHeld.gameObject.activeSelf;
            if (held && !phone) _clearDetection.gameObject.SetActive(false);
            PlaceInGrid((RectTransform)_backend.transform, Mode.Settings, 1, 0, 3, detect ? 1 : phone || held ? 2 : 3);
            if (held) PlaceInGrid((RectTransform)_deleteHeld.transform, Mode.Settings, phone ? 2 : 1, phone && detect ? 1 : 2, 3, 1);
            if (!phone) return;
            PlaceInGrid((RectTransform)_withdraw.transform, Mode.Settings, detect ? 2 : 1, 2, 3, 1);
            PlaceInGrid((RectTransform)_accountEntry.transform, Mode.Settings, 2, 0, 3, (detect ? 2 : 3) - (held ? 1 : 0));
        }

        /// Settings' "Companion Account" entry, across the top row (a phone on /detect has Withdraw beside it; a headset's has
        /// Place beside it), and the sign-in page it opens (core's AccountPage, in this panel's content, measured like the
        /// panel's own pages). Cancel or Back on it comes back to Settings.
        private void AddAccountPage(UiTheme theme)
        {
            // On headsets Place has the row's third column (BuildPanel); a phone's row is laid out by LayoutSettings.
            _accountEntry = Add(Mode.Settings, "Account", "Companion Account", UiIcon.Account, ButtonTone.Normal, theme, 2, 0, 3, OpenAccount,
                                _dock != null ? 3 : 2);
            var metrics = AccountPage.Metrics.For(_panel.Style, _layout.Button, _layout.Gap, _layout.Font, _layout.Icon, _layout.Corner);
            _accountPage = AccountPage.Create(_panel.Content, theme, metrics, _account);
            // Keep the high-luminance code on an optical display, even with the common Scan palette.
            if (_traits.Display == DisplayKind.OpticalSeeThrough) _accountPage.CodeText.color = UiTheme.Additive.Accent;
            // "Companion Account" once signed in, "Sign in to Companion" until then, as the page changes.
            _accountPage.TitleTarget = _panel.Title;
            _accountPage.Closed += () =>
            {
                // A sign-in asked for after a 401 is done once signed in: its notice would only mislead in Settings now.
                if (_account.SignIn != null && _account.SignIn.State == DeviceSignInState.SignedIn) _notice = "";
                Show(_accountReturn);
            };
            foreach (Button button in _accountPage.Buttons) Register(Mode.Account, button);
            BuildPortalPair(theme);
            if (_dock == null) return;
            // On a phone the code is approved on the phone itself, in its browser: the page's open button, in Sign out's
            // place while a code shows (review of the iOS clients, 2026-12-02, U-06).
            _accountPage.OpenInBrowserLabel = OpenInBrowserLabel;
            Register(Mode.Account, _accountPage.OpenInBrowserButton);
        }

        /// <summary>
        /// The sign-in page's open button on a phone or tablet, under the name the sign-in contract gives it on every phone
        /// (LOGIN-01): it opens the Portal's address with the code in it (verification_uri_complete) in the person's
        /// default browser, Safari on iOS unless they chose another. It was "Open in Safari" on iOS and "Open link" on
        /// Android until 2026-12-05.
        /// <para>In the page's third column it takes two lines on a phone held upright, its words whole: core's page gives
        /// it a row of its own across the page in the proposals patch (part 1), with the contract's Copy code beside New
        /// code.</para>
        /// </summary>
        internal const string OpenInBrowserLabel = "Open sign-in page";

        /// Opens the sign-in page and starts the sign-in (a code, or the account when signed in already).
        private void OpenAccount()
        {
            _accountReturn = _portalPair != null && _mode != Mode.Settings ? Mode.Main : Mode.Settings;
            Show(Mode.Account);
            _accountPage.Open();
        }

        /// <summary>
        /// The phone's and tablet's panel, on the screen (<see cref="WorldPanel.CreateOnScreen"/>, measured in dp): the wide
        /// world card covered most of the camera view, which on a phone is the very view being scanned.
        /// <list type="bullet">
        /// <item>Main: the dock alone (<see cref="ScanPhoneDock"/>), over the camera view: the bar along the screen's lower
        /// edge (Start or Stop, Add tag, Detect, Settings) and the state chip at the top, which opens the Status page.</item>
        /// <item>Status: the status rows (as the headsets' main page shows them), Back, Place and Help.</item>
        /// <item>Consent, Tag, Placing, Help and Place: as on headsets, but the tag's sheet has no Move: a finger holds a pin
        /// to move it. Settings: as on headsets, with Withdraw beside the tagging service (Space Setup is Quest's), no Place
        /// (it is on the Status page), and no icon before its title, which leaves the title band's room to Help.</item>
        /// </list>
        /// Every page but Main fills the screen's safe area, and only while it is open.
        /// </summary>
        private void BuildPhonePanel()
        {
            _layout = Layout.Phone;
            _panel = WorldPanel.CreateOnScreenWithTheme("Companion Scan", AuraWrist.Palette, _rig.Camera, PanelStyle.Screen);
            _panel.transform.SetParent(transform, false);
            _dock = ScanPhoneDock.Create(_panel);
            // A turned screen has room for another number of rows: an open tag page is built again for it.
            _panel.ScreenArea.Changed += () =>
            {
                if (IsTagPage(_mode)) Show(_mode, !FrozenForTests);
            };
            UiTheme theme = _panel.Theme;

            _start = AddToBar("Start", "Start scan", UiIcon.Record, ButtonTone.Primary, 0, OnStart);
            _stop = AddToBar("Stop", "Stop scan", UiIcon.Stop, ButtonTone.Danger, 0, OnStop);
            _addTag = AddToBar("AddTag", "Add tag", UiIcon.TagAdd, ButtonTone.Normal, 1, OnAddTag);
            _detect = AddToBar("Detect", "Detect: on", UiIcon.Detect, ButtonTone.Normal, 2, ToggleDetect);
            AddToBar("Settings", "Settings", UiIcon.Settings, ButtonTone.Normal, 3, () => Show(Mode.Settings));
            _dock.Chip.onClick.AddListener(() => Show(Mode.Status));
            Register(Mode.Main, _dock.Chip);

            Add(Mode.Status, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Main));
            // Help from the main view: on the page the chip opens. The bar's four buttons keep their labels whole; a fifth
            // column would shrink "Start scan" below 12 sp on a phone held upright.
            Add(Mode.Status, "Help", HelpLabel, UiIcon.Book, ButtonTone.Normal, theme, 0, 2, 3, () => OpenHelp(Mode.Status));
            // Where the scans go (G20), between them: the phone's Settings has no room left for it on /detect.
            AddPlaceEntry(Mode.Status, 0, 1);
            _status = ScanStatusView.Create(_panel, ButtonsTop(Mode.Status));

            AddConsentPage(theme);
            Add(Mode.Settings, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Main));
            Add(Mode.Settings, "EditServer", "Type address", UiIcon.Keyboard, ButtonTone.Normal, theme, 0, 1, 3, OnEditServer);
            _resetServer = Add(Mode.Settings, "ResetServer", "Use build's", UiIcon.Reset, ButtonTone.Normal, theme, 0, 2, 3, OnResetServer);
            _backend = Add(Mode.Settings, "Backend", "Tagging: /infer", UiIcon.Swap, ButtonTone.Normal, theme, 1, 0, 3, ToggleBackend, 2);
            _withdraw = Add(Mode.Settings, "Withdraw", "Withdraw", UiIcon.Withdraw, ButtonTone.Caution, theme, 1, 2, 3, OnWithdraw);
            AddDetectionButtons(theme);
            AddHelpButton(Mode.Settings, theme);
            AddAccountPage(theme);
            AddTagPage(theme);
            AddHelpPage(theme);
            AddPlacePage(theme);
            Add(Mode.Placing, "Cancel", "Cancel", UiIcon.Close, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Main));
            // The capture's start-up summary goes to the log. Its launch may have said more by now, of scans that waited on the
            // device: that is a message.
            _dock.Seed(_profile.Summary);
            Show(Mode.Main);
        }

        private void AddConsentPage(UiTheme theme)
        {
            int columns = _wrist == null ? 2 : 3;
            if (_wrist != null)
            {
                _consentToggle = Add(Mode.Consent, "SharingDetails", "Details", UiIcon.Book, ButtonTone.Normal, theme, 0, 1, 3, () =>
                {
                    _consentExpanded = !_consentExpanded;
                    RefreshConsent();
                });
            }
            Add(Mode.Consent, "Allow", ScanConsent.Allow, UiIcon.Check, ButtonTone.Primary, theme, 0, 0, columns, () =>
            {
                string server = _capture.ServerAddress;
                // What was held has its time to go up from now, however long it was held.
                if (ScanConsent.IsHeld(server)) _capture.SendingResumes(server);
                ScanConsent.Grant(server);
                Show(Mode.Main);
                BeginScan();
            });
            Add(Mode.Consent, "Decline", ScanConsent.Decline, UiIcon.Close, ButtonTone.Normal, theme, 0, columns - 1, columns, () => Show(Mode.Main));
        }

        private void ToggleDetect()
        {
            _pinner.detect = !_pinner.detect;
            Refresh();
        }

        /// Switches tagging between /infer and /detect. Only while no scan is running: the consent a scan started with names
        /// where its photos go (OnStart), and /detect sends them to another server.
        private void ToggleBackend()
        {
            if (Phase != ScanCapture.Phase.Idle)
            {
                _notice = "stop the scan before changing the tagging service";
                Refresh();
                return;
            }
            _pinner.backend = _pinner.backend == DetectionPinner.Backend.Infer ? DetectionPinner.Backend.Detect : DetectionPinner.Backend.Infer;
            // The detection address's buttons come and go with /detect.
            Show(_mode);
        }

        /// A button in column <paramref name="column"/> of the phone's bar, on the main page.
        private Button AddToBar(string name, string text, UiIcon icon, ButtonTone tone, int column, UnityEngine.Events.UnityAction onClick)
        {
            Button button = _dock.AddButton(name, text, icon, tone, column);
            DisarmsWithdraw(button);
            button.onClick.AddListener(onClick);
            Register(Mode.Main, button);
            return button;
        }

        /// A press of any button but Withdraw puts an armed Withdraw back (OnWithdraw), before the button's own action, so
        /// what that action shows next is not the arming's notice.
        private void DisarmsWithdraw(Button button)
        {
            button.onClick.AddListener(() =>
            {
                if (button != _withdraw) DisarmWithdraw();
                if (button != _deleteHeld) DisarmDeleteHeld();
                if (button != _askedButton) StopAsking();
            });
        }

        private void Register(Mode mode, Button button)
        {
            if (!_buttons.TryGetValue(mode, out List<Button> list)) _buttons[mode] = list = new List<Button>();
            list.Add(button);
            // Navigation is reversible. Save, sign-out and consent still require release.
            if (_wrist != null && (button.name == "Help" || (mode == Mode.Settings && button.name == "Account")))
                button.gameObject.AddComponent<AuraTouchAction>();
        }

        /// A button in row <paramref name="row"/> (0 at the bottom) of its page's grid, in column <paramref name="column"/> of
        /// <paramref name="columns"/> and <paramref name="span"/> columns wide, with the grid's gap between it and its
        /// neighbours. Every button can be pressed by touch (the rig's poke) as well as by a ray, a tap or the mouse.
        private Button Add(Mode mode, string name, string text, UiIcon icon, ButtonTone tone, UiTheme theme, int row, int column, int columns,
                           UnityEngine.Events.UnityAction onClick, int span = 1)
        {
            float[] heights = RowHeights(mode);
            float height = heights[Mathf.Clamp(row, 0, heights.Length - 1)];
            float iconSize = row > 0 && IsTagPage(mode) ? Mathf.Min(_layout.Icon, height * 0.5f) : _layout.Icon;
            Button button = WorldUi.AddButton(_panel.Content, name, text, theme, _layout.Font, icon, tone, iconSize, _layout.Corner);
            PlaceInGrid((RectTransform)button.transform, mode, row, column, columns, span);
            button.GetComponent<IconButton>().Layout();
            DisarmsWithdraw(button);
            button.onClick.AddListener(onClick);
            Register(mode, button);
            return button;
        }

        /// Puts a button in row <paramref name="row"/> of its page's grid as it is now, in column <paramref name="column"/>
        /// of <paramref name="columns"/>, <paramref name="span"/> columns wide.
        private void PlaceInGrid(RectTransform rect, Mode mode, int row, int column, int columns, int span)
        {
            float[] heights = RowHeights(mode);
            float height = heights[Mathf.Clamp(row, 0, heights.Length - 1)];
            float gap = _layout.Gap;
            float bottom = RowBottom(heights, row);
            // Equal columns with the gap between them: column c starts at c/n of (width + gap) and ends a gap short of the next.
            float from = (float)column / columns, to = (float)(column + span) / columns;
            WorldUi.Stretch(rect, new Vector2(from, 0f), new Vector2(to, 0f), new Vector2(from * gap, bottom), new Vector2(to * gap - gap, bottom + height));
        }

        private float RowBottom(float[] heights, int row)
        {
            float y = 0f;
            for (int i = 0; i < row && i < heights.Length; i++) y += heights[i] + _layout.Gap;
            return y;
        }

        /// Where the text above a page's buttons starts, in canvas units above the content's lower edge.
        private float ButtonsTop(Mode mode)
        {
            float[] heights = RowHeights(mode);
            return RowBottom(heights, heights.Length - 1) + heights[heights.Length - 1] + _layout.Gap;
        }

        private void Show(Mode mode) => Show(mode, true);

        /// Shows a page's buttons and text; without <paramref name="refresh"/> (tests) the page is not checked against the
        /// scan's state, which would send the placing page back to the main one while no scan records.
        private void Show(Mode mode, bool refresh)
        {
            EndInspection();
            // Another page (or the same one anew) is something else than Withdraw's second press.
            DisarmWithdraw();
            DisarmDeleteHeld();
            StopAsking();
            if (IsTagPage(mode) && !IsTagPage(_mode)) _editsBeforeTagPage = _pinner.EditCount;
            Mode was = _mode;
            if (was == Mode.FloorSync) CloseFloorSync();
            _steps?.Hide();
            if (was == Mode.Ask || was == Mode.Models)
            {
                bool switching = (was == Mode.Ask && mode == Mode.Models) || (was == Mode.Models && mode == Mode.Ask);
                bool keep = switching && MayAskAboutWalk(AskServer);
                CloseCompanion(keepDraft: keep, keepFocus: keep);
            }
            if (was == Mode.Account && mode != Mode.Account)
            {
                StopPortalReader();
                if (_accountFields != null) foreach (var field in _accountFields) field.enabled = true;
                _returnAfterApproval = false;
            }
            _mode = mode;
            if (mode != Mode.Tag) _confirmDelete = false;
            _confirmRemove = null;
            _panel.Body.supportRichText = false;
            // A tag page is built for what it shows now; on a phone it is a sheet along the screen's lower edge, and every
            // other page fills the screen.
            if (IsTagPage(mode)) BuildTagPage(mode);
            else if (_panel.OnScreen) _panel.SetCardHeight(0f);
            foreach (KeyValuePair<Mode, List<Button>> pair in _buttons)
            {
                foreach (Button button in pair.Value) button.gameObject.SetActive(pair.Key == mode);
            }
            // The sign-in page shows its own buttons for its state (after the loop above showed them all).
            if (_accountPage != null) _accountPage.SetVisible(mode == Mode.Account);
            if (_licencesPage != null) _licencesPage.SetVisible(mode == Mode.Licences);
            // Settings shows the detection address's buttons only on /detect (likewise after the loop).
            if (_settingsRows != null) _settingsRows.gameObject.SetActive(mode == Mode.Settings);
            if (mode == Mode.Settings) LayoutSettings();
            RefreshDeleteHeld();
            // The phone's main page has no card: its buttons are in the dock.
            if (_dock == null || mode != Mode.Main)
                WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, ButtonsTop(mode)), _wrist != null ? new Vector2(0, -6) : Vector2.zero);
            // The status rows show on the main page (the phone's Status page); the others show their own text (the sign-in
            // page has its own texts).
            bool rows = StatusRowsShown;
            if (_status != null) _status.SetVisible(rows && (_wrist == null || mode == Mode.Status));
            _wrist?.Show(mode == Mode.Main);
            if (mode != Mode.Consent) _consentExpanded = false;
            _wrist?.HideSharing();
            _panel.Body.gameObject.SetActive(!rows && mode != Mode.Account && mode != Mode.Licences);
            ShowHandHelp(mode == Mode.Help);
            // Every page's text is the panel's body size, and wraps at it. The consent page and the tag pages were a size
            // smaller: the words a person agrees to, and a tag's fields, in 8 mm text on the hand panel, whose body text is
            // 9 mm (GAP-09, 2026-12-05).
            _panel.Body.fontSize = _panel.Style.BodySize;
            if (_dock != null)
            {
                // A phone shows its main page as the dock alone, over the camera view; every other page fills the screen,
                // and only while it is open.
                bool page = mode != Mode.Main;
                _panel.SetCardVisible(page);
                _dock.SetVisible(!page);
            }
            // A short landscape screen, or a hand panel's Settings with much to say: a long page's text gets a little smaller
            // rather than lose its last lines. Best fit keeps the full size whenever the page holds the text. The consent page
            // needs it on a phone held sideways, where the line cut off would be the server it asks about; on a phone it never
            // goes under MinBodySizeOnScreen (G5 of the Scan parity review, 2026-12-04).
            _panel.Body.resizeTextForBestFit = _dock != null || mode == Mode.Settings || mode == Mode.Connection || _wrist != null;
            _panel.Body.resizeTextMaxSize = _panel.Body.fontSize;
            _panel.Body.resizeTextMinSize = _dock != null ? Mathf.Min(_panel.Body.fontSize, MinBodySizeOnScreen)
                                                          : Mathf.Max(1, _panel.Body.fontSize - 3);
            bool canSwap = _switchHand != null && (mode == Mode.Main || mode == Mode.Settings || mode == Mode.Help);
            if (_switchHand != null) _switchHand.gameObject.SetActive(canSwap);
            _panel.SetTitleIcon(canSwap ? UiIcon.None : TitleIcon(mode));
            if (mode == Mode.Ask && _panel.TitleIcon != null) SetOrb(_panel.TitleIcon);
            // Leave both header targets reachable without shrinking the status or covering the title.
            float beforeBadge = _helpInTitle.Contains(mode) ? _helpWidth + _layout.Gap : 0f;
            if (canSwap) beforeBadge += SwitchHandWidth + _layout.Gap;
            if (_status != null) _status.KeepTitleClear(beforeBadge);
            // A tag the ray moves stays where it was when its page closes any other way than a drop, Back or a grip (G21): the
            // sign-in page opening at Stop, say. Ended once the new page shows, so the move's notice and refresh go to it.
            if (was == Mode.Moving && mode != Mode.Moving) _pinner.CancelMove();
            if (refresh) Refresh();
        }

        /// The smallest a page's text gets on a phone's screen, where best fit may shrink it (a short landscape screen):
        /// 12 sp, Material's smallest body size (Body small), three under the card's 15 sp. On headsets the text wraps at the
        /// panel's body size, and only Settings on a hand panel may shrink, by three at most.
        internal const int MinBodySizeOnScreen = 12;

        /// The status rows show on headsets' main page, and on the phone's Status page (its main page is the dock).
        private bool StatusRowsShown => _dock != null ? _mode == Mode.Status : _mode == Mode.Main || (_wrist != null && _mode == Mode.Status);

        private UiIcon TitleIcon(Mode mode)
        {
            switch (mode)
            {
                case Mode.Consent: return UiIcon.Keyframes;
                // A phone's title band also holds the Help button and the badge: held upright, "Settings" keeps its full
                // size only without the icon.
                case Mode.Settings: return _dock != null ? UiIcon.None : UiIcon.Settings;
                case Mode.Connection: return UiIcon.Server;
                case Mode.Account: return UiIcon.Account;
                case Mode.Ask: return UiIcon.Tagging;
                case Mode.Models: return UiIcon.Server;
                case Mode.Help:
                case Mode.Licences: return UiIcon.Book;
                case Mode.Tag:
                case Mode.TagType:
                case Mode.TagField:
                case Mode.TagAdd:
                case Mode.TagNewType:
                case Mode.Moving:
                    return _pinner != null && _pinner.Book.TryGet(_tagKey ?? "", out TaggedObject item) ? TagIcons.For(item.Label) : UiIcon.Tag;
                case Mode.FloorSync: return UiIcon.Pin;
                case Mode.Placing: return UiIcon.TagAdd;
                case Mode.Place: return UiIcon.Room;
                default: return UiIcon.App;
            }
        }

        /// Tests only: shows a page as its buttons would (the tag page needs a listed object: see <see cref="ShowTagForTests"/>).
        internal void ShowForTests(string page)
        {
            Show((Mode)Enum.Parse(typeof(Mode), page), false);
        }

        /// Tests only: opens the tag sheet for an object of the tag book, and fills it in from the tag (unless the panel is
        /// frozen for the test); its other pages: <see cref="ShowTagPageForTests"/>.
        internal void ShowTagForTests(string key)
        {
            _tagKey = key;
            ResetTagPages();
            Show(Mode.Tag);
        }

        /// Tests only: the panel shows the scan in this phase (by name; null for the capture's own) without starting one,
        /// so nothing is sent anywhere.
        internal void SetPhaseForTests(string phase)
        {
            _phaseForTests = string.IsNullOrEmpty(phase) ? (ScanCapture.Phase?)null : (ScanCapture.Phase)Enum.Parse(typeof(ScanCapture.Phase), phase);
            Refresh();
        }

        /// Tests only: a notice, as the app's own actions leave one.
        internal void NoticeForTests(string text)
        {
            _notice = text ?? "";
            Refresh();
        }

        /// The panel's pages, by name, and the buttons on each (tests and agent tools list them).
        internal IReadOnlyDictionary<string, IReadOnlyList<Button>> ButtonsByPage()
        {
            var pages = new Dictionary<string, IReadOnlyList<Button>>();
            foreach (KeyValuePair<Mode, List<Button>> pair in _buttons) pages[pair.Key.ToString()] = pair.Value;
            return pages;
        }

        /// The page shown now.
        internal string Page => _mode.ToString();

        // ── Scanning and consent ─────────────────────────────────────────────────────────────────────────────────────

        private void OnStart()
        {
            // First, as neither a server nor a consent would help: there would be no photo to send.
            if (TrackingProblem() is string noTracking)
            {
                _notice = noTracking;
                Refresh();
                return;
            }
            // The Companion Account's Scan server is being looked up: the scan waits for it. Until 2026-12-05 a Start in the
            // meantime sent the whole scan to the typed or built-in address, which the person did not pick on the Portal.
            if (!PosesOnly && WaitsForAccountServer())
            {
                _notice = FindingServerNotice;
                Refresh();
                return;
            }
            // No address is built in, and with none set (and none from the Companion Account) there is nothing to ask about.
            // One that is set but cannot be used is asked about as before, and the consent page says so. A device that only
            // keeps its poses needs no server.
            if (!PosesOnly && _clientServer.Status == EndpointStatus.NotConfigured)
            {
                // Signed in, "sign in" would contradict Settings, which says the account is signed in and why it gives none.
                _notice = SignedInToPortal ? NoAccountServerNotice : NoServerNotice;
                Refresh();
                return;
            }
            // The yes kept is for the Scan server alone: on /detect, whose photos go to the detection service too, the page
            // asks at every Start.
            bool detect = OnDetect;
            if (detect || !ScanConsent.IsGranted(_capture.ServerAddress))
            {
                // The page does not show which version of the words it asks about; the device log does.
                Debug.Log("[scan] asking for consent: version " + ScanConsent.RecordVersion(detect) + " of the words, for " + _profile.DeviceId);
                Show(Mode.Consent);
                return;
            }
            BeginScan();
        }

        /// <summary>
        /// Whether Start waits for the Companion Account's Scan server (OnStart): while a look-up is under way, and after
        /// one the Portal gave no answer to, which Start asks again unless it ended under StartAsksAgainSeconds ago. With an
        /// address to fall back to, a look-up holds Start for StartWaitsForLookupSeconds at most: a Portal that does not
        /// answer does not keep the person from scanning, and a server found later is used from the next scan on. Nor does
        /// Start ask again after a look-up whose servers gave no answer about the sign-in from here
        /// (ScanServerLookup.Silent), while it has an address to fall back to: off the person's tailnet each Start would wait
        /// out the time a server gets to answer (ScanServerFinder.ProbeTimeoutSeconds). The look-up is asked again in the
        /// background (LookAgainLater).
        /// </summary>
        private bool WaitsForAccountServer()
        {
            bool fallBack = _clientServer.Status != EndpointStatus.NotConfigured;
            if (LookupWaits && _lookupGotNoAnswer && !(_lookupWasSilent && fallBack) && Time.unscaledTime - _lookupEndedAt >= StartAsksAgainSeconds)
                FindAccountServerAgain();
            if (!_findingServer) return false;
            return !fallBack || Time.unscaledTime - _lookupStartedAt < StartWaitsForLookupSeconds;
        }

        /// How long Start waits for a look-up of the account's Scan server when there is an address to fall back to, and how
        /// soon after one the Portal gave no answer to Start asks again.
        internal const float StartWaitsForLookupSeconds = 10f;
        internal const float StartAsksAgainSeconds = 5f;

        /// Signed in to the CI Portal, whether or not the account gives a Scan server.
        private bool SignedInToPortal => _account != null && _account.Portal != null && _account.Portal.HasSession;

        /// What Start says with no Scan server to send to: signed out, and signed in to an account that gives none this
        /// device can use; and while it waits for the Companion Account's.
        internal const string NoServerNotice = "no Scan server is set: sign in to your Companion Account, or type an address (Settings)";
        internal const string NoAccountServerNotice = "your Companion Account gives no Scan server this device can use: Settings says why, and an address can be typed there";
        internal const string FindingServerNotice = "finding your Scan server through your Companion Account: press Start again in a moment";

        private void BeginScan()
        {
            // AR may have been found missing while the consent page was open.
            if (TrackingProblem() is string noTracking)
            {
                _notice = noTracking;
                Refresh();
                return;
            }
            if (ScanConsent.TryGetGrant(_capture.ServerAddress, out string agreedAt))
            {
                _pinner.SetConsent(ScanConsent.RecordVersion(OnDetect), agreedAt, _capture.ServerAddress);
            }
            TakePlaceForScan();
            _notice = StartNotice();
            _capture.StartScan();
        }

        /// What a scan says as it starts: that it runs without tags when /detect has nowhere to send frames, since no
        /// request would fail and say so; otherwise nothing.
        internal string StartNotice()
        {
            string problem = _pinner.detect ? DetectionProblem() : null;
            return problem != null ? "not tagging: " + problem + " (Settings > Detection address)" : "";
        }

        /// Seconds a first press of Withdraw stays armed: a second press within them withdraws (OnWithdraw).
        internal const int WithdrawConfirmSeconds = 4;

        /// What an armed Withdraw reads, and what the panel says while it is armed. Withdraw means what it means on the web:
        /// it deletes what this device sent for the scan from the Scan server (and sends nothing more of it).
        internal const string ConfirmWithdrawLabel = "Confirm withdraw";
        internal static readonly string WithdrawArmedNotice = WithdrawArmedNoticeFor("this scan");

        private static string WithdrawArmedNoticeFor(string scan) =>
            "Withdraw deletes what this device sent for " + scan + " from the Scan server, and sends no more of it. Press " +
            ConfirmWithdrawLabel + " within " + WithdrawConfirmSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            " seconds to go on.";

        /// What an armed Withdraw says when the app was started again since the scan it deletes (ScanCapture.WithdrawsEarlierScan):
        /// the panel shows none, so it says which, by when it began (null when an earlier version kept it and did not say).
        internal static string WithdrawArmedEarlierNotice(DateTime? beganUtc) =>
            WithdrawArmedNoticeFor(beganUtc is DateTime began
                ? "the scan of " + began.ToLocalTime().ToString("d MMM, HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "an earlier scan");

        /// What an armed Withdraw says on a headset that sends nothing (PosesOnly: the PICO 4 Pro), where it deletes the
        /// scan's recording kept on the headset (ScanCapture.WithdrawConsent).
        internal static readonly string WithdrawArmedKeptNotice =
            "Withdraw deletes this scan's recording on this headset. Press " + ConfirmWithdrawLabel + " within " +
            WithdrawConfirmSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " seconds to go on.";

        /// What an armed Withdraw says while a new scan is still starting, when it cancels only that start
        /// (ScanCapture.WithdrawConsent) and the scan before it stays.
        internal static readonly string WithdrawArmedStartNotice =
            "Withdraw cancels this new scan before it starts; nothing already saved is deleted. Press " + ConfirmWithdrawLabel +
            " within " + WithdrawConfirmSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " seconds to go on.";

        /// <summary>
        /// Withdraw deletes what this device sent for the scan, so it takes two presses. The first arms it: the danger fill,
        /// "Confirm withdraw", and a notice that says what it does, for <see cref="WithdrawConfirmSeconds"/>. A second press
        /// within them withdraws. Anything else puts it back (DisarmWithdraw): another button, another page, the hand panel
        /// moved or hidden, another Scan server, or the time running out. When it would delete another scan than the first
        /// press asked about, it asks again.
        /// <para>Once withdrawn, what the panel says next is the withdrawal's own (deleting, then deleted or why not), never an
        /// older notice: before 2026-12-01 a tag edit's notice stayed and hid the confirmation. It says deleted only once the
        /// server confirms it; until then Settings says the withdrawal is not confirmed yet.</para>
        /// </summary>
        private void OnWithdraw()
        {
            if (!WithdrawArmed || _capture.WithdrawTarget != _withdrawArmedFor)
            {
                ArmWithdraw();
                return;
            }
            DisarmWithdraw();
            _notice = "";
            if (_capture.CurrentPhase == ScanCapture.Phase.Preparing || _capture.CurrentPhase == ScanCapture.Phase.Opening)
            {
                // Only the new scan is called off: the next Start asks again, and an earlier scan's data still goes up,
                // unless it was an Allow with no scan since that released it from an earlier Withdraw.
                ScanConsent.WithdrawNewScan(_capture.ServerAddress);
            }
            else
            {
                // The scan being withdrawn may have gone to another server than the settings name now.
                ScanConsent.Withdraw(_capture.ServerAddress);
                ScanConsent.Hold(_capture.LastScanServer);
            }
            _capture.WithdrawConsent();
            // A phone's Withdraw is on Settings, where nothing showed the withdrawal (phone emulator, 2026-12-01): back on
            // the main view the dock's chip and message say what happens.
            if (_dock != null && _mode != Mode.Main) Show(Mode.Main);
            else Refresh();
        }

        /// True between Withdraw's first press and the end of its time, unless something else came first.
        private bool WithdrawArmed => _withdrawArmedUntil >= 0f && Time.unscaledTime < _withdrawArmedUntil;

        /// Tests only: whether Withdraw waits for its second press.
        internal bool WithdrawArmedForTests => WithdrawArmed;

        private void ArmWithdraw()
        {
            _withdrawArmedUntil = Time.unscaledTime + WithdrawConfirmSeconds;
            _withdrawArmedFor = _capture.WithdrawTarget;
            ShowWithdrawArmed(true);
            _withdrawEarlierNotice = _capture.WithdrawsEarlierScan(out DateTime? began) ? WithdrawArmedEarlierNotice(began) : null;
            _notice = PosesOnly ? WithdrawArmedKeptNotice : _withdrawEarlierNotice ?? WithdrawArmedNotice;
            _withdrawArmedWhileStarting = Phase == ScanCapture.Phase.Preparing || Phase == ScanCapture.Phase.Opening;
            if (_withdrawArmedWhileStarting) _notice = WithdrawArmedStartNotice;
            Refresh();
        }

        /// Puts an armed Withdraw back: its own fill and label, and no notice of the arming. True when it was armed (the
        /// caller refreshes the panel if nothing else will).
        private bool DisarmWithdraw()
        {
            if (_withdrawArmedUntil < 0f) return false;
            _withdrawArmedUntil = -1f;
            ShowWithdrawArmed(false);
            if (_notice == WithdrawArmedNotice || _notice == WithdrawArmedKeptNotice || _notice == _withdrawEarlierNotice) _notice = "";
            if (_notice == WithdrawArmedStartNotice) _notice = "";
            _withdrawArmedWhileStarting = false;
            return true;
        }

        /// Withdraw in the danger fill and ink with "Confirm withdraw" while armed, else as built (caution ink, "Withdraw").
        /// The button's tone stays Caution: only its colours and label change for the few seconds.
        private void ShowWithdrawArmed(bool armed)
        {
            if (_withdraw == null || _panel == null) return;
            UiTheme theme = _panel.Theme;
            ButtonTone tone = armed ? ButtonTone.Danger : ButtonTone.Caution;
            _withdraw.colors = WorldUi.Colors(theme.FillFor(tone));
            IconButton icon = _withdraw.GetComponent<IconButton>();
            if (icon != null)
            {
                Color ink = theme.InkFor(tone);
                if (icon.Label != null) icon.Label.color = ink;
                if (icon.Icon != null) icon.Icon.color = ink;
            }
            SetLabel(_withdraw, armed ? ConfirmWithdrawLabel : "Withdraw");
        }

        /// A Withdraw armed while a new scan was starting is put back when the start ends without a scan, so that its second
        /// press cannot reach the scan before it. Once the new scan records, the notice says what a second press then does.
        private void FollowArmedStart()
        {
            if (!_withdrawArmedWhileStarting || Phase == ScanCapture.Phase.Preparing || Phase == ScanCapture.Phase.Opening) return;
            _withdrawArmedWhileStarting = false;
            if (Phase == ScanCapture.Phase.Idle)
            {
                DisarmWithdraw();
                return;
            }
            _withdrawArmedFor = _capture.WithdrawTarget;
            if (_notice == WithdrawArmedStartNotice) _notice = PosesOnly ? WithdrawArmedKeptNotice : WithdrawArmedNotice;
        }

        // ── Held scans ───────────────────────────────────────────────────────────────────────────────────────────────

        internal const string ConfirmDeleteHeldLabel = "Confirm delete";

        /// "Delete held", shown while scans are held on the device that can be deleted there (ScanCapture.DeleteHeldScans): on
        /// Settings (LayoutSettings), or beside Licences on the wrist's Info page, whose text says what holds them. It is made for
        /// the first one: most people never have any. Not while the account's Scan server is looked up, as they may be for it.
        private void RefreshDeleteHeld()
        {
            Mode page = _settingsRows != null ? Mode.Connection : Mode.Settings;
            if (_mode != page || _localSettings) return;
            bool show = !_findingServer && _capture.DeletableHeldScans > 0;
            if (_deleteHeld != null ? _deleteHeld.gameObject.activeSelf == show : !show) return;
            if (_deleteHeld == null)
                _deleteHeld = Add(page, "DeleteHeld", "Delete held", UiIcon.Delete, ButtonTone.Caution, _panel.Theme, 0, 2, 3, OnDeleteHeld);
            _deleteHeld.gameObject.SetActive(show);
            if (page == Mode.Settings) LayoutSettings();
        }

        /// Two presses, as Withdraw takes: the first says what the second does. When more is held by then, it asks again.
        private void OnDeleteHeld()
        {
            List<string> held = _capture.DeletableHeldSessions;
            if (_deleteHeldArmedUntil < 0f || held.Exists(session => !_deleteHeldArmedFor.Contains(session)))
            {
                int scans = held.Count;
                _deleteHeldArmedFor = held;
                _deleteHeldArmedUntil = Time.unscaledTime + WithdrawConfirmSeconds;
                _notice = _deleteHeldNotice =
                    "This deletes " + HeldScans(scans) + " from this device, with the photos and models not sent yet. What a Scan server " +
                    "has of " + (scans == 1 ? "it" : "them") + " stays there. Press " + ConfirmDeleteHeldLabel + " within " +
                    WithdrawConfirmSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " seconds to go on.";
                SetLabel(_deleteHeld, ConfirmDeleteHeldLabel);
                Refresh();
                return;
            }
            DisarmDeleteHeld();
            int deleted = _capture.DeleteHeldScans(), left = _capture.DeletableHeldScans;
            _notice = left > 0 ? HeldScans(left) + " could not be deleted from this device: try again"
                               : HeldScans(deleted) + (deleted == 1 ? " is" : " are") + " deleted from this device";
            Refresh();
        }

        private static string HeldScans(int count) => count == 1 ? "1 held scan" : count + " held scans";

        /// Puts an armed "Delete held" back. True when it was armed.
        private bool DisarmDeleteHeld()
        {
            if (_deleteHeldArmedUntil < 0f) return false;
            _deleteHeldArmedUntil = -1f;
            SetLabel(_deleteHeld, "Delete held");
            if (_notice == _deleteHeldNotice) _notice = "";
            return true;
        }

        /// Stop starts the upload, whose result ("finalized: …" or why not) is the next thing to say; an older notice (a
        /// tag's, say) would hide it.
        private void OnStop()
        {
            _notice = "";
            _capture.StopScan();
            Refresh();
        }

        // ── Space Setup ──────────────────────────────────────────────────────────────────────────────────────────────

        internal const string SpaceSetupNotice = "Space Setup is starting; the room's layout reloads when you come back";

        private void OnSpaceSetup()
        {
            IXrPlatformExtras extras = XrPlatform.Extras;
            if (extras == null || !extras.CanRequestSceneCapture)
            {
                _notice = "this headset cannot start Space Setup from the app";
                Refresh();
                return;
            }
            if (_capture.CurrentPhase != ScanCapture.Phase.Idle)
            {
                // Space Setup takes the app out of focus, which ends a walk: finish it first.
                _notice = "stop the scan first: Space Setup pauses the app, which ends the scan";
                Refresh();
                return;
            }
            _sceneCaptureRequested = extras.RequestSceneCapture();
            if (_sceneCaptureRequested) _pinner.RoomSetupStarted = true;
            _notice = _sceneCaptureRequested ? SpaceSetupNotice : "Space Setup could not be started";
            Refresh();
        }

        /// Back in the app: after Space Setup, or after the person allowed the room's layout in the headset's settings (or
        /// answered a prompt left open), the scene managers start again.
        private void OnApplicationPause(bool paused)
        {
            if (paused)
            {
                _startReaderWhenReady = false;
                _recall = default;
                _pendingWrist = null;
                if (_mode == Mode.FloorSync) CloseFloorSync();
                _portalPair?.Pause();
                return;
            }
            if (_profile == null) return;
            _checkHealthNow = true;
            // The network may be back, or the person set their Scan server up while away: a look-up that found none asks
            // again now (FindAccountServerAgain does nothing when none waits).
            FindAccountServerAgain();
            bool granted = (_roomRefused.Count > 0 || _roomUnanswered.Count > 0) &&
                           _profile.ScenePermissions.All(RuntimePermissions.IsGranted);
            // Never in the middle of a scan, which goes on after a short pause: the headset may have accepted Space Setup and
            // not opened it, or opened it after Start. The request then waits for the next return without a scan.
            if (!granted && (!_sceneCaptureRequested || Phase != ScanCapture.Phase.Idle)) return;
            if (granted)
            {
                _roomRefused.Clear();
                _roomUnanswered.Clear();
                _notice = "";
            }
            _sceneCaptureRequested = false;
            if (_notice == SpaceSetupNotice) _notice = RoomNotice(); // it is over, finished or not
            RestartSceneManagers(granted);
            Refresh();
        }

        // ── A person's tags ──────────────────────────────────────────────────────────────────────────────────────────

        private void OnPinSelected(string key)
        {
            // While the ray moves a tag, a pin's card under it is not a press to open that tag (G21), nor is the press that
            // dropped it, whose click comes on release, once the sheet is back (DropPressHeld).
            if (_mode == Mode.Consent || _mode == Mode.Placing || _mode == Mode.FloorSync || _mode == Mode.Moving || DropPressHeld) return;
            if (!_pinner.Book.TryGet(key, out TaggedObject item) || !item.IsListed) return;
            _tagKey = key;
            ResetTagPages();
            _notice = "";
            Show(Mode.Tag);
            // The hand panel shows itself where it is (a hidden one comes back on its hand); the phone's comes in front.
            if (_anchor != null) _anchor.Reveal();
            else _panel.PlaceInFront();
        }

        /// A pin was held for a second: it follows the finger until the finger lifts (DetectionPinner, PinDrag). On a
        /// headset the sheet's Move armed the ray instead: the pin follows the ray until the trigger drops it (G21).
        private void OnPinMoveStarted(string key)
        {
            string label = _pinner.Book.TryGet(key, out TaggedObject item) ? item.Label : "the tag";
            if (RayMoves)
            {
                // The Moving page, which opens next, says how (RefreshMoving); the press on Move clicked already.
                _notice = "";
                return;
            }
            if (_rig.Sounds != null) _rig.Sounds.Play(UiSound.Click);
            _notice = "moving " + label + ": drag it onto its object, then lift your finger";
            Refresh();
        }

        private void OnPinMoveEnded(string key, DetectionPinner.PinMove outcome)
        {
            string label = _pinner.Book.TryGet(key, out TaggedObject item) ? item.Label : "the tag";
            switch (outcome)
            {
                case DetectionPinner.PinMove.Moved:
                    _notice = "moved " + label + (item != null && item.Origin == ObjectOrigin.Vision ? ": it stays there when the vision model sees it again" : "");
                    break;
                case DetectionPinner.PinMove.NoSurface:
                    _notice = "not moved: no surface " + (RayMoves ? "where the ray points" : "under your finger") + " within " + SceneProbe.MaxDistance + " m";
                    break;
                case DetectionPinner.PinMove.Unmoved:
                    _notice = "not moved: " + label + " stays where it was";
                    break;
                case DetectionPinner.PinMove.NotRecording:
                    _notice = RayMoves
                        ? "tags move while a scan records: start a scan, then select a tag's pin and choose Move"
                        : "tags move while a scan records: start a scan, then hold a tag for a second and drag it";
                    break;
                case DetectionPinner.PinMove.Measured:
                    _notice = "Space Setup objects stay where the headset measured them";
                    break;
            }
            Refresh();
        }

        private bool Recording => Phase == ScanCapture.Phase.Recording;

        /// Why a change to a tag was not made: the scan is being saved, or its tags are fixed (withdrawn, or kept only on
        /// the device), or the keyboard was open while one of those happened.
        private string NotChanged(string key)
        {
            if (!_pinner.Book.TryGet(key, out TaggedObject item) || _pinner.Book.CanEdit(item)) return "the tag could not be changed";
            return Phase == ScanCapture.Phase.Finalizing ? NotChangedSaving : NotRecording;
        }

        /// What follows "renamed to ...": after Stop, the change reaches the scan on the server when the person is done.
        private string SendHint()
        {
            return !Recording && _pinner.Book.Resavable ? "; tap Done to send it to the scan" : "";
        }

        private void OnTagDone()
        {
            Show(Mode.Main);
            SendTagChanges();
        }

        /// A tag changed after Stop is in the tablet's tag book and not yet in the uploaded scan: send the scan again, once
        /// the person is done with the tag (its page closes), so a run of changes is one upload. One already going finishes
        /// first, and the changes made meanwhile follow it. While the scan cannot be sent (what waits on the device goes
        /// first, or its server may not be sent to), the changed scan is kept on the device at once, owed to its server, so
        /// that a new scan or the app ending does not lose it. The changes were made at <paramref name="madeAtUtc"/>, or now
        /// when that is null.
        private void SendTagChanges(DateTime? madeAtUtc = null)
        {
            if (Recording || !_pinner.HasUnsavedEdits) return;
            if (_capture.IsResaving)
            {
                _resendAfterSave = DateTime.UtcNow;
                _notice = AfterSaveNotice;
                return;
            }
            if (_capture.CanResave)
            {
                _notice = "";
                _capture.ResaveScan(madeAtUtc);
                return;
            }
            if (_pinner.KeepChanges(madeAtUtc))
            {
                _resendAfterSave = null;
                _keptNotice = KeptNotice() ?? KeptNoticeFor(WhatWaits);
                _notice = _keptNotice;
                return;
            }
            _notice = "your changes are not saved yet, and the scan cannot be sent now: " +
                      (Phase != ScanCapture.Phase.Idle ? "it is being saved"
                       : _capture.ResaveWithheld ? "you have not allowed sending to its server"
                       : _capture.IsSendingKept || _capture.WaitingKeyframes > 0 ? "what waits on this device goes first"
                       : _health.Describe());
        }

        private const string WhatWaits = "what waits on it has gone up";

        private static string KeptNoticeFor(string once) => "your changes are kept on this device, and go to the server once " + once;

        /// What the panel says of tag changes kept on this device while something holds them: the person (a withdrawal, or a
        /// sign-in the server asks for), or what goes up first. Null when nothing does: they have gone, were given up, or wait
        /// for their own next try, and the capture says which.
        private string KeptNotice()
        {
            if (_capture.OwedModel(_capture.SessionId) == null) return null;
            if (_capture.ResaveWithheld) return KeptNoticeFor("you allow sending to it again");
            if (_capture.ResaveAwaitsSignIn) return KeptNoticeFor("you sign in");
            return _capture.IsSendingKept || (_capture.Gate != null && _capture.Gate.Waiting > 0) ? KeptNoticeFor(WhatWaits) : null;
        }

        /// Keeps the notice of tag changes kept on this device to what holds them now (KeptNotice), and lets what the capture
        /// says of them show once nothing does.
        private void FollowKeptChanges()
        {
            if (_keptNotice == null) return;
            string now = KeptNotice();
            if (_notice == _keptNotice) _notice = now ?? "";
            _keptNotice = now;
        }

        /// What was changed on a tag's page that another page takes the place of (PromptSignIn) is kept on this device, as
        /// Done would have sent it (SendTagChanges): nobody presses that page's Done any more, and the next Start would drop
        /// it. It goes to the server with what waits there.
        private void KeepTagChanges()
        {
            if (!IsTagPage(_mode) || Recording || !_pinner.HasUnsavedEdits) return;
            if (_capture.IsResaving) _resendAfterSave = DateTime.UtcNow;
            else _pinner.KeepChanges();
        }

        private void OnDeleteTag()
        {
            if (!_confirmDelete)
            {
                _confirmDelete = true;
                Refresh();
                return;
            }
            string label = _pinner.Book.TryGet(_tagKey, out TaggedObject item) ? item.Label : "the object";
            if (_pinner.Delete(_tagKey))
            {
                _notice = "deleted " + label + (Recording ? ": it stays out of this scan"
                                                 : _pinner.Book.Resavable ? ": it is taken out of the scan"
                                                 : ": it stays out of your next scans");
            }
            else
            {
                _notice = NotChanged(_tagKey);
            }
            Show(Mode.Main);
            SendTagChanges();
        }

        private void OnAddTag()
        {
            if (!Recording)
            {
                _notice = TagRule;
                Refresh();
                return;
            }
            if (_rig.LeftRay == null && _rig.RightRay == null)
            {
                // A phone or the desktop: the tag goes where the camera looks.
                Transform head = _rig.Head;
                if (head != null) PlaceTag(new Ray(head.position, head.forward));
                return;
            }
            _notice = "";
            Show(Mode.Placing);
        }

        private void PlaceTag(Ray ray)
        {
            if (!Recording)
            {
                _notice = "not added: the scan stopped. " + TagRule;
                Show(Mode.Main);
                return;
            }
            SceneProbe probe = _pinner.Probe;
            var ray3 = new Ray3(new Vec3(ray.origin.x, ray.origin.y, ray.origin.z), new Vec3(ray.direction.x, ray.direction.y, ray.direction.z).Normalized());
            if (probe == null || !probe.TryHit(ray3, out Vec3 point, out Vec3 normal))
            {
                _notice = "nothing there to tag: point at a surface within " + SceneProbe.MaxDistance + " m";
                Show(Mode.Main);
                return;
            }
            string key = _pinner.AddManualTag("other", new Vector3((float)point.X, (float)point.Y, (float)point.Z),
                                              new Vector3((float)normal.X, (float)normal.Y, (float)normal.Z));
            if (key == null)
            {
                _notice = "the tag could not be added";
                Show(Mode.Main);
                return;
            }
            // A placed tag starts as "other": what it is comes first.
            _tagKey = key;
            ResetTagPages();
            _notice = "placed: what is it?";
            Show(Mode.TagType);
        }

        /// While placing: the first trigger press of a hand whose ray is not on the panel places the tag where it points.
        private void UpdatePlacing()
        {
            foreach (XRRayInteractor ray in new[] { _rig.RightRay, _rig.LeftRay })
            {
                if (ray == null || !ray.isActiveAndEnabled) continue;
                if (!ray.selectInput.ReadWasPerformedThisFrame()) continue;
                if (ray.TryGetCurrentUIRaycastResult(out RaycastResult ui) && ui.gameObject != null) continue; // a press on the panel
                Transform origin = ray.rayOriginTransform != null ? ray.rayOriginTransform : ray.transform;
                PlaceTag(new Ray(origin.position, origin.forward));
                return;
            }
        }

        // ── Settings ─────────────────────────────────────────────────────────────────────────────────────────────────

        private void OnEditServer()
        {
            string current = ConfigOverrides.GetOverride(ServiceEndpoints.PrefsKey(CompanionService.ScanServer)) ?? "https://";
            OpenKeyboard(current, TouchScreenKeyboardType.URL, "The Scan server's https address", SetServer);
        }

        /// Stores the Scan server's address as the in-app setting (PlayerPrefs, which comes before the build's), or clears
        /// it with null, and points the capture and tagging at it. Only while no scan is running. While the Companion
        /// Account gives a Scan server, a typed address is kept as the fallback: the account's server stays in use, and the
        /// account's sign-in is never sent to the typed one.
        private void SetServer(string url)
        {
            // Asked before anything changes: where the capture would keep its server (SetClient), the setting, the sign-in
            // and tagging must not move either.
            if (!_capture.CanSetClient)
            {
                _notice = _capture.CancelledStartEnding
                    ? "the cancelled start is still ending; try again in a moment"
                    : "stop the scan before changing the server";
                Refresh();
                return;
            }
            if (!string.IsNullOrWhiteSpace(url) && AddressProblem(url) is string problem)
            {
                _notice = problem;
                Refresh();
                return;
            }
            ConfigOverrides.SetOverride(ServiceEndpoints.PrefsKey(CompanionService.ScanServer), url);
            // The Companion Account is the CI Portal's: it stays as it is whatever the address.
            if (_accountServer == null)
            {
                UseClient(NewScanClient());
                _notice = _wrist != null ? "" : !string.IsNullOrWhiteSpace(url) ? ServerSetNotice
                    : _clientServer.Status == EndpointStatus.NotConfigured ? ServerRemovedNotice : ServerResetNotice;
            }
            else
            {
                // "Use build's" (null) cleared the typed address: none is kept, the build's is the fallback now.
                _notice = string.IsNullOrWhiteSpace(url) ? TypedAddressClearedNotice : TypedAddressKeptNotice;
            }
            Refresh();
        }

        private const string ServerResetNotice = "using the build's address";
        /// Without an address built in, "Use build's" leaves none.
        internal const string ServerRemovedNotice = "no address is typed, and none is built into this app";
        private const string ServerSetNotice = "the Scan server is set";
        private const string DetectorClearedNotice = "the typed detection address is cleared";
        private const string DetectorSetNotice = "the detection address is set";

        /// What Settings says when an address is typed, or cleared with "Use build's", while the Companion Account gives the
        /// Scan server.
        internal const string TypedAddressKeptNotice = "the typed address is kept: Scan uses it while your Companion Account lists no Scan server";
        internal const string TypedAddressClearedNotice = "the typed address is cleared: the build's address is used when your Companion Account lists no Scan server";

        /// Points the capture and tagging at <paramref name="client"/>'s server, and checks its health at once. What Withdraw and
        /// Delete held would delete depends on the server, so an armed one is put back.
        private void UseClient(ScanServerClient client)
        {
            DisarmWithdraw();
            DisarmDeleteHeld();
            _capture.SetClient(client);
            _pinner.SetInferClient(new InferClient(client));
            _checkHealthNow = true;
        }

        private void OnEditDetection()
        {
            string current = ConfigOverrides.GetOverride(ServiceEndpoints.PrefsKey(CompanionService.Detection)) ?? "https://";
            OpenKeyboard(current, TouchScreenKeyboardType.URL, "The detection service's https address", SetDetection);
        }

        /// Stores the detection service's address as the in-app setting (PlayerPrefs), or clears it with null, and points
        /// /detect tagging at it. Only while no scan is running.
        private void SetDetection(string url)
        {
            if (_capture.CurrentPhase != ScanCapture.Phase.Idle)
            {
                _notice = "stop the scan before changing the detection address";
                Refresh();
                return;
            }
            if (!string.IsNullOrWhiteSpace(url) && AddressProblem(url) is string problem)
            {
                _notice = problem;
                Refresh();
                return;
            }
            ConfigOverrides.SetOverride(ServiceEndpoints.PrefsKey(CompanionService.Detection), url);
            _pinner.SetDetectionClient(NewDetectionClient());
            _notice = _wrist != null ? "" : string.IsNullOrWhiteSpace(url) ? DetectorClearedNotice : DetectorSetNotice;
            Refresh();
        }

        private DetectionClient NewDetectionClient() =>
            new DetectionClient(_endpoints.Resolve(CompanionService.Detection), Token(DetectTokenKey, DetectTokenEnv));

        /// Why a typed address cannot be used (not an http(s) address, or one the transport policy refuses); null when it can.
        private string AddressProblem(string url)
        {
            if (!BuildOverrides.IsUsableUrl(url, out string why)) return "not a server address: " + why;
            EndpointCheck check = CleartextPolicy.Evaluate(url.Trim(), CleartextPolicy.IsDevelopmentBuild, _endpoints.devCleartextHosts, ConfigOverrides.SourcePlayerPrefs);
            return check.IsUsable ? null : check.Message;
        }

        /// Why keyframes cannot go to /detect, in words; null when they can, or Tagging is /infer.
        private string DetectionProblem()
        {
            if (_pinner.backend != DetectionPinner.Backend.Detect) return null;
            EndpointCheck check = _endpoints.Resolve(CompanionService.Detection);
            if (check.IsUsable) return null;
            return check.Status == EndpointStatus.NotConfigured ? "/detect has no address" : "the detection address is not usable";
        }

        // ── The Companion Account ────────────────────────────────────────────────────────────────────────────────────

        /// A Scan-server request came back 401, or an upload's sign-in check found the token refused (whoami's 401
        /// or 403: ScanServerClient.Unauthorized).
        /// <list type="bullet">
        /// <item>Signed out: the sign-in page opens in place of a plain error (on a phone recording, at Stop).</item>
        /// <item>Signed in, and the server is the one the account lists: the sign-in is renewed once and the next request
        /// carries the new token (RenewAfterRefusalAsync). A renewed token refused again renews no more: the panel says the
        /// server does not take the sign-in.</item>
        /// <item>Signed in, and the server is a typed or built-in one: signing in again would change nothing, since the
        /// account's token never goes there, so the panel says so instead.</item>
        /// <item>A refusal of a request <paramref name="client"/> sent before the token was renewed or replaced (a keyframe
        /// or an /infer sent with the token a renewal has replaced since, answered after it), or one from a client replaced
        /// since: nothing. The next request goes to the server in use with the token kept now, so it says nothing of
        /// either (ScanServerClient.RefusedAnEarlierToken). It was read as a refusal of the renewed token until
        /// 2026-12-05.</item>
        /// </list>
        private void OnScanServerUnauthorized(ScanServerClient client, ApiResult result)
        {
            if (_account == null || _account.SignIn == null) return;
            if (client != _client || client.RefusedAnEarlierToken(result)) return;
            PortalSignIn portal = _account.Portal;
            if (portal != null && portal.HasSession)
            {
                // The client sends the account's token only while the sign-in is addressed to its server's device.
                if (ClientFromAccount && string.Equals(_clientResource, portal.MemoryAudience, StringComparison.Ordinal)) RenewAfterRefusal(portal);
                else ShowNotice(TypedServerRefusedNotice);
                return;
            }
            _account.SignIn.HandleUnauthorized(needsSignIn =>
            {
                if (needsSignIn) AskForSignIn();
            });
        }

        /// What the panel says when a typed or built-in Scan server refuses a request while the account is signed in, and
        /// when the account's own server refuses a renewed sign-in.
        internal const string TypedServerRefusedNotice =
            "this Scan server refused the request: your Companion Account's sign-in goes only to the Scan server the account lists (Settings)";
        internal const string AccountSignInRefusedNotice =
            "the Scan server refused your Companion Account's sign-in: ask whoever runs it to accept CI Portal sign-ins, or sign in again and pick another";

        private void ShowNotice(string notice)
        {
            if (_notice == notice) return;
            _notice = notice;
            Refresh();
        }

        /// The sign-in page, now or (on a phone recording a scan) at Stop.
        private void AskForSignIn()
        {
            if (_dock != null && Recording) AskForSignInAtStop();
            else PromptSignIn();
        }

        /// The account's Scan server refused the token kept now (OnScanServerUnauthorized drops refusals of earlier ones): one
        /// renewal for it, unless it is the token a renewal for an earlier refusal gave and it has not run out (then the
        /// server does not take this sign-in, and renewing again would only spend refresh tokens, once per keyframe). One
        /// that has run out, or is about to, is renewed as any other: its renewals in the background failed meanwhile (no
        /// network, say), and the server refused it for its age.
        private void RenewAfterRefusal(PortalSignIn portal)
        {
            string refused = portal.SignIn.AccessToken;
            if (_renewing || string.IsNullOrEmpty(refused)) return;
            if (string.Equals(refused, _tokenAfterRenewal, StringComparison.Ordinal) && !RunningOut(portal))
            {
                ShowNotice(AccountSignInRefusedNotice);
                return;
            }
            _ = RenewAfterRefusalAsync(portal, refused);
        }

        /// Whether the access token kept now has run out, or has PortalSignIn.RefreshMarginSeconds or less left: the margin
        /// at which the account renews it (CompanionAccount), read on this device's clock as PortalSignIn reads it.
        private static bool RunningOut(PortalSignIn portal)
        {
            long expiresAt = portal.AccessTokenExpiresAtUnixMs;
            return expiresAt > 0 && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= expiresAt - PortalSignIn.RefreshMarginSeconds * 1000L;
        }

        private async Task RenewAfterRefusalAsync(PortalSignIn portal, string refused)
        {
            _renewing = true;
            bool renewed = false;
            try
            {
                renewed = await portal.RenewAfterUnauthorizedAsync(refused);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] renewing the Companion Account's sign-in failed: " + e.GetBaseException().Message);
            }
            finally
            {
                _renewing = false;
            }
            // The app ended while the Portal answered.
            if (this == null) return;
            if (renewed)
            {
                _tokenAfterRenewal = portal.SignIn.AccessToken;
                Debug.Log("[scan] the Scan server refused the Companion Account's sign-in; it was renewed for the next request");
                return;
            }
            // The Portal refused the refresh token: the sign-in has ended, so it is asked for again.
            if (!portal.HasSession) AskForSignIn();
            else if (!string.IsNullOrEmpty(portal.RenewalMessage)) ShowNotice(portal.RenewalMessage);
        }

        /// <summary>
        /// A phone recording a scan when the Scan server asks for a sign-in: the sign-in page would fill the screen, over the
        /// very view being scanned (review of the iOS clients, 2026-12-02, U-11). The scan goes on, its keyframes kept on the
        /// phone until the sign-in (ScanCapture.HeldForSignIn); the dock's chip asks for the sign-in, and the page opens at
        /// Stop (<see cref="OpenSignInIfStopped"/>). Headsets open the page at once: their panel is beside the view.
        /// </summary>
        private void AskForSignInAtStop()
        {
            if (_signInAtStop) return;
            _signInAtStop = true;
            _notice = SignInAtStopNotice;
            Debug.Log("[scan] the Scan server asks for a sign-in while a scan records: its keyframes wait on this phone, and the sign-in page opens at Stop");
            Refresh();
        }

        /// What the dock says when the Scan server asks for a sign-in while a scan records on a phone.
        internal const string SignInAtStopNotice =
            "The Scan server asks you to sign in. Keep scanning: the frames wait on this phone, and the sign-in opens when you stop.";

        /// The chip's line while a scan records with a sign-in asked for (AskForSignInAtStop), with the keyframes waiting.
        internal static string SignInAtStopLine(int waiting) => "Sign in at Stop" + (waiting > 0 ? " · " + waiting + " waiting" : "");

        /// Opens the sign-in page the Scan server asked for while a scan recorded on a phone, once the scan has stopped.
        /// True when it did (the page is shown and refreshed).
        private bool OpenSignInIfStopped()
        {
            if (!_signInAtStop || Recording) return false;
            _signInAtStop = false;
            return PromptSignIn();
        }

        /// Shows the sign-in page in place of a plain error; true when it opened it now.
        private bool PromptSignIn()
        {
            if (_panel == null || _accountPage == null)
            {
                Debug.Log("[scan] the Scan server asks for a sign-in: open Settings > Companion Account on a device with the panel");
                return false;
            }
            if (_portalPair != null) _signInRequired = true;
            _notice = "The Scan server asks you to sign in: Settings > Companion Account.";
            if (_mode == Mode.Account) return false;
            Debug.Log("[scan] the Scan server asks for a sign-in; showing the sign-in page");
            KeepTagChanges();
            OpenAccount();
            // The hand panel shows itself where it is (a hidden one comes back on its hand); a desktop's comes in front.
            if (_anchor != null) _anchor.Reveal();
            else if (_dock == null) _panel.PlaceInFront();
            return true;
        }

        /// Tests only: whether a sign-in asked for while recording on a phone waits for Stop (AskForSignInAtStop).
        internal bool SignInAtStopForTests => _signInAtStop;

        /// Tests only: a Scan-server request was refused with 401, as ScanServerClient reports one: a request sent with the
        /// token the client sends now, or with <paramref name="sentWith"/> when given (a token; empty for none).
        internal void UnauthorizedForTests(string sentWith = null)
        {
            ApiResult refusal = ApiResult.Refused("HTTP 401");
            if (sentWith != null) refusal.TokenStamp = ScanServerClient.StampOf(sentWith);
            OnScanServerUnauthorized(_client, refusal);
        }

        /// <summary>
        /// Tells, at each change of the account, whether it is a sign-in made just now (OnAccountChanged): the sign-in the
        /// account had at its last change, which held none then, is signed in now. A sign-in holds one while it is signed
        /// in, or while it checks the token it keeps (at the app's start, before whoami answers), so a kept sign-in
        /// checked at the start is no sign-in made now. Neither is another server's sign-in, which comes with a change of
        /// server (SetServer): it is a new one, and the capture's SetClient retries there by itself.
        /// </summary>
        internal sealed class SignInWatch
        {
            private object _signIn;
            private bool _held;

            /// Starts from the account's sign-in as it is now: <paramref name="signIn"/> (compared by reference, null for
            /// none), its state, and whether it keeps a token.
            internal SignInWatch(object signIn, DeviceSignInState state, bool hasToken) => Remember(signIn, state, hasToken);

            /// The account changed, and its sign-in is now as given: true when this is a sign-in made just now.
            internal bool SignedInJustNow(object signIn, DeviceSignInState state, bool hasToken)
            {
                bool now = signIn != null && signIn == _signIn && !_held && state == DeviceSignInState.SignedIn;
                Remember(signIn, state, hasToken);
                return now;
            }

            private void Remember(object signIn, DeviceSignInState state, bool hasToken)
            {
                _signIn = signIn;
                _held = signIn != null && (state == DeviceSignInState.SignedIn || (state == DeviceSignInState.Checking && hasToken));
            }
        }

        /// How many sign-ins have asked the capture to finalize what earlier runs left waiting (OnAccountChanged); tests
        /// read it.
        internal int SignInRetries { get; private set; }

        /// The person signed in on this server (a code approved, after none was kept or the kept one ended): the scans
        /// earlier runs left waiting for a sign-in (a finalize refused with 401 or 403) are finalized now, not at the next
        /// launch (ScanCapture.RetryPendingNow). SignInWatch says which changes are such a sign-in.
        private void OnAccountChanged()
        {
            ObserveAskAccount();
            if (_portalPair != null && _account.SignIn?.State == DeviceSignInState.SignedIn)
                _showDestination = true;
            DeviceSignIn signIn = _account.SignIn;
            DeviceSignInState state = signIn != null ? signIn.State : DeviceSignInState.Idle;
            if (_signInAtStop && (state == DeviceSignInState.SignedIn || state == DeviceSignInState.NotNeeded))
            {
                // Signed in while the scan records (a code approved earlier), or the server needs none now: nothing to ask at Stop.
                _signInAtStop = false;
                if (_notice == SignInAtStopNotice) _notice = "";
            }
            FollowAccount();
            if (!_signInWatch.SignedInJustNow(signIn, state, signIn != null && signIn.HasToken) || _capture == null) return;
            SignInRetries++;
            _capture.RetryPendingNow();
        }

        /// The account's state in a line, for Settings.
        private string AccountLine()
        {
            DeviceSignIn signIn = _account != null ? _account.SignIn : null;
            if (signIn == null) return "not set up";
            switch (signIn.State)
            {
                case DeviceSignInState.SignedIn: return "signed in as " + signIn.Account;
                case DeviceSignInState.NotNeeded: return "this server needs no sign-in";
                case DeviceSignInState.ShowingCode: return "waiting for the code to be approved";
                case DeviceSignInState.Checking: return "checking…";
                default: return signIn.Problem == DeviceSignInProblem.NoServer ? "needs a CI Portal address" : "not signed in";
            }
        }

        // ── The Companion Account's Scan server ──────────────────────────────────────────────────────────────────────

        /// Whether a scan held on the device may be given up for its age (ScanCapture.HeldMayEnd): with nobody signed in, or once
        /// the capture uses the signed-in account's Scan server, so that this account's own scans are not among the held ones.
        private bool HeldScansMayEnd() =>
            _account?.Portal?.HasSession != true || (ClientFromAccount && _capture.Client == _client);

        /// The look-up key of a sign-in addressed to no device (the person picked no Scan server).
        private const string NoAudience = "(none)";

        /// The account changed: a sign-in addressed to a device (kept from an earlier run, or made now) has its Scan server
        /// looked up on the Portal (ScanServerFinder), once for each sign-in's audience, so a renewal asks nothing once the
        /// server is found; signed out, the account's server is forgotten and the typed or built-in address is used again
        /// (FollowScanServer). A look-up that found none is asked again (LookAgainLater).
        private void FollowAccount()
        {
            if (_capture == null || _account == null) return;
            PortalSignIn portal = _account.Portal;
            bool signedIn = portal != null && portal.HasSession;
            string audience = signedIn ? portal.MemoryAudience : null;
            string key = !signedIn ? null : audience ?? NoAudience;
            string owner = signedIn ? ScanQueueOwner.Portal(portal.Origin, portal.Subject, key) : null;
            if (key == _lookedUpFor && owner == _lookedUpOwner)
            {
                // The same sign-in, after a look-up that found none: its token changed since (a renewal once the network is
                // back, when the look-up had no token to ask with; or a code approved again for the same server), so the
                // Portal is asked again now rather than at the look-up's next time.
                if (LookupWaits && AccessTokenStamp(portal) != _lookupTokenStamp) FindAccountServerAgain();
                return;
            }
            ForgetAccountServer();
            _lookedUpFor = key;
            _lookedUpOwner = owner;
            if (audience != null)
            {
                _ = FindAccountServerAsync(portal, audience);
                return;
            }
            if (signedIn) _accountServerProblem = ScanServerFinder.NoServerPicked;
            FollowScanServer();
        }

        private async Task FindAccountServerAsync(PortalSignIn portal, string audience)
        {
            var lookup = new CancellationTokenSource();
            _lookup = lookup;
            _findingServer = true;
            _lookupAgain = false;
            _lookupStartedAt = Time.unscaledTime;
            RefreshSoon();
            ScanServerLookup found;
            MemoryLookup memory = null;
            string device = null;
            try
            {
                found = await ScanServerFinder.FindAsync(PortalTransport, portal.Portal, portal, audience, lookup.Token);
                if (found.Candidates.Count > 0) device = found.Candidates[0].Name;
                // The person's Memory on the same device, which the shells name too ("Memory: <name>"), unless the Portal gave
                // no answer or no longer takes the sign-in. One request after the other, with the same token.
                if (!found.Transient && !found.Unauthorized && !lookup.IsCancellationRequested)
                    memory = await ScanServerFinder.FindMemoryAsync(PortalTransport, portal.Portal, portal, audience, lookup.Token);
                // Of the addresses listed for the device, the first that answers from here, as the shells pick: until
                // 2026-12-06 the best-ranked was used unasked, and a Quest off the person's tailnet sent its scans nowhere.
                if (found.Ok && !lookup.IsCancellationRequested)
                    found = await ScanServerFinder.FirstThatAnswersAsync(PortalTransport, found, portal, UnusableHere, lookup.Token);
            }
            catch (Exception e)
            {
                // No answer from the Portal either: asked again as one (LookAgainLater).
                found = ScanServerLookup.Failed("Could not ask the CI Portal for your Scan server: " + e.GetBaseException().Message, transient: true);
            }
            // The app ended, or the person signed out or in again for another server, while the Portal answered: this answer
            // is for nobody now.
            if (this == null || lookup.IsCancellationRequested || _lookup != lookup) return;
            _lookup = null;
            _findingServer = false;
            _lookupEndedAt = Time.unscaledTime;
            if (device != null) _signInDevice = device;
            // A list the Portal did not give keeps the Memory named before, if any.
            if (memory != null && (memory.Answered || _memory == null)) _memory = memory;
            TakeAccountServer(found, portal);
            _lookupWasSilent = found.Silent;
            LookAgainLater(found.Transient, portal);
            FollowScanServer();
        }

        /// Keeps what the look-up found when its address passes the transport policy (https, or plain http to an allowed
        /// local host in a development build); otherwise why there is none to use.
        private void TakeAccountServer(ScanServerLookup found, PortalSignIn portal)
        {
            _accountServer = null;
            _accountServerProblem = null;
            if (!found.Ok)
            {
                // No token to ask with while signed in: its renewal did not go through (no network at the start, say). The
                // renewal's own words say so; "Not signed in" would contradict Settings' line for the account.
                bool renewalFailed = found.Unauthorized && found.Transient && portal.HasSession && !string.IsNullOrEmpty(portal.RenewalMessage);
                _accountServerProblem = renewalFailed ? portal.RenewalMessage : found.Error;
                Debug.Log("[scan] the Companion Account gives no Scan server: " + _accountServerProblem);
                return;
            }
            EndpointCheck check = CleartextPolicy.Evaluate(found.Server.Url, CleartextPolicy.IsDevelopmentBuild, _endpoints.devCleartextHosts, FromAccount);
            if (!check.IsUsable)
            {
                _accountServerProblem = ScanServerFinder.CannotUse + check.Message;
                Debug.Log("[scan] the Companion Account's Scan server is not usable here (" + check.Status + ")");
                return;
            }
            _accountServer = found.Server;
            _accountServerCheck = check;
            // Not its address: the device log names no host (as BuildOverrides.DescribeWithoutHost).
            Debug.Log("[scan] the Companion Account gives the Scan server (" + (found.Server.SelfHosted ? "self-hosted" : "on a Hub") +
                      (found.Server.Reach.Length > 0 ? ", " + found.Server.Reach : "") + ")");
        }

        /// <summary>
        /// Why the Scan server address <paramref name="url"/> from the Portal cannot be used on this device (the transport
        /// policy: https, or plain http to an allowed local host in a development build), or null when it can. The look-up
        /// asks no such address (ScanServerFinder.FirstThatAnswersAsync), so the sign-in's token never goes there.
        /// </summary>
        private string UnusableHere(string url)
        {
            EndpointCheck check = CleartextPolicy.Evaluate(url, CleartextPolicy.IsDevelopmentBuild, _endpoints.devCleartextHosts, FromAccount);
            return check.IsUsable ? null : check.Message;
        }

        private void ForgetAccountServer()
        {
            // Cancelled, not disposed: the look-up it stops may still register on its token while it unwinds.
            _lookup?.Cancel();
            _lookup = null;
            _findingServer = false;
            _lookedUpFor = null;
            _lookedUpOwner = null;
            _accountServer = null;
            _accountServerProblem = null;
            _memory = null;
            _signInDevice = null;
            _lookupAgain = false;
            _noAnswersInARow = 0;
            _lookupGotNoAnswer = false;
            _lookupWasSilent = false;
        }

        /// <summary>
        /// After a look-up: none waits when it found a server to use. Otherwise the same sign-in's server is looked up again
        /// when LookupWait is over (Update), or sooner (FindAccountServerAgain). A look-up the Portal gave no answer to
        /// (<paramref name="noAnswer"/>: no network, no token to ask with, a timeout, 408, 429 or 5xx) may pass by itself, so
        /// it is asked again soon, then less often; one it answered (none listed, none usable here) every few minutes, so a
        /// server set up or let answer on the network meanwhile is found without a relaunch or a new sign-in.
        /// </summary>
        private void LookAgainLater(bool noAnswer, PortalSignIn portal)
        {
            if (_accountServer != null)
            {
                _lookupAgain = false;
                _noAnswersInARow = 0;
                return;
            }
            _noAnswersInARow = noAnswer ? _noAnswersInARow + 1 : 0;
            _lookupGotNoAnswer = noAnswer;
            _lookupTokenStamp = AccessTokenStamp(portal);
            _lookupAgainAt = Time.unscaledTime + LookupWait(_noAnswersInARow);
            _lookupAgain = true;
            Debug.Log("[scan] the Companion Account's Scan server is looked up again in " + Mathf.RoundToInt(LookupWait(_noAnswersInARow)) + " s");
        }

        /// The wait before the next look-up after <paramref name="noAnswersInARow"/> look-ups in a row the Portal gave no
        /// answer to: LookupAgainFirstSeconds after the first, twice as long after each next, up to LookupAgainMostSeconds;
        /// LookupAgainMostSeconds after one it answered (none).
        internal static float LookupWait(int noAnswersInARow) =>
            noAnswersInARow <= 0 ? LookupAgainMostSeconds
                : Mathf.Min(LookupAgainFirstSeconds * Mathf.Pow(2f, Mathf.Min(noAnswersInARow - 1, 16)), LookupAgainMostSeconds);

        internal const float LookupAgainFirstSeconds = 5f;
        internal const float LookupAgainMostSeconds = 300f;

        /// A look-up found no Scan server for the sign-in kept now, and the next one waits (LookAgainLater).
        private bool LookupWaits => _lookupAgain && !_findingServer;

        /// Looks the account's Scan server up again after a look-up that found none (LookupWaits; nothing otherwise): when
        /// its wait is over (Update), after a renewal (FollowAccount), when the app comes back (OnApplicationPause) and at
        /// Start (WaitsForAccountServer).
        private void FindAccountServerAgain()
        {
            PortalSignIn portal = _account != null ? _account.Portal : null;
            if (!LookupWaits || _capture == null || portal == null || !portal.HasSession) return;
            if (!string.Equals(portal.MemoryAudience, _lookedUpFor, StringComparison.Ordinal)) return;
            _ = FindAccountServerAsync(portal, _lookedUpFor);
        }

        /// The stamp of the access token <paramref name="portal"/> keeps now (ScanServerClient.StampOf, as the capture's
        /// requests are stamped): it changes with a renewal or a new sign-in, and keeps no token.
        private static int AccessTokenStamp(PortalSignIn portal) => ScanServerClient.StampOf(portal != null ? portal.SignIn.AccessToken : null);

        /// Points the capture and tagging at the Scan server to use now (CurrentServer) when their client was made for
        /// another. Only between scans: a scan keeps its server to the end, and the change waits for it (Update).
        private void FollowScanServer()
        {
            if (_capture == null || _pinner == null) return;
            EndpointCheck server = CurrentServer();
            string resource = _accountServer != null ? _accountServer.Resource : null;
            bool same = _client != null && _client.OwnerCurrent && resource == _clientResource && server.Status == _clientServer.Status && server.Url.ToString() == _clientServer.Url.ToString();
            _serverChangeWaits = !same && Phase != ScanCapture.Phase.Idle;
            if (!same && !_serverChangeWaits)
            {
                UseClient(NewScanClient());
                Debug.Log(ClientFromAccount ? "[scan] scanning to the Companion Account's Scan server" : "[scan] scanning to the typed or built-in Scan server");
            }
            RefreshSoon();
        }

        // ── The Scan server's health ─────────────────────────────────────────────────────────────────────────────────

        /// Reads the server's /health now and then, and at once after the address changed or the app came back, so the
        /// panel says whether scans can go anywhere before one is started.
        private IEnumerator WatchServerHealth()
        {
            while (true)
            {
                if (!PosesOnly && _capture != null && !HealthChecksOffForTests)
                {
                    bool wasOffline = _health.Current == ScanServerHealth.State.Unreachable;
                    var checkedClient = _capture.Client;
                    yield return _health.Check(checkedClient);
                    if (_wrist != null && wasOffline && _health.IsReachable && _capture.Client == checkedClient &&
                        _capture.WaitingKeyframes > 0 && _capture.CurrentPhase == ScanCapture.Phase.Idle && !_capture.IsSendingKept)
                        _capture.RetryPendingNow();
                    RefreshSoon();
                }
                float wait = _capture != null && _capture.CurrentPhase == ScanCapture.Phase.Recording ? HealthEveryRecording : HealthEveryIdle;
                float until = Time.unscaledTime + wait;
                while (Time.unscaledTime < until && !_checkHealthNow) yield return null;
                _checkHealthNow = false;
            }
        }

        // ── The system keyboard ──────────────────────────────────────────────────────────────────────────────────────

        /// The system keyboard, starting from <paramref name="text"/>: <paramref name="done"/> gets what was typed when the
        /// person is done, if anything was (with <paramref name="allowEmpty"/>, an emptied text too: it clears a name).
        /// Cancel does nothing.
        private void OpenKeyboard(string text, TouchScreenKeyboardType type, string placeholder, Action<string> done, bool allowEmpty = false)
        {
            if (KeyboardStandInForTests)
            {
                KeyboardPromptForTests = placeholder;
                _keyboardDone = done;
                _keyboardAllowsEmpty = allowEmpty;
                return;
            }
            if (!TouchScreenKeyboard.isSupported)
            {
                _notice = "this device has no system keyboard here: choose from the buttons instead";
                Refresh();
                return;
            }
            try { _keyboard = TouchScreenKeyboard.Open(text ?? "", type, false, false, false, false, placeholder); }
            catch (Exception) { _keyboard = null; }
            if (_keyboard == null)
            {
                _notice = "Keyboard unavailable. Use the buttons instead.";
                Refresh();
                return;
            }
            _keyboardDone = done;
            _keyboardAllowsEmpty = allowEmpty;
        }

        /// Tests only: the keyboard is not opened; it waits for <see cref="TypeForTests"/>, and its prompt is kept.
        internal bool KeyboardStandInForTests { get; set; }

        /// Tests only: the prompt of the keyboard opened last (with <see cref="KeyboardStandInForTests"/>).
        internal string KeyboardPromptForTests { get; private set; }

        /// Tests only: the person typed <paramref name="text"/> and was done (null: cancelled).
        internal void TypeForTests(string text)
        {
            Action<string> done = _keyboardDone;
            bool allowEmpty = _keyboardAllowsEmpty;
            _keyboardDone = null;
            KeyboardPromptForTests = null;
            if (text != null && (allowEmpty || !string.IsNullOrWhiteSpace(text))) done?.Invoke(text);
        }

        private void UpdateKeyboard()
        {
            if (_keyboard == null) return;
            switch (_keyboard.status)
            {
                case TouchScreenKeyboard.Status.Done:
                    string text = _keyboard.text ?? "";
                    Action<string> done = _keyboardDone;
                    bool allowEmpty = _keyboardAllowsEmpty;
                    _keyboard = null;
                    _keyboardDone = null;
                    if (allowEmpty || !string.IsNullOrWhiteSpace(text)) done?.Invoke(text);
                    break;
                case TouchScreenKeyboard.Status.Canceled:
                case TouchScreenKeyboard.Status.LostFocus:
                    _keyboard = null;
                    _keyboardDone = null;
                    break;
            }
        }

        // ── Each frame ───────────────────────────────────────────────────────────────────────────────────────────────

        private PhoneBack _back;

        // Android reports Back as Escape. Let the keyboard take it first. Use the page's own return action so
        // cancelling sign-in stops polling and nested pages go back to the place they were opened from.
        private void HandlePhoneBack()
        {
            if (_back == null || !_back.TakePress(typing: _keyboard != null) || _mode == Mode.Main) return;

            if (_mode == Mode.Tag)
            {
                // Done can resend a finished scan. Leave that decision with the person making the changes.
                if (!Recording && _pinner.HasUnsavedEdits)
                {
                    _confirmDelete = false;
                    _notice = "Tap Done to save your changes.";
                    Refresh();
                }
                else Show(Mode.Main);
                return;
            }

            if (!_buttons.TryGetValue(_mode, out List<Button> buttons)) return;
            string action = _mode == Mode.Account ? AccountPage.CancelName :
                            _mode == Mode.Consent ? "Decline" :
                            _mode == Mode.Placing ? "Cancel" :
                            _mode == Mode.Licences ? LicencesPage.BackName : "Back";
            foreach (Button button in buttons)
            {
                if (button == null || button.name != action || !button.isActiveAndEnabled || !button.IsInteractable()) continue;
                button.onClick.Invoke();
                return;
            }
        }

        private void Update()
        {
            // XRI writes its cached interactor back after dispatch. Disabling a poking finger from
            // inside its own callback would leave it registered while it holds the menu.
            if (_pendingWrist is PanelHand target)
            {
                _pendingWrist = null;
                if (target == _anchor.Hand) _anchor.SetPinned(false);
                else MoveMenuTo(target);
            }
            UpdateDepthMarker();
            CheckAskFocus();
            UpdateWristRecall();
            HandlePhoneBack();
            UpdateKeyboard();
            // Withdraw's time for a second press ran out: it is put back.
            if (_withdrawArmedUntil >= 0f && !WithdrawArmed && DisarmWithdraw()) Refresh();
            if (_deleteHeldArmedUntil >= 0f && Time.unscaledTime >= _deleteHeldArmedUntil && DisarmDeleteHeld()) Refresh();
            if (_askingUntil >= 0f && Time.unscaledTime >= _askingUntil && StopAsking()) Refresh();
            // A change of Scan server waited for the scan to end (FollowScanServer).
            if (_serverChangeWaits && Phase == ScanCapture.Phase.Idle) FollowScanServer();
            // A look-up that found no Scan server for the account is asked again when its wait is over (LookAgainLater).
            if (LookupWaits && Time.unscaledTime >= _lookupAgainAt) FindAccountServerAgain();
            if (_mode == Mode.Placing) UpdatePlacing();
            if (_mode == Mode.FloorSync) UpdateFloorSync();
            UpdateDropPress();
            if (_mode == Mode.Moving) UpdateMoving();
            RoomMeshFollowsTheScan();
            float now = Time.unscaledTime;
            if (_status != null && StatusRowsShown && _panel.ContentVisible) _status.Animate(now);
            if (_dock != null) _dock.Tick(now);
            if (_panel == null || now < _nextRefresh) return;
            Refresh();
        }

        private void OnDestroy()
        {
            EndInspection();
            _back?.Dispose();
            InvalidateAskRequests();
            if (_capture != null) _capture.DepthAccepted -= InspectDepth;
            if (_floorInk != null) Destroy(_floorInk);
            if (_agentOrb != null)
            {
                Destroy(_agentOrb.texture);
                Destroy(_agentOrb);
            }
            // A look-up of the account's Scan server still out is for nobody now.
            _lookup?.Cancel();
        }

        /// The scene and the tagging change often (a runtime may report its planes every frame): the panel redraws at most
        /// ten times a second for them.
        private void RefreshSoon()
        {
            _nextRefresh = Mathf.Min(_nextRefresh, Time.unscaledTime + 0.1f);
        }

        /// Tests only: the panel keeps the page and buttons as a test set them (no refresh from the scan's state or events).
        internal bool FrozenForTests { get; set; }

        /// A scan recording on a server settles an Allow that ended its hold (ScanConsent.Recorded). Its Stop sends the
        /// changes made until then: a tag's page that stays open meanwhile holds none from before that (ChangesNotSent).
        private void NoteRecording()
        {
            ObserveAskSession();
            if (Recording) _showDestination = false;
            if (_capture.CurrentPhase != ScanCapture.Phase.Recording) return;
            ScanConsent.Recorded(_capture.LastScanServer);
            _editsBeforeTagPage = 0;
        }

        private void Refresh()
        {
            if (_panel == null || _capture == null || FrozenForTests) return;
            FollowArmedStart();
            // The sign-in a phone's scan asked for while recording opens once it has stopped; showing it refreshed the panel.
            if (OpenSignInIfStopped()) return;
            _nextRefresh = Time.unscaledTime + 0.5f;
            if (_resendAfterSave.HasValue && !_capture.IsResaving)
            {
                // The changes made while the scan was being sent again follow it.
                DateTime made = _resendAfterSave.Value;
                _resendAfterSave = null;
                if (_notice == AfterSaveNotice) _notice = ""; // there may be none: Done was tapped with nothing changed
                SendTagChanges(made);
            }
            FollowKeptChanges();
            Observe();
            // The badge is in the title band on every page, so every page refreshes it. Refreshed by some pages only, it
            // froze on the others: on Settings at "REC 00:41", and on a tag's pages, whose clock stood still while the scan
            // recorded and which still read "● REC 00:00" after Stop (the UI audit's screenshots, 2026-12-05).
            RefreshBadge(Phase, PosesOnly);
            if (_switchHand != null) SetLabel(_switchHand, _anchor.Hand == PanelHand.Left ? "Right hand" : "Left hand");
            switch (_mode)
            {
                case Mode.Consent:
                    RefreshConsent();
                    break;
                case Mode.Ask:
                case Mode.Models:
                    RefreshCompanion();
                    break;
                case Mode.Settings:
                case Mode.Connection:
                    RefreshSettings();
                    break;
                case Mode.Tag:
                    RefreshTag();
                    break;
                case Mode.TagType:
                case Mode.TagField:
                case Mode.TagAdd:
                case Mode.TagNewType:
                    RefreshTagSubPage();
                    break;
                case Mode.FloorSync:
                    RefreshFloorSync();
                    break;
                case Mode.Placing:
                    if (!Recording)
                    {
                        // The scan stopped while a tag was being placed (the app paused, or the keyframe limit).
                        _notice = "not added: the scan stopped. " + TagRule;
                        Show(Mode.Main);
                        break;
                    }
                    _panel.Title.text = "Add a tag";
                    _panel.Body.text = _wrist != null
                        ? "Point at the object and pinch.\n\nCheck where the ray meets the surface, then choose a label."
                        : "Point a ray at the object and pull the trigger (or pinch).\n" +
                          "The tag goes where the ray meets the room; then choose what it is.";
                    break;
                case Mode.Status:
                    RefreshMain();
                    _panel.Title.text = "Scan status";
                    break;
                case Mode.Help:
                    RefreshHelp();
                    break;
                case Mode.Moving:
                    RefreshMoving();
                    break;
                case Mode.Place:
                    RefreshPlace();
                    break;
                case Mode.Licences:
                    _panel.Title.text = LicencesPage.Title;
                    break;
                case Mode.Account:
                    // The page keeps itself up to date (AccountPage). Not RefreshMain: on headsets it would show the main
                    // page's buttons over this one. The scan's cues still play (Observe, above).
                    _panel.Title.text = _accountPage.PageTitle;
                    break;
                default:
                    RefreshMain();
                    break;
            }
        }

        // ── The main page: the scan's state at a glance ──────────────────────────────────────────────────────────────

        /// Notes what changed since the last refresh (the phase, keyframes sent and failed) for the status rows, and plays
        /// the cues it makes (ScanFeedback): a sound, and a pulse on the controllers.
        private void Observe()
        {
            float now = Time.unscaledTime;
            ScanCapture.Phase phase = Phase;
            KeyframeGate gate = _capture.Gate;
            int sent = gate != null ? gate.Sent : 0;
            int failed = gate != null ? gate.Failed : 0;
            int taken = gate != null ? gate.NextIndex : 0;
            int unavailable = gate != null ? gate.Unavailable : 0;
            if (phase == ScanCapture.Phase.Recording && _seenPhase != ScanCapture.Phase.Recording)
            {
                _recordingSince = now;
                _lastUploadOk = _lastUploadFailed = -1f;
                _lastFrameAt = now;
                _unavailableAtFrame = unavailable;
                _seenTaken = taken;
            }
            if (sent > _seenSent) _lastUploadOk = now;
            if (failed > _seenFailed) _lastUploadFailed = now;
            if (taken > _seenTaken)
            {
                _lastFrameAt = now;
                _unavailableAtFrame = unavailable;
            }
            _seenPhase = phase;
            _seenSent = sent;
            _seenFailed = failed;
            _seenTaken = taken;
            _feedback?.Observe(new ScanSnapshot
            {
                Phase = phase,
                Sent = sent,
                Failed = failed,
                Objects = _pinner.Book.Listed().Count(),
                TaggingFailures = _pinner.Failures,
                // A scan without photos is not a success to be heard.
                Export = LastScanEmpty ? DetectionPinner.ExportStep.Failed : _pinner.Export,
                FinalizeFailed = _capture.LastFinalizeFailed,
                ServerReachable = PosesOnly || _health.Current == ScanServerHealth.State.Unknown ? (bool?)null : _health.IsReachable,
                DepthReady = _capture.DepthStep == DepthStepState.Ready,
                HeldForSignIn = _capture.HeldForSignIn,
                StartCancelled = _capture.StartCancelled,
            });
        }

        private void RefreshMain()
        {
            bool posesOnly = PosesOnly;
            ScanCapture.Phase phase = Phase;
            bool recording = phase == ScanCapture.Phase.Recording;
            bool details = _wrist != null && _mode == Mode.Status;
            // Start and Stop share one place: Stop while recording; otherwise Start, which says what is going on.
            bool signInFirst = _wrist != null && CanReadPortalQr && (_signInRequired || !_clientServer.IsUsable);
            _start.gameObject.SetActive(!recording && !details && !signInFirst);
            _stop.gameObject.SetActive(recording && !details);
            // Changes sent to the scan after Stop finish first: a new scan starts when they have.
            bool resaving = _capture.IsResaving && phase == ScanCapture.Phase.Idle;
            _start.interactable = phase == ScanCapture.Phase.Idle && !resaving;
            SetLabel(_start, resaving ? "Saving…" : StartLabel(phase));
            _stop.interactable = recording;
            _withdraw.interactable = _capture.CanWithdraw;
            _detect.gameObject.SetActive(!posesOnly && !details);
            SetLabel(_detect, "Detect: " + (_pinner.detect ? "on" : "off"));
            // A tag placed while no scan records would be dropped at the next Start, unseen by any upload.
            _addTag.interactable = _pinner.Probe != null && recording;
            if (_portalEntry != null && !details)
            {
                bool offer = CanReadPortalQr && _mode == Mode.Main;
                _portalEntry.gameObject.SetActive(offer);
                if (_quickAsk == null) _addTag.gameObject.SetActive(!offer && _mode == Mode.Main);
            }
            if (_spaceSetup != null)
            {
                _spaceSetup.gameObject.SetActive(XrPlatform.Extras != null && (_wrist == null || (details && XrPlatform.Extras.CanRequestSceneCapture)));
                _spaceSetup.interactable = XrPlatform.Extras != null && XrPlatform.Extras.CanRequestSceneCapture && phase == ScanCapture.Phase.Idle;
            }

            _panel.Title.text = !_tallWrist ? "Companion Scan" : _anchor.Pinned ? "Locked"
                : _anchor.State == HandPanelAnchor.Placement.InFront ? (_anchor.Hand == PanelHand.Right ? "Lift right" : "Lift left")
                : "Scan";
            _panel.Body.text = "";
            // The badge: Refresh, for every page, before this (the dock's chip shows it).
            RefreshServerRow(posesOnly, recording);
            RefreshFramesRow(posesOnly, phase);
            RefreshTaggingRow(posesOnly, recording);
            RefreshRoomRow();
            RefreshUploadRow(posesOnly, phase);
            if (_wrist != null && _capture.WaitingKeyframes > 0 && phase == ScanCapture.Phase.Idle)
            {
                if (_status.Badge == "READY") _status.SetBadge("QUEUED", StatusTone.Busy);
                if (_status.Tone(ScanStatusView.Upload) == StatusTone.Idle)
                    _status.SetRow(ScanStatusView.Upload, "Waiting for upload", StatusTone.Busy);
            }
            if (_wrist == null)
            {
                _status.SetNotice(NoticeText(posesOnly, phase));
                if (HasQuestToolsRow)
                {
                    LayoutFloorSync(recording);
                    LayoutQuickAsk(recording);
                }
            }
            else if (details)
            {
                string message = MessageAndHeld();
                _status.SetNotice(message == _profile.Summary ? "Point with your free hand and pinch a button." : message);
            }
            else
            {
                _status.SetNotice(MessageAndHeld());
                _wrist.Refresh(_capture, phase, _status, _scene?.PlaneCount ?? 0, _pinner.Book.Listed().Count(),
                    _pinner.detect, _notice, _clientServer.IsUsable, _health.IsReachable, !recording && MayAskAboutWalk(AskServer), _depthGuide.Cue);
                LayoutFloorSync(recording);
                RefreshWristEntry();
                LayoutQuickAsk(recording);
            }
            RefreshDock(phase, posesOnly);
        }

        /// The phone's dock: the chip shows the badge and the one row that matters now (the keyframes while a scan opens or
        /// records, the upload while it saves, else the last scan's upload or the server), and the latest message (the
        /// app's notice, else the capture's) shows for a few seconds when it changes.
        private void RefreshDock(ScanCapture.Phase phase, bool posesOnly)
        {
            if (_dock == null) return;
            int row;
            string prefix = "";
            switch (phase)
            {
                case ScanCapture.Phase.Preparing:
                case ScanCapture.Phase.Opening:
                case ScanCapture.Phase.Recording:
                    row = ScanStatusView.Frames;
                    break;
                case ScanCapture.Phase.Finalizing:
                    row = ScanStatusView.Upload;
                    break;
                default:
                    bool lastScan = !posesOnly && (_capture.LastFinalizeFailed || _pinner.Export != DetectionPinner.ExportStep.None);
                    row = lastScan ? ScanStatusView.Upload : ScanStatusView.Server;
                    if (NoTracking && !lastScan)
                    {
                        _dock.SetState(_status.Badge, _status.BadgeTone, "No AR tracking: this phone cannot scan", StatusTone.Bad);
                        _dock.ShowMessage(MessageAndHeld(), Time.unscaledTime);
                        return;
                    }
                    if (row == ScanStatusView.Server && !posesOnly) prefix = "Server ";
                    break;
            }
            string line = prefix + _status.Value(row);
            StatusTone tone = _status.Tone(row);
            int objects = _pinner.Book.Listed().Count();
            if (phase == ScanCapture.Phase.Recording && _capture.DepthStep == DepthStepState.Moving)
            {
                // The step at the start of a scan: the chip asks for movement until depth is measured (DepthStartStep).
                line = DepthStepLine;
                tone = StatusTone.Busy;
            }
            else if (phase == ScanCapture.Phase.Recording && _signInAtStop)
            {
                // The Scan server asked for a sign-in: the scan goes on, and the sign-in page opens at Stop (AskForSignInAtStop).
                line = SignInAtStopLine(_capture.Gate != null ? _capture.Gate.Waiting : 0);
                tone = StatusTone.Bad;
            }
            else if (phase == ScanCapture.Phase.Recording && objects > 0) line += " · " + objects + (objects == 1 ? " object" : " objects");
            _dock.SetState(_status.Badge, _status.BadgeTone, line, tone);
            _dock.ShowMessage(MessageAndHeld(), Time.unscaledTime);
        }

        /// The chip's line while the step at the start of a scan asks for movement (ScanCapture.DepthStep is Moving).
        internal const string DepthStepLine = "Move slowly side to side to measure depth";

        private string StartLabel(ScanCapture.Phase phase)
        {
            switch (phase)
            {
                case ScanCapture.Phase.Preparing:
                case ScanCapture.Phase.Opening: return _capture.AwaitingPermission != null ? "Waiting…" : "Connecting…";
                case ScanCapture.Phase.Finalizing: return "Saving…";
                case ScanCapture.Phase.Withdrawing: return "Withdrawing…";
                default: return "Start scan";
            }
        }

        /// The finished scan is on the server without the last changes to its tags, and nothing sends them by itself: the
        /// server would not take them, or they could not be kept on the device (SendTagChanges). The next change sends them
        /// too. Not said of what the person is changing at a tag's page: it goes when the page closes. The pinner's Export says
        /// nothing of the scan then: it is Failed when the changed copy's own upload was the one refused.
        private bool ChangesNotSent =>
            Phase == ScanCapture.Phase.Idle && !string.IsNullOrEmpty(_capture.LastGlbFilename) &&
            _pinner.HasUnsavedEditsAmong(IsTagPage(_mode) ? _editsBeforeTagPage : _pinner.EditCount) &&
            !_capture.LastFinalizeFailed && !_capture.LastChangesWait && !_capture.IsResaving;

        /// The pinner's EditCount when the tag's page that shows was opened; 0 once a scan recorded since.
        private int _editsBeforeTagPage;

        private void RefreshBadge(ScanCapture.Phase phase, bool posesOnly)
        {
            // Account state can change between Update and LateUpdate. The periodic
            // capture refresh must not replace a sign-in prompt with READY.
            if (_mode == Mode.Account && _portalPair != null && CanReadPortalQr)
            {
                switch (_account.SignIn.State)
                {
                    case DeviceSignInState.Checking: _status.SetBadge("CHECKING", StatusTone.Busy); return;
                    case DeviceSignInState.Failed: _status.SetBadge("RETRY", StatusTone.Bad); return;
                    case DeviceSignInState.Expired:
                    case DeviceSignInState.Denied: _status.SetBadge("RETRY", StatusTone.Busy); return;
                }
            }
            if (_mode == Mode.Account && _portalPair != null && _account.SignIn?.State == DeviceSignInState.ShowingCode &&
                CanReadPortalQr && !_portalPair.Reading)
            {
                _status.SetBadge(_portalPair.Linking ? "LINKING" : Clock(_account.SignIn.SecondsLeft), StatusTone.Busy);
                return;
            }
            if (_mode == Mode.Account && _portalPair != null && _portalPair.Active && _portalPair.Reading)
            {
                _status.SetBadge("CAM " + _portalPair.SecondsToRead + "s", StatusTone.Busy);
                return;
            }

            switch (phase)
            {
                case ScanCapture.Phase.Preparing:
                case ScanCapture.Phase.Opening:
                    _status.SetBadge(_capture.AwaitingPermission != null ? "WAITING" : "CONNECTING", StatusTone.Busy);
                    return;
                case ScanCapture.Phase.Recording:
                    _status.SetBadge("● REC " + Clock(Time.unscaledTime - _recordingSince), StatusTone.Live);
                    return;
                case ScanCapture.Phase.Finalizing:
                    _status.SetBadge("SAVING", StatusTone.Busy);
                    return;
                case ScanCapture.Phase.Withdrawing:
                    _status.SetBadge("WITHDRAWING", StatusTone.Busy);
                    return;
            }
            if (_capture.IsResaving) _status.SetBadge("SAVING", StatusTone.Busy);
            else if (posesOnly) _status.SetBadge("READY", StatusTone.Idle);
            else if (NoTracking && _pinner.Export == DetectionPinner.ExportStep.None) _status.SetBadge("NO AR", StatusTone.Bad);
            else if (_health.Current == ScanServerHealth.State.Unreachable || _health.Current == ScanServerHealth.State.Refused ||
                     _health.Current == ScanServerHealth.State.NotConfigured) _status.SetBadge("OFFLINE", StatusTone.Bad);
            else if (_capture.LastFinalizeFailed) _status.SetBadge("NOT FINALIZED", StatusTone.Bad);
            else if (_capture.LastChangesWait) _status.SetBadge("CHANGES WAIT", StatusTone.Busy);
            else if (ChangesNotSent) _status.SetBadge("NOT UPDATED", StatusTone.Bad);
            else if (LastScanEmpty) _status.SetBadge("NO PHOTOS", StatusTone.Bad);
            else if (_pinner.Export == DetectionPinner.ExportStep.Uploaded) _status.SetBadge("SAVED", StatusTone.Ok);
            else if (_pinner.Export == DetectionPinner.ExportStep.Failed) _status.SetBadge("NOT SAVED", StatusTone.Bad);
            else _status.SetBadge("READY", _health.IsReachable ? StatusTone.Ok : StatusTone.Idle);
        }

        private void RefreshServerRow(bool posesOnly, bool recording)
        {
            if (posesOnly)
            {
                _status.SetRow(ScanStatusView.Server, "not used: scans stay on this headset", StatusTone.Idle);
                return;
            }
            // While recording, the keyframe uploads are the freshest word on the connection.
            if (recording && _lastUploadFailed > _lastUploadOk && _lastUploadFailed > 0f)
            {
                _status.SetRow(ScanStatusView.Server, "uploads failing: " + _capture.Status, StatusTone.Bad);
                return;
            }
            if (recording && _lastUploadOk > 0f)
            {
                _status.SetRow(ScanStatusView.Server, "connected: keyframes landing" + (_health.IsReachable ? " · " + _health.Describe() : ""), StatusTone.Ok);
                return;
            }
            switch (_health.Current)
            {
                case ScanServerHealth.State.Reachable:
                    bool modelReady = _health.Engine.Length == 0 || _health.Engine == "ready";
                    _status.SetRow(ScanStatusView.Server, _health.Describe(), modelReady ? StatusTone.Ok : StatusTone.Busy);
                    break;
                case ScanServerHealth.State.Unknown:
                    _status.SetRow(ScanStatusView.Server, _health.InFlight ? "checking…" : "not checked yet", StatusTone.Busy);
                    break;
                default:
                    _status.SetRow(ScanStatusView.Server, _clientServer.Status == EndpointStatus.NotConfigured
                                       ? "not set yet: see Settings" : _health.Describe(), StatusTone.Bad);
                    break;
            }
        }

        /// Seconds a scan may go with keyframes due and no image from the camera before the frames row says so.
        internal const float CameraSilentSeconds = 3f;

        /// True when the camera started but gives no image: since the last keyframe it took (or since Start), keyframes
        /// were due and none could be taken, for <see cref="CameraSilentSeconds"/>. Walking does not mend that (the Quest
        /// frame path in Meta XR Simulator, 2026-12-01: a whole scan sent nothing under "walk slowly, look around").
        /// Standing still is not silence: no keyframe is due then, so none is missing.
        internal static bool CameraGivesNoFrames(int unavailableSinceLastFrame, float secondsSinceLastFrame) =>
            unavailableSinceLastFrame > 0 && secondsSinceLastFrame >= CameraSilentSeconds;

        /// The frames row while a scan records: the counts, then what the person can do, or that the camera gives nothing.
        internal static string RecordingFramesLine(int sent, int failed, bool noCameraFrames) => RecordingFramesLine(sent, failed, 0, noCameraFrames);

        /// The frames row while a scan records, with the keyframes waiting on the device to be sent again
        /// (KeyframeGate.Waiting, counted in its Failed).
        internal static string RecordingFramesLine(int sent, int failed, int waiting, bool noCameraFrames)
        {
            string counts = FramesCounts(sent, failed, waiting);
            if (noCameraFrames) return counts + " · no camera frames";
            return counts + (sent == 0 && failed == 0 ? " · walk slowly, look around" : "");
        }

        /// The keyframe counts: those the server has, those waiting on the device to be sent again, and those lost.
        internal static string FramesCounts(int sent, int failed, int waiting)
        {
            int lost = Math.Max(0, failed - waiting);
            return sent + " sent" + (waiting > 0 ? " · " + waiting + " waiting" : "") + (lost > 0 ? " · " + lost + " failed" : "");
        }

        private void RefreshFramesRow(bool posesOnly, ScanCapture.Phase phase)
        {
            KeyframeGate gate = _capture.Gate;
            int sent = gate != null ? gate.Sent : 0, failed = gate != null ? gate.Failed : 0, poses = gate != null ? gate.NextIndex : 0;
            int waiting = gate != null ? gate.Waiting : 0;
            if (posesOnly)
            {
                _status.SetRow(ScanStatusView.Frames, poses == 0 && phase != ScanCapture.Phase.Recording ? "none yet" : poses + (poses == 1 ? " point" : " points") + " on your path",
                               phase == ScanCapture.Phase.Recording ? StatusTone.Live : StatusTone.Idle);
                return;
            }
            string counts = FramesCounts(sent, failed, waiting);
            switch (phase)
            {
                case ScanCapture.Phase.Recording:
                    bool failing = _lastUploadFailed > _lastUploadOk;
                    bool noFrames = _capture.Frames == null ||
                                    CameraGivesNoFrames(gate != null ? gate.Unavailable - _unavailableAtFrame : 0, Time.unscaledTime - _lastFrameAt);
                    _status.SetRow(ScanStatusView.Frames, RecordingFramesLine(sent, failed, waiting, noFrames),
                                   failing || noFrames ? StatusTone.Bad : sent > 0 ? StatusTone.Live : StatusTone.Busy);
                    break;
                case ScanCapture.Phase.Finalizing:
                    _status.SetRow(ScanStatusView.Frames, counts + " · finishing the last upload", StatusTone.Busy);
                    break;
                case ScanCapture.Phase.Preparing:
                case ScanCapture.Phase.Opening:
                    string awaiting = _capture.AwaitingPermission;
                    _status.SetRow(ScanStatusView.Frames,
                                   awaiting == null ? "opening a session…"
                                   : _profile.Permissions.Contains(awaiting) ? "waiting for the camera permission" : "waiting for a permission",
                                   StatusTone.Busy);
                    break;
                default:
                    _status.SetRow(ScanStatusView.Frames, gate != null && (sent > 0 || failed > 0) ? counts + " in the last scan" : "none yet",
                                   StatusTone.Idle);
                    break;
            }
        }

        private void RefreshTaggingRow(bool posesOnly, bool recording)
        {
            int objects = _pinner.Book.Listed().Count();
            string count = objects + (objects == 1 ? " object" : " objects");
            if (posesOnly)
            {
                _status.SetRow(ScanStatusView.Tagging, "not on this device · " + count, StatusTone.Idle);
                return;
            }
            if (!_pinner.detect)
            {
                _status.SetRow(ScanStatusView.Tagging, "off · " + count, StatusTone.Idle);
                return;
            }
            if (!_pinner.BackendUsable)
            {
                string problem = DetectionProblem();
                _status.SetRow(ScanStatusView.Tagging, "cannot tag: " + (problem != null ? problem + " (Settings > Detection address)" : _pinner.Status), StatusTone.Bad);
                return;
            }
            string backend = _pinner.backend == DetectionPinner.Backend.Infer ? "the vision model" : "detection";
            if (_pinner.InFlight)
            {
                _status.SetRow(ScanStatusView.Tagging, count + " · asking " + backend + "…", StatusTone.Busy);
                return;
            }
            string last = _pinner.Requests > 0 ? " · last: " + _pinner.Status : recording ? " · waiting for a keyframe" : "";
            bool failedLast = _pinner.Failures > 0 && _pinner.Status.StartsWith(_pinner.backend == DetectionPinner.Backend.Infer ? "vision model:" : "detection:", StringComparison.Ordinal);
            _status.SetRow(ScanStatusView.Tagging, count + last, failedLast ? StatusTone.Bad : objects > 0 ? StatusTone.Ok : StatusTone.Idle);
        }

        private void RefreshRoomRow()
        {
            if (_roomRefused.Count > 0)
            {
                _status.SetRow(ScanStatusView.Room, "not allowed: allow spatial data for Scan Unity in the headset's settings", StatusTone.Bad);
                return;
            }
            if (_askingForRoom || (_capture.AwaitingPermission != null && _profile.ScenePermissions.Contains(_capture.AwaitingPermission)))
            {
                _status.SetRow(ScanStatusView.Room, "waiting for the permission", StatusTone.Busy);
                return;
            }
            if (_roomUnanswered.Count > 0)
            {
                _status.SetRow(ScanStatusView.Room, "permission not answered yet: Start scan asks again", StatusTone.Bad);
                return;
            }
            bool any = _scene != null && (_scene.PlaneCount > 0 || _scene.VolumeCount > 0 || _scene.MeshCount > 0);
            _status.SetRow(ScanStatusView.Room, SceneLine(), any ? StatusTone.Ok : StatusTone.Idle);
        }

        private void RefreshUploadRow(bool posesOnly, ScanCapture.Phase phase)
        {
            if (posesOnly)
            {
                int kept = KeptNow().Count;
                _status.SetRow(ScanStatusView.Upload, kept == 0 ? "no scans on this headset" : Scans(kept) + " on this headset (Settings deletes)", StatusTone.Idle);
                return;
            }
            if (_capture.LastFinalizeFailed && phase == ScanCapture.Phase.Idle)
            {
                // The keyframes (and the model, if it went) are on the server, but the session does not name them. A row is one
                // short line: why, and when the app tries again, is the message's to say.
                _status.SetRow(ScanStatusView.Upload, _pinner.Export == DetectionPinner.ExportStep.Uploaded ? "uploaded, but not finalized" : "not finalized",
                               StatusTone.Bad);
                return;
            }
            if (_capture.LastChangesWait && !_capture.IsResaving && phase == ScanCapture.Phase.Idle)
            {
                // The scan on the server is whole: it stays as it was until the changes are in it.
                _status.SetRow(ScanStatusView.Upload, _capture.OwedModel(_capture.SessionId) != null ? "saved; last changes not sent yet"
                                                                                                     : "saved; last changes not in it yet",
                               StatusTone.Busy);
                return;
            }
            if (ChangesNotSent)
            {
                _status.SetRow(ScanStatusView.Upload, "saved; last changes not in it", StatusTone.Bad);
                return;
            }
            switch (_pinner.Export)
            {
                case DetectionPinner.ExportStep.Waiting:
                    _status.SetRow(ScanStatusView.Upload, "waiting for the last tags…", StatusTone.Busy);
                    return;
                case DetectionPinner.ExportStep.Building:
                    _status.SetRow(ScanStatusView.Upload, "building the 3D model (glTF)…", StatusTone.Busy);
                    return;
                case DetectionPinner.ExportStep.Uploading:
                    _status.SetRow(ScanStatusView.Upload, _pinner.ExportStatus + "…", StatusTone.Busy);
                    return;
                case DetectionPinner.ExportStep.Uploaded:
                    if (LastScanEmpty && phase == ScanCapture.Phase.Idle)
                    {
                        _status.SetRow(ScanStatusView.Upload, "no photos in this scan", StatusTone.Bad);
                        return;
                    }
                    _status.SetRow(ScanStatusView.Upload, phase == ScanCapture.Phase.Finalizing
                                       ? "uploaded · finalizing the session…"
                                       : "uploaded: " + _pinner.UploadedFile + " · open it in the server's /editor", phase == ScanCapture.Phase.Finalizing ? StatusTone.Busy : StatusTone.Ok);
                    return;
                case DetectionPinner.ExportStep.Failed:
                    _status.SetRow(ScanStatusView.Upload, _pinner.ExportStatus, StatusTone.Bad);
                    return;
            }
            _status.SetRow(ScanStatusView.Upload, phase == ScanCapture.Phase.Recording ? "built and uploaded when you stop" : "nothing sent yet", StatusTone.Idle);
        }

        /// The latest message: the app's own notice, else the capture's; while Start waits for a permission's prompt, the
        /// capture's wait, which says where the prompt may be, comes first. What the capture has given up is said before the
        /// notice too, which would hide it (ScanCapture.GivenUp). On a phone's 3DoF fallback the capture's first
        /// line names the AR path it would use, which is not running (the Status page said "ARCore's CPU image and camera
        /// pose through AR Foundation" with ARCore failed, phone emulator 2026-12-01): the fallback's line stands in for it. Of a scan without photos it does not say "finalized".
        private string LatestMessage()
        {
            if (_capture.AwaitingPermission != null) return _capture.Status;
            if (!string.IsNullOrEmpty(_notice))
            {
                string givenUp = _capture.GivenUp;
                return givenUp.Length == 0 ? _notice : givenUp + "; " + _notice;
            }
            if (LastScanEmpty && _capture.Status.StartsWith("finalized:", StringComparison.Ordinal)) return EmptyScanMessage;
            string fallback = TrackingFallbackLine();
            if (fallback != null && (string.IsNullOrEmpty(_capture.Status) || (_profile != null && _capture.Status == _profile.Summary))) return fallback;
            return _capture.Status;
        }

        /// That scans are held on the device, while the capture is idle. Null when none is, and while the account's Scan server
        /// is looked up, as they may be for it.
        private string HeldLine() => Phase == ScanCapture.Phase.Idle && !_findingServer ? _capture.HeldUploads : null;

        /// The capture's latest message with the held scans' line under it. The line never stands in the message's place, which
        /// may say why a scan did not start or that a delete was refused; only the start-up summary gives way to it. The app's
        /// own notices show alone.
        private string MessageAndHeld()
        {
            string latest = LatestMessage(), held = HeldLine();
            if (held == null || !string.IsNullOrEmpty(_notice)) return latest;
            return string.IsNullOrEmpty(latest) || latest == _profile.Summary ? held : latest + "\n" + held;
        }

        /// On a phone without AR tracking (the rig's 3DoF fallback), what that means for a scan; null otherwise.
        internal static string TrackingFallbackLine()
        {
            PhoneTrackingFallback fallback = CompanionRig.Instance != null ? CompanionRig.Instance.Fallback : null;
            return fallback != null && fallback.Current == PhoneTrackingFallback.Mode.ThreeDof
                ? "No AR tracking on this phone: the view only turns with it, and a scan cannot start."
                : null;
        }

        /// The latest message under the rows: the app's own notice, else the capture's, then the rules that apply now.
        private string NoticeText(bool posesOnly, ScanCapture.Phase phase)
        {
            var sb = new StringBuilder();
            string latest = LatestMessage();
            // Keep runtime notices and permission failures intact. The hardware source
            // belongs in diagnostics, while the idle wrist should suggest a first action.
            bool firstWalk = HasQuestToolsRow && phase == ScanCapture.Phase.Idle && latest == _profile.Summary;
            if (HasQuestToolsRow && phase == ScanCapture.Phase.Recording && _depthGuide.Cue != null &&
                _capture.WaitingKeyframes == 0 && _status.Tone(ScanStatusView.Frames) != StatusTone.Bad)
                sb.AppendLine(_depthGuide.Cue);
            if (posesOnly && phase == ScanCapture.Phase.Idle && latest == _profile.Summary)
                sb.AppendLine("Start a scan to record where you go. It stays on this headset.");
            else if (firstWalk) sb.AppendLine("Start a scan. Look at the floor, each wall and the ceiling. Use Sync to align visits.");
            else if (!string.IsNullOrEmpty(latest)) sb.AppendLine(latest);
            string held = HeldLine();
            if (held != null) sb.AppendLine(held);
            string fallback = TrackingFallbackLine();
            if (fallback != null && latest != fallback) sb.AppendLine(fallback);
            if (!firstWalk && !posesOnly && phase != ScanCapture.Phase.Recording) sb.AppendLine(TagRule);
            if (_anchor != null && _anchor.Pinned)
                sb.AppendLine("Menu anchored. Tap the anchor to return it to your hand.");
            else if (_anchor != null && _anchor.Toggles == 0)
                sb.AppendLine(!_traits.Has(InputKinds.Hands) ? "Point and press the trigger. Use the grip to move or hide the menu."
                    : firstWalk || posesOnly ? "Touch or pinch to select. Use the grip to move or hide the menu."
                    : "Touch a button, or point and pinch. Squeeze a grip to move this panel, again to hide it; hands: palm up, then pinch.");
            return sb.ToString().TrimEnd();
        }

        private static string Clock(float seconds)
        {
            int s = Mathf.Max(0, Mathf.FloorToInt(seconds));
            return (s / 60).ToString("00", System.Globalization.CultureInfo.InvariantCulture) + ":" + (s % 60).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        }

        private string SceneLine()
        {
            if (_scene == null) return "no scene";
            string line = _scene.PlaneCount + " planes, " + _scene.VolumeCount + " volumes, " + _scene.MeshCount + " meshes";
            if (_scene.MeshCount > 0) line += " (" + _scene.MeshVertexCount + " vertices)";
            if (_wrist == null && !PosesOnly && _scene.PlaneCount == 0 && _scene.VolumeCount == 0 &&
                XrPlatform.Extras != null && XrPlatform.Extras.CanRequestSceneCapture) line += " (run Space Setup?)";
            return line;
        }

        /// The consent page in this device's own words (ScanConsent.For): a phone is asked about the phone, not a headset. On
        /// /detect the words say the photos go to the detection service too, and the page names it.
        private void RefreshConsent()
        {
            bool posesOnly = _profile != null && !_profile.UploadsKeyframes && !_capture.placeholderFrames;
            bool detect = OnDetect;
            ScanConsent.Words words = ScanConsent.For(_profile, !posesOnly, detect);
            var sb = new StringBuilder();
            _panel.Title.text = _wrist != null && !posesOnly ? "Share this scan?" : words.Title;
            if (_wrist != null && _consentToggle != null)
            {
                _consentToggle.gameObject.SetActive(!posesOnly);
                SetLabel(_consentToggle, _consentExpanded ? "Summary" : "Details");
            }
            if (_wrist != null && !posesOnly)
            {
                _panel.Body.gameObject.SetActive(_consentExpanded);
                if (!_consentExpanded)
                {
                    _wrist.Sharing(ServerShown(_clientServer, "Choose a server in Settings"),
                        detect ? DetectionShown(_endpoints.Resolve(CompanionService.Detection)) : null);
                    return;
                }
                _wrist.HideSharing();
            }
            sb.AppendLine(words.Line);
            if (!posesOnly)
            {
                foreach (string line in words.Details) sb.AppendLine(line);
                // Start opens this page whatever the server's state, and it named the stand-in address
                // (https://scan-server.endpoint-unavailable.invalid) when none was usable (code review of #27, 2026-12-02).
                // The server this scan goes to: the Companion Account's, or the typed or built-in one (NewScanClient).
                sb.AppendLine("Server: " + ServerShown(_clientServer, "not usable (Settings says why)"));
                if (detect) sb.AppendLine("Detection: " + DetectionShown(_endpoints.Resolve(CompanionService.Detection)));
            }
            _panel.Body.text = sb.ToString();
        }

        /// <summary>
        /// The Scan server as a page names it: its address when it is usable, else "not set" or <paramref name="notUsable"/>.
        /// Never the stand-in address a refused or missing server gets.
        /// </summary>
        private string ServerShown(EndpointCheck check, string notUsable) =>
            check.IsUsable ? _capture.ServerAddress : check.Status == EndpointStatus.NotConfigured ? "not set" : notUsable;

        /// The detection service as the consent page names it, as ServerShown names the Scan server: its address when it is
        /// usable, else "not set" or "not usable (Settings says why)". Never the stand-in address (DetectionClient.Address)
        /// a refused or missing one gets.
        private static string DetectionShown(EndpointCheck check) =>
            check.IsUsable ? check.Url.ToString() : check.Status == EndpointStatus.NotConfigured ? "not set" : "not usable (Settings says why)";

        private void RefreshSettings()
        {
            if (_localSettings)
            {
                RefreshLocalSettings();
                return;
            }
            var sb = new StringBuilder();
            _panel.Title.text = _mode == Mode.Connection ? "Connection info" : "Settings";
            // The server the scans go to now (NewScanClient): the Companion Account's, else the typed or built-in one.
            EndpointCheck check = _clientServer;
            string source = ClientFromAccount ? FromAccount + (_accountServer != null && _accountServer.Name != null ? " (" + _accountServer.Name + ")" : "")
                : check.Source == ConfigOverrides.SourceAsset && _serverFromBuild ? "this build" : check.Source == ConfigOverrides.SourcePlayerPrefs ? "typed in this app" : check.Source;
            // The lines below say why there is none.
            sb.AppendLine("Scan server: " + ServerShown(check, "not usable (see below)"));
            string answered = AccountServerCheckLine();
            if (check.Status == EndpointStatus.NotConfigured)
            {
                // Nothing to say of an address that is not there, but where one comes from.
                sb.AppendLine(SignedInToPortal ? "Type the address of your Scan server." : "Sign in to your Companion Account, or type the address of your Scan server.");
            }
            else
            {
                sb.AppendLine("From: " + source + (answered != null ? ". " + answered : ""));
                sb.AppendLine("Connection: " + _health.Describe());
                if (!check.IsUsable) sb.AppendLine(check.Message);
            }
            string accountServer = AccountServerLine();
            if (accountServer != null) sb.AppendLine(accountServer);
            if (_buildProblem != null) sb.AppendLine(_buildProblem);
            // A withdrawal stays here until its server confirms every delete, also after a restart (review 2026-12-02,
            // C-01): the status line moves on, and nothing may say the scan is deleted before then.
            string withdrawal = _capture.WithdrawalStatus;
            if (withdrawal != null) sb.AppendLine(withdrawal);
            string held = _findingServer ? null : _capture.HeldScansStatus;
            if (held != null) sb.AppendLine(held);
            RefreshDeleteHeld();
            sb.AppendLine("Companion Account: " + AccountLine());
            if (_mode == Mode.Connection && AskServer != null) sb.AppendLine("AI model: " + (AskSelectedModel ?? "Server default"));
            string memory = MemoryLine();
            if (memory != null) sb.AppendLine(memory);
            string problem = DetectionProblem();
            if (problem != null)
            {
                sb.AppendLine("Tagging: " + problem + (_settingsRows != null ? ". Use Edit beside Detector." : ". Set it with Detection address."));
                EndpointCheck detection = _endpoints.Resolve(CompanionService.Detection);
                if (detection.Status != EndpointStatus.NotConfigured) sb.AppendLine(detection.ToString());
            }
            else
            {
                string tagging = _pinner.BackendAddress;
                if (_wrist == null || OnDetect || !_pinner.BackendUsable)
                    sb.AppendLine("Tagging: " + (EndpointCheck.IsUnavailableUrl(tagging) ? "needs a usable Scan server" : tagging + (_pinner.BackendUsable ? "" : " (not usable)")));
            }
            if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(_notice);
            // A change of server made on this page gives up what waited too long for the one it leaves. Last, so that it
            // never pushes off the answer to what was just done here, such as why an address is refused.
            string givenUp = _capture.GivenUp;
            if (givenUp.Length > 0) sb.AppendLine(givenUp);
            if (_settingsRows == null)
                SetLabel(_backend, "Tagging: " + (_pinner.backend == DetectionPinner.Backend.Infer ? "/infer (vision model)" : "/detect"));
            _withdraw.interactable = _capture.CanWithdraw;
            _panel.Body.text = sb.ToString();
            if (_settingsRows != null && _mode == Mode.Settings)
                RefreshWristSettings(withdrawal, givenUp, held, problem);
            else
            {
                _steps?.Hide();
                _panel.Body.gameObject.SetActive(true);
            }
        }

        /// What Settings says of the Companion Account's Scan server when it is not the one in use: a change waiting for the
        /// scan to end, the look-up under way, or why the account gives none (the typed or built-in address is used meanwhile),
        /// and that Scan asks again when the Portal gave no answer.
        private string AccountServerLine()
        {
            if (_serverChangeWaits) return "The Scan server to use has changed: this scan keeps its own, and the next goes to the new one.";
            if (_findingServer) return "Finding your Scan server through your Companion Account…";
            if (ClientFromAccount || _accountServerProblem == null) return null;
            return LookupWaits && _lookupGotNoAnswer ? _accountServerProblem + " " + LookupAgainLine : _accountServerProblem;
        }

        /// What Settings adds to a look-up the Portal gave no answer to: nothing needs doing for it.
        internal const string LookupAgainLine = "Scan asks the CI Portal again by itself.";

        /// <summary>
        /// What the Companion Account's Scan server in use said when asked who the sign-in is (ScanServerFinder.CheckOf),
        /// when that was not a plain yes, in the shells' words; null otherwise.
        /// </summary>
        private string AccountServerCheckLine()
        {
            if (!ClientFromAccount || _accountServer == null || _serverChangeWaits) return null;
            switch (_accountServer.Check)
            {
                case ScanServerCheck.Open: return "It has sign-in off.";
                case ScanServerCheck.Refused: return "It does not take this sign-in yet, and may need an update.";
                case ScanServerCheck.NotAllowed: return "It does not let this account in.";
                default: return null;
            }
        }

        /// <summary>
        /// The person's Memory, for Settings: "Memory: &lt;name&gt;." as the shells say it, or that the Portal lists none on the
        /// device this sign-in is for, or why the one listed cannot be reached from here. Nothing while signed out, or while
        /// the Portal has given no list. A device app's sign-in lists only the device it is addressed to (the Portal's
        /// ListMyApps), so the line names that device rather than saying the account has none: the person may keep a
        /// Memory on another.
        /// </summary>
        private string MemoryLine()
        {
            if (_memory == null || !SignedInToPortal) return null;
            if (_memory.Found) return "Memory: " + _memory.Name + ".";
            if (!_memory.Answered) return null;
            if (_memory.Problem != null) return _memory.Problem;
            return _signInDevice != null ? "No Memory on " + _signInDevice + "." : "No Memory on the device this sign-in is for.";
        }

        /// Tests only: Settings' line for the person's Memory (null when it has none).
        internal string MemoryLineForTests => MemoryLine();

        /// Tests only: what the account's Scan server in use said when asked who the sign-in is.
        internal string AccountServerCheckForTests => _accountServer != null ? _accountServer.Check.ToString() : null;

        private static string Origin(TaggedObject item)
        {
            switch (item.Origin)
            {
                case ObjectOrigin.Scene:
                    return "From Space Setup" + (item.Box.HasValue ? ", measured " + FactsText.Dimensions(ObjectFacts.FromBox(item.Box.Value.Size)) : "");
                case ObjectOrigin.User:
                    return "Placed by you";
                default:
                    return "Found by the vision model (" + item.Confidence.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")";
            }
        }

        private static void SetLabel(Button button, string text)
        {
            IconButton icon = button != null ? button.GetComponent<IconButton>() : null;
            if (icon != null)
            {
                icon.SetLabel(text);
                return;
            }
            Text label = button != null ? button.GetComponentInChildren<Text>() : null;
            if (label != null) label.text = text;
        }

        // ── Scene templates ──────────────────────────────────────────────────────────────────────────────────────────

        /// How a plane the XR runtime found is drawn.
        internal enum PlaneLook
        {
            /// Not drawn: the plane keeps its mesh and collider, so detection rays meet it, and has no renderer.
            Hidden,
            /// A faint fill (a phone's screen, a passthrough headset's view of the room).
            Fill,
            /// Small dots in a loose grid (see-through glasses, where a fill would cover the room).
            Dots,
        }

        /// The look of the planes: none when they are off, small dots on see-through glasses, a faint fill elsewhere.
        internal static PlaneLook PlaneLookFor(bool showPlanes, DisplayKind display)
        {
            if (!showPlanes) return PlaneLook.Hidden;
            return display == DisplayKind.OpticalSeeThrough ? PlaneLook.Dots : PlaneLook.Fill;
        }

        /// A plane prefab: the plane's mesh (for a collider, so detection rays can meet it) and, where wanted, a faint fill or
        /// dots. AR Foundation gives each plane the prefab's own active state, so the prefab stays active and is kept under an
        /// inactive holder instead, where its components do not run.
        ///
        /// A plane that is not drawn has no MeshRenderer at all. AR Foundation's ARPlaneMeshVisualizer switches a plane's
        /// MeshRenderer on while the plane is tracked, whatever the prefab said, and a renderer with no material draws in
        /// Unity's error pink: on the Aura every wall, floor and table top was drawn pink that way. So a renderer is added only
        /// with its material, and a look whose material is not there (its shader is missing or unsupported) is not drawn.
        internal static GameObject PlanePrefab(PlaneLook look)
        {
            GameObject holder = TemplateHolder();
            var prefab = new GameObject("Scan Plane");
            prefab.transform.SetParent(holder.transform, false);
            prefab.AddComponent<ARPlane>();
            prefab.AddComponent<MeshFilter>();
            prefab.AddComponent<MeshCollider>();
            prefab.AddComponent<ARPlaneMeshVisualizer>();
            Material material = look == PlaneLook.Dots ? SurfaceDots.CreateMaterial()
                              : look == PlaneLook.Fill ? FaintFill("Scan Plane", 0.18f)
                              : null;
            if (material != null) AddSurfaceRenderer(prefab, material);
            return prefab;
        }

        /// A faint mint fill, drawn by the sprite shader; null where that shader is not there.
        private static Material FaintFill(string name, float alpha)
        {
            Shader shader = Shader.Find("Sprites/Default");
            return shader != null ? new Material(shader) { name = name, color = new Color(0.56f, 0.94f, 0.83f, alpha) } : null;
        }

        /// A renderer for a plane or a mesh part, with its material and none of the lighting work a flat unlit surface skips.
        private static void AddSurfaceRenderer(GameObject surface, Material material)
        {
            var renderer = surface.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        /// The room mesh's manager, a child of the XR Origin as AR Foundation requires, built inactive so it starts
        /// configured. Its prefab has a collider (rays meet the room mesh) and, where wanted, a faint surface. With
        /// <paramref name="running"/> false it starts disabled: nothing is meshed until it is enabled.
        private static ARMeshManager AddMeshManager(GameObject origin, bool visible, bool running = true)
        {
            var go = new GameObject("Room Mesh");
            go.SetActive(false);
            go.transform.SetParent(origin.transform, false);
            // The manager's scale is its bounding volume, in metres around the origin (AR Foundation's own default is 10).
            go.transform.localScale = Vector3.one * 10f;
            var manager = go.AddComponent<ARMeshManager>();
            manager.normals = false;
            manager.meshPrefab = MeshPrefab(visible);
            manager.enabled = running;
            go.SetActive(true);
            return manager;
        }

        /// An iPhone's or iPad's room mesh is built only while a scan records: ARKit's scene reconstruction, and the meshes
        /// it hands over with their colliders, cost the phone CPU, memory and heat, and the scan uses only what it records.
        /// The meshes built stay when it stops, for the scan's model and the tags placed on them. A Quest 3's mesh is
        /// Space Setup's, read once, and its manager runs all the time.
        private void RoomMeshFollowsTheScan()
        {
            if (!_meshWhileRecording || _meshes == null || _capture == null) return;
            bool recording = Phase == ScanCapture.Phase.Recording;
            if (recording == _meshing) return;
            _meshing = recording;
            _meshes.enabled = recording;
            Debug.Log(recording ? "[scan] building the room mesh: a scan records" : "[scan] no longer building the room mesh: the scan stopped");
        }

        internal static MeshFilter MeshPrefab(bool visible)
        {
            GameObject holder = TemplateHolder();
            var prefab = new GameObject("Room Mesh Part");
            prefab.transform.SetParent(holder.transform, false);
            var filter = prefab.AddComponent<MeshFilter>();
            prefab.AddComponent<MeshCollider>();
            prefab.AddComponent<SceneMeshSurface>();
            // A renderer only with its material: with none it would draw in Unity's error pink.
            Material material = visible ? FaintFill("Room Mesh", 0.08f) : null;
            if (material != null) AddSurfaceRenderer(prefab, material);
            return filter;
        }

        private static GameObject _templates;

        private static GameObject TemplateHolder()
        {
            if (_templates != null) return _templates;
            _templates = new GameObject("Scan Templates");
            _templates.SetActive(false);
            // DontDestroyOnLoad is for a running app; a test in the Editor builds the templates without playing.
            if (Application.isPlaying) DontDestroyOnLoad(_templates);
            return _templates;
        }

        /// Drops the templates and the materials their renderers use (made for them, and the dots material is not unloaded on
        /// its own), for a test that built some.
        internal static void DropTemplates()
        {
            if (_templates != null)
            {
                var materials = new HashSet<Material>();
                foreach (Renderer renderer in _templates.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer.sharedMaterial != null) materials.Add(renderer.sharedMaterial);
                }
                DestroyImmediate(_templates);
                foreach (Material material in materials) DestroyImmediate(material);
            }
            _templates = null;
        }
    }
}
