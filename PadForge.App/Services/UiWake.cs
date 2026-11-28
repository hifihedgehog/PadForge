using System;
using System.Threading;

namespace PadForge.Services
{
    /// <summary>
    /// The one way another thread asks the window thread for an engine UI
    /// pass: a macro's request, a menu or the On-Screen Keyboard opening, a
    /// layer change, a device read that failed. Any thread may call
    /// <see cref="Request"/>. While the UI timer runs at its own rate the
    /// call costs a volatile read and a counter step, since the next tick
    /// reads the request. While the window is hidden and the timer is parked
    /// (<see cref="InputService"/>), the first call posts one pass and the
    /// calls after it, until that pass runs, post nothing.
    /// </summary>
    internal static class UiWake
    {
        private static Action s_target;

        /// <summary>Who runs the pass: the running engine's InputService, set
        /// at its start and cleared at its stop.</summary>
        internal static void Attach(Action target) => Volatile.Write(ref s_target, target);

        internal static void Detach(Action target) => Interlocked.CompareExchange(ref s_target, null, target);

        /// <summary>Asks for a pass. Never throws.</summary>
        internal static void Request()
        {
            try { Volatile.Read(ref s_target)?.Invoke(); }
            catch { }
        }
    }
}
