using System.Collections;
using System.Text;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;

namespace Companion.Apps.Scan
{
    /// The Companion Scan app: capture a room and send it to the Scan server. One component in the scene, beside the
    /// CompanionRig; at start it adds what the scan needs to the rig (plane and raycast managers), the capture
    /// (ScanCapture), detection and pins (DetectionPinner), and a world-space panel to drive them. On macOS it shows the
    /// session viewer instead: the desktop build has no camera to scan with.
    public sealed class ScanApp : MonoBehaviour
    {
        [Tooltip("The Scan server and detection addresses (Companion Core settings: PlayerPrefs, then env, then this asset).")]
        public ServiceEndpoints endpoints;
        [Tooltip("In the Editor, send generated frames: the Editor has no AR camera.")]
        public bool placeholderFramesInEditor = true;
        [Tooltip("Draw the planes the XR runtime finds (never on see-through glasses, where they would cover the room).")]
        public bool showPlanes = true;

        private const string ScanTokenKey = "Companion.Token.ScanServer";
        private const string ScanTokenEnv = "COMPANION_SCAN_SERVER_TOKEN";
        private const string DetectTokenKey = "Companion.Token.Detection";
        private const string DetectTokenEnv = "COMPANION_DETECTION_TOKEN";

        private CompanionRig _rig;
        private DeviceTraits _traits;
        private ScanCapture _capture;
        private DetectionPinner _pinner;
        private WorldPanel _panel;
        private Button _start;
        private Button _stop;
        private Button _withdraw;
        private Button _detect;
        private Button _allow;
        private Button _decline;
        private bool _askingConsent;
        private float _nextRefresh;

        public ScanCapture Capture => _capture;
        public DetectionPinner Pinner => _pinner;

        private IEnumerator Start()
        {
            _rig = CompanionRig.Instance != null ? CompanionRig.Instance : FindFirstObjectByType<CompanionRig>();
            if (_rig == null) _rig = new GameObject("Companion Rig").AddComponent<CompanionRig>();
            while (!_rig.IsBuilt) yield return null;
            _traits = _rig.Traits;
            if (endpoints == null)
            {
                Debug.LogWarning("[scan] no ServiceEndpoints asset on ScanApp: addresses come from PlayerPrefs or the environment only");
                endpoints = ServiceEndpoints.CreateEmpty();
            }

            CaptureProfile profile = CaptureProfile.ForDeviceId(_traits.Id);
            Debug.Log("[scan] " + BuildIdentity.Describe() + "; " + profile.Summary);
            if (_traits.Device == CompanionDevice.MacOS)
            {
                var viewer = gameObject.AddComponent<SessionViewer>();
                viewer.Show(new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), Token(ScanTokenKey, ScanTokenEnv)), _rig, _traits);
                yield break;
            }

            ARPlaneManager planes = null;
            ARRaycastManager raycasts = null;
            if (_traits.Stack != XrStack.None && _rig.Origin != null)
            {
                GameObject origin = _rig.Origin.gameObject;
                planes = origin.GetComponent<ARPlaneManager>();
                if (planes == null)
                {
                    planes = origin.AddComponent<ARPlaneManager>();
                    planes.planePrefab = PlanePrefab(showPlanes && _traits.Display != DisplayKind.OpticalSeeThrough);
                }
                raycasts = origin.GetComponent<ARRaycastManager>();
                if (raycasts == null) raycasts = origin.AddComponent<ARRaycastManager>();
            }

            _capture = gameObject.AddComponent<ScanCapture>();
            _capture.placeholderFrames = Application.isEditor && placeholderFramesInEditor;
            var client = new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), Token(ScanTokenKey, ScanTokenEnv));
            _capture.Configure(profile, client, _rig.Camera != null ? _rig.Camera.transform : null, _rig.CameraManager);

            _pinner = gameObject.AddComponent<DetectionPinner>();
            var detection = new DetectionClient(endpoints.Resolve(CompanionService.Detection), Token(DetectTokenKey, DetectTokenEnv));
            Transform originTransform = _rig.Origin != null ? _rig.Origin.transform : _rig.transform;
            _pinner.Configure(_capture, detection, new SceneProbe(raycasts, planes, originTransform, _traits.IsHeadset), planes,
                              _rig.Camera, UiTheme.For(_traits.Display));
            _pinner.detect = profile.UploadsKeyframes || _capture.placeholderFrames;

            BuildPanel(profile);
            _capture.Changed += Refresh;
            Refresh();
        }

        private static string Token(string prefsKey, string envKey)
        {
            return ConfigOverrides.Resolve(prefsKey, envKey, "", out _) ?? "";
        }

        private void BuildPanel(CaptureProfile profile)
        {
            _panel = WorldPanel.Create("Companion Scan", new Vector2(820f, 600f), _traits.Display, _rig.Camera);
            _panel.transform.SetParent(transform, false);
            _panel.distance = _traits.IsHeadset ? 1.2f : 0.8f;
            UiTheme theme = _panel.Theme;

            _start = Button("Start", "Start scan", theme, 0, 4);
            _stop = Button("Stop", "Stop", theme, 1, 4);
            _withdraw = Button("Withdraw", "Withdraw", theme, 2, 4);
            _detect = Button("Detect", "Detect: on", theme, 3, 4);
            _allow = Button("Allow", ScanConsent.Allow, theme, 0, 2);
            _decline = Button("Decline", ScanConsent.Decline, theme, 1, 2);
            WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, 76), Vector2.zero);

            _start.onClick.AddListener(OnStart);
            _stop.onClick.AddListener(() => _capture.StopScan());
            _withdraw.onClick.AddListener(OnWithdraw);
            _detect.onClick.AddListener(() =>
            {
                _pinner.detect = !_pinner.detect;
                Refresh();
            });
            _allow.onClick.AddListener(() =>
            {
                ScanConsent.Grant(_capture.ServerAddress);
                _askingConsent = false;
                _capture.StartScan();
                Refresh();
            });
            _decline.onClick.AddListener(() =>
            {
                _askingConsent = false;
                Refresh();
            });
        }

        private Button Button(string name, string text, UiTheme theme, int slot, int slots)
        {
            Button button = WorldUi.AddButton(_panel.Content, name, text, theme, 26);
            float width = 1f / slots;
            WorldUi.Stretch((RectTransform)button.transform, new Vector2(slot * width, 0), new Vector2((slot + 1) * width, 0),
                            new Vector2(4, 0), new Vector2(-4, 60));
            return button;
        }

        private void OnStart()
        {
            if (!ScanConsent.IsGranted(_capture.ServerAddress))
            {
                _askingConsent = true;
                Refresh();
                return;
            }
            _capture.StartScan();
        }

        private void OnWithdraw()
        {
            ScanConsent.Withdraw(_capture.ServerAddress);
            _capture.WithdrawConsent();
        }

        private void Update()
        {
            if (_panel == null || Time.unscaledTime < _nextRefresh) return;
            Refresh();
        }

        private void Refresh()
        {
            if (_panel == null || _capture == null) return;
            _nextRefresh = Time.unscaledTime + 0.5f;
            CaptureProfile profile = _capture.Profile;
            bool posesOnly = profile != null && !profile.UploadsKeyframes && !_capture.placeholderFrames;
            ScanCapture.Phase phase = _capture.CurrentPhase;

            _start.gameObject.SetActive(!_askingConsent);
            _stop.gameObject.SetActive(!_askingConsent);
            _withdraw.gameObject.SetActive(!_askingConsent);
            _detect.gameObject.SetActive(!_askingConsent && !posesOnly);
            _allow.gameObject.SetActive(_askingConsent);
            _decline.gameObject.SetActive(_askingConsent);
            _start.interactable = phase == ScanCapture.Phase.Idle;
            _stop.interactable = phase == ScanCapture.Phase.Recording;
            _withdraw.interactable = _capture.CanWithdraw;
            SetLabel(_detect, "Detect: " + (_pinner.detect ? "on" : "off"));

            var sb = new StringBuilder();
            if (_askingConsent)
            {
                _panel.Title.text = posesOnly ? ScanConsent.PosesOnlyTitle : ScanConsent.Title;
                sb.AppendLine(posesOnly ? ScanConsent.PosesOnlyLine : ScanConsent.Line);
                if (!posesOnly)
                {
                    foreach (string line in ScanConsent.Details) sb.AppendLine(line);
                    sb.AppendLine("Server: " + _capture.ServerAddress);
                }
                _panel.Body.text = sb.ToString();
                return;
            }

            _panel.Title.text = "Companion Scan";
            sb.AppendLine(_traits.DisplayName + ": " + phase);
            if (profile != null) sb.AppendLine(profile.Summary);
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
            if (!posesOnly) sb.AppendLine("Detection: " + _pinner.Status + " (pins " + _pinner.PinCount + ")");
            if (!string.IsNullOrEmpty(_capture.Status)) sb.AppendLine(_capture.Status);
            _panel.Body.text = sb.ToString();
        }

        private static void SetLabel(Button button, string text)
        {
            Text label = button.GetComponentInChildren<Text>();
            if (label != null) label.text = text;
        }

        /// A plane prefab: the plane's mesh (for a collider, so detection rays can meet it) and, where wanted, a faint fill.
        /// AR Foundation gives each plane the prefab's own active state, so the prefab stays active and is kept under an
        /// inactive holder instead, where its components do not run.
        private static GameObject PlanePrefab(bool visible)
        {
            var holder = new GameObject("Scan Templates");
            holder.SetActive(false);
            DontDestroyOnLoad(holder);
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
    }
}
