using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Companion.AI.Json
{
    public enum JsonType { Null, Bool, Number, String, Array, Object }

    /// <summary>The input was not JSON.</summary>
    public sealed class JsonException : Exception
    {
        public JsonException(string message, int position) : base(message + " at character " + position) { Position = position; }
        public int Position { get; }
    }

    /// <summary>
    /// A parsed JSON value. Reading is forgiving in one way only: a missing member or index gives null, and the typed
    /// getters give null for the wrong type, so a reply with an unexpected shape reads as "no answer" instead of throwing.
    /// Parsing itself is strict (RFC 8259), with a depth limit, so a hostile body cannot exhaust the stack.
    /// </summary>
    public sealed class JsonNode
    {
        public const int MaxDepth = 64;

        private static readonly JsonNode NullNode = new JsonNode(JsonType.Null);
        private string _string;
        private double _number;
        private bool _bool;
        private List<JsonNode> _items;
        private List<KeyValuePair<string, JsonNode>> _members;

        private JsonNode(JsonType type) { Type = type; }

        public JsonType Type { get; }
        public bool IsNull => Type == JsonType.Null;
        public bool IsObject => Type == JsonType.Object;
        public bool IsArray => Type == JsonType.Array;

        /// <summary>The member's value; null when this is not an object or has no such member (the last duplicate wins).</summary>
        public JsonNode this[string name]
        {
            get
            {
                if (_members == null || name == null) return null;
                for (int i = _members.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(_members[i].Key, name, StringComparison.Ordinal)) return _members[i].Value;
                }
                return null;
            }
        }

        /// <summary>The item; null when this is not an array or the index is out of range.</summary>
        public JsonNode this[int index] => _items != null && index >= 0 && index < _items.Count ? _items[index] : null;

        /// <summary>Items of an array or members of an object; 0 otherwise.</summary>
        public int Count => _items != null ? _items.Count : _members != null ? _members.Count : 0;

        public IEnumerable<JsonNode> Items => _items ?? (IEnumerable<JsonNode>)Array.Empty<JsonNode>();

        public IEnumerable<KeyValuePair<string, JsonNode>> Members =>
            _members ?? (IEnumerable<KeyValuePair<string, JsonNode>>)Array.Empty<KeyValuePair<string, JsonNode>>();

        public string AsString => Type == JsonType.String ? _string : null;
        public double? AsNumber => Type == JsonType.Number ? _number : (double?)null;
        public bool? AsBool => Type == JsonType.Bool ? _bool : (bool?)null;

        public long? AsLong
        {
            get
            {
                if (Type != JsonType.Number || Math.Floor(_number) != _number || Math.Abs(_number) > 9.007199254740992e15) return null;
                return (long)_number;
            }
        }

        /// <summary>Parses a whole document. Throws <see cref="JsonException"/> on anything that is not JSON.</summary>
        public static JsonNode Parse(string text)
        {
            if (text == null) throw new JsonException("No text", 0);
            var parser = new Parser(text);
            var node = parser.ParseDocument();
            return node;
        }

        /// <summary>Parses a whole document, or gives null with the reason.</summary>
        public static JsonNode TryParse(string text, out string error)
        {
            try
            {
                error = null;
                return Parse(text);
            }
            catch (JsonException e)
            {
                error = e.Message;
                return null;
            }
        }

        public override string ToString()
        {
            switch (Type)
            {
                case JsonType.String: return _string;
                case JsonType.Number: return _number.ToString("R", CultureInfo.InvariantCulture);
                case JsonType.Bool: return _bool ? "true" : "false";
                case JsonType.Null: return "null";
                default: return Type == JsonType.Array ? "[" + Count + " items]" : "{" + Count + " members}";
            }
        }

        private sealed class Parser
        {
            private readonly string _text;
            private int _pos;

            public Parser(string text) { _text = text; }

            public JsonNode ParseDocument()
            {
                SkipWhitespace();
                var value = ParseValue(0);
                SkipWhitespace();
                if (_pos != _text.Length) throw new JsonException("Unexpected text after the value", _pos);
                return value;
            }

            private JsonNode ParseValue(int depth)
            {
                if (depth > MaxDepth) throw new JsonException("Nested too deeply", _pos);
                if (_pos >= _text.Length) throw new JsonException("Unexpected end", _pos);

                char c = _text[_pos];
                switch (c)
                {
                    case '{': return ParseObject(depth);
                    case '[': return ParseArray(depth);
                    case '"': return new JsonNode(JsonType.String) { _string = ParseString() };
                    case 't': Expect("true"); return new JsonNode(JsonType.Bool) { _bool = true };
                    case 'f': Expect("false"); return new JsonNode(JsonType.Bool) { _bool = false };
                    case 'n': Expect("null"); return NullNode;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                        throw new JsonException("Unexpected character '" + c + "'", _pos);
                }
            }

            private JsonNode ParseObject(int depth)
            {
                var node = new JsonNode(JsonType.Object) { _members = new List<KeyValuePair<string, JsonNode>>() };
                _pos++; // {
                SkipWhitespace();
                if (Peek() == '}') { _pos++; return node; }

                while (true)
                {
                    SkipWhitespace();
                    if (Peek() != '"') throw new JsonException("Expected a member name", _pos);
                    string name = ParseString();
                    SkipWhitespace();
                    if (Peek() != ':') throw new JsonException("Expected ':'", _pos);
                    _pos++;
                    SkipWhitespace();
                    node._members.Add(new KeyValuePair<string, JsonNode>(name, ParseValue(depth + 1)));
                    SkipWhitespace();
                    char c = Peek();
                    _pos++;
                    if (c == '}') return node;
                    if (c != ',') throw new JsonException("Expected ',' or '}'", _pos - 1);
                }
            }

            private JsonNode ParseArray(int depth)
            {
                var node = new JsonNode(JsonType.Array) { _items = new List<JsonNode>() };
                _pos++; // [
                SkipWhitespace();
                if (Peek() == ']') { _pos++; return node; }

                while (true)
                {
                    SkipWhitespace();
                    node._items.Add(ParseValue(depth + 1));
                    SkipWhitespace();
                    char c = Peek();
                    _pos++;
                    if (c == ']') return node;
                    if (c != ',') throw new JsonException("Expected ',' or ']'", _pos - 1);
                }
            }

            private string ParseString()
            {
                _pos++; // opening quote
                var sb = new StringBuilder();
                while (true)
                {
                    if (_pos >= _text.Length) throw new JsonException("Unterminated string", _pos);
                    char c = _text[_pos++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw new JsonException("Control character in a string", _pos - 1);
                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }

                    if (_pos >= _text.Length) throw new JsonException("Unterminated escape", _pos);
                    char e = _text[_pos++];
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
                        case 'u': sb.Append(ParseHex4()); break;
                        default: throw new JsonException("Unknown escape '\\" + e + "'", _pos - 1);
                    }
                }
            }

            private char ParseHex4()
            {
                if (_pos + 4 > _text.Length) throw new JsonException("Short \\u escape", _pos);
                int value = 0;
                for (int i = 0; i < 4; i++)
                {
                    char h = _text[_pos++];
                    int digit = h >= '0' && h <= '9' ? h - '0'
                        : h >= 'a' && h <= 'f' ? h - 'a' + 10
                        : h >= 'A' && h <= 'F' ? h - 'A' + 10
                        : -1;
                    if (digit < 0) throw new JsonException("Bad \\u escape", _pos - 1);
                    value = value * 16 + digit;
                }
                return (char)value; // surrogate pairs arrive as two escapes and join in the string
            }

            private JsonNode ParseNumber()
            {
                int start = _pos;
                if (Peek() == '-') _pos++;
                if (Peek() == '0') _pos++;
                else if (IsDigit(Peek())) { while (IsDigit(Peek())) _pos++; }
                else throw new JsonException("Bad number", _pos);

                if (Peek() == '.')
                {
                    _pos++;
                    if (!IsDigit(Peek())) throw new JsonException("Bad fraction", _pos);
                    while (IsDigit(Peek())) _pos++;
                }
                if (Peek() == 'e' || Peek() == 'E')
                {
                    _pos++;
                    if (Peek() == '+' || Peek() == '-') _pos++;
                    if (!IsDigit(Peek())) throw new JsonException("Bad exponent", _pos);
                    while (IsDigit(Peek())) _pos++;
                }

                string token = _text.Substring(start, _pos - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                    throw new JsonException("Bad number", start);
                return new JsonNode(JsonType.Number) { _number = value };
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_text, _pos, word, 0, word.Length) != 0) throw new JsonException("Expected " + word, _pos);
                _pos += word.Length;
            }

            private char Peek() => _pos < _text.Length ? _text[_pos] : '\0';

            private static bool IsDigit(char c) => c >= '0' && c <= '9';

            private void SkipWhitespace()
            {
                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if (c != ' ' && c != '\t' && c != '\n' && c != '\r') return;
                    _pos++;
                }
            }
        }
    }
}
