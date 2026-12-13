using UnityEngine;

namespace Companion.Perception
{
    /// <summary>
    /// How Scan draws a surface the XR runtime found (a wall, the floor, a table top) on see-through glasses: small dots in a
    /// loose grid on the plane, each the same few pixels wide at any distance and round at any slant (the
    /// <c>CompanionSurfaceDots</c> shader), where a fill would cover the room. The grid is the room's, not the plane's own,
    /// so the dots hold still when the runtime moves a plane's pose as the plane grows. The other devices draw a faint fill.
    /// </summary>
    public static class SurfaceDots
    {
        /// <summary>The shader's name; the shader is in a Resources folder, so a player build has it.</summary>
        public const string ShaderName = "Hidden/Companion/SurfaceDots";

        /// <summary>The distance between two dots on a plane, in metres.</summary>
        public const float Spacing = 0.12f;

        /// <summary>A dot's radius on the screen, in pixels, so a dot is about three pixels wide at any distance.</summary>
        public const float RadiusInPixels = 1.5f;

        /// <summary>The dots' colour: Scan's mint, mostly opaque (the alpha is each dot's strength).</summary>
        public static readonly Color Colour = new Color(0.56f, 0.94f, 0.83f, 0.85f);

        /// <summary>
        /// A material that draws the dots, or null where the shader is missing or unsupported (a plane is then not drawn:
        /// a renderer with no material draws in Unity's error pink, so no caller may add one without a material).
        /// </summary>
        public static Material CreateMaterial()
        {
            Shader shader = Shader.Find(ShaderName);
            if (shader == null || !shader.isSupported)
            {
                // Nothing else says why the planes are not there, so say it once per plane look that asks.
                Debug.LogWarning("[surface-dots] " + ShaderName + (shader == null ? " is not in this build" : " is not supported here") +
                                 ", so the planes are not drawn");
                return null;
            }
            var material = new Material(shader) { name = "Surface dots", hideFlags = HideFlags.DontSave };
            material.SetColor("_Color", Colour);
            material.SetFloat("_Spacing", Spacing);
            material.SetFloat("_Radius", RadiusInPixels);
            return material;
        }
    }
}
