using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Facts
{
    /// <summary>
    /// Where a fact's value came from (Companion-Scan's <c>FactSource</c>, src/world/types.ts). A person's value outranks a
    /// measured one, which outranks the vision model's estimate.
    /// </summary>
    public enum FactSource
    {
        /// <summary>The vision model's estimate (<c>vision</c>).</summary>
        Vision = 0,

        /// <summary>A measurement: a Space Setup box, a scene mesh (<c>measured</c>).</summary>
        Measured = 1,

        /// <summary>A person typed or chose it (<c>user</c>).</summary>
        User = 2,
    }

    /// <summary>The wire names of <see cref="FactSource"/>.</summary>
    public static class FactSources
    {
        /// <summary>"vision", "measured" or "user".</summary>
        public static string Name(FactSource source)
        {
            switch (source)
            {
                case FactSource.User:
                    return "user";
                case FactSource.Measured:
                    return "measured";
                default:
                    return "vision";
            }
        }

        /// <summary>The source a wire name stands for; false for anything else.</summary>
        public static bool TryParse(string name, out FactSource source)
        {
            switch (name)
            {
                case "vision":
                    source = FactSource.Vision;
                    return true;
                case "measured":
                    source = FactSource.Measured;
                    return true;
                case "user":
                    source = FactSource.User;
                    return true;
                default:
                    source = FactSource.Vision;
                    return false;
            }
        }
    }

    /// <summary>
    /// The physical facts of one object in Companion Memory's names and canonical units: millimetres, grams and
    /// millilitres. It is Companion-Scan's <c>ObjectFacts</c> (src/world/types.ts) field for field, with the same JSON
    /// names, so the GLB extras and the upload sidecar carry what the web scanner writes. Every field is optional: absent
    /// means unknown. <see cref="FactsNormalizer"/> fills it from the vision model's words; <see cref="FromBox"/> from a
    /// measured box.
    /// </summary>
    public sealed class ObjectFacts
    {
        /// <summary>The fact names in Companion-Scan's order (<c>OBJECT_FACT_KEYS</c>), which is also the JSON order.</summary>
        public static readonly IReadOnlyList<string> Keys = Array.AsReadOnly(new[]
        {
            "name", "category", "subcategory", "brand", "model", "condition", "colors", "colorHex", "materials",
            "composition", "lengthMm", "widthMm", "heightMm", "massG", "volumeMl", "estimatedValue", "currency",
        });

        /// <summary>Memory's condition values (<c>OBJECT_CONDITIONS</c>).</summary>
        public static readonly IReadOnlyList<string> Conditions = Array.AsReadOnly(new[]
        {
            "new", "like_new", "good", "fair", "poor", "broken", "n/a",
        });

        private readonly Dictionary<string, object> _values = new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>A specific name ("grey fabric sofa"); the detection's label stays the general noun.</summary>
        public string Name { get => Text("name"); set => SetText("name", value); }

        /// <summary>Memory's broad category ("furniture", "electronics").</summary>
        public string Category { get => Text("category"); set => SetText("category", value); }

        public string Subcategory { get => Text("subcategory"); set => SetText("subcategory", value); }

        public string Brand { get => Text("brand"); set => SetText("brand", value); }

        public string Model { get => Text("model"); set => SetText("model", value); }

        /// <summary>One of <see cref="Conditions"/>.</summary>
        public string Condition { get => Text("condition"); set => SetText("condition", value); }

        /// <summary>Lowercase colour words, dominant first.</summary>
        public IReadOnlyList<string> Colors { get => Words("colors"); set => SetWords("colors", value); }

        /// <summary>The dominant colour as lowercase <c>#rrggbb</c>.</summary>
        public string ColorHex { get => Text("colorHex"); set => SetText("colorHex", value); }

        /// <summary>Lowercase material words.</summary>
        public IReadOnlyList<string> Materials { get => Words("materials"); set => SetWords("materials", value); }

        /// <summary>Material and its fraction in (0, 1], in the order given.</summary>
        public IReadOnlyList<KeyValuePair<string, double>> Composition
        {
            get => _values.TryGetValue("composition", out object v) ? (IReadOnlyList<KeyValuePair<string, double>>)v : null;
            set
            {
                if (value == null || value.Count == 0) _values.Remove("composition");
                else _values["composition"] = new List<KeyValuePair<string, double>>(value).AsReadOnly();
            }
        }

        /// <summary>Longest horizontal extent, mm.</summary>
        public double? LengthMm { get => Number("lengthMm"); set => SetNumber("lengthMm", value); }

        /// <summary>Shorter horizontal extent, mm.</summary>
        public double? WidthMm { get => Number("widthMm"); set => SetNumber("widthMm", value); }

        /// <summary>Vertical extent, mm.</summary>
        public double? HeightMm { get => Number("heightMm"); set => SetNumber("heightMm", value); }

        /// <summary>As-owned mass, grams.</summary>
        public double? MassG { get => Number("massG"); set => SetNumber("massG", value); }

        /// <summary>Capacity (what it holds), millilitres; not the box volume.</summary>
        public double? VolumeMl { get => Number("volumeMl"); set => SetNumber("volumeMl", value); }

        /// <summary>Estimated current value in <see cref="Currency"/>.</summary>
        public double? EstimatedValue { get => Number("estimatedValue"); set => SetNumber("estimatedValue", value); }

        /// <summary>ISO 4217 code.</summary>
        public string Currency { get => Text("currency"); set => SetText("currency", value); }

        /// <summary>True when no fact is known.</summary>
        public bool IsEmpty => _values.Count == 0;

        /// <summary>True when the fact <paramref name="key"/> (one of <see cref="Keys"/>) has a value.</summary>
        public bool Has(string key)
        {
            return key != null && _values.ContainsKey(key);
        }

        /// <summary>The names of the facts that have a value, in <see cref="Keys"/> order.</summary>
        public IEnumerable<string> PresentKeys()
        {
            foreach (string key in Keys)
            {
                if (_values.ContainsKey(key)) yield return key;
            }
        }

        /// <summary>Forgets one fact.</summary>
        public void Remove(string key)
        {
            if (key != null) _values.Remove(key);
        }

        /// <summary>A copy that shares nothing with this one.</summary>
        public ObjectFacts Clone()
        {
            var copy = new ObjectFacts();
            foreach (KeyValuePair<string, object> pair in _values) copy._values[pair.Key] = pair.Value;
            return copy;
        }

        /// <summary>Copies one fact's value from <paramref name="other"/> (a no-op when it has none).</summary>
        public void CopyFrom(ObjectFacts other, string key)
        {
            if (other != null && other._values.TryGetValue(key, out object value)) _values[key] = value;
        }

        /// <summary>
        /// The facts as Companion-Scan writes them: camelCase names in <see cref="Keys"/> order, numbers as JSON numbers
        /// (whole numbers without a fraction), word lists as arrays, the composition as an object.
        /// </summary>
        public JObject ToJson()
        {
            var json = new JObject();
            foreach (string key in Keys)
            {
                if (!_values.TryGetValue(key, out object value)) continue;
                switch (value)
                {
                    case string text:
                        json[key] = text;
                        break;
                    case double number:
                        json[key] = JsonNumber(number);
                        break;
                    case IReadOnlyList<string> words:
                        json[key] = new JArray(words);
                        break;
                    case IReadOnlyList<KeyValuePair<string, double>> parts:
                        var composition = new JObject();
                        foreach (KeyValuePair<string, double> part in parts) composition[part.Key] = JsonNumber(part.Value);
                        json[key] = composition;
                        break;
                }
            }
            return json;
        }

        /// <summary>
        /// Reads facts already in canonical form (a sidecar's or the GLB's <c>facts</c>). A field of the wrong type is left
        /// out; nothing is converted. Null gives empty facts.
        /// </summary>
        public static ObjectFacts FromJson(JObject json)
        {
            var facts = new ObjectFacts();
            if (json == null) return facts;
            foreach (string key in Keys)
            {
                JToken token = json[key];
                if (token == null) continue;
                switch (key)
                {
                    case "colors":
                    case "materials":
                        if (token is JArray list)
                        {
                            var words = new List<string>();
                            foreach (JToken item in list)
                            {
                                if (item.Type == JTokenType.String) words.Add((string)item);
                            }
                            if (words.Count > 0) facts.SetWords(key, words);
                        }
                        break;
                    case "composition":
                        if (token is JObject map)
                        {
                            var parts = new List<KeyValuePair<string, double>>();
                            foreach (JProperty property in map.Properties())
                            {
                                if (property.Value.Type == JTokenType.Float || property.Value.Type == JTokenType.Integer)
                                {
                                    parts.Add(new KeyValuePair<string, double>(property.Name, property.Value.Value<double>()));
                                }
                            }
                            facts.Composition = parts;
                        }
                        break;
                    case "lengthMm":
                    case "widthMm":
                    case "heightMm":
                    case "massG":
                    case "volumeMl":
                    case "estimatedValue":
                        if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer) facts.SetNumber(key, token.Value<double>());
                        break;
                    default:
                        if (token.Type == JTokenType.String) facts.SetText(key, (string)token);
                        break;
                }
            }
            return facts;
        }

        /// <summary>
        /// Measured dimensions from a box's full side lengths in metres, y up (Companion-Scan's <c>factsFromBox</c>):
        /// length is the longer horizontal side, width the shorter, height the vertical, in whole millimetres. A side
        /// at or below 0 is left out.
        /// </summary>
        public static ObjectFacts FromBox(Vec3 size)
        {
            var facts = new ObjectFacts();
            double? a = BoxMm(Math.Max(size.X, size.Z));
            double? b = BoxMm(Math.Min(size.X, size.Z));
            double? h = BoxMm(size.Y);
            if (a.HasValue && a.Value > 0) facts.LengthMm = a;
            if (b.HasValue && b.Value > 0) facts.WidthMm = b;
            if (h.HasValue && h.Value > 0) facts.HeightMm = h;
            return facts;
        }

        private static double? BoxMm(double metres)
        {
            if (double.IsNaN(metres) || double.IsInfinity(metres) || !(metres > 0)) return null;
            return Math.Min(FactsNormalizer.MaxLengthMm, FactsNormalizer.RoundJs(metres * 1000.0));
        }

        /// <summary>A number as JSON writes it in JavaScript: a whole number without ".0".</summary>
        internal static JValue JsonNumber(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return new JValue(0);
            if (Math.Abs(value) < 1e15 && Math.Floor(value) == value) return new JValue((long)value);
            return new JValue(value);
        }

        internal object Raw(string key)
        {
            return _values.TryGetValue(key, out object value) ? value : null;
        }

        private string Text(string key)
        {
            return _values.TryGetValue(key, out object value) ? value as string : null;
        }

        private void SetText(string key, string value)
        {
            if (string.IsNullOrEmpty(value)) _values.Remove(key);
            else _values[key] = value;
        }

        private IReadOnlyList<string> Words(string key)
        {
            return _values.TryGetValue(key, out object value) ? value as IReadOnlyList<string> : null;
        }

        private void SetWords(string key, IEnumerable<string> value)
        {
            var words = value != null ? new List<string>(value) : null;
            if (words == null || words.Count == 0) _values.Remove(key);
            else _values[key] = words.AsReadOnly();
        }

        private double? Number(string key)
        {
            return _values.TryGetValue(key, out object value) && value is double number ? number : (double?)null;
        }

        private void SetNumber(string key, double? value)
        {
            if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) _values.Remove(key);
            else _values[key] = value.Value;
        }

        public override string ToString()
        {
            return ToJson().ToString(Newtonsoft.Json.Formatting.None);
        }

        internal static string Invariant(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Facts together with where each one came from: Companion-Scan's <c>FactsWithSources</c>, with its
    /// <c>sourcesFor</c> and <c>mergeFacts</c> rules.
    /// </summary>
    public sealed class SourcedFacts
    {
        private readonly Dictionary<string, FactSource> _sources = new Dictionary<string, FactSource>(StringComparer.Ordinal);

        /// <summary>Empty facts with no sources.</summary>
        public SourcedFacts()
        {
            Facts = new ObjectFacts();
        }

        /// <summary>The values.</summary>
        public ObjectFacts Facts { get; private set; }

        /// <summary>Where the fact <paramref name="key"/> came from; <see cref="FactSource.Vision"/> when it was never said.</summary>
        public FactSource SourceOf(string key)
        {
            return _sources.TryGetValue(key, out FactSource source) ? source : FactSource.Vision;
        }

        /// <summary>True when some fact came from a person.</summary>
        public bool AnyFromUser
        {
            get
            {
                foreach (FactSource source in _sources.Values)
                {
                    if (source == FactSource.User) return true;
                }
                return false;
            }
        }

        /// <summary>Every fact of <paramref name="facts"/>, attributed to one source (<c>sourcesFor</c>).</summary>
        public static SourcedFacts Of(ObjectFacts facts, FactSource source)
        {
            var result = new SourcedFacts();
            if (facts == null) return result;
            result.Facts = facts.Clone();
            foreach (string key in facts.PresentKeys()) result._sources[key] = source;
            return result;
        }

        /// <summary>
        /// One value per field (<c>mergeFacts</c>): a field takes the incoming value when it has none, or when the
        /// incoming source ranks higher. At equal rank it keeps its own unless <paramref name="replaceSameRank"/> is set
        /// (a newer, more confident capture). A person's value is never replaced by anything but another person's.
        /// </summary>
        public SourcedFacts MergedWith(SourcedFacts incoming, bool replaceSameRank)
        {
            var result = new SourcedFacts { Facts = Facts.Clone() };
            foreach (KeyValuePair<string, FactSource> pair in _sources) result._sources[pair.Key] = pair.Value;
            if (incoming == null) return result;
            foreach (string key in ObjectFacts.Keys)
            {
                if (!incoming.Facts.Has(key)) continue;
                FactSource inSource = incoming.SourceOf(key);
                bool have = result.Facts.Has(key);
                FactSource baseSource = result.SourceOf(key);
                bool take = !have || (int)inSource > (int)baseSource || ((int)inSource == (int)baseSource && replaceSameRank);
                if (!take) continue;
                result.Facts.CopyFrom(incoming.Facts, key);
                result._sources[key] = inSource;
            }
            return result;
        }

        /// <summary>
        /// A copy without the facts that came from <paramref name="source"/>; the others keep their values and sources. A
        /// fact whose source was never said counts as the vision model's, as <see cref="SourceOf"/> reads it.
        /// </summary>
        public SourcedFacts Without(FactSource source)
        {
            var result = new SourcedFacts();
            foreach (string key in ObjectFacts.Keys)
            {
                if (!Facts.Has(key) || SourceOf(key) == source) continue;
                result.Facts.CopyFrom(Facts, key);
                if (_sources.TryGetValue(key, out FactSource kept)) result._sources[key] = kept;
            }
            return result;
        }

        /// <summary>The sources as Companion-Scan writes <c>factSources</c>: {name: "vision" | "measured" | "user"}.</summary>
        public JObject SourcesJson()
        {
            var json = new JObject();
            foreach (string key in ObjectFacts.Keys)
            {
                if (Facts.Has(key) && _sources.TryGetValue(key, out FactSource source)) json[key] = FactSources.Name(source);
            }
            return json;
        }
    }
}
