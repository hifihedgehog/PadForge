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
    /// still looks, but reads the failed children of present Bluetooth nodes
    /// and their hardware ids, which are the nodes that walk tests, and walks
    /// only when Windows did not answer that read. The count, the node and
    /// its hardware id are the walk's.
    /// </summary>
    public class HeadsetRepairWalkTests
    {
        private readonly ITestOutputHelper _output;

        public HeadsetRepairWalkTests(ITestOutputHelper output) => _output = output;

        private const long Sweep = 3000;

        /// <summary>A failed node under a Bluetooth parent: a head tracker,
        /// or another device whose node failed its start.</summary>
        private readonly record struct Failed(long At, long Until, string Instance, bool Tracker);

        private static (int Matches, string Instance) Look(List<Failed> nodes, long now)
        {
            int matches = 0;
            string instance = null;
            foreach (var f in nodes)
            {
                if (now < f.At || now >= f.Until) continue;
                if (!f.Tracker) continue;
                matches++;
                instance = f.Instance;
            }
            return (matches, instance);
        }

        /// <summary>Sweeps every 3 s. Each rebind with its time and node, the
        /// count after each sweep, and the walks made. With the check first,
        /// the check answers with the failed trackers, except on the sweeps
        /// where Windows did not answer it.</summary>
        private static (List<(long, string)> Rebinds, List<int> Counts, int Walks) Run(List<Failed> nodes, long end,
            bool checkFirst, Func<long, bool> noAnswer)
        {
            var rebinds = new List<(long, string)>();
            var counts = new List<int>();
            string lastInstance = null;
            long lastTicks = 0;
            int walks = 0;
            for (long now = 0; now <= end; now += Sweep)
            {
                var world = Look(nodes, now);
                int answer = noAnswer(now) ? -1 : world.Matches;
                if (!checkFirst || InputManager.HeadsetRepairWalkDue(answer)) walks++;
                int matches = world.Matches;
                if (InputManager.HeadsetRebindDue(matches, world.Instance, lastInstance, now, lastTicks))
                {
                    lastInstance = world.Instance;
                    lastTicks = now;
                    rebinds.Add((now, world.Instance));
                }
                counts.Add(matches);
            }
            return (rebinds, counts, walks);
        }

        /// <summary>Failed nodes at random times with no device change at
        /// all, trackers and other devices, single and two at once, rebinds
        /// that fix the node and ones that leave it failed for minutes (60 s
        /// retries), and checks Windows did not answer. The old repair (a walk
        /// every sweep) and the new one run side by side: every rebind lands
        /// on the same sweep for the same node, the count is the same after
        /// every sweep, and the new one walks only for a check with no
        /// answer.</summary>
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
                    nodes.Add(new Failed(at, until, "BTHENUM_NODE_" + n, random.Next(3) != 0));
                }
                var silent = new HashSet<long>();
                for (int n = 0; n < 20; n++) silent.Add(random.Next(600) * Sweep);
                var old = Run(nodes, 1_800_000, checkFirst: false, silent.Contains);
                var now = Run(nodes, 1_800_000, checkFirst: true, silent.Contains);
                Assert.Equal(old.Rebinds, now.Rebinds);
                Assert.Equal(old.Counts, now.Counts);
                Assert.Equal(silent.Count, now.Walks);
            }
        }

        [Fact]
        public void WithEveryCheckAnswered_TheRepairWalksNever()
        {
            var nodes = new List<Failed> { new(0, 600_000, "BTHENUM_TRACKER", true), new(0, 600_000, "BTHENUM_OTHER", false) };
            Assert.Equal(201, Run(nodes, 600_000, checkFirst: false, _ => false).Walks);
            Assert.Equal(0, Run(nodes, 600_000, checkFirst: true, _ => false).Walks);
        }

        [Fact]
        public void OnlyACheckWithNoAnswer_Walks()
        {
            Assert.False(InputManager.HeadsetRepairWalkDue(1));
            Assert.False(InputManager.HeadsetRepairWalkDue(2));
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

        /// <summary>The check and the walk match a node on the same test: a
        /// hardware id that carries the head-tracker collection.</summary>
        [Fact]
        public void AHeadTracker_IsTheNodeWhoseIdsCarryItsCollection()
        {
            Assert.True(HeadsetTrackerRepair.IsHeadTracker(new[] { "HID_VID&0002054C_PID&0CE0", "HID_VID&0002054C_UP:0020_U:00E1" }));
            Assert.True(HeadsetTrackerRepair.IsHeadTracker(new[] { "x&up:0020_u:00e1" }));
            Assert.False(HeadsetTrackerRepair.IsHeadTracker(new[] { "HID_VID&0002054C_UP:000C_U:0001" }));
            Assert.False(HeadsetTrackerRepair.IsHeadTracker(Array.Empty<string>()));
            Assert.False(HeadsetTrackerRepair.IsHeadTracker(null));
        }

        /// <summary>The check's answer from the failed Bluetooth children it
        /// read: a child whose ids did not read leaves it to the walk, other
        /// devices' children count for nothing, and the trackers are counted
        /// with the last one's instance and first hardware id.</summary>
        [Fact]
        public void TheFailedChildrenGiveTheWalksAnswer()
        {
            var tracker = new[] { "HID_A&UP:0020_U:00E1", "HID_A" };
            var other = new[] { "BTHENUM_SPP" };
            Assert.Equal(new HeadsetTrackerRepair.FailedTrackers(0, null, null), HeadsetTrackerRepair.TallyFailedChildren(null));
            Assert.Equal(new HeadsetTrackerRepair.FailedTrackers(0, null, null),
                HeadsetTrackerRepair.TallyFailedChildren(new[] { ("OTHER", other) }));
            Assert.Equal(new HeadsetTrackerRepair.FailedTrackers(1, "T1", "HID_A&UP:0020_U:00E1"),
                HeadsetTrackerRepair.TallyFailedChildren(new[] { ("OTHER", other), ("T1", tracker) }));
            Assert.Equal(new HeadsetTrackerRepair.FailedTrackers(2, "T2", "HID_B&UP:0020_U:00E1"),
                HeadsetTrackerRepair.TallyFailedChildren(new[] { ("T1", tracker), ("T2", new[] { "HID_B&UP:0020_U:00E1" }) }));
            Assert.Equal(-1, HeadsetTrackerRepair.TallyFailedChildren(new[] { ("T1", tracker), ("X", (string[])null) }).Matches);
            Assert.Equal(-1, HeadsetTrackerRepair.TallyFailedChildren(new[] { ("X", Array.Empty<string>()) }).Matches);
            Assert.Equal(-1, HeadsetTrackerRepair.TallyFailedChildren(new[] { ((string)null, tracker) }).Matches);
        }

        /// <summary>On this PC, read only: the check's hardware id read gives
        /// every present node the ids SetupDi gives it.</summary>
        [Fact]
        public void TheHardwareIdRead_ReadsWhatSetupDiReads()
        {
            var (compared, differ, noBuffer) = HeadsetTrackerRepair.CompareHardwareIdReadsForTest();
            _output.WriteLine($"{compared} nodes compared, {differ.Count} differ, no-buffer read answered 0x{noBuffer:X}");
            Assert.True(compared > 20, $"{compared} nodes");
            Assert.True(differ.Count == 0, "differ: " + string.Join(", ", differ));
        }

        /// <summary>The checks on this PC, read only: Windows answers both,
        /// the failed tracker check finds what the walk finds, and what each
        /// costs beside the walk it stands in for.</summary>
        [Fact]
        public void TheChecksAnswerOnThisPc_FindWhatTheWalkFinds_AndCostLessThanIt()
        {
            var check = HeadsetTrackerRepair.FailedTrackerChildren();
            Assert.NotEqual(-1, check.Matches);
            Assert.NotNull(HeadsetTrackerRepair.HidInterfacePaths());
            int matches = HeadsetTrackerRepair.FindFailedStartNode(out string instance, out string hardwareId);
            Assert.Equal(matches, check.Matches);
            if (matches == 1)
            {
                Assert.Equal(instance, check.Instance, ignoreCase: true);
                Assert.Equal(hardwareId, check.HardwareId);
            }

            double Time(Action a, int runs)
            {
                a();
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < runs; i++) a();
                return sw.Elapsed.TotalMilliseconds * 1000 / runs;
            }
            double checkUs = Time(() => HeadsetTrackerRepair.FailedTrackerChildren(), 20);
            double paths = Time(() => HeadsetTrackerRepair.HidInterfacePaths(), 20);
            double walk = Time(() => HeadsetTrackerRepair.FindFailedStartNode(out _, out _), 20);
            _output.WriteLine($"FailedTrackerChildren {checkUs:F0} us, HidInterfacePaths {paths:F0} us, FindFailedStartNode {walk:F0} us, {matches} failed trackers");
            Assert.True(checkUs < walk, $"check {checkUs:F0} us, walk {walk:F0} us");
        }
    }
}
