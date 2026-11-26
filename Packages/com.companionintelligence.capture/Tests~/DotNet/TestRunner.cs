// A small NUnit runner for the engine-free assemblies, so their tests run with `dotnet run` on a machine that has no
// Unity Editor open and no NUnit console. It uses the NUnit framework the Unity Editor ships (com.unity.ext.nunit, a
// custom NUnit 3.5), so the tests are the same ones the Editor's Test Runner runs.
//
// It runs the [Test], [TestCase] and [TestCaseSource] methods of the test classes compiled with it, with [SetUp],
// [TearDown], [OneTimeSetUp] and [OneTimeTearDown]. Arguments are converted the way NUnit converts them for the cases
// these tests use (numbers to the parameter's numeric type, ints to enums, null). It is not NUnit's engine: anything
// else (parameterised fixtures, [Values], [Range], async tests, parallel runs) is reported as an error, not skipped.
//
//   dotnet run -- [filter]     runs the tests whose full name contains `filter` (all of them without one)
//
// The exit code is 0 when every test passed.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace Companion.TestRunner
{
    internal static class Runner
    {
        private sealed class Outcome
        {
            public int Passed;
            public int Ignored;
            public readonly List<string> Failures = new List<string>();
        }

        private static int Main(string[] args)
        {
            string filter = args.Length > 0 ? args[0] : null;
            var outcome = new Outcome();
            Assembly assembly = typeof(Runner).Assembly;
            Type[] fixtures = assembly.GetTypes()
                .Where(type => type.IsClass && !type.IsAbstract && type.Namespace != typeof(Runner).Namespace)
                .Where(type => TestMethods(type).Any())
                .OrderBy(type => type.FullName, StringComparer.Ordinal)
                .ToArray();

            foreach (Type fixture in fixtures)
            {
                RunFixture(fixture, filter, outcome);
            }

            int total = outcome.Passed + outcome.Failures.Count + outcome.Ignored;
            Console.WriteLine(total + " tests: " + outcome.Passed + " passed, " + outcome.Failures.Count + " failed, " +
                              outcome.Ignored + " ignored (" + fixtures.Length + " fixtures, " + assembly.GetName().Name + ")");
            foreach (string failure in outcome.Failures)
            {
                Console.WriteLine("FAIL " + failure);
            }
            return outcome.Failures.Count == 0 && total > 0 ? 0 : 1;
        }

        private static IEnumerable<MethodInfo> TestMethods(Type type)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            return type.GetMethods(flags).Where(method =>
                method.IsDefined(typeof(TestAttribute), true) ||
                method.IsDefined(typeof(TestCaseAttribute), true) ||
                method.IsDefined(typeof(TestCaseSourceAttribute), true));
        }

        private static MethodInfo[] Marked<T>(Type type) where T : Attribute
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            return type.GetMethods(flags).Where(method => method.IsDefined(typeof(T), true)).ToArray();
        }

        private static void RunFixture(Type fixture, string filter, Outcome outcome)
        {
            var cases = new List<(string Name, MethodInfo Method, object[] Arguments, bool HasExpected, object Expected)>();
            foreach (MethodInfo method in TestMethods(fixture).OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                string baseName = fixture.FullName + "." + method.Name;
                try
                {
                    foreach (var testCase in CasesOf(fixture, method))
                    {
                        string name = testCase.Name != null ? fixture.FullName + "." + testCase.Name : baseName + testCase.Suffix;
                        cases.Add((name, method, testCase.Arguments, testCase.HasExpected, testCase.Expected));
                    }
                }
                catch (Exception e)
                {
                    outcome.Failures.Add(baseName + ": could not build its cases: " + Describe(e));
                }
            }

            cases = cases.Where(c => filter == null || c.Name.IndexOf(filter, StringComparison.Ordinal) >= 0).ToList();
            if (cases.Count == 0) return;

            object instance;
            try
            {
                instance = fixture.IsAbstract && fixture.IsSealed ? null : Activator.CreateInstance(fixture, true);
            }
            catch (Exception e)
            {
                foreach (var c in cases) outcome.Failures.Add(c.Name + ": the fixture could not be created: " + Describe(e));
                return;
            }

            if (!InvokeAll(Marked<OneTimeSetUpAttribute>(fixture), instance, out string setUpError))
            {
                foreach (var c in cases) outcome.Failures.Add(c.Name + ": OneTimeSetUp failed: " + setUpError);
                return;
            }

            foreach (var c in cases)
            {
                RunCase(fixture, instance, c.Name, c.Method, c.Arguments, c.HasExpected, c.Expected, outcome);
            }

            if (!InvokeAll(Marked<OneTimeTearDownAttribute>(fixture), instance, out string tearDownError))
            {
                outcome.Failures.Add(fixture.FullName + ": OneTimeTearDown failed: " + tearDownError);
            }
        }

        private static void RunCase(Type fixture, object instance, string name, MethodInfo method, object[] arguments,
                                    bool hasExpected, object expected, Outcome outcome)
        {
            if (!InvokeAll(Marked<SetUpAttribute>(fixture), instance, out string setUpError))
            {
                outcome.Failures.Add(name + ": SetUp failed: " + setUpError);
                return;
            }

            try
            {
                object[] converted = Convert(method, arguments);
                object result = method.Invoke(method.IsStatic ? null : instance, converted);
                if (hasExpected && !SameResult(expected, result))
                {
                    outcome.Failures.Add(name + ": expected " + Show(expected) + " but was " + Show(result));
                }
                else
                {
                    outcome.Passed++;
                }
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                if (inner is SuccessException) outcome.Passed++;
                else if (inner is IgnoreException || inner is InconclusiveException) outcome.Ignored++;
                else outcome.Failures.Add(name + ": " + Describe(inner));
            }
            finally
            {
                if (!InvokeAll(Marked<TearDownAttribute>(fixture), instance, out string tearDownError))
                {
                    outcome.Failures.Add(name + ": TearDown failed: " + tearDownError);
                }
            }
        }

        private struct Case
        {
            public string Name;
            public string Suffix;
            public object[] Arguments;
            public bool HasExpected;
            public object Expected;
        }

        private static IEnumerable<Case> CasesOf(Type fixture, MethodInfo method)
        {
            bool any = false;
            foreach (TestCaseAttribute attribute in method.GetCustomAttributes<TestCaseAttribute>(true))
            {
                any = true;
                object[] arguments = attribute.Arguments ?? new object[0];
                yield return new Case
                {
                    Name = string.IsNullOrEmpty(attribute.TestName) ? null : attribute.TestName,
                    Suffix = "(" + string.Join(",", arguments.Select(Show)) + ")",
                    Arguments = arguments,
                    HasExpected = attribute.HasExpectedResult,
                    Expected = attribute.ExpectedResult,
                };
            }

            foreach (TestCaseSourceAttribute attribute in method.GetCustomAttributes<TestCaseSourceAttribute>(true))
            {
                any = true;
                Type sourceType = attribute.SourceType ?? fixture;
                int index = 0;
                foreach (object item in SourceItems(sourceType, attribute.SourceName))
                {
                    if (item is TestCaseData data)
                    {
                        object[] arguments = data.Arguments ?? new object[0];
                        yield return new Case
                        {
                            Name = string.IsNullOrEmpty(data.TestName) ? null : data.TestName,
                            Suffix = "#" + index + "(" + string.Join(",", arguments.Select(Show)) + ")",
                            Arguments = arguments,
                            HasExpected = data.HasExpectedResult,
                            Expected = data.ExpectedResult,
                        };
                    }
                    else
                    {
                        object[] arguments = item is object[] array && method.GetParameters().Length != 1 ? array : new[] { item };
                        yield return new Case { Suffix = "#" + index, Arguments = arguments };
                    }
                    index++;
                }
            }

            if (!any && method.IsDefined(typeof(TestAttribute), true))
            {
                yield return new Case { Suffix = "", Arguments = new object[0] };
            }
        }

        private static IEnumerable SourceItems(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
                                       BindingFlags.FlattenHierarchy;
            object owner = null;
            FieldInfo field = type.GetField(name, flags);
            if (field != null)
            {
                if (!field.IsStatic) owner = Activator.CreateInstance(type, true);
                return (IEnumerable)field.GetValue(owner);
            }
            PropertyInfo property = type.GetProperty(name, flags);
            if (property != null)
            {
                if (!property.GetGetMethod(true).IsStatic) owner = Activator.CreateInstance(type, true);
                return (IEnumerable)property.GetValue(owner);
            }
            MethodInfo method = type.GetMethod(name, flags, null, Type.EmptyTypes, null);
            if (method != null)
            {
                if (!method.IsStatic) owner = Activator.CreateInstance(type, true);
                return (IEnumerable)method.Invoke(owner, null);
            }
            throw new MissingMemberException(type.FullName, name);
        }

        private static object[] Convert(MethodInfo method, object[] arguments)
        {
            ParameterInfo[] parameters = method.GetParameters();
            if (parameters.Length == 0) return null;

            object[] values = arguments;
            ParameterInfo last = parameters[parameters.Length - 1];
            bool isParams = last.IsDefined(typeof(ParamArrayAttribute), false);
            if (isParams && !(arguments.Length == parameters.Length && (arguments[arguments.Length - 1] == null ||
                                                                         last.ParameterType.IsInstanceOfType(arguments[arguments.Length - 1]))))
            {
                Type element = last.ParameterType.GetElementType();
                int fixedCount = parameters.Length - 1;
                Array rest = Array.CreateInstance(element, Math.Max(0, arguments.Length - fixedCount));
                for (int i = fixedCount; i < arguments.Length; i++) rest.SetValue(ConvertOne(arguments[i], element), i - fixedCount);
                values = arguments.Take(fixedCount).Concat(new object[] { rest }).ToArray();
            }

            if (values.Length != parameters.Length)
            {
                throw new ArgumentException("the case has " + values.Length + " arguments, the method takes " + parameters.Length);
            }

            var converted = new object[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                converted[i] = ConvertOne(values[i], parameters[i].ParameterType);
            }
            return converted;
        }

        private static object ConvertOne(object value, Type target)
        {
            if (value == null) return null;
            if (target.IsInstanceOfType(value)) return value;
            Type underlying = Nullable.GetUnderlyingType(target) ?? target;
            if (underlying.IsEnum) return Enum.ToObject(underlying, value);
            if (underlying == typeof(decimal) && value is string text) return decimal.Parse(text, CultureInfo.InvariantCulture);
            if (underlying == typeof(DateTime) && value is string date) return DateTime.Parse(date, CultureInfo.InvariantCulture);
            if (value is IConvertible) return System.Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
            return value;
        }

        private static bool SameResult(object expected, object actual)
        {
            if (expected == null || actual == null) return expected == actual;
            if (IsNumber(expected) && IsNumber(actual))
            {
                return System.Convert.ToDouble(expected, CultureInfo.InvariantCulture)
                    .Equals(System.Convert.ToDouble(actual, CultureInfo.InvariantCulture));
            }
            return expected.Equals(actual);
        }

        private static bool IsNumber(object value)
        {
            return value is sbyte || value is byte || value is short || value is ushort || value is int || value is uint ||
                   value is long || value is ulong || value is float || value is double || value is decimal;
        }

        private static bool InvokeAll(IEnumerable<MethodInfo> methods, object instance, out string error)
        {
            foreach (MethodInfo method in methods)
            {
                try
                {
                    method.Invoke(method.IsStatic ? null : instance, null);
                }
                catch (Exception e)
                {
                    error = Describe(e is TargetInvocationException && e.InnerException != null ? e.InnerException : e);
                    return false;
                }
            }
            error = null;
            return true;
        }

        private static string Describe(Exception e)
        {
            string message = (e.Message ?? "").Trim().Replace("\r", "").Replace("\n", " | ");
            if (e is AssertionException) return message;
            string at = (e.StackTrace ?? "").Split('\n').FirstOrDefault(line => line.Contains(" in ")) ?? "";
            return e.GetType().Name + ": " + message + (at.Length > 0 ? " [" + at.Trim() + "]" : "");
        }

        private static string Show(object value)
        {
            if (value == null) return "null";
            if (value is string s) return "\"" + s + "\"";
            if (value is double d) return d.ToString("R", CultureInfo.InvariantCulture);
            if (value is float f) return f.ToString("R", CultureInfo.InvariantCulture);
            return System.Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }
}
