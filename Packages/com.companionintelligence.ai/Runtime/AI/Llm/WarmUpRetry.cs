using System;

namespace Companion.AI
{
    /// <summary>
    /// Has the language model's server load its models, and asks again until it has: after a failed try the next one comes
    /// after 5 seconds, then after 10, 20 and 40, and every minute from there on, and at once when the person comes back to
    /// the app. Before 2026-12-30 there was one try, at the start: a server that was off or out of reach at that moment was
    /// never asked again, and the panel went on saying "not ready" (seen on a Quest 3).
    /// <para>One try is out at a time and only the newest counts: an answer from the server before a change in Settings, or
    /// from before the device slept, is dropped. The clock is the caller's, in seconds.</para>
    /// </summary>
    public sealed class WarmUpRetry
    {
        /// <summary>What <see cref="Problem"/> says until the first try on a server has ended.</summary>
        public const string NotYet = "not yet";

        private static readonly double[] Pauses = { 5, 10, 20, 40, 60 };

        private readonly Action<Action<string>> _warmUp;
        private readonly Func<double> _clock;
        private int _try;
        private bool _out;
        private int _failures;
        private double _next;
        private double _lastReady;

        /// <param name="warmUp">One try (<see cref="OllamaClient.WarmUp"/>): it calls back with null, or with why it failed.</param>
        public WarmUpRetry(Action<Action<string>> warmUp, Func<double> clock)
        {
            _warmUp = warmUp ?? throw new ArgumentNullException(nameof(warmUp));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        /// <summary>Raised when the first try on a server is out, and when <see cref="Problem"/> changes.</summary>
        public event Action Changed;

        /// <summary>Null when both models are loaded, the reason after a failed try, <see cref="NotYet"/> before.</summary>
        public string Problem { get; private set; } = NotYet;

        /// <summary>The first try on this server is out, so nothing is known about it yet.</summary>
        public bool IsFirstTry => _out && Problem == NotYet;

        /// <summary>The number of the server: one more with every <see cref="Restart"/>.</summary>
        public int Server { get; private set; }

        private bool HasFailed => !_out && Problem != null && Problem != NotYet;

        /// <summary>Tries a new server or model now, and forgets what is known about the last one.</summary>
        public void Restart()
        {
            Server++;
            Problem = NotYet;
            _failures = 0;
            Try();
            if (IsFirstTry) Changed?.Invoke();
        }

        /// <summary>
        /// An opt-in load while the person talks. Recheck after four minutes without a successful answer or load.
        /// A pending load or a failed server's retry schedule takes precedence.
        /// </summary>
        public void OnSpeech()
        {
            if (_out || HasFailed) return;
            if (Problem == NotYet) Restart();
            else if (_clock() - _lastReady >= 240) Try();
        }

        /// <summary>Starts the next try when its time has come. Called every frame.</summary>
        public void Tick()
        {
            if (HasFailed && _clock() >= _next) Try();
        }

        /// <summary>
        /// The person is back in the app: a server that failed is tried now. Sleep cuts connections without a word, so when
        /// the device <paramref name="slept"/>, a try that is still out is given up for a new one too.
        /// </summary>
        public void Hurry(bool slept)
        {
            if (!HasFailed && !(slept && _out)) return;
            _failures = 0;
            Try();
        }

        /// <summary>
        /// Both models have answered a question, so they are loaded, whatever the last try said. An answer from another
        /// server than the one in use now (<paramref name="server"/> is the <see cref="Server"/> that was asked) says nothing.
        /// </summary>
        public void Answered(int server)
        {
            if (server != Server) return;
            _try++; // a try that is still out has nothing left to say
            _out = false;
            Say(null);
        }

        private void Try()
        {
            int number = ++_try;
            _out = true;
            _warmUp(problem =>
            {
                if (number != _try) return;
                _out = false;
                if (problem != null) _next = _clock() + Pauses[Math.Min(_failures++, Pauses.Length - 1)];
                Say(problem);
            });
        }

        private void Say(string problem)
        {
            if (problem == null) _lastReady = _clock();
            if (problem == Problem) return;
            Problem = problem;
            Changed?.Invoke();
        }
    }
}
