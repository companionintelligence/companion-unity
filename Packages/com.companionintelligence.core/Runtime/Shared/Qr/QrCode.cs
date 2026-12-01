/*
 * QR Code generator library, ported to C# for Companion Core from the TypeScript version
 *
 * Copyright (c) Project Nayuki. (MIT License)
 * https://www.nayuki.io/page/qr-code-generator-library
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy of
 * this software and associated documentation files (the "Software"), to deal in
 * the Software without restriction, including without limitation the rights to
 * use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
 * the Software, and to permit persons to whom the Software is furnished to do so,
 * subject to the following conditions:
 * - The above copyright notice and this permission notice shall be included in
 *   all copies or substantial portions of the Software.
 * - The Software is provided "as is", without warranty of any kind, express or
 *   implied, including but not limited to the warranties of merchantability,
 *   fitness for a particular purpose and noninfringement. In no event shall the
 *   authors or copyright holders be liable for any claim, damages or other
 *   liability, whether in an action of contract, tort or otherwise, arising from,
 *   out of or in connection with the Software or the use or other dealings in the
 *   Software.
 */

// Ported from nayuki/QR-Code-generator, typescript-javascript/qrcodegen.ts, as Companion-Scan vendors it unchanged
// (src/third-party/qrcodegen/qrcodegen.ts). What the port keeps and leaves out:
//  - Kept: byte mode, all four error correction levels, versions 1 to 40, the automatic or forced mask with Nayuki's
//    penalty score, the format and version bits, and the ECC boost (encodeSegments' boostEcl), all as in the source.
//  - Left out: the numeric, alphanumeric, kanji and ECI segment modes, and mixing segments. A URL goes in byte mode.
// Tests/Editor/QrCodeTests.cs checks the port against matrices dumped from the TypeScript (Tests/Fixtures~/qr-golden),
// bit for bit. The port is listed in the core package's README, under "Third-party code".

using System;
using System.Collections.Generic;
using System.Text;

namespace Companion.Core.Qr
{
    /// <summary>The error correction level of a QR Code: how much of the symbol may be lost and still read.</summary>
    public enum QrEcc
    {
        /// <summary>About 7% of the codewords may be wrong.</summary>
        Low = 0,
        /// <summary>About 15%.</summary>
        Medium = 1,
        /// <summary>About 25%.</summary>
        Quartile = 2,
        /// <summary>About 30%.</summary>
        High = 3,
    }

    /// <summary>
    /// A QR Code symbol (Model 2, ISO/IEC 18004): an immutable square grid of dark and light modules. Make one with
    /// <see cref="EncodeText"/> or <see cref="EncodeBytes"/>; read it with <see cref="GetModule"/>. Engine-free: Companion
    /// Core's UI draws it into a texture (<c>QrTexture</c>). Ported from Project Nayuki's QR Code generator (MIT; see the
    /// notice at the top of this file).
    /// </summary>
    public sealed class QrCode
    {
        public const int MinVersion = 1;
        public const int MaxVersion = 40;

        /// <summary>The version, 1 to 40, which sets the size.</summary>
        public int Version { get; }

        /// <summary>Modules on a side: <c>Version * 4 + 17</c>, 21 to 177. The quiet zone around the symbol is not counted.</summary>
        public int Size { get; }

        /// <summary>The level the symbol has: the level asked for, or higher when the boost raised it.</summary>
        public QrEcc ErrorCorrection { get; }

        /// <summary>The mask pattern applied, 0 to 7 (the chosen one when the mask was automatic).</summary>
        public int Mask { get; }

        // The modules, [y, x]: true is dark. Fixed once the constructor ends.
        private readonly bool[,] _modules;
        // The function modules (finders, timing, alignment, format and version bits), which masking leaves alone.
        // Only used while the constructor runs.
        private bool[,] _isFunction;

        /// <summary>
        /// The QR Code of <paramref name="text"/>'s UTF-8 bytes in byte mode, in the smallest version that holds them, at
        /// <paramref name="ecl"/> or higher (<see cref="EncodeBytes"/>'s boost).
        /// </summary>
        public static QrCode EncodeText(string text, QrEcc ecl = QrEcc.Medium, bool boostEcl = true)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            return EncodeBytes(Encoding.UTF8.GetBytes(text), ecl, MinVersion, MaxVersion, -1, boostEcl);
        }

        /// <summary>
        /// The QR Code of <paramref name="data"/> in byte mode, in the smallest version from <paramref name="minVersion"/>
        /// to <paramref name="maxVersion"/> that holds it. With <paramref name="boostEcl"/> the level is raised while the data
        /// still fits that version (Nayuki's default). <paramref name="mask"/> forces a mask pattern (0 to 7); -1 picks the
        /// one with the lowest penalty. Throws <see cref="ArgumentException"/> when the data does not fit
        /// <paramref name="maxVersion"/> (at most 2331 bytes at <see cref="QrEcc.Medium"/>).
        /// </summary>
        public static QrCode EncodeBytes(byte[] data, QrEcc ecl = QrEcc.Medium, int minVersion = MinVersion, int maxVersion = MaxVersion,
                                         int mask = -1, bool boostEcl = true)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (!(MinVersion <= minVersion && minVersion <= maxVersion && maxVersion <= MaxVersion) || mask < -1 || mask > 7)
                throw new ArgumentOutOfRangeException(nameof(mask), "Invalid value");

            // The smallest version that holds the data.
            int version;
            int dataUsedBits;
            for (version = minVersion; ; version++)
            {
                int dataCapacityBits = NumDataCodewords(version, ecl) * 8;
                int usedBits = TotalBits(data.Length, version);
                if (usedBits <= dataCapacityBits)
                {
                    dataUsedBits = usedBits;
                    break;
                }
                if (version >= maxVersion)
                    throw new ArgumentException("Data too long for a QR Code of version " + maxVersion + " (" + data.Length + " bytes)", nameof(data));
            }

            // Raise the level while the data still fits this version.
            foreach (QrEcc newEcl in new[] { QrEcc.Medium, QrEcc.Quartile, QrEcc.High })
            {
                if (boostEcl && dataUsedBits <= NumDataCodewords(version, newEcl) * 8) ecl = newEcl;
            }

            // The one byte segment: its mode, its length, its bytes.
            var bb = new List<bool>(dataUsedBits + 16);
            AppendBits(ByteModeBits, 4, bb);
            AppendBits(data.Length, CharCountBits(version), bb);
            foreach (byte b in data) AppendBits(b, 8, bb);
            if (bb.Count != dataUsedBits) throw new InvalidOperationException("Assertion error");

            // The terminator, then zeros up to a byte.
            int capacityBits = NumDataCodewords(version, ecl) * 8;
            if (bb.Count > capacityBits) throw new InvalidOperationException("Assertion error");
            AppendBits(0, Math.Min(4, capacityBits - bb.Count), bb);
            AppendBits(0, (8 - bb.Count % 8) % 8, bb);
            if (bb.Count % 8 != 0) throw new InvalidOperationException("Assertion error");

            // Alternating pad bytes up to the capacity.
            for (int padByte = 0xEC; bb.Count < capacityBits; padByte ^= 0xEC ^ 0x11) AppendBits(padByte, 8, bb);

            // Packed into bytes, big endian.
            var dataCodewords = new byte[bb.Count / 8];
            for (int i = 0; i < bb.Count; i++)
            {
                if (bb[i]) dataCodewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            }
            return new QrCode(version, ecl, dataCodewords, mask);
        }

        /// <summary>
        /// The low-level constructor: a symbol of <paramref name="version"/> at <paramref name="ecl"/> from its data
        /// codewords (segment headers and padding included, error correction excluded), with <paramref name="mask"/>
        /// (0 to 7, or -1 for the automatic choice). Most code wants <see cref="EncodeBytes"/>.
        /// </summary>
        public QrCode(int version, QrEcc ecl, byte[] dataCodewords, int mask)
        {
            if (version < MinVersion || version > MaxVersion) throw new ArgumentOutOfRangeException(nameof(version), "Version value out of range");
            if (mask < -1 || mask > 7) throw new ArgumentOutOfRangeException(nameof(mask), "Mask value out of range");
            if (dataCodewords == null) throw new ArgumentNullException(nameof(dataCodewords));
            Version = version;
            Size = version * 4 + 17;
            ErrorCorrection = ecl;
            _modules = new bool[Size, Size];
            _isFunction = new bool[Size, Size];

            DrawFunctionPatterns();
            byte[] allCodewords = AddEccAndInterleave(dataCodewords);
            DrawCodewords(allCodewords);

            if (mask == -1)
            {
                // The mask with the lowest penalty; ties go to the lower number.
                int minPenalty = 1000000000;
                for (int i = 0; i < 8; i++)
                {
                    ApplyMask(i);
                    DrawFormatBits(i);
                    int penalty = GetPenaltyScore();
                    if (penalty < minPenalty)
                    {
                        mask = i;
                        minPenalty = penalty;
                    }
                    ApplyMask(i); // XOR again: undone
                }
            }
            if (mask < 0 || mask > 7) throw new InvalidOperationException("Assertion error");
            Mask = mask;
            ApplyMask(mask);
            DrawFormatBits(mask);
            _isFunction = null;
        }

        /// <summary>True for a dark module at (<paramref name="x"/>, <paramref name="y"/>), from the top left; false for a light one or outside the symbol.</summary>
        public bool GetModule(int x, int y) => 0 <= x && x < Size && 0 <= y && y < Size && _modules[y, x];

        /// <summary>"version 5, level M, mask 2": for logs and test messages.</summary>
        public override string ToString() => "version " + Version + ", level " + "LMQH"[(int)ErrorCorrection] + ", mask " + Mask;

        // ── Function modules ─────────────────────────────────────────────────────────────────────────────────────────

        private void DrawFunctionPatterns()
        {
            // Timing patterns.
            for (int i = 0; i < Size; i++)
            {
                SetFunctionModule(6, i, i % 2 == 0);
                SetFunctionModule(i, 6, i % 2 == 0);
            }

            // Three finder patterns (every corner but the bottom right); they overwrite some timing modules.
            DrawFinderPattern(3, 3);
            DrawFinderPattern(Size - 4, 3);
            DrawFinderPattern(3, Size - 4);

            // Alignment patterns, except on the three finder corners.
            int[] alignPatPos = GetAlignmentPatternPositions();
            int numAlign = alignPatPos.Length;
            for (int i = 0; i < numAlign; i++)
            {
                for (int j = 0; j < numAlign; j++)
                {
                    if (!(i == 0 && j == 0 || i == 0 && j == numAlign - 1 || i == numAlign - 1 && j == 0))
                        DrawAlignmentPattern(alignPatPos[i], alignPatPos[j]);
                }
            }

            // Configuration data: a dummy mask's format bits (overwritten later) and the version bits.
            DrawFormatBits(0);
            DrawVersion();
        }

        /// <summary>Both copies of the format bits (with their own error correction) for this level and <paramref name="mask"/>.</summary>
        private void DrawFormatBits(int mask)
        {
            int data = FormatBits(ErrorCorrection) << 3 | mask; // level is uint2, mask is uint3
            int rem = data;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = (data << 10 | rem) ^ 0x5412; // uint15
            if (bits >> 15 != 0) throw new InvalidOperationException("Assertion error");

            // The first copy.
            for (int i = 0; i <= 5; i++) SetFunctionModule(8, i, GetBit(bits, i));
            SetFunctionModule(8, 7, GetBit(bits, 6));
            SetFunctionModule(8, 8, GetBit(bits, 7));
            SetFunctionModule(7, 8, GetBit(bits, 8));
            for (int i = 9; i < 15; i++) SetFunctionModule(14 - i, 8, GetBit(bits, i));

            // The second copy.
            for (int i = 0; i < 8; i++) SetFunctionModule(Size - 1 - i, 8, GetBit(bits, i));
            for (int i = 8; i < 15; i++) SetFunctionModule(8, Size - 15 + i, GetBit(bits, i));
            SetFunctionModule(8, Size - 8, true); // always dark
        }

        /// <summary>Both copies of the version bits (with their own error correction), for versions 7 to 40.</summary>
        private void DrawVersion()
        {
            if (Version < 7) return;
            int rem = Version; // uint6, 7 to 40
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int bits = Version << 12 | rem; // uint18
            if (bits >> 18 != 0) throw new InvalidOperationException("Assertion error");

            for (int i = 0; i < 18; i++)
            {
                bool color = GetBit(bits, i);
                int a = Size - 11 + i % 3;
                int b = i / 3;
                SetFunctionModule(a, b, color);
                SetFunctionModule(b, a, color);
            }
        }

        /// <summary>A 9 by 9 finder pattern with its separator, centred on (x, y); parts outside the symbol are skipped.</summary>
        private void DrawFinderPattern(int x, int y)
        {
            for (int dy = -4; dy <= 4; dy++)
            {
                for (int dx = -4; dx <= 4; dx++)
                {
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy)); // Chebyshev distance
                    int xx = x + dx, yy = y + dy;
                    if (0 <= xx && xx < Size && 0 <= yy && yy < Size) SetFunctionModule(xx, yy, dist != 2 && dist != 4);
                }
            }
        }

        /// <summary>A 5 by 5 alignment pattern centred on (x, y), wholly inside the symbol.</summary>
        private void DrawAlignmentPattern(int x, int y)
        {
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++) SetFunctionModule(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        }

        private void SetFunctionModule(int x, int y, bool isDark)
        {
            _modules[y, x] = isDark;
            _isFunction[y, x] = true;
        }

        // ── Codewords and masking ────────────────────────────────────────────────────────────────────────────────────

        /// <summary>The data codewords split into blocks, each with its Reed-Solomon codewords, then interleaved.</summary>
        private byte[] AddEccAndInterleave(byte[] data)
        {
            int ver = Version;
            int ecl = (int)ErrorCorrection;
            if (data.Length != NumDataCodewords(ver, ErrorCorrection)) throw new ArgumentException("Invalid argument", nameof(data));

            int numBlocks = NumErrorCorrectionBlocks[ecl, ver];
            int blockEccLen = EccCodewordsPerBlock[ecl, ver];
            int rawCodewords = NumRawDataModules(ver) / 8;
            int numShortBlocks = numBlocks - rawCodewords % numBlocks;
            int shortBlockLen = rawCodewords / numBlocks;

            // Every block as long as a long one (shortBlockLen + 1): a short block has a zero after its data, which the
            // interleave skips. Each ends with its error correction.
            var blocks = new byte[numBlocks][];
            byte[] rsDiv = ReedSolomonComputeDivisor(blockEccLen);
            for (int i = 0, k = 0; i < numBlocks; i++)
            {
                int datLen = shortBlockLen - blockEccLen + (i < numShortBlocks ? 0 : 1);
                var dat = new byte[datLen];
                Array.Copy(data, k, dat, 0, datLen);
                k += datLen;
                byte[] ecc = ReedSolomonComputeRemainder(dat, rsDiv);
                var block = new byte[shortBlockLen + 1];
                Array.Copy(dat, block, datLen);
                Array.Copy(ecc, 0, block, block.Length - blockEccLen, blockEccLen);
                blocks[i] = block;
            }

            // Interleave, not concatenate: the first byte of every block, then the second, and so on.
            var result = new byte[rawCodewords];
            int n = 0;
            for (int i = 0; i < blocks[0].Length; i++)
            {
                for (int j = 0; j < blocks.Length; j++)
                {
                    if (i != shortBlockLen - blockEccLen || j >= numShortBlocks) result[n++] = blocks[j][i];
                }
            }
            if (n != rawCodewords) throw new InvalidOperationException("Assertion error");
            return result;
        }

        /// <summary>Draws the codewords over the whole data area in the zigzag order. Remainder bits stay light.</summary>
        private void DrawCodewords(byte[] data)
        {
            if (data.Length != NumRawDataModules(Version) / 8) throw new ArgumentException("Invalid argument", nameof(data));
            int i = 0; // bit index into the data
            for (int right = Size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5; // the vertical timing column
                for (int vert = 0; vert < Size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? Size - 1 - vert : vert;
                        if (!_isFunction[y, x] && i < data.Length * 8)
                        {
                            _modules[y, x] = GetBit(data[i >> 3], 7 - (i & 7));
                            i++;
                        }
                    }
                }
            }
            if (i != data.Length * 8) throw new InvalidOperationException("Assertion error");
        }

        /// <summary>XORs the data modules with mask pattern <paramref name="mask"/>; applying it twice undoes it.</summary>
        private void ApplyMask(int mask)
        {
            if (mask < 0 || mask > 7) throw new ArgumentOutOfRangeException(nameof(mask), "Mask value out of range");
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    bool invert;
                    switch (mask)
                    {
                        case 0: invert = (x + y) % 2 == 0; break;
                        case 1: invert = y % 2 == 0; break;
                        case 2: invert = x % 3 == 0; break;
                        case 3: invert = (x + y) % 3 == 0; break;
                        case 4: invert = (x / 3 + y / 2) % 2 == 0; break;
                        case 5: invert = x * y % 2 + x * y % 3 == 0; break;
                        case 6: invert = (x * y % 2 + x * y % 3) % 2 == 0; break;
                        default: invert = ((x + y) % 2 + x * y % 3) % 2 == 0; break;
                    }
                    if (!_isFunction[y, x] && invert) _modules[y, x] = !_modules[y, x];
                }
            }
        }

        /// <summary>Nayuki's penalty for the modules as they are: runs, 2 by 2 blocks, finder-like patterns and the dark share.</summary>
        private int GetPenaltyScore()
        {
            int result = 0;
            var runHistory = new int[7];

            // Runs of one colour in each row, and finder-like patterns.
            for (int y = 0; y < Size; y++)
            {
                bool runColor = false;
                int runX = 0;
                Array.Clear(runHistory, 0, runHistory.Length);
                for (int x = 0; x < Size; x++)
                {
                    if (_modules[y, x] == runColor)
                    {
                        runX++;
                        if (runX == 5) result += PenaltyN1;
                        else if (runX > 5) result++;
                    }
                    else
                    {
                        FinderPenaltyAddHistory(runX, runHistory);
                        if (!runColor) result += FinderPenaltyCountPatterns(runHistory) * PenaltyN3;
                        runColor = _modules[y, x];
                        runX = 1;
                    }
                }
                result += FinderPenaltyTerminateAndCount(runColor, runX, runHistory) * PenaltyN3;
            }
            // The same down each column.
            for (int x = 0; x < Size; x++)
            {
                bool runColor = false;
                int runY = 0;
                Array.Clear(runHistory, 0, runHistory.Length);
                for (int y = 0; y < Size; y++)
                {
                    if (_modules[y, x] == runColor)
                    {
                        runY++;
                        if (runY == 5) result += PenaltyN1;
                        else if (runY > 5) result++;
                    }
                    else
                    {
                        FinderPenaltyAddHistory(runY, runHistory);
                        if (!runColor) result += FinderPenaltyCountPatterns(runHistory) * PenaltyN3;
                        runColor = _modules[y, x];
                        runY = 1;
                    }
                }
                result += FinderPenaltyTerminateAndCount(runColor, runY, runHistory) * PenaltyN3;
            }

            // 2 by 2 blocks of one colour.
            for (int y = 0; y < Size - 1; y++)
            {
                for (int x = 0; x < Size - 1; x++)
                {
                    bool color = _modules[y, x];
                    if (color == _modules[y, x + 1] && color == _modules[y + 1, x] && color == _modules[y + 1, x + 1]) result += PenaltyN2;
                }
            }

            // The balance of dark and light: the smallest k >= 0 with (45 - 5k)% <= dark share <= (55 + 5k)%.
            int dark = 0;
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    if (_modules[y, x]) dark++;
                }
            }
            int total = Size * Size; // odd, so the share is never exactly a half
            int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
            if (k < 0 || k > 9) throw new InvalidOperationException("Assertion error");
            result += k * PenaltyN4;
            if (result < 0 || result > 2568888) throw new InvalidOperationException("Assertion error");
            return result;
        }

        /// <summary>The positions of the alignment patterns on both axes, ascending (none for version 1).</summary>
        private int[] GetAlignmentPatternPositions()
        {
            if (Version == 1) return new int[0];
            int numAlign = Version / 7 + 2;
            int step = (Version * 8 + numAlign * 3 + 5) / (numAlign * 4 - 4) * 2;
            var result = new int[numAlign];
            result[0] = 6;
            for (int i = numAlign - 1, pos = Size - 7; i >= 1; i--, pos -= step) result[i] = pos;
            return result;
        }

        // ── Helpers for the penalty ──────────────────────────────────────────────────────────────────────────────────

        /// <summary>0, 1 or 2 finder-like patterns at the end of the history; call it just after a light run is added.</summary>
        private int FinderPenaltyCountPatterns(int[] runHistory)
        {
            int n = runHistory[1];
            if (n > Size * 3) throw new InvalidOperationException("Assertion error");
            bool core = n > 0 && runHistory[2] == n && runHistory[3] == n * 3 && runHistory[4] == n && runHistory[5] == n;
            return (core && runHistory[0] >= n * 4 && runHistory[6] >= n ? 1 : 0)
                 + (core && runHistory[6] >= n * 4 && runHistory[0] >= n ? 1 : 0);
        }

        /// <summary>Ends a row or column: closes the last run, adds the light border, and counts the patterns.</summary>
        private int FinderPenaltyTerminateAndCount(bool currentRunColor, int currentRunLength, int[] runHistory)
        {
            if (currentRunColor)
            {
                // Closes a dark run.
                FinderPenaltyAddHistory(currentRunLength, runHistory);
                currentRunLength = 0;
            }
            currentRunLength += Size; // the light border after the last run
            FinderPenaltyAddHistory(currentRunLength, runHistory);
            return FinderPenaltyCountPatterns(runHistory);
        }

        /// <summary>Pushes a run length to the front of the history and drops the oldest.</summary>
        private void FinderPenaltyAddHistory(int currentRunLength, int[] runHistory)
        {
            if (runHistory[0] == 0) currentRunLength += Size; // the light border before the first run
            Array.Copy(runHistory, 0, runHistory, 1, runHistory.Length - 1);
            runHistory[0] = currentRunLength;
        }

        // ── Tables and pure functions ────────────────────────────────────────────────────────────────────────────────

        /// <summary>Data bits a symbol of <paramref name="ver"/> holds once the function modules are left out, remainder bits included.</summary>
        private static int NumRawDataModules(int ver)
        {
            if (ver < MinVersion || ver > MaxVersion) throw new ArgumentOutOfRangeException(nameof(ver), "Version number out of range");
            int result = (16 * ver + 128) * ver + 64;
            if (ver >= 2)
            {
                int numAlign = ver / 7 + 2;
                result -= (25 * numAlign - 10) * numAlign - 55;
                if (ver >= 7) result -= 36;
            }
            if (result < 208 || result > 29648) throw new InvalidOperationException("Assertion error");
            return result;
        }

        /// <summary>The 8-bit data codewords (error correction left out) a symbol of <paramref name="ver"/> holds at <paramref name="ecl"/>.</summary>
        internal static int NumDataCodewords(int ver, QrEcc ecl) =>
            NumRawDataModules(ver) / 8 - EccCodewordsPerBlock[(int)ecl, ver] * NumErrorCorrectionBlocks[(int)ecl, ver];

        /// <summary>The Reed-Solomon generator polynomial of <paramref name="degree"/>, highest power first, its leading 1 left out.</summary>
        private static byte[] ReedSolomonComputeDivisor(int degree)
        {
            if (degree < 1 || degree > 255) throw new ArgumentOutOfRangeException(nameof(degree), "Degree out of range");
            var result = new byte[degree];
            result[degree - 1] = 1; // the monomial x^0
            // The product (x - r^0)(x - r^1)...(x - r^{degree-1}), r = 0x02, a generator of GF(2^8/0x11D).
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < result.Length; j++)
                {
                    result[j] = ReedSolomonMultiply(result[j], root);
                    if (j + 1 < result.Length) result[j] ^= result[j + 1];
                }
                root = ReedSolomonMultiply(root, 0x02);
            }
            return result;
        }

        /// <summary>The Reed-Solomon codewords of <paramref name="data"/> for <paramref name="divisor"/>.</summary>
        private static byte[] ReedSolomonComputeRemainder(byte[] data, byte[] divisor)
        {
            var result = new byte[divisor.Length];
            foreach (byte b in data)
            {
                int factor = b ^ result[0];
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[result.Length - 1] = 0;
                for (int i = 0; i < result.Length; i++) result[i] ^= ReedSolomonMultiply(divisor[i], factor);
            }
            return result;
        }

        /// <summary>The product of two elements of GF(2^8/0x11D).</summary>
        private static byte ReedSolomonMultiply(int x, int y)
        {
            if (x >> 8 != 0 || y >> 8 != 0) throw new ArgumentOutOfRangeException(nameof(x), "Byte out of range");
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return (byte)z;
        }

        /// <summary>The level's two format bits (L 01, M 00, Q 11, H 10).</summary>
        private static int FormatBits(QrEcc ecl)
        {
            switch (ecl)
            {
                case QrEcc.Low: return 1;
                case QrEcc.Medium: return 0;
                case QrEcc.Quartile: return 3;
                default: return 2;
            }
        }

        /// <summary>The byte mode's indicator.</summary>
        private const int ByteModeBits = 0x4;

        /// <summary>The width of the byte mode's length field: 8 bits up to version 9, 16 from version 10.</summary>
        private static int CharCountBits(int version) => version < 10 ? 8 : 16;

        /// <summary>The bits one byte segment of <paramref name="length"/> needs at <paramref name="version"/>; int.MaxValue when its length does not fit the field.</summary>
        private static int TotalBits(int length, int version)
        {
            int ccbits = CharCountBits(version);
            if (length >= 1 << ccbits) return int.MaxValue;
            return 4 + ccbits + length * 8;
        }

        private static void AppendBits(int val, int len, List<bool> bb)
        {
            if (len < 0 || len > 31 || val >> len != 0) throw new ArgumentOutOfRangeException(nameof(val), "Value out of range");
            for (int i = len - 1; i >= 0; i--) bb.Add(((val >> i) & 1) != 0);
        }

        private static bool GetBit(int x, int i) => ((x >> i) & 1) != 0;

        // The penalty weights.
        private const int PenaltyN1 = 3;
        private const int PenaltyN2 = 3;
        private const int PenaltyN3 = 40;
        private const int PenaltyN4 = 10;

        // [level, version]; index 0 of each row pads the versions to start at 1.
        private static readonly int[,] EccCodewordsPerBlock =
        {
            //0,  1,  2,  3,  4,  5,  6,  7,  8,  9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40
            { -1,  7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 }, // Low
            { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28 }, // Medium
            { -1, 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 }, // Quartile
            { -1, 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 }, // High
        };

        private static readonly int[,] NumErrorCorrectionBlocks =
        {
            //0, 1, 2, 3, 4, 5, 6, 7, 8, 9,10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40
            { -1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4,  4,  4,  4,  4,  6,  6,  6,  6,  7,  8,  8,  9,  9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25 }, // Low
            { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5,  5,  8,  9,  9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49 }, // Medium
            { -1, 1, 1, 2, 2, 4, 4, 6, 6, 8, 8,  8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 56, 59, 62, 65, 68 }, // Quartile
            { -1, 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81 }, // High
        };
    }
}
