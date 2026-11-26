using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Companion.AI.Json
{
    /// <summary>
    /// Writes compact JSON in the order the calls come, so a request body is exactly what a test expects. Engine-free,
    /// so it replaces <c>JsonUtility</c> in code the .NET harness tests. Numbers use the invariant culture; a float
    /// writes its shortest round-trip form (0.7f is <c>0.7</c>).
    /// </summary>
    public sealed class JsonWriter
    {
        private readonly StringBuilder _out = new StringBuilder();
        private readonly Stack<bool> _first = new Stack<bool>(); // per open container: no value written yet
        private bool _afterName;

        public JsonWriter BeginObject() { BeforeValue(); _out.Append('{'); _first.Push(true); return this; }

        public JsonWriter EndObject()
        {
            if (_first.Count == 0) throw new InvalidOperationException("No object is open.");
            _first.Pop();
            _out.Append('}');
            return this;
        }

        public JsonWriter BeginArray() { BeforeValue(); _out.Append('['); _first.Push(true); return this; }

        public JsonWriter EndArray()
        {
            if (_first.Count == 0) throw new InvalidOperationException("No array is open.");
            _first.Pop();
            _out.Append(']');
            return this;
        }

        public JsonWriter Name(string name)
        {
            if (_first.Count == 0) throw new InvalidOperationException("A name needs an open object.");
            Separate();
            AppendString(name ?? string.Empty);
            _out.Append(':');
            _afterName = true;
            return this;
        }

        public JsonWriter String(string value)
        {
            BeforeValue();
            if (value == null) _out.Append("null");
            else AppendString(value);
            return this;
        }

        public JsonWriter Number(long value) { BeforeValue(); _out.Append(value.ToString(CultureInfo.InvariantCulture)); return this; }

        public JsonWriter Number(float value)
        {
            BeforeValue();
            _out.Append(IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) : "0");
            return this;
        }

        public JsonWriter Number(double value)
        {
            BeforeValue();
            _out.Append(!double.IsNaN(value) && !double.IsInfinity(value) ? value.ToString("R", CultureInfo.InvariantCulture) : "0");
            return this;
        }

        public JsonWriter Bool(bool value) { BeforeValue(); _out.Append(value ? "true" : "false"); return this; }

        public JsonWriter Null() { BeforeValue(); _out.Append("null"); return this; }

        public JsonWriter Property(string name, string value) => Name(name).String(value);
        public JsonWriter Property(string name, long value) => Name(name).Number(value);
        public JsonWriter Property(string name, float value) => Name(name).Number(value);
        public JsonWriter Property(string name, bool value) => Name(name).Bool(value);

        public JsonWriter StringArray(string name, IEnumerable<string> values)
        {
            Name(name).BeginArray();
            if (values != null)
            {
                foreach (var value in values) String(value);
            }
            return EndArray();
        }

        public override string ToString()
        {
            if (_first.Count != 0) throw new InvalidOperationException("An object or array is still open.");
            return _out.ToString();
        }

        /// <summary>A JSON string literal, quotes included.</summary>
        public static string Quote(string value) => new JsonWriter().String(value ?? string.Empty).ToString();

        private void BeforeValue()
        {
            if (_afterName)
            {
                _afterName = false;
                return;
            }
            if (_first.Count > 0) Separate();
        }

        private void Separate()
        {
            if (_first.Peek()) { _first.Pop(); _first.Push(false); }
            else _out.Append(',');
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private void AppendString(string value)
        {
            _out.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': _out.Append("\\\""); break;
                    case '\\': _out.Append("\\\\"); break;
                    case '\n': _out.Append("\\n"); break;
                    case '\r': _out.Append("\\r"); break;
                    case '\t': _out.Append("\\t"); break;
                    case '\b': _out.Append("\\b"); break;
                    case '\f': _out.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029')
                            _out.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else _out.Append(c);
                        break;
                }
            }
            _out.Append('"');
        }
    }
}
