using System;
using System.Collections.Generic;
using System.Diagnostics;
using PadForge.Common.Input;
using PadForge.Services;
using Xunit;
using Xunit.Abstractions;

namespace PadForge.Tests
{
    /// <summary>
    /// The headset sweep's repair walked every device node of every class for
    /// a head-tracker node that failed its start, on every sweep. Every sweep
    /// still looks, but first asks whether any present Bluetooth node has a
    /// child that failed its start, and walks only when one has or Windows
    /// did not answer. A failed tracker node is such a child, so without one
    /// the walk finds none and the count is 0, as the walk would set it.
    /// </summary>
    public class HeadsetRepairWalkTests
    {
        private readonly ITestOutputHelper _output;

        public HeadsetRepairWalkTests(ITestOutputHelper output) => _output = output;

        private const long Sweep = 3000;

        /// <summary>A failed node under a Bluetooth parent: a head tracker,
        /// or another device whose node failed its start.</summary>
        private readonly record struct Failed(long At, long Until, string Instance, bool Tracker);

        private static (int Matches, string Instance, bool AnyChild) Look(List<Failed> nodes, long now)
        {
            int matches = 0;
            string instance = null;
            bool any = false;
            foreach (var f in nodes)
            {
                if (now < f.At || now >= f.Until) continue;
                any = true;
                if (!f.Tracker) continue;
                matches++;
                instance = f.Instance;
            }
            return (matches, instance, any);
        }

        /// <summary>Sweeps every 3 s. Each rebind with its time and node, the
        /// count after each sweep, and the walks made.</summary>
        private static (List<(long, string)> Rebinds, List<int> Counts, int Walks) Run(List<Failed> nodes, long end, bool checkFirst)
        {
            var rebinds = new List<(long, string)>();
            var counts = new List<int>();
            string lastInstance = null;
            long lastTicks = 0;
            int walks = 0;
            for (long now = 0; now <= end; now += Sweep)
            {
                var world = Look(nodes, now);
                int matches;
                if (checkFirst && !InputManager.HeadsetRepairWalkDue(world.AnyChild ? 1 : 0)) matches = 0;
                else
                {
                    walks++;
                    matches = world.Matches;
                    if (InputManager.HeadsetRebindDue(matches, world.Instance, lastInstance, now, lastTicks))
                    {
                        lastInstance = world.Instance;
                        lastTicks = now;
                        rebinds.Add((now, world.Instance));
                    }
                }
                counts.Add(matches);
            }
            return (rebinds, counts, walks);
        }

        /// <summary>Failed nodes at random times with no device change at
        /// all, trackers and other devices, single and two at once, rebinds
        /// that fix the node and ones that leave it failed for minutes (60 s
        /// retries). The old repair (a walk every sweep) and the new one run
        /// side by side: every rebind lands on the same sweep for the same
        /// node and the count is the same after every sweep.</summary>
        [Fact]
        public void TheRebindsAndCountsAreTheSameOnEverySweep()
        {
            for (int seed = 1; seed <= 30; seed++)
            {
                var random = new Random(seed);
                var nodes = new List<Failed>();
                for (int n = 0; n < 25; n++)
                {
                    long at = random.Next(1_800_000);
                    long until = at + 1_000 + (random.Next(2) == 0 ? random.Next(10_000) : random.Next(300_000));
                    nodes.Add(new Failed(at, until, "BTHENUM\\NODE\\" + n, random.Next(3) != 0));
                }
                var old = Run(nodes, 1_800_000, checkFirst: false);
                var now = Run(nodes, 1_800_000, checkFirst: true);
                Assert.Equal(old.Rebinds, now.Rebinds);
                Assert.Equal(old.Counts, now.Counts);
                Assert.True(now.Walks < old.Walks, $"seed {seed}: {now.Walks} walks against {old.Walks}");
            }
        }

        [Fact]
        public void WithNoFailedBluetoothChild_TheRepairWalksNever()
        {
            var nodes = new List<Failed>();
            Assert.Equal(201, Run(nodes, 600_000, checkFirst: false).Walks);
            Assert.Equal(0, Run(nodes, 600_000, checkFirst: true).Walks);
        }

        [Fact]
        public void AFailedChild_OrNoAnswer_Walks()
        {
            Assert.True(InputManager.HeadsetRepairWalkDue(1));
            Assert.True(InputManager.HeadsetRepairWalkDue(-1));
            Assert.False(InputManager.HeadsetRepairWalkDue(0));
        }

        [Fact]
        public void AMatchedNodeIsRebound_WhenNewOrPastItsRetry()
        {
            Assert.True(InputManager.HeadsetRebindDue(1, "A", null, 10_000, 0));
            Assert.False(InputManager.HeadsetRebindDue(1, "A", "A", 60_000, 0));
            Assert.True(InputManager.HeadsetRebindDue(1, "A", "A", 60_001, 0));
            Assert.False(InputManager.HeadsetRebindDue(2, "A", null, 10_000, 0));
            Assert.False(InputManager.HeadsetRebindDue(0, null, null, 10_000, 0));
        }

        /// <summary>The checks on this PC, read only: Windows answers both,
        /// and what each costs beside the walk they stand before. When the
        /// check finds no failed Bluetooth child, the walk finds no failed
        /// head tracker.</summary>
        [Fact]
        public void TheChecksAnswerOnThisPc_AndCostLessThanTheWalk()
        {
            int child = HeadsetTrackerRepair.FailedBluetoothChild();
            Assert.NotEqual(-1, child);
            Assert.NotNull(HeadsetTrackerRepair.HidInterfacePaths());
            int matches = HeadsetTrackerRepair.FindFailedStartNode(out _, out _);
            if (child == 0) Assert.Equal(0, matches);

            double Time(Action a, int runs)
            {
                a();
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < runs; i++) a();
                return sw.Elapsed.TotalMilliseconds * 1000 / runs;
            }
            double check = Time(() => HeadsetTrackerRepair.FailedBluetoothChild(), 20);
            double paths = Time(() => HeadsetTrackerRepair.HidInterfacePaths(), 20);
            double walk = Time(() => HeadsetTrackerRepair.FindFailedStartNode(out _, out _), 20);
            _output.WriteLine($"FailedBluetoothChild {check:F0} us, HidInterfacePaths {paths:F0} us, FindFailedStartNode {walk:F0} us");
            Assert.True(check < walk, $"check {check:F0} us, walk {walk:F0} us");
        }
    }
}
