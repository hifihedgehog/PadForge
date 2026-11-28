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
    /// device change, with a look on the old 15 s timer that sweeps when it
    /// finds work.
    /// </summary>
    public class HeadsetSweepGateTests
    {
        [Fact]
        public void WithNothingInFlight_TheSweepWaitsForADeviceChange()
        {
            Assert.Equal(InputManager.HeadsetLook.None, InputManager.HeadsetSweepKind(running: false, now: 10_000, nextAt: 0, keepSweeping: false, changed: () => false, timed: () => false));
            Assert.Equal(InputManager.HeadsetLook.Sweep, InputManager.HeadsetSweepKind(running: false, now: 10_000, nextAt: 0, keepSweeping: false, changed: () => true, timed: () => false));
        }

        [Fact]
        public void WorkInFlight_KeepsTheInterval_AndAsksNoGate()
        {
            bool asked = false;
            Assert.Equal(InputManager.HeadsetLook.Sweep, InputManager.HeadsetSweepKind(running: false, now: 10_000, nextAt: 10_000, keepSweeping: true,
                changed: () => { asked = true; return false; }, timed: () => { asked = true; return false; }));
            Assert.False(asked);
            Assert.Equal(InputManager.HeadsetLook.None, InputManager.HeadsetSweepKind(running: false, now: 9_999, nextAt: 10_000, keepSweeping: true, changed: () => true, timed: () => true));
            Assert.Equal(InputManager.HeadsetLook.None, InputManager.HeadsetSweepKind(running: true, now: 10_000, nextAt: 0, keepSweeping: true, changed: () => true, timed: () => true));
        }

        private static DeviceScanGate EngineGate(string name)
        {
            using var im = new InputManager();
            var field = typeof(InputManager).GetField(name,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.NotNull(field);
            return (DeviceScanGate)field.GetValue(im);
        }

        [Fact]
        public void TheEngineGates_AreTheChangeGateAndTheOldTimer()
        {
            Assert.Equal(InputManager.OnlyOnDeviceChanges, EngineGate("_headsetScan").RescanMs);
            Assert.Equal(15000, EngineGate("_headsetTimed").RescanMs);
        }

        private readonly record struct WorldState(string[] Paths, int FailedTrackers);

        /// <summary>One run of device passes with nothing in flight. The old
        /// procedure sweeps whenever its 15 s gate says. The new one sweeps
        /// after a change and looks on the timer, sweeping when the look finds
        /// work. Each pass that starts something is listed with what it saw:
        /// the state a sweep read, or the last sweep's state for a look that
        /// found nothing.</summary>
        private static List<(long At, bool Swept, WorldState Seen)> Run(bool newGates, Func<long, int> changesBy,
            Func<long, WorldState> world, long end, long passMs)
        {
            var oldGate = new DeviceScanGate(15000);
            var changeGate = new DeviceScanGate(InputManager.OnlyOnDeviceChanges);
            var timedGate = new DeviceScanGate(15000);
            var starts = new List<(long, bool, WorldState)>();
            long nextAt = 0;
            WorldState seen = default;
            for (long now = 0; now <= end; now += passMs)
            {
                InputManager.HeadsetLook kind;
                if (newGates)
                    kind = InputManager.HeadsetSweepKind(false, now, nextAt, false,
                        () => changeGate.Due(now, changesBy(now)), () => timedGate.Due(now, changesBy(now)));
                else
                    kind = InputManager.HeadsetSweepKind(false, now, nextAt, false, () => oldGate.Due(now, changesBy(now)), () => false);
                if (kind == InputManager.HeadsetLook.None) continue;
                nextAt = now + 3000;
                var state = world(now);
                bool sweep = kind == InputManager.HeadsetLook.Sweep
                    || InputManager.HeadsetLookFindsWork(false, seen.Paths, state.Paths, state.FailedTrackers);
                if (sweep) seen = state;
                starts.Add((now, sweep, seen));
            }
            return starts;
        }

        /// <summary>With nothing changing, ten minutes of 2 s passes swept
        /// 38 times before. Now once, with 37 looks.</summary>
        [Fact]
        public void WithNothingChanging_OneSweepAndTheLooksOnTheOldTimer()
        {
            var state = new WorldState(new[] { @"\\?\hid#a" }, 0);
            var old = Run(false, _ => 0, _ => state, 600_000, 2000);
            var now = Run(true, _ => 0, _ => state, 600_000, 2000);
            Assert.Equal(38, old.Count);
            Assert.Equal(38, now.Count);
            Assert.Single(now.FindAll(s => s.Swept));
        }

        /// <summary>The old and the new procedure side by side over an hour
        /// at 2 s and 5 s passes, with HID interfaces and spans where Windows
        /// does not answer the failed tracker check, that come and go at
        /// random times, most with a device change, some with none and some
        /// settling long after theirs. A check with no answer makes a look
        /// sweep (a failed tracker is work in flight, which sweeps on the
        /// interval under both). Both start on
        /// the same passes, so the first sweep after every change comes when
        /// it came before, and on every one of those passes the new procedure
        /// holds the interfaces the old one's sweep read.</summary>
        [Theory]
        [InlineData(2000)]
        [InlineData(5000)]
        public void EveryPassStartsWhenItDid_AndSeesWhatTheOldSweepSaw(long passMs)
        {
            for (int seed = 1; seed <= 20; seed++)
            {
                var random = new Random(seed);
                var spans = new List<(long At, long Until, string Path, bool NoAnswer)>();
                var changes = new List<long>();
                for (int n = 0; n < 40; n++)
                {
                    long at = random.Next(3_600_000);
                    long until = at + 2_000 + random.Next(600_000);
                    spans.Add((at, until, @"\\?\hid#dev" + n, random.Next(5) == 0));
                    int kind = random.Next(4);
                    if (kind == 1) changes.Add(at - 30_000 - random.Next(60_000));
                    else if (kind >= 2) changes.Add(at - random.Next(3_000));
                    if (random.Next(3) != 0) changes.Add(until);
                }
                int By(long now)
                {
                    int c = 0;
                    foreach (long t in changes) if (t <= now) c++;
                    return c;
                }
                WorldState World(long now)
                {
                    var paths = new List<string>();
                    int failed = 0;
                    foreach (var s in spans)
                        if (s.At <= now && now < s.Until)
                        {
                            if (s.NoAnswer) failed = -1;
                            else paths.Add(s.Path);
                        }
                    paths.Sort(StringComparer.OrdinalIgnoreCase);
                    return new WorldState(paths.ToArray(), failed);
                }
                var old = Run(false, By, World, 3_600_000, passMs);
                var now = Run(true, By, World, 3_600_000, passMs);
                Assert.Equal(old.Count, now.Count);
                for (int i = 0; i < old.Count; i++)
                {
                    Assert.Equal(old[i].At, now[i].At);
                    Assert.Equal(old[i].Seen.Paths, now[i].Seen.Paths);
                }
                Assert.True(now.FindAll(s => s.Swept).Count < old.Count, $"seed {seed}");
            }
        }

        [Fact]
        public void ALook_FindsWork_WhenAnythingASweepActsOnMoved()
        {
            var a = new[] { "x", "y" };
            Assert.False(InputManager.HeadsetLookFindsWork(false, a, new[] { "x", "Y" }, 0));
            Assert.True(InputManager.HeadsetLookFindsWork(true, a, a, 0));
            Assert.True(InputManager.HeadsetLookFindsWork(false, a, new[] { "x" }, 0));
            Assert.True(InputManager.HeadsetLookFindsWork(false, a, new[] { "x", "z" }, 0));
            Assert.True(InputManager.HeadsetLookFindsWork(false, a, null, 0));
            Assert.True(InputManager.HeadsetLookFindsWork(false, null, a, 0));
            Assert.True(InputManager.HeadsetLookFindsWork(false, a, a, 1));
            Assert.True(InputManager.HeadsetLookFindsWork(false, a, a, -1));
        }

        /// <summary>A known tracker that an opened tracker carries is not
        /// absent, so it leaves the sweep to the gates. One that no opened
        /// tracker carries keeps the 3 s interval, and so does a tracker the
        /// poll thread retired, until the sweep that opens it again.</summary>
        [Fact]
        public void AnOpenKnownTracker_LeavesTheSweepToTheGates()
        {
            const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            using var im = new InputManager();
            var known = (HashSet<ulong>)typeof(InputManager).GetField("_headsetKnownAddresses", Private).GetValue(im);
            var opened = (Dictionary<string, SonyHeadsetMotionDevice>)typeof(InputManager).GetField("_openedHeadsets", Private).GetValue(im);
            var mustRepeat = typeof(InputManager).GetMethod("HeadsetSweepMustRepeat", Private);
            SonyHeadsetMotionDevice Open(ulong address)
            {
                var dev = new SonyHeadsetMotionDevice(new SonyHeadsetMotionRuntime.Candidate
                {
                    Path = @"\\?\hid#test&" + address.ToString("X12"),
                    Name = "Tracker",
                    BluetoothAddress = address,
                });
                opened[dev.DevicePath] = dev;
                return dev;
            }
            var devices = new List<SonyHeadsetMotionDevice>();
            try
            {
                foreach (ulong persisted in SonyHeadsetMotionRuntime.GetPersistedAddresses()) devices.Add(Open(persisted));
                const ulong A = 0x0000A1B2C3D4E5F6, B = 0x0000B1B2C3D4E5F6;
                known.Add(A);
                Assert.True((bool)mustRepeat.Invoke(im, null));
                devices.Add(Open(A));
                Assert.False((bool)mustRepeat.Invoke(im, null));
                known.Add(B);
                Assert.True((bool)mustRepeat.Invoke(im, null));
            }
            finally
            {
                opened.Clear();
                foreach (var dev in devices) dev.Dispose();
            }

            var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string source = System.IO.File.ReadAllText(System.IO.Path.Combine(d.FullName, "PadForge.App", "Common", "Input", "InputManager.Step1.UpdateDevices.cs"));
            Assert.Contains("_headsetKeepSweeping || _headsetRetired,", source);
        }

        [Fact]
        public void WorkInFlight_SweepsWithoutAskingEitherGate()
        {
            int asked = 0;
            Assert.Equal(InputManager.HeadsetLook.Sweep, InputManager.HeadsetSweepKind(false, 10_000, 0, true,
                () => { asked++; return false; }, () => { asked++; return false; }));
            Assert.Equal(0, asked);
            Assert.Equal(InputManager.HeadsetLook.Look, InputManager.HeadsetSweepKind(false, 10_000, 0, false, () => false, () => true));
            Assert.Equal(InputManager.HeadsetLook.Sweep, InputManager.HeadsetSweepKind(false, 10_000, 0, false, () => true, () => true));
            Assert.Equal(InputManager.HeadsetLook.None, InputManager.HeadsetSweepKind(true, 10_000, 0, false, () => true, () => true));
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
