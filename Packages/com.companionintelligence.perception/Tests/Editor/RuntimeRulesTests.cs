// The rules the engine-free Runtime/Core assembly (Companion.Perception) is held to, checked rather than promised: it references no Unity assembly, keeps no
// static mutable state, and reads no clock and no random numbers (so the same input gives the same output). The last test is about all of Scan's sources.

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class RuntimeRulesTests
    {
        private static readonly Assembly Runtime = typeof(Vec3).Assembly;

        private static string[] RuntimeSources()
        {
            return Directory.GetFiles(Path.Combine(TestPaths.PackageRoot, "Runtime", "Core"), "*.cs", SearchOption.AllDirectories);
        }

        // The lines of code of a source file: comments (and so the XML documentation) are left out.
        private static string[] CodeLines(string path)
        {
            return File.ReadAllLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)).ToArray();
        }

        [Test]
        public void TheRuntimeAssembly_ReferencesNoUnityAssembly()
        {
            var references = Runtime.GetReferencedAssemblies().Select(name => name.Name).ToArray();

            Assert.AreEqual("Companion.Perception", Runtime.GetName().Name);
            CollectionAssert.IsEmpty(references.Where(name => name.StartsWith("UnityEngine", StringComparison.Ordinal) ||
                                                              name.StartsWith("UnityEditor", StringComparison.Ordinal) ||
                                                              name.StartsWith("Unity.", StringComparison.Ordinal)),
                "references: " + string.Join(", ", references));
        }

        [Test]
        public void NoSourceFileOfTheRuntime_UsesUnity()
        {
            var sources = RuntimeSources();
            Assert.Greater(sources.Length, 20, "the sources of the Runtime folder were found");

            foreach (var path in sources)
            {
                var offending = CodeLines(path).Where(line => line.Contains("using UnityEngine") || line.Contains("using UnityEditor")).ToArray();
                Assert.IsEmpty(offending, Path.GetFileName(path));
            }
        }

        [Test]
        public void EveryStaticFieldOfTheRuntime_IsReadOnlyOrConstant()
        {
            var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var mutable = new System.Collections.Generic.List<string>();
            foreach (var type in Runtime.GetTypes())
            {
                if (type.GetCustomAttribute<CompilerGeneratedAttribute>() != null)
                {
                    continue; // the closure and enumerator classes the compiler makes (they cache delegates)
                }

                foreach (var field in type.GetFields(flags))
                {
                    if (!field.IsLiteral && !field.IsInitOnly && field.GetCustomAttribute<CompilerGeneratedAttribute>() == null)
                    {
                        mutable.Add(type.FullName + "." + field.Name);
                    }
                }
            }

            CollectionAssert.IsEmpty(mutable, "static fields that can change: " + string.Join(", ", mutable));
        }

        [Test]
        public void NoStaticPropertyOfTheRuntime_HasASetter()
        {
            var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var settable = Runtime.GetTypes()
                .Where(type => type.GetCustomAttribute<CompilerGeneratedAttribute>() == null)
                .SelectMany(type => type.GetProperties(flags).Where(property => property.GetSetMethod(true) != null).Select(property => type.FullName + "." + property.Name))
                .ToArray();

            CollectionAssert.IsEmpty(settable, "static properties with a setter: " + string.Join(", ", settable));
        }

        [Test]
        public void NoSourceFileOfTheRuntime_ReadsAClockOrARandomNumber()
        {
            string[] forbidden =
            {
                "DateTime.Now", "DateTime.UtcNow", "DateTimeOffset.Now", "DateTimeOffset.UtcNow", "DateTime.Today",
                "Stopwatch", "Environment.TickCount", "new Random(", "Random.Shared", "Guid.NewGuid", "RandomNumberGenerator"
            };

            foreach (var path in RuntimeSources())
            {
                foreach (var line in CodeLines(path))
                {
                    foreach (var word in forbidden)
                    {
                        Assert.IsFalse(line.Contains(word), Path.GetFileName(path) + " uses " + word + ": " + line.Trim());
                    }
                }
            }
        }

        [Test]
        public void EveryPublicTypeOfTheRuntime_IsInACompanionPerceptionNamespace()
        {
            var strays = Runtime.GetExportedTypes()
                .Where(type => type.Namespace != "Companion.Perception" && (type.Namespace == null || !type.Namespace.StartsWith("Companion.Perception.", StringComparison.Ordinal)))
                .Select(type => type.FullName)
                .ToArray();

            CollectionAssert.IsEmpty(strays);
        }

        [Test]
        public void OnlyScanFolders_KnowsWhereTheScansFilesAre()
        {
            // On an Android phone persistentDataPath is a folder that other apps can read on Android 9 and older.
            string packages = Path.GetDirectoryName(TestPaths.PackageRoot);
            string[] sources = new[]
            {
                Path.Combine(packages, "com.companionintelligence.capture", "Runtime"),
                Path.Combine(packages, "com.companionintelligence.perception", "Runtime"),
                Path.Combine(Path.GetDirectoryName(packages), "Assets", "Apps", "Scan", "Scripts"),
            }.SelectMany(folder => Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories)).ToArray();

            var found = sources.Where(path => CodeLines(path).Any(line => line.Contains("persistentDataPath"))).Select(Path.GetFileName);
            CollectionAssert.AreEqual(new[] { "ScanFolders.cs" }, found, "ask ScanFolders for the folder instead");
        }
    }
}
