using System;

namespace Companion.Capture
{
    /// How a phone is held, as Unity's ScreenOrientation reports it, without the engine type.
    public enum DisplayOrientation
    {
        Portrait,
        PortraitUpsideDown,
        LandscapeLeft,
        LandscapeRight,
    }

    /// Turns camera frames upright. Pure, so the tests check it on plain arrays.
    ///
    /// Two row orders meet here. An AR Foundation CPU image converted with no transformation is top-down: row 0 is the
    /// top of the picture. Unity texture data (WebCamTexture.GetPixels32, Texture2D.SetPixels32 and
    /// ImageConversion.EncodeArrayToJPG) is bottom-up: row 0 is the bottom. Upright works on top-down arrays; the two
    /// helpers below it take each source's order and return bottom-up rows ready for the JPEG encoder.
    public static class FrameOrientation
    {
        /// Returns the pixels turned clockwise by `rotationDegrees` (a multiple of 90) and then, when `flipVertical` is
        /// set, mirrored top to bottom, with their new size. Both the input and the output are read row by row from the
        /// top (top-down).
        public static T[] Upright<T>(T[] source, int width, int height, int rotationDegrees, bool flipVertical,
                                     out int uprightWidth, out int uprightHeight)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (width <= 0 || height <= 0 || source.Length != width * height)
            {
                throw new ArgumentException("the source length must equal width x height");
            }
            int angle = ((rotationDegrees % 360) + 360) % 360;
            if (angle % 90 != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rotationDegrees), "must be a multiple of 90");
            }

            bool quarterTurn = angle == 90 || angle == 270;
            uprightWidth = quarterTurn ? height : width;
            uprightHeight = quarterTurn ? width : height;
            var result = new T[uprightWidth * uprightHeight];
            for (int y = 0; y < uprightHeight; y++)
            {
                int row = flipVertical ? uprightHeight - 1 - y : y;
                for (int x = 0; x < uprightWidth; x++)
                {
                    int sourceX;
                    int sourceY;
                    switch (angle)
                    {
                        case 90:
                            sourceX = row;
                            sourceY = height - 1 - x;
                            break;
                        case 180:
                            sourceX = width - 1 - x;
                            sourceY = height - 1 - row;
                            break;
                        case 270:
                            sourceX = width - 1 - row;
                            sourceY = x;
                            break;
                        default:
                            sourceX = x;
                            sourceY = row;
                            break;
                    }
                    result[y * uprightWidth + x] = source[sourceY * width + sourceX];
                }
            }
            return result;
        }

        /// A top-down camera image (an AR Foundation CPU image converted with no transformation) turned clockwise by
        /// `rotationDegrees`, returned as bottom-up rows for ImageConversion.EncodeArrayToJPG.
        public static T[] TopDownToTextureRows<T>(T[] topDown, int width, int height, int rotationDegrees,
                                                  out int uprightWidth, out int uprightHeight)
        {
            // Turning, then mirroring top to bottom, leaves the turned picture's bottom row first.
            return Upright(topDown, width, height, rotationDegrees, true, out uprightWidth, out uprightHeight);
        }

        /// WebCamTexture pixels (bottom-up, as GetPixels32 returns them) made upright, returned as bottom-up rows.
        /// `videoRotationAngle` is the clockwise turn the texture needs to be shown upright, and `videoVerticallyMirrored`
        /// says whether it must also be mirrored top to bottom first, as a quad flipped in its own space and then turned
        /// would show it.
        ///
        /// Reading bottom-up rows as if they were top-down mirrors the picture, and a mirror reverses the sense of a
        /// turn, so the turn is applied backwards unless the mirror is applied too. (The Aura scaffold passed the angle
        /// unchanged, which turned 90° and 270° frames the wrong way when the texture was not mirrored.)
        public static T[] TextureRowsUpright<T>(T[] bottomUp, int width, int height, int videoRotationAngle,
                                                bool videoVerticallyMirrored, out int uprightWidth, out int uprightHeight)
        {
            if (videoVerticallyMirrored)
            {
                return Upright(bottomUp, width, height, videoRotationAngle, true, out uprightWidth, out uprightHeight);
            }
            return Upright(bottomUp, width, height, -videoRotationAngle, false, out uprightWidth, out uprightHeight);
        }

        /// The clockwise turn that makes a phone's back-camera CPU image upright for the way the phone is held.
        ///
        /// ARCore and ARKit both deliver the image in the sensor's orientation, which is upright when the phone is turned
        /// a quarter anticlockwise from portrait (Unity's LandscapeLeft: home button or bottom edge on the right). Held in
        /// portrait, the picture's top points to the phone's left edge, so it needs a quarter turn clockwise. This is the
        /// assumption a device run checks (the package README's phone check 2): a tablet whose sensor is mounted another
        /// way would need its own entry.
        public static int CpuImageRotationDegrees(DisplayOrientation orientation)
        {
            switch (orientation)
            {
                case DisplayOrientation.Portrait:
                    return 90;
                case DisplayOrientation.LandscapeRight:
                    return 180;
                case DisplayOrientation.PortraitUpsideDown:
                    return 270;
                default:
                    return 0;
            }
        }
    }
}
