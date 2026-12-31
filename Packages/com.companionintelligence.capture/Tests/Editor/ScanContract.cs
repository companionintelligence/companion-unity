// The Scan contract (Tests/Fixtures~/scan-contract): the calls a phone makes to the Scan server for one scan, written
// down as data. Companion-Scan keeps the folder in tests/fixtures/scan-contract and tests its server against it;
// tools/sync-scan-contract.sh copies it here. The folder name ends in "~", so Unity does not import it, and the tests
// read it from disk: from the project root in Unity, from the package folder in the .NET runners (Tests~/DotNet), or from
// COMPANION_SCAN_CONTRACT. Its README says how a file reads; the checks here read it as Companion-Scan's
// tests/unit/server/scan_contract.test.ts does, so both sides hold a document to the same rules.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public static class ScanContract
    {
        public const string Folder = "scan-contract";

        /// Where Companion-Scan keeps the folder, under its checkout (COMPANION_SCAN_DIR).
        public const string ScanCopy = "tests/fixtures/scan-contract";

        private static string _directory;

        public static string Directory => _directory ?? (_directory = Find());

        /// A Companion-Scan checkout to compare the copy with, but for its line endings (COMPANION_SCAN_DIR), or null.
        public static string ScanCheckout
        {
            get
            {
                string dir = Environment.GetEnvironmentVariable("COMPANION_SCAN_DIR");
                return string.IsNullOrEmpty(dir) ? null : dir;
            }
        }

        /// A fixture, read with the capture layer's own JSON reader.
        public static Dictionary<string, object> Load(string file)
        {
            string text = File.ReadAllText(Path.Combine(Directory, file));
            Assert.IsTrue(JsonText.TryParse(text, out object parsed, out string error), file + ": " + error);
            Assert.IsInstanceOf<Dictionary<string, object>>(parsed, file + " is a JSON object");
            return (Dictionary<string, object>)parsed;
        }

        /// A document the app's code wrote, parsed.
        public static object Parse(string json, string what)
        {
            Assert.IsTrue(JsonText.TryParse(json, out object parsed, out string error), what + " is JSON: " + error + "\n" + json);
            return parsed;
        }

        /// The README's contract version, and the files its Files section lists.
        public static int Readme(out List<string> files)
        {
            string text = File.ReadAllText(Path.Combine(Directory, "README.md"));
            Match version = Regex.Match(text, @"^Contract version: (\d+)\r?$", RegexOptions.Multiline);
            Assert.IsTrue(version.Success, "the README states the contract version");
            files = new List<string>();
            foreach (string section in Regex.Split(text, "^## ", RegexOptions.Multiline))
            {
                if (!section.StartsWith("Files", StringComparison.Ordinal)) continue;
                foreach (Match file in Regex.Matches(section, @"^- `([^`]+)`", RegexOptions.Multiline)) files.Add(file.Groups[1].Value);
            }
            Assert.IsNotEmpty(files, "the README has a Files section");
            return int.Parse(version.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        /// The member at a dotted path of a document (`reply.example`), or null.
        public static object At(object node, string path)
        {
            foreach (string name in path.Split('.'))
            {
                if (!(node is Dictionary<string, object> obj) || !obj.TryGetValue(name, out node)) return null;
            }
            return node;
        }

        /// The object at a dotted path, which must be there.
        public static Dictionary<string, object> Object(object node, string path)
        {
            var found = At(node, path) as Dictionary<string, object>;
            Assert.IsNotNull(found, path + " is an object");
            return found;
        }

        /// The string at a dotted path, which must be there.
        public static string Text(object node, string path)
        {
            var found = At(node, path) as string;
            Assert.IsNotNull(found, path + " is a string");
            return found;
        }

        /// The number at a dotted path, which must be there.
        public static double Number(object node, string path)
        {
            object found = At(node, path);
            Assert.IsInstanceOf<double>(found, path + " is a number");
            return (double)found;
        }

        /// The list at a dotted path, which must be there.
        public static List<object> List(object node, string path)
        {
            var found = At(node, path) as List<object>;
            Assert.IsNotNull(found, path + " is a list");
            return found;
        }

        /// A `fields` map (a path to its types) at a dotted path.
        public static Dictionary<string, string> Fields(object node, string path)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> field in Object(node, path)) fields[field.Key] = (string)field.Value;
            return fields;
        }

        /// A `values` map (a path to the only values it may take) at a dotted path; empty when there is none.
        public static Dictionary<string, List<object>> Values(object node, string path)
        {
            var values = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            if (At(node, path) is Dictionary<string, object> map)
            {
                foreach (KeyValuePair<string, object> field in map) values[field.Key] = (List<object>)field.Value;
            }
            return values;
        }

        /// A fixture's template with an index put in: `kf-{index}.jpg`, `kf-{index:D5}.jpg`.
        public static string WithIndex(string template, int index)
        {
            return template.Replace("{index:D5}", index.ToString("D5", CultureInfo.InvariantCulture))
                           .Replace("{index}", index.ToString(CultureInfo.InvariantCulture));
        }

        // ── Reading a document against its fields (the README's "How a file reads") ─────────────────────────────────────

        private sealed class Spec
        {
            public readonly List<string> Types = new List<string>();
            public bool Optional;

            public static Spec Of(string text)
            {
                var spec = new Spec { Optional = text.EndsWith("?", StringComparison.Ordinal) };
                spec.Types.AddRange((spec.Optional ? text.Substring(0, text.Length - 1) : text).Split('|'));
                return spec;
            }
        }

        /// A JSON value's type as the contract names it: an integral number is an `integer`.
        public static string JsonType(object value)
        {
            switch (value)
            {
                case null:
                    return "null";
                case bool _:
                    return "boolean";
                case string _:
                    return "string";
                case double d:
                    return !double.IsInfinity(d) && Math.Floor(d) == d ? "integer" : "number";
                case List<object> _:
                    return "array";
                case Dictionary<string, object> _:
                    return "object";
                default:
                    return value.GetType().Name;
            }
        }

        /// The path a field sits under: `a.b` is under `a`, `a[]` under `a`, `a[].b` under `a[]`, and `b` under the document ("").
        private static string ParentOf(string path)
        {
            if (path.EndsWith("[]", StringComparison.Ordinal)) return path.Substring(0, path.Length - 2);
            int dot = path.LastIndexOf('.');
            return dot < 0 ? "" : path.Substring(0, dot);
        }

        /// What in <paramref name="value"/> does not fit <paramref name="fields"/>: a missing required field, a field of
        /// another type, and, when <paramref name="closed"/> (a request), a field the contract does not list. An object or
        /// array with nothing listed under it is not looked into.
        public static List<string> ShapeProblems(object value, IDictionary<string, string> fields, bool closed)
        {
            var specs = new Dictionary<string, Spec>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> field in fields) specs[field.Key] = Spec.Of(field.Value);
            var members = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string path in specs.Keys)
            {
                if (path.EndsWith("[]", StringComparison.Ordinal)) continue;
                string parent = ParentOf(path);
                if (!members.TryGetValue(parent, out List<string> list)) members[parent] = list = new List<string>();
                list.Add(path);
            }
            var problems = new List<string>();
            Walk(value, "", specs, members, closed, problems);
            return problems;
        }

        private static void Walk(object node, string path, Dictionary<string, Spec> specs, Dictionary<string, List<string>> members,
                                 bool closed, List<string> problems)
        {
            string type = JsonType(node);
            if (path.Length > 0)
            {
                if (!specs.TryGetValue(path, out Spec spec))
                {
                    if (closed) problems.Add(path + " is not in the contract");
                    return;
                }
                if (!spec.Types.Contains(type) && !(type == "integer" && spec.Types.Contains("number")))
                {
                    problems.Add(path + " is " + type + ", and the contract says " + string.Join("|", spec.Types));
                    return;
                }
            }
            if (node is Dictionary<string, object> obj)
            {
                members.TryGetValue(path, out List<string> listed);
                if ((listed == null || listed.Count == 0) && path.Length > 0) return;
                if (listed != null)
                {
                    foreach (string child in listed)
                    {
                        string key = path.Length == 0 ? child : child.Substring(path.Length + 1);
                        if (!obj.ContainsKey(key) && !specs[child].Optional) problems.Add(child + " is missing");
                    }
                }
                foreach (KeyValuePair<string, object> member in obj)
                {
                    Walk(member.Value, path.Length == 0 ? member.Key : path + "." + member.Key, specs, members, closed, problems);
                }
            }
            else if (node is List<object> list)
            {
                if (!specs.ContainsKey(path + "[]")) return;
                foreach (object item in list) Walk(item, path + "[]", specs, members, closed, problems);
            }
        }

        /// Every value at <paramref name="path"/> in <paramref name="value"/> (`[]` steps into each element).
        public static List<object> ValuesAt(object value, string path)
        {
            var steps = new List<string>();
            foreach (string token in path.Split('.'))
            {
                string name = token;
                int arrays = 0;
                while (name.EndsWith("[]", StringComparison.Ordinal))
                {
                    name = name.Substring(0, name.Length - 2);
                    arrays++;
                }
                if (name.Length > 0) steps.Add(name);
                for (int i = 0; i < arrays; i++) steps.Add("[]");
            }
            var found = new List<object> { value };
            foreach (string step in steps)
            {
                var next = new List<object>();
                foreach (object node in found)
                {
                    if (step == "[]")
                    {
                        if (node is List<object> list) next.AddRange(list);
                    }
                    else if (node is Dictionary<string, object> obj && obj.TryGetValue(step, out object member))
                    {
                        next.Add(member);
                    }
                }
                found = next;
            }
            return found;
        }

        /// The values in <paramref name="value"/> that are not among the ones <paramref name="values"/> allows.
        public static List<string> ValueProblems(object value, IDictionary<string, List<object>> values)
        {
            var problems = new List<string>();
            if (values == null) return problems;
            foreach (KeyValuePair<string, List<object>> field in values)
            {
                foreach (object found in ValuesAt(value, field.Key))
                {
                    if (!field.Value.Exists(allowed => Differences(allowed, found, 0).Count == 0))
                    {
                        problems.Add(field.Key + " is " + Show(found) + ", not one of " + Show(field.Value));
                    }
                }
            }
            return problems;
        }

        /// Fails with every problem when <paramref name="value"/> does not fit the fields (and values) of a fixture.
        public static void AssertFits(object value, IDictionary<string, string> fields, bool closed, string what,
                                      IDictionary<string, List<object>> values = null)
        {
            var problems = ShapeProblems(value, fields, closed);
            problems.AddRange(ValueProblems(value, values));
            Assert.IsEmpty(problems, what + ":\n  " + string.Join("\n  ", problems) + "\n" + Show(value));
        }

        /// Where two JSON values differ: a member one has and the other lacks, another type, another value. Numbers may
        /// differ by <paramref name="tolerance"/> of their size (a float the app keeps is written with its own digits).
        public static List<string> Differences(object expected, object actual, double tolerance)
        {
            var differences = new List<string>();
            Compare(expected, actual, tolerance, "", differences);
            return differences;
        }

        private static void Compare(object expected, object actual, double tolerance, string path, List<string> into)
        {
            string at = path.Length == 0 ? "the document" : path;
            if (expected is Dictionary<string, object> a && actual is Dictionary<string, object> b)
            {
                foreach (KeyValuePair<string, object> member in a)
                {
                    string child = path.Length == 0 ? member.Key : path + "." + member.Key;
                    if (!b.TryGetValue(member.Key, out object other)) into.Add(child + " is missing");
                    else Compare(member.Value, other, tolerance, child, into);
                }
                foreach (string key in b.Keys)
                {
                    if (!a.ContainsKey(key)) into.Add((path.Length == 0 ? key : path + "." + key) + " is there, and the contract's example has none");
                }
                return;
            }
            if (expected is List<object> x && actual is List<object> y)
            {
                if (x.Count != y.Count)
                {
                    into.Add(at + " has " + y.Count + " items, not " + x.Count);
                    return;
                }
                for (int i = 0; i < x.Count; i++) Compare(x[i], y[i], tolerance, path + "[" + i + "]", into);
                return;
            }
            if (expected is double p && actual is double q)
            {
                if (Math.Abs(p - q) > tolerance * Math.Max(1, Math.Max(Math.Abs(p), Math.Abs(q)))) into.Add(at + " is " + Show(q) + ", not " + Show(p));
                return;
            }
            if (!Equals(expected, actual)) into.Add(at + " is " + Show(actual) + ", not " + Show(expected));
        }

        /// A JSON value as text, for messages.
        public static string Show(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object value)
        {
            switch (value)
            {
                case null:
                    sb.Append("null");
                    break;
                case bool flag:
                    sb.Append(flag ? "true" : "false");
                    break;
                case string text:
                    JsonText.AppendString(sb, text);
                    break;
                case double number:
                    sb.Append(JsonText.Number(number));
                    break;
                case List<object> list:
                    sb.Append('[');
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        Write(sb, list[i]);
                    }
                    sb.Append(']');
                    break;
                case Dictionary<string, object> obj:
                    sb.Append('{');
                    bool first = true;
                    foreach (KeyValuePair<string, object> member in obj)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        JsonText.AppendString(sb, member.Key);
                        sb.Append(':');
                        Write(sb, member.Value);
                    }
                    sb.Append('}');
                    break;
                default:
                    sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
            }
        }

        private static string Find()
        {
            string fromEnv = Environment.GetEnvironmentVariable("COMPANION_SCAN_CONTRACT");
            if (!string.IsNullOrEmpty(fromEnv) && System.IO.Directory.Exists(fromEnv)) return fromEnv;

            string inProject = Path.Combine(Environment.CurrentDirectory, "Packages", "com.companionintelligence.capture", "Tests", "Fixtures~", Folder);
            if (System.IO.Directory.Exists(inProject)) return inProject;

            foreach (string start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), Environment.CurrentDirectory })
            {
                if (string.IsNullOrEmpty(start)) continue;
                for (DirectoryInfo d = new DirectoryInfo(start); d != null; d = d.Parent)
                {
                    string inPackage = Path.Combine(d.FullName, "Tests", "Fixtures~", Folder);
                    if (System.IO.Directory.Exists(inPackage)) return inPackage;
                    string beside = Path.Combine(d.FullName, "com.companionintelligence.capture", "Tests", "Fixtures~", Folder);
                    if (System.IO.Directory.Exists(beside)) return beside;
                    string below = Path.Combine(d.FullName, "Packages", "com.companionintelligence.capture", "Tests", "Fixtures~", Folder);
                    if (System.IO.Directory.Exists(below)) return below;
                }
            }
            throw new DirectoryNotFoundException("Tests/Fixtures~/" + Folder + " not found; set COMPANION_SCAN_CONTRACT");
        }
    }
}
