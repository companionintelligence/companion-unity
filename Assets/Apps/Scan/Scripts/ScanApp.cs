using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Companion.Capture;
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
    /// scanning, consent, the server's address, Space Setup, and a person's tags (select a pin to rename it from the quick
    /// list or the system keyboard, confirm or delete it; "Add tag here" places one where a controller ray points). A
    /// scan's own tags change only while it records, since Stop uploads them; Space Setup objects at any time. On macOS it
    /// shows the session viewer instead: the desktop build has no camera to scan with.
    public sealed class ScanApp : MonoBehaviour
    {
        [Tooltip("The Scan server and detection addresses (Companion Core settings: PlayerPrefs, then env, then the build's address, then this asset).")]
        public ServiceEndpoints endpoints;
        [Tooltip("In the Editor, send generated frames: the Editor has no AR camera.")]
        public bool placeholderFramesInEditor = true;
        [Tooltip("Draw the planes the XR runtime finds (never on see-through glasses, where they would cover the room).")]
        public bool showPlanes = true;
        [Tooltip("Draw Space Setup's room mesh as a faint surface.")]
        public bool showRoomMesh;

        private const string ScanTokenKey = "Companion.Token.ScanServer";
        private const string ScanTokenEnv = "COMPANION_SCAN_SERVER_TOKEN";
        private const string DetectTokenKey = "Companion.Token.Detection";
        private const string DetectTokenEnv = "COMPANION_DETECTION_TOKEN";
        private const float RowHeight = 68f;

        // The rule for a person's tags (TagBook.Recording): the scan's own tags are uploaded at Stop and dropped at the next
        // Start, so they are added and changed only while it records; Space Setup objects stay from scan to scan.
        private const string TagRule = "Tags are added and changed while a scan records; Space Setup objects at any time.";
        private const string NotRecording = "not changed: a scan's tags are fixed at Stop, which uploads them. Start a scan to tag again.";

        private enum Mode { Main, Consent, Settings, Tag, Placing }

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
        private WorldPanel _panel;
        private readonly Dictionary<Mode, List<Button>> _buttons = new Dictionary<Mode, List<Button>>();
        private Button _start;
        private Button _stop;
        private Button _withdraw;
        private Button _detect;
        private Button _addTag;
        private Button _spaceSetup;
        private Button _deleteTag;
        private Mode _mode = Mode.Main;
        private string _tagKey;
        private bool _confirmDelete;
        private string _notice = "";
        private TouchScreenKeyboard _keyboard;
        private Action<string> _keyboardDone;
        private bool _sceneRequested;
        private bool _sceneGranted = true;
        private bool _sceneCaptureRequested;
        private float _nextRefresh;

        public ScanCapture Capture => _capture;
        public DetectionPinner Pinner => _pinner;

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

            _profile = CaptureProfile.ForDeviceId(_traits.Id);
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
            _capture.Configure(_profile, client, _rig.Camera != null ? _rig.Camera.transform : null, _rig.CameraManager);

            _scene = gameObject.AddComponent<SceneGraphRecorder>();
            _scene.Changed += RefreshSoon;
            _pinner = gameObject.AddComponent<DetectionPinner>();
            var detection = new DetectionClient(_endpoints.Resolve(CompanionService.Detection), Token(DetectTokenKey, DetectTokenEnv));
            _pinner.Configure(_capture, new InferClient(client), detection, null, null, _scene, _rig.Camera, UiTheme.For(_traits.Display));
            _pinner.detect = _profile.UploadsKeyframes || _capture.placeholderFrames;
            _pinner.ReportedPermissions = _profile.Permissions.Concat(_profile.ScenePermissions).ToArray();
            _pinner.PinSelected += OnPinSelected;
            _pinner.Changed += RefreshSoon;

            BuildPanel();
            _capture.Changed += Refresh;
            Refresh();

            // The room's scene model needs its permission before its managers start: Meta's providers check it once.
            if (_profile.ScenePermissions.Length > 0)
            {
                _sceneRequested = true;
                _notice = "asking for access to the room's layout (Space Setup)";
                Refresh();
                List<string> refused = null;
                yield return RuntimePermissions.Request(_profile.ScenePermissions, r => refused = r);
                _sceneGranted = refused == null || refused.Count == 0;
                _notice = _sceneGranted ? "" : "no access to the room's layout: walls, furniture and the room mesh stay empty " +
                                               "(allow spatial data for Companion Scan in the headset's settings, then come back)";
            }
            StartSceneManagers();
            _pinner.RoomSetupOffered = XrPlatform.Extras != null && XrPlatform.Extras.CanRequestSceneCapture;
            Refresh();
        }

        private ScanServerClient NewScanClient()
        {
            return new ScanServerClient(_endpoints.Resolve(CompanionService.ScanServer), Token(ScanTokenKey, ScanTokenEnv));
        }

        private static string Token(string prefsKey, string envKey)
        {
            return ConfigOverrides.Resolve(prefsKey, envKey, "", out _) ?? "";
        }

        /// Adds the scene managers to the XR Origin: planes and raycasts everywhere there is AR, and on Quest Space Setup's
        /// bounding boxes and room mesh. Then the recorder listens to them and the pinner casts its rays through them.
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
                    _planes.planePrefab = PlanePrefab(showPlanes && _traits.Display != DisplayKind.OpticalSeeThrough);
                }
                _raycasts = origin.GetComponent<ARRaycastManager>();
                if (_raycasts == null) _raycasts = origin.AddComponent<ARRaycastManager>();
                if (_traits.Device == CompanionDevice.Quest3)
                {
                    _boxes = origin.GetComponent<ARBoundingBoxManager>();
                    if (_boxes == null) _boxes = origin.AddComponent<ARBoundingBoxManager>();
                    _meshes = origin.GetComponentInChildren<ARMeshManager>(true);
                    if (_meshes == null) _meshes = AddMeshManager(origin, showRoomMesh);
                }
            }
            _scene.Attach(_planes, _boxes, _meshes);
            _pinner.SetProbe(new SceneProbe(_raycasts, _planes, originTransform, _traits.IsHeadset), _planes);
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

        private void BuildPanel()
        {
            _panel = WorldPanel.Create("Companion Scan", new Vector2(900f, 780f), _traits.Display, _rig.Camera);
            _panel.transform.SetParent(transform, false);
            _panel.distance = _traits.IsHeadset ? 1.2f : 0.8f;
            UiTheme theme = _panel.Theme;

            _start = Add(Mode.Main, "Start", "Start scan", theme, 0, 0, 4, OnStart);
            _stop = Add(Mode.Main, "Stop", "Stop", theme, 0, 1, 4, () => _capture.StopScan());
            _withdraw = Add(Mode.Main, "Withdraw", "Withdraw", theme, 0, 2, 4, OnWithdraw);
            _detect = Add(Mode.Main, "Detect", "Detect: on", theme, 0, 3, 4, () =>
            {
                _pinner.detect = !_pinner.detect;
                Refresh();
            });
            _addTag = Add(Mode.Main, "AddTag", "Add tag here", theme, 1, 0, 3, OnAddTag);
            _spaceSetup = Add(Mode.Main, "SpaceSetup", "Space Setup", theme, 1, 1, 3, OnSpaceSetup);
            Add(Mode.Main, "Settings", "Settings", theme, 1, 2, 3, () => Show(Mode.Settings));

            Add(Mode.Consent, "Allow", ScanConsent.Allow, theme, 0, 0, 2, () =>
            {
                ScanConsent.Grant(_capture.ServerAddress);
                Show(Mode.Main);
                BeginScan();
            });
            Add(Mode.Consent, "Decline", ScanConsent.Decline, theme, 0, 1, 2, () => Show(Mode.Main));

            Add(Mode.Settings, "EditServer", "Type the address", theme, 0, 0, 3, OnEditServer);
            Add(Mode.Settings, "ResetServer", "Use the build's", theme, 0, 1, 3, () => SetServer(null));
            Add(Mode.Settings, "Back", "Back", theme, 0, 2, 3, () => Show(Mode.Main));
            Add(Mode.Settings, "Backend", "Tagging: /infer", theme, 1, 0, 1, () =>
            {
                _pinner.backend = _pinner.backend == DetectionPinner.Backend.Infer ? DetectionPinner.Backend.Detect : DetectionPinner.Backend.Infer;
                Refresh();
            });

            Add(Mode.Tag, "Keyboard", "Keyboard", theme, 0, 0, 4, OnTagKeyboard);
            Add(Mode.Tag, "Confirm", "Confirm", theme, 0, 1, 4, () =>
            {
                _notice = _pinner.Confirm(_tagKey) ? "confirmed: later detections keep this label" : NotChanged(_tagKey);
                Show(Mode.Main);
            });
            _deleteTag = Add(Mode.Tag, "Delete", "Delete", theme, 0, 2, 4, OnDeleteTag);
            Add(Mode.Tag, "Done", "Done", theme, 0, 3, 4, () => Show(Mode.Main));
            IReadOnlyList<string> quick = SceneLabels.QuickLabels;
            for (int i = 0; i < quick.Count; i++)
            {
                string label = quick[i];
                Add(Mode.Tag, "Label " + label, label, theme, 3 - i / 4, i % 4, 4, () => OnQuickLabel(label));
            }

            Add(Mode.Placing, "Cancel", "Cancel", theme, 0, 0, 1, () => Show(Mode.Main));
            Show(Mode.Main);
        }

        private Button Add(Mode mode, string name, string text, UiTheme theme, int row, int slot, int slots, UnityEngine.Events.UnityAction onClick)
        {
            Button button = WorldUi.AddButton(_panel.Content, name, text, theme, 26);
            float width = 1f / slots;
            WorldUi.Stretch((RectTransform)button.transform, new Vector2(slot * width, 0), new Vector2((slot + 1) * width, 0),
                            new Vector2(4, row * RowHeight), new Vector2(-4, row * RowHeight + 60));
            button.onClick.AddListener(onClick);
            if (!_buttons.TryGetValue(mode, out List<Button> list)) _buttons[mode] = list = new List<Button>();
            list.Add(button);
            return button;
        }

        private void Show(Mode mode)
        {
            _mode = mode;
            if (mode != Mode.Tag) _confirmDelete = false;
            foreach (KeyValuePair<Mode, List<Button>> pair in _buttons)
            {
                foreach (Button button in pair.Value) button.gameObject.SetActive(pair.Key == mode);
            }
            int rows = mode == Mode.Main ? 2 : mode == Mode.Tag ? 4 : mode == Mode.Settings ? 2 : 1;
            WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, rows * RowHeight + 12), Vector2.zero);
            Refresh();
        }

        // ── Scanning and consent ─────────────────────────────────────────────────────────────────────────────────────

        private void OnStart()
        {
            if (!ScanConsent.IsGranted(_capture.ServerAddress))
            {
                Show(Mode.Consent);
                return;
            }
            BeginScan();
        }

        private void BeginScan()
        {
            if (ScanConsent.TryGetGrant(_capture.ServerAddress, out string agreedAt))
            {
                _pinner.SetConsent(ScanConsent.CopyVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), agreedAt, _capture.ServerAddress);
            }
            _notice = "";
            _capture.StartScan();
        }

        private void OnWithdraw()
        {
            ScanConsent.Withdraw(_capture.ServerAddress);
            _capture.WithdrawConsent();
        }

        // ── Space Setup ──────────────────────────────────────────────────────────────────────────────────────────────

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
            _notice = _sceneCaptureRequested ? "Space Setup is starting; the room's layout reloads when you come back" : "Space Setup could not be started";
            Refresh();
        }

        /// Back in the app: after Space Setup, or after the person allowed the room's layout in the headset's settings
        /// (refused at start), the scene managers start again.
        private void OnApplicationPause(bool paused)
        {
            if (paused || _profile == null) return;
            bool granted = _sceneRequested && !_sceneGranted && _profile.ScenePermissions.All(RuntimePermissions.IsGranted);
            if (!granted && !_sceneCaptureRequested) return;
            if (granted)
            {
                _sceneGranted = true;
                _notice = "";
            }
            _sceneCaptureRequested = false;
            RestartSceneManagers(granted);
            Refresh();
        }

        // ── A person's tags ──────────────────────────────────────────────────────────────────────────────────────────

        private void OnPinSelected(string key)
        {
            if (_mode == Mode.Consent || _mode == Mode.Placing) return;
            if (!_pinner.Book.TryGet(key, out TaggedObject item) || !item.IsListed) return;
            _tagKey = key;
            _confirmDelete = false;
            _notice = "";
            Show(Mode.Tag);
            _panel.PlaceInFront();
        }

        private bool Recording => _capture.CurrentPhase == ScanCapture.Phase.Recording;

        /// Why a change to a tag was not made: most often the scan stopped (the keyboard was open, or the app paused).
        private string NotChanged(string key)
        {
            return _pinner.Book.TryGet(key, out TaggedObject item) && !_pinner.Book.CanEdit(item) ? NotRecording : "the tag could not be changed";
        }

        private void OnQuickLabel(string label)
        {
            _notice = _pinner.Rename(_tagKey, label) ? "renamed to " + label : NotChanged(_tagKey);
            Refresh();
        }

        private void OnTagKeyboard()
        {
            string current = _pinner.Book.TryGet(_tagKey, out TaggedObject item) ? item.Label : "";
            OpenKeyboard(current, TouchScreenKeyboardType.Default, "A name for this object", text =>
            {
                _notice = _pinner.Rename(_tagKey, text) ? "renamed to " + text.Trim() : NotChanged(_tagKey);
                Refresh();
            });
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
            if (_pinner.Delete(_tagKey)) _notice = "deleted " + label + (Recording ? ": it stays out of this scan" : ": it stays out of your next scans");
            else _notice = NotChanged(_tagKey);
            Show(Mode.Main);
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
            _tagKey = key;
            _notice = "placed: choose what it is";
            Show(Mode.Tag);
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
        /// it with null, and points the capture and tagging at it. Only while no scan is running.
        private void SetServer(string url)
        {
            if (_capture.CurrentPhase != ScanCapture.Phase.Idle)
            {
                _notice = "stop the scan before changing the server";
                Refresh();
                return;
            }
            string key = ServiceEndpoints.PrefsKey(CompanionService.ScanServer);
            if (!string.IsNullOrWhiteSpace(url))
            {
                if (!BuildOverrides.IsUsableUrl(url, out string why))
                {
                    _notice = "not a server address: " + why;
                    Refresh();
                    return;
                }
                EndpointCheck check = CleartextPolicy.Evaluate(url.Trim(), CleartextPolicy.IsDevelopmentBuild, _endpoints.devCleartextHosts, ConfigOverrides.SourcePlayerPrefs);
                if (!check.IsUsable)
                {
                    _notice = check.ToString();
                    Refresh();
                    return;
                }
            }
            ConfigOverrides.SetOverride(key, url);
            ScanServerClient client = NewScanClient();
            _capture.SetClient(client);
            _pinner.SetInferClient(new InferClient(client));
            _notice = string.IsNullOrWhiteSpace(url) ? "using the build's address" : "the Scan server is set";
            Refresh();
        }

        // ── The system keyboard ──────────────────────────────────────────────────────────────────────────────────────

        private void OpenKeyboard(string text, TouchScreenKeyboardType type, string placeholder, Action<string> done)
        {
            if (!TouchScreenKeyboard.isSupported)
            {
                _notice = "this device has no system keyboard here; use the quick list (or a build's address)";
                Refresh();
                return;
            }
            _keyboardDone = done;
            _keyboard = TouchScreenKeyboard.Open(text ?? "", type, false, false, false, false, placeholder);
        }

        private void UpdateKeyboard()
        {
            if (_keyboard == null) return;
            switch (_keyboard.status)
            {
                case TouchScreenKeyboard.Status.Done:
                    string text = _keyboard.text;
                    Action<string> done = _keyboardDone;
                    _keyboard = null;
                    _keyboardDone = null;
                    if (!string.IsNullOrWhiteSpace(text)) done?.Invoke(text);
                    break;
                case TouchScreenKeyboard.Status.Canceled:
                case TouchScreenKeyboard.Status.LostFocus:
                    _keyboard = null;
                    _keyboardDone = null;
                    break;
            }
        }

        // ── Each frame ───────────────────────────────────────────────────────────────────────────────────────────────

        private void Update()
        {
            UpdateKeyboard();
            if (_mode == Mode.Placing) UpdatePlacing();
            if (_panel == null || Time.unscaledTime < _nextRefresh) return;
            Refresh();
        }

        /// The scene and the tagging change often (a runtime may report its planes every frame): the panel redraws at most
        /// ten times a second for them.
        private void RefreshSoon()
        {
            _nextRefresh = Mathf.Min(_nextRefresh, Time.unscaledTime + 0.1f);
        }

        private void Refresh()
        {
            if (_panel == null || _capture == null) return;
            _nextRefresh = Time.unscaledTime + 0.5f;
            switch (_mode)
            {
                case Mode.Consent:
                    RefreshConsent();
                    break;
                case Mode.Settings:
                    RefreshSettings();
                    break;
                case Mode.Tag:
                    RefreshTag();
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
                    _panel.Body.text = "Point a controller (or your hand) at the object and pull the trigger (pinch).\n" +
                                       "The tag goes where the ray meets the room; then choose what it is.";
                    break;
                default:
                    RefreshMain();
                    break;
            }
        }

        private void RefreshMain()
        {
            bool posesOnly = _profile != null && !_profile.UploadsKeyframes && !_capture.placeholderFrames;
            ScanCapture.Phase phase = _capture.CurrentPhase;
            _start.interactable = phase == ScanCapture.Phase.Idle;
            _stop.interactable = phase == ScanCapture.Phase.Recording;
            _withdraw.interactable = _capture.CanWithdraw;
            _detect.gameObject.SetActive(!posesOnly);
            SetLabel(_detect, "Detect: " + (_pinner.detect ? "on" : "off"));
            // A tag placed while no scan records would be dropped at the next Start, unseen by any upload.
            _addTag.interactable = _pinner.Probe != null && phase == ScanCapture.Phase.Recording;
            _spaceSetup.gameObject.SetActive(XrPlatform.Extras != null);
            _spaceSetup.interactable = XrPlatform.Extras != null && XrPlatform.Extras.CanRequestSceneCapture && phase == ScanCapture.Phase.Idle;

            var sb = new StringBuilder();
            _panel.Title.text = "Companion Scan";
            sb.AppendLine(_traits.DisplayName + ": " + phase);
            sb.AppendLine(posesOnly ? "Kept on the device (no camera frames here)" : "Server: " + _capture.ServerAddress);
            KeyframeGate gate = _capture.Gate;
            if (gate != null)
            {
                sb.Append(posesOnly ? "poses " : "sent ").Append(posesOnly ? gate.NextIndex : gate.Sent)
                  .Append("   failed ").Append(gate.Failed).Append("   next ").Append(gate.NextIndex)
                  .Append("   epoch ").Append(gate.Epoch).AppendLine();
            }
            if (_capture.SessionId != null) sb.AppendLine("Session: " + _capture.SessionId);
            if (!posesOnly) sb.AppendLine(_capture.FramesStatus + "; pose: " + KeyframeRecord.PoseSourceName(_capture.RecordedPoseSource));
            if (!posesOnly) sb.AppendLine("Tagging (" + (_pinner.backend == DetectionPinner.Backend.Infer ? "vision model" : "detection") + "): " + _pinner.Status);
            sb.AppendLine("Objects " + _pinner.Book.Listed().Count() + "   room: " + SceneLine());
            if (!posesOnly && phase != ScanCapture.Phase.Recording) sb.AppendLine(TagRule);
            if (_sceneRequested && !_sceneGranted) sb.AppendLine("Room layout: not allowed");
            if (!string.IsNullOrEmpty(_pinner.ExportStatus)) sb.AppendLine(_pinner.ExportStatus);
            if (!string.IsNullOrEmpty(_capture.Status)) sb.AppendLine(_capture.Status);
            if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(_notice);
            _panel.Body.text = sb.ToString();
        }

        private string SceneLine()
        {
            if (_scene == null) return "no scene";
            string line = _scene.PlaneCount + " planes, " + _scene.VolumeCount + " volumes, " + _scene.MeshCount + " meshes";
            if (_scene.MeshCount > 0) line += " (" + _scene.MeshVertexCount + " vertices)";
            if (_scene.PlaneCount == 0 && _scene.VolumeCount == 0 && XrPlatform.Extras != null) line += " (run Space Setup?)";
            return line;
        }

        private void RefreshConsent()
        {
            bool posesOnly = _profile != null && !_profile.UploadsKeyframes && !_capture.placeholderFrames;
            var sb = new StringBuilder();
            _panel.Title.text = posesOnly ? ScanConsent.PosesOnlyTitle : ScanConsent.Title;
            sb.AppendLine(posesOnly ? ScanConsent.PosesOnlyLine : ScanConsent.Line);
            if (!posesOnly)
            {
                foreach (string line in ScanConsent.Details) sb.AppendLine(line);
                sb.AppendLine("Server: " + _capture.ServerAddress);
            }
            _panel.Body.text = sb.ToString();
        }

        private void RefreshSettings()
        {
            var sb = new StringBuilder();
            _panel.Title.text = "Settings";
            EndpointCheck check = _endpoints.Resolve(CompanionService.ScanServer);
            string source = check.Source == ConfigOverrides.SourceAsset && _serverFromBuild ? "this build" : check.Source == ConfigOverrides.SourcePlayerPrefs ? "typed in this app" : check.Source;
            sb.AppendLine("Scan server: " + _capture.ServerAddress);
            sb.AppendLine("From: " + source);
            if (!check.IsUsable) sb.AppendLine(check.ToString());
            if (_buildProblem != null) sb.AppendLine(_buildProblem);
            sb.AppendLine("Tagging: " + _pinner.BackendAddress + (_pinner.BackendUsable ? "" : " (not usable)"));
            if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(_notice);
            SetLabel(_buttons[Mode.Settings].First(b => b.name == "Backend"),
                     "Tagging: " + (_pinner.backend == DetectionPinner.Backend.Infer ? "/infer (vision model)" : "/detect (Grounding DINO)"));
            _panel.Body.text = sb.ToString();
        }

        private void RefreshTag()
        {
            if (!_pinner.Book.TryGet(_tagKey, out TaggedObject item) || !item.IsListed)
            {
                Show(Mode.Main);
                return;
            }
            SetLabel(_deleteTag, _confirmDelete ? "Delete? Again" : "Delete");
            // Shown either way; changed only when the tag book takes the change now (TagBook.CanEdit).
            bool editable = _pinner.Book.CanEdit(item);
            foreach (Button button in _buttons[Mode.Tag]) button.interactable = editable || button.name == "Done";
            var sb = new StringBuilder();
            _panel.Title.text = item.Label;
            sb.AppendLine(Origin(item) + (item.ReviewedByUser ? "; checked by you" : ""));
            if (!string.IsNullOrEmpty(item.AiLabel) && item.AiLabel != item.Label) sb.AppendLine("The vision model said: " + item.AiLabel);
            string facts = FactsText.Summary(item.Facts.Facts);
            if (facts.Length > 0) sb.AppendLine(facts);
            if (!string.IsNullOrEmpty(item.Facts.Facts.Name)) sb.AppendLine("Name: " + item.Facts.Facts.Name);
            if (!string.IsNullOrEmpty(item.Description)) sb.AppendLine(item.Description);
            if (!editable)
            {
                sb.AppendLine("A scan's tags are fixed at Stop, which uploads them: start a scan to tag again.");
            }
            else
            {
                if (!Recording) sb.AppendLine("A Space Setup object: a change now goes into your next scan.");
                sb.AppendLine("Choose a label below, type one, confirm it, or delete the object.");
            }
            if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(_notice);
            _panel.Body.text = sb.ToString();
        }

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
            Text label = button != null ? button.GetComponentInChildren<Text>() : null;
            if (label != null) label.text = text;
        }

        // ── Scene templates ──────────────────────────────────────────────────────────────────────────────────────────

        /// A plane prefab: the plane's mesh (for a collider, so detection rays can meet it) and, where wanted, a faint fill.
        /// AR Foundation gives each plane the prefab's own active state, so the prefab stays active and is kept under an
        /// inactive holder instead, where its components do not run.
        private static GameObject PlanePrefab(bool visible)
        {
            GameObject holder = TemplateHolder();
            var prefab = new GameObject("Scan Plane");
            prefab.transform.SetParent(holder.transform, false);
            prefab.AddComponent<ARPlane>();
            prefab.AddComponent<MeshFilter>();
            prefab.AddComponent<MeshCollider>();
            prefab.AddComponent<ARPlaneMeshVisualizer>();
            var renderer = prefab.AddComponent<MeshRenderer>();
            Shader shader = visible ? Shader.Find("Sprites/Default") : null;
            if (shader != null)
            {
                renderer.sharedMaterial = new Material(shader) { name = "Scan Plane", color = new Color(0.56f, 0.94f, 0.83f, 0.18f) };
            }
            else
            {
                renderer.enabled = false;
            }
            return prefab;
        }

        /// The room mesh's manager, a child of the XR Origin as AR Foundation requires, built inactive so it starts
        /// configured. Its prefab has a collider (rays meet the room mesh) and, where wanted, a faint surface.
        private static ARMeshManager AddMeshManager(GameObject origin, bool visible)
        {
            var go = new GameObject("Room Mesh");
            go.SetActive(false);
            go.transform.SetParent(origin.transform, false);
            // The manager's scale is its bounding volume, in metres around the origin (AR Foundation's own default is 10).
            go.transform.localScale = Vector3.one * 10f;
            var manager = go.AddComponent<ARMeshManager>();
            manager.normals = false;
            manager.meshPrefab = MeshPrefab(visible);
            go.SetActive(true);
            return manager;
        }

        private static MeshFilter MeshPrefab(bool visible)
        {
            GameObject holder = TemplateHolder();
            var prefab = new GameObject("Room Mesh Part");
            prefab.transform.SetParent(holder.transform, false);
            var filter = prefab.AddComponent<MeshFilter>();
            prefab.AddComponent<MeshCollider>();
            prefab.AddComponent<SceneMeshSurface>();
            var renderer = prefab.AddComponent<MeshRenderer>();
            Shader shader = visible ? Shader.Find("Sprites/Default") : null;
            if (shader != null)
            {
                renderer.sharedMaterial = new Material(shader) { name = "Room Mesh", color = new Color(0.56f, 0.94f, 0.83f, 0.08f) };
            }
            else
            {
                renderer.enabled = false;
            }
            return filter;
        }

        private static GameObject _templates;

        private static GameObject TemplateHolder()
        {
            if (_templates != null) return _templates;
            _templates = new GameObject("Scan Templates");
            _templates.SetActive(false);
            DontDestroyOnLoad(_templates);
            return _templates;
        }
    }
}
