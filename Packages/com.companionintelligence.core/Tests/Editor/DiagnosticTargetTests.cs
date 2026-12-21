using Companion.Core.Net;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    public sealed class DiagnosticTargetTests
    {
        private const string Sample = "https://0123456789abcdef0123456789abcdef@o1.ingest.us.sentry.io/42";

        [Test]
        public void ProjectsAndProductsHaveIndependentConsent()
        {
            var scan = DiagnosticTarget.Parse("scan", Sample);
            Assert.That(scan.ConsentKey, Is.Not.EqualTo(DiagnosticTarget.Parse("compass", Sample).ConsentKey));
            Assert.That(scan.ConsentKey, Is.Not.EqualTo(DiagnosticTarget.Parse("scan", Sample + "1").ConsentKey));
            Assert.That(scan.Endpoint, Does.StartWith("https://o1.ingest.us.sentry.io/api/42/envelope/"));
            Assert.That(scan.ConsentKey, Does.Not.Contain("0123456789abcdef"));
        }

        [Test]
        public void OnlyAvatarAcceptsThePlayListingAndNoPreviewIsEligible()
        {
            foreach (string product in new[] { "avatar", "compass", "scan" })
            {
                var address = DiagnosticTarget.Parse(product, Sample);
                string id = "com.companionintelligence." + product + ".unity";
                Assert.IsTrue(address.AcceptsPackage(id));
                Assert.IsFalse(address.AcceptsPackage(id + ".june12qa"));
                Assert.IsFalse(address.AcceptsPackage(null));
                Assert.AreEqual(product == "avatar", address.AcceptsPackage("com.companionintelligence.avatar"));
            }
        }

        [Test]
        public void RejectsUnexpectedHostsCredentialsAndUnknownProducts()
        {
            Assert.That(DiagnosticTarget.Parse("avatar", null), Is.Null);
            Assert.That(DiagnosticTarget.Parse("other", Sample), Is.Null);
            Assert.That(DiagnosticTarget.Parse("avatar", Sample.Replace("https", "http")), Is.Null);
            Assert.That(DiagnosticTarget.Parse("avatar", Sample.Replace(".io", ".io.example")), Is.Null);
            Assert.That(DiagnosticTarget.Parse("avatar", Sample.Replace("@", ":secret@")), Is.Null);
            Assert.That(DiagnosticTarget.Parse("avatar", Sample + "\n"), Is.Null);
        }

        [Test]
        public void RequiresConsentAndLimitsEachCategoryPerLaunch()
        {
            var target = DiagnosticTarget.Parse("avatar", Sample);
            Assert.That(target.Envelope(false, DiagnosticTarget.Failure.Exception), Is.Null);
            Assert.That(target.Envelope(true, (DiagnosticTarget.Failure)999), Is.Null);
            string envelope = target.Envelope(true, DiagnosticTarget.Failure.Exception);
            Assert.That(envelope, Does.Contain("avatar.unity.exception"));
            Assert.That(envelope, Does.Not.Contain("sentry.io"));
            Assert.That(target.Envelope(true, DiagnosticTarget.Failure.Exception), Is.Null);
            Assert.That(target.Envelope(false, DiagnosticTarget.Failure.Error), Is.Null);
            Assert.That(target.Envelope(true, DiagnosticTarget.Failure.Error), Is.Not.Null);
        }
    }
}
