using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Raw Input lists opened every keyboard, mouse and Consumer Control
    /// collection on every 2 s device pass. They are read after a device
    /// change or a list that failed, and the gate is not asked when a failed
    /// list already asks for a read.
    /// </summary>
    public class RawInputListGateTests
    {
        [Fact]
        public void WithNothingNew_ThePassReadsNoList()
            => Assert.False(InputManager.RawInputListDue(again: false, changed: () => false));

        [Fact]
        public void ADeviceChange_ReadsTheLists()
            => Assert.True(InputManager.RawInputListDue(again: false, changed: () => true));

        [Fact]
        public void AFailedList_ReadsAgainWithoutAskingTheGate()
        {
            bool asked = false;
            Assert.True(InputManager.RawInputListDue(again: true, changed: () => { asked = true; return false; }));
            Assert.False(asked);
        }

        /// <summary>The engine's own gate, read off a manager.</summary>
        private static DeviceScanGate EngineGate()
        {
            using var im = new InputManager();
            var field = typeof(InputManager).GetField("_rawInputScan",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.NotNull(field);
            return (DeviceScanGate)field.GetValue(im);
        }

        /// <summary>The lists were read every 15 s with nothing changed: each
        /// read opens every keyboard, mouse and Consumer Control for its name
        /// and ids. Asked on every 2 s pass for ten minutes with no device
        /// change, the old gate read them 38 times and the engine's reads them
        /// once, at the start.</summary>
        [Fact]
        public void WithNoDeviceChange_TheListsAreReadOnceAtTheStart()
        {
            var old = new DeviceScanGate(15000);
            var gate = new DeviceScanGate(EngineGate().RescanMs);
            int oldReads = 0, reads = 0;
            for (long now = 0; now <= 600_000; now += 2000)
            {
                if (old.Due(now, 0)) oldReads++;
                if (gate.Due(now, 0)) reads++;
            }
            Assert.Equal(38, oldReads);
            Assert.Equal(1, reads);
        }

        /// <summary>The old and the new gate side by side over an hour of
        /// 2 s passes with device changes at random times, single and in
        /// bursts. On every pass that sees a change, and on every pass of the
        /// settle window after one, both read the lists, so a device that
        /// comes or goes is found on the same pass as before. The new gate
        /// reads on no pass the old one did not, and the passes it leaves
        /// out are the old gate's timed reads with no change in sight.</summary>
        [Fact]
        public void AfterEveryChange_TheListsAreReadOnTheSamePassesAsBefore()
        {
            for (int seed = 1; seed <= 20; seed++)
            {
                var random = new System.Random(seed);
                var old = new DeviceScanGate(15000);
                var gate = new DeviceScanGate(EngineGate().RescanMs);
                int changes = 0, seen = 0;
                long settleUntil = long.MinValue;
                int timedOnly = 0;
                for (long now = 0; now <= 3_600_000; now += 2000)
                {
                    // About one change a minute, sometimes three at once.
                    if (random.Next(30) == 0) changes += random.Next(3) == 0 ? 3 : 1;
                    bool oldReads = old.Due(now, changes);
                    bool reads = gate.Due(now, changes);
                    bool first = now == 0;
                    bool sawChange = changes != seen;
                    if (sawChange) settleUntil = now + DeviceScanGate.SettleMs;
                    seen = changes;
                    bool changeInSight = first || sawChange || now < settleUntil;

                    Assert.False(reads && !oldReads, $"seed {seed}: read at {now} where the old gate did not");
                    if (changeInSight)
                        Assert.True(reads && oldReads, $"seed {seed}: a change in sight at {now} went unread");
                    else
                    {
                        Assert.False(reads, $"seed {seed}: read at {now} with no change in sight");
                        if (oldReads) timedOnly++;
                    }
                }
                Assert.True(timedOnly > 0, $"seed {seed}: the old gate's timed reads did not show");
            }
        }

        /// <summary>The list check runs on every device pass (2 s, 5 s with no
        /// slot online), and its lambda made a new delegate on each. The
        /// gate's ask is made once.</summary>
        [Fact]
        public void TheRawInputGateAskIsMadeOnce()
        {
            var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string source = System.IO.File.ReadAllText(System.IO.Path.Combine(d.FullName, "PadForge.App", "Common", "Input", "InputManager.Step1.UpdateDevices.cs"));
            Assert.Contains("RawInputListDue(_rawInputListAgain, _rawInputGateAsk ??= () => _rawInputScan.Due(Environment.TickCount64))", source);
        }
    }
}
