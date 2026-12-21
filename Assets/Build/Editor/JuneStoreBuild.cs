using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Linq;
using System.Xml.Linq;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;

namespace Companion.Build
{
    /// <summary>Opt-in store builds only. Development and side-by-side identity stay unchanged.</summary>
    internal sealed class JuneStoreBuild
    {
        internal const string Scene = "Assets/Apps/Avatar/Scenes/NightShift.unity";
        internal const string AppName = "Companion Avatar";
        internal const string Version = "1.2";
        internal const string PlayId = "com.companionintelligence.avatar";
        internal readonly string Id;
        internal readonly bool Bundle;
        internal readonly bool Preview;
        internal const string PreviewDefine = "COMPANION_JUNE_PREVIEW";
        internal readonly int Code;

        internal JuneStoreBuild(BuildProfile profile, bool development, bool hasOverrides, string code, bool preview = false)
        {
            if (profile.Product != CompanionProduct.Avatar || development || hasOverrides ||
                profile.ApplicationId != PlayId + ".unity")
                throw new ArgumentException("June store builds require an unmodified release Avatar profile without address overrides.");
            Preview = preview;
            if (preview && profile.Device != CompanionDevice.Quest3 && profile.Device != CompanionDevice.XrealAura)
                throw new ArgumentException("June microphone-free previews support Quest 3 and XREAL Aura.");
            switch (profile.Device)
            {
                case CompanionDevice.XrealAura: Bundle = !preview; break;
                case CompanionDevice.Quest3:
                case CompanionDevice.SteamFrame:
                case CompanionDevice.Pico4Pro: break;
                default: throw new ArgumentException("June store builds support only Android headset targets.");
            }
            if (!int.TryParse(code, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                              out Code) || Code < 1 || Code > 2100000000)
                throw new ArgumentException("Supply a new numeric Android version code via -buildNumber (1 to 2100000000).");
            Id = preview ? profile.ApplicationId + ".june12qa" : Bundle ? PlayId : profile.ApplicationId;
        }

        internal void Apply(CLI.BuildRecord record)
        {
            EditorUserBuildSettings.buildAppBundle = Bundle;
            PlayerSettings.productName = record.productName = Preview ? "June 1.2 QA" : AppName;
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, Id);
            record.applicationId = Id;
            PlayerSettings.bundleVersion = record.version = Version;
            PlayerSettings.Android.bundleVersionCode = Code;
            record.buildNumber = Code.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (Preview)
            {
                PlayerSettings.Android.useCustomKeystore = false;
                return;
            }
            string keyStore = Required("JUNE_KEYSTORE_PATH");
            string alias = Required("JUNE_KEY_ALIAS");
            string password = Required("JUNE_KEYSTORE_PASSWORD");
            string keyPassword = Required("JUNE_KEY_PASSWORD");
            if (!Path.IsPathRooted(keyStore) || !File.Exists(keyStore) ||
                string.Equals(Path.GetFileName(keyStore), "debug.keystore", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(alias, "androiddebugkey", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Set the absolute path and alias of the established store key.");
            PlayerSettings.Android.useCustomKeystore = true;
            PlayerSettings.Android.keystoreName = keyStore;
            PlayerSettings.Android.keyaliasName = alias;
            PlayerSettings.Android.keystorePass = password;
            PlayerSettings.Android.keyaliasPass = keyPassword;
        }

        static string Required(string name)
        {
            var value = Environment.GetEnvironmentVariable(name);
            return !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidOperationException("Missing " + name + ".");
        }

        // Validate the final package, including Gradle overrides applied after PlayerSettings.
        internal void CheckIdentity(ApkManifest manifest)
        {
            if (manifest == null || manifest.PackageName != Id)
                throw new InvalidDataException("Unexpected June store application identifier.");
            if (manifest.VersionCode != Code || manifest.VersionName != Version)
                throw new InvalidDataException("June package version does not match the requested release and build number.");
            if (manifest.Debuggable)
                throw new InvalidDataException("June store packages cannot be debuggable.");
        }

        internal const string Notice = "Bay07-NOTICE.txt";
        internal const string NoticeSource = "Assets/Apps/Avatar/Bay07/NOTICE.txt";

        // Unity can reuse a Gradle project between products. Remove our own staged credit on other builds.
        internal static void StageNotice(string assets, bool include)
        {
            string destination = Path.Combine(assets, Notice);
            if (include)
            {
                Directory.CreateDirectory(assets);
                File.Copy(NoticeSource, destination, true);
            }
            else if (File.Exists(destination)) File.Delete(destination);
        }

        // Inspect the actual player payload. Reading the serialized metadata and scene also catches
        // a private QA scene saved back into a clean project with an otherwise valid application ID.
        internal static void CheckArchive(string path)
        {
            bool metadata = false, room = false, credit = false;
            string assets = path.EndsWith(".aab", StringComparison.OrdinalIgnoreCase) ? "base/assets/" : "assets/";
            using (var file = File.OpenRead(path))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            {
                var names = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in zip.Entries)
                {
                    var name = entry.FullName;
                    if (!names.Add(name) || name.StartsWith("/", StringComparison.Ordinal) ||
                        name.Contains("\\") || name.Split('/').Contains(".."))
                        throw new InvalidDataException("Ambiguous store package entry.");
                    var stem = Path.GetFileNameWithoutExtension(entry.Name);
                    if (name.IndexOf("JuneQA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (name.StartsWith(assets, StringComparison.Ordinal) && !string.IsNullOrEmpty(stem) &&
                         stem.All(char.IsDigit) && entry.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("Private June replay files in store package.");
                    if (name == assets + Notice)
                    {
                        using (var reader = new StreamReader(entry.Open()))
                            credit = reader.ReadToEnd() == File.ReadAllText(NoticeSource);
                    }
                    bool isMetadata = name == assets + "bin/Data/Managed/Metadata/global-metadata.dat";
                    if (!isMetadata && name != assets + "bin/Data/level0" && name != assets + "bin/Data/sharedassets0.assets" &&
                        name != assets + "bin/Data/globalgamemanagers") continue;
                    using (var stream = entry.Open())
                    using (var reader = new StreamReader(stream, Encoding.ASCII, false, 32768))
                    {
                        string carry = string.Empty;
                        var buffer = new char[32768];
                        int count;
                        while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            string part = carry + new string(buffer, 0, count);
                            if (part.IndexOf("JuneQA", StringComparison.OrdinalIgnoreCase) >= 0 || part.Contains("JunePrivateFiles") ||
                                part.Contains("SubmitFixture") || part.Contains("SpokenQa") || part.Contains("demo-2@") ||
                                part.Contains("127.0.0.1:15430") || part.Contains("localhost:15430") ||
                                (!isMetadata && (part.Contains("://127.") || part.Contains("://localhost") || part.Contains("://[::1]"))))
                                throw new InvalidDataException("Private June replay, account or loopback route in store package.");
                            if (isMetadata) metadata = true;
                            else if (part.Contains("NightShift.unity")) room = true;
                            carry = part.Substring(Math.Max(0, part.Length - 64));
                        }
                    }
                }
            }
            if (!metadata || !room || !credit)
                throw new InvalidDataException("Could not verify IL2CPP metadata, Night Shift scene and bundled Bay 07 credits.");
        }

        // aapt2 cannot read the protobuf manifest in an AAB. Use Unity's own bundletool without
        // extracting or re-signing any APK. Never include the signing environment in this child.
        internal static ApkManifest ReadBundle(string path)
        {
            string java = Path.Combine(AndroidExternalToolsSettings.jdkRootPath, "bin",
                Path.DirectorySeparatorChar == '\\' ? "java.exe" : "java");
            string tools = Path.Combine(BuildPipeline.GetPlaybackEngineDirectory(BuildTarget.Android, BuildOptions.None), "Tools");
            string bundleTool = Directory.GetFiles(tools, "bundletool-all-*.jar").Single();
            if (path.Contains("\"") || bundleTool.Contains("\"")) throw new ArgumentException("Unexpected quote in bundle path.");
            var info = new ProcessStartInfo(java, "-jar \"" + bundleTool + "\" dump manifest --bundle=\"" + Path.GetFullPath(path) + "\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            foreach (string key in new[] { "JUNE_KEYSTORE_PASSWORD", "JUNE_KEY_PASSWORD" })
                info.EnvironmentVariables.Remove(key);
            using (var tool = Process.Start(info))
            {
                var output = tool.StandardOutput.ReadToEndAsync();
                if (!tool.WaitForExit(60000))
                {
                    tool.Kill();
                    throw new TimeoutException("Timed out reading the Play bundle manifest.");
                }
                if (tool.ExitCode != 0) throw new InvalidDataException("Could not read the Play bundle manifest.");
                return ApkManifest.ParseBundleXml(XElement.Parse(output.GetAwaiter().GetResult()));
            }
        }
    }
}
