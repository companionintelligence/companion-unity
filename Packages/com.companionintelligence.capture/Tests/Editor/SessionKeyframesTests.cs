// Which keyframes the macOS viewer asks for (SessionKeyframes): the indices GET /sessions/:id lists, which skip a
// keyframe whose upload failed, or 0 to keyframeCount - 1 from a server that lists none, stepping past a 404.

using System.Collections.Generic;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class SessionKeyframesTests
    {
        private static List<int> Candidates(SessionKeyframes keyframes, int slot, int slots)
        {
            return new List<int>(keyframes.Candidates(slot, slots));
        }

        [Test]
        public void ListedIndices_AreTheOnesAskedFor_SoAGapIsNeverAskedFor()
        {
            // Keyframe 2 failed to upload: the session holds 0, 1, 3 and 4, and keyframeCount says 4.
            SessionKeyframes keyframes = SessionKeyframes.From("{\"sessionId\":\"s\",\"keyframeCount\":4,\"keyframeIndices\":[0,1,3,4]}", 4);
            Assert.IsTrue(keyframes.Listed);
            CollectionAssert.AreEqual(new[] { 0, 1, 3, 4 }, keyframes.Indices);
            CollectionAssert.AreEqual(new[] { 0 }, Candidates(keyframes, 0, 4));
            CollectionAssert.AreEqual(new[] { 1 }, Candidates(keyframes, 1, 4));
            CollectionAssert.AreEqual(new[] { 3 }, Candidates(keyframes, 2, 4));
            CollectionAssert.AreEqual(new[] { 4 }, Candidates(keyframes, 3, 4), "the last thumbnail is the last keyframe held, which counting from 4 never asks for");
        }

        [Test]
        public void ListedIndices_AreSpreadFromTheFirstToTheLast_AndAThumbnailStepsOnlyAsFarAsTheNextOnesOwn()
        {
            SessionKeyframes keyframes = SessionKeyframes.From("{\"keyframeIndices\":[0,2,5,9,12,20]}", 6);
            // Positions 0, 2 (1.67), 3 (3.33) and 5 of six.
            CollectionAssert.AreEqual(new[] { 0, 2 }, Candidates(keyframes, 0, 4));
            CollectionAssert.AreEqual(new[] { 5 }, Candidates(keyframes, 1, 4));
            CollectionAssert.AreEqual(new[] { 9, 12 }, Candidates(keyframes, 2, 4));
            CollectionAssert.AreEqual(new[] { 20 }, Candidates(keyframes, 3, 4));
        }

        [Test]
        public void ACountedSession_StepsThroughTheIndicesAfterItsOwn_UpToTheNextThumbnailsAndAtMostMaxSteps()
        {
            SessionKeyframes keyframes = SessionKeyframes.From(null, 5);
            Assert.IsFalse(keyframes.Listed);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4 }, keyframes.Indices);
            // Positions 0, 1 (1.33), 3 (2.67) and 4, as the viewer always spread them.
            CollectionAssert.AreEqual(new[] { 0 }, Candidates(keyframes, 0, 4));
            CollectionAssert.AreEqual(new[] { 1, 2 }, Candidates(keyframes, 1, 4));
            CollectionAssert.AreEqual(new[] { 3 }, Candidates(keyframes, 2, 4));
            List<int> last = Candidates(keyframes, 3, 4);
            Assert.AreEqual(4, last[0]);
            Assert.AreEqual(1 + SessionKeyframes.MaxSteps, last.Count, "a gap moves the last frames held up, past keyframeCount - 1");
            Assert.AreEqual(4 + SessionKeyframes.MaxSteps, last[last.Count - 1]);
        }

        [Test]
        public void TheSpread_RoundsAsTheViewerAlwaysDid()
        {
            // 1 x 3 / 2 = 1.5 rounds to even, as Mathf.RoundToInt does.
            SessionKeyframes keyframes = SessionKeyframes.From(null, 4);
            Assert.AreEqual(2, Candidates(keyframes, 1, 3)[0]);
            CollectionAssert.AreEqual(new[] { 0, 1 }, Candidates(SessionKeyframes.From("{\"keyframeIndices\":[0,1]}", 9), 0, 1),
                                      "one thumbnail: the first keyframe, then the ones after it");
        }

        [Test]
        public void NoKeyframes_OrNoSuchThumbnail_AsksForNothing()
        {
            CollectionAssert.IsEmpty(Candidates(SessionKeyframes.From(null, 0), 0, 4));
            CollectionAssert.IsEmpty(Candidates(SessionKeyframes.From("{\"keyframeIndices\":[]}", 3), 0, 4), "the server holds none, whatever the count says");
            SessionKeyframes keyframes = SessionKeyframes.From(null, 3);
            CollectionAssert.IsEmpty(Candidates(keyframes, 4, 4));
            CollectionAssert.IsEmpty(Candidates(keyframes, -1, 4));
            CollectionAssert.IsEmpty(Candidates(keyframes, 0, 0));
        }

        [Test]
        public void AReplyWithoutIndices_IsCountedFromKeyframeCount_WithinTheServersRange()
        {
            Assert.IsFalse(SessionKeyframes.From("<html>sign in</html>", 2).Listed);
            Assert.IsFalse(SessionKeyframes.From("{\"keyframeCount\":2}", 2).Listed, "a server older than contract version 1");
            Assert.AreEqual(ScanServer.MaxKeyframesPerSession, SessionKeyframes.From(null, 5000).Indices.Count);
            CollectionAssert.IsEmpty(SessionKeyframes.From(null, -1).Indices);
        }

        [Test]
        public void TheListedIndices_AreReadSortedWithoutRepeats_AndNothingElseIsAnIndex()
        {
            Assert.IsTrue(ScanServer.TryParseKeyframeIndices("{\"keyframeIndices\":[3,0,3,1.5,-1,2000,\"4\",null,1999,1]}", out int[] indices));
            CollectionAssert.AreEqual(new[] { 0, 1, 3, 1999 }, indices);
            Assert.IsFalse(ScanServer.TryParseKeyframeIndices("{\"keyframeIndices\":{}}", out _));
            Assert.IsFalse(ScanServer.TryParseKeyframeIndices("[]", out _));
            Assert.IsFalse(ScanServer.TryParseKeyframeIndices(null, out _));
        }

        [TestCase(404, true, TestName = "AMissingKeyframe_StepsToTheNext")]
        [TestCase(200, false, TestName = "AKeyframeThatCame_IsTheThumbnail")]
        [TestCase(401, false, TestName = "ARefusal_WouldRefuseTheNextToo")]
        [TestCase(500, false, TestName = "AServerError_WouldFailTheNextToo")]
        [TestCase(0, false, TestName = "NoAnswer_WouldGoUnansweredForTheNextToo")]
        public void WhatAFetchsStatusMeans(long status, bool triesTheNext)
        {
            Assert.AreEqual(triesTheNext, SessionKeyframes.TriesTheNext(status));
        }
    }
}
