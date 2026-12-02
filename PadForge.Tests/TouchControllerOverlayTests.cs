using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Common.TouchController;
using PadForge.Engine;
using PadForge.Services;
using PadForge.Services.TouchController;
using Xunit;
using static PadForge.Services.TouchController.OverlayNative;

namespace PadForge.Tests
{
    /// <summary>
    /// The Touch Controller's windows (#599), driven through their window
    /// procedure on their own thread with synthetic pointer messages, as
    /// Windows dispatches them: GetPointerInfo's reading comes from the
    /// host's seam. Every window lies off every monitor in the test host
    /// (TouchControllerWindowsOffLimits), and no input of any kind is put
    /// into the desktop.
    /// </summary>
    public sealed class TouchControllerOverlayTests : IDisposable
    {
        private readonly List<TouchControllerOverlay> _hosts = new();
        private readonly Dictionary<uint, PointerReading> _pointers = new();
        private readonly Commands _commands = new();
        private long _now = 1_000_000;
        private bool _covered;
        private bool _otherPlays;

        private static readonly IntPtr Confident = new(7);

        // The pointer flags (Pointer Flags) a synthetic reading carries that
        // the windows do not read.
        internal const uint POINTER_FLAG_INCONTACT = 0x00000004;
        internal const uint POINTER_FLAG_UP = 0x00040000;

        private sealed class Commands : ITouchControllerCommands
        {
            internal readonly List<string> Calls = new();
            public void HideToGrip() => Add("HideToGrip");
            public void ShowFromGrip() => Add("ShowFromGrip");
            public void Arrange() => Add("Arrange");
            public void SwitchPad(int step) => Add("SwitchPad " + step);
            public void HoldHidden(int version, bool held) => Add($"HoldHidden {version} {held}");
            public void ReportExclusiveFullScreen(int version, bool covered) => Add($"Exclusive {version} {covered}");
            public void ReportDisplayChanged() => Add("DisplayChanged");
            private void Add(string call) { lock (Calls) Calls.Add(call); }
            internal string[] Taken() { lock (Calls) return Calls.ToArray(); }
        }

        private readonly record struct PointerReading(int X, int Y, uint Flags, IntPtr Source);

        private TouchControllerOverlay NewHost(bool noFrameTimer = false)
        {
            var host = new TouchControllerOverlay(() => null)
            {
                ClockForTest = () => _now,
                CoveredForTest = () => _covered,
                RefreshForTest = () => 60,
                NoFrameTimerForTest = noFrameTimer,
            };
            host.PointerSeam = id => _pointers.TryGetValue(id, out var p)
                ? new TouchControllerOverlay.PointerReading(p.X, p.Y, p.Flags, p.Source) : null;
            host.Attach(_commands);
            _hosts.Add(host);
            return host;
        }

        public void Dispose()
        {
            foreach (var host in _hosts) host.CloseForTest();
        }

        internal static TouchControllerLook Look(double opacity = 0.7, int fadeIdle = 0, bool fadeOther = false, double size = 1,
            bool slide = true, bool sound = false, bool rumble = false, bool hide = false)
            => new(opacity, fadeIdle, fadeOther, size, TouchControllerLabels.AsWritten, TouchControllerNewStick.Floating, 8,
                slide, sound, rumble, "", hide);

        private TouchControllerShow ShowOf(TouchControllerPad pad, TouchControllerDevice device, TouchControllerLook look = null,
            int width = 1920, int height = 1080, int left = 0, int top = 0, bool hidden = false, int version = 1)
        {
            look ??= Look();
            var scene = TouchControllerRendererTests.SceneOf(pad, width, height, look.Size);
            return new TouchControllerShow(pad, scene, look, new TouchControllerDisplay("", left, top, width, height),
                device, () => _otherPlays, hidden, version);
        }

        private static TouchControllerDevice DeviceOf(TouchControllerPad pad)
        {
            var device = new TouchControllerDevice();
            device.SetSurface(TouchControllerPadSurface.Of(pad));
            return device;
        }

        private static IntPtr W(uint id) => (IntPtr)id;

        /// <summary>A pointer at (x, y) of the scene, as GetPointerInfo
        /// gives it: screen pixels from the host's origin.</summary>
        private void Pointer(TouchControllerOverlay host, uint id, double x, double y, uint flags = POINTER_FLAG_CONFIDENCE | POINTER_FLAG_INCONTACT, IntPtr? source = null)
        {
            var (ox, oy) = host.Origin;
            _pointers[id] = new PointerReading(ox + (int)Math.Floor(x), oy + (int)Math.Floor(y), flags, source ?? Confident);
        }

        private void Down(TouchControllerOverlay host, IntPtr hwnd, uint id, double x, double y, uint flags = POINTER_FLAG_CONFIDENCE | POINTER_FLAG_INCONTACT, IntPtr? source = null)
        {
            Pointer(host, id, x, y, flags, source);
            Assert.Equal(IntPtr.Zero, host.SendForTest(hwnd, WM_POINTERDOWN, W(id), IntPtr.Zero));
        }

        private void Move(TouchControllerOverlay host, IntPtr hwnd, uint id, double x, double y, uint flags = POINTER_FLAG_CONFIDENCE | POINTER_FLAG_INCONTACT, IntPtr? source = null)
        {
            Pointer(host, id, x, y, flags, source);
            Assert.Equal(IntPtr.Zero, host.SendForTest(hwnd, WM_POINTERUPDATE, W(id), IntPtr.Zero));
        }

        private void Up(TouchControllerOverlay host, IntPtr hwnd, uint id)
        {
            var p = _pointers[id];
            _pointers[id] = p with { Flags = (p.Flags & ~POINTER_FLAG_INCONTACT) | POINTER_FLAG_UP };
            Assert.Equal(IntPtr.Zero, host.SendForTest(hwnd, WM_POINTERUP, W(id), IntPtr.Zero));
        }

        private static (string Kind, PadPixelRect Place, IntPtr Hwnd, bool Shown, int[] Controls) WindowOf(TouchControllerOverlay host, int control)
            => host.WindowsForTest().First(w => w.Kind == "Cluster" && w.Controls.Contains(control));

        private static (string Kind, PadPixelRect Place, IntPtr Hwnd, bool Shown, int[] Controls) Grip(TouchControllerOverlay host)
            => host.WindowsForTest().Single(w => w.Kind == "Grip");

        private (TouchControllerOverlay Host, TouchControllerShow Show, TouchControllerDevice Device) Up(TouchControllerPad pad, TouchControllerLook look = null,
            bool noFrameTimer = false)
        {
            var host = NewHost(noFrameTimer);
            var device = DeviceOf(pad);
            var show = ShowOf(pad, device, look);
            host.Show(show);
            host.FlushForTest();
            return (host, show, device);
        }

        private static (double X, double Y) Middle(PadScene scene, int i) => TouchPlayTests.Middle(scene, i);

        // ── Windows ──

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowFeedbackSetting(IntPtr hwnd, int feedback, uint flags, ref uint size, out int config);

        [Fact]
        public void APad_IsOneWindowPerCluster_AndAGrip_EveryOneOffEveryMonitorInTheTestHost()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, _) = Up(pad);
            var windows = host.WindowsForTest();
            var clusters = show.Scene.ClusterWindows();
            Assert.Equal(clusters.Count, windows.Count(w => w.Kind == "Cluster"));
            Assert.Single(windows, w => w.Kind == "Grip");
            foreach (var w in windows)
            {
                Assert.True(w.Shown);
                Assert.True(GetWindowRect(w.Hwnd, out var r));
                Assert.Equal(TouchControllerOverlay.OffMonitor + w.Place.X, r.Left);
                Assert.Equal(TouchControllerOverlay.OffMonitor + w.Place.Y, r.Top);
                Assert.Equal(w.Place.W, r.Right - r.Left);
                Assert.Equal(IntPtr.Zero, MonitorFromRect(ref r, 0 /* MONITOR_DEFAULTTONULL */));
            }
            Assert.Equal(clusters.Select(c => c.Place), windows.Where(w => w.Kind == "Cluster").Select(w => w.Place));
        }

        [Fact]
        public void EveryWindow_IsLayeredTopmostNoActivateAndATool_NeverTransparent_AndAnswersWithoutTakingTheFocus()
        {
            var (host, _, _) = Up(TouchPlayTests.Gamepad());
            foreach (var w in host.WindowsForTest())
            {
                int ex = GetWindowLong(w.Hwnd, -20);
                Assert.Equal(WS_EX_LAYERED, ex & WS_EX_LAYERED);
                Assert.Equal(WS_EX_TOPMOST, ex & WS_EX_TOPMOST);
                Assert.Equal(WS_EX_NOACTIVATE, ex & WS_EX_NOACTIVATE);
                Assert.Equal(WS_EX_TOOLWINDOW, ex & WS_EX_TOOLWINDOW);
                Assert.Equal(0, ex & 0x20 /* WS_EX_TRANSPARENT */);
                Assert.Equal((IntPtr)MA_NOACTIVATE, host.SendForTest(w.Hwnd, WM_MOUSEACTIVATE, IntPtr.Zero, IntPtr.Zero));
                Assert.Equal((IntPtr)PA_NOACTIVATE, host.SendForTest(w.Hwnd, WM_POINTERACTIVATE, W(5), IntPtr.Zero));
                Assert.Equal((IntPtr)TabletFlags, host.SendForTest(w.Hwnd, WM_TABLET_QUERYSYSTEMGESTURESTATUS, IntPtr.Zero, IntPtr.Zero));
                foreach (uint msg in new[] { WM_POINTERENTER, WM_POINTERLEAVE, WM_POINTERWHEEL, WM_POINTERHWHEEL, WM_POINTERCAPTURECHANGED })
                    Assert.Equal(IntPtr.Zero, host.SendForTest(w.Hwnd, msg, W(5), IntPtr.Zero));
            }
            // Press and hold, tap feedback, touch visuals and flicks, as WPF
            // turns them off for an element.
            Assert.Equal(0x00010209, TabletFlags);
        }

        [Fact]
        public void EveryWindow_HasTheTouchFeedbackOff_AsWindowsReadsItBack()
        {
            var (host, _, _) = Up(TouchPlayTests.Gamepad());
            var windows = host.WindowsForTest();
            Assert.NotEmpty(windows);
            foreach (var w in windows)
                foreach (int feedback in TouchFeedbackKinds)
                {
                    uint size = sizeof(int);
                    Assert.True(GetWindowFeedbackSetting(w.Hwnd, feedback, 0, ref size, out int on), "feedback " + feedback + " is not set");
                    Assert.Equal(0, on);
                }
        }

        [Fact]
        public void EveryWindow_IsPutOnTheScreen_WholeAndInParts()
        {
            var pad = TouchPlayTests.Gamepad();
            var host = NewHost();
            var parts = new List<(string Kind, PadPixelRect Part, bool Taken)>();
            host.PresentedForTest = (k, p, ok) => { lock (parts) parts.Add((k, p, ok)); };
            var device = DeviceOf(pad);
            var show = ShowOf(pad, device);
            host.Show(show);
            host.FlushForTest();
            Assert.Contains(parts, p => p.Kind == "Cluster");
            Assert.Contains(parts, p => p.Kind == "Grip");
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, w.Hwnd, 1, ax, ay);
            var part = parts[^1];
            Assert.True(part.Part.W < w.Place.W || part.Part.H < w.Place.H, "the press did not draw a part");
            Assert.All(parts, p => Assert.True(p.Taken, p.Kind + " " + p.Part + " was not taken by UpdateLayeredWindowIndirect"));
        }

        [Fact]
        public void HideFromRecordings_LeavesEveryWindowOutOfCaptures()
        {
            var (host, show, device) = Up(TouchPlayTests.Gamepad(), Look(hide: true));
            foreach (var w in host.WindowsForTest())
            {
                Assert.True(GetWindowDisplayAffinity(w.Hwnd, out uint affinity));
                Assert.Equal(WDA_EXCLUDEFROMCAPTURE, affinity);
            }
            host.Update(ShowOf(show.Pad, device, Look(hide: false)));
            foreach (var w in host.WindowsForTest())
            {
                Assert.True(GetWindowDisplayAffinity(w.Hwnd, out uint affinity));
                Assert.Equal(WDA_NONE, affinity);
            }
        }

        [Fact]
        public void ThePointerInfo_IsMarshaledAtWinusersSize()
            => Assert.Equal(IntPtr.Size == 8 ? 96 : 88, Marshal.SizeOf<POINTER_INFO>());

        // ── Touches through the window procedure ──

        [Fact]
        public void APointerOnAButton_PressesIt_AndItsUpLetsItGo()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (x, y) = Middle(show.Scene, a);
            Down(host, w.Hwnd, 11, x, y);
            Assert.True(device.PublishedForTest.Buttons[0]);
            Assert.True(host.LooksForTest()[a].Pressed);
            Up(host, w.Hwnd, 11);
            Assert.False(device.PublishedForTest.Buttons[0]);
        }

        [Fact]
        public void TwoPointersPressedTogether_BothLand()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            int lb = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 4);
            var (ax, ay) = Middle(show.Scene, a);
            var (lx, ly) = Middle(show.Scene, lb);
            Down(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            Down(host, WindowOf(host, lb).Hwnd, 2, lx, ly);
            Assert.True(device.PublishedForTest.Buttons[0]);
            Assert.True(device.PublishedForTest.Buttons[4]);
        }

        [Fact]
        public void SlideBetweenButtons_CrossesFromOneWindowsButtonToAnothers()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            int b = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 1);
            var wa = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            var (bx, by) = Middle(show.Scene, b);
            Down(host, wa.Hwnd, 3, ax, ay);
            // The pointer stays captured to the window it landed on.
            Move(host, wa.Hwnd, 3, bx, by);
            Assert.False(device.PublishedForTest.Buttons[0]);
            Assert.True(device.PublishedForTest.Buttons[1]);
        }

        [Fact]
        public void APalm_IsDropped_AndAContactThatLosesConfidenceLetsGo()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            int b = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 1);
            var (ax, ay) = Middle(show.Scene, a);
            var (bx, by) = Middle(show.Scene, b);
            // The screen marks its intended contacts.
            Down(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            Up(host, WindowOf(host, a).Hwnd, 1);
            // A contact it does not mark is a palm: nothing is pressed.
            Down(host, WindowOf(host, b).Hwnd, 2, bx, by, POINTER_FLAG_INCONTACT);
            Assert.False(device.PublishedForTest.Buttons[1]);
            // One that loses the mark while held lets go.
            Down(host, WindowOf(host, a).Hwnd, 3, ax, ay);
            Assert.True(device.PublishedForTest.Buttons[0]);
            Move(host, WindowOf(host, a).Hwnd, 3, ax, ay, POINTER_FLAG_INCONTACT);
            Assert.False(device.PublishedForTest.Buttons[0]);
        }

        [Fact]
        public void AScreenThatNeverMarksConfidence_KeepsEveryContact()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, WindowOf(host, a).Hwnd, 1, ax, ay, POINTER_FLAG_INCONTACT, new IntPtr(99));
            Assert.True(device.PublishedForTest.Buttons[0]);
        }

        [Fact]
        public void ALostCapture_OrACanceledPointer_LetsGo()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, w.Hwnd, 1, ax, ay);
            Assert.Equal(IntPtr.Zero, host.SendForTest(w.Hwnd, WM_POINTERCAPTURECHANGED, W(1), IntPtr.Zero));
            Assert.False(device.PublishedForTest.Buttons[0]);
            Down(host, w.Hwnd, 2, ax, ay);
            Move(host, w.Hwnd, 2, ax, ay, POINTER_FLAG_CONFIDENCE | POINTER_FLAG_CANCELED);
            Assert.False(device.PublishedForTest.Buttons[0]);
        }

        [Fact]
        public void APointerWindowsCannotRead_OnItsUp_LetsGo()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, w.Hwnd, 1, ax, ay);
            _pointers.Remove(1);
            Assert.Equal(IntPtr.Zero, host.SendForTest(w.Hwnd, WM_POINTERUP, W(1), IntPtr.Zero));
            Assert.False(device.PublishedForTest.Buttons[0]);
        }

        [Fact]
        public void TheMouse_PlaysAsOnePointer()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            var at = (IntPtr)((((int)ay - w.Place.Y) << 16) | (((int)ax - w.Place.X) & 0xFFFF));
            host.SendForTest(w.Hwnd, WM_LBUTTONDOWN, (IntPtr)1, at);
            Assert.True(device.PublishedForTest.Buttons[0]);
            host.SendForTest(w.Hwnd, WM_LBUTTONUP, IntPtr.Zero, at);
            Assert.False(device.PublishedForTest.Buttons[0]);
        }

        [Fact]
        public void APointerMessageForAWindowAlreadyLetGo_IsAnswered_AndPressesNothing()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var old = WindowOf(host, a).Hwnd;
            var (ax, ay) = Middle(show.Scene, a);
            // A Show replaces the windows; a message queued for the old ones
            // runs after it.
            host.Show(ShowOf(pad, device, version: 2));
            Pointer(host, 1, ax, ay);
            foreach (uint msg in new[] { WM_POINTERDOWN, WM_POINTERUPDATE, WM_POINTERUP, WM_POINTERCAPTURECHANGED })
                Assert.Equal(IntPtr.Zero, host.SendForTest(old, msg, W(1), IntPtr.Zero));
            Assert.False(device.PublishedForTest.Buttons[0]);
            Assert.False(IsWindow(old));
        }

        [Fact]
        public void AMousePressOnAWindowThatGoes_IsLetGo_AndTheMousePlaysAgainAfter()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(show.Scene, a);
            IntPtr At(PadPixelRect place) => (IntPtr)((((int)ay - place.Y) << 16) | (((int)ax - place.X) & 0xFFFF));
            var w = WindowOf(host, a);
            host.SendForTest(w.Hwnd, WM_LBUTTONDOWN, (IntPtr)1, At(w.Place));
            Assert.True(device.PublishedForTest.Buttons[0]);
            host.Update(ShowOf(pad, device, hidden: true));
            host.Update(ShowOf(pad, device));
            host.FlushForTest();
            Assert.False(device.PublishedForTest.Buttons[0]);
            var again = WindowOf(host, a);
            // The press went with its window: a move presses nothing.
            host.SendForTest(again.Hwnd, WM_MOUSEMOVE, (IntPtr)1, At(again.Place));
            Assert.False(device.PublishedForTest.Buttons[0]);
            host.SendForTest(again.Hwnd, WM_LBUTTONDOWN, (IntPtr)1, At(again.Place));
            Assert.True(device.PublishedForTest.Buttons[0]);
            host.SendForTest(again.Hwnd, WM_LBUTTONUP, IntPtr.Zero, At(again.Place));
            Assert.False(device.PublishedForTest.Buttons[0]);
        }

        [Fact]
        public void ShowUpdateAndTakeDown_RunInTheOrderPosted_BetweenPointerMessages()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            // Posted together from the interface's thread: each runs whole,
            // in order, and the last one stands.
            host.Update(ShowOf(pad, device, Look(opacity: 0.3)));
            host.TakeDown();
            host.Show(ShowOf(pad, device, version: 2));
            host.FlushForTest();
            Assert.False(device.PublishedForTest.Buttons[0]);
            var windows = host.WindowsForTest();
            Assert.Equal(show.Scene.ClusterWindows().Count + 1, windows.Count);
            Down(host, WindowOf(host, a).Hwnd, 2, ax, ay);
            Assert.True(device.PublishedForTest.Buttons[0]);
            host.TakeDown();
            host.FlushForTest();
            Assert.False(device.PublishedForTest.Buttons[0]);
            Assert.Empty(host.WindowsForTest());
        }

        // ── One present a refresh ──

        [Fact]
        public void ADragOf240Reports_DrawsOnceAFrame_WritesEveryReport_AndDrawsTheLastState()
        {
            var pad = TouchPlayTests.Gamepad("fixed");
            var (host, show, device) = Up(pad);
            int stick = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Stick);
            var w = WindowOf(host, stick);
            var r = show.Scene.Rect(stick);
            var (sx, sy) = Middle(show.Scene, stick);
            double half = Math.Min(r.W, r.H) / 2;
            var presents = new List<long>();
            host.PresentedForTest = (k, _, ok) => { if (k == "Cluster") lock (presents) presents.Add(_now); };
            Down(host, w.Hwnd, 1, sx - half, sy);
            int axis = show.Scene.Control(stick).Code;
            long start = _now;
            int last = device.PublishedForTest.Axis[axis];
            for (int m = 1; m <= 240; m++)
            {
                _now = start + (long)Math.Round(m * 1000.0 / 240);
                // Across the stick, left to right, a little further each report.
                Move(host, w.Hwnd, 1, sx - half + 2 * half * m / 240.0, sy);
                int now = device.PublishedForTest.Axis[axis];
                Assert.True(now > last, "report " + m + " did not reach the device");
                last = now;
                host.TickForTest();
            }
            _now += 17;
            host.TickForTest();
            // At most one present a refresh of a 60 Hz display, the first at
            // the press, and none two closer than a refresh.
            Assert.InRange(presents.Count, 2, 62);
            for (int k = 1; k < presents.Count; k++)
                Assert.True(presents[k] - presents[k - 1] >= 16, $"two presents {presents[k] - presents[k - 1]} ms apart");
            // The last report is what the screen shows.
            double knob = host.LooksForTest()[stick].KnobX;
            Assert.InRange(knob, 0.99, 1);
            Assert.Equal((int)Math.Round((knob * 0.5 + 0.5) * 65535), last);
            Assert.Equal(long.MinValue, host.FrameDueForTest());
        }

        /// <summary>A thumb pushed up takes the stick's Y axis below its
        /// middle, as a physical pad's Left Y reads up.</summary>
        [Fact]
        public void AStickPushedUp_ReadsBelowItsMiddleOnItsYAxis()
        {
            var pad = TouchPlayTests.Gamepad("fixed");
            var (host, show, device) = Up(pad);
            int stick = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Stick);
            var w = WindowOf(host, stick);
            var r = show.Scene.Rect(stick);
            var (sx, sy) = Middle(show.Scene, stick);
            double half = Math.Min(r.W, r.H) / 2;
            int y = show.Scene.Control(stick).Code + 1;
            Down(host, w.Hwnd, 1, sx, sy);
            Move(host, w.Hwnd, 1, sx, sy - half);
            Assert.True(device.PublishedForTest.Axis[y] < TouchControllerDevice.AxisMiddle / 4, "up read " + device.PublishedForTest.Axis[y]);
            Move(host, w.Hwnd, 1, sx, sy + half);
            Assert.True(device.PublishedForTest.Axis[y] > TouchControllerDevice.AxisMiddle * 7 / 4, "down read " + device.PublishedForTest.Axis[y]);
        }

        [Fact]
        public void APressBetweenFrames_ShowsOnTheNextFrame()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            var presents = new List<long>();
            host.PresentedForTest = (k, _, ok) => { if (k == "Cluster") lock (presents) presents.Add(_now); };
            Down(host, w.Hwnd, 1, ax, ay);
            Assert.Single(presents);
            // Released 5 ms later: the device lets go at once, the screen at
            // the next refresh.
            _now += 5;
            Up(host, w.Hwnd, 1);
            Assert.False(device.PublishedForTest.Buttons[0]);
            Assert.Single(presents);
            Assert.False(host.LooksForTest()[a].Pressed);
            long due = host.FrameDueForTest();
            Assert.Equal(_now - 5 + 17, due);
            // The frame waits on the loop's frame timer: SetTimer keeps only
            // the once-a-second look.
            Assert.True(host.ArmedForTest() > due);
            _now = due;
            host.TickForTest();
            Assert.Equal(2, presents.Count);
            Assert.Equal(long.MinValue, host.FrameDueForTest());
        }

        [Fact]
        public void TakingThePadDown_FreesTheTouchThreadsDrawingMemory()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, _) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            // A press draws the button's part: the part buffer and the hit
            // marks are made, besides the windows' targets.
            Down(host, w.Hwnd, 1, ax, ay);
            var before = host.DrawingKeptForTest();
            Assert.True(before.RendererTargets > 0);
            Assert.True(before.Marks);
            Assert.True(before.ArtTargets > 0);
            Assert.True(before.PartBytes > 0);
            host.TakeDown();
            Assert.Equal((0, false, 0, 0), host.DrawingKeptForTest());
        }

        [Fact]
        public void WithNoFrameTimer_AWaitingFrameIsDrawnAtItsDeadline()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, _) = Up(pad, noFrameTimer: true);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            var presents = new List<long>();
            host.PresentedForTest = (k, _, ok) => { if (k == "Cluster") lock (presents) presents.Add(_now); };
            Down(host, w.Hwnd, 1, ax, ay);
            _now += 5;
            Up(host, w.Hwnd, 1);
            Assert.Single(presents);
            // The loop waits only in GetMessage: the frame's deadline is the
            // window timer's.
            long due = host.FrameDueForTest();
            Assert.Equal(_now - 5 + 17, due);
            Assert.Equal(due, host.ArmedForTest());
            _now = due;
            host.TickForTest();
            Assert.Equal(2, presents.Count);
            Assert.Equal(long.MinValue, host.FrameDueForTest());
        }

        /// <summary>SetProp's page: a property a window was given is removed
        /// before the window is destroyed.</summary>
        [Fact]
        public void EveryWindowProperty_IsRemovedBeforeItsWindowIsDestroyed()
        {
            string text = ExtrasPageTests.RepoText("PadForge.App", "Services", "TouchController", "Overlay", "TouchControllerOverlay.cs");
            Assert.Equal(1, text.Split("SetProp(hwnd, TabletPenServiceProperty,").Length - 1);
            int remove = text.IndexOf("RemoveProp(w.Hwnd, TabletPenServiceProperty);", StringComparison.Ordinal);
            int destroy = text.IndexOf("DestroyWindow(w.Hwnd);", StringComparison.Ordinal);
            Assert.True(remove >= 0 && destroy > remove);
        }

        /// <summary>The thread publishes its window with a full fence, so its
        /// read of the queue cannot pass the publication.</summary>
        [Fact]
        public void TheThreadsWindow_IsPublishedWithAFullFence()
        {
            string text = ExtrasPageTests.RepoText("PadForge.App", "Services", "TouchController", "Overlay", "TouchControllerOverlay.cs");
            int publish = text.IndexOf("Interlocked.Exchange(ref _control, hwnd);", StringComparison.Ordinal);
            Assert.True(publish >= 0);
            Assert.DoesNotContain("Volatile.Write(ref _control", text);
        }

        [Fact]
        public void AnIdlePad_SchedulesNothingButItsOnceASecondLook()
        {
            var (host, show, _) = Up(TouchPlayTests.Gamepad());
            // The Show's own look at exclusive full screen ran at _now.
            Assert.Equal(_now + TouchControllerOverlay.TendMs, host.ArmedForTest());
            Assert.Equal(long.MinValue, host.FrameDueForTest());
            _now += TouchControllerOverlay.TendMs;
            host.TickForTest();
            Assert.Equal(_now + TouchControllerOverlay.TendMs, host.ArmedForTest());
            host.TakeDown();
            host.FlushForTest();
            Assert.Equal(long.MinValue, host.ArmedForTest());
        }

        [Fact]
        public void ANewRefreshRate_IsTakenAtADisplayChange()
        {
            int hz = 60;
            var pad = TouchPlayTests.Gamepad();
            var host = NewHost();
            host.RefreshForTest = () => hz;
            var device = DeviceOf(pad);
            var show = ShowOf(pad, device);
            host.Show(show);
            host.FlushForTest();
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, w.Hwnd, 1, ax, ay);
            _now += 2;
            Up(host, w.Hwnd, 1);
            Assert.Equal(_now - 2 + 17, host.FrameDueForTest());
            _now += 20;
            host.TickForTest();
            hz = 50;
            host.SendForTest(w.Hwnd, WM_DISPLAYCHANGE, IntPtr.Zero, IntPtr.Zero);
            _now += TouchControllerOverlay.DisplaySettleMs;
            host.TickForTest();
            Down(host, w.Hwnd, 2, ax, ay);
            _now += 2;
            Up(host, w.Hwnd, 2);
            Assert.Equal(_now - 2 + 20, host.FrameDueForTest());
        }

        /// <summary>The pad is drawn at its display's refresh rate up to 60
        /// frames a second: a 240 Hz display draws at most 60 a second, a
        /// 50 Hz one at most 50, while a stick dragged at 240 reports a
        /// second writes the device on every report.</summary>
        [Theory]
        [InlineData(240, 60)]
        [InlineData(144, 60)]
        [InlineData(60, 60)]
        [InlineData(50, 50)]
        public void ThePad_IsDrawnAtItsDisplaysRate_AtMost60FramesASecond(int hz, int most)
        {
            Assert.Equal(60, TouchControllerOverlay.MostFramesPerSecond);
            var pad = TouchPlayTests.Gamepad("fixed");
            var host = NewHost();
            host.RefreshForTest = () => hz;
            var device = DeviceOf(pad);
            var show = ShowOf(pad, device);
            host.Show(show);
            host.FlushForTest();
            Assert.Equal(most, host.FramesPerSecondOf(show.Display));
            int stick = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Stick);
            var w = WindowOf(host, stick);
            var r = show.Scene.Rect(stick);
            var (sx, sy) = Middle(show.Scene, stick);
            double half = Math.Min(r.W, r.H) / 2;
            var presents = new List<long>();
            host.PresentedForTest = (k, _, ok) => { if (k == "Cluster") lock (presents) presents.Add(_now); };
            Down(host, w.Hwnd, 1, sx - half, sy);
            int axis = show.Scene.Control(stick).Code;
            long start = _now;
            int last = device.PublishedForTest.Axis[axis];
            for (int m = 1; m <= 240; m++)
            {
                _now = start + (long)Math.Round(m * 1000.0 / 240);
                Move(host, w.Hwnd, 1, sx - half + 2 * half * m / 240.0, sy);
                int now = device.PublishedForTest.Axis[axis];
                Assert.True(now > last, "report " + m + " did not reach the device");
                last = now;
                host.TickForTest();
            }
            // One second of reports: the press's present and at most one a
            // frame after it, none two closer than a frame.
            Assert.InRange(presents.Count, 2, most + 1);
            Assert.True(presents.Count >= most * 3 / 4, $"{presents.Count} presents in a second at {most} frames a second");
            for (int k = 1; k < presents.Count; k++)
                Assert.True(presents[k] - presents[k - 1] >= 1000 / most, $"two presents {presents[k] - presents[k - 1]} ms apart");
        }

        [Fact]
        public void TheFramesClock_MovesInMilliseconds_FinerThanAFrame()
        {
            var host = new TouchControllerOverlay(() => null);
            _hosts.Add(host);
            // The window is timed around both reads, so the bound grows when a
            // busy PC runs the thread late: a full suite on every core once took
            // 19 ms over this 2.5 ms spin. A clock in TickCount64's 15.6 ms steps
            // still fails whenever the thread runs on time, since across the
            // spin it reads 0 or a whole step the timed window does not hold.
            var window = System.Diagnostics.Stopwatch.StartNew();
            long first = host.NowForTest;
            var spin = System.Diagnostics.Stopwatch.StartNew();
            while (spin.Elapsed.TotalMilliseconds < 2.5) { }
            long second = host.NowForTest;
            long held = (long)Math.Ceiling(window.Elapsed.TotalMilliseconds);
            Assert.InRange(second - first, 2, held + 1);
        }

        /// <summary>A release before its frame is due, on a 240 Hz display
        /// drawn at 60 frames a second: the press shows at once, and the
        /// release waits for the next frame on the high-resolution frame
        /// timer, armed for that frame's own deadline, never on SetTimer's
        /// 15.6 ms steps. The frames' clock is held through the press and the
        /// release, so the release always comes before its frame is due,
        /// however late a busy PC runs the overlay's thread: on the real
        /// clock a release the thread took after the deadline was drawn at
        /// once, which is right, and armed no timer. The clock then passes
        /// the deadline, and the real timer, set for the frame's own
        /// interval, draws the release. The two presents stand at least a
        /// frame apart on the real clock. How late a busy PC wakes the thread
        /// is not the overlay's to pin, so no upper bound is read.</summary>
        [Fact]
        public void AFrameDueBetweenReports_IsDrawnAtItsDeadline()
        {
            var pad = TouchPlayTests.Gamepad();
            var device = DeviceOf(pad);
            long clock = 1_000_000;
            var host = new TouchControllerOverlay(() => null)
            {
                ClockForTest = () => Interlocked.Read(ref clock),
                CoveredForTest = () => false,
                RefreshForTest = () => 240,
            };
            host.PointerSeam = id => _pointers.TryGetValue(id, out var p)
                ? new TouchControllerOverlay.PointerReading(p.X, p.Y, p.Flags, p.Source) : null;
            host.Attach(_commands);
            _hosts.Add(host);
            var show = ShowOf(pad, device);
            host.Show(show);
            host.FlushForTest();
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var w = WindowOf(host, a);
            var (ax, ay) = Middle(show.Scene, a);
            var at = new List<long>();
            host.PresentedForTest = (k, _, _) => { if (k == "Cluster") lock (at) at.Add(System.Diagnostics.Stopwatch.GetTimestamp()); };
            var armed = new List<long>();
            host.FrameTimerArmedForTest = due => { lock (armed) armed.Add(due); };
            var gaps = new List<double>();
            for (uint trial = 0; trial < 7; trial++)
            {
                lock (at) at.Clear();
                lock (armed) armed.Clear();
                // A quiet tenth of a second on the frames' clock first, so the
                // press draws at once. The clock then holds still.
                Interlocked.Add(ref clock, 100);
                long pressedAt = Interlocked.Read(ref clock);
                Down(host, w.Hwnd, 10 + trial, ax, ay);
                Up(host, w.Hwnd, 10 + trial);
                Assert.False(device.PublishedForTest.Buttons[0]);
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (wait.Elapsed.TotalMilliseconds < 500) { lock (armed) if (armed.Count >= 1) break; Thread.Sleep(0); }
                lock (armed)
                {
                    Assert.True(armed.Count >= 1, "the release's frame was not put on the high-resolution timer");
                    Assert.All(armed, due => Assert.InRange(due, pressedAt + 1, pressedAt + 17));
                }
                // The frame's deadline passes, and the timer draws the release.
                Interlocked.Add(ref clock, 20);
                wait.Restart();
                while (wait.Elapsed.TotalMilliseconds < 500) { lock (at) if (at.Count >= 2) break; Thread.Sleep(0); }
                lock (at)
                {
                    Assert.True(at.Count >= 2, "the release was never drawn");
                    gaps.Add((at[1] - at[0]) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                }
            }
            Assert.All(gaps, g => Assert.True(g >= 15.5, "two presents stood " + g + " ms apart, less than a frame"));
            Assert.False(host.LooksForTest()[a].Pressed);
        }

        [Fact]
        public void TheRefreshRate_IsReadForThePadsDisplay()
        {
            var host = new TouchControllerOverlay(() => null);
            _hosts.Add(host);
            var display = TouchControllerService.DisplayOf("");
            int hz = host.RefreshOf(display);
            Assert.InRange(hz, 1, 1000);
        }

        // ── Nothing is left held ──

        [Fact]
        public void EveryEnding_LetsEveryControlGo()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(show.Scene, a);

            void Hold(uint id)
            {
                Down(host, WindowOf(host, a).Hwnd, id, ax, ay);
                Assert.True(device.PublishedForTest.Buttons[0]);
            }

            // A new Show (a display change places the pad again with one).
            Hold(1);
            host.Show(ShowOf(pad, device, version: 2));
            host.FlushForTest();
            Assert.False(device.PublishedForTest.Buttons[0]);
            Move(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            Assert.False(device.PublishedForTest.Buttons[0]);

            // Hidden to the grip.
            Hold(2);
            host.Update(ShowOf(pad, device, hidden: true, version: 2));
            host.FlushForTest();
            Assert.False(device.PublishedForTest.Buttons[0]);
            Assert.DoesNotContain(host.WindowsForTest(), w => w.Kind == "Cluster");
            host.Update(ShowOf(pad, device, version: 2));
            host.FlushForTest();

            // A new Size moves the controls.
            Hold(3);
            host.Update(ShowOf(pad, device, Look(size: 1.3), version: 2));
            host.FlushForTest();
            Assert.False(device.PublishedForTest.Buttons[0]);

            // TakeDown: the engine stopped, the switch off, PadForge closing.
            show = ShowOf(pad, device, version: 2);
            host.Update(show);
            host.FlushForTest();
            Hold(4);
            var windows = host.WindowsForTest();
            host.TakeDown();
            host.FlushForTest();
            Assert.False(device.PublishedForTest.Buttons[0]);
            Assert.Empty(host.WindowsForTest());
            Assert.All(windows, w => Assert.False(IsWindow(w.Hwnd)));
        }

        [Fact]
        public void ANewLook_KeepsTheTouches()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            host.Update(ShowOf(pad, device, Look(opacity: 0.4)));
            host.FlushForTest();
            Assert.True(device.PublishedForTest.Buttons[0]);
            Assert.True(host.LooksForTest()[a].Pressed);
            Up(host, WindowOf(host, a).Hwnd, 1);
            Assert.False(device.PublishedForTest.Buttons[0]);
        }

        [Fact]
        public void ADisplayChange_IsReported_OnceForABurst()
        {
            var (host, _, _) = Up(TouchPlayTests.Gamepad());
            var windows = host.WindowsForTest();
            foreach (var w in windows) host.SendForTest(w.Hwnd, WM_DISPLAYCHANGE, IntPtr.Zero, IntPtr.Zero);
            host.SendForTest(windows[0].Hwnd, WM_DPICHANGED, IntPtr.Zero, IntPtr.Zero);
            _now += TouchControllerOverlay.DisplaySettleMs - 1;
            host.TickForTest();
            Assert.DoesNotContain(_commands.Taken(), c => c == "DisplayChanged");
            _now += 1;
            host.TickForTest();
            host.TickForTest();
            Assert.Single(_commands.Taken(), c => c == "DisplayChanged");
        }

        // ── The grip ──

        [Fact]
        public void TheGrip_SitsAtTheTopMiddle_OrWhereThePadKeepsIt()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            var g = Grip(host).Place;
            Assert.Equal(1920 / 2.0, g.X + g.W / 2.0, 0);
            Assert.True(g.Y < 1080 / 20, "the grip is not at the top");
            var moved = pad.Clone();
            moved.Grip = new TouchControllerGrip { HasFirst = true, X = 0.25, Y = 0.5 };
            host.Show(ShowOf(moved, device, version: 2));
            var h = Grip(host).Place;
            Assert.Equal(1920 * 0.25, h.X + h.W / 2.0, 0);
            Assert.Equal(1080 * 0.5, h.Y + h.H / 2.0, 0);
        }

        /// <summary>The grip has one definition: the overlay draws its bar at
        /// PadGripMark's size and place, where Arrange draws and leaves it,
        /// at its own place and where a pad keeps it, and the window holds
        /// the bar whole.</summary>
        [Fact]
        public void TheGrip_IsDrawnAtPadGripMarksSizeAndPlace()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            void Holds(PadGripPlace middle)
            {
                var (window, mark) = host.GripPlace();
                var expected = PadGripMark.Rect(middle, 1920, 1080);
                Assert.Equal(expected.X, window.X + mark.X, 6);
                Assert.Equal(expected.Y, window.Y + mark.Y, 6);
                Assert.Equal(expected.W, mark.Width, 6);
                Assert.Equal(expected.H, mark.Height, 6);
                Assert.True(mark.X >= 0 && mark.Y >= 0 && mark.Right <= window.W && mark.Bottom <= window.H, "the bar leaves its window");
            }
            Holds(PadGripMark.Default(1920, 1080));
            var moved = pad.Clone();
            moved.Grip = new TouchControllerGrip { HasFirst = true, X = 0.25, Y = 0.5 };
            host.Show(ShowOf(moved, device, version: 2));
            host.FlushForTest();
            Holds(new PadGripPlace(0.25, 0.5));
            var corner = pad.Clone();
            corner.Grip = new TouchControllerGrip { HasFirst = true, X = 1, Y = 1 };
            host.Show(ShowOf(corner, device, version: 3));
            host.FlushForTest();
            Holds(new PadGripPlace(1, 1));
        }

        [Fact]
        public void ATapOnTheGrip_OpensHideArrangeAndSwitchPad()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            var g = Grip(host);
            double gx = g.Place.X + g.Place.W / 2.0, gy = g.Place.Y + g.Place.H / 2.0;
            Down(host, g.Hwnd, 50, gx, gy);
            _now += 100;
            Up(host, g.Hwnd, 50);
            var menu = host.WindowsForTest().Single(w => w.Kind == "Menu");
            Assert.True(menu.Shown);
            string[] expected = { "HideToGrip", "Arrange", "SwitchPad 1" };
            for (int row = 0; row < 3; row++)
            {
                var m = host.WindowsForTest().Single(w => w.Kind == "Menu");
                var at = OverlayArt.RowRect(row, m.Place.W, Math.Max(44, 9 * 10.8), Math.Max(6, 1.5 * 10.8));
                double mx = m.Place.X + at.X + at.Width / 2, my = m.Place.Y + at.Y + at.Height / 2;
                Down(host, m.Hwnd, 60, mx, my);
                Up(host, m.Hwnd, 60);
                Assert.Equal(expected[row], _commands.Taken().Last());
                Assert.DoesNotContain(host.WindowsForTest(), w => w.Kind == "Menu");
                // Open it again for the next row.
                Down(host, g.Hwnd, 50, gx, gy);
                Up(host, g.Hwnd, 50);
            }
            // A second tap on the grip closes it.
            Down(host, g.Hwnd, 50, gx, gy);
            Up(host, g.Hwnd, 50);
            Assert.DoesNotContain(host.WindowsForTest(), w => w.Kind == "Menu");
        }

        [Fact]
        public void TheMenu_ClosesWhenLeftUntouched()
        {
            var (host, _, _) = Up(TouchPlayTests.Gamepad());
            var g = Grip(host);
            double gx = g.Place.X + g.Place.W / 2.0, gy = g.Place.Y + g.Place.H / 2.0;
            Down(host, g.Hwnd, 50, gx, gy);
            Up(host, g.Hwnd, 50);
            Assert.Contains(host.WindowsForTest(), w => w.Kind == "Menu");
            _now += TouchControllerOverlay.MenuOpenMs;
            host.TickForTest();
            Assert.DoesNotContain(host.WindowsForTest(), w => w.Kind == "Menu");
        }

        [Fact]
        public void HoldingTheGrip_HidesThePadWhileHeld()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            var g = Grip(host);
            double gx = g.Place.X + g.Place.W / 2.0, gy = g.Place.Y + g.Place.H / 2.0;
            Down(host, g.Hwnd, 50, gx, gy);
            _now += TouchControllerOverlay.GripHoldMs - 1;
            host.TickForTest();
            Assert.DoesNotContain(_commands.Taken(), c => c.StartsWith("HoldHidden", StringComparison.Ordinal));
            _now += 1;
            host.TickForTest();
            Assert.Equal("HoldHidden 1 True", _commands.Taken().Last());
            // The service hides the pad: the grip's own touch stays.
            host.Update(ShowOf(pad, device, hidden: true));
            host.FlushForTest();
            Assert.DoesNotContain(host.WindowsForTest(), w => w.Kind == "Cluster");
            Up(host, Grip(host).Hwnd, 50);
            Assert.Equal("HoldHidden 1 False", _commands.Taken().Last());
            // A hold opens no menu.
            Assert.DoesNotContain(host.WindowsForTest(), w => w.Kind == "Menu");
        }

        [Fact]
        public void AHiddenPad_LeavesTheGripDimmed_AndOneTapBringsItBack()
        {
            var pad = TouchPlayTests.Gamepad();
            var host = NewHost();
            var device = DeviceOf(pad);
            host.Show(ShowOf(pad, device, hidden: true));
            var windows = host.WindowsForTest();
            Assert.Single(windows);
            Assert.Equal("Grip", windows[0].Kind);
            var g = windows[0];
            Down(host, g.Hwnd, 50, g.Place.X + g.Place.W / 2.0, g.Place.Y + g.Place.H / 2.0);
            Up(host, g.Hwnd, 50);
            Assert.Equal("ShowFromGrip", _commands.Taken().Last());
            Assert.DoesNotContain(host.WindowsForTest(), w => w.Kind == "Menu");
        }

        // ── Exclusive full screen ──

        [Fact]
        public void AGameInExclusiveFullScreen_IsReported_AndThePadStaysUpAndLive()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            _covered = true;
            _now += TouchControllerOverlay.TendMs;
            host.TickForTest();
            Assert.Equal("Exclusive 1 True", _commands.Taken().Last());
            // The service lets every control go, and the touch is dropped.
            Assert.False(device.PublishedForTest.Buttons[0]);
            Move(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            Assert.False(device.PublishedForTest.Buttons[0]);
            Assert.True(host.StateForTest().Covered);
            // The windows and the grip stay up and take touches.
            Assert.All(host.WindowsForTest(), w => Assert.True(w.Shown));
            Down(host, WindowOf(host, a).Hwnd, 2, ax, ay);
            Assert.True(device.PublishedForTest.Buttons[0]);
            Up(host, WindowOf(host, a).Hwnd, 2);
            _covered = false;
            _now += TouchControllerOverlay.TendMs;
            host.TickForTest();
            Assert.Equal("Exclusive 1 False", _commands.Taken().Last());
        }

        [Fact]
        public void EveryShow_ReportsACoveringGameAgain()
        {
            var pad = TouchPlayTests.Gamepad();
            _covered = true;
            var (host, _, device) = Up(pad);
            Assert.Equal("Exclusive 1 True", _commands.Taken().Last());
            host.Show(ShowOf(pad, device, version: 2));
            host.FlushForTest();
            Assert.Equal("Exclusive 2 True", _commands.Taken().Last());
        }

        // ── Fades ──

        [Fact]
        public void FadeWhenIdle_FadesAfterItsSeconds_AndTheFirstTouchLandsAndBringsItBack()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad, Look(fadeIdle: 2));
            _now += 1999;
            host.TickForTest();
            Assert.Equal(1, host.StateForTest().Fade);
            _now += 1;
            for (int step = 0; step <= TouchControllerOverlay.FadeMs / 50; step++)
            {
                host.TickForTest();
                _now += 50;
            }
            Assert.Equal(0, host.StateForTest().Fade);
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            Assert.True(device.PublishedForTest.Buttons[0]);
            Assert.Equal(1, host.StateForTest().Fade);
        }

        [Fact]
        public void FadeWhileAnotherDevicePlays_FadesWhileItPlays()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, _, _) = Up(pad, Look(fadeOther: true));
            _otherPlays = true;
            _now += TouchControllerOverlay.OtherQuietMs;
            for (int step = 0; step <= TouchControllerOverlay.FadeMs / 50 + 1; step++)
            {
                host.TickForTest();
                _now += 100;
            }
            Assert.Equal(0, host.StateForTest().Fade);
            _otherPlays = false;
            host.TickForTest();
            Assert.Equal(1, host.StateForTest().Fade);
        }

        [Fact]
        public void TheFadeRules()
        {
            var off = Look();
            Assert.False(TouchControllerOverlay.FadedNow(off, 0, false, 100_000, true));
            var idle = Look(fadeIdle: 5);
            Assert.False(TouchControllerOverlay.FadedNow(idle, 0, false, 4999, false));
            Assert.True(TouchControllerOverlay.FadedNow(idle, 0, false, 5000, false));
            Assert.False(TouchControllerOverlay.FadedNow(idle, 1, false, 9000, false));
            Assert.False(TouchControllerOverlay.FadedNow(idle, 0, true, 9000, false));
            var other = Look(fadeOther: true);
            Assert.False(TouchControllerOverlay.FadedNow(other, 0, false, 100_000, false));
            Assert.False(TouchControllerOverlay.FadedNow(other, 0, false, TouchControllerOverlay.OtherQuietMs - 1, true));
            Assert.True(TouchControllerOverlay.FadedNow(other, 0, false, TouchControllerOverlay.OtherQuietMs, true));
        }

        // ── Placement on displays ──

        [Theory]
        [InlineData(1280, 800, 0, 0)]
        [InlineData(1920, 1080, 0, 0)]
        [InlineData(2880, 1920, 1920, 0)]
        [InlineData(3840, 2160, -3840, -200)]
        [InlineData(1080, 1920, 0, 0)]
        [InlineData(800, 1280, -800, 0)]
        public void ThePad_IsPlacedInsideItsDisplay_AtAnyScaleAndTurn(int width, int height, int left, int top)
        {
            var pad = TouchPlayTests.Gamepad();
            var host = NewHost();
            var device = DeviceOf(pad);
            var show = ShowOf(pad, device, width: width, height: height, left: left, top: top);
            host.Show(show);
            // A turned screen plays the pad's upright arrangement.
            Assert.Equal(height > width ? 1 : 0, show.Scene.Placement.Face);
            var windows = host.WindowsForTest();
            Assert.Equal(show.Scene.ClusterWindows().Count + 1, windows.Count);
            foreach (var w in windows)
            {
                Assert.InRange(w.Place.X, 0, width - 1);
                Assert.InRange(w.Place.Y, 0, height - 1);
                Assert.InRange(w.Place.Right, 1, width);
                Assert.InRange(w.Place.Bottom, 1, height);
            }
            // Every control lands where its hit shape is, the same on every
            // display.
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            Assert.True(device.PublishedForTest.Buttons[0]);
        }

        // ── Press feedback ──

        [Fact]
        public void PressSoundAndRumble_FollowEveryPress_WhenOn()
        {
            var pad = TouchPlayTests.Gamepad();
            var (host, show, device) = Up(pad, Look(sound: true, rumble: true));
            var told = new List<(bool, bool)>();
            host.FeedbackForTest = (s, r) => { lock (told) told.Add((s, r)); };
            int a = TouchPlayTests.Find(show.Scene, TouchControllerControlKinds.Button, 0);
            var (ax, ay) = Middle(show.Scene, a);
            Down(host, WindowOf(host, a).Hwnd, 1, ax, ay);
            Assert.Equal(new[] { (true, true) }, told);
            Up(host, WindowOf(host, a).Hwnd, 1);
            Assert.Single(told);
            host.Update(ShowOf(pad, device, Look()));
            host.FlushForTest();
            Down(host, WindowOf(host, a).Hwnd, 2, ax, ay);
            Assert.Single(told);
        }

    }

    /// <summary>What the windows cost (#599), measured beside no other test
    /// class (AllocationMeasurements): a stick dragged and a button pressed
    /// and let go through the window procedure on the overlay's thread, each
    /// with its device write and its part drawn and put on the screen, and
    /// the once-a-second look at exclusive full screen. The times are
    /// written beside the test run's other files for the report.</summary>
    [Collection("AllocationMeasurements")]
    public sealed class TouchControllerOverlayBenchTests
    {
        [Fact]
        public void ATouchsCost_Bench()
        {
            var pad = TouchPlayTests.Gamepad("floating");
            var device = new TouchControllerDevice();
            device.SetSurface(TouchControllerPadSurface.Of(pad));
            var scene = TouchControllerRendererTests.SceneOf(pad, 1920, 1080);
            var show = new TouchControllerShow(pad, scene, TouchControllerOverlayTests.Look(), new TouchControllerDisplay("", 0, 0, 1920, 1080),
                device, () => false, false, 1);
            var reading = new TouchControllerOverlay.PointerReading(0, 0, POINTER_FLAG_CONFIDENCE | TouchControllerOverlayTests.POINTER_FLAG_INCONTACT, new IntPtr(1));
            var host = new TouchControllerOverlay(() => null) { CoveredForTest = () => false };
            host.PointerSeam = _ => reading;
            try
            {
                host.Show(show);
                host.FlushForTest();
                int stick = TouchPlayTests.Find(scene, TouchControllerControlKinds.Stick);
                int button = TouchPlayTests.Find(scene, TouchControllerControlKinds.Button, 0);
                var windows = host.WindowsForTest();
                var stickWindow = windows.First(w => w.Kind == "Cluster" && w.Controls.Contains(stick)).Hwnd;
                var buttonWindow = windows.First(w => w.Kind == "Cluster" && w.Controls.Contains(button)).Hwnd;
                var (ox, oy) = host.Origin;
                var (sx, sy) = TouchPlayTests.Middle(scene, stick);
                var (bx, by) = TouchPlayTests.Middle(scene, button);
                const int Moves = 400, Presses = 200;
                double moveMs = 0, pressMs = 0;
                host.OnThreadForTest(() =>
                {
                    reading = reading with { X = ox + (int)sx, Y = oy + (int)sy };
                    host.SendForTest(stickWindow, WM_POINTERDOWN, (IntPtr)1, IntPtr.Zero);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (int m = 0; m < Moves; m++)
                    {
                        double angle = m * 0.11;
                        reading = reading with { X = ox + (int)(sx + 60 * Math.Cos(angle)), Y = oy + (int)(sy + 60 * Math.Sin(angle)) };
                        host.SendForTest(stickWindow, WM_POINTERUPDATE, (IntPtr)1, IntPtr.Zero);
                    }
                    moveMs = clock.Elapsed.TotalMilliseconds / Moves;
                    host.SendForTest(stickWindow, WM_POINTERUP, (IntPtr)1, IntPtr.Zero);
                    reading = reading with { X = ox + (int)bx, Y = oy + (int)by };
                    clock.Restart();
                    for (int p = 0; p < Presses; p++)
                    {
                        host.SendForTest(buttonWindow, WM_POINTERDOWN, (IntPtr)2, IntPtr.Zero);
                        host.SendForTest(buttonWindow, WM_POINTERUP, (IntPtr)2, IntPtr.Zero);
                    }
                    pressMs = clock.Elapsed.TotalMilliseconds / Presses;
                });
                const int Looks = 1000;
                var look = System.Diagnostics.Stopwatch.StartNew();
                for (int k = 0; k < Looks; k++) SHQueryUserNotificationState(out _);
                double lookUs = look.Elapsed.TotalMilliseconds * 1000 / Looks;
                System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PadForgeTouchControllerOverlayBench.txt"), string.Join("; ",
                    FormattableString.Invariant($"a stick's move through the window procedure: {moveMs:F3} ms"),
                    FormattableString.Invariant($"a button's press and let go: {pressMs:F3} ms"),
                    FormattableString.Invariant($"SHQueryUserNotificationState: {lookUs:F1} us")));
                Assert.True(moveMs < 8, $"{moveMs:F2} ms a stick's move");
                Assert.True(pressMs < 16, $"{pressMs:F2} ms a press and let go");
            }
            finally
            {
                host.CloseForTest();
            }
        }

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string name, uint flags, uint access);
        [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr completion, IntPtr arg, bool resume);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        /// <summary>A thumb dragging a stick for two seconds at a touch
        /// screen's report rate, the reports posted to the stick's window as
        /// Windows posts them and paced by a high-resolution waitable timer:
        /// the overlay thread's time as a share of one core, and the whole
        /// machine's busy share over the same window, written beside the test
        /// run's other files for the report.</summary>
        [Theory]
        [InlineData(120)]
        [InlineData(240)]
        public void AStickDrag_AtTheScreensReportRate_Bench(int rate)
        {
            var pad = TouchPlayTests.Gamepad("floating");
            var device = new TouchControllerDevice();
            device.SetSurface(TouchControllerPadSurface.Of(pad));
            var scene = TouchControllerRendererTests.SceneOf(pad, 1920, 1080);
            var show = new TouchControllerShow(pad, scene, TouchControllerOverlayTests.Look(), new TouchControllerDisplay("", 0, 0, 1920, 1080),
                device, () => false, false, 1);
            var reading = new TouchControllerOverlay.PointerReading(0, 0, POINTER_FLAG_CONFIDENCE | TouchControllerOverlayTests.POINTER_FLAG_INCONTACT, new IntPtr(1));
            // Each posted report carries its own reading: the overlay's thread
            // takes them in the order they were posted.
            var readings = new System.Collections.Concurrent.ConcurrentQueue<TouchControllerOverlay.PointerReading>();
            var host = new TouchControllerOverlay(() => null) { CoveredForTest = () => false };
            host.PointerSeam = _ => readings.TryDequeue(out var r) ? r : null;
            IntPtr timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x2 /* CREATE_WAITABLE_TIMER_HIGH_RESOLUTION */, 0x1F0003);
            Assert.NotEqual(IntPtr.Zero, timer);
            try
            {
                host.Show(show);
                host.FlushForTest();
                int stick = TouchPlayTests.Find(scene, TouchControllerControlKinds.Stick);
                var stickWindow = host.WindowsForTest().First(w => w.Kind == "Cluster" && w.Controls.Contains(stick)).Hwnd;
                var (ox, oy) = host.Origin;
                var (sx, sy) = TouchPlayTests.Middle(scene, stick);
                readings.Enqueue(reading with { X = ox + (int)sx, Y = oy + (int)sy });
                host.SendForTest(stickWindow, WM_POINTERDOWN, (IntPtr)1, IntPtr.Zero);
                long Cpu()
                {
                    long k = 0, u = 0;
                    host.OnThreadForTest(() => GetThreadTimes(GetCurrentThread(), out _, out _, out k, out u));
                    return k + u;
                }
                int presents = 0;
                host.PresentedForTest = (_, _, _) => Interlocked.Increment(ref presents);
                long cpu0 = Cpu();
                GetSystemTimes(out long idle0, out long kernel0, out long user0);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int reports = rate * 2;
                for (int m = 0; m < reports; m++)
                {
                    double angle = m * 2 * Math.PI / rate;
                    readings.Enqueue(reading with { X = ox + (int)(sx + 60 * Math.Cos(angle)), Y = oy + (int)(sy + 60 * Math.Sin(angle)) });
                    host.PostForTest(stickWindow, WM_POINTERUPDATE, (IntPtr)1, IntPtr.Zero);
                    double next = (m + 1) * 1000.0 / rate - clock.Elapsed.TotalMilliseconds;
                    if (next > 0)
                    {
                        long due = -(long)(next * 10_000);
                        SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
                        WaitForSingleObject(timer, 1000);
                    }
                }
                host.FlushForTest();
                double wall = clock.Elapsed.TotalMilliseconds;
                long cpu1 = Cpu();
                GetSystemTimes(out long idle1, out long kernel1, out long user1);
                double share = (cpu1 - cpu0) / 10_000.0 / wall;
                long total = (kernel1 - kernel0) + (user1 - user0);
                double busy = total > 0 ? 1 - (double)(idle1 - idle0) / total : 0;
                readings.Enqueue(reading);
                host.SendForTest(stickWindow, WM_POINTERUP, (IntPtr)1, IntPtr.Zero);
                System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PadForgeTouchControllerDragBench.txt"),
                    FormattableString.Invariant($"{DateTime.Now:HH:mm:ss} {rate} reports a second for {wall:F0} ms: overlay thread {share * 100:F2}% of a core, {presents} presents, machine busy {busy * 100:F1}%") + Environment.NewLine);
            }
            finally
            {
                host.CloseForTest();
                CloseHandle(timer);
            }
        }
    }
}
