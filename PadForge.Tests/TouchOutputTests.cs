using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.RemotePlay;
using MouseButton = System.Windows.Input.MouseButton;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using StylusDevice = System.Windows.Input.StylusDevice;

namespace PadForge.Tests
{
    /// <summary>Stands in for Windows where PadForge touches the screen, and
    /// writes down each frame it gets.</summary>
    internal sealed class TouchedScreen : IDisposable
    {
        private readonly BlockingCollection<TouchContact[]> _frames = new();
        private readonly Queue<int> _errors;
        private volatile bool _gone;
        private string _still = string.Empty;

        internal readonly TouchOutput Touches;

        /// <summary>While it is reset Windows takes its time with a frame it
        /// got.</summary>
        internal readonly ManualResetEventSlim Open = new(true);

        /// <param name="errors">What it answers to the first
        /// frames.</param>
        internal TouchedScreen(params int[] errors)
        {
            _errors = new Queue<int>(errors);
            Touches = new TouchOutput(Take);
        }

        private int Take(TouchContact[] frame)
        {
            if (_gone) return 5;
            _frames.Add(frame);
            Open.Wait();
            return _errors.TryDequeue(out int error) ? error : 0;
        }

        /// <summary>The next frame, each finger as "0 down 10,20".</summary>
        internal string Raw()
        {
            Assert.True(_frames.TryTake(out var frame, TimeSpan.FromSeconds(20)), "no frame came");
            _still = Words(frame.Where(c => (c.Flags & TouchOutput.Up) == 0).Select(c => c with { Flags = TouchOutput.Move }));
            return Words(frame);
        }

        /// <summary>The next frame that says something new. Fingers that keep
        /// still are said again ten times a second.</summary>
        internal string Next()
        {
            while (true)
            {
                string still = _still, frame = Raw();
                if (frame != still) return frame;
            }
        }

        private static string Words(IEnumerable<TouchContact> frame) => string.Join(" | ", frame.Select(c => c.Id + " " + c.Flags switch
        {
            TouchOutput.Down => "down", TouchOutput.Move => "move", TouchOutput.Up => "up", TouchOutput.Cancel => "cancel", var other => other.ToString("x"),
        } + " " + c.X + "," + c.Y));

        /// <summary>Takes every finger off.</summary>
        public void Dispose()
        {
            _gone = true;
            Open.Set();
        }
    }

    /// <summary>
    /// How PadForge touches this PC's screen for the devices that watch it: what
    /// each frame holds, how long a touch lives, and what is left after Windows
    /// refused one. The thread is the real one.
    /// </summary>
    public class TouchOutputTests
    {
        private static PlayTouch Down(int finger, int x, int y) => new(finger, PlayTouchPhase.Down, x, y);
        private static PlayTouch Move(int finger, int x, int y) => new(finger, PlayTouchPhase.Move, x, y);
        private static PlayTouch Up(int finger) => new(finger, PlayTouchPhase.Up, 0, 0);

        private static void Send(TouchedScreen screen, object owner, params PlayTouch[] touches) => screen.Touches.Send(owner, touches);

        // ─────────────────────────────────────────────
        //  Where it is on the desktop
        // ─────────────────────────────────────────────

        /// <summary>A display's place and a finger's are both real pixels only
        /// while PadForge says that it handles every display's own scale.
        /// Without it Windows gives a scaled display smaller, and a tap lands
        /// beside what the finger is on.</summary>
        [Fact]
        public void ThePlaces_AreRealPixels_OnAScaledDisplayToo()
        {
            var manifest = System.Xml.Linq.XDocument.Parse(OffLimitsSource.Read("PadForge.App/app.manifest"));
            var aware = Assert.Single(manifest.Descendants(), e => e.Name.LocalName == "dpiAwareness");
            Assert.Equal("PerMonitorV2", aware.Value.Split(',')[0].Trim());
        }

        // ─────────────────────────────────────────────
        //  What a finger does
        // ─────────────────────────────────────────────

        /// <summary>A tap, then a swipe by another finger number. A finger goes
        /// up at the place it was last seen at, since Windows ends every touch
        /// when it goes up elsewhere.</summary>
        [Fact]
        public void AFinger_GoesDownMovesAndGoesUpWhereItWas()
        {
            using var screen = new TouchedScreen();
            Send(screen, this, Down(0, 10, 20));
            Assert.Equal("0 down 10,20", screen.Next());
            Send(screen, this, Up(0));
            Assert.Equal("0 up 10,20", screen.Next());

            Send(screen, this, Down(4, 100, 100));
            Assert.Equal("0 down 100,100", screen.Next());
            Send(screen, this, Move(4, 150, 90));
            Assert.Equal("0 move 150,90", screen.Next());
            Send(screen, this, new PlayTouch(4, PlayTouchPhase.Up, 500, 500));
            Assert.Equal("0 up 150,90", screen.Next());
        }

        /// <summary>Every finger that is down is in every frame, whoever's it
        /// is. Two devices' first fingers are two fingers.</summary>
        [Fact]
        public void EachFrame_HoldsEveryFingerOfEveryDevice()
        {
            using var screen = new TouchedScreen();
            object phone = new(), tablet = new();
            Send(screen, phone, Down(0, 1, 1), Down(1, 2, 2));
            Assert.Equal("0 down 1,1 | 1 down 2,2", screen.Next());
            Send(screen, tablet, Down(0, 3, 3));
            Assert.Equal("0 move 1,1 | 1 move 2,2 | 2 down 3,3", screen.Next());
            Send(screen, phone, Up(0));
            Assert.Equal("0 up 1,1 | 1 move 2,2 | 2 move 3,3", screen.Next());
            // The place that became free is taken again.
            Send(screen, tablet, Down(5, 4, 4), Move(0, 3, 9));
            Assert.Equal("0 down 4,4 | 1 move 2,2 | 2 move 3,9", screen.Next());

            // One device leaves. The other's finger stays.
            screen.Touches.LetGo(tablet);
            Assert.Equal("0 cancel 4,4 | 1 move 2,2 | 2 cancel 3,9", screen.Next());
            screen.Touches.LetGo(tablet);
            Send(screen, phone, Up(1));
            Assert.Equal("1 up 2,2", screen.Next());
        }

        /// <summary>A message can say more than one thing of a finger. A frame
        /// says one, so each gets its own.</summary>
        [Fact]
        public void OneFinger_DoesOneThingInAFrame()
        {
            using var screen = new TouchedScreen();
            Send(screen, this, Down(0, 1, 1), Up(0), Down(0, 7, 7), Move(0, 8, 8), Up(0));
            Assert.Equal(new[] { "0 down 1,1", "0 up 1,1", "0 down 7,7", "0 move 8,8", "0 up 8,8" },
                Enumerable.Range(0, 5).Select(_ => screen.Next()));

            // Its up got lost on the way, and nobody tapped there.
            Send(screen, this, Down(0, 1, 1));
            Send(screen, this, Down(0, 5, 5));
            Send(screen, this, new PlayTouch(0, PlayTouchPhase.Cancel, 0, 0));
            Assert.Equal(new[] { "0 down 1,1", "0 cancel 1,1", "0 down 5,5", "0 cancel 5,5" }, Enumerable.Range(0, 4).Select(_ => screen.Next()));

            // A finger that is not down does nothing.
            Send(screen, this, Move(3, 9, 9), Up(3));
            Send(screen, this, Down(1, 2, 2));
            Assert.Equal("0 down 2,2", screen.Next());
        }

        /// <summary>Windows takes ten fingers of a program. One more is left
        /// out until there is room.</summary>
        [Fact]
        public void AnEleventhFinger_IsLeftOut()
        {
            using var screen = new TouchedScreen();
            object phone = new(), tablet = new();
            Send(screen, phone, Enumerable.Range(0, 10).Select(i => Down(i, i, i)).ToArray());
            Assert.Equal(string.Join(" | ", Enumerable.Range(0, 10).Select(i => $"{i} down {i},{i}")), screen.Next());
            Send(screen, tablet, Down(0, 99, 99));
            Send(screen, tablet, Move(0, 98, 98));
            Send(screen, phone, Up(3));
            Assert.Equal(string.Join(" | ", Enumerable.Range(0, 10).Select(i => $"{i} {(i == 3 ? "up" : "move")} {i},{i}")), screen.Next());
            Send(screen, tablet, Down(0, 99, 99));
            Assert.Contains("3 down 99,99", screen.Next());
        }

        // ─────────────────────────────────────────────
        //  Time
        // ─────────────────────────────────────────────

        /// <summary>Moves that come faster than Windows takes them do not pile
        /// up: the last place counts. A down and an up are never left
        /// out.</summary>
        [Fact]
        public void MovesThatWait_AreOneMove()
        {
            using var screen = new TouchedScreen();
            screen.Open.Reset();
            Send(screen, this, Down(0, 0, 0));
            Assert.Equal("0 down 0,0", screen.Next());
            for (int i = 1; i <= 50; i++) Send(screen, this, Move(0, i, i));
            Send(screen, this, Down(1, 5, 5));
            for (int i = 1; i <= 50; i++) Send(screen, this, Move(1, 5, 5 + i));
            Send(screen, this, Up(0));
            screen.Open.Set();
            Assert.Equal(new[] { "0 move 50,50", "0 move 50,50 | 1 down 5,5", "0 move 50,50 | 1 move 5,55", "0 up 50,50 | 1 move 5,55" },
                Enumerable.Range(0, 4).Select(_ => screen.Next()));
        }

        /// <summary>A page that is not PadForge's own taps faster than Windows
        /// takes it. What waits of it is over within a moment once the user has
        /// stopped it, and none of its fingers stays down.</summary>
        [Fact]
        public void AFloodOfTaps_EndsWithItsDevice()
        {
            using var screen = new TouchedScreen();
            object flood = new(), tablet = new();
            Send(screen, tablet, Down(0, 9999, 1));
            Assert.Equal("0 down 9999,1", screen.Next());
            screen.Open.Reset();
            for (int i = 0; i < 5000; i++) Send(screen, flood, Down(0, i, i), Up(0), Down(1, i, i), Down(1, i, i));
            screen.Touches.LetGo(flood);
            Send(screen, tablet, Up(0));
            screen.Open.Set();

            var frames = new List<string>();
            do frames.Add(screen.Next()); while (!frames[^1].Contains("0 up 9999,1"));
            Assert.InRange(frames.Count, 3, 45);
            Assert.Equal("0 up 9999,1", frames[^1]);
        }

        /// <summary>Windows ends a touch it hears nothing of, so a finger that
        /// keeps still is said again. That is how a long press is made. After
        /// the last finger went up nothing is said.</summary>
        [Fact]
        public void AFingerThatKeepsStill_IsSaidAgain()
        {
            using var screen = new TouchedScreen();
            Send(screen, this, Down(0, 10, 20));
            Assert.Equal("0 down 10,20", screen.Raw());
            long began = Environment.TickCount64;
            for (int i = 0; i < 3; i++) Assert.Equal("0 move 10,20", screen.Raw());
            Assert.True(Environment.TickCount64 - began >= 2 * TouchOutput.RepeatMs, "it is said again too often");
            Assert.InRange(TouchOutput.RepeatMs, 1, 250);
            Send(screen, this, Up(0));
            Assert.Equal("0 up 10,20", screen.Next());
            Thread.Sleep(3 * TouchOutput.RepeatMs);
            Send(screen, this, Down(0, 1, 1));
            Assert.Equal("0 down 1,1", screen.Raw());
        }

        // ─────────────────────────────────────────────
        //  Windows says no
        // ─────────────────────────────────────────────

        /// <summary>Two frames that come too close together: Windows wants the
        /// second one again.</summary>
        [Fact]
        public void AFrameThatCameTooSoon_IsSentAgain()
        {
            using var screen = new TouchedScreen(0, TouchOutput.NotReady, TouchOutput.NotReady, 0);
            Send(screen, this, Down(0, 1, 1), Up(0));
            Assert.Equal(new[] { "0 down 1,1", "0 up 1,1", "0 up 1,1", "0 up 1,1" }, Enumerable.Range(0, 4).Select(_ => screen.Raw()));
            Send(screen, this, Down(0, 2, 2));
            Assert.Equal("0 down 2,2", screen.Raw());
        }

        /// <summary>Windows is asked ten times. A frame it does not take then is
        /// given up, and the next touch is a new one.</summary>
        [Fact]
        public void AFrameWindowsNeverTakes_IsGivenUp()
        {
            using var screen = new TouchedScreen(Enumerable.Repeat(TouchOutput.NotReady, 10).Prepend(0).ToArray());
            Send(screen, this, Down(0, 1, 1), Move(0, 2, 2));
            Assert.Equal(Enumerable.Repeat("0 move 2,2", 10).Prepend("0 down 1,1").Append("0 cancel 2,2"), Enumerable.Range(0, 12).Select(_ => screen.Raw()));
            Send(screen, this, Down(0, 3, 3));
            Assert.Equal("0 down 3,3", screen.Raw());
        }

        /// <summary>A security prompt has the display, or a display changed and
        /// Windows ended every touch by itself. What was down is taken off, and
        /// a finger counts again once it comes down anew.</summary>
        [Fact]
        public void AfterARefusal_AFingerCountsFromItsNextDown()
        {
            using var screen = new TouchedScreen(0, 5);
            object phone = new(), tablet = new();
            screen.Open.Reset();
            Send(screen, phone, Down(0, 1, 1));
            Assert.Equal("0 down 1,1", screen.Next());
            // The second finger was never down for Windows, so only the first is taken off. What it did next is left out with it.
            Send(screen, tablet, Down(0, 2, 2));
            Send(screen, tablet, Up(0));
            screen.Open.Set();
            Assert.Equal("0 move 1,1 | 1 down 2,2", screen.Next());
            Assert.Equal("0 cancel 1,1", screen.Next());

            Send(screen, phone, Move(0, 9, 9), Up(0));
            Send(screen, tablet, Up(0));
            Send(screen, phone, Down(0, 3, 3));
            Assert.Equal("0 down 3,3", screen.Next());
        }

        // ─────────────────────────────────────────────
        //  What Windows gets
        // ─────────────────────────────────────────────

        /// <summary>The structure is laid out as winuser.h has it, by the
        /// offsets a C compiler gives for 64-bit Windows. One that is moved by a
        /// few bytes has the right size and touches nothing.</summary>
        [Fact]
        public void TheStructure_IsWindowsOwn()
        {
            static int At<T>(string field) => (int)Marshal.OffsetOf<T>(field);
            Assert.Equal((96, 144), (Marshal.SizeOf<TouchOutput.POINTER_INFO>(), Marshal.SizeOf<TouchOutput.POINTER_TOUCH_INFO>()));
            Assert.Equal((0, 4, 12, 16, 32, 64, 80, 88), (At<TouchOutput.POINTER_INFO>("pointerType"), At<TouchOutput.POINTER_INFO>("pointerId"),
                At<TouchOutput.POINTER_INFO>("pointerFlags"), At<TouchOutput.POINTER_INFO>("sourceDevice"), At<TouchOutput.POINTER_INFO>("pixelX"),
                At<TouchOutput.POINTER_INFO>("time"), At<TouchOutput.POINTER_INFO>("performanceCount"), At<TouchOutput.POINTER_INFO>("buttonChangeType")));
            Assert.Equal((96, 100, 104, 120, 136, 140), (At<TouchOutput.POINTER_TOUCH_INFO>("touchFlags"), At<TouchOutput.POINTER_TOUCH_INFO>("touchMask"),
                At<TouchOutput.POINTER_TOUCH_INFO>("left"), At<TouchOutput.POINTER_TOUCH_INFO>("rawLeft"), At<TouchOutput.POINTER_TOUCH_INFO>("orientation"),
                At<TouchOutput.POINTER_TOUCH_INFO>("pressure")));

            var made = TouchOutput.Contact(new TouchContact(3, TouchOutput.Down, -20, 40));
            Assert.Equal((2u, 3u, 0x10006u, -20, 40), (made.pointerInfo.pointerType, made.pointerInfo.pointerId, made.pointerInfo.pointerFlags,
                made.pointerInfo.pixelX, made.pointerInfo.pixelY));
            Assert.Equal((0u, 3u, -20, 40, -20, 40), (made.touchFlags, made.touchMask, made.left, made.top, made.right, made.bottom));
            // Everything Windows fills in by itself stays empty.
            Assert.Equal((0u, 0ul, 0u, (nint)0), (made.pointerInfo.time, made.pointerInfo.performanceCount, made.pointerInfo.frameId, made.pointerInfo.hwndTarget));
        }
    }

    /// <summary>PadForge knows the clicks Windows makes of its own touches: they
    /// are no input to map, pass Consume Mapped Inputs, and answer no question.
    /// The note of them is one for the whole program.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class OwnTouchTests : IDisposable
    {
        /// <summary>What Windows signs a click with that it made of a
        /// finger.</summary>
        private const uint Finger = 0xFF515780;
        private static readonly nint Signed = unchecked((nint)Finger);

        private long _now = Environment.TickCount64 - 600_000;

        public OwnTouchTests()
        {
            OwnTouch.ClockForTest = () => _now;
            OwnTouch.Up();
            _now += 60_000;
        }

        public void Dispose()
        {
            OwnTouch.Up();
            OwnTouch.ClockForTest = null;
            ProgramInputGate.InForceSeam = null;
            ProgramInputGate.ExtraInfoSeam = null;
        }

        /// <summary>From before Windows gets the first frame until the last
        /// finger went up, and a little longer. Here Windows gets
        /// nothing.</summary>
        [Fact]
        public void ATouch_IsNotedWhileItLasts()
        {
            var touches = new TouchOutput();
            bool IsDown() => OwnTouch.Within(-1);
            Assert.False(OwnTouch.Within(50_000));
            touches.Send(this, new[] { new PlayTouch(0, PlayTouchPhase.Down, 0, 0), new PlayTouch(1, PlayTouchPhase.Down, 0, 0) });
            Assert.True(SpinWait.SpinUntil(IsDown, 20_000));
            touches.Send(this, new[] { new PlayTouch(0, PlayTouchPhase.Up, 0, 0) });
            Thread.Sleep(2 * TouchOutput.RepeatMs);
            Assert.True(IsDown());
            touches.LetGo(this);
            Assert.True(SpinWait.SpinUntil(() => !IsDown(), 20_000));
            Assert.True(OwnTouch.Made(Finger));
            _now += 150;
            Assert.True(OwnTouch.Made(Finger));
            _now += 1;
            Assert.False(OwnTouch.Made(Finger));
        }

        private static bool[] Hooked()
        {
            var buttons = new bool[5];
            InputHookManager.MergeHookedMouseState(buttons, buttons.Length);
            return buttons;
        }

        /// <summary>The user mapped the left button and consumes it. A click
        /// made of PadForge's own touch passes the hook all the same, its up
        /// too when that comes late. A finger on this PC's own screen is
        /// input.</summary>
        [Fact]
        public void TheMouseHook_PassesAClickOfPadForgesTouch()
        {
            var hooks = new InputHookManager();
            hooks.SetSuppressedMouseButtons(new HashSet<int> { 0 });
            bool paused = InputHookManager.ConsumePaused;
            InputHookManager.ConsumePaused = false; // as while the engine evaluates
            try
            {
                OwnTouch.Down();
                Assert.False(InputHookManager.HandleMouseButton(0, true, Signed, 0));
                Assert.False(Hooked()[0]);
                OwnTouch.Up();
                _now += 500;
                Assert.False(InputHookManager.HandleMouseButton(0, false, Signed, 0));

                Assert.True(InputHookManager.HandleMouseButton(0, true, Signed, 0));
                Assert.True(Hooked()[0]);
                Assert.True(InputHookManager.HandleMouseButton(0, false, Signed, 0));
                Assert.False(Hooked()[0]);

                // The user's own mouse, while a device touches.
                OwnTouch.Down();
                Assert.True(InputHookManager.HandleMouseButton(0, true, 0, 0));
                Assert.True(InputHookManager.HandleMouseButton(0, false, 0, 0));
            }
            finally
            {
                hooks.SetSuppressedMouseButtons(new HashSet<int>());
                InputHookManager.ConsumePaused = paused;
            }
        }

        // A mouse handle of these tests' own.
        private static readonly IntPtr Mouse = new(0x0A0D1223);

        /// <summary>The merged mouse does not read PadForge's own touch
        /// back.</summary>
        [Fact]
        public void TheRawReader_LeavesPadForgesTouchOut()
        {
            const ushort LeftDown = 0x0001, LeftUp = 0x0002;
            bool Left()
            {
                var buttons = new bool[5];
                RawInputListener.GetMouseButtons(Mouse, buttons);
                return buttons[0];
            }
            try
            {
                OwnTouch.Down();
                RawInputListener.ApplyMouseRecord(Mouse, 0, LeftDown, 0, 5, 7, Finger);
                Assert.False(Left());
                RawInputListener.ConsumeMouseDelta(Mouse, out int dx, out int dy);
                Assert.Equal((0, 0), (dx, dy));

                OwnTouch.Up();
                _now += 151;
                RawInputListener.ApplyMouseRecord(Mouse, 0, LeftDown, 0, 5, 7, Finger);
                Assert.True(Left());
            }
            finally
            {
                RawInputListener.ApplyMouseRecord(Mouse, 0, LeftUp, 0, 0, 0, 0);
                RawInputListener.ConsumeMouseDelta(RawInputListener.AggregateMouseHandle, out _, out _);
            }
        }

        /// <summary>Windows refused a touch, so nothing of PadForge's is on the
        /// screen. Otherwise the user's own finger could answer nothing until a
        /// device touches again.</summary>
        [Fact]
        public void ATouchThatWindowsRefuses_IsOver()
        {
            var down = new[] { new TouchContact(0, TouchOutput.Down, 1, 1) };
            Assert.Equal(0, TouchOutput.Noted(down, _ => 0));
            Assert.True(OwnTouch.Within(-1));
            Assert.Equal(5, TouchOutput.Noted(down, _ => 5));
            Assert.False(OwnTouch.Within(-1));
        }

        /// <summary>WPF makes the click of a touch by itself, and Windows'
        /// signature is not on it. The stylus device in the event tells a
        /// button that gives a right.</summary>
        [Fact]
        public void AButtonThatGivesARight_KnowsTheClickOfATouch() => AutomationHardeningTests.OnSta(() =>
        {
            ProgramInputGate.InForceSeam = () => false;
            ProgramInputGate.ExtraInfoSeam = () => 0;
            var button = new System.Windows.Controls.Button();
            OwnOutputGuard.SetRefuses(button, true);
            bool Taken(StylusDevice finger)
            {
                var press = new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, MouseButton.Left, finger)
                { RoutedEvent = System.Windows.UIElement.PreviewMouseDownEvent };
                button.RaiseEvent(press);
                return press.Handled;
            }
            // Only WPF can make a real one, and the button asks no more than whether there is one.
            var finger = (StylusDevice)RuntimeHelpers.GetUninitializedObject(typeof(StylusDevice));

            Assert.False(Taken(finger));
            OwnTouch.Down();
            Assert.True(Taken(finger));
            Assert.False(Taken(null));
        });

        /// <summary>A device that touches this PC cannot give itself a right.
        /// WPF can raise a click seconds after the touch, with the signature or
        /// with a stylus device alone. The user's own mouse answers
        /// meanwhile, and a finger does as soon as no device touched for a
        /// while.</summary>
        [Fact]
        public void ADevicesTouch_AnswersNoQuestion()
        {
            nint extra = 0;
            ProgramInputGate.InForceSeam = () => false;
            ProgramInputGate.ExtraInfoSeam = () => extra;
            Assert.False(ProgramInputGate.RefusesOwnOutputNow(touched: true));
            extra = Signed;
            Assert.False(ProgramInputGate.RefusesOwnOutputNow());

            OwnTouch.Down();
            Assert.True(ProgramInputGate.RefusesOwnOutputNow());
            OwnTouch.Up();
            _now += 3000;
            Assert.True(ProgramInputGate.RefusesOwnOutputNow());
            extra = 0;
            Assert.True(ProgramInputGate.RefusesOwnOutputNow(touched: true));
            Assert.False(ProgramInputGate.RefusesOwnOutputNow());
            _now += 1;
            Assert.False(ProgramInputGate.RefusesOwnOutputNow(touched: true));
        }
    }
}
