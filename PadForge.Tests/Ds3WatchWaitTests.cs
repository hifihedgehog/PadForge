using System;
using System.Diagnostics;
using System.IO;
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

        /// <summary>Each watch's wait ends at every device change and at Stop:
        /// it listens for the whole loop and Stop sets the wait.</summary>
        [Theory]
        [InlineData("Ds3DirectService.cs")]
        [InlineData("PsMoveDirectService.cs")]
        public void ThePadWatchesListenForDeviceChanges(string file)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string source = File.ReadAllText(Path.Combine(d.FullName, "PadForge.App", "Common", "Input", file)).Replace("\r\n", "\n");
            Assert.Contains("DeviceChanges.Listen(_lookWake);\n            try { WatchLoop(); }\n            finally { DeviceChanges.Unlisten(_lookWake); }", source);
            Assert.Contains("_writeSignal.Set();\n            _lookWake.Set();", source);
            Assert.Contains("{ WaitForPad(); continue; }", source);
        }

        /// <summary>Looks stay 500 ms apart as the old sleep kept them: a
        /// burst of device changes holds the next look to the interval, and
        /// Stop ends the hold at once.</summary>
        [Fact]
        public void ABurstOfChanges_HoldsTheNextLookToTheInterval()
        {
            using var wake = new AutoResetEvent(false);
            long lookedAt = Environment.TickCount64;
            var burst = new Thread(() => { for (int i = 0; i < 20; i++) { wake.Set(); Thread.Sleep(10); } }) { IsBackground = true };
            var clock = Stopwatch.StartNew();
            burst.Start();
            Ds3DirectService.FloorLooks(wake, lookedAt, () => true);
            long held = clock.ElapsedMilliseconds;
            Assert.True(burst.Join(5000));
            Assert.True(held >= Ds3DirectService.LookMs - 20, $"the look came after {held} ms");
            clock.Restart();
            Ds3DirectService.FloorLooks(wake, Environment.TickCount64, () => false);
            Assert.True(clock.ElapsedMilliseconds < 100);
        }
    }
}
