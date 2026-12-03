using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Apps.Compass.Tests
{
    /// <summary>The pins' bands, and reading environment depth: where a point falls in a depth image, and what hides it.</summary>
    public class CompassPinsEditTests
    {
        [Test]
        public void StackedCards_NeverOverlap_WhateverTheirBands()
        {
            // Near and mid cards are 64 mm tall at 1 m, far labels 0.6 of that; near and mid stand CardAboveEyeDeg above eye
            // level and far ones at it. Any two levels of one stack must clear each other by half of both heights.
            float tall = Mathf.Atan(0.064f) * Mathf.Rad2Deg, small = 0.6f * tall;
            float[] bases = { PlaceLabel.CardAboveEyeDeg, PlaceLabel.CardAboveEyeDeg, 0f };
            float[] heights = { tall, tall, small };
            for (int a = 0; a < 3; a++)
            for (int b = 0; b < 3; b++)
            for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                if (i == j) continue;
                float gap = Mathf.Abs(bases[a] + i * PlaceLabel.StackStepDeg - (bases[b] + j * PlaceLabel.StackStepDeg));
                Assert.GreaterOrEqual(gap, (heights[a] + heights[b]) / 2f + 0.05f, $"band {a} level {i} against band {b} level {j}");
            }
            Assert.AreEqual(13.1f, PlaceLabel.CardWidthDeg, 0.1f, "labels closer than a card's width (230 mm at 1 m) stack");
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
            Matrix4x4 portrait = Matrix4x4.identity;
            portrait.m00 = 0; portrait.m01 = 1; portrait.m10 = -1; portrait.m11 = 0; portrait.m20 = 1; portrait.m21 = 0;
            Assert.AreEqual(new Vector2(0.25f, 0.25f), EnvironmentDepthSource.ImageUv(portrait, 0.25f, 0.75f));
        }
    }
}
