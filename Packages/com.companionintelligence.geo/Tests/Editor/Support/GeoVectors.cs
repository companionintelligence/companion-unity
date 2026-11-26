using System;
using System.IO;
using System.Reflection;
using Companion.Geo.Json;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    /// <summary>
    /// The shared geo vectors (Tests/Fixtures~/geo-vectors, copied from companion-compass; see SOURCE.md there). The
    /// folder name ends in "~", so Unity does not import it and the tests read it from disk: from the project root in
    /// Unity, from the package folder in the .NET runner (Tests~/DotNet), or from COMPANION_GEO_VECTORS.
    /// </summary>
    internal static class GeoVectors
    {
        public const string Schema = "companion-compass/geo-vectors/1";

        private static string _directory;

        public static string Directory => _directory ?? (_directory = Find());

        public static JsonNode Load(string name)
        {
            string path = Path.Combine(Directory, name);
            JsonNode root = JsonText.Parse(File.ReadAllText(path));
            Assert.AreEqual(Schema, root["schema"].AsString(), name + ": check the schema before anything else");
            return root;
        }

        /// <summary>A tolerance from the file, never from the test.</summary>
        public static double Tolerance(JsonNode file, string key)
        {
            double t = file["tolerance"][key].AsDouble();
            Assert.IsFalse(double.IsNaN(t), "tolerance." + key + " missing");
            return t;
        }

        private static string Find()
        {
            string fromEnv = Environment.GetEnvironmentVariable("COMPANION_GEO_VECTORS");
            if (!string.IsNullOrEmpty(fromEnv) && System.IO.Directory.Exists(fromEnv)) return fromEnv;

            string inProject = Path.Combine(Environment.CurrentDirectory, "Packages", "com.companionintelligence.geo", "Tests", "Fixtures~", "geo-vectors");
            if (System.IO.Directory.Exists(inProject)) return inProject;

            foreach (string start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), Environment.CurrentDirectory })
            {
                if (string.IsNullOrEmpty(start)) continue;
                for (DirectoryInfo d = new DirectoryInfo(start); d != null; d = d.Parent)
                {
                    string inPackage = Path.Combine(d.FullName, "Tests", "Fixtures~", "geo-vectors");
                    if (System.IO.Directory.Exists(inPackage)) return inPackage;
                    string below = Path.Combine(d.FullName, "Packages", "com.companionintelligence.geo", "Tests", "Fixtures~", "geo-vectors");
                    if (System.IO.Directory.Exists(below)) return below;
                }
            }
            throw new DirectoryNotFoundException("Tests/Fixtures~/geo-vectors not found; set COMPANION_GEO_VECTORS");
        }
    }
}
