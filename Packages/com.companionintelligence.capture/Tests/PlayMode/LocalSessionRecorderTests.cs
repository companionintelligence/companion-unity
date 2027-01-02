using System;
using System.IO;
using NUnit.Framework;

namespace Companion.Capture.Tests.PlayMode
{
    /// A recording kept on the device is the only copy of its walk, so no later one may be written over it.
    public class LocalSessionRecorderTests
    {
        private const string Device = "pico4pro";
        private static readonly DateTime Started = new DateTime(2026, 12, 14, 10, 15, 0, DateTimeKind.Utc);
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "companion-scan-local-" + Guid.NewGuid().ToString("N"));
            ScanCapture.SessionsRootForTests = _root;
        }

        [TearDown]
        public void TearDown()
        {
            ScanCapture.SessionsRootForTests = null;
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        [Test]
        public void RecordingsThatStartInTheSameSecond_AreAllKept([Values(true, false)] bool sameRecorder)
        {
            var names = new[] { "local-20261214-101500", "local-20261214-101500-2", "local-20261214-101500-3" };
            var recorder = new LocalSessionRecorder();
            for (int i = 0; i < names.Length; i++)
            {
                if (!sameRecorder) recorder = new LocalSessionRecorder(); // as ScanCapture does for each scan
                Assert.IsTrue(recorder.Begin(Device, Started, out string error), error);
                Assert.AreEqual(names[i], recorder.SessionId);
                Assert.IsTrue(ScanServer.IsFolderName(recorder.SessionId));
                for (int line = 0; line <= i; line++) recorder.Append("{\"walk\":" + i + "}");
                recorder.End(Device);
                Assert.IsNull(recorder.Problem);
            }

            Assert.AreEqual(names.Length, Directory.GetDirectories(_root).Length);
            for (int i = 0; i < names.Length; i++)
            {
                string[] lines = File.ReadAllLines(Path.Combine(_root, names[i], "poses.jsonl"));
                Assert.AreEqual(i + 1, lines.Length, names[i]);
                CollectionAssert.AreEqual(new[] { "{\"walk\":" + i + "}" }, new[] { lines[0] });
                string session = File.ReadAllText(Path.Combine(_root, names[i], "session.json"));
                Assert.IsTrue(JsonText.TryGetString(session, "sessionId", out string id));
                Assert.AreEqual(names[i], id);
                StringAssert.Contains("\"poseCount\":" + (i + 1), session);
            }
        }

        [Test]
        public void ARecordingThatIsStillOpen_IsNotWrittenOver()
        {
            using (var first = new LocalSessionRecorder())
            using (var second = new LocalSessionRecorder())
            {
                Assert.IsTrue(first.Begin(Device, Started, out string error), error);
                first.Append("{\"walk\":1}");
                Assert.IsTrue(second.Begin(Device, Started, out error), error);
                second.Append("{\"walk\":2}");
                first.End(Device);
                second.End(Device);

                Assert.AreNotEqual(first.Folder, second.Folder);
                CollectionAssert.AreEqual(new[] { "{\"walk\":1}" }, File.ReadAllLines(Path.Combine(first.Folder, "poses.jsonl")));
                CollectionAssert.AreEqual(new[] { "{\"walk\":2}" }, File.ReadAllLines(Path.Combine(second.Folder, "poses.jsonl")));
            }
        }
    }
}
