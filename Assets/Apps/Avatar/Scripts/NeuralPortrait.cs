using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Companion.Avatar
{
    /// <summary>Companion's 32-byte Gaussian cloud and CF2 sparse expression fields.
    /// One draw per portrait. Only the expression weights change on a stationary view.</summary>
    public sealed class NeuralPortrait : MonoBehaviour
    {
        static readonly int Expression = Shader.PropertyToID("_Expression");
        readonly float[] samples = new float[256];
        AudioSource voice;
        Material paint;
        Mesh mesh;
        float jaw, nextBlink;
        Vector3[] centers;
        int[] indices, order;
        readonly int[] bins = new int[1024];
        Vector3 sortedDirection;
        Camera viewer;

        static Vector3 Mirror(Vector3 v) => new Vector3(-v.x, v.y, v.z);

        static Vector3 ReadVector(BinaryReader file)
        {
            var p = new Vector3(file.ReadSingle(), file.ReadSingle(), file.ReadSingle());
            if (!(p.sqrMagnitude < 16f)) throw new InvalidDataException("Invalid portrait vector");
            return Mirror(p);
        }

        static Vector3[][] Expressions(byte[] data, int count)
        {
            using var file = new BinaryReader(new MemoryStream(data));
            if (file.ReadUInt32() != 0xff324643 || file.ReadInt32() != count)
                throw new InvalidDataException("Mismatched CF2 expression fields");
            var result = new Vector3[4][];
            for (int channel = 0; channel < 12; channel++)
            {
                int n = file.ReadInt32();
                if (n < 0 || n > count) throw new InvalidDataException("Invalid CF2 size");
                if (channel < result.Length) result[channel] = new Vector3[count];
                int last = -1;
                for (int i = 0; i < n; i++)
                {
                    int point = file.ReadUInt16();
                    var delta = ReadVector(file);
                    if (point <= last || point >= count || !(delta.sqrMagnitude < .0625f))
                        throw new InvalidDataException("Invalid CF2 point");
                    if (channel < result.Length) result[channel][point] = delta;
                    last = point;
                }
            }
            if (file.BaseStream.Position != data.Length) throw new InvalidDataException("Unexpected CF2 data");
            return result;
        }

        /// <summary>Decode just the selected local guide. Zero-alpha shoulder points are discarded
        /// after joining the fields by their original point index.</summary>
        public void Build(byte[] cloud, byte[] face, Shader shader, AudioSource speech, Camera camera)
        {
            if (cloud.Length == 0 || cloud.Length % 32 != 0 || cloud.Length > 65536 * 32)
                throw new InvalidDataException("Invalid Gaussian cloud length");
            int count = cloud.Length / 32;
            var fields = Expressions(face, count);
            using var file = new BinaryReader(new MemoryStream(cloud));
            var positions = new List<Vector3>(count * 4);
            var colors = new List<Color32>(count * 4);
            var corners = new List<Vector2>(count * 4);
            var values = new List<Vector3>[7];
            for (int j = 0; j < values.Length; j++) values[j] = new List<Vector3>(count * 4);
            var visible = new List<Vector3>(count + 25);
            Vector3 mouth = Vector3.zero;
            float mass = 0;
            for (int i = 0; i < count; i++)
            {
                var p = ReadVector(file);
                var radii = Mirror(ReadVector(file));
                var color = new Color32(file.ReadByte(), file.ReadByte(), file.ReadByte(), file.ReadByte());
                float w = file.ReadByte() - 128;
                var q = new Quaternion(file.ReadByte()-128, file.ReadByte()-128, file.ReadByte()-128, w).normalized;
                float fade = Mathf.SmoothStep(0,1,Mathf.InverseLerp(1.535f,1.57f,p.y)) *
                             Mathf.SmoothStep(0,1,Mathf.InverseLerp(-.034f,-.008f,p.z));
                color.a = (byte)Mathf.RoundToInt(fade * color.a);
                p.y -= 1.59f;
                float weight = fields[3][i].sqrMagnitude;
                mouth += weight * p;
                mass += weight;
                if (color.a == 0) continue;
                Add(p, color, q, radii, fields[0][i], fields[1][i], fields[2][i], fields[3][i]);
            }

            // The original portraits have no interior behind the teeth. Fit the
            // same small backing as the web renderer from each lip-press field.
            if (visible.Count == 0 || !(mass > 0)) throw new InvalidDataException("Empty portrait");
            mouth /= mass;
            for (int row = -2; row <= 2; row++)
            for (int column = -2; column <= 2; column++)
                Add(mouth + new Vector3(column*.006f, row*.004f, -.023f),
                    row < 0 ? new Color32(99,39,53,255) : new Color32(47,14,20,255),
                    Quaternion.identity, new Vector3(.005f,.0045f,.002f),
                    Vector3.down*.019f, Vector3.zero, Vector3.zero, Vector3.zero);

            void Add(Vector3 p, Color32 color, Quaternion q, Vector3 radii,
                     Vector3 open, Vector3 blink, Vector3 smile, Vector3 press)
            {
                visible.Add(p);
                var a = Mirror(q * Vector3.right * radii.x);
                var b = Mirror(q * Vector3.up * radii.y);
                var c = Mirror(q * Vector3.forward * radii.z);
                for (int j = 0; j < 4; j++)
                {
                    positions.Add(p);
                    colors.Add(color);
                    corners.Add(new Vector2((j & 1) == 0 ? -3 : 3, j < 2 ? -3 : 3));
                    values[0].Add(a);
                    values[1].Add(b);
                    values[2].Add(c);
                    values[3].Add(open);
                    values[4].Add(blink);
                    values[5].Add(smile);
                    values[6].Add(press);
                }
            }
            voice = speech;
            viewer = camera;
            centers = visible.ToArray();
            order = new int[centers.Length];
            indices = new int[centers.Length*6];
            mesh = new Mesh { name = "Portrait", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(positions);
            mesh.SetColors(colors);
            mesh.SetUVs(0, corners);
            for (int j = 0; j < values.Length; j++) mesh.SetUVs(j+1, values[j]);
            mesh.bounds = new Bounds(new Vector3(0,.08f,.03f), new Vector3(.31f,.39f,.29f));
            Sort(Vector3.forward);
            gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            paint = new Material(shader) { enableInstancing = true };
            var renderer = gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = paint;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            nextBlink = Time.time + 2.1f;
        }

        // Sort back to front in linear time using the cyclopean eye. Avoid index
        // uploads on tiny eye movements, and keep UV / field streams immutable.
        void Sort(Vector3 direction)
        {
            sortedDirection = direction;
            Array.Clear(bins, 0, bins.Length);
            for (int i = 0; i < centers.Length; i++)
            {
                int bin = Mathf.Clamp(512 + (int)(Vector3.Dot(direction, centers[i]) * 1900), 0, 1023);
                order[i] = bin;
                bins[bin]++;
            }
            int offset = 0;
            for (int i = 0; i < bins.Length; i++)
            {
                int n = bins[i];
                bins[i] = offset;
                offset += 6*n;
            }
            for (int i = 0; i < order.Length; i++)
            {
                int k = bins[order[i]];
                bins[order[i]] += 6;
                int v = 4*i;
                indices[k] = v; indices[k+1] = v+1; indices[k+2] = v+2;
                indices[k+3] = v+2; indices[k+4] = v+1; indices[k+5] = v+3;
            }
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
        }

        void LateUpdate()
        {
            if (!paint) return;
            if (viewer)
            {
                Vector3 dir = (transform.InverseTransformPoint(viewer.transform.position) - Vector3.up*.08f).normalized;
                if (Vector3.Dot(dir, sortedDirection) < .9994f) Sort(dir);
            }
            float energy = 0;
            if (voice && voice.isPlaying)
            {
                voice.GetOutputData(samples, 0);
                foreach (float sample in samples) energy += sample * sample;
            }
            float goal = Mathf.Clamp01(Mathf.Sqrt(energy/samples.Length) * 8f) * .5f;
            jaw = Mathf.Lerp(jaw, goal, 1f - Mathf.Exp(-Time.deltaTime * (goal > jaw ? 34f : 19f)));
            float phase = Mathf.Clamp01((Time.time - nextBlink)/.16f);
            if (phase >= 1) nextBlink = Time.time + 3.6f + .9f*Mathf.Sin(Time.time);
            paint.SetVector(Expression, new Vector4(jaw, 4f*phase*(1f-phase), .12f, .06f*(1f-jaw)));
        }

        void OnDestroy()
        {
            if (mesh) Destroy(mesh);
            if (paint) Destroy(paint);
        }
    }
}
