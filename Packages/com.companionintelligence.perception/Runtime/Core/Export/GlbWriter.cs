using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Export
{
    /// <summary>
    /// A small glTF 2.0 binary (GLB) writer: nodes with names, transforms, children and <c>extras</c>; meshes of one
    /// primitive (positions, optional normals, optional indices; triangles, lines or points); plain coloured
    /// materials; one scene with its own extras. It exists because glTFast's exporter cannot write per-node extras, and the
    /// Spatial Editor reads a scan's detections, planes and meshes from exactly those (three.js puts a node's extras in
    /// <c>userData</c>). Extras go on nodes and the scene only, never on a mesh, material or accessor: the server's
    /// optimizer merges identical meshes across scans (Companion-Scan server/pipeline.ts).
    /// </summary>
    /// <remarks>
    /// The layout follows the glTF 2.0 specification: a 12-byte header, a JSON chunk padded with spaces and a BIN chunk
    /// padded with zeros, both to 4 bytes; every buffer view starts on a 4-byte boundary; POSITION accessors carry
    /// min and max, computed from the stored floats.
    /// </remarks>
    public sealed class GlbWriter
    {
        public const int ModePoints = 0;
        public const int ModeLineStrip = 3;
        public const int ModeTriangles = 4;

        private const int ArrayBuffer = 34962;
        private const int ElementArrayBuffer = 34963;
        private const int Float = 5126;
        private const int UnsignedShort = 5123;
        private const int UnsignedInt = 5125;

        private readonly MemoryStream _bin = new MemoryStream();
        private readonly JArray _bufferViews = new JArray();
        private readonly JArray _accessors = new JArray();
        private readonly JArray _meshes = new JArray();
        private readonly JArray _materials = new JArray();
        private readonly List<JObject> _nodes = new List<JObject>();
        private readonly List<List<int>> _children = new List<List<int>>();
        private readonly List<int> _roots = new List<int>();
        private string _sceneName = "scene";
        private JObject _sceneExtras;

        /// <summary>How many nodes have been added.</summary>
        public int NodeCount => _nodes.Count;

        /// <summary>A plain material: a base colour (linear, 0..1) with alpha, not metallic, rough; BLEND when alpha is below 1.</summary>
        public int AddMaterial(string name, double r, double g, double b, double a = 1.0, bool doubleSided = true)
        {
            var material = new JObject
            {
                ["name"] = name ?? "material",
                ["pbrMetallicRoughness"] = new JObject
                {
                    ["baseColorFactor"] = new JArray(Clamp01(r), Clamp01(g), Clamp01(b), Clamp01(a)),
                    ["metallicFactor"] = 0,
                    ["roughnessFactor"] = 0.9,
                },
                ["doubleSided"] = doubleSided,
            };
            if (a < 1.0) material["alphaMode"] = "BLEND";
            _materials.Add(material);
            return _materials.Count - 1;
        }

        /// <summary>
        /// A mesh of one primitive. <paramref name="positions"/> is x, y, z per vertex; <paramref name="normals"/> (or null)
        /// the same length; <paramref name="indices"/> (or null) three per triangle, or one per vertex of a line or point
        /// list. Indices that name no vertex are refused. Returns the mesh's index.
        /// </summary>
        public int AddMesh(string name, float[] positions, float[] normals, uint[] indices, int mode, int material)
        {
            if (positions == null || positions.Length < 3 || positions.Length % 3 != 0)
                throw new ArgumentException("positions must be x, y, z per vertex, and at least one vertex", nameof(positions));
            int vertexCount = positions.Length / 3;
            if (normals != null && normals.Length != positions.Length)
                throw new ArgumentException("normals must match positions", nameof(normals));

            var attributes = new JObject { ["POSITION"] = AddPositions(positions) };
            if (normals != null) attributes["NORMAL"] = AddVectors(normals);
            var primitive = new JObject { ["attributes"] = attributes };
            if (indices != null && indices.Length > 0)
            {
                foreach (uint index in indices)
                {
                    if (index >= vertexCount) throw new ArgumentException("an index names no vertex: " + index, nameof(indices));
                }
                primitive["indices"] = AddIndices(indices, vertexCount);
            }
            if (mode != ModeTriangles) primitive["mode"] = mode;
            if (material >= 0) primitive["material"] = material;
            _meshes.Add(new JObject { ["name"] = name ?? "mesh", ["primitives"] = new JArray(primitive) });
            return _meshes.Count - 1;
        }

        /// <summary>
        /// A node. <paramref name="translation"/> (x, y, z) and <paramref name="rotation"/> (x, y, z, w; normalised here) may
        /// be null; an identity rotation is left out. <paramref name="mesh"/> is a mesh index or -1. Returns the node's index.
        /// </summary>
        public int AddNode(string name, double[] translation, double[] rotation, int mesh, JObject extras)
        {
            var node = new JObject { ["name"] = name ?? "node" };
            if (translation != null && translation.Length == 3 && (translation[0] != 0 || translation[1] != 0 || translation[2] != 0))
            {
                node["translation"] = new JArray(Finite(translation[0]), Finite(translation[1]), Finite(translation[2]));
            }
            if (rotation != null && rotation.Length == 4)
            {
                double n = Math.Sqrt(rotation[0] * rotation[0] + rotation[1] * rotation[1] + rotation[2] * rotation[2] + rotation[3] * rotation[3]);
                if (n > 1e-12 && !double.IsNaN(n) && !double.IsInfinity(n))
                {
                    double x = rotation[0] / n, y = rotation[1] / n, z = rotation[2] / n, w = rotation[3] / n;
                    if (!(x == 0 && y == 0 && z == 0)) node["rotation"] = new JArray(x, y, z, w);
                }
            }
            if (mesh >= 0) node["mesh"] = mesh;
            if (extras != null && extras.Count > 0) node["extras"] = extras;
            _nodes.Add(node);
            _children.Add(new List<int>());
            return _nodes.Count - 1;
        }

        /// <summary>Makes <paramref name="child"/> a child of <paramref name="parent"/>.</summary>
        public void AddChild(int parent, int child)
        {
            if (parent < 0 || parent >= _nodes.Count || child < 0 || child >= _nodes.Count || parent == child)
                throw new ArgumentOutOfRangeException(nameof(child));
            _children[parent].Add(child);
        }

        /// <summary>Makes <paramref name="node"/> a root of the scene.</summary>
        public void AddRoot(int node)
        {
            if (node < 0 || node >= _nodes.Count) throw new ArgumentOutOfRangeException(nameof(node));
            _roots.Add(node);
        }

        /// <summary>The scene's name and its extras (three.js: the scene's <c>userData</c>).</summary>
        public void SetScene(string name, JObject extras)
        {
            _sceneName = name ?? "scene";
            _sceneExtras = extras;
        }

        /// <summary>The glTF JSON as it will be written (for tests and logs).</summary>
        public JObject Json(string generator)
        {
            var nodes = new JArray();
            for (int i = 0; i < _nodes.Count; i++)
            {
                var node = (JObject)_nodes[i].DeepClone();
                if (_children[i].Count > 0) node["children"] = new JArray(_children[i].ToArray());
                nodes.Add(node);
            }
            var scene = new JObject { ["name"] = _sceneName, ["nodes"] = new JArray(_roots.ToArray()) };
            if (_sceneExtras != null && _sceneExtras.Count > 0) scene["extras"] = _sceneExtras;

            var json = new JObject
            {
                ["asset"] = new JObject { ["version"] = "2.0", ["generator"] = generator ?? "companion" },
                ["scene"] = 0,
                ["scenes"] = new JArray(scene),
                ["nodes"] = nodes,
            };
            if (_meshes.Count > 0) json["meshes"] = _meshes;
            if (_materials.Count > 0) json["materials"] = _materials;
            if (_accessors.Count > 0) json["accessors"] = _accessors;
            if (_bufferViews.Count > 0) json["bufferViews"] = _bufferViews;
            if (_bin.Length > 0) json["buffers"] = new JArray(new JObject { ["byteLength"] = _bin.Length });
            return json;
        }

        /// <summary>The GLB file.</summary>
        public byte[] ToGlb(string generator)
        {
            byte[] json = Encoding.UTF8.GetBytes(Json(generator).ToString(Formatting.None));
            int jsonPadded = Pad4(json.Length);
            int binLength = (int)_bin.Length;
            int binPadded = Pad4(binLength);
            int total = 12 + 8 + jsonPadded + (binLength > 0 ? 8 + binPadded : 0);

            using (var stream = new MemoryStream(total))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(0x46546C67u); // "glTF"
                writer.Write(2u);
                writer.Write((uint)total);
                writer.Write((uint)jsonPadded);
                writer.Write(0x4E4F534Au); // "JSON"
                writer.Write(json);
                for (int i = json.Length; i < jsonPadded; i++) writer.Write((byte)0x20);
                if (binLength > 0)
                {
                    writer.Write((uint)binPadded);
                    writer.Write(0x004E4942u); // "BIN\0"
                    writer.Write(_bin.GetBuffer(), 0, binLength);
                    for (int i = binLength; i < binPadded; i++) writer.Write((byte)0);
                }
                writer.Flush();
                return stream.ToArray();
            }
        }

        private int AddPositions(float[] positions)
        {
            var min = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            var max = new[] { double.MinValue, double.MinValue, double.MinValue };
            var cleaned = new float[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                float v = float.IsNaN(positions[i]) || float.IsInfinity(positions[i]) ? 0f : positions[i];
                cleaned[i] = v;
                min[i % 3] = Math.Min(min[i % 3], v);
                max[i % 3] = Math.Max(max[i % 3], v);
            }
            int view = AddView(Floats(cleaned), ArrayBuffer);
            _accessors.Add(new JObject
            {
                ["bufferView"] = view,
                ["componentType"] = Float,
                ["count"] = positions.Length / 3,
                ["type"] = "VEC3",
                ["min"] = new JArray(min[0], min[1], min[2]),
                ["max"] = new JArray(max[0], max[1], max[2]),
            });
            return _accessors.Count - 1;
        }

        private int AddVectors(float[] values)
        {
            var cleaned = new float[values.Length];
            for (int i = 0; i < values.Length; i++) cleaned[i] = float.IsNaN(values[i]) || float.IsInfinity(values[i]) ? 0f : values[i];
            int view = AddView(Floats(cleaned), ArrayBuffer);
            _accessors.Add(new JObject
            {
                ["bufferView"] = view,
                ["componentType"] = Float,
                ["count"] = values.Length / 3,
                ["type"] = "VEC3",
            });
            return _accessors.Count - 1;
        }

        private int AddIndices(uint[] indices, int vertexCount)
        {
            bool shorts = vertexCount <= 65535;
            byte[] bytes;
            if (shorts)
            {
                bytes = new byte[indices.Length * 2];
                for (int i = 0; i < indices.Length; i++)
                {
                    bytes[i * 2] = (byte)(indices[i] & 0xff);
                    bytes[i * 2 + 1] = (byte)((indices[i] >> 8) & 0xff);
                }
            }
            else
            {
                bytes = new byte[indices.Length * 4];
                Buffer.BlockCopy(indices, 0, bytes, 0, bytes.Length);
                if (!BitConverter.IsLittleEndian) SwapWords(bytes);
            }
            int view = AddView(bytes, ElementArrayBuffer);
            _accessors.Add(new JObject
            {
                ["bufferView"] = view,
                ["componentType"] = shorts ? UnsignedShort : UnsignedInt,
                ["count"] = indices.Length,
                ["type"] = "SCALAR",
            });
            return _accessors.Count - 1;
        }

        private int AddView(byte[] bytes, int target)
        {
            while (_bin.Length % 4 != 0) _bin.WriteByte(0);
            long offset = _bin.Length;
            _bin.Write(bytes, 0, bytes.Length);
            _bufferViews.Add(new JObject
            {
                ["buffer"] = 0,
                ["byteOffset"] = offset,
                ["byteLength"] = bytes.Length,
                ["target"] = target,
            });
            return _bufferViews.Count - 1;
        }

        private static byte[] Floats(float[] values)
        {
            var bytes = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            if (!BitConverter.IsLittleEndian) SwapWords(bytes);
            return bytes;
        }

        private static void SwapWords(byte[] bytes)
        {
            for (int i = 0; i + 3 < bytes.Length; i += 4)
            {
                byte a = bytes[i], b = bytes[i + 1];
                bytes[i] = bytes[i + 3];
                bytes[i + 1] = bytes[i + 2];
                bytes[i + 2] = b;
                bytes[i + 3] = a;
            }
        }

        private static int Pad4(int length)
        {
            return (length + 3) & ~3;
        }

        private static double Clamp01(double value)
        {
            if (double.IsNaN(value)) return 0;
            return value < 0 ? 0 : value > 1 ? 1 : value;
        }

        private static double Finite(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? 0 : value;
        }
    }

    /// <summary>A GLB read back into its JSON and BIN chunks: for tests, and for checking a file before it is uploaded.</summary>
    public sealed class GlbFile
    {
        private GlbFile(JObject json, byte[] bin)
        {
            Json = json;
            Bin = bin;
        }

        public JObject Json { get; }
        public byte[] Bin { get; }

        /// <summary>Reads a GLB; false, with the reason, when it is not a well-formed glTF 2.0 binary.</summary>
        public static bool TryRead(byte[] glb, out GlbFile file, out string error)
        {
            file = null;
            error = null;
            if (glb == null || glb.Length < 20)
            {
                error = "too short for a GLB";
                return false;
            }
            if (BitConverter.ToUInt32(glb, 0) != 0x46546C67u || BitConverter.ToUInt32(glb, 4) != 2u)
            {
                error = "not a glTF 2.0 binary";
                return false;
            }
            if (BitConverter.ToUInt32(glb, 8) != (uint)glb.Length)
            {
                error = "the header's length is not the file's";
                return false;
            }
            int jsonLength = (int)BitConverter.ToUInt32(glb, 12);
            if (BitConverter.ToUInt32(glb, 16) != 0x4E4F534Au || jsonLength % 4 != 0 || 20 + jsonLength > glb.Length)
            {
                error = "the first chunk is not a padded JSON chunk";
                return false;
            }
            JObject json;
            try
            {
                // Dates stay text: Newtonsoft would otherwise turn an ISO time into a DateTime and print it in the culture's form.
                using (var reader = new JsonTextReader(new StringReader(Encoding.UTF8.GetString(glb, 20, jsonLength))) { DateParseHandling = DateParseHandling.None })
                {
                    json = JObject.Load(reader);
                }
            }
            catch (JsonException e)
            {
                error = "the JSON chunk does not parse: " + e.Message;
                return false;
            }
            byte[] bin = new byte[0];
            int at = 20 + jsonLength;
            if (at < glb.Length)
            {
                if (at + 8 > glb.Length)
                {
                    error = "a partial chunk header";
                    return false;
                }
                int binLength = (int)BitConverter.ToUInt32(glb, at);
                if (BitConverter.ToUInt32(glb, at + 4) != 0x004E4942u || binLength % 4 != 0 || at + 8 + binLength != glb.Length)
                {
                    error = "the second chunk is not a padded BIN chunk that ends the file";
                    return false;
                }
                bin = new byte[binLength];
                Array.Copy(glb, at + 8, bin, 0, binLength);
            }
            file = new GlbFile(json, bin);
            return true;
        }

        /// <summary>The floats an accessor of FLOAT components holds, in order.</summary>
        public float[] Floats(int accessor)
        {
            JObject a = (JObject)Json["accessors"][accessor];
            JObject view = (JObject)Json["bufferViews"][(int)a["bufferView"]];
            int count = (int)a["count"] * Components((string)a["type"]);
            int offset = (int)view["byteOffset"] + (a["byteOffset"] != null ? (int)a["byteOffset"] : 0);
            var result = new float[count];
            for (int i = 0; i < count; i++) result[i] = BitConverter.ToSingle(Bin, offset + i * 4);
            return result;
        }

        /// <summary>The indices an index accessor holds (unsigned short or int).</summary>
        public uint[] Indices(int accessor)
        {
            JObject a = (JObject)Json["accessors"][accessor];
            JObject view = (JObject)Json["bufferViews"][(int)a["bufferView"]];
            int count = (int)a["count"];
            int offset = (int)view["byteOffset"] + (a["byteOffset"] != null ? (int)a["byteOffset"] : 0);
            bool shorts = (int)a["componentType"] == 5123;
            var result = new uint[count];
            for (int i = 0; i < count; i++) result[i] = shorts ? BitConverter.ToUInt16(Bin, offset + i * 2) : BitConverter.ToUInt32(Bin, offset + i * 4);
            return result;
        }

        private static int Components(string type)
        {
            switch (type)
            {
                case "SCALAR": return 1;
                case "VEC2": return 2;
                case "VEC3": return 3;
                case "VEC4": return 4;
                default: return 1;
            }
        }
    }
}
