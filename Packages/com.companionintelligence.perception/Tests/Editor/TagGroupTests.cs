// The groups a person finds a tag's type in (TagGroup, TagGroups, TagVocabulary.GroupOf): the ones asked for, with their
// types in the order asked for, every choice a phrase of its own group, and a synonym filed in another group than its
// tag still tracked as that tag.

using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Perception.Vocabulary;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class TagGroupTests
    {
        private static readonly TagVocabulary Vocabulary = TagVocabulary.Default;

        // Tags no one picks as a type: the room's surfaces, Meta's own, and "other", which is the Other button.
        private static readonly string[] NotOffered = { "floor", "ceiling", "wall", "invisible wall", "storage", "global mesh", "other" };

        [Test]
        public void TheGroups_AreTheOnesAskedFor_InTheirOrder()
        {
            CollectionAssert.AreEqual(new[]
            {
                TagGroup.Architecture, TagGroup.Furniture, TagGroup.Decor, TagGroup.Devices, TagGroup.Appliances, TagGroup.Stuff, TagGroup.Other,
            }, TagGroups.All);
            CollectionAssert.AreEquivalent(Enum.GetValues(typeof(TagGroup)), TagGroups.All, "every group is listed");
            Assert.AreEqual("Architecture", TagGroups.Name(TagGroup.Architecture));
        }

        private static IEnumerable<TestCaseData> AskedFor()
        {
            yield return new TestCaseData(TagGroup.Architecture, new[] { "door", "window", "shelf", "fireplace", "stairs", "sink", "cabinet", "counter" });
            yield return new TestCaseData(TagGroup.Furniture, new[] { "table", "chair", "couch", "bed", "bookcase" });
            yield return new TestCaseData(TagGroup.Decor, new[] { "lamp", "vase", "picture", "rug", "clock" });
            yield return new TestCaseData(TagGroup.Devices, new[] { "laptop", "keyboard", "mouse", "monitor", "tv" });
            yield return new TestCaseData(TagGroup.Appliances, new[] { "refrigerator", "stove", "dryer", "washer" });
            yield return new TestCaseData(TagGroup.Stuff, new[] { "tools", "mug", "dishes", "clothes", "dishcloth" });
        }

        [TestCaseSource(nameof(AskedFor))]
        public void EachGroup_OffersTheTypesAskedFor_First_InTheirOrder(TagGroup group, string[] asked)
        {
            CollectionAssert.AreEqual(asked, TagGroups.Choices(group).Take(asked.Length).ToArray());
            Assert.Greater(TagGroups.Choices(group).Count, asked.Length, "and more of the same kind after them");
        }

        [Test]
        public void Other_OffersNoTypes_ItNamesOne()
        {
            CollectionAssert.IsEmpty(TagGroups.Choices(TagGroup.Other));
            Assert.AreEqual(TagGroup.Other, Vocabulary.GroupOf("other"));
        }

        [Test]
        public void EveryChoice_IsAKnownPhraseOfItsOwnGroup_AndInOnlyOne()
        {
            var seen = new Dictionary<string, TagGroup>();
            foreach (TagGroup group in TagGroups.All)
            {
                foreach (string choice in TagGroups.Choices(group))
                {
                    Assert.IsFalse(seen.ContainsKey(choice), "\"" + choice + "\" is offered in " + group + " and in " + (seen.ContainsKey(choice) ? seen[choice].ToString() : ""));
                    seen[choice] = group;
                    Assert.IsTrue(Vocabulary.IsKnownTag(Vocabulary.Normalize(choice)), "\"" + choice + "\" is no tag of the vocabulary");
                    Assert.AreEqual(group, Vocabulary.GroupOf(choice), "\"" + choice + "\" is offered in " + group);
                }
            }
        }

        [Test]
        public void EveryTagAPersonCanChoose_IsOfferedInSomeGroup()
        {
            var offered = new HashSet<string>(TagGroups.All.SelectMany(TagGroups.Choices).Select(Vocabulary.Normalize));
            foreach (string tag in Vocabulary.Tags)
            {
                if (NotOffered.Contains(tag)) continue;
                Assert.IsTrue(offered.Contains(tag), "\"" + tag + "\" is in no group's types");
            }
        }

        [Test]
        public void OnlyWhatNamesNothing_IsInOther()
        {
            foreach (TagEntry row in TagVocabulary.DefaultEntries)
            {
                bool nothing = row.Tag == "other" || row.Tag == "global mesh";
                Assert.AreEqual(nothing, row.Group == TagGroup.Other, "\"" + row.Tag + "\" is in " + row.Group);
            }
        }

        [TestCase("bookcase", "shelf", TagGroup.Furniture)]
        [TestCase("Bookcases", "shelf", TagGroup.Furniture)]
        [TestCase("a bookshelf", "shelf", TagGroup.Furniture)]
        [TestCase("shelf", "shelf", TagGroup.Architecture)]
        [TestCase("shelves", "shelf", TagGroup.Architecture)]
        [TestCase("dresser", "cabinet", TagGroup.Furniture)]
        [TestCase("wardrobes", "cabinet", TagGroup.Furniture)]
        [TestCase("chest of drawers", "cabinet", TagGroup.Furniture)]
        [TestCase("cabinets", "cabinet", TagGroup.Architecture)]
        [TestCase("cupboard", "cabinet", TagGroup.Architecture)]
        public void ASynonym_CanBeInAnotherGroupThanItsTag_AndStillTrackAsIt(string raw, string tag, TagGroup group)
        {
            Assert.AreEqual(tag, Vocabulary.Normalize(raw), "one object stays one track, whichever word the detector used");
            Assert.AreEqual(group, Vocabulary.GroupOf(raw));
        }

        [TestCase("TV", "screen", TagGroup.Devices)]
        [TestCase("a Monitor.", "screen", TagGroup.Devices)]
        [TestCase("WALL_ART", "wall art", TagGroup.Decor)]
        [TestCase("picture", "wall art", TagGroup.Decor)]
        [TestCase("sofa", "couch", TagGroup.Furniture)]
        [TestCase("Stairs", "stairs", TagGroup.Architecture)]
        [TestCase("staircases", "stairs", TagGroup.Architecture)]
        [TestCase("Refridgerator", "refrigerator", TagGroup.Appliances)]
        [TestCase("fridge", "refrigerator", TagGroup.Appliances)]
        [TestCase("washing machines", "washer", TagGroup.Appliances)]
        [TestCase("dish washer", "dishwasher", TagGroup.Appliances)]
        [TestCase("mice", "mouse", TagGroup.Devices)]
        [TestCase("headphones", "headphones", TagGroup.Devices)]
        [TestCase("Earbuds", "headphones", TagGroup.Devices)]
        [TestCase("webcams", "camera", TagGroup.Devices)]
        [TestCase("hair drier", "hair dryer", TagGroup.Appliances)]
        [TestCase("Blenders", "blender", TagGroup.Appliances)]
        [TestCase("tools", "tool", TagGroup.Stuff)]
        [TestCase("hammer", "tool", TagGroup.Stuff)]
        [TestCase("dishes", "dish", TagGroup.Stuff)]
        [TestCase("clothes", "clothing", TagGroup.Stuff)]
        [TestCase("DishClothes", "towel", TagGroup.Stuff)]
        [TestCase("dish cloths", "towel", TagGroup.Stuff)]
        public void GroupOf_ReadsTextAsNormalizeDoes(string raw, string tag, TagGroup group)
        {
            Assert.AreEqual(tag, Vocabulary.Normalize(raw));
            Assert.AreEqual(group, Vocabulary.GroupOf(raw));
        }

        [TestCase("unicorn")]
        [TestCase("hat stand")]
        [TestCase("kitchen cabinets")]
        [TestCase("")]
        [TestCase("123")]
        [TestCase(null)]
        public void UnknownWordsAndGarbage_AreOther(string raw)
        {
            Assert.AreEqual(TagGroup.Other, Vocabulary.GroupOf(raw));
        }

        [Test]
        public void ACustomVocabulary_GroupsItsOwnRows()
        {
            var custom = new TagVocabulary(new[]
            {
                new TagEntry("widget", MetaLabels.Other, TagGroup.Stuff, "gizmo").With(TagGroup.Devices, "smart widget"),
                new TagEntry("couch", MetaLabels.Couch),
            });
            Assert.AreEqual(TagGroup.Stuff, custom.GroupOf("Gizmos"));
            Assert.AreEqual("widget", custom.Normalize("smart widgets"));
            Assert.AreEqual(TagGroup.Devices, custom.GroupOf("smart widgets"));
            Assert.AreEqual(TagGroup.Other, custom.GroupOf("couch"), "a row without a group is in Other");
        }

        [Test]
        public void With_AddsSynonymsInAnotherGroup_AndKeepsTheRow()
        {
            var row = new TagEntry("shelf", MetaLabels.Storage, TagGroup.Architecture, "shelving");
            TagEntry more = row.With(TagGroup.Furniture, "bookcase");
            Assert.AreEqual("shelf", more.Tag);
            Assert.AreEqual(MetaLabels.Storage, more.Semantic);
            Assert.AreEqual(TagGroup.Architecture, more.Group);
            CollectionAssert.AreEqual(new[] { "shelving", "bookcase" }, more.Synonyms);
            Assert.AreEqual(TagGroup.Furniture, more.SynonymGroups["bookcase"]);
            CollectionAssert.AreEqual(new[] { "shelving" }, row.Synonyms, "the row it came from is unchanged");
            Assert.AreSame(row, row.With(TagGroup.Furniture), "nothing to add, the same row");
        }

        [Test]
        public void ABrokenGroup_OrASynonymInTwoRows_IsRefused()
        {
            Assert.Throws<ArgumentException>(() => new TagVocabulary(new[] { new TagEntry("widget", MetaLabels.Other, (TagGroup)99) }));
            Assert.Throws<ArgumentException>(() => new TagVocabulary(new[]
            {
                new TagEntry("widget", MetaLabels.Other, TagGroup.Stuff).With((TagGroup)99, "gizmo"),
            }));
            Assert.Throws<ArgumentException>(() => new TagVocabulary(new[]
            {
                new TagEntry("shelf", MetaLabels.Storage, TagGroup.Architecture).With(TagGroup.Furniture, "bookcase"),
                new TagEntry("bookcase", MetaLabels.Storage, TagGroup.Furniture),
            }), "a filed synonym is still claimed by its row");
        }
    }
}
