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
    ///
    /// <para>The backstop: while a thread listens, the present devices'
    /// fingerprints are compared no further apart than the listeners'
    /// timers ran (every <see cref="QuickCheckMs"/> for the HID interfaces,
    /// the SpaceMouse sweep's period, and within <see cref="FullCheckMs"/>
    /// of the last read for the USB nodes with their drivers and the WinUSB,
    /// xusb22, DS3 and BthPS3 interfaces, the gated walks' rescan). A
    /// fingerprint that moved counts as a change Windows reported, so a
    /// device that arrives, leaves, starts late or changes driver with no
    /// notice is found no later than the timers found it, and the walks run
    /// only when something moved.</para>
    /// </summary>
    internal static class DeviceChanges
    {
        private static int s_count;
        private static readonly object s_listenGate = new();
        private static EventWaitHandle[] s_listeners = Array.Empty<EventWaitHandle>();

        /// <summary>How often the HID interfaces' fingerprint is compared.</summary>
        internal const int QuickCheckMs = 2000;

        /// <summary>The longest time between two comparisons of every
        /// fingerprint. The timer ticks every <see cref="QuickCheckMs"/>, so
        /// the full one is read on the last tick within this of the
        /// previous read, every 14 s.</summary>
        internal const int FullCheckMs = 15000;

        /// <summary>The interface classes the full check reads besides HID:
        /// PadForge's WinUSB package, xusb22, the DS3 WinUSB interface and
        /// BthPS3's raw PDO.</summary>
        internal static readonly Guid[] FullInterfaces =
        {
            new("FD826C66-3556-4845-9436-0FE7580DED02"),
            new("EC87F1E3-C13B-4100-B5F7-8B84D54260CB"),
            new("B35924D6-3E16-4A9E-9782-5524A4B79BAC"),
            new("968E1849-73B1-4876-B80A-ED6DD171489B"),
        };

        /// <summary>Test seams: the quick fingerprint and the full one.</summary>
        internal static Func<long?> QuickSignature = () => PadForge.Engine.DeviceSignature.InterfaceList(PadForge.Engine.DeviceSignature.Hid);
        internal static Func<long?> FullSignature = ReadFullSignature;

        private static Timer s_check;
        private static long? s_quick, s_full;
        private static long s_fullAt;
        private static int s_checking;

        private static long? ReadFullSignature()
        {
            long? usb = PadForge.Engine.DeviceSignature.Nodes("USB");
            if (usb == null) return null;
            ulong hash = (ulong)usb.Value;
            foreach (var g in FullInterfaces)
            {
                long? list = PadForge.Engine.DeviceSignature.InterfaceList(g);
                hash = hash * 1099511628211UL ^ (ulong)(list ?? 0);
            }
            return (long)hash;
        }

        /// <summary>One comparison: the quick fingerprint every call, the full
        /// one when the next call, <see cref="QuickCheckMs"/> on, would come
        /// more than <see cref="FullCheckMs"/> after its last read. True when
        /// one moved, which it reports as a change. A fingerprint Windows
        /// could not give is left as it was for the next call. Timer thread,
        /// or a test.</summary>
        internal static bool Check(long nowMs)
        {
            if (Interlocked.Exchange(ref s_checking, 1) != 0) return false;
            try
            {
                PadForge.Engine.LoopWakes.Mark(PadForge.Engine.LoopWakes.Site.DeviceCheck);
                bool moved = false;
                long? quick = QuickSignature();
                if (quick != null)
                {
                    if (s_quick != null && quick != s_quick) moved = true;
                    s_quick = quick;
                }
                if (nowMs - s_fullAt + QuickCheckMs > FullCheckMs || s_full == null)
                {
                    long? full = FullSignature();
                    if (full != null)
                    {
                        s_fullAt = nowMs;
                        if (s_full != null && full != s_full) moved = true;
                        s_full = full;
                    }
                }
                if (moved) Changed();
                return moved;
            }
            finally { Volatile.Write(ref s_checking, 0); }
        }

        /// <summary>Test seam: forgets the fingerprints, so the next check
        /// takes them as the first.</summary>
        internal static void ResetChecksForTest()
        {
            s_quick = s_full = null;
            s_fullAt = 0;
        }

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
                // The backstop runs while anything listens.
                s_check ??= new Timer(_ => { try { Check(Environment.TickCount64); } catch { } }, null, 0, QuickCheckMs);
            }
        }

        /// <summary>Stops setting <paramref name="wake"/>. The last listener's
        /// leaving stops the backstop and waits for a check in flight, so no
        /// check runs after it. Any thread but the timer's.</summary>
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
                if (next.Length == 0 && s_check != null)
                {
                    using var done = new ManualResetEvent(false);
                    if (s_check.Dispose(done)) done.WaitOne();
                    s_check = null;
                }
            }
        }
    }
}
