using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Companion.Perception.Facts
{
    /// <summary>
    /// Short text for a pin or a panel: Companion-Scan's <c>formatFactsSummary</c>, <c>formatDimensions</c>,
    /// <c>formatLength</c> and <c>formatMass</c> (src/shared/object-facts.ts), metric, so a headset label reads like the
    /// editor's card.
    /// </summary>
    public static class FactsText
    {
        /// <summary>One line: size · mass · colours · materials, as far as they are known ("45 × 40 × 90 cm · 12 kg · grey").</summary>
        public static string Summary(ObjectFacts facts)
        {
            if (facts == null) return string.Empty;
            var parts = new List<string>();
            string dims = Dimensions(facts);
            if (dims.Length > 0) parts.Add(dims);
            if (facts.MassG.HasValue) parts.Add(Mass(facts.MassG.Value));
            if (facts.Colors != null && facts.Colors.Count > 0) parts.Add(string.Join(", ", facts.Colors.Take(3)));
            if (facts.Materials != null && facts.Materials.Count > 0) parts.Add(string.Join(", ", facts.Materials.Take(3)));
            return string.Join(" · ", parts);
        }

        /// <summary>"45 × 40 × 90 cm" (L × W × H in one unit), or the axes that are known; empty when none is.</summary>
        public static string Dimensions(ObjectFacts facts)
        {
            if (facts == null) return string.Empty;
            var axes = new List<double>();
            if (facts.LengthMm.HasValue) axes.Add(facts.LengthMm.Value);
            if (facts.WidthMm.HasValue) axes.Add(facts.WidthMm.Value);
            if (facts.HeightMm.HasValue) axes.Add(facts.HeightMm.Value);
            if (axes.Count == 0) return string.Empty;
            double largest = axes.Max();
            if (largest >= 1000) return string.Join(" × ", axes.Select(mm => Trim0(mm / 1000, 2))) + " m";
            return string.Join(" × ", axes.Select(mm => Trim0(mm / 10, 1))) + " cm";
        }

        /// <summary>"45 cm", "1.2 m", "8 mm".</summary>
        public static string Length(double mm)
        {
            if (mm >= 1000) return Trim0(mm / 1000, 2) + " m";
            if (mm >= 10) return Trim0(mm / 10, 1) + " cm";
            return Trim0(mm, 1) + " mm";
        }

        /// <summary>"12 kg", "450 g".</summary>
        public static string Mass(double g)
        {
            return g >= 1000 ? Trim0(g / 1000, 2) + " kg" : Trim0(g, 0) + " g";
        }

        /// <summary>JavaScript's <c>toFixed(digits)</c> with trailing zeros (and a bare point) dropped.</summary>
        private static string Trim0(double value, int digits)
        {
            string text = Math.Round(value, digits, MidpointRounding.AwayFromZero).ToString("F" + digits, CultureInfo.InvariantCulture);
            if (text.IndexOf('.') >= 0) text = text.TrimEnd('0').TrimEnd('.');
            return text;
        }
    }
}
