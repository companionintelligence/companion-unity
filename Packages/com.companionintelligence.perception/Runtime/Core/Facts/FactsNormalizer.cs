using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Facts
{
    /// <summary>
    /// The vision model's words about an object (the <c>attributes</c> of a <c>POST /infer</c> reply: "45 x 40 x 90 cm",
    /// "about 12 kg", "grey and black") as <see cref="ObjectFacts"/>. A port of Companion-Scan's
    /// src/shared/object-facts.ts (<c>normalizeFacts</c> and its parsers), rule for rule, so a Unity scan carries the facts
    /// the web scanner would have written for the same reply. Measurements need a unit, as Memory's ThingVisionListener
    /// requires; what cannot be read is left out and named in the problems list, never thrown.
    /// </summary>
    /// <remarks>
    /// The regular expressions run on lower-cased text in ECMAScript mode, so <c>\b</c> and the digit classes mean what
    /// they mean in JavaScript, whatever the device's culture. Rounding follows JavaScript's <c>Math.round</c> (half up).
    /// </remarks>
    public static class FactsNormalizer
    {
        /// <summary>Memory's column bounds: a length above this, or at or below 0, is refused (mm).</summary>
        public const double MaxLengthMm = 10_000_000;

        /// <summary>Grams.</summary>
        public const double MaxMassG = 1_000_000_000;

        /// <summary>Millilitres.</summary>
        public const double MaxVolumeMl = 100_000_000;

        /// <summary>Memory keeps at most 12 colours and 12 materials.</summary>
        public const int MaxFactWords = 12;

        private const int MaxWordChars = 40;
        private const int MaxNameChars = 120;
        private const int MaxShortChars = 80;
        private const double MaxValue = 1_000_000_000;

        private const RegexOptions Js = RegexOptions.ECMAScript;

        private static readonly HashSet<string> UnknownWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "", "null", "none", "unknown", "n/a", "na", "not applicable", "not visible", "unclear", "unspecified", "unbranded",
            "generic", "no brand", "not sure", "-", "?",
        };

        private static readonly Dictionary<string, string> ConditionAliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "new", "new" }, { "brand new", "new" }, { "unused", "new" }, { "sealed", "new" },
            { "like new", "like_new" }, { "like_new", "like_new" }, { "mint", "like_new" }, { "excellent", "like_new" }, { "as new", "like_new" },
            { "good", "good" }, { "very good", "good" }, { "used", "good" }, { "used good", "good" },
            { "fair", "fair" }, { "ok", "fair" }, { "okay", "fair" }, { "worn", "fair" }, { "average", "fair" }, { "used fair", "fair" },
            { "poor", "poor" }, { "bad", "poor" }, { "damaged", "poor" }, { "heavily worn", "poor" },
            { "broken", "broken" }, { "not working", "broken" }, { "defective", "broken" },
            { "n/a", "n/a" }, { "not applicable", "n/a" },
        };

        private static readonly Dictionary<string, double> LengthToMm = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            { "mm", 1 }, { "millimeter", 1 }, { "millimeters", 1 }, { "millimetre", 1 }, { "millimetres", 1 },
            { "cm", 10 }, { "centimeter", 10 }, { "centimeters", 10 }, { "centimetre", 10 }, { "centimetres", 10 },
            { "dm", 100 }, { "m", 1000 }, { "meter", 1000 }, { "meters", 1000 }, { "metre", 1000 }, { "metres", 1000 },
            { "in", 25.4 }, { "inch", 25.4 }, { "inches", 25.4 }, { "\"", 25.4 }, { "″", 25.4 },
            { "ft", 304.8 }, { "foot", 304.8 }, { "feet", 304.8 }, { "'", 304.8 }, { "′", 304.8 },
            { "yd", 914.4 }, { "yard", 914.4 }, { "yards", 914.4 },
        };

        private static readonly Dictionary<string, double> MassToG = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            { "mg", 0.001 }, { "g", 1 }, { "gram", 1 }, { "grams", 1 }, { "gramme", 1 }, { "grammes", 1 },
            { "kg", 1000 }, { "kgs", 1000 }, { "kilo", 1000 }, { "kilos", 1000 }, { "kilogram", 1000 }, { "kilograms", 1000 },
            { "kilogramme", 1000 }, { "kilogrammes", 1000 },
            { "t", 1_000_000 }, { "tonne", 1_000_000 }, { "tonnes", 1_000_000 },
            { "oz", 28.349523125 }, { "ounce", 28.349523125 }, { "ounces", 28.349523125 },
            { "lb", 453.59237 }, { "lbs", 453.59237 }, { "pound", 453.59237 }, { "pounds", 453.59237 },
            { "st", 6350.29318 }, { "stone", 6350.29318 },
        };

        private static readonly Dictionary<string, double> VolumeToMl = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            { "ml", 1 }, { "milliliter", 1 }, { "milliliters", 1 }, { "millilitre", 1 }, { "millilitres", 1 }, { "cc", 1 },
            { "cl", 10 }, { "dl", 100 }, { "l", 1000 }, { "liter", 1000 }, { "liters", 1000 }, { "litre", 1000 }, { "litres", 1000 },
            { "fl oz", 29.5735295625 }, { "floz", 29.5735295625 }, { "fluid ounce", 29.5735295625 }, { "fluid ounces", 29.5735295625 },
            { "cup", 236.5882365 }, { "cups", 236.5882365 }, { "pt", 473.176473 }, { "pint", 473.176473 }, { "pints", 473.176473 },
            { "qt", 946.352946 }, { "quart", 946.352946 }, { "quarts", 946.352946 }, { "gal", 3785.411784 }, { "gallon", 3785.411784 },
            { "gallons", 3785.411784 },
        };

        private static readonly Dictionary<string, string> CurrencySymbols = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "$", "USD" }, { "€", "EUR" }, { "£", "GBP" }, { "¥", "JPY" },
        };

        private static readonly Regex Hedges = new Regex(
            @"\b(?:about|approx(?:\.|imately)?|around|roughly|circa|ca\.|est(?:\.|imated)?|nearly|almost|maybe|perhaps)\b|[~≈]", Js);

        private static readonly Regex Spaces = new Regex(@"\s+");
        private static readonly Regex WordSeparators = new Regex(@"\s*(?:[,;/]|\band\b|&)\s*", Js);
        private static readonly Regex WordTrim = new Regex("^[\\s\"'.,;:!?()\\[\\]{}-]+|[\\s\"'.,;:!?()\\[\\]{}-]+$");
        private static readonly Regex ColorHexPattern = new Regex("^#?([0-9a-f]{3}|[0-9a-f]{6})$", Js);
        private static readonly Regex DigitsOnly = new Regex("^[0-9.,]+$", Js);
        private static readonly Regex Thousands = new Regex("^[0-9]{1,3}(,[0-9]{3})+$", Js);
        private static readonly Regex TermJoiner = new Regex(@"^(?:and|\+|,)\s*", Js);
        private static readonly Regex DimensionSeparators = new Regex(@"\s*(?:x|×|\*|\bby\b)\s*", Js);
        private static readonly Regex TrailingUnit = new Regex("[a-z\"'″′]+$", Js);
        private static readonly Regex EndsWithUnit = new Regex("[a-z\"'″′]$", Js);
        private static readonly Regex MoneyPattern = new Regex(@"^([$€£¥])?\s*([0-9]+(?:[.,][0-9]+)*)\s*([a-z]{3})?$", Js);
        private static readonly Regex CompositionSeparators = new Regex(@"\s*[,;]\s*|\s+and\s+", Js);
        private static readonly Regex CompositionAmountFirst = new Regex(@"^([0-9]+(?:[.,][0-9]+)?\s*%?)\s+(?:of\s+)?(.+)$", Js);
        private static readonly Regex CompositionAmountLast = new Regex(@"^(.+?)\s*[:=]?\s+([0-9]+(?:[.,][0-9]+)?\s*%?)$", Js);

        private static readonly Regex LengthTerm = TermPattern(LengthToMm);
        private static readonly Regex MassTerm = TermPattern(MassToG);
        private static readonly Regex VolumeTerm = TermPattern(VolumeToMl);

        /// <summary>
        /// The model's facts as <see cref="ObjectFacts"/> (<c>normalizeFacts</c>). <paramref name="raw"/> is the
        /// <c>attributes</c> object; anything else gives empty facts. Composition keys are added to the materials, as
        /// Memory does. Unreadable fields are dropped and, when <paramref name="problems"/> is given, named there.
        /// </summary>
        public static ObjectFacts Normalize(JToken raw, List<string> problems = null)
        {
            var facts = new ObjectFacts();
            if (!(raw is JObject obj)) return facts;

            string name = NormalizeText(obj["name"], MaxNameChars);
            if (name != null) facts.Name = name;
            string category = NormalizeText(obj["category"], MaxShortChars);
            if (category != null) facts.Category = category.ToLowerInvariant();
            string subcategory = NormalizeText(obj["subcategory"], MaxShortChars);
            if (subcategory != null) facts.Subcategory = subcategory.ToLowerInvariant();
            string brand = NormalizeText(obj["brand"], MaxShortChars);
            if (brand != null) facts.Brand = brand;
            string model = NormalizeText(obj["model"], MaxShortChars);
            if (model != null) facts.Model = model;

            JToken condition = Present(obj["condition"]);
            if (condition != null)
            {
                string c = condition.Type == JTokenType.String ? NormalizeCondition((string)condition) : null;
                if (c != null) facts.Condition = c;
                else if (NormalizeText(condition) != null) problems?.Add("condition: \"" + Plain(condition) + "\" is not a known condition");
            }

            List<string> colors = NormalizeWordList(obj["colors"]);
            if (colors != null) facts.Colors = colors;
            JToken colorHex = Present(obj["colorHex"]);
            string hex = colorHex != null && colorHex.Type == JTokenType.String ? NormalizeColorHex((string)colorHex) : null;
            if (hex != null) facts.ColorHex = hex;
            else if (colorHex != null && NormalizeText(colorHex) != null) problems?.Add("colorHex: not #rgb or #rrggbb");

            List<string> materials = NormalizeWordList(obj["materials"]);
            if (materials != null) facts.Materials = materials;

            JToken compositionToken = Present(obj["composition"]);
            if (compositionToken != null)
            {
                List<KeyValuePair<string, double>> composition = NormalizeComposition(compositionToken);
                if (composition != null)
                {
                    facts.Composition = composition;
                    var merged = new List<string>(facts.Materials ?? new List<string>());
                    foreach (KeyValuePair<string, double> part in composition)
                    {
                        if (!merged.Contains(part.Key) && merged.Count < MaxFactWords) merged.Add(part.Key);
                    }
                    facts.Materials = merged;
                }
                else if (compositionToken.Type != JTokenType.String || NormalizeText(compositionToken) != null)
                {
                    // As the web: text that only says it does not know ("unknown") is not a problem.
                    problems?.Add("composition: unreadable");
                }
            }

            JToken dimensions = Present(obj["dimensions"]);
            if (dimensions != null && NormalizeText(dimensions) != null)
            {
                bool any = false;
                if (dimensions.Type == JTokenType.String && TryParseDimensions((string)dimensions, out double? l, out double? w, out double? h))
                {
                    facts.LengthMm = l;
                    facts.WidthMm = w;
                    facts.HeightMm = h;
                    any = true;
                }
                if (!any) problems?.Add("dimensions: \"" + Plain(dimensions) + "\" has no readable lengths with units");
            }

            JToken mass = Present(obj["mass"]);
            if (mass != null && NormalizeText(mass) != null)
            {
                double? g = ParseMassG(mass, true);
                if (g.HasValue) facts.MassG = g;
                else problems?.Add("mass: \"" + Plain(mass) + "\" is not a mass with a unit");
            }

            JToken volume = Present(obj["volume"]);
            if (volume != null && NormalizeText(volume) != null)
            {
                double? ml = ParseVolumeMl(volume, true);
                if (ml.HasValue) facts.VolumeMl = ml;
                else problems?.Add("volume: \"" + Plain(volume) + "\" is not a capacity with a unit");
            }

            JToken value = Present(obj["estimatedValue"]);
            if (value != null && NormalizeText(value) != null)
            {
                if (TryParseMoney(value, out double amount, out string currency))
                {
                    facts.EstimatedValue = amount;
                    if (currency != null) facts.Currency = currency;
                }
                else
                {
                    problems?.Add("estimatedValue: unreadable");
                }
            }
            return facts;
        }

        /// <summary>
        /// Trims, collapses white space and caps the length (<c>normalizeText</c>). Only text and numbers are read; empty
        /// text and the words a model writes when it does not know ("unknown", "n/a", "none") give null.
        /// </summary>
        public static string NormalizeText(JToken value, int maxChars = MaxShortChars)
        {
            string text;
            if (value == null) return null;
            switch (value.Type)
            {
                case JTokenType.String:
                    text = (string)value;
                    break;
                case JTokenType.Integer:
                case JTokenType.Float:
                    text = Plain(value);
                    break;
                default:
                    return null;
            }
            text = Spaces.Replace(text, " ").Trim();
            if (UnknownWords.Contains(text.ToLowerInvariant())) return null;
            return text.Length > maxChars ? text.Substring(0, maxChars).Trim() : text;
        }

        /// <summary>
        /// Short lowercase words (colours, materials) from an array or from text split on <c>,</c> <c>;</c> <c>/</c>
        /// <c>&amp;</c> and "and", each once, dominant first, at most <paramref name="max"/> (<c>normalizeWordList</c>).
        /// </summary>
        public static List<string> NormalizeWordList(JToken value, int max = MaxFactWords)
        {
            var parts = new List<string>();
            if (value is JArray array)
            {
                foreach (JToken item in array)
                {
                    if (item.Type == JTokenType.String) parts.Add((string)item);
                }
            }
            else if (value != null && value.Type == JTokenType.String)
            {
                parts.AddRange(WordSeparators.Split(((string)value).ToLowerInvariant()));
            }
            else
            {
                return null;
            }

            var words = new List<string>();
            foreach (string part in parts)
            {
                string word = WordTrim.Replace(Spaces.Replace(part.ToLowerInvariant(), " "), "").Trim();
                if (word.Length == 0 || UnknownWords.Contains(word) || word.Length > MaxWordChars) continue;
                if (!words.Contains(word)) words.Add(word);
                if (words.Count >= max) break;
            }
            return words.Count > 0 ? words : null;
        }

        /// <summary><c>#rgb</c>, <c>#rrggbb</c> or the same without <c>#</c>, as lowercase <c>#rrggbb</c>; anything else gives null.</summary>
        public static string NormalizeColorHex(string value)
        {
            if (value == null) return null;
            Match m = ColorHexPattern.Match(value.Trim().ToLowerInvariant());
            if (!m.Success) return null;
            string hex = m.Groups[1].Value;
            if (hex.Length == 3) hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
            return "#" + hex;
        }

        /// <summary>One of Memory's condition values, from the value itself or a common word for it; null otherwise.</summary>
        public static string NormalizeCondition(string value)
        {
            if (value == null) return null;
            string key = Spaces.Replace(Regex.Replace(value.Trim().ToLowerInvariant(), "[-_]+", " "), " ");
            if (key == "n/a" || key == "na") return "n/a";
            if (ConditionAliases.TryGetValue(key, out string condition)) return condition;
            return ConditionAliases.TryGetValue(key.Replace(' ', '_'), out condition) ? condition : null;
        }

        /// <summary>A length with a unit ("90 cm", "3 ft 2 in") in millimetres; a bare number only when <paramref name="requireUnit"/> is false.</summary>
        public static double? ParseLengthMm(JToken value, bool requireUnit = true)
        {
            double? mm = ParseQuantity(value, LengthTerm, LengthToMm, requireUnit);
            return mm.HasValue && mm.Value <= MaxLengthMm ? Round(mm.Value, 1000) : (double?)null;
        }

        /// <summary>A mass with a unit ("12 kg", "1 lb 4 oz") in grams.</summary>
        public static double? ParseMassG(JToken value, bool requireUnit = true)
        {
            double? g = ParseQuantity(value, MassTerm, MassToG, requireUnit);
            return g.HasValue && g.Value <= MaxMassG ? Round(g.Value, 1000) : (double?)null;
        }

        /// <summary>A capacity with a unit ("1.5 l", "16 fl oz") in millilitres.</summary>
        public static double? ParseVolumeMl(JToken value, bool requireUnit = true)
        {
            double? ml = ParseQuantity(value, VolumeTerm, VolumeToMl, requireUnit);
            return ml.HasValue && ml.Value <= MaxVolumeMl ? Round(ml.Value, 1000) : (double?)null;
        }

        /// <summary>
        /// "L x W x H unit" (also <c>×</c>, <c>*</c> or "by"), mapped by position as Memory maps it: term 1 is length,
        /// term 2 width, term 3 height (<c>parseDimensions</c>). A trailing unit governs the terms that have none; at
        /// least one unit is required. One or two terms fill the first axes only. False when it cannot be read.
        /// </summary>
        public static bool TryParseDimensions(string value, out double? lengthMm, out double? widthMm, out double? heightMm)
        {
            lengthMm = null;
            widthMm = null;
            heightMm = null;
            if (value == null) return false;
            string text = Spaces.Replace(Hedges.Replace(value.ToLowerInvariant(), " "), " ").Trim();
            string[] terms = DimensionSeparators.Split(text).Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();
            if (terms.Length == 0 || terms.Length > 3) return false;
            Match last = TrailingUnit.Match(terms[terms.Length - 1]);
            string lastUnit = last.Success ? last.Value : null;
            if (lastUnit == null && !terms.Any(t => EndsWithUnit.IsMatch(t))) return false;
            var mm = new double?[3];
            for (int i = 0; i < terms.Length; i++)
            {
                string withUnit = EndsWithUnit.IsMatch(terms[i]) ? terms[i] : terms[i] + " " + (lastUnit ?? "");
                mm[i] = ParseLengthMm(new JValue(withUnit), true);
                if (!mm[i].HasValue) return false;
            }
            lengthMm = mm[0];
            widthMm = mm[1];
            heightMm = mm[2];
            return true;
        }

        /// <summary>"$40", "40 USD", "about 40" as an amount and, when it says one, a currency (<c>parseMoney</c>).</summary>
        public static bool TryParseMoney(JToken value, out double amount, out string currency)
        {
            amount = 0;
            currency = null;
            if (value == null) return false;
            if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float)
            {
                double n = value.Value<double>();
                if (double.IsNaN(n) || double.IsInfinity(n) || n < 0 || n > MaxValue) return false;
                amount = n;
                return true;
            }
            if (value.Type != JTokenType.String) return false;
            string text = Hedges.Replace(((string)value).ToLowerInvariant(), " ").Trim();
            Match m = MoneyPattern.Match(text);
            if (!m.Success) return false;
            double number = ToNumber(m.Groups[2].Value);
            if (double.IsNaN(number) || double.IsInfinity(number) || number < 0 || number > MaxValue) return false;
            amount = Round(number, 1000);
            if (m.Groups[3].Success) currency = m.Groups[3].Value.ToUpperInvariant();
            else if (m.Groups[1].Success) currency = CurrencySymbols[m.Groups[1].Value];
            return true;
        }

        /// <summary>
        /// {material: fraction} with lowercase keys and fractions in (0, 1] that sum to at most 1.001, from an object or
        /// from text ("80% wood, 20% metal", "wood 80%, metal 20%") (<c>normalizeComposition</c>). Percentages are
        /// converted. With <paramref name="allowPercent"/> false only fractions are taken. Null when unreadable.
        /// </summary>
        public static List<KeyValuePair<string, double>> NormalizeComposition(JToken value, bool allowPercent = true)
        {
            var entries = new List<KeyValuePair<string, JToken>>();
            if (value != null && value.Type == JTokenType.String)
            {
                foreach (string piece in CompositionSeparators.Split(((string)value).ToLowerInvariant()))
                {
                    string p = piece.Trim();
                    if (p.Length == 0) continue;
                    Match a = CompositionAmountFirst.Match(p);
                    Match b = CompositionAmountLast.Match(p);
                    if (a.Success) entries.Add(new KeyValuePair<string, JToken>(a.Groups[2].Value, new JValue(a.Groups[1].Value)));
                    else if (b.Success) entries.Add(new KeyValuePair<string, JToken>(b.Groups[1].Value, new JValue(b.Groups[2].Value)));
                    else return null;
                }
            }
            else if (value is JObject obj)
            {
                foreach (JProperty property in obj.Properties())
                {
                    JTokenType type = property.Value.Type;
                    if (type == JTokenType.Integer || type == JTokenType.Float || type == JTokenType.String) entries.Add(new KeyValuePair<string, JToken>(property.Name, property.Value));
                    else return null;
                }
            }
            else
            {
                return null;
            }
            if (entries.Count == 0) return null;

            var parsed = new List<(string Key, double N, bool Pct)>();
            foreach (KeyValuePair<string, JToken> entry in entries)
            {
                string key = Spaces.Replace(entry.Key.ToLowerInvariant(), " ").Trim();
                if (key.Length == 0 || key.Length > MaxWordChars) return null;
                bool pct = entry.Value.Type == JTokenType.String && ((string)entry.Value).Trim().EndsWith("%", StringComparison.Ordinal);
                double n = entry.Value.Type == JTokenType.String
                    ? ToNumber(ReplaceFirst((string)entry.Value, "%", "").Trim())
                    : entry.Value.Value<double>();
                if (double.IsNaN(n) || double.IsInfinity(n) || n <= 0) return null;
                parsed.Add((key, n, pct));
            }
            bool anyPct = parsed.Any(p => p.Pct);
            double sum = parsed.Sum(p => p.N);
            if (!allowPercent && anyPct) return null;
            bool asPercent = allowPercent && (anyPct || (sum > 1.001 && sum <= 100.5 && (sum >= 50 || parsed.All(p => p.N >= 1))));

            var result = new List<KeyValuePair<string, double>>();
            double total = 0;
            foreach ((string key, double n, bool pct) in parsed)
            {
                double fraction = Round(asPercent || pct ? n / 100 : n, 10_000);
                if (!(fraction > 0 && fraction <= 1)) return null;
                int at = result.FindIndex(r => r.Key == key);
                if (at >= 0) result[at] = new KeyValuePair<string, double>(key, result[at].Value + fraction);
                else result.Add(new KeyValuePair<string, double>(key, fraction));
                total += fraction;
            }
            return total <= 1.001 ? result : null;
        }

        /// <summary>JavaScript's <c>Math.round</c>: half rounds up, toward positive infinity.</summary>
        public static double RoundJs(double value)
        {
            return Math.Floor(value + 0.5);
        }

        private static double Round(double value, double scale)
        {
            return RoundJs(value * scale) / scale;
        }

        /// <summary>
        /// Sums "&lt;number&gt; &lt;unit&gt;" terms ("5 ft 11 in", "1 kg 250 g"), ignoring hedge words (<c>parseQuantity</c>).
        /// A bare number counts only when <paramref name="requireUnit"/> is false.
        /// </summary>
        private static double? ParseQuantity(JToken value, Regex term, Dictionary<string, double> table, bool requireUnit)
        {
            if (value == null) return null;
            if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float)
            {
                double n = value.Value<double>();
                return !requireUnit && !double.IsNaN(n) && !double.IsInfinity(n) && n > 0 ? n : (double?)null;
            }
            if (value.Type != JTokenType.String) return null;
            string text = Spaces.Replace(Hedges.Replace(((string)value).ToLowerInvariant(), " "), " ").Trim();
            if (text.Length == 0) return null;
            if (DigitsOnly.IsMatch(text))
            {
                if (requireUnit) return null;
                double n = ToNumber(text);
                return !double.IsNaN(n) && !double.IsInfinity(n) && n > 0 ? n : (double?)null;
            }
            double total = 0;
            int terms = 0;
            while (text.Length > 0)
            {
                Match m = term.Match(text);
                if (!m.Success) return null;
                double n = ToNumber(m.Groups[1].Value);
                if (double.IsNaN(n) || double.IsInfinity(n) || !table.TryGetValue(m.Groups[2].Value, out double factor)) return null;
                total += n * factor;
                terms++;
                text = TermJoiner.Replace(text.Substring(m.Length), "", 1);
            }
            return terms > 0 && total > 0 ? total : (double?)null;
        }

        /// <summary>The term pattern of a unit table: a number, then the longest unit name that fits, then no letter.</summary>
        private static Regex TermPattern(Dictionary<string, double> table)
        {
            string units = string.Join("|", table.Keys
                .OrderByDescending(u => u.Length)
                .ThenBy(u => u, StringComparer.Ordinal)
                .Select(Regex.Escape));
            return new Regex("^([0-9]+(?:[.,][0-9]+)*)\\s*(" + units + ")(?![a-z])\\s*", Js);
        }

        /// <summary>
        /// A number as JavaScript's <c>Number()</c> reads the text: a comma followed by exactly three digits (and no other
        /// separator) is a thousands separator, otherwise the first comma is a decimal comma. NaN when unreadable.
        /// </summary>
        private static double ToNumber(string text)
        {
            string t = Thousands.IsMatch(text) ? text.Replace(",", "") : ReplaceFirst(text, ",", ".");
            t = t.Trim();
            if (t.Length == 0) return 0;
            return double.TryParse(t, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowLeadingSign,
                                   CultureInfo.InvariantCulture, out double n) ? n : double.NaN;
        }

        private static string ReplaceFirst(string text, string find, string with)
        {
            int at = text.IndexOf(find, StringComparison.Ordinal);
            return at < 0 ? text : text.Substring(0, at) + with + text.Substring(at + find.Length);
        }

        /// <summary>A token that is there and is not JSON null (null and absent both mean "not said").</summary>
        private static JToken Present(JToken token)
        {
            return token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined ? null : token;
        }

        /// <summary>A text or number token as plain text, the way JavaScript's <c>String()</c> writes it.</summary>
        private static string Plain(JToken token)
        {
            switch (token.Type)
            {
                case JTokenType.String:
                    return (string)token;
                case JTokenType.Integer:
                    return token.Value<long>().ToString(CultureInfo.InvariantCulture);
                case JTokenType.Float:
                    return ObjectFacts.Invariant(token.Value<double>());
                default:
                    return token.ToString(Newtonsoft.Json.Formatting.None);
            }
        }
    }
}
