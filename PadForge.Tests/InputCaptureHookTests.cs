using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Common.AnalogKeyboard;
using PadForge.Engine.RemotePlay.Link;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What this PC's programs and PadForge's own mappings get of the keyboard
    /// and the mouse while they work on another PC. The events go in where the
    /// hooks and Raw Input hand them over. No hook is installed, and nothing is
    /// registered with Windows.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class InputCaptureHookTests : IDisposable
    {
        private const int WmMouseMove = 0x0200, WmMouseWheel = 0x020A, WmMouseHWheel = 0x020E;
        private const uint KeyInjected = 0x10, MouseInjected = 0x01;
        private const int VkA = 0x41, VkB = 0x42, VkD = 0x44, VkZ = 0x5A, VkCtrl = 0xA2, VkAlt = 0xA4, VkAltGr = 0xA5, VkShift = 0xA0;
        private const int VkNumLock = 0x90, VkEnter = 0x0D, VkPad7 = 0x67, VkHome = 0x24, VkWindows = 0x5B, VkHangul = 0x15;
        private const ushort LeftDown = 0x0001, LeftUp = 0x0002, Wheel = 0x0400;
        private const ushort Absolute = 1, OnEveryScreen = 2;
        private static readonly IntPtr Mouse = 0x5A210, Keyboard = 0x5A220, Window = 0x5A5A;
        // Windows' mark on the mouse events it makes of a finger.
        private static readonly IntPtr Finger = new(0xFF515780L);

        private static readonly Dictionary<int, uint> s_scans = new()
        {
            [VkA] = 0x1E, [VkB] = 0x30, [VkD] = 0x20, [VkZ] = 0x2C, [VkCtrl] = 0x1D, [VkAlt] = 0x38, [VkShift] = 0x2A, [VkNumLock] = 0x45,
            [VkEnter] = 0x1C, [VkPad7] = 0x47, [VkHome] = 0x47,
            // These always have the E0 flag.
            [VkAltGr] = 0x138, [VkWindows] = 0x15B, [VkHangul] = 0x1F2,
        };

        private sealed class OtherPc : IInputCaptureSink
        {
            internal readonly List<string> Heard = new();
            internal readonly HashSet<int> Held = new();
            internal int X, Y;
            internal WatchCaptureEnd? Why;

            public bool Say(in PlayInputEvent input)
            {
                if (input.Kind is PlayInputKind.KeyDown) Held.Add(input.Identity);
                else if (input.Kind is PlayInputKind.KeyUp) Held.Remove(input.Identity);
                else if (input.Kind is PlayInputKind.ReleaseAll) Held.Clear();
                Heard.Add(input.Kind is PlayInputKind.ReleaseAll ? "all up" : $"{input.Kind} {(input.Kind is PlayInputKind.Wheel or PlayInputKind.WheelSideways ? (short)input.Code : input.Code):X}");
                return true;
            }

            public void Moved(int x, int y) => (X, Y) = (X + x, Y + y);
            public void Ended(WatchCaptureEnd why) => Why = why;

            internal string[] Take()
            {
                string[] heard = [.. Heard];
                Heard.Clear();
                return heard;
            }
        }

        private readonly bool _paused = InputHookManager.ConsumePaused;
        private readonly Func<uint> _clock = InputHookManager.NotedClock;
        private readonly Func<bool> _swapped = RawInputListener.ButtonsSwapped;
        private readonly HandheldChordEngine _chords = InputHookManager.ChordEngine;
        private readonly InputHookManager _hooks = new();
        private readonly OtherPc _other = new();
        private long _now = 100_000;
        private int _x = 500, _y = 400, _asks;

        public InputCaptureHookTests()
        {
            InputHookManager.ConsumePaused = false;                    // as while the engine evaluates
            OwnHidOutput.ResetForTests();
            // Another test may have left a button of PadForge's output held.
            for (int i = 0; i < 5; i++) RawInputListener.NoteOwnButton(i, down: false);
            MouseMotionConsume.ResetForTests();
            OwnHidOutput.Clock = MouseMotionConsume.Clock = () => _now;
            InputHookManager.NotedClock = () => (uint)_now;
            RawInputListener.ButtonsSwapped = () => false;
            MouseMotionConsume.CursorPos = (out int x, out int y) => { (x, y) = (_x, _y); return true; };
            RawInputListener.SetOwnVirtualDeviceForTests(Mouse, false);
            RawInputListener.SetOwnVirtualDeviceForTests(Keyboard, false);
            RawInputListener.SetMouseStateForTest(listening: true, registered: true);
            RawInputListener.ListenPostSeam = () => _asks++;
            RawInputListener.ScreenSizeSeam = metric => metric switch { 0 => 1920, 1 => 1080, 78 => 3840, _ => 2160 };
        }

        public void Dispose()
        {
            // No capture runs, and every key and button is up again.
            InputHookManager.OnDesktopSwitch(_ => false);
            InputHookManager.NotedClock = _clock;
            RawInputListener.ButtonsSwapped = _swapped;
            InputHookManager.ChordEngine = _chords;
            _hooks.SetSuppressedKeys(null);
            _hooks.SetSuppressedMouseButtons(null);
            Record(buttons: 0x02AA);
            foreach (var h in new[] { Mouse, RawInputListener.AggregateMouseHandle })
            {
                RawInputListener.ConsumeMouseDelta(h, out _, out _);
                RawInputListener.ConsumeMouseScroll(h);
                RawInputListener.ConsumeMouseScrollH(h);
            }
            RawInputListener.ListenPostSeam = null;
            RawInputListener.ScreenSizeSeam = null;
            RawInputListener.SetMouseStateForTest(listening: true, registered: false);
            RawInputListener.SetOwnVirtualDeviceForTests(Mouse, null);
            RawInputListener.SetOwnVirtualDeviceForTests(Keyboard, null);
            MouseMotionConsume.ResetForTests();
            OwnHidOutput.ResetForTests();
            InputHookManager.ConsumePaused = _paused;
        }

        private void Watch() => InputHookManager.Capture.Start(_other, () => true);

        /// <summary>This PC is a handheld whose buttons type these keys, button
        /// 1 the first of them. The test host sends nothing, so what the engine
        /// types again is lost.</summary>
        private static HandheldChordEngine Handheld(params int[][] buttons)
        {
            var engine = new HandheldChordEngine();
            engine.SetChords(buttons.Select((keys, i) => new HandheldChordDefinition { Name = "Button", Button = i + 1, Keys = keys }));
            return InputHookManager.ChordEngine = engine;
        }

        /// <summary>One key event at the hook. True when the hook swallows
        /// it.</summary>
        private bool Key(int vk, bool isDown, IntPtr extra = default, uint flags = 0)
            => InputHookManager.HandleKeyboardEvent(vk, s_scans[vk] & 0xFF, flags | s_scans[vk] >> 8, extra, isDown, (uint)_now);

        /// <summary>The Ctrl that Windows makes up for AltGr.</summary>
        private bool MadeUpCtrl(bool isDown)
            => InputHookManager.HandleKeyboardEvent(VkCtrl, 0x21D, 0, IntPtr.Zero, isDown, (uint)_now);

        private bool Tap(int vk, IntPtr extra = default, uint flags = 0)
        {
            bool down = Key(vk, true, extra, flags);
            Assert.Equal(down, Key(vk, false, extra, flags));
            return down;
        }

        private bool Move(int x, int y, IntPtr extra = default, uint flags = 0)
            => InputHookManager.HandleMouseMotion(WmMouseMove, _x + x, _y + y, 0, extra, flags);

        private static bool Turn(int units, bool sideways = false, IntPtr extra = default)
            => InputHookManager.HandleMouseMotion(sideways ? WmMouseHWheel : WmMouseWheel, 0, 0, (uint)units << 16, extra, 0);

        private static bool Button(int button, bool isDown, IntPtr extra = default)
            => InputHookManager.HandleMouseButton(button, isDown, extra, 0);

        /// <summary>One record of the mouse as Raw Input gives it.</summary>
        private static void Record(int x = 0, int y = 0, ushort buttons = 0, int units = 0, ushort flags = 0, IntPtr extra = default)
            => RawInputListener.ApplyMouseRecord(Mouse, flags, buttons, (ushort)units, x, y, (uint)extra);

        /// <summary>Whether a mapping of this PC's PadForge sees the key
        /// pressed.</summary>
        private static bool IsPressedForAMapping(int vk)
        {
            var keys = new bool[256];
            RawInputListener.GetKeyboardState(Keyboard, keys, keys.Length);
            InputHookManager.MergeHookedKeyState(keys, keys.Length);
            return keys[vk];
        }

        private static bool[] ButtonsForAMapping()
        {
            var buttons = new bool[5];
            RawInputListener.GetMouseButtons(Mouse, buttons);
            InputHookManager.MergeHookedMouseState(buttons, buttons.Length);
            return buttons;
        }

        /// <summary>A key that this PC maps to a controller types over there
        /// and presses nothing here. Afterwards it is mapped again, from its
        /// next press on.</summary>
        [Fact]
        public void AMappedKey_PressesNothingHereWhileItWorksThere()
        {
            _hooks.SetSuppressedKeys(new HashSet<int> { VkA });
            _hooks.SetSuppressedMouseButtons(new HashSet<int> { 3 });
            Assert.True(Key(VkA, true));
            Assert.True(IsPressedForAMapping(VkA));
            Key(VkA, false);

            Watch();
            Assert.True(Key(VkA, true) && Button(3, true));
            Assert.False(IsPressedForAMapping(VkA));
            Assert.DoesNotContain(true, ButtonsForAMapping());
            Assert.Equal(["KeyDown 41", "ButtonDown 4"], _other.Take());

            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            Assert.True(Key(VkA, true));
            Assert.False(IsPressedForAMapping(VkA));
            Assert.True(Key(VkA, false) && Button(3, false));
            Assert.False(InputHookManager.Capture.NeedsHooks);

            Assert.True(Key(VkA, true) && Button(3, true));
            Assert.True(IsPressedForAMapping(VkA));
            Assert.True(ButtonsForAMapping()[3]);
        }

        /// <summary>A mapped key that is held when the capture begins stays
        /// pressed for its mapping until it is up, and the other PC hears
        /// nothing of it.</summary>
        [Fact]
        public void AMappedKeyHeldAtTheStart_StaysPressedHereUntilItIsUp()
        {
            _hooks.SetSuppressedKeys(new HashSet<int> { VkA });
            Key(VkA, true);
            Watch();
            Assert.True(Key(VkA, true));
            Assert.True(IsPressedForAMapping(VkA));
            Assert.True(Key(VkA, false));
            Assert.False(IsPressedForAMapping(VkA));
            Assert.Empty(_other.Take());
        }

        /// <summary>A controller on this PC that is mapped to keys and a mouse
        /// goes on typing, clicking and moving here, with SendInput and with
        /// PadForge's virtual HID keyboard and mouse. The other PC gets none
        /// of it.</summary>
        [Fact]
        public void PadForgesOwnOutput_GoesOnWorkingHere()
        {
            Watch();
            var own = InputHookManager.OutputTag;
            Assert.False(Tap(VkA, own, KeyInjected));
            Assert.False(Button(0, true, own) || Button(0, false, own));
            Assert.False(Move(5, 5, own, MouseInjected) || Turn(120, extra: own));

            int scan = OwnHidOutput.ScanKey((int)s_scans[VkB], false);
            OwnHidOutput.NoteKeyDown(VkB, scan);
            Assert.False(Key(VkB, true));
            OwnHidOutput.NoteKeyUp(VkB, scan);
            Assert.False(Key(VkB, false));
            OwnHidOutput.NoteButton(0, true);
            Assert.False(Button(0, true));
            OwnHidOutput.NoteButton(0, false);
            Assert.False(Button(0, false));
            OwnHidOutput.NoteMotion(5, -5, 120, 0);
            Assert.False(Move(5, -5) || Turn(120));
            Assert.Empty(_other.Take());

            // The hand on the mouse is another matter.
            Assert.True(Move(5, -5) && Turn(120));
            Assert.Equal(["Wheel 78"], _other.Take());
        }

        /// <summary>A remote control program or an on-screen keyboard types and
        /// clicks for the user, so what it sends goes where the user's own
        /// keyboard does.</summary>
        [Fact]
        public void AnotherProgramsInput_IsTheUsers()
        {
            Assert.False(Key(VkB, true, flags: KeyInjected));
            Watch();
            Assert.False(Key(VkB, true, flags: KeyInjected) || Key(VkB, false, flags: KeyInjected));
            Assert.True(Tap(VkA, flags: KeyInjected));
            Assert.True(Move(5, 5, flags: MouseInjected));
            Assert.Equal(["KeyDown 41", "KeyUp 41"], _other.Take());

            // Some give all their keys one scan code. Ctrl+A stays Ctrl+A.
            foreach (var (vk, isDown) in ((int, bool)[])[(VkCtrl, true), (VkA, true), (VkA, false), (VkCtrl, false)])
                Assert.True(InputHookManager.HandleKeyboardEvent(vk, 0x45, KeyInjected, IntPtr.Zero, isDown));
            Assert.Equal(["KeyDown A2", "KeyDown 41", "KeyUp 41", "KeyUp A2"], _other.Take());
        }

        /// <summary>Such a program ends the capture while the user holds a real
        /// Ctrl, and its one scan code is that of the Ctrl. Both keys are still
        /// known apart, and with both up nothing needs the hooks.</summary>
        [Fact]
        public void AnotherProgramsShortcut_IsNotTakenForARealKey()
        {
            Watch();
            foreach (int vk in (int[])[VkA, VkB, VkZ, VkCtrl]) Assert.True(Key(vk, true));
            foreach (int vk in (int[])[VkA, VkB, VkZ]) Assert.True(Key(vk, false));
            int[] sent = [VkAlt, VkShift, VkZ];
            foreach (int vk in sent) Assert.True(InputHookManager.HandleKeyboardEvent(vk, s_scans[VkCtrl], KeyInjected, IntPtr.Zero, true));
            Assert.Equal(WatchCaptureEnd.Shortcut, _other.Why);

            Assert.True(Key(VkCtrl, false));
            foreach (int vk in sent) Assert.True(InputHookManager.HandleKeyboardEvent(vk, s_scans[VkCtrl], KeyInjected, IntPtr.Zero, false));
            Assert.False(InputHookManager.Capture.NeedsHooks);
        }

        /// <summary>A finger on this PC's screen works on this PC, also while
        /// the keyboard and the mouse do not. Windows sends each touch a second
        /// time as a mouse.</summary>
        [Fact]
        public void AFinger_WorksHere()
        {
            Watch();
            Assert.False(Move(9, 9, Finger) || Button(0, true, Finger) || Button(0, false, Finger));
            Record(30000, 30000, flags: Absolute, extra: Finger);
            Record(40000, 40000, flags: Absolute, extra: Finger);
            Assert.Empty(_other.Take());
            Assert.Equal((0, 0), (_other.X, _other.Y));
        }

        /// <summary>A button of a handheld that types keys goes on being that
        /// button. Ctrl+Alt+Shift+Z is asked about before it, so no button can
        /// take the way back away.</summary>
        [Fact]
        public void AHandheldsButton_WorksHere_AndCannotTakeTheShortcut()
        {
            var engine = Handheld([VkB], [VkZ]);
            Watch();
            Assert.True(Key(VkB, true));
            Assert.True(engine.IsButtonDown(1));
            Assert.True(Key(VkB, false));
            Assert.Empty(_other.Take());

            Assert.True(Key(VkCtrl, true) && Key(VkAlt, true) && Key(VkShift, true));
            Assert.True(InputHookManager.Capture.Runs);
            Assert.True(Key(VkZ, true));
            Assert.Equal(WatchCaptureEnd.Shortcut, _other.Why);
            foreach (int vk in new[] { VkCtrl, VkAlt, VkShift, VkZ }) Assert.True(Key(vk, false));
            Assert.False(InputHookManager.Capture.NeedsHooks);
        }

        /// <summary>Such a button types the Windows key with a letter, or Alt
        /// with one. The letter is the button's, and the other PC hears the
        /// Windows key or the Alt alone, which would open a menu there. A Ctrl
        /// between its down and its up keeps the menu shut, and none is needed
        /// when one is held.</summary>
        [Theory]
        [InlineData(VkWindows)]
        [InlineData(VkAlt)]
        public void AHandheldsButton_OpensNoMenuThere(int vk)
        {
            var engine = Handheld([vk, VkD]);
            Watch();
            Assert.True(Key(vk, true) && Key(VkD, true));
            Assert.True(engine.IsButtonDown(1));
            Assert.True(Key(VkD, false) && Key(vk, false));
            Assert.Equal([$"KeyDown {vk:X}", "KeyDown 11", "KeyUp 11", $"KeyUp {vk:X}"], _other.Take());

            foreach (int key in (int[])[VkCtrl, vk, VkD]) Assert.True(Key(key, true));
            foreach (int key in (int[])[VkD, vk, VkCtrl]) Assert.True(Key(key, false));
            Assert.Equal(["KeyDown A2", $"KeyDown {vk:X}", $"KeyUp {vk:X}", "KeyUp A2"], _other.Take());
        }

        /// <summary>The menu that has to stay shut is on the PC that has the
        /// Windows key. Held since before the capture it is this one, and the
        /// other PC hears nothing. A key that the capture took is on neither
        /// once the capture is over.</summary>
        [Fact]
        public void TheMenuStaysShutOnThePcThatHasTheKey()
        {
            Key(VkWindows, true);
            Watch();
            Assert.False(InputHookManager.Capture.Mask());
            Key(VkWindows, false);
            Assert.Empty(_other.Take());

            Key(VkWindows, true);
            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            Assert.True(InputHookManager.Capture.Mask());
            Assert.Equal(["KeyDown 5B", "all up"], _other.Take());
        }

        /// <summary>Such a button types B and Z, and B is held while
        /// Ctrl+Alt+Shift+Z ends the capture. The Z repeats, and the button takes
        /// it with its up. No hook stays in for that Z, and the next one works
        /// here.</summary>
        [Fact]
        public void AHandheldsButton_KeepsNoHookIn()
        {
            var engine = Handheld([VkB, VkZ]);
            Watch();
            int[] keys = [VkCtrl, VkAlt, VkB, VkShift, VkZ];
            foreach (int vk in keys) Assert.True(Key(vk, true));
            Assert.Equal(WatchCaptureEnd.Shortcut, _other.Why);
            for (int i = 0; i < 16; i++)
            {
                _now += 33;
                Assert.True(Key(VkZ, true));
            }
            Assert.True(engine.IsButtonDown(1));
            foreach (int vk in keys) Key(vk, false);
            Assert.False(InputHookManager.Capture.NeedsHooks);
            _now += 1_000;
            Assert.False(Tap(VkZ));
        }

        /// <summary>Such a button types Alt and Enter, and both Enter keys are
        /// held one over the other. The button takes the up of the one that works
        /// on the other PC. It comes up there.</summary>
        [Fact]
        public void AHandheldsButton_LeavesNoKeyDownThere()
        {
            Handheld([VkAlt, VkEnter]);
            Key(VkEnter, true, flags: 1);
            Key(VkAlt, true);
            Watch();
            Assert.True(Key(VkEnter, true));
            Key(VkEnter, false, flags: 1);
            Assert.True(Key(VkEnter, true) && Key(VkEnter, false));
            Assert.Equal(["KeyDown D", "KeyUp D"], _other.Take());
        }

        /// <summary>The same keys without a capture, and the Enter of the number
        /// pad is mapped. Windows has the press of the other one, so it gets the
        /// up too.</summary>
        [Fact]
        public void AHandheldsButton_LeavesNoKeyDownHere()
        {
            Handheld([VkAlt, VkEnter]);
            _hooks.SetSuppressedKeys(new HashSet<int> { RawInputListener.NumpadEnterKey });
            Assert.True(Key(VkEnter, true, flags: 1));
            Key(VkAlt, true);
            Assert.False(Key(VkEnter, true));
            Assert.True(Key(VkEnter, false, flags: 1));
            Assert.True(Key(VkEnter, true));
            Assert.False(Key(VkEnter, false));
        }

        /// <summary>The other way round: the Enter that the button takes the up of
        /// is mapped. It comes up for its mapping.</summary>
        [Fact]
        public void AHandheldsButton_LeavesNoMappedKeyDown()
        {
            Handheld([VkAlt, VkEnter]);
            _hooks.SetSuppressedKeys(new HashSet<int> { VkEnter });
            Assert.False(Key(VkEnter, true, flags: 1));
            Key(VkAlt, true);
            Assert.True(Key(VkEnter, true));
            Assert.True(IsPressedForAMapping(VkEnter));
            Assert.False(Key(VkEnter, false, flags: 1));
            Assert.True(Key(VkEnter, true) && Key(VkEnter, false));
            Assert.False(IsPressedForAMapping(VkEnter));
        }

        /// <summary>Such a button types one key and is held while the hooks go
        /// in. Windows has that press, so it gets the up too, however long the
        /// key repeats. The next press is the button's.</summary>
        [Fact]
        public void AHandheldsButtonHeldBeforeTheHooks_LeavesNoKeyDownHere()
        {
            Handheld([VkA]);
            InputHookManager.NoteHeldKeys(vk => vk == VkA);
            for (int i = 0; i < 100; i++)
            {
                _now += 40;
                Assert.True(Key(VkA, true));
            }
            Assert.False(Key(VkA, false));
            Assert.True(Tap(VkA));
        }

        /// <summary>Such buttons type keys that are in the user's words and in
        /// Ctrl+Alt+Shift+Z as well. Keys go down, repeat and come up in no order
        /// at all, and captures begin and end. Whenever all keys are up, nothing
        /// is down on either PC and no hook stays in.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void WhateverTheUserDoesOnAHandheld_NothingStaysDown(int seed)
        {
            Handheld([VkB, VkZ], [VkWindows, VkD], [VkAlt, VkA]);
            var random = new Random(seed);
            int[] keys = [VkCtrl, VkAlt, VkShift, VkZ, VkB, VkWindows, VkD, VkA];
            var held = new List<int>();
            var here = new HashSet<int>();
            int rests = 0;
            for (int step = 0; step < 20_000; step++)
            {
                _now += 10;
                int vk = keys[random.Next(keys.Length)];
                switch (random.Next(9))
                {
                    case 0:
                        if (InputHookManager.Capture.Runs) InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked); else Watch();
                        break;
                    case < 4:
                        if (held.Contains(vk)) break;
                        held.Add(vk);
                        Press(vk);
                        break;
                    case < 8:
                        if (held.Remove(vk) && !Key(vk, false)) here.Remove(vk);
                        break;
                    case 8 when held.Count > 0:
                        Press(held[^1]);
                        break;
                }
                if (held.Count > 0) continue;
                rests++;
                Assert.Empty(here);
                Assert.Empty(_other.Held);
                Assert.Equal(InputHookManager.Capture.Runs, InputHookManager.Capture.NeedsHooks);
            }
            Assert.InRange(rests, 100, 20_000);

            void Press(int vk)
            {
                if (!Key(vk, true)) here.Add(vk);
            }
        }

        /// <summary>The mouse moves, turns and presses nothing for this PC's
        /// mappings, though Raw Input goes on hearing it. A button that was held
        /// before comes up. The other PC gets the mouse's own counts.</summary>
        [Fact]
        public void TheMouse_FeedsNoMappingHere()
        {
            Record(buttons: LeftDown);
            RawInputListener.ConsumeMouseDelta(Mouse, out _, out _);
            Watch();
            var before = RawInputListener.MouseTotals();
            Assert.True(ButtonsForAMapping()[0]);
            Record(7, -4);
            Record(1, 1, LeftUp);
            Assert.False(ButtonsForAMapping()[0]);
            Record(buttons: LeftDown);
            Record(buttons: Wheel, units: 120);
            Assert.False(ButtonsForAMapping()[0]);
            Assert.Equal(before, RawInputListener.MouseTotals());
            Assert.Equal((8, -3), (_other.X, _other.Y));
            Assert.Equal(0, RawInputListener.ConsumeMouseScroll(Mouse));
            Assert.True(Move(7, -4));

            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            Record(5, 5);
            Assert.Equal((before.x + 5, before.y + 5), (RawInputListener.MouseTotals().x, RawInputListener.MouseTotals().y));
            Assert.Equal((8, -3), (_other.X, _other.Y));
            Assert.False(Move(5, 5));
        }

        /// <summary>A remote control program, a tablet and a virtual PC's mouse
        /// say where the pointer is and not how far it went. The other PC's
        /// pointer goes the same way in pixels, and the first place alone moves
        /// nothing, in each capture anew.</summary>
        [Fact]
        public void AMouseThatReportsPlaces_MovesByTheWayBetweenThem()
        {
            Watch();
            Record(32768, 32768, flags: Absolute);
            Assert.Equal((0, 0), (_other.X, _other.Y));
            Record(32768 + 3413, 32768 - 6068, flags: Absolute);
            Assert.Equal((100, -100), (_other.X, _other.Y));

            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            var second = new OtherPc();
            InputHookManager.Capture.Start(second, () => true);
            Record(0, 0, flags: Absolute | OnEveryScreen);
            Record(65535, 65535, flags: Absolute | OnEveryScreen);
            Assert.Equal((3840, 2160), (second.X, second.Y));
        }

        /// <summary>A Korean keyboard's Hangul key never says that it comes up,
        /// so Windows calls it held when the hooks go in. It switches the other
        /// PC's language all the same, and no hook stays in for it.</summary>
        [Fact]
        public void AKeyWithoutAnUp_KeepsNoHookIn()
        {
            InputHookManager.NoteHeldKeys(vk => vk == VkHangul);
            Watch();
            Assert.True(Key(VkHangul, true));
            _now += 5_000;
            Assert.True(Key(VkHangul, true));
            Assert.Equal(["KeyDown 15", "KeyUp 15", "KeyDown 15", "KeyUp 15"], _other.Take());
            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            Assert.False(InputHookManager.Capture.NeedsHooks);
            Assert.False(Key(VkHangul, true));
        }

        /// <summary>Num Lock works on both PCs. A mapping of it on this one
        /// does not fire, and one that was pressed comes up.</summary>
        [Fact]
        public void NumLock_FeedsNoMappingHere()
        {
            Watch();
            Assert.False(Key(VkNumLock, true, flags: 1));
            RawInputListener.ApplyKeyboardRecord(Keyboard, 0x45, 0, VkNumLock);
            Assert.False(IsPressedForAMapping(VkNumLock));
            Assert.False(Key(VkNumLock, false, flags: 1));
            Assert.Equal(["KeyDown 90", "KeyUp 90"], _other.Take());

            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            RawInputListener.ApplyKeyboardRecord(Keyboard, 0x45, 0, VkNumLock);
            Assert.True(IsPressedForAMapping(VkNumLock));
            InputHookManager.Capture.Start(new OtherPc(), () => true);
            RawInputListener.ApplyKeyboardRecord(Keyboard, 0x45, 1, VkNumLock);
            Assert.False(IsPressedForAMapping(VkNumLock));
        }

        /// <summary>The mice are listened to as soon as a capture begins, also
        /// when nothing on this PC reads one, and the engine cannot turn them
        /// off meanwhile. Otherwise the other PC's pointer would stand
        /// still.</summary>
        [Fact]
        public void TheMice_AreHeardWhileACaptureRuns()
        {
            var flags = new List<uint>();
            RawInputListener.RegisterSeam = (_, _, f, _) => { flags.Add(f); return 0; };
            RawInputListener.ButtonHeldSeam = _ => false;
            RawInputListener.PresentMiceSeam = () => [];
            try
            {
                RawInputListener.SetMouseStateForTest(listening: false, registered: false);
                Watch();
                Assert.Equal(1, _asks);
                RawInputListener.ApplyMouseListening(Window);
                Assert.True(RawInputListener.MouseRegisteredForTest);

                RawInputListener.SetMouseListening(true);
                RawInputListener.SetMouseListening(false);
                RawInputListener.ApplyMouseListening(Window);
                Assert.True(RawInputListener.MouseRegisteredForTest);
                Assert.Single(flags);

                InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
                RawInputListener.ApplyMouseListening(Window);
                Assert.False(RawInputListener.MouseRegisteredForTest);
                Assert.Equal(2, flags.Count);
            }
            finally
            {
                RawInputListener.RegisterSeam = null;
                RawInputListener.ButtonHeldSeam = null;
                RawInputListener.PresentMiceSeam = null;
            }
        }

        /// <summary>Ctrl+Alt+Del, the lock screen or a security prompt comes up
        /// in the middle. The capture is over, and no key hangs: neither one the
        /// other PC had, nor one that was pressed for a mapping here and came up
        /// where the hooks see nothing. What the user holds afterwards comes up
        /// here.</summary>
        [Fact]
        public void AnotherDesktop_LeavesNoKeyHanging()
        {
            _hooks.SetSuppressedKeys(new HashSet<int> { VkA });
            _hooks.SetSuppressedMouseButtons(new HashSet<int> { 3 });
            Key(VkA, true);
            Button(3, true);
            Watch();
            Key(VkCtrl, true);
            Key(VkAlt, true);
            InputHookManager.OnDesktopSwitch(vk => vk == VkB);
            Assert.Equal(WatchCaptureEnd.OtherDesktop, _other.Why);
            Assert.Equal(["KeyDown A2", "KeyDown A4", "all up"], _other.Take());
            Assert.False(InputHookManager.Capture.NeedsHooks);
            Assert.False(IsPressedForAMapping(VkA));
            Assert.DoesNotContain(true, ButtonsForAMapping());
            Assert.False(Tap(VkCtrl) || Tap(VkAlt));

            Watch();
            Assert.False(Key(VkB, true) || Key(VkB, false));
            Assert.True(Tap(VkB));
        }

        /// <summary>Win+L locks a handheld, one of whose buttons types Win+D.
        /// The Windows key comes up where the hooks see nothing. Afterwards a D
        /// is a letter and not that button, and a button that was down when the
        /// PC was locked is up.</summary>
        [Fact]
        public void AnotherDesktop_LeavesNoHandheldsButtonDown()
        {
            var engine = Handheld([VkWindows, VkD]);
            Assert.False(Key(VkWindows, true));
            InputHookManager.OnDesktopSwitch(_ => false);
            Assert.False(Tap(VkD));

            Assert.False(Key(VkWindows, true));
            Assert.True(Key(VkD, true) && engine.IsButtonDown(1));
            InputHookManager.OnDesktopSwitch(_ => false);
            Assert.False(engine.IsButtonDown(1));
        }

        /// <summary>The hooks go in while the user holds Shift, for example to
        /// click with it. Shift went down on this PC, so it comes up here. It
        /// counts for the shortcut.</summary>
        [Fact]
        public void AKeyHeldBeforeTheHooks_ComesUpHere()
        {
            InputHookManager.NoteHeldKeys(vk => vk is VkShift or 0x10);
            Watch();
            Assert.False(Key(VkShift, true));
            Assert.True(Key(VkCtrl, true) && Key(VkAlt, true) && Key(VkZ, true));
            Assert.Equal(WatchCaptureEnd.Shortcut, _other.Why);
            Assert.False(Key(VkShift, false));
            Assert.Equal(["KeyDown A2", "KeyDown A4", "all up"], _other.Take());
        }

        /// <summary>A controller on this PC holds a mapped key through
        /// PadForge's output while a security prompt comes and goes, and lets it
        /// go. The user did not hold it, so the user's next press of it is a new
        /// one. The mapping gets it and no program does, or the other PC
        /// does.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AKeyThatOnlyPadForgesOutputHeld_IsNewWhenTheUserPressesIt(bool isHid)
        {
            _hooks.SetSuppressedKeys(new HashSet<int> { VkA });
            foreach (bool watches in (bool[])[false, true])
            {
                Assert.False(Own(true));
                InputHookManager.OnDesktopSwitch(vk => vk == VkA);
                Assert.False(Own(false));
                if (watches) Watch();
                Assert.True(Tap(VkA));
            }
            Assert.Equal(["KeyDown 41", "KeyUp 41"], _other.Take());

            bool Own(bool isDown)
            {
                if (!isHid) return Key(VkA, isDown, InputHookManager.OutputTag, KeyInjected);
                int scan = OwnHidOutput.ScanKey((int)s_scans[VkA], false);
                if (isDown) OwnHidOutput.NoteKeyDown(VkA, scan); else OwnHidOutput.NoteKeyUp(VkA, scan);
                return Key(VkA, isDown);
            }
        }

        /// <summary>Windows has one name for the two Enter keys, so it seems
        /// that both are held when one is. The other one's next press is a new
        /// one all the same.</summary>
        [Theory]
        [InlineData(0u, 1u)]
        [InlineData(1u, 0u)]
        public void OneEnterKeyHeldBeforeTheHooks_SaysNothingOfTheOther(uint held, uint other)
        {
            _hooks.SetSuppressedKeys(new HashSet<int> { VkEnter, RawInputListener.NumpadEnterKey });
            foreach (bool watches in (bool[])[false, true])
            {
                InputHookManager.NoteHeldKeys(vk => vk == VkEnter);
                if (watches) Watch();
                Assert.False(Key(VkEnter, true, flags: held) || Key(VkEnter, false, flags: held));
                Assert.True(Tap(VkEnter, flags: other));
            }
            Assert.Equal(["KeyDown D", "KeyUp D"], _other.Take());
        }

        /// <summary>The number pad's 7 went down as a 7 and came up as Home,
        /// because Shift or Num Lock was pressed meanwhile, and Windows calls the
        /// 7 held from then on. Its next press is a new one. An up as 7 that
        /// belongs to a Home which the other PC has says nothing about
        /// that.</summary>
        [Fact]
        public void AKeyThatWindowsCallsHeldForGood_IsNewWhenItIsPressed()
        {
            _hooks.SetSuppressedKeys(new HashSet<int> { VkPad7 });
            InputHookManager.NoteHeldKeys(vk => vk == VkPad7);
            _now += 5_000;
            Assert.True(Tap(VkPad7));

            InputHookManager.NoteHeldKeys(vk => vk == VkPad7);
            Watch();
            Assert.True(Key(VkHome, true) && Key(VkPad7, false));
            _now += 5_000;
            Assert.True(Tap(VkPad7));
            Assert.Equal(["KeyDown 24", "KeyUp 24", "KeyDown 67", "KeyUp 67"], _other.Take());
        }

        /// <summary>A mapped key that the user does hold when the hooks go in
        /// comes up on this PC, however long that takes and whether it repeats
        /// or not. A Ctrl does so also when AltGr was pressed meanwhile, whose
        /// made-up Ctrl is no press of it.</summary>
        [Fact]
        public void AMappedKeyHeldBeforeTheHooks_ComesUpHereHoweverLate()
        {
            _hooks.SetSuppressedKeys(new HashSet<int> { VkA, VkB, VkCtrl });
            InputHookManager.NoteHeldKeys(vk => vk is VkA or VkB or VkCtrl);
            for (int i = 0; i < 20; i++)
            {
                _now += 500;
                Assert.False(Key(VkA, true));
            }
            Assert.False(Key(VkA, false) || Key(VkB, false) || Key(VkCtrl, false));
            Assert.True(Tap(VkA) && Tap(VkB) && Tap(VkCtrl));

            InputHookManager.NoteHeldKeys(vk => vk == VkCtrl);
            _now += 60_000;
            Assert.False(MadeUpCtrl(true) || Key(VkAltGr, true) || MadeUpCtrl(false) || Key(VkAltGr, false));
        }

        /// <summary>A click brings a game to the front, and with it a profile
        /// that maps this button, so the hooks go in while it is held. It went
        /// down in Windows and comes up there. The next click is the mapping's.
        /// Windows says what is held by the buttons as the mouse has them, also
        /// when the user swapped the left and the right one.</summary>
        [Fact]
        public void AButtonHeldBeforeTheHooks_ComesUpHere()
        {
            _hooks.SetSuppressedMouseButtons(new HashSet<int> { 0, 1, 2, 3, 4 });
            foreach (var (button, held) in ((int, int)[])[(0, 0x01), (1, 0x04), (2, 0x02), (3, 0x05), (4, 0x06)])
            {
                InputHookManager.NoteHeldKeys(vk => vk == held);
                Assert.False(Button(button, false));
                Assert.True(Button(button, true) && Button(button, false));
            }

            RawInputListener.ButtonsSwapped = () => true;
            InputHookManager.NoteHeldKeys(vk => vk == 0x02);
            Assert.True(Button(2, true) && Button(2, false));
            Assert.False(Button(0, false));
        }

        /// <summary>The user swapped the left and the right button. Windows then
        /// calls the mouse's left one the right one when it asks the hook, and
        /// Raw Input, which a mapping reads, does not. The mapped one is
        /// consumed, and the other one still clicks. The virtual mouse's left
        /// click is known as PadForge's. A finger's click stays the left one,
        /// and so does the button another PC gets.</summary>
        [Fact]
        public void WithTheButtonsSwapped_TheMappedOneIsTheOnePressed()
        {
            RawInputListener.ButtonsSwapped = () => true;
            _hooks.SetSuppressedMouseButtons(new HashSet<int> { 0 });
            Assert.True(Button(2, true));
            Assert.Equal([true, false, false, false, false], ButtonsForAMapping()[..5]);
            Assert.True(Button(2, false));
            Assert.DoesNotContain(true, ButtonsForAMapping());
            Assert.False(Button(0, true) || Button(0, false));
            Assert.False(Button(1, true) || Button(1, false));

            OwnHidOutput.NoteButton(0, down: true);
            Assert.False(Button(2, true));
            OwnHidOutput.NoteButton(0, down: false);
            Assert.False(Button(2, false));
            Assert.True(Button(2, true) && Button(2, false));

            Assert.True(Button(0, true, Finger) && Button(0, false, Finger));

            Watch();
            Assert.True(Button(0, true) && Button(0, false));
            Assert.Equal(["ButtonDown 1", "ButtonUp 1"], _other.Take());
        }

        /// <summary>The same for a button that no mapping took when it went
        /// down, and that is held through a security prompt.</summary>
        [Fact]
        public void AButtonHeldThroughAnotherDesktop_ComesUpHere()
        {
            Assert.False(Button(2, true));
            InputHookManager.OnDesktopSwitch(_ => false);
            InputHookManager.OnDesktopSwitch(vk => vk == 0x02);
            _hooks.SetSuppressedMouseButtons(new HashSet<int> { 2 });
            Assert.False(Button(2, false));
            Assert.True(Button(2, true));
        }

        /// <summary>A button that PadForge's own output holds is none of the
        /// user's, so the user's next click with it is a new one.</summary>
        [Fact]
        public void AButtonThatOnlyPadForgesOutputHolds_IsNewWhenTheUserPressesIt()
        {
            _hooks.SetSuppressedMouseButtons(new HashSet<int> { 0 });
            RawInputListener.NoteOwnButton(0, true);
            InputHookManager.NoteHeldKeys(vk => vk == 0x01);
            RawInputListener.NoteOwnButton(0, false);
            Assert.True(Button(0, true));
        }

        /// <summary>Windows took a hook away, and a key or a click reached
        /// PadForge's window that the hook has not seen. The user has everything
        /// back at once. An event that the hook saw, or one without a capture,
        /// says nothing.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnEventThatWentPastTheHook_EndsTheCapture(bool keyboard)
        {
            uint before = (uint)Environment.TickCount, later = before + (1 << 30);
            InputHookManager.Reached(keyboard, later);
            Watch();
            Key(VkA, true);
            InputHookManager.Reached(keyboard, before + InputHookManager.LostMs);
            InputHookManager.Reached(keyboard, before - 1_000);
            Assert.True(InputHookManager.Capture.Runs);

            InputHookManager.Reached(keyboard, later);
            Assert.False(InputHookManager.Capture.Runs);
            Assert.Equal(WatchCaptureEnd.HookGone, _other.Why);
            // No hook will see the key come up.
            Assert.False(InputHookManager.Capture.NeedsHooks);
        }

        /// <summary>PadForge takes its hooks out, because the engine stops. The
        /// keyboard and the mouse work here again.</summary>
        [Fact]
        public void HooksThatAreTakenOut_EndTheCapture()
        {
            Assert.True(InputHookManager.DesktopInputOffLimits);
            _hooks.Start();
            Assert.False(_hooks.IsWhole);
            Watch();
            Key(VkA, true);
            _hooks.Stop();
            Assert.Equal(WatchCaptureEnd.HookGone, _other.Why);
            Assert.False(InputHookManager.Capture.NeedsHooks);
            Assert.False(Tap(VkA));
        }

        /// <summary>A keyboard with analog keys is read past the hooks. Its keys
        /// are not pressed here while they type over there.</summary>
        [Fact]
        public void AnAnalogKeyboard_FeedsNoMappingHere()
        {
            using var keyboard = new AnalogKeyboardDevice(new AnalogKeyboardCandidate { Info = new AnalogKeyboardDeviceInfo { Path = "keyboard" }, Name = "Keyboard", IdentityKey = "keyboard" });
            keyboard.AttachForTest();
            keyboard.InjectForTest(4, 0.7f);
            Assert.Equal(1, keyboard.GetCurrentState().AnalogKeys.Count);
            Watch();
            Assert.Equal(0, keyboard.GetCurrentState().AnalogKeys.Count);
            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            Assert.Equal(1, keyboard.GetCurrentState().AnalogKeys.Count);
        }

        /// <summary>A touchpad that moves Windows' pointer moves the other PC's,
        /// and its fingers are up for this PC's mappings. One that PadForge
        /// reads alone is a control of this PC's and goes on.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ATouchpad_FeedsNoMappingHere_UnlessItIsPadForgesAlone(bool alone)
        {
            using var reader = new PrecisionTouchpadReader();
            var pad = new PrecisionTouchpadReader.PtpDeviceState { DevicePath = "pad", FeedsPointer = alone, LastReportTicks = DateTime.UtcNow.AddYears(1).Ticks };
            pad.Down[0] = true;
            Assert.True(reader.AdmitDevice(Mouse, pad));
            Assert.Equal((true, 1f), Finger0());
            Watch();
            Assert.Equal((alone, alone ? 1f : 0f), Finger0());
            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            Assert.Equal((true, 1f), Finger0());

            (bool, float) Finger0()
            {
                var state = new CustomInputState();
                reader.ReadInto(Mouse, state);
                return (state.Touchpads[0].FingerDown[0], state.Touchpads[0].FingerPressure[0]);
            }
        }
    }
}
