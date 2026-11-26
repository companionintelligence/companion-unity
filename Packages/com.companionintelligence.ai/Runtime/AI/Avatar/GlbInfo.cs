using System;
using System.Collections.Generic;
using System.Text;
using Companion.AI.Json;

namespace Companion.AI
{
    /// <summary>
    /// What a binary glTF (.glb) says about itself, read from its JSON chunk without importing it: the asset block
    /// (copyright, generator), the node names and each mesh's morph target names (<c>extras.targetNames</c>, as Blender's
    /// exporter writes them). The avatar's tests use it to check the shipped model against the rig.
    /// </summary>
    public sealed class GlbInfo
    {
        private const uint Magic = 0x46546C67;     // "glTF"
        private const uint JsonChunk = 0x4E4F534A; // "JSON"

        private GlbInfo(JsonNode root) { Root = root; }

        public JsonNode Root { get; }

        public string Copyright => Root["asset"]?["copyright"]?.AsString ?? string.Empty;
        public string Generator => Root["asset"]?["generator"]?.AsString ?? string.Empty;
        public string Version => Root["asset"]?["version"]?.AsString ?? string.Empty;

        public List<string> NodeNames()
        {
            var names = new List<string>();
            var nodes = Root["nodes"];
            if (nodes == null) return names;
            foreach (var node in nodes.Items)
            {
                string name = node?["name"]?.AsString;
                if (!string.IsNullOrEmpty(name)) names.Add(name);
            }
            return names;
        }

        /// <summary>Each mesh's name and its morph target names (empty for a mesh without targets).</summary>
        public List<KeyValuePair<string, List<string>>> MeshTargets()
        {
            var meshes = new List<KeyValuePair<string, List<string>>>();
            var list = Root["meshes"];
            if (list == null) return meshes;
            foreach (var mesh in list.Items)
            {
                var targets = new List<string>();
                var names = mesh?["extras"]?["targetNames"];
                if (names != null)
                {
                    foreach (var n in names.Items)
                    {
                        if (n?.AsString != null) targets.Add(n.AsString);
                    }
                }
                meshes.Add(new KeyValuePair<string, List<string>>(mesh?["name"]?.AsString ?? string.Empty, targets));
            }
            return meshes;
        }

        /// <summary>Reads the JSON chunk of a .glb (header: magic, version 2, length; then chunk length and type).</summary>
        public static GlbInfo Read(byte[] glb, out string error)
        {
            error = null;
            if (glb == null || glb.Length < 20 || BitConverter.ToUInt32(glb, 0) != Magic)
            {
                error = "not a binary glTF file";
                return null;
            }
            if (BitConverter.ToUInt32(glb, 4) != 2)
            {
                error = "not glTF 2.0";
                return null;
            }
            uint declared = BitConverter.ToUInt32(glb, 8);
            if (declared != glb.Length)
            {
                error = "the header says " + declared + " bytes, the file has " + glb.Length;
                return null;
            }
            int length = (int)BitConverter.ToUInt32(glb, 12);
            if (BitConverter.ToUInt32(glb, 16) != JsonChunk || length <= 0 || 20 + length > glb.Length)
            {
                error = "the first chunk is not JSON";
                return null;
            }

            var root = JsonNode.TryParse(Encoding.UTF8.GetString(glb, 20, length).TrimEnd(' ', '\0'), out string parseError);
            if (root == null || !root.IsObject)
            {
                error = "the JSON chunk does not parse: " + parseError;
                return null;
            }
            return new GlbInfo(root);
        }
    }
}
