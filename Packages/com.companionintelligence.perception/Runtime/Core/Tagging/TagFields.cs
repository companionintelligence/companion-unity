using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Perception.Facts;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Tagging
{
    /// <summary>What a person's own field on a tag holds. The wire names are "string", "float", "integer", "date" and "boolean".</summary>
    public enum FieldType
    {
        Text,
        Number,
        Integer,
        Date,
        Boolean,
    }

    /// <summary>One field a person added to a tag beyond Memory's facts: a name of their own, a type and a value.</summary>
    public sealed class TagField
    {
        internal TagField(string key, FieldType type, object value)
        {
            Key = key;
            Type = type;
            Value = value;
        }

        /// <summary>The name the person gave it, as they spelled it.</summary>
        public string Key { get; }

        public FieldType Type { get; }

        /// <summary>A string for text, a double for a number, a long for a whole number, <c>yyyy-MM-dd</c> for a date, a bool for yes or no.</summary>
        public object Value { get; }

        /// <summary>The value as JSON: a string, a number or true/false.</summary>
        public JToken ValueJson()
        {
            return TagFields.ValueJson(Value);
        }
    }

    /// <summary>
    /// The rules of a person's own fields, and their JSON: <c>{"&lt;key&gt;": {"type": "string" | "float" | "integer" |
    /// "date" | "boolean", "value": ...}}</c> in the order added, as the GLB node's extras, the sidecar entry and the
    /// session extras carry them (<c>fields</c>). Each tag holds its own copy of its values (denormalised): nothing
    /// refers to another tag or a shared table.
    /// </summary>
    public static class TagFields
    {
        /// <summary>The longest name a person may give a field.</summary>
        public const int MaxKeyChars = 40;

        /// <summary>The longest text value.</summary>
        public const int MaxTextChars = 200;

        /// <summary>The most own fields one tag holds.</summary>
        public const int MaxFields = 24;

        /// <summary>The fields of Memory's that are not facts: set on the tag itself, never as a person's own field.</summary>
        public static readonly IReadOnlyList<string> MemoryOnlyKeys = Array.AsReadOnly(new[] { "description", "type", "label" });

        /// <summary>"string", "float", "integer", "date" or "boolean".</summary>
        public static string TypeName(FieldType type)
        {
            switch (type)
            {
                case FieldType.Number:
                    return "float";
                case FieldType.Integer:
                    return "integer";
                case FieldType.Date:
                    return "date";
                case FieldType.Boolean:
                    return "boolean";
                default:
                    return "string";
            }
        }

        /// <summary>The type a wire name stands for; false for anything else.</summary>
        public static bool TryParseType(string name, out FieldType type)
        {
            switch (name)
            {
                case "string":
                    type = FieldType.Text;
                    return true;
                case "float":
                    type = FieldType.Number;
                    return true;
                case "integer":
                    type = FieldType.Integer;
                    return true;
                case "date":
                    type = FieldType.Date;
                    return true;
                case "boolean":
                    type = FieldType.Boolean;
                    return true;
                default:
                    type = FieldType.Text;
                    return false;
            }
        }

        /// <summary>A field's name as kept: runs of white space made one space, trimmed, cut to <see cref="MaxKeyChars"/>; empty when blank.</summary>
        public static string CleanKey(string key)
        {
            return Squeeze(key, MaxKeyChars);
        }

        /// <summary>
        /// Whether <paramref name="key"/> (case ignored) is one of Memory's own fields: a fact (<see cref="ObjectFacts.Keys"/>)
        /// or one of <see cref="MemoryOnlyKeys"/>. Those are set as what they are, never as a person's own field.
        /// </summary>
        public static bool IsMemoryKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            foreach (string fact in ObjectFacts.Keys)
            {
                if (string.Equals(fact, key, StringComparison.OrdinalIgnoreCase)) return true;
            }
            foreach (string other in MemoryOnlyKeys)
            {
                if (string.Equals(other, key, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// <paramref name="value"/> in the form a field of <paramref name="type"/> holds it (see <see cref="TagField.Value"/>),
        /// or null when it is not one: text has its white space squeezed and is cut to <see cref="MaxTextChars"/> (empty is
        /// none); a number must be finite; a whole number whole; a date a <c>yyyy-MM-dd</c> day or a DateTime; yes or no a bool.
        /// </summary>
        public static object Normalize(FieldType type, object value)
        {
            if (value == null) return null;
            switch (type)
            {
                case FieldType.Text:
                {
                    string text = Squeeze(value as string, MaxTextChars);
                    return text.Length > 0 ? text : null;
                }
                case FieldType.Number:
                {
                    double? number = AsDouble(value);
                    return number.HasValue ? number.Value : (object)null;
                }
                case FieldType.Integer:
                {
                    double? number = AsDouble(value);
                    if (!number.HasValue || Math.Floor(number.Value) != number.Value || Math.Abs(number.Value) >= 1e15) return null;
                    return (long)number.Value;
                }
                case FieldType.Date:
                    if (value is DateTime day) return ObjectFacts.DateText(day);
                    return value is string text2 && ObjectFacts.IsDateText(text2) ? text2 : null;
                case FieldType.Boolean:
                    return value is bool flag ? flag : (object)null;
                default:
                    return null;
            }
        }

        /// <summary>The fields as their JSON object, in order; an empty object when there are none.</summary>
        public static JObject ToJson(IEnumerable<TagField> fields)
        {
            var json = new JObject();
            if (fields == null) return json;
            foreach (TagField field in fields)
            {
                json[field.Key] = new JObject
                {
                    ["type"] = TypeName(field.Type),
                    ["value"] = field.ValueJson(),
                };
            }
            return json;
        }

        /// <summary>
        /// Reads <see cref="ToJson"/>'s form. An entry is left out when its name is blank or one of Memory's, its type is
        /// unknown, its value does not fit the type, or its name repeats an earlier one (case ignored); past
        /// <see cref="MaxFields"/> the rest are left out. Null gives none.
        /// </summary>
        public static List<TagField> FromJson(JObject json)
        {
            var fields = new List<TagField>();
            if (json == null) return fields;
            foreach (JProperty property in json.Properties())
            {
                if (fields.Count >= MaxFields) break;
                string key = CleanKey(property.Name);
                if (key.Length == 0 || IsMemoryKey(key) || IndexOf(fields, key) >= 0) continue;
                if (!(property.Value is JObject entry)) continue;
                if (!(entry["type"] is JValue typeName) || typeName.Type != JTokenType.String) continue;
                if (!TryParseType((string)typeName, out FieldType type)) continue;
                object value = Normalize(type, FromToken(entry["value"]));
                if (value == null) continue;
                fields.Add(new TagField(key, type, value));
            }
            return fields;
        }

        /// <summary>The index of the field named <paramref name="key"/> (case ignored) in <paramref name="fields"/>, or -1.</summary>
        public static int IndexOf(IReadOnlyList<TagField> fields, string key)
        {
            if (fields == null || key == null) return -1;
            for (int i = 0; i < fields.Count; i++)
            {
                if (string.Equals(fields[i].Key, key, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        /// <summary>A value as a tag sheet shows it: the text, "12.5", "3", "2 Dec 2026", "Yes" or "No".</summary>
        public static string Show(FieldType type, object value)
        {
            switch (value)
            {
                case null:
                    return string.Empty;
                case bool flag:
                    return flag ? "Yes" : "No";
                case double number:
                    return number.ToString("0.######", CultureInfo.InvariantCulture);
                case long whole:
                    return whole.ToString(CultureInfo.InvariantCulture);
                case string text when type == FieldType.Date:
                    return ShowDate(text);
                case string text:
                    return text;
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>A <c>yyyy-MM-dd</c> day as "2 Dec 2026"; anything else as given.</summary>
        public static string ShowDate(string text)
        {
            if (!ObjectFacts.IsDateText(text)) return text ?? string.Empty;
            return DateTime.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        }

        internal static JToken ValueJson(object value)
        {
            switch (value)
            {
                case null:
                    return JValue.CreateNull();
                case bool flag:
                    return new JValue(flag);
                case double number:
                    return ObjectFacts.JsonNumber(number);
                case long whole:
                    return new JValue(whole);
                default:
                    return new JValue(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
        }

        private static object FromToken(JToken token)
        {
            if (!(token is JValue value)) return null;
            switch (value.Type)
            {
                case JTokenType.String:
                    return (string)value;
                case JTokenType.Integer:
                    return value.Value<long>();
                case JTokenType.Float:
                    return value.Value<double>();
                case JTokenType.Boolean:
                    return value.Value<bool>();
                case JTokenType.Date:
                    return value.Value<DateTime>();
                default:
                    return null;
            }
        }

        private static double? AsDouble(object value)
        {
            double number;
            switch (value)
            {
                case double d:
                    number = d;
                    break;
                case float f:
                    number = f;
                    break;
                case long l:
                    number = l;
                    break;
                case int i:
                    number = i;
                    break;
                case decimal m:
                    number = (double)m;
                    break;
                default:
                    return null;
            }
            return double.IsNaN(number) || double.IsInfinity(number) ? (double?)null : number;
        }

        internal static string Squeeze(string text, int maxChars)
        {
            if (text == null) return string.Empty;
            string squeezed = string.Join(" ", text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            return squeezed.Length > maxChars ? squeezed.Substring(0, maxChars).Trim() : squeezed;
        }
    }
}
