using System.IO;
using Companion.Core.Devices;
using UnityEditor;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// Draws the provisional app icons: a phthalo square with a sage mark, one per product (a viewfinder for Scan, a
    /// head and shoulders for Avatar, a compass needle for Compass). Placeholders until the owner's icons exist.
    /// Scan has its own: <c>Icons/scan.png</c> and <c>Icons/scan-sessions.png</c> are Companion-Scan's reticle with a
    /// badge, drawn from <c>scripts/icon-source/</c> in that repository. So have Avatar and Compass: <c>Icons/avatar.png</c>
    /// is Companion-Avatar's mark with the UNITY badge, from its <c>pnpm gen-icons --unity</c>, and <c>Icons/compass.png</c>
    /// companion-compass's compass mark with the UNITY badge (<c>node scripts/generate-icons.mjs others &lt;dir&gt;</c>
    /// there). <see cref="HasArt"/> says which products' icons are art.
    /// </summary>
    public static class IconMaker
    {
        const int Size = 1024;
        static readonly Color Phthalo = new Color(0x0a / 255f, 0x63 / 255f, 0x58 / 255f);
        static readonly Color Deep = new Color(0x06 / 255f, 0x3d / 255f, 0x36 / 255f);
        static readonly Color Sage = new Color(0xc5 / 255f, 0xe8 / 255f, 0xdc / 255f);

        /// <summary>True when the product's icon is art from its own repository, which a placeholder must never replace.</summary>
        public static bool HasArt(CompanionProduct product) =>
            product == CompanionProduct.Scan || product == CompanionProduct.Avatar || product == CompanionProduct.Compass;

        public static void Write(CompanionProduct product, string path)
        {
            var pixels = new Color32[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    // Pixel centre in [-1, 1], y up.
                    float u = (x + 0.5f) / Size * 2f - 1f;
                    float v = (y + 0.5f) / Size * 2f - 1f;
                    Color c = Color.Lerp(Phthalo, Deep, Mathf.Clamp01((u - v) * 0.35f + 0.35f));
                    c = Color.Lerp(c, Sage, Coverage(product, u, v));
                    pixels[y * Size + x] = c;
                }
            }
            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.Apply();
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? "Assets");
            File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(path) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Default;
                importer.mipmapEnabled = false;
                importer.alphaIsTransparency = false;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.maxTextureSize = Size;
                importer.SaveAndReimport();
            }
        }

        /// <summary>How much of the pixel at (u, v) the product's mark covers, anti-aliased over about a pixel.</summary>
        static float Coverage(CompanionProduct product, float u, float v)
        {
            const float aa = 2f / Size * 1.2f;
            float d;
            switch (product)
            {
                case CompanionProduct.Scan:
                {
                    // Four corner brackets and a centre dot.
                    float ax = Mathf.Abs(u), ay = Mathf.Abs(v);
                    float outer = Mathf.Max(ax, ay) - 0.56f;
                    float inner = Mathf.Max(ax, ay) - 0.46f;
                    float ring = Mathf.Max(outer, -inner);
                    // Keep only the corners: cut away the middle of each side.
                    float corners = Mathf.Max(ring, 0.24f - Mathf.Min(ax, ay));
                    float dot = Mathf.Sqrt(u * u + v * v) - 0.12f;
                    d = Mathf.Min(corners, dot);
                    break;
                }
                case CompanionProduct.Avatar:
                {
                    float head = Mathf.Sqrt(u * u + (v - 0.2f) * (v - 0.2f)) - 0.24f;
                    // Shoulders: the top half of an ellipse, below the head.
                    float ex = u / 0.5f, ey = (v + 0.48f) / 0.36f;
                    float shoulders = (Mathf.Sqrt(ex * ex + ey * ey) - 1f) * 0.36f;
                    shoulders = Mathf.Max(shoulders, -(v + 0.48f));
                    d = Mathf.Min(head, shoulders);
                    break;
                }
                default:
                {
                    float r = Mathf.Sqrt(u * u + v * v);
                    float ring = Mathf.Abs(r - 0.56f) - 0.05f;
                    // A diamond needle pointing north.
                    float needle = Mathf.Abs(u) / 0.14f + Mathf.Abs(v) / 0.46f - 1f;
                    needle *= 0.14f;
                    d = Mathf.Min(ring, needle);
                    break;
                }
            }
            return Mathf.Clamp01(0.5f - d / aa);
        }
    }
}
