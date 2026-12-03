// The icons of the tags' types (TagIcons): every type the tag page offers and every tag of the vocabulary shows its
// kind, and a detector's word for a type shows its tag's icon.

using System.Linq;
using Companion.Core.UI;
using Companion.Perception;
using Companion.Perception.Vocabulary;
using NUnit.Framework;

namespace Companion.Apps.Scan.Tests
{
    public class ScanTagIconsTests
    {
        [Test]
        public void EveryTypeThePageOffers_ShowsItsKind_NotAPlainTag()
        {
            foreach (TagGroup group in TagGroups.All)
            {
                foreach (string type in TagGroups.Choices(group))
                {
                    UiIcon icon = TagIcons.For(type);
                    Assert.AreNotEqual(UiIcon.Tag, icon, group + ": \"" + type + "\"");
                    Assert.AreNotEqual(UiIcon.Other, icon, group + ": \"" + type + "\"");
                }
            }
        }

        [Test]
        public void EveryTagOfTheVocabulary_ShowsItsKind()
        {
            foreach (string tag in TagVocabulary.Default.Tags.Where(t => t != "other"))
            {
                Assert.AreNotEqual(UiIcon.Tag, TagIcons.For(tag), "\"" + tag + "\"");
            }
            Assert.AreEqual(UiIcon.Other, TagIcons.For("other"));
        }

        [Test]
        public void AGroupsTypes_LookUnlikeEachOther_ButForTwinsInLife()
        {
            // A washer and a dryer, a monitor and a TV, a dishcloth and a towel look alike; any other two types of a group
            // have icons of their own.
            var twins = new[] { new[] { "washer", "dryer" }, new[] { "monitor", "tv" }, new[] { "dishcloth", "towel" } };
            foreach (TagGroup group in TagGroups.All)
            {
                var seen = new System.Collections.Generic.Dictionary<UiIcon, string>();
                foreach (string type in TagGroups.Choices(group))
                {
                    UiIcon icon = TagIcons.For(type);
                    if (seen.TryGetValue(icon, out string other))
                    {
                        Assert.IsTrue(twins.Any(t => t.Contains(type) && t.Contains(other)), group + ": \"" + type + "\" and \"" + other + "\" share " + icon);
                    }
                    else
                    {
                        seen[icon] = type;
                    }
                }
            }
        }

        [TestCase("dining table", UiIcon.Table)]
        [TestCase("Dining Tables", UiIcon.Table)]
        [TestCase("sofa bed", UiIcon.Sofa)]
        [TestCase("cell phone", UiIcon.Phone)]
        [TestCase("potted plant", UiIcon.Plant)]
        [TestCase("teddy bear", UiIcon.Toy)]
        [TestCase("hair drier", UiIcon.HairDryer)]
        [TestCase("Refridgerator", UiIcon.Fridge)]
        [TestCase("washing machine", UiIcon.Laundry)]
        [TestCase("earbuds", UiIcon.Headphones)]
        [TestCase("sideboard", UiIcon.Cabinet)]
        [TestCase("dresser", UiIcon.Dresser)]
        [TestCase("hat stand", UiIcon.Tag)]
        [TestCase(null, UiIcon.Tag)]
        public void ADetectorsWord_ShowsItsTagsIcon_AndAWordWithAnIconKeepsIt(string label, UiIcon expected)
        {
            Assert.AreEqual(expected, TagIcons.For(label));
        }
    }
}
