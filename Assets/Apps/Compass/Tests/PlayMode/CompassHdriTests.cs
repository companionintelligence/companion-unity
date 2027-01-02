#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.XR;
using Process = System.Diagnostics.Process;
using Object = UnityEngine.Object;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    // Optional Editor captures. The ordinary tests need neither local photos nor an encoder.
    public partial class CompassScreenshotTests
    {
        private const int Fps = 30;
        private Camera _cam;
        private Material _mat;
        private Texture2D _background, _picture;
        private RenderTexture _target;
        private Quaternion _front;
        private readonly Vector3[] _corners = new Vector3[4];
        private string _name, _folder;
        private bool _movie, _opaque;
        private int _count;
        private Stream _pipe;
        private Process _encoder;
        private byte[] _tmp;
        private int _w, _h;
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Stills_Quest() => Demo("quest", CompanionDevice.Quest3, false);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Stills_Pico() => Demo("pico", CompanionDevice.Pico4Pro, false);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Stills_Aura() => Demo("aura", CompanionDevice.XrealAura, false);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Stills_Frame() => Demo("steamframe", CompanionDevice.SteamFrame, false);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Stills_Android() => Demo("android", CompanionDevice.AndroidPhone, false, 1080, 1920, 2.625f);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Stills_IPhone() => Demo("iphone", CompanionDevice.IPhone, false, 1320, 2868, 3f);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Stills_IPad() => Demo("ipad", CompanionDevice.IPhone, false, 2064, 2752, 2f);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Stills_Tablet() => Demo("tablet", CompanionDevice.AndroidPhone, false, 1600, 2560, 2f);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Video_Quest() => Demo("quest", CompanionDevice.Quest3, true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Video_Pico() => Demo("pico", CompanionDevice.Pico4Pro, true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Video_Aura() => Demo("aura", CompanionDevice.XrealAura, true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Video_Frame() => Demo("steamframe", CompanionDevice.SteamFrame, true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Video_Android() => Demo("android", CompanionDevice.AndroidPhone, true, 1080, 1920, 2.625f);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Video_IPhone() => Demo("iphone", CompanionDevice.IPhone, true, 1320, 2868, 3f);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Video_IPad() => Demo("ipad", CompanionDevice.IPhone, true, 2064, 2752, 2f);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Video_Tablet() => Demo("tablet", CompanionDevice.AndroidPhone, true, 1600, 2560, 2f);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Opaque_Stills_Pico() => Demo("pico", CompanionDevice.Pico4Pro, false, opaque: true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Opaque_Stills_Frame() => Demo("steamframe", CompanionDevice.SteamFrame, false, opaque: true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Opaque_Video_Pico() => Demo("pico", CompanionDevice.Pico4Pro, true, opaque: true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Opaque_Video_Frame() => Demo("steamframe", CompanionDevice.SteamFrame, true, opaque: true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Opaque_Stills_MacOS() => Demo("macos", CompanionDevice.MacOS, false, opaque: true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_Opaque_Video_MacOS() => Demo("macos", CompanionDevice.MacOS, true, opaque: true);

        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Moving_Aura() => Demo("aura", CompanionDevice.XrealAura, true, moving: true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Hdri_GameNight_Quest() => Demo("games", CompanionDevice.Quest3, true, moving: true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Moving_Quest() => Demo("quest", CompanionDevice.Quest3, true, moving: true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Moving_AuraVertical() => Demo("aura-vertical", CompanionDevice.XrealAura, true, moving: true, portrait: true);
        [UnityTest, Explicit, Timeout(1800000)]
        public IEnumerator Moving_QuestVertical() => Demo("quest-vertical", CompanionDevice.Quest3, true, moving: true, portrait: true);

        // Local fixture data only. The actual layer controllers parse, project and select each report.
        private IEnumerator GameNight()
        {
            Scene("games_room", 68f);
            yield return Press("I face north");
            var site = _app.Session.DevicePosition.Value;
            var frame = new EnuFrame(site.LatitudeDeg, site.LongitudeDeg);
            Place Saved(string id, string name, double bearing, double metres, string note)
            {
                double radians = bearing * Math.PI / 180;
                var point = frame.ToGeodetic(Math.Sin(radians) * metres, Math.Cos(radians) * metres, 0);
                return new Place("ciserver_place_" + id, name, PlaceSource.Memory, PlaceCategories.Memories,
                    point.LatitudeDeg, point.LongitudeDeg) { Description = note };
            }
            _app.Filters.SetRadius(5);
            _app.Feed.Put("Game night", new List<Place> {
                Saved("arcade", "Maple Arcade", -12, 810, "Saturday afternoon. Bring tokens."),
                Saved("club", "Puzzle Club", 9, 240, "Friday at six. Bring the blue puzzle."),
                Saved("shop", "Game Shop", 37, 540, "Collect the expansion on Thursday."),
                Saved("cafe", "Corner Café", -41, 380, "Meet by the window.")
            });
            yield return new WaitForSecondsRealtime(.65f);
            yield return Shot("room", 3.5f, true, -12, 3, 0, 62);
            yield return Press("Show places");
            yield return Shot("places", 6.5f, false, -37, 25, 15, 72);
            var pins = Object.FindObjectsByType<PlaceLabel>(FindObjectsSortMode.None);
            PinDrag Pin(string id) => pins.First(p => p.Place.Id == "ciserver_place_" + id).Card.GetComponentInChildren<PinDrag>();
            var from = Pin("arcade");
            var pointer = new PointerEventData(EventSystem.current) { pointerId = 11 };
            pointer.pointerCurrentRaycast = new RaycastResult { gameObject = from.gameObject };
            ExecuteEvents.Execute(from.gameObject, pointer, ExecuteEvents.beginDragHandler);
            yield return Shot("hold", 2, false, 25, -11, 12, 65);
            pointer.pointerCurrentRaycast = new RaycastResult { gameObject = Pin("club").gameObject };
            ExecuteEvents.Execute(from.gameObject, pointer, ExecuteEvents.dragHandler);
            Assert.IsNull(_app.Selected);
            yield return Shot("preview", 2, false, -11, 9, 12, 65);
            ExecuteEvents.Execute(from.gameObject, pointer, ExecuteEvents.endDragHandler);
            Assert.AreEqual("ciserver_place_club", _app.Selected.Id);
            Assert.AreEqual(PlaceSource.Memory, _app.Selected.Source);
            yield return Shot("selected", 4.5f, true, 0, -1);
            Assert.IsNull(Find("Walk"), "No public routing for private places");
            yield return Press("Details");
            Assert.IsNull(Find("Walk"), "Details must not offer a route for a saved place");
            StringAssert.Contains("blue puzzle", Body());
            yield return Shot("plan", 5, true, -1, 0);
            yield return Press("Back");
            yield return Press("Show bearing");
            yield return Until(() => _app.Arrow.IsShown, 5, "Guide arrow");
            yield return Shot("guide", 6, false, -18, 9, 14, 67, true);
            Assert.AreEqual("ciserver_place_club", _app.Selected.Id);
        }

        private IEnumerator MovingStory()
        {
            yield return Press("I face north");
            var rig = CompanionRig.Instance;
            var layers = _app.Layers;
            var epoch = new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);
            var clock = epoch;
            var site = _app.Session.DevicePosition.Value;
            var frame = new EnuFrame(site.LatitudeDeg, site.LongitudeDeg);
            layers.UtcNow = () => clock;

            yield return Press("Show places");
            Assert.IsTrue(_app.Ui.Minimised);
            Scene("buikslotermeerplein", 134);
            foreach (var kind in new[] { LayerKind.Buses, LayerKind.Trains, LayerKind.Aircraft, LayerKind.Satellites })
            {
                bool orbit = kind == LayerKind.Satellites, plane = kind == LayerKind.Aircraft;
                bool rail = kind == LayerKind.Trains;
                clock = epoch;
                layers.Read = (url, limit, token) =>
                {
                    if (orbit) return System.Threading.Tasks.Task.FromResult(CompassSearchFilterTests.SampleCatalogue);
                    bool moved = clock != epoch;
                    double x = plane ? (moved ? 580 : -670) : rail ? (moved ? 130 : 260) : (moved ? -20 : -86);
                    double y = plane ? (moved ? 3800 : 4800) : rail ? (moved ? 707 : 863) : (moved ? 286 : 350);
                    var point = frame.ToGeodetic(x, y, 0);
                    var stamp = new DateTimeOffset(clock).ToUnixTimeSeconds();
                    string lat = point.LatitudeDeg.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    string lon = point.LongitudeDeg.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    string data = plane
                        ? "{\"now\":" + stamp + ",\"aircraft\":[{\"hex\":\"ab5412\",\"flight\":\"KL 614\",\"lat\":" + lat +
                          ",\"lon\":" + lon + ",\"seen_pos\":0,\"alt_geom\":" + (moved ? 5010 : 5400) + "}]}"
                        : "{\"entity\":[{\"id\":\"42\",\"vehicle\":{\"timestamp\":" + stamp + ",\"trip\":{\"routeId\":\"" +
                          (rail ? "M52" : "35") + "\"},\"position\":{\"latitude\":" + lat + ",\"longitude\":" + lon + "}}}]}";
                    return System.Threading.Tasks.Task.FromResult(data);
                };
                if (orbit) { Scene("night", 94); layers.Toggle(kind); }
                else layers.Connect(kind, "https://agency.example/" + kind);
                yield return Until(() => layers.Targets.Count == 1, 10f, "moving " + kind);
                var first = layers.Targets.Single();
                float start = Mathf.DeltaAngle(0, (float)first.Azimuth);
                for (int j = 0; j < 150; j++)
                {
                    float t = j / 149f;
                    if (orbit) clock = epoch.AddSeconds(t * 21);
                    else if (j >= 30) clock = epoch.AddSeconds(31 + (j - 30) / 30.0);
                    float yaw = start + Mathf.SmoothStep(rail || orbit ? 7 : -7, rail || orbit ? -7 : 9, t);
                    float pitch = -(float)first.Elevation + (plane ? -3 : 0) + Mathf.Sin(t * Mathf.PI * 2) * 1.5f;
                    rig.Head.rotation = _front * Quaternion.Euler(pitch, yaw, 0);
                    yield return null;
                    if (j == 30)
                    {
                        var button = GameObject.Find("Compass layer").GetComponentInChildren<UnityEngine.UI.Button>();
                        Assert.IsTrue(button.targetGraphic.raycastTarget);
                        yield return Press(button);
                    }
                    if (j >= 30) Assert.AreEqual(first.Id, layers.Tracked?.Id);
                    View(yaw, pitch, _h > _w ? 56 : 41, false);
                    _picture.GetRawTextureData<byte>().CopyTo(_tmp);
                    _pipe.Write(_tmp, 0, _tmp.Length);
                    _count++;
                }
                Assert.AreNotEqual(first.Azimuth, layers.Tracked.Value.Azimuth);
                Debug.Log($"[Track] {_name} {first.Name} {first.Azimuth:F2} to {layers.Tracked.Value.Azimuth:F2}");
                layers.Toggle(kind);
                Assert.IsNull(layers.Tracked);
                _app.Ui.Minimised = false;
                yield return null;
                _app.Ui.Minimised = true;
            }
        }

        private IEnumerator Demo(string name, CompanionDevice device, bool movie, int width = 0, int height = 0, float dp = 1,
                                 bool opaque = false, bool moving = false, bool portrait = false)
        {
            if ((!opaque && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("COMPASS_HDR_DIR"))) ||
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DirectoryVariable)))
                Assert.Ignore("See tools/compass-hdri.md to set up the local capture directories.");
            _name = name;
            _movie = movie;
            _opaque = opaque;
            _folder = Path.Combine(Environment.GetEnvironmentVariable(DirectoryVariable), opaque ? "opaque" : "public", _name);
            Directory.CreateDirectory(_folder);
            _count = 0;
            Assert.IsFalse(File.Exists(Path.Combine(_folder, movie ? "walkthrough.mp4" : "01-explore.png")),
                           "Choose a new capture directory");
            if (width != 0)
            {
                float factor = _movie ? Mathf.Min(1f, 1080f / width) : 1f;
                width = Mathf.RoundToInt(width * factor / 2) * 2;
                height = Mathf.RoundToInt(height * factor / 2) * 2;
                _captureScreen = new ScreenTestSurface(width, height, dp * factor);
            }
            else
            {
                _captureScreen = null;
                width = _movie ? 1920 : 2560;
                height = _movie ? 1080 : 1440;
            }
            if (portrait) (width, height) = (height, width);
            _w = width;
            _h = height;
            Debug.Log("[HDRI] " + _name + " profile " + device + " " + width + "x" + height + " movie " + _movie);
            if (moving) yield return StartCompass(device, memoryAddress: false, seedPosition: true);
            else yield return StartCompassSignedOut(device, seedPosition: _captureScreen != null || device == CompanionDevice.MacOS);
            Transform head = CompanionRig.Instance.Head;
            // Only this test drives the camera during capture. An attached simulator
            // may otherwise supply another pose between successive video frames.
            if (head.TryGetComponent<TrackedPoseDriver>(out var tracking))
                tracking.enabled = false;
            _front = Quaternion.LookRotation(Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized, Vector3.up);
            if (_surface == null)
            {
                _cam = new GameObject("View through headset").AddComponent<Camera>();
                _cam.enabled = false;
                _target = new RenderTexture(width, height, 24) { antiAliasing = _movie ? 2 : 4 };
                _target.Create();
                _cam.targetTexture = _target;
                _cam.nearClipPlane = .05f;
                _cam.farClipPlane = 200f;
            }
            else
            {
                _cam = CompanionRig.Instance.Camera;
                _target = _surface.Texture;
            }
            if (_opaque)
            {
                // Frame and the desktop use an opaque dark green background. A missing camera provider on
                // a headset that requests transparent black leaves a black background.
                _cam.backgroundColor = device == CompanionDevice.Pico4Pro ? Color.black : UiTheme.Hex(0x101917);
            }
            else
            {
                var sky = _cam.gameObject.AddComponent<Skybox>();
                var shader = Shader.Find("Hidden/Compass/HdriCamera");
                Assert.IsNotNull(shader);
                _mat = new Material(shader);
                sky.material = _mat;
                _background = new Texture2D(4096, 2048, TextureFormat.RGB24, false, false) { wrapModeU = TextureWrapMode.Repeat,
                                                                                             wrapModeV = TextureWrapMode.Clamp };
            }
            _picture = new Texture2D(width, height, TextureFormat.RGB24, false);
            if (_movie)
                BeginVideo();
            yield return name == "games" ? GameNight() : moving ? MovingStory() : Story();
        }

        // The Unity runner can stop a parent iterator without executing its finally
        // when a nested IEnumerator fails. Always close the encoder from TearDown.
        private void FinishCapture()
        {
            try
            {
                FinishVideo();
            }
            finally
            {
                if (_cam != null && _surface == null)
                {
                    _cam.targetTexture = null;
                    Object.Destroy(_cam.gameObject);
                }
                if (_target != null && _surface == null)
                {
                    _target.Release();
                    Object.Destroy(_target);
                }
                if (_background != null)
                    Object.Destroy(_background);
                if (_picture != null)
                    Object.Destroy(_picture);
                if (_mat != null)
                    Object.Destroy(_mat);
                _captureScreen = null;
                _cam = null;
                _target = null;
                _background = null;
                _picture = null;
                _mat = null;
            }
        }

        private void Scene(string name, float az)
        {
            if (_opaque)
                return;
            byte[] pixels = File.ReadAllBytes(Path.Combine(Environment.GetEnvironmentVariable("COMPASS_HDR_DIR"), name + ".rgb"));
            Assert.AreEqual(4096 * 2048 * 3, pixels.Length, "Expected a 4096×2048 RGB8 panorama");
            _background.LoadRawTextureData(pixels);
            _background.Apply(false);
            _mat.mainTexture = _background;
            _mat.SetFloat("_Heading", az - _front.eulerAngles.y);
        }

        private void View(float pan, float pitch, float vfov, bool panel)
        {
            Transform head = CompanionRig.Instance.Head;
            var rig = CompanionRig.Instance;
            if ((rig.Fallback != null && (rig.Fallback.enabled || rig.Fallback.Current == PhoneTrackingFallback.Mode.ThreeDof)) ||
                (rig.CameraManager != null && rig.CameraManager.enabled) || head.Find("Camera Image") != null)
                Assert.Fail("The simulated shot cannot contain a live camera image.");
            var look = _front;
            if (panel)
            {
                // The world card follows turns. After a pan its bearing can differ from the
                // opening heading, even on a phone. Turn the camera back towards the card.
                Vector3 direction = _app.Ui.Panel.transform.position - head.position;
                if (_surface != null)
                    direction = Vector3.ProjectOnPlane(direction, Vector3.up);
                look = Quaternion.LookRotation(direction, Vector3.up);
            }
            if (_surface == null)
                _cam.transform.position = head.position;
            _cam.transform.rotation = look * Quaternion.Euler(pitch, pan, 0);
            _cam.fieldOfView = _surface != null ? 78f : vfov;
            _cam.clearFlags = _opaque ? CameraClearFlags.SolidColor : CameraClearFlags.Skybox;
            Canvas.ForceUpdateCanvases();
            if (panel)
            {
                _app.Ui.Panel.Card.GetWorldCorners(_corners);
                foreach (Vector3 corner in _corners)
                {
                    Vector3 point = _cam.WorldToViewportPoint(corner);
                    if (point.z <= 0 || point.x < 0 || point.x > 1 || point.y < 0 || point.y > 1)
                        Assert.Fail($"Clipped {_name} panel at frame {_count}, viewport corner {point}, head {head.position}, panel {_app.Ui.Panel.transform.position}, world {corner}");
                }
            }
            _cam.Render();
            var prev = RenderTexture.active;
            try
            {
                RenderTexture.active = _target;
                _picture.ReadPixels(new Rect(0, 0, _w, _h), 0, 0, false);
            }
            finally
            {
                RenderTexture.active = prev;
            }
        }
        // The motion path uses the same camera, projected labels and controls as still capture.

        private IEnumerator Shot(string id, float seconds, bool panel = true, float start = -3, float end = 2, float pitch = 0,
                                 float fov = 42f, bool turnHead = false)
        {
            if (FieldStory)
            {
                Debug.Log($"[FieldStory] {id} frame {_count}");
                // Scene changes are cuts between separate locations, never motion inferred from one panorama.
                if (id == "02-home") Scene("symmetrical_garden_02", 0);
                if (id == "11-left") Scene("garden_lawn", 144);
                if (id == "16-return") Scene("pavilion", 107);
                if (id == "01-explore") seconds = 7;
                if (id == "01c-card" || id == "01d-details" || id == "17-arrival") seconds = 5;
            }
            yield return new WaitForSecondsRealtime(0.20f);
            bool Ready() => Mathf.Abs(CompanionRig.Instance.Head.position.y - _app.Ui.Panel.transform.position.y -
                                        _app.Ui.Panel.drop) < .06f;
            int frames = _movie ? Mathf.RoundToInt(seconds * Fps) : 1;
            for (int j = 0; j < frames; j++)
            {
                // The XR origin may switch between floor and eye height even mid-shot.
                if (panel && !Ready())
                    yield return Until(Ready, 5, "Panel height");
                float t = _movie ? (float)j / (frames - 1) : 0.5f;
                float pan = Mathf.Lerp(start, end, Mathf.SmoothStep(0, 1, t));
                if (turnHead)
                {
                    // Drive the tracked viewer as well as the render camera so the real turn cue follows the pan.
                    var head = CompanionRig.Instance.Head;
                    head.rotation = _front * Quaternion.Euler(pitch, pan, 0);
                    yield return null;
                    if (_app.Ui.Panel.drop > 0f)
                    {
                        // Require room for both the half-width of the guide and that of the return button.
                        var button = _app.Ui.Chip.transform.position - head.position;
                        var flat = Vector3.ProjectOnPlane(button, Vector3.up);
                        Assert.Greater(Vector3.SignedAngle(Vector3.ProjectOnPlane(head.forward, Vector3.up), flat, Vector3.up),
                            18f, "The menu must not slide across the guide mid-turn.");
                    }
                }
                View(pan, pitch + Mathf.Sin(t * 2f * Mathf.PI) * .55f, fov, panel);
                if (_movie)
                {
                    // Feed rendered frames to the encoder without saving a directory of raw images.
                    _picture.GetRawTextureData<byte>().CopyTo(_tmp);
                    _pipe.Write(_tmp, 0, _tmp.Length);
                    _count++;
                    if (j % 6 == 0)
                        yield return null;
                }
                else
                {
                    File.WriteAllBytes(Path.Combine(_folder, id + ".png"), _picture.EncodeToPNG());
                }
            }
            Debug.Log("[HDRI] " + _name + " " + id + " " + Title() + " " + _count);
        }
        // ffmpeg receives RGB rows bottom first. The vflip converts Unity coordinates to video coordinates.

        private void BeginVideo()
        {
            var executable = Environment.GetEnvironmentVariable("COMPASS_FFMPEG") ?? "ffmpeg";
            var codec = Application.platform == RuntimePlatform.OSXEditor ? "h264_videotoolbox" : "libx264";
            var process = new Process { StartInfo = new System.Diagnostics.ProcessStartInfo {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, WorkingDirectory = _folder,
                FileName = executable,
                Arguments =
                    $"-filter_threads 2 -threads 2 -loglevel error -n -f rawvideo -pixel_format rgb24 -video_size {_w}x{_h} -framerate {Fps} -i pipe:0 -vf vflip,format=yuv420p -c:v {codec} -b:v 14M -movflags +faststart -an walkthrough.mp4"
            } };
            try
            {
                process.Start();
                _encoder = process;
                _pipe = _encoder.StandardInput.BaseStream;
                _tmp = new byte[_w * _h * 3];
            }
            catch
            {
                process.Dispose();
                _encoder = null;
                throw;
            }
        }

        private void FinishVideo()
        {
            if (_encoder == null)
                return;
            try
            {
                _pipe.Close();
                if (!_encoder.WaitForExit(30000))
                {
                    _encoder.Kill();
                    Assert.Fail("Video encoder did not finish within 30 seconds.");
                }
                Assert.AreEqual(0, _encoder.ExitCode, "Video encoding failed");
            }
            finally
            {
                _encoder.Dispose();
                _encoder = null;
                _pipe = null;
                _tmp = null;
            }
        }

        private void PutPlaces()
        {
            var frame = new EnuFrame(Palace.LatitudeDeg, Palace.LongitudeDeg);
            Place At(string id, string label, string kind, float degrees, float distance, string caption)
            {
                GeoPoint p =
                    frame.ToGeodetic(Math.Sin(degrees * Math.PI / 180) * distance, Math.Cos(degrees * Math.PI / 180) * distance, 0);
                var place = new Place(id, label, PlaceSource.OpenStreetMap, kind, p.LatitudeDeg, p.LongitudeDeg) { Description = caption };
                if (WalkFilm && id == "osm_node_402")
                {
                    place.Address = "12 Garden Walk";
                    place.OpeningHours = "Mo-Su 08:00-18:00";
                    place.Wheelchair = "yes";
                    place.Fee = "no";
                }
                return place;
            }
            _app.Feed.Put("Garden walk", new List<Place> {
                At("osm_node_402", "Rose Garden", PlaceCategories.Parks, 8, 42, "Terraced gardens"),
                At("osm_node_403", "Garden Pavilion", PlaceCategories.Buildings, _surface == null ? -23 : -41, 112, "Visitor information"),
                At("osm_node_404", "Water Garden", PlaceCategories.Lakes, _surface == null ? 24 : 43, 270, "Lily pond and footbridge"),
                At("osm_node_401", "Picnic Lawn", PlaceCategories.Parks, -9, 22, "Picnic area"),
                At("osm_node_405", "East Arcade", PlaceCategories.History, 65, 410, "Stone colonnade"),
                At("osm_node_406", "Hilltop Lookout", PlaceCategories.Mountains, -58, 930, "Panoramic viewpoint"),
                At("osm_node_407", "South Gate", PlaceCategories.Buildings, 157, 147, "Park entrance")
            });
        }
        private IEnumerator Coordinate(string shot, string value)
        {
            foreach (char c in value)
            {
                yield return Press(c == '-' ? "+/−" : c.ToString());
                if (_movie) yield return Shot(shot + "-digit", .23f, true, 0, 0);
            }
            yield return Shot(shot, 1.4f, true, 0, 0);
        }

        // Follow actual buttons and wait for the application to resolve the fake Portal and Memory.

        private bool FieldStory => WalkFilm && Environment.GetEnvironmentVariable("COMPASS_FIELD_STORY") == "1";
        private bool WalkFilm => _app.Ui.Headset && _app.SeesSurroundings && Environment.GetEnvironmentVariable("COMPASS_WALK") == "1";

        // A synthetic 147 m walk. Only the network reply and the tracking inputs are simulated.
        private IEnumerator WalkStory()
        {
            const string fixture = @"{""trip"":{""legs"":[{""shape"":""gxhbgA~_tphFoU??b^ob@?"",""summary"":{""time"":116},""maneuvers"":[{""type"":1,""instruction"":""Walk north on Garden Walk."",""travel_mode"":""pedestrian"",""begin_shape_index"":0,""end_shape_index"":1},{""type"":15,""instruction"":""Turn left on Rose Lane."",""travel_mode"":""pedestrian"",""begin_shape_index"":1,""end_shape_index"":2},{""type"":10,""instruction"":""Turn right on Pavilion Path."",""travel_mode"":""pedestrian"",""begin_shape_index"":2,""end_shape_index"":3},{""type"":4,""instruction"":""Arrive at Garden Pavilion."",""travel_mode"":""pedestrian"",""begin_shape_index"":3,""end_shape_index"":3}]}]}}";
            int requests = 0;
            _app.Walks.Fetch = (from, to, token) => System.Threading.Tasks.Task.FromResult(++requests == 1 ? "{}" : fixture);
            yield return Press(ListButtons().First(b => b.name.StartsWith("Garden Pavilion", StringComparison.Ordinal)));
            Assert.AreEqual("osm_node_403", _app.Selected.Id);
            yield return Shot("05-pavilion", 2.6f, true, 1, 0);
            yield return Press("Walk");
            Assert.AreEqual(0, requests);
            yield return Shot("06-consent", 4, true, 0, 1);
            yield return Press("Get route");
            yield return Shot("07-retry", 3, true, 1, 0);
            yield return Press("Retry");
            yield return Shot("08-route", 5, true, 0, -1);
            yield return Press("Start walk");
            var route = _app.Arrow.Route;
            Assert.NotNull(route);
            var head = CompanionRig.Instance.Head;
            var initial = head.rotation;
            _app.Session.rememberManualPosition = false;
            IEnumerator Move(double lat, double lon)
            {
                _app.Session.SetManualPosition(new GeoPoint(lat, lon), 4);
                yield return new WaitForSecondsRealtime(.28f);
            }
            try
            {
                yield return Shot("09-walk", 3, false, -9, 0, 14, 64, true);
                yield return Move(37.80316, -122.4484);
                Assert.AreEqual(0, route.Step);
                yield return Shot("10-approach", 2, false, 0, 1, 14, 64, true);
                yield return Move(37.80326, -122.4484);
                Assert.AreEqual(1, route.Step);
                yield return Shot("11-left", 4, false, 0, -90, 14, 64, true);
                yield return Move(37.80326, -122.44873);
                yield return Shot("12-west", 2.4f, false, -90, -88, 14, 64, true);
                yield return Move(37.80326, -122.448898);
                Assert.AreEqual(2, route.Step);
                yield return Shot("13-right", 4, false, -90, 0, 14, 64, true);
                yield return Move(37.80326, -122.44926);
                Assert.AreEqual(WalkingRoute.Status.OffPath, route.State);
                yield return Shot("14-off", 2.6f, false, 0, 2, 14, 64, true);
                head.rotation = initial;
                yield return Press(_app.Ui.Chip.Button);
                yield return Shot("15-resume", 3, true, 0, 1);
                yield return Press("Resume");
                yield return Move(37.80348, -122.448898);
                Assert.AreEqual(WalkingRoute.Status.Walking, route.State);
                yield return Shot("16-return", 2.6f, false, -4, 3, 14, 64, true);
                yield return Move(37.803828, -122.448898);
                Assert.AreEqual(WalkingRoute.Status.Arrived, route.State);
                yield return Shot("17-arrival", 3, false, 3, 0, 14, 64, true);
                head.rotation = initial;
                yield return Press(_app.Ui.Chip.Button);
                yield return Shot("18-finish", 2.5f, true, 0, 0);
                yield return Press("Finish");
                Assert.IsNull(_app.Selected);
                Assert.IsNull(_app.Arrow.Route);
                Assert.AreEqual(2, requests);
                yield return Shot("19-explore", 3, false, -2, 12, 6, 64);
            }
            finally { head.rotation = initial; }
        }

        private IEnumerator Story()
        {
            if (FieldStory) Scene("games_room", 70f);
            else Scene("symmetrical_garden_02", 180f);
            bool desktop = _name == "macos";
            if (!desktop)
            {
                if (_app.Ui.Headset)
                {
                    Assert.IsFalse(_app.Session.Estimate.HasPosition, "start without a stored fix");
                    if (FieldStory) yield return Shot("00-room", 4, true, -16, 0, 0, 65);
                    yield return Shot("00-start", 2.8f, true, -1, 0);
                    yield return Press("Enter coordinates");
                    yield return Coordinate("00-latitude", "37.8029");
                    yield return Press("Next");
                    yield return Coordinate("00-longitude", "-122.4484");
                    yield return Press("Set");
                    yield return Until(() => _app.Session.DevicePosition.HasValue, 5, "Manual position");
                    Assert.Less(Geodesy.HaversineDistanceM(_app.Session.DevicePosition.Value, Palace), 1.0);
                    yield return Until(() => ListButtons().Any(b => b.name == "I face north"), 6, "North step");
                    yield return Shot("00-align", 2.4f, true, -1, 1);
                }
                else yield return Press("Aim at a place");
                yield return Press("I face north");
            }
            Assert.IsTrue(_app.Session.Estimate.HasYaw, "The simulated north alignment did not take effect.");
            _app.Filters.SetRadius(5);
            PutPlaces();
            yield return new WaitForSecondsRealtime(.65f);
            if (_app.Ui.Headset)
            {
                yield return Shot("02-home", 2.7f, true, 2, 0);
                yield return Press("Show places");
            }
            else yield return Press(_app.Ui.MinimiseButton);
            yield return Shot("01-explore", 5, false, -29, 25, 7, 66);
            if (_app.Ui.Headset)
            {
                var pins = Object.FindObjectsByType<PlaceLabel>(FindObjectsSortMode.None);
                PinDrag Pin(string id) => pins.First(pin => pin.Place.Id == id).Card.GetComponentInChildren<PinDrag>();
                var lawn = Pin("osm_node_401");
                var garden = Pin("osm_node_402");
                var pointer = new PointerEventData(EventSystem.current) { pointerId = 10 };
                pointer.pointerCurrentRaycast = new RaycastResult { gameObject = lawn.gameObject };
                ExecuteEvents.Execute(lawn.gameObject, pointer, ExecuteEvents.beginDragHandler);
                yield return Shot("01a-hold", 1.4f, false, -12, -7, 6, 53);
                pointer.pointerCurrentRaycast = new RaycastResult { gameObject = garden.gameObject };
                ExecuteEvents.Execute(lawn.gameObject, pointer, ExecuteEvents.dragHandler);
                Assert.IsNull(_app.Selected);
                yield return Shot("01b-preview", 1.8f, false, -7, 9, 6, 53);
                ExecuteEvents.Execute(lawn.gameObject, pointer, ExecuteEvents.endDragHandler);
                Assert.AreEqual("osm_node_402", _app.Selected.Id);
                yield return Shot("01c-card", 2.8f, true, 0, 1);
                yield return Press("Details");
                yield return Shot("01d-details", WalkFilm ? 4f : 2.8f, true, 0, -1);
                if (WalkFilm)
                {
                    yield return Press("More");
                    yield return Shot("01d-location", 2.7f, true, -1, 0);
                }
                yield return Press("Back");
                yield return Press("Nearby");
                yield return Shot("01e-nearby", 2.4f, true, 0, 1);
                yield return Press(ListButtons().First(b => b.name.StartsWith("Picnic Lawn", StringComparison.Ordinal)));
                Assert.AreEqual("osm_node_401", _app.Selected.Id);
                yield return Shot("01f-compare", 2.5f, true, 0, 0);
                yield return Press("Back");
                Assert.IsTrue(_app.Ui.Minimised);
                Assert.IsNull(_app.Selected);
                yield return Press("Search");
            }
            else
            {
                yield return Press(_app.Ui.Chip.Button);
                yield return Shot("02-home", 2.2f, true, 2, 0);
                yield return Press("Search");
                yield return Press("Letters");
            }
            foreach (string letter in new[] { "G", "A", "R", "D", "E", "N" })
            {
                yield return Press(letter);
                if (_movie)
                    yield return Shot("key-" + letter, .35f, true, 0, 0);
            }
            if (!_movie)
                yield return Shot("03-keyboard", 2);
            yield return Press("Find");
            yield return Until(() => ListButtons().Any(b => b.name.StartsWith("Rose Garden", StringComparison.Ordinal)), 8,
                               "Garden results");
            yield return Shot("04-results", 3.1f, true, 0, 2);
            if (WalkFilm)
            {
                yield return WalkStory();
                yield break;
            }
            yield return Press(ListButtons().First(b => b.name.StartsWith("Rose Garden", StringComparison.Ordinal)));
            Assert.AreEqual("osm_node_402", _app.Selected.Id);
            yield return Shot("05-place", 2.6f, true, 2, -1);
            if (_app.Ui.Headset) yield return Press("Show bearing");
            else yield return Press(_app.Ui.MinimiseButton);
            yield return Until(() => _app.Arrow.IsShown, 5, "Guide arrow");
            if (_app.Ui.Headset && _movie)
            {
                var head = CompanionRig.Instance.Head;
                var initial = head.rotation;
                try
                {
                    yield return Shot("06-guide", 3.6f, false, -12, 28, 14, 64, true);
                    Assert.Less(_app.Arrow.TurnDeg, -12f, "Rose Garden should now be to the left.");
                    yield return Shot("06-return", 2.7f, false, 28, 8, 14, 64, true);
                    yield return Shot("06-ahead", 1.6f, false, 8, 8, 14, 64, true);
                    Assert.Less(Mathf.Abs(_app.Arrow.TurnDeg), 6f);
                    Assert.AreEqual("osm_node_402", _app.Arrow.Target.Id);
                }
                finally { head.rotation = initial; }
            }
            else yield return Shot("06-guide", 4.2f, false, 24, -10, 14, 64);
            yield return Press(_app.Ui.Chip.Button);
            yield return Press("Clear");
            yield return Press("Back");
            if (Environment.GetEnvironmentVariable("COMPASS_EXPLORE_ONLY") == "1")
            {
                Assert.IsNull(_app.Selected);
                yield return Shot("06-cleared", 1.6f, true, 0, 0);
                yield break;
            }
            yield return Press("Filters");
            yield return Press("Categories");
            yield return Press("Parks");
            Assert.IsFalse(_app.Filters.ShowsCategory(PlaceCategories.Parks));
            yield return Shot("07-categories", 2.7f, true, -1, 1);
            yield return Press("All");
            Assert.IsTrue(_app.Filters.ShowsCategory(PlaceCategories.Parks));
            yield return Press("Back");
            yield return Press("Back");
            if (desktop)
            {
                yield return Press("Position");
                yield return Shot("08-position", 2.1f, true, 1, 0);
                yield return Press("Move 10 m east");
                yield return Shot("09-nudge", 2.2f, true, 0, 1);
                yield return Press("Back");
            }
            else if (_name == "steamframe" || (_name == "pico" && _opaque))
            {
                yield return Press("Position");
                yield return Shot("08-position", 2.1f, true, 1, 0);
                var entry = (RectTransform)_app.Ui.Actions.Find("Enter coordinates");
                Assert.GreaterOrEqual(entry.rect.width, 300f, "Space for the controller keypad action");
                yield return Press("Enter coordinates");
                yield return Press("3");
                yield return Press("7");
                yield return Shot("09-coordinates", 2.2f, true, 0, 1);
                yield return Press("Cancel");
                yield return Press("Back");
            }
            else
            {
                yield return Press("Aim at a place");
                yield return Shot("08-landmarks", 2.1f, true, 1, 0);
                yield return Press(ListButtons()[0]);
                if (_app.Ui.Headset)
                {
                    Assert.IsTrue(_app.Ui.Reticle.gameObject.activeInHierarchy);
                    yield return Shot("09-alignment", 2.2f, true, 0, 1, -7, 50);
                }
                else yield return Shot("09-alignment", 2.2f, true, 0, 1);
                yield return Press("Cancel");
            }
            // The city scene replaces the park fixture. Both use the harness location so the
            // simulated activity timeline and trail remain in range.
            Scene("buikslotermeerplein", 266f);
            var downtown = new EnuFrame(Palace.LatitudeDeg, Palace.LongitudeDeg);
            var court = downtown.ToGeodetic(-24, 29, 0);
            var gate = downtown.ToGeodetic(62, 85, 0);
            _app.Feed.Put(
                "Garden walk",
                new List<Place> { new Place("osm_node_601", "Market Square", PlaceSource.OpenStreetMap, PlaceCategories.History,
                                            court.LatitudeDeg, court.LongitudeDeg) { Description = "Town square" },
                                  new Place("osm_node_602", "Public Library", PlaceSource.OpenStreetMap, PlaceCategories.Buildings,
                                            gate.LatitudeDeg, gate.LongitudeDeg) { Description = "Reading room" } });
            yield return Press("Settings");
            if (_app.Ui.Headset) yield return Shot("09-account", 3.2f, true, 0, 1);
            yield return Press("Companion Account");
            bool mirror = _surface == null && !desktop;
            yield return Until(() => _app.Ui.Lead.text.Length > 0 && (mirror || _app.AccountPage.Qr != null), 8, "Login code");
            if (mirror)
                yield return Press("QR for cast");
            Assert.IsNotNull(_app.Ui.Picture.texture);
            yield return Shot("10-login", 2.5f, true, 0, -1);
            _server.PinsAndKindsInHistoryScope = true;
            _portalLists.ListsTheMemory = true;
            _portal.Approve();
            yield return Until(() => _app.Portal.State == CompassPortal.MemoryState.Found && _app.Memory.UsesPortalSignIn, 10,
                               "Portal and Memory");
            yield return Shot("11-connected", 2.1f, true, -1, 0);
            yield return Press("Back");
            yield return Press("Back");
            yield return Press("History");
            yield return Until(() => ListButtons().Count > 0, 8, "History");
            yield return Shot("12-history", 2.6f, true, 0, 1);
            yield return Press(ListButtons()[0]);
            yield return Until(() => ListButtons().Count > 0, 8, "Events");
            yield return Shot("13-events", 2.9f, true, 1, -1);
            yield return Press("Trail of the day");
            yield return Until(() => _app.History.Ribbon.IsShown, 8, "Trail");
            yield return Press(_app.Ui.MinimiseButton);
            yield return Shot("14-trail", 4.9f, false, 54, 88, 18, 68);
        }
    }
}
#endif
