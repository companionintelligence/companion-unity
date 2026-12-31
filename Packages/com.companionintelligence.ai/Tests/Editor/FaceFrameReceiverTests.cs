using System.IO;
using System.Linq;
using Companion.AI.Json;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    public class FaceFrameReceiverTests
    {
        [Test]
        public void CrossEngineSequenceIsAtomicAndEachPoseReplacesTheLast()
        {
            var data = JsonNode.Parse(File.ReadAllText(TestPaths.Combine("Tests", "Editor", "face-conformance.json")));
            CollectionAssert.AreEqual(data["channels"].Items.Select(c => c.AsString), FaceFrameReceiver.Channels);
            Assert.AreEqual(52, FaceFrameReceiver.Channels.Distinct().Count());
            var receiver = new FaceFrameReceiver();
            JsonNode last = null;
            foreach (var test in data["cases"].Items)
            {
                string name = test["name"].AsString;
                bool expected = test["accept"].AsBool.Value;
                var frame = test["frame"];
                Assert.AreEqual(expected, receiver.TryAcceptFrame(frame), name);
                if (expected) last = frame;
                Assert.AreEqual(last["generation"].AsLong.Value, receiver.Generation, name);
                Assert.AreEqual(last["sample"].AsLong.Value, receiver.Sample, name);
                Assert.AreEqual(last["state"].AsString == "pose", receiver.Posing, name);
                Assert.AreEqual(last["weights"].Count, receiver.Weights.Count, name);
                foreach (var channel in last["weights"].Members)
                    Assert.AreEqual((float)channel.Value.AsNumber.Value, receiver.Weights[channel.Key], name);
            }
        }

        const string First = "{\"schema\":\"ci.face.v1\",\"generation\":1,\"sample\":0,\"state\":\"pose\",\"weights\":{}}";

        [Test]
        public void StopCanArriveFirstAndOnlyANewSessionClearsRetirement()
        {
            var receiver = new FaceFrameReceiver();
            Assert.IsTrue(receiver.TryAccept(First.Replace("pose", "stop")));
            Assert.IsFalse(receiver.TryAccept(First));
            receiver.ResetSession();
            Assert.IsTrue(receiver.TryAccept(First));
            receiver.Retire();
            Assert.IsFalse(receiver.TryAccept(First.Replace(":0", ":1")));
            receiver.ResetSession();
            Assert.IsTrue(receiver.TryAccept(First));
        }

        [Test]
        public void RejectsMalformedAndNonFiniteFrames()
        {
            var receiver = new FaceFrameReceiver();
            foreach (var value in new[] { "NaN", "1e310", "[]", "null", "{}", "\"0\"" })
                Assert.IsFalse(receiver.TryAccept(First.Replace("{}", "{\"jawOpen\":" + value + "}")), value);
            Assert.IsFalse(receiver.TryAccept(null));
            Assert.IsFalse(receiver.TryAccept(First + "x"));
            Assert.IsFalse(receiver.TryAccept(First.Replace("{}", "null")));
            Assert.IsFalse(receiver.TryAccept(First.Replace(":0", ":2147483648")));
            Assert.IsFalse(receiver.TryAccept(First.Replace(":1", ":2147483648")));
            Assert.IsTrue(receiver.TryAccept(First));
        }
    }
}
