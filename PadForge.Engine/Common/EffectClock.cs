using System;
using System.Diagnostics;

namespace PadForge.Engine
{
    /// <summary>
    /// The clock that a game's force feedback effects run on, in ms: when one
    /// began, when it ends, and how far its wave has come. It begins with
    /// Environment.TickCount64 and goes on with the performance counter,
    /// since TickCount64 moves in steps of about 16 ms, and a wave of 60 Hz
    /// is over once in each of them. The two drift apart, so a moment of this
    /// clock is compared with this clock alone.
    /// </summary>
    public static class EffectClock
    {
        private static readonly long s_began = Stopwatch.GetTimestamp(), s_beganTick = Environment.TickCount64;

        /// <summary>A test's clock, for the thread that sets it.</summary>
        [ThreadStatic] internal static Func<long> ForTest;

        public static long NowMs
            => ForTest?.Invoke() ?? s_beganTick + (long)Stopwatch.GetElapsedTime(s_began).TotalMilliseconds;
    }
}
