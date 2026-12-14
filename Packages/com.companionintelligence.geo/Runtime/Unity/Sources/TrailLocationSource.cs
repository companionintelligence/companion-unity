using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Companion.Geo.Registration;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// A headset's position from the user's phone, through their own CI-Server: the newest point of their position
    /// trail (<c>positionTrack</c>, which the server scopes to the signed-in user), when it is recent. The phone in the
    /// user's pocket records the trail (Companion Memory's capture apps do), so on a headset with no GPS this is the
    /// best position there is, without pairing the devices or any new protocol: the same account, over HTTPS.
    ///
    /// A point that is <c>age</c> seconds old is taken with an accuracy of
    /// <see cref="BaseAccuracyM"/> + <see cref="WalkingSpeedMps"/> x age, since the user may have walked since, and a
    /// point older than <see cref="MaxAge"/> is not used at all.
    /// </summary>
    public sealed class TrailLocationSource : ILocationSource, ITickingSource
    {
        public const double BaseAccuracyM = 15;
        public const double WalkingSpeedMps = 1.4;
        public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
        public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(20);

        private readonly MemoryConnection _connection;
        private readonly Queue<LocationReading> _queue = new Queue<LocationReading>();
        private CancellationTokenSource _cancel;
        private Task _inFlight;
        private DateTime _nextPollUtc;
        private DateTime _lastEndUtc;
        private string _status = "not started";
        private bool _started;
        private int _generation;

        public TrailLocationSource(MemoryConnection connection)
        {
            _connection = connection;
        }

        public string Name => "Phone's trail (CI-Server)";

        public SourceState State => !_started || _connection == null || !_connection.IsConfigured ? SourceState.Unavailable : SourceState.Running;

        public string Status => _connection == null || !_connection.IsConfigured ? "no CI-Server connection" : _status;

        public void Start()
        {
            _started = true;
            Reset();
        }

        public void Stop()
        {
            _started = false;
            Reset();
        }

        /// <summary>Drop pending and queued positions, even when the next account uses the same server.</summary>
        public void Reset()
        {
            _cancel?.Cancel();
            _cancel = _started ? new CancellationTokenSource() : null;
            _inFlight = null;
            _generation = _connection?.Generation ?? -1;
            _queue.Clear();
            _lastEndUtc = default;
            _nextPollUtc = DateTime.UtcNow;
            _status = _started ? "waiting for a trail point" : "not started";
        }

        public bool TryDequeue(out LocationReading reading)
        {
            if (_generation != (_connection?.Generation ?? -1)) Reset();
            if (_queue.Count > 0)
            {
                reading = _queue.Dequeue();
                return true;
            }
            reading = default;
            return false;
        }

        /// <summary>Asks again now rather than at the next poll.</summary>
        public void PollNow()
        {
            _nextPollUtc = DateTime.UtcNow;
            Tick();
        }

        public void Tick()
        {
            if (_generation != (_connection?.Generation ?? -1)) Reset();
            if (!_started || _connection == null || !_connection.IsConfigured) return;
            if (_inFlight != null && !_inFlight.IsCompleted) return;
            DateTime now = DateTime.UtcNow;
            if (now < _nextPollUtc) return;
            _nextPollUtc = now + PollEvery;
            _inFlight = PollAsync(now);
        }

        private async Task PollAsync(DateTime now)
        {
            CancellationToken cancel = _cancel.Token;
            var (found, point, endUtc, error) = await _connection.LatestPositionAsync(now - MaxAge, cancel);
            if (cancel.IsCancellationRequested || _generation != _connection.Generation) return;
            if (error != null)
            {
                _status = error;
                return;
            }
            if (!found)
            {
                _status = "no trail point in the last " + MaxAge.TotalMinutes + " minutes";
                return;
            }
            double age = Math.Max(0, (DateTime.UtcNow - endUtc).TotalSeconds);
            _status = string.Format(CultureInfo.InvariantCulture, "newest point {0:0} s old", age);
            if (endUtc <= _lastEndUtc) return;
            _lastEndUtc = endUtc;
            double accuracy = BaseAccuracyM + WalkingSpeedMps * age;
            _queue.Enqueue(new LocationReading(point, accuracy, double.NaN, endUtc, FixKind.Paired, "ci-server trail"));
        }
    }

    /// <summary>A source that needs a call every frame on Unity's main thread.</summary>
    public interface ITickingSource
    {
        void Tick();
    }
}
