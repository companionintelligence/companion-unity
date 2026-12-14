using Companion.Core.Devices;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Core.Tests
{
    public class DeviceCatalogTests
    {
        [Test]
        public void Ids_RoundTrip_ForEveryBuildDeviceAndProduct()
        {
            foreach (var device in DeviceCatalog.BuildDevices)
            {
                Assert.IsTrue(DeviceCatalog.TryParseDevice(DeviceCatalog.DeviceId(device), out var parsed));
                Assert.AreEqual(device, parsed);
            }
            foreach (var product in DeviceCatalog.Products)
            {
                Assert.IsTrue(DeviceCatalog.TryParseProduct(DeviceCatalog.ProductId(product).ToUpperInvariant(), out var parsed));
                Assert.AreEqual(product, parsed);
            }
            Assert.IsFalse(DeviceCatalog.TryParseDevice("hololens", out _));
        }

        [Test]
        public void TheMatrixIsThreeProductsBySevenDevices()
        {
            CollectionAssert.AreEqual(new[] { "quest3", "pico4pro", "aura", "steamframe", "android", "ios", "macos" },
                System.Array.ConvertAll(DeviceCatalog.BuildDevices, DeviceCatalog.DeviceId));
            CollectionAssert.AreEqual(new[] { "scan", "avatar", "compass" },
                System.Array.ConvertAll(DeviceCatalog.Products, DeviceCatalog.ProductId));
        }

        [Test]
        public void Defines()
        {
            Assert.AreEqual("COMPANION_DEVICE_PICO4PRO", DeviceCatalog.DeviceDefine(CompanionDevice.Pico4Pro));
            Assert.AreEqual("COMPANION_DEVICE_STEAMFRAME", DeviceCatalog.DeviceDefine(CompanionDevice.SteamFrame));
            Assert.AreEqual("COMPANION_PRODUCT_COMPASS", DeviceCatalog.ProductDefine(CompanionProduct.Compass));
            Assert.AreEqual("Companion Avatar", DeviceCatalog.ProductName(CompanionProduct.Avatar));
        }

        [Test]
        public void Traits()
        {
            var aura = DeviceCatalog.Traits(CompanionDevice.XrealAura);
            Assert.IsTrue(aura.IsHeadset);
            Assert.AreEqual(DisplayKind.OpticalSeeThrough, aura.Display);
            Assert.AreEqual(XrStack.OpenXR, aura.Stack);

            var phone = DeviceCatalog.Traits(CompanionDevice.AndroidPhone);
            Assert.IsTrue(phone.UsesArFoundation);
            Assert.IsTrue(phone.Has(InputKinds.Touch));
            Assert.IsFalse(phone.IsHeadset);

            Assert.AreEqual(XrStack.None, DeviceCatalog.Traits(CompanionDevice.MacOS).Stack);

            var frame = DeviceCatalog.Traits(CompanionDevice.SteamFrame);
            Assert.AreEqual("steamframe", frame.Id);
            Assert.AreEqual("Steam Frame", frame.DisplayName);
            Assert.IsTrue(frame.IsHeadset);
            Assert.AreEqual(XrStack.OpenXR, frame.Stack);
            Assert.IsTrue(frame.Has(InputKinds.Controllers));
            Assert.IsFalse(frame.UsesArFoundation);
        }

        [TestCase(RuntimePlatform.Android, "Oculus Quest", CompanionDevice.Quest3)]
        [TestCase(RuntimePlatform.Android, "Pico PICO 4 Pro", CompanionDevice.Pico4Pro)]
        [TestCase(RuntimePlatform.Android, "samsung SM-X906B", CompanionDevice.AndroidPhone)]
        [TestCase(RuntimePlatform.IPhonePlayer, "iPhone18,2", CompanionDevice.IPhone)]
        [TestCase(RuntimePlatform.OSXPlayer, "Mac16,1", CompanionDevice.MacOS)]
        public void DetectDevice(RuntimePlatform platform, string model, CompanionDevice expected)
        {
            Assert.AreEqual(expected, BuildIdentity.DetectDevice(platform, model));
        }

        [Test]
        public void TheEditorIsTheEditor()
        {
            Assert.AreEqual(CompanionDevice.Editor, BuildIdentity.Device);
        }

        [TestCase("quest3", CompanionDevice.Quest3)]
        [TestCase("QUEST3", CompanionDevice.Quest3)]
        [TestCase("aura", CompanionDevice.Editor)]
        [TestCase("", CompanionDevice.Editor)]
        [TestCase("invalid", CompanionDevice.Editor)]
        public void EditorRig_UsesOnlyAnExplicitQuestSimulatorOverride(string simulatorDevice, CompanionDevice expected)
        {
            Assert.AreEqual(expected, BuildIdentity.ResolveEditorDevice(simulatorDevice));
        }
    }
}
