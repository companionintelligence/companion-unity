using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using Companion.AI;
using Companion.AI.Avatar;
using Companion.AI.Json;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Companion.Avatar
{
    internal static class MuseumRoute
    {
        internal const string Museum = "Assets/Apps/Avatar/Scenes/ComputerMuseum.unity";
        internal const string Avatar = "Assets/Apps/Avatar/Scenes/Avatar.unity";
        static AsyncOperation loading;

        /// <summary>The museum was opened from Avatar's Settings, so Back returns there; else it is the app's start.</summary>
        internal static bool FromAvatar { get; private set; }

        internal static bool Loading => loading != null && !loading.isDone;

        public static bool Available(string path)
        {
#if UNITY_EDITOR
            return UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEditor.SceneAsset>(path) != null;
#else
            return SceneUtility.GetBuildIndexByScenePath(path) >= 0;
#endif
        }

        public static void Open(string path)
        {
            if (Loading || !Available(path)) return;
            FromAvatar = path == Museum;
#if UNITY_EDITOR
            loading = UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(
                path, new LoadSceneParameters(LoadSceneMode.Single));
#else
            loading = SceneManager.LoadSceneAsync(SceneUtility.GetBuildIndexByScenePath(path), LoadSceneMode.Single);
#endif
        }
    }

    // The catalogue and the four glTF displays are generated together from Companion Avatar.
    [Serializable] public class MuseumCatalogue
    {
        [Serializable] public class Topic { public string id, line; }
        [Serializable] public class Guide { public string hello; public Topic[] topics; }
        [Serializable] public class Switch { public string on, off, line; }
        [Serializable] public class Exhibit { public string id, name, label, line; public float[] at; public Switch use; }
        [Serializable] public class Room
        {
            public string id, title, label, about;
            public Guide guide;
            public Exhibit[] things;
            public string[] parts;
            public int Demo => Array.FindIndex(things, t => !string.IsNullOrEmpty(t.use?.on));
            public string Line(int i)
            {
                if (i == 0) return guide.hello.Replace("{name}", "June");
                if (i <= 4) return things[i - 1].line;
                if (i == 5) return things[Demo].use.line;
                string topic = i == 6 ? "quiz" : i == 7 ? "answer" : "story";
                return Array.Find(guide.topics, t => t.id == topic).line;
            }
        }
        public Room[] rooms;
    }

    public sealed class MuseumGuide : MonoBehaviour
    {
        public TextAsset catalogue;
        public GameObject[] rooms;
        public AudioClip[] tour;
        public Shader finishes;
        public AvatarRig june;
        public AudioSource speech;
        public bool motion = true;
        public const int ClipsPerRoom = 9;
        public int Era { get; private set; }
        public MuseumCatalogue.Room Current => manifest.rooms[Era];
        public int Selected { get; private set; } = -1;
        public bool Running { get; private set; }
        public bool Waiting { get; private set; }
        public bool LastLive { get; private set; }
        public bool LastSafety { get; private set; }
        public string Caption { get; private set; }
        public string LastQuestion { get; private set; }
        public Camera Viewer { get; private set; }
        public bool InHeadset { get; private set; }

        /// <summary>Tests only: opens the museum for a headset, in place of the build's own device. Null in apps.</summary>
        internal static bool? InHeadsetForTests;
        public bool CanAsk => !string.IsNullOrEmpty(endpoint);

        MuseumCatalogue manifest;
        readonly List<Material> paints = new List<Material>();
        readonly List<Transform> drives = new List<Transform>();
        readonly Dictionary<string, float> expression = new Dictionary<string, float>(7);
        Vector3 eye, aim;
        AvatarBodyMotion body;
        string endpoint, session;
        CancellationTokenSource cancellation;
        AudioClip generated;
        Coroutine request;
        MuseumControls controls;
        PhoneBack back;
        static readonly HttpClient Client = new HttpClient(new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false
        }) { Timeout = TimeSpan.FromSeconds(45) };

        [Serializable] class Question { public string room, session, question; }
        [Serializable] public class Reply
        {
            public bool live;
            public string model, served, answer, audio, connection;
            public bool Valid => live && served == "beta-max" && model == "qwen4:35b-a3b" &&
                connection == "hub" && !string.IsNullOrWhiteSpace(answer) &&
                answer.Length <= 320 && !LocalReplyRules.Blocks(answer, out _);

            // The bridge bypasses the model and speech worker for an urgent message.
            // JsonUtility defaults a missing bool to false. Verify all five typed fields,
            // excluding duplicate keys, audio and model attribution before showing local text.
            internal static string LocalSafety(string json)
            {
                var body = JsonNode.TryParse(json, out _);
                if (body == null || !body.IsObject || body.Count != 5 ||
                    body["live"]?.AsBool != false || body["served"]?.AsString != "local-safety" ||
                    body["model"]?.AsString != "" || body["inferenceMs"]?.AsNumber != 0) return null;
                string text = body["answer"]?.AsString;
                return !string.IsNullOrWhiteSpace(text) && text.Length <= 320 &&
                    !LocalReplyRules.Blocks(text, out _) ? text : null;
            }
        }

        public static bool PrivateBridge(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.Scheme == "http" && uri.Host == "127.0.0.1" && uri.AbsolutePath == "/museum" &&
            string.IsNullOrEmpty(uri.UserInfo + uri.Query + uri.Fragment);

        void Start()
        {
            manifest = JsonUtility.FromJson<MuseumCatalogue>(catalogue.text);
            string url = Environment.GetEnvironmentVariable("COMPANION_MUSEUM_BRIDGE");
            if ((Application.isEditor || Debug.isDebugBuild) && PrivateBridge(url)) endpoint = url;
            InHeadset = InHeadsetForTests ?? BuildIdentity.Traits.IsHeadset;
            if (InHeadset)
            {
                var origin = new GameObject("Museum XR origin");
                origin.transform.SetPositionAndRotation(new Vector3(0, 0, 2.6f), Quaternion.Euler(0, 180, 0));
                Viewer = origin.AddComponent<CompanionRig>().Camera;
            }
            else
            {
                var cameraObject = new GameObject("Museum camera") { tag = "MainCamera" };
                Viewer = cameraObject.AddComponent<Camera>();
                cameraObject.AddComponent<AudioListener>();
                Viewer.fieldOfView = 50f;
                Viewer.nearClipPlane = .025f;
                Viewer.farClipPlane = 100;
            }
            WorldUi.EnsureEventSystem();
            june.GetComponent<GazeController>().SetViewer(Viewer.transform);
            body = june.GetComponent<AvatarBodyMotion>();
            body.enabled = false; // Drive the same mixer from the museum's voice rather than the normal chat runner.
            foreach (var room in rooms) PrepareRoom(room);
            controls = gameObject.AddComponent<MuseumControls>();
            OpenRoom(0);
            if (!InHeadset) PlaceCamera(1f);
            controls.Build(this);
            back = new PhoneBack();
            body.TriggerGreeting();
        }

        void PrepareRoom(GameObject room)
        {
            // glTF stores linear per-vertex paint on the cabinets and a UV texture on each screen.
            foreach (var renderer in room.GetComponentsInChildren<MeshRenderer>(true))
            {
                var materials = renderer.sharedMaterials;
                var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                bool colors = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color);
                for (int i = 0; i < materials.Length; i++)
                {
                    var original = materials[i];
                    var paint = new Material(finishes);
                    paints.Add(paint);
                    var tex = original.HasProperty("baseColorTexture") ? original.GetTexture("baseColorTexture") : original.mainTexture;
                    if (tex) paint.mainTexture = tex;
                    paint.SetFloat("_VertexColor", colors ? 1f : 0f);
                    paint.SetFloat("_Enamel", colors ? 1f : 0f);
                    if (original.renderQueue >= 3000)
                    {
                        paint.SetInt("_ZWrite", 0);
                        paint.renderQueue = 3000;
                    }
                    materials[i] = paint;
                }
                renderer.sharedMaterials = materials;
            }
            room.SetActive(false);
        }

        public void OpenRoom(int n)
        {
            if (n < 0 || n >= rooms.Length) return;
            Stop();
            rooms[Era].SetActive(false);
            Era = n;
            rooms[n].SetActive(true);
            session = "unity-" + Guid.NewGuid().ToString("N");
            drives.Clear();
            foreach (var t in rooms[n].GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("drive_", StringComparison.Ordinal)) drives.Add(t);
            Running = false;
            ApplyMotion(0);
            LastLive = LastSafety = false;
            LastQuestion = "";
            Caption = Current.about;
            View(-1);
        }

        public void View(int index)
        {
            if (index < -1 || index >= Current.things.Length) return;
            Selected = index;
            if (InHeadset) return; // A headset always owns its pose.
            foreach (var mesh in june.GetComponentsInChildren<SkinnedMeshRenderer>()) mesh.enabled = index < 0;
            if (index < 0)
            {
                eye = new Vector3(0, 1.45f, 3.45f);
                aim = new Vector3(0, 1, -1);
                return;
            }
            var item = Current.things[index];
            // glTFast reflects X when converting glTF's right-handed coordinates.
            var p = item.at;
            bool tall = Era == 0 || item.id == "cray" || item.id == "vax";
            float span = item.id == "cray" ? 2.36f : item.id == "apple" || item.id == "vax" ? 1.8f :
                item.id == "microvax" ? 1.62f : tall ? 1.6f : item.id == "thinkpad" ? .58f : .98f;
            float height = item.id == "microvax" ? .79f : item.id == "reader" || item.id == "printer" ? .76f : 1f;
            float distance = Mathf.Min(4f, Mathf.Max(span / Mathf.Max(Viewer.aspect, .3f),
                tall ? 2.5f : item.id == "microvax" ? 1.8f : .97f) /
                (2f * Mathf.Tan(Viewer.fieldOfView * Mathf.Deg2Rad * .5f)) + (tall ? .42f : .19f));
            float yaw = (index < 2 ? 7 : 49) * (index % 2 == 0 ? -1 : 1);
            aim = new Vector3(-p[0], height, p[2]);
            eye = aim + Quaternion.Euler(0, yaw, 0) * new Vector3(0, tall ? .33f : .26f * distance, distance);
        }

        public void Play(int part)
        {
            Stop();
            LastLive = LastSafety = false;
            LastQuestion = "";
            Caption = Current.Line(part);
            speech.clip = tour[Era * ClipsPerRoom + part];
            if (speech.clip) speech.Play();
        }

        public void Demonstrate()
        {
            View(Current.Demo);
            Running = !Running;
            ApplyMotion(0);
            if (Running) Play(5);
            else Play(Current.Demo + 1);
        }

        void ApplyMotion(float dt)
        {
            foreach (var drive in drives)
            {
                string key = drive.name;
                if (key.Contains("_spin_"))
                {
                    if (Running && motion)
                        drive.Rotate(0, 0, 3.4f * Mathf.Min(.08f, dt) * Mathf.Rad2Deg);
                }
                else drive.gameObject.SetActive(key.Contains("_off_") ? !Running :
                    Running && (motion == false || !key.Contains("_blink_") || Mathf.Sin(Time.time * 5f) > -.15f));
            }
        }

        void Update()
        {
            if (!InHeadset && back != null && back.TakePress()) GoBack();
        }

        /// <summary>Android's Back: from an exhibit to the room, from the room to Avatar, or out of an app that began here.</summary>
        void GoBack()
        {
            if (controls && controls.ClosePocket()) return;
            if (MuseumRoute.Loading) return; // a second press while Avatar opens
            if (Selected >= 0)
            {
                View(-1);
                return;
            }
            if (!MuseumRoute.FromAvatar || !MuseumRoute.Available(MuseumRoute.Avatar))
            {
                PhoneBack.LeaveApp();
                return;
            }
            Stop();
            MuseumRoute.Open(MuseumRoute.Avatar);
        }

        void PlaceCamera(float blend)
        {
            Viewer.transform.position = Vector3.Lerp(Viewer.transform.position, eye, blend);
            Viewer.transform.rotation = Quaternion.Slerp(Viewer.transform.rotation, Quaternion.LookRotation(aim - eye), blend);
        }

        void LateUpdate()
        {
            if (!InHeadset) PlaceCamera(motion ? 1f - Mathf.Exp(-Time.deltaTime * 9f) : 1f);
            ApplyMotion(Time.deltaTime);
            if (speech.isPlaying && speech.clip)
                SampleNarration(speech.timeSamples, speech.clip.samples, speech.clip.frequency);
            else june.Expressions.SampleLocal(null);
            body.Tick(Time.deltaTime, Waiting ? AvatarMotionState.Thinking :
                speech.isPlaying ? AvatarMotionState.Speaking : AvatarMotionState.Idle);
        }

        // Both the guide and the offline camera sample the same expressions from the audio clock.
        // No timing depends on frame rate, inference speed or an additional request to the voice server.
        public void SampleNarration(int frame, int total, int rate)
        {
            if (frame < 0 || frame >= total || rate <= 0)
            {
                june.Expressions.SampleLocal(null);
                return;
            }

            float t = (float)frame / rate;
            float left = (float)(total - frame) / rate;
            float envelope = Smooth(t / .18f) * Smooth(left / .24f);
            float greeting = Smooth(1f - Mathf.Abs(t - .36f) / .48f);
            float emphasis = Smooth(1f - Mathf.Abs(t - .44f * (t + left)) / .39f);
            float close = Smooth(1f - Mathf.Abs(left - .42f) / .46f);
            bool question = Caption != null && Caption.EndsWith("?", StringComparison.Ordinal);
            float warmth = envelope * (.055f + .12f * greeting + (question ? .04f : .095f) * close);
            float curiosity = envelope * (.14f * greeting + .12f * emphasis + (question ? .23f : .035f) * close);
            expression["browInnerUp"] = curiosity;
            expression["browOuterUpLeft"] = curiosity * .64f;
            expression["browOuterUpRight"] = curiosity * .46f;
            expression["cheekSquintLeft"] = warmth;
            expression["cheekSquintRight"] = warmth * .92f;
            expression["eyeSquintLeft"] = warmth * .38f;
            expression["eyeSquintRight"] = warmth * .36f;
            june.Expressions.SampleLocal(expression);
        }

        static float Smooth(float t) => Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t));

        public void Ask(string question)
        {
            if (!CanAsk || string.IsNullOrWhiteSpace(question) || question.Length > 500) return;
            Stop();
            LastLive = LastSafety = false;
            LastQuestion = question.Trim();
            Waiting = true;
            Caption = "Asking June…";
            cancellation = new CancellationTokenSource();
            request = StartCoroutine(Query(cancellation.Token));
        }

        IEnumerator Query(CancellationToken token)
        {
            string json = JsonUtility.ToJson(new Question { room = Current.id, session = session, question = LastQuestion });
            using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
            {
                var job = Client.PostAsync(endpoint, content, token);
                while (!job.IsCompleted) yield return null;
                if (job.Status == System.Threading.Tasks.TaskStatus.RanToCompletion)
                {
                    using (var response = job.Result)
                    {
                        if (response.IsSuccessStatusCode)
                        {
                            var read = response.Content.ReadAsStringAsync();
                            while (!read.IsCompleted) yield return null;
                            if (read.Status == System.Threading.Tasks.TaskStatus.RanToCompletion)
                                ApplyReply(read.Result);
                        }
                        else Debug.LogWarning("Museum bridge returned HTTP " + (int)response.StatusCode);
                    }
                }
                else Debug.LogWarning("Museum bridge request ended with " + job.Status);
                Waiting = false;
                if (!LastLive && !LastSafety) Caption = "Live guide unavailable. Choose Tour for the recorded introduction.";
            }
        }

        internal void ApplyReply(string json)
        {
            try
            {
                var reply = JsonUtility.FromJson<Reply>(json);
                if (reply == null || !reply.Valid)
                {
                    var local = Reply.LocalSafety(json);
                    if (local == null) return;
                    LastSafety = true;
                    LastQuestion = "";
                    Caption = local;
                    return;
                }
                LastLive = true;
                Caption = reply.answer;
                if (string.IsNullOrEmpty(reply.audio)) return;
                var pcm = WavCodec.Decode(Convert.FromBase64String(reply.audio), out _);
                if (pcm == null || pcm.Channels != 1 || pcm.Frames <= 0) return;
                generated = AudioClip.Create("June live", pcm.Frames, pcm.Channels, pcm.SampleRate, false);
                generated.SetData(pcm.Samples, 0);
                speech.clip = generated;
                speech.Play();
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException)
            {
                // Keep a verified text reply even if the local voice is unavailable.
            }
        }

        public void Stop()
        {
            if (request != null) StopCoroutine(request);
            request = null;
            cancellation?.Cancel();
            cancellation?.Dispose();
            cancellation = null;
            if (Waiting) Caption = "Question cancelled.";
            Waiting = false;
            if (june) june.Expressions.Stop();
            if (speech) { speech.Stop(); speech.clip = null; }
            if (generated) Destroy(generated);
            generated = null;
        }

        void OnDestroy()
        {
            Stop();
            back?.Dispose();
            foreach (var material in paints) Destroy(material);
        }
    }
}
