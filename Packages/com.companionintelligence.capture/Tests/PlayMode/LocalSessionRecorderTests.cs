using System;
using System.IO;
using NUnit.Framework;

namespace Companion.Capture.Tests.PlayMode
{
    public class LocalSessionRecorderTests
    {
        [Test]
        public void TwoWalksStartingInTheSameSecond_KeepBothRecordings()
        {
            const string device = "pico4pro";
            var started = new DateTime(2026, 12, 14, 10, 15, 0, DateTimeKind.Utc);
            string root = Path.Combine(Path.GetTempPath(), "scan-local-" + Guid.NewGuid().ToString("N"));
            var context = new KeyframeContext { Device = device, HasPoseSource = true, PoseSource = PoseSource.Head };
            string first = KeyframeRecord.ToPoseJson(0, 0, 100, 0, new PoseF(0, 1, 0, 0, 0, 0, 1), context);
            string second = KeyframeRecord.ToPoseJson(0, 0, 200, 0, new PoseF(1, 1, 0, 0, 0, 0, 1), context);
            try
            {
                using (var recorder = new LocalSessionRecorder())
                {
                    Assert.IsTrue(recorder.Begin(device, root, started, out string error), error);
                    Assert.AreEqual("local-20261214-101500", recorder.SessionId);
                    recorder.Append(first);
                    recorder.End(device);
                    string original = recorder.Folder;
                    string metadata = File.ReadAllText(Path.Combine(original, "session.json"));

                    Assert.IsTrue(recorder.Begin(device, root, started, out error), error);
                    StringAssert.StartsWith("local-", recorder.SessionId);
                    Assert.IsTrue(ScanServer.IsFolderName(recorder.SessionId));
                    recorder.Append(second);
                    recorder.End(device);

                    CollectionAssert.AreEqual(new[] { first }, File.ReadAllLines(Path.Combine(original, "poses.jsonl")));
                    Assert.AreEqual(metadata, File.ReadAllText(Path.Combine(original, "session.json")));
                    Assert.AreNotEqual(original, recorder.Folder);
                    CollectionAssert.AreEqual(new[] { second }, File.ReadAllLines(Path.Combine(recorder.Folder, "poses.jsonl")));
                    string saved = File.ReadAllText(Path.Combine(recorder.Folder, "session.json"));
                    Assert.IsTrue(JsonText.TryGetString(saved, "sessionId", out string session));
                    Assert.AreEqual(recorder.SessionId, session);
                }
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
