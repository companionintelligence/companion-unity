using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using Companion.Core.Devices;
using NUnit.Framework;

namespace Companion.Build.Tests
{
    /// <summary>What a release needs beyond the project: its version, the key that signs it, and an app bundle for Google Play.</summary>
    public class AndroidReleaseTests
    {
        const string Password = "not a real password";

        static Dictionary<string, string> Key() => new Dictionary<string, string>
        {
            { ReleaseOptions.KeystoreVariable, "/keys/release key.jks" },
            { ReleaseOptions.KeystorePasswordVariable, Password },
            { ReleaseOptions.KeyAliasVariable, "upload" },
        };

        static string Refusal(Dictionary<string, string> environment, CompanionDevice device, params string[] args) =>
            Parse(environment, device, args, out _);

        static string Parse(Dictionary<string, string> environment, CompanionDevice device, string[] args, out ReleaseOptions options,
                            string projectVersion = ReleaseOptions.ProjectVersion, int projectCode = ReleaseOptions.ProjectVersionCode)
        {
            bool ok = ReleaseOptions.TryParse(args, name => environment.TryGetValue(name, out string value) ? value : null, path => path.StartsWith("/keys/"),
                                              BuildMatrix.Create(CompanionProduct.Compass, device, XrRoute.KhronosOpenXR), args.Contains("-development"), projectVersion, projectCode,
                                              out options, out string error);
            Assert.AreEqual(ok, error == null);
            return error;
        }

        static ReleaseOptions Options(params string[] args)
        {
            string error = Parse(Key(), CompanionDevice.AndroidPhone, args, out var options);
            Assert.IsNull(error);
            return options;
        }

        [Test]
        public void AReleaseBuildForAndroid_WithoutAKey_IsRefused_AndSaysWhatIsMissing()
        {
            foreach (var device in new[] { CompanionDevice.Quest3, CompanionDevice.Pico4Pro, CompanionDevice.XrealAura, CompanionDevice.SteamFrame, CompanionDevice.AndroidPhone })
            {
                string all = Refusal(new Dictionary<string, string>(), device, "-versionName", "0.2.4", "-versionCode", "32");
                StringAssert.Contains(ReleaseOptions.KeystoreVariable + ", " + ReleaseOptions.KeystorePasswordVariable + ", " + ReleaseOptions.KeyAliasVariable, all);
                StringAssert.Contains(ReleaseOptions.DebugSigningArgument, all);
            }
            var noAlias = Key();
            noAlias[ReleaseOptions.KeyAliasVariable] = " ";
            string one = Refusal(noAlias, CompanionDevice.Quest3);
            StringAssert.Contains("Missing from the environment: " + ReleaseOptions.KeyAliasVariable + ".", one);
            StringAssert.DoesNotContain(Password, one);

            var gone = Key();
            gone[ReleaseOptions.KeystoreVariable] = "/elsewhere/release.jks";
            StringAssert.Contains("names no file: /elsewhere/release.jks", Refusal(gone, CompanionDevice.Quest3));
        }

        [Test]
        public void TheDebugKey_SignsOnlyADevelopmentBuild_OrOneThatAsksForIt()
        {
            var nothing = new Dictionary<string, string>();
            Assert.IsNull(Refusal(nothing, CompanionDevice.Quest3, "-development"));
            Assert.IsNull(Refusal(nothing, CompanionDevice.Quest3, "-debugsigning"));
            Assert.IsNull(Refusal(nothing, CompanionDevice.IPhone), "Xcode signs an iPhone build");
            Assert.IsNull(Refusal(nothing, CompanionDevice.MacOS));
            // Also with the key at hand: a development build must replace the last one on a tester's device.
            Parse(Key(), CompanionDevice.Quest3, new[] { "-development" }, out var development);
            Assert.IsNull(development.Keystore);
            Parse(Key(), CompanionDevice.Quest3, new[] { "-debugSigning" }, out var test);
            Assert.IsNull(test.Keystore);
        }

        [Test]
        public void ASignedRelease_NeedsItsOwnVersion()
        {
            string settings = File.ReadAllText("ProjectSettings/ProjectSettings.asset");
            Assert.AreEqual(ReleaseOptions.ProjectVersion, Regex.Match(settings, @"^  bundleVersion: (\S+)", RegexOptions.Multiline).Groups[1].Value);
            Assert.AreEqual(ReleaseOptions.ProjectVersionCode.ToString(), Regex.Match(settings, @"^  AndroidBundleVersionCode: (\d+)", RegexOptions.Multiline).Groups[1].Value);

            StringAssert.Contains("add -versionName and -versionCode.", Refusal(Key(), CompanionDevice.Quest3));
            StringAssert.Contains("add -versionCode.", Refusal(Key(), CompanionDevice.Quest3, "-versionName", "0.2.4"));
            StringAssert.Contains("add -versionName.", Refusal(Key(), CompanionDevice.Quest3, "-versionCode", "32"));
            var options = Options("-versionName", "0.2.4", "-versionCode", "32");
            Assert.AreEqual("0.2.4", options.VersionName);
            Assert.AreEqual(32, options.VersionCode);
            Assert.AreEqual("/keys/release key.jks", options.Keystore);
            // Compass's release script sets the numbers in the project itself.
            Assert.IsNull(Parse(Key(), CompanionDevice.Quest3, new string[0], out var staged, "0.2.4", 32));
            Assert.IsNull(staged.VersionCode);
        }

        [Test]
        public void TheVersionOptions_RefuseWhatAStoreWould()
        {
            var nothing = new Dictionary<string, string>();
            foreach (string name in new[] { "1.0-beta", "v1", "0", "1.2.3.4" })
                StringAssert.Contains("-versionName is", Refusal(nothing, CompanionDevice.Quest3, "-debugSigning", "-versionName", name));
            foreach (string code in new[] { "0", "2100000001", "1.5", "x" })
                StringAssert.Contains("-versionCode is", Refusal(nothing, CompanionDevice.Quest3, "-debugSigning", "-versionCode", code));
            StringAssert.Contains("-versionCode needs a value", Refusal(nothing, CompanionDevice.Quest3, "-versionCode"));
            StringAssert.Contains("-versionName needs a value", Refusal(nothing, CompanionDevice.Quest3, "-versionName", "-debugSigning"));
            StringAssert.Contains("-buildNumber", Refusal(nothing, CompanionDevice.IPhone, "-versionCode", "7"));
            Assert.IsNull(Refusal(nothing, CompanionDevice.IPhone, "-versionName", "0.2.4", "-buildNumber", "412"));

            // A code that was given counts as it is, on the PICO route too.
            var pico = BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.Pico4Pro, XrRoute.PicoIntegration);
            Assert.AreEqual(2, PlayerConfigurator.AndroidVersionCode(pico, 1, 2));
        }

        [Test]
        public void AnAppBundle_IsForGooglePlaysDevices()
        {
            var nothing = new Dictionary<string, string>();
            foreach (var device in new[] { CompanionDevice.AndroidPhone, CompanionDevice.XrealAura })
            {
                Assert.IsNull(Parse(nothing, device, new[] { "-debugSigning", "-appBundle" }, out var options));
                Assert.IsTrue(options.AppBundle);
            }
            foreach (var device in new[] { CompanionDevice.Quest3, CompanionDevice.Pico4Pro, CompanionDevice.SteamFrame, CompanionDevice.IPhone, CompanionDevice.MacOS })
                StringAssert.Contains("Google Play", Refusal(nothing, device, "-debugSigning", "-appBundle"));
        }

        [Test]
        public void TheSigningTools_GetTheNamesOfTheVariables_NeverAPassword()
        {
            var options = Options("-versionName", "0.2.4", "-versionCode", "32");
            string apk = AndroidSigner.ApkArguments("/sdk/lib/apksigner.jar", "/out/my app.apk", options);
            Assert.AreEqual("-jar \"/sdk/lib/apksigner.jar\" sign --ks \"/keys/release key.jks\" --ks-key-alias \"upload\" " +
                            "--ks-pass env:COMPANION_ANDROID_KEYSTORE_PASSWORD --v2-signing-enabled true --v4-signing-enabled false \"/out/my app.apk\"", apk);
            Assert.AreEqual("-keystore \"/keys/release key.jks\" -storepass:env COMPANION_ANDROID_KEYSTORE_PASSWORD \"/out/my app.aab\" \"upload\"",
                            AndroidSigner.BundleArguments("/out/my app.aab", options));

            var own = Key();
            own[ReleaseOptions.KeyPasswordVariable] = "another one";
            Parse(own, CompanionDevice.Quest3, new[] { "-versionName", "0.2.4", "-versionCode", "32" }, out options);
            StringAssert.Contains(" --key-pass env:COMPANION_ANDROID_KEY_PASSWORD ", AndroidSigner.ApkArguments("a.jar", "a.apk", options));
            StringAssert.Contains(" -keypass:env COMPANION_ANDROID_KEY_PASSWORD ", AndroidSigner.BundleArguments("a.aab", options));
            foreach (string text in new[] { AndroidSigner.ApkArguments("a.jar", "a.apk", options), AndroidSigner.BundleArguments("a.aab", options), options.Describe() })
            {
                StringAssert.DoesNotContain(Password, text);
                StringAssert.DoesNotContain("another one", text);
            }
        }

        // Answers in the form that apksigner 36.0.0 and the JDK's keytool give, shortened, with made-up digests.
        const string DebugSigner = "Signer #1 certificate DN: C=US, O=Android, CN=Android Debug\n" +
                                   "Signer #1 certificate SHA-256 digest: 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\n" +
                                   "Signer #1 certificate SHA-1 digest: 0011223344556677889900112233445566778899\n" +
                                   "Signer #1 public key SHA-256 digest: 89abcdef0123456789abcdef0123456789abcdef0123456789abcdef01234567\n";
        const string BundleSigner = "Signer #1:\r\n\r\nCertificate #1:\r\nOwner: CN=Upload\r\nIssuer: CN=Upload\r\nCertificate fingerprints:\r\n" +
                                    "\t SHA1: 99:88:77:66:55:44:33:22:11:00:99:88:77:66:55:44:33:22:11:00\r\n" +
                                    "\t SHA256: FE:DC:BA:98:76:54:32:10:FE:DC:BA:98:76:54:32:10:FE:DC:BA:98:76:54:32:10:FE:DC:BA:98:76:54:32:10\r\n";

        [Test]
        public void TheRecord_HoldsWhoSigned_AndFailsAReleaseThatOnlyLooksSigned()
        {
            var phone = BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.AndroidPhone, XrRoute.KhronosOpenXR);
            var signed = new CLI.BuildRecord(phone, false) { result = "Succeeded" };
            signed.CheckSigner(AndroidSigner.ParseCertificate(BundleSigner, out string owner), owner, releaseKey: true);
            Assert.AreEqual("Succeeded", signed.result, string.Join("; ", signed.errors));
            Assert.AreEqual("release", signed.signing);
            Assert.AreEqual("fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210", signed.signerSha256);

            var test = new CLI.BuildRecord(phone, false) { result = "Succeeded" };
            test.CheckSigner(AndroidSigner.ParseCertificate(DebugSigner, out owner), owner, releaseKey: false);
            Assert.AreEqual("Succeeded", test.result);
            Assert.AreEqual("debug", test.signing);
            Assert.AreEqual("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", test.signerSha256);
            Assert.IsTrue(test.missing.Any(m => m.Contains("debug key, for tests only")));

            var debugKey = new CLI.BuildRecord(phone, false) { result = "Succeeded" };
            debugKey.CheckSigner(AndroidSigner.ParseCertificate(DebugSigner, out owner), owner, releaseKey: true);
            Assert.AreEqual("Failed", debugKey.result);

            string two = DebugSigner + DebugSigner.Replace("#1", "#2").Replace("012345", "aa2345");
            foreach (string unread in new[] { "Not a signed jar file", "", null, two })
            {
                var record = new CLI.BuildRecord(phone, false) { result = "Succeeded" };
                record.CheckSigner(AndroidSigner.ParseCertificate(unread, out owner), owner, releaseKey: true);
                Assert.AreEqual("Failed", record.result, unread);
            }
        }

        [Test]
        public void TheRecord_HoldsThePackagesVersion_AndFailsAnotherThanGiven()
        {
            var phone = BuildMatrix.Create(CompanionProduct.Compass, CompanionDevice.AndroidPhone, XrRoute.KhronosOpenXR);
            var manifest = ApkManifest.ParseBadging("package: name='com.companionintelligence.compass.unity' versionCode='32' versionName='0.2.4' platformBuildVersionName='14'\n");
            Assert.AreEqual("com.companionintelligence.compass.unity", manifest.PackageName);
            var right = new CLI.BuildRecord(phone, false) { result = "Succeeded" };
            right.CheckVersion(manifest, Options("-versionName", "0.2.4", "-versionCode", "32"));
            Assert.AreEqual("Succeeded", right.result, string.Join("; ", right.errors));
            Assert.AreEqual("0.2.4", right.version);
            Assert.AreEqual("32", right.buildNumber);

            var wrong = new CLI.BuildRecord(phone, false) { result = "Succeeded" };
            wrong.CheckVersion(manifest, Options("-versionName", "0.2.5", "-versionCode", "33"));
            Assert.AreEqual("Failed", wrong.result);
            Assert.AreEqual(2, wrong.errors.Length);
        }

        [Test]
        public void ABundle_LosesTheDebugKeysSignature_AndNothingElse()
        {
            string bundle = Path.Combine(Path.GetTempPath(), "companion-" + Guid.NewGuid().ToString("N") + ".aab");
            string[] kept = { "BundleConfig.pb", "base/manifest/AndroidManifest.xml", "base/root/META-INF/androidx.core_core.version", "base/root/META-INF/LIB.SF" };
            string[] signature = { "META-INF/MANIFEST.MF", "META-INF/ANDROIDD.SF", "META-INF/ANDROIDD.RSA" };
            try
            {
                using (var stream = File.Create(bundle))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    foreach (string name in kept.Concat(signature))
                        using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write(name);
                }
                AndroidSigner.RemoveSignature(bundle);
                using (var stream = File.OpenRead(bundle))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    CollectionAssert.AreEquivalent(kept, zip.Entries.Select(e => e.FullName));
                    foreach (var entry in zip.Entries)
                        using (var reader = new StreamReader(entry.Open())) Assert.AreEqual(entry.FullName, reader.ReadToEnd());
                }
            }
            finally
            {
                File.Delete(bundle);
            }
        }

        [Test]
        public void TheRecordsCommit_TellsAPersonsChange_FromTheBuildersOwn()
        {
            CollectionAssert.IsEmpty(CLI.FilesIn(""));
            CollectionAssert.IsEmpty(CLI.FilesIn("?? notes.txt\0?? out/app.txt\0"), "new files that no build takes");
            CollectionAssert.AreEqual(new[] { "Assets/Apps/Scan/Scripts/New.cs", "Assets/XR/Settings/OpenXR Package Settings.asset" },
                                      CLI.FilesIn("?? Assets/Apps/Scan/Scripts/New.cs\0 M Assets/XR/Settings/OpenXR Package Settings.asset\0"),
                                      "a new script is compiled in");
            Assert.IsNull(CLI.FilesIn(null), "git did not answer");
            string root = Directory.GetCurrentDirectory();
            if (CLI.CommitOf(root).Length > 0) Assert.IsNotNull(CLI.ChangedFiles(root), "this git does not know the options");

            // A build with a vendor SDK runs with the SDK in the manifest, which the builder put there.
            Assert.AreEqual("abc", CLI.RecordedCommit("abc+changes", "abc"));
            Assert.AreEqual("abc+changes", CLI.RecordedCommit("abc+changes", "abc+changes"), "changed before that too");
            Assert.AreEqual("def+changes", CLI.RecordedCommit("def+changes", "abc"), "what was kept is of another commit");
            Assert.AreEqual("abc+changes", CLI.RecordedCommit("abc+changes", null), "no vendor SDK");
            Assert.AreEqual("", CLI.RecordedCommit("", null), "no git");
        }

        /// <summary>An interrupted build leaves the vendor SDK in the manifest, and somebody may change the project until the next one.</summary>
        [Test]
        public void AChangeAfterAnInterruptedBuild_IsNotTheBuilders()
        {
            const string manifest = "Packages/manifest.json";
            DateTime written = File.GetLastWriteTimeUtc(manifest), before = written.AddMinutes(-1), after = written.AddMinutes(1);
            Assert.IsTrue(VendorPackages.IsTheBuilders(manifest, prepared: written, editorStarted: after), "the builder put the SDK in");
            Assert.IsFalse(VendorPackages.IsTheBuilders(manifest, prepared: before, editorStarted: after), "somebody wrote it again");
            Assert.IsTrue(VendorPackages.IsTheBuilders("Packages/packages-lock.json", before, after), "Unity writes it from the manifest");

            const string other = "Assets/Build/Editor/VendorPackages.cs";
            written = File.GetLastWriteTimeUtc(other);
            Assert.IsTrue(VendorPackages.IsTheBuilders(other, before, editorStarted: written.AddMinutes(-1)), "the SDK wrote it as this editor imported it");
            Assert.IsFalse(VendorPackages.IsTheBuilders(other, before, editorStarted: written.AddMinutes(1)), "it was changed before this editor started");
            Assert.IsFalse(VendorPackages.IsTheBuilders("Assets/deleted.cs", before, after), "it was deleted");
        }
    }
}
