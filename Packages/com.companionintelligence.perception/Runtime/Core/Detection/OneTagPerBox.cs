using System;
using System.Collections.Generic;

namespace Companion.Perception.Detection
{
    /// <summary>
    /// One tag for one box: when a reply gives the same box twice, under two labels or one, only the better-scored one is
    /// placed. A vision model sometimes names one thing two ways. In a scan of 3 Dec a white board came back as "cabinet"
    /// and as "picture" with boxes overlapping 96%, and in one of 2 Dec a wooden panel as "cabinet" and as "shelf" on the
    /// very same box. The tracker joins only sightings of one tag, so each became a tag of its own. Two boxes are one box
    /// when they overlap by at least <see cref="MinOverlap"/> (intersection over union): in a scan of 2 Dec a "wall" across
    /// the top of a picture and a "cabinet" standing against that wall overlapped 85%, and those are two things. Of a box
    /// given twice the higher score is kept, and of two scored alike the one the reply lists first. Boxes that only
    /// overlap, such as a cup on a book, are all kept.
    /// </summary>
    public static class OneTagPerBox
    {
        /// <summary>The overlap from which two boxes of one reply are one box: intersection over union, 0 to 1.</summary>
        public const double MinOverlap = 0.9;

        /// <summary>
        /// Which of a reply's boxes to place: their indices, in the reply's order. When <paramref name="setAside"/> is
        /// given it gets, for each box left out, its index and the index of the kept box it repeats. Boxes are taken best
        /// score first (ties in the reply's order), and a box repeats a kept box when the two overlap by
        /// <paramref name="minOverlap"/> or more, so a box is only compared with boxes kept before it. A NaN score counts
        /// as the lowest.
        /// </summary>
        /// <exception cref="ArgumentNullException">A list is null.</exception>
        /// <exception cref="ArgumentException">The lists differ in length.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="minOverlap"/> is not above 0, or is above 1.</exception>
        public static List<int> Keep(IReadOnlyList<NormalizedBox> boxes, IReadOnlyList<double> scores,
                                     List<(int SetAside, int Kept)> setAside = null, double minOverlap = MinOverlap)
        {
            if (boxes == null) throw new ArgumentNullException(nameof(boxes));
            if (scores == null) throw new ArgumentNullException(nameof(scores));
            if (boxes.Count != scores.Count)
            {
                throw new ArgumentException("One score for each box: " + boxes.Count + " boxes, " + scores.Count + " scores.", nameof(scores));
            }
            if (!(minOverlap > 0.0) || minOverlap > 1.0) throw new ArgumentOutOfRangeException(nameof(minOverlap));

            var order = new List<int>(boxes.Count);
            for (int i = 0; i < boxes.Count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                int byScore = Rank(scores[b]).CompareTo(Rank(scores[a]));
                return byScore != 0 ? byScore : a.CompareTo(b);
            });

            var kept = new List<int>(boxes.Count);
            foreach (int i in order)
            {
                int repeats = -1;
                foreach (int k in kept)
                {
                    if (boxes[i].IntersectionOverUnion(boxes[k]) >= minOverlap)
                    {
                        repeats = k;
                        break;
                    }
                }
                if (repeats < 0) kept.Add(i);
                else setAside?.Add((i, repeats));
            }
            kept.Sort();
            return kept;
        }

        private static double Rank(double score)
        {
            return double.IsNaN(score) ? double.NegativeInfinity : score;
        }
    }
}
