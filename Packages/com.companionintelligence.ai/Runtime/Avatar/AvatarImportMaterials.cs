using System.Collections.Generic;
using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>
    /// The materials that keep the shaders of downloaded avatars in a build. UniVRM and glTFast look their shaders up by name
    /// while they load a file, and Unity leaves a shader, or a variant of one, out of a build when nothing in the build uses
    /// it. Nothing draws these materials: the avatar's scene only refers to them, so that the other apps, built from the same
    /// project, do not carry them.
    /// </summary>
    public sealed class AvatarImportMaterials : ScriptableObject
    {
        /// <summary>What UniVRM draws a VRM's materials with that are neither toon nor unlit.</summary>
        public const string LitShader = "Universal Render Pipeline/Lit";

        [SerializeField] private Material[] materials = new Material[0];

        public IReadOnlyList<Material> Materials => materials;

        /// <summary>
        /// Turns a loaded VRM's Lit materials to the variants that a build has: always with occlusion and emission, which
        /// change nothing without a texture or a colour. That is 12 sets of keywords in the package in place of 48.
        /// </summary>
        public static void UseShippedVariants(GameObject model)
        {
            foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
                foreach (Material material in renderer.sharedMaterials)
                    UseShippedVariant(material);
        }

        public static void UseShippedVariant(Material material)
        {
            if (material == null || material.shader.name != LitShader) return;
            material.EnableKeyword("_OCCLUSIONMAP");
            material.EnableKeyword("_EMISSION");
        }

        /// <summary>For the editor code that writes the asset.</summary>
        public void Set(Material[] value) => materials = value ?? new Material[0];
    }
}
