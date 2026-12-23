using System;
using System.Threading;
using PadForge.Engine.RemoteLink;

namespace PadForge.Services
{
    /// <summary>The timer that sends this PC's shared devices to linked PCs,
    /// 125 times a second. It runs only while a PC is connected. With nobody to
    /// send to, those wakes would cost more than everything else PadForge does
    /// in the tray.</summary>
    internal sealed class LinkStreamTimer : IDisposable
    {
        internal static readonly TimeSpan Period = TimeSpan.FromMilliseconds(8);

        private readonly object _sync = new();
        private readonly Func<bool> _anyone;
        private readonly Action _begin, _send, _changed;
        private readonly ITimer _timer;
        private volatile bool _runs;
        private bool _ended;
        private int _sending;

        /// <param name="anyone">whether a PC is connected</param>
        /// <param name="begin">runs before each start, with the timer at rest</param>
        /// <param name="send">sends what the devices show now</param>
        /// <param name="changed">runs after each start and each rest</param>
        internal LinkStreamTimer(Func<bool> anyone, Action begin, Action send, Action changed, TimeProvider time = null)
        {
            (_anyone, _begin, _send, _changed) = (anyone, begin, send, changed);
            _timer = (time ?? TimeProvider.System).CreateTimer(_ => Tick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        /// <summary>The timer for what goes out through that server. It looks
        /// at every PC that connects. That the last one left it sees at its
        /// next tick.</summary>
        internal static LinkStreamTimer For(LinkServer server, Action begin, Action send, Action changed)
        {
            var timer = new LinkStreamTimer(() => server.HasConnections, begin, send, changed);
            server.StatusChanged += status => { if (status.Kind == LinkServer.LinkStatusKind.PeerConnected) timer.Follow(); };
            timer.Follow();
            return timer;
        }

        /// <summary>Whether it runs, so whether anybody gets what the devices
        /// do.</summary>
        internal bool Runs => _runs;

        /// <summary>Runs while a PC is connected and rests while none is. It
        /// asks under its own lock, so of two calls the later one decides. Any
        /// thread.</summary>
        internal void Follow()
        {
            lock (_sync)
            {
                bool runs = !_ended && _anyone();
                if (runs == _runs) return;
                if (runs) _begin();
                _runs = runs;
                var every = runs ? Period : Timeout.InfiniteTimeSpan;
                _timer.Change(every, every);
            }
            _changed();
        }

        private void Tick()
        {
            // A tick slower than the period must not overlap the next one, or
            // two concurrent Seal calls could race the send counter.
            if (Interlocked.Exchange(ref _sending, 1) == 1) return;
            try
            {
                if (_anyone()) _send();
                else Follow();
            }
            finally { Volatile.Write(ref _sending, 0); }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _ended = true;
                _runs = false;
                _timer.Dispose();
            }
        }
    }
}
