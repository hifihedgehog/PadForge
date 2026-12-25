using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The release cycles the USB port of a controller PadForge just hid, and
    /// SDL can lose the controller for good over that: a scan that looks for
    /// the first time once the controller is back keeps its entry with the
    /// dead handle and never opens it again. The device sweep looks after
    /// every controller the release cycled and has SDL open a lost one again,
    /// through SDL's ignore list and without a second cycle. It looks until
    /// the controller is open or has left, and at no other controller.
    /// </summary>
    public class CycledControllerReturnTests
    {
        private const string DualSense = "0x054c/0x0ce6", Edge = "0x054c/0x0df2", Switch = "0x057e/0x2009";
        private const string PadA = @"HID\VID_054C&PID_0CE6&MI_03\7&1A2B&0&0000";
        private const string PadB = @"HID\VID_054C&PID_0CE6&MI_03\7&5C6D&0&0000";
        private const string PadEdge = @"HID\VID_054C&PID_0DF2&MI_03\7&7E8F&0&0000";
        private const string PadSwitch = @"HID\VID_057E&PID_2009\7&9A0B&0&0000";

        private static readonly DateTime CycledAt = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
        private static DateTime After(int ms) => CycledAt.AddMilliseconds(ms);

        /// <summary>SDL's part, as SDL3.dll plays it: an entry per device path,
        /// with a driver or without. An entry whose model is on the ignore
        /// list loses its driver and its joystick. One without a driver is
        /// opened once its model is off the list. One whose reads failed keeps
        /// its driver and is not opened again while its path is listed.</summary>
        private sealed class Sdl
        {
            private sealed class Entry
            {
                public string Model;
                public bool Driver;
                public uint Joystick;
            }

            private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, string> _windows = new(StringComparer.OrdinalIgnoreCase);
            private uint _next;

            public string IgnoreList = InputManager.JoystickBlacklistDevices;
            public bool TakesTheList = true;
            public Action DuringUpdate;
            public readonly List<string> Writes = new();
            public int Updates;

            /// <summary>What PadForge has open, from the sweeps before.</summary>
            public (uint Joystick, string Id, ushort VendorId, ushort ProductId)[] Open = Array.Empty<(uint, string, ushort, ushort)>();

            public void PlugIn(string id, string model) => _windows[id] = model;
            public void Unplug(string id) => _windows.Remove(id);

            /// <summary>The port is cycled and the controller is back before
            /// SDL looks: the read failed, the path is listed.</summary>
            public void LoseOverACycle(string id) => _entries[id].Joystick = 0;

            /// <summary>SDL looked while the controller was away, and opens it
            /// at its return.</summary>
            public void ReturnOverACycle(string id)
            {
                _entries.Remove(id);
                Update();
            }

            public void Update()
            {
                Updates++;
                DuringUpdate?.Invoke();
                foreach (string id in _entries.Keys.Where(id => !_windows.ContainsKey(id)).ToArray()) _entries.Remove(id);
                foreach (var (id, model) in _windows)
                {
                    if (!_entries.TryGetValue(id, out var entry)) _entries[id] = entry = new Entry { Model = model };
                    if (IgnoreList.Split(',').Contains(entry.Model)) (entry.Driver, entry.Joystick) = (false, 0);
                    else if (!entry.Driver) (entry.Driver, entry.Joystick) = (true, ++_next);
                }
            }

            public bool Write(string value)
            {
                Writes.Add(value);
                if (TakesTheList) IgnoreList = value;
                return TakesTheList;
            }

            public (uint Joystick, string Id)[] Listed()
                => _entries.Where(e => e.Value.Joystick != 0).Select(e => (e.Value.Joystick, e.Key)).ToArray();

            public uint JoystickOn(string id) => _entries.TryGetValue(id, out var entry) ? entry.Joystick : 0;

            /// <summary>A sweep has taken up what SDL lists.</summary>
            public void TakeUp() => Open = Listed().Select(j => (j.Joystick, j.Id,
                Convert.ToUInt16(_entries[j.Id].Model.Substring(2, 4), 16), Convert.ToUInt16(_entries[j.Id].Model.Substring(9, 4), 16))).ToArray();
        }

        private readonly Sdl _sdl = new();
        private readonly InputManager.CycledControllers _cycled = new();
        private readonly Dictionary<string, DateTime?> _arrivals = new(StringComparer.OrdinalIgnoreCase);
        private int _arrivalsAsked;

        /// <summary>These controllers are plugged in, open in SDL and taken up
        /// by a sweep.</summary>
        private void PlugIn(params (string id, string model)[] pads)
        {
            foreach (var (id, model) in pads)
            {
                _sdl.PlugIn(id, model);
                _arrivals[id] = CycledAt.AddMinutes(-5);
            }
            _sdl.Update();
            _sdl.TakeUp();
            _sdl.Updates = 0;
        }

        /// <summary>One device sweep's step, that many milliseconds after the
        /// cycle.</summary>
        private bool Sweep(int ms) => InputManager.OpenCycledAgain(_cycled, _sdl.Open, _sdl.Listed(),
            id =>
            {
                _arrivalsAsked++;
                return _arrivals.TryGetValue(id, out var arrival) ? arrival : null;
            }, After(ms), _sdl.Write, _sdl.Update);

        [Fact]
        public void AControllerSdlLostOverItsCycle_IsOpenedAgainOnce()
        {
            PlugIn((PadA, DualSense));
            uint before = _sdl.JoystickOn(PadA);
            _cycled.Add(new[] { PadA }, CycledAt);
            _sdl.LoseOverACycle(PadA);
            _arrivals[PadA] = After(200);

            // No scan of SDL's own opens it.
            for (int i = 0; i < 5; i++) _sdl.Update();
            Assert.Equal(0u, _sdl.JoystickOn(PadA));
            _sdl.Updates = 0;

            // SDL gets a second from the controller's return.
            Assert.False(Sweep(1100));
            Assert.Empty(_sdl.Writes);
            Assert.True(_cycled.Any);

            Assert.True(Sweep(1200));
            Assert.NotEqual(0u, _sdl.JoystickOn(PadA));
            Assert.NotEqual(before, _sdl.JoystickOn(PadA));
            Assert.Equal(new[] { InputManager.JoystickBlacklistDevices + "," + DualSense, InputManager.JoystickBlacklistDevices }, _sdl.Writes);
            Assert.Equal(2, _sdl.Updates);

            // One look at one cycle. Nothing asks again, whatever becomes of
            // the controller.
            Assert.False(_cycled.Any);
            int asked = _arrivalsAsked;
            _sdl.LoseOverACycle(PadA);
            Assert.False(Sweep(5000));
            Assert.Equal(asked, _arrivalsAsked);
            Assert.Equal(2, _sdl.Writes.Count);
        }

        [Fact]
        public void TheLookEndsOnceTheControllerIsOpen()
        {
            PlugIn((PadA, DualSense));
            _cycled.Add(new[] { PadA }, CycledAt);
            _sdl.ReturnOverACycle(PadA);
            _arrivals[PadA] = After(200);

            Assert.False(Sweep(400));
            Assert.False(_cycled.Any);
            Assert.Equal(0, _arrivalsAsked);
            Assert.Empty(_sdl.Writes);
        }

        [Fact]
        public void TheLookEndsOnceTheControllerHasLeft()
        {
            PlugIn((PadA, DualSense));
            _cycled.Add(new[] { PadA }, CycledAt);
            _sdl.Unplug(PadA);
            _sdl.Update();
            _arrivals[PadA] = null;

            // Away for the cycle itself, at first.
            Assert.False(Sweep(100));
            Assert.True(_cycled.Any);
            Assert.False(Sweep(InputManager.CycledControllers.ReturnMs));
            Assert.False(_cycled.Any);
            Assert.Empty(_sdl.Writes);
        }

        /// <summary>A cycle that failed, or that Windows did not carry out,
        /// leaves the controller open and dated as before.</summary>
        [Fact]
        public void TheLookEndsForAControllerThatNeverLeft()
        {
            PlugIn((PadA, DualSense));
            _cycled.Add(new[] { PadA }, CycledAt);

            Assert.False(Sweep(1500));
            Assert.True(_cycled.Any);
            Assert.False(Sweep(3500));
            Assert.False(_cycled.Any);
            Assert.Empty(_sdl.Writes);
        }

        /// <summary>The clock set back, or an arrival Windows dates in the
        /// future, holds nothing on the list.</summary>
        [Fact]
        public void ANewClockTimeEndsTheLook()
        {
            PlugIn((PadA, DualSense));
            _cycled.Add(new[] { PadA }, CycledAt);
            Assert.False(Sweep(-60_000));
            Assert.False(_cycled.Any);

            _cycled.Add(new[] { PadA }, CycledAt);
            _sdl.LoseOverACycle(PadA);
            _arrivals[PadA] = After(60_000);
            Assert.True(Sweep(500));
            Assert.False(_cycled.Any);
        }

        /// <summary>While a long scan holds the poll thread, SDL still lists
        /// the joystick whose device has gone and come back. That is not the
        /// controller's return.</summary>
        [Fact]
        public void AJoystickWhoseEndSdlHasNotRead_IsNoReturn()
        {
            PlugIn((PadA, DualSense));
            _cycled.Add(new[] { PadA }, CycledAt);
            _arrivals[PadA] = After(200);

            Assert.False(Sweep(1400));
            Assert.True(_cycled.Any);
            Assert.Empty(_sdl.Writes);

            _sdl.LoseOverACycle(PadA);
            Assert.True(Sweep(3400));
            Assert.NotEqual(0u, _sdl.JoystickOn(PadA));
            Assert.False(_cycled.Any);
        }

        /// <summary>Without a cycle of PadForge's own the sweep asks nothing
        /// and writes nothing, and a cycle says nothing of any other
        /// controller.</summary>
        [Fact]
        public void AControllerThatWasNotCycled_IsNotLookedAt()
        {
            PlugIn((PadA, DualSense), (PadSwitch, Switch));
            _sdl.LoseOverACycle(PadSwitch);
            _arrivals[PadSwitch] = After(200);
            Assert.False(InputManager.OpenCycledAgain(_cycled, _sdl.Open, _sdl.Listed(),
                _ => throw new InvalidOperationException("no arrival is read"), After(5000),
                _ => throw new InvalidOperationException("no list is written"),
                () => throw new InvalidOperationException("SDL is not updated")));

            _cycled.Add(new[] { PadA }, CycledAt);
            _sdl.LoseOverACycle(PadA);
            _arrivals[PadA] = After(200);
            Assert.True(Sweep(2000));
            Assert.NotEqual(0u, _sdl.JoystickOn(PadA));
            Assert.Equal(0u, _sdl.JoystickOn(PadSwitch));
            Assert.All(_sdl.Writes, value => Assert.DoesNotContain(Switch, value));
        }

        /// <summary>Two controllers of two models, lost over two cycles of one
        /// batch: one write names both, and the list then holds what it held
        /// before. A third model keeps its joystick.</summary>
        [Fact]
        public void TwoModelsLostTogether_LeaveTheListAsItWas()
        {
            PlugIn((PadA, DualSense), (PadEdge, Edge), (PadSwitch, Switch));
            uint third = _sdl.JoystickOn(PadSwitch);
            _cycled.Add(new[] { PadA }, CycledAt);
            _cycled.Add(new[] { PadEdge }, After(500));
            _sdl.LoseOverACycle(PadA);
            _sdl.LoseOverACycle(PadEdge);
            _arrivals[PadA] = After(200);
            _arrivals[PadEdge] = After(700);

            Assert.True(Sweep(2000));
            Assert.Equal(new[] { InputManager.JoystickBlacklistDevices + "," + DualSense + "," + Edge, InputManager.JoystickBlacklistDevices }, _sdl.Writes);
            Assert.Equal(InputManager.JoystickBlacklistDevices, _sdl.IgnoreList);
            Assert.NotEqual(0u, _sdl.JoystickOn(PadA));
            Assert.NotEqual(0u, _sdl.JoystickOn(PadEdge));
            Assert.Equal(third, _sdl.JoystickOn(PadSwitch));
            Assert.False(_cycled.Any);
        }

        /// <summary>SDL's list knows models, not controllers: a second
        /// controller of the lost one's model closes and opens once, and is
        /// listed again when the step ends.</summary>
        [Fact]
        public void ASecondControllerOfTheModel_ClosesAndOpensOnce()
        {
            PlugIn((PadA, DualSense), (PadB, DualSense));
            uint other = _sdl.JoystickOn(PadB);
            _cycled.Add(new[] { PadA }, CycledAt);
            _sdl.LoseOverACycle(PadA);
            _arrivals[PadA] = After(200);

            Assert.True(Sweep(2000));
            Assert.Equal(2, _sdl.Listed().Length);
            Assert.NotEqual(other, _sdl.JoystickOn(PadB));
            Assert.Equal(InputManager.JoystickBlacklistDevices + "," + DualSense, _sdl.Writes[0]);

            // And only then: the same loss with the lost one alone is over.
            other = _sdl.JoystickOn(PadB);
            Assert.False(Sweep(4000));
            Assert.Equal(other, _sdl.JoystickOn(PadB));
        }

        /// <summary>The release names every HID node of a controller. One SDL
        /// read nothing from has nothing to lose.</summary>
        [Fact]
        public void ANodeSdlReadNothingFrom_IsNeverLost()
        {
            string second = @"HID\VID_054C&PID_0CE6&MI_03&COL02\7&1A2B&0&0001";
            PlugIn((PadA, DualSense));
            _cycled.Add(new[] { PadA, second }, CycledAt);
            _sdl.ReturnOverACycle(PadA);
            _arrivals[PadA] = _arrivals[second] = After(200);

            Assert.False(Sweep(2000));
            Assert.False(_cycled.Any);
            Assert.Empty(_sdl.Writes);
        }

        /// <summary>A list SDL refuses, and an update that throws, leave the
        /// list as it was.</summary>
        [Fact]
        public void TheListIsWrittenBackWhateverHappens()
        {
            PlugIn((PadA, DualSense));
            _sdl.LoseOverACycle(PadA);
            _arrivals[PadA] = After(200);

            _cycled.Add(new[] { PadA }, CycledAt);
            _sdl.TakesTheList = false;
            Assert.False(Sweep(2000));
            Assert.Equal(InputManager.JoystickBlacklistDevices, _sdl.IgnoreList);
            Assert.Equal(0, _sdl.Updates);

            _sdl.TakesTheList = true;
            _cycled.Add(new[] { PadA }, CycledAt);
            _sdl.DuringUpdate = () => throw new InvalidOperationException("the update fails");
            Assert.Throws<InvalidOperationException>(() => Sweep(2000));
            Assert.Equal(InputManager.JoystickBlacklistDevices, _sdl.IgnoreList);
            Assert.False(_cycled.Any);
        }

        /// <summary>The release tells the engine right before each cycle: the
        /// HID ids of the controller on that port and the cycle's time. A
        /// cycle the cooldown holds, and one that is not made, says
        /// nothing.</summary>
        [Fact]
        public void TheReleaseTellsTheEngine_RightBeforeEachCycle()
        {
            const string usb = @"USB\VID_054C&PID_0CE6\SERIAL01";
            var told = new List<string>();
            long clock = 1_000_000;
            using var release = new HiddenControllerRelease
            {
                Resolve = (id, _, _) => id.Contains("BTHENUM") ? (null, "Bluetooth") : (usb, null),
                CyclePort = port => told.Add("cycle " + port),
                Cycling = (ids, at) => told.Add($"tell {string.Join("|", ids)} {at:HH:mm:ss.fff}"),
                Now = () => clock,
                UtcNow = () => CycledAt,
                Schedule = (_, _) => { },
                Log = _ => { },
            };
            string[] hidden = { PadA, @"USB\VID_054C&PID_0CE6&MI_03\6&3C4D&0&0003", @"BTHENUM\DEV_1" };
            release.ReadBlacklist = () => (hidden, true);

            release.Release(hidden);
            Assert.True(release.Pending.Wait(TimeSpan.FromSeconds(30)));
            Assert.Equal(new[] { $"tell {PadA} 12:00:00.000", "cycle " + usb }, told);

            clock += 5_000;
            release.Release(hidden);
            Assert.True(release.Pending.Wait(TimeSpan.FromSeconds(30)));
            Assert.Equal(2, told.Count);
        }

        /// <summary>In the sweep the step stands between SDL's list and
        /// everything read from it, and the service hands the release's cycles
        /// to the engine.</summary>
        [Fact]
        public void TheSweepAsksFirst_AndTheServiceWiresTheRelease()
        {
            string sweep = Source("PadForge.App", "Common", "Input", "InputManager.Step1.UpdateDevices.cs");
            int list = sweep.IndexOf("uint[] joystickIds = SDL_GetJoysticks();", StringComparison.Ordinal);
            int step = sweep.IndexOf("if (OpenCycledAgain(joystickIds)) joystickIds = SDL_GetJoysticks();", StringComparison.Ordinal);
            int read = sweep.IndexOf("var currentInstanceIds = new HashSet<uint>(joystickIds);", StringComparison.Ordinal);
            Assert.True(list > 0 && step > list && read > step, "the step must stand between the list and its first reader");
            Assert.Contains("_controllerRelease.Cycling = (hidIds, cycledUtc) => _inputManager?.WatchCycled(hidIds, cycledUtc);",
                Source("PadForge.App", "Services", "InputService.cs"));
        }

        private static string Source(params string[] parts)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return File.ReadAllText(Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray()));
        }
    }
}
