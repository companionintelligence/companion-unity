// The keyframes kept on the device when their upload fails (KeyframeQueue), so a scan that loses the server for a while
// loses no frames: each was dropped after its third try (review of the iOS clients, 2026-12-02, U-12). Each test keeps
// its queue in a folder of its own under the system's temporary folder, and deletes it.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class KeyframeQueueTests
    {
        private const string Server = "https://scan.example.org:5173";
        private const string OtherServer = "https://other.example.org:5173";

        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "companion-keyframe-queue-" + Guid.NewGuid().ToString("N"), KeyframeQueue.FolderName);
        }

        [TearDown]
        public void TearDown()
        {
            string root = Path.GetDirectoryName(_folder);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        private static byte[] Jpeg(int size, byte fill = 0x42)
        {
            var bytes = new byte[size];
            for (int i = 0; i < size; i++) bytes[i] = fill;
            bytes[0] = 0xFF;
            bytes[1] = 0xD8;
            return bytes;
        }

        private static string Meta(int index) => "{\"index\":" + index + ",\"epoch\":0}";

        private static void Add(KeyframeQueue queue, string sessionId, int index, int jpegBytes = 100, byte[] depth = null, string server = Server)
        {
            Assert.IsTrue(queue.TryAdd(server, sessionId, index, Jpeg(jpegBytes), Meta(index), depth, out string why), why);
        }

        [Test]
        public void RelaunchOnAnotherEndpoint_CannotClaimOrEvictAPhotoBeforeItsCountWasSaved()
        {
            // The two endpoints can share a host, a local owner and even a server-generated session id.
            const string owner = ScanQueueOwner.Public;
            const string original = Server + "/old/";
            const string other = Server + "/new/";
            const string session = "sess-first";
            string text = null;
            var queued = new KeyframeQueue(_folder);
            var pending = new PendingFinalizeStore(() => text, value => text = value, queued.HasFrameFiles);
            for (int i = 0; i < PendingFinalizeStore.MaxScans; i++)
                pending.Put(new PendingFinalize
                {
                    SessionId = i == 0 ? session : "sess-" + i, Server = original, Owner = owner,
                    Stage = PendingStage.Recording, SavedAtUtc = DateTime.UtcNow, QueuedFrames = i == 0 ? 0 : 1,
                });
            Add(queued, session, 0, depth: new byte[] { 1, 2 }, server: original);
            // Process death between the queue commit and the pending counter write.
            var files = new KeyframeQueue(_folder);
            var reopened = new PendingFinalizeStore(() => text, value => text = value, files.HasFrameFiles);
            Assert.IsTrue(files.HasFrameFiles(original, session));
            Assert.IsFalse(files.HasFrameFiles(other, session));
            Assert.IsFalse(reopened.CanBegin(owner));
            Assert.IsFalse(reopened.CanBegin(owner, session));
            Assert.IsFalse(reopened.TryPut(new PendingFinalize { Server = other, Owner = owner, SessionId = "ninth" }));
            Assert.IsFalse(reopened.TryPut(new PendingFinalize { Server = other, Owner = owner, SessionId = session }));
            Assert.IsFalse(reopened.Find(session).CanResume(other, owner));
            Assert.IsEmpty(files.Keyframes(other, session));

            List<PendingFinalize> kept = reopened.All();
            Assert.AreEqual(0, files.RemoveSessionsExcept((server, id) =>
                kept.Exists(record => record.SessionId == id && record.Server == server)));
            Assert.IsTrue(reopened.Find(session).CanResume(original, owner));
            QueuedKeyframe frame = files.Keyframes(original, session).Single();
            Assert.IsTrue(files.TryRead(frame, out byte[] jpeg, out string meta, out byte[] depth, out string why), why);
            CollectionAssert.AreEqual(Jpeg(100), jpeg);
            Assert.AreEqual(Meta(0), meta);
            CollectionAssert.AreEqual(new byte[] { 1, 2 }, depth);
            Assert.IsTrue(files.Remove(frame));
            Assert.IsTrue(reopened.CanBegin(owner));
        }

        [Test]
        public void AKeyframe_IsKeptWhole_AndReadBackAsItWasToGoUp()
        {
            var queue = new KeyframeQueue(_folder);
            byte[] jpeg = Jpeg(300, 0x11);
            byte[] depth = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
            string meta = "{\"index\":4,\"depth\":{\"width\":256,\"height\":192}}";
            Assert.IsTrue(queue.TryAdd(Server, "sess-a", 4, jpeg, meta, depth, out string why), why);

            List<QueuedKeyframe> kept = queue.Keyframes(Server, "sess-a");
            Assert.AreEqual(1, kept.Count);
            Assert.AreEqual(4, kept[0].Index);
            Assert.AreEqual(Server, kept[0].Server);
            Assert.AreEqual("sess-a", kept[0].SessionId);
            Assert.IsTrue(kept[0].HasDepth);
            Assert.AreEqual(jpeg.Length + Encoding.UTF8.GetByteCount(meta) + depth.Length, kept[0].Bytes);
            Assert.AreEqual(kept[0].Bytes, queue.Bytes());

            Assert.IsTrue(queue.TryRead(kept[0], out byte[] jpegBack, out string metaBack, out byte[] depthBack, out why), why);
            CollectionAssert.AreEqual(jpeg, jpegBack);
            Assert.AreEqual(meta, metaBack);
            CollectionAssert.AreEqual(depth, depthBack);

            Add(queue, "sess-a", 5);
            Assert.IsTrue(queue.TryRead(queue.Keyframes(Server, "sess-a")[1], out _, out _, out byte[] none, out why), why);
            Assert.IsNull(none, "a keyframe without a depth map has none");
        }

        [Test]
        public void KeptKeyframes_GoOldestFirst_AndAreThereAfterARelaunch()
        {
            var queue = new KeyframeQueue(_folder);
            Add(queue, "sess-a", 9);
            Add(queue, "sess-a", 2);
            Add(queue, "sess-a", 5);
            CollectionAssert.AreEqual(new[] { 2, 5, 9 }, queue.Keyframes(Server, "sess-a").Select(k => k.Index));

            // Nothing is held in memory: a queue made at the next launch finds them.
            var relaunched = new KeyframeQueue(_folder);
            CollectionAssert.AreEqual(new[] { 2, 5, 9 }, relaunched.Keyframes(Server, "sess-a").Select(k => k.Index));
            Assert.AreEqual(3, relaunched.Count(Server, "sess-a"));
            Assert.AreEqual(3, relaunched.Count());
            QueuedSession session = relaunched.Sessions().Single();
            Assert.AreEqual(Server, session.Server);
            Assert.AreEqual("sess-a", session.SessionId);
            Assert.AreEqual(3, session.Count);
        }

        [Test]
        public void AKeyframeSent_IsForgotten_AndTheLastTakesItsSessionsFolder()
        {
            var queue = new KeyframeQueue(_folder);
            Add(queue, "sess-a", 0);
            Add(queue, "sess-a", 1);
            List<QueuedKeyframe> kept = queue.Keyframes(Server, "sess-a");
            Assert.IsTrue(queue.Remove(kept[0]));
            Assert.IsFalse(queue.Remove(kept[0]), "only once");
            CollectionAssert.AreEqual(new[] { 1 }, queue.Keyframes(Server, "sess-a").Select(k => k.Index));
            Assert.AreEqual(1, Directory.GetDirectories(_folder).Length);

            Assert.IsTrue(queue.Remove(kept[1]));
            Assert.AreEqual(0, queue.Count());
            Assert.IsEmpty(queue.Sessions());
            Assert.AreEqual(0, Directory.GetDirectories(_folder).Length, "nothing of the session is left on the device");
        }

        [Test]
        public void TheQueue_IsBounded_ByCountAcrossSessions()
        {
            var queue = new KeyframeQueue(_folder, maxFrames: 3);
            Add(queue, "sess-a", 0);
            Add(queue, "sess-a", 1);
            Add(queue, "sess-b", 0);
            Assert.IsFalse(queue.TryAdd(Server, "sess-b", 1, Jpeg(100), Meta(1), null, out string why));
            StringAssert.Contains("3 keyframes", why);
            Assert.AreEqual(3, queue.Count(), "nothing of the refused one is kept");
            Add(queue, "sess-a", 1); // the same keyframe again replaces it, so it fits
            Assert.AreEqual(3, queue.Count());
        }

        [Test]
        public void AServerSetAside_TakesNoneOfAnothersRoom()
        {
            var queue = new KeyframeQueue(_folder, maxFrames: 2) { SetAside = server => server == Server };
            Add(queue, "sess-a", 0);
            Add(queue, "sess-a", 1);

            Add(queue, "sess-b", 0, server: OtherServer);
            Add(queue, "sess-b", 1, server: OtherServer);
            Assert.IsFalse(queue.TryAdd(OtherServer, "sess-b", 2, Jpeg(100), Meta(2), null, out _), "its own bound holds");
        }

        [Test]
        public void TheQueue_IsBounded_ByBytes()
        {
            int meta = Encoding.UTF8.GetByteCount(Meta(0));
            var queue = new KeyframeQueue(_folder, maxBytes: 2 * (1000 + meta) + 10);
            Add(queue, "sess-a", 0, 1000);
            Add(queue, "sess-a", 1, 1000);
            Assert.IsFalse(queue.TryAdd(Server, "sess-a", 2, Jpeg(1000), Meta(2), null, out string why));
            StringAssert.Contains("MB", why);
            Assert.AreEqual(2, queue.Count());
            Assert.LessOrEqual(queue.Bytes(), queue.MaxBytes);
            Assert.AreEqual(128L * 1024 * 1024, KeyframeQueue.DefaultMaxBytes);
            Assert.AreEqual(300, KeyframeQueue.DefaultMaxFrames);
        }

        [Test]
        public void TheSameKeyframeAgain_ReplacesTheOneKept()
        {
            var queue = new KeyframeQueue(_folder);
            Add(queue, "sess-a", 3, 100, new byte[] { 1, 2, 3 });
            Add(queue, "sess-a", 3, 200);
            QueuedKeyframe kept = queue.Keyframes(Server, "sess-a").Single();
            Assert.IsFalse(kept.HasDepth, "the depth map of the one it replaced goes with it");
            Assert.IsTrue(queue.TryRead(kept, out byte[] jpeg, out _, out _, out string why), why);
            Assert.AreEqual(200, jpeg.Length);
        }

        [Test]
        public void AKeyframeCutOffWhileItWasBeingKept_IsNeverListed_AndItsStrayFilesGo()
        {
            var queue = new KeyframeQueue(_folder);
            Add(queue, "sess-a", 0);
            string session = Directory.GetDirectories(_folder).Single();
            // The app ended between the image and the meta, and while a temporary file was being written.
            File.WriteAllBytes(Path.Combine(session, "00001.jpg"), Jpeg(50));
            File.WriteAllBytes(Path.Combine(session, "00001.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(session, "00002.json.part"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(session, "notes.txt"), new byte[] { 1 });

            CollectionAssert.AreEqual(new[] { 0 }, queue.Keyframes(Server, "sess-a").Select(k => k.Index));
            CollectionAssert.AreEquivalent(new[] { "00000.jpg", "00000.json", "session.json" },
                                           Directory.GetFiles(session).Select(Path.GetFileName));
        }

        [Test]
        public void TwoServersSessions_StayApart_AndAnIdLeadsNowhereOutsideTheQueue()
        {
            var queue = new KeyframeQueue(_folder);
            Add(queue, "sess-a", 0);
            Add(queue, "sess-a", 0, server: OtherServer);
            Add(queue, "sess-a", 1, server: OtherServer);
            Assert.AreEqual(1, queue.Count(Server, "sess-a"));
            Assert.AreEqual(2, queue.Count(OtherServer, "sess-a"));

            Add(queue, "../../../outside", 0);
            Assert.AreEqual(1, queue.Count(Server, "../../../outside"));
            string root = Path.GetDirectoryName(_folder);
            CollectionAssert.AreEquivalent(new[] { KeyframeQueue.FolderName }, Directory.GetFileSystemEntries(root).Select(Path.GetFileName),
                                           "every session's folder is inside the queue's");
            Assert.AreEqual(3, queue.Sessions().Count);
        }

        [Test]
        public void ExplicitCleanup_ReportsAnObstruction_AndConfirmsDeletionAfterRetry()
        {
            var queue = new KeyframeQueue(_folder);
            Add(queue, "sess-a", 0);
            string folder = Directory.GetDirectories(_folder).Single();
            Directory.Move(folder, folder + ".held");
            File.WriteAllText(folder, "blocked");
            Assert.IsFalse(queue.TryRemoveSession(Server, "sess-a"));
            File.Delete(folder);
            Directory.Move(folder + ".held", folder);

            Add(queue, "sess-a", 0, server: OtherServer);
            Assert.IsTrue(queue.TryRemoveSession(Server, "sess-a"));
            Assert.IsFalse(Directory.Exists(folder));
            Assert.IsTrue(queue.TryRemoveSession(Server, "sess-a"), "already absent");
            Assert.AreEqual(1, queue.Count(OtherServer, "sess-a"));
        }

        [Test]
        public void ASession_IsForgottenWhole_AndOnlyThosePendingAreKept()
        {
            var queue = new KeyframeQueue(_folder);
            Add(queue, "sess-a", 0);
            Add(queue, "sess-a", 1);
            Add(queue, "sess-b", 0);
            Add(queue, "sess-c", 0, server: OtherServer);
            Assert.AreEqual(2, queue.RemoveSession(Server, "sess-a"));
            Assert.AreEqual(0, queue.Count(Server, "sess-a"));
            Assert.AreEqual(0, queue.RemoveSession(Server, "sess-a"));

            int removed = queue.RemoveSessionsExcept((server, id) => server == OtherServer);
            Assert.AreEqual(1, removed, "sess-b: nothing waits for it");
            CollectionAssert.AreEqual(new[] { "sess-c" }, queue.Sessions().Select(s => s.SessionId));
        }

        [Test]
        public void AFolderThatDoesNotSayWhoseItIs_IsDeleted()
        {
            var queue = new KeyframeQueue(_folder);
            Add(queue, "sess-a", 0);
            string stray = Path.Combine(_folder, "not-a-session");
            Directory.CreateDirectory(stray);
            File.WriteAllBytes(Path.Combine(stray, "00000.jpg"), Jpeg(10));
            Assert.AreEqual(1, queue.Sessions().Count);
            Assert.IsFalse(Directory.Exists(stray));
        }

        [Test]
        public void TheQueuesFolder_IsHandedToTheCallerWhenASessionsFolderIsMade()
        {
            // ScanCapture keeps it out of the device's backups there.
            var made = new List<string>();
            var queue = new KeyframeQueue(_folder, folderMade: made.Add);
            Add(queue, "sess-a", 0);
            Add(queue, "sess-a", 1);
            Add(queue, "sess-b", 0);
            CollectionAssert.AreEqual(new[] { _folder, _folder }, made, "once per session's folder");
        }

        [Test]
        public void AFailureTheServerMayTakeLater_IsKept_AndARefusalIsNot()
        {
            foreach (long later in new long[] { 0, -1, 500, 502, 503, 504, 408, 429, 401, 403 })
            {
                Assert.IsTrue(KeyframeQueue.Keeps(later, "{\"error\":\"later\"}"), later.ToString());
                Assert.IsTrue(KeyframeQueue.Keeps(later, null), later + " with no body");
            }
            foreach (long refused in new long[] { 400, 409, 413, 415, 422 })
            {
                Assert.IsFalse(KeyframeQueue.Keeps(refused, "{\"error\":\"Missing image field\"}"), refused.ToString());
            }
            Assert.IsFalse(KeyframeQueue.Keeps(404, "{\"error\":\"Session not found\"}"), "the session is gone, and its frames with it");
        }

        // The old rule went by the status alone, so a stranger's 404 deleted a kept keyframe, and its 200 counted it as sent.
        [TestCase(200L, "<!doctype html><title>Sign in to this network</title>")]
        [TestCase(204L, "")]
        [TestCase(302L, null)]
        [TestCase(404L, "404 page not found\n")]
        [TestCase(404L, "{\"message\":\"Cannot POST /sessions/sess-a/keyframes\",\"error\":\"Not Found\",\"statusCode\":404}")]
        [TestCase(404L, "{\"error\":\"Scan not found\"}")]
        [TestCase(405L, "<h1>405 Not Allowed</h1>")]
        [TestCase(405L, "{\"error\":\"Method Not Allowed\"}")]
        [TestCase(400L, "<h1>400 Bad Request</h1>")]
        [TestCase(400L, null)]
        [TestCase(421L, "{\"error\":\"This server does not answer to that name\"}")]
        public void AnAnswerThatIsNotTheServersOwnRefusal_KeepsTheKeyframe(long status, string body)
        {
            Assert.IsTrue(KeyframeQueue.Keeps(status, body));
        }

        [Test]
        public void TooLarge_IsARefusal_OnlyInTheServersOwnWords()
        {
            Assert.IsFalse(KeyframeQueue.Keeps(413, "{\"error\":\"Request body exceeds limit\"}"));
            // A proxy in front of the server says it of the same body every time, but something else that has the server's
            // address says it too: ScanCapture asks the server for the session before it drops the keyframe.
            Assert.IsTrue(KeyframeQueue.Keeps(413, "<h1>413 Request Entity Too Large</h1>"));
            Assert.IsTrue(KeyframeQueue.Keeps(413, null));
        }

        [Test]
        public void BadArguments_AreRefused()
        {
            Assert.Throws<ArgumentException>(() => new KeyframeQueue(""));
            Assert.Throws<ArgumentOutOfRangeException>(() => new KeyframeQueue(_folder, maxFrames: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new KeyframeQueue(_folder, maxBytes: 0));
            var queue = new KeyframeQueue(_folder);
            Assert.IsFalse(queue.TryAdd(Server, "", 0, Jpeg(10), Meta(0), null, out _));
            Assert.IsFalse(queue.TryAdd(Server, "sess-a", -1, Jpeg(10), Meta(0), null, out _));
            Assert.IsFalse(queue.TryAdd(Server, "sess-a", 0, new byte[0], Meta(0), null, out _));
            Assert.IsFalse(Directory.Exists(_folder), "nothing is made for a keyframe that is not kept");
            Assert.IsEmpty(queue.Keyframes(Server, "sess-a"));
            Assert.IsFalse(queue.TryRead(null, out _, out _, out _, out _));
        }
    }
}
