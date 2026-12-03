// A tag's fields beyond the label: Memory's other item fields as facts, a person's own typed fields as JSON in the
// tag's extras, and what the device remembers of them for the next tag.

using System.Linq;
using Companion.Perception.Extras;
using Companion.Perception.Facts;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;
using Companion.Perception.Vocabulary;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class TagFieldsTests
    {
        private const string At = "2026-12-02T10:00:00.0000000Z";

        [Test]
        public void AValue_IsKeptInTheFormItsTypeHolds()
        {
            Assert.AreEqual("two words", TagFields.Normalize(FieldType.Text, "  two \n words "));
            Assert.IsNull(TagFields.Normalize(FieldType.Text, "   "));
            Assert.AreEqual(new string('x', TagFields.MaxTextChars), TagFields.Normalize(FieldType.Text, new string('x', 300)));
            Assert.AreEqual(2.5, TagFields.Normalize(FieldType.Number, 2.5f));
            Assert.AreEqual(4.0, TagFields.Normalize(FieldType.Number, 4));
            Assert.IsNull(TagFields.Normalize(FieldType.Number, double.NaN));
            Assert.IsNull(TagFields.Normalize(FieldType.Number, "4"), "text is not a number");
            Assert.AreEqual(7L, TagFields.Normalize(FieldType.Integer, 7.0));
            Assert.IsNull(TagFields.Normalize(FieldType.Integer, 7.5));
            Assert.AreEqual("2026-02-28", TagFields.Normalize(FieldType.Date, "2026-02-28"));
            Assert.AreEqual("2026-03-01", TagFields.Normalize(FieldType.Date, new System.DateTime(2026, 3, 1, 15, 0, 0)));
            Assert.IsNull(TagFields.Normalize(FieldType.Date, "2026-02-30"));
            Assert.IsNull(TagFields.Normalize(FieldType.Date, "28/02/2026"));
            Assert.AreEqual(true, TagFields.Normalize(FieldType.Boolean, true));
            Assert.IsNull(TagFields.Normalize(FieldType.Boolean, "yes"));
        }

        [Test]
        public void Fields_AreJsonKeyedByName_WithTypeAndValue_AndReadBack()
        {
            var book = new TagBook();
            TaggedObject box = book.AddUser("u1", "box", new Vec3(0, 0, 1), null, 0, At);
            book.SetField(box.Key, "Serial", FieldType.Text, "AB-12", At);
            book.SetField(box.Key, "Weight", FieldType.Number, 2.25, At);
            book.SetField(box.Key, "Shelf", FieldType.Integer, 3, At);
            book.SetField(box.Key, "Packed", FieldType.Date, "2026-11-30", At);
            book.SetField(box.Key, "Fragile", FieldType.Boolean, true, At);

            JObject json = TagFields.ToJson(box.Fields);

            Assert.AreEqual("{\"Serial\":{\"type\":\"string\",\"value\":\"AB-12\"},\"Weight\":{\"type\":\"float\",\"value\":2.25},"
                            + "\"Shelf\":{\"type\":\"integer\",\"value\":3},\"Packed\":{\"type\":\"date\",\"value\":\"2026-11-30\"},"
                            + "\"Fragile\":{\"type\":\"boolean\",\"value\":true}}", json.ToString(Newtonsoft.Json.Formatting.None));
            var back = TagFields.FromJson(JObject.Parse(json.ToString()));
            CollectionAssert.AreEqual(box.Fields.Select(f => f.Key), back.Select(f => f.Key));
            CollectionAssert.AreEqual(box.Fields.Select(f => f.Type), back.Select(f => f.Type));
            CollectionAssert.AreEqual(box.Fields.Select(f => f.Value), back.Select(f => f.Value));
        }

        [Test]
        public void ReadingFields_LeavesOutWhatDoesNotFit()
        {
            JObject json = JObject.Parse(@"{
                ""Good"": {""type"": ""integer"", ""value"": 2},
                ""good"": {""type"": ""string"", ""value"": ""a repeat""},
                ""Brand"": {""type"": ""string"", ""value"": ""a fact""},
                ""Odd"": {""type"": ""colour"", ""value"": ""red""},
                ""Wrong"": {""type"": ""integer"", ""value"": ""two""},
                ""Bare"": 5,
                "" "": {""type"": ""string"", ""value"": ""no name""}
            }");

            var fields = TagFields.FromJson(json);

            Assert.AreEqual("Good", fields.Single().Key);
            Assert.IsEmpty(TagFields.FromJson(null));
        }

        [Test]
        public void Values_ShowAsAPersonReadsThem()
        {
            Assert.AreEqual("Yes", TagFields.Show(FieldType.Boolean, true));
            Assert.AreEqual("No", TagFields.Show(FieldType.Boolean, false));
            Assert.AreEqual("2.25", TagFields.Show(FieldType.Number, 2.25));
            Assert.AreEqual("3", TagFields.Show(FieldType.Integer, 3L));
            Assert.AreEqual("2 Dec 2026", TagFields.Show(FieldType.Date, "2026-12-02"));
            Assert.AreEqual("AB-12", TagFields.Show(FieldType.Text, "AB-12"));
            Assert.AreEqual(string.Empty, TagFields.Show(FieldType.Text, null));
        }

        [Test]
        public void MemorysNames_AreNotOwnFields()
        {
            Assert.IsTrue(TagFields.IsMemoryKey("brand"));
            Assert.IsTrue(TagFields.IsMemoryKey("PurchasePrice"));
            Assert.IsTrue(TagFields.IsMemoryKey("description"));
            Assert.IsTrue(TagFields.IsMemoryKey("Type"));
            Assert.IsFalse(TagFields.IsMemoryKey("serial"));
        }

        [Test]
        public void MemorysOtherFields_ReadFromJson_WhenTheyFit()
        {
            ObjectFacts facts = ObjectFacts.FromJson(JObject.Parse(@"{
                ""purchasePrice"": 120.5, ""quantity"": 3, ""acquiredAt"": ""2024-05-01"", ""acquisitionMethod"": ""gift"",
                ""acquiredFrom"": ""Grandma"", ""manufacturedAt"": ""2024-13-01"", ""expiresAt"": 20250101
            }"));

            Assert.AreEqual(120.5, facts.PurchasePrice);
            Assert.AreEqual(3, facts.Quantity);
            Assert.AreEqual("2024-05-01", facts.AcquiredAt);
            Assert.AreEqual("gift", facts.AcquisitionMethod);
            Assert.AreEqual("Grandma", facts.AcquiredFrom);
            Assert.IsNull(facts.ManufacturedAt, "not a day");
            Assert.IsNull(facts.ExpiresAt, "a day is text");
            Assert.IsNull(ObjectFacts.FromJson(JObject.Parse("{\"quantity\": 2.5}")).Quantity, "a quantity is whole");
            Assert.IsNull(ObjectFacts.FromJson(JObject.Parse("{\"quantity\": -1}")).Quantity);
            CollectionAssert.AreEqual(new[] { "name", "category", "subcategory", "brand", "model", "condition", "colors", "colorHex", "materials",
                                              "composition", "lengthMm", "widthMm", "heightMm", "massG", "volumeMl", "estimatedValue", "currency" },
                                      ObjectFacts.Keys.Take(ObjectFacts.ScanKeyCount), "Companion-Scan's keys come first, in its order");
        }

        [Test]
        public void ACleared_Fact_MovesWithAMerge_AndOutlastsAWithdrawalOfTheModelsFacts()
        {
            SourcedFacts vision = SourcedFacts.Of(new ObjectFacts { Brand = "IKEA", MassG = 900 }, FactSource.Vision);
            SourcedFacts cleared = vision.WithUser("brand", null);

            Assert.IsTrue(cleared.ClearedByUser("brand"));
            Assert.IsTrue(cleared.AnyFromUser);
            SourcedFacts merged = SourcedFacts.Of(new ObjectFacts { Brand = "Muji" }, FactSource.Measured).MergedWith(cleared, false);
            Assert.IsNull(merged.Facts.Brand, "a person's clearing outranks a measurement");
            Assert.IsTrue(merged.ClearedByUser("brand"));
            Assert.IsTrue(cleared.Without(FactSource.Vision).ClearedByUser("brand"));
            Assert.IsNull(cleared.Without(FactSource.Vision).Facts.MassG);
            Assert.IsFalse(cleared.Without(FactSource.User).ClearedByUser("brand"));
            Assert.AreEqual("Muji", SourcedFacts.Of(new ObjectFacts { Brand = "Muji" }, FactSource.User).MergedWith(cleared, false).Facts.Brand,
                            "at the same rank the value held stays");
        }

        [Test]
        public void TheSessionExtras_CarryTheFields_AndAPersonsDescription()
        {
            var book = new TagBook();
            TaggedObject box = book.AddUser("u1", "box", new Vec3(0, 0, 1), null, 0, At);
            book.SetField(box.Key, "Shelf", FieldType.Integer, 3, At);
            book.SetDescription(box.Key, "winter clothes", At);

            ScanObject scanObject = SceneDocument.ObjectFromTag(box, "s1");

            Assert.AreEqual(3, (int)scanObject.Unknown["fields"]["Shelf"]["value"]);
            Assert.AreEqual("winter clothes", (string)scanObject.Unknown["description"]);
            Assert.AreEqual("user", (string)scanObject.Unknown["description_source"]);
        }

        [Test]
        public void TheVisionModelsNouns_AreAllTags()
        {
            foreach (string noun in SceneLabels.VisionLabels)
            {
                Assert.IsTrue(TagVocabulary.Default.IsKnownTag(TagVocabulary.Default.Normalize(noun)), noun + " is one of the table's tags");
            }
            Assert.AreEqual("rug", TagVocabulary.Default.Normalize("carpet"));
            Assert.AreEqual("PLANT", TagVocabulary.Default.ToSemanticLabel("tree"));
            Assert.AreEqual("bush", TagVocabulary.Default.Normalize("shrubs"));
        }

        // ── What the device remembers ────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void RememberedFields_ComeFirstForTheTypeTheyWereUsedOn()
        {
            var memory = new TagFieldMemory();
            memory.UseField("box", "Shelf", FieldType.Integer);
            memory.UseField("box", "Shelf", FieldType.Integer);
            memory.UseField("chair", "Seat height", FieldType.Number);
            memory.UseField("plant", "Watered", FieldType.Date);
            memory.UseField("plant", "Watered", FieldType.Date);
            memory.UseField("plant", "Watered", FieldType.Date);
            memory.UseField("chair", "brand", FieldType.Text);

            CollectionAssert.AreEqual(new[] { "Seat height", "Watered", "Shelf" }, memory.FieldsFor("chair", 5).Select(p => p.Key),
                                      "used on chairs first, then the most used");
            CollectionAssert.AreEqual(new[] { "Shelf", "Watered" }, memory.FieldsFor("Box", 2).Select(p => p.Key), "the type's case does not matter");
            Assert.AreEqual(FieldType.Date, memory.TypeOf("watered"));
            Assert.IsNull(memory.TypeOf("brand"), "Memory's own fields are not remembered as a person's");
        }

        [Test]
        public void RememberedTexts_AreNewestFirst_WithoutRepeats()
        {
            var memory = new TagFieldMemory();
            for (int i = 0; i < 8; i++) memory.UseText("acquiredFrom", "Shop " + i);
            memory.UseText("acquiredFrom", "shop 3");

            CollectionAssert.AreEqual(new[] { "shop 3", "Shop 7", "Shop 6" }, memory.TextsFor("acquiredFrom", 3));
            Assert.AreEqual(TagFieldMemory.MaxValues, memory.TextsFor("acquiredfrom", 99).Count);
            Assert.IsEmpty(memory.TextsFor("brand", 3));
        }

        [Test]
        public void TheMemory_RoundTripsThroughJson_AndSurvivesABrokenFile()
        {
            var memory = new TagFieldMemory();
            memory.UseField("box", "Shelf", FieldType.Integer);
            memory.UseField("plant", "Watered", FieldType.Date);
            memory.UseText("Shelf", "top");

            TagFieldMemory back = TagFieldMemory.Parse(memory.ToJson().ToString());

            CollectionAssert.AreEqual(memory.FieldsFor("plant", 9).Select(p => p.Key + ":" + p.Value), back.FieldsFor("plant", 9).Select(p => p.Key + ":" + p.Value));
            CollectionAssert.AreEqual(new[] { "top" }, back.TextsFor("shelf", 3));
            back.UseField("box", "Lid", FieldType.Boolean);
            CollectionAssert.AreEqual(new[] { "Lid", "Shelf" }, back.FieldsFor("box", 2).Select(p => p.Key),
                                      "as often used on boxes, the newer first: the clock carries on from the file");
            Assert.IsEmpty(TagFieldMemory.Parse("{ not json").FieldsFor("box", 3));
            Assert.IsEmpty(TagFieldMemory.Parse(null).FieldsFor("box", 3));
            Assert.IsEmpty(TagFieldMemory.FromJson(JObject.Parse("{\"fields\": [{\"key\": \"x\", \"type\": \"colour\"}, 5]}")).FieldsFor("", 3));
        }
    }
}
