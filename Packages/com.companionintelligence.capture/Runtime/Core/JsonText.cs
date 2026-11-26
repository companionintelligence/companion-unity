using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Companion.Capture
{
    /// Just enough JSON for the capture layer: writing numbers and strings, and reading a reply into plain values
    /// (Dictionary&lt;string, object&gt;, List&lt;object&gt;, double, string, bool, null). The Scan server's replies are small
    /// objects; this keeps the engine-free core free of a JSON library, and is not meant for anything large.
    public static class JsonText
    {
        /// A finite number in invariant culture, so the decimal separator is always '.'. NaN and infinity have no JSON
        /// form, so they become 0 rather than an invalid document.
        public static string Number(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return "0";
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// Appends `value` as a JSON string, quoted and escaped.
        public static void AppendString(StringBuilder sb, string value)
        {
            sb.Append('"');
            if (value != null)
            {
                foreach (char c in value)
                {
                    switch (c)
                    {
                        case '"':
                            sb.Append("\\\"");
                            break;
                        case '\\':
                            sb.Append("\\\\");
                            break;
                        case '\n':
                            sb.Append("\\n");
                            break;
                        case '\r':
                            sb.Append("\\r");
                            break;
                        case '\t':
                            sb.Append("\\t");
                            break;
                        case '\b':
                            sb.Append("\\b");
                            break;
                        case '\f':
                            sb.Append("\\f");
                            break;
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
            }
            sb.Append('"');
        }

        /// `value` as a JSON string, quoted and escaped.
        public static string Quote(string value)
        {
            var sb = new StringBuilder((value?.Length ?? 0) + 2);
            AppendString(sb, value);
            return sb.ToString();
        }

        /// Reads a JSON document. False, with a reason, for anything that is not exactly one JSON value.
        public static bool TryParse(string json, out object value, out string error)
        {
            value = null;
            error = null;
            if (json == null)
            {
                error = "no text";
                return false;
            }
            var reader = new Reader(json);
            try
            {
                reader.SkipSpace();
                value = reader.ReadValue(0);
                reader.SkipSpace();
                if (!reader.AtEnd) throw new FormatException("text after the value at " + reader.Position);
                return true;
            }
            catch (FormatException e)
            {
                value = null;
                error = e.Message;
                return false;
            }
        }

        /// The string member `name` of a JSON object document; false when the text is not an object or the member is
        /// missing or not a string.
        public static bool TryGetString(string json, string name, out string value)
        {
            value = null;
            if (!TryParse(json, out object parsed, out _)) return false;
            if (!(parsed is Dictionary<string, object> obj)) return false;
            if (!obj.TryGetValue(name, out object member)) return false;
            value = member as string;
            return value != null;
        }

        private sealed class Reader
        {
            private const int MaxDepth = 64;
            private readonly string _text;
            private int _at;

            public Reader(string text)
            {
                _text = text;
            }

            public bool AtEnd => _at >= _text.Length;
            public int Position => _at;

            public void SkipSpace()
            {
                while (_at < _text.Length)
                {
                    char c = _text[_at];
                    if (c != ' ' && c != '\t' && c != '\n' && c != '\r') break;
                    _at++;
                }
            }

            public object ReadValue(int depth)
            {
                if (depth > MaxDepth) throw new FormatException("nested deeper than " + MaxDepth);
                if (AtEnd) throw new FormatException("a value was expected at the end of the text");
                char c = _text[_at];
                switch (c)
                {
                    case '{':
                        return ReadObject(depth);
                    case '[':
                        return ReadArray(depth);
                    case '"':
                        return ReadString();
                    case 't':
                        Expect("true");
                        return true;
                    case 'f':
                        Expect("false");
                        return false;
                    case 'n':
                        Expect("null");
                        return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                        throw new FormatException("unexpected '" + c + "' at " + _at);
                }
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                _at++;
                SkipSpace();
                if (Peek('}'))
                {
                    _at++;
                    return result;
                }
                while (true)
                {
                    SkipSpace();
                    if (!Peek('"')) throw new FormatException("a member name was expected at " + _at);
                    string name = ReadString();
                    SkipSpace();
                    if (!Peek(':')) throw new FormatException("':' was expected at " + _at);
                    _at++;
                    SkipSpace();
                    result[name] = ReadValue(depth + 1);
                    SkipSpace();
                    if (Peek(','))
                    {
                        _at++;
                        continue;
                    }
                    if (Peek('}'))
                    {
                        _at++;
                        return result;
                    }
                    throw new FormatException("',' or '}' was expected at " + _at);
                }
            }

            private List<object> ReadArray(int depth)
            {
                var result = new List<object>();
                _at++;
                SkipSpace();
                if (Peek(']'))
                {
                    _at++;
                    return result;
                }
                while (true)
                {
                    SkipSpace();
                    result.Add(ReadValue(depth + 1));
                    SkipSpace();
                    if (Peek(','))
                    {
                        _at++;
                        continue;
                    }
                    if (Peek(']'))
                    {
                        _at++;
                        return result;
                    }
                    throw new FormatException("',' or ']' was expected at " + _at);
                }
            }

            private string ReadString()
            {
                _at++; // the opening quote
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd) throw new FormatException("the string is not closed");
                    char c = _text[_at++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw new FormatException("a control character in a string at " + (_at - 1));
                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }
                    if (AtEnd) throw new FormatException("the escape is not finished");
                    char e = _text[_at++];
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
                            if (_at + 4 > _text.Length) throw new FormatException("a \\u escape needs four digits");
                            if (!int.TryParse(_text.Substring(_at, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code))
                            {
                                throw new FormatException("a \\u escape needs four hex digits at " + _at);
                            }
                            sb.Append((char)code);
                            _at += 4;
                            break;
                        default:
                            throw new FormatException("an unknown escape \\" + e + " at " + (_at - 1));
                    }
                }
            }

            private double ReadNumber()
            {
                int start = _at;
                if (Peek('-')) _at++;
                if (Peek('0'))
                {
                    _at++;
                }
                else
                {
                    if (!Digit()) throw new FormatException("a digit was expected at " + _at);
                    while (Digit()) _at++;
                }
                if (Peek('.'))
                {
                    _at++;
                    if (!Digit()) throw new FormatException("a digit was expected after '.' at " + _at);
                    while (Digit()) _at++;
                }
                if (Peek('e') || Peek('E'))
                {
                    _at++;
                    if (Peek('+') || Peek('-')) _at++;
                    if (!Digit()) throw new FormatException("a digit was expected in the exponent at " + _at);
                    while (Digit()) _at++;
                }
                return double.Parse(_text.Substring(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            private bool Digit()
            {
                return _at < _text.Length && _text[_at] >= '0' && _text[_at] <= '9';
            }

            private bool Peek(char c)
            {
                return _at < _text.Length && _text[_at] == c;
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_text, _at, word, 0, word.Length) != 0)
                {
                    throw new FormatException("'" + word + "' was expected at " + _at);
                }
                _at += word.Length;
            }
        }
    }
}
