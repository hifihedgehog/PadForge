using System;

namespace PadForge.Common.Input
{
    /// <summary>
    /// When a device watch loop whose waits end at every device change
    /// (<see cref="DeviceChanges.Listen"/>) walks the system's devices, and
    /// how long it then sleeps. It walks at its first pass, after a change
    /// (at every interval for the gate's settle window, <see cref="DeviceScanGate"/>)
    /// and at every interval while the loop owes a look, a device that failed
    /// to open or a walk that failed. Two walks stay an interval apart, as the
    /// loop's timer kept them, so a burst of changes costs one walk and a
    /// device that fails at once is not looked for again in a spin. With
    /// nothing owed and the settle window over, the loop sleeps with no
    /// timeout, where its timer woke it every interval. Used from one thread.
    /// </summary>
    internal sealed class DeviceWalkPacer
    {
        private readonly DeviceScanGate _scan = new(DeviceScanGate.NoRescan);
        private readonly int _intervalMs;
        private long _walkedAt = long.MinValue / 2;
        private bool _held;

        /// <param name="intervalMs">The least time between two walks, the
        /// loop's old timer period.</param>
        internal DeviceWalkPacer(int intervalMs) => _intervalMs = intervalMs;

        /// <summary>Whether to walk now. <paramref name="owed"/> is a look the
        /// loop owes. A yes counts as the walk.</summary>
        internal bool Walk(long nowMs, bool owed) => Walk(nowMs, DeviceChanges.Count, owed);

        internal bool Walk(long nowMs, int changes, bool owed)
        {
            // The gate is asked on every pass, so a change starts its settle
            // window even on a pass held back by the interval. The window
            // outlasts the interval, so a held change is walked for later.
            bool want = _scan.Due(nowMs, changes) | owed;
            if (want && nowMs - _walkedAt >= _intervalMs)
            {
                _held = false;
                _walkedAt = nowMs;
                return true;
            }
            _held = want;
            return false;
        }

        /// <summary>How long to sleep after the pass: to the interval's end
        /// while a walk is held back or owed, the interval inside a settle
        /// window, and with no timeout otherwise.</summary>
        internal int WaitMs(long nowMs, bool owed) => WaitMs(nowMs, DeviceChanges.Count, owed);

        internal int WaitMs(long nowMs, int changes, bool owed)
            => _held || owed ? (int)Math.Clamp(_walkedAt + _intervalMs - nowMs, 1, _intervalMs)
                : _scan.WaitMs(nowMs, changes, _intervalMs);
    }
}
