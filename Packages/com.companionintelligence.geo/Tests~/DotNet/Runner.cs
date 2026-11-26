using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace Companion.Geo.DotNetTests
{
    /// <summary>
    /// A small NUnit runner: [Test], [TestCase], [SetUp] and [TearDown] on public classes, which is all the geo tests
    /// use. Unity's Test Runner runs the same files; this one exists so they run without an editor, in seconds.
    /// Arguments: an optional filter, a substring of "Class.Method".
    /// </summary>
    public static class Runner
    {
        public static int Main(string[] args)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            string filter = args.Length > 0 ? args[0] : null;
            int passed = 0, failed = 0, ignored = 0;
            var failures = new List<string>();
            var clock = Stopwatch.StartNew();
            Assembly tests = typeof(Companion.Geo.Tests.GeoVectorTests).Assembly;
            foreach (Type type in tests.GetTypes().Where(t => t.IsClass && t.IsPublic && !t.IsAbstract).OrderBy(t => t.FullName))
            {
                MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance);
                MethodInfo setUp = methods.FirstOrDefault(m => m.GetCustomAttribute<SetUpAttribute>() != null);
                MethodInfo tearDown = methods.FirstOrDefault(m => m.GetCustomAttribute<TearDownAttribute>() != null);
                foreach (MethodInfo method in methods.OrderBy(m => m.MetadataToken))
                {
                    var cases = new List<object[]>();
                    if (method.GetCustomAttribute<TestAttribute>() != null) cases.Add(new object[0]);
                    foreach (TestCaseAttribute tc in method.GetCustomAttributes<TestCaseAttribute>()) cases.Add(tc.Arguments);
                    if (cases.Count == 0) continue;
                    foreach (object[] raw in cases)
                    {
                        string name = type.Name + "." + method.Name + (raw.Length > 0 ? "(" + string.Join(", ", raw.Select(Show)) + ")" : "");
                        if (filter != null && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        object instance = Activator.CreateInstance(type);
                        try
                        {
                            setUp?.Invoke(instance, null);
                            method.Invoke(instance, Convert(raw, method.GetParameters()));
                            passed++;
                        }
                        catch (TargetInvocationException e) when (e.InnerException is IgnoreException || e.InnerException is InconclusiveException)
                        {
                            ignored++;
                        }
                        catch (TargetInvocationException e) when (e.InnerException is SuccessException)
                        {
                            passed++;
                        }
                        catch (TargetInvocationException e)
                        {
                            failed++;
                            failures.Add(name + "\n    " + (e.InnerException?.Message ?? e.Message).Trim().Replace("\n", "\n    ") +
                                         (e.InnerException is AssertionException ? "" : "\n" + e.InnerException?.StackTrace));
                        }
                        finally
                        {
                            try { tearDown?.Invoke(instance, null); } catch (Exception) { }
                        }
                    }
                }
            }
            foreach (string f in failures) Console.WriteLine("FAIL " + f);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0} passed, {1} failed, {2} ignored in {3:0.0} s",
                passed, failed, ignored, clock.Elapsed.TotalSeconds));
            return failed > 0 || passed == 0 ? 1 : 0;
        }

        private static object[] Convert(object[] raw, ParameterInfo[] parameters)
        {
            var args = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                object v = i < raw.Length ? raw[i] : parameters[i].DefaultValue;
                Type want = parameters[i].ParameterType;
                args[i] = v == null || want.IsInstanceOfType(v) ? v : System.Convert.ChangeType(v, want, CultureInfo.InvariantCulture);
            }
            return args;
        }

        private static string Show(object v) =>
            v == null ? "null" : v is string s ? "\"" + s.Replace("\n", "\\n") + "\"" : System.Convert.ToString(v, CultureInfo.InvariantCulture);
    }
}
