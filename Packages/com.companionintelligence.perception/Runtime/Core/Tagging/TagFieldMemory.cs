using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Tagging
{
    /// <summary>
    /// What a person put on tags before, kept on the device so the next tag offers it again: the fields of their own
    /// they made (name and type, and which kinds of object they used each on), and the latest text they gave a field
    /// (an own field's, or a fact's such as brand or where it came from). Nothing in it leaves the device. Engine-free:
    /// the app keeps it as JSON in its own storage (<see cref="ToJson"/>, <see cref="FromJson"/>).
    /// </summary>
    public sealed class TagFieldMemory
    {
        /// <summary>The most own fields it remembers; the least recently used go first.</summary>
        public const int MaxFields = 64;

        /// <summary>The most texts it remembers per field.</summary>
        public const int MaxValues = 6;

        /// <summary>The most object types it remembers per field.</summary>
        public const int MaxTypes = 16;

        private sealed class Remembered
        {
            public string Key;
            public FieldType Type;
            public int Uses;
            public long Last;
            public readonly Dictionary<string, int> ByType = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        private readonly List<Remembered> _fields = new List<Remembered>();
        private readonly Dictionary<string, List<string>> _values = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private long _clock;

        /// <summary>Bumped by every change, so the app knows when to save.</summary>
        public int Version { get; private set; }

        /// <summary>
        /// A person used their own field <paramref name="key"/> of <paramref name="type"/> on an object of the type
        /// <paramref name="label"/> (the tag's label; may be empty). The name keeps its latest spelling and type.
        /// </summary>
        public void UseField(string label, string key, FieldType type)
        {
            string name = TagFields.CleanKey(key);
            if (name.Length == 0 || TagFields.IsMemoryKey(name)) return;
            Remembered field = Find(name);
            if (field == null)
            {
                field = new Remembered();
                _fields.Add(field);
            }
            field.Key = name;
            field.Type = type;
            field.Uses++;
            field.Last = ++_clock;
            string kind = TagFields.CleanKey(label);
            if (kind.Length > 0)
            {
                field.ByType.TryGetValue(kind, out int count);
                field.ByType[kind] = count + 1;
                TrimTypes(field);
            }
            if (_fields.Count > MaxFields)
            {
                _fields.Sort((a, b) => b.Last.CompareTo(a.Last));
                _fields.RemoveRange(MaxFields, _fields.Count - MaxFields);
            }
            Version++;
        }

        /// <summary>A person gave the field <paramref name="key"/> the text <paramref name="value"/>: it comes first among its remembered texts.</summary>
        public void UseText(string key, string value)
        {
            string name = TagFields.CleanKey(key);
            string text = TagFields.Squeeze(value, TagFields.MaxTextChars);
            if (name.Length == 0 || text.Length == 0) return;
            if (!_values.TryGetValue(name, out List<string> list))
            {
                list = new List<string>();
                _values[name] = list;
            }
            list.RemoveAll(v => string.Equals(v, text, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, text);
            if (list.Count > MaxValues) list.RemoveRange(MaxValues, list.Count - MaxValues);
            Version++;
        }

        /// <summary>
        /// The own fields to offer on an object of the type <paramref name="label"/>, at most <paramref name="max"/>: those
        /// used on this type first (most used first), then the rest (most used, then most recent, first).
        /// </summary>
        public IReadOnlyList<KeyValuePair<string, FieldType>> FieldsFor(string label, int max)
        {
            string kind = TagFields.CleanKey(label);
            var order = new List<Remembered>(_fields);
            order.Sort((a, b) =>
            {
                int onA = kind.Length > 0 && a.ByType.TryGetValue(kind, out int ca) ? ca : 0;
                int onB = kind.Length > 0 && b.ByType.TryGetValue(kind, out int cb) ? cb : 0;
                if (onA != onB) return onB.CompareTo(onA);
                if (a.Uses != b.Uses) return b.Uses.CompareTo(a.Uses);
                return b.Last.CompareTo(a.Last);
            });
            var result = new List<KeyValuePair<string, FieldType>>();
            foreach (Remembered field in order)
            {
                if (result.Count >= max) break;
                result.Add(new KeyValuePair<string, FieldType>(field.Key, field.Type));
            }
            return result;
        }

        /// <summary>The type the person last gave their own field <paramref name="key"/> (case ignored), or null when it is not remembered.</summary>
        public FieldType? TypeOf(string key)
        {
            Remembered field = Find(TagFields.CleanKey(key));
            return field?.Type;
        }

        /// <summary>The texts last given the field <paramref name="key"/>, newest first, at most <paramref name="max"/>.</summary>
        public IReadOnlyList<string> TextsFor(string key, int max)
        {
            string name = TagFields.CleanKey(key);
            if (!_values.TryGetValue(name, out List<string> list)) return new string[0];
            return list.GetRange(0, Math.Min(Math.Max(max, 0), list.Count)).AsReadOnly();
        }

        /// <summary>
        /// <c>{"version": 1, "clock": n, "fields": [{"key", "type", "uses", "last", "types": {label: uses}}],
        /// "texts": {key: [text, ...]}}</c>.
        /// </summary>
        public JObject ToJson()
        {
            var fields = new JArray();
            foreach (Remembered field in _fields)
            {
                var types = new JObject();
                foreach (KeyValuePair<string, int> pair in field.ByType) types[pair.Key] = pair.Value;
                fields.Add(new JObject
                {
                    ["key"] = field.Key,
                    ["type"] = TagFields.TypeName(field.Type),
                    ["uses"] = field.Uses,
                    ["last"] = field.Last,
                    ["types"] = types,
                });
            }
            var texts = new JObject();
            foreach (KeyValuePair<string, List<string>> pair in _values) texts[pair.Key] = new JArray(pair.Value);
            return new JObject
            {
                ["version"] = 1,
                ["clock"] = _clock,
                ["fields"] = fields,
                ["texts"] = texts,
            };
        }

        /// <summary>Reads <see cref="ToJson"/>'s form; what does not fit it is left out. Null or anything unreadable gives an empty memory.</summary>
        public static TagFieldMemory FromJson(JObject json)
        {
            var memory = new TagFieldMemory();
            if (json == null) return memory;
            memory._clock = Long(json["clock"]);
            if (json["fields"] is JArray fields)
            {
                foreach (JToken token in fields)
                {
                    if (!(token is JObject entry) || memory._fields.Count >= MaxFields) continue;
                    string key = TagFields.CleanKey(entry["key"]?.Type == JTokenType.String ? (string)entry["key"] : null);
                    if (key.Length == 0 || TagFields.IsMemoryKey(key) || memory.Find(key) != null) continue;
                    if (entry["type"]?.Type != JTokenType.String || !TagFields.TryParseType((string)entry["type"], out FieldType type)) continue;
                    var field = new Remembered { Key = key, Type = type, Uses = (int)Math.Min(int.MaxValue, Math.Max(0, Long(entry["uses"]))), Last = Long(entry["last"]) };
                    if (entry["types"] is JObject types)
                    {
                        foreach (JProperty property in types.Properties())
                        {
                            string kind = TagFields.CleanKey(property.Name);
                            if (kind.Length > 0 && property.Value.Type == JTokenType.Integer) field.ByType[kind] = (int)Math.Min(int.MaxValue, Math.Max(0, (long)property.Value));
                        }
                        TrimTypes(field);
                    }
                    memory._clock = Math.Max(memory._clock, field.Last);
                    memory._fields.Add(field);
                }
            }
            if (json["texts"] is JObject texts)
            {
                foreach (JProperty property in texts.Properties())
                {
                    string key = TagFields.CleanKey(property.Name);
                    if (key.Length == 0 || memory._values.ContainsKey(key) || !(property.Value is JArray list)) continue;
                    var values = new List<string>();
                    foreach (JToken item in list)
                    {
                        if (values.Count >= MaxValues) break;
                        string text = item.Type == JTokenType.String ? TagFields.Squeeze((string)item, TagFields.MaxTextChars) : string.Empty;
                        if (text.Length > 0 && !values.Exists(v => string.Equals(v, text, StringComparison.OrdinalIgnoreCase))) values.Add(text);
                    }
                    if (values.Count > 0) memory._values[key] = values;
                }
            }
            return memory;
        }

        /// <summary><see cref="ToJson"/> as compact text, as the app stores it.</summary>
        public string ToText()
        {
            return ToJson().ToString(Newtonsoft.Json.Formatting.None);
        }

        /// <summary>Reads <see cref="ToJson"/>'s form from text; empty, broken or missing text gives an empty memory.</summary>
        public static TagFieldMemory Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new TagFieldMemory();
            try
            {
                return FromJson(JObject.Parse(text));
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return new TagFieldMemory();
            }
        }

        private Remembered Find(string key)
        {
            foreach (Remembered field in _fields)
            {
                if (string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase)) return field;
            }
            return null;
        }

        private static void TrimTypes(Remembered field)
        {
            if (field.ByType.Count <= MaxTypes) return;
            var kinds = new List<KeyValuePair<string, int>>(field.ByType);
            kinds.Sort((a, b) => b.Value.CompareTo(a.Value));
            field.ByType.Clear();
            for (int i = 0; i < MaxTypes; i++) field.ByType[kinds[i].Key] = kinds[i].Value;
        }

        private static long Long(JToken token)
        {
            if (token == null || token.Type != JTokenType.Integer) return 0;
            try
            {
                return Convert.ToInt64(((JValue)token).Value, CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                return 0;
            }
        }
    }
}
