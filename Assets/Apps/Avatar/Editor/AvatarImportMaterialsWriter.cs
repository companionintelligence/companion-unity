using System;
using System.Collections.Generic;
using System.Linq;
using Companion.AI.Avatar;
using UnityEditor;
using UnityEngine;

namespace Companion.Avatar.EditorTools
{
    /// <summary>
    /// Writes <see cref="AssetPath"/>, the materials that keep the shaders for downloaded avatars in the avatar's builds
    /// (<see cref="AvatarImportMaterials"/>):
    ///   Unity -batchmode -quit -projectPath . -executeMethod Companion.Avatar.EditorTools.AvatarImportMaterialsWriter.Write
    /// or Companion > Avatar > Rewrite import materials. Run it again when <see cref="Wanted"/> changes, as with a new
    /// version of UniVRM or glTFast; a test compares the two.
    /// </summary>
    public static class AvatarImportMaterialsWriter
    {
        public const string AssetPath = AvatarSceneBuilder.ConfigFolder + "/AvatarImportMaterials.asset";

        /// <summary>A VRM's toon materials, its unlit ones, and its others.</summary>
        public const string MToon = "VRM10/Universal Render Pipeline/MToon10";
        public const string Unlit = "UniGLTF/UniUnlit";
        public const string Lit = AvatarImportMaterials.LitShader;
        /// <summary>A GLB's materials.</summary>
        public const string GltfMetallic = "Shader Graphs/glTF-pbrMetallicRoughness";
        public const string GltfUnlit = "Shader Graphs/glTF-unlit";

        private static readonly string[] Opaque = { };
        private static readonly string[] Cutout = { "_ALPHATEST_ON" };
        private static readonly string[] Blended = { "_SURFACE_TYPE_TRANSPARENT" };
        // UniVRM draws a cut-out material among the transparent ones.
        private static readonly string[] BlendedCutout = { "_ALPHATEST_ON", "_SURFACE_TYPE_TRANSPARENT" };

        /// <summary>
        /// Each shader with each set of keywords that a VRM, or a GLB with metallic-roughness or unlit materials, can ask for.
        /// The first two shaders compile every variant by themselves (multi_compile), so one material is enough; the others
        /// compile only what a material uses. Left out, to keep the package small: glTFast's shader for the older
        /// specular-glossiness materials (such a material then loses its textures), the one for clear coat (glTFast takes
        /// the normal one in its place), and the keyword _TRANSMISSION, which glTFast sets where the render pipeline has an
        /// opaque texture, here on a Mac only.
        /// </summary>
        public static IEnumerable<(string shader, string[] keywords)> Wanted()
        {
            yield return (MToon, Opaque);
            yield return (Unlit, Opaque);
            // With occlusion and emission always: AvatarImportMaterials.UseShippedVariants.
            foreach (string[] keywords in Sets(new[] { Opaque, BlendedCutout, Blended }, "_NORMALMAP", "_METALLICSPECGLOSSMAP"))
                yield return (Lit, keywords.Append("_OCCLUSIONMAP").Append("_EMISSION").ToArray());
            foreach (string[] keywords in Sets(new[] { Opaque, Cutout, Blended }, "_OCCLUSION", "_EMISSIVE", "_TEXTURE_TRANSFORM"))
                yield return (GltfMetallic, keywords);
            foreach (string[] keywords in Sets(new[] { Opaque, Cutout, Blended }, "_TEXTURE_TRANSFORM"))
                yield return (GltfUnlit, keywords);
        }

        /// <summary>Every surface with every choice of the features.</summary>
        private static IEnumerable<string[]> Sets(string[][] surfaces, params string[] features) =>
            from surface in surfaces
            from choice in Enumerable.Range(0, 1 << features.Length)
            select surface.Concat(features.Where((_, i) => (choice & 1 << i) != 0)).ToArray();

        /// <summary>One line for a shader with its keywords, to name the material by and to compare.</summary>
        public static string Describe(string shader, IEnumerable<string> keywords) =>
            string.Join(" ", new[] { shader }.Concat(keywords.OrderBy(k => k, StringComparer.Ordinal)));

        [MenuItem("Companion/Avatar/Rewrite import materials")]
        public static void Write()
        {
            var asset = AssetDatabase.LoadAssetAtPath<AvatarImportMaterials>(AssetPath);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<AvatarImportMaterials>();
                AssetDatabase.CreateAsset(asset, AssetPath);
            }
            foreach (Material old in AssetDatabase.LoadAllAssetsAtPath(AssetPath).OfType<Material>().ToArray())
                UnityEngine.Object.DestroyImmediate(old, true);

            var materials = new List<Material>();
            foreach (var (name, keywords) in Wanted())
            {
                Shader shader = Shader.Find(name);
                if (shader == null) throw new InvalidOperationException("There is no shader \"" + name + "\" in this project.");
                var material = new Material(shader) { name = Describe(name.Substring(name.LastIndexOf('/') + 1), keywords), shaderKeywords = keywords };
                AssetDatabase.AddObjectToAsset(material, asset);
                materials.Add(material);
            }
            asset.Set(materials.ToArray());
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            Debug.Log("[Avatar] Wrote " + materials.Count + " materials to " + AssetPath + ".");
        }
    }
}
