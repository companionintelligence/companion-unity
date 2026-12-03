using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using Debug = UnityEngine.Debug;

namespace Companion.Build
{
    /// <summary>
    /// What an iPhone build carries beyond Unity's defaults, what the builder changes in the Xcode project Unity writes, and
    /// what the build record checks in it. Until 2026-12-02 every iPhone build said iOS 16.0, version 0.1.0 build 0 and no
    /// "arkit", and its Xcode project had no ARKit plug-in (review 2026-12-02, U-16).
    /// </summary>
    public static class IosProject
    {
        /// <summary>
        /// The oldest iOS the apps run on. Xcode 27's iPhone SDK builds for nothing older than 15.0 and recommends 17.0 (its
        /// SDKSettings.plist), and its C++ library warns "The selected platform is no longer supported by libc++" on every
        /// file built for an iOS older than 15. Nothing the apps call needs 18: ARKit's scene depth needs 14, the camera's
        /// authorization, background time and the thermal state much less. Every iPhone that runs iOS 17 (XS, XR and
        /// later) has ARKit.
        /// </summary>
        public const string MinimumVersion = "17.0";

        /// <summary>
        /// The build number (CFBundleVersion) from the builder's environment; App Store Connect takes each number once per
        /// version. Without it the builder counts the project's commits (<see cref="TryBuildNumber"/>). The avatar's own iOS
        /// step (AvatarBuildHooks) reads the same variable. CLI's <c>-buildNumber</c> sets it for one run.
        /// </summary>
        public const string BuildNumberVariable = "COMPANION_BUILD_NUMBER";

        /// <summary>How long a git command may take before the builder stops it and goes on without its answer.</summary>
        public const int GitTimeoutMs = 10000;

        /// <summary>The entry in Info.plist's UIRequiredDeviceCapabilities that keeps an app off devices without ARKit.</summary>
        public const string ArkitCapability = "arkit";

        /// <summary>The ARKit package's native plug-in, which goes into the Xcode project only when its build steps run.</summary>
        public const string ArkitPlugin = "libUnityARKit.a";

        /// <summary>
        /// The define the ARKit package compiles its runtime and its build steps with. Unity's editor adds it to the iPhone
        /// scripting defines when the iOS ARKit loader is switched on in a window, but never in batch mode, where every build
        /// runs: so ProjectSettings keeps it (<see cref="ArkitStepsCompiled"/>).
        /// </summary>
        public const string ArkitLoaderDefine = "UNITY_XR_ARKIT_LOADER_ENABLED";

        /// <summary>
        /// Whether a product needs ARKit to work at all, so its Info.plist asks for it (the ARKit package writes "arkit"
        /// there when its requirement is Required). Scan does: on a phone without AR tracking a scan gets no camera frames.
        /// Compass and the avatar drop to 3DoF there (PhoneTrackingFallback) and still work, so ARKit is optional for them.
        /// </summary>
        public static bool RequiresArkit(CompanionProduct product) => product == CompanionProduct.Scan;

        /// <summary>
        /// Whether this editor compiled the ARKit package's build steps: only when it started with iOS as its target
        /// (<c>-buildTarget iOS</c>) and <see cref="ArkitLoaderDefine"/> among the iPhone scripting defines. Without them the
        /// steps never run, so the Xcode project gets no ARKit plug-in, the player is built with the package's stand-ins for
        /// ARKit's native calls, and Info.plist gets no "arkit": every iPhone build until 2026-12-02.
        /// </summary>
        public static bool ArkitStepsCompiled
        {
            get
            {
#if UNITY_IOS && UNITY_XR_ARKIT_LOADER_ENABLED
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// True for a version or build number Apple takes that is not zero: one to three whole numbers with periods between
        /// them, such as 0.1.0 or 7. A 0, the build number of every iPhone build until 2026-12-02, tells no build from another.
        /// </summary>
        public static bool IsVersion(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value.Trim();
            if (!Regex.IsMatch(trimmed, @"^[0-9]+(\.[0-9]+){0,2}$")) return false;
            return trimmed.Split('.').Any(part => part.TrimStart('0').Length > 0);
        }

        /// <summary>
        /// The build number: <paramref name="fromEnvironment"/> (<see cref="BuildNumberVariable"/>) when set; else the
        /// project's commit count (<paramref name="commitCount"/>), which grows with every commit, so a build of a later
        /// commit gets a higher number. Without either (no git, a shallow clone, or git refusing the checkout) a development
        /// build is number 1, with a <paramref name="warning"/>; a release build is refused, since its number would say
        /// nothing and App Store Connect takes each number once per version: until 2026-12-03 such a build was quietly 1.
        /// False, with the reason, for that, or when the variable holds something <see cref="IsVersion"/> refuses.
        /// </summary>
        public static bool TryBuildNumber(string fromEnvironment, Func<string> commitCount, bool development,
                                          out string number, out string error, out string warning)
        {
            error = null;
            warning = null;
            if (!string.IsNullOrWhiteSpace(fromEnvironment))
            {
                number = fromEnvironment.Trim();
                if (IsVersion(number)) return true;
                error = BuildNumberVariable + " (or -buildNumber) is \"" + number + "\": a build number is one to three whole " +
                        "numbers with periods between them, not 0, such as 7 or 1.2.0.";
                return false;
            }
            string count = commitCount != null ? commitCount() : null;
            if (IsVersion(count))
            {
                number = count.Trim();
                return true;
            }
            const string why = "no " + BuildNumberVariable + " and no commit count (no git, a shallow clone, or git refused the checkout)";
            if (development)
            {
                number = "1";
                warning = "This iPhone build is number 1: " + why + ". App Store Connect takes a number once per version; set " +
                          BuildNumberVariable + " or pass -buildNumber for a build it will get.";
                return true;
            }
            number = null;
            error = "A release iPhone build needs a build number App Store Connect has not had: " + why + ". Set " +
                    BuildNumberVariable + " or pass -buildNumber, or build from a full clone.";
            return false;
        }

        /// <summary>
        /// An iPhone build's version and build number, for PlayerConfigurator: <paramref name="version"/> is Player Settings'
        /// (the same for the three apps) and must be real (<see cref="IsVersion"/>); the number is
        /// <see cref="TryBuildNumber"/>'s. False, with the reason, when the build must stop.
        /// </summary>
        public static bool TryVersionAndNumber(string version, string fromEnvironment, Func<string> commitCount, bool development,
                                               out string number, out string error, out string warning)
        {
            if (!IsVersion(version))
            {
                number = null;
                warning = null;
                error = "Player Settings' version is \"" + version + "\": an iPhone build's version is one to three whole numbers " +
                        "with periods between them, not 0, such as 0.1.0.";
                return false;
            }
            return TryBuildNumber(fromEnvironment, commitCount, development, out number, out error, out warning);
        }

        /// <summary>
        /// Why this editor must not build for <paramref name="target"/>: an iPhone build needs the ARKit package's build steps
        /// compiled (<paramref name="stepsCompiled"/>, <see cref="ArkitStepsCompiled"/>). Null when it may build.
        /// </summary>
        public static string PreflightProblem(BuildTarget target, bool stepsCompiled)
        {
            if (target != BuildTarget.iOS || stepsCompiled) return null;
            return "This editor did not compile the ARKit package's build steps, so the iPhone build would have no ARKit: start " +
                   "it with -buildTarget iOS, and keep " + ArkitLoaderDefine + " in Player Settings' iOS scripting defines.";
        }

        /// <summary>
        /// How many commits lead to the project's checked-out one (<c>git rev-list --count HEAD</c>). Null, with the reason,
        /// without git, in a shallow clone (its count is the clone's depth, the same for every build), or when git refuses
        /// the checkout (one another user owns, as in a build container).
        /// </summary>
        public static string CommitCount(string projectRoot, out string problem)
        {
            string shallow = Run("git", "rev-parse --is-shallow-repository", projectRoot, GitTimeoutMs, out problem);
            if (shallow != null && shallow.Trim() == "true") problem = "the checkout is a shallow clone, so its commits are not all there";
            string count = problem == null ? Run("git", "rev-list --count HEAD", projectRoot, GitTimeoutMs, out problem) : null;
            return problem == null ? count.Trim() : null;
        }

        /// <summary>
        /// Runs <paramref name="file"/> and returns what it wrote, or null with the reason: it could not start, it exited
        /// with an error (the first line it wrote to stderr), or it took longer than <paramref name="timeoutMs"/>, when it is
        /// ended. Both outputs are read while it runs, so a command that hangs cannot hang the build.
        /// </summary>
        internal static string Run(string file, string arguments, string workingDirectory, int timeoutMs, out string problem)
        {
            problem = null;
            var info = new ProcessStartInfo(file, arguments)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            try
            {
                using (var process = Process.Start(info))
                {
                    if (process == null)
                    {
                        problem = file + " did not start";
                        return null;
                    }
                    var output = process.StandardOutput.ReadToEndAsync();
                    var errors = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(timeoutMs))
                    {
                        try { process.Kill(); }
                        catch (Exception) { } // it ended meanwhile
                        problem = file + " " + arguments + " did not finish in " +
                                  (timeoutMs / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " s";
                        return null;
                    }
                    if (process.ExitCode != 0)
                    {
                        string said = errors.Wait(timeoutMs) ? CLI.FirstLine(errors.Result) : "";
                        problem = file + " " + arguments + " exited with " + process.ExitCode + (said.Length > 0 ? ": " + said : "");
                        return null;
                    }
                    if (!output.Wait(timeoutMs))
                    {
                        problem = file + " " + arguments + " did not close its output";
                        return null;
                    }
                    return output.Result;
                }
            }
            catch (Exception e)
            {
                problem = file + " could not run: " + e.Message;
                return null;
            }
        }

        /// <summary>Compares two dotted versions number by number: 17.0 is above 16.4, and 17 is 17.0.</summary>
        public static int CompareVersions(string a, string b)
        {
            int[] x = Numbers(a), y = Numbers(b);
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
                if (p != q) return p.CompareTo(q);
            }
            return 0;
        }

        static int[] Numbers(string version) =>
            (version ?? string.Empty).Trim().Split('.')
                .Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0)
                .ToArray();

        static readonly Regex DeploymentTarget = new Regex("IPHONEOS_DEPLOYMENT_TARGET = \"?([0-9][0-9.]*)\"?;");

        /// <summary>
        /// The first argument of IL2CPP's compile step in the Xcode project's build script, as the project file spells it
        /// (the script is one quoted string, its line ends written as \n).
        /// </summary>
        const string Il2CppCompileArgument = @"--compile-cpp\n";

        /// <summary>The flag <see cref="Patch"/> gives IL2CPP, as the project file spells it.</summary>
        static readonly Regex Il2CppMinimumFlag = new Regex(@"--compiler-flags=\\""-mios-version-min=([0-9][0-9.]*)\\""");

        static string Il2CppFlag(string minimum) => @"--compiler-flags=\""-mios-version-min=" + minimum + @"\""";

        /// <summary>
        /// The Xcode project's text with every target built for <paramref name="minimum"/> or later, and IL2CPP's compile step
        /// told the same. Unity sets its own targets from Player Settings but leaves GameAssembly's at 15.0, and IL2CPP
        /// compiles the player's C++ for iOS 11.0 whatever the project says: that is where each of the 566 libc++ warnings
        /// of the build of 2026-12-02 came from. IL2CPP passes <c>--compiler-flags</c> to clang after its own flags (Bee puts
        /// custom flags last), and clang takes the last <c>-mios-version-min</c> it is given. Null, with the reason, when
        /// the project has no IL2CPP compile step to tell.
        /// </summary>
        public static string Patch(string pbxproj, string minimum, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(pbxproj))
            {
                error = "the project file is empty";
                return null;
            }
            string text = DeploymentTarget.Replace(pbxproj, m =>
                CompareVersions(m.Groups[1].Value, minimum) < 0 ? "IPHONEOS_DEPLOYMENT_TARGET = " + minimum + ";" : m.Value);
            if (Il2CppMinimumFlag.IsMatch(text)) return Il2CppMinimumFlag.Replace(text, Il2CppFlag(minimum));
            if (text.IndexOf(Il2CppCompileArgument, StringComparison.Ordinal) < 0)
            {
                error = "its build script has no IL2CPP step that starts with --compile-cpp (did Unity change its Xcode template?)";
                return null;
            }
            return text.Replace(Il2CppCompileArgument, Il2CppCompileArgument + "    " + Il2CppFlag(minimum) + @"\n");
        }

        /// <summary>What the build record reads in an iPhone build's Xcode project.</summary>
        public sealed class Contents
        {
            /// <summary>Info.plist's CFBundleShortVersionString and CFBundleVersion.</summary>
            public string Version, BuildNumber;
            /// <summary>Info.plist's NSCameraUsageDescription; null when it has none.</summary>
            public string CameraText;
            /// <summary>Info.plist's UIRequiredDeviceCapabilities.</summary>
            public string[] RequiredCapabilities = new string[0];
            /// <summary>Whether Info.plist lets the app send plain http anywhere (NSAppTransportSecurity, NSAllowsArbitraryLoads).</summary>
            public bool ArbitraryLoads;
            /// <summary>Every IPHONEOS_DEPLOYMENT_TARGET in project.pbxproj, one per target and configuration.</summary>
            public string[] DeploymentTargets = new string[0];
            /// <summary>The iOS IL2CPP's compile step builds for (<see cref="Patch"/>); null when it is not told one.</summary>
            public string Il2CppMinimum;
            /// <summary>Whether project.pbxproj names <see cref="ArkitPlugin"/>.</summary>
            public bool HasArkitPlugin;

            /// <summary>The oldest iOS any target builds for; null when no target says.</summary>
            public string LowestDeploymentTarget =>
                DeploymentTargets.Length == 0 ? null : DeploymentTargets.Aggregate((a, b) => CompareVersions(a, b) <= 0 ? a : b);
        }

        /// <summary>Reads an Xcode project's Info.plist (XML, as Unity writes it) and project.pbxproj. Throws on a malformed plist.</summary>
        public static Contents Read(string infoPlist, string pbxproj)
        {
            Dictionary<string, object> plist = ReadPlist(infoPlist ?? string.Empty);
            pbxproj = pbxproj ?? string.Empty;
            var transport = Value(plist, "NSAppTransportSecurity") as Dictionary<string, object>;
            var flag = Il2CppMinimumFlag.Match(pbxproj);
            return new Contents
            {
                Version = Value(plist, "CFBundleShortVersionString") as string,
                BuildNumber = Value(plist, "CFBundleVersion") as string,
                CameraText = Value(plist, "NSCameraUsageDescription") as string,
                RequiredCapabilities = (Value(plist, "UIRequiredDeviceCapabilities") as List<object> ?? new List<object>())
                    .OfType<string>().ToArray(),
                ArbitraryLoads = transport != null && Value(transport, "NSAllowsArbitraryLoads") is bool allows && allows,
                DeploymentTargets = DeploymentTarget.Matches(pbxproj).Cast<Match>().Select(m => m.Groups[1].Value).ToArray(),
                Il2CppMinimum = flag.Success ? flag.Groups[1].Value : null,
                HasArkitPlugin = pbxproj.IndexOf(ArkitPlugin, StringComparison.Ordinal) >= 0,
            };
        }

        /// <summary>
        /// What is wrong with a product's Xcode project: every product needs the camera text (ARKit runs the camera in all
        /// of them) and the ARKit plug-in; only the products that need ARKit (<see cref="RequiresArkit"/>) ask for it; the
        /// version and build number are real (<see cref="IsVersion"/>); every target and IL2CPP's compile build for
        /// <see cref="MinimumVersion"/> or later; and a release build does not allow plain http everywhere. A development
        /// build may: the builder lets those use plain http (Allow downloads over HTTP: development builds only).
        /// </summary>
        public static List<string> Check(Contents project, CompanionProduct product, bool development)
        {
            var problems = new List<string>();
            string name = DeviceCatalog.ProductName(product);
            if (string.IsNullOrWhiteSpace(project.CameraText))
                problems.Add("Info.plist has no NSCameraUsageDescription: ARKit runs the camera in " + name + ", and iOS ends an app that opens it without one.");
            bool arkit = project.RequiredCapabilities.Contains(ArkitCapability);
            if (RequiresArkit(product) && !arkit)
                problems.Add("Info.plist's UIRequiredDeviceCapabilities has no " + ArkitCapability + ": " + name + " cannot work without ARKit.");
            else if (!RequiresArkit(product) && arkit)
                problems.Add("Info.plist's UIRequiredDeviceCapabilities asks for " + ArkitCapability + ", which " + name + " does without.");
            if (!IsVersion(project.Version))
                problems.Add("Info.plist's CFBundleShortVersionString is \"" + project.Version + "\", not a version such as 0.1.0.");
            if (!IsVersion(project.BuildNumber))
                problems.Add("Info.plist's CFBundleVersion is \"" + project.BuildNumber + "\", not a build number such as 7.");
            string[] low = project.DeploymentTargets.Where(v => CompareVersions(v, MinimumVersion) < 0).Distinct().ToArray();
            if (project.DeploymentTargets.Length == 0)
                problems.Add("project.pbxproj sets no IPHONEOS_DEPLOYMENT_TARGET.");
            else if (low.Length > 0)
                problems.Add("project.pbxproj builds for iOS " + string.Join(", ", low) + ", older than " + MinimumVersion + ".");
            if (project.Il2CppMinimum == null || CompareVersions(project.Il2CppMinimum, MinimumVersion) < 0)
                problems.Add("IL2CPP's compile step is not told to build for iOS " + MinimumVersion + " (--compiler-flags=-mios-version-min), " +
                             "so libc++ warns on every file it compiles.");
            if (!project.HasArkitPlugin)
                problems.Add("project.pbxproj does not name " + ArkitPlugin + ": the ARKit package's build steps did not run (" +
                             ArkitLoaderDefine + " and -buildTarget iOS), so the app has no ARKit.");
            if (project.ArbitraryLoads && !development)
                problems.Add("Info.plist lets a release build send plain http anywhere (NSAppTransportSecurity, NSAllowsArbitraryLoads).");
            return problems;
        }

        static object Value(Dictionary<string, object> dict, string key) => dict != null && dict.TryGetValue(key, out object value) ? value : null;

        static Dictionary<string, object> ReadPlist(string xml)
        {
            // The DOCTYPE names Apple's DTD by its URL: never fetched.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using (var reader = XmlReader.Create(new StringReader(xml), settings))
            {
                XElement dict = XDocument.Load(reader).Root?.Element("dict");
                return dict != null ? (Dictionary<string, object>)PlistValue(dict) : new Dictionary<string, object>();
            }
        }

        static object PlistValue(XElement element)
        {
            switch (element.Name.LocalName)
            {
                case "dict":
                    var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    string key = null;
                    foreach (XElement child in element.Elements())
                    {
                        if (child.Name.LocalName == "key") key = child.Value;
                        else if (key != null)
                        {
                            dict[key] = PlistValue(child);
                            key = null;
                        }
                    }
                    return dict;
                case "array": return element.Elements().Select(PlistValue).ToList();
                case "true": return true;
                case "false": return false;
                default: return element.Value;
            }
        }
    }

    /// <summary>
    /// An environment variable's value when taken, put back by <see cref="Restore"/>. A build sets
    /// <see cref="IosProject.BuildNumberVariable"/> for the rest of its run (CLI's -buildNumber, then PlayerConfigurator, so
    /// the avatar's own iOS step writes the same number), and CLI puts it back when the build ends: the next build in the
    /// same editor gets its own number.
    /// </summary>
    public sealed class VariableSnapshot
    {
        readonly string _name;
        readonly string _value;

        public VariableSnapshot(string name)
        {
            _name = name ?? throw new ArgumentNullException(nameof(name));
            _value = Environment.GetEnvironmentVariable(name);
        }

        /// <summary>Sets the variable back to its value when taken, or unsets it when it was unset.</summary>
        public void Restore() => Environment.SetEnvironmentVariable(_name, _value);
    }

    /// <summary>
    /// After Unity has written an iPhone build's Xcode project, builds every target and IL2CPP's compile for
    /// <see cref="IosProject.MinimumVersion"/> (<see cref="IosProject.Patch"/>). The builder's builds only. A project it
    /// cannot change fails the build (<see cref="BuildContext.PostBuildProblems"/>), since Unity only logs an exception here.
    /// </summary>
    public sealed class IosProjectPatcher : IPostprocessBuildWithReport
    {
        public int callbackOrder => 1300;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (BuildContext.Current == null || report.summary.platform != BuildTarget.iOS) return;
            Apply(report.summary.outputPath);
        }

        /// <summary>Patches the Xcode project at <paramref name="xcodeProjectDir"/>; false when there is none or it cannot be.</summary>
        internal static bool Apply(string xcodeProjectDir)
        {
            string path = Path.Combine(xcodeProjectDir ?? string.Empty, "Unity-iPhone.xcodeproj", "project.pbxproj");
            if (!File.Exists(path)) return false; // the build left nothing: its record says so
            string patched = IosProject.Patch(File.ReadAllText(path), IosProject.MinimumVersion, out string error);
            if (patched == null)
            {
                string problem = "Could not build " + path + " for iOS " + IosProject.MinimumVersion + ": " + error + ".";
                BuildContext.PostBuildProblems.Add(problem);
                Debug.LogError("[Companion.Build] " + problem);
                return false;
            }
            File.WriteAllText(path, patched);
            Debug.Log("[Companion.Build] Every target and IL2CPP's compile in " + path + " build for iOS " + IosProject.MinimumVersion);
            return true;
        }
    }
}
