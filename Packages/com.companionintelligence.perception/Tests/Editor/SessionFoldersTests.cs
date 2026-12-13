// The scans' folders on the device (SessionFolders): the newest MaxSessions stay, none older than MaxAgeDays, the current
// session, a PICO's local recordings and a scan whose model has not reached the server never go, and a scan the server
// has is kept out of a device backup, while one it has not stays in. Until 2026-12-02 every scan stayed on the device,
// and an iPhone backed them all up to iCloud; the first prune marks the copies of models left then, as nothing says
// whether they were uploaded. DetectionPinnerFolderTests (PlayMode) runs these steps in the order a scan takes them.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Perception.Export;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class SessionFoldersTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime TooOld = Now.AddDays(-SessionFolders.MaxAgeDays - 3);
        private string _root;

        [SetUp]
        public void MakeRoot()
        {
            _root = Path.Combine(Path.GetTempPath(), "companion-scan-sessions-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void RemoveRoot()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        [Test]
        public void TheNewestSessions_Stay_AndTheOldestGo()
        {
            List<string> delete = SessionFolders.ToDelete(HourApart(SessionFolders.MaxSessions + 2), null, Now);

            CollectionAssert.AreEqual(new[] { Name(SessionFolders.MaxSessions), Name(SessionFolders.MaxSessions + 1) }, delete);
        }

        [Test]
        public void TheCurrentSession_IsOneOfThoseKept_WrittenYetOrNot()
        {
            List<SessionFolders.Folder> folders = HourApart(SessionFolders.MaxSessions + 1);

            // Written: it is the newest, and the oldest other goes.
            CollectionAssert.AreEqual(new[] { Name(SessionFolders.MaxSessions) }, SessionFolders.ToDelete(folders, Name(0), Now));
            // Not written yet: it still takes its place, so one more goes.
            CollectionAssert.AreEqual(new[] { Name(SessionFolders.MaxSessions - 1), Name(SessionFolders.MaxSessions) },
                                      SessionFolders.ToDelete(folders, "sess-new", Now));
        }

        [Test]
        public void TheCurrentSession_NeverGoes_HoweverOld()
        {
            var folders = new List<SessionFolders.Folder> { new SessionFolders.Folder("sess-old", TooOld) };

            CollectionAssert.IsEmpty(SessionFolders.ToDelete(folders, "sess-old", Now));
            CollectionAssert.AreEqual(new[] { "sess-old" }, SessionFolders.ToDelete(folders, null, Now));
        }

        [Test]
        public void ASessionLastWrittenMoreThanMaxAgeDaysAgo_Goes()
        {
            DateTime limit = Now.AddDays(-SessionFolders.MaxAgeDays);
            var folders = new List<SessionFolders.Folder>
            {
                new SessionFolders.Folder("sess-recent", limit.AddMinutes(1)),
                new SessionFolders.Folder("sess-old", limit.AddMinutes(-1)),
            };

            CollectionAssert.AreEqual(new[] { "sess-old" }, SessionFolders.ToDelete(folders, null, Now));
        }

        [Test]
        public void ALocalRecording_NeverGoes_AndTakesNoScansPlace()
        {
            // A PICO's recording was never uploaded: its folder is the only copy.
            var folders = new List<SessionFolders.Folder>();
            for (int i = 0; i < SessionFolders.MaxSessions + 3; i++)
            {
                folders.Add(new SessionFolders.Folder(SessionFolders.LocalRecordingPrefix + "20261001-1000" + i.ToString("D2"), TooOld));
            }
            folders.AddRange(HourApart(SessionFolders.MaxSessions));

            CollectionAssert.IsEmpty(SessionFolders.ToDelete(folders, SessionFolders.LocalRecordingPrefix + "20261202-120000", Now));
        }

        [TestCase("..")]
        [TestCase(" padded")]
        [TestCase(".hidden")]
        public void AFolderNoSessionCouldName_IsLeftAlone(string name)
        {
            var folders = new List<SessionFolders.Folder> { new SessionFolders.Folder(name, TooOld) };

            CollectionAssert.IsEmpty(SessionFolders.ToDelete(folders, null, Now));
        }

        [Test]
        public void SessionsWrittenAtOnce_GoByName_HoweverTheFolderIsListed()
        {
            List<SessionFolders.Folder> folders = Enumerable.Range(0, SessionFolders.MaxSessions + 1)
                .Select(i => new SessionFolders.Folder(Name(i), Now.AddHours(-1))).ToList();

            CollectionAssert.AreEqual(new[] { Name(0) }, SessionFolders.ToDelete(folders, null, Now));
            folders.Reverse();
            CollectionAssert.AreEqual(new[] { Name(0) }, SessionFolders.ToDelete(folders, null, Now));
        }

        [Test]
        public void Prune_DeletesTheFolders_AndDatesAFolderByItsNewestFile()
        {
            EarlierCopiesMarked();
            // The folder of "sess-rewritten" is old, but its extras.json was written again an hour ago.
            string rewritten = Folder("sess-rewritten", TooOld, ("extras.json", Now.AddHours(-1)));
            string old = Folder("sess-old", TooOld, ("extras.json", TooOld), ("quest-scan-2026-10-01T10-00-00.glb", TooOld));
            string local = Folder(SessionFolders.LocalRecordingPrefix + "20261001-100000", TooOld, ("poses.jsonl", TooOld));
            string current = Folder("sess-current", TooOld);
            var problems = new List<string>();

            List<string> deleted = SessionFolders.Prune(_root, "sess-current", Now, problems);

            CollectionAssert.AreEqual(new[] { "sess-old" }, deleted);
            CollectionAssert.IsEmpty(problems);
            Assert.IsFalse(Directory.Exists(old));
            Assert.IsTrue(Directory.Exists(rewritten));
            Assert.IsTrue(Directory.Exists(local));
            Assert.IsTrue(Directory.Exists(current));
        }

        [Test]
        public void Prune_BeforeAnySessionIsWritten_DeletesNothing()
        {
            CollectionAssert.IsEmpty(SessionFolders.Prune(Path.Combine(_root, "scan-sessions"), "sess-a", Now));
            CollectionAssert.IsEmpty(SessionFolders.Prune(null, "sess-a", Now));
        }

        [Test]
        public void AScanNotYetUploaded_NeverGoes_AndTakesNoScansPlace()
        {
            // Its upload failed (the server away, a refused sign-in, a scan too big): the device holds its only copy.
            var folders = new List<SessionFolders.Folder>();
            for (int i = 0; i < 3; i++) folders.Add(new SessionFolders.Folder("sess-unsent-" + i, TooOld, notUploaded: true));
            folders.AddRange(HourApart(SessionFolders.MaxSessions + 1));

            // Past MaxSessions and past MaxAgeDays, the three stay; the newest uploaded scans still fill the places.
            CollectionAssert.AreEqual(new[] { Name(SessionFolders.MaxSessions) }, SessionFolders.ToDelete(folders, null, Now));
            CollectionAssert.AreEqual(new[] { Name(SessionFolders.MaxSessions) }, SessionFolders.ToDelete(folders, "sess-unsent-0", Now));
        }

        [Test]
        public void TheCurrentSession_NotYetUploaded_TakesNoScansPlace()
        {
            List<SessionFolders.Folder> folders = HourApart(SessionFolders.MaxSessions);
            folders.Add(new SessionFolders.Folder("sess-new", Now, notUploaded: true));

            CollectionAssert.IsEmpty(SessionFolders.ToDelete(folders, "sess-new", Now));
            // Sent (no mark), it is one of the sessions kept, so the oldest other goes.
            folders[folders.Count - 1] = new SessionFolders.Folder("sess-new", Now);
            CollectionAssert.AreEqual(new[] { Name(SessionFolders.MaxSessions - 1) }, SessionFolders.ToDelete(folders, "sess-new", Now));
        }

        [Test]
        public void Prune_LeavesAFolderMarkedNotUploaded()
        {
            EarlierCopiesMarked();
            string unsent = Folder("sess-unsent", TooOld, ("extras.json", TooOld), ("ios-scan-2026-10-01T10-00-00.glb", TooOld),
                                   (SessionFolders.NotUploadedMarker, TooOld));
            string old = Folder("sess-old", TooOld, ("extras.json", TooOld), ("ios-scan-2026-10-02T10-00-00.glb", TooOld));

            CollectionAssert.AreEqual(new[] { "sess-old" }, SessionFolders.Prune(_root, null, Now));
            Assert.IsTrue(Directory.Exists(unsent));
            Assert.IsFalse(Directory.Exists(old));
        }

        [Test]
        public void TheMark_IsWritten_ThenGoesOnceTheScanIsUploaded_AndTheFolderWithIt()
        {
            string folder = Path.Combine(_root, "sess-a");

            SessionFolders.MarkNotUploaded(folder);
            Assert.IsTrue(SessionFolders.IsNotUploaded(folder), "the folder is made, with the mark");
            Assert.AreEqual(SessionFolders.NotUploadedText, File.ReadAllText(Path.Combine(folder, SessionFolders.NotUploadedMarker)),
                            "it says what it means to a person who finds it");
            File.WriteAllText(Path.Combine(folder, "ios-scan-2026-10-01T10-00-00.glb"), "glTF");
            Age(folder, TooOld);
            CollectionAssert.IsEmpty(SessionFolders.Prune(_root, null, Now), "the only copy stays");

            SessionFolders.MarkUploaded(folder);
            Assert.IsFalse(SessionFolders.IsNotUploaded(folder));
            Age(folder, TooOld);
            CollectionAssert.AreEqual(new[] { "sess-a" }, SessionFolders.Prune(_root, null, Now), "the server has it: it goes in time");

            Assert.DoesNotThrow(() => SessionFolders.MarkUploaded(folder), "a folder gone, or never marked, is left as it is");
            Assert.DoesNotThrow(() => SessionFolders.MarkUploaded(null));
            Assert.IsFalse(SessionFolders.IsNotUploaded(null));
            Assert.Throws<ArgumentException>(() => SessionFolders.MarkNotUploaded(""));
        }

        [Test]
        public void ACopy_IsWrittenMarked_AndASecondCopyOfTheScanReplacesTheFirst()
        {
            string folder = Path.Combine(_root, "sess-a");

            string[] first = SessionFolders.WriteCopy(folder, "ios-scan-2026-12-02T12-00-00.glb", new byte[] { 1 }, "{\"a\":1}", null);

            CollectionAssert.AreEqual(new[] { Path.Combine(folder, "ios-scan-2026-12-02T12-00-00.glb"),
                                              Path.Combine(folder, "ios-scan-2026-12-02T12-00-00.json") }, first);
            Assert.IsTrue(SessionFolders.IsNotUploaded(folder), "the folder is made, marked");
            Assert.AreEqual("{\"a\":1}", File.ReadAllText(first[1]));

            // Sent again with changes, after an upload of the first copy succeeded: marked again, and one copy on the device.
            SessionFolders.MarkUploaded(folder);
            string[] second = SessionFolders.WriteCopy(folder, "ios-scan-2026-12-02T12-05-00.glb", new byte[] { 2 }, "{}", first);

            Assert.IsTrue(SessionFolders.IsNotUploaded(folder));
            CollectionAssert.AreEquivalent(new[] { SessionFolders.NotUploadedMarker, "ios-scan-2026-12-02T12-05-00.glb",
                                                   "ios-scan-2026-12-02T12-05-00.json" },
                                           Directory.GetFiles(folder).Select(Path.GetFileName));
            CollectionAssert.AreEqual(new byte[] { 2 }, File.ReadAllBytes(second[0]));
        }

        [Test]
        public void ACopyThatCannotBeWritten_LeavesItsFolderMarked()
        {
            // The mark comes before the copy: an app ended, or a full disk, while the copy is written leaves the mark.
            string folder = Path.Combine(_root, "sess-a");
            Directory.CreateDirectory(Path.Combine(folder, "ios-scan-2026-12-02T12-00-00.glb")); // stands in the copy's way

            Assert.Catch<Exception>(() => SessionFolders.WriteCopy(folder, "ios-scan-2026-12-02T12-00-00.glb", new byte[] { 1 }, "{}",
                                                                   null));

            Assert.IsTrue(SessionFolders.IsNotUploaded(folder));
            Assert.Throws<ArgumentNullException>(() => SessionFolders.WriteCopy(Path.Combine(_root, "sess-b"), "x.glb", null, "{}", null));
            Assert.IsFalse(Directory.Exists(Path.Combine(_root, "sess-b")), "nothing to copy: no folder, no mark");
        }

        [Test]
        public void WriteCopy_AFailedWriteLeavesTheEarlierFile()
        {
            string folder = Path.Combine(_root, "sess-a");
            string[] first = SessionFolders.WriteCopy(folder, "ios-scan-2026-12-02T12-00-00.glb", new byte[] { 1 }, "{\"a\":1}", null);
            Directory.CreateDirectory(first[0] + ".part"); // stands in the way of the new copy

            Assert.Catch<Exception>(() => SessionFolders.WriteCopy(folder, "ios-scan-2026-12-02T12-00-00.glb", new byte[] { 2 }, "{}", first));

            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(first[0]));
            Assert.AreEqual("{\"a\":1}", File.ReadAllText(first[1]));
            Assert.IsFalse(File.Exists(first[1] + ".part"));
        }

        [Test]
        public void ACopy_IsReported_BeforeTheEarlierOneGoes()
        {
            string folder = Path.Combine(_root, "sess-a");
            string[] first = SessionFolders.WriteCopy(folder, "ios-scan-2026-12-02T12-00-00.glb", new byte[] { 1 }, "{}", null);
            bool both = false;

            string[] second = SessionFolders.WriteCopy(folder, "ios-scan-2026-12-02T12-05-00.glb", new byte[] { 2 }, "{}", first,
                () => both = File.Exists(Path.Combine(folder, "ios-scan-2026-12-02T12-05-00.glb")) &&
                             File.Exists(Path.Combine(folder, "ios-scan-2026-12-02T12-05-00.json")) && File.Exists(first[0]));

            Assert.IsTrue(both, "the new copy in place, the earlier one still there");
            Assert.IsFalse(File.Exists(first[0]));
            Assert.IsTrue(File.Exists(second[0]));
        }

        [Test]
        public void AnUploadedScansFolderAndFiles_AreKeptOutOfABackup()
        {
            string folder = Folder("sess-a", Now, ("extras.json", Now), ("ios-scan-2026-12-02T12-00-00.glb", Now),
                                   ("ios-scan-2026-12-02T12-00-00.json", Now));
            var excluded = new List<string>();
            var included = new List<string>();

            SessionFolders.SetBackup(folder, excluded.Add, included.Add);

            CollectionAssert.AreEquivalent(new[] { folder, Path.Combine(folder, "extras.json"), Path.Combine(folder, "ios-scan-2026-12-02T12-00-00.glb"),
                                                   Path.Combine(folder, "ios-scan-2026-12-02T12-00-00.json") }, excluded);
            Assert.AreEqual(folder, excluded[0], "the folder first, so a file written meanwhile is out with it");
            CollectionAssert.IsEmpty(included);
            CollectionAssert.DoesNotContain(excluded, _root, "the root stays in: a scan not yet uploaded must stay in the backup");
        }

        [Test]
        public void AScanNotYetUploaded_StaysInTheBackup()
        {
            // Its only copy is on the device: a backup is the one other place it can be.
            string folder = Folder("sess-a", Now, ("extras.json", Now), ("ios-scan-2026-12-02T12-00-00.glb", Now),
                                   (SessionFolders.NotUploadedMarker, Now));
            var excluded = new List<string>();
            var included = new List<string>();

            SessionFolders.SetBackup(folder, excluded.Add, included.Add);

            CollectionAssert.IsEmpty(excluded);
            CollectionAssert.AreEquivalent(new[] { folder, Path.Combine(folder, "extras.json"), Path.Combine(folder, "ios-scan-2026-12-02T12-00-00.glb"),
                                                   Path.Combine(folder, SessionFolders.NotUploadedMarker) }, included,
                                           "the folder and each file are put back in, as each may have been left out before");

            SessionFolders.SetBackup(Path.Combine(_root, "sess-missing"), excluded.Add, included.Add);
            Assert.AreEqual(4, included.Count, "a folder that is not there is left alone");
            Assert.Throws<ArgumentNullException>(() => SessionFolders.SetBackup(folder, null, included.Add));
        }

        [Test]
        public void TheFirstPrune_MarksTheModelsAnEarlierVersionLeft_AndKeepsThem()
        {
            // The app before 2026-12-02 marked nothing: a model it kept may be the only copy of a scan whose upload failed.
            string earlier = Folder("sess-earlier", TooOld, ("extras.json", TooOld), ("quest-scan-2026-10-01T10-00-00.glb", TooOld),
                                    ("quest-scan-2026-10-01T10-00-00.json", TooOld));
            string capitals = Folder("sess-capitals", TooOld, ("QUEST-SCAN-2026-10-02T10-00-00.GLB", TooOld));
            string extrasOnly = Folder("sess-extras-only", TooOld, ("extras.json", TooOld));
            string unsent = Folder("sess-unsent", TooOld, ("ios-scan-2026-12-01T10-00-00.glb", TooOld));
            SessionFolders.MarkNotUploaded(unsent);
            Age(unsent, TooOld);
            string local = Folder(SessionFolders.LocalRecordingPrefix + "20261001-100000", TooOld, ("pico-scan-2026-10-01T10-00-00.glb", TooOld));
            string hidden = Folder(".trash", TooOld, ("quest-scan-2026-09-01T10-00-00.glb", TooOld));
            var problems = new List<string>();

            List<string> deleted = SessionFolders.Prune(_root, null, Now, problems);

            CollectionAssert.AreEqual(new[] { "sess-extras-only" }, deleted, "a folder of then without a model goes in time, as an uploaded scan's");
            CollectionAssert.IsEmpty(problems);
            Assert.IsFalse(Directory.Exists(extrasOnly));
            Assert.AreEqual(SessionFolders.EarlierCopyText, File.ReadAllText(Path.Combine(earlier, SessionFolders.NotUploadedMarker)),
                            "past MaxAgeDays, the earlier model stays, marked as one that may not be on the server");
            Assert.IsTrue(SessionFolders.IsNotUploaded(capitals), "a .GLB is a model too");
            Assert.AreEqual(SessionFolders.NotUploadedText, File.ReadAllText(Path.Combine(unsent, SessionFolders.NotUploadedMarker)),
                            "a folder marked already keeps its own words");
            Assert.IsFalse(SessionFolders.IsNotUploaded(local), "a local recording never goes anyway");
            Assert.IsFalse(SessionFolders.IsNotUploaded(hidden), "a folder no session could name is left alone");
            Assert.AreEqual(SessionFolders.EarlierCopiesMarkedText, File.ReadAllText(Path.Combine(_root, SessionFolders.EarlierCopiesMarked)),
                            "the root says it is done");
        }

        [Test]
        public void OnceTheEarlierModelsAreMarked_AnUnmarkedModelGoesInTime()
        {
            // The stamp is there: every folder since has its mark from before its copy was written until its upload succeeded.
            EarlierCopiesMarked();
            string uploaded = Folder("sess-uploaded", TooOld, ("extras.json", TooOld), ("ios-scan-2026-10-01T10-00-00.glb", TooOld));

            CollectionAssert.AreEqual(new[] { "sess-uploaded" }, SessionFolders.Prune(_root, null, Now));
            Assert.IsFalse(Directory.Exists(uploaded));
            Assert.IsTrue(SessionFolders.MarkEarlierCopies(_root), "marking again does nothing");
        }

        [Test]
        public void TheStamp_TakesNoScansPlace()
        {
            EarlierCopiesMarked();
            foreach (SessionFolders.Folder folder in HourApart(SessionFolders.MaxSessions))
            {
                Folder(folder.Name, folder.LastWrittenUtc, ("extras.json", folder.LastWrittenUtc));
            }

            CollectionAssert.IsEmpty(SessionFolders.Prune(_root, null, Now), "the newest MaxSessions, the stamp beside them");
            Folder("sess-new", Now, ("extras.json", Now));
            CollectionAssert.AreEqual(new[] { Name(SessionFolders.MaxSessions - 1) }, SessionFolders.Prune(_root, null, Now));
            Assert.IsTrue(File.Exists(Path.Combine(_root, SessionFolders.EarlierCopiesMarked)), "and it is never deleted");
        }

        [Test]
        public void AnEarlierModelThatCannotBeMarked_StopsEveryDeletion_UntilItIs()
        {
            // A folder named as the marker stands in the marker's way.
            string earlier = Folder("sess-earlier", TooOld, ("quest-scan-2026-10-01T10-00-00.glb", TooOld));
            Directory.CreateDirectory(Path.Combine(earlier, SessionFolders.NotUploadedMarker));
            Age(earlier, TooOld);
            string extrasOnly = Folder("sess-extras-only", TooOld, ("extras.json", TooOld));
            var problems = new List<string>();

            CollectionAssert.IsEmpty(SessionFolders.Prune(_root, null, Now, problems), "any earlier folder may be the only copy until marked");
            Assert.IsTrue(Directory.Exists(extrasOnly));
            Assert.AreEqual(2, problems.Count, string.Join("; ", problems));
            StringAssert.StartsWith("sess-earlier could not be marked not-uploaded", problems[0]);
            StringAssert.StartsWith("nothing was deleted", problems[1]);
            Assert.IsFalse(File.Exists(Path.Combine(_root, SessionFolders.EarlierCopiesMarked)), "so the next prune tries again");

            Directory.Delete(Path.Combine(earlier, SessionFolders.NotUploadedMarker));
            CollectionAssert.AreEqual(new[] { "sess-extras-only" }, SessionFolders.Prune(_root, null, Now));
            Assert.IsTrue(SessionFolders.IsNotUploaded(earlier));
        }

        /// <summary>As on a device whose first prune since 2026-12-02 is done: the root holds the stamp.</summary>
        private void EarlierCopiesMarked()
        {
            Assert.IsTrue(SessionFolders.MarkEarlierCopies(_root));
            Assert.IsTrue(File.Exists(Path.Combine(_root, SessionFolders.EarlierCopiesMarked)));
        }

        /// <summary>Sessions "sess-00" to "sess-(count - 1)", an hour apart, "sess-00" the newest.</summary>
        private static List<SessionFolders.Folder> HourApart(int count)
        {
            return Enumerable.Range(0, count).Select(i => new SessionFolders.Folder(Name(i), Now.AddHours(-1 - i))).ToList();
        }

        private static string Name(int index) => "sess-" + index.ToString("D2");

        /// <summary>A session's folder under the root, holding <paramref name="files"/> each last written at its time, and
        /// itself last written at <paramref name="written"/>.</summary>
        private string Folder(string name, DateTime written, params (string File, DateTime Written)[] files)
        {
            string folder = Path.Combine(_root, name);
            Directory.CreateDirectory(folder);
            foreach ((string file, DateTime fileWritten) in files)
            {
                string path = Path.Combine(folder, file);
                File.WriteAllText(path, "{}");
                File.SetLastWriteTimeUtc(path, fileWritten);
            }
            Directory.SetLastWriteTimeUtc(folder, written);
            return folder;
        }

        /// <summary>Sets the folder and each file in it as last written at <paramref name="written"/>.</summary>
        private static void Age(string folder, DateTime written)
        {
            foreach (string file in Directory.GetFiles(folder)) File.SetLastWriteTimeUtc(file, written);
            Directory.SetLastWriteTimeUtc(folder, written);
        }
    }
}
