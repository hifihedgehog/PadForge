using System;
using System.Collections.Generic;
using System.Reflection;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The headset sweep's repair walked every device node for a head-tracker
    /// node that failed its start on every sweep, every 3 s while a known
    /// tracker was away. It walks now when a device change is in sight, after
    /// a walk that threw, and when the one matched node's retry is due. The
    /// old and the new decision run side by side here over the same world:
    /// failed nodes that appear up to 7 s after the device change Windows
    /// announces for them (the gate's settle window holds three 3 s sweeps
    /// for that late arrival) and leave with a change, a rebind that fixes
    /// the node and one that does not, and two failed nodes at once.
    /// </summary>
    public class HeadsetRepairWalkTests
    {
        private const long Sweep = 3000;

        private readonly record struct Failed(long At, long Until, string Instance);

        private sealed class World
        {
            public readonly List<long> Changes = new();
            public readonly List<Failed> Nodes = new();

            public int ChangesBy(long now)
            {
                int n = 0;
                foreach (long c in Changes) if (c <= now) n++;
                return n;
            }

            public int Matches(long now, out string instance)
            {
                instance = null;
                int n = 0;
                foreach (var f in Nodes)
                    if (f.At <= now && now < f.Until) { n++; instance = f.Instance; }
                return n;
            }
        }

        /// <summary>One run of sweeps every 3 s. Returns each rebind as its
        /// time and node, and counts the walks.</summary>
        private static List<(long, string)> Run(World world, long end, bool gated, out int walks)
        {
            var gate = new DeviceScanGate(EngineRepairGate().RescanMs);
            var rebinds = new List<(long, string)>();
            int lastMatches = 0;
            string lastInstance = null;
            long lastTicks = 0;
            walks = 0;
            for (long now = 0; now <= end; now += Sweep)
            {
                bool changed = gate.Due(now, world.ChangesBy(now));
                if (gated && !InputManager.HeadsetRepairWalkDue(changed, false, lastMatches, now, lastTicks)) continue;
                walks++;
                int matches = world.Matches(now, out string instance);
                lastMatches = matches;
                if (InputManager.HeadsetRebindDue(matches, instance, lastInstance, now, lastTicks))
                {
                    lastInstance = instance;
                    lastTicks = now;
                    rebinds.Add((now, instance));
                }
            }
            return rebinds;
        }

        private static DeviceScanGate EngineRepairGate()
        {
            using var im = new InputManager();
            var field = typeof(InputManager).GetField("_headsetRepairScan", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            return (DeviceScanGate)field.GetValue(im);
        }

        [Fact]
        public void TheRepairGateWalksOnlyAfterADeviceChange()
            => Assert.Equal(InputManager.OnlyOnDeviceChanges, EngineRepairGate().RescanMs);

        [Fact]
        public void WithNoFailedNodeAndNoChange_TheRepairWalksOnce()
        {
            var world = new World();
            Run(world, 600_000, gated: false, out int oldWalks);
            Run(world, 600_000, gated: true, out int walks);
            Assert.Equal(201, oldWalks);
            Assert.Equal(1, walks);
        }

        [Fact]
        public void TheRebindsLandOnTheSameSweepsAsBefore()
        {
            for (int seed = 1; seed <= 30; seed++)
            {
                var random = new Random(seed);
                var world = new World();
                long t = 5_000;
                const long end = 1_800_000;
                int node = 0;
                while (t < end - 200_000)
                {
                    t += 20_000 + random.Next(120_000);
                    long change = t;
                    world.Changes.Add(change);
                    long at = change + random.Next(7_001);
                    // A rebind that fixes the node leaves with a change soon
                    // after, one that does not leaves it failed for minutes.
                    long until = random.Next(2) == 0 ? at + 2_000 + random.Next(10_000) : at + 60_000 + random.Next(240_000);
                    string instance = "BTHENUM\\TRACKER\\" + (node++);
                    world.Nodes.Add(new Failed(at, until, instance));
                    world.Changes.Add(until);
                    // Now and then a second node fails beside it.
                    if (random.Next(5) == 0)
                    {
                        long second = at + random.Next(3_000);
                        world.Changes.Add(second - random.Next(2_000));
                        world.Nodes.Add(new Failed(second, until, instance + "B"));
                    }
                    // Device changes that bring no failed node.
                    if (random.Next(3) == 0) world.Changes.Add(t + random.Next(60_000));
                    t = until;
                }

                var old = Run(world, end, gated: false, out int oldWalks);
                var now = Run(world, end, gated: true, out int walks);
                Assert.Equal(old, now);
                Assert.True(walks < oldWalks, $"seed {seed}: {walks} walks against {oldWalks}");
            }
        }

        [Fact]
        public void AWalkThatThrewWalksAgainOnTheNextSweep()
        {
            Assert.True(InputManager.HeadsetRepairWalkDue(changed: false, again: true, lastMatches: 0, now: 10_000, lastRebindTicks: 0));
            Assert.False(InputManager.HeadsetRepairWalkDue(changed: false, again: false, lastMatches: 0, now: 10_000, lastRebindTicks: 0));
        }

        [Fact]
        public void AMatchedNodeWalksAgainAtItsRetryTime()
        {
            Assert.False(InputManager.HeadsetRepairWalkDue(false, false, 1, 60_000, 0));
            Assert.True(InputManager.HeadsetRepairWalkDue(false, false, 1, 60_001, 0));
            Assert.False(InputManager.HeadsetRepairWalkDue(false, false, 2, 600_000, 0));
        }
    }
}
