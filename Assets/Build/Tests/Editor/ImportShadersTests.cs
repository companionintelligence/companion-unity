using System.IO;
using System.IO.Compression;
using System.Linq;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Companion.Build.Tests
{
    /// <summary>The builder's look for the shaders of downloaded avatars in a finished Avatar package, on made-up packages.</summary>
    public class ImportShadersTests
    {
        static CLI.BuildRecord Check(CompanionProduct product, string[] shaders)
        {
            var phone = BuildMatrix.Get(product, CompanionDevice.AndroidPhone);
            string apk = Path.Combine(Path.GetTempPath(), "companion-shaders-" + System.Guid.NewGuid().ToString("N") + ".apk");
            using (var zip = ZipFile.Open(apk, ZipArchiveMode.Create))
            {
                zip.CreateEntry("classes.dex");
                if (shaders != null)
                {
                    // A text as Unity writes it: its length in four bytes, its letters, and zeros up to the next multiple of four.
                    using (var writer = new BinaryWriter(zip.CreateEntry("assets/bin/Data/globalgamemanagers").Open()))
                    {
                        foreach (string shader in shaders)
                        {
                            writer.Write(shader.Length);
                            writer.Write(shader.ToCharArray());
                            writer.Write(new byte[(4 - shader.Length % 4) % 4]);
                        }
                    }
                }
            }
            try
            {
                StartUpCodeTests.AddCore(apk);
                var record = new CLI.BuildRecord(phone, false) { result = "Succeeded" };
                record.CheckPackage(phone, BuildResult.Succeeded, apk, null, new string[0]);
                return record;
            }
            finally
            {
                File.Delete(apk);
            }
        }

        [Test]
        public void AnAvatarPackage_WithEveryShader_Succeeds()
        {
            string[] all = ImportShaders.For(CompanionProduct.Avatar);
            var record = Check(CompanionProduct.Avatar, new[] { "Standard" }.Concat(all).ToArray());
            CollectionAssert.IsEmpty(record.errors);
            Assert.AreEqual("Succeeded", record.result);
            CollectionAssert.AreEqual(all, record.importShaders);
        }

        [Test]
        public void AnAvatarPackage_WithoutTheToonShader_Fails()
        {
            // As the release packages were until 2026-12-31. A longer name that begins the same is another shader.
            const string toon = "VRM10/Universal Render Pipeline/MToon10";
            string[] others = ImportShaders.For(CompanionProduct.Avatar).Where(s => s != toon).ToArray();
            var record = Check(CompanionProduct.Avatar, others.Append(toon + "Outline").ToArray());
            Assert.AreEqual("Failed", record.result);
            StringAssert.Contains("lacks the shader " + toon + ",", record.errors.Single());
            CollectionAssert.AreEqual(others, record.importShaders);
        }

        [Test]
        public void AnAvatarPackage_WhoseShadersCannotBeRead_Fails()
        {
            var record = Check(CompanionProduct.Avatar, null);
            Assert.AreEqual("Failed", record.result);
            StringAssert.Contains("no globalgamemanagers", record.errors.Single());
        }

        [TestCase(CompanionProduct.Scan)]
        [TestCase(CompanionProduct.Compass)]
        public void TheOtherApps_NeedNone(CompanionProduct product) => Assert.AreEqual("Succeeded", Check(product, null).result);

        [Test]
        public void TheBuilderLooksForTheShaders_ThatTheAvatarKeeps()
        {
            const string asset = "Assets/Apps/Avatar/Config/AvatarImportMaterials.asset";
            string[] kept = AssetDatabase.LoadAllAssetsAtPath(asset).OfType<Material>().Select(m => m.shader.name).Distinct().ToArray();
            CollectionAssert.AreEquivalent(kept, ImportShaders.For(CompanionProduct.Avatar));
        }
    }
}
