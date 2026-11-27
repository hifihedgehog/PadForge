using System.Threading;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    public class Ds3WatchWaitTests
    {
        /// <summary>The DS3 and Move watches looked every 500 ms with no pad.
        /// They sleep with no timeout unless a gate settles, a found path
        /// would not open, or a failed bind is owed its retry.</summary>
        [Fact]
        public void ThePadWatches_SleepWithNoPad_AndLookOnlyWhileALookIsOwed()
        {
            Assert.Equal(Timeout.Infinite, Ds3DirectService.NoPadWaitMs(Timeout.Infinite, false, false, 0));
            Assert.Equal(Ds3DirectService.LookMs, Ds3DirectService.NoPadWaitMs(Ds3DirectService.LookMs, false, false, 0));
            Assert.Equal(Ds3DirectService.LookMs, Ds3DirectService.NoPadWaitMs(Timeout.Infinite, true, false, 0));
            Assert.Equal(5000, Ds3DirectService.NoPadWaitMs(Timeout.Infinite, false, true, 10000));
            Assert.Equal(1, Ds3DirectService.NoPadWaitMs(Timeout.Infinite, false, true, 20000));
            Assert.Equal(Ds3DirectService.LookMs, Ds3DirectService.NoPadWaitMs(Ds3DirectService.LookMs, false, true, 1000));
        }
    }
}
