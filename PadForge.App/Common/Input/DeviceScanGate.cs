namespace PadForge.Common.Input
{
    /// <summary>
    /// When a thread that walks the system's devices should walk them again:
    /// on every ask for <see cref="SettleMs"/> after Windows said a device
    /// changed (<see cref="DeviceChanges"/>), counted from the last change
    /// when several come, and once every <see cref="RescanMs"/> all the same,
    /// for a change no window heard. A device can bring an interface, a
    /// failed start or a Raw Input entry after the last notice Windows sends
    /// for it, so a single walk at the notice can miss what a walk at the
    /// thread's own interval a few seconds later finds. A walk asks Windows
    /// for every device of a class and reads each one's ids, which costs a
    /// burst of garbage for the collector. Run on a timer with nothing
    /// changed, such walks were most of what the program threw away while it
    /// sat still. Used from one thread.
    /// </summary>
    internal sealed class DeviceScanGate
    {
        /// <summary>How long after a device change every ask walks. A headset
        /// tracker node can fail its start after the node add Windows
        /// announced, and the threads that sweep every 3 s need three looks
        /// inside the window to catch such a late arrival as their timer
        /// did.</summary>
        internal const long SettleMs = 10000;

        private bool _walked;
        private int _changes;
        private long _walkedAt;
        private long _settleUntil = long.MinValue;

        /// <summary>The rescan of a gate that walks only after a change
        /// Windows reported, for a thread whose waits end at every change
        /// (<see cref="DeviceChanges.Listen"/>).</summary>
        internal const long NoRescan = long.MaxValue;

        /// <param name="rescanMs">The longest time between two walks, or
        /// <see cref="NoRescan"/>.</param>
        internal DeviceScanGate(long rescanMs) => RescanMs = rescanMs;

        /// <summary>The longest time between two walks.</summary>
        internal long RescanMs { get; }

        /// <summary>Whether to walk now. A yes counts as the walk.</summary>
        internal bool Due(long nowMs) => Due(nowMs, DeviceChanges.Count);

        /// <summary>Whether to walk now, given the changes Windows has
        /// reported so far. A yes counts as the walk.</summary>
        internal bool Due(long nowMs, int changes)
        {
            if (_walked && changes != _changes) _settleUntil = nowMs + SettleMs;
            if (_walked && changes == _changes && nowMs >= _settleUntil && nowMs - _walkedAt < RescanMs) return false;
            _walked = true;
            _changes = changes;
            _walkedAt = nowMs;
            return true;
        }

        /// <summary>Whether every ask walks now: before the first walk, after
        /// a change not yet asked about, and inside the settle window.</summary>
        internal bool Settling(long nowMs) => Settling(nowMs, DeviceChanges.Count);

        internal bool Settling(long nowMs, int changes) => !_walked || changes != _changes || nowMs < _settleUntil;

        /// <summary>How long a thread whose waits end at every change waits
        /// before it asks again, given its own interval.</summary>
        internal int WaitMs(long nowMs, int intervalMs) => WaitMs(nowMs, DeviceChanges.Count, intervalMs);

        /// <summary>The interval before the first walk, after a change not
        /// yet asked about and inside the settle window, as the thread's timer
        /// asked. Past the window, the time left to the rescan, and with
        /// <see cref="NoRescan"/> no timeout, since only a change makes a walk
        /// due.</summary>
        internal int WaitMs(long nowMs, int changes, int intervalMs)
        {
            if (Settling(nowMs, changes)) return intervalMs;
            if (RescanMs == NoRescan) return System.Threading.Timeout.Infinite;
            return (int)System.Math.Clamp(_walkedAt + RescanMs - nowMs, 1, int.MaxValue);
        }
    }
}
