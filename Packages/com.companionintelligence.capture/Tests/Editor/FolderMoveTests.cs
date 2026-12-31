// The scans' folders moved from an Android phone's external app folder, which another app with the storage permission can
// read on Android 9 and older, to its internal storage (FolderMove, ScanFolders). What waited in the old folder is all in
// the new one afterwards, wherever the app ended meanwhile, and nothing stays behind for the other app. Each test has a
// "device" of its own under the system's temporary folder: `files` is the external folder and `no_backup` the internal one.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class FolderMoveTests
    {
        private const string Server = "https://scan.example.org:5173";
        private static readonly byte[] Depth = { 0x89, 0x50, 1, 2 };

        private string _device;
        private string _old;
        private string _new;

        [SetUp]
        public void SetUp()
        {
            _device = Path.Combine(Path.GetTempPath(), "companion-folder-move-" + Guid.NewGuid().ToString("N"));
            _old = Path.Combine(_device, "files", KeyframeQueue.FolderName);
            _new = Path.Combine(_device, "no_backup", KeyframeQueue.FolderName);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_device)) Directory.Delete(_device, true);
        }

        [Test]
        public void WhatWaits_IsInTheNewFolder_AndNothingStaysInTheOldOne()
        {
            Dictionary<string, string> waiting = TwoScansWait();

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);

            Assert.IsNull(problem);
            CollectionAssert.AreEquivalent(waiting, Files(_new));
            AssertOnlyTheNewFolder();
            var queue = new KeyframeQueue(_new);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, queue.Keyframes(Server, "sess-a").Select(k => k.Index));
            Assert.IsTrue(queue.TryRead(queue.Keyframes(Server, "sess-b").Single(), out byte[] jpeg, out string meta, out byte[] depth, out string why), why);
            CollectionAssert.AreEqual(Jpeg(7), jpeg);
            Assert.AreEqual(Meta(7), meta);
            CollectionAssert.AreEqual(Depth, depth);

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out problem), "the next start");
            CollectionAssert.AreEquivalent(waiting, Files(_new), "nothing is left to move");
        }

        [Test]
        public void NothingWaits_AndNothingIsMade()
        {
            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem));
            Assert.IsNull(problem);
            Assert.IsFalse(Directory.Exists(_device));
        }

        [Test]
        public void EndedWhileItCopied_TheNextStartMovesEverything()
        {
            Dictionary<string, string> waiting = TwoScansWait();
            // The first files of one scan are copied, the last of them half written.
            string part = _new + FolderMove.PartSuffix;
            string[] some = waiting.Keys.OrderBy(f => f, StringComparer.Ordinal).Take(3).ToArray();
            CopyFiles(_old, part, some);
            File.WriteAllBytes(Path.Combine(part, some.Last()), new byte[] { 0x7B });

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);

            CollectionAssert.AreEquivalent(waiting, Files(_new));
            AssertOnlyTheNewFolder();
        }

        [Test]
        public void EndedOnceTheCopiesWereInPlace_TheyStay_AndTheOldOnesGo()
        {
            Dictionary<string, string> waiting = TwoScansWait();
            CopyFiles(_old, _new, waiting.Keys);
            // The old ones say nothing any more: here one cut short.
            File.WriteAllBytes(Path.Combine(_old, waiting.Keys.OrderBy(f => f, StringComparer.Ordinal).Last()), new byte[] { 0x7B });

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);

            CollectionAssert.AreEquivalent(waiting, Files(_new));
            AssertOnlyTheNewFolder();
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(5)]
        public void EndedWhileItDeletedTheOldFolder_TheRestOfItGoes_AndWaitsNoMore(int deleted)
        {
            Dictionary<string, string> waiting = TwoScansWait();
            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);
            CopyFiles(_new, _old + FolderMove.OldSuffix, waiting.Keys.OrderBy(f => f, StringComparer.Ordinal).Skip(deleted));
            // The server has one of the scans since.
            Assert.AreEqual(3, new KeyframeQueue(_new).RemoveSession(Server, "sess-a"));
            Dictionary<string, string> left = Files(_new);

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out problem), problem);

            CollectionAssert.AreEquivalent(left, Files(_new), "it does not come back");
            AssertOnlyTheNewFolder();
        }

        [Test]
        public void WhenAFileCannotBeCopied_TheOldFolderIsUsed_Whole_AndTheNextStartTriesAgain()
        {
            Dictionary<string, string> waiting = TwoScansWait();
            string last = Path.Combine(_old, waiting.Keys.OrderBy(f => f, StringComparer.Ordinal).Last());

            using (new FileStream(last, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.AreEqual(_old, FolderMove.Run(_old, _new, out string problem));
                Assert.IsNotEmpty(problem ?? "", "the log says why");
            }

            CollectionAssert.AreEquivalent(waiting, Files(_old), "every file still waits where it was");
            Assert.IsFalse(Directory.Exists(_new), "and no half of them is taken for the whole");
            Assert.IsFalse(Directory.Exists(_new + FolderMove.PartSuffix), "nor left taking up room");

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string later), later);
            CollectionAssert.AreEquivalent(waiting, Files(_new));
            AssertOnlyTheNewFolder();
        }

        [Test]
        public void WhatCameToTheOldFolderSince_IsMovedToo()
        {
            Keep(_new, "sess-new", 0);
            Keep(_old, "sess-old", 4);
            Dictionary<string, string> all = Files(_new).Concat(Files(_old)).ToDictionary(f => f.Key, f => f.Value);

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);

            CollectionAssert.AreEquivalent(all, Files(_new));
            AssertOnlyTheNewFolder();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FailedRetirement_DoesNotBringBackAWithdrawnScan(bool merge)
        {
            if (merge) Keep(_new, "sess-new", 0);
            TwoScansWait();
            // A file at the retirement path blocks the rename on every platform.
            string blocker = _old + FolderMove.OldSuffix;
            File.WriteAllText(blocker, "busy");
            string active = FolderMove.Run(_old, _new, out string problem);
            Assert.IsNotEmpty(problem);
            Assert.AreEqual(3, new KeyframeQueue(active).RemoveSession(Server, "sess-a"));
            Dictionary<string, string> left = Files(active);

            Assert.AreEqual(active, FolderMove.Run(_old, _new, out problem));
            CollectionAssert.AreEquivalent(left, Files(active), "still blocked");
            File.Delete(blocker);
            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out problem), problem);
            Assert.IsNull(problem);
            CollectionAssert.AreEquivalent(left, Files(_new), "cleanup now succeeds");
            AssertOnlyTheNewFolder();
        }

        [Test]
        public void EndedDuringPublication_ResumesOnlyWhatHasNotBeenSeen()
        {
            TwoScansWait();
            Keep(_new, "sess-new", 0);
            string pending = Path.Combine(_new + FolderMove.ReadySuffix, FolderMove.Payload);
            CopyFiles(_old, pending, Files(_old).Keys);
            string first = Directory.GetDirectories(pending, "*sess-a").Single();
            Directory.Move(first, Path.Combine(_new, Path.GetFileName(first)));
            Assert.AreEqual(3, new KeyframeQueue(_new).RemoveSession(Server, "sess-a"));

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);
            Assert.IsNull(problem);
            var queue = new KeyframeQueue(_new);
            Assert.IsEmpty(queue.Keyframes(Server, "sess-a"));
            Assert.AreEqual(1, queue.Keyframes(Server, "sess-b").Count);
            Assert.AreEqual(1, queue.Keyframes(Server, "sess-new").Count);
            AssertOnlyTheNewFolder();
        }

        [Test]
        public void EndedAfterRetirement_DoesNotBlockAnotherMigration()
        {
            TwoScansWait();
            Directory.CreateDirectory(_new + FolderMove.ReadySuffix);
            Directory.Move(_old, _old + FolderMove.OldSuffix);
            Keep(_new, "sess-new", 0);
            Dictionary<string, string> left = Files(_new);

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);
            Assert.IsNull(problem);
            CollectionAssert.AreEquivalent(left, Files(_new));
            AssertOnlyTheNewFolder();
        }

        [Test]
        public void AScanWithPhotosInBothFolders_KeepsThemAll()
        {
            Keep(_new, "sess-a", 0);
            Keep(_old, "sess-a", 0, Depth);
            for (int i = 1; i < 3; i++) Keep(_old, "sess-a", i, Depth);
            string inTheNew = Directory.GetFiles(_new, "00000.jpg", SearchOption.AllDirectories).Single();
            File.WriteAllBytes(inTheNew, Jpeg(9));

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);

            Assert.IsNull(problem);
            CollectionAssert.AreEqual(Jpeg(9), File.ReadAllBytes(inTheNew), "a file the new folder has stays as it is there");
            var queue = new KeyframeQueue(_new);
            List<QueuedKeyframe> kept = queue.Keyframes(Server, "sess-a");
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, kept.Select(k => k.Index));
            Assert.IsTrue(queue.TryRead(kept[2], out byte[] jpeg, out string meta, out byte[] depth, out string why), why);
            CollectionAssert.AreEqual(Jpeg(2), jpeg);
            Assert.AreEqual(Meta(2), meta);
            CollectionAssert.AreEqual(Depth, depth);
            AssertOnlyTheNewFolder();
        }

        [Test]
        public void AScanWithPhotosInBothFolders_WhenOneCannotBeCopied_TheNextStartMovesTheRest()
        {
            Keep(_new, "sess-a", 0);
            for (int i = 1; i < 3; i++) Keep(_old, "sess-a", i);
            string last = Directory.GetFiles(_old, "00002.json", SearchOption.AllDirectories).Single();

            using (new FileStream(last, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem));
                Assert.IsNotEmpty(problem ?? "", "the log says why");
                Assert.IsTrue(File.Exists(last), "nothing of the old folder goes before all of it is copied");
                Assert.AreEqual(1, new KeyframeQueue(_new).Keyframes(Server, "sess-a").Count,
                    "nothing of a failed merge is published");
            }
            Assert.IsFalse(Directory.Exists(_new + FolderMove.PartSuffix));

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string later), later);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, new KeyframeQueue(_new).Keyframes(Server, "sess-a").Select(k => k.Index));
            AssertOnlyTheNewFolder();
        }

        [TestCase("walk-1.glb", false, TestName = "AScanSentSinceItWasMoved_IsNotMarkedAsUnsentAgain")]
        [TestCase("walk-2.glb", true, TestName = "AModelThatOnlyTheOldFolderHas_ComesWithItsMark")]
        public void AScansFolderInBothPlaces(string modelInTheOld, bool marked)
        {
            string sent = Path.Combine(_new, "sess-a");
            string old = Path.Combine(_old, "sess-a");
            Directory.CreateDirectory(sent);
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(sent, "walk-1.glb"), "model");
            File.WriteAllText(Path.Combine(old, modelInTheOld), "model");
            File.WriteAllText(Path.Combine(old, FolderMove.NotUploadedMarker), "not sent");

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);

            Assert.IsTrue(File.Exists(Path.Combine(sent, "walk-1.glb")));
            Assert.IsTrue(File.Exists(Path.Combine(sent, modelInTheOld)));
            Assert.AreEqual(marked, File.Exists(Path.Combine(sent, FolderMove.NotUploadedMarker)));
            AssertOnlyTheNewFolder();
        }

        [Test]
        public void APhotoOfAnySize_IsCopiedWhole()
        {
            var photo = new byte[400 * 1024 + 7];
            new Random(5).NextBytes(photo);
            Directory.CreateDirectory(_old);
            File.WriteAllBytes(Path.Combine(_old, "photo.jpg"), photo);
            File.WriteAllBytes(Path.Combine(_old, "empty.jpg"), new byte[0]);

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);

            CollectionAssert.AreEqual(photo, File.ReadAllBytes(Path.Combine(_new, "photo.jpg")));
            Assert.AreEqual(0, new FileInfo(Path.Combine(_new, "empty.jpg")).Length);
            AssertOnlyTheNewFolder();
        }

        [Test]
        public void TheFilesKeepTheirTimes_AndSoDoTheirFolders()
        {
            // SessionFolders deletes the scans written longest ago first.
            Keep(_old, "sess-a", 0);
            var written = new DateTime(2026, 11, 20, 8, 30, 0, DateTimeKind.Utc);
            string folder = Directory.GetDirectories(_old).Single();
            foreach (string file in Directory.GetFiles(folder)) File.SetLastWriteTimeUtc(file, written);
            Directory.SetLastWriteTimeUtc(folder, written.AddMinutes(1));

            Assert.AreEqual(_new, FolderMove.Run(_old, _new, out string problem), problem);

            string moved = Directory.GetDirectories(_new).Single();
            foreach (string file in Directory.GetFiles(moved)) Assert.AreEqual(written, File.GetLastWriteTimeUtc(file), file);
            Assert.AreEqual(written.AddMinutes(1), Directory.GetLastWriteTimeUtc(moved));
        }

        /// Two scans' keyframes wait in the old folder, one with a depth map. Returns the folder's files.
        private Dictionary<string, string> TwoScansWait()
        {
            for (int i = 0; i < 3; i++) Keep(_old, "sess-a", i);
            Keep(_old, "sess-b", 7, Depth);
            return Files(_old);
        }

        private static void Keep(string folder, string session, int index, byte[] depth = null)
        {
            Assert.IsTrue(new KeyframeQueue(folder).TryAdd(Server, session, index, Jpeg(index), Meta(index), depth, out string why), why);
        }

        private static byte[] Jpeg(int index) => new byte[] { 0xFF, 0xD8, (byte)index, 0xFF, 0xD9 };

        private static string Meta(int index) => "{\"index\":" + index + "}";

        /// The files in `folder`, by their paths in it, with what they hold.
        private static Dictionary<string, string> Files(string folder) =>
            Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .ToDictionary(f => f.Substring(folder.Length + 1), f => Convert.ToBase64String(File.ReadAllBytes(f)));

        private static void CopyFiles(string from, string to, IEnumerable<string> files)
        {
            foreach (string file in files.ToArray())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(to, file)));
                File.Copy(Path.Combine(from, file), Path.Combine(to, file));
            }
        }

        private void AssertOnlyTheNewFolder()
        {
            CollectionAssert.IsEmpty(Directory.GetFileSystemEntries(Path.GetDirectoryName(_old)), "the other app finds nothing");
            CollectionAssert.AreEqual(new[] { _new }, Directory.GetFileSystemEntries(Path.GetDirectoryName(_new)), "and no copy is left over");
        }
    }
}
