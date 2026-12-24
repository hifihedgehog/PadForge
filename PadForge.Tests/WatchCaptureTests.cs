using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services;
using PadForge.Services.RemotePlay.Watch;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A window that watches another PC gives it this PC's keyboard and mouse.
    /// The events go in where the hooks and Raw Input hand them over, and come
    /// out where the other PC would press the keys, with the stream's own two
    /// halves between. No hook is installed, and no pointer is hidden.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class WatchCaptureTests : IDisposable
    {
        private const int VkA = 0x41, VkB = 0x42, VkCtrl = 0xA2, VkAlt = 0xA4, VkShift = 0xA0, VkZ = 0x5A;
        private static readonly IntPtr Window = 0x7001, AnotherWindow = 0x7002, Mouse = 0x5A310;

        /// <summary>The PC that is watched, and the stream to it.</summary>
        private sealed class OtherPc : IPlayInputOutput
        {
            internal readonly PlayInputSender Sender;
            private readonly PlayInputReceiver _receiver = new();
            private readonly List<string> _heard = new();
            private readonly HashSet<int> _held = new();
            private int _x, _y;
            internal volatile bool IsCut;
            /// <summary>Whoever has it lets nothing through to the other
            /// PC.</summary>
            internal readonly object Way = new();

            internal OtherPc()
            {
                Sender = new PlayInputSender(Arrive);
                _receiver.Output = this;
            }

            private void Arrive(ReadOnlySpan<byte> packet)
            {
                if (IsCut) return;
                lock (Way) { }
                Span<byte> answer = stackalloc byte[PlayInputWire.AnswerSize];
                if (_receiver.OnMessage(packet, MediaClock.Now, answer)) Sender.OnAnswer(answer);
            }

            public void Move(int x, int y) { lock (_heard) (_x, _y) = (_x + x, _y + y); }
            public void Point(int x, int y) => throw new InvalidOperationException("a captured mouse has no place");
            public void Touch(ReadOnlySpan<PlayTouch> touches) { }

            public void Apply(in PlayInputEvent input)
            {
                lock (_heard)
                {
                    if (input.Kind is PlayInputKind.KeyDown or PlayInputKind.ButtonDown) _held.Add(input.Identity);
                    else _held.Remove(input.Identity);
                    _heard.Add($"{input.Kind} {input.Code:X} at {_x},{_y}");
                }
            }

            /// <summary>Waits until the other PC has done all this, each at the
            /// place that the pointer had come to.</summary>
            internal void Does(params string[] expected)
            {
                Until(() => { lock (_heard) return _heard.Count >= expected.Length; });
                lock (_heard)
                {
                    Assert.Equal(expected, _heard);
                    _heard.Clear();
                }
            }

            internal void PointsTo(int x, int y) => Until(() => { Sender.Tick(MediaClock.Now); lock (_heard) return (_x, _y) == (x, y); }, () => $"it is at {_x},{_y}");
            internal void HoldsNothing() => Until(() => { Sender.Tick(MediaClock.Now); lock (_heard) return _held.Count == 0; });
        }

        private static void Until(Func<bool> isSo, Func<string> what = null)
            => Assert.True(SpinWait.SpinUntil(isSo, 30_000), what?.Invoke());

        private readonly bool _paused = InputHookManager.ConsumePaused;
        private readonly List<Action> _posted = new();
        private readonly List<WatchCapture> _captures = new();
        private readonly List<WatchCaptureEnd> _ends = new();
        private readonly OtherPc _pc = new();
        private volatile OtherPc _streams;
        private IntPtr _front = Window;
        private bool _isHidden;

        public WatchCaptureTests()
        {
            InputHookManager.ConsumePaused = false;                    // as while the engine evaluates
            _ = new InputHookManager();                                // no key is held
            OwnHidOutput.ResetForTests();
            RawInputListener.SetOwnVirtualDeviceForTests(Mouse, false);
            RawInputListener.SetMouseStateForTest(listening: true, registered: true);
            RawInputListener.MouseListenPostSeam = () => { };
            WatchCapture.TakeHooks = () => true;
            _streams = _pc;
        }

        public void Dispose()
        {
            foreach (var capture in _captures) capture.Dispose();
            InputHookManager.Capture.Lose(WatchCaptureEnd.Asked);
            RunPosted();
            WatchCapture.TakeHooks = null;
            RawInputListener.ConsumeMouseDelta(Mouse, out _, out _);
            RawInputListener.ConsumeMouseDelta(RawInputListener.AggregateMouseHandle, out _, out _);
            RawInputListener.MouseListenPostSeam = null;
            RawInputListener.SetMouseStateForTest(listening: true, registered: false);
            RawInputListener.SetOwnVirtualDeviceForTests(Mouse, null);
            OwnHidOutput.ResetForTests();
            InputHookManager.ConsumePaused = _paused;
        }

        private WatchCapture Watch(Func<PlayInputSender> to = null, List<WatchCaptureEnd> ends = null, Func<IntPtr> front = null)
        {
            var capture = new WatchCapture(to ?? (() => _streams?.Sender), front ?? (() => _front), run => { lock (_posted) _posted.Add(run); }, hide => _isHidden = hide);
            capture.Ended += (ends ?? _ends).Add;
            _captures.Add(capture);
            return capture;
        }

        /// <summary>The interface's thread gets to what was posted to it. This
        /// test is that thread.</summary>
        private void RunPosted()
        {
            Action[] runs;
            lock (_posted) { runs = [.. _posted]; _posted.Clear(); }
            foreach (var run in runs) run();
        }

        private static bool Key(int vk, bool isDown)
            => InputHookManager.HandleKeyboardEvent(vk, vk switch { VkA => 0x1Eu, VkB => 0x30, VkCtrl => 0x1D, VkAlt => 0x38, VkShift => 0x2A, _ => 0x2C }, 0, IntPtr.Zero, isDown);

        private static void Move(int x, int y) => RawInputListener.ApplyMouseRecord(Mouse, 0, 0, 0, x, y, 0);

        /// <summary>A message of the interface's thread, with the time of its
        /// event.</summary>
        private static void Message(int message, uint time)
        {
            var msg = new MSG { message = message, time = unchecked((int)time) };
            ComponentDispatcher.RaiseThreadMessage(ref msg);
        }

        /// <summary>A click into the picture, and the keyboard and the mouse
        /// work on the other PC only, in the order of what the user did. The
        /// very first move counts. This PC's pointer is hidden until the
        /// end.</summary>
        [Fact]
        public void TheKeyboardAndTheMouse_WorkOnTheOtherPc()
        {
            var capture = Watch();
            Assert.False(capture.Runs || _isHidden);
            Assert.True(capture.Start(Window));
            Assert.True(capture.Runs && _isHidden);
            Move(5, -3);
            Assert.True(Key(VkA, true));
            Move(1, 1);
            Assert.True(Key(VkA, false));
            Assert.True(InputHookManager.HandleMouseButton(2, true, IntPtr.Zero, 0) && InputHookManager.HandleMouseButton(2, false, IntPtr.Zero, 0));
            Assert.True(InputHookManager.HandleMouseMotion(0x020A, 0, 0, 120u << 16, IntPtr.Zero, 0));
            _pc.Does("KeyDown 41 at 5,-3", "KeyUp 41 at 6,-2", "ButtonDown 3 at 6,-2", "ButtonUp 3 at 6,-2", "Wheel 78 at 6,-2");
            Move(10, 10);
            _pc.PointsTo(16, 8);

            capture.End();
            Assert.False(capture.Runs);
            RunPosted();
            Assert.False(_isHidden);
            Assert.Equal([WatchCaptureEnd.Asked], _ends);
            Assert.False(Key(VkA, true) || Key(VkA, false));
        }

        /// <summary>The mouse's count goes past what fits a number, after hours
        /// of play. The other PC's pointer moves on from where it is.</summary>
        [Fact]
        public void TheMousesCount_MayWrap()
        {
            var capture = Watch();
            ((IInputCaptureSink)capture).Moved(int.MaxValue - 2, int.MinValue + 2);
            Assert.True(capture.Start(Window));
            Move(5, -5);
            Key(VkA, true);
            _pc.Does("KeyDown 41 at 5,-5");
            Move(1, -1);
            _pc.PointsTo(6, -6);
        }

        /// <summary>What the mouse does on this PC between two captures does not
        /// move the other PC's pointer when the second one begins.</summary>
        [Fact]
        public void WhatHappensBetweenTwoCaptures_StaysHere()
        {
            var capture = Watch();
            capture.Start(Window);
            Move(5, 5);
            capture.End();
            RunPosted();
            Move(100, 100);
            Assert.False(Key(VkB, true) || Key(VkB, false));
            Assert.True(capture.Start(Window));
            Move(2, 2);
            Key(VkA, true);
            _pc.Does("KeyDown 41 at 7,7");
        }

        /// <summary>Ctrl+Alt+Shift+Z: everything is up on the other PC, and the
        /// user hears why it ended. The tap of Ctrl before Alt goes up keeps a
        /// program there from opening its menu.</summary>
        [Fact]
        public void TheShortcut_LetsGoOfEverythingOverThere()
        {
            var capture = Watch();
            capture.Start(Window);
            foreach (int vk in (int[])[VkCtrl, VkAlt, VkShift, VkZ]) Assert.True(Key(vk, true));
            Assert.False(capture.Runs);
            _pc.Does("KeyDown A2 at 0,0", "KeyDown A4 at 0,0", "KeyDown A0 at 0,0", "KeyDown 11 at 0,0", "KeyUp 11 at 0,0",
                "KeyUp A2 at 0,0", "KeyUp A4 at 0,0", "KeyUp A0 at 0,0");
            RunPosted();
            Assert.Equal([WatchCaptureEnd.Shortcut], _ends);
        }

        /// <summary>
        /// Whatever ends a capture, the user has the keyboard, the mouse and the
        /// pointer back, is told why once, and nothing stays down on the other
        /// PC. Nobody has to press a key for it, and the interface's thread may
        /// hang meanwhile: it only gets the word afterwards.
        /// </summary>
        [Theory]
        [InlineData("the window says so", WatchCaptureEnd.NotAllowed)]
        [InlineData("another window is in front", WatchCaptureEnd.OtherWindow)]
        [InlineData("the lock screen", WatchCaptureEnd.OtherDesktop)]
        [InlineData("the stream is over", WatchCaptureEnd.StreamOver)]
        [InlineData("another stream runs", WatchCaptureEnd.StreamOver)]
        [InlineData("the stream is closed", WatchCaptureEnd.StreamOver)]
        [InlineData("nobody hears", WatchCaptureEnd.NotHeard)]
        [InlineData("nothing arrives", WatchCaptureEnd.NotHeard)]
        [InlineData("a key past the hook", WatchCaptureEnd.HookGone)]
        [InlineData("a click past the hook", WatchCaptureEnd.HookGone)]
        [InlineData("a click on the title bar past the hook", WatchCaptureEnd.HookGone)]
        public void EveryEnd_GivesEverythingBack(string what, WatchCaptureEnd why)
        {
            uint later = (uint)Environment.TickCount + (1 << 30);
            var capture = Watch();
            Assert.True(capture.Start(Window));
            Key(VkA, true);
            _pc.Does("KeyDown 41 at 0,0");
            switch (what)
            {
                case "the window says so": capture.End(why); break;
                case "another window is in front": _front = AnotherWindow; InputHookManager.Capture.Look(); break;
                case "the lock screen": InputHookManager.OnDesktopSwitch(_ => false); break;
                case "the stream is over": _streams = null; Move(1, 1); break;
                case "another stream runs": _streams = new OtherPc(); Move(1, 1); break;
                case "the stream is closed": _streams = null; _pc.Sender.Close(); Key(VkB, true); break;
                case "nobody hears": _pc.Sender.Close(); Key(VkB, true); break;
                case "nothing arrives":
                    _pc.IsCut = true;
                    for (int i = 0; i < 100 && capture.Runs; i++) { Key(VkB, true); Key(VkB, false); }
                    break;
                case "a key past the hook": Message(0x0100, later); break;
                case "a click past the hook": Message(0x0201, later); break;
                default: Message(0x00A1, later); break;
            }
            Until(() => !capture.Runs);
            Assert.True(_isHidden);
            Until(() => { lock (_posted) return _posted.Count > 0; });
            RunPosted();
            Assert.Equal([why], _ends);
            Assert.False(_isHidden);
            _pc.IsCut = false;
            if (what is not ("the stream is closed" or "nobody hears")) _pc.HoldsNothing();
            Assert.False(Key(VkCtrl, true) || Key(VkCtrl, false));

            // Nothing of it listens to the window's messages any more.
            var next = Watch(() => _pc.Sender);
            InputHookManager.Capture.Start(next, () => true);
            Message(0x0100, later);
            Assert.True(InputHookManager.Capture.Runs);
        }

        /// <summary>Messages that say nothing about the hooks: one the hook has
        /// seen, a move, which Windows makes up now and then, a wheel, and a
        /// character, which Windows makes when the window gets to its
        /// key.</summary>
        [Fact]
        public void OtherMessages_EndNothing()
        {
            uint before = (uint)Environment.TickCount;
            var capture = Watch();
            capture.Start(Window);
            foreach (int message in (int[])[0x0100, 0x0101, 0x0104, 0x0105, 0x0201, 0x020D, 0x00A1]) Message(message, before);
            foreach (int message in (int[])[0x0102, 0x0106, 0x0200, 0x020A, 0x020E, 0x00A0, 0x0113, 0x000F]) Message(message, before + (1 << 30));
            Assert.True(capture.Runs);
        }

        /// <summary>No capture without a stream, without the window in front or
        /// without hooks. The pointer stays, and the keyboard is this
        /// PC's.</summary>
        [Theory]
        [InlineData("no stream")]
        [InlineData("another window")]
        [InlineData("no hooks")]
        [InlineData("no engine")]
        [InlineData("closed")]
        public void ACaptureThatCannotBegin_ChangesNothing(string what)
        {
            var capture = Watch();
            if (what == "no stream") _streams = null;
            if (what == "another window") _front = AnotherWindow;
            if (what == "no hooks") WatchCapture.TakeHooks = () => false;
            if (what == "no engine") WatchCapture.TakeHooks = null;
            if (what == "closed") capture.Dispose();
            Assert.False(capture.Start(Window));
            Assert.False(capture.Runs || _isHidden || InputHookManager.Capture.Runs);
            Assert.False(Key(VkA, true) || Key(VkA, false));
            Assert.Empty(_ends);
        }

        /// <summary>Two windows watch two PCs. A click into the second one gives
        /// it the keyboard and the mouse, and the first one's end, which its
        /// window hears later, does not bring the pointer back.</summary>
        [Fact]
        public void ASecondWindow_TakesTheKeyboardFromTheFirst()
        {
            var second = new OtherPc();
            var secondEnds = new List<WatchCaptureEnd>();
            var a = Watch();
            var b = Watch(() => second.Sender, secondEnds, () => AnotherWindow);
            Assert.True(a.Start(Window));
            Key(VkA, true);
            Assert.True(b.Start(AnotherWindow));
            Assert.True(b.Runs && !a.Runs);
            RunPosted();
            Assert.True(_isHidden);
            Assert.Equal([WatchCaptureEnd.OtherCapture], _ends);
            _pc.Does("KeyDown 41 at 0,0", "KeyUp 41 at 0,0");
            Key(VkB, true);
            second.Does("KeyDown 42 at 0,0");

            a.End();
            Assert.True(b.Runs);
            b.Dispose();
            second.Does("KeyUp 42 at 0,0");
            RunPosted();
            Assert.False(_isHidden);
            Assert.Empty(secondEnds);                                  // its window is gone
        }

        /// <summary>A second click while it runs already changes
        /// nothing.</summary>
        [Fact]
        public void ASecondStart_ChangesNothing()
        {
            var capture = Watch();
            capture.Start(Window);
            Key(VkA, true);
            Assert.True(capture.Start(Window));
            Key(VkA, false);
            _pc.Does("KeyDown 41 at 0,0", "KeyUp 41 at 0,0");
            Assert.Empty(_ends);
        }

        /// <summary>The network hangs, and the other PC is a whole capture
        /// behind. A click into the picture begins the next one all the same,
        /// because the hooks are in for it by then. Its first key ends it, and
        /// nothing needs the hooks any more.</summary>
        [Fact]
        public void AClickWhileTheOtherPcIsBehind_LeavesNoHooks()
        {
            var capture = Watch();
            lock (_pc.Way)
            {
                capture.Start(Window);
                for (int i = 0; i < 100 && capture.Runs; i++) { Key(VkA, true); Key(VkA, false); }
                Assert.False(capture.Runs);
                Assert.True(capture.Start(Window));
                Assert.True(Key(VkB, true) && Key(VkB, false));
                Assert.False(capture.Runs || InputHookManager.Capture.NeedsHooks);
            }
            RunPosted();
            Assert.Equal([WatchCaptureEnd.NotHeard, WatchCaptureEnd.NotHeard], _ends);
            Assert.False(_isHidden);
        }

        // ── The hooks of the program ────────────────────────────────────

        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        private static object Hooks(InputService service) => typeof(InputService).GetField("_hookManager", Private).GetValue(service);
        private static object Call(InputService service, string method, params object[] with) => typeof(InputService).GetMethod(method, Private).Invoke(service, with);

        /// <summary>Applies what is mapped: this key, or nothing.</summary>
        private static void Map(InputService service, params int[] keys)
            => Call(service, "ApplyInputHooks", new HashSet<int>(keys), new HashSet<int>(), null, null, null);

        private static void Drain()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        /// <summary>The hooks stay in while the keyboard works on the other PC,
        /// also when the last mapped key goes meanwhile, and until a key that was
        /// held at the end is up. Then they go, since nothing needs
        /// them.</summary>
        [Fact]
        public void TheHooks_StayAsLongAsTheyAreNeeded()
        {
            Assert.True(InputHookManager.DesktopInputOffLimits);
            var service = new InputService(new MainViewModel());
            var free = (Action)typeof(InputService).GetMethod("OnHooksFree", Private).CreateDelegate(typeof(Action), service);
            InputHookManager.Capture.HooksFree += free;
            try
            {
                Map(service, VkA);
                var hooks = Hooks(service);
                Assert.NotNull(hooks);
                var capture = Watch();
                capture.Start(Window);
                Key(VkB, true);
                Map(service);
                Assert.Same(hooks, Hooks(service));

                capture.End();
                Drain();
                Assert.Same(hooks, Hooks(service));
                Assert.True(Key(VkB, false));
                Drain();
                Assert.Null(Hooks(service));
            }
            finally
            {
                InputHookManager.Capture.HooksFree -= free;
                Call(service, "StopHooks");
            }
        }

        /// <summary>Hooks that Windows took away, as all of them look in a test:
        /// the mapped key gets new ones after the end. Without a mapped key
        /// there are none, and a capture that gets no hook leaves none
        /// behind.</summary>
        [Fact]
        public void HooksThatAreGone_AreMadeAnew()
        {
            var service = new InputService(new MainViewModel());
            try
            {
                Assert.False((bool)Call(service, "HooksForCapture"));
                Assert.Null(Hooks(service));

                Map(service, VkA);
                var gone = Hooks(service);
                Call(service, "OnHooksFree");
                Drain();
                Assert.NotNull(Hooks(service));
                Assert.NotSame(gone, Hooks(service));
                Assert.True(Key(VkA, true) && Key(VkA, false));        // it is still mapped
            }
            finally { Call(service, "StopHooks"); }
        }

        /// <summary>Input hiding is turned off while a key is mapped. The next
        /// hooks may be there for a capture alone, and the key types
        /// again.</summary>
        [Fact]
        public void TheNextHooks_HoldNoKeyOfTheLast()
        {
            var service = new InputService(new MainViewModel());
            Map(service, VkA);
            Assert.True(Key(VkA, true) && Key(VkA, false));
            service.RemoveDeviceHiding(keepCloaks: true);
            Assert.Null(Hooks(service));
            Assert.False(Key(VkA, true) || Key(VkA, false));
        }
    }
}
