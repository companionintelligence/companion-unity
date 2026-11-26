using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace Companion.AI.Harness
{
    /// <summary>
    /// A small NUnit runner for the engine-free tests: every public [Test] and [TestCase] method of the [TestFixture]
    /// classes compiled into this program, with [OneTimeSetUp], [SetUp], [TearDown] and [OneTimeTearDown]. Tests run in a
    /// fixed order (class, then method, then case). The exit code is 0 when no test fails.
    ///   dotnet run --project Packages/com.companionintelligence.ai/Tests~/DotNet             every test
    ///   dotnet run --project Packages/com.companionintelligence.ai/Tests~/DotNet -- Guardian  names containing "Guardian"
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            if (args.Length >= 3 && args[0] == "--live") return Live.Run(args[1], args[2], args.Length > 3 ? args[3] : null);
            string filter = args.Length > 0 ? args[0] : null;

            var fixtures = typeof(Program).Assembly.GetTypes()
                .Where(t => t.IsClass && !t.IsAbstract && t.IsPublic && t.GetMethods().Any(IsTest))
                .OrderBy(t => t.FullName, StringComparer.Ordinal)
                .ToList();

            int passed = 0, failed = 0, skipped = 0;
            var failures = new List<string>();
            var perFixture = new List<string>();
            bool verbose = Environment.GetEnvironmentVariable("HARNESS_VERBOSE") == "1";
            var clock = Stopwatch.StartNew();

            foreach (var fixture in fixtures)
            {
                var tests = new List<KeyValuePair<string, Action<object>>>();
                foreach (var method in fixture.GetMethods().Where(IsTest).OrderBy(m => m.MetadataToken))
                {
                    var cases = method.GetCustomAttributes<TestCaseAttribute>().ToList();
                    if (cases.Count == 0)
                    {
                        tests.Add(new KeyValuePair<string, Action<object>>(fixture.Name + "." + method.Name, o => Invoke(method, o, null)));
                        continue;
                    }
                    foreach (var testCase in cases)
                    {
                        var arguments = testCase.Arguments ?? new object[0];
                        string name = fixture.Name + "." + method.Name + "(" + string.Join(", ", arguments.Select(Show)) + ")";
                        tests.Add(new KeyValuePair<string, Action<object>>(name, o => Invoke(method, o, arguments)));
                    }
                }

                tests = tests.Where(t => filter == null || t.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (tests.Count == 0) continue;

                string ignored = fixture.GetCustomAttribute<IgnoreAttribute>() != null ? "fixture ignored" : null;
                if (ignored != null)
                {
                    skipped += tests.Count;
                    continue;
                }

                perFixture.Add(fixture.Name + " " + tests.Count);
                object shared = Activator.CreateInstance(fixture);
                string oneTimeFailure = RunAll(fixture, shared, typeof(OneTimeSetUpAttribute));
                foreach (var test in tests)
                {
                    if (oneTimeFailure != null)
                    {
                        failed++;
                        failures.Add(test.Key + "\n    OneTimeSetUp failed: " + oneTimeFailure);
                        continue;
                    }

                    string outcome = RunOne(fixture, shared, test.Value, out bool skip);
                    if (skip) skipped++;
                    else if (outcome == null) passed++;
                    else
                    {
                        failed++;
                        failures.Add(test.Key + "\n    " + outcome.Replace("\n", "\n    "));
                    }
                }
                RunAll(fixture, shared, typeof(OneTimeTearDownAttribute));
            }

            if (verbose) foreach (var line in perFixture) Console.WriteLine("  " + line);
            foreach (var failure in failures) Console.WriteLine("FAIL " + failure);
            Console.WriteLine(passed + " passed, " + failed + " failed, " + skipped + " skipped (" +
                              (passed + failed + skipped) + " tests, " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s)");
            return failed == 0 && passed > 0 ? 0 : 1;
        }

        private static bool IsTest(MethodInfo m) =>
            m.GetCustomAttribute<TestAttribute>() != null || m.GetCustomAttributes<TestCaseAttribute>().Any();

        // NUnit runs each test on a fixture instance shared by the fixture's tests; SetUp and TearDown wrap each one.
        private static string RunOne(Type fixture, object instance, Action<object> body, out bool skip)
        {
            skip = false;
            string failure = RunAll(fixture, instance, typeof(SetUpAttribute));
            if (failure == null)
            {
                try
                {
                    body(instance);
                }
                catch (Exception e)
                {
                    failure = Describe(e, out skip);
                }
            }
            string teardown = RunAll(fixture, instance, typeof(TearDownAttribute));
            if (failure == null && teardown != null) failure = "TearDown: " + teardown;
            return skip ? null : failure;
        }

        private static string RunAll(Type fixture, object instance, Type attribute)
        {
            // Base classes first, as NUnit does.
            var chain = new List<Type>();
            for (var t = fixture; t != null && t != typeof(object); t = t.BaseType) chain.Insert(0, t);
            foreach (var type in chain)
            {
                foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                             .Where(m => m.GetCustomAttribute(attribute) != null))
                {
                    try
                    {
                        method.Invoke(method.IsStatic ? null : instance, null);
                    }
                    catch (Exception e)
                    {
                        return Describe(e, out _);
                    }
                }
            }
            return null;
        }

        private static void Invoke(MethodInfo method, object instance, object[] arguments)
        {
            var parameters = method.GetParameters();
            object[] values = null;
            if (parameters.Length > 0)
            {
                arguments = arguments ?? new object[0];
                if (arguments.Length != parameters.Length)
                    throw new InvalidOperationException("TestCase has " + arguments.Length + " arguments; the method takes " + parameters.Length);
                values = new object[parameters.Length];
                for (int i = 0; i < parameters.Length; i++) values[i] = Convert(arguments[i], parameters[i].ParameterType);
            }
            method.Invoke(instance, values);
        }

        private static object Convert(object value, Type type)
        {
            if (value == null || type.IsInstanceOfType(value)) return value;
            var target = Nullable.GetUnderlyingType(type) ?? type;
            if (target.IsEnum) return Enum.ToObject(target, value);
            return System.Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
        }

        private static string Describe(Exception e, out bool skip)
        {
            skip = false;
            while (e is TargetInvocationException && e.InnerException != null) e = e.InnerException;
            if (e is SuccessException) return null;
            if (e is IgnoreException || e is InconclusiveException)
            {
                skip = true;
                return null;
            }
            if (e is AssertionException) return e.Message.Trim();
            return e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace;
        }

        private static string Show(object value)
        {
            if (value == null) return "null";
            if (value is string s) return "\"" + (s.Length > 40 ? s.Substring(0, 40) + "..." : s).Replace("\n", "\\n") + "\"";
            return System.Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }
}
