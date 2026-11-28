using System;
using System.Diagnostics;
using System.Threading;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The vendor USB binder sweeps at its start, after a device
    /// change and while a bind waits, and sleeps with no timeout otherwise.
    /// The sweep and the backstop's fingerprints here are stand-ins, so no
    /// test walks the real USB nodes.</summary>
    [Collection("DeviceChanges")]
    public class VendorUsbMonitorTests : IDisposable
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
        public void WithNothingToBind_TheBinderSweepsOnce_AndSleeps()
        {
            var svc = new VendorUsbBindingService(null, () => false, IntervalMs);
            svc.Start();
            try
            {
                Assert.True(WaitFor(() => svc.Passes >= 1));
                Thread.Sleep(10 * IntervalMs);
                Assert.Equal(1, svc.Walks);
                Assert.Equal(1, svc.Passes);
                DeviceChanges.Changed();
                Assert.True(WaitFor(() => svc.Walks >= 2));
            }
            finally { svc.Stop(); }
        }

        [Fact]
        public void ABindThatWaits_IsSweptForAgainAtTheInterval()
        {
            var svc = new VendorUsbBindingService(null, () => true, IntervalMs);
            svc.Start();
            try { Assert.True(WaitFor(() => svc.Walks >= 4)); }
            finally { svc.Stop(); }
        }

        [Fact]
        public void ASweepThatThrows_IsMadeAgainAtTheInterval()
        {
            int calls = 0;
            var svc = new VendorUsbBindingService(null, () => { Interlocked.Increment(ref calls); throw new InvalidOperationException(); }, IntervalMs);
            svc.Start();
            try { Assert.True(WaitFor(() => Volatile.Read(ref calls) >= 3)); }
            finally { svc.Stop(); }
        }

        [Fact]
        public void Stop_EndsTheBindersWait_AtOnce()
        {
            var svc = new VendorUsbBindingService(null, () => false, 60000);
            svc.Start();
            Assert.True(WaitFor(() => svc.Passes >= 1));
            var clock = Stopwatch.StartNew();
            svc.Stop();
            Assert.True(clock.ElapsedMilliseconds < 1000, $"Stop took {clock.ElapsedMilliseconds} ms");
        }
    }
}
