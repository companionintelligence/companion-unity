using Companion.Core.Qr;
using UnityEngine;

namespace Companion.Core.UI
{
    /// <summary>
    /// Draws a <see cref="QrCode"/> into a texture: one pixel per module by default, with the 4-module light quiet zone
    /// scanners need around the symbol, dark modules black on white. Point filtering keeps every module a sharp square
    /// however large it is drawn, and there are no mipmaps to blur it.
    /// </summary>
    public static class QrTexture
    {
        /// <summary>Light modules around the symbol on each side (ISO/IEC 18004's quiet zone).</summary>
        public const int QuietZone = 4;

        public static readonly Color32 Dark = new Color32(0, 0, 0, 255);
        public static readonly Color32 Light = new Color32(255, 255, 255, 255);

        /// <summary>
        /// A texture of <paramref name="code"/> with its quiet zone, <c>(Size + 8) * pixelsPerModule</c> pixels square. The
        /// symbol's top left module is at the texture's top left (a texture's rows run from the bottom). Destroy it when done.
        /// </summary>
        public static Texture2D Render(QrCode code, int pixelsPerModule = 1)
        {
            if (code == null) throw new System.ArgumentNullException(nameof(code));
            int scale = Mathf.Max(1, pixelsPerModule);
            int size = (code.Size + 2 * QuietZone) * scale;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, false)
            {
                name = "QR code (" + code + ")",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0,
                hideFlags = HideFlags.DontSave,
            };
            var pixels = new Color32[size * size];
            for (int py = 0; py < size; py++)
            {
                int y = (size - 1 - py) / scale - QuietZone;
                for (int px = 0; px < size; px++)
                {
                    int x = px / scale - QuietZone;
                    pixels[py * size + px] = code.GetModule(x, y) ? Dark : Light;
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        /// <summary>A sprite over all of <paramref name="texture"/>, for a UI Image. Destroy it with the texture.</summary>
        public static Sprite SpriteOf(Texture2D texture)
        {
            var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            sprite.name = texture.name;
            sprite.hideFlags = HideFlags.DontSave;
            return sprite;
        }
    }
}
