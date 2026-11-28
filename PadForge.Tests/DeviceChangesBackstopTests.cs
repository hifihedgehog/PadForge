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
            // full check, read once per its period.
            full = 11;
            Assert.False(DeviceChanges.Check(t + DeviceChanges.FullCheckMs - 1));
            Assert.True(DeviceChanges.Check(t + DeviceChanges.FullCheckMs));
            Assert.Equal(2, fullReads);
            Assert.Equal(count + 2, DeviceChanges.Count);

            // A fingerprint Windows could not give changes nothing.
            quick = null;
            Assert.False(DeviceChanges.Check(t + DeviceChanges.FullCheckMs + DeviceChanges.QuickCheckMs));
            quick = 2;
            Assert.False(DeviceChanges.Check(t + DeviceChanges.FullCheckMs + 2 * DeviceChanges.QuickCheckMs));
        }

        [Fact]
        public void TheBackstopPeriodsAreTheTimersTheWaitsReplaced()
        {
            Assert.Equal(2000, DeviceChanges.QuickCheckMs);
            Assert.Equal(15000, DeviceChanges.FullCheckMs);
        }
    }
}
