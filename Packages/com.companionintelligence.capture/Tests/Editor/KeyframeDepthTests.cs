// The depth map a keyframe carries (Companion-Scan docs/pipelines/keyframe-depth.md): the PNG it is written as, the
// arithmetic that makes it from an environment depth frame, and its record in the keyframe's meta. The server checks the
// same things on its side (Companion-Scan server/keyframe_depth.ts), so a field renamed here fails there too.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class KeyframeDepthTests
    {
        private static uint ReadUInt32(byte[] bytes, int offset)
        {
            return ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16) | ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];
        }

        // The checksums are computed here, bit by bit, apart from the encoder's own tables, so a wrong table fails.
        private static uint Crc32(byte[] data, int offset, int count)
        {
            uint crc = 0xFFFFFFFF;
            for (int i = offset; i < offset + count; i++)
            {
                crc ^= data[i];
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            return crc ^ 0xFFFFFFFF;
        }

        private static uint Adler32(byte[] data)
        {
            uint a = 1, b = 0;
            foreach (byte value in data)
            {
                a = (a + value) % 65521;
                b = (b + a) % 65521;
            }
            return (b << 16) | a;
        }

        /// The PNG's chunks in order, each checked against its CRC.
        private static List<KeyValuePair<string, byte[]>> Chunks(byte[] png)
        {
            var signature = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            for (int i = 0; i < 8; i++) Assert.AreEqual(signature[i], png[i], "PNG signature byte " + i);
            var chunks = new List<KeyValuePair<string, byte[]>>();
            int at = 8;
            while (at < png.Length)
            {
                int length = (int)ReadUInt32(png, at);
                string type = new string(new[] { (char)png[at + 4], (char)png[at + 5], (char)png[at + 6], (char)png[at + 7] });
                var data = new byte[length];
                Buffer.BlockCopy(png, at + 8, data, 0, length);
                Assert.AreEqual(Crc32(png, at + 4, 4 + length), ReadUInt32(png, at + 8 + length), type + " CRC");
                chunks.Add(new KeyValuePair<string, byte[]>(type, data));
                at += 12 + length;
            }
            Assert.AreEqual(png.Length, at, "the chunks fill the file exactly");
            return chunks;
        }

        private static byte[] Inflate(byte[] zlib)
        {
            Assert.AreEqual(0x78, zlib[0], "zlib header");
            Assert.AreEqual(0, ((zlib[0] << 8) | zlib[1]) % 31, "zlib header check bits");
            using (var input = new MemoryStream(zlib, 2, zlib.Length - 6))
            using (var inflate = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                inflate.CopyTo(output);
                byte[] raw = output.ToArray();
                Assert.AreEqual(Adler32(raw), ReadUInt32(zlib, zlib.Length - 4), "the Adler-32 of the rows");
                return raw;
            }
        }

        [Test]
        public void ThePng_Is16BitGreyscale_WithItsSamplesBigEndianAndRowZeroFirst()
        {
            var samples = new ushort[] { 0, 1, 258, 65535, 1500, 40000 }; // 3 wide, 2 high
            var chunks = Chunks(Png16.Encode(3, 2, samples));
            Assert.AreEqual(new[] { "IHDR", "IDAT", "IEND" }, chunks.ConvertAll(c => c.Key).ToArray());
            byte[] header = chunks[0].Value;
            Assert.AreEqual(3u, ReadUInt32(header, 0), "width");
            Assert.AreEqual(2u, ReadUInt32(header, 4), "height");
            Assert.AreEqual(16, header[8], "bit depth");
            Assert.AreEqual(0, header[9], "colour type: greyscale");
            Assert.AreEqual(0, header[12], "not interlaced");
            byte[] rows = Inflate(chunks[1].Value);
            Assert.AreEqual(2 * (1 + 3 * 2), rows.Length);
            for (int y = 0; y < 2; y++)
            {
                Assert.AreEqual(0, rows[y * 7], "row " + y + " has filter type none");
                for (int x = 0; x < 3; x++)
                {
                    int value = (rows[y * 7 + 1 + x * 2] << 8) | rows[y * 7 + 2 + x * 2];
                    Assert.AreEqual(samples[y * 3 + x], value, "sample (" + x + ", " + y + ")");
                }
            }
            Assert.AreEqual(0, chunks[2].Value.Length, "IEND is empty");
        }

        [Test]
        public void ThePng_RefusesASizeItsSamplesDoNotFill()
        {
            Assert.Throws<ArgumentException>(() => Png16.Encode(2, 2, new ushort[3]));
            Assert.Throws<ArgumentOutOfRangeException>(() => Png16.Encode(0, 2, new ushort[0]));
        }

        [Test]
        public void TheIntrinsics_PutTheFrustumEdgesOnTheImageEdges()
        {
            // A symmetric 90 degree view: the focal length is half the width, the centre the middle.
            PinholeIntrinsics square = DepthMath.FromFov(320, 320, -Math.PI / 4, Math.PI / 4, Math.PI / 4, -Math.PI / 4);
            Assert.AreEqual(160.0, square.Fx, 1e-9);
            Assert.AreEqual(160.0, square.Fy, 1e-9);
            Assert.AreEqual(160.0, square.Cx, 1e-9);
            Assert.AreEqual(160.0, square.Cy, 1e-9);

            // An offset view, as the Quest's eyes have: each edge's ray lands on its image edge (u right, v down).
            double left = -50 * Math.PI / 180, right = 40 * Math.PI / 180, up = 45 * Math.PI / 180, down = -35 * Math.PI / 180;
            PinholeIntrinsics k = DepthMath.FromFov(320, 240, left, right, up, down);
            Assert.AreEqual(0.0, k.Cx + k.Fx * Math.Tan(left), 1e-9, "the left edge is u = 0");
            Assert.AreEqual(320.0, k.Cx + k.Fx * Math.Tan(right), 1e-9, "the right edge is u = width");
            Assert.AreEqual(0.0, k.Cy - k.Fy * Math.Tan(up), 1e-9, "the top edge is v = 0");
            Assert.AreEqual(240.0, k.Cy - k.Fy * Math.Tan(down), 1e-9, "the bottom edge is v = height");
            Assert.IsTrue(k.IsValid);
        }

        [Test]
        public void TheDepthBuffer_BecomesMetres_AsArFoundationLinearisesIt()
        {
            // Infinite far plane (Meta's): distance = near / (1 - value).
            Assert.AreEqual(0.1, DepthMath.DepthBufferToMetres(0.0, 0.1, double.PositiveInfinity), 1e-12, "0 is the near plane");
            Assert.AreEqual(0.2, DepthMath.DepthBufferToMetres(0.5, 0.1, double.PositiveInfinity), 1e-12);
            Assert.AreEqual(2.0, DepthMath.DepthBufferToMetres(0.95, 0.1, double.PositiveInfinity), 1e-9);
            Assert.IsTrue(double.IsInfinity(Math.Abs(DepthMath.DepthBufferToMetres(1.0, 0.1, double.PositiveInfinity))), "1 is infinitely far");
            Assert.AreEqual(0.2, DepthMath.DepthBufferToMetres(0.5, 0.1, 0.05), 1e-12, "a far plane in front of the near one is the infinite projection");

            // A finite far plane: the value an OpenGL projection gives a point at z metres comes back as z.
            const double near = 0.1, far = 10.0;
            foreach (double z in new[] { 0.1, 0.5, 2.0, 7.5, 10.0 })
            {
                double ndc = ((far + near) / (far - near) - 2 * far * near / ((far - near) * z) + 1) / 2; // [0, 1]
                Assert.AreEqual(z, DepthMath.DepthBufferToMetres(ndc, near, far), 1e-9, "z = " + z);
            }
        }

        [Test]
        public void ADistance_IsWrittenInMillimetres_AndNoDataIsZero()
        {
            Assert.AreEqual(1235, DepthMath.ToMillimetres(1.2346), "rounded to the millimetre");
            Assert.AreEqual(200, DepthMath.ToMillimetres(0.2), "the nearest distance the sensor measures");
            Assert.AreEqual(0, DepthMath.ToMillimetres(0.19), "nearer than the sensor measures is no data");
            Assert.AreEqual(150, DepthMath.ToMillimetres(0.15, minMetres: 0.1), "the floor can be lowered");
            Assert.AreEqual(65535, DepthMath.ToMillimetres(65.535));
            Assert.AreEqual(0, DepthMath.ToMillimetres(70.0), "beyond 16 bits of millimetres is no data, not a clamp");
            Assert.AreEqual(0, DepthMath.ToMillimetres(double.NaN));
            Assert.AreEqual(0, DepthMath.ToMillimetres(double.PositiveInfinity));
            Assert.AreEqual(0, DepthMath.ToMillimetres(-1.0));
        }

        private static readonly FrameIntrinsics Frame = new FrameIntrinsics
        {
            FovYDeg = 72f, Aspect = 1f, Width = 1280, Height = 1280, SourceWidth = 1280, SourceHeight = 1280,
        };

        private static Dictionary<string, object> Parse(string json)
        {
            Assert.IsTrue(JsonText.TryParse(json, out object value, out string error), "the record is JSON: " + error + "\n" + json);
            return (Dictionary<string, object>)value;
        }

        [Test]
        public void TheRecord_CarriesTheDepthMapsCamera_InTheServersContract()
        {
            var depth = new KeyframeDepthRecord
            {
                Intrinsics = DepthMath.FromFov(320, 320, -0.8, 0.7, 0.75, -0.85),
                Pose = new PoseF(0.1f, 1.6f, -0.2f, 0f, 0.38268343f, 0f, 0.9238795f),
                TimestampNs = 123456789012,
                NearM = 0.1,
                FarM = double.PositiveInfinity,
            };
            var context = new KeyframeContext { Depth = depth };
            var root = Parse(KeyframeRecord.ToJson(4, 10.0, 1700000000000, 0, new PoseF(0, 1.6f, 0, 0, 0, 0, 1), Frame, context));
            var record = (Dictionary<string, object>)root["depth"];
            Assert.AreEqual(320.0, record["width"]);
            Assert.AreEqual(320.0, record["height"]);
            Assert.AreEqual("mm", record["units"]);
            Assert.AreEqual("z", record["kind"]);
            Assert.AreEqual("meta-environment-depth", record["source"]);
            Assert.AreEqual(123456789012.0, record["timestampNs"]);
            Assert.AreEqual(0.1, (double)record["nearM"], 1e-9);
            Assert.IsFalse(record.ContainsKey("farM"), "an infinite far plane is left out");
            var pose = (Dictionary<string, object>)record["pose"];
            Assert.AreEqual(1.6, (double)((Dictionary<string, object>)pose["position"])["y"], 1e-6);
            Assert.AreEqual(0.9238795, (double)((Dictionary<string, object>)pose["rotation"])["w"], 1e-6);
            var k = (Dictionary<string, object>)record["intrinsics"];
            Assert.AreEqual(depth.Intrinsics.Fx, (double)k["fx"], 1e-6);
            Assert.AreEqual(depth.Intrinsics.Cy, (double)k["cy"], 1e-6);
            Assert.AreEqual(new[] { "width", "height", "units", "kind", "pose", "intrinsics", "source", "timestampNs", "nearM" },
                            new List<string>(record.Keys).ToArray(), "exactly the contract's fields");
        }

        [Test]
        public void ARecordWithoutDepth_IsAsBefore()
        {
            string json = KeyframeRecord.ToJson(4, 10.0, 1700000000000, 0, new PoseF(0, 1.6f, 0, 0, 0, 0, 1), Frame, new KeyframeContext());
            Assert.IsFalse(Parse(json).ContainsKey("depth"));
            Assert.IsFalse(Parse(json).ContainsKey("depthMissing"));
        }

        [Test]
        public void ARecordThatShouldHaveDepth_SaysWhyItHasNone()
        {
            var context = new KeyframeContext { DepthMissing = "no occlusion frame received (occlusion subsystem not running)" };
            var root = Parse(KeyframeRecord.ToJson(4, 10.0, 1700000000000, 0, new PoseF(0, 1.6f, 0, 0, 0, 0, 1), Frame, context));
            Assert.AreEqual("no occlusion frame received (occlusion subsystem not running)", root["depthMissing"]);
            Assert.IsFalse(root.ContainsKey("depth"));

            context.Depth = new KeyframeDepthRecord { Intrinsics = DepthMath.FromFov(4, 4, -0.5, 0.5, 0.5, -0.5), Pose = PoseF.Identity };
            root = Parse(KeyframeRecord.ToJson(4, 10.0, 1700000000000, 0, new PoseF(0, 1.6f, 0, 0, 0, 0, 1), Frame, context));
            Assert.IsTrue(root.ContainsKey("depth"));
            Assert.IsFalse(root.ContainsKey("depthMissing"), "a frame with its depth map gives no reason for missing one");
        }

        [Test]
        public void TheDepthPartsName_SaysWhatItIs()
        {
            Assert.AreEqual("kf-12.depth.png", ScanServer.DepthUploadFileName(12));
        }

        [Test]
        public void TheQuestAndTheAura_ReadEnvironmentDepth()
        {
            Assert.IsTrue(CaptureProfile.ForDeviceId("quest3").EnvironmentDepth);
            Assert.IsTrue(CaptureProfile.ForDeviceId("aura").EnvironmentDepth, "Android XR's occlusion frame has the parts Meta's has");
            foreach (string id in new[] { "pico4pro", "android", "ios", "macos", "editor" })
            {
                Assert.IsFalse(CaptureProfile.ForDeviceId(id).EnvironmentDepth, id);
            }
        }
    }
}
