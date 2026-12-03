using System;

namespace Companion.Capture
{
    /// What leaving the app does to a scan. An iPhone pauses the app for Control Center, a notification, Siri, a call or
    /// the screen locking; an Android phone or a headset pauses it for the Home button, a permission dialog or the headset
    /// coming off. None of those says the walk is over, so a pause holds the keyframes, and the same session goes on when
    /// the app comes back. Away for longer than the grace period, the person has stopped scanning: the walk ends when the
    /// app comes back, finalized with what it sent.
    ///
    /// Two clocks. The time away is read from the wall clock, which goes on while the app is suspended and while the
    /// phone sleeps. The active clock (ActiveSeconds) is the player's own clock less the time away, so a wait such as the
    /// 5 s drain at Stop is not used up while the app is suspended.
    public sealed class PausePolicy
    {
        /// Seconds away after which the walk ends. A minute covers a look at Control Center or a notification, Siri, a
        /// declined or short call, and a phone locked and unlocked again: each of those is over in well under a minute,
        /// and 30 s would end a walk for a call answered and kept short. Someone away longer has put the phone down, and a
        /// scan that waited for them would leave its session open. Not measured: the iPhone checks (UT-07) try a 3 s
        /// Control Center pull, a call and a long time in the background.
        public const double GraceSeconds = 60.0;

        private DateTime _leftAtUtc;
        private double _leftAtClock;
        private double _awayOnClock;

        /// True from Leave until Return.
        public bool IsAway { get; private set; }

        /// The app left the foreground at <paramref name="utcNow"/> by the wall clock and at <paramref name="clock"/>
        /// seconds by the player's clock. A second Leave before Return changes nothing.
        public void Leave(DateTime utcNow, double clock)
        {
            if (IsAway) return;
            IsAway = true;
            _leftAtUtc = utcNow;
            _leftAtClock = clock;
        }

        /// The app is back. Returns the seconds it was away by the wall clock: 0 when it was not away, and never less than 0
        /// (a clock set back counts as no time away).
        public double Return(DateTime utcNow, double clock)
        {
            if (!IsAway) return 0;
            IsAway = false;
            _awayOnClock += Math.Max(0, clock - _leftAtClock);
            return Math.Max(0, (utcNow - _leftAtUtc).TotalSeconds);
        }

        /// The seconds away so far by the wall clock; 0 when the app is not away.
        public double SecondsAway(DateTime utcNow) => IsAway ? Math.Max(0, (utcNow - _leftAtUtc).TotalSeconds) : 0;

        /// Whether a pause of <paramref name="secondsAway"/> ends the walk: one longer than <paramref name="graceSeconds"/>.
        public static bool EndsWalk(double secondsAway, double graceSeconds = GraceSeconds) => secondsAway > graceSeconds;

        /// <paramref name="clock"/> (the player's clock, in seconds) less the time spent away: a clock that stands still
        /// while the app is paused.
        public double ActiveSeconds(double clock)
        {
            double away = _awayOnClock + (IsAway ? Math.Max(0, clock - _leftAtClock) : 0);
            return clock - away;
        }
    }
}
