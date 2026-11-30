// The object facts: the vision model's words read into Companion Memory's names and units, the way Companion-Scan's
// src/shared/object-facts.ts reads them (the same inputs give the same facts), the measured box, the source precedence,
// and the JSON the GLB and the sidecar carry.

using System.Collections.Generic;
using System.Linq;
using Companion.Perception.Facts;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class FactsTests
    {
        private static ObjectFacts Read(string attributesJson, List<string> problems = null)
        {
            return FactsNormalizer.Normalize(JObject.Parse(attributesJson), problems);
        }

        [Test]
        public void AFullReply_BecomesMemorysFields()
        {
            var problems = new List<string>();
            ObjectFacts facts = Read(@"{
                ""name"": ""  grey   fabric sofa "", ""category"": ""Furniture"", ""brand"": ""IKEA"", ""condition"": ""like new"",
                ""colors"": ""grey and black"", ""colorHex"": ""#AbC"", ""materials"": [""Fabric"", ""wood"", ""fabric""],
                ""dimensions"": ""about 200 x 90 x 85 cm"", ""mass"": ""40 kg"", ""volume"": ""1.5 l"", ""estimatedValue"": ""$350""
            }", problems);

            Assert.AreEqual("grey fabric sofa", facts.Name, "white space collapsed");
            Assert.AreEqual("furniture", facts.Category, "categories are lower case");
            Assert.AreEqual("IKEA", facts.Brand, "a brand keeps its case");
            Assert.AreEqual("like_new", facts.Condition);
            CollectionAssert.AreEqual(new[] { "grey", "black" }, facts.Colors);
            Assert.AreEqual("#aabbcc", facts.ColorHex);
            CollectionAssert.AreEqual(new[] { "fabric", "wood" }, facts.Materials, "lower case, each once");
            Assert.AreEqual(2000.0, facts.LengthMm);
            Assert.AreEqual(900.0, facts.WidthMm);
            Assert.AreEqual(850.0, facts.HeightMm);
            Assert.AreEqual(40000.0, facts.MassG);
            Assert.AreEqual(1500.0, facts.VolumeMl);
            Assert.AreEqual(350.0, facts.EstimatedValue);
            Assert.AreEqual("USD", facts.Currency);
            CollectionAssert.IsEmpty(problems);
        }

        [TestCase("45 x 40 x 90 cm", 450.0, 400.0, 900.0)]
        [TestCase("45cm × 40cm × 90cm", 450.0, 400.0, 900.0)]
        [TestCase("2 by 1 m", 2000.0, 1000.0, null)]
        [TestCase("6 ft", 1828.8, null, null)]
        [TestCase("5 ft 11 in x 2 ft x 1 ft", 1803.4, 609.6, 304.8)]
        [TestCase("1,5 m x 0,5 m", 1500.0, 500.0, null)]
        public void Dimensions_AreLengthWidthHeight_InMillimetres(string text, double? l, double? w, double? h)
        {
            Assert.IsTrue(FactsNormalizer.TryParseDimensions(text, out double? length, out double? width, out double? height), text);
            Assert.AreEqual(l, length);
            Assert.AreEqual(w, width);
            Assert.AreEqual(h, height);
        }

        [TestCase("45 x 40 x 90")]
        [TestCase("big")]
        [TestCase("1 x 2 x 3 x 4 cm")]
        [TestCase("")]
        public void Dimensions_WithoutAUnit_OrUnreadable_AreRefused(string text)
        {
            Assert.IsFalse(FactsNormalizer.TryParseDimensions(text, out _, out _, out _), text);
        }

        [TestCase("12 kg", 12000.0)]
        [TestCase("roughly 1 lb 4 oz", 566.990463)]
        [TestCase("450 g", 450.0)]
        [TestCase("~3 kg", 3000.0)]
        public void Mass_IsGrams(string text, double grams)
        {
            Assert.AreEqual(grams, FactsNormalizer.ParseMassG(new JValue(text)).Value, 1e-3);
        }

        [Test]
        public void Measurements_NeedAUnit()
        {
            Assert.IsNull(FactsNormalizer.ParseMassG(new JValue("12")));
            Assert.IsNull(FactsNormalizer.ParseMassG(new JValue(12)));
            Assert.AreEqual(12.0, FactsNormalizer.ParseMassG(new JValue(12), false), "a bare number only when no unit is required");
            Assert.IsNull(FactsNormalizer.ParseLengthMm(new JValue("5 in.")), "text after the last term is unreadable, as on the web");
            Assert.AreEqual(473.176, FactsNormalizer.ParseVolumeMl(new JValue("1 pint")).Value, 1e-9, "rounded to three decimals");
            Assert.AreEqual(473.176, FactsNormalizer.ParseVolumeMl(new JValue("16 fl oz")).Value, 1e-3, "fl oz, not oz");
        }

        [Test]
        public void TheWordsOfNotKnowing_AreNotValues()
        {
            var problems = new List<string>();
            ObjectFacts facts = Read(@"{""name"": ""unknown"", ""brand"": ""N/A"", ""colors"": ""none"", ""dimensions"": ""unknown"",
                                        ""mass"": null, ""model"": ""-"", ""condition"": ""?""}", problems);
            Assert.IsTrue(facts.IsEmpty, facts.ToString());
            CollectionAssert.IsEmpty(problems, "nothing was said, so nothing is a problem");
        }

        [Test]
        public void WhatCannotBeRead_IsLeftOut_AndNamed()
        {
            var problems = new List<string>();
            ObjectFacts facts = Read(@"{""dimensions"": ""quite large"", ""mass"": ""heavy"", ""condition"": ""shiny"", ""colorHex"": ""blue""}", problems);
            Assert.IsTrue(facts.IsEmpty);
            Assert.AreEqual(4, problems.Count, string.Join("; ", problems));
            foreach (string field in new[] { "dimensions", "mass", "condition", "colorHex" })
            {
                Assert.IsTrue(problems.Any(p => p.StartsWith(field + ":", System.StringComparison.Ordinal)), field + " is named: " + string.Join("; ", problems));
            }
        }

        [TestCase("broken", "broken")]
        [TestCase("Not Working", "broken")]
        [TestCase("used", "good")]
        [TestCase("like_new", "like_new")]
        [TestCase("NA", "n/a")]
        [TestCase("excellent", "like_new")]
        public void Conditions_FoldOntoMemorysValues(string word, string condition)
        {
            Assert.AreEqual(condition, FactsNormalizer.NormalizeCondition(word));
        }

        [Test]
        public void Composition_IsFractions_AndJoinsTheMaterials()
        {
            ObjectFacts text = Read(@"{""materials"": [""steel""], ""composition"": ""80% wood, 20% metal""}");
            CollectionAssert.AreEqual(new[] { "wood", "metal" }, text.Composition.Select(p => p.Key));
            CollectionAssert.AreEqual(new[] { 0.8, 0.2 }, text.Composition.Select(p => p.Value));
            CollectionAssert.AreEqual(new[] { "steel", "wood", "metal" }, text.Materials, "composition keys are added to the materials, as Memory does");

            ObjectFacts obj = Read(@"{""composition"": {""Wood"": ""60%"", ""glass"": ""40%""}}");
            CollectionAssert.AreEqual(new[] { "wood", "glass" }, obj.Composition.Select(p => p.Key));
            CollectionAssert.AreEqual(new[] { 0.6, 0.4 }, obj.Composition.Select(p => p.Value));

            // As on the web: once one value is a percentage, every value is read as one.
            ObjectFacts mixed = Read(@"{""composition"": {""wood"": 0.6, ""glass"": ""40%""}}");
            CollectionAssert.AreEqual(new[] { 0.006, 0.4 }, mixed.Composition.Select(p => p.Value));

            ObjectFacts percentNumbers = Read(@"{""composition"": {""cotton"": 70, ""polyester"": 30}}");
            CollectionAssert.AreEqual(new[] { 0.7, 0.3 }, percentNumbers.Composition.Select(p => p.Value), "numbers that sum to 100 are percentages");

            Assert.IsNull(FactsNormalizer.NormalizeComposition(JObject.Parse(@"{""a"": 0.8, ""b"": 0.8}")), "fractions may not sum past 1");
            Assert.IsNull(FactsNormalizer.NormalizeComposition(JObject.Parse(@"{""a"": ""30%""}"), false), "a person's edit gives fractions only");
        }

        [Test]
        public void WordLists_SplitText_KeepOrder_AndStopAtTwelve()
        {
            CollectionAssert.AreEqual(new[] { "red", "blue", "green" }, FactsNormalizer.NormalizeWordList(new JValue("Red, blue/green")));
            CollectionAssert.AreEqual(new[] { "sandy brown" }, FactsNormalizer.NormalizeWordList(new JValue("sandy brown")), "'and' inside a word is no separator");
            var many = new JArray(Enumerable.Range(0, 20).Select(i => (object)("c" + i)).ToArray());
            Assert.AreEqual(12, FactsNormalizer.NormalizeWordList(many).Count);
            Assert.IsNull(FactsNormalizer.NormalizeWordList(new JValue(5)));
        }

        [Test]
        public void Money_ReadsSymbolsAndCodes()
        {
            Assert.IsTrue(FactsNormalizer.TryParseMoney(new JValue("40 eur"), out double amount, out string currency));
            Assert.AreEqual(40.0, amount);
            Assert.AreEqual("EUR", currency);
            Assert.IsTrue(FactsNormalizer.TryParseMoney(new JValue("£12.50"), out amount, out currency));
            Assert.AreEqual(12.5, amount);
            Assert.AreEqual("GBP", currency);
            Assert.IsTrue(FactsNormalizer.TryParseMoney(new JValue(99), out amount, out currency));
            Assert.IsNull(currency);
            Assert.IsFalse(FactsNormalizer.TryParseMoney(new JValue("-5"), out _, out _));
        }

        [Test]
        public void ABox_GivesMeasuredLengthWidthHeight()
        {
            ObjectFacts facts = ObjectFacts.FromBox(new Vec3(0.9, 0.75, 1.6));
            Assert.AreEqual(1600.0, facts.LengthMm, "the longer horizontal side");
            Assert.AreEqual(900.0, facts.WidthMm);
            Assert.AreEqual(750.0, facts.HeightMm, "y is the height");
            Assert.IsTrue(ObjectFacts.FromBox(new Vec3(0, -1, double.NaN)).IsEmpty);
            Assert.AreEqual(1235.0, ObjectFacts.FromBox(new Vec3(1.2346, 0, 0)).LengthMm, "whole millimetres");
            Assert.AreEqual(3.0, FactsNormalizer.RoundJs(2.5), "half rounds up, as JavaScript's Math.round");
            Assert.AreEqual(-2.0, FactsNormalizer.RoundJs(-2.5));
        }

        [Test]
        public void Merging_RanksAPersonOverAMeasurementOverTheModel()
        {
            var vision = SourcedFacts.Of(new ObjectFacts { Name = "sofa", LengthMm = 2100, Colors = new[] { "grey" } }, FactSource.Vision);
            var measured = SourcedFacts.Of(new ObjectFacts { LengthMm = 1980, WidthMm = 880 }, FactSource.Measured);
            var person = SourcedFacts.Of(new ObjectFacts { Name = "the big sofa" }, FactSource.User);

            SourcedFacts merged = vision.MergedWith(measured, false).MergedWith(person, false);
            Assert.AreEqual(1980.0, merged.Facts.LengthMm, "a measurement replaces the model's estimate");
            Assert.AreEqual(FactSource.Measured, merged.SourceOf("lengthMm"));
            Assert.AreEqual("the big sofa", merged.Facts.Name);
            Assert.AreEqual(FactSource.User, merged.SourceOf("name"));
            CollectionAssert.AreEqual(new[] { "grey" }, merged.Facts.Colors, "what nobody else said stays");

            var laterVision = SourcedFacts.Of(new ObjectFacts { Name = "couch", LengthMm = 2000, Colors = new[] { "blue" } }, FactSource.Vision);
            SourcedFacts again = merged.MergedWith(laterVision, true);
            Assert.AreEqual("the big sofa", again.Facts.Name, "a person's value is never replaced by the model's");
            Assert.AreEqual(1980.0, again.Facts.LengthMm, "nor a measurement");
            CollectionAssert.AreEqual(new[] { "blue" }, again.Facts.Colors, "a more confident sighting replaces the model's earlier value");
            CollectionAssert.AreEqual(new[] { "grey" }, merged.MergedWith(laterVision, false).Facts.Colors, "at equal rank the first stays unless told");
            Assert.IsTrue(again.AnyFromUser);
        }

        // A withdrawal takes the model's facts off a Space Setup volume and keeps the measurement and the person's.
        [Test]
        public void Without_DropsOneSourcesFacts_AndKeepsTheOthersWithTheirSources()
        {
            SourcedFacts merged = SourcedFacts.Of(new ObjectFacts { Name = "sofa", LengthMm = 2100, Colors = new[] { "grey" }, MassG = 40000 }, FactSource.Vision)
                .MergedWith(SourcedFacts.Of(new ObjectFacts { LengthMm = 1980, WidthMm = 880 }, FactSource.Measured), false)
                .MergedWith(SourcedFacts.Of(new ObjectFacts { Brand = "Ikea" }, FactSource.User), false);

            SourcedFacts kept = merged.Without(FactSource.Vision);
            CollectionAssert.AreEqual(new[] { "brand", "lengthMm", "widthMm" }, kept.Facts.PresentKeys());
            Assert.AreEqual(1980.0, kept.Facts.LengthMm, "the measurement stays");
            Assert.AreEqual(FactSource.Measured, kept.SourceOf("lengthMm"));
            Assert.AreEqual("Ikea", kept.Facts.Brand, "and the person's value");
            Assert.AreEqual(FactSource.User, kept.SourceOf("brand"));
            Assert.AreEqual("{\"brand\":\"user\",\"lengthMm\":\"measured\",\"widthMm\":\"measured\"}", kept.SourcesJson().ToString(Newtonsoft.Json.Formatting.None));
            Assert.AreEqual("sofa", merged.Facts.Name, "the facts it came from are unchanged");

            var unsourced = new SourcedFacts();
            unsourced.Facts.Name = "chair";
            Assert.IsTrue(unsourced.Without(FactSource.Vision).Facts.IsEmpty, "a fact with no source said is the model's");
            Assert.AreEqual("chair", unsourced.Without(FactSource.User).Facts.Name);
        }

        [Test]
        public void TheJson_UsesCompanionScansNamesInOrder_AndWholeNumbersStayWhole()
        {
            var facts = new ObjectFacts { HeightMm = 850, Name = "lamp", MassG = 1234.5, Colors = new[] { "white" } };
            facts.Composition = new[] { new KeyValuePair<string, double>("metal", 1) };
            JObject json = facts.ToJson();
            CollectionAssert.AreEqual(new[] { "name", "colors", "composition", "heightMm", "massG" }, json.Properties().Select(p => p.Name));
            Assert.AreEqual(JTokenType.Integer, json["heightMm"].Type, "850, not 850.0");
            Assert.AreEqual(1234.5, (double)json["massG"]);

            ObjectFacts back = ObjectFacts.FromJson(json);
            Assert.AreEqual(json.ToString(), back.ToJson().ToString(), "it reads back");

            JObject sources = SourcedFacts.Of(facts, FactSource.Measured).SourcesJson();
            Assert.AreEqual("measured", (string)sources["heightMm"]);
            Assert.AreEqual(5, sources.Count, "one source per fact");
        }

        [Test]
        public void TheSummaryLine_ReadsLikeTheEditorsCard()
        {
            var facts = new ObjectFacts { LengthMm = 450, WidthMm = 400, HeightMm = 900, MassG = 12000, Colors = new[] { "grey", "black" }, Materials = new[] { "fabric" } };
            Assert.AreEqual("45 × 40 × 90 cm · 12 kg · grey, black · fabric", FactsText.Summary(facts));
            Assert.AreEqual("2 × 0.9 m", FactsText.Dimensions(new ObjectFacts { LengthMm = 2000, WidthMm = 900 }));
            Assert.AreEqual("450 g", FactsText.Mass(450));
            Assert.AreEqual(string.Empty, FactsText.Summary(new ObjectFacts()));
        }
    }
}
