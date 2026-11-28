using System;
using System.Threading;

namespace PadForge.Services
{
    /// <summary>
    /// How the engine and the services it drives ask the window thread for
    /// a UI pass: a macro's request, a menu or the On-Screen Keyboard
    /// opening, a layer change, a crosshair, screen or problem recording
    /// request, a measurement for the polling rate's pick, a show queued for
    /// a Bliss-Box or keyboard screen. A row going online or offline asks
    /// through <c>UserDevice.OnlineNotice</c>, which InputService subscribes
    /// its RequestUiPass to, and a change of the window in front through a
    /// WinEvent hook whose callback calls RequestUiPass. Any thread may call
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
