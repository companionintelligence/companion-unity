using NUnit.Framework;
using UnityEngine;

namespace Companion.Build.Tests
{
    /// <summary>Android's two icon layers, made from a product's square icon (AdaptiveIcon).</summary>
    public class AdaptiveIconTests
    {
        static readonly Color32 Surface = new Color32(4, 22, 32, 255);
        static readonly Color32 Mark = new Color32(114, 221, 212, 255);

        /// <summary>A 64 px icon: the surface, with a 16 px square of the mark in the middle.</summary>
        static Texture2D Icon()
        {
            var icon = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            var pixels = new Color32[64 * 64];
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                    pixels[y * 64 + x] = x >= 24 && x < 40 && y >= 24 && y < 40 ? Mark : Surface;
            icon.SetPixels32(pixels);
            icon.Apply();
            return icon;
        }

        [Test]
        public void BackLayer_IsTheIconsCornerColour_Opaque()
        {
            var icon = Icon();
            AdaptiveIcon.Layers(icon, 108, out var back, out _);
            Object.DestroyImmediate(icon);
            Assert.AreEqual(108 * 108, back.Length);
            foreach (var pixel in back) Assert.AreEqual(Surface, pixel);
        }

        [Test]
        public void FrontLayer_IsTheWholeIcon_InTheMiddle72Of108_OnClear()
        {
            var icon = Icon();
            AdaptiveIcon.Layers(icon, 108, out _, out var front);
            Object.DestroyImmediate(icon);
            Color32 At(int x, int y) => front[y * 108 + x];

            // Outside the middle 72 of 108 (pixels 18 to 89) the layer is clear, so the back layer shows there.
            Assert.AreEqual(0, At(0, 0).a);
            Assert.AreEqual(0, At(17, 54).a);
            Assert.AreEqual(0, At(54, 90).a);
            // Inside it is the icon, opaque: its surface near the edge, its mark in the middle.
            Assert.AreEqual(255, At(19, 54).a);
            Assert.AreEqual(Surface, At(20, 54));
            Assert.AreEqual(Mark, At(54, 54));
        }

        [Test]
        public void Layers_AreMadeAtTheLargestSlot_108dpAtXxxhdpi()
        {
            Assert.AreEqual(432, AdaptiveIcon.Side);
            Assert.AreEqual(72f / 108f, AdaptiveIcon.Visible, 1e-6f);
        }
    }
}
