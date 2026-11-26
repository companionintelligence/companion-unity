using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    public class ConfigOverridesTests
    {
        [Test]
        public void Resolve_PrefersPlayerPrefs_ThenEnvironment_ThenAsset()
        {
            using (var sandbox = new OverrideSandbox())
            {
                Assert.AreEqual("asset", ConfigOverrides.Resolve("k", "K", " asset ", out var source));
                Assert.AreEqual(ConfigOverrides.SourceAsset, source);

                sandbox.Environment["K"] = " env ";
                Assert.AreEqual("env", ConfigOverrides.Resolve("k", "K", "asset", out source));
                Assert.AreEqual(ConfigOverrides.SourceEnvironment, source);

                sandbox.Store.SetString("k", "prefs");
                Assert.AreEqual("prefs", ConfigOverrides.Resolve("k", "K", "asset", out source));
                Assert.AreEqual(ConfigOverrides.SourcePlayerPrefs, source);
            }
        }

        [Test]
        public void Resolve_SkipsBlankOverrides()
        {
            using (var sandbox = new OverrideSandbox())
            {
                sandbox.Store.SetString("k", "   ");
                sandbox.Environment["K"] = "";
                Assert.AreEqual("asset", ConfigOverrides.Resolve("k", "K", "asset", out var source));
                Assert.AreEqual(ConfigOverrides.SourceAsset, source);
                Assert.AreEqual(string.Empty, ConfigOverrides.Resolve("k", "K", null));
            }
        }

        [TestCase("1", true)]
        [TestCase("Yes", true)]
        [TestCase("on", true)]
        [TestCase("false", false)]
        [TestCase("0", false)]
        [TestCase("maybe", null)]
        [TestCase("", null)]
        public void ParseBool(string text, bool? expected)
        {
            Assert.AreEqual(expected, ConfigOverrides.ParseBool(text));
        }

        [Test]
        public void ResolveBoolAndInt_FallThroughUnparsableValues()
        {
            using (var sandbox = new OverrideSandbox())
            {
                sandbox.Store.SetString("b", "perhaps");
                sandbox.Environment["B"] = "off";
                Assert.IsFalse(ConfigOverrides.ResolveBool("b", "B", true, out var source));
                Assert.AreEqual(ConfigOverrides.SourceEnvironment, source);

                sandbox.Store.SetString("i", "12");
                Assert.AreEqual(12, ConfigOverrides.ResolveInt("i", "I", 4, out source));
                Assert.AreEqual(ConfigOverrides.SourcePlayerPrefs, source);
                Assert.AreEqual(4, ConfigOverrides.ResolveInt("missing", "MISSING", 4, out source));
                Assert.AreEqual(ConfigOverrides.SourceAsset, source);
            }
        }

        [Test]
        public void SetOverride_BlankClears_AndClearOverridesRemovesKeys()
        {
            using (var sandbox = new OverrideSandbox())
            {
                ConfigOverrides.SetOverride("a", " x ");
                Assert.AreEqual("x", sandbox.Store.GetString("a"));
                ConfigOverrides.SetOverride("a", " ");
                Assert.IsNull(sandbox.Store.GetString("a"));

                ConfigOverrides.SetOverride("b", "1");
                ConfigOverrides.SetOverride("c", "2");
                ConfigOverrides.ClearOverrides(new[] { "b", "c", null });
                Assert.AreEqual(0, sandbox.Store.Count);
            }
        }

        [Test]
        public void CompanionSetting_UsesTheSameOrder()
        {
            using (var sandbox = new OverrideSandbox())
            {
                var setting = new CompanionSetting("Companion.Test", "COMPANION_TEST", "asset");
                Assert.AreEqual("asset", setting.Resolve());
                sandbox.Environment["COMPANION_TEST"] = "env";
                Assert.AreEqual("env", setting.Resolve(out var source));
                Assert.AreEqual(ConfigOverrides.SourceEnvironment, source);
            }
        }
    }
}
