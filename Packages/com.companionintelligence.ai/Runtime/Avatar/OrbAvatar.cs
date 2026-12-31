using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Companion.AI.Avatar
{
    /// <summary>
    /// The Green Orb: a floating ball of light that speaks for the companion in place of the model. A port of
    /// companion-avatar's <c>OrbAvatar.tsx</c>: <see cref="OrbMotion"/> turns the conversation and the voice into a look,
    /// and this draws it with the <c>Companion/Orb</c> shader in four parts (the ball, its halo, the speech rings and the
    /// motes), on meshes it builds itself.
    /// <para>The voice is read from the <see cref="AudioSource"/> the <see cref="Companion.AI.Unity.SpeechPlayer"/> plays
    /// through, as the lip sync's amplitude fallback reads it; the conversation's state comes from <see cref="Mood"/>,
    /// which the app sets. The shader is a serialized reference, so a scene that holds an orb carries the shader into the
    /// build.</para>
    /// </summary>
    public sealed class OrbAvatar : MonoBehaviour
    {
        /// <summary>Height of the orb's centre above the avatar's floor point, metres: a little under a standing eye line.</summary>
        public const float DefaultHeight = 1.45f;

        private const int MoteCount = 72;
        private const float HaloScale = 0.5f / 0.085f;
        private const float RingsScale = 0.52f / 0.085f;

        [SerializeField] private Shader shader;
        [SerializeField] private AudioSource voice;
        [Tooltip("Radius of the ball, metres.")]
        [SerializeField] private float radius = 0.085f;
        [SerializeField] private Color deep = new Color32(0x0a, 0x63, 0x58, 0xff);
        [SerializeField] private Color mid = new Color32(0x12, 0xa3, 0x7a, 0xff);
        [SerializeField] private Color bright = new Color32(0x3d, 0xf2, 0xa6, 0xff);
        [SerializeField] private Color hot = new Color32(0xdc, 0xff, 0xf0, 0xff);
        [Tooltip("The voice's loudness (RMS of the output) that counts as full energy.")]
        [SerializeField] private float fullVoiceRms = 0.12f;
        [Tooltip("Below this loudness (RMS) the voice counts as silent.")]
        [SerializeField] private float silenceRms = 0.008f;
        [Tooltip("Seconds the orb takes to fade in when it is shown.")]
        [SerializeField] private float fadeIn = 0.6f;

        /// <summary>What the companion is doing; set by the app. Idle while unset.</summary>
        public Func<OrbMood> Mood;

        /// <summary>No floating and no rings; the glow still answers the voice.</summary>
        public bool ReducedMotion { get; set; }

        private static readonly int PartId = Shader.PropertyToID("_Part");
        private static readonly int CullId = Shader.PropertyToID("_Cull");
        private static readonly int DeepId = Shader.PropertyToID("_Deep");
        private static readonly int MidId = Shader.PropertyToID("_Mid");
        private static readonly int BrightId = Shader.PropertyToID("_Bright");
        private static readonly int HotId = Shader.PropertyToID("_Hot");
        private static readonly int FlowId = Shader.PropertyToID("_Flow");
        private static readonly int OrbitId = Shader.PropertyToID("_Orbit");
        private static readonly int ChurnId = Shader.PropertyToID("_Churn");
        private static readonly int GlowId = Shader.PropertyToID("_Glow");
        private static readonly int VoiceId = Shader.PropertyToID("_Voice");
        private static readonly int SparkleId = Shader.PropertyToID("_Sparkle");
        private static readonly int OpacityId = Shader.PropertyToID("_Opacity");
        private static readonly int RingsId = Shader.PropertyToID("_Rings");

        private readonly OrbMotion _motion = new OrbMotion();
        private readonly float[] _samples = new float[256];
        private readonly float[] _spectrum = new float[256];
        private readonly Vector4[] _rings = new Vector4[OrbMotion.MaxRings];
        private Transform _float;
        private Transform _ball;
        private Transform _halo;
        private Transform _ringsQuad;
        private Material[] _materials;
        private Mesh[] _meshes;
        private float _shown;

        /// <summary>The last frame drawn.</summary>
        public OrbFrame Frame => _motion.Frame;

        /// <summary>True once the parts are built: the shader was set and is supported here.</summary>
        public bool IsBuilt => _materials != null;

        public void Configure(Shader orbShader, AudioSource source)
        {
            shader = orbShader;
            voice = source;
        }

        /// <summary>The user touched the orb: a flash, and a ring unless reduced motion is on.</summary>
        public void Poke() => _motion.Poke();

        private void OnEnable()
        {
            EnsureBuilt();
            _shown = 0f;
        }

        private void OnDestroy()
        {
            if (_materials != null) foreach (var material in _materials) Release(material);
            if (_meshes != null) foreach (var mesh in _meshes) Release(mesh);
        }

        private static void Release(UnityEngine.Object asset)
        {
            if (Application.isPlaying) Destroy(asset);
            else DestroyImmediate(asset);
        }

        private void Update() => Tick(ReadInput(), Time.deltaTime);

        /// <summary>This frame's signals: the voice from the AudioSource, the mood from <see cref="Mood"/>.</summary>
        public OrbInput ReadInput()
        {
            var input = new OrbInput { Status = Mood != null ? Mood() : OrbMood.Idle, ReducedMotion = ReducedMotion };
            if (voice == null || !voice.isPlaying) return input;

            voice.GetOutputData(_samples, 0);
            float sum = 0f;
            for (int i = 0; i < _samples.Length; i++) sum += _samples[i] * _samples[i];
            float rms = Mathf.Sqrt(sum / _samples.Length);
            if (rms < silenceRms) return input;

            input.Speaking = true;
            input.Energy = Mathf.Clamp01(Mathf.Sqrt(rms / fullVoiceRms));
            // Fricatives and sibilants: the spectrum from about 2.5 to 8 kHz.
            voice.GetSpectrumData(_spectrum, 0, FFTWindow.BlackmanHarris);
            float binHz = AudioSettings.outputSampleRate * 0.5f / _spectrum.Length;
            int from = Mathf.Clamp(Mathf.RoundToInt(2500f / binHz), 0, _spectrum.Length - 1);
            int to = Mathf.Clamp(Mathf.RoundToInt(8000f / binHz), from + 1, _spectrum.Length);
            float high = 0f;
            for (int i = from; i < to; i++) high += _spectrum[i];
            input.High = Mathf.Clamp01(high * 4f);
            return input;
        }

        /// <summary>Advance the orb by <paramref name="dt"/> seconds with these signals, and draw the result.</summary>
        public void Tick(OrbInput input, float dt)
        {
            var frame = _motion.Step(input, dt);
            if (!IsBuilt) return;
            _shown += Mathf.Min(dt, OrbMotion.MaxStep);
            float opacity = fadeIn > 0f ? Mathf.Clamp01(_shown / fadeIn) : 1f;

            for (int i = 0; i < OrbMotion.MaxRings; i++)
                _rings[i] = i < frame.RingCount ? new Vector4(frame.RingAge[i], frame.RingStrength[i], 0f, 0f) : Vector4.zero;
            foreach (var material in _materials)
            {
                material.SetFloat(FlowId, frame.Flow);
                material.SetFloat(OrbitId, frame.Orbit);
                material.SetFloat(ChurnId, frame.Churn);
                material.SetFloat(GlowId, frame.Glow);
                material.SetFloat(VoiceId, frame.Voice);
                material.SetFloat(SparkleId, frame.Sparkle);
                material.SetFloat(OpacityId, opacity);
                material.SetVectorArray(RingsId, _rings);
            }

            _float.localPosition = new Vector3(frame.Drift, frame.Lift, 0f);
            _ball.localScale = Vector3.one * (radius * frame.Scale);
            _halo.localScale = Vector3.one * (radius * HaloScale * (0.92f + 0.08f * frame.Scale + 0.1f * frame.Voice));
        }

        /// <summary>Builds the parts if they are not built yet. OnEnable does this in play mode; an editor tool calls it itself.</summary>
        public void EnsureBuilt()
        {
            if (IsBuilt) return;
            if (shader == null || !shader.isSupported)
            {
                Debug.LogWarning("[OrbAvatar] The Companion/Orb shader is " + (shader == null ? "not set" : "not supported here") + "; the orb is not drawn.");
                return;
            }

            _float = new GameObject("Float").transform;
            _float.SetParent(transform, false);

            var sphere = SphereMesh(48, 32);
            var quad = QuadMesh();
            var motes = MoteMesh();
            _meshes = new[] { sphere, quad, motes };

            // Drawn in this order, and all of them before the panels in the room, which have order 0 and write no depth: an
            // orb drawn after them would cover the panel that stands in front of it.
            var halo = Part("Halo", quad, 1f, CullMode.Off, -4);
            var ball = Part("Ball", sphere, 0f, CullMode.Front, -3);
            var rings = Part("Rings", quad, 2f, CullMode.Off, -2);
            var moteRenderer = Part("Motes", motes, 3f, CullMode.Off, -1);
            _materials = new[] { halo.sharedMaterial, ball.sharedMaterial, rings.sharedMaterial, moteRenderer.sharedMaterial };

            _halo = halo.transform;
            _ball = ball.transform;
            _ringsQuad = rings.transform;
            _ringsQuad.localScale = Vector3.one * (radius * RingsScale);
            moteRenderer.transform.localScale = Vector3.one * radius;
            _ball.localScale = Vector3.one * radius;
            _halo.localScale = Vector3.one * (radius * HaloScale);
        }

        private MeshRenderer Part(string partName, Mesh mesh, float part, CullMode cull, int order)
        {
            var go = new GameObject(partName);
            go.transform.SetParent(_float, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.sortingOrder = order;

            var material = new Material(shader) { name = "Orb " + partName, renderQueue = (int)RenderQueue.Transparent + order };
            material.SetFloat(PartId, part);
            material.SetFloat(CullId, (float)cull);
            material.SetColor(DeepId, deep);
            material.SetColor(MidId, mid);
            material.SetColor(BrightId, bright);
            material.SetColor(HotId, hot);
            material.SetFloat(OpacityId, 0f);
            renderer.sharedMaterial = material;
            return renderer;
        }

        /// <summary>A unit sphere.</summary>
        internal static Mesh SphereMesh(int segments, int rings)
        {
            var vertices = new Vector3[(segments + 1) * (rings + 1)];
            var triangles = new int[segments * rings * 6];
            int v = 0;
            for (int r = 0; r <= rings; r++)
            {
                float theta = Mathf.PI * r / rings;
                for (int s = 0; s <= segments; s++)
                {
                    float phi = 2f * Mathf.PI * s / segments;
                    vertices[v++] = new Vector3(Mathf.Sin(theta) * Mathf.Cos(phi), Mathf.Cos(theta), Mathf.Sin(theta) * Mathf.Sin(phi));
                }
            }
            int t = 0;
            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < segments; s++)
                {
                    int a = r * (segments + 1) + s;
                    int b = a + segments + 1;
                    triangles[t++] = a;
                    triangles[t++] = a + 1;
                    triangles[t++] = b;
                    triangles[t++] = b;
                    triangles[t++] = a + 1;
                    triangles[t++] = b + 1;
                }
            }
            var mesh = new Mesh { name = "Orb sphere", vertices = vertices, triangles = triangles };
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>A unit quad in XY, for the camera-facing parts. Its bounds are a cube, so turning to face the camera never culls it.</summary>
        internal static Mesh QuadMesh()
        {
            var mesh = new Mesh
            {
                name = "Orb quad",
                vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f) },
                uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) },
                triangles = new[] { 0, 2, 1, 1, 2, 3 }
            };
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one);
            return mesh;
        }

        /// <summary>
        /// The motes: a quad per mote, its four corners sharing a direction (the position) and a seed (UV1), which the
        /// shader orbits and turns to face each eye. A fixed seed, so they sit in the same places on every run.
        /// </summary>
        internal static Mesh MoteMesh()
        {
            var random = new System.Random(0x0a6358);
            var vertices = new Vector3[MoteCount * 4];
            var uv = new Vector2[MoteCount * 4];
            var seeds = new Vector4[MoteCount * 4];
            var triangles = new int[MoteCount * 6];
            for (int i = 0; i < MoteCount; i++)
            {
                float z = (float)random.NextDouble() * 2f - 1f;
                float angle = (float)random.NextDouble() * Mathf.PI * 2f;
                float ring = Mathf.Sqrt(1f - z * z);
                var direction = new Vector3(ring * Mathf.Cos(angle), z, ring * Mathf.Sin(angle));
                var seed = new Vector4((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble());
                for (int c = 0; c < 4; c++)
                {
                    vertices[i * 4 + c] = direction;
                    uv[i * 4 + c] = new Vector2(c & 1, c >> 1);
                    seeds[i * 4 + c] = seed;
                }
                int b = i * 4;
                triangles[i * 6 + 0] = b;
                triangles[i * 6 + 1] = b + 2;
                triangles[i * 6 + 2] = b + 1;
                triangles[i * 6 + 3] = b + 1;
                triangles[i * 6 + 4] = b + 2;
                triangles[i * 6 + 5] = b + 3;
            }
            var mesh = new Mesh { name = "Orb motes", vertices = vertices, uv = uv, triangles = triangles };
            mesh.SetUVs(1, seeds);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 6f);
            return mesh;
        }
    }
}
