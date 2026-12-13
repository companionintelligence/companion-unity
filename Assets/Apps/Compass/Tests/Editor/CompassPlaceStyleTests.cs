using System.Collections.Generic;
using System.Linq;
using Companion.Core.UI;
using Companion.Geo.Places;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Apps.Compass.Tests
{
    /// <summary>
    /// The categories' colours and icons (<see cref="PlaceStyle"/>): one of each per category, colours far apart from each
    /// other and from the panel's accent, and their icon ink readable on every one; and the cards' depth cues, a size and a
    /// haze that fall with distance within their bounds.
    /// </summary>
    public class CompassPlaceStyleTests
    {
        [Test]
        public void EveryCategory_HasAColourAndAnIcon_OfItsOwn()
        {
            CollectionAssert.AllItemsAreUnique(PlaceCategories.All.Select(PlaceStyle.Icon).ToList(), "an icon each");
            var colours = PlaceCategories.All.Select(c => (category: c, lab: Lab(PlaceStyle.Colour(c)))).ToList();
            for (int a = 0; a < colours.Count; a++)
            for (int b = a + 1; b < colours.Count; b++)
            {
                // CIE76 ΔE: 2.3 is just noticeable; the old palette's closest two (peaks and historic, both tan) were 11.8 apart.
                Assert.GreaterOrEqual(Vector3.Distance(colours[a].lab, colours[b].lab), 20f, colours[a].category + " and " + colours[b].category);
            }
        }

        [Test]
        public void NoCategoryColour_LooksLikeTheAccent_ThatMarksTheSelectedCard()
        {
            foreach (UiTheme theme in new[] { UiTheme.Card, UiTheme.Additive })
            foreach (string category in PlaceCategories.All)
            {
                Assert.GreaterOrEqual(Vector3.Distance(Lab(PlaceStyle.Colour(category)), Lab(theme.Accent)), 25f, category);
            }
        }

        [Test]
        public void TheIconInk_IsReadableOnEveryCategoryColour()
        {
            foreach (string category in PlaceCategories.All)
            {
                // WCAG's 4.5:1 for small text; the icons are bolder than that.
                Assert.GreaterOrEqual(Contrast(PlaceStyle.Ink, PlaceStyle.Colour(category)), 4.5f, category);
            }
        }

        [Test]
        public void ACategoryNoOneKnows_IsAGreyPin()
        {
            Assert.AreEqual(UiIcon.Pin, PlaceStyle.Icon("something new"));
            Assert.AreEqual(PlaceStyle.Colour(PlaceCategories.Buildings), PlaceStyle.Colour("something new"));
        }

        [Test]
        public void ACardsSize_FallsWithDistance_FromFullSizeTo_TheFarSize()
        {
            Assert.AreEqual(1f, PlaceLabel.DepthScale(0f), 1e-5);
            Assert.AreEqual(1f, PlaceLabel.DepthScale(PlaceLabel.FullSizeToM), 1e-5, "full size to 20 m");
            Assert.AreEqual(PlaceLabel.FarScale, PlaceLabel.DepthScale(PlaceLabel.FarM), 1e-5, "the far size from the far band's edge");
            Assert.AreEqual(PlaceLabel.FarScale, PlaceLabel.DepthScale(1e6f), 1e-5, "and never smaller");
            AssertFalls(PlaceLabel.DepthScale);
            // Even steps of distance's logarithm are even steps of size: 20 m to 200 m is as big a step as 200 m to 2 km.
            float step1 = PlaceLabel.DepthScale(20f) - PlaceLabel.DepthScale(200f);
            float step2 = PlaceLabel.DepthScale(200f) - PlaceLabel.DepthScale(2000f);
            Assert.AreEqual(step1, step2, 1e-4);
            // Walking distances read apart: a bench 30 m away is almost half as big again as steps 960 m away (the old cards: 1.25).
            Assert.Greater(PlaceLabel.DepthScale(30f) / PlaceLabel.DepthScale(960f), 1.4f);
        }

        [Test]
        public void ACardsHaze_StartsPast200m_AndNeverHidesIt()
        {
            Assert.AreEqual(1f, PlaceLabel.HazeAlpha(0f), 1e-5);
            Assert.AreEqual(1f, PlaceLabel.HazeAlpha(PlaceLabel.HazeFromM), 1e-5, "near cards are clear");
            Assert.AreEqual(PlaceLabel.FarthestAlpha, PlaceLabel.HazeAlpha(PlaceLabel.HazestAtM), 1e-5, "far labels fade on to 10 km");
            Assert.Less(PlaceLabel.HazeAlpha(9000f), PlaceLabel.HazeAlpha(3000f), "so a hill 9 km away is fainter than one 3 km away");
            Assert.AreEqual(PlaceLabel.FarthestAlpha, PlaceLabel.HazeAlpha(1e6f), 1e-5);
            Assert.Greater(PlaceLabel.FarthestAlpha, PlaceLabel.HiddenAlpha * 2f, "far haze is lighter than a pin behind a wall");
            AssertFalls(PlaceLabel.HazeAlpha);
        }

        private static void AssertFalls(System.Func<float, float> curve)
        {
            float last = curve(1f);
            for (float d = 1.5f; d < 20000f; d *= 1.5f)
            {
                float now = curve(d);
                Assert.LessOrEqual(now, last + 1e-6f, "at " + d + " m");
                last = now;
            }
        }

        // ---- Colour science ---------------------------------------------------------------------------------------

        private static float Linear(float v) => v <= 0.04045f ? v / 12.92f : Mathf.Pow((v + 0.055f) / 1.055f, 2.4f);

        private static float Luminance(Color c) => 0.2126f * Linear(c.r) + 0.7152f * Linear(c.g) + 0.0722f * Linear(c.b);

        private static float Contrast(Color a, Color b)
        {
            float la = Luminance(a), lb = Luminance(b);
            return (Mathf.Max(la, lb) + 0.05f) / (Mathf.Min(la, lb) + 0.05f);
        }

        /// <summary>CIELAB (D65) of an sRGB colour: L, a, b.</summary>
        private static Vector3 Lab(Color c)
        {
            float r = Linear(c.r), g = Linear(c.g), b = Linear(c.b);
            float x = (0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f;
            float y = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            float z = (0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f;
            float F(float t) => t > 0.008856f ? Mathf.Pow(t, 1f / 3f) : 7.787f * t + 16f / 116f;
            float fx = F(x), fy = F(y), fz = F(z);
            return new Vector3(116f * fy - 16f, 500f * (fx - fy), 200f * (fy - fz));
        }
    }
}
