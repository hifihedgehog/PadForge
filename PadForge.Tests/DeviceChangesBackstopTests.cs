using System;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The backstop behind the device-change waits: a fingerprint of
    /// the present devices that moved counts as a change Windows reported, at
    /// the periods the waits' timers had, so a device no notice announced is
    /// found no later than those timers found it. The fingerprints here are
    /// stand-ins.</summary>
    [Collection("DeviceChanges")]
    public class DeviceChangesBackstopTests : IDisposable
    {
        private readonly Func<long?> _quick = DeviceChanges.QuickSignature;
        private readonly Func<long?> _full = DeviceChanges.FullSignature;

        public void Dispose()
        {
            DeviceChanges.QuickSignature = _quick;
            DeviceChanges.FullSignature = _full;
            DeviceChanges.ResetChecksForTest();
        }

        [Fact]
        public void AFingerprintThatMoves_CountsAsADeviceChange_AtItsPeriod()
        {
            long? quick = 1, full = 10;
            int fullReads = 0;
            DeviceChanges.QuickSignature = () => quick;
            DeviceChanges.FullSignature = () => { fullReads++; return full; };
            DeviceChanges.ResetChecksForTest();
            long t = 1_000_000;

            Assert.False(DeviceChanges.Check(t));
            Assert.Equal(1, fullReads);
            int count = DeviceChanges.Count;
            Assert.False(DeviceChanges.Check(t + DeviceChanges.QuickCheckMs));
            Assert.Equal(1, fullReads);

            // The HID interfaces moved: a change at the next quick check.
            quick = 2;
            Assert.True(DeviceChanges.Check(t + 2 * DeviceChanges.QuickCheckMs));
            Assert.Equal(count + 1, DeviceChanges.Count);

            // The USB nodes or a driver's interfaces moved: a change at the
            // full check, read at the last tick that keeps its period.
            full = 11;
            long q = DeviceChanges.QuickCheckMs;
            Assert.False(DeviceChanges.Check(t + 6 * q));
            Assert.True(DeviceChanges.Check(t + 7 * q));
            Assert.Equal(2, fullReads);
            Assert.Equal(count + 2, DeviceChanges.Count);

            // A fingerprint Windows could not give changes nothing.
            quick = null;
            Assert.False(DeviceChanges.Check(t + 8 * q));
            quick = 2;
            Assert.False(DeviceChanges.Check(t + 9 * q));
        }

        /// <summary>The timer ticks every <see cref="DeviceChanges.QuickCheckMs"/>,
        /// and the full fingerprint is read on the tick that keeps the time
        /// between reads within <see cref="DeviceChanges.FullCheckMs"/>, the
        /// rescan the walks had: never later, and no sooner than a tick
        /// earlier.</summary>
        [Fact]
        public void TheFullCheck_ComesWithinItsPeriod_AtTheTimersTicks()
        {
            int fullReads = 0;
            DeviceChanges.QuickSignature = () => 1;
            DeviceChanges.FullSignature = () => { fullReads++; return 10; };
            DeviceChanges.ResetChecksForTest();
            long t = 1_000_000;
            var reads = new System.Collections.Generic.List<long>();
            for (int tick = 0; tick <= 60; tick++)
            {
                int before = fullReads;
                // A pool timer's tick lands a few milliseconds either side.
                long now = t + tick * (long)DeviceChanges.QuickCheckMs + (tick % 3 == 0 ? 16 : tick % 3 == 1 ? -16 : 0);
                DeviceChanges.Check(now);
                if (fullReads != before) reads.Add(now);
            }
            Assert.True(reads.Count > 4);
            for (int i = 1; i < reads.Count; i++)
            {
                long gap = reads[i] - reads[i - 1];
                Assert.True(gap <= DeviceChanges.FullCheckMs, $"full checks {gap} ms apart");
                Assert.True(gap > DeviceChanges.FullCheckMs - 2 * DeviceChanges.QuickCheckMs, $"full checks {gap} ms apart");
            }
        }

        /// <summary>The last listener's leaving stops the timer and waits for
        /// a check in flight, so no check runs after it.</summary>
        [Fact]
        public void TheLastUnlisten_WaitsForACheckInFlight()
        {
            using var entered = new System.Threading.ManualResetEventSlim();
            using var release = new System.Threading.ManualResetEventSlim();
            DeviceChanges.QuickSignature = () => { entered.Set(); release.Wait(5000); return 1; };
            DeviceChanges.FullSignature = () => 10;
            DeviceChanges.ResetChecksForTest();
            using var wake = new System.Threading.AutoResetEvent(false);
            DeviceChanges.Listen(wake);
            var leave = new System.Threading.Thread(() => DeviceChanges.Unlisten(wake)) { IsBackground = true };
            try
            {
                Assert.True(entered.Wait(5000));
                leave.Start();
                Assert.False(leave.Join(300), "Unlisten returned while a check ran");
            }
            finally
            {
                release.Set();
                if (!leave.IsAlive) DeviceChanges.Unlisten(wake);
            }
            Assert.True(leave.Join(5000));
        }

        /// <summary>A service's start listens, and the backstop then reads
        /// the fingerprints, so a test class that starts one hands the
        /// backstop stand-ins that never move: the test PC's own devices
        /// add no walk to a count the test asserts.</summary>
        [Fact]
        public void EveryTestThatStartsAMonitor_GivesTheBackstopStandIns()
        {
            var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            var missing = new System.Collections.Generic.List<string>();
            int starters = 0;
            foreach (var file in System.IO.Directory.GetFiles(System.IO.Path.Combine(d.FullName, "PadForge.Tests"), "*.cs", System.IO.SearchOption.AllDirectories))
            {
                string source = System.IO.File.ReadAllText(file);
                if (!source.Contains("new SpaceMouseService(") && !source.Contains("new VendorUsbBindingService(")) continue;
                starters++;
                if (!source.Contains("new DeviceChangesStandIns()")) missing.Add(System.IO.Path.GetFileName(file));
            }
            Assert.True(starters >= 2);
            Assert.True(missing.Count == 0, "no stand-in fingerprints: " + string.Join(", ", missing));
        }

        [Fact]
        public void TheBackstopPeriodsAreTheTimersTheWaitsReplaced()
        {
            Assert.Equal(2000, DeviceChanges.QuickCheckMs);
            Assert.Equal(15000, DeviceChanges.FullCheckMs);
        }
    }

    /// <summary>For a test that starts a monitor: fingerprints that never
    /// move in place of the PC's, and none remembered, until disposed.</summary>
    internal sealed class DeviceChangesStandIns : IDisposable
    {
        private readonly Func<long?> _quick = DeviceChanges.QuickSignature;
        private readonly Func<long?> _full = DeviceChanges.FullSignature;

        public DeviceChangesStandIns()
        {
            DeviceChanges.QuickSignature = () => 1;
            DeviceChanges.FullSignature = () => 1;
            DeviceChanges.ResetChecksForTest();
        }

        public void Dispose()
        {
            DeviceChanges.QuickSignature = _quick;
            DeviceChanges.FullSignature = _full;
            DeviceChanges.ResetChecksForTest();
        }
    }
}
