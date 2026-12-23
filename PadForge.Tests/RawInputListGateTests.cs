using System;
using System.Collections.Generic;
using System.Diagnostics;
using PadForge.Common.Input;
using PadForge.Engine;
using Xunit;
using Xunit.Abstractions;

namespace PadForge.Tests
{
    /// <summary>
    /// The Raw Input lists open every keyboard, mouse and Consumer Control
    /// collection for its name and ids. They are read in full after a device
    /// change or a list that failed. On the 15 s timer they were read on
    /// before, only Raw Input's handles are read, and the lists in full when
    /// those moved, so an entry Windows lists with no device change is found
    /// when it was before.
    /// </summary>
    public class RawInputListGateTests
    {
        private readonly ITestOutputHelper _output;

        public RawInputListGateTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public void WithNothingNew_ThePassLooksAtNothing()
            => Assert.Equal(InputManager.RawInputLook.None, InputManager.RawInputLookDue(false, () => false, () => false));

        [Fact]
        public void ADeviceChange_ReadsTheLists()
            => Assert.Equal(InputManager.RawInputLook.List, InputManager.RawInputLookDue(false, () => true, () => true));

        [Fact]
        public void TheOldTimer_ReadsTheHandles()
            => Assert.Equal(InputManager.RawInputLook.Handles, InputManager.RawInputLookDue(false, () => false, () => true));

        /// <summary>Both gates are asked on every pass that asks one, so the
        /// timer walks as the old gate did. Neither is asked while a failed
        /// list asks for a read, as the old gate was not.</summary>
        [Fact]
        public void AFailedList_ReadsAgainWithoutAskingEitherGate()
        {
            int asked = 0;
            Assert.Equal(InputManager.RawInputLook.List,
                InputManager.RawInputLookDue(true, () => { asked++; return false; }, () => { asked++; return false; }));
            Assert.Equal(0, asked);
            InputManager.RawInputLookDue(false, () => { asked++; return true; }, () => { asked++; return true; });
            Assert.Equal(2, asked);
        }

        [Fact]
        public void TheListsAreReadWhenTheHandlesMoved()
        {
            var a = new List<(long, uint, bool)> { (1, 1, false), (2, 0, false) };
            var same = new List<(long, uint, bool)> { (1, 1, false), (2, 0, false) };
            var moved = new List<(long, uint, bool)> { (1, 1, false), (3, 0, false) };
            var claimed = new List<(long, uint, bool)> { (1, 1, true), (2, 0, false) };
            Assert.False(InputManager.RawInputListMoved(true, true, same, a, entryUnread: false));
            Assert.True(InputManager.RawInputListMoved(true, true, moved, a, entryUnread: false));
            Assert.True(InputManager.RawInputListMoved(true, true, claimed, a, entryUnread: false));
            Assert.True(InputManager.RawInputListMoved(true, true, new List<(long, uint, bool)> { (1, 1, false) }, a, entryUnread: false));
            Assert.True(InputManager.RawInputListMoved(false, true, same, a, entryUnread: false));
            Assert.True(InputManager.RawInputListMoved(true, false, same, a, entryUnread: false));
            Assert.True(InputManager.RawInputListMoved(true, true, same, a, entryUnread: true));
        }

        /// <summary>A world of Raw Input entries that come and go at random
        /// times, most with a device change Windows announces and some with
        /// none, and entries that settle long after their change. The old
        /// procedure (a full read whenever the 15 s gate said) and the new one
        /// (a full read after a change, the handles on the old timer) run side
        /// by side on 2 s passes for an hour. The lists they hold are the same
        /// on every pass.</summary>
        [Fact]
        public void TheListsAreTheSameOnEveryPassAsBefore()
        {
            for (int seed = 1; seed <= 30; seed++)
            {
                var random = new Random(seed);
                var spans = new List<(long At, long Until, long Handle)>();
                var changes = new List<long>();
                for (int n = 0; n < 40; n++)
                {
                    long at = random.Next(3_600_000);
                    long until = at + 5_000 + random.Next(1_200_000);
                    spans.Add((at, until, 100 + n));
                    int kind = random.Next(4);
                    if (kind == 0) { }                                    // no announcement at all
                    else if (kind == 1) changes.Add(at - 30_000 - random.Next(60_000)); // settles long after
                    else changes.Add(at - random.Next(3_000));
                    if (random.Next(3) != 0) changes.Add(until);
                }
                List<(long, uint, bool)> World(long now)
                {
                    var list = new List<(long, uint, bool)>();
                    foreach (var s in spans) if (s.At <= now && now < s.Until) list.Add((s.Handle, 1u, false));
                    list.Sort();
                    return list;
                }
                int ChangesBy(long now)
                {
                    int c = 0;
                    foreach (long t in changes) if (t <= now) c++;
                    return c;
                }

                var oldGate = new DeviceScanGate(15000);
                var changeGate = new DeviceScanGate(InputManager.OnlyOnDeviceChanges);
                var timedGate = new DeviceScanGate(15000);
                List<(long, uint, bool)> oldLists = null, newLists = null, known = new();
                bool knownRead = false;
                int oldReads = 0, newReads = 0, handleReads = 0;
                for (long now = 0; now <= 3_600_000; now += 2000)
                {
                    if (oldGate.Due(now, ChangesBy(now))) { oldLists = World(now); oldReads++; }

                    var look = InputManager.RawInputLookDue(false, () => changeGate.Due(now, ChangesBy(now)), () => timedGate.Due(now, ChangesBy(now)));
                    if (look != InputManager.RawInputLook.None)
                    {
                        var handles = World(now);
                        if (look == InputManager.RawInputLook.Handles) handleReads++;
                        if (look == InputManager.RawInputLook.List
                            || InputManager.RawInputListMoved(true, knownRead, handles, known, entryUnread: false))
                        {
                            newLists = World(now);
                            newReads++;
                            known = handles;
                            knownRead = true;
                        }
                    }
                    Assert.Equal(oldLists, newLists);
                }
                Assert.True(newReads < oldReads, $"seed {seed}: {newReads} full reads against {oldReads}");
                Assert.True(handleReads > 0);
            }
        }

        /// <summary>With nothing changing, ten minutes of 2 s passes read the
        /// lists in full 38 times before. Now once, with 37 reads of the
        /// handles alone.</summary>
        [Fact]
        public void WithNothingChanging_OneFullReadAndTheHandlesOnTheOldTimer()
        {
            var old = new DeviceScanGate(15000);
            var change = new DeviceScanGate(InputManager.OnlyOnDeviceChanges);
            var timed = new DeviceScanGate(15000);
            int oldReads = 0, full = 0, handles = 0;
            for (long now = 0; now <= 600_000; now += 2000)
            {
                if (old.Due(now, 0)) oldReads++;
                var look = InputManager.RawInputLookDue(false, () => change.Due(now, 0), () => timed.Due(now, 0));
                if (look == InputManager.RawInputLook.List) full++;
                if (look == InputManager.RawInputLook.Handles) handles++;
            }
            Assert.Equal(38, oldReads);
            Assert.Equal(1, full);
            Assert.Equal(37, handles);
        }

        private static RawInputListener.DeviceInfo Keyboard(long handle, string path)
            => new RawInputListener.DeviceInfo { Handle = new IntPtr(handle), DevicePath = path, Name = "k", Type = 1 };

        /// <summary>The engine's own look: a timed look with the handles of
        /// the last full read reads no list, one whose handles moved does,
        /// and so does one while a listed device's path was not read.</summary>
        [Fact]
        public void ATimedLook_ReadsTheListsOnlyWhenTheHandlesMoved()
        {
            using var im = new InputManager();
            var handles = new List<(long, uint, bool)> { (0x10, 1, false) };
            im.RawInputHandlesSeam = into => { into.Clear(); into.AddRange(handles); return true; };
            int reads = 0;
            im.RawInputListSeam = () => { reads++; return true; };
            im.SetRawInputListsForTest(new[] { Keyboard(-99, "aggregate://keyboards"), Keyboard(0x10, @"\\?\HID#VID_1&PID_2#1") },
                new[] { Keyboard(-98, "aggregate://mice") });

            im.LookAtRawInput(timed: false);
            Assert.Equal(1, reads);
            im.LookAtRawInput(timed: true);
            Assert.Equal(1, reads);

            handles.Add((0x20, 1, false));
            im.LookAtRawInput(timed: true);
            Assert.Equal(2, reads);
            im.LookAtRawInput(timed: true);
            Assert.Equal(2, reads);

            im.SetRawInputListsForTest(new[] { Keyboard(-99, "aggregate://keyboards"), Keyboard(0x10, "") },
                new[] { Keyboard(-98, "aggregate://mice") });
            im.LookAtRawInput(timed: true);
            Assert.Equal(3, reads);
        }

        /// <summary>A listed device whose name fell back to the generic one
        /// (no product string or registry name read) is read again on the
        /// old 15 s timer, as the full read the timer made before did, until
        /// its name reads.</summary>
        [Fact]
        public void ATimedLook_ReadsTheListsWhileANameFellBack()
        {
            using var im = new InputManager();
            var handles = new List<(long, uint, bool)> { (0x10, 1, false) };
            im.RawInputHandlesSeam = into => { into.Clear(); into.AddRange(handles); return true; };
            int reads = 0;
            im.RawInputListSeam = () => { reads++; return true; };
            var generic = Keyboard(0x10, @"\\?\HID#VID_1&PID_2#1");
            generic.Name = "Keyboard (0001:0002)";
            generic.NameIsFallback = true;
            im.SetRawInputListsForTest(new[] { Keyboard(-99, "aggregate://keyboards"), generic },
                new[] { Keyboard(-98, "aggregate://mice") });

            im.LookAtRawInput(timed: false);
            Assert.Equal(1, reads);
            im.LookAtRawInput(timed: true);
            Assert.Equal(2, reads);
            im.LookAtRawInput(timed: true);
            Assert.Equal(3, reads);

            im.SetRawInputListsForTest(new[] { Keyboard(-99, "aggregate://keyboards"), Keyboard(0x10, @"\\?\HID#VID_1&PID_2#1") },
                new[] { Keyboard(-98, "aggregate://mice") });
            im.LookAtRawInput(timed: true);
            Assert.Equal(3, reads);
        }

        [Fact]
        public void ANameWithNoPathToReadIsTheFallback()
        {
            Assert.Equal("Keyboard", RawInputListener.ExtractFriendlyName("", 1, out bool keyboard));
            Assert.True(keyboard);
            Assert.Equal("Mouse", RawInputListener.ExtractFriendlyName(null, 0, out bool mouse));
            Assert.True(mouse);
        }

        /// <summary>The handle read on this PC: it lists every keyboard and
        /// mouse handle the full read finds, and what it costs. It opens no
        /// device: GetRawInputDeviceList alone, with the iCade query stood
        /// in for. The cost is that of the fastest of ten batches, since a
        /// busy PC makes a batch slower and never faster.</summary>
        [Fact]
        public void TheHandleRead_ListsTheHandles_AndCostsMicroseconds()
        {
            var feed = RawInputListener.ICadeFeed;
            RawInputListener.ICadeFeed = (h, m, f) => false;
            try
            {
                var into = new List<(long Handle, uint Type, bool Claimed)>();
                Assert.True(RawInputListener.ReadHandles(into));
                const int runs = 20;
                double us = double.MaxValue;
                for (int batch = 0; batch < 10; batch++)
                {
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < runs; i++) Assert.True(RawInputListener.ReadHandles(into));
                    us = Math.Min(us, sw.Elapsed.TotalMilliseconds * 1000 / runs);
                }
                _output.WriteLine($"ReadHandles: {into.Count} handles, {us:F1} us a read");
                Assert.True(us < 1000, $"{us:F1} us");
            }
            finally { RawInputListener.ICadeFeed = feed; }
        }

        /// <summary>The list check runs on every device pass (2 s, 5 s with no
        /// slot online), and its lambdas made a new delegate on each. The
        /// gates' asks are made once.</summary>
        [Fact]
        public void TheRawInputGateAsksAreMadeOnce()
        {
            var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string source = System.IO.File.ReadAllText(System.IO.Path.Combine(d.FullName, "PadForge.App", "Common", "Input", "InputManager.Step1.UpdateDevices.cs"));
            Assert.Contains("_rawInputGateAsk ??= () => _rawInputScan.Due(Environment.TickCount64)", source);
            Assert.Contains("_rawInputTimedAsk ??= () => _rawInputTimed.Due(Environment.TickCount64)", source);
            Assert.Contains("private readonly DeviceScanGate _rawInputTimed = new(15000);", source);
        }
    }
}
