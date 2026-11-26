using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Companion.Capture;
using Companion.Core.UI;
using Companion.Perception.Detection;
using Companion.Perception.Extras;
using Companion.Perception.Scene;
using Companion.Perception.Tracking;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace Companion.Perception
{
    /// Finds things in the keyframes a ScanCapture takes and pins them in the room. A keyframe goes to the detection
    /// service (one at a time, at most one per MinSecondsBetween); each box becomes a ray from the camera through its
    /// centre, the SceneProbe finds where the ray meets the room, and the TrackTable fuses the hits across keyframes, so a
    /// second sweep of the room moves a pin rather than adding one. When the session ends, the frames, the tracks and the
    /// runtime's planes are written as a scan extras v2 document (`extras.json`) beside the session's other files on the
    /// device; the Scan server has no route for it yet.
    public sealed class DetectionPinner : MonoBehaviour
    {
        [Tooltip("What to look for: phrases separated by full stops or commas (the service's own rule).")]
        [TextArea] public string prompt = DetectService.DefaultPrompt;
        [Range(0f, 1f)] public float threshold = (float)DetectService.DefaultThreshold;
        [Range(1, 200)] public int maxDetections = 20;
        [Tooltip("Seconds between two detection requests.")]
        public float minSecondsBetween = 2f;
        [Tooltip("Send keyframes to the detection service.")]
        public bool detect = true;

        private ScanCapture _capture;
        private DetectionClient _client;
        private SceneProbe _probe;
        private ARPlaneManager _planes;
        private Camera _viewer;
        private UiTheme _theme;
        private TrackTable _table = new TrackTable();
        private readonly Dictionary<int, PinView> _pins = new Dictionary<int, PinView>();
        private readonly List<ScanFrame> _frames = new List<ScanFrame>();
        private Transform _pinRoot;
        private string _sessionId;
        private string _sessionStartedUtc;
        private bool _inFlight;
        private float _nextAllowed;
        private ScanCapture.Phase _lastPhase = ScanCapture.Phase.Idle;

        public int Requests { get; private set; }
        public int Boxes { get; private set; }
        public int Placed { get; private set; }
        public int PinCount => _pins.Count;
        public string Status { get; private set; } = "";
        public string DetectionAddress => _client != null ? _client.Address : "no detection service";
        /// The last extras document written, for the status panel.
        public string LastExtrasPath { get; private set; }

        public void Configure(ScanCapture capture, DetectionClient client, SceneProbe probe, ARPlaneManager planes, Camera viewer,
                              UiTheme theme)
        {
            if (_capture != null)
            {
                _capture.KeyframeCaptured -= OnKeyframe;
                _capture.Changed -= OnCaptureChanged;
            }
            _capture = capture;
            _client = client;
            _probe = probe;
            _planes = planes;
            _viewer = viewer;
            _theme = theme;
            if (_capture != null)
            {
                _capture.KeyframeCaptured += OnKeyframe;
                _capture.Changed += OnCaptureChanged;
            }
            if (_pinRoot == null) _pinRoot = new GameObject("Pins").transform;
            Status = client == null ? "no detection service" : client.IsUsable ? "ready: " + client.Address : "detection off: " + client.Problem;
        }

        private void OnDestroy()
        {
            if (_capture == null) return;
            _capture.KeyframeCaptured -= OnKeyframe;
            _capture.Changed -= OnCaptureChanged;
        }

        private void OnKeyframe(CapturedFrame frame, int index, string sessionId)
        {
            if (sessionId != _sessionId) BeginSession(sessionId);
            _frames.Add(SceneDocument.Frame(sessionId, index, Iso(DateTimeOffset.FromUnixTimeMilliseconds(frame.CapturedAtMs)),
                                            frame.CameraPose, frame.Pinhole));
            if (!detect || _client == null || !_client.IsUsable || _inFlight || Time.realtimeSinceStartup < _nextAllowed) return;
            _inFlight = true;
            _nextAllowed = Time.realtimeSinceStartup + Mathf.Max(0.2f, minSecondsBetween);
            StartCoroutine(Run(frame, index, sessionId));
        }

        private IEnumerator Run(CapturedFrame frame, int index, string sessionId)
        {
            DetectReply reply = null;
            string error = null;
            bool retryable = false;
            Requests++;
            yield return _client.Detect(frame.Jpeg, prompt, threshold, maxDetections, (r, e, again) =>
            {
                reply = r;
                error = e;
                retryable = again;
            });
            _inFlight = false;
            if (sessionId != _sessionId) yield break; // the session ended or changed meanwhile
            if (reply == null)
            {
                Status = "detection: " + error;
                if (!retryable) _nextAllowed = Time.realtimeSinceStartup + 30f; // a bad request repeats: back off
                yield break;
            }

            Boxes += reply.Detections.Count;
            PinholeIntrinsics pinhole = frame.RayPinhole();
            var hits = new List<Detection3D>(reply.Detections.Count);
            foreach (Detection2D box in reply.Detections)
            {
                if (!DetectionRay.TryDetectionRay(box, reply.FrameWidth, reply.FrameHeight, pinhole, frame.CameraPose, out Ray3 ray)) continue;
                if (_probe == null || !_probe.TryHit(ray, out Vec3 point, out Vec3 normal)) continue;
                hits.Add(DetectionRay.ToDetection3D(box, reply.FrameWidth, reply.FrameHeight, point, normal, SceneDocument.FrameId(index)));
            }
            Placed += hits.Count;
            Apply(_table.Update(Time.realtimeSinceStartupAsDouble, hits));
            Status = reply.Detections.Count + " found, " + hits.Count + " placed in kf " + index +
                     (double.IsNaN(reply.InferenceMs) ? "" : " (" + reply.InferenceMs.ToString("0", CultureInfo.InvariantCulture) + " ms)");
        }

        private void Update()
        {
            if (_sessionId != null) Apply(_table.Tick(Time.realtimeSinceStartupAsDouble));
        }

        private void Apply(IReadOnlyList<TrackEvent> events)
        {
            foreach (TrackEvent e in events)
            {
                switch (e.Kind)
                {
                    case TrackEventKind.Found:
                    case TrackEventKind.Updated:
                    case TrackEventKind.Revived:
                        if (!_table.TryGetTrack(e.TrackId, out Track track)) break;
                        if (!_pins.TryGetValue(e.TrackId, out PinView pin))
                        {
                            pin = PinView.Create(e.TrackId, _viewer, _theme, _pinRoot);
                            _pins[e.TrackId] = pin;
                        }
                        pin.Show(track.Text + " " + track.Confidence.ToString("0.00", CultureInfo.InvariantCulture),
                                 new Vector3((float)track.Position.X, (float)track.Position.Y, (float)track.Position.Z));
                        break;
                    case TrackEventKind.Lost:
                        if (_pins.TryGetValue(e.TrackId, out PinView lost)) lost.SetLost(true);
                        break;
                    case TrackEventKind.Retired:
                        if (_pins.TryGetValue(e.TrackId, out PinView retired))
                        {
                            Destroy(retired.gameObject);
                            _pins.Remove(e.TrackId);
                        }
                        break;
                }
            }
        }

        private void OnCaptureChanged()
        {
            ScanCapture.Phase phase = _capture.CurrentPhase;
            if (phase == ScanCapture.Phase.Recording && _lastPhase != ScanCapture.Phase.Recording)
            {
                BeginSession(_capture.SessionId);
            }
            else if (_lastPhase == ScanCapture.Phase.Finalizing && phase == ScanCapture.Phase.Idle)
            {
                WriteExtras();
            }
            else if (phase == ScanCapture.Phase.Withdrawing)
            {
                // No consent: forget what this session found, and write nothing.
                ClearPins();
                _frames.Clear();
                _sessionId = null;
            }
            _lastPhase = phase;
        }

        private void BeginSession(string sessionId)
        {
            ClearPins();
            _table = new TrackTable();
            _frames.Clear();
            _sessionId = sessionId;
            _sessionStartedUtc = Iso(DateTimeOffset.UtcNow);
            Requests = 0;
            Boxes = 0;
            Placed = 0;
        }

        private void ClearPins()
        {
            foreach (PinView pin in _pins.Values)
            {
                if (pin != null) Destroy(pin.gameObject);
            }
            _pins.Clear();
        }

        /// The session's frames, tracks and planes as scan extras v2, next to the session's files on the device.
        private void WriteExtras()
        {
            if (string.IsNullOrEmpty(_sessionId)) return;
            try
            {
                var planes = new List<ScanPlane>();
                if (_planes != null)
                {
                    foreach (ARPlane plane in _planes.trackables) planes.Add(ToScanPlane(plane));
                }
                var device = new ScanDevice
                {
                    Model = SystemInfo.deviceModel,
                    Os = SystemInfo.operatingSystem,
                    App = Application.productName,
                    AppVersion = Application.version,
                };
                ScanExtras extras = SceneDocument.Build(_sessionId, _sessionStartedUtc, Iso(DateTimeOffset.UtcNow), device, _frames, _table, planes);
                string folder = Path.Combine(Application.persistentDataPath, "scan-sessions", _sessionId);
                Directory.CreateDirectory(folder);
                LastExtrasPath = Path.Combine(folder, "extras.json");
                File.WriteAllText(LastExtrasPath, ExtrasWriter.ToJson(extras));
                Status = "scene written: " + extras.Objects.Count + " objects, " + extras.Planes.Count + " planes, " +
                         extras.Frames.Count + " frames, in " + LastExtrasPath;
                Debug.Log("[scan] " + Status);
            }
            catch (Exception e)
            {
                Status = "the scene could not be written: " + e.Message;
                Debug.LogWarning("[scan] " + Status);
            }
        }

        private static ScanPlane ToScanPlane(ARPlane plane)
        {
            Transform t = plane.transform;
            var pose = new PoseF(t.position.x, t.position.y, t.position.z, t.rotation.x, t.rotation.y, t.rotation.z, t.rotation.w);
            var boundary = new List<Vec3>();
            foreach (Vector2 p in plane.boundary)
            {
                Vector3 world = t.TransformPoint(new Vector3(p.x, 0f, p.y));
                boundary.Add(new Vec3(world.x, world.y, world.z));
            }
            return SceneDocument.Plane(plane.trackableId.ToString(), (uint)plane.classifications, pose, plane.size.x, plane.size.y, boundary);
        }

        private static string Iso(DateTimeOffset time)
        {
            return time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
        }
    }
}
