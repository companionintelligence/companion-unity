// The app's side of the Scan contract (Tests/Fixtures~/scan-contract, read with ScanContract): each request the capture
// package sends, built with the code that sends it and checked field by field against the contract (names, types,
// whether required, the values the server takes), and each reply in the contract read with the parser the app reads it
// with. Companion-Scan's tests/unit/server/scan_contract.test.ts makes the same calls against its server, so a field
// that changes on either side fails the other side's tests once tools/sync-scan-contract.sh has copied the change, and
// at once when COMPANION_SCAN_DIR names a Companion-Scan checkout. The sidecar and /infer are perception's
// (ScanSidecarContractTests there).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class ScanContractTests
    {
        private const string Session = "SESSION";
        private const string ScanFile = "SCANFILE";

        /// A path as the contract writes it, with `:id` for the session id and `:filename` for a scan's.
        private static string Route(string path)
        {
            return path.Replace(Session, ":id").Replace(ScanFile, ":filename");
        }

        private static long Status(object value)
        {
            return (long)(double)value;
        }

        // ── The folder ───────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheReadme_ListsEveryFile_AndItsVersionIsTheOneThisCodeIsWrittenTo()
        {
            int version = ScanContract.Readme(out List<string> files);
            Assert.AreEqual(ScanServer.ContractVersion, version,
                            "a new contract version: check the app against it, then raise ScanServer.ContractVersion");
            List<string> inFolder = Names(ScanContract.Directory).Where(name => name != "README.md").ToList();
            files.Sort(StringComparer.Ordinal);
            CollectionAssert.AreEqual(files, inFolder, "the README's Files list is the folder");
            foreach (string name in files)
            {
                Assert.AreEqual((double)version, ScanContract.Number(ScanContract.Load(name), "version"), name + " is of contract version " + version);
            }
        }

        [Test]
        public void WithCompanionScanDir_TheCopyIsTheCheckoutsOwn_ButForLineEndings()
        {
            string checkout = ScanContract.ScanCheckout;
            if (checkout == null) Assert.Ignore("COMPANION_SCAN_DIR is not set");
            string theirs = Path.Combine(checkout, ScanContract.ScanCopy);
            Assert.IsTrue(System.IO.Directory.Exists(theirs), theirs + " is not there: is COMPANION_SCAN_DIR a Companion-Scan checkout?");
            List<string> ours = Names(ScanContract.Directory);
            CollectionAssert.AreEqual(Names(theirs), ours, "the copy holds the checkout's files: run tools/sync-scan-contract.sh " + checkout);
            // This repository keeps the copy with LF, and Git for Windows checks Companion-Scan's files out with CRLF.
            byte[] Lf(string path) => File.ReadAllBytes(path).Where(b => b != '\r').ToArray();
            foreach (string name in ours)
            {
                Assert.IsTrue(Lf(Path.Combine(theirs, name)).SequenceEqual(Lf(Path.Combine(ScanContract.Directory, name))),
                              name + " differs from the checkout's: run tools/sync-scan-contract.sh " + checkout);
            }
        }

        /// The folder's files, by name, in order; Finder's hidden files are not the contract's.
        private static List<string> Names(string directory)
        {
            List<string> names = System.IO.Directory.GetFiles(directory).Select(path => Path.GetFileName(path))
                                                     .Where(name => !name.StartsWith(".", StringComparison.Ordinal)).ToList();
            names.Sort(StringComparer.Ordinal);
            return names;
        }

        [Test]
        public void TheCheck_FindsARenamedRetypedMissingOrUnlistedField_AndLetsAnOptionalOneBeAbsent()
        {
            var fields = new Dictionary<string, string>
            {
                ["index"] = "integer", ["pose"] = "object", ["pose.x"] = "number", ["list"] = "array?", ["list[]"] = "object",
                ["list[].id"] = "string", ["free"] = "object?",
            };
            CollectionAssert.IsEmpty(Problems("{\"index\":1,\"pose\":{\"x\":0.5}}", fields, true));
            CollectionAssert.IsEmpty(Problems("{\"index\":1,\"pose\":{\"x\":2},\"free\":{\"anything\":[1]}}", fields, true),
                                     "an integer is a number; an object with nothing listed under it is not looked into");
            CollectionAssert.AreEqual(new[] { "index is missing", "idx is not in the contract" }, Problems("{\"idx\":1,\"pose\":{\"x\":0.5}}", fields, true));
            CollectionAssert.AreEqual(new[] { "index is number, and the contract says integer" }, Problems("{\"index\":1.5,\"pose\":{\"x\":0.5}}", fields, true));
            CollectionAssert.AreEqual(new[] { "list[].id is missing" }, Problems("{\"index\":1,\"pose\":{\"x\":0.5},\"list\":[{\"id\":\"a\"},{}]}", fields, true));
            CollectionAssert.IsEmpty(Problems("{\"index\":1,\"pose\":{\"x\":0.5},\"extra\":true}", fields, false), "a reply may carry more");
            CollectionAssert.AreEqual(new[] { "a[].b is \"y\", not one of [\"x\"]" },
                                      ScanContract.ValueProblems(ScanContract.Parse("{\"a\":[{\"b\":\"x\"},{\"b\":\"y\"}]}", "a"),
                                                                 new Dictionary<string, List<object>> { ["a[].b"] = new List<object> { "x" } }));
        }

        private static List<string> Problems(string json, Dictionary<string, string> fields, bool closed)
        {
            return ScanContract.ShapeProblems(ScanContract.Parse(json, "the document"), fields, closed);
        }

        // ── POST /sessions ───────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void OpeningASession_SendsTheContractsBody_AndReadsTheSessionIdOfItsReply()
        {
            var call = ScanContract.Load("session-create.json");
            Assert.AreEqual("POST " + ScanServer.SessionsPath, ScanContract.Text(call, "call"));
            Assert.AreEqual(ScanServer.JsonContentType, ScanContract.Text(call, "request.headers.Content-Type"), "the type CreateSession sends");
            object body = ScanContract.Parse(ScanServer.CreateSessionJson, "the body of POST /sessions");
            ScanContract.AssertFits(body, ScanContract.Fields(call, "request.fields"), true, "the body of POST /sessions");
            CollectionAssert.IsEmpty(ScanContract.Differences(ScanContract.At(call, "request.example"), body, 0));

            Assert.IsTrue(ScanServer.TryParseSessionId(ScanContract.Show(ScanContract.At(call, "reply.example")), out string id));
            Assert.AreEqual(ScanContract.Text(call, "reply.example.sessionId"), id);
            Assert.IsTrue(ScanServer.IsFolderName(id), "the device keeps the session's files in a folder of that name");
        }

        // ── POST /sessions/:id/keyframes ─────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheContractsExampleKeyframe_IsWhatKeyframeRecordWrites()
        {
            var contract = ScanContract.Load("keyframe-meta.json");
            object example = ScanContract.At(contract, "example");
            double N(string path) => ScanContract.Number(example, path);
            string T(string path) => ScanContract.Text(example, path);

            var pose = new PoseF((float)N("pose.position.x"), (float)N("pose.position.y"), (float)N("pose.position.z"),
                                 (float)N("pose.rotation.x"), (float)N("pose.rotation.y"), (float)N("pose.rotation.z"), (float)N("pose.rotation.w"));
            var intrinsics = new FrameIntrinsics
            {
                FovYDeg = (float)N("intrinsics.fovYDeg"),
                Aspect = (float)N("intrinsics.aspect"),
                Width = (int)N("intrinsics.width"),
                Height = (int)N("intrinsics.height"),
                SourceWidth = (int)N("intrinsics.sourceWidth"),
                SourceHeight = (int)N("intrinsics.sourceHeight"),
                HasPinhole = true,
                Fx = N("intrinsics.fx"),
                Fy = N("intrinsics.fy"),
                Cx = N("intrinsics.cx"),
                Cy = N("intrinsics.cy"),
                Source = IntrinsicsSource.Runtime,
            };
            Assert.AreEqual(KeyframeRecord.IntrinsicsSourceName(IntrinsicsSource.Runtime), T("intrinsics.source"));
            Assert.AreEqual(KeyframeRecord.PoseSourceName(PoseSource.Camera), T("poseSource"));
            Assert.AreEqual(KeyframeContext.NativeMetric, T("scaleMode"));
            var context = new KeyframeContext
            {
                ScaleMode = KeyframeContext.NativeMetric,
                Device = T("device"),
                PoseSource = PoseSource.Camera,
                HasPoseSource = true,
                WriteIntrinsicsSource = true,
                ImageTimestamp = N("imageTimestamp"),
                FrameTimestampNs = (long)N("frameTimestampNs"),
                TrackingState = T("trackingState"),
                BatteryLevel = N("battery.level"),
                BatteryStatus = T("battery.status"),
            };

            string json = KeyframeRecord.ToJson((int)N("index"), N("timestamp"), N("capturedAt"), (int)N("epoch"), pose, intrinsics, context);
            object written = ScanContract.Parse(json, "the record");
            // A float the app keeps (the pose, the field of view) is written with its own digits.
            List<string> differences = ScanContract.Differences(example, written, 1e-6);
            Assert.IsEmpty(differences, "KeyframeRecord writes the contract's example as it is:\n  " + string.Join("\n  ", differences) + "\n" + json);
            ScanContract.AssertFits(written, ScanContract.Fields(contract, "fields"), true, "the record", ScanContract.Values(contract, "values"));
        }

        [Test]
        public void EveryFieldAKeyframeRecordCanCarry_IsInTheContract_WithItsType()
        {
            var contract = ScanContract.Load("keyframe-meta.json");
            Dictionary<string, string> fields = ScanContract.Fields(contract, "fields");
            Dictionary<string, List<object>> values = ScanContract.Values(contract, "values");
            var pose = new PoseF(0.1f, 1.5f, -0.2f, 0f, 0.38268343f, 0f, 0.92387953f);
            var pinhole = new PinholeIntrinsics(452.25, 452.75, 319.5, 239.5, 640, 480);
            var everything = new KeyframeContext
            {
                ScaleMode = KeyframeContext.NativeMetric,
                Device = "quest3",
                PoseSource = PoseSource.HeadAndLens,
                HasPoseSource = true,
                WriteIntrinsicsSource = true,
                Camera = "left",
                ImageTimestamp = 12.5,
                FrameTimestampNs = 12_500_000_000L,
                HeadPose = new PoseF(0f, 1.6f, 0f, 0f, 0f, 0f, 1f),
                Lens = new LensFacts
                {
                    CameraId = "50",
                    Translation = new[] { 0.032f, -0.01f, -0.05f },
                    Rotation = new[] { 0f, 0f, 0f, 1f },
                    Reference = 2,
                    Calibration = new[] { 452.25f, 452.75f, 319.5f, 239.5f, 0f },
                    MetaSource = 0,
                    MetaPosition = 1,
                },
                TrackingState = "tracking",
                BatteryLevel = 0.5,
                BatteryStatus = "charging",
                ThermalStatus = 1,
                ThermalHeadroom = 0.4,
                Depth = new KeyframeDepthRecord
                {
                    Intrinsics = new PinholeIntrinsics(160.5, 160.5, 80, 60, 160, 120),
                    Pose = new PoseF(0f, 1.6f, 0f, 0f, 0f, 0f, 1f),
                    TimestampNs = 12_499_000_000L,
                    NearM = 0.1,
                    FarM = 5,
                },
            };
            foreach (IntrinsicsSource source in Enum.GetValues(typeof(IntrinsicsSource)))
            {
                string record = KeyframeRecord.ToJson(5, 1764670530000, 1764670530123, 1, pose, FrameIntrinsics.FromPinhole(pinhole, 1280, 960, source), everything);
                ScanContract.AssertFits(ScanContract.Parse(record, "a record"), fields, true, "a record with every field, intrinsics from " + source, values);
            }

            KeyframeContext withoutDepth = everything;
            withoutDepth.Depth = null;
            withoutDepth.DepthMissing = "no-depth-frame";
            string missing = KeyframeRecord.ToJson(6, 1764670530000, 1764670530123, 1, pose, FrameIntrinsics.FromPinhole(pinhole, 1280, 960, IntrinsicsSource.Calibration), withoutDepth);
            ScanContract.AssertFits(ScanContract.Parse(missing, "a record"), fields, true, "a record whose depth map is missing", values);

            string web = KeyframeRecord.ToJson(0, 1764670530000, 1764670530123, 0, pose, FrameIntrinsics.FromFieldOfView(60f, 1280, 720, 1920, 1080));
            ScanContract.AssertFits(ScanContract.Parse(web, "a record"), fields, true, "the web client's shape, as the Aura scaffold writes it", values);
        }

        [Test]
        public void AKeyframeUpload_SendsTheContractsParts_UnderTheirNames()
        {
            var call = ScanContract.Load("keyframe-upload.json");
            Assert.AreEqual("POST " + Route(ScanServer.KeyframesPath(Session)), ScanContract.Text(call, "call"));
            Dictionary<string, object> parts = ScanContract.Object(call, "request.parts");
            CollectionAssert.AreEquivalent(new[] { ScanServer.ImagePart, ScanServer.MetaPart, ScanServer.DepthPart }, parts.Keys,
                                           "the parts UploadKeyframe sends");

            Assert.AreEqual("file", ScanContract.Text(parts, ScanServer.ImagePart + ".kind"));
            Assert.AreEqual(true, ScanContract.At(parts, ScanServer.ImagePart + ".required"), "every keyframe has its JPEG");
            Assert.AreEqual(ScanServer.JpegType, ScanContract.Text(parts, ScanServer.ImagePart + ".contentType"));
            Assert.AreEqual(ScanServer.UploadFileName(7), ScanContract.WithIndex(ScanContract.Text(parts, ScanServer.ImagePart + ".fileName"), 7));

            Assert.AreEqual("json", ScanContract.Text(parts, ScanServer.MetaPart + ".kind"));
            Assert.AreEqual(true, ScanContract.At(parts, ScanServer.MetaPart + ".required"), "every keyframe has its record");
            Assert.AreEqual("keyframe-meta.json", ScanContract.Text(parts, ScanServer.MetaPart + ".shape"), "KeyframeRecord's shape");

            Assert.AreEqual("file", ScanContract.Text(parts, ScanServer.DepthPart + ".kind"));
            Assert.AreEqual(false, ScanContract.At(parts, ScanServer.DepthPart + ".required"), "only a device that measures depth sends one");
            Assert.AreEqual(ScanServer.PngType, ScanContract.Text(parts, ScanServer.DepthPart + ".contentType"));
            Assert.AreEqual(ScanServer.DepthUploadFileName(7), ScanContract.WithIndex(ScanContract.Text(parts, ScanServer.DepthPart + ".fileName"), 7));

            ScanContract.AssertFits(ScanContract.At(call, "reply.example"), ScanContract.Fields(call, "reply.fields"), false, "the reply's example");
            Assert.AreEqual((double)ScanServer.MaxKeyframesPerSession, ScanContract.Number(ScanContract.Load("limits.json"), "maxKeyframesPerSession"),
                            "the indices the server takes");
        }

        [Test]
        public void OnlyTheContractsReply_SaysAKeyframeIsOnTheServer()
        {
            // A kept keyframe is deleted from the device once its upload lands, so nothing else may pass for that.
            Dictionary<string, object> example = ScanContract.Object(ScanContract.Load("keyframe-upload.json"), "reply.example");
            int index = (int)ScanContract.Number(example, "index");
            string reply = ScanContract.Show(example);
            Assert.IsTrue(ScanServer.IsKeyframeReply(reply, index));
            Assert.IsFalse(ScanServer.IsKeyframeReply(reply, index + 1), "another keyframe's");
            foreach (string field in new[] { "ok", "index" })
            {
                var without = new Dictionary<string, object>(example);
                without.Remove(field);
                Assert.IsFalse(ScanServer.IsKeyframeReply(ScanContract.Show(without), index), "without " + field);
            }
            var refused = new Dictionary<string, object>(example) { ["ok"] = false };
            Assert.IsFalse(ScanServer.IsKeyframeReply(ScanContract.Show(refused), index), "not taken");
            foreach (string other in new[] { null, "", "ok", "[]", "true", "<!doctype html><html></html>", "{\"ok\":\"true\",\"index\":\"0\"}" })
            {
                Assert.IsFalse(ScanServer.IsKeyframeReply(other, index), other ?? "no body");
            }
        }

        // ── POST /upload-scan ────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void AScanUpload_SendsTheContractsParts_NamedByItsKey()
        {
            var call = ScanContract.Load("scan-upload.json");
            Assert.AreEqual("POST " + ScanServer.UploadScanPath, ScanContract.Text(call, "call"));
            Dictionary<string, object> parts = ScanContract.Object(call, "request.parts");
            CollectionAssert.AreEquivalent(new[] { ScanServer.ScanFilePart, ScanServer.ScanMetadataPart }, parts.Keys, "the parts UploadScan sends");
            Assert.AreEqual("file", ScanContract.Text(parts, ScanServer.ScanFilePart + ".kind"));
            Assert.AreEqual(true, ScanContract.At(parts, ScanServer.ScanFilePart + ".required"));
            Assert.AreEqual(ScanServer.GlbType, ScanContract.Text(parts, ScanServer.ScanFilePart + ".contentType"));
            StringAssert.EndsWith(".glb", ScanContract.Text(parts, ScanServer.ScanFilePart + ".fileName"));
            Assert.AreEqual("json", ScanContract.Text(parts, ScanServer.ScanMetadataPart + ".kind"));
            Assert.AreEqual("scan-sidecar.json", ScanContract.Text(parts, ScanServer.ScanMetadataPart + ".shape"), "ScanExport's sidecar (perception checks it)");

            CollectionAssert.AreEqual(new[] { ScanServer.UploadKeyHeader }, ScanContract.Object(call, "request.headers").Keys, "the header UploadScan names it by");
            Assert.AreEqual(ScanContract.Text(ScanContract.Load("limits.json"), "uploadKeyHeader"), ScanServer.UploadKeyHeader);
        }

        [Test]
        public void TheUploadKey_IsTheSessionIdAndTheGlbsSha256_OrNoSession()
        {
            byte[] abc = Encoding.ASCII.GetBytes("abc");
            const string AbcSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
            Assert.AreEqual("sess-6f1c2a9e:" + AbcSha256, ScanServer.UploadKey("sess-6f1c2a9e", abc));
            Assert.AreEqual(ScanServer.UploadKey("s", abc), ScanServer.UploadKey("s", Encoding.ASCII.GetBytes("abc")), "the same GLB, the same key: every attempt sends it");
            Assert.AreNotEqual(ScanServer.UploadKey("s", abc), ScanServer.UploadKey("s", Encoding.ASCII.GetBytes("abd")), "another GLB is another upload");
            foreach (string unusable in new[] { null, "", "has space", "café", new string('s', 129) })
            {
                Assert.AreEqual("no-session:" + AbcSha256, ScanServer.UploadKey(unusable, abc), "a session id the server would not take in a key: " + unusable);
            }

            double maxChars = ScanContract.Number(ScanContract.Load("limits.json"), "uploadKeyMaxChars");
            string longest = ScanServer.UploadKey(new string('s', 128), abc);
            StringAssert.StartsWith(new string('s', 128) + ":", longest);
            Assert.LessOrEqual(longest.Length, maxChars, "the longest key the app sends is one the server takes");
        }

        [Test]
        public void TheLargestScan_IsTheServersCapLessTheSidecarsRoom()
        {
            var limits = ScanContract.Load("limits.json");
            Assert.AreEqual(ScanContract.Number(limits, "uploadScanMaxBytes"), (double)ScanServer.UploadMaxBytes);
            Assert.AreEqual(ScanContract.Number(limits, "uploadScanMetadataRoomBytes"), (double)ScanServer.MetadataRoomBytes);
            Assert.AreEqual(ScanContract.Number(limits, "uploadScanMaxGlbBytes"), (double)ScanServer.MaxScanBytes,
                            "a GLB the app sends leaves room for its sidecar under the server's cap");
            Assert.Greater((double)ScanServer.MetadataRoomBytes, ScanContract.Number(limits, "sidecarMaxCheckedChars"));
        }

        [Test]
        public void EveryAttemptOfOneUpload_EndsWithinTheWindowTheServerAnswersARepeatIn()
        {
            double windowSeconds = ScanContract.Number(ScanContract.Load("limits.json"), "uploadReplayWindowMs") / 1000;
            double run = 2 * UploadPolicy.ControlTimeoutSeconds; // the sign-in check: /authenticate/status, then whoami
            for (int attempt = 0; attempt < UploadPolicy.Attempts; attempt++)
            {
                run += UploadPolicy.ScanUploadTimeoutSeconds + UploadPolicy.BackoffSeconds(attempt);
            }
            Assert.Less(run, windowSeconds, "a retry whose first attempt was stored gets the first reply, however late it comes");
        }

        [Test]
        public void TheUploadReply_IsReadForTheStoredName()
        {
            var call = ScanContract.Load("scan-upload.json");
            object example = ScanContract.At(call, "reply.example");
            ScanContract.AssertFits(example, ScanContract.Fields(call, "reply.fields"), false, "the reply's example");
            Assert.IsTrue(ScanServer.TryParseUploadReply(ScanContract.Show(example), out string filename));
            Assert.AreEqual(ScanContract.Text(example, "filename"), filename);
        }

        // ── POST /sessions/:id/finalize ──────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheFinalizeBody_IsTheContractsExample_AndAnEmptyOneFitsToo()
        {
            var call = ScanContract.Load("session-finalize.json");
            Assert.AreEqual("POST " + Route(ScanServer.FinalizePath(Session)), ScanContract.Text(call, "call"));
            Assert.AreEqual(ScanServer.JsonContentType, ScanContract.Text(call, "request.headers.Content-Type"), "the type FinalizeSession sends");
            Dictionary<string, string> fields = ScanContract.Fields(call, "request.fields");
            object example = ScanContract.At(call, "request.example");
            string json = ScanServer.FinalizeJson(ScanContract.Text(example, "glbFilename"), (int)ScanContract.Number(example, "detectionCount"),
                                                  (int)ScanContract.Number(example, "poseCount"));
            object body = ScanContract.Parse(json, "the finalize body");
            ScanContract.AssertFits(body, fields, true, "the finalize body");
            CollectionAssert.IsEmpty(ScanContract.Differences(example, body, 0), json);
            ScanContract.AssertFits(ScanContract.Parse(ScanServer.FinalizeJson(null, null, null), "{}"), fields, true, "the finalize body without a scan");
            ScanContract.AssertFits(ScanContract.At(call, "reply.example"), ScanContract.Fields(call, "reply.fields"), false, "the reply's example");
        }

        [Test]
        public void OnlyTheSessionsOwnRecord_SaysItIsFinalized()
        {
            // A finalize that lands ends the session's wait, and has the copies of its scan it replaced deleted.
            Dictionary<string, object> example = ScanContract.Object(ScanContract.Load("session-finalize.json"), "reply.example");
            string session = ScanContract.Text(example, "sessionId");
            string reply = ScanContract.Show(example);
            Assert.IsTrue(ScanServer.IsFinalizedRecord(reply, session));
            Assert.IsFalse(ScanServer.IsFinalizedRecord(reply, session + "0"), "another session's");
            var open = new Dictionary<string, object>(example);
            open.Remove("finalizedAt");
            Assert.IsFalse(ScanServer.IsFinalizedRecord(ScanContract.Show(open), session), "its record before it was finalized");
            foreach (string other in new[] { null, "", "{}", "{\"ok\":true}", "<!doctype html><html></html>" })
            {
                Assert.IsFalse(ScanServer.IsFinalizedRecord(other, session), other ?? "no body");
            }
        }

        // ── GET /sessions/:id and its keyframes ──────────────────────────────────────────────────────────────────────

        [Test]
        public void TheSessionRecord_GivesTheKeyframesItHolds_AndAnOlderServersGivesACount()
        {
            var call = ScanContract.Load("session-read.json");
            Assert.AreEqual("GET " + Route(ScanServer.SessionPath(Session)), ScanContract.Text(call, "call"));
            Dictionary<string, object> example = ScanContract.Object(call, "reply.example");
            ScanContract.AssertFits(example, ScanContract.Fields(call, "reply.fields"), false, "the reply's example");

            string reply = ScanContract.Show(example);
            string session = ScanContract.Text(example, "sessionId");
            Assert.IsTrue(ScanServer.IsSessionRecord(reply, session), "what a model's send asks for first");
            Assert.IsFalse(ScanServer.IsSessionRecord(reply, session + "0"), "another session's");
            Assert.IsFalse(ScanServer.IsSessionRecord("<!doctype html><html></html>", session));
            int[] listed = ScanContract.List(example, "keyframeIndices").Select(i => (int)(double)i).ToArray();
            Assert.IsTrue(ScanServer.TryParseKeyframeIndices(reply, out int[] indices));
            CollectionAssert.AreEqual(listed, indices);
            SessionKeyframes keyframes = SessionKeyframes.From(reply, (int)ScanContract.Number(example, "keyframeCount"));
            Assert.IsTrue(keyframes.Listed);
            CollectionAssert.AreEqual(listed, keyframes.Indices);

            var older = new Dictionary<string, object>(example);
            older.Remove("keyframeIndices");
            SessionKeyframes counted = SessionKeyframes.From(ScanContract.Show(older), 3);
            Assert.IsFalse(counted.Listed, "a server older than contract version 1 lists none");
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, counted.Indices);
        }

        [Test]
        public void AKeyframeImage_IsNamedAsTheServerNamesIt_AndOnlyAMissingOneStepsOn()
        {
            var call = ScanContract.Load("keyframe-image.json");
            Assert.AreEqual("GET " + Route(ScanServer.KeyframesPath(Session)) + "/kf-NNNNN.jpg", ScanContract.Text(call, "call"));
            string template = ScanContract.Text(call, "request.fileName");
            foreach (int index in new[] { 0, 7, 1999 }) Assert.AreEqual(ScanContract.WithIndex(template, index), ScanServer.KeyframeFileName(index));
            Assert.AreEqual(ScanServer.KeyframesPath("s") + "/" + ScanServer.KeyframeFileName(7), ScanServer.KeyframeImagePath("s", 7));
            foreach (object status in ScanContract.List(call, "reply.missing")) Assert.IsTrue(SessionKeyframes.TriesTheNext(Status(status)), "missing: " + status);
            foreach (object status in ScanContract.List(call, "reply.status")) Assert.IsFalse(SessionKeyframes.TriesTheNext(Status(status)), "found: " + status);
        }

        // ── GET /health and the sign-in ──────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheHealthReply_IsRead_InEveryEngineState()
        {
            var call = ScanContract.Load("health.json");
            Assert.AreEqual("GET " + ScanServer.HealthPath, ScanContract.Text(call, "call"));
            Assert.AreEqual("never", ScanContract.Text(call, "request.signIn"), "the client asks without a token");
            Dictionary<string, object> example = ScanContract.Object(call, "reply.example");
            Assert.IsTrue(ScanServer.TryParseHealth(ScanContract.Show(example), out string model, out string engine));
            Assert.AreEqual(ScanContract.Text(example, "model"), model);
            Assert.AreEqual(ScanContract.Text(example, "engineLoadState"), engine);
            foreach (object state in ScanContract.Values(call, "reply.values")["engineLoadState"])
            {
                var reply = new Dictionary<string, object>(example) { ["engineLoadState"] = state };
                Assert.IsTrue(ScanServer.TryParseHealth(ScanContract.Show(reply), out _, out string read));
                Assert.AreEqual(state, read);
            }
            var other = new Dictionary<string, object>(example) { ["status"] = "starting" };
            Assert.IsFalse(ScanServer.TryParseHealth(ScanContract.Show(other), out _, out _), "status \"ok\", or it is not the server's health");
        }

        [Test]
        public void TheSignInStatus_IsRead_AndWhoAmIsRefusals_EndAnUploadForASignIn()
        {
            var status = ScanContract.Load("authenticate-status.json");
            Assert.AreEqual("GET " + ScanServer.SignInStatusPath, ScanContract.Text(status, "call"));
            Assert.AreEqual("never", ScanContract.Text(status, "request.signIn"), "asked without a token");
            Assert.IsTrue(ScanServer.TryParseSignInStatus(ScanContract.Show(ScanContract.At(status, "reply.example")), out bool enabled));
            Assert.AreEqual(ScanContract.At(status, "reply.example.enabled"), enabled);
            Assert.IsTrue(ScanServer.TryParseSignInStatus("{\"enabled\":false}", out bool off));
            Assert.IsFalse(off);
            Assert.IsFalse(ScanServer.TryParseSignInStatus("{\"enabled\":\"yes\"}", out _), "a reply without a boolean says nothing");

            var whoAmI = ScanContract.Load("authenticate-whoami.json");
            Assert.AreEqual("GET " + ScanServer.WhoAmIPath, ScanContract.Text(whoAmI, "call"));
            Assert.AreEqual("self", ScanContract.Text(whoAmI, "request.signIn"), "the route reads the token itself");
            foreach (object refused in ScanContract.List(whoAmI, "reply.refused")) Assert.IsTrue(UploadPolicy.IsSignInRefusal(Status(refused)), "refused: " + refused);
            foreach (object ok in ScanContract.List(whoAmI, "reply.status")) Assert.IsFalse(UploadPolicy.IsSignInRefusal(Status(ok)), "signed in: " + ok);
        }

        // ── Withdrawal: DELETE /scans/:filename, DELETE /sessions/:id ────────────────────────────────────────────────

        /// What ScanCapture makes of one answer to a withdrawal's delete: PendingWithdrawalStore.Verdict, given whether
        /// UnityWebRequest took the answer for a success (a 2xx), its status and its body, as the delete route gives it.
        private static DeleteVerdict Verdict(WithdrawnKind kind, long status)
        {
            return PendingWithdrawalStore.Verdict(kind, status >= 200 && status < 300, status, DeleteReply(kind, status));
        }

        /// The delete route's reply with <paramref name="status"/>, in the shape server/scan_deletion.ts and
        /// server/session_deletion.ts give it.
        private static string DeleteReply(WithdrawnKind kind, long status)
        {
            bool scan = kind == WithdrawnKind.Scan;
            switch (status)
            {
                case 200:
                    return scan ? "{\"ok\":true,\"filename\":\"" + ScanFile + "\"}" : "{\"ok\":true,\"sessionId\":\"" + Session + "\",\"scans\":[]}";
                case 202:
                    return "{\"ok\":true,\"pending\":true}";
                case 404:
                    return "{\"error\":\"" + (scan ? "Scan" : "Session") + " not found\"}";
                default:
                    return "";
            }
        }

        [Test]
        public void RestoringAReplacedScan_KeepsTheWithdrawalAcrossRestart_UntilDeletionIsConfirmed()
        {
            var restored = ScanContract.List(ScanContract.Load("withdrawal.json"), "reply.restored").Select(Status).ToArray();
            CollectionAssert.Contains(restored, 409L);
            foreach (long status in restored)
            {
                const string server = "https://scan.example.org/";
                string saved = null;
                var store = new PendingWithdrawalStore(() => saved, text => saved = text);
                var scan = new PendingDelete
                {
                    Kind = WithdrawnKind.Scan, Server = server, Name = ScanFile, SessionId = Session,
                    SavedAtUtc = new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc),
                };
                store.Put(scan);
                string body = "{\"error\":\"Previous copy restored\",\"filename\":\"" + ScanFile + "\",\"restored\":true,\"job\":\"job-2\"}";
                DeleteVerdict verdict = PendingWithdrawalStore.Verdict(scan.Kind, false, status, body);
                Assert.AreEqual(DeleteVerdict.TryAgain, verdict);
                Assert.IsTrue(store.Settle(scan, verdict, status));

                var restarted = new PendingWithdrawalStore(() => saved, text => saved = text);
                var retry = restarted.On(server).Single();
                Assert.AreEqual(ScanFile, retry.Name);
                Assert.AreEqual(status, retry.LastStatus);
                Assert.IsFalse(PendingWithdrawalStore.AskedLater(retry), "retry automatically, without another sign-in");
                Assert.IsFalse(restarted.Settle(retry, Verdict(retry.Kind, 200), 200));
                Assert.IsEmpty(restarted.All());
            }
        }

        [Test]
        public void EveryAnswerTheContractCallsGone_EndsAWithdrawalsDeletion_AndOneItCallsPending_IsAskedAgain()
        {
            var call = ScanContract.Load("withdrawal.json");
            Assert.AreEqual("DELETE " + Route(ScanServer.ScanPath(ScanFile)) + ", DELETE " + Route(ScanServer.SessionPath(Session)),
                            ScanContract.Text(call, "call"));
            Assert.AreEqual("?withScans=" + ScanContract.Text(call, "request.query.withScans"), ScanServer.WithScansQuery,
                            "the query a withdrawal's DeleteSession adds");
            foreach (WithdrawnKind kind in new[] { WithdrawnKind.Scan, WithdrawnKind.Session })
            {
                foreach (object status in ScanContract.List(call, "reply.status"))
                {
                    Assert.AreEqual(DeleteVerdict.Done, Verdict(kind, Status(status)), kind + " gone: " + status);
                }
                foreach (object status in ScanContract.List(call, "reply.pending"))
                {
                    Assert.AreEqual(DeleteVerdict.Accepted, Verdict(kind, Status(status)), kind + " taken on, and asked again until it is gone: " + status);
                }
                foreach (long status in new long[] { 0, 401, 409, 500, 503 }) Assert.AreNotEqual(DeleteVerdict.Done, Verdict(kind, status), "not gone: " + status);
                // A 404 that does not say what is missing is not the delete route's: a server without the route, say.
                Assert.AreNotEqual(DeleteVerdict.Done, PendingWithdrawalStore.Verdict(kind, false, 404, "404 Not Found"), kind + ": a bare 404");
            }
        }
    }
}
