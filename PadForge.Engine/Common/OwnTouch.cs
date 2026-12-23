using System;
using System.Threading;

namespace PadForge.Engine.Common
{
    /// <summary>
    /// Tells PadForge's own touches from a finger on this PC's screen.
    ///
    /// <para>PadForge touches the screen for a device that watches it (Remote
    /// Play). Windows then makes mouse events of the touch, for programs that
    /// know the mouse alone. They look the same as a real finger's: one
    /// signature, no device, and no room for a stamp of PadForge's
    /// (<see cref="InputHookManager.OutputTag"/>). So the time tells them
    /// apart, as in Chrome Remote Desktop
    /// (remoting/host/win/input_extra_info.h): one counts as PadForge's while a
    /// touch of its own is down, and for 150 ms after the last went up.</para>
    /// </summary>
    public static class OwnTouch
    {
        private const long TailMs = 150;

        // A finger that is down ends in the far future.
        private static long _ended = long.MinValue / 2;

        /// <summary>Test seam: a clock in milliseconds. Null in the
        /// app.</summary>
        internal static Func<long> ClockForTest;

        private static long Now => ClockForTest?.Invoke() ?? Environment.TickCount64;

        /// <summary>A touch goes down, or goes on. Said before Windows gets it,
        /// since a hook can hear of it before the call returns.</summary>
        public static void Down() => Volatile.Write(ref _ended, long.MaxValue);

        /// <summary>None is down any more.</summary>
        public static void Up() => Volatile.Write(ref _ended, Now);

        /// <summary>Whether one is down, or went up at most so long
        /// ago.</summary>
        public static bool Within(long milliseconds)
        {
            long ended = Volatile.Read(ref _ended);
            return ended == long.MaxValue || Now - ended <= milliseconds;
        }

        /// <summary>Whether a mouse event was made of a finger's or a pen's
        /// touch, by its extra information. Windows signs these
        /// (MI_WP_SIGNATURE) and numbers them in the low byte.</summary>
        public static bool IsTouch(long extraInformation) => ((ulong)extraInformation & 0xFFFFFF00) == 0xFF515700;

        /// <summary>Whether a mouse event was made of a touch of
        /// PadForge's.</summary>
        internal static bool Made(long extraInformation) => IsTouch(extraInformation) && Within(TailMs);
    }
}
