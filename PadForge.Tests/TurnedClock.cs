using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PadForge.Tests
{
    /// <summary>A clock a test turns. Its timers run on the turning thread, in
    /// the order they are due, so a test of a deadline waits for nothing. The
    /// time it shows can be set too, as a user or Windows sets a PC's. That
    /// moves no timer, and the time that passes goes on.</summary>
    internal sealed class TurnedClock : TimeProvider
    {
        private readonly List<TurnedTimer> _timers = new();
        private TimeSpan _passed;
        private DateTimeOffset _start = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

        internal DateTimeOffset Now => _start + _passed;

        /// <summary>Sets the time it shows by that much.</summary>
        internal void Set(TimeSpan by) => _start += by;

        /// <summary>The PC sleeps for that long. The time that passes goes on, and
        /// a timer does not count it.</summary>
        internal void Sleep(TimeSpan by)
        {
            _passed += by;
            lock (_timers)
                foreach (var timer in _timers) timer.At += by;
        }

        /// <summary>How many timers are set.</summary>
        internal int Timers { get { lock (_timers) return _timers.Count(t => t.At != null); } }

        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => _passed.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new TurnedTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            lock (_timers) _timers.Add(timer);
            return timer;
        }

        internal void Turn(TimeSpan by)
        {
            var until = _passed + by;
            while (true)
            {
                TurnedTimer next;
                lock (_timers) next = _timers.Where(t => t.At <= until).MinBy(t => t.At);
                if (next == null) break;
                if (next.At > _passed) _passed = next.At.Value;
                next.At = next.Every is { } every ? next.At + every : null;
                next.Run();
            }
            // What ran may have turned it further.
            if (until > _passed) _passed = until;
        }

        internal void Turn(double seconds) => Turn(TimeSpan.FromSeconds(seconds));

        private sealed class TurnedTimer(TurnedClock clock, Action run) : ITimer
        {
            internal TimeSpan? At, Every;
            internal void Run() => run();

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                At = dueTime == Timeout.InfiniteTimeSpan ? null : clock._passed + dueTime;
                Every = period == Timeout.InfiniteTimeSpan ? null : period;
                return true;
            }

            public void Dispose()
            {
                At = null;
                lock (clock._timers) clock._timers.Remove(this);
            }

            public System.Threading.Tasks.ValueTask DisposeAsync()
            {
                Dispose();
                return default;
            }
        }
    }
}
