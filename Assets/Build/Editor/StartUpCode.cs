using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// Compares the start-up methods that a finished IL2CPP package lists with its compiled code. Unity lists every
    /// <c>[RuntimeInitializeOnLoadMethod]</c>, but code stripping may have dropped the method's whole assembly, and the app
    /// then starts without it and says nothing: Scan's Quest release had no Space Setup button that way (2026-12-30).
    /// <c>tools/test_start_up_assemblies.py</c> looks for the same mistake in the sources.
    /// </summary>
    internal static class StartUpCode
    {
        /// <summary>The list: in an APK's <c>assets/bin/Data</c>, in an Xcode project's <c>Data</c>.</summary>
        internal const string ListFile = "RuntimeInitializeOnLoads.json";

        /// <summary>The names of the code IL2CPP compiled, each between two zero bytes: in <c>Managed/Metadata</c> beside the list.</summary>
        internal const string NamesFile = "global-metadata.dat";

        [Serializable]
        sealed class List
        {
            public Method[] root = new Method[0];
        }

        [Serializable]
        internal sealed class Method
        {
            public string assemblyName;
            public string nameSpace;
            public string className;
            public string methodName;

            /// <summary>Whether the compiled code names both the method's assembly and its class.</summary>
            internal bool IsIn(byte[] names) => Has(names, assemblyName + ".dll") && Has(names, className.Split('/').Last());

            static bool Has(byte[] names, string name) =>
                ApkContents.IndexOf(names, names.Length, Encoding.UTF8.GetBytes("\0" + name + "\0")) >= 0;

            public override string ToString() => (string.IsNullOrEmpty(nameSpace) ? "" : nameSpace + ".") + className + "." + methodName;
        }

        /// <summary>
        /// The listed methods of our own assemblies; empty when the package has no list. Unity's and other packages list
        /// methods of code that a product does not use, which stripping is right to remove. Throws, naming the list, when it is
        /// not written as Unity 6000.6 writes it: an entry without its assembly or class could not be compared.
        /// </summary>
        internal static Method[] OwnMethods(string package)
        {
            byte[] list = Read(package, ListFile);
            if (list == null) return new Method[0];
            Method[] methods;
            try
            {
                methods = JsonUtility.FromJson<List>(Encoding.UTF8.GetString(list))?.root;
            }
            catch (ArgumentException problem)
            {
                throw new InvalidDataException(ListFile + " cannot be read: " + problem.Message, problem);
            }
            if (methods == null || methods.Any(m => m == null || string.IsNullOrEmpty(m.assemblyName) || string.IsNullOrEmpty(m.className)))
                throw new InvalidDataException(ListFile + " is not written as expected: it is empty, or an entry names no assembly or class.");
            return methods.Where(m => m.assemblyName.StartsWith("Companion.", StringComparison.Ordinal)).ToArray();
        }

        /// <summary>The names of the compiled code; null when the package has none.</summary>
        internal static byte[] Names(string package) => Read(package, NamesFile);

        /// <summary>The file with this name in an APK or app bundle (a zip) or in an Xcode project's <c>Data</c>; null without one.</summary>
        static byte[] Read(string package, string name)
        {
            if (Directory.Exists(package))
            {
                string data = Path.Combine(package, "Data");
                string file = Directory.Exists(data) ? Directory.EnumerateFiles(data, name, SearchOption.AllDirectories).FirstOrDefault() : null;
                return file == null ? null : File.ReadAllBytes(file);
            }
            using (var stream = File.OpenRead(package))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var entry = zip.Entries.FirstOrDefault(e => e.Name == name);
                if (entry == null) return null;
                using (var content = entry.Open())
                using (var bytes = new MemoryStream())
                {
                    content.CopyTo(bytes);
                    return bytes.ToArray();
                }
            }
        }
    }
}
