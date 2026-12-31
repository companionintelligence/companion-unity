using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Android;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// What a build for people needs beyond the project's settings: its version, the key that signs it and, for Google Play,
    /// an app bundle. The version comes from the command line and the key from the environment, so no tracked file changes.
    /// </summary>
    public sealed class ReleaseOptions
    {
        public const string VersionNameArgument = "-versionName";
        public const string VersionCodeArgument = "-versionCode";
        public const string AppBundleArgument = "-appBundle";

        /// <summary>Lets a release build for Android be signed with Android's debug key: for tests, never for people.</summary>
        public const string DebugSigningArgument = "-debugSigning";

        /// <summary>The keystore file with the release key.</summary>
        public const string KeystoreVariable = "COMPANION_ANDROID_KEYSTORE";
        public const string KeystorePasswordVariable = "COMPANION_ANDROID_KEYSTORE_PASSWORD";
        public const string KeyAliasVariable = "COMPANION_ANDROID_KEY_ALIAS";

        /// <summary>Only for a key whose password is not the keystore's.</summary>
        public const string KeyPasswordVariable = "COMPANION_ANDROID_KEY_PASSWORD";

        /// <summary>The project's own version and code, which are no release's: a signed release needs its own.</summary>
        public const string ProjectVersion = "0.1.0";
        public const int ProjectVersionCode = 1;

        /// <summary>The highest version code Google Play takes.</summary>
        public const int HighestVersionCode = 2100000000;

        /// <summary>The version people see, or null for the project's own.</summary>
        public string VersionName { get; private set; }

        /// <summary>Android's version code, or null for the project's own.</summary>
        public int? VersionCode { get; private set; }

        /// <summary>The release key's file; null when Android's debug key signs, or nothing does.</summary>
        public string Keystore { get; private set; }
        public string KeyAlias { get; private set; }
        public bool KeyHasItsOwnPassword { get; private set; }

        public bool AppBundle { get; private set; }

        /// <summary>
        /// Reads the options. False, with the reason, for a value a store would refuse, or for a release build for Android
        /// with no key: such a build looks finished, yet no store takes it and it cannot update an installed release.
        /// </summary>
        internal static bool TryParse(string[] args, Func<string, string> environment, Func<string, bool> fileExists, BuildProfile profile,
                                      bool development, string projectVersion, int projectVersionCode, out ReleaseOptions options, out string error)
        {
            options = new ReleaseOptions();
            error = options.Read(args, environment, profile, development) ?? options.KeyProblem(fileExists, projectVersion, projectVersionCode);
            return error == null;
        }

        string Read(string[] args, Func<string, string> environment, BuildProfile profile, bool development)
        {
            bool android = profile.Target == BuildTarget.Android;
            foreach (string argument in new[] { VersionNameArgument, VersionCodeArgument })
            {
                if (CLI.Has(args, argument) && (CLI.Value(args, argument) ?? "-").StartsWith("-", StringComparison.Ordinal))
                    return argument + " needs a value.";
            }

            VersionName = CLI.Value(args, VersionNameArgument)?.Trim();
            if (VersionName != null && !IosProject.IsVersion(VersionName))
                return VersionNameArgument + " is \"" + VersionName + "\": a version is one to three whole numbers with periods between them, not 0, such as 0.2.4.";

            string code = CLI.Value(args, VersionCodeArgument)?.Trim();
            if (code != null)
            {
                if (!android) return VersionCodeArgument + " is for Android. An iPhone build's number is " + CLI.BuildNumberArgument + ".";
                if (!int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1 || number > HighestVersionCode)
                    return VersionCodeArgument + " is \"" + code + "\": a version code is a whole number from 1 to " + HighestVersionCode + ".";
                VersionCode = number;
            }

            AppBundle = CLI.Has(args, AppBundleArgument);
            if (AppBundle && profile.Device != CompanionDevice.AndroidPhone && profile.Device != CompanionDevice.XrealAura)
                return AppBundleArgument + " is for Google Play: use it with -device android or -device aura.";

            // Every development build keeps Android's debug key, so that one can replace another on a tester's device.
            if (!android || development || CLI.Has(args, DebugSigningArgument)) return null;
            string[] missing = new[] { KeystoreVariable, KeystorePasswordVariable, KeyAliasVariable }
                .Where(v => string.IsNullOrWhiteSpace(environment(v))).ToArray();
            if (missing.Length > 0)
                return "A release build for Android needs the key that signs it. Missing from the environment: " + string.Join(", ", missing) +
                       ". Set " + KeyPasswordVariable + " too when the key's password is not the keystore's. For a test without the key, add " +
                       DebugSigningArgument + ": Android's debug key signs then, which stores refuse and which cannot update an installed release.";
            Keystore = environment(KeystoreVariable).Trim();
            KeyAlias = environment(KeyAliasVariable).Trim();
            KeyHasItsOwnPassword = !string.IsNullOrEmpty(environment(KeyPasswordVariable));
            return null;
        }

        string KeyProblem(Func<string, bool> fileExists, string projectVersion, int projectVersionCode)
        {
            if (Keystore == null) return null;
            if (!fileExists(Keystore)) return KeystoreVariable + " names no file: " + Keystore;
            string[] needed = new[]
            {
                VersionName == null && projectVersion == ProjectVersion ? VersionNameArgument : null,
                VersionCode == null && projectVersionCode <= ProjectVersionCode ? VersionCodeArgument : null,
            }.Where(a => a != null).ToArray();
            if (needed.Length == 0) return null;
            return "A signed release needs its own version: add " + string.Join(" and ", needed) + ". The project's " + projectVersion + " (" +
                   projectVersionCode + ") is no release's, and a store takes only a version code higher than the last one it had.";
        }

        public string Describe() =>
            (VersionName == null && VersionCode == null ? "the project's version" : "version " + (VersionName ?? "as the project's") +
             (VersionCode == null ? "" : " (" + VersionCode + ")")) +
            (Keystore == null ? "" : ", signed with " + KeyAlias) + (AppBundle ? ", an app bundle" : "");
    }

    /// <summary>
    /// Signs a finished APK or app bundle with the release key, and reads who signed one, with the tools of the Android SDK
    /// and JDK that Unity uses. The passwords stay in the environment, where the tools read them: Unity's own signing would
    /// write them, readable, into the Gradle project it generates.
    /// </summary>
    public static class AndroidSigner
    {
        const int TimeoutMs = 10 * 60 * 1000;

        public static bool IsBundle(string package) => package.EndsWith(".aab", StringComparison.OrdinalIgnoreCase);

        /// <summary>Signs the package in place. When it cannot, it deletes the package, which has only the debug key's signature, and throws.</summary>
        public static void Sign(string package, ReleaseOptions key)
        {
            try
            {
                if (IsBundle(package))
                {
                    RemoveSignature(package);
                    Run(JdkTool("jarsigner"), BundleArguments(package, key));
                }
                else Run(JdkTool("java"), ApkArguments(BuildTool("lib/apksigner.jar"), package, key));
            }
            catch (Exception)
            {
                File.Delete(package);
                throw;
            }
        }

        /// <summary>
        /// apksigner's arguments. Scheme v2 is asked for because Unity's own signing gives it and apksigner leaves it out of
        /// an APK for Android 9 and later; v4 would write a second file beside the APK.
        /// </summary>
        internal static string ApkArguments(string apksigner, string apk, ReleaseOptions key) =>
            "-jar " + Quoted(apksigner) + " sign --ks " + Quoted(key.Keystore) + " --ks-key-alias " + Quoted(key.KeyAlias) +
            " --ks-pass env:" + ReleaseOptions.KeystorePasswordVariable +
            (key.KeyHasItsOwnPassword ? " --key-pass env:" + ReleaseOptions.KeyPasswordVariable : "") +
            " --v2-signing-enabled true --v4-signing-enabled false " + Quoted(apk);

        internal static string BundleArguments(string bundle, ReleaseOptions key) =>
            "-keystore " + Quoted(key.Keystore) + " -storepass:env " + ReleaseOptions.KeystorePasswordVariable +
            (key.KeyHasItsOwnPassword ? " -keypass:env " + ReleaseOptions.KeyPasswordVariable : "") + " " + Quoted(bundle) + " " + Quoted(key.KeyAlias);

        /// <summary>The SHA-256 of the certificate a package is signed with, as stores list it, and whose it is.</summary>
        public static string Certificate(string package, out string owner) =>
            ParseCertificate(IsBundle(package)
                                 ? Run(JdkTool("keytool"), "-J-Duser.language=en -printcert -jarfile " + Quoted(package)) // it says "Owner:" in the PC's language
                                 : Run(JdkTool("java"), "-jar " + Quoted(BuildTool("lib/apksigner.jar")) + " verify --print-certs " + Quoted(package)),
                             out owner);

        /// <summary>Reads apksigner's or keytool's list of signers. Null unless there is exactly one.</summary>
        internal static string ParseCertificate(string text, out string owner)
        {
            var owners = Regex.Matches(text ?? string.Empty, @"^(?:Signer #\d+ certificate DN|Owner): (.+?)\r?$", RegexOptions.Multiline);
            var digests = Regex.Matches(text ?? string.Empty, @"^(?:Signer #\d+ certificate SHA-256 digest|\s*SHA256): ([0-9A-Fa-f:]{64,95})\r?$", RegexOptions.Multiline)
                .Cast<Match>().Select(m => m.Groups[1].Value.Replace(":", string.Empty).ToLowerInvariant()).Distinct().ToArray();
            owner = owners.Count > 0 ? owners[0].Groups[1].Value : null;
            return digests.Length == 1 ? digests[0] : null;
        }

        /// <summary>
        /// The APK that bundletool makes of an app bundle for every device, in a new folder under Library, so that a bundle gets
        /// the checks an APK gets. The caller deletes the folder.
        /// </summary>
        public static string UniversalApk(string bundle)
        {
            string tools = Path.Combine(BuildPipeline.GetPlaybackEngineDirectory(BuildTarget.Android, BuildOptions.None), "Tools");
            string bundletool = Directory.GetFiles(tools, "bundletool-all-*.jar").OrderBy(f => f, StringComparer.Ordinal).LastOrDefault();
            if (bundletool == null) throw new InvalidOperationException("No bundletool in " + tools + " to check the app bundle with.");
            string folder = Path.Combine("Library", "CompanionBuild", "universal");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            string apks = Path.GetFullPath(Path.Combine(folder, "universal.apks")), apk = Path.Combine(folder, "universal.apk");
            Run(JdkTool("java"), "-jar " + Quoted(bundletool) + " build-apks --mode=universal " + Quoted("--bundle=" + bundle) + " " + Quoted("--output=" + apks));
            using (var stream = File.OpenRead(apks))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            using (var from = zip.GetEntry("universal.apk").Open())
            using (var to = File.Create(apk))
                from.CopyTo(to);
            return apk;
        }

        /// <summary>Takes the debug key's signature out of a bundle: jarsigner would add a second signer beside it.</summary>
        internal static void RemoveSignature(string bundle)
        {
            using (var stream = new FileStream(bundle, FileMode.Open, FileAccess.ReadWrite))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Update))
            {
                foreach (var entry in zip.Entries.Where(e => Regex.IsMatch(e.FullName, @"^META-INF/(MANIFEST\.MF|[^/]+\.(SF|RSA|DSA|EC))$", RegexOptions.IgnoreCase)).ToArray())
                    entry.Delete();
            }
        }

        static string Quoted(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

        static string JdkTool(string name) =>
            Path.Combine(AndroidExternalToolsSettings.jdkRootPath, "bin", Application.platform == RuntimePlatform.WindowsEditor ? name + ".exe" : name);

        static string BuildTool(string name) =>
            ApkContents.FindBuildTool(name) ?? throw new InvalidOperationException("No " + name + " in the Android SDK's build-tools (" + AndroidExternalToolsSettings.sdkRootPath + ").");

        /// <summary>Runs a tool and returns what it wrote; throws with its first lines when it fails.</summary>
        static string Run(string tool, string arguments)
        {
            var info = new ProcessStartInfo(tool, arguments)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (var process = Process.Start(info))
            {
                process.StandardInput.Close(); // a tool that would ask for a password fails instead of waiting
                var output = process.StandardOutput.ReadToEndAsync();
                var errors = process.StandardError.ReadToEndAsync();
                string name = Path.GetFileNameWithoutExtension(tool);
                if (!process.WaitForExit(TimeoutMs))
                {
                    try { process.Kill(); }
                    catch (Exception) { } // it ended meanwhile
                    throw new InvalidOperationException(name + " did not finish in " + TimeoutMs / 60000 + " minutes.");
                }
                process.WaitForExit();
                if (process.ExitCode == 0) return output.Result;
                var said = (errors.Result + "\n" + output.Result).Split('\n').Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith("WARNING", StringComparison.Ordinal)).Take(2);
                throw new InvalidOperationException(name + " exited with " + process.ExitCode + ": " + string.Join(" ", said));
            }
        }
    }
}
