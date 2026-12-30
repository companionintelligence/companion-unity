using UnityEngine;
using UnityEngine.Rendering;
using Companion.Core.Devices;
using Companion.Core.UI;

namespace Companion.Core.XR
{
    /// <summary>
    /// The shapes of a hand outline, as plain geometry (the outline and its tests use it): a sphere at each joint (not the
    /// palm's centre), a tapered tube along each bone and between the knuckles and the wrist, and a plate across the palm,
    /// all at the joints' own radii. Their union is the hand's silhouette.
    /// </summary>
    public static class HandOutlineGeometry
    {
        public const int SphereLongitudes = 8;
        public const int SphereLatitudes = 6;
        public const int TubeSides = 10;

        /// <summary>The joints that get a sphere: all but the palm's centre (a ball there would bulge out of the palm).</summary>
        public static readonly int[] SphereJoints = BuildSphereJoints();

        /// <summary>Joint pairs joined by a tube: each finger's bones, then the palm's edges.</summary>
        public static readonly int[] Bones =
        {
            0, 2, 2, 3, 3, 4, 4, 5,          // thumb
            6, 7, 7, 8, 8, 9, 9, 10,         // index
            11, 12, 12, 13, 13, 14, 14, 15,  // middle
            16, 17, 17, 18, 18, 19, 19, 20,  // ring
            21, 22, 22, 23, 23, 24, 24, 25,  // little
            0, 6, 0, 11, 0, 16, 0, 21,       // wrist to each metacarpal
            7, 12, 12, 17, 17, 22, 6, 21,    // the knuckles, and the metacarpals' bases
        };

        /// <summary>The palm plate's edge, around the hand: wrist, index base and knuckle, the knuckles, the little finger's base.</summary>
        public static readonly int[] PalmEdge = { 0, 6, 7, 12, 17, 22, 21 };

        public static int SphereVertices => (SphereLongitudes + 1) * (SphereLatitudes + 1);
        public static int TubeVertices => (TubeSides + 1) * 2;
        public static int HandVertexCount => SphereJoints.Length * SphereVertices + Bones.Length / 2 * TubeVertices + PalmEdge.Length + 1;

        private static readonly Vector3[] s_unitSphere = BuildUnitSphere();

        private static int[] BuildSphereJoints()
        {
            var joints = new int[HandJoints.Count - 1];
            for (int i = 0, n = 0; i < HandJoints.Count; i++)
                if (i != HandJoints.Palm) joints[n++] = i;
            return joints;
        }

        private static Vector3[] BuildUnitSphere()
        {
            var points = new Vector3[SphereVertices];
            for (int i = 0, n = 0; i <= SphereLatitudes; i++)
            {
                float phi = Mathf.PI * i / SphereLatitudes;
                float y = Mathf.Cos(phi), r = Mathf.Sin(phi);
                for (int j = 0; j <= SphereLongitudes; j++)
                {
                    float theta = 2f * Mathf.PI * j / SphereLongitudes;
                    points[n++] = new Vector3(r * Mathf.Cos(theta), y, r * Mathf.Sin(theta));
                }
            }
            return points;
        }

        /// <summary>A hand's triangles, for the vertices <see cref="WriteHand"/> writes.</summary>
        public static int[] HandIndices()
        {
            var indices = new System.Collections.Generic.List<int>();
            int vertex = 0;
            for (int s = 0; s < SphereJoints.Length; s++, vertex += SphereVertices) AddSphere(indices, vertex);
            for (int b = 0; b < Bones.Length / 2; b++, vertex += TubeVertices) AddTube(indices, vertex);
            int centre = vertex;
            for (int k = 0; k < PalmEdge.Length; k++)
            {
                indices.Add(centre);
                indices.Add(centre + 1 + k);
                indices.Add(centre + 1 + (k + 1) % PalmEdge.Length);
            }
            return indices.ToArray();
        }

        /// <summary>One sphere's triangles, for the vertices <see cref="WriteSphere"/> writes.</summary>
        public static int[] SphereIndices()
        {
            var indices = new System.Collections.Generic.List<int>();
            AddSphere(indices, 0);
            return indices.ToArray();
        }

        private static void AddSphere(System.Collections.Generic.List<int> indices, int first)
        {
            for (int i = 0; i < SphereLatitudes; i++)
            {
                for (int j = 0; j < SphereLongitudes; j++)
                {
                    int a = first + i * (SphereLongitudes + 1) + j, b = a + 1, c = a + SphereLongitudes + 1, d = c + 1;
                    indices.Add(a); indices.Add(c); indices.Add(b);
                    indices.Add(b); indices.Add(c); indices.Add(d);
                }
            }
        }

        private static void AddTube(System.Collections.Generic.List<int> indices, int first)
        {
            for (int k = 0; k < TubeSides; k++)
            {
                int a0 = first + k, a1 = a0 + 1, b0 = first + TubeSides + 1 + k, b1 = b0 + 1;
                indices.Add(a0); indices.Add(b0); indices.Add(a1);
                indices.Add(a1); indices.Add(b0); indices.Add(b1);
            }
        }

        /// <summary>Writes a hand's vertices and normals for its 26 joints (positions in the space the mesh is drawn in).</summary>
        public static void WriteHand(Pose[] joints, float[] radii, Vector3[] vertices, Vector3[] normals)
        {
            int vertex = 0;
            foreach (int joint in SphereJoints)
            {
                WriteSphere(joints[joint].position, radii[joint], vertices, normals, vertex);
                vertex += SphereVertices;
            }
            for (int b = 0; b < Bones.Length; b += 2)
            {
                WriteTube(joints[Bones[b]].position, radii[Bones[b]], joints[Bones[b + 1]].position, radii[Bones[b + 1]], vertices, normals, vertex);
                vertex += TubeVertices;
            }
            Vector3 centre = Vector3.zero;
            foreach (int joint in PalmEdge) centre += joints[joint].position;
            centre /= PalmEdge.Length;
            Vector3 across = joints[HandJoints.IndexProximal].position - joints[HandJoints.LittleProximal].position;
            Vector3 along = joints[HandJoints.MiddleProximal].position - joints[HandJoints.Wrist].position;
            Vector3 normal = Vector3.Cross(across, along);
            normal = normal.sqrMagnitude > 1e-10f ? normal.normalized : Vector3.up;
            vertices[vertex] = centre;
            normals[vertex] = normal;
            for (int k = 0; k < PalmEdge.Length; k++)
            {
                vertices[vertex + 1 + k] = joints[PalmEdge[k]].position;
                normals[vertex + 1 + k] = normal;
            }
        }

        /// <summary>A sphere's vertices and normals at <paramref name="offset"/>.</summary>
        public static void WriteSphere(Vector3 centre, float radius, Vector3[] vertices, Vector3[] normals, int offset)
        {
            for (int i = 0; i < s_unitSphere.Length; i++)
            {
                vertices[offset + i] = centre + s_unitSphere[i] * radius;
                normals[offset + i] = s_unitSphere[i];
            }
        }

        /// <summary>A tube from a (radius ra) to b (radius rb), its normals square to its sloped side.</summary>
        public static void WriteTube(Vector3 a, float ra, Vector3 b, float rb, Vector3[] vertices, Vector3[] normals, int offset)
        {
            Vector3 axis = b - a;
            float length = axis.magnitude;
            axis = length > 1e-6f ? axis / length : Vector3.up;
            Vector3 reference = Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 u = Vector3.Cross(axis, reference).normalized;
            Vector3 v = Vector3.Cross(axis, u);
            for (int k = 0; k <= TubeSides; k++)
            {
                float theta = 2f * Mathf.PI * k / TubeSides;
                Vector3 radial = u * Mathf.Cos(theta) + v * Mathf.Sin(theta);
                Vector3 normal = (radial * Mathf.Max(length, 1e-4f) + axis * (ra - rb)).normalized;
                vertices[offset + k] = a + radial * ra;
                normals[offset + k] = normal;
                vertices[offset + TubeSides + 1 + k] = b + radial * rb;
                normals[offset + TubeSides + 1 + k] = normal;
            }
        }
    }

    /// <summary>
    /// Draws each tracked hand's outline (the owner, 2026-11-29: "Make hands outline from tracing always visible"). On a
    /// Quest the person sees their real hands through passthrough, but every virtual panel draws over them, so a finger
    /// reaching for a button disappears behind it; and the outlined hands Horizon OS draws show only while a system
    /// dialog or menu has focus. This draws the same kind of outline in the app: a bright rim around the hand's
    /// silhouette and a faint fill, from XR Hands' joints, on top of everything (panels and pins included), for as long
    /// as the hand is tracked. Nothing else switches it off: not a ray, a press, the panel, or which hand holds it.
    /// <para>Controllers and partially tracked Aura hands get a small ball at their active touch point
    /// (<see cref="PokePoint"/>) when a full outline is unavailable.</para>
    /// <para>It needs <c>Hidden/Companion/HandOutline</c> (in this package's Resources). Where that shader cannot run, the
    /// hand is drawn as a translucent silhouette with the built-in sprite shader instead.</para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HandOutline : MonoBehaviour
    {
        public const string ShaderName = "Hidden/Companion/HandOutline";
        /// <summary>The render queues of the three steps: after everything else, UI included.</summary>
        public const int MaskQueue = 4000, RimQueue = 4001, FillQueue = 4002;
        /// <summary>The radius of the ball at a controller's touch point.</summary>
        public const float TipRadius = 0.006f;

        [Tooltip("The rim's colour.")]
        public Color rimColor = UiTheme.Hex(0xeafff8, 0.95f);
        [Tooltip("The faint tint inside the outline.")]
        public Color fillColor = UiTheme.Hex(0xc5e8dc, 0.14f);
        [Tooltip("The rim's width in metres.")]
        public float rimWidth = 0.002f;

        private sealed class Part
        {
            public GameObject Root;
            public Mesh Mesh;
            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Renderer[] Renderers;
            public bool Shown;
        }

        private CompanionRig _rig;
        private Material _mask, _rim, _fill, _fallback;
        private readonly Part[] _hands = new Part[2];
        private readonly Part[] _tips = new Part[2];
        private readonly Pose[] _poses = new Pose[HandJoints.Count];
        private readonly float[] _radii = new float[HandJoints.Count];

        /// <summary>True when the stencil outline shader runs here; false when the fallback silhouette is drawn.</summary>
        public bool OutlineShaderSupported { get; private set; }

        /// <summary>Whether the outline of that hand is drawn now (it is whenever the hand is tracked).</summary>
        public bool IsShown(bool left) => _hands[left ? 0 : 1] != null && _hands[left ? 0 : 1].Shown;

        /// <summary>Whether the ball at that hand's touch point is drawn now.</summary>
        public bool IsTipShown(bool left) => _tips[left ? 0 : 1] != null && _tips[left ? 0 : 1].Shown;

        /// <summary>The materials the outline draws with, in drawing order (mask, rim, fill), or the fallback alone.</summary>
        public Material[] Materials => OutlineShaderSupported ? new[] { _mask, _rim, _fill } : new[] { _fallback };

        /// <summary>The mesh drawn for a hand (tests read its bounds).</summary>
        public Mesh HandMesh(bool left) => _hands[left ? 0 : 1] != null ? _hands[left ? 0 : 1].Mesh : null;

        public void Init(CompanionRig rig, Transform trackingSpace)
        {
            _rig = rig;
            CreateMaterials();
            int[] handIndices = HandOutlineGeometry.HandIndices();
            int[] tipIndices = HandOutlineGeometry.SphereIndices();
            for (int h = 0; h < 2; h++)
            {
                bool left = h == 0;
                _hands[h] = CreatePart((left ? "Left" : "Right") + " Hand Outline", trackingSpace, HandOutlineGeometry.HandVertexCount, handIndices);
                _tips[h] = CreatePart((left ? "Left" : "Right") + " Touch Point", trackingSpace, HandOutlineGeometry.SphereVertices, tipIndices);
                HandOutlineGeometry.WriteSphere(Vector3.zero, TipRadius, _tips[h].Vertices, _tips[h].Normals, 0);
                Upload(_tips[h]);
            }
        }

        private void CreateMaterials()
        {
            Shader shader = Shader.Find(ShaderName);
            OutlineShaderSupported = shader != null && shader.isSupported;
            if (OutlineShaderSupported)
            {
                _mask = Step(shader, "Hand outline mask", MaskQueue, Color.clear, 0f, (ColorWriteMask)0, CompareFunction.Always, StencilOp.Replace, 64, 64, 64);
                _rim = Step(shader, "Hand outline rim", RimQueue, rimColor, rimWidth, ColorWriteMask.All, CompareFunction.Equal, StencilOp.Invert, 0, 192, 128);
                _fill = Step(shader, "Hand outline fill", FillQueue, fillColor, 0f, ColorWriteMask.All, CompareFunction.Equal, StencilOp.Zero, 64, 64, 64);
                return;
            }
            Debug.LogWarning("[CompanionRig] " + ShaderName + " is not available here: hands are drawn as a translucent silhouette instead of an outline.");
            Shader sprite = Shader.Find("Sprites/Default");
            _fallback = new Material(sprite) { name = "Hand silhouette", color = new Color(rimColor.r, rimColor.g, rimColor.b, 0.35f), renderQueue = RimQueue, hideFlags = HideFlags.DontSave };
        }

        private static Material Step(Shader shader, string name, int queue, Color color, float inflate, ColorWriteMask colorMask, CompareFunction comparison,
                                     StencilOp pass, int reference, int readMask, int writeMask)
        {
            var material = new Material(shader) { name = name, renderQueue = queue, hideFlags = HideFlags.DontSave };
            material.SetColor("_Color", color);
            material.SetFloat("_Inflate", inflate);
            material.SetFloat("_Cull", (float)CullMode.Off);
            material.SetFloat("_ColorMask", (float)colorMask);
            material.SetFloat("_StencilComp", (float)comparison);
            material.SetFloat("_StencilPass", (float)pass);
            material.SetFloat("_StencilRef", reference);
            material.SetFloat("_StencilReadMask", readMask);
            material.SetFloat("_StencilWriteMask", writeMask);
            return material;
        }

        private Part CreatePart(string name, Transform parent, int vertexCount, int[] indices)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
            mesh.MarkDynamic();
            var part = new Part
            {
                Root = root,
                Mesh = mesh,
                Vertices = new Vector3[vertexCount],
                Normals = new Vector3[vertexCount],
            };
            mesh.vertices = part.Vertices;
            mesh.normals = part.Normals;
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            Material[] steps = Materials;
            part.Renderers = new Renderer[steps.Length];
            for (int i = 0; i < steps.Length; i++)
            {
                // One child per step, all on the same mesh: each step's render queue orders it, whatever the renderer.
                var step = new GameObject(steps[i].name, typeof(MeshFilter), typeof(MeshRenderer));
                step.transform.SetParent(root.transform, false);
                step.GetComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = step.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = steps[i];
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                renderer.allowOcclusionWhenDynamic = false;
                renderer.enabled = false;
                part.Renderers[i] = renderer;
            }
            return part;
        }

        private static void Upload(Part part)
        {
            part.Mesh.vertices = part.Vertices;
            part.Mesh.normals = part.Normals;
            part.Mesh.RecalculateBounds();
        }

        private static void Show(Part part, bool shown)
        {
            if (part == null || part.Shown == shown) return;
            part.Shown = shown;
            foreach (Renderer renderer in part.Renderers) renderer.enabled = shown;
        }

        private void OnEnable() => Application.onBeforeRender += Refresh;

        private void OnDisable()
        {
            Application.onBeforeRender -= Refresh;
            for (int h = 0; h < 2; h++)
            {
                Show(_hands[h], false);
                Show(_tips[h], false);
            }
        }

        private void LateUpdate() => Refresh();

        /// <summary>Draws each tracked hand or its fallback touch point. Public for tests.</summary>
        public void Refresh()
        {
            for (int h = 0; h < 2; h++)
            {
                bool left = h == 0;
                Part hand = _hands[h];
                if (hand == null) continue;
                bool tracked = HandJoints.TryGet(left, _poses, _radii);
                if (tracked)
                {
                    HandOutlineGeometry.WriteHand(_poses, _radii, hand.Vertices, hand.Normals);
                    Upload(hand);
                }
                Show(hand, tracked);

                PokePoint point = _rig != null ? _rig.PokePointOf(left) : null;
                bool tip = !tracked && point != null && point.Allowed && point.Current != PokePoint.Source.None &&
                           (point.Current == PokePoint.Source.Controller || _rig.Traits.Device == CompanionDevice.XrealAura);
                if (tip) _tips[h].Root.transform.SetLocalPositionAndRotation(point.transform.localPosition, Quaternion.identity);
                Show(_tips[h], tip);
            }
        }

        private void OnDestroy()
        {
            foreach (Material material in new[] { _mask, _rim, _fill, _fallback })
                if (material != null) Destroy(material);
            foreach (Part part in _hands) if (part != null && part.Mesh != null) Destroy(part.Mesh);
            foreach (Part part in _tips) if (part != null && part.Mesh != null) Destroy(part.Mesh);
        }
    }
}
