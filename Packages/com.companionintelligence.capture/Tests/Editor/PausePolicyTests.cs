// What leaving the app does to a scan (PausePolicy): a short pause goes on with the same session, a long one ends the
// walk, and the drain's clock stands still while the app is away. On an iPhone a scan stopped for Control Center, a call
// or the screen locking (review 2026-12-02, U-02).

using System;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class PausePolicyTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

        [Test]
        public void AShortPause_GoesOnWithTheSameWalk()
        {
            var pause = new PausePolicy();
            pause.Leave(T0, 100.0);
            Assert.IsTrue(pause.IsAway);
            double away = pause.Return(T0.AddSeconds(3), 103.0);
            Assert.AreEqual(3.0, away, 1e-9);
            Assert.IsFalse(pause.IsAway);
            Assert.IsFalse(PausePolicy.EndsWalk(away), "Control Center for 3 s");
        }

        [Test]
        public void APauseLongerThanTheGrace_EndsTheWalk()
        {
            Assert.IsFalse(PausePolicy.EndsWalk(PausePolicy.GraceSeconds), "a pause of exactly the grace goes on");
            Assert.IsTrue(PausePolicy.EndsWalk(PausePolicy.GraceSeconds + 0.5));
            Assert.IsTrue(PausePolicy.EndsWalk(0.3, 0.2), "the grace is the caller's");
            Assert.IsFalse(PausePolicy.EndsWalk(0.1, 0.2));
        }

        [Test]
        public void TheGrace_IsAMinute()
        {
            Assert.AreEqual(60.0, PausePolicy.GraceSeconds);
        }

        [Test]
        public void TimeAway_IsTheWallClocks()
        {
            // The player's clock may stand still while the phone sleeps; the wall clock does not.
            var pause = new PausePolicy();
            pause.Leave(T0, 100.0);
            Assert.AreEqual(90.0, pause.SecondsAway(T0.AddSeconds(90)), 1e-9);
            double away = pause.Return(T0.AddMinutes(2), 100.5);
            Assert.AreEqual(120.0, away, 1e-9);
            Assert.IsTrue(PausePolicy.EndsWalk(away));
        }

        [Test]
        public void ASecondLeave_KeepsTheFirst()
        {
            var pause = new PausePolicy();
            pause.Leave(T0, 100.0);
            pause.Leave(T0.AddSeconds(5), 105.0);
            Assert.AreEqual(10.0, pause.Return(T0.AddSeconds(10), 110.0), 1e-9);
        }

        [Test]
        public void AReturnWithoutALeave_IsNoTimeAway()
        {
            // Unity calls OnApplicationPause(false) as a component starts.
            var pause = new PausePolicy();
            Assert.AreEqual(0.0, pause.Return(T0, 100.0));
            Assert.AreEqual(0.0, pause.SecondsAway(T0));
            Assert.AreEqual(100.0, pause.ActiveSeconds(100.0));
        }

        [Test]
        public void AClockSetBack_CountsAsNoTimeAway()
        {
            var pause = new PausePolicy();
            pause.Leave(T0, 100.0);
            Assert.AreEqual(0.0, pause.SecondsAway(T0.AddSeconds(-30)));
            Assert.AreEqual(0.0, pause.Return(T0.AddSeconds(-30), 101.0));
        }

        [Test]
        public void TheActiveClock_StandsStillWhileTheAppIsAway()
        {
            var pause = new PausePolicy();
            Assert.AreEqual(100.0, pause.ActiveSeconds(100.0));
            pause.Leave(T0, 100.0);
            Assert.AreEqual(100.0, pause.ActiveSeconds(130.0), 1e-9, "suspended: a 5 s drain is not used up");
            pause.Return(T0.AddSeconds(40), 140.0);
            Assert.AreEqual(102.0, pause.ActiveSeconds(142.0), 1e-9, "running again from where it stood");

            pause.Leave(T0.AddSeconds(42), 142.0);
            pause.Return(T0.AddSeconds(50), 150.0);
            Assert.AreEqual(103.0, pause.ActiveSeconds(151.0), 1e-9, "each pause is taken off");
        }
    }
}
