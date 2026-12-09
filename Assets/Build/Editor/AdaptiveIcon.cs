using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// Android's launcher icon, made from a product's square icon (<see cref="BuildProfile.IconPath"/>).
    /// Unity 6 builds Android with adaptive icons only: two layers 108 dp square, of which a launcher shows the middle
    /// 72 dp through the shape it masks with. It does not use the default icon there, so an APK built without them gets
    /// Unity's own cube (seen in a Compass Quest 3 build on 2026-12-08). The front layer is the whole icon at 72/108 of the
    /// side, so a launcher shows the icon as it is, cut to its shape; the back layer is the icon's corner colour, which
    /// shows only where a launcher moves the layers. Each Android build writes the layers to <see cref="Folder"/>, which
    /// Git ignores, so they always match the icon.
    /// </summary>
    public static class AdaptiveIcon
    {
        public const string Folder = "Assets/Build/Icons/Generated";

        /// <summary>The layers' side in pixels: 108 dp at xxxhdpi, the largest slot Unity has.</summary>
        public const int Side = 432;

        /// <summary>The share of a layer's side that a launcher shows.</summary>
        public const float Visible = 72f / 108f;

        /// <summary>Sets every Android icon slot from the icon at <paramref name="iconPath"/>.</summary>
        public static void Apply(string iconPath, Texture2D icon)
        {
            var source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!source.LoadImage(File.ReadAllBytes(iconPath)))
                {
                    Debug.LogWarning("[Companion.Build] Could not read " + iconPath + "; the Android icon is Unity's.");
                    return;
                }
                // Sampling near an edge must not blend in the opposite edge, as the default Repeat would.
                source.wrapMode = TextureWrapMode.Clamp;
                Layers(source, Side, out var backPixels, out var frontPixels);
                string name = Path.GetFileNameWithoutExtension(iconPath);
                var back = Write(Folder + "/" + name + "-back.png", backPixels, false);
                var front = Write(Folder + "/" + name + "-front.png", frontPixels, true);

                var target = NamedBuildTarget.Android;
                foreach (var kind in PlayerSettings.GetSupportedIconKinds(target))
                {
                    var slots = PlayerSettings.GetPlatformIcons(target, kind);
                    foreach (var slot in slots)
                    {
                        // Unity's adaptive slots take the back layer first, then the front.
                        if (slot.maxLayerCount >= 2) slot.SetTextures(back, front);
                        else slot.SetTexture(icon);
                    }
                    PlayerSettings.SetPlatformIcons(target, kind, slots);
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
            }
        }

        /// <summary>
        /// The two layers' pixels, <paramref name="side"/> square, rows bottom up as Unity keeps them. Each front pixel
        /// averages four by four samples of the icon, so the large icon shrinks without jagged edges.
        /// </summary>
        public static void Layers(Texture2D icon, int side, out Color32[] back, out Color32[] front)
        {
            Color32 corner = icon.GetPixel(1, 1);
            back = new Color32[side * side];
            for (int i = 0; i < back.Length; i++) back[i] = new Color32(corner.r, corner.g, corner.b, 255);

            front = new Color32[side * side];
            const int samples = 4;
            float margin = (1f - Visible) / 2f;
            for (int y = 0; y < side; y++)
            {
                for (int x = 0; x < side; x++)
                {
                    Color sum = Color.clear;
                    for (int sy = 0; sy < samples; sy++)
                    {
                        for (int sx = 0; sx < samples; sx++)
                        {
                            float u = ((x + (sx + 0.5f) / samples) / side - margin) / Visible;
                            float v = ((y + (sy + 0.5f) / samples) / side - margin) / Visible;
                            if (u >= 0f && u <= 1f && v >= 0f && v <= 1f) sum += icon.GetPixelBilinear(u, v);
                        }
                    }
                    front[y * side + x] = sum / (samples * samples);
                }
            }
        }

        static Texture2D Write(string path, Color32[] pixels, bool transparent)
        {
            var texture = new Texture2D(Side, Side, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.Apply();
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(path) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Default;
                importer.mipmapEnabled = false;
                importer.alphaIsTransparency = transparent;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.maxTextureSize = Side;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }
    }
}
