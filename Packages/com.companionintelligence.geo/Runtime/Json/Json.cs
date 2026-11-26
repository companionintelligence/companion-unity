using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Companion.Geo.Json
{
    /// <summary>The kind of a <see cref="JsonNode"/>.</summary>
    public enum JsonKind
    {
        Missing,
        Null,
        Bool,
        Number,
        String,
        Array,
        Object,
    }

    /// <summary>
    /// A read-only JSON value. Indexing never throws: a missing key or index gives a node of kind
    /// <see cref="JsonKind.Missing"/>, so <c>root["query"]["geosearch"]</c> is safe on any answer. Unity's JsonUtility
    /// cannot read free-form JSON (Overpass tags, GraphQL errors), and this package takes no dependency, so it carries
    /// this small reader.
    /// </summary>
    public sealed class JsonNode
    {
        public static readonly JsonNode Missing = new JsonNode(JsonKind.Missing, null);

        private readonly object _value;

        private JsonNode(JsonKind kind, object value)
        {
            Kind = kind;
            _value = value;
        }

        public JsonKind Kind { get; }

        public bool IsMissing => Kind == JsonKind.Missing;
        public bool IsNull => Kind == JsonKind.Null || Kind == JsonKind.Missing;

        public JsonNode this[string key]
        {
            get
            {
                if (Kind == JsonKind.Object && ((Dictionary<string, JsonNode>)_value).TryGetValue(key, out JsonNode node)) return node;
                return Missing;
            }
        }

        public JsonNode this[int index]
        {
            get
            {
                if (Kind == JsonKind.Array)
                {
                    var list = (List<JsonNode>)_value;
                    if (index >= 0 && index < list.Count) return list[index];
                }
                return Missing;
            }
        }

        /// <summary>The items of an array; empty for anything else.</summary>
        public IReadOnlyList<JsonNode> Items => Kind == JsonKind.Array ? (IReadOnlyList<JsonNode>)_value : Array.Empty<JsonNode>();

        /// <summary>The members of an object; empty for anything else.</summary>
        public IReadOnlyDictionary<string, JsonNode> Members =>
            Kind == JsonKind.Object ? (IReadOnlyDictionary<string, JsonNode>)_value : EmptyMembers;

        private static readonly Dictionary<string, JsonNode> EmptyMembers = new Dictionary<string, JsonNode>();

        public int Count => Kind == JsonKind.Array ? ((List<JsonNode>)_value).Count : Kind == JsonKind.Object ? ((Dictionary<string, JsonNode>)_value).Count : 0;

        public bool Has(string key) => !this[key].IsMissing;

        /// <summary>The number, or <paramref name="fallback"/> for anything else. A numeric string is not a number.</summary>
        public double AsDouble(double fallback = double.NaN) => Kind == JsonKind.Number ? (double)_value : fallback;

        public double? AsNullableDouble() => Kind == JsonKind.Number ? (double)_value : (double?)null;

        public long AsLong(long fallback = 0)
        {
            if (Kind != JsonKind.Number) return fallback;
            double d = (double)_value;
            return d >= long.MinValue && d <= long.MaxValue ? (long)d : fallback;
        }

        public int AsInt(int fallback = 0)
        {
            if (Kind != JsonKind.Number) return fallback;
            double d = (double)_value;
            return d >= int.MinValue && d <= int.MaxValue ? (int)d : fallback;
        }

        /// <summary>The string, or <paramref name="fallback"/> for anything else (a number is not turned into one).</summary>
        public string AsString(string fallback = null) => Kind == JsonKind.String ? (string)_value : fallback;

        /// <summary>A string as it is, or a number written invariantly: ids come both ways.</summary>
        public string AsIdString()
        {
            if (Kind == JsonKind.String) return (string)_value;
            if (Kind == JsonKind.Number) return ((double)_value).ToString("R", CultureInfo.InvariantCulture);
            return null;
        }

        public bool AsBool(bool fallback = false) => Kind == JsonKind.Bool ? (bool)_value : fallback;

        internal static JsonNode MakeNull() => new JsonNode(JsonKind.Null, null);
        internal static JsonNode MakeBool(bool v) => new JsonNode(JsonKind.Bool, v);
        internal static JsonNode MakeNumber(double v) => new JsonNode(JsonKind.Number, v);
        internal static JsonNode MakeString(string v) => new JsonNode(JsonKind.String, v);
        internal static JsonNode MakeArray(List<JsonNode> v) => new JsonNode(JsonKind.Array, v);
        internal static JsonNode MakeObject(Dictionary<string, JsonNode> v) => new JsonNode(JsonKind.Object, v);
    }

    /// <summary>The JSON was not well formed.</summary>
    public sealed class JsonParseException : FormatException
    {
        public JsonParseException(string message, int position)
            : base(message + " at character " + position.ToString(CultureInfo.InvariantCulture))
        {
            Position = position;
        }

        public int Position { get; }
    }

    /// <summary>RFC 8259 JSON in and out. Numbers are doubles; duplicate keys keep the last value.</summary>
    public static class JsonText
    {
        /// <summary>Nesting deeper than this is refused, so a hostile answer cannot exhaust the stack.</summary>
        public const int MaxDepth = 256;

        public static JsonNode Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            var parser = new Parser(text);
            parser.SkipWhitespace();
            JsonNode value = parser.ReadValue(0);
            parser.SkipWhitespace();
            if (!parser.AtEnd) throw new JsonParseException("Unexpected text after the JSON value", parser.Position);
            return value;
        }

        public static bool TryParse(string text, out JsonNode node, out string error)
        {
            try
            {
                node = Parse(text);
                error = null;
                return true;
            }
            catch (JsonParseException e)
            {
                node = JsonNode.Missing;
                error = e.Message;
                return false;
            }
        }

        /// <summary>A JSON string literal, quotes included.</summary>
        public static string Quote(string value)
        {
            if (value == null) return "null";
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>A JSON number; NaN and infinities, which JSON cannot hold, are written as null.</summary>
        public static string Number(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return "null";
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string s)
            {
                _s = s;
            }

            public int Position => _i;
            public bool AtEnd => _i >= _s.Length;

            public void SkipWhitespace()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r') _i++;
                    else break;
                }
            }

            public JsonNode ReadValue(int depth)
            {
                if (depth > MaxDepth) throw new JsonParseException("JSON nested too deeply", _i);
                if (AtEnd) throw new JsonParseException("Unexpected end of JSON", _i);
                char c = _s[_i];
                switch (c)
                {
                    case '{': return ReadObject(depth);
                    case '[': return ReadArray(depth);
                    case '"': return JsonNode.MakeString(ReadString());
                    case 't': Expect("true"); return JsonNode.MakeBool(true);
                    case 'f': Expect("false"); return JsonNode.MakeBool(false);
                    case 'n': Expect("null"); return JsonNode.MakeNull();
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return JsonNode.MakeNumber(ReadNumber());
                        throw new JsonParseException("Unexpected character '" + c + "'", _i);
                }
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) throw new JsonParseException("Expected " + word, _i);
                _i += word.Length;
            }

            private JsonNode ReadObject(int depth)
            {
                _i++; // {
                var members = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
                SkipWhitespace();
                if (!AtEnd && _s[_i] == '}')
                {
                    _i++;
                    return JsonNode.MakeObject(members);
                }
                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != '"') throw new JsonParseException("Expected a key", _i);
                    string key = ReadString();
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != ':') throw new JsonParseException("Expected ':'", _i);
                    _i++;
                    SkipWhitespace();
                    members[key] = ReadValue(depth + 1);
                    SkipWhitespace();
                    if (AtEnd) throw new JsonParseException("Unexpected end in an object", _i);
                    if (_s[_i] == ',')
                    {
                        _i++;
                        continue;
                    }
                    if (_s[_i] == '}')
                    {
                        _i++;
                        return JsonNode.MakeObject(members);
                    }
                    throw new JsonParseException("Expected ',' or '}'", _i);
                }
            }

            private JsonNode ReadArray(int depth)
            {
                _i++; // [
                var items = new List<JsonNode>();
                SkipWhitespace();
                if (!AtEnd && _s[_i] == ']')
                {
                    _i++;
                    return JsonNode.MakeArray(items);
                }
                while (true)
                {
                    SkipWhitespace();
                    items.Add(ReadValue(depth + 1));
                    SkipWhitespace();
                    if (AtEnd) throw new JsonParseException("Unexpected end in an array", _i);
                    if (_s[_i] == ',')
                    {
                        _i++;
                        continue;
                    }
                    if (_s[_i] == ']')
                    {
                        _i++;
                        return JsonNode.MakeArray(items);
                    }
                    throw new JsonParseException("Expected ',' or ']'", _i);
                }
            }

            private string ReadString()
            {
                _i++; // opening quote
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd) throw new JsonParseException("Unterminated string", _i);
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw new JsonParseException("Control character in a string", _i - 1);
                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }
                    if (AtEnd) throw new JsonParseException("Unterminated escape", _i);
                    char e = _s[_i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_i + 4 > _s.Length) throw new JsonParseException("Short \\u escape", _i);
                            if (!int.TryParse(_s.Substring(_i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code))
                                throw new JsonParseException("Bad \\u escape", _i);
                            sb.Append((char)code);
                            _i += 4;
                            break;
                        default:
                            throw new JsonParseException("Bad escape '\\" + e + "'", _i - 1);
                    }
                }
            }

            private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

            private double ReadNumber()
            {
                int start = _i;
                if (_s[_i] == '-') _i++;
                if (AtEnd) throw new JsonParseException("Bad number", start);
                if (_s[_i] == '0')
                {
                    _i++;
                }
                else if (_s[_i] >= '1' && _s[_i] <= '9')
                {
                    while (!AtEnd && IsAsciiDigit(_s[_i])) _i++;
                }
                else
                {
                    throw new JsonParseException("Bad number", start);
                }
                if (!AtEnd && _s[_i] == '.')
                {
                    _i++;
                    if (AtEnd || !IsAsciiDigit(_s[_i])) throw new JsonParseException("Bad fraction", start);
                    while (!AtEnd && IsAsciiDigit(_s[_i])) _i++;
                }
                if (!AtEnd && (_s[_i] == 'e' || _s[_i] == 'E'))
                {
                    _i++;
                    if (!AtEnd && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                    if (AtEnd || !IsAsciiDigit(_s[_i])) throw new JsonParseException("Bad exponent", start);
                    while (!AtEnd && IsAsciiDigit(_s[_i])) _i++;
                }
                string token = _s.Substring(start, _i - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                    throw new JsonParseException("Bad number", start);
                return value;
            }
        }
    }
}
