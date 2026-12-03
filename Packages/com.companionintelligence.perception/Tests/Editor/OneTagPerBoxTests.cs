// One tag for one box (OneTagPerBox): when a reply gives the same box twice, under two labels or one, only the
// better-scored one is placed. The first three tests use the vision model's boxes from scans on a Galaxy Tab S9 Ultra: a
// white board as "cabinet" and "picture" (3 Dec, 96% overlap), a wooden panel as "cabinet" and "shelf" (2 Dec, the very
// same box), and a "wall" across the top of a picture with a "cabinet" standing against it (2 Dec, 85%: two things).

using System;
using System.Collections.Generic;
using Companion.Perception.Detection;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class OneTagPerBoxTests
    {
        private static readonly NormalizedBox WhiteBoardAsCabinet = new NormalizedBox(0.27, 0.0, 0.55, 0.35);
        private static readonly NormalizedBox WhiteBoardAsPicture = new NormalizedBox(0.28, 0.0, 0.55, 0.35);
        private static readonly NormalizedBox PanelAsCabinet = new NormalizedBox(0.35, 0.35, 0.99, 0.99);
        private static readonly NormalizedBox PanelAsShelf = new NormalizedBox(0.35, 0.35, 0.99, 0.99);
        private static readonly NormalizedBox CabinetAgainstTheWall = new NormalizedBox(0.15, 0.0, 0.99, 0.25);
        private static readonly NormalizedBox WallAcrossTheTop = new NormalizedBox(0.0, 0.0, 0.99, 0.25);

        [Test]
        public void TheWhiteBoard_UnderTwoLabels_IsPlacedOnce_AsTheFirstOfTwoScoredAlike()
        {
            Assert.AreEqual(0.9643, WhiteBoardAsCabinet.IntersectionOverUnion(WhiteBoardAsPicture), 1e-4);
            var setAside = new List<(int SetAside, int Kept)>();
            List<int> keep = OneTagPerBox.Keep(new[] { WhiteBoardAsCabinet, WhiteBoardAsPicture }, new[] { 0.88, 0.88 }, setAside);
            CollectionAssert.AreEqual(new[] { 0 }, keep);
            CollectionAssert.AreEqual(new[] { (1, 0) }, setAside, "the picture is set aside for the cabinet");
        }

        [Test]
        public void ThePanel_UnderTwoLabelsOnTheSameBox_KeepsTheBetterScore_ListedSecond()
        {
            List<int> keep = OneTagPerBox.Keep(new[] { PanelAsShelf, PanelAsCabinet }, new[] { 0.6, 0.7 });
            CollectionAssert.AreEqual(new[] { 1 }, keep, "the cabinet, 0.7, over the shelf, 0.6");
        }

        [Test]
        public void ACabinetAgainstAWall_Overlapping85Percent_StaysTwoTags()
        {
            Assert.AreEqual(0.8485, CabinetAgainstTheWall.IntersectionOverUnion(WallAcrossTheTop), 1e-4);
            var setAside = new List<(int SetAside, int Kept)>();
            List<int> keep = OneTagPerBox.Keep(new[] { CabinetAgainstTheWall, WallAcrossTheTop }, new[] { 0.75, 0.8 }, setAside);
            CollectionAssert.AreEqual(new[] { 0, 1 }, keep);
            Assert.IsEmpty(setAside);
        }

        [Test]
        public void OneLabelGivenTwiceOnOneBox_IsPlacedOnce()
        {
            var chair = new NormalizedBox(0.10, 0.20, 0.30, 0.80);
            var sameChair = new NormalizedBox(0.10, 0.21, 0.30, 0.80);
            CollectionAssert.AreEqual(new[] { 0 }, OneTagPerBox.Keep(new[] { chair, sameChair }, new[] { 0.9, 0.8 }));
        }

        [Test]
        public void BoxesApartOrOnlyOverlapping_AreAllKept_InTheReplysOrder()
        {
            var desk = new NormalizedBox(0.0, 0.5, 1.0, 1.0);
            var bookOnTheDesk = new NormalizedBox(0.4, 0.6, 0.6, 0.8);
            var lamp = new NormalizedBox(0.7, 0.0, 0.9, 0.4);
            var setAside = new List<(int SetAside, int Kept)>();
            List<int> keep = OneTagPerBox.Keep(new[] { desk, bookOnTheDesk, lamp }, new[] { 0.5, 0.9, 0.7 }, setAside);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, keep);
            Assert.IsEmpty(setAside);
        }

        [Test]
        public void ThreeLabelsOnOneBox_KeepTheBest_AndEachSetAsideNamesIt()
        {
            var box = new NormalizedBox(0.2, 0.2, 0.6, 0.6);
            var setAside = new List<(int SetAside, int Kept)>();
            List<int> keep = OneTagPerBox.Keep(new[] { box, box, box }, new[] { 0.5, 0.9, 0.7 }, setAside);
            CollectionAssert.AreEqual(new[] { 1 }, keep);
            CollectionAssert.AreEqual(new[] { (2, 1), (0, 1) }, setAside, "best score first");
        }

        [Test]
        public void ABoxRepeatingOnlyASetAsideBox_IsKept()
        {
            // Each box overlaps the next by 0.905, but the first and the last only by 0.818: the last is compared
            // with the kept boxes, not with the one set aside.
            var first = new NormalizedBox(0.0, 0.0, 0.5, 1.0);
            var second = new NormalizedBox(0.025, 0.0, 0.525, 1.0);
            var third = new NormalizedBox(0.05, 0.0, 0.55, 1.0);
            var setAside = new List<(int SetAside, int Kept)>();
            List<int> keep = OneTagPerBox.Keep(new[] { first, second, third }, new[] { 0.9, 0.8, 0.7 }, setAside);
            CollectionAssert.AreEqual(new[] { 0, 2 }, keep);
            CollectionAssert.AreEqual(new[] { (1, 0) }, setAside);
        }

        [Test]
        public void ANaNScore_CountsAsTheLowest()
        {
            var box = new NormalizedBox(0.2, 0.2, 0.6, 0.6);
            CollectionAssert.AreEqual(new[] { 1 }, OneTagPerBox.Keep(new[] { box, box }, new[] { double.NaN, 0.1 }));
        }

        [Test]
        public void NoBoxes_KeepNothing()
        {
            Assert.IsEmpty(OneTagPerBox.Keep(new NormalizedBox[0], new double[0]));
        }

        [Test]
        public void BadArguments_AreRefused()
        {
            var box = new NormalizedBox(0.2, 0.2, 0.6, 0.6);
            Assert.Throws<ArgumentNullException>(() => OneTagPerBox.Keep(null, new[] { 0.5 }));
            Assert.Throws<ArgumentNullException>(() => OneTagPerBox.Keep(new[] { box }, null));
            Assert.Throws<ArgumentException>(() => OneTagPerBox.Keep(new[] { box, box }, new[] { 0.5 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => OneTagPerBox.Keep(new[] { box }, new[] { 0.5 }, null, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => OneTagPerBox.Keep(new[] { box }, new[] { 0.5 }, null, 1.5));
            Assert.Throws<ArgumentOutOfRangeException>(() => OneTagPerBox.Keep(new[] { box }, new[] { 0.5 }, null, double.NaN));
        }
    }
}
