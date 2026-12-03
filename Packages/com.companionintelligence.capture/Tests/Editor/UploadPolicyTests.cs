// The Aura scaffold's upload-retry checks: the web client's keyframeUploadRetryable rule, and when an upload that gets
// no response asks whether a sign-in is missing.

using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class UploadPolicyTests
    {
        [TestCase(0, true, TestName = "ANetworkError_IsRetried")]
        [TestCase(500, true, TestName = "A500_IsRetried")]
        [TestCase(503, true, TestName = "A503_IsRetried")]
        [TestCase(408, true, TestName = "A408_IsRetried")]
        [TestCase(429, true, TestName = "A429_IsRetried")]
        [TestCase(400, false, TestName = "A400_IsNotRetried")]
        [TestCase(401, false, TestName = "A401_IsNotRetried")]
        [TestCase(404, false, TestName = "A404_IsNotRetried")]
        [TestCase(413, false, TestName = "A413_FrameTooLarge_IsNotRetried")]
        public void Retry(long status, bool retried)
        {
            Assert.AreEqual(retried, UploadPolicy.IsRetryable(status));
        }

        [Test]
        public void TheBackoff_DoublesFromHalfASecond()
        {
            Assert.AreEqual(0.5f, UploadPolicy.BackoffSeconds(0));
            Assert.AreEqual(1f, UploadPolicy.BackoffSeconds(1));
            Assert.AreEqual(2f, UploadPolicy.BackoffSeconds(2));
            Assert.AreEqual(0f, UploadPolicy.BackoffSeconds(-1));
        }

        [Test]
        public void TheLimits_AreTheWebClients()
        {
            Assert.AreEqual(3, UploadPolicy.Attempts);
            Assert.AreEqual(20, UploadPolicy.UploadTimeoutSeconds);
            Assert.AreEqual(10f, UploadPolicy.FailurePauseSeconds);
            Assert.AreEqual(5f, UploadPolicy.DrainSeconds);
        }

        [Test]
        public void TheSecondAttemptWithoutAResponse_AsksWhetherASignInIsMissing_OncePerUpload()
        {
            Assert.IsFalse(UploadPolicy.ShouldCheckSignIn(0));
            Assert.IsFalse(UploadPolicy.ShouldCheckSignIn(1), "one lost answer is the network's");
            Assert.IsTrue(UploadPolicy.ShouldCheckSignIn(2), "two in a row may be a server that refused before it read the body");
            Assert.IsFalse(UploadPolicy.ShouldCheckSignIn(3), "asked once");
            Assert.Less(UploadPolicy.NoResponsesBeforeSignInCheck, UploadPolicy.Attempts, "an attempt is left for when the sign-in is fine");
        }

        [TestCase(401, true, TestName = "WhoAmI401_IsARefusal")]
        [TestCase(403, true, TestName = "WhoAmI403_IsARefusal")]
        [TestCase(200, false, TestName = "WhoAmI200_IsSignedIn")]
        [TestCase(0, false, TestName = "WhoAmIWithoutAnAnswer_SaysNothing")]
        [TestCase(404, false, TestName = "WhoAmI404_SaysNothing")]
        [TestCase(503, false, TestName = "WhoAmI503_SaysNothing")]
        public void WhatWhoAmISays(long status, bool refused)
        {
            Assert.AreEqual(refused, UploadPolicy.IsSignInRefusal(status));
        }
    }
}
