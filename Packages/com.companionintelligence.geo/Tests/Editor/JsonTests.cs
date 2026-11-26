using System;
using Companion.Geo.Json;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    public class JsonTests
    {
        [Test]
        public void ReadsEveryKindOfValue()
        {
            JsonNode root = JsonText.Parse("{\"a\": [1, -2.5e2, true, false, null, \"x\\u00e9\\n\\\"\"], \"o\": {\"k\": {}}, \"e\": []}");
            Assert.AreEqual(JsonKind.Object, root.Kind);
            JsonNode a = root["a"];
            Assert.AreEqual(6, a.Count);
            Assert.AreEqual(1, a[0].AsDouble());
            Assert.AreEqual(-250, a[1].AsDouble());
            Assert.IsTrue(a[2].AsBool());
            Assert.IsFalse(a[3].AsBool(true));
            Assert.AreEqual(JsonKind.Null, a[4].Kind);
            Assert.AreEqual("xé\n\"", a[5].AsString());
            Assert.AreEqual(JsonKind.Object, root["o"]["k"].Kind);
            Assert.AreEqual(0, root["e"].Count);
        }

        [Test]
        public void MissingThingsNeverThrow()
        {
            JsonNode root = JsonText.Parse("{\"query\": {}}");
            Assert.IsTrue(root["query"]["geosearch"].IsMissing);
            Assert.AreEqual(0, root["query"]["geosearch"].Items.Count);
            Assert.IsTrue(root["nope"][3]["deeper"].IsMissing);
            Assert.IsTrue(double.IsNaN(root["x"].AsDouble()));
            Assert.IsNull(root["x"].AsString());
            Assert.AreEqual(7, root["x"].AsInt(7));
        }

        [Test]
        public void ANumberIsNotAStringAndAStringIsNotANumber()
        {
            JsonNode root = JsonText.Parse("{\"n\": 12, \"s\": \"12\", \"big\": 1e300}");
            Assert.IsNull(root["n"].AsString());
            Assert.IsTrue(double.IsNaN(root["s"].AsDouble()));
            Assert.AreEqual("12", root["n"].AsIdString());
            Assert.AreEqual("12", root["s"].AsIdString());
            Assert.AreEqual(-1, root["big"].AsInt(-1), "out of int range");
        }

        [TestCase("")]
        [TestCase("{")]
        [TestCase("[1,]")]
        [TestCase("{\"a\" 1}")]
        [TestCase("01")]
        [TestCase("1.")]
        [TestCase("\"\\x\"")]
        [TestCase("tru")]
        [TestCase("{} {}")]
        [TestCase("\"a\nb\"")]
        public void RefusesMalformedJson(string text)
        {
            Assert.Throws<JsonParseException>(() => JsonText.Parse(text));
            Assert.IsFalse(JsonText.TryParse(text, out JsonNode node, out string error));
            Assert.IsTrue(node.IsMissing);
            Assert.IsNotNull(error);
        }

        [Test]
        public void RefusesNestingDeeperThanTheLimit()
        {
            string deep = new string('[', JsonText.MaxDepth + 2) + new string(']', JsonText.MaxDepth + 2);
            Assert.Throws<JsonParseException>(() => JsonText.Parse(deep));
            string ok = new string('[', 50) + new string(']', 50);
            Assert.AreEqual(JsonKind.Array, JsonText.Parse(ok).Kind);
        }

        [Test]
        public void WritesStringsAndNumbersThatReadBack()
        {
            string s = "quote \" backslash \\ newline \n tab \t bell \u0007 line sep \u2028 é";
            Assert.AreEqual(s, JsonText.Parse(JsonText.Quote(s)).AsString());
            foreach (double d in new[] { 0.0, -0.5, 37.8047, -122.443, 1e-7, 123456789.125, double.MaxValue })
            {
                Assert.AreEqual(d, JsonText.Parse(JsonText.Number(d)).AsDouble());
            }
            Assert.AreEqual("null", JsonText.Number(double.NaN));
            Assert.AreEqual("null", JsonText.Quote(null));
        }

        [Test]
        public void ReadsNumbersTheSameUnderAnyCulture()
        {
            System.Globalization.CultureInfo before = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                Assert.AreEqual(37.8047, JsonText.Parse("37.8047").AsDouble());
                Assert.AreEqual("37.8047", JsonText.Number(37.8047));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = before;
            }
        }
    }
}
