using Companion.Core.Auth;
using NUnit.Framework;

namespace Companion.Apps.Scan.Tests
{
    /// Which changes of the Companion Account are a sign-in made just now (ScanApp.SignInWatch), at which the Scan app
    /// finalizes what earlier runs left waiting for one: a finalize refused with 401 or 403 uses up no try, and waited for
    /// the next launch (review of #44, 2026-12-02). A kept sign-in checked at the start is no such sign-in, since the
    /// launch's own retry carried its token, and neither is the sign-in a change of server brings, since the capture's
    /// SetClient retries there by itself; a code approved on that server afterwards is one.
    /// ScanAccountPageTests (PlayMode) check that the app asks the capture at such a sign-in.
    public class ScanSignInRetryTests
    {
        private static readonly object Here = new object();
        private static readonly object There = new object();

        [Test]
        public void ACodeApproved_IsASignInMadeNow_Once()
        {
            var watch = new ScanApp.SignInWatch(Here, DeviceSignInState.Idle, hasToken: false);
            Assert.IsFalse(watch.SignedInJustNow(Here, DeviceSignInState.Checking, false), "asking the server for a code");
            Assert.IsFalse(watch.SignedInJustNow(Here, DeviceSignInState.ShowingCode, false));
            Assert.IsTrue(watch.SignedInJustNow(Here, DeviceSignInState.SignedIn, true), "the code approved");
            Assert.IsFalse(watch.SignedInJustNow(Here, DeviceSignInState.SignedIn, true), "a later change while signed in");
        }

        [Test]
        public void AKeptSignInCheckedAtTheStart_IsNoSignInMadeNow()
        {
            // whoami not answered yet when the capture starts: checking, with the token kept.
            var watch = new ScanApp.SignInWatch(Here, DeviceSignInState.Checking, hasToken: true);
            Assert.IsFalse(watch.SignedInJustNow(Here, DeviceSignInState.SignedIn, true), "whoami took the kept token");
            // Answered already.
            watch = new ScanApp.SignInWatch(Here, DeviceSignInState.SignedIn, hasToken: true);
            Assert.IsFalse(watch.SignedInJustNow(Here, DeviceSignInState.SignedIn, true));
        }

        [TestCase(DeviceSignInState.Idle)]
        [TestCase(DeviceSignInState.Failed)]
        [TestCase(DeviceSignInState.Expired)]
        [TestCase(DeviceSignInState.Denied)]
        public void ASignInAfterNone_IsASignInMadeNow(DeviceSignInState before)
        {
            // Signed out, a kept sign-in the server refused, the server out of reach, a code that ran out or was declined.
            var watch = new ScanApp.SignInWatch(Here, before, hasToken: false);
            Assert.IsTrue(watch.SignedInJustNow(Here, DeviceSignInState.SignedIn, true), before.ToString());
        }

        [Test]
        public void SigningOutAndInAgain_IsASignInMadeNow()
        {
            var watch = new ScanApp.SignInWatch(Here, DeviceSignInState.SignedIn, hasToken: true);
            Assert.IsFalse(watch.SignedInJustNow(Here, DeviceSignInState.Idle, false), "signed out");
            Assert.IsFalse(watch.SignedInJustNow(Here, DeviceSignInState.ShowingCode, false));
            Assert.IsTrue(watch.SignedInJustNow(Here, DeviceSignInState.SignedIn, true));
        }

        [Test]
        public void AnotherServersSignIn_IsNone_ButASignInThereLaterIs()
        {
            var watch = new ScanApp.SignInWatch(Here, DeviceSignInState.Idle, hasToken: false);
            // Settings point the app at another server, whose sign-in is a new one, signed in with the token kept for it.
            Assert.IsFalse(watch.SignedInJustNow(There, DeviceSignInState.SignedIn, true), "SetClient retries on another server");
            Assert.IsFalse(watch.SignedInJustNow(There, DeviceSignInState.Idle, false), "signed out there");
            Assert.IsTrue(watch.SignedInJustNow(There, DeviceSignInState.SignedIn, true), "and signed in there again");
        }

        [Test]
        public void WithNoSignIn_NothingIsASignInMadeNow()
        {
            var watch = new ScanApp.SignInWatch(null, DeviceSignInState.Idle, hasToken: false);
            Assert.IsFalse(watch.SignedInJustNow(null, DeviceSignInState.SignedIn, true));
        }
    }
}
