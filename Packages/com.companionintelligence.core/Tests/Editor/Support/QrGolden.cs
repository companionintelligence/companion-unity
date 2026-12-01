using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Companion.Core.Qr;

namespace Companion.Core.Tests
{
    /// <summary>
    /// The golden QR matrices (Tests/Fixtures~/qr-golden/golden.txt), dumped from Project Nayuki's qrcodegen.ts as
    /// Companion-Scan vendors it (SOURCE.md there says how). The folder name ends in "~", so Unity does not import it and
    /// the tests read it from disk: from the project root in Unity, from the package folder in a .NET runner, or from
    /// COMPANION_QR_GOLDEN.
    /// </summary>
    internal static class QrGolden
    {
        public const string FileName = "golden.txt";

        /// <summary>One vector: what was encoded and how, and the symbol the TypeScript made.</summary>
        public sealed class Vector
        {
            public string Name;
            public string Text;
            public QrEcc Ecc;
            public bool Boost;
            public int Mask;
            public int Version;
            public QrEcc ResultEcc;
            public int ResultMask;
            public int Size;
            public readonly List<string> Rows = new List<string>();

            /// <summary>The module at (x, y) from the top left: '#' is dark.</summary>
            public bool Dark(int x, int y) => Rows[y][x] == '#';

            public override string ToString() => Name;
        }

        private static string _directory;
        private static List<Vector> _vectors;

        public static string Directory => _directory ?? (_directory = Find());

        public static string Path => System.IO.Path.Combine(Directory, FileName);

        public static IReadOnlyList<Vector> All => _vectors ?? (_vectors = Parse(File.ReadAllLines(Path)));

        public static Vector Named(string name)
        {
            foreach (Vector v in All)
            {
                if (v.Name == name) return v;
            }
            throw new KeyNotFoundException("no golden vector named " + name);
        }

        /// <summary>The vectors' names, for [TestCaseSource].</summary>
        public static IEnumerable<string> Names()
        {
            foreach (Vector v in All) yield return v.Name;
        }

        internal static List<Vector> Parse(IEnumerable<string> lines)
        {
            var vectors = new List<Vector>();
            Vector current = null;
            foreach (string raw in lines)
            {
                string line = raw.TrimEnd('\r');
                if (current == null)
                {
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    if (!line.StartsWith("vector ", StringComparison.Ordinal)) throw new FormatException("expected 'vector <name>', got: " + line);
                    current = new Vector { Name = line.Substring(7) };
                    continue;
                }
                if (line == "end")
                {
                    if (current.Rows.Count != current.Size) throw new FormatException(current.Name + ": " + current.Rows.Count + " rows for size " + current.Size);
                    vectors.Add(current);
                    current = null;
                    continue;
                }
                if (line.Length > 0 && (line[0] == '#' || line[0] == '.') && current.Size > 0)
                {
                    if (line.Length != current.Size) throw new FormatException(current.Name + ": a row of " + line.Length + " for size " + current.Size);
                    current.Rows.Add(line);
                    continue;
                }
                int space = line.IndexOf(' ');
                string key = space < 0 ? line : line.Substring(0, space);
                string value = space < 0 ? "" : line.Substring(space + 1);
                switch (key)
                {
                    case "text": current.Text = value; break;
                    case "ecc": current.Ecc = EccOf(value); break;
                    case "boost": current.Boost = value == "true"; break;
                    case "mask": current.Mask = int.Parse(value, CultureInfo.InvariantCulture); break;
                    case "version": current.Version = int.Parse(value, CultureInfo.InvariantCulture); break;
                    case "result-ecc": current.ResultEcc = EccOf(value); break;
                    case "result-mask": current.ResultMask = int.Parse(value, CultureInfo.InvariantCulture); break;
                    case "size": current.Size = int.Parse(value, CultureInfo.InvariantCulture); break;
                    default: throw new FormatException(current.Name + ": unknown line " + line);
                }
            }
            if (current != null) throw new FormatException(current.Name + " has no 'end'");
            return vectors;
        }

        private static QrEcc EccOf(string letter)
        {
            switch (letter)
            {
                case "L": return QrEcc.Low;
                case "M": return QrEcc.Medium;
                case "Q": return QrEcc.Quartile;
                case "H": return QrEcc.High;
                default: throw new FormatException("unknown level " + letter);
            }
        }

        private static string Find()
        {
            string fromEnv = Environment.GetEnvironmentVariable("COMPANION_QR_GOLDEN");
            if (!string.IsNullOrEmpty(fromEnv) && System.IO.Directory.Exists(fromEnv)) return fromEnv;

            string inProject = System.IO.Path.Combine(Environment.CurrentDirectory, "Packages", "com.companionintelligence.core", "Tests", "Fixtures~", "qr-golden");
            if (System.IO.Directory.Exists(inProject)) return inProject;

            foreach (string start in new[] { AppContext.BaseDirectory, System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), Environment.CurrentDirectory })
            {
                if (string.IsNullOrEmpty(start)) continue;
                for (DirectoryInfo d = new DirectoryInfo(start); d != null; d = d.Parent)
                {
                    string inPackage = System.IO.Path.Combine(d.FullName, "Tests", "Fixtures~", "qr-golden");
                    if (System.IO.Directory.Exists(inPackage)) return inPackage;
                    string below = System.IO.Path.Combine(d.FullName, "Packages", "com.companionintelligence.core", "Tests", "Fixtures~", "qr-golden");
                    if (System.IO.Directory.Exists(below)) return below;
                }
            }
            throw new DirectoryNotFoundException("Tests/Fixtures~/qr-golden not found; set COMPANION_QR_GOLDEN");
        }
    }
}
