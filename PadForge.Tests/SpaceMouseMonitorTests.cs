using System;
using System.Diagnostics;
using System.Threading;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The SpaceMouse monitor walks the HID interfaces at its start,
    /// after a device change, when a reader ends and while a puck owes a
    /// retry, and sleeps with no timeout otherwise. The walk and the
    /// backstop's fingerprints here are stand-ins, so no test reaches a real
    /// device.</summary>
    [Collection("DeviceChanges")]
    public class SpaceMouseMonitorTests : IDisposable
    {
        private const int IntervalMs = 50;

        private readonly DeviceChangesStandIns _fingerprints = new DeviceChangesStandIns();

        public void Dispose() => _fingerprints.Dispose();

        private static bool WaitFor(Func<bool> done, int ms = 2000)
        {
            var clock = Stopwatch.StartNew();
            while (!done())
            {
                if (clock.ElapsedMilliseconds > ms) return false;
                Thread.Sleep(5);
            }
            return true;
        }

        [Fact]
        public void WithNothingOwed_TheMonitorWalksOnce_AndSleeps()
        {
            var svc = new SpaceMouseService(null, () => false, IntervalMs);
            svc.Start();
            try
            {
                Assert.True(WaitFor(() => svc.Passes >= 1));
                Thread.Sleep(10 * IntervalMs);
                Assert.Equal(1, svc.Walks);
                Assert.Equal(1, svc.Passes);
            }
            finally { svc.Stop(); }
        }

        [Fact]
        public void ADeviceChange_WalksAgain()
        {
            var svc = new SpaceMouseService(null, () => false, IntervalMs);
            svc.Start();
            try
            {
                Assert.True(WaitFor(() => svc.Walks >= 1));
                Thread.Sleep(2 * IntervalMs);
                DeviceChanges.Changed();
                Assert.True(WaitFor(() => svc.Walks >= 2));
            }
            finally { svc.Stop(); }
        }

        [Fact]
        public void APuckThatFailedToOpen_IsLookedForAgainAtTheInterval()
        {
            var svc = new SpaceMouseService(null, () => true, IntervalMs);
            svc.Start();
            try
            {
                Assert.True(WaitFor(() => svc.Walks >= 4));
            }
            finally { svc.Stop(); }
        }

        [Fact]
        public void AReaderThatEnds_WalksAgain_AnIntervalAfterTheLastWalk()
        {
            var svc = new SpaceMouseService(null, () => false, IntervalMs);
            svc.Start();
            try
            {
                Assert.True(WaitFor(() => svc.Walks >= 1));
                Thread.Sleep(2 * IntervalMs);
                svc.OnReaderEnded();
                Assert.True(WaitFor(() => svc.Walks >= 2));
                Thread.Sleep(10 * IntervalMs);
                Assert.Equal(2, svc.Walks);
            }
            finally { svc.Stop(); }
        }

        [Fact]
        public void Stop_EndsTheMonitorsWait_AtOnce()
        {
            var svc = new SpaceMouseService(null, () => false, 60000);
            svc.Start();
            Assert.True(WaitFor(() => svc.Walks >= 1));
            var clock = Stopwatch.StartNew();
            svc.Stop();
            Assert.True(clock.ElapsedMilliseconds < 1000, $"Stop took {clock.ElapsedMilliseconds} ms");
        }
    }
}
