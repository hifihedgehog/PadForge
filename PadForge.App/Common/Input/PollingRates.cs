using System;

namespace PadForge.Common.Input
{
    /// <summary>The polling rate as a setting: how the global rate and a
    /// profile's override resolve to the rate the loop runs at, and what an
    /// interval stored by an older PadForge becomes. The levels a person
    /// picks from are <see cref="PollingRateLevels"/>.</summary>
    internal static class PollingRates
    {
        /// <summary>The rate the loop runs at: the profile's override when it
        /// has one (0 is none), the global rate otherwise, and either held
        /// to the range the loop runs in.</summary>
        internal static int Resolve(int overrideHz, int globalHz)
            => Math.Clamp(overrideHz > 0 ? overrideHz : globalHz,
                InputManager.MinPollingRateHz, InputManager.MaxPollingRateHz);

        /// <summary>The rate of an interval in whole milliseconds, as
        /// PadForge stored the setting before version 6: 1 to 16 ms, so
        /// 1000 Hz down to 63. To the nearest hertz, a half going up.</summary>
        internal static int FromIntervalMs(int intervalMs)
            => (int)Math.Round(1000.0 / Math.Clamp(intervalMs, 1, 16), MidpointRounding.AwayFromZero);

    }
}
