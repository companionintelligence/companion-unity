using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Companion.Build
{
    /// <summary>
    /// The command-line builder: one entry point for every product and device.
    /// <code>
    /// Unity -batchmode -quit -projectPath . -buildTarget &lt;Android|iOS|StandaloneOSX&gt; \
    ///   -executeMethod Companion.Build.CLI.Build -product &lt;scan|avatar|compass&gt; \
    ///   -device &lt;quest3|pico4pro|aura|steamframe|android|ios|macos&gt; -out &lt;dir&gt; [-development] \
    ///   [-versionName 0.2.4] [-versionCode 32] [-appBundle] [-debugSigning]
    /// </code>
    /// A release build for Android is signed with the key the environment names (<see cref="ReleaseOptions"/>).
    /// Exit codes: 0 built; 1 the build failed; 2 bad arguments; 3 the package set was changed for this device's
    /// vendor SDK, so run the same command again (<c>tools/build.sh</c> does). Each run writes
    /// <c>&lt;out&gt;/&lt;artifact&gt;.build.json</c>: the result, the artifact, its size and sha256, and what is missing.
    /// </summary>
    public static class CLI
    {
        public const int ExitBuilt = 0;
        public const int ExitFailed = 1;
        public const int ExitUsage = 2;
        public const int ExitPackagesChanged = 3;

        /// <summary>Meta XR Operator's OpenXR API layer, as its manifest is named inside an APK.</summary>
        public const string XrOperatorLayerName = "XrApiLayer_METAX_operator";

        /// <summary>The Scan server a test build should use: <c>-scanServerUrl https://host:port</c>.</summary>
        public const string ScanServerUrlArgument = "-scanServerUrl";

        /// <summary>The same, from the builder's environment, for a wrapper script that passes no extra argument.</summary>
        public const string ScanServerUrlVariable = "COMPANION_BUILD_SCAN_SERVER_URL";

        /// <summary>
        /// An iPhone build's number, <c>-buildNumber 412</c>: it stands for <see cref="IosProject.BuildNumberVariable"/> in
        /// this run, for a builder that passes arguments only (the CI workflow passes its commit count so).
        /// </summary>
        public const string BuildNumberArgument = "-buildNumber";

        internal static bool SkipPocketSplash(BuildProfile profile, string[] defines) =>
            profile.Product == CompanionProduct.Avatar && profile.Target == BuildTarget.Android &&
            defines.Contains("COMPANION_POCKET_DEVICE");

        // StreamingAssets and Resources are shared by every product. A staged offline
        // model must never silently ship in Scan, Compass, or an unrelated player.
        internal static string[] PlayerDefines(BuildProfile profile, string root)
        {
            bool Has(string file) => File.Exists(Path.Combine(root, file));
            bool model = Has("Assets/StreamingAssets/Pocket/model.gguf");
            bool catalog = Has("Assets/Apps/Avatar/Resources/PocketData/catalog.json");
            const string plugins = "Assets/Apps/Avatar/Plugins/";
            bool android = Has(plugins + "Android/PocketDevice.aar");
            bool apple = Has(plugins + "iOS/libpocket_native.a");
            bool voice = Has(plugins + "iOS/PocketVoice.mm");
            bool ears = Has("Assets/Apps/Avatar/Resources/PocketData/offline-ear.txt");
            if (!(model || catalog || android || apple || voice || ears)) return profile.Defines;
            bool valid = profile.Target == BuildTarget.Android ? android && !apple && !voice :
                profile.Target == BuildTarget.iOS && apple && voice && !android;
            if (profile.Product != CompanionProduct.Avatar || !model || !catalog || !valid || (ears && !android))
                throw new InvalidOperationException("The staged Pocket pack does not match this player. Use a clean build checkout.");
            return profile.Defines.Concat(ears ?
                new[] { "COMPANION_POCKET_DEVICE", "COMPANION_POCKET_EARS" } :
                new[] { "COMPANION_POCKET_DEVICE" }).ToArray();
        }

        /// <summary>Entry point for <c>-executeMethod Companion.Build.CLI.Build</c>.</summary>
        public static void Build() => Exit(Run(Environment.GetCommandLineArgs()));

        /// <summary>Entry point for <c>-executeMethod Companion.Build.CLI.Setup</c>: the one-time project set-up.</summary>
        public static void Setup()
        {
            int code = ExitBuilt;
            try { ProjectSetup.Run(); }
            catch (Exception e) { Debug.LogException(e); code = ExitFailed; }
            Exit(code);
        }

        /// <summary>Entry point for <c>-executeMethod Companion.Build.CLI.ConfigureXrSimulator</c>.</summary>
        public static void ConfigureXrSimulator()
        {
            int code = ExitBuilt;
            try
            {
                string setup = XrConfigurator.ApplyMetaXrSimulator();
                Debug.Log("[Companion.Build] Meta XR Simulator Standalone profile configured: " + setup);
            }
            catch (Exception e) { Debug.LogException(e); code = ExitFailed; }
            Exit(code);
        }

        /// <summary>Entry point for <c>-executeMethod Companion.Build.CLI.ListProfiles</c>.</summary>
        public static void ListProfiles()
        {
            foreach (var profile in BuildMatrix.All())
                Debug.Log("[Companion.Build] " + profile.Id + " -> " + profile.BuildTargetArgument + ", " + profile.Route + ", " +
                          profile.ApplicationId + ", " + profile.ArtifactName + ". " + profile.Notes);
            Exit(ExitBuilt);
        }

        [MenuItem("Companion/Build/Set up project", false, 0)]
        static void SetupMenu() => ProjectSetup.Run();

        [MenuItem("Companion/Build/Remake icons and minimal scenes", false, 1)]
        static void RemakeMenu() => ProjectSetup.EnsureAssets(overwrite: true);

        internal static int Run(string[] args)
        {
            if (!TryParse(args, out var product, out var device, out var outDir, out bool development, out var usage))
            {
                Debug.LogError("[Companion.Build] " + usage);
                return ExitUsage;
            }

            if (!TryParseOverrides(args, Environment.GetEnvironmentVariable, development, out var overrides, out var overrideError))
            {
                Debug.LogError("[Companion.Build] " + overrideError);
                return ExitUsage;
            }

            var profile = BuildMatrix.Get(product, device, development);
            if (!ReleaseOptions.TryParse(args, Environment.GetEnvironmentVariable, File.Exists, profile, development, PlayerSettings.bundleVersion,
                                         PlayerSettings.Android.bundleVersionCode, out var release, out var releaseError))
            {
                Debug.LogError("[Companion.Build] " + releaseError);
                return ExitUsage;
            }
            Debug.Log("[Companion.Build] Building " + profile + " into " + outDir + (development ? " (development)" : "") + ": " + release.Describe());
            foreach (var pair in overrides)
                Debug.Log("[Companion.Build] This build's " + pair.Key + ": " + Companion.Core.Settings.BuildOverrides.DescribeWithoutHost(pair.Value) +
                          " (written into the player's streaming assets)");

            if (!VendorPackages.IsReady(profile, out var add, out var remove))
            {
                VendorPackages.Prepare(profile);
                Debug.LogWarning("[Companion.Build] The " + profile.DeviceId + " build needs a different package set (add: " +
                                 string.Join(", ", add) + "; remove: " + string.Join(", ", remove) + "). Packages/manifest.json " +
                                 "is changed; run the same command again (exit code " + ExitPackagesChanged + ").");
                return ExitPackagesChanged;
            }
            foreach (var package in profile.Packages)
            {
                if (!VendorPackages.IsInstalled(package.Name))
                {
                    Debug.LogError("[Companion.Build] " + package + " is in the manifest but did not install. See the Package Manager lines above.");
                    VendorPackages.RestoreIfChanged();
                    return ExitFailed;
                }
            }

            if (EditorUserBuildSettings.activeBuildTarget != profile.Target)
            {
                Debug.LogWarning("[Companion.Build] Switching the active build target to " + profile.Target +
                                 "; pass -buildTarget " + profile.BuildTargetArgument + " to skip this.");
                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(profile.Group, profile.Target))
                {
                    Debug.LogError("[Companion.Build] Could not switch to " + profile.Target + ". Is its module installed?");
                    return ExitFailed;
                }
            }

            ProjectSetup.EnsureAssets(overwrite: false);
            var record = new BuildRecord(profile, development);
            record.overrides = overrides.Select(p => p.Key + ": " + Companion.Core.Settings.BuildOverrides.DescribeWithoutHost(p.Value)).ToArray();
            record.commit = RecordedCommit(CommitOf(ProjectRoot), VendorPackages.CommitBefore());
            var snapshot = SettingsSnapshot.Take();
            // -buildNumber, and PlayerConfigurator for the avatar's own build step, set the iOS build number's variable for
            // this run: put back afterwards.
            var buildNumberBefore = new VariableSnapshot(IosProject.BuildNumberVariable);
            bool appBundleBefore = EditorUserBuildSettings.buildAppBundle;
            var clock = Stopwatch.StartNew();
            bool registeredPicoSettings = false;
            try
            {
                BuildContext.Current = profile;
                record.defines = PlayerDefines(profile, ProjectRoot);
                BuildContext.Development = development;
                BuildContext.Overrides = overrides;
                BuildContext.PostBuildProblems.Clear();
                string preflight = IosProject.PreflightProblem(profile.Target, IosProject.ArkitStepsCompiled);
                if (preflight != null) throw new InvalidOperationException(preflight);
                ApplyBuildNumberArgument(args, Environment.SetEnvironmentVariable);
                PlayerConfigurator.Apply(profile, development, release);
                EditorUserBuildSettings.buildAppBundle = release.AppBundle;
                record.xrSetup = XrConfigurator.Apply(profile);
                if (profile.Product == CompanionProduct.Compass && profile.Route == XrRoute.PicoIntegration)
                    registeredPicoSettings = XrConfigurator.RegisterPicoSettings();
                record.render = RenderConfigurator.Apply(profile);
                Debug.Log("[Companion.Build] " + record.render);
                if (profile.UsesOpenXR)
                {
                    record.validation = XrConfigurator.ValidationIssues(profile.Group, applyAutomaticFixes: true, out int errors).ToArray();
                    foreach (var line in record.validation) Debug.Log("[Companion.Build] OpenXR validation " + line);
                    if (errors > 0) Debug.LogWarning("[Companion.Build] " + errors + " OpenXR validation error(s) remain; the build will likely stop on them.");
                }
                AssetDatabase.SaveAssets();

                bool nightShift = args.Contains("-nightShift");
                bool museum = args.Contains("-museum");
                if (museum && (nightShift || product != CompanionProduct.Avatar))
                    throw new InvalidOperationException("Use -museum with -product avatar, without -nightShift.");
                if (nightShift && product != CompanionProduct.Avatar)
                    throw new InvalidOperationException("-nightShift is an Avatar scene.");
                var scenes = museum
                    ? new[] { "Assets/Apps/Avatar/Scenes/ComputerMuseum.unity", "Assets/Apps/Avatar/Scenes/Avatar.unity" }
                    : nightShift
                    ? new[] { "Assets/Apps/Avatar/Scenes/NightShift.unity" }
                    : profile.Scenes(ProjectRoot);
                record.scenes = scenes;
                record.missing = KnownGaps.For(profile, development, scenes).ToArray();
                var absent = scenes.Where(s => !File.Exists(Path.Combine(ProjectRoot, s))).ToArray();
                if (absent.Length > 0) throw new InvalidOperationException("Scenes not found: " + string.Join(", ", absent));

                Directory.CreateDirectory(outDir);
                var location = Path.Combine(outDir, profile.ArtifactName);
                DeleteArtifact(location);
                if (profile.Target == BuildTarget.Android)
                {
                    DeleteArtifact(Path.ChangeExtension(location, ".aab"));
                    if (release.AppBundle) location = Path.ChangeExtension(location, ".aab");
                }
                var options = new BuildPlayerOptions
                {
                    scenes = scenes,
                    locationPathName = location,
                    target = profile.Target,
                    targetGroup = profile.Group,
                    options = development ? BuildOptions.Development : BuildOptions.None,
                    extraScriptingDefines = record.defines,
                };
                // Unity 6 permits disabling the optional logo. Keep this change scoped to
                // the staged Pocket player even if packaging fails or another product is built.
                bool skip = SkipPocketSplash(profile, record.defines);
                bool splash = PlayerSettings.SplashScreen.show;
                BuildReport report;
                try
                {
                    if (skip) PlayerSettings.SplashScreen.show = false;
                    report = BuildPipeline.BuildPlayer(options);
                }
                finally
                {
                    if (skip) PlayerSettings.SplashScreen.show = splash;
                }
                if (release.Keystore != null && report.summary.result == BuildResult.Succeeded && File.Exists(location))
                    AndroidSigner.Sign(location, release);
                record.Read(report, location);
                if (profile.Target == BuildTarget.Android && File.Exists(location))
                {
                    record.CheckSigner(Certificate(location, release.Keystore != null, out string signer), signer, release.Keystore != null);
                    string apk = release.AppBundle ? AndroidSigner.UniversalApk(location) : location;
                    record.CheckXrOperator(apk, development);
                    record.CheckKeystorePlugin(apk);
                    record.CheckBackup(ApkContents.ManifestTree(apk));
                    record.permissions = ApkContents.Permissions(apk).ToArray();
                    var expectations = ManifestExpectations.For(profile);
                    var manifest = ApkContents.Manifest(apk, expectations.RequirePicoSdkVersion);
                    record.CheckManifest(manifest, expectations);
                    record.CheckVersion(manifest, release);
                    if (release.AppBundle) Directory.Delete(Path.GetDirectoryName(apk), true);
                }
                record.CheckPackage(profile, report.summary.result, location, overrides, BuildContext.PostBuildProblems);
                if (report.summary.result == BuildResult.Succeeded) record.CheckNotices(profile, location);
                if (profile.Target == BuildTarget.iOS && report.summary.result == BuildResult.Succeeded && Directory.Exists(location))
                    record.CheckIosProject(profile, location);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                record.result = "Failed";
                record.errors = record.errors.Concat(new[] { e.GetType().Name + ": " + FirstLine(e.Message) }).ToArray();
            }
            finally
            {
                BuildContext.Current = null;
                BuildContext.Development = false;
                BuildContext.Overrides = new Dictionary<string, string>();
                BuildContext.PostBuildProblems.Clear();
                buildNumberBefore.Restore();
                EditorUserBuildSettings.buildAppBundle = appBundleBefore;
                if (registeredPicoSettings) EditorBuildSettings.RemoveConfigObject(XrConfigurator.PicoSettingsKey);
                try { snapshot.Restore(); }
                catch (Exception e) { Debug.LogWarning("[Companion.Build] Restoring the settings failed: " + e.Message); }
                VendorPackages.RestoreIfChanged();
                record.seconds = Math.Round(clock.Elapsed.TotalSeconds, 1);
                record.Write(outDir);
            }

            Debug.Log("[Companion.Build] " + profile.Id + ": " + record.result + " in " + record.seconds + " s, " + record.artifact +
                      (record.sizeBytes > 0 ? ", " + (record.sizeBytes / 1048576.0).ToString("F1") + " MiB" : "") +
                      (string.IsNullOrEmpty(record.sha256) ? "" : ", sha256 " + record.sha256));
            return record.result == "Succeeded" ? ExitBuilt : ExitFailed;
        }

        internal static bool TryParse(string[] args, out CompanionProduct product, out CompanionDevice device, out string outDir,
                                      out bool development, out string usage)
        {
            product = CompanionProduct.Unknown;
            device = CompanionDevice.Unknown;
            outDir = null;
            development = args.Any(a => string.Equals(a, "-development", StringComparison.OrdinalIgnoreCase));
            usage = "Usage: -executeMethod Companion.Build.CLI.Build -product <scan|avatar|compass> " +
                    "-device <quest3|pico4pro|aura|steamframe|android|ios|macos> -out <dir> [-development] " +
                    "[-versionName <1.2.3>] [-versionCode <number>] [-appBundle] [-debugSigning]";

            string productArg = Value(args, "-product"), deviceArg = Value(args, "-device");
            outDir = Value(args, "-out");
            if (!DeviceCatalog.TryParseProduct(productArg, out product)) { usage = "Unknown -product '" + productArg + "'. " + usage; return false; }
            if (!DeviceCatalog.TryParseDevice(deviceArg, out device)) { usage = "Unknown -device '" + deviceArg + "'. " + usage; return false; }
            if (string.IsNullOrWhiteSpace(outDir)) { usage = "Missing -out <dir>. " + usage; return false; }
            outDir = Path.GetFullPath(outDir);
            return true;
        }

        /// <summary>
        /// The build's server addresses: <c>-scanServerUrl</c>, else <see cref="ScanServerUrlVariable"/>. False, with the
        /// reason, for an address that is not an absolute http(s) URL, or plain http in a release build (which would
        /// refuse it at run time anyway). No address gives an empty set: the committed asset applies.
        /// </summary>
        internal static bool TryParseOverrides(string[] args, Func<string, string> environment, bool development,
                                               out Dictionary<string, string> overrides, out string error)
        {
            overrides = new Dictionary<string, string>(StringComparer.Ordinal);
            error = null;
            string url = Value(args ?? new string[0], ScanServerUrlArgument);
            if (string.IsNullOrWhiteSpace(url) && environment != null) url = environment(ScanServerUrlVariable);
            if (string.IsNullOrWhiteSpace(url)) return true;
            url = url.Trim();
            if (!Companion.Core.Settings.BuildOverrides.IsUsableUrl(url, out string why))
            {
                error = ScanServerUrlArgument + ": " + why + ".";
                return false;
            }
            if (!development && url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                error = ScanServerUrlArgument + ": a release build never sends plain http; give an https address or build with -development.";
                return false;
            }
            overrides["ScanServer"] = url;
            return true;
        }

        /// <summary>
        /// Gives <see cref="IosProject.BuildNumberVariable"/> the value of <see cref="BuildNumberArgument"/> through
        /// <paramref name="setVariable"/> when the run has one; PlayerConfigurator checks it as it checks the variable.
        /// </summary>
        internal static void ApplyBuildNumberArgument(string[] args, Action<string, string> setVariable)
        {
            string number = Value(args ?? new string[0], BuildNumberArgument);
            if (!string.IsNullOrWhiteSpace(number)) setVariable(IosProject.BuildNumberVariable, number.Trim());
        }

        internal static bool Has(string[] args, string name) => args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

        internal static string Value(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            }
            return null;
        }

        static string ProjectRoot => Directory.GetParent(Application.dataPath)?.FullName ?? Directory.GetCurrentDirectory();

        const string Changes = "+changes";

        /// <summary>The checked-out commit, with "+changes" when what is built differs from it; empty without git.</summary>
        internal static string CommitOf(string root)
        {
            string commit = IosProject.Run("git", "rev-parse HEAD", root, 10000, out _);
            if (commit == null) return string.Empty;
            return commit.Trim() + (ChangedFiles(root)?.Length == 0 ? "" : Changes);
        }

        /// <summary>The files in which what is built differs from the commit (<see cref="FilesIn"/>); null when git does not answer.</summary>
        internal static string[] ChangedFiles(string root) =>
            FilesIn(IosProject.Run("git", "status --porcelain -z --no-renames --untracked-files=all", root, 60000, out _));

        /// <summary>The files that <c>git status -z</c> calls changed, and the new ones where Unity builds them in.</summary>
        internal static string[] FilesIn(string status) =>
            status?.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(l => !l.StartsWith("??", StringComparison.Ordinal) || Regex.IsMatch(l, "^\\?\\? (Assets|Packages|ProjectSettings)/"))
                .Select(l => l.Substring(3)).ToArray();

        /// <summary>
        /// The commit for the record. A build with a vendor SDK runs with the SDK in the manifest: that change is the builder's
        /// own, so what git said before it counts (<see cref="VendorPackages.CommitBefore"/>), as long as the same commit is
        /// checked out.
        /// </summary>
        internal static string RecordedCommit(string now, string beforeVendorSdk) =>
            beforeVendorSdk != null && beforeVendorSdk.Replace(Changes, "") == now.Replace(Changes, "") ? beforeVendorSdk : now;

        /// <summary>
        /// Who signed the package (<see cref="AndroidSigner.Certificate"/>). Only a release must say: a test build is not
        /// failed because the signer's tools are missing.
        /// </summary>
        static string Certificate(string package, bool releaseKey, out string owner)
        {
            try
            {
                return AndroidSigner.Certificate(package, out owner);
            }
            catch (Exception e) when (!releaseKey)
            {
                Debug.LogWarning("[Companion.Build] The package's signer could not be read: " + e.Message);
                owner = null;
                return null;
            }
        }

        static void DeleteArtifact(string location)
        {
            // A stale artifact must not pass for this build's.
            if (File.Exists(location)) File.Delete(location);
            else if (Directory.Exists(location)) Directory.Delete(location, true);
        }

        internal static string FirstLine(string text) => (text ?? string.Empty).Trim().Split('\n')[0].Trim();

        static void Exit(int code)
        {
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }

        /// <summary>The <c>.build.json</c> record of one build.</summary>
        [Serializable]
        internal sealed class BuildRecord
        {
            public string product;
            public string device;
            public string route;
            public string applicationId;
            public string productName;
            public string buildTarget;
            public string unityVersion;
            /// <summary>The commit the build was made from, with "+changes" when what was built differed from it (<see cref="CommitOf"/>).</summary>
            public string commit = string.Empty;
            public bool development;
            public string[] scenes = new string[0];
            public string[] defines = new string[0];
            public string result = "NotRun";
            public double seconds;
            public string artifact;
            public long sizeBytes;
            public string sha256;
            public int errorCount;
            public int warningCount;
            public string[] errors = new string[0];
            public string[] validation = new string[0];
            public string xrSetup;
            /// <summary>The eye buffers' render scale and MSAA the build set (RenderConfigurator), or the asset's own.</summary>
            public string render;
            public string[] missing = new string[0];
            /// <summary>Android builds: "bundled" or "absent", for Meta XR Operator's OpenXR API layer.</summary>
            public string xrOperator = string.Empty;
            /// <summary>
            /// Android builds: "bundled" or "absent", for core's Keystore plug-in (<c>CompanionKeystore</c>), where every
            /// product keeps its sign-in tokens on Android. An APK without it fails (<see cref="CheckKeystorePlugin"/>).
            /// </summary>
            public string keystorePlugin = string.Empty;
            /// <summary>
            /// Android builds: "off" when neither a cloud backup nor a transfer to a new phone takes the app's files, else
            /// "allowed". An APK that allows either fails (<see cref="CheckBackup"/>).
            /// </summary>
            public string backup = string.Empty;
            /// <summary>
            /// Android builds: "release" when the key the environment names signed the package, "debug" for Android's debug key,
            /// which stores refuse; and the SHA-256 of the signer's certificate, as stores list it.
            /// </summary>
            public string signing = string.Empty;
            public string signerSha256 = string.Empty;
            /// <summary>The code and content by others whose licence notices the package carries (<see cref="ThirdPartyNoticesWriter"/>).</summary>
            public string[] notices = new string[0];
            /// <summary>Android builds: the permissions the APK asks for (aapt2 dump permissions).</summary>
            public string[] permissions = new string[0];
            /// <summary>iOS builds: the product-only native plug-ins (<see cref="ProductPlugins"/>) the Xcode project names.</summary>
            public string[] productPlugins = new string[0];
            /// <summary>The build's own addresses, without their hosts ("ScanServer: https, port 5173").</summary>
            public string[] overrides = new string[0];
            /// <summary>
            /// Whether the package carries build addresses in its streaming assets: the APK's <c>assets/</c>, the iOS Xcode
            /// project's <c>Data/Raw</c>, the macOS app's <c>Contents/Resources/Data/StreamingAssets</c>. False when nothing
            /// was checked: a build Unity did not finish, or an Android build exported as a Gradle project. Named
            /// <c>overridesInApk</c> until 2026-12-02, when only Android builds were checked.
            /// </summary>
            public bool overridesInPackage;
            /// <summary>Android and iOS builds: our start-up methods that the package lists and its compiled code has (<see cref="CheckStartUp"/>).</summary>
            public string[] startUp = new string[0];
            /// <summary>Android builds: the manifest's SDK levels (0 when unknown) and features (aapt2 dump badging).</summary>
            public int minSdk;
            public int targetSdk;
            /// <summary>Android: the manifest's required features. iOS: Info.plist's UIRequiredDeviceCapabilities.</summary>
            public string[] requiredFeatures = new string[0];
            public string[] optionalFeatures = new string[0];
            /// <summary>Android builds: what the manifest misses of the profile's <see cref="ManifestExpectations"/>.</summary>
            public string[] manifestProblems = new string[0];
            /// <summary>The package's version and build number: Info.plist's on iOS, versionName and versionCode on Android.</summary>
            public string version;
            public string buildNumber;
            /// <summary>iOS builds: the oldest iOS a target of the Xcode project builds for.</summary>
            public string minimumOs;
            public string finishedUtc;

            public BuildRecord(BuildProfile profile, bool isDevelopment)
            {
                product = profile.ProductId;
                device = profile.DeviceId;
                route = profile.Route.ToString();
                applicationId = profile.ApplicationId;
                productName = profile.ProductName;
                buildTarget = profile.Target.ToString();
                unityVersion = Application.unityVersion;
                development = isDevelopment;
                defines = profile.Defines;
                missing = KnownGaps.For(profile, isDevelopment).ToArray();
            }

            /// <summary>
            /// Records whether the APK carries Meta XR Operator's API layer, and fails a release build that does: the
            /// layer is experimental and opens an MCP server on port 8720 inside the app.
            /// </summary>
            public void CheckXrOperator(string apkPath, bool isDevelopment)
            {
                bool bundled = ApkContents.HasEntryContaining(apkPath, XrOperatorLayerName);
                xrOperator = bundled ? "bundled" : "absent";
                if (bundled && !isDevelopment)
                {
                    result = "Failed";
                    errors = errors.Concat(new[] { "Release build carries Meta XR Operator (" + XrOperatorLayerName + "); it must only be in development builds." }).ToArray();
                }
            }

            /// <summary>
            /// Fails an APK whose dex lacks core's Keystore plug-in (<see cref="Companion.Core.Auth.AndroidKeystore.PluginClass"/>):
            /// the app would then keep its sign-in tokens in PlayerPrefs, plain text, and say so only in the device's log.
            /// The plug-in's import settings are checked before the build (<see cref="ProductPluginGuard"/>); this catches
            /// what happens to it after, such as a minified build that strips the class, which only JNI calls.
            /// </summary>
            public void CheckKeystorePlugin(string apkPath)
            {
                string pluginClass = Companion.Core.Auth.AndroidKeystore.PluginClass;
                bool bundled = ApkContents.DexHasClass(apkPath, pluginClass);
                keystorePlugin = bundled ? "bundled" : "absent";
                if (bundled) return;
                result = "Failed";
                errors = errors.Concat(new[]
                {
                    "The APK's dex lacks core's Keystore plug-in (" + pluginClass + "), so the app would keep its sign-in tokens in " +
                    "PlayerPrefs. Is Plugins/Android/CompanionKeystore.java enabled for Android, or did minifying strip it?"
                }).ToArray();
            }

            /// <summary>
            /// Fails an APK whose files Android may copy off the device: the consent says a scan's pictures go only to the Scan
            /// server, and Compass keeps positions. Takes the manifest as <see cref="ApkContents.ManifestTree"/> gives it.
            /// </summary>
            public void CheckBackup(string manifestTree)
            {
                string problem = ApkManifest.BackupProblem(manifestTree);
                backup = problem == null ? "off" : "allowed";
                if (problem != null) Fail("Backup: " + problem + ".");
            }

            /// <summary>
            /// Records who signed the package (<see cref="AndroidSigner.Certificate"/>). Fails a release whose one signer cannot be
            /// read, or is Android's debug key after all: a store would refuse it.
            /// </summary>
            public void CheckSigner(string certificate, string owner, bool releaseKey)
            {
                signing = releaseKey ? "release" : "debug";
                signerSha256 = certificate ?? string.Empty;
                if (!releaseKey)
                {
                    if (!development)
                        missing = missing.Concat(new[] { "Signed with Android's debug key, for tests only: stores refuse it and it cannot update an installed release." }).ToArray();
                    return;
                }
                if (certificate == null) Fail("The signed package's certificate could not be read, or it has several signers.");
                else if ((owner ?? string.Empty).Contains("CN=Android Debug"))
                    Fail(ReleaseOptions.KeystoreVariable + " holds an Android debug key, which stores refuse.");
            }

            /// <summary>Records the package's version, and fails the build when it is not the one the build was given.</summary>
            public void CheckVersion(ApkManifest manifest, ReleaseOptions given)
            {
                version = manifest?.VersionName;
                buildNumber = manifest?.VersionCode;
                if (given.VersionName != null && version != given.VersionName)
                    Fail("The package's version is " + (version ?? "unknown") + ", not the " + given.VersionName + " of " + ReleaseOptions.VersionNameArgument + ".");
                if (given.VersionCode != null && buildNumber != given.VersionCode.ToString())
                    Fail("The package's version code is " + (buildNumber ?? "unknown") + ", not the " + given.VersionCode + " of " + ReleaseOptions.VersionCodeArgument + ".");
            }

            /// <summary>
            /// The checks every target's build gets once <see cref="Read"/> has its result, after an APK's own: an iOS Xcode
            /// project's product plug-ins (<see cref="CheckProductPlugins"/>), the package's addresses
            /// (<see cref="CheckOverrides"/>), and the post-build steps' problems (<see cref="BuildContext.PostBuildProblems"/>),
            /// which Unity only logs. Each adds its own failure, and none skips another.
            /// </summary>
            public void CheckPackage(BuildProfile profile, BuildResult unityResult, string location, IReadOnlyDictionary<string, string> given,
                                     IEnumerable<string> postBuildProblems)
            {
                // The plug-in check runs only while nothing has failed the build, so it goes before the address check.
                if (profile.Target == BuildTarget.iOS && result == "Succeeded")
                    CheckProductPlugins(location, profile.Product);
                // Only a build Unity finished: a failed one ran no post-build step, and its own errors say why. Only a package
                // of the target's kind: an APK is a file, so an Android build exported as a Gradle project (a folder) is not
                // read; the Xcode project and the macOS app are folders.
                bool package = profile.Target == BuildTarget.Android ? File.Exists(location) : Directory.Exists(location);
                if (unityResult == BuildResult.Succeeded && package)
                {
                    CheckOverrides(profile.Target, location, given);
                    // The macOS app is Mono's, which strips no code.
                    if (profile.Target != BuildTarget.StandaloneOSX) CheckStartUp(location);
                }
                // A step logs its problem as an error too, which Read may already have taken from the build report.
                foreach (var problem in postBuildProblems ?? Enumerable.Empty<string>())
                {
                    if (errors.Any(e => e.Contains(problem))) result = "Failed";
                    else Fail(problem);
                }
            }

            /// <summary>
            /// Records whether the package carries build addresses, and fails the build when they are not the ones it was
            /// given: a test build that silently fell back to the committed server, or a build carrying an earlier build's
            /// addresses, would send a room's frames somewhere nobody meant. The APK is read as a zip; the iOS Xcode project
            /// and the macOS app are folders (<see cref="BuildOverridesWriter.StreamingAssetsFolder"/>).
            /// </summary>
            public void CheckOverrides(BuildTarget target, string artifact, IReadOnlyDictionary<string, string> given)
            {
                bool expected = given != null && given.Count > 0;
                if (BuildOverridesWriter.StreamingAssetsFolder(target) == null)
                {
                    overridesInPackage = false;
                    if (expected) Fail("The build was given its addresses but the builder writes none into a " + target + " build.");
                    return;
                }
                string text = StreamingAsset(target, artifact, Companion.Core.Settings.BuildOverrides.FileName, out string package, out string entry);
                overridesInPackage = text != null;
                if (expected && text == null) Fail("The build was given its addresses but " + package + " has no " + entry + ".");
                else if (!expected && text != null) Fail("The build was given no addresses but " + package + " carries " + entry + " (an earlier build's file?).");
                else if (expected && !Holds(text, given)) Fail("The build was given other addresses than " + package + "'s " + entry + " holds (an earlier build's file?).");
            }

            /// <summary>
            /// The text of a file in the package's streaming assets, or null; <paramref name="package"/> and
            /// <paramref name="entry"/> say in words where it is looked for.
            /// </summary>
            static string StreamingAsset(BuildTarget target, string artifact, string name, out string package, out string entry)
            {
                if (target == BuildTarget.Android)
                {
                    package = "the APK";
                    entry = "assets/" + name;
                    return ApkContents.ReadEntryContaining(artifact, entry);
                }
                package = target == BuildTarget.iOS ? "the Xcode project" : "the app";
                entry = Path.Combine(BuildOverridesWriter.StreamingAssetsFolder(target), name);
                string file = Path.Combine(artifact, entry);
                return File.Exists(file) ? File.ReadAllText(file) : null;
            }

            /// <summary>
            /// Records whose licence notices the package carries, and fails the build when they are not this build's: the
            /// licences ask that the notices go with every copy.
            /// </summary>
            public void CheckNotices(BuildProfile profile, string location)
            {
                if (profile.Target == BuildTarget.Android ? !File.Exists(location) : !Directory.Exists(location)) return;
                string text = StreamingAsset(profile.Target, location, Companion.Core.Settings.ThirdPartyNotices.FileName, out string package, out string entry);
                notices = Companion.Core.Settings.ThirdPartyNotices.Parse(text).Select(n => n.Key).ToArray();
                if (text == null) Fail("There are no licence notices in " + package + ": " + entry + " is missing.");
                else if (text != ThirdPartyNoticesWriter.TextFor(profile)) Fail("The licence notices in " + package + "'s " + entry + " are not this build's.");
            }

            /// <summary>True when the file's text names exactly the <paramref name="given"/> addresses.</summary>
            static bool Holds(string text, IReadOnlyDictionary<string, string> given)
            {
                if (!Companion.Core.Settings.BuildOverrides.TryParse(text, out var found, out _)) return false;
                return found.Count == given.Count && given.All(p => found.TryGetValue(p.Key, out var url) && url == p.Value);
            }

            void Fail(string error)
            {
                result = "Failed";
                errors = errors.Concat(new[] { error }).ToArray();
            }

            /// <summary>
            /// Records which of our start-up methods the package can run, and fails the build for each one that it lists but
            /// whose code was stripped (<see cref="StartUpCode"/>): the app would lack what that method sets up and not say so.
            /// Core has such methods in every app, so a package without any was not read as it should be. A package or a list
            /// that cannot be read fails the build too, with the reason, and the checks after this one still run.
            /// </summary>
            public void CheckStartUp(string package)
            {
                StartUpCode.Method[] methods;
                byte[] names;
                try
                {
                    methods = StartUpCode.OwnMethods(package);
                    names = StartUpCode.Names(package);
                }
                catch (Exception problem)
                {
                    Fail("The package's start-up methods could not be checked: " + problem.Message);
                    return;
                }
                if (methods.Length == 0 || names == null)
                {
                    Fail("The package's start-up methods could not be checked: no " +
                         (names == null ? StartUpCode.NamesFile : StartUpCode.ListFile + " that names one of ours") + ".");
                    return;
                }
                startUp = methods.Where(m => m.IsIn(names)).Select(m => m.ToString()).ToArray();
                foreach (var method in methods.Where(m => !m.IsIn(names)))
                {
                    Fail("Code stripping removed " + method + ", which should run at start-up. If nothing else uses " + method.assemblyName +
                         ", add [assembly: AlwaysLinkAssembly] to it.");
                }
            }

            /// <summary>
            /// Records the APK's SDK levels and features, and fails the build when the manifest misses what this profile
            /// needs on its device (<see cref="ManifestExpectations"/>): a permission the app asks for but did not declare is
            /// refused without a prompt, and a required feature the device lacks keeps a store from offering the app.
            /// </summary>
            public void CheckManifest(ApkManifest manifest, ManifestExpectations expected)
            {
                if (manifest != null && manifest.IsRead)
                {
                    minSdk = manifest.MinSdk ?? 0;
                    targetSdk = manifest.TargetSdk ?? 0;
                    requiredFeatures = manifest.RequiredFeatures.ToArray();
                    optionalFeatures = manifest.OptionalFeatures.ToArray();
                    Debug.Log("[Companion.Build] Manifest: " + manifest.Describe());
                }
                manifestProblems = (expected ?? ManifestExpectations.None).Check(manifest).ToArray();
                if (manifestProblems.Length == 0) return;
                foreach (var problem in manifestProblems) Debug.LogError("[Companion.Build] Manifest: " + problem);
                result = "Failed";
                errors = errors.Concat(manifestProblems.Select(p => "Manifest: " + p)).ToArray();
            }

            /// <summary>
            /// Records which product-only native plug-ins the iOS build's Xcode project names, and fails the build when it
            /// names another product's, lacks its own, or lacks one every product carries (<see cref="ProductPlugins.CheckXcodeProject"/>).
            /// </summary>
            public void CheckProductPlugins(string xcodeProjectDir, CompanionProduct buildProduct)
            {
                var pbxproj = Path.Combine(xcodeProjectDir, "Unity-iPhone.xcodeproj", "project.pbxproj");
                if (!File.Exists(pbxproj))
                {
                    result = "Failed";
                    errors = errors.Concat(new[] { "No Xcode project at " + pbxproj + " to check for product-only plug-ins." }).ToArray();
                    return;
                }
                var text = File.ReadAllText(pbxproj);
                productPlugins = ProductPlugins.NamedIn(text);
                var problems = ProductPlugins.CheckXcodeProject(text, buildProduct);
                if (problems.Count == 0) return;
                result = "Failed";
                errors = errors.Concat(problems).ToArray();
            }

            /// <summary>
            /// Records an iPhone build's version, build number, oldest iOS and required device capabilities, and fails the
            /// build for each problem <see cref="IosProject.Check"/> finds in its Xcode project: Info.plist as the ARKit
            /// package left it, project.pbxproj as <see cref="IosProjectPatcher"/> did.
            /// </summary>
            public void CheckIosProject(BuildProfile profile, string xcodeProjectDir)
            {
                string plist = Path.Combine(xcodeProjectDir, "Info.plist");
                string pbxproj = Path.Combine(xcodeProjectDir, "Unity-iPhone.xcodeproj", "project.pbxproj");
                if (!File.Exists(plist) || !File.Exists(pbxproj))
                {
                    Fail("No Info.plist or Unity-iPhone.xcodeproj/project.pbxproj in " + xcodeProjectDir + " to check.");
                    return;
                }
                IosProject.Contents project;
                try
                {
                    project = IosProject.Read(File.ReadAllText(plist), File.ReadAllText(pbxproj));
                }
                catch (Exception e)
                {
                    Fail("Could not read " + plist + ": " + FirstLine(e.Message));
                    return;
                }
                version = project.Version;
                buildNumber = project.BuildNumber;
                minimumOs = project.LowestDeploymentTarget;
                requiredFeatures = project.RequiredCapabilities;
                foreach (string problem in IosProject.Check(project, profile.Product, development)) Fail(problem);
            }

            public void Read(BuildReport report, string location)
            {
                var summary = report.summary;
                result = summary.result.ToString();
                errorCount = summary.totalErrors;
                warningCount = summary.totalWarnings;
                errors = report.steps.SelectMany(s => s.messages)
                    .Where(m => m.type == LogType.Error || m.type == LogType.Exception || m.type == LogType.Assert)
                    .Select(m => FirstLine(m.content))
                    .Where(l => l.Length > 0)
                    .Distinct()
                    .Take(20)
                    .ToArray();

                artifact = location;
                if (File.Exists(location))
                {
                    sizeBytes = new FileInfo(location).Length;
                    sha256 = Sha256(location);
                }
                else if (Directory.Exists(location))
                {
                    sizeBytes = Directory.GetFiles(location, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                }
                if (summary.result == BuildResult.Succeeded && sizeBytes == 0)
                {
                    result = "Failed";
                    errors = errors.Concat(new[] { "Unity reported success but wrote nothing to " + location }).ToArray();
                }
            }

            public void Write(string outDir)
            {
                finishedUtc = DateTime.UtcNow.ToString("o");
                Directory.CreateDirectory(outDir);
                var stem = "companion-" + product + "-" + device;
                File.WriteAllText(Path.Combine(outDir, stem + ".build.json"), JsonUtility.ToJson(this, true));
            }

            static string Sha256(string path)
            {
                using (var stream = File.OpenRead(path))
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
            }
        }
    }

    /// <summary>Reads an APK (a zip) without unpacking it.</summary>
    public static class ApkContents
    {
        /// <summary>The APK's permissions, from the Android SDK's aapt2; empty when aapt2 is not found.</summary>
        public static IEnumerable<string> Permissions(string apkPath)
        {
            string output = RunAapt2("dump permissions \"" + apkPath + "\"", "permissions");
            if (output == null) return Enumerable.Empty<string>();
            return output.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.StartsWith("uses-permission", StringComparison.Ordinal))
                .Select(l => l.Replace("uses-permission: name=", string.Empty).Trim('\'', '"'))
                .ToArray();
        }

        /// <summary>The APK's manifest as <c>aapt2 dump badging</c> gives it; an unread one when aapt2 is not found.</summary>
        public static ApkManifest Manifest(string apkPath, bool includeMetadata = false) =>
            ApkManifest.ParseBadging(RunAapt2("dump badging " + (includeMetadata ? "--include-meta-data " : "") +
                                             "\"" + apkPath + "\"", "manifest") ?? string.Empty);

        /// <summary>The APK's whole manifest as <c>aapt2 dump xmltree</c> prints it; null when aapt2 is not found.</summary>
        public static string ManifestTree(string apkPath) =>
            RunAapt2("dump xmltree --file AndroidManifest.xml \"" + apkPath + "\"", "manifest");

        static string RunAapt2(string arguments, string what)
        {
            string aapt2 = FindAapt2();
            if (aapt2 == null) return null;
            try
            {
                var info = new ProcessStartInfo(aapt2, arguments)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using (var process = Process.Start(info))
                {
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit(60000);
                    return output;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Companion.Build] Could not read the APK's " + what + ": " + e.Message);
                return null;
            }
        }

        static string FindAapt2() => FindBuildTool(Aapt2FileName(Application.platform == RuntimePlatform.WindowsEditor));

        /// <summary>A file of the newest build tools in the Android SDK that Unity uses, or null.</summary>
        internal static string FindBuildTool(string name)
        {
            var sdk = UnityEditor.Android.AndroidExternalToolsSettings.sdkRootPath;
            if (string.IsNullOrEmpty(sdk)) return null;
            var tools = Path.Combine(sdk, "build-tools");
            if (!Directory.Exists(tools)) return null;
            return Directory.GetDirectories(tools)
                .OrderByDescending(d => d, StringComparer.Ordinal)
                .Select(d => Path.Combine(d, name))
                .FirstOrDefault(File.Exists);
        }

        /// <summary>aapt2's file name in the SDK's build tools: <c>aapt2.exe</c> on Windows, so the record lists the
        /// permissions there too.</summary>
        internal static string Aapt2FileName(bool windows) => windows ? "aapt2.exe" : "aapt2";

        /// <summary>
        /// Whether one of the APK's dex files (<c>classes.dex</c>, <c>classes2.dex</c>, ...) names the Java class
        /// <paramref name="className"/> (<c>com.example.Name</c>): its type descriptor, <c>Lcom/example/Name;</c>, is among
        /// the dex's strings, as it is for every class the dex defines.
        /// </summary>
        public static bool DexHasClass(string apkPath, string className)
        {
            byte[] descriptor = System.Text.Encoding.ASCII.GetBytes("L" + className.Replace('.', '/') + ";");
            using (var stream = File.OpenRead(apkPath))
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    string name = entry.FullName;
                    if (name.IndexOf('/') >= 0 || !name.StartsWith("classes", StringComparison.Ordinal) ||
                        !name.EndsWith(".dex", StringComparison.Ordinal))
                        continue;
                    using (var dex = entry.Open())
                    using (var bytes = new MemoryStream())
                    {
                        dex.CopyTo(bytes);
                        if (IndexOf(bytes.GetBuffer(), (int)bytes.Length, descriptor) >= 0) return true;
                    }
                }
            }
            return false;
        }

        internal static int IndexOf(byte[] data, int length, byte[] part)
        {
            for (int i = 0; i + part.Length <= length; i++)
            {
                int j = 0;
                while (j < part.Length && data[i + j] == part[j]) j++;
                if (j == part.Length) return i;
            }
            return -1;
        }

        public static bool HasEntryContaining(string apkPath, string text)
        {
            using (var stream = File.OpenRead(apkPath))
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read))
                return zip.Entries.Any(e => e.FullName.IndexOf(text, StringComparison.Ordinal) >= 0);
        }

        /// <summary>The text of the first entry whose name contains <paramref name="text"/>; null when there is none.</summary>
        public static string ReadEntryContaining(string apkPath, string text)
        {
            using (var stream = File.OpenRead(apkPath))
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read))
            {
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.IndexOf(text, StringComparison.Ordinal) >= 0);
                if (entry == null) return null;
                using (var reader = new StreamReader(entry.Open()))
                    return reader.ReadToEnd();
            }
        }
    }

    /// <summary>What each build is known to lack, for the build record and the report.</summary>
    public static class KnownGaps
    {
        public static IEnumerable<string> For(BuildProfile profile, bool development = false, string[] scenes = null)
        {
            if (scenes == null || scenes.Length == 0 || scenes[0] == BuildMatrix.MinimalScenePath(profile.Product))
                yield return "Minimal scene only: the rig and an info panel. The product's own scenes come from its session.";
            else
                yield return "Scenes from " + BuildMatrix.ProductSceneListPath(profile.Product) + ": " + string.Join(", ", scenes) + ".";
            yield return "Not run on a device.";
            switch (profile.Route)
            {
                case XrRoute.MetaOpenXR:
                    yield return development
                        ? "Meta XR Core SDK 209 is in this development build for XR Operator only; MRUK and the platform SDK are not."
                        : "No Meta XR SDK and no XR Operator (release build); MRUK and the platform SDK are not included.";
                    if (profile.Product == CompanionProduct.Scan)
                    {
                        yield return "Scan: Space Setup data (planes, volumes, room mesh) needs USE_SCENE, asked at start; empty until Space Setup is done.";
                        yield return "Scan: each keyframe carries the left eye's environment depth (hands removed), not yet checked on a device; the right passthrough camera is not captured.";
                        yield return "Scan: detections carry no thumbnail (thumbnailDataUrl null); the editor renders the selection instead.";
                    }
                    break;
                case XrRoute.KhronosOpenXR:
                    if (profile.Device == CompanionDevice.SteamFrame)
                    {
                        if (profile.Product == CompanionProduct.Compass)
                        {
                            yield return "Compass on Steam Frame requires a manual position, launch coordinates or a phone trail. No simulated position or automatic north. Verify controller input, text entry and tracking on Lepton.";
                            yield return "Compass uses an opaque VR view without camera passthrough, depth or hand tracking.";
                            break;
                        }
                        yield return "Steam Frame: Valve's Steam Frame Controller profile is not added; it comes in Valve's OpenXR Utilities package.";
                        yield return "Steam Frame: app passthrough is unverified and no hand inputs are declared.";
                        yield return "Steam Frame: not run on a device, and Valve's Lepton validation (its OpenXR Utilities package) is not run.";
                        if (profile.Product == CompanionProduct.Scan)
                            yield return "Scan on Steam Frame: poses only. No camera frames are read and nothing is uploaded; the poses stay on the device. Whether the Frame gives apps camera frames is not verified.";
                        break;
                    }
                    yield return "No passthrough: generic OpenXR has no PICO camera provider. PICO's SDK or a blend-mode feature is needed.";
                    yield return "No PICO controller profile: Khronos Simple, Oculus Touch and hand interaction only.";
                    break;
                case XrRoute.PicoIntegration:
                    yield return "PICO SDK licence forbids reproducing it; the APK ships PICO's compiled code. Owner to confirm.";
                    break;
                case XrRoute.AndroidXR:
                    yield return "Unity's Android XR camera feature has no image capture. Scan reads camera 0 through WebCamTexture " +
                                 "(Camera2) instead. Google documents no camera access for Android XR apps. A Companion-Scan probe " +
                                 "opened camera 0 with the ordinary CAMERA permission, in Home Space, with nobody wearing the glasses. " +
                                 "Nobody has checked it in a Full Space Unity app.";
                    yield return "Head pose from OpenXR: no permission. HAND_TRACKING is asked for once, after the start" +
                                 (profile.Product == CompanionProduct.Scan ? ", and scene understanding (coarse, fine) at start." : ".");
                    if (profile.Product == CompanionProduct.Scan)
                    {
                        yield return "Scan: keyframe intrinsics are a focal-length estimate (camera 0 reports no calibration), and the pose is the head's (no lens pose).";
                        yield return "Scan: each keyframe tries to carry Android XR's environment depth (left view); not yet checked on a device.";
                    }
                    yield return "Display: the build asks for the additive blend mode (see-through); without it the Aura opens the app as VR, with dimmed lenses.";
                    break;
                case XrRoute.ARCore:
                    yield return "Camera permission prompt comes from AR Foundation; no in-app explanation screen.";
                    if (profile.Product == CompanionProduct.Scan)
                    {
                        yield return "Scan: verify the Android back button on a device at the upload prompt, during sign-in and with the keyboard open.";
                        yield return "Scan: keyframes carry no depth; ARCore's depth image is read on the device only, to place tags.";
                    }
                    break;
                case XrRoute.ARKit:
                    yield return "Camera permission prompt comes from AR Foundation; no in-app explanation screen.";
                    if (profile.Product == CompanionProduct.Scan)
                    {
                        yield return "Scan: only an iPhone or iPad with LiDAR sends depth and a room mesh (ARKit's scene depth with each keyframe, its " +
                                     "scene reconstruction while a scan records), decided when the app starts from what ARKit says it supports; " +
                                     "the depth map is 4:3, so it goes only with a 4:3 camera image (with a 16:9 camera format every keyframe " +
                                     "goes without it, and its depthMissing says why); not yet checked on a device.";
                        yield return "Scan: an iPhone's thermal state goes with each keyframe on Android's scale (fair as light, serious as severe), " +
                                     "with no thermal headroom: iOS gives none.";
                    }
                    break;
                case XrRoute.None:
                    yield return "Desktop test build: no XR, unsigned, Mono.";
                    break;
            }
            if (profile.Target == UnityEditor.BuildTarget.iOS)
                yield return "Unity writes an Xcode project; tools/build-matrix.sh compiles it with xcodebuild.";
            // These clients use the OAuth device authorization grant and open the verification URL in a browser.
            // They do not redirect back into the app, so a shell name or custom return scheme is not required.
        }
    }
}
