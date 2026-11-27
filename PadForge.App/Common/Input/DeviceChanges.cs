using System;
using System.Threading;

namespace PadForge.Common.Input
{
    /// <summary>
    /// How many times Windows has said a device came, went or changed driver
    /// since PadForge started: each WM_DEVICECHANGE the main window hears. A
    /// thread that looks for a device can look again when this moves, rather
    /// than walking the system's devices on a timer, and a thread that
    /// listens (<see cref="Listen"/>) can sleep with no timeout until it does.
    /// </summary>
    internal static class DeviceChanges
    {
        private static int s_count;
        private static readonly object s_listenGate = new();
        private static EventWaitHandle[] s_listeners = Array.Empty<EventWaitHandle>();

        /// <summary>The changes so far.</summary>
        internal static int Count => Volatile.Read(ref s_count);

        /// <summary>Windows said a device changed. The count moves first,
        /// then every listening handle is set, so a thread woken by its handle
        /// reads the new count.</summary>
        internal static void Changed()
        {
            PadForge.Engine.LoopWakes.Mark(PadForge.Engine.LoopWakes.Site.DeviceChange);
            Interlocked.Increment(ref s_count);
            foreach (var wake in Volatile.Read(ref s_listeners))
            {
                try { wake.Set(); }
                catch (ObjectDisposedException) { }
            }
        }

        /// <summary>Sets <paramref name="wake"/> at every change from now
        /// on, until <see cref="Unlisten"/>. Any thread.</summary>
        internal static void Listen(EventWaitHandle wake)
        {
            lock (s_listenGate)
            {
                if (Array.IndexOf(s_listeners, wake) >= 0) return;
                var next = new EventWaitHandle[s_listeners.Length + 1];
                s_listeners.CopyTo(next, 0);
                next[^1] = wake;
                Volatile.Write(ref s_listeners, next);
            }
        }

        /// <summary>Stops setting <paramref name="wake"/>. Any thread.</summary>
        internal static void Unlisten(EventWaitHandle wake)
        {
            lock (s_listenGate)
            {
                int at = Array.IndexOf(s_listeners, wake);
                if (at < 0) return;
                var next = new EventWaitHandle[s_listeners.Length - 1];
                Array.Copy(s_listeners, 0, next, 0, at);
                Array.Copy(s_listeners, at + 1, next, at, next.Length - at);
                Volatile.Write(ref s_listeners, next);
            }
        }
    }
}
