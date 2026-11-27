using System.Threading;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A device watch loop walks at its start, after a change and
    /// while it owes a look, never two walks inside its interval, and with
    /// nothing owed sleeps with no timeout (DeviceWalkPacer).</summary>
    public class DeviceWalkPacerTests
    {
        private const int Interval = 2000;

        [Fact]
        public void TheFirstPassWalks_ThenTheLoopSleepsWithNoTimeout()
        {
            var pacer = new DeviceWalkPacer(Interval);
            Assert.True(pacer.Walk(1000, 5, owed: false));
            Assert.Equal(Timeout.Infinite, pacer.WaitMs(1000, 5, owed: false));
            Assert.False(pacer.Walk(900000, 5, owed: false));
            Assert.Equal(Timeout.Infinite, pacer.WaitMs(900000, 5, owed: false));
        }

        [Fact]
        public void AChange_WalksAtEveryIntervalThroughTheSettleWindow_ThenSleeps()
        {
            var pacer = new DeviceWalkPacer(Interval);
            Assert.True(pacer.Walk(1000, 5, false));
            Assert.True(pacer.Walk(10000, 6, false));
            Assert.Equal(Interval, pacer.WaitMs(10000, 6, false));
            Assert.True(pacer.Walk(12000, 6, false));
            Assert.True(pacer.Walk(10000 + DeviceScanGate.SettleMs - 1, 6, false));
            Assert.False(pacer.Walk(10000 + DeviceScanGate.SettleMs + 1000, 6, false));
            Assert.Equal(Timeout.Infinite, pacer.WaitMs(10000 + DeviceScanGate.SettleMs + 1000, 6, false));
        }

        [Fact]
        public void ABurstOfChanges_CostsOneWalkPerInterval()
        {
            var pacer = new DeviceWalkPacer(Interval);
            Assert.True(pacer.Walk(1000, 5, false));
            Assert.True(pacer.Walk(10000, 6, false));
            Assert.False(pacer.Walk(10010, 7, false));
            Assert.Equal(Interval - 10, pacer.WaitMs(10010, 7, false));
            Assert.False(pacer.Walk(10500, 8, false));
            Assert.Equal(Interval - 500, pacer.WaitMs(10500, 8, false));
            Assert.True(pacer.Walk(12000, 8, false));
        }

        [Fact]
        public void AnOwedLook_WalksAtEveryInterval()
        {
            var pacer = new DeviceWalkPacer(Interval);
            Assert.True(pacer.Walk(1000, 5, owed: true));
            Assert.Equal(Interval, pacer.WaitMs(1000, 5, owed: true));
            Assert.False(pacer.Walk(1500, 5, owed: true));
            Assert.Equal(Interval - 500, pacer.WaitMs(1500, 5, owed: true));
            Assert.True(pacer.Walk(3000, 5, owed: true));
            Assert.True(pacer.Walk(5000, 5, owed: true));
            Assert.False(pacer.Walk(7000, 5, owed: false));
            Assert.Equal(Timeout.Infinite, pacer.WaitMs(7000, 5, owed: false));
        }

        /// <summary>A gate settles before its first walk, after a change it
        /// has not been asked about and for the window after one.</summary>
        [Fact]
        public void TheGateSettles_UntilTheWindowAfterAChangeEnds()
        {
            var gate = new DeviceScanGate(15000);
            Assert.True(gate.Settling(1000, 3));
            Assert.True(gate.Due(1000, 3));
            Assert.False(gate.Settling(1001, 3));
            Assert.True(gate.Settling(2000, 4));
            Assert.True(gate.Due(2000, 4));
            Assert.True(gate.Settling(2000 + DeviceScanGate.SettleMs - 1, 4));
            Assert.False(gate.Settling(2000 + DeviceScanGate.SettleMs, 4));
            Assert.Equal(15000 - DeviceScanGate.SettleMs, gate.WaitMs(2000 + DeviceScanGate.SettleMs, 4, 500));
            Assert.Equal(500, gate.WaitMs(2500, 4, 500));
        }
    }
}
