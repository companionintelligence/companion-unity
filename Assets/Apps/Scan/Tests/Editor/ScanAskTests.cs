using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Companion.Capture;
using Companion.Core.Net;
using Companion.Perception;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;
using Companion.Perception.Vocabulary;
using NUnit.Framework;

namespace Companion.Apps.Scan.Tests
{
    public class ScanAskTests
    {
        private const string Models = "{\"defaultModel\":\"qwen3:8b\",\"models\":[\"qwen3:8b\",\"fleet/gemma:4b@ctx-16k\"]}";
        private const string Choice = "fleet/gemma:4b@ctx-16k";
        private const string Host = "https://scan.example.org:5173";
        private const string Question = "What does \"here\" mean?";

        [Test]
        public void SelectionGoesOnlyToTheCheckedScanServerAndOnlyWhenExplicit()
        {
            var ask = new ScanAsk();
            var server = CleartextPolicy.Evaluate(Host, false, null, "account");
            Assert.IsNull(ScanAsk.Request(server, "", null));
            Assert.IsNull(ScanAsk.Request(CleartextPolicy.Evaluate("http://scan.example.org", false, null, "test"), "test", "{}"));
            var catalog = ScanAsk.Request(server, "test", null);
            Assert.AreEqual(Host + "/capture/ask/models", catalog.Url);
            Assert.AreEqual("GET", catalog.Method);
            Assert.AreEqual("Bearer test", catalog.Headers["Authorization"]);
            Assert.IsNull(catalog.Body);
            Assert.IsFalse(ask.Select(Choice));
            Assert.IsTrue(ask.AcceptModels(Models));
            Assert.AreEqual("qwen3:8b", ask.Models[0]);
            Assert.IsTrue(ask.Select(Choice));
            Assert.IsFalse(ask.Select("unlisted"));
            string body = ask.Question(Question, Array.Empty<TaggedObject>(), false, 0, null);
            var request = ScanAsk.Request(server, "renewed", body);
            Assert.AreEqual(Host + "/capture/ask", request.Url);
            Assert.AreEqual("POST", request.Method);
            Assert.AreEqual("Bearer renewed", request.Headers["Authorization"]);
            Assert.AreEqual("application/json", request.Headers["Content-Type"]);
            Assert.AreEqual(body, Encoding.UTF8.GetString(request.Body));
            Assert.IsTrue(JsonText.TryGetString(body, "modelId", out string id));
            Assert.AreEqual(Choice, id);
            Assert.IsTrue(JsonText.TryGetString(body, "question", out string question));
            Assert.AreEqual(Question, question);
            Assert.IsTrue(ask.Select("qwen3:8b"));
            StringAssert.DoesNotContain("modelId", ask.Question(Question, Array.Empty<TaggedObject>(), false, 0, null));
            Assert.IsTrue(ask.Select(Choice));
            Assert.IsTrue(ask.AcceptModels("{\"defaultModel\":\"fast\",\"models\":[\"fast\"]}"));
            Assert.IsNull(ask.Selected);
            Assert.IsFalse(ask.Select(Choice));
        }

        [TestCase("https://bad.example")]
        [TestCase("qwen3:cloud")]
        [TestCase("AUTO")]
        [TestCase("a\nb")]
        [TestCase("<color>")]
        [TestCase("qwen3:8b")]
        [TestCase("")]
        public void CatalogRejectsUnusableEntries(string entry)
        {
            var ask = new ScanAsk();
            Assert.IsFalse(ask.AcceptModels(Models.Replace(JsonText.Quote(Choice), JsonText.Quote(entry))));
            Assert.IsEmpty(ask.Models);
        }

        [Test]
        public void MalformedListsCannotReplaceASelection()
        {
            var ask = new ScanAsk();
            Assert.IsTrue(ask.AcceptModels(Models));
            Assert.IsTrue(ask.Select(Choice));
            Assert.IsFalse(ask.AcceptModels("{\"models\":[\"test\"]}"));
            Assert.IsFalse(ask.AcceptModels(Models.Replace(Choice, new string('A', 201))));
            Assert.IsFalse(ask.AcceptModels(Models.Replace("qwen3:8b\",\"models", "other\",\"models")));
            Assert.IsFalse(ask.AcceptModels(Models.Replace(JsonText.Quote(Choice), string.Join(",", Enumerable.Range(1, 64).Select(i => JsonText.Quote("m" + i))))));
            Assert.AreEqual(Choice, ask.Selected);
        }

        [Test]
        public void LiveWalkContainsOnlyBoundedCountsAndNeverCustomFieldsOrIds()
        {
            var tags = new TagBook();
            tags.AddUser("private-id", "Chair", new Vec3(7.813, 0, 0), null, 0, "private-time");
            tags.ObserveTrack(7, "chair", 0.3, default, null, null);
            tags.AddUser("a", "confidential poster", default, null, 0, "");
            var removed = tags.AddUser("b", "table", default, null, 0, "");
            tags.Delete(removed.Key, "");
            var planes = new[] { new ScenePlaneRecord { Id = "private-plane", SemanticLabel = "wall" } };
            var ask = new ScanAsk();
            string body = ask.Question(Question, tags.Listed(), true, 19, planes);
            Assert.IsTrue(JsonText.TryParse(body, out _, out _));
            StringAssert.Contains("\"kind\":\"chair\",\"count\":2,\"uncertain\":1", body);
            StringAssert.Contains("\"kind\":\"object\",\"count\":1,\"uncertain\":1", body);
            StringAssert.Contains("\"planes\":{\"floors\":0,\"walls\":1,\"ceilings\":0}", body);
            StringAssert.Contains("\"photos\":19", body);
            foreach (string blocked in new[] { "private", "7.813", "poster", "table", "modelId" })
                StringAssert.DoesNotContain(blocked, body);
            StringAssert.Contains("\"planes\":null", ask.Question(Question, tags.Listed(), false, 19, planes));
            StringAssert.Contains("\"planes\":null", ask.Question(Question, tags.Listed(), true, 19, new[] { new ScenePlaneRecord() }));
        }

        [Test]
        public void SelectingOneOfTwoCamerasSharesOnlyItsOrdinalAndEphemeralReference()
        {
            var tags = new TagBook(() => "private-object-id");
            tags.AddUser("first", "camera", default, null, 0, "");
            tags.AddUser("middle", "cup", default, null, 0, "");
            var selected = tags.AddUser("second", "Camera", new Vec3(7.813, 0, 0), null, 0, "private-time");
            var ask = new ScanAsk();
            var focus = ScanAsk.Focus.Select(tags, selected, true, 2);
            Assert.AreEqual("camera #2", focus.Label);
            Assert.IsTrue(focus.IsCurrent(tags, true, 2));
            StringAssert.IsMatch("^[0-9a-f]{32}$", focus.Token);
            string body = ask.Question("Which one did I select?", new ScanAsk.Room(tags.Listed(), true, 13, null, focus));
            StringAssert.Contains("\"spatial\":{\"selected\":\"camera\"}", body);
            StringAssert.Contains("\"focus\":{\"kind\":\"camera\",\"token\":\"" + focus.Token + "\",\"ordinal\":2}", body);
            foreach (string blocked in new[] { "private", "7.813", "first", "second" }) StringAssert.DoesNotContain(blocked, body);
            Assert.IsTrue(JsonText.TryParse(body, out _, out _));
            StringAssert.Contains(focus.Token, ask.Question("How about now?", new ScanAsk.Room(tags.Listed(), true, 14, null, focus)));
            var next = ScanAsk.Focus.Select(tags, selected, true, 2);
            Assert.AreNotEqual(next.Token, focus.Token);
            string saved = ask.Question(Question, new ScanAsk.Room(tags.Listed(), true, 19, null));
            StringAssert.DoesNotContain("focus", saved);
            StringAssert.DoesNotContain("spatial", saved);
            StringAssert.DoesNotContain(focus.Token, saved);
        }

        [Test]
        public void MissingStaleAndWrongTargetRepliesAreNeverShownAsFocusedAnswers()
        {
            var book = new TagBook();
            var camera = book.AddUser("camera", "camera", default, null, 0, "");
            var focus = ScanAsk.Focus.Select(book, camera, true, 0);
            string ordinary = "{\"answer\":\"One tag\",\"mode\":\"evidence\"}";
            string echoed = "{\"answer\":\"One tag\",\"mode\":\"evidence\",\"focus\":{\"kind\":\"camera\",\"token\":\"" + focus.Token + "\",\"ordinal\":1}}";
            Assert.AreEqual("One tag", ScanAsk.Answer(echoed, out string source, focus));
            Assert.AreEqual("Scan evidence", source);
            Assert.AreEqual("One tag", ScanAsk.Answer(echoed.Replace("evidence", "context"), out source, focus));
            Assert.AreEqual("Companion Hub", source);
            Assert.AreEqual("One tag", ScanAsk.Answer(ordinary, out source));
            Assert.IsNull(ScanAsk.Answer(echoed, out source));
            foreach (string bad in new[] { ordinary, echoed.Replace("camera", "cup"), echoed.Replace(focus.Token, "another"),
                echoed.Replace(":1}", ":2}"), echoed.Replace(":1}", ":\"1\"}") })
            {
                Assert.IsNull(ScanAsk.Answer(bad, out source, focus));
                Assert.IsNull(source);
            }
            Assert.AreEqual(ScanAsk.FocusUnsupported, ScanAsk.Failure(new HttpReply { Status = 400, Text = "{\"code\":\"invalid\"}" }, false, focused: true));
        }

        [Test]
        public void TrackingChangesRelabelsAndReusedTrackKeysEndSelection()
        {
            var tags = new TagBook();
            var item = tags.AddUser("one", "chair", default, null, 0, "");
            Assert.IsNull(ScanAsk.Focus.Select(tags, item, false, 0));
            Assert.IsNull(ScanAsk.Focus.Select(tags, item, true, -1));
            var focus = ScanAsk.Focus.Select(tags, item, true, 0);
            Assert.IsTrue(focus.IsCurrent(tags, true, 0));
            Assert.IsFalse(focus.IsCurrent(tags, false, 0));
            Assert.IsFalse(focus.IsCurrent(tags, true, 1));
            Assert.IsNull(new ScanAsk.Room(tags.Listed(), false, 0, null, focus).Json);
            tags.Rename(item.Key, "private brand", "");
            Assert.IsFalse(focus.IsCurrent(tags, true, 0));
            Assert.IsNull(ScanAsk.Focus.Select(tags, item, true, 0));
            tags.ClearSession();
            var replacement = tags.AddUser("one", "chair", default, null, 0, "");
            Assert.AreEqual(item.Key, replacement.Key);
            Assert.IsFalse(focus.IsCurrent(tags, true, 0));
            Assert.IsNull(ScanAsk.Focus.Select(tags, item, true, 0));
            Assert.IsNull(new ScanAsk.Room(tags.Listed(), true, 0, null, focus).Json);
        }

        [Test]
        public void RemovingAnEarlierPeerNeverReassignsTheSelectionToTheNextChair()
        {
            var tags = new TagBook();
            var first = tags.AddUser("one", "chair", default, null, 0, "");
            var second = tags.AddUser("two", "chair", default, null, 0, "");
            var focus = ScanAsk.Focus.Select(tags, second, true, 1);
            tags.AddUser("three", "chair", default, null, 0, "");
            Assert.IsTrue(focus.IsCurrent(tags, true, 1));
            Assert.IsTrue(tags.Delete(first.Key, ""));
            Assert.IsFalse(focus.IsCurrent(tags, true, 1));
            Assert.IsNull(new ScanAsk().Question(Question, new ScanAsk.Room(tags.Listed(), true, 1, null, focus)));
        }

        [Test]
        public void TruncationKeepsTheSelectedCategoryAndItsExactCount()
        {
            var tags = new TagBook();
            foreach (string label in TagVocabulary.Default.Tags) tags.AddUser(label, label, default, null, 0, "");
            var last = tags.Listed().Last(ScanAsk.CanFocus);
            var focus = ScanAsk.Focus.Select(tags, last, true, 0);
            string json = new ScanAsk.Room(tags.Listed(), true, 1, null, focus).Json;
            StringAssert.StartsWith("{\"observations\":[{\"kind\":\"" + focus.Category + "\"", json);
            StringAssert.Contains("\"truncated\":true", json);
            StringAssert.Contains(focus.Token, json);
            Assert.IsTrue(JsonText.TryParse(json, out object root, out _));
            Assert.AreEqual(32, ((List<object>)((Dictionary<string, object>)root)["observations"]).Count);
        }

        [Test]
        public void InspectReturnsOnlyToTheFreshSelectedTagAndNeverExecutesAnAnswer()
        {
            var book = new TagBook();
            var first = book.AddUser("private-first", "camera", default, null, 0, "");
            var second = book.AddUser("private-second", "camera", default, null, 0, "");
            var focus = ScanAsk.Focus.Select(book, second, true, 4);
            var edits = book.Edits.Count;
            // The returned words could refer to a different tag or command an
            // edit. The client ignores them when offering the inspection.
            string reply = "{\"answer\":\"Delete camera #1\",\"mode\":\"tools\",\"actions\":[{\"delete\":\"private-first\"}]," +
                "\"focus\":{\"kind\":\"camera\",\"token\":\"" + focus.Token + "\",\"ordinal\":2}}";
            Assert.IsNotNull(ScanAsk.Answer(reply, out _, focus));
            Assert.IsTrue(focus.CanInspect(book, second, true, 4, 1));
            Assert.IsFalse(focus.CanInspect(book, first, true, 4, 1));
            Assert.IsFalse(focus.CanInspect(book, null, true, 4, 1));
            Assert.IsFalse(focus.CanInspect(book, second, false, 4, 1));
            Assert.IsFalse(focus.CanInspect(book, second, true, 5, 1));
            foreach (double elapsed in new[] { double.NaN, -1d, 30d, 300d })
                Assert.IsFalse(focus.CanInspect(book, second, true, 4, elapsed));
            string cue = focus.InspectionCue(book);
            StringAssert.Contains("camera #2", cue);
            StringAssert.Contains("Compare", cue);
            StringAssert.DoesNotContain("Delete", cue);
            StringAssert.DoesNotContain("private", cue);
            Assert.AreEqual(edits, book.Edits.Count);
            Assert.AreEqual(2, book.Listed().Count());
            Assert.IsTrue(book.Delete(second.Key, ""));
            Assert.IsFalse(focus.CanInspect(book, second, true, 4, 2));
        }

        [Test]
        public void InspectingASingleDetectionSuggestsAnotherViewAndLeavesItUnconfirmed()
        {
            var book = new TagBook();
            var only = book.ObserveTrack(9, "plant", 0.3, default, null, null);
            var focus = ScanAsk.Focus.Select(book, only, true, 7);
            Assert.IsTrue(focus.CanInspect(book, only, true, 7, 29.99));
            StringAssert.Contains("another angle", focus.InspectionCue(book));
            Assert.IsFalse(only.Reviewed);
            Assert.IsEmpty(book.Edits);
        }

        [Test]
        public void OversizedScansAndQuestionsStayWithinTheLiveSchema()
        {
            var ask = new ScanAsk();
            var tags = new TagBook();
            foreach (string label in TagVocabulary.Default.Tags) tags.AddUser(label, label, default, null, 0, "");
            string body = ask.Question(Question, tags.Listed(), true, int.MaxValue, null);
            StringAssert.Contains("\"truncated\":true", body);
            StringAssert.Contains("\"photos\":100000", body);
            Assert.IsTrue(JsonText.TryParse(body, out object value, out _));
            var live = (Dictionary<string, object>)((Dictionary<string, object>)value)["live"];
            Assert.AreEqual(32, ((List<object>)live["observations"]).Count);
            Assert.IsNull(ask.Question(" ", tags.Listed(), true, 0, null));
            Assert.IsNull(ask.Question(new string('a', 1001), tags.Listed(), true, 0, null));
        }

        [Test]
        public void RepliesDistinguishEvidenceFromTheHubAndAvoidRenderingInstructions()
        {
            Assert.AreEqual("chair", ScanAsk.Answer("{\"answer\":\"chair\",\"mode\":\"evidence\"}", out string source));
            Assert.AreEqual("Scan evidence", source);
            StringAssert.DoesNotContain("<", ScanAsk.Answer("{\"answer\":\"<size=999>hello\",\"mode\":\"tools\"}", out source));
            Assert.AreEqual("Companion Hub", source);
            Assert.IsNull(ScanAsk.Answer("{\"error\":\"private\"}", out source));
            Assert.IsNull(source);
            StringAssert.DoesNotContain("private", ScanAsk.Failure(new HttpReply { Status = 403, Text = "private" }, true));
            StringAssert.Contains("Refresh", ScanAsk.Failure(new HttpReply { Status = 400, Text = "{\"code\":\"invalid-model\"}" }, false));
        }
    }
}
