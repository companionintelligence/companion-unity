// The Aura scaffold's upload-retry checks: the web client's keyframeUploadRetryable rule.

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
    }
}
