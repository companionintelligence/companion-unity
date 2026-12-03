using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.XR.ARKit;

namespace Companion.Build.Tests
{
    /// <summary>
    /// The iPhone builds' oldest iOS, version, build number and ARKit, and the build record's check of the Xcode project
    /// Unity writes, on an Info.plist and a project.pbxproj made here as Unity and the ARKit package write them (review
    /// 2026-12-02, U-16: every iPhone build said iOS 16.0, build 0, no "arkit", and had no ARKit plug-in). The build number's
    /// git commands run for real where git is (a repository made here), and a command that hangs is ended.
    /// </summary>
    public class IosProjectTests
    {
        const string ScanCamera = "Companion Scan uses the camera to capture the room you scan and send it to your Scan server.";
        const string ArkitSettingsPath = "Assets/XR/Settings/ARKitSettings.asset";

        /// <summary>An Info.plist as Unity writes it, with the keys the check reads.</summary>
        static string InfoPlist(string version = "0.1.0", string build = "412", bool arkit = true, bool arbitraryLoads = false,
                                string camera = ScanCamera)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
            sb.Append("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n");
            sb.Append("<plist version=\"1.0\">\n<dict>\n");
            sb.Append("  <key>CFBundleDisplayName</key>\n  <string>Companion Scan</string>\n");
            sb.Append("  <key>CFBundleShortVersionString</key>\n  <string>").Append(version).Append("</string>\n");
            sb.Append("  <key>CFBundleVersion</key>\n  <string>").Append(build).Append("</string>\n");
            sb.Append("  <key>LSRequiresIPhoneOS</key>\n  <true/>\n");
            if (camera != null) sb.Append("  <key>NSCameraUsageDescription</key>\n  <string>").Append(camera).Append("</string>\n");
            if (arbitraryLoads)
                sb.Append("  <key>NSAppTransportSecurity</key>\n  <dict>\n    <key>NSAllowsArbitraryLoads</key>\n    <true/>\n  </dict>\n");
            sb.Append("  <key>UIApplicationSceneManifest</key>\n  <dict>\n    <key>UIApplicationSupportsMultipleScenes</key>\n    <false/>\n  </dict>\n");
            sb.Append("  <key>UIRequiredDeviceCapabilities</key>\n  <array>\n    <string>arm64</string>\n    <string>metal</string>\n");
            if (arkit) sb.Append("    <string>arkit</string>\n");
            sb.Append("  </array>\n</dict>\n</plist>\n");
            return sb.ToString();
        }

        /// <summary>
        /// The lines of a project.pbxproj the check reads, as Unity 6000.6.10f1 wrote them on 2026-12-02: the app's targets
        /// at the Player Settings' iOS, GameAssembly's at 15.0, and IL2CPP's compile step in its build script.
        /// </summary>
        static string Pbxproj(string appTarget = "16.0", bool arkitPlugin = true, bool il2cppStep = true)
        {
            var sb = new StringBuilder();
            sb.Append("// !$*UTF8*$!\n{\n");
            if (arkitPlugin)
                sb.Append("\t\t4C1A2B3D5E6F708192A3B4C5 /* libUnityARKit.a in Frameworks */ = {isa = PBXBuildFile; fileRef = 5D2B3C4E6F708192A3B4C5D6 /* libUnityARKit.a */; };\n");
            sb.Append("\t\t\t\tIPHONEOS_DEPLOYMENT_TARGET = ").Append(appTarget).Append(";\n");
            sb.Append("\t\t\t\tIPHONEOS_DEPLOYMENT_TARGET = ").Append(appTarget).Append(";\n");
            sb.Append("\t\t\t\tIPHONEOS_DEPLOYMENT_TARGET = 15.0;\n");
            if (il2cppStep)
                sb.Append("\t\t\tshellScript = \"IL2CPP=\\\"$IL2CPP_DIR/il2cpp\\\"\\n\\nARGS=(\\n    --compile-cpp\\n    --platform=iOS\\n" +
                          "    --baselib-directory=\\\"Libraries\\\"\\n    --configuration=\\\"$IL2CPP_CONFIG\\\"\\n    )\\n\\n" +
                          "\\\"$IL2CPP\\\" \\\"${ARGS[@]}\\\"\\n\";\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        /// <summary>The project.pbxproj above as <see cref="IosProjectPatcher"/> leaves it.</summary>
        static string Patched(string pbxproj)
        {
            string patched = IosProject.Patch(pbxproj, IosProject.MinimumVersion, out string error);
            Assert.IsNull(error, error);
            return patched;
        }

        [Test]
        public void TheIphoneScriptingDefines_KeepTheArkitLoaderOn()
        {
            // Without it the ARKit package's build steps are not compiled in batch mode, where every build runs.
            string[] defines = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.iOS).Split(';');
            CollectionAssert.Contains(defines, IosProject.ArkitLoaderDefine);
            CollectionAssert.DoesNotContain(PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Android).Split(';'),
                                            IosProject.ArkitLoaderDefine, "Android builds have no ARKit");
        }

        [Test]
        public void OnlyScan_RequiresArkit()
        {
            Assert.IsTrue(IosProject.RequiresArkit(CompanionProduct.Scan), "a phone without AR tracking scans no camera frames");
            Assert.IsFalse(IosProject.RequiresArkit(CompanionProduct.Compass), "Compass drops to 3DoF");
            Assert.IsFalse(IosProject.RequiresArkit(CompanionProduct.Avatar), "the avatar drops to 3DoF");
        }

        [Test]
        public void TheOldestIos_Is17()
        {
            Assert.AreEqual("17.0", IosProject.MinimumVersion);
            Assert.Less(IosProject.CompareVersions("16.0", IosProject.MinimumVersion), 0);
            Assert.AreEqual(0, IosProject.CompareVersions("17", "17.0"));
            Assert.Greater(IosProject.CompareVersions("17.10", "17.4"), 0, "number by number, not as text");
        }

        [TestCase("0.1.0", true)]
        [TestCase("7", true)]
        [TestCase("1.2.3", true)]
        [TestCase(" 412 ", true)]
        [TestCase("0", false)]
        [TestCase("0.0.0", false)]
        [TestCase("1.2.3.4", false)]
        [TestCase("1.0b", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void AVersionOrBuildNumber_IsOneToThreeNumbers_NotZero(string value, bool taken)
        {
            Assert.AreEqual(taken, IosProject.IsVersion(value));
        }

        [Test]
        public void TheBuildNumber_IsTheVariable_ElseTheCommitCount()
        {
            Assert.IsTrue(IosProject.TryBuildNumber(" 57 ", () => "900", false, out string number, out string error, out string warning));
            Assert.AreEqual("57", number, "the builder's environment decides");
            Assert.IsNull(error);
            Assert.IsNull(warning);

            Assert.IsTrue(IosProject.TryBuildNumber(null, () => "412\n", false, out number, out error, out warning));
            Assert.AreEqual("412", number, "else the commit count, which grows with every commit");
            Assert.IsNull(warning);

            Assert.IsFalse(IosProject.TryBuildNumber("0", () => "412", true, out number, out error, out warning), "0 is the number this replaces");
            StringAssert.Contains(IosProject.BuildNumberVariable, error);
            Assert.IsFalse(IosProject.TryBuildNumber("build 7", () => "412", true, out number, out error, out warning));
        }

        [Test]
        public void WithoutTheVariableOrACommitCount_ADevelopmentBuildIsOne_AndAReleaseBuildStops()
        {
            // No git, a shallow clone (CI's checkout at its default depth), or git refusing a checkout another user owns (a
            // build container). Until 2026-12-03 each was quietly number 1, which App Store Connect takes once per version.
            foreach (Func<string> count in new Func<string>[] { () => null, () => "0", () => "fatal: not a git repository", null })
            {
                Assert.IsTrue(IosProject.TryBuildNumber("", count, development: true, out string number, out string error, out string warning));
                Assert.AreEqual("1", number, "a development build still builds, never as 0");
                Assert.IsNull(error);
                StringAssert.Contains(IosProject.BuildNumberVariable, warning, "the log says how to give it a number");

                Assert.IsFalse(IosProject.TryBuildNumber(null, count, development: false, out number, out error, out warning));
                Assert.IsNull(number);
                StringAssert.Contains(IosProject.BuildNumberVariable, error);
                StringAssert.Contains(CLI.BuildNumberArgument, error);
            }
        }

        [Test]
        public void TheVersion_IsCheckedFirst_ThenTheNumberChosen()
        {
            Assert.IsTrue(IosProject.TryVersionAndNumber("0.1.0", "7", () => "412", false, out string number, out string error, out string warning));
            Assert.AreEqual("7", number);
            bool counted = false;
            Assert.IsFalse(IosProject.TryVersionAndNumber("0", null, () => { counted = true; return "412"; }, false,
                                                          out number, out error, out warning));
            StringAssert.Contains("Player Settings' version is \"0\"", error);
            Assert.IsFalse(counted, "no git runs for a build that stops anyway");
            Assert.IsFalse(IosProject.TryVersionAndNumber("0.1.0", null, () => null, false, out number, out error, out warning));
            StringAssert.Contains(IosProject.BuildNumberVariable, error, "a release build with no number stops");
        }

        [Test]
        public void TheBuildNumberArgument_StandsForTheVariable_WhichIsPutBackAfterTheBuild()
        {
            var set = new List<string>();
            CLI.ApplyBuildNumberArgument(new[] { "-product", "scan", "-buildnumber", " 412 " }, (name, value) => set.Add(name + "=" + value));
            CollectionAssert.AreEqual(new[] { IosProject.BuildNumberVariable + "=412" }, set, "CI passes the count so");
            CLI.ApplyBuildNumberArgument(new[] { "-product", "scan", "-device", "ios" }, (name, value) => set.Add(name + "=" + value));
            CLI.ApplyBuildNumberArgument(null, (name, value) => set.Add(name + "=" + value));
            Assert.AreEqual(1, set.Count, "no argument leaves the variable as the environment has it");

            // The run sets the variable for the avatar's own iOS step; the next build in the same editor gets its own number.
            string name = IosProject.BuildNumberVariable;
            string outside = Environment.GetEnvironmentVariable(name);
            try
            {
                Environment.SetEnvironmentVariable(name, "57");
                var before = new VariableSnapshot(name);
                Environment.SetEnvironmentVariable(name, "412");
                before.Restore();
                Assert.AreEqual("57", Environment.GetEnvironmentVariable(name));

                Environment.SetEnvironmentVariable(name, null);
                before = new VariableSnapshot(name);
                Environment.SetEnvironmentVariable(name, "412");
                before.Restore();
                Assert.IsNull(Environment.GetEnvironmentVariable(name), "unset before, unset after");
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, outside);
            }
        }

        [Test]
        public void AGitCommandThatHangs_IsEnded_AndCannotHangTheBuild()
        {
            if (!File.Exists("/bin/sleep")) Assert.Ignore("needs /bin/sleep (macOS or Linux)");
            var clock = Stopwatch.StartNew();

            Assert.IsNull(IosProject.Run("/bin/sleep", "30", Path.GetTempPath(), 300, out string problem));

            Assert.Less(clock.Elapsed.TotalSeconds, 5, "the limit holds: the output is not read to its end before it");
            StringAssert.Contains("did not finish in 0.3 s", problem);
        }

        [Test]
        public void ACommandThatFails_SaysWhy()
        {
            if (!File.Exists("/bin/sh")) Assert.Ignore("needs /bin/sh (macOS or Linux)");
            string temp = Path.GetTempPath();

            Assert.IsNull(IosProject.Run("/bin/sh", "-c \"echo 'fatal: detected dubious ownership' >&2; exit 128\"", temp, 5000, out string problem));
            StringAssert.Contains("exited with 128: fatal: detected dubious ownership", problem);
            Assert.AreEqual("412\n", IosProject.Run("/bin/sh", "-c \"echo 412\"", temp, 5000, out problem));
            Assert.IsNull(problem);
            Assert.IsNull(IosProject.Run("/nonexistent/git", "--version", temp, 5000, out problem));
            StringAssert.Contains("could not run", problem);
        }

        [Test]
        public void TheCommitCount_IsAFullClonesCount_AndNoneInAShallowClone()
        {
            string work = Path.Combine(Path.GetTempPath(), "companion-build-git-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                string full = Path.Combine(work, "full");
                if (IosProject.Run("git", "init -q \"" + full + "\"", work, 20000, out string problem) == null) Assert.Ignore("no git here: " + problem);
                // Whatever the person's own git settings say: no hooks (theirs, or none at all), no signing.
                const string own = "-c core.hooksPath=/dev/null ";
                for (int i = 1; i <= 3; i++)
                {
                    Assert.IsNotNull(IosProject.Run("git", own + "-c user.name=Test -c user.email=test@example.invalid -c commit.gpgsign=false " +
                                                           "commit -q --no-verify --allow-empty -m c" + i, full, 20000, out problem), problem);
                }
                Assert.AreEqual("3", IosProject.CommitCount(full, out problem), problem);
                Assert.IsNull(problem);

                // The last commit only, as actions/checkout fetches by default: every build of it would count 1.
                string shallow = Path.Combine(work, "shallow");
                Assert.IsNotNull(IosProject.Run("git", own + "clone -q --depth 1 \"file://" + full + "\" \"" + shallow + "\"", work, 20000, out problem), problem);
                Assert.IsNull(IosProject.CommitCount(shallow, out problem));
                StringAssert.Contains("shallow clone", problem);

                Assert.IsNull(IosProject.CommitCount(work, out problem), "not a checkout");
                StringAssert.Contains("exited with", problem);
            }
            finally
            {
                try { Directory.Delete(work, true); }
                catch (Exception) { } // git's read-only objects, on a system that will not delete them
            }
        }

        [Test]
        public void AnIphoneBuild_NeedsAnEditorThatCompiledTheArkitSteps()
        {
            string problem = IosProject.PreflightProblem(BuildTarget.iOS, stepsCompiled: false);
            StringAssert.Contains("-buildTarget iOS", problem);
            StringAssert.Contains(IosProject.ArkitLoaderDefine, problem);
            Assert.IsNull(IosProject.PreflightProblem(BuildTarget.iOS, stepsCompiled: true));
            Assert.IsNull(IosProject.PreflightProblem(BuildTarget.Android, stepsCompiled: false), "other targets build without ARKit");
            Assert.IsNull(IosProject.PreflightProblem(BuildTarget.StandaloneOSX, stepsCompiled: false));
        }

        [TestCase(CompanionProduct.Scan, ARKitSettings.Requirement.Required)]
        [TestCase(CompanionProduct.Compass, ARKitSettings.Requirement.Optional)]
        [TestCase(CompanionProduct.Avatar, ARKitSettings.Requirement.Optional)]
        public void TheArkitSetting_IsRequiredForScan_AndOptionalForTheOthers(CompanionProduct product, ARKitSettings.Requirement wanted)
        {
            // The ARKit package's post-build step writes "arkit" into Info.plist from this setting.
            ARKitSettings settings = ARKitSettings.GetOrCreateSettings();
            ARKitSettings.Requirement before = settings.requirement;
            bool wasDirty = EditorUtility.IsDirty(settings);
            try
            {
                var log = new StringBuilder();
                XrConfigurator.SetArkitRequirement(BuildMatrix.Get(product, CompanionDevice.IPhone), log);
                Assert.AreEqual(wanted, settings.requirement);
                StringAssert.Contains("ARKit " + wanted, log.ToString(), "the build record's xrSetup says so");
                // The build's SettingsSnapshot puts the asset back afterwards.
                Assert.AreEqual(ArkitSettingsPath, AssetDatabase.GetAssetPath(settings));
            }
            finally
            {
                // As the build's SettingsSnapshot does for Assets/XR, so the committed asset is never written here.
                settings.requirement = before;
                if (!wasDirty) EditorUtility.ClearDirty(settings);
            }
        }

        [Test]
        public void TheSnapshot_CoversWhatAnIphoneBuildChanges()
        {
            // The ARKit requirement (XrConfigurator), and in Player Settings the build number and the iOS minimum.
            Assert.IsTrue(SettingsSnapshot.Covers(ArkitSettingsPath));
            Assert.IsTrue(SettingsSnapshot.Covers("ProjectSettings/ProjectSettings.asset"));
            Assert.IsTrue(SettingsSnapshot.Covers(@"Assets\Settings\Mobile_RPAsset.asset"));
            Assert.IsFalse(SettingsSnapshot.Covers("Assets/XRay/a.asset"));
            Assert.IsFalse(SettingsSnapshot.Covers("ProjectSettings/EditorBuildSettings.asset"));
            Assert.IsFalse(SettingsSnapshot.Covers(null));
        }

        [Test]
        public void ThePatch_BuildsEveryTarget_AndIl2cpp_For17()
        {
            string patched = Patched(Pbxproj());
            StringAssert.DoesNotContain("IPHONEOS_DEPLOYMENT_TARGET = 16.0;", patched);
            StringAssert.DoesNotContain("IPHONEOS_DEPLOYMENT_TARGET = 15.0;", patched, "GameAssembly's too");
            Assert.AreEqual(3, patched.Split('\n').Count(l => l.Contains("IPHONEOS_DEPLOYMENT_TARGET = 17.0;")));
            // IL2CPP compiled the player's C++ for iOS 11.0 whatever the project said: libc++ warned on each file.
            StringAssert.Contains(@"ARGS=(\n    --compile-cpp\n    --compiler-flags=\""-mios-version-min=17.0\""\n    --platform=iOS\n", patched);

            Assert.AreEqual(patched, Patched(patched), "a second patch changes nothing");
            StringAssert.Contains("IPHONEOS_DEPLOYMENT_TARGET = 18.0;", Patched(Pbxproj(appTarget: "18.0")), "a newer target stays");
        }

        [Test]
        public void ThePatch_RefusesAProjectWithoutIl2cppsStep()
        {
            Assert.IsNull(IosProject.Patch(Pbxproj(il2cppStep: false), IosProject.MinimumVersion, out string error));
            StringAssert.Contains("--compile-cpp", error);
            Assert.IsNull(IosProject.Patch("", IosProject.MinimumVersion, out error));
        }

        [Test]
        public void AScanProject_AsTheBuilderLeavesIt_HasNothingWrong()
        {
            IosProject.Contents project = IosProject.Read(InfoPlist(), Patched(Pbxproj()));
            CollectionAssert.IsEmpty(IosProject.Check(project, CompanionProduct.Scan, development: false));
            Assert.AreEqual("0.1.0", project.Version);
            Assert.AreEqual("412", project.BuildNumber);
            Assert.AreEqual(ScanCamera, project.CameraText);
            CollectionAssert.AreEqual(new[] { "arm64", "metal", "arkit" }, project.RequiredCapabilities);
            Assert.AreEqual("17.0", project.LowestDeploymentTarget);
            Assert.AreEqual("17.0", project.Il2CppMinimum);
            Assert.IsTrue(project.HasArkitPlugin);
            Assert.IsFalse(project.ArbitraryLoads);
        }

        [Test]
        public void AScanProject_AsBuiltOn20261202_FailsOnEachGap()
        {
            // Version 0.1.0 build 0, no "arkit", iOS 16.0 and GameAssembly 15.0, IL2CPP at 11.0, and no ARKit plug-in.
            IosProject.Contents project = IosProject.Read(InfoPlist(build: "0", arkit: false), Pbxproj(arkitPlugin: false));
            var problems = IosProject.Check(project, CompanionProduct.Scan, development: false);
            Assert.AreEqual(5, problems.Count, string.Join("\n", problems));
            Assert.IsTrue(problems.Any(p => p.Contains("no arkit")), "arkit");
            Assert.IsTrue(problems.Any(p => p.Contains("CFBundleVersion is \"0\"")), "build number");
            Assert.IsTrue(problems.Any(p => p.Contains("iOS 16.0, 15.0, older than 17.0")), "deployment targets");
            Assert.IsTrue(problems.Any(p => p.Contains("-mios-version-min")), "IL2CPP");
            Assert.IsTrue(problems.Any(p => p.Contains(IosProject.ArkitPlugin)), "the ARKit plug-in");
            Assert.AreEqual("15.0", project.LowestDeploymentTarget);
        }

        [Test]
        public void EveryProduct_NeedsTheCameraText()
        {
            foreach (var product in new[] { CompanionProduct.Scan, CompanionProduct.Compass, CompanionProduct.Avatar })
            {
                var project = IosProject.Read(InfoPlist(camera: null, arkit: product == CompanionProduct.Scan), Patched(Pbxproj()));
                var problem = IosProject.Check(project, product, development: false).Single();
                StringAssert.Contains("NSCameraUsageDescription", problem, product.ToString());
            }
        }

        [TestCase(CompanionProduct.Compass)]
        [TestCase(CompanionProduct.Avatar)]
        public void AProductThatDoesWithoutArkit_DoesNotAskForIt(CompanionProduct product)
        {
            string pbxproj = Patched(Pbxproj());
            CollectionAssert.IsEmpty(IosProject.Check(IosProject.Read(InfoPlist(arkit: false), pbxproj), product, false));
            var problem = IosProject.Check(IosProject.Read(InfoPlist(arkit: true), pbxproj), product, false).Single();
            StringAssert.Contains("asks for arkit", problem);
            // Its ARKit plug-in is still in: AR Foundation tracks with ARKit wherever there is one.
            StringAssert.Contains(IosProject.ArkitPlugin,
                                  IosProject.Check(IosProject.Read(InfoPlist(arkit: false), Patched(Pbxproj(arkitPlugin: false))), product, false).Single());
        }

        [Test]
        public void AReleaseBuild_MayNotSendPlainHttpAnywhere_ADevelopmentBuildMay()
        {
            var project = IosProject.Read(InfoPlist(arbitraryLoads: true), Patched(Pbxproj()));
            Assert.IsTrue(project.ArbitraryLoads);
            StringAssert.Contains("NSAllowsArbitraryLoads", IosProject.Check(project, CompanionProduct.Scan, development: false).Single());
            CollectionAssert.IsEmpty(IosProject.Check(project, CompanionProduct.Scan, development: true),
                                     "development builds may use plain http (Allow downloads over HTTP: development builds only)");
        }

        [Test]
        public void TheRecord_ReadsTheXcodeProject_AndFailsTheBuildForWhatIsWrong()
        {
            var profile = BuildMatrix.Get(CompanionProduct.Scan, CompanionDevice.IPhone);
            string good = XcodeProject(InfoPlist(), Patched(Pbxproj()));
            string old = XcodeProject(InfoPlist(build: "0", arkit: false), Pbxproj(arkitPlugin: false));
            string empty = Path.Combine(Path.GetTempPath(), "companion-scan-ios-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(empty);
            try
            {
                var record = new CLI.BuildRecord(profile, false) { result = "Succeeded" };
                record.CheckIosProject(profile, good);
                Assert.AreEqual("Succeeded", record.result, string.Join("\n", record.errors));
                Assert.AreEqual("0.1.0", record.version);
                Assert.AreEqual("412", record.buildNumber);
                Assert.AreEqual("17.0", record.minimumOs);
                CollectionAssert.Contains(record.requiredFeatures, "arkit");

                var before = new CLI.BuildRecord(profile, false) { result = "Succeeded" };
                before.CheckIosProject(profile, old);
                Assert.AreEqual("Failed", before.result);
                Assert.AreEqual(5, before.errors.Length, string.Join("\n", before.errors));
                Assert.AreEqual("0", before.buildNumber);

                var none = new CLI.BuildRecord(profile, false) { result = "Succeeded" };
                none.CheckIosProject(profile, empty);
                Assert.AreEqual("Failed", none.result);
                StringAssert.StartsWith("No Info.plist", none.errors.Single());
            }
            finally
            {
                Directory.Delete(good, true);
                Directory.Delete(old, true);
                Directory.Delete(empty, true);
            }
        }

        [Test]
        public void ThePatcher_WritesTheProject_AndFailsTheBuildWhenItCannot()
        {
            string fine = XcodeProject(InfoPlist(), Pbxproj());
            string odd = XcodeProject(InfoPlist(), Pbxproj(il2cppStep: false));
            BuildContext.PostBuildProblems.Clear();
            try
            {
                Assert.IsTrue(IosProjectPatcher.Apply(fine));
                string text = File.ReadAllText(Path.Combine(fine, "Unity-iPhone.xcodeproj", "project.pbxproj"));
                Assert.AreEqual("17.0", IosProject.Read(InfoPlist(), text).LowestDeploymentTarget);
                CollectionAssert.IsEmpty(BuildContext.PostBuildProblems);

                UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("Could not build"));
                Assert.IsFalse(IosProjectPatcher.Apply(odd));
                StringAssert.Contains("--compile-cpp", BuildContext.PostBuildProblems.Single(), "the build record fails the build for it");
                Assert.IsFalse(IosProjectPatcher.Apply(Path.Combine(odd, "nothing here")), "no project: the record says so");
            }
            finally
            {
                BuildContext.PostBuildProblems.Clear();
                Directory.Delete(fine, true);
                Directory.Delete(odd, true);
            }
        }

        /// <summary>A folder as Unity leaves an Xcode project, with the given Info.plist and project.pbxproj.</summary>
        static string XcodeProject(string infoPlist, string pbxproj)
        {
            string root = Path.Combine(Path.GetTempPath(), "companion-scan-ios-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Unity-iPhone.xcodeproj"));
            File.WriteAllText(Path.Combine(root, "Info.plist"), infoPlist);
            File.WriteAllText(Path.Combine(root, "Unity-iPhone.xcodeproj", "project.pbxproj"), pbxproj);
            return root;
        }
    }
}
