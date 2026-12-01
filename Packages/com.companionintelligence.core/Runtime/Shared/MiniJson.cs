using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Companion.Core
{
    /// <summary>
    /// Just enough JSON for small request bodies and flat replies, without Unity's JsonUtility: write an object of
    /// string fields, and read one top-level string, number or boolean field (or a list of strings) from an object.
    /// Other nested values are skipped, not read.
    /// </summary>
    internal static class MiniJson
    {
        public static string Object(params (string key, string value)[] fields)
        {
            var sb = new StringBuilder("{");
            for (int i = 0; i < fields.Length; i++)
            {
                if (i > 0) sb.Append(',');
                Quote(sb, fields[i].key);
                sb.Append(':');
                if (fields[i].value == null) sb.Append("null");
                else Quote(sb, fields[i].value);
            }
            return sb.Append('}').ToString();
        }

        public static string Quote(string value)
        {
            var sb = new StringBuilder();
            Quote(sb, value);
            return sb.ToString();
        }

        private static void Quote(StringBuilder sb, string value)
        {
            sb.Append('"');
            foreach (char c in value ?? string.Empty)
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
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>The string value of a top-level field of a JSON object; false when absent, not a string or unparsable.</summary>
        public static bool TryGetString(string json, string key, out string value)
        {
            value = null;
            try
            {
                if (!TryFind(json, key, out int i)) return false;
                if (i < json.Length && json[i] == '"') { value = ReadString(json, ref i); return true; }
                return false;
            }
            catch (FormatException)
            {
                value = null;
                return false;
            }
        }

        /// <summary>
        /// A top-level field that may be a string or null: true with the string, or true with null for a JSON null; false
        /// when the field is absent, another type, or the text unparsable.
        /// </summary>
        public static bool TryGetStringOrNull(string json, string key, out string value)
        {
            value = null;
            try
            {
                if (!TryFind(json, key, out int i)) return false;
                if (i < json.Length && json[i] == '"') { value = ReadString(json, ref i); return true; }
                return ReadBare(json, i) == "null";
            }
            catch (FormatException)
            {
                value = null;
                return false;
            }
        }

        /// <summary>
        /// A top-level field that is a string or an array (a JWT's <c>aud</c> is either): the string as a list of one, or
        /// the array's strings in order, its other values skipped. False when the field is absent, another type, or the
        /// text unparsable.
        /// </summary>
        public static bool TryGetStrings(string json, string key, out List<string> values)
        {
            values = null;
            try
            {
                if (!TryFind(json, key, out int i)) return false;
                if (i < json.Length && json[i] == '"')
                {
                    values = new List<string> { ReadString(json, ref i) };
                    return true;
                }
                if (i >= json.Length || json[i] != '[') return false;
                i++;
                var found = new List<string>();
                while (true)
                {
                    SkipSpace(json, ref i);
                    if (i >= json.Length) throw new FormatException("unterminated array");
                    if (json[i] == ']') break;
                    if (json[i] == '"') found.Add(ReadString(json, ref i));
                    else SkipValue(json, ref i);
                    SkipSpace(json, ref i);
                    if (i < json.Length && json[i] == ',')
                    {
                        i++;
                        continue;
                    }
                    if (i < json.Length && json[i] == ']') break;
                    throw new FormatException("expected ',' or ']'");
                }
                values = found;
                return true;
            }
            catch (FormatException)
            {
                values = null;
                return false;
            }
        }

        /// <summary>The number value of a top-level field of a JSON object; false when absent, not a number or unparsable.</summary>
        public static bool TryGetNumber(string json, string key, out double value)
        {
            value = 0;
            try
            {
                if (!TryFind(json, key, out int i)) return false;
                string token = ReadBare(json, i);
                return token.Length > 0 && (token[0] == '-' || char.IsDigit(token[0])) &&
                       double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                       !double.IsNaN(value) && !double.IsInfinity(value);
            }
            catch (FormatException)
            {
                value = 0;
                return false;
            }
        }

        /// <summary>The boolean value of a top-level field of a JSON object; false when absent, not true or false, or unparsable.</summary>
        public static bool TryGetBool(string json, string key, out bool value)
        {
            value = false;
            try
            {
                if (!TryFind(json, key, out int i)) return false;
                string token = ReadBare(json, i);
                if (token == "true") { value = true; return true; }
                return token == "false";
            }
            catch (FormatException)
            {
                value = false;
                return false;
            }
        }

        /// <summary>
        /// Finds a top-level field of a JSON object and gives the index where its value starts; false when the text is
        /// not an object or has no such field (the first one counts). Throws FormatException for broken JSON before it.
        /// </summary>
        private static bool TryFind(string json, string key, out int index)
        {
            index = 0;
            if (string.IsNullOrEmpty(json)) return false;
            int i = 0;
            SkipSpace(json, ref i);
            if (i >= json.Length || json[i] != '{') return false;
            i++;
            while (true)
            {
                SkipSpace(json, ref i);
                if (i < json.Length && json[i] == '}') return false;
                string name = ReadString(json, ref i);
                SkipSpace(json, ref i);
                if (i >= json.Length || json[i] != ':') return false;
                i++;
                SkipSpace(json, ref i);
                if (name == key)
                {
                    index = i;
                    return true;
                }
                SkipValue(json, ref i);
                SkipSpace(json, ref i);
                if (i < json.Length && json[i] == ',') { i++; continue; }
                return false;
            }
        }

        /// <summary>A number, true, false or null from <paramref name="i"/>: the text up to the next delimiter.</summary>
        private static string ReadBare(string s, int i)
        {
            int start = i;
            while (i < s.Length && s[i] != ',' && s[i] != '}' && s[i] != ']' && !char.IsWhiteSpace(s[i])) i++;
            return s.Substring(start, i - start);
        }

        private static void SkipSpace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private static string ReadString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') throw new FormatException("expected a string");
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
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
                        if (i + 4 > s.Length) throw new FormatException("short \\u escape");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: throw new FormatException("bad escape");
                }
            }
            throw new FormatException("unterminated string");
        }

        private static void SkipValue(string s, ref int i)
        {
            if (i >= s.Length) throw new FormatException("expected a value");
            char c = s[i];
            if (c == '"') { ReadString(s, ref i); return; }
            if (c == '{' || c == '[')
            {
                char close = c == '{' ? '}' : ']';
                i++;
                while (true)
                {
                    SkipSpace(s, ref i);
                    if (i >= s.Length) throw new FormatException("unterminated container");
                    if (s[i] == close) { i++; return; }
                    if (c == '{')
                    {
                        ReadString(s, ref i);
                        SkipSpace(s, ref i);
                        if (i >= s.Length || s[i] != ':') throw new FormatException("expected ':'");
                        i++;
                        SkipSpace(s, ref i);
                    }
                    SkipValue(s, ref i);
                    SkipSpace(s, ref i);
                    if (i < s.Length && s[i] == ',') i++;
                }
            }
            // A number, true, false or null.
            while (i < s.Length && s[i] != ',' && s[i] != '}' && s[i] != ']' && !char.IsWhiteSpace(s[i])) i++;
        }
    }
}
