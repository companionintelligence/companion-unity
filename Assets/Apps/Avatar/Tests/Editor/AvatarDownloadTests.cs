using System;
using System.Linq;
using Companion.AI.Avatar;
using Companion.Avatar.EditorTools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Companion.Avatar.Tests
{
    /// <summary>
    /// The avatars that Settings offers for download, and the shaders that a build needs to load them. Nothing here asks the
    /// server: whether each file is still there has to be tried before a release.
    /// </summary>
    public class AvatarDownloadTests
    {
        [Test]
        public void TheList_NamesEachModelOnce_WithAnAddressThatTheAppTakes()
        {
            var models = AvatarSettingsPanel.SharedAvatarCatalog;
            CollectionAssert.IsNotEmpty(models);
            CollectionAssert.AllItemsAreUnique(models.Select(m => m.Name.ToLowerInvariant()).ToArray());
            CollectionAssert.AllItemsAreUnique(models.Select(m => m.Path.ToLowerInvariant()).ToArray());
            foreach (var model in models)
            {
                Assert.AreEqual(model.Name.Trim(), model.Name);
                Assert.IsNotEmpty(model.Name);
                StringAssert.IsMatch(@"^([A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\.(glb|vrm)$", model.Path, model.Name);
                string url = AvatarSettingsPanel.CatalogUrl(model.Path);
                Assert.IsTrue(AvatarModelSourcePreference.TryValidateUrl(url, false, out _, out string problem), url + ": " + problem);
                Assert.AreEqual("avatar.ci.computer", new Uri(url).Host);
            }
        }

        [Test]
        public void TheImportMaterials_AreTheOnesWanted()
        {
            var asset = AssetDatabase.LoadAssetAtPath<AvatarImportMaterials>(AvatarImportMaterialsWriter.AssetPath);
            Assert.IsNotNull(asset, AvatarImportMaterialsWriter.AssetPath);
            Assert.IsFalse(asset.Materials.Any(m => m == null || m.shader == null), "every material and its shader is there");
            CollectionAssert.AreEquivalent(
                AvatarImportMaterialsWriter.Wanted().Select(w => AvatarImportMaterialsWriter.Describe(w.shader, w.keywords)).ToArray(),
                asset.Materials.Select(m => AvatarImportMaterialsWriter.Describe(m.shader.name, m.shaderKeywords)).ToArray(),
                "run Companion > Avatar > Rewrite import materials");
            foreach (Material material in asset.Materials)
                foreach (string keyword in material.shaderKeywords)
                    Assert.IsTrue(material.shader.keywordSpace.FindKeyword(keyword).isValid, material.shader.name + " has no " + keyword);
        }

        [Test]
        public void EveryLitMaterialOfAVrm_EndsWithKeywordsThatTheBuildHas()
        {
            string[] shipped = AssetDatabase.LoadAssetAtPath<AvatarImportMaterials>(AvatarImportMaterialsWriter.AssetPath).Materials
                .Select(m => AvatarImportMaterialsWriter.Describe(m.shader.name, m.shaderKeywords)).ToArray();
            // As UniVRM sets them: the surface by the file's alpha mode, the rest by the textures and colours it has.
            string[] features = { "_NORMALMAP", "_METALLICSPECGLOSSMAP", "_OCCLUSIONMAP", "_EMISSION" };
            foreach (string surface in new[] { "", "_SURFACE_TYPE_TRANSPARENT", "_SURFACE_TYPE_TRANSPARENT _ALPHATEST_ON" })
            {
                for (int choice = 0; choice < 16; choice++)
                {
                    var model = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    var material = new Material(Shader.Find(AvatarImportMaterials.LitShader));
                    try
                    {
                        material.shaderKeywords = surface.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                            .Concat(features.Where((_, i) => (choice & 1 << i) != 0)).ToArray();
                        model.GetComponent<Renderer>().sharedMaterial = material;
                        AvatarImportMaterials.UseShippedVariants(model);
                        CollectionAssert.Contains(shipped, AvatarImportMaterialsWriter.Describe(material.shader.name, material.shaderKeywords));
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(model);
                        UnityEngine.Object.DestroyImmediate(material);
                    }
                }
            }
        }

        [Test]
        public void TheImportMaterials_HaveTheShadersThatUniVrmAsksFor()
        {
            // A new version of UniVRM may look for others; the release would then load no such file.
            var materials = AssetDatabase.LoadAssetAtPath<AvatarImportMaterials>(AvatarImportMaterialsWriter.AssetPath).Materials;
            var vrm = new UniVRM10.UrpVrm10MaterialDescriptorGenerator();
            foreach (Shader shader in new[] { vrm.MToonMaterialImporter.Shader, vrm.UnlitMaterialImporter.Shader, vrm.PbrMaterialImporter.Shader, vrm.DefaultMaterialImporter.Shader })
            {
                Assert.IsNotNull(shader);
                Assert.IsTrue(materials.Any(m => m.shader == shader), shader.name);
            }
        }
    }
}
