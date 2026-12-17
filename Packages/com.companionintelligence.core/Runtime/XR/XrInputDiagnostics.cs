using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;
using UnityEngine.XR.OpenXR;

namespace Companion.Core.XR
{
    /// <summary>
    /// Writes what a headset's input is doing to the device log, under the <c>[xr-input]</c> tag, so a log (or a test
    /// that reads it) shows where a press is lost between the hands and the panel:
    /// <list type="bullet">
    /// <item>at start, the OpenXR runtime and the Input System's background behaviour;</item>
    /// <item>every XR device the OpenXR plug-in adds or removes, with its layout and hand;</item>
    /// <item>focus changes (an unfocused session gets no hand or controller input);</item>
    /// <item>each ray's source, tracking and whether it hits UI, every few seconds while that changes;</item>
    /// <item>every UI click and which hand made it;</item>
    /// <item>warnings when the UI wiring is wrong: no XR UI module, more than one EventSystem, a ray the module does not know.</item>
    /// </list>
    /// Only development builds include the ray pose and target names used by Quest Operator.
    /// The rig adds it on headsets. It costs a string build every half second and allocates only when something changed.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XrInputDiagnostics : MonoBehaviour
    {
        public const string Tag = "[xr-input]";

        [Tooltip("Seconds between checks of the rays' state; a line is written only when it changed.")]
        public float checkInterval = 0.5f;
        [Tooltip("Seconds after start during which the state is also written every few seconds when nothing changed.")]
        public float verboseFor = 90f;

        private CompanionRig _rig;
        private XRUIInputModule _module;
        private float _nextCheck;
        private float _nextHeartbeat;
        private float _startTime;
        private string _lastState;
        private bool _wiringChecked;
        private readonly StringBuilder _text = new StringBuilder(512);

        /// <summary>The number of UI clicks logged since start (tests read it).</summary>
        public int Clicks { get; private set; }

        /// <summary>The last state line, without the tag (tests and agent tools read it).</summary>
        public string LastState => _lastState;

        private void OnEnable()
        {
            InputSystem.onDeviceChange += OnDeviceChange;
            Application.focusChanged += OnFocusChanged;
        }

        private void OnDisable()
        {
            InputSystem.onDeviceChange -= OnDeviceChange;
            Application.focusChanged -= OnFocusChanged;
            if (_module != null) _module.pointerClick -= OnPointerClick;
        }

        private void Start()
        {
            _rig = GetComponent<CompanionRig>() ?? CompanionRig.Instance;
            _startTime = Time.unscaledTime;
            var settings = InputSystem.settings;
            Debug.Log(Tag + " start: OpenXR runtime " + Safe(() => OpenXRRuntime.name) + " " + Safe(() => OpenXRRuntime.version) +
                      " (API " + Safe(() => OpenXRRuntime.apiVersion) + "); input background " + settings.backgroundBehavior +
                      ", update " + settings.updateMode + "; focused " + Application.isFocused);
            foreach (InputDevice device in InputSystem.devices)
                if (IsXrDevice(device)) Debug.Log(Tag + " device present: " + Describe(device));
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            if (now < _nextCheck) return;
            _nextCheck = now + checkInterval;
            HookModule();
            if (!_wiringChecked && now - _startTime > 3f)
            {
                _wiringChecked = true;
                CheckWiring();
                // By now the render pipeline has set the eye buffers' scale and MSAA for its first frames.
                Debug.Log(Tag + " render: " + RenderSummary());
            }

            string state = DescribeState();
            bool heartbeat = now - _startTime < verboseFor && now >= _nextHeartbeat;
            if (state == _lastState && !heartbeat) return;
            _lastState = state;
            _nextHeartbeat = now + 5f;
            Debug.Log(Tag + " " + state);
        }

        private void HookModule()
        {
            if (_module != null) return;
            _module = FindAnyObjectByType<XRUIInputModule>();
            if (_module != null) _module.pointerClick += OnPointerClick;
        }

        private void CheckWiring()
        {
            var systems = FindObjectsByType<EventSystem>(FindObjectsInactive.Include);
            if (systems.Length != 1)
                Debug.LogWarning(Tag + " wiring: " + systems.Length + " EventSystems (" + string.Join(", ", systems.Select(s => s.name)) +
                                 "); only the current one processes input");
            if (_module == null)
            {
                Debug.LogWarning(Tag + " wiring: no XR UI input module, so rays cannot press UI");
                return;
            }
            if (EventSystem.current == null || EventSystem.current.currentInputModule != _module)
                Debug.LogWarning(Tag + " wiring: the current input module is " +
                                 (EventSystem.current != null && EventSystem.current.currentInputModule != null ? EventSystem.current.currentInputModule.GetType().Name : "none") +
                                 ", not the XR UI input module");
            foreach (XRRayInteractor ray in Rays())
            {
                if (!_module.GetTrackedDeviceModel(ray, out _))
                    Debug.LogWarning(Tag + " wiring: " + ray.name + " is not registered with the XR UI input module");
            }
            int pokes = 0;
            if (_rig != null)
            {
                foreach (XRPokeInteractor poke in new[] { _rig.LeftPoke, _rig.RightPoke })
                {
                    if (poke == null) continue;
                    pokes++;
                    // A poke is off while its hand is untracked or holds the panel; only one that is on must be registered.
                    if (poke.isActiveAndEnabled && !_module.GetTrackedDeviceModel(poke, out _))
                        Debug.LogWarning(Tag + " wiring: " + poke.name + " is not registered with the XR UI input module");
                }
            }
            Debug.Log(Tag + " wiring checked: " + systems.Length + " EventSystem, module " + _module.GetType().Name + ", " + Rays().Count() + " rays, " +
                      pokes + " pokes" + (_rig != null && _rig.Outline != null ? ", hand outline " + (_rig.Outline.OutlineShaderSupported ? "shader" : "fallback") : ""));
        }

        private IEnumerable<XRRayInteractor> Rays()
        {
            if (_rig == null) yield break;
            if (_rig.LeftRay != null) yield return _rig.LeftRay;
            if (_rig.RightRay != null) yield return _rig.RightRay;
        }

        /// <summary>
        /// The eye buffers as the XR display has them now: size per eye, the render scale (the URP asset's, which URP gives
        /// the display every frame), MSAA and the refresh rate. The build sets the scale and MSAA (Companion.Build).
        /// </summary>
        public static string RenderSummary()
        {
            var text = new StringBuilder();
            text.Append("eye texture ").Append(UnityEngine.XR.XRSettings.eyeTextureWidth).Append('x').Append(UnityEngine.XR.XRSettings.eyeTextureHeight)
                .Append(", scale ").Append(UnityEngine.XR.XRSettings.eyeTextureResolutionScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
                .Append(", MSAA ").Append(Mathf.Max(1, QualitySettings.antiAliasing)).Append('x');
            var displays = new List<UnityEngine.XR.XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (UnityEngine.XR.XRDisplaySubsystem display in displays)
            {
                if (!display.running) continue;
                try
                {
                    text.Append(", display scale ").Append(display.scaleOfAllRenderTargets.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    if (display.GetRenderPassCount() > 0)
                    {
                        display.GetRenderPass(0, out UnityEngine.XR.XRDisplaySubsystem.XRRenderPass pass);
                        text.Append(", render target ").Append(pass.renderTargetDesc.width).Append('x').Append(pass.renderTargetDesc.height)
                            .Append(" x").Append(pass.renderTargetDesc.msaaSamples);
                    }
                }
                catch (System.Exception e)
                {
                    text.Append(" (display details unavailable: ").Append(e.GetType().Name).Append(')');
                }
                if (display.TryGetDisplayRefreshRate(out float rate) && rate > 0f) text.Append(", ").Append(Mathf.RoundToInt(rate)).Append(" Hz");
                break;
            }
            return text.ToString();
        }

        /// <summary>One line: focus, then per hand the device driving it, tracking, aim, what the ray is over, select.</summary>
        public string DescribeState()
        {
            _text.Clear();
            _text.Append("state: focused=").Append(Application.isFocused ? "yes" : "no");
            if (HandPanelAnchor.Active != null) _text.Append(' ').Append(HandPanelAnchor.Active.Describe());
            if (_rig != null && _rig.Haptics != null) _text.Append(" haptics=").Append(_rig.Haptics.Sent);
            foreach (XRRayInteractor ray in Rays())
            {
                _text.Append(" | ").Append(ray.name).Append(": ");
                var pose = ray.GetComponent<TrackedPoseDriver>();
                var selector = ray.GetComponent<HandDeviceSelector>();
                InputControl position = pose != null ? ActiveControl(pose.positionInput.action) : null;
                InputControl rotation = pose != null ? ActiveControl(pose.rotationInput.action) : null;
                _text.Append(selector != null && selector.Current != null ? selector.Current.layout : "no tracked device");
                _text.Append(" (pose from ").Append(position != null ? position.device.layout : "-")
                     .Append('/').Append(rotation != null ? rotation.device.layout : "-")
                     .Append(", ").Append(pose != null ? pose.positionInput.action.controls.Count : 0).Append(" bound)");
                int tracking = pose != null ? ReadInt(pose.trackingStateInput.action) : 0;
                _text.Append(" tracking=").Append(tracking);
                if (Debug.isDebugBuild)
                {
                    Vector3 p = ray.transform.position, f = ray.transform.forward;
                    _text.Append(" at ").Append(p.x.ToString("F2")).Append(',').Append(p.y.ToString("F2")).Append(',').Append(p.z.ToString("F2"));
                    _text.Append(" aim ").Append(f.x.ToString("F2")).Append(',').Append(f.y.ToString("F2")).Append(',').Append(f.z.ToString("F2"));
                }
                var hovered = ray.TryGetCurrentUIRaycastResult(out RaycastResult hit) ? hit.gameObject : null;
                _text.Append(" over ").Append(UiTarget(hovered, path: false, development: Debug.isDebugBuild));
                InputAction select = ray.selectInput.inputActionPerformed;
                _text.Append(" select=").Append(select != null && select.IsPressed() ? "down" : "up");
                bool left = ray == _rig.LeftRay;
                PokePoint point = _rig.PokePointOf(left);
                if (point != null)
                {
                    _text.Append("; ").Append(Debug.isDebugBuild ? point.Describe() : "poke " + point.Current);
                    XRPokeInteractor poke = point.Interactor;
                    if (poke != null && poke.isActiveAndEnabled && TrackedDeviceGraphicRaycaster.IsPokeInteractingWithUI(poke))
                        _text.Append(TrackedDeviceGraphicRaycaster.IsPokeSelectingWithUI(poke) ? " pressing" : " touching UI");
                }
                if (_rig.Outline != null) _text.Append(_rig.Outline.IsShown(left) ? " outline=on" : _rig.Outline.IsTipShown(left) ? " tip=on" : " outline=off");
            }
            return _text.ToString();
        }

        private void OnPointerClick(GameObject target, PointerEventData data)
        {
            Clicks++;
            string who = data is TrackedDeviceEventData tracked && tracked.interactor is Component c ? c.name : data.pointerId.ToString();
            // The module can report the click after the pressed object was cleared; fall back to what the pointer pressed.
            GameObject pressed = target != null ? target : data.pointerClick != null ? data.pointerClick : data.lastPress != null ? data.lastPress : data.rawPointerPress;
            Debug.Log(Tag + " click " + UiTarget(pressed, path: true, development: Debug.isDebugBuild) + " by " + who);
        }

        private void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (!IsXrDevice(device)) return;
            Debug.Log(Tag + " device " + change.ToString().ToLowerInvariant() + ": " + Describe(device));
        }

        private void OnFocusChanged(bool focused)
        {
            Debug.Log(Tag + " focus " + (focused ? "gained" : "lost") + " (an unfocused XR session gets no hand or controller input)");
        }

        private static bool IsXrDevice(InputDevice device) => device is TrackedDevice || device is XRController || device is XRHMD;

        private static string Describe(InputDevice device) =>
            device.layout + " [" + string.Join(",", device.usages.Select(u => u.ToString())) + "] " + device.path;

        /// <summary>The control the action reads now: the one actuated, else its first bound control.</summary>
        private static InputControl ActiveControl(InputAction action)
        {
            if (action == null) return null;
            return action.activeControl ?? (action.controls.Count > 0 ? action.controls[0] : null);
        }

        private static int ReadInt(InputAction action)
        {
            if (action == null || action.controls.Count == 0) return 0;
            try { return action.ReadValue<int>(); }
            catch (System.InvalidOperationException) { return 0; }
        }

        // GameObject names can contain a keyboard key or the title of a private place.
        internal static string UiTarget(GameObject go, bool path, bool development)
        {
            if (go == null) return path ? "?" : "-";
            if (!development) return "UI";
            if (!path) return go.name;
            var names = new List<string>();
            for (Transform t = go.transform; t != null && names.Count < 6; t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }

        private static string Safe(System.Func<string> read)
        {
            try { return read() ?? "?"; }
            catch (System.Exception) { return "?"; }
        }
    }
}
