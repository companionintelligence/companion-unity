using Companion.Core.Devices;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.Rendering.Universal;

namespace Companion.Build.Tests
{
    /// <summary>The eye buffers each build renders (RenderConfigurator sets them on the URP asset for the build).</summary>
    public class RenderSettingsTests
    {
        [TestCase(CompanionProduct.Scan)]
        [TestCase(CompanionProduct.Avatar)]
        [TestCase(CompanionProduct.Compass)]
        public void Quest_RendersAboutTheDisplaysOwnPixels_WithMsaa(CompanionProduct product)
        {
            BuildProfile profile = BuildMatrix.Get(product, CompanionDevice.Quest3);
            Assert.IsTrue(profile.Render.HasValue, "Quest builds set their eye buffers");
            RenderQuality render = profile.Render.Value;
            Assert.GreaterOrEqual(render.RenderScale, 0.85f, "VRC.Quest.Performance.4: no less than 85% render scale");
            Assert.GreaterOrEqual(render.RenderScale, 1.2f, "about the Quest 3 display's own resolution (Meta: 1.23)");
            Assert.LessOrEqual(render.RenderScale, 1.5f, "within the frame budget");
            Assert.AreEqual(4, render.MsaaSamples, "4x MSAA, cheap on the Quest's tiled GPU");
        }

        [Test]
        public void QuestDevelopmentBuilds_RenderLikeReleaseBuilds()
        {
            Assert.AreEqual(BuildMatrix.Get(CompanionProduct.Scan, CompanionDevice.Quest3).Render,
                            BuildMatrix.Get(CompanionProduct.Scan, CompanionDevice.Quest3, development: true).Render);
        }

        [TestCase(CompanionDevice.AndroidPhone)]
        [TestCase(CompanionDevice.IPhone)]
        [TestCase(CompanionDevice.MacOS)]
        public void PhonesAndTheDesktop_KeepTheUrpAssetsOwnSettings(CompanionDevice device)
        {
            Assert.IsFalse(BuildMatrix.Get(CompanionProduct.Scan, device).Render.HasValue);
        }

        [Test]
        public void TheAndroidQualityLevel_UsesTheMobileUrpAsset_WhichTheBuilderSets()
        {
            var assets = RenderConfigurator.AssetsFor(BuildMatrix.Get(CompanionProduct.Scan, CompanionDevice.Quest3).NamedTarget.TargetName);
            Assert.AreEqual(1, assets.Count, "one URP asset for Android: the build changes exactly that one");
            Assert.AreEqual("Mobile_RPAsset", assets[0].name);
            // Committed as the phones want it; a Quest build raises it for the build and the snapshot puts it back.
            Assert.Less(assets[0].renderScale, BuildMatrix.QuestRender.RenderScale);
        }

        [Test]
        public void RenderQuality_RefusesWhatUrpCannotTake()
        {
            Assert.Throws<System.ArgumentOutOfRangeException>(() => new RenderQuality(2.5f, 4));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => new RenderQuality(1f, 3));
        }

        [Test]
        public void TheSnapshotCoversTheUrpAssets()
        {
            // RenderConfigurator writes the URP asset during a build; SettingsSnapshot restores Assets/Settings after it.
            string path = AssetDatabase.GetAssetPath(RenderConfigurator.AssetsFor("Android")[0]);
            StringAssert.StartsWith("Assets/Settings/", path);
        }
    }
}
