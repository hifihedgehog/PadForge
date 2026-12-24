using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine;
using PadForge.Engine.Common;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Windows passes PadForge's keyboard hook over while one of PadForge's own
    /// windows is in front and PadForge reads the keyboards through Raw Input,
    /// measured on Windows 11. What the hook knows of held keys comes from Raw
    /// Input's records then, or the hook has the keyboards alone. In these tests a
    /// key over another program is an event of the hook, with its record when the
    /// hook lets it through and the keyboards are read. In PadForge's own window it
    /// is the record alone.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class KeysInTheOwnWindowTests : IDisposable
    {
        private const int K = 0x4B, J = 0x4A, Enter = 0x0D, LeftCtrl = 0xA2, LeftAlt = 0xA4, RightShift = 0xA1, NumLock = 0x90;
        private const ushort Keyboards = 0x06;
        private const uint Remove = 0x00000001, InputSink = 0x00000100;
        private static readonly IntPtr Keyboard = new(0x7A32), Window = new(0x5A5B);

        // The key's name and code for the hook, then for Raw Input.
        private static readonly Dictionary<int, (int Vk, uint Scan, uint Flags, ushort RawVk, ushort Make, ushort RawFlags)> s_keys = new()
        {
            [K] = (K, 0x25, 0, K, 0x25, 0),
            [J] = (J, 0x24, 0, J, 0x24, 0),
            [Enter] = (Enter, 0x1C, 0, Enter, 0x1C, 0),
            [RawInputListener.NumpadEnterKey] = (Enter, 0x1C, 1, Enter, 0x1C, 2),
            [LeftCtrl] = (LeftCtrl, 0x1D, 0, 0x11, 0x1D, 0),
            [LeftAlt] = (LeftAlt, 0x38, 0, 0x12, 0x38, 0),
            [RightShift] = (RightShift, 0x36, 1, 0x10, 0x36, 0),
            [NumLock] = (NumLock, 0x45, 1, NumLock, 0x45, 0),
        };

        private sealed class OtherPc : IInputCaptureSink
        {
            internal readonly List<string> Heard = new();
            public bool Say(in PadForge.Engine.RemotePlay.Link.PlayInputEvent input) { Heard.Add($"{input.Kind} {input.Code:X}"); return true; }
            public void Moved(int x, int y) { }
            public void Ended(WatchCaptureEnd why) { }
        }

        private readonly bool _paused = InputHookManager.ConsumePaused;
        private readonly Func<bool> _inFront = InputHookManager.OwnWindowInFront;
        private readonly Func<uint> _clock = InputHookManager.NotedClock;
        private readonly HandheldChordEngine _chords = InputHookManager.ChordEngine;
        private readonly InputHookManager _hooks = new();
        private readonly OtherPc _other = new();
        private readonly List<(ushort Usage, uint Flags, IntPtr Window)> _changes = new();
        private bool _isInFront;
        private int _asks;

        public KeysInTheOwnWindowTests()
        {
            InputHookManager.ConsumePaused = false;                    // as while the engine evaluates
            InputHookManager.OwnWindowInFront = () => _isInFront;
            InputHookManager.NotedClock = () => 100_000;
            OwnHidOutput.ResetForTests();
            RawInputListener.SetOwnVirtualDeviceForTests(Keyboard, false);
            RawInputListener.SetMouseStateForTest(listening: true, registered: true);
            RawInputListener.KeyboardRegisteredForTest = true;
            RawInputListener.ListenPostSeam = () => _asks++;
            RawInputListener.RegisterSeam = (_, usage, flags, window) => { _changes.Add((usage, flags, window)); return 0; };
        }

        public void Dispose()
        {
            InputHookManager.OnDesktopSwitch(_ => false);
            RawInputListener.OnDesktopSwitch(_ => false);
            InputHookManager.ChordEngine = _chords;
            _hooks.SetSuppressedKeys(null);
            RawInputListener.RegisterSeam = null;
            RawInputListener.ListenPostSeam = null;
            RawInputListener.KeyboardRegisteredForTest = false;
            RawInputListener.SetMouseStateForTest(listening: true, registered: false);
            RawInputListener.SetOwnVirtualDeviceForTests(Keyboard, null);
            InputHookManager.NotedClock = _clock;
            InputHookManager.OwnWindowInFront = _inFront;
            InputHookManager.ConsumePaused = _paused;
        }

        /// <summary>One key event over another program. True when Windows gets
        /// it, and Raw Input too then.</summary>
        private static bool OverThere(int key, bool isDown)
        {
            var (vk, scan, flags, _, _, _) = s_keys[key];
            if (InputHookManager.HandleKeyboardEvent(vk, scan, flags, IntPtr.Zero, isDown, 100_100)) return false;
            if (RawInputListener.KeyboardRegisteredForTest) Record(key, isDown);
            return true;
        }

        private static void Record(int key, bool isDown)
        {
            var (_, _, _, vk, make, flags) = s_keys[key];
            RawInputListener.ApplyKeyboardRecord(Keyboard, make, (ushort)(flags | (isDown ? 0 : 1)), vk);
        }

        /// <summary>One key event in PadForge's own window. Windows always gets
        /// it.</summary>
        private static void Here(int key, bool isDown) => Record(key, isDown);

        private static bool IsPressed(int key)
        {
            var keys = new bool[256];
            RawInputListener.GetKeyboardState(Keyboard, keys, keys.Length);
            InputHookManager.MergeHookedKeyState(keys, keys.Length);
            return keys[key];
        }

        private void PutInFront(bool own) => _isInFront = own;

        /// <summary>The pump takes what was asked of it.</summary>
        private void Pump()
        {
            if (_asks == 0) return;
            _asks = 0;
            RawInputListener.ApplyKeyboardListening(Window);
        }

        private static HandheldChordEngine Handheld(params int[] keys)
        {
            var engine = new HandheldChordEngine();
            engine.SetChords([new HandheldChordDefinition { Name = "Button", Button = 3, Keys = keys }]);
            return InputHookManager.ChordEngine = engine;
        }

        /// <summary>A key that is mapped and consumed presses its mapping in
        /// PadForge's own window too. Once the hook had held back a key, it did
        /// nothing there.</summary>
        [Fact]
        public void AConsumedKey_WorksInPadForgesOwnWindow()
        {
            _hooks.SetSuppressedKeys([K, J]);
            Assert.False(OverThere(K, true));
            Assert.True(IsPressed(K));
            Assert.False(OverThere(K, false));

            PutInFront(own: true);
            Here(K, true);
            Assert.True(IsPressed(K));
            Here(K, false);
            Assert.False(IsPressed(K));
        }

        /// <summary>A key that goes down over another program comes up in
        /// PadForge's own window, and is up. Then it is mapped as
        /// before.</summary>
        [Fact]
        public void AKeyHeldOnTheWayIn_ComesUp()
        {
            _hooks.SetSuppressedKeys([K]);
            Assert.False(OverThere(K, true));
            PutInFront(own: true);
            Assert.True(IsPressed(K));
            Here(K, true);                                             // it repeats
            Assert.True(IsPressed(K));
            Here(K, false);
            Assert.False(IsPressed(K));

            PutInFront(own: false);
            Assert.False(OverThere(K, true));
            Assert.True(IsPressed(K));
            Assert.False(OverThere(K, false));
            Assert.False(IsPressed(K));
        }

        /// <summary>A key that goes down in PadForge's own window has gone to
        /// Windows, so its up does too. Otherwise Windows would hold
        /// it.</summary>
        [Fact]
        public void AKeyHeldOnTheWayOut_ComesUpInWindowsToo()
        {
            _hooks.SetSuppressedKeys([K]);
            Assert.False(OverThere(K, true) || OverThere(K, false));
            PutInFront(own: true);
            Here(K, true);
            PutInFront(own: false);
            Assert.True(OverThere(K, true));                           // it repeats
            Assert.True(IsPressed(K));
            Assert.True(OverThere(K, false));
            Assert.False(IsPressed(K));
            Assert.False(OverThere(K, true) || OverThere(K, false));
        }

        /// <summary>Windows says for both Enter keys whether one is held. The
        /// one that comes up in PadForge's own window was it.</summary>
        [Fact]
        public void OfTheTwoEnterKeys_TheOneThatComesUpWasHeld()
        {
            InputHookManager.NoteHeldKeys(vk => vk == Enter);
            _hooks.SetSuppressedKeys([Enter]);
            PutInFront(own: true);
            Here(RawInputListener.NumpadEnterKey, false);
            PutInFront(own: false);
            Assert.False(OverThere(Enter, true));
            Assert.True(IsPressed(Enter));
            Assert.False(OverThere(Enter, false));
        }

        /// <summary>A handheld's button that types Ctrl+Alt+J is a button in
        /// PadForge's own window, where the user maps it. Windows gets its keys
        /// there, and their ups wherever they come.</summary>
        [Fact]
        public void ALearnedButton_WorksInPadForgesOwnWindow()
        {
            var changes = new List<(int, bool)>();
            var engine = Handheld(LeftCtrl, LeftAlt, J);
            engine.ButtonChanged += (button, isDown) => changes.Add((button, isDown));

            PutInFront(own: true);
            foreach (int key in new[] { LeftCtrl, LeftAlt, J }) Here(key, true);
            Assert.True(engine.IsButtonDown(3));
            Assert.False(engine.WinMaskRequested);
            Here(J, false);
            Assert.False(engine.IsButtonDown(3));

            Here(J, true);
            PutInFront(own: false);
            Assert.True(OverThere(J, false));
            foreach (int key in new[] { LeftAlt, LeftCtrl }) Assert.True(OverThere(key, false));
            Assert.Equal([(3, true), (3, false), (3, true), (3, false)], changes);
            Assert.Empty(engine.PendingReplays);

            // Over another program its last key is held back as before.
            Assert.True(OverThere(LeftCtrl, true) && OverThere(LeftAlt, true));
            Assert.False(OverThere(J, true) || OverThere(J, false));
            Assert.True(OverThere(LeftAlt, false) && OverThere(LeftCtrl, false));
        }

        /// <summary>A program that types is no handheld.</summary>
        [Fact]
        public void WhatAProgramTypes_IsNoLearnedButton()
        {
            var engine = Handheld(J);
            PutInFront(own: true);
            RawInputListener.ApplyKeyboardRecord(IntPtr.Zero, 0x24, 0, J);
            Assert.False(engine.IsButtonDown(3));
            RawInputListener.ApplyKeyboardRecord(IntPtr.Zero, 0x24, 1, J);
            Here(J, true);
            Assert.True(engine.IsButtonDown(3));
            Here(J, false);
        }

        /// <summary>While a button is learned, only the hook gets the keys, and
        /// so it hears them in PadForge's own window. Afterwards they are read
        /// again, however the learning ends.</summary>
        [Fact]
        public void WhileAButtonIsLearned_TheKeyboardsAreTheHooks()
        {
            var engine = Handheld(LeftCtrl, J);
            int[] learned = null;
            engine.CaptureCompleted += keys => learned = keys;
            Pump();
            Assert.Empty(_changes);

            engine.BeginCapture(0);
            Pump();
            Assert.Equal([(Keyboards, Remove, IntPtr.Zero)], _changes);
            Assert.False(OverThere(K, true) || OverThere(K, false));
            Assert.Equal([K], learned);
            Pump();
            Assert.Equal((Keyboards, InputSink, Window), _changes[^1]);
            Assert.True(RawInputListener.KeyboardRegisteredForTest);

            Action<HandheldChordEngine>[] ends = [e => e.CancelCapture(), e => e.Reset(), e => e.Tick(HandheldChordEngine.CaptureIdleTimeoutMs)];
            foreach (var end in ends)
            {
                engine.BeginCapture(0);
                Pump();
                Assert.False(RawInputListener.KeyboardRegisteredForTest);
                end(engine);
                Pump();
                Assert.True(RawInputListener.KeyboardRegisteredForTest);
            }

            engine.BeginCapture(0);
            Pump();
            InputHookManager.ChordEngine = null;
            Pump();
            Assert.True(RawInputListener.KeyboardRegisteredForTest);
        }

        /// <summary>The Enter that started it may be held still. It repeats for
        /// Windows and is not learned.</summary>
        [Fact]
        public void TheKeyThatStartedTheLearning_IsNotLearned()
        {
            var engine = Handheld(LeftCtrl, J);
            int[] learned = null;
            engine.CaptureCompleted += keys => learned = keys;
            PutInFront(own: true);
            Here(Enter, true);
            engine.BeginCapture(0);
            Pump();
            Assert.True(OverThere(Enter, true));
            Assert.False(OverThere(K, true));
            Assert.True(OverThere(Enter, false));
            Assert.False(OverThere(K, false));
            Assert.Equal([K], learned);
        }

        /// <summary>While another PC has the keyboard, only the hook gets the
        /// keys. When this one has it back, they are read again as soon as the
        /// last key that went there is up.</summary>
        [Fact]
        public void WhileAnotherPcHasTheKeyboard_TheKeyboardsAreTheHooks()
        {
            Here(J, true);
            Assert.True(IsPressed(J));
            InputHookManager.Capture.Start(_other, () => true);
            Assert.Equal(1, _asks);
            Pump();
            Assert.Equal([(Keyboards, Remove, IntPtr.Zero)], _changes);
            Assert.False(IsPressed(J));                                // its up does not come here

            Assert.False(OverThere(K, true));
            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            Pump();
            Assert.False(RawInputListener.KeyboardRegisteredForTest);
            Assert.False(OverThere(K, false));
            Pump();
            Assert.True(RawInputListener.KeyboardRegisteredForTest);
            Assert.Equal((Keyboards, InputSink, Window), _changes[^1]);
            Assert.Equal(["KeyDown 4B", "ReleaseAll 0"], _other.Heard);
        }

        /// <summary>The keyboard that held a key is gone. The others are not
        /// silent for it any longer than Windows takes to repeat a key.</summary>
        [Fact]
        public void AKeyThatNeverComesUp_DoesNotKeepTheKeyboardsAway()
        {
            InputHookManager.Capture.Start(_other, () => true);
            Pump();
            Assert.False(OverThere(K, true));
            InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
            Pump();
            Assert.False(RawInputListener.KeyboardRegisteredForTest);

            RawInputListener.CaptureOverAt -= InputCapture.LongestRepeatMs;
            RawInputListener.ApplyKeyboardListening(Window);           // the timer
            Assert.True(RawInputListener.KeyboardRegisteredForTest);

            // It comes up after all, and Raw Input hears it.
            Assert.True(InputHookManager.Capture.NeedsHooks);
            PutInFront(own: true);
            Here(K, false);
            Assert.False(InputHookManager.Capture.NeedsHooks);
        }

        /// <summary>A change that Windows refuses leaves the keyboards as they
        /// were, and it is asked for again.</summary>
        [Fact]
        public void ARefusedChange_IsAskedForAgain()
        {
            RawInputListener.RegisterSeam = (_, _, _, _) => 87;
            InputHookManager.Capture.Start(_other, () => true);
            Pump();
            Assert.True(RawInputListener.KeyboardRegisteredForTest);
            RawInputListener.Listen();
            Assert.Equal(1, _asks);
        }

        /// <summary>The capture ends while Windows is still being told that it
        /// began. The keyboards are read again after it.</summary>
        [Fact]
        public void AnEndInTheMiddleOfAChange_IsNotLost()
        {
            var register = RawInputListener.RegisterSeam;
            RawInputListener.RegisterSeam = (page, usage, flags, window) =>
            {
                if (flags == Remove) InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
                return register(page, usage, flags, window);
            };
            InputHookManager.Capture.Start(_other, () => true);
            Pump();
            Pump();
            Assert.Equal([(Keyboards, Remove, IntPtr.Zero), (Keyboards, InputSink, Window)], _changes);
            Assert.True(RawInputListener.KeyboardRegisteredForTest);
            Assert.Equal(0, _asks);
        }

        /// <summary>The same for the mice, which nothing here reads: they are
        /// not listened to after it.</summary>
        [Fact]
        public void AnEndInTheMiddleOfAChange_LetsTheMiceGo()
        {
            RawInputListener.SetMouseStateForTest(listening: false, registered: false);
            var register = RawInputListener.RegisterSeam;
            RawInputListener.RegisterSeam = (page, usage, flags, window) =>
            {
                if (flags == InputSink) InputHookManager.Capture.End(_other, WatchCaptureEnd.Asked);
                return register(page, usage, flags, window);
            };
            InputHookManager.Capture.Start(_other, () => true);
            _asks = 0;
            RawInputListener.ApplyMouseListening(Window);
            Assert.True(RawInputListener.MouseRegisteredForTest);
            Assert.Equal(1, _asks);
            RawInputListener.ApplyMouseListening(Window);
            Assert.False(RawInputListener.MouseRegisteredForTest);
            Assert.Equal(1, _asks);
        }

        /// <summary>A key that is held in PadForge's window when the capture
        /// begins is this PC's until it is up. The other PC hears nothing of
        /// it.</summary>
        [Fact]
        public void AKeyHeldInTheOwnWindow_StaysThisPcs()
        {
            PutInFront(own: true);
            Here(K, true);
            InputHookManager.Capture.Start(_other, () => true);
            Assert.True(OverThere(K, true) && OverThere(K, false));
            Assert.Empty(_other.Heard);
            Assert.False(OverThere(K, true) || OverThere(K, false));
            Assert.Equal(["KeyDown 4B", "KeyUp 4B"], _other.Heard);
        }

        /// <summary>The hook and Raw Input have other codes for the right Shift
        /// and for Num Lock. One that came up in PadForge's window is up for the
        /// capture all the same.</summary>
        [Fact]
        public void AKeyThatCameUpInTheOwnWindow_IsTheOtherPcsNext()
        {
            Assert.True(OverThere(RightShift, true) && OverThere(NumLock, true));
            PutInFront(own: true);
            Here(RightShift, false);
            Here(NumLock, false);
            InputHookManager.Capture.Start(_other, () => true);
            Pump();
            Assert.False(OverThere(RightShift, true));
            OverThere(NumLock, true);                                  // works on both
            Assert.Equal(["KeyDown A1", "KeyDown 90"], _other.Heard);
        }

        /// <summary>Win+L, a security prompt or Ctrl+Alt+Del: what is let go on
        /// that desktop never comes here, so Windows is asked what is still
        /// held.</summary>
        [Fact]
        public void KeysLetGoOnAnotherDesktop_AreUp()
        {
            foreach (int key in new[] { LeftCtrl, LeftAlt, K, RawInputListener.NumpadEnterKey }) Here(key, true);
            RawInputListener.OnDesktopSwitch(vk => vk is K or Enter);
            Assert.True(IsPressed(K) && IsPressed(RawInputListener.NumpadEnterKey));
            Assert.False(IsPressed(LeftCtrl) || IsPressed(LeftAlt));
            RawInputListener.OnDesktopSwitch(_ => false);
            Assert.False(IsPressed(K) || IsPressed(RawInputListener.NumpadEnterKey));
        }

        [Fact]
        public void MouseButtonsLetGoOnAnotherDesktop_AreUp()
        {
            var mouse = new IntPtr(0x7A33);
            RawInputListener.SetOwnVirtualDeviceForTests(mouse, false);
            try
            {
                RawInputListener.ApplyMouseRecord(mouse, 0, 0x0001 | 0x0004, 0, 0, 0, 0);
                RawInputListener.OnDesktopSwitch(vk => vk == 0x02);
                foreach (var h in new[] { mouse, RawInputListener.AggregateMouseHandle })
                {
                    var buttons = new bool[5];
                    RawInputListener.GetMouseButtons(h, buttons);
                    Assert.Equal([false, false, true, false, false], buttons);
                }
            }
            finally
            {
                RawInputListener.OnDesktopSwitch(_ => false);
                RawInputListener.SetOwnVirtualDeviceForTests(mouse, null);
            }
        }
    }
}
