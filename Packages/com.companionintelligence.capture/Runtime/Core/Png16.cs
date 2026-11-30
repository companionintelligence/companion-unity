using System;
using System.IO;
using System.IO.Compression;

namespace Companion.Capture
{
    /// A 16-bit greyscale PNG: the format of a keyframe's depth map (Companion-Scan docs/pipelines/keyframe-depth.md).
    ///
    /// One sample per pixel, big-endian as PNG stores 16-bit samples, rows top to bottom, not interlaced, every row
    /// with filter type 0. Unity's own encoder lives outside this engine-free assembly, and this one is small enough to
    /// test byte for byte.
    public static class Png16
    {
        private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static uint[] _crcTable;

        /// The PNG of a width by height image whose sample at (x, y), row 0 at the top, is samples[y * width + x].
        public static byte[] Encode(int width, int height, ushort[] samples)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "a PNG needs a positive size");
            if (samples == null || samples.Length != width * height)
            {
                throw new ArgumentException("samples must hold width * height values", nameof(samples));
            }
            int rowBytes = 1 + width * 2;
            var raw = new byte[rowBytes * height];
            for (int y = 0; y < height; y++)
            {
                int row = y * rowBytes;
                raw[row] = 0; // filter type: none
                for (int x = 0; x < width; x++)
                {
                    ushort s = samples[y * width + x];
                    raw[row + 1 + x * 2] = (byte)(s >> 8);
                    raw[row + 2 + x * 2] = (byte)s;
                }
            }

            var header = new byte[13];
            WriteUInt32(header, 0, (uint)width);
            WriteUInt32(header, 4, (uint)height);
            header[8] = 16; // bit depth
            header[9] = 0;  // colour type: greyscale
            header[10] = 0; // compression: deflate
            header[11] = 0; // filter method
            header[12] = 0; // interlace: none

            using (var png = new MemoryStream())
            {
                png.Write(Signature, 0, Signature.Length);
                WriteChunk(png, "IHDR", header);
                WriteChunk(png, "IDAT", Zlib(raw));
                WriteChunk(png, "IEND", Array.Empty<byte>());
                return png.ToArray();
            }
        }

        /// A zlib stream (RFC 1950) of `data`: header, deflate body, Adler-32 of the uncompressed bytes.
        internal static byte[] Zlib(byte[] data)
        {
            using (var output = new MemoryStream())
            {
                output.WriteByte(0x78);
                output.WriteByte(0x9C);
                using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, true))
                {
                    deflate.Write(data, 0, data.Length);
                }
                uint adler = Adler32(data);
                output.WriteByte((byte)(adler >> 24));
                output.WriteByte((byte)(adler >> 16));
                output.WriteByte((byte)(adler >> 8));
                output.WriteByte((byte)adler);
                return output.ToArray();
            }
        }

        internal static uint Adler32(byte[] data)
        {
            const uint Mod = 65521;
            uint a = 1, b = 0;
            foreach (byte value in data)
            {
                a = (a + value) % Mod;
                b = (b + a) % Mod;
            }
            return (b << 16) | a;
        }

        internal static uint Crc32(byte[] data, int offset, int count)
        {
            uint[] table = _crcTable ?? (_crcTable = BuildCrcTable());
            uint crc = 0xFFFFFFFF;
            for (int i = offset; i < offset + count; i++) crc = table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFF;
        }

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        private static void WriteChunk(Stream stream, string type, byte[] data)
        {
            var length = new byte[4];
            WriteUInt32(length, 0, (uint)data.Length);
            stream.Write(length, 0, 4);
            var typed = new byte[4 + data.Length];
            for (int i = 0; i < 4; i++) typed[i] = (byte)type[i];
            Buffer.BlockCopy(data, 0, typed, 4, data.Length);
            stream.Write(typed, 0, typed.Length);
            var crc = new byte[4];
            WriteUInt32(crc, 0, Crc32(typed, 0, typed.Length));
            stream.Write(crc, 0, 4);
        }

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }
    }
}
