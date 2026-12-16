using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;

namespace Companion.Apps.Compass.Tests
{
    /// <summary>The pins' bands, and reading environment depth: where a point falls in a depth image, and what hides it.</summary>
    public class CompassPinsEditTests
    {
        [Test]
        public void HorizonKeepsNorthContinuousAndSeparatesDistanceBands()
        {
            Assert.AreEqual(2f, HorizonStrip.Offset(1, 359), .01);
            Assert.AreEqual(-2f, HorizonStrip.Offset(359, 1), .01);
            Assert.Less(HorizonStrip.Lane(249), HorizonStrip.Lane(250));
            Assert.Less(HorizonStrip.Lane(1999), HorizonStrip.Lane(2000));
            Assert.AreEqual(0, GuideArrow.Cue(-2));
            Assert.AreEqual(90, GuideArrow.Cue(91));
            Assert.AreEqual(GuideArrow.Cue(179), GuideArrow.Cue(-179));
        }

        [Test]
        public void StackedCards_NeverOverlap_WhateverTheirBands()
        {
            // Near and mid cards keep 64 mm of vertical clearance at 1 m (DepthScale shrinks farther ones), far labels at most
            // DepthScale(FarM) of that, the size of one just past the far band's edge; near and mid stand CardAboveEyeDeg above
            // eye level and far ones at it. Any two levels of one stack must clear each other by half of both heights.
            float tall = Mathf.Atan(0.064f) * Mathf.Rad2Deg, small = PlaceLabel.DepthScale(PlaceLabel.FarM) * tall;
            float[] bases = { PlaceLabel.CardAboveEyeDeg, PlaceLabel.CardAboveEyeDeg, 0f };
            float[] heights = { tall, tall, small };
            for (int a = 0; a < 3; a++)
            for (int b = 0; b < 3; b++)
            for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                if (i == j) continue;
                float gap = Mathf.Abs(bases[a] + PlaceLabel.RowOffsetDeg(i) - (bases[b] + PlaceLabel.RowOffsetDeg(j)));
                Assert.GreaterOrEqual(gap, (heights[a] + heights[b]) / 2f + 0.05f, $"band {a} level {i} against band {b} level {j}");
            }
            Assert.AreEqual(8.9f, PlaceLabel.CardWidthDeg, 0.1f, "labels closer than a card's width (156 mm at 1 m) stack");
        }

        [Test]
        public void TheStatusLine_SaysEachSourceShortly_WithTheMapLayersAsOne()
        {
            var failed = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Memories", "54"),
                new KeyValuePair<string, string>("Wikipedia", "50"),
                new KeyValuePair<string, string>("OpenStreetMap nature", "failed (Request timeout)"),
                new KeyValuePair<string, string>("OpenStreetMap infrastructure", "failed (Request timeout)"),
                new KeyValuePair<string, string>("OpenStreetMap buildings", "failed (Request timeout)"),
                new KeyValuePair<string, string>("Selected", "0"),
            };
            Assert.AreEqual("Memories 54 · Wikipedia 50 · OpenStreetMap failed (Request timeout)",
                Companion.Geo.Unity.PlaceFeed.Summarize(failed, new[] { "Selected" }));

            var some = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("OpenStreetMap nature", "12"),
                new KeyValuePair<string, string>("OpenStreetMap infrastructure", "failed (HTTP 502); showing the last 4"),
                new KeyValuePair<string, string>("OpenStreetMap buildings", "3"),
                new KeyValuePair<string, string>("Memories", "300 (the newest 300 of 900 pins)"),
            };
            Assert.AreEqual("OpenStreetMap 15, infrastructure failed (HTTP 502); showing the last 4 · Memories 300 (the newest 300 of 900 pins)",
                Companion.Geo.Unity.PlaceFeed.Summarize(some));
        }

        [Test]
        public void APlace_IsNearWithin50m_MidTo2km_FarBeyond()
        {
            Assert.AreEqual(PinBand.Near, PlaceLabel.BandFor(0));
            Assert.AreEqual(PinBand.Near, PlaceLabel.BandFor(50));
            Assert.AreEqual(PinBand.Mid, PlaceLabel.BandFor(50.5f));
            Assert.AreEqual(PinBand.Mid, PlaceLabel.BandFor(2000));
            Assert.AreEqual(PinBand.Far, PlaceLabel.BandFor(2001));
        }

        /// <summary>A view from the origin looking along +z, 90° wide and 70° tall: a wall 3 m away in its middle third, 10 m elsewhere.</summary>
        private static DepthSnapshot WallAhead()
        {
            const int w = 60, h = 45;
            var metres = new float[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                metres[y * w + x] = x >= 20 && x < 40 && y >= 15 && y < 30 ? 3f : 10f;
            float tanX = Mathf.Tan(45f * Mathf.Deg2Rad), tanY = Mathf.Tan(35f * Mathf.Deg2Rad);
            return new DepthSnapshot(w, h, metres, Vector3.zero, Quaternion.identity, -tanX, tanX, tanY, -tanY, 0f);
        }

        [Test]
        public void APointBehindTheWall_IsHidden_AndOneInFrontOrBeside_IsNot()
        {
            DepthSnapshot view = WallAhead();
            Assert.IsTrue(view.TrySample(new Vector3(0, 0, 8), out float surface, out float point));
            Assert.AreEqual(3f, surface, 1e-4f);
            Assert.AreEqual(8f, point, 1e-4f);
            Assert.IsTrue(view.Hides(new Vector3(0, 0, 8), 0.3f), "8 m ahead, behind the wall at 3 m");
            Assert.IsFalse(view.Hides(new Vector3(0, 0, 2.9f), 0.3f), "in front of the wall");
            Assert.IsFalse(view.Hides(new Vector3(0, 0, 3.2f), 0.3f), "within the margin of it");
            Assert.IsFalse(view.Hides(new Vector3(6, 0, 8), 0.3f), "to the side, where the room is 10 m deep");
            Assert.IsFalse(view.Hides(new Vector3(0, 0, -5), 0.3f), "behind the view: the depth does not cover it");
            Assert.IsFalse(view.Hides(new Vector3(30, 0, 8), 0.3f), "outside the view");
        }

        [Test]
        public void ADepthImage_IsReadInTheViewsOwnFrame()
        {
            // The same wall, seen from 1 m up and turned 90° to the right: the point is now to the view's right (+x).
            DepthSnapshot ahead = WallAhead();
            var turned = new DepthSnapshot(ahead.Width, ahead.Height, ahead.Metres, new Vector3(0, 1, 0), Quaternion.Euler(0, 90, 0),
                ahead.TanLeft, ahead.TanRight, ahead.TanUp, ahead.TanDown, 0f);
            Assert.IsTrue(turned.Hides(new Vector3(8, 1, 0), 0.3f), "8 m along the view's axis, which now points east");
            Assert.IsFalse(turned.Hides(new Vector3(0, 1, 8), 0.3f), "north is now to its left, outside a 90° view's middle");
        }

        [Test]
        public void ASampleWithNoData_DoesNotHide()
        {
            var metres = new float[4 * 4];
            var view = new DepthSnapshot(4, 4, metres, Vector3.zero, Quaternion.identity, -1, 1, 1, -1, 0f);
            Assert.IsFalse(view.TrySample(new Vector3(0, 0, 5), out _, out _), "zeros are no data");
            for (int i = 0; i < metres.Length; i++) metres[i] = 0.1f;
            Assert.IsFalse(view.TrySample(new Vector3(0, 0, 5), out _, out _), "nearer than 0.2 m is not trusted");
        }

        [Test]
        public void ADepthBufferValue_BecomesMetres()
        {
            Assert.AreEqual(2.5f, EnvironmentDepthSource.Metres(2.5f, true, 0.1f, 100f), 1e-5f, "linear depth is metres already");
            // Meta's infinite far plane: near / (1 - value).
            Assert.AreEqual(1f, EnvironmentDepthSource.Metres(0.9f, false, 0.1f, float.PositiveInfinity), 1e-4f);
            Assert.AreEqual(0.1f, EnvironmentDepthSource.Metres(0f, false, 0.1f, float.PositiveInfinity), 1e-4f);
            Assert.AreEqual(0f, EnvironmentDepthSource.Metres(1f, false, 0.1f, float.PositiveInfinity), "infinitely far is no data");
        }

        [Test]
        public void TheDisplayMatrix_MapsTheScreenToTheCameraImage()
        {
            Assert.AreEqual(new Vector2(0.25f, 0.75f), EnvironmentDepthSource.ImageUv(Matrix4x4.identity, 0.25f, 0.75f));
            // A portrait screen on a landscape sensor: u = 1 - y, v = x (ARCore's display matrix for that turn).
            Assert.AreEqual(new Vector2(0.25f, 0.25f), EnvironmentDepthSource.ImageUv(Portrait(), 0.25f, 0.75f));
        }

        private static Matrix4x4 Portrait()
        {
            Matrix4x4 portrait = Matrix4x4.identity;
            portrait.m00 = 0; portrait.m01 = 1; portrait.m10 = -1; portrait.m11 = 0; portrait.m20 = 1; portrait.m21 = 0;
            return portrait;
        }

        // ---- Depth sampled where pins ask, from buffers kept between frames (code review, 2026-12-02) ----------------------

        /// <summary>
        /// A 320 x 320 half-float depth texture as Quest 3 gives it (a depth-buffer value, infinite far plane), bottom row
        /// first: a wall 3 m away in the view's upper middle, 10 m elsewhere. The upper half of the view is the texture's
        /// upper rows, so a sample read the wrong way up misses the wall.
        /// </summary>
        private static ushort[] QuestDepth(int w, int h, float near)
        {
            var halves = new ushort[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float metres = x >= 100 && x < 220 && y >= 170 && y < 300 ? 3f : 10f;
                halves[y * w + x] = Mathf.FloatToHalf(1f - near / metres);
            }
            return halves;
        }

        [Test]
        public void AHeadsetsDepth_IsTurnedIntoMetresOnlyWhereAPinAsks_AsTheWholeImageWas()
        {
            const int w = 320, h = 320;
            const float near = 0.1f;
            ushort[] halves = QuestDepth(w, h, near);
            var samples = new TextureDepthSamples();
            using (var data = new NativeArray<ushort>(halves, Allocator.Persistent))
                Assert.IsTrue(samples.Fill(data, true, w, h, false, near, float.PositiveInfinity));
            var lazy = new DepthSnapshot(w, h, samples, Vector3.zero, Quaternion.identity, -1f, 1f, 1f, -1f, 0f);
            Assert.AreEqual(0, samples.Conversions, "nothing turned into metres until a pin asks");

            Assert.IsTrue(lazy.TrySample(new Vector3(0, 2, 8), out float surface, out float point));
            Assert.AreEqual(3f, surface, 0.05f, "the wall, up and ahead");
            Assert.AreEqual(8f, point, 1e-4f);
            Assert.LessOrEqual(samples.Conversions, 9, "the 3 x 3 samples around the point, not the image's 102,400");
            Assert.IsTrue(lazy.TrySample(new Vector3(0, -2, 8), out surface, out _));
            Assert.AreEqual(10f, surface, 0.5f, "below the middle: the room behind");

            // The same answers as turning the whole image into metres (as it was), everywhere in the view.
            var metres = new float[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                metres[y * w + x] = EnvironmentDepthSource.Metres(Mathf.HalfToFloat(halves[(h - 1 - y) * w + x]), false, near, float.PositiveInfinity);
            var whole = new DepthSnapshot(w, h, metres, Vector3.zero, Quaternion.identity, -1f, 1f, 1f, -1f, 0f);
            for (float px = -7.5f; px <= 7.5f; px += 0.75f)
            for (float py = -7.5f; py <= 7.5f; py += 0.75f)
            {
                var p = new Vector3(px, py, 8f);
                Assert.AreEqual(whole.TrySample(p, out float expected, out _), lazy.TrySample(p, out float got, out _), p.ToString());
                Assert.AreEqual(expected, got, 1e-6f, p.ToString());
            }
        }

        [Test]
        public void ADepthBuffer_IsReusedFrameAfterFrame_AndAnOlderSnapshotLetsGoOfIt()
        {
            const int w = 320, h = 320;
            ushort[] halves = QuestDepth(w, h, 0.1f);
            var samples = new TextureDepthSamples();
            using (var data = new NativeArray<ushort>(halves, Allocator.Persistent))
            {
                Assert.IsTrue(samples.Fill(data, true, w, h, false, 0.1f, float.PositiveInfinity));
                Array buffer = samples.BufferForTests;
                var first = new DepthSnapshot(w, h, samples, Vector3.zero, Quaternion.identity, -1f, 1f, 1f, -1f, 0f);
                Assert.IsTrue(first.Current);
                Assert.IsTrue(first.Hides(new Vector3(0, 2, 8), 0.3f));

                Assert.IsTrue(samples.Fill(data, true, w, h, false, 0.1f, float.PositiveInfinity));
                Assert.AreSame(buffer, samples.BufferForTests, "the same buffer, filled again: no new one per frame");
                Assert.IsFalse(first.Current, "its buffer holds a newer image now");
                Assert.IsFalse(first.Hides(new Vector3(0, 2, 8), 0.3f), "so it has no data, never another frame's");
                var second = new DepthSnapshot(w, h, samples, Vector3.zero, Quaternion.identity, -1f, 1f, 1f, -1f, 0f);
                Assert.IsTrue(second.Hides(new Vector3(0, 2, 8), 0.3f));
                Assert.IsFalse(samples.Fill(data, true, w + 1, h, false, 0.1f, float.PositiveInfinity), "more pixels than the data has");
                Assert.IsTrue(second.Current, "a refused image leaves the buffer as it was");
            }

            using (var floats = new NativeArray<float>(new[] { 1f, 2f, 3f, 4f, 5f, 6f }, Allocator.Persistent))
            {
                var linear = new TextureDepthSamples();
                Assert.IsTrue(linear.Fill(floats, 3, 2, true, 0.1f, 100f));
                Assert.AreEqual(4f, linear.MetresAt(0, 0), "row 0 is the top: the texture's last row");
                Assert.AreEqual(3f, linear.MetresAt(2, 1));
                Assert.AreEqual(0f, linear.MetresAt(3, 0), "outside: no data");
            }
        }

        [Test]
        public void APhonesDepthImage_IsReadThroughTheDisplayMatrix_FromItsOwnRows()
        {
            // A 16 x 12 image of millimetres, rows 40 bytes apart (8 bytes of padding), on a landscape sensor: its left half
            // 1.5 m, its right half 4 m. A portrait screen's top is the image's left (u = 1 - y).
            const int iw = 16, ih = 12, stride = 40;
            var bytes = new byte[stride * ih];
            for (int y = 0; y < ih; y++)
            for (int x = 0; x < iw; x++)
            {
                int mm = x < iw / 2 ? 1500 : 4000;
                bytes[y * stride + 2 * x] = (byte)mm;
                bytes[y * stride + 2 * x + 1] = (byte)(mm >> 8);
            }
            var samples = new CpuImageDepthSamples();
            using (var data = new NativeArray<byte>(bytes, Allocator.Persistent))
            {
                samples.Fill(data, iw, ih, stride, 2, true, Portrait(), 9, 16);
                Assert.AreEqual(1.5f, samples.MetresAt(4, 2), 1e-4f, "the screen's top: the image's left");
                Assert.AreEqual(4f, samples.MetresAt(4, 13), 1e-4f, "its bottom: the image's right");
                Assert.AreEqual(0f, samples.MetresAt(9, 0), "outside the grid: no data");
                Assert.AreEqual(2, samples.Conversions, "only what was asked");

                byte[] buffer = samples.BufferForTests;
                samples.Fill(data, iw, ih, stride, 2, true, Portrait(), 9, 16);
                Assert.AreSame(buffer, samples.BufferForTests, "the same buffer, filled again");
            }

            // Float metres, 4 bytes a pixel.
            var floats = new byte[4 * 4];
            for (int i = 0; i < 4; i++) Buffer.BlockCopy(BitConverter.GetBytes(2.25f + i), 0, floats, 4 * i, 4);
            using (var data = new NativeArray<byte>(floats, Allocator.Persistent))
            {
                samples.Fill(data, 4, 1, 16, 4, false, Matrix4x4.identity, 4, 1);
                Assert.AreEqual(3.25f, samples.MetresAt(1, 0), 1e-6f);
            }
        }

        // ---- The ground under a phone (code review, 2026-12-02) -----------------------------------------------------------

        [Test]
        public void ThePhonesGround_IsTheLowestPlaneNearTheViewer_NotOneFarAway()
        {
            // Eyes at 1.6 m: the floor under the viewer, a table beside them, and a car park 4 m down and 20 m away, which
            // AR tracking keeps all session.
            var planes = new List<(float y, float distanceM)> { (0f, 0f), (0.75f, 0.5f), (-4f, 20f) };
            Assert.IsTrue(GroundModel.TryLowestNearPlane(planes, 1.6f, out float ground));
            Assert.AreEqual(0f, ground, "the floor, not the car park");
            planes.Add((-0.18f, 2.5f));
            Assert.IsTrue(GroundModel.TryLowestNearPlane(planes, 1.6f, out ground));
            Assert.AreEqual(-0.18f, ground, 1e-6f, "a step down 2.5 m away is near");
            planes.Add((-0.4f, GroundModel.PlaneNearM + 0.01f));
            Assert.IsTrue(GroundModel.TryLowestNearPlane(planes, 1.6f, out ground));
            Assert.AreEqual(-0.18f, ground, 1e-6f, "just beyond 3 m is not");
            Assert.IsFalse(GroundModel.TryLowestNearPlane(new List<(float y, float distanceM)> { (-4f, 20f), (1.2f, 0f) }, 1.6f, out _),
                "the far plane, and a shelf at hand height: no ground from planes");
        }

        [Test]
        public void APlanesDistance_IsHowFarOutsideItsRectangle()
        {
            Vector2 centre = new Vector2(1f, 2f), half = new Vector2(2f, 1f);
            Assert.AreEqual(0f, GroundModel.DistanceOutside(new Vector2(2.5f, 2.5f), centre, half), "over it");
            Assert.AreEqual(1f, GroundModel.DistanceOutside(new Vector2(4f, 2f), centre, half), 1e-6f, "1 m beyond an edge");
            Assert.AreEqual(5f, GroundModel.DistanceOutside(new Vector2(6f, 7f), centre, half), 1e-5f, "3 m and 4 m beyond a corner");
        }
    }
}
