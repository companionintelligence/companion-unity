using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>The avatar choice in Settings (<see cref="AvatarStyles"/>).</summary>
    public class AvatarStyleTests
    {
        [Test]
        public void CyclesBothWaysAndWrapsRound()
        {
            Assert.AreEqual(AvatarStyle.GreenOrb, AvatarStyles.Cycle(AvatarStyle.Model, 1));
            Assert.AreEqual(AvatarStyle.Model, AvatarStyles.Cycle(AvatarStyle.GreenOrb, 1));
            Assert.AreEqual(AvatarStyle.GreenOrb, AvatarStyles.Cycle(AvatarStyle.Model, -1));
            Assert.AreEqual(AvatarStyle.Model, AvatarStyles.Cycle(AvatarStyle.Model, 4));
        }

        [Test]
        public void StoresTheOrbAsTheWebAppsSource()
        {
            Assert.AreEqual("orb:green", AvatarStyles.Store(AvatarStyle.GreenOrb));
            foreach (var style in new[] { AvatarStyle.Model, AvatarStyle.GreenOrb })
                Assert.AreEqual(style, AvatarStyles.Parse(AvatarStyles.Store(style)));
        }

        [Test]
        public void ReadsTypedNamesAndFallsBackToTheModel()
        {
            Assert.AreEqual(AvatarStyle.GreenOrb, AvatarStyles.Parse("orb"));
            Assert.AreEqual(AvatarStyle.GreenOrb, AvatarStyles.Parse(" Green Orb "));
            Assert.AreEqual(AvatarStyle.Model, AvatarStyles.Parse(null));
            Assert.AreEqual(AvatarStyle.Model, AvatarStyles.Parse(""));
            Assert.AreEqual(AvatarStyle.Model, AvatarStyles.Parse("orb:mauve"));
        }

        [Test]
        public void LabelsEachChoice()
        {
            Assert.AreEqual("Green Orb", AvatarStyles.Label(AvatarStyle.GreenOrb));
            Assert.AreEqual("CI Companion", AvatarStyles.Label(AvatarStyle.Model));
            Assert.IsNotEmpty(AvatarStyles.Detail(AvatarStyle.GreenOrb));
        }
    }
}
