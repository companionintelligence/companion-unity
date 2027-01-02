using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Companion.Capture;
using Companion.Core.UI;
using Companion.Perception.Detection;
using Companion.Perception.Export;
using Companion.Perception.Extras;
using Companion.Perception.Facts;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;
using Companion.Perception.Tracking;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace Companion.Perception
{
    /// <summary>
    /// Finds things in the keyframes a ScanCapture takes and pins them in the room, and turns the walk into a scan the
    /// Spatial Editor can open. A keyframe goes to the Scan server's vision model (<c>POST /infer</c>, as the web
    /// scanner tags) or to the Grounding DINO service (<c>POST /detect</c>), one at a time and at most one per
    /// <see cref="minSecondsBetween"/> (on a phone or tablet, one whose depth map is measured: <see cref="DetectorDepthWait"/>);
    /// each box becomes a ray from the camera through its centre, the SceneProbe finds
    /// where the ray meets the room, and the TrackTable fuses the hits across keyframes. The <see cref="TagBook"/> holds
    /// every object: the tracks with the model's facts, the room's Space Setup volumes with their measured sizes, and
    /// the tags a person places; a person can rename, confirm or delete any of them through its pin, and, with
    /// <see cref="holdToMove"/>, hold a pin for a second and drag it to move the object (<see cref="PinDrag"/>); a headset's
    /// ray moves one the same way once the app arms it (<see cref="BeginRayMove"/>). When the
    /// session ends it is the scan's <see cref="IScanFinisher"/>: it builds the GLB and its sidecar (<see cref="ScanExport"/>),
    /// keeps them on the device and uploads them, and writes the session's extras v2 document beside the session's files.
    /// It is the capture's <see cref="IScanModels"/> too: a model the server has not taken is read back from the device
    /// when the capture sends it again. While a walk records, the scan so far is kept on the device now and then and as
    /// the app goes to the background, so a walk cut off before Stop is sent at the next launch.
    /// </summary>
    public sealed partial class DetectionPinner : MonoBehaviour, IScanFinisher, IScanModels, IPinMover
    {
        /// <summary>Where keyframes go to be tagged.</summary>
        public enum Backend
        {
            /// <summary>The Scan server's own vision model, <c>POST /infer</c>: labels and facts, as on the web scanner.</summary>
            Infer,

            /// <summary>The Grounding DINO service, <c>POST /detect</c>: labels from a fixed list of classes, no facts.</summary>
            Detect,
        }

        [Tooltip("Where keyframes go to be tagged: the Scan server's vision model (/infer) or the Grounding DINO service (/detect).")]
        public Backend backend = Backend.Infer;
        [Tooltip("What to look for with /detect: phrases separated by full stops or commas (the service's own rule).")]
        [TextArea] public string prompt = DetectService.DefaultPrompt;
        [Range(0f, 1f)] public float threshold = (float)DetectService.DefaultThreshold;
        [Range(1, 200)] public int maxDetections = 20;
        [Tooltip("Seconds between two detection requests.")]
        public float minSecondsBetween = 2f;
        [Tooltip("Send keyframes to be tagged.")]
        public bool detect = true;
        [Tooltip("Metres a detection's hit may lie outside a Space Setup volume of its kind and still be adopted onto it.")]
        public float adoptMarginMetres = 0.15f;
        [Tooltip("Keep a copy of each scan's GLB and sidecar in the session's folder on the device.")]
        public bool keepLocalCopy = true;
        [Tooltip("Hold a pin for a second, then drag it, to move its object: on a touchscreen or with the mouse (phones, tablets, the Editor). A headset's ray does not hold to move: the app arms a ray move instead (BeginRayMove).")]
        public bool holdToMove;

        /// <summary>What came of holding a pin to move it.</summary>
        public enum PinMove
        {
            /// <summary>Dropped on a surface: the object is there now (<see cref="TagBook.Move"/>).</summary>
            Moved,
            /// <summary>Dropped where the finger's or the hand's ray met no surface: it stays where it was.</summary>
            NoSurface,
            /// <summary>Lifted without dragging, or the move was cut off or cancelled: it stays where it was.</summary>
            Unmoved,
            /// <summary>No scan records: the scan's tags move only while it records, as they are added (<see cref="TagBook.CanMove"/>).</summary>
            NotRecording,
            /// <summary>A Space Setup object: the headset measured it, so it stays.</summary>
            Measured,
        }

        private ScanCapture _capture;
        private InferClient _infer;
        private DetectionClient _detection;
        private SceneProbe _probe;
        private ARPlaneManager _planes;
        private SceneGraphRecorder _scene;
        private Camera _viewer;
        private UiTheme _theme;
        private TrackTable _table = new TrackTable();
        // A person's changes to the scan's own tags are taken while it records (TagBook.Recording) and, after Stop, while the
        // scan can be sent again (TagBook.Resavable): OnCaptureChanged keeps both in step.
        // Each object gets a random UUID when the book first lists it, kept for its life: its node's name and objectId in the
        // scan's GLB and sidecar, which a rename, a delete or a resave leaves as it was (TaggedObject.ObjectId, TAM-4).
        private readonly TagBook _book = new TagBook(() => Guid.NewGuid().ToString("D")) { Recording = false };
        // How many of the book's edits the last scan the server took held: the edits after that are not in the uploaded scan yet.
        // _editsBuilt is how many the scan being built holds; it becomes _editsExported once the server has the scan.
        private int _editsExported;
        private int _editsBuilt;
        // The device copy of the last built scan (its GLB and sidecar), so a scan sent again leaves one copy there.
        private string[] _localCopy = new string[0];
        // The GLB of the last build once it is on the device: the model whose edits _editsBuilt counts.
        private string _builtFile;
        // When the last built scan was captured, which names its files: a copy built later gets a later name.
        private DateTimeOffset _builtAt;
        // The walk recording, as kept on the device (KeepWalk): when it began (every copy of it is named by that), when
        // the next copy is due, and what the last one held (the tag book's version, the room's, the camera path's length).
        private DateTimeOffset _startedAt;
        private float _nextKeep;
        private (int Book, int Room, int Path, int Marks) _keptState;
        /// <summary>Seconds into a walk until its first copy is kept, and between the copies after that.</summary>
        private const float FirstKeepSeconds = 10f;
        private const float KeepSeconds = 30f;
        private readonly Dictionary<string, PinView> _pins = new Dictionary<string, PinView>(StringComparer.Ordinal);
        private readonly HashSet<int> _lostTracks = new HashSet<int>();
        private readonly List<ScanFrame> _frames = new List<ScanFrame>();
        private Transform _pinRoot;
        private string _sessionId;
        private string _sessionStartedUtc;
        private string _extrasWrittenFor;
        /// <summary>The session whose scan Finish has built: a tagging reply for it that lands later is dropped, so the pins show what was uploaded.</summary>
        private string _finishedSession;
        private bool _inFlight;
        private float _nextAllowed;
        private readonly DetectorDepthWait _depthWait = new DetectorDepthWait();
        private int _shownVersion = -1;
        private int _captureIndex;
        private ScanCapture.Phase _lastPhase = ScanCapture.Phase.Idle;
        private ScanConsent _consent;
        // The pin a finger or a headset's ray moves: its key, the screen offset from the finger to the pin's point when the
        // hold began (so the point keeps its place under the finger, not the card's; none for a ray), and where the finger's
        // or the hand's ray last met the room.
        private string _movingKey;
        private Vector2 _grabOffset;
        private Vector3? _movingTo;

        public int Requests { get; private set; }
        public int Boxes { get; private set; }
        public int Placed { get; private set; }
        /// <summary>How many of <see cref="Placed"/> were placed by their picture's own depth map (<see cref="DepthPlacement"/>).</summary>
        public int DepthPlaced { get; private set; }
        private int _lastPlacedByDepth;
        public int PinCount => _pins.Count;
        public string Status { get; private set; } = "";
        /// <summary>What the last finished scan's upload did, for the status panel.</summary>
        public string ExportStatus { get; private set; } = "";

        /// <summary>Where the last scan's model is on its way to the server.</summary>
        public enum ExportStep
        {
            /// <summary>Nothing to send yet: no scan has stopped since the last start.</summary>
            None,
            /// <summary>Waiting for the vision model's last reply, so what it finds is in the scan.</summary>
            Waiting,
            /// <summary>Building the GLB and its sidecar.</summary>
            Building,
            /// <summary>Sending them to the server (<c>POST /upload-scan</c>).</summary>
            Uploading,
            /// <summary>The server stored it (<see cref="UploadedFile"/>).</summary>
            Uploaded,
            /// <summary>It could not be built or sent (<see cref="ExportStatus"/> says why).</summary>
            Failed,
        }

        /// <summary>The last scan's export step, for the status panel and its sounds.</summary>
        public ExportStep Export { get; private set; } = ExportStep.None;

        /// <summary>The name the server stored the last scan under, once uploaded; null otherwise.</summary>
        public string UploadedFile { get; private set; }

        /// <summary>True while a tagging request (the vision model, or detection) is out.</summary>
        public bool InFlight => _inFlight;

        /// <summary>
        /// True when a person changed tags after the scan the server holds was built, or the scan never reached the server,
        /// so the uploaded scan does not hold the change: <see cref="ScanCapture.ResaveScan"/> sends it again. False while
        /// a scan records, and before any scan stopped.
        /// </summary>
        public bool HasUnsavedEdits => HasUnsavedEditsAmong(EditCount);

        /// <summary>How many times a person changed the scan's tags.</summary>
        public int EditCount => _book.Edits.Count;

        /// <summary><see cref="HasUnsavedEdits"/> for the first <paramref name="edits"/> changes, whatever was changed since.</summary>
        public bool HasUnsavedEditsAmong(int edits) => _book.Resavable && (edits > _editsExported || Export == ExportStep.Failed);

        /// <summary>Tagging requests that failed in this session.</summary>
        public int Failures { get; private set; }
        /// <summary>The last extras document written, for the status panel.</summary>
        public string LastExtrasPath { get; private set; }

        /// <summary>Every object of the scan.</summary>
        public TagBook Book => _book;
        /// <summary>Where rays meet the room (for "Add tag here").</summary>
        public SceneProbe Probe => _probe;
        public SceneGraphRecorder Scene => _scene;

        /// <summary>Whether the runtime offered its room setup, and whether the person ran it (the sidecar's <c>roomSetup</c>).</summary>
        public bool RoomSetupOffered { get; set; }
        public bool RoomSetupStarted { get; set; }

        /// <summary>The permissions the device snapshot reports as granted or not.</summary>
        public IEnumerable<string> ReportedPermissions { get; set; }

        /// <summary>A pin's card was pressed: the object's key.</summary>
        public event Action<string> PinSelected;

        /// <summary>A pin was held long enough to move, or a ray move was armed: it follows the finger or the ray now (the object's key).</summary>
        public event Action<string> MoveStarted;

        /// <summary>A held pin was let go, a ray dropped or cancelled it, or it could not be moved: the object's key, and what came of it.</summary>
        public event Action<string, PinMove> MoveEnded;

        /// <summary>The key of the object whose pin a finger or a ray is moving; null when none is.</summary>
        public string MovingKey => _movingKey;

        /// <summary>
        /// The Place (the Scan server's project) the scans go to: the sidecar's and the scene's <c>projectId</c>, so the server
        /// files the scan in that Place's world (G20). The app sets it as a scan starts, and the scan keeps it, a resave
        /// after Stop included. Null or empty: no Place, as before, and the server files the scan with the Unassigned ones.
        /// </summary>
        public string ProjectId { get; set; }

        /// <summary>The tag book or the status changed.</summary>
        public event Action Changed;

        /// <summary>The address frames are tagged at, for the status panel.</summary>
        public string BackendAddress
        {
            get
            {
                if (backend == Backend.Infer) return _infer != null ? _infer.Address + InferService.InferPath : "no Scan server";
                return _detection != null ? _detection.Address + DetectService.DetectPath : "no detection service";
            }
        }

        /// <summary>True when frames can be tagged with the chosen backend.</summary>
        public bool BackendUsable => backend == Backend.Infer ? _infer != null && _infer.IsUsable : _detection != null && _detection.IsUsable;

        public void Configure(ScanCapture capture, InferClient infer, DetectionClient detection, SceneProbe probe, ARPlaneManager planes,
                              SceneGraphRecorder scene, Camera viewer, UiTheme theme)
        {
            if (_capture != null)
            {
                _capture.KeyframeCaptured -= OnKeyframe;
                _capture.Changed -= OnCaptureChanged;
                if (ReferenceEquals(_capture.Models, this)) _capture.Models = null;
            }
            if (_scene != null)
            {
                _scene.VolumeChanged -= OnVolume;
                _scene.VolumeRemoved -= OnVolumeRemoved;
            }
            _capture = capture;
            _infer = infer;
            _detection = detection;
            _probe = probe;
            _planes = planes;
            _scene = scene;
            _viewer = viewer;
            _theme = theme;
            if (_capture != null)
            {
                _capture.KeyframeCaptured += OnKeyframe;
                _capture.Changed += OnCaptureChanged;
                _capture.Finisher = this;
            }
            _book.Recording = _capture != null && _capture.CurrentPhase == ScanCapture.Phase.Recording;
            if (_scene != null)
            {
                _scene.VolumeChanged += OnVolume;
                _scene.VolumeRemoved += OnVolumeRemoved;
                foreach (SceneVolumeRecord volume in _scene.Graph.Volumes) OnVolume(volume);
            }
            if (_pinRoot == null) _pinRoot = new GameObject("Pins").transform;
            Status = BackendUsable ? "ready: " + BackendAddress : "tagging off: " + BackendProblem();
            // Last: the capture reads here the models an earlier run left, and sends them. The Scan app sets this already
            // before the capture's Configure, whose pass at launch then sends them.
            if (_capture != null) _capture.Models = this;
        }

        /// <summary>The probe and planes once the scene managers run (they start after the scene permission).</summary>
        public void SetProbe(SceneProbe probe, ARPlaneManager planes)
        {
            _probe = probe;
            _planes = planes;
        }

        /// <summary>The vision model's client after the Scan server's address changed.</summary>
        public void SetInferClient(InferClient infer)
        {
            _infer = infer;
            Status = BackendUsable ? "ready: " + BackendAddress : "tagging off: " + BackendProblem();
            Changed?.Invoke();
        }

        /// <summary>The detection service's client after its address changed.</summary>
        public void SetDetectionClient(DetectionClient detection)
        {
            _detection = detection;
            Status = BackendUsable ? "ready: " + BackendAddress : "tagging off: " + BackendProblem();
            Changed?.Invoke();
        }

        /// <summary>The person's consent, for the session's extras: the notice's version, when, and the server it named.</summary>
        public void SetConsent(string noticeVersion, string agreedAtUtc, string server)
        {
            _consent = new ScanConsent { NoticeVersion = noticeVersion, AgreedAtUtc = agreedAtUtc, Server = server };
        }

        private string BackendProblem()
        {
            if (backend == Backend.Infer) return _infer != null ? _infer.Problem : "no Scan server";
            return _detection != null ? _detection.Problem : "no detection service";
        }

        private void OnDestroy()
        {
            if (_capture != null)
            {
                _capture.KeyframeCaptured -= OnKeyframe;
                _capture.Changed -= OnCaptureChanged;
                if (ReferenceEquals(_capture.Finisher, this)) _capture.Finisher = null;
                if (ReferenceEquals(_capture.Models, this)) _capture.Models = null;
            }
            if (_scene != null)
            {
                _scene.VolumeChanged -= OnVolume;
                _scene.VolumeRemoved -= OnVolumeRemoved;
            }
        }

        // ── Tagging ──────────────────────────────────────────────────────────────────────────────────────────────────

        private void OnKeyframe(CapturedFrame frame, int index, string sessionId)
        {
            if (sessionId != _sessionId) BeginSession(sessionId);
            _frames.Add(SceneDocument.Frame(sessionId, index, Iso(DateTimeOffset.FromUnixTimeMilliseconds(frame.CapturedAtMs)),
                                            frame.CameraPose, frame.Pinhole));
            if (!detect || !BackendUsable || _inFlight || Time.realtimeSinceStartup < _nextAllowed) return;
            // On a phone or tablet the detector looks at a keyframe whose depth map is measured, so its tags are placed from
            // what the camera saw: ARCore's first maps after Start hold none (DetectorDepthWait). The scan does not wait.
            double measured = frame.Depth != null ? frame.Depth.MeasuredShare : 0;
            if (!_depthWait.ShouldLook(Time.realtimeSinceStartup, _capture != null && _capture.KeyframesCarryDepth, measured)) return;
            if (_depthWait.RanOut)
            {
                Debug.Log("[scan] no keyframe had measured depth for " + _depthWait.Waited.ToString("0.0", CultureInfo.InvariantCulture) +
                          " s, so the detector looks at kf " + index + " without it");
            }
            else if (_depthWait.PassedOver > 0)
            {
                Debug.Log("[scan] the detector passed over " + _depthWait.PassedOver + " keyframe" + (_depthWait.PassedOver == 1 ? "" : "s") +
                          " without measured depth and looks at kf " + index + ", " + _depthWait.Waited.ToString("0.0", CultureInfo.InvariantCulture) +
                          " s on, with " + (measured * 100).ToString("0", CultureInfo.InvariantCulture) + "% of its view measured");
            }
            else if (Requests == 0 && _capture != null && _capture.KeyframesCarryDepth)
            {
                Debug.Log("[scan] the detector's first look is kf " + index + ", with " +
                          (measured * 100).ToString("0", CultureInfo.InvariantCulture) + "% of its view measured");
            }
            _inFlight = true;
            _nextAllowed = Time.realtimeSinceStartup + Mathf.Max(0.2f, minSecondsBetween);
            StartCoroutine(backend == Backend.Infer ? RunInfer(frame, index, sessionId) : RunDetect(frame, index, sessionId));
            Changed?.Invoke();
        }

        /// <summary>One sighting: where its ray met the room, and what the detector said about it.</summary>
        private struct Sighting
        {
            public Vec3 Point;
            public Ray3 Ray;
            public string Placement;
            public float Distance;
            public Detection2D Box;
            public NormalizedBox? ImageBox;
            public ObjectFacts Facts;
            public string Description;
            public double Score;
        }

        /// <summary>
        /// Whether a tagging reply for <paramref name="sessionId"/> still counts: not when the session ended or changed
        /// meanwhile, nor once Finish has built its scan (Stop waited for the reply as long as the request may take).
        /// </summary>
        private bool TakesReplyFor(string sessionId)
        {
            return sessionId == _sessionId && sessionId != _finishedSession;
        }

        private IEnumerator RunInfer(CapturedFrame frame, int index, string sessionId)
        {
            InferReply reply = null;
            string error = null;
            bool retryable = false;
            Requests++;
            int captureIndex = ++_captureIndex;
            yield return _infer.Detect(frame.Jpeg, (r, e, again) =>
            {
                reply = r;
                error = e;
                retryable = again;
            });
            _inFlight = false;
            if (!TakesReplyFor(sessionId)) yield break;
            if (reply == null)
            {
                Failures++;
                Status = "vision model: " + error;
                // A model that is loading answers soon; a request the server refuses would fail the same way again.
                _nextAllowed = Time.realtimeSinceStartup + (retryable ? 5f : 30f);
                Changed?.Invoke();
                yield break;
            }

            Boxes += reply.Detections.Count;
            var boxes = new List<(Detection2D box, NormalizedBox image, ObjectFacts facts, string description)>(reply.Detections.Count);
            foreach (InferDetection d in reply.Detections)
            {
                boxes.Add((d.ToPixels(frame.Width, frame.Height), d.Box, d.Facts, d.Description));
                if (d.FactProblems.Count > 0) Debug.Log("[scan] facts of " + d.Label + ": " + string.Join("; ", d.FactProblems));
            }
            int placed = Place(frame, index, captureIndex, frame.Width, frame.Height, boxes);
            Status = reply.Detections.Count + " found, " + PlacedText(placed) + " in kf " + index;
            Changed?.Invoke();
        }

        private IEnumerator RunDetect(CapturedFrame frame, int index, string sessionId)
        {
            DetectReply reply = null;
            string error = null;
            bool retryable = false;
            Requests++;
            int captureIndex = ++_captureIndex;
            yield return _detection.Detect(frame.Jpeg, prompt, threshold, maxDetections, (r, e, again) =>
            {
                reply = r;
                error = e;
                retryable = again;
            });
            _inFlight = false;
            if (!TakesReplyFor(sessionId)) yield break;
            if (reply == null)
            {
                Failures++;
                Status = "detection: " + error;
                if (!retryable) _nextAllowed = Time.realtimeSinceStartup + 30f; // a bad request repeats: back off
                Changed?.Invoke();
                yield break;
            }

            Boxes += reply.Detections.Count;
            var boxes = new List<(Detection2D box, NormalizedBox image, ObjectFacts facts, string description)>(reply.Detections.Count);
            foreach (Detection2D d in reply.Detections)
            {
                if (d.TryNormalize(reply.FrameWidth, reply.FrameHeight, out NormalizedBox image)) boxes.Add((d, image, null, null));
            }
            int placed = Place(frame, index, captureIndex, reply.FrameWidth, reply.FrameHeight, boxes);
            Status = reply.Detections.Count + " found, " + PlacedText(placed) + " in kf " + index +
                     (double.IsNaN(reply.InferenceMs) ? "" : " (" + reply.InferenceMs.ToString("0", CultureInfo.InvariantCulture) + " ms)");
            Changed?.Invoke();
        }

        /// <summary>
        /// Casts each box into the room, fuses the hits into tracks, and gives the tag book each sighting. A box the reply
        /// gives twice, under two labels or one, is placed once (<see cref="OneBoxOneTag"/>). Returns how many were placed.
        /// </summary>
        private int Place(CapturedFrame frame, int index, int captureIndex, int frameWidth, int frameHeight,
                          List<(Detection2D box, NormalizedBox image, ObjectFacts facts, string description)> boxes)
        {
            boxes = OneBoxOneTag(boxes, index);
            PinholeIntrinsics pinhole = frame.RayPinhole();
            PinholeIntrinsics inFrame = frameWidth == pinhole.Width && frameHeight == pinhole.Height ? pinhole : pinhole.ScaledTo(frameWidth, frameHeight);
            var hits = new List<Detection3D>(boxes.Count);
            var sightings = new List<Sighting>(boxes.Count);
            int byDepth = 0;
            foreach ((Detection2D box, NormalizedBox image, ObjectFacts facts, string description) in boxes)
            {
                if (!DetectionRay.TryDetectionRay(box, frameWidth, frameHeight, pinhole, frame.CameraPose, out Ray3 ray)) continue;
                Vec3 point;
                Vec3 normal;
                string placement;
                float distance;
                // The picture's own depth map first (a phone or tablet takes one with each keyframe): it is what the camera
                // saw. A ray cast now, some seconds on, meets the planes, and the depth ARCore holds now is not the picture's.
                if (frame.Depth != null &&
                    DepthPlacement.TryPlace(frame.Depth, inFrame, frame.CameraPose, box, frameWidth, frameHeight, SceneProbe.MaxDistance, out DepthPlacement.Hit depthHit))
                {
                    point = depthHit.Point;
                    normal = depthHit.Normal;
                    placement = DepthPlacement.PlacementWord;
                    distance = (float)depthHit.Distance;
                    byDepth++;
                }
                else if (_probe != null && _probe.TryHit(ray, out point, out normal))
                {
                    placement = _probe.LastPlacement;
                    distance = _probe.LastDistance;
                }
                else
                {
                    continue;
                }
                hits.Add(DetectionRay.ToDetection3D(box, frameWidth, frameHeight, point, normal, SceneDocument.FrameId(index)));
                sightings.Add(new Sighting
                {
                    Point = point,
                    Ray = ray,
                    Placement = placement,
                    Distance = distance,
                    Box = box,
                    ImageBox = image,
                    Facts = facts,
                    Description = description,
                    Score = box.Confidence,
                });
            }
            Placed += hits.Count;

            foreach (TrackEvent e in _table.Update(Time.realtimeSinceStartupAsDouble, hits))
            {
                switch (e.Kind)
                {
                    case TrackEventKind.Found:
                    case TrackEventKind.Updated:
                    case TrackEventKind.Revived:
                        _lostTracks.Remove(e.TrackId);
                        if (!_table.TryGetTrack(e.TrackId, out Track track) || e.DetectionIndex < 0 || e.DetectionIndex >= sightings.Count) break;
                        Sighting s = sightings[e.DetectionIndex];
                        var vision = new VisionSighting
                        {
                            Score = s.Score,
                            Facts = s.Facts,
                            Description = s.Description,
                            ImageBox = s.ImageBox,
                            FrameId = SceneDocument.FrameId(index),
                            AtMs = frame.CapturedAtMs,
                            CaptureIndex = captureIndex,
                            Placement = s.Placement,
                            EstimatedBox = OrientedBox.FromDetection(s.Point, s.Ray.Direction, s.Distance, s.Box.Width, s.Box.Height, inFrame.Fx, inFrame.Fy),
                        };
                        Vec3? normal = track.Normal == Vec3.Zero ? (Vec3?)null : track.Normal;
                        TaggedObject item = _book.ObserveTrack(e.TrackId, track.Text, track.Confidence, track.Position, normal, vision);
                        if (item.Origin == ObjectOrigin.Vision && item.MergedInto == null && !item.Deleted)
                        {
                            string volume = _book.VolumeFor(track.Text, s.Point, adoptMarginMetres);
                            if (volume != null && _book.Adopt(e.TrackId, volume)) Debug.Log("[scan] " + track.Text + " adopted onto Space Setup volume " + volume);
                        }
                        break;
                    case TrackEventKind.Lost:
                        _lostTracks.Add(e.TrackId);
                        _shownVersion = -1;
                        break;
                }
            }
            _lastPlacedByDepth = byDepth;
            DepthPlaced += byDepth;
            return hits.Count;
        }

        /// <summary>
        /// A reply's boxes without any box it gives twice (<see cref="OneTagPerBox"/>): the vision model sometimes names one
        /// thing two ways on one box, and the tracker, which joins only sightings of one tag, would make each a tag. Each
        /// box set aside is logged with the one kept.
        /// </summary>
        private static List<(Detection2D box, NormalizedBox image, ObjectFacts facts, string description)> OneBoxOneTag(
            List<(Detection2D box, NormalizedBox image, ObjectFacts facts, string description)> boxes, int index)
        {
            if (boxes.Count < 2) return boxes;
            var images = new List<NormalizedBox>(boxes.Count);
            var scores = new List<double>(boxes.Count);
            foreach (var b in boxes)
            {
                images.Add(b.image);
                scores.Add(b.box.Confidence);
            }
            var setAside = new List<(int SetAside, int Kept)>();
            List<int> keep = OneTagPerBox.Keep(images, scores, setAside);
            if (setAside.Count == 0) return boxes;
            foreach ((int aside, int kept) in setAside)
            {
                Detection2D a = boxes[aside].box;
                Detection2D k = boxes[kept].box;
                bool sameLabel = string.Equals(a.Label, k.Label, StringComparison.OrdinalIgnoreCase);
                Debug.Log("[scan] one box " + (sameLabel ? "given twice" : "under two labels") + " in kf " + index + ": kept \"" + k.Label + "\" " +
                          k.Confidence.ToString("0.00", CultureInfo.InvariantCulture) + ", set aside \"" + a.Label + "\" " +
                          a.Confidence.ToString("0.00", CultureInfo.InvariantCulture));
            }
            var placed = new List<(Detection2D box, NormalizedBox image, ObjectFacts facts, string description)>(keep.Count);
            foreach (int i in keep) placed.Add(boxes[i]);
            return placed;
        }

        /// <summary>"3 placed (2 by depth)": how many a reply's boxes were placed, and how many of those by the picture's depth.</summary>
        private string PlacedText(int placed)
        {
            return placed + " placed" + (_lastPlacedByDepth > 0 ? " (" + _lastPlacedByDepth + " by depth)" : "");
        }

        private void Update()
        {
            RefreshFloorTracking();
            if (_sessionId != null)
            {
                foreach (TrackEvent e in _table.Tick(Time.realtimeSinceStartupAsDouble))
                {
                    if (e.Kind != TrackEventKind.Lost) continue;
                    _lostTracks.Add(e.TrackId);
                    _shownVersion = -1;
                }
            }
            if (_book.Version != _shownVersion) RefreshPins();
            if (_capture != null && _capture.CurrentPhase == ScanCapture.Phase.Recording && Time.realtimeSinceStartup >= _nextKeep)
            {
                _nextKeep = Time.realtimeSinceStartup + (KeepSecondsForTests ?? KeepSeconds);
                KeepWalk();
            }
        }

        // In the background the system may end the app: the walk is kept first.
        private void OnApplicationPause(bool paused)
        {
            if (!paused) return;
            if (_capture != null && _capture.CurrentPhase == ScanCapture.Phase.Recording && _scene != null)
                _scene.Graph.FloorSync.Track(false, _capture.Gate.Epoch);
            KeepWalk();
        }

        // ── Scene volumes ────────────────────────────────────────────────────────────────────────────────────────────

        private void OnVolume(SceneVolumeRecord volume)
        {
            if (volume == null) return;
            _book.SetVolume(volume.Id, volume.SemanticLabel, volume.RawSemanticLabel, volume.UnityBox, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        private void OnVolumeRemoved(string volumeId)
        {
            _book.RemoveVolume(volumeId);
        }

        // ── A person's edits ─────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// A tag a person places at <paramref name="point"/> (Unity's frame). Returns its key, or null when no scan is
        /// recording or the label is empty. Rename, Confirm and Delete likewise change the scan's own tags only while it
        /// records, and a Space Setup volume at any time (<see cref="TagBook.CanEdit"/>).
        /// </summary>
        public string AddManualTag(string label, Vector3 point, Vector3 normal)
        {
            string id = Guid.NewGuid().ToString("N").Substring(0, 12);
            TaggedObject item = _book.AddUser(id, label, new Vec3(point.x, point.y, point.z), new Vec3(normal.x, normal.y, normal.z),
                                              DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Iso(DateTimeOffset.UtcNow));
            Changed?.Invoke();
            return item?.Key;
        }

        public bool Rename(string key, string label)
        {
            bool done = _book.Rename(key, label, Iso(DateTimeOffset.UtcNow));
            Changed?.Invoke();
            return done;
        }

        public bool Confirm(string key)
        {
            bool done = _book.Confirm(key, Iso(DateTimeOffset.UtcNow));
            Changed?.Invoke();
            return done;
        }

        public bool Delete(string key)
        {
            bool done = _book.Delete(key, Iso(DateTimeOffset.UtcNow));
            Changed?.Invoke();
            return done;
        }

        /// <summary>Sets facts a person chose (<see cref="TagBook.SetFacts"/>): each key takes its value in <paramref name="values"/>, or is cleared.</summary>
        public bool SetFacts(string key, ObjectFacts values, params string[] factKeys)
        {
            bool done = _book.SetFacts(key, values, factKeys, Iso(DateTimeOffset.UtcNow));
            Changed?.Invoke();
            return done;
        }

        /// <summary>The person's description of the object (<see cref="TagBook.SetDescription"/>); empty clears it.</summary>
        public bool SetDescription(string key, string text)
        {
            bool done = _book.SetDescription(key, text, Iso(DateTimeOffset.UtcNow));
            Changed?.Invoke();
            return done;
        }

        /// <summary>Adds or changes one of the person's own fields (<see cref="TagBook.SetField"/>).</summary>
        public bool SetField(string key, string fieldKey, FieldType type, object value)
        {
            bool done = _book.SetField(key, fieldKey, type, value, Iso(DateTimeOffset.UtcNow));
            Changed?.Invoke();
            return done;
        }

        /// <summary>Removes one of the person's own fields (<see cref="TagBook.RemoveField"/>).</summary>
        public bool RemoveField(string key, string fieldKey)
        {
            bool done = _book.RemoveField(key, fieldKey, Iso(DateTimeOffset.UtcNow));
            Changed?.Invoke();
            return done;
        }

        /// <summary>
        /// Moves the object to <paramref name="point"/> (Unity's frame): its place is the person's from now on
        /// (<see cref="TagBook.Move"/>). False when it cannot be moved now (<see cref="TagBook.CanMove"/>).
        /// </summary>
        public bool Move(string key, Vector3 point, Vector3 normal)
        {
            bool done = _book.Move(key, new Vec3(point.x, point.y, point.z), new Vec3(normal.x, normal.y, normal.z), Iso(DateTimeOffset.UtcNow));
            Changed?.Invoke();
            return done;
        }

        // ── Moving a pin by holding it (PinDrag) ─────────────────────────────────────────────────────────────────────

        bool IPinMover.BeginMove(string key, Vector2 screenPoint)
        {
            if (!CanStartMove(key, out TaggedObject item, out PinView pin) || _viewer == null) return false;
            // The finger is on the card, which floats above the point: the point keeps its offset from the finger.
            Vec3 at = item.PinPosition;
            Vector3 onScreen = _viewer.WorldToScreenPoint(new Vector3((float)at.X, (float)at.Y, (float)at.Z));
            _grabOffset = onScreen.z > 0f ? (Vector2)onScreen - screenPoint : Vector2.zero;
            StartMove(key, pin);
            return true;
        }

        void IPinMover.Move(string key, Vector2 screenPoint)
        {
            if (key != _movingKey) return;
            Follow(TryHitUnder(screenPoint, out Vector3 point, out _), point);
        }

        void IPinMover.EndMove(string key, Vector2 screenPoint, bool drop)
        {
            if (key != _movingKey) return;
            Vector3 point = default, normal = default;
            bool hit = drop && TryHitUnder(screenPoint, out point, out normal);
            EndMoving(drop, hit, point, normal);
        }

        // ── Moving a pin with a headset's ray (the tag sheet's Move) ─────────────────────────────────────────────────

        /// <summary>
        /// Arms a ray move of the object's pin (G21: a headset's ray does not hold to move): the pin follows
        /// <see cref="AimMove"/> until <see cref="DropMove"/> moves the object where the ray meets the room, with the hit's
        /// point and normal (<see cref="TagBook.Move"/>, as a finger's drop does), or <see cref="CancelMove"/> leaves it where
        /// it was. As for a finger, false when it cannot move now, and when the book refuses the move MoveEnded says why
        /// (<see cref="PinMove.NotRecording"/>, <see cref="PinMove.Measured"/>).
        /// </summary>
        public bool BeginRayMove(string key)
        {
            if (!CanStartMove(key, out _, out PinView pin)) return false;
            _grabOffset = Vector2.zero;
            StartMove(key, pin);
            return true;
        }

        /// <summary>The ray of the hand moving the pin, in Unity's world: the pin follows where it meets the room, and waits dimmed while it meets nothing.</summary>
        public void AimMove(Ray ray)
        {
            if (_movingKey == null) return;
            Follow(TryHit(ray, out Vector3 point, out _), point);
        }

        /// <summary>
        /// Drops the pin a ray moves where <paramref name="ray"/> meets the room: the object is there now, the hit's normal
        /// with it. What came of it, as MoveEnded says it (<see cref="PinMove.Unmoved"/> when no pin was moving).
        /// </summary>
        public PinMove DropMove(Ray ray)
        {
            if (_movingKey == null) return PinMove.Unmoved;
            bool hit = TryHit(ray, out Vector3 point, out Vector3 normal);
            return EndMoving(true, hit, point, normal);
        }

        /// <summary>Puts the pin a ray (or a finger) moves back where it was: MoveEnded says <see cref="PinMove.Unmoved"/>. False when no pin was moving.</summary>
        public bool CancelMove()
        {
            if (_movingKey == null) return false;
            EndMoving(false, false, default, default);
            return true;
        }

        // ── The steps a finger's and a ray's moves share ──────────────────────────────────────────────────────────────

        /// <summary>Whether the object's pin can start a move now; when the book refuses the move, MoveEnded says why.</summary>
        private bool CanStartMove(string key, out TaggedObject item, out PinView pin)
        {
            item = null;
            pin = null;
            if (_movingKey != null || !_book.TryGet(key, out item) || !item.IsListed) return false;
            if (!_book.CanMove(item))
            {
                MoveEnded?.Invoke(key, item.Origin == ObjectOrigin.Scene ? PinMove.Measured : PinMove.NotRecording);
                return false;
            }
            return _pins.TryGetValue(key, out pin) && pin != null;
        }

        private void StartMove(string key, PinView pin)
        {
            _movingKey = key;
            _movingTo = null;
            pin.SetMoving(true);
            MoveStarted?.Invoke(key);
        }

        /// <summary>The moving pin goes where the finger's or the hand's ray met the room; with no surface there, it waits at the last one, dimmed.</summary>
        private void Follow(bool hit, Vector3 point)
        {
            if (_movingKey == null || !_pins.TryGetValue(_movingKey, out PinView pin) || pin == null) return;
            if (hit)
            {
                _movingTo = point;
                pin.MoveTo(point);
                pin.SetLost(false);
            }
            else
            {
                pin.SetLost(true);
            }
        }

        /// <summary>Ends the move: with <paramref name="drop"/> and a <paramref name="hit"/>, the object moves there.</summary>
        private PinMove EndMoving(bool drop, bool hit, Vector3 point, Vector3 normal)
        {
            string key = _movingKey;
            _movingKey = null;
            _movingTo = null;
            if (_pins.TryGetValue(key, out PinView pin) && pin != null) pin.SetMoving(false);
            PinMove outcome;
            if (!drop)
            {
                outcome = PinMove.Unmoved;
            }
            else if (!hit)
            {
                outcome = PinMove.NoSurface;
            }
            else if (Move(key, point, normal))
            {
                outcome = PinMove.Moved;
            }
            else
            {
                // The scan stopped while the finger or the ray held the pin (Stop with another finger, or the keyframe limit).
                outcome = _book.TryGet(key, out TaggedObject item) && item.Origin == ObjectOrigin.Scene ? PinMove.Measured : PinMove.NotRecording;
            }
            // The pin goes to the book's place: the new one, or back where it was.
            _shownVersion = -1;
            Changed?.Invoke();
            MoveEnded?.Invoke(key, outcome);
            return outcome;
        }

        /// <summary>Where the ray through <paramref name="screenPoint"/> (with the grab's offset) meets the room, as Add tag finds it.</summary>
        private bool TryHitUnder(Vector2 screenPoint, out Vector3 point, out Vector3 normal)
        {
            point = normal = default;
            if (_viewer == null) return false;
            return TryHit(_viewer.ScreenPointToRay(screenPoint + _grabOffset), out point, out normal);
        }

        /// <summary>Where <paramref name="ray"/> (Unity's world) meets the room, as Add tag finds it (SceneProbe.TryHit).</summary>
        private bool TryHit(Ray ray, out Vector3 point, out Vector3 normal)
        {
            point = normal = default;
            if (_probe == null) return false;
            var ray3 = new Ray3(new Vec3(ray.origin.x, ray.origin.y, ray.origin.z), new Vec3(ray.direction.x, ray.direction.y, ray.direction.z).Normalized());
            if (!_probe.TryHit(ray3, out Vec3 hit, out Vec3 up)) return false;
            point = new Vector3((float)hit.X, (float)hit.Y, (float)hit.Z);
            normal = new Vector3((float)up.X, (float)up.Y, (float)up.Z);
            return true;
        }

        // ── Pins ─────────────────────────────────────────────────────────────────────────────────────────────────────

        private void RefreshPins()
        {
            _shownVersion = _book.Version;
            var listed = new HashSet<string>(StringComparer.Ordinal);
            foreach (TaggedObject item in _book.Listed())
            {
                listed.Add(item.Key);
                if (!_pins.TryGetValue(item.Key, out PinView pin))
                {
                    pin = PinView.Create(item.Key, _viewer, _theme, _pinRoot);
                    pin.Selected += key => PinSelected?.Invoke(key);
                    _pins[item.Key] = pin;
                }
                pin.Mover = holdToMove ? this : null;
                Vec3 p = item.PinPosition;
                string text = item.Origin == ObjectOrigin.Vision && item.LabelSource == Tagging.LabelSource.Vision
                    ? item.Label + " " + item.Confidence.ToString("0.00", CultureInfo.InvariantCulture)
                    : item.Label;
                // The pin a finger or a ray moves stays under it until it is dropped, whatever a reply meanwhile says.
                Vector3 shown = item.Key == _movingKey ? (_movingTo ?? pin.transform.position) : new Vector3((float)p.X, (float)p.Y, (float)p.Z);
                pin.Show(text, TagIcons.For(item.Label), FactsText.Summary(item.Facts.Facts), shown, item.ReviewedByUser);
                if (item.TrackId.HasValue && _lostTracks.Contains(item.TrackId.Value) && item.Key != _movingKey) pin.SetLost(true);
            }
            foreach (string key in _pins.Keys.ToList())
            {
                if (listed.Contains(key)) continue;
                if (_pins[key] != null) Destroy(_pins[key].gameObject);
                _pins.Remove(key);
            }
        }

        /// A lost detection still has a dimmed tag. Never point at that old
        /// estimate or at a tag currently being dragged to a new position.
        public PinView InspectionPin(TaggedObject item)
        {
            if (item == null || !item.IsListed || item.Key == _movingKey ||
                (item.TrackId.HasValue && _lostTracks.Contains(item.TrackId.Value)) ||
                !_book.TryGet(item.Key, out var current) || current != item ||
                !_pins.TryGetValue(item.Key, out PinView pin) || pin == null || !pin.isActiveAndEnabled)
                return null;
            return pin;
        }

        /// <summary>The world position of an object's pin (for placing the edit panel), or null.</summary>
        public Vector3? PinPosition(string key)
        {
            if (!_pins.TryGetValue(key ?? string.Empty, out PinView pin) || pin == null) return null;
            return pin.transform.position;
        }

        // ── The session ──────────────────────────────────────────────────────────────────────────────────────────────

        private void OnCaptureChanged()
        {
            ScanCapture.Phase phase = _capture.CurrentPhase;
            _book.Recording = phase == ScanCapture.Phase.Recording;
            // From Stop to the next Start or a withdrawal, a changed scan can be sent again; the book takes the changes then.
            _book.Resavable = phase == ScanCapture.Phase.Idle && _finishedSession != null && _finishedSession == _sessionId && _capture.HasScanToResave;
            if (phase == ScanCapture.Phase.Recording && _lastPhase != ScanCapture.Phase.Recording)
            {
                BeginSession(_capture.SessionId);
            }
            else if (_lastPhase == ScanCapture.Phase.Finalizing && phase == ScanCapture.Phase.Idle)
            {
                // A session that had no finisher step (no server, or a device that keeps its poses) still gets its document.
                if (_sessionId != null && _extrasWrittenFor != _sessionId) WriteExtras(_sessionId);
            }
            else if (phase == ScanCapture.Phase.Withdrawing)
            {
                // No consent: forget what this session found, and what the vision model taught the room's volumes, and
                // remove what it left on the device.
                string withdrawn = _sessionId ?? _capture.SessionId;
                ResetFloorSync();
                _book.Withdraw();
                _table = new TrackTable();
                _frames.Clear();
                _lostTracks.Clear();
                if (!string.IsNullOrEmpty(withdrawn)) DeleteSessionFolder(withdrawn);
                _sessionId = null;
                _editsExported = 0;
                _editsBuilt = 0;
                _localCopy = new string[0];
                _builtFile = null;
                ExportStatus = "";
                Export = ExportStep.None;
                UploadedFile = null;
            }
            bool stopped = _lastPhase == ScanCapture.Phase.Recording && phase == ScanCapture.Phase.Finalizing;
            _lastPhase = phase;
            // At Stop the walk is kept before anything waits (the last keyframe, a vision reply), so an app that ends
            // before the model is built still has it to send.
            if (stopped)
            {
                RefreshFloorTracking(stopping: true);
                KeepWalk();
            }
        }

        private void BeginSession(string sessionId)
        {
            ResetFloorSync();
            _book.ClearSession();
            _table = new TrackTable();
            _frames.Clear();
            _lostTracks.Clear();
            _sessionId = sessionId;
            _startedAt = DateTimeOffset.UtcNow;
            _sessionStartedUtc = Iso(_startedAt);
            _nextKeep = Time.realtimeSinceStartup + (KeepSecondsForTests ?? FirstKeepSeconds);
            _keptState = (-1, -1, -1, -1);
            _editsExported = 0;
            _editsBuilt = 0;
            _localCopy = new string[0];
            _builtFile = null;
            _captureIndex = 0;
            _depthWait.Reset();
            Requests = 0;
            Boxes = 0;
            Placed = 0;
            DepthPlaced = 0;
            _lastPlacedByDepth = 0;
            Failures = 0;
            ExportStatus = "";
            Export = ExportStep.None;
            UploadedFile = null;
            Changed?.Invoke();
        }

        /// <summary>
        /// Keeps the walk being recorded on the device as the scan it would be if it stopped now, and records its model
        /// as owed to the server: an app ended before the model is built at Stop (heat, the system, a crash) leaves a scan
        /// the next launch sends. Nothing when no walk records and none is being saved with its model still to build, or
        /// nothing changed since the last copy. Stop's model takes its place.
        /// </summary>
        private void KeepWalk()
        {
            if (_capture == null || _sessionId == null || _sessionId != _capture.SessionId || _capture.IsLocal) return;
            ScanCapture.Phase phase = _capture.CurrentPhase;
            if (phase != ScanCapture.Phase.Recording && (phase != ScanCapture.Phase.Finalizing || _finishedSession == _sessionId))
            {
                return;
            }
            RefreshFloorTracking();
            // A mark-only change at Stop still deserves a durable snapshot, even if the phone did not move.
            int marks = phase == ScanCapture.Phase.Finalizing && _scene != null ? _scene.Graph.FloorSync.Count : 0;
            var state = (_book.Version, _scene != null ? _scene.Graph.Version : 0, _capture.CameraPath.Count, marks);
            if (state == _keptState) return;
            string sessionId = _sessionId;
            try
            {
                System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                ScanExportResult export = BuildExport(sessionId, _startedAt, out string fileName, out string sidecar);
                if (!SaveLocalCopy(sessionId, fileName, export.Glb, sidecar,
                                   () => _capture.KeepModel(sessionId, fileName, export.DetectionCount, export.PoseCount)))
                {
                    return;
                }
                _keptState = state;
                Debug.Log("[scan] the walk so far is kept on the device: " + export.Glb.Length + " bytes, " + export.DetectionCount +
                          " objects, in " + clock.ElapsedMilliseconds + " ms");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the walk so far could not be kept on the device: " + e.Message);
            }
        }

        /// <summary>Tests only: the walk kept now, as Update and a pause keep it.</summary>
        internal void KeepWalkForTests() => KeepWalk();

        /// <summary>Tests only: the app going to the background, or coming back.</summary>
        internal void PauseForTests(bool paused) => OnApplicationPause(paused);

        /// <summary>Tests only: both intervals, in place of FirstKeepSeconds and KeepSeconds.</summary>
        internal static float? KeepSecondsForTests;

        /// <summary>The scan of the session as it is now: the GLB and sidecar built from the tag book, the room's scene
        /// and the camera path, captured at <paramref name="at"/>, which names them.</summary>
        private ScanExportResult BuildExport(string sessionId, DateTimeOffset at, out string fileName, out string sidecar)
        {
            fileName = ScanExport.FileName(at, _capture != null && _capture.Profile != null ? _capture.Profile.DeviceId : null);
            var path = new List<PoseF>();
            if (_capture != null)
            {
                foreach (PoseF pose in _capture.CameraPath) path.Add(ScanCoordinates.Pose(pose));
            }
            float floorY = 0f;
            if (_probe != null && _probe.TryFloorHeight(out float y)) floorY = y;
            var input = new ScanExportInput
            {
                SessionId = sessionId,
                CapturedAt = Iso(at),
                ExportedAt = Iso(DateTimeOffset.UtcNow),
                ScanName = fileName.Substring(0, fileName.Length - ".glb".Length),
                Objects = ScanExport.FromBook(_book),
                DeletedVolumeIds = ScanExport.DeletedVolumeIds(_book),
                Scene = _scene != null ? _scene.Graph : null,
                CameraPath = path,
                Device = DeviceSnapshot.Capture(ReportedPermissions),
                EnabledFeatures = DeviceSnapshot.EnabledExtensions(),
                RoomSetupOffered = RoomSetupOffered,
                RoomSetupStarted = RoomSetupStarted,
                OriginFloorY = floorY,
                // A periodic checkpoint may outlive tracking loss. Only seal verified marks at Stop.
                IncludeFloorSync = _capture != null && _capture.CurrentPhase != ScanCapture.Phase.Recording,
                ProjectId = ProjectId,
            };
            ScanExportResult export = ScanExport.Build(input);
            sidecar = export.Sidecar.ToString(Formatting.None);
            return export;
        }

        /// <summary>
        /// Builds the scan's GLB and sidecar from the tag book, the room's scene and the camera path, uploads them, and
        /// writes the session's extras on the device. Called by ScanCapture before it finalizes the session. A tagging
        /// request still out at Stop lands first (it ends by its own timeout at the latest), so what it finds is in the
        /// scan; a withdrawal meanwhile builds and sends nothing.
        /// </summary>
        public IEnumerator Finish(string sessionId, ScanServerClient client, Action<ScanFinish> done)
        {
            if (_inFlight)
            {
                ExportStatus = "waiting for the vision model's last reply before building the scan";
                Export = ExportStep.Waiting;
                Changed?.Invoke();
                yield return InferService.WaitForReply(() => _inFlight && StillFinishing(), () => Time.realtimeSinceStartupAsDouble,
                                                       InferService.TimeoutSeconds);
                if (!StillFinishing())
                {
                    Export = ExportStep.None;
                    done(new ScanFinish());
                    yield break;
                }
                ExportStatus = "";
            }
            _finishedSession = sessionId;
            Export = ExportStep.Building;
            Changed?.Invoke();

            ScanExportResult export = null;
            string fileName = null;
            string sidecar = null;
            string problem = null;
            bool saved = false;
            try
            {
                _builtAt = DateTimeOffset.UtcNow;
                export = BuildExport(sessionId, _builtAt, out fileName, out sidecar);
                _editsBuilt = _book.Edits.Count;
                Debug.Log("[scan] built " + fileName + ": " + export.Glb.Length + " bytes, " + export.DetectionCount + " objects, " +
                          export.PlaneCount + " planes, " + export.MeshesWritten + " meshes (" + export.MeshVerticesWritten + " vertices" +
                          (export.MeshesLeftOut > 0 ? ", " + export.MeshesLeftOut + " left out by the cap" : "") + "), sidecar " + sidecar.Length + " chars");
                WriteExtras(sessionId);
                // Kept on the device, and recorded as owed to the server, before it goes up: an upload that fails, or an
                // app that ends meanwhile, sends it later.
                saved = SaveLocalCopy(sessionId, fileName, export.Glb, sidecar, () =>
                {
                    if (_capture != null) _capture.KeepModel(sessionId, fileName, export.DetectionCount, export.PoseCount);
                });
                _builtFile = saved ? fileName : null;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                problem = "the scan's model could not be built: " + e.Message;
            }
            if (problem != null)
            {
                ExportStatus = problem;
                Export = ExportStep.Failed;
                Changed?.Invoke();
                done(new ScanFinish { Status = problem });
                yield break;
            }

            Export = ExportStep.Uploading;
            ExportStatus = "uploading the scan's model (" + (export.Glb.Length / 1024) + " KB)";
            Changed?.Invoke();
            ApiResult result = default;
            string stored = null;
            // Named by the session and the GLB: a retry of an upload whose reply was lost gets that reply, not a second copy.
            yield return client.UploadScan(export.Glb, fileName, sidecar, (r, f) =>
            {
                result = r;
                stored = f;
            }, sessionId);
            var finish = new ScanFinish
            {
                GlbFilename = result.Ok ? stored : null,
                DetectionCount = export.DetectionCount,
                PoseCount = export.PoseCount,
                Status = result.Ok
                    ? "scan uploaded as " + stored + ": " + export.DetectionCount + " objects, " + export.PlaneCount + " planes, " + export.MeshesWritten + " meshes"
                    : "the scan's model was not uploaded: " + result.Describe() + (saved ? " (a copy is on the device)" : ""),
                UploadStatus = result.Ok ? 0 : result.Status,
                UploadBody = result.Ok ? null : result.Body,
            };
            ExportStatus = finish.Status;
            Export = result.Ok ? ExportStep.Uploaded : ExportStep.Failed;
            UploadedFile = result.Ok ? stored : null;
            if (result.Ok)
            {
                _editsExported = _editsBuilt;
                MarkUploaded(sessionId);
                if (!keepLocalCopy)
                {
                    DeleteCopy(_localCopy);
                    _localCopy = new string[0];
                }
            }
            Changed?.Invoke();
            done(finish);
        }

        /// <summary>
        /// Keeps the last finished scan, with the changes made since the server took it, as a model owed to its server,
        /// which the capture sends when it can (<see cref="ScanCapture.KeepChangedModel"/>): for a change made while
        /// <see cref="ScanCapture.ResaveScan"/> cannot run, as what waits on the device goes first or the server may not be
        /// sent to. They were made at <paramref name="madeAtUtc"/>, or now when that is null. False when nothing was kept.
        /// </summary>
        public bool KeepChanges(DateTime? madeAtUtc = null)
        {
            if (_capture == null || !HasUnsavedEdits || !_capture.CanKeepChangedModel(_sessionId)) return false;
            // Kept already, with nothing changed since.
            if (_builtFile != null && _editsBuilt == _book.Edits.Count && _capture.OwedModel(_sessionId) == _builtFile) return true;
            string sessionId = _sessionId;
            // A name of its own: the one of a copy on its way would be taken for that copy as it lands.
            DateTimeOffset at = DateTimeOffset.UtcNow;
            if (at.ToUnixTimeSeconds() <= _builtAt.ToUnixTimeSeconds()) at = _builtAt.AddSeconds(1);
            try
            {
                int edits = _book.Edits.Count;
                ScanExportResult export = BuildExport(sessionId, at, out string fileName, out string sidecar);
                WriteExtras(sessionId);
                // Recorded as owed before the earlier copy goes: when it cannot be, the earlier one stays.
                bool saved = SaveLocalCopy(sessionId, fileName, export.Glb, sidecar, () =>
                {
                    if (!_capture.KeepChangedModel(sessionId, fileName, export.DetectionCount, export.PoseCount, madeAtUtc))
                    {
                        throw new InvalidOperationException("the changed scan could not be recorded for its server");
                    }
                });
                if (!saved) return false;
                _builtAt = at;
                _builtFile = fileName;
                _editsBuilt = edits;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the changed scan could not be kept on the device: " + e.Message);
                return false;
            }
            Changed?.Invoke();
            return true;
        }

        /// <summary>The model kept on the device for a session (<see cref="IScanModels"/>): the GLB named
        /// <paramref name="modelFile"/> in its folder, and the sidecar beside it.</summary>
        public bool TryRead(string sessionId, string modelFile, out byte[] glb, out string sidecar)
        {
            glb = null;
            sidecar = null;
            try
            {
                string path = Path.Combine(SessionFolder(sessionId), modelFile);
                string beside = Path.ChangeExtension(path, ".json");
                if (!File.Exists(path) || !File.Exists(beside)) return false;
                sidecar = File.ReadAllText(beside);
                glb = File.ReadAllBytes(path);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the scan's model on the device could not be read: " + e.Message);
                return false;
            }
        }

        /// <summary>The server stored a model it had not taken before (<see cref="IScanModels"/>): its folder loses the
        /// not-uploaded mark, and, when it is the scan shown, its export is uploaded.</summary>
        public void Uploaded(string sessionId, string modelFile, string storedFilename)
        {
            // A newer copy still owed (KeepChanges) keeps the folder's mark and the export shown: until the server has it,
            // the device may hold its only copy.
            bool newer = _capture != null && _capture.OwedModel(sessionId) != null;
            if (!newer) MarkUploaded(sessionId);
            if (!keepLocalCopy && ScanServer.IsFolderName(sessionId))
            {
                string path = Path.Combine(SessionFolder(sessionId), modelFile);
                DeleteCopy(new[] { path, Path.ChangeExtension(path, ".json") });
            }
            // Not once a later scan has begun: the export shown is that one's.
            if (newer || sessionId != _finishedSession || sessionId != _sessionId) return;
            // A model the last build did not write (one it could not) holds fewer of the person's changes.
            if (modelFile == _builtFile) _editsExported = _editsBuilt;
            Export = ExportStep.Uploaded;
            UploadedFile = storedFilename;
            ExportStatus = "scan uploaded as " + storedFilename;
            Changed?.Invoke();
        }

        /// <summary>The server did not keep the session's last copy (<see cref="IScanModels"/>): its folder is marked
        /// not-uploaded again, as it holds the only one, and no prune deletes it.</summary>
        public void NotOnServer(string sessionId)
        {
            try
            {
                string folder = SessionFolder(sessionId);
                if (!Directory.Exists(folder) || Directory.GetFiles(folder, "*.glb").Length == 0) return;
                SessionFolders.MarkNotUploaded(folder);
                SetBackup(folder);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the scan's folder on the device could not be marked as not uploaded: " + e.Message);
            }
        }

        /// <summary>True while the capture is finalizing the scan Finish builds: a withdrawal takes it out of Finalizing.</summary>
        private bool StillFinishing()
        {
            return _capture == null || _capture.CurrentPhase == ScanCapture.Phase.Finalizing;
        }

        /// <summary>The session's frames, objects, planes, consent and edits as scan extras v2, next to the session's files on the device.</summary>
        private void WriteExtras(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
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
                device.Unknown["snapshot"] = DeviceSnapshot.Capture(ReportedPermissions);
                var objects = new List<ScanObject>();
                foreach (TaggedObject item in _book.Listed()) objects.Add(SceneDocument.ObjectFromTag(item, sessionId));
                ScanExtras extras = SceneDocument.BuildWithObjects(sessionId, _sessionStartedUtc ?? Iso(DateTimeOffset.UtcNow), Iso(DateTimeOffset.UtcNow),
                                                                   device, _frames, objects, planes);
                if (_consent != null) extras.Consent = _consent;
                if (_book.Edits.Count > 0)
                {
                    var edits = new JArray();
                    foreach (TagEdit edit in _book.Edits)
                    {
                        var entry = new JObject
                        {
                            ["object_id"] = edit.ObjectKey,
                            ["action"] = edit.Action,
                            ["before"] = edit.Before,
                            ["after"] = edit.After,
                        };
                        // A fact's or a person's own field's change: its name, its type for a field, its values (JSON, null for none).
                        if (edit.Field != null)
                        {
                            entry["field"] = edit.Field;
                            if (edit.Action == "field")
                            {
                                entry["type_before"] = edit.FieldTypeBefore;
                                entry["type_after"] = edit.FieldTypeAfter;
                            }
                            entry["value_before"] = edit.ValueBefore != null ? edit.ValueBefore.DeepClone() : JValue.CreateNull();
                            entry["value_after"] = edit.ValueAfter != null ? edit.ValueAfter.DeepClone() : JValue.CreateNull();
                        }
                        // A move's places, in the document's frame (unity-world), as the objects' poses are.
                        if (edit.From.HasValue) entry["from"] = PointJson(edit.From.Value);
                        if (edit.To.HasValue) entry["to"] = PointJson(edit.To.Value);
                        entry["at_utc"] = edit.AtUtc;
                        edits.Add(entry);
                    }
                    extras.Unknown["edits"] = edits;
                }
                string folder = SessionFolder(sessionId);
                Directory.CreateDirectory(folder);
                LastExtrasPath = Path.Combine(folder, "extras.json");
                File.WriteAllText(LastExtrasPath, ExtrasWriter.ToJson(extras));
                SetBackup(folder);
                _extrasWrittenFor = sessionId;
                Debug.Log("[scan] scene written: " + extras.Objects.Count + " objects, " + extras.Planes.Count + " planes, " +
                          extras.Frames.Count + " frames, in " + LastExtrasPath);
                PruneSessionFolders(sessionId);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the scene could not be written: " + e.Message);
            }
        }

        private static JObject PointJson(Vec3 p)
        {
            return new JObject { ["x"] = p.X, ["y"] = p.Y, ["z"] = p.Z };
        }

        private bool SaveLocalCopy(string sessionId, string fileName, byte[] glb, string sidecar, Action written)
        {
            try
            {
                string folder = SessionFolder(sessionId);
                // Stamped before this version writes a copy: the first prune takes each unmarked folder that holds a model
                // for an earlier version's, and this version's folders are unmarked once their upload succeeds.
                Directory.CreateDirectory(SessionsRoot);
                SessionFolders.MarkEarlierCopies(SessionsRoot);
                // Marked before the copy is written, and unmarked only once an upload of it succeeds (MarkUploaded): until
                // then the copy may be the only one, so the folder is not pruned and stays in the phone's backups. A scan
                // sent again with changes leaves only its latest copy on the device.
                _localCopy = SessionFolders.WriteCopy(folder, fileName, glb, sidecar, _localCopy, written);
                SetBackup(folder);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the scan's local copy could not be written: " + e.Message);
                return false;
            }
        }

        private static void DeleteCopy(IEnumerable<string> files)
        {
            foreach (string file in files)
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[scan] the scan's local copy could not be deleted: " + e.Message);
                }
            }
        }

        private static void DeleteSessionFolder(string sessionId)
        {
            if (!ScanServer.IsFolderName(sessionId))
            {
                Debug.LogWarning("[scan] the session id is not a folder name; nothing on the device was deleted");
                return;
            }
            try
            {
                string folder = SessionFolder(sessionId);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the session's files on the device could not be deleted: " + e.Message);
            }
        }

        /// <summary>The session's folder on the device. The id comes from the server, so one that is not a plain folder
        /// name (a separator, "..") is refused: the folder is written to, and deleted on withdrawal.</summary>
        private static string SessionFolder(string sessionId)
        {
            if (!ScanServer.IsFolderName(sessionId)) throw new ArgumentException("the session id is not a folder name", nameof(sessionId));
            return Path.Combine(SessionsRoot, sessionId);
        }

        /// <summary>The folder that holds the sessions' folders on the device (the capture package's ScanFolders).</summary>
        private static string SessionsRoot => SessionsRootForTests ?? ScanFolders.Sessions;

        /// <summary>Tests only: the folder the sessions' folders go in (a temporary one), so a test neither writes nor prunes
        /// the Editor's own scan-sessions. Null: the persistent data folder's.</summary>
        internal static string SessionsRootForTests;

        /// <summary>
        /// Tests only: the last scan's export at <paramref name="step"/>, saying <paramref name="status"/>, stored under
        /// <paramref name="uploadedFile"/> (Uploaded), as Stop's upload leaves it, without building or sending anything: the
        /// Scan app's panel shows its upload steps, SAVED and NOT SAVED from it (G-4).
        /// </summary>
        internal void ExportForTests(ExportStep step, string status = null, string uploadedFile = null)
        {
            Export = step;
            ExportStatus = status ?? "";
            UploadedFile = uploadedFile;
            Changed?.Invoke();
        }

        /// <summary>
        /// Deletes the folders of older scans on the device, past the newest SessionFolders.MaxSessions or older than its
        /// MaxAgeDays; this session's folder stays, and so does a scan whose model has not reached the server
        /// (SessionFolders.NotUploadedMarker). Each scan's files used to stay on the device for good, unmarked: before it
        /// deletes anything, the first prune marks those that hold a model (SessionFolders.MarkEarlierCopies).
        /// </summary>
        private static void PruneSessionFolders(string currentSession)
        {
            try
            {
                var problems = new List<string>();
                List<string> deleted = SessionFolders.Prune(SessionsRoot, currentSession, DateTime.UtcNow, problems);
                if (deleted.Count > 0) Debug.Log("[scan] deleted the folders of " + deleted.Count + " older scans on the device: " + string.Join(", ", deleted));
                foreach (string problem in problems) Debug.LogWarning("[scan] pruning the older scans' folders on the device: " + problem);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the older scans' folders on the device could not be listed: " + e.Message);
            }
        }

        /// <summary>
        /// An upload of the session's scan succeeded: its folder loses the not-uploaded mark, so it goes in time like any
        /// other scan's, and leaves the phone's backups (<see cref="SetBackup"/>).
        /// </summary>
        private static void MarkUploaded(string sessionId)
        {
            try
            {
                string folder = SessionFolder(sessionId);
                SessionFolders.MarkUploaded(folder);
                SetBackup(folder);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the scan's folder on the device could not be marked as uploaded: " + e.Message);
            }
        }

        /// <summary>
        /// Puts a session's folder and its files out of the phone's backups once the server has the scan, and back in while
        /// the folder holds the only copy (SessionFolders.SetBackup). An iPhone backs up Documents, where the persistent data
        /// folder is, to iCloud and to the computer it syncs with; no other device backs the folder up.
        /// </summary>
        private static void SetBackup(string sessionFolder)
        {
#if UNITY_IOS && !UNITY_EDITOR
            try
            {
                SessionFolders.SetBackup(sessionFolder, UnityEngine.iOS.Device.SetNoBackupFlag, UnityEngine.iOS.Device.ResetNoBackupFlag);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the session's files could not be put in or out of the phone's backup: " + e.Message);
            }
#endif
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
            Vector2 center = plane.centerInPlaneSpace;
            return SceneDocument.PlaneFromArFoundation(plane.trackableId.ToString(), (uint)plane.classifications, pose, new Vec2(center.x, center.y),
                                                       plane.size.x, plane.size.y, boundary);
        }

        private static string Iso(DateTimeOffset time)
        {
            return time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
        }
    }
}
