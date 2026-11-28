using System;
using System.Collections.Generic;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The headset sweep walked every HID interface and every present device
    /// node of every class every 3 s with no tracker anywhere. It runs on the
    /// interval only while it has work in flight, and otherwise after a
    /// device change.
    /// </summary>
    public class HeadsetSweepGateTests
    {
        [Fact]
        public void WithNothingInFlight_TheSweepWaitsForADeviceChange()
        {
            Assert.False(InputManager.HeadsetSweepDue(running: false, now: 10_000, nextAt: 0, keepSweeping: false, changed: () => false));
            Assert.True(InputManager.HeadsetSweepDue(running: false, now: 10_000, nextAt: 0, keepSweeping: false, changed: () => true));
        }

        [Fact]
        public void WorkInFlight_KeepsTheInterval_AndAsksNoGate()
        {
            bool asked = false;
            Assert.True(InputManager.HeadsetSweepDue(running: false, now: 10_000, nextAt: 10_000, keepSweeping: true,
                changed: () => { asked = true; return false; }));
            Assert.False(asked);
            Assert.False(InputManager.HeadsetSweepDue(running: false, now: 9_999, nextAt: 10_000, keepSweeping: true, changed: () => true));
            Assert.False(InputManager.HeadsetSweepDue(running: true, now: 10_000, nextAt: 0, keepSweeping: true, changed: () => true));
        }

        private static DeviceScanGate EngineGate()
        {
            using var im = new InputManager();
            var field = typeof(InputManager).GetField("_headsetScan",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.NotNull(field);
            return (DeviceScanGate)field.GetValue(im);
        }

        /// <summary>One run of device passes every <paramref name="passMs"/>,
        /// with nothing in flight: the sweeps the gate lets through.</summary>
        private static List<long> Sweeps(DeviceScanGate gate, Func<long, int> changesBy, long end, long passMs)
        {
            var sweeps = new List<long>();
            long nextAt = 0;
            for (long now = 0; now <= end; now += passMs)
            {
                if (!InputManager.HeadsetSweepDue(false, now, nextAt, keepSweeping: false, changed: () => gate.Due(now, changesBy(now))))
                    continue;
                sweeps.Add(now);
                nextAt = now + 3000;
            }
            return sweeps;
        }

        /// <summary>With nothing in flight and nothing changing the sweep ran
        /// every 15 s all the same: 38 sweeps in ten minutes of 2 s passes
        /// before, 1 now.</summary>
        [Fact]
        public void WithNothingChanging_TheSweepRunsOnceAtTheStart()
        {
            Assert.Equal(38, Sweeps(new DeviceScanGate(15000), _ => 0, 600_000, 2000).Count);
            Assert.Single(Sweeps(new DeviceScanGate(EngineGate().RescanMs), _ => 0, 600_000, 2000));
        }

        /// <summary>The old and the new gate side by side, 2 s and 5 s
        /// passes, an hour of random device changes. Both sweep at a 3 s
        /// interval, and a sweep the old gate made on its timer puts the two
        /// out of step by up to one interval, either way. So the first sweep
        /// after every change comes at most one interval after the old
        /// gate's, and inside every change's settle window the new gate sweeps
        /// as often as the old one did, at most one sweep fewer. What it
        /// leaves out are the old gate's timed sweeps with no change in
        /// sight.</summary>
        [Theory]
        [InlineData(2000)]
        [InlineData(5000)]
        public void AfterEveryChange_TheSweepsRunAsSoonAndAsOftenAsBefore(long passMs)
        {
            for (int seed = 1; seed <= 20; seed++)
            {
                var random = new Random(seed);
                var changes = new List<long>();
                for (long t = 1000; t < 3_500_000; t += 1000)
                    if (random.Next(90) == 0) changes.Add(t);
                int By(long now)
                {
                    int n = 0;
                    foreach (long c in changes) if (c <= now) n++;
                    return n;
                }
                var old = Sweeps(new DeviceScanGate(15000), By, 3_600_000, passMs);
                var now = Sweeps(new DeviceScanGate(EngineGate().RescanMs), By, 3_600_000, passMs);
                foreach (long c in changes)
                {
                    long firstOld = old.Find(x => x >= c);
                    long firstNew = now.Find(x => x >= c);
                    Assert.True(firstNew <= firstOld + 3000, $"seed {seed}: change at {c} swept at {firstNew}, before at {firstOld}");
                    int inOld = old.FindAll(x => x >= c && x < c + DeviceScanGate.SettleMs).Count;
                    int inNew = now.FindAll(x => x >= c && x < c + DeviceScanGate.SettleMs).Count;
                    Assert.True(inNew >= inOld - 1, $"seed {seed}: change at {c} swept {inNew} times, before {inOld}");
                }
                Assert.True(now.Count < old.Count, $"seed {seed}");
            }
        }

        /// <summary>The sweep check runs on every device pass (2 s, 5 s with no
        /// slot online), and a lambda that captured a local made a closure and
        /// a delegate on each. The gate's ask is made once.</summary>
        [Fact]
        public void TheHeadsetGateAskIsMadeOnce()
        {
            var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string source = System.IO.File.ReadAllText(System.IO.Path.Combine(d.FullName, "PadForge.App", "Common", "Input", "InputManager.Step1.UpdateDevices.cs"));
            Assert.Contains("_headsetGateAsk ??= () => _headsetScan.Due(Environment.TickCount64)", source);
            Assert.DoesNotContain("() => _headsetScan.Due(now)", source);
        }
    }
}
