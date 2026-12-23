using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PadForge.Common.TouchController;
using PadForge.Services;
using PadForge.Services.TouchController;
using PadForge.Views;
using Xunit;
using Xunit.Abstractions;

namespace PadForge.Tests
{
    /// <summary>
    /// Arrange's surface (#599): in a test host it lies off every monitor and
    /// takes no focus, it covers its display's pixels, the pointers it hears
    /// reach the session in those pixels and a drag draws only the control it
    /// moves, and the panel's parts drive the session. No input reaches the
    /// desktop: pointers go through the surface's seam and the panel's parts
    /// are pressed by raising their events in the process. Nothing is saved:
    /// the store's tests are TouchControllerArrangeHostTests.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public sealed class TouchControllerArrangeWindowTests
    {
        private readonly ITestOutputHelper _out;

        public TouchControllerArrangeWindowTests(ITestOutputHelper output) => _out = output;

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

        /// <summary>This thread's processor time so far, in
        /// milliseconds.</summary>
        private static double ProcessorTime()
        {
            Assert.True(GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user));
            return (kernel + user) / 10_000.0;
        }

        internal static readonly TouchControllerDisplay Display = new("", 0, 0, 1920, 1080);

        internal static TouchControllerLook Look(TouchControllerLabels labels = TouchControllerLabels.AsWritten)
            => new(0.7, 0, false, 1, labels, TouchControllerNewStick.Floating, 4, true, false, false, "", false);

        internal static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        /// <summary>Runs <paramref name="body"/> with a surface open on a
        /// display of 1920 by 1080 at the virtual screen's corner. The
        /// display is the test's own (DisplayBounds.Seam): the surface finds
        /// its display again by name when the displays or its scale change,
        /// as one off every monitor does when Windows gives it another
        /// scale.</summary>
        private static void Run(Action<TouchControllerArrangeHost, TouchControllerArrangeWindow, Func<int>, Func<TouchControllerPad>> body, TouchControllerPad pad = null,
            TouchControllerDisplay display = null)
            => PageRenderDumpPages.WithApp((_, _) =>
            {
                display ??= Display;
                var displays = PadForge.Common.Crosshairs.DisplayBounds.Seam;
                PadForge.Common.Crosshairs.DisplayBounds.Seam = _ => new Int32Rect(display.Left, display.Top, display.Width, display.Height);
                try { Opened(body, pad, display); }
                finally { PadForge.Common.Crosshairs.DisplayBounds.Seam = displays; }
            }, TimeSpan.FromMinutes(2), "the arrange window's test timed out");

        private static void Opened(Action<TouchControllerArrangeHost, TouchControllerArrangeWindow, Func<int>, Func<TouchControllerPad>> body, TouchControllerPad pad,
            TouchControllerDisplay display)
        {
            var host = new TouchControllerArrangeHost();
            int calls = 0;
            TouchControllerPad handed = null;
            host.Arrange(new TouchControllerArrangeRequest(pad ?? TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, "Mine"), display, Look()),
                saved => { calls++; handed = saved; });
            Pump();
            var window = host.Window;
            try { body(host, window, () => calls, () => handed); }
            finally { host.Cancel(); }
        }

        private static Point MiddleOf(PadRect r) => new(r.X + r.W / 2, r.Y + r.H / 2);

        [Fact]
        public void TheSurface_LiesOffEveryMonitor_AndLeavesTheFocusWhereItWas()
        {
            IntPtr before = GetForegroundWindow();
            Run((host, window, _, _) =>
            {
                Assert.True(TouchControllerArrangeWindow.OffLimitsForTest);
                Assert.True(host.IsArranging);
                Assert.True(window.IsVisible);
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                GetWindowRect(hwnd, out var r);
                // MONITOR_DEFAULTTONULL: no monitor holds any of it.
                Assert.True(MonitorFromWindow(hwnd, 0) == IntPtr.Zero, $"the surface sits on a monitor at {r.Left},{r.Top} to {r.Right},{r.Bottom}");
                Assert.False(window.IsActive);
                Assert.Equal(before, GetForegroundWindow());
            });
        }

        [Fact]
        public void TheSurface_CoversItsDisplaysPixels()
        {
            Run((_, window, _, _) =>
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                GetWindowRect(hwnd, out var r);
                Assert.Equal(Display.Width, r.Right - r.Left);
                Assert.Equal(Display.Height, r.Bottom - r.Top);
                Assert.Equal(TouchControllerArrangeWindow.OffLimitsPlace, r.Left);
                Assert.Equal((double)Display.Width, window.PixelLayer.Width);
                Assert.Equal((double)Display.Height, window.PixelLayer.Height);
                Assert.Equal((double)Display.Width, window.Session.Width);
                Assert.Equal((double)Display.Height, window.Session.Height);
                // Every control is drawn, each where the session places it,
                // its outline and handle around it.
                Assert.Equal(window.Session.Count, window.ControlImages.Count);
                for (int i = 0; i < window.Session.Count; i++)
                {
                    var box = window.Session.RectOf(i);
                    var image = window.ControlImages[i];
                    Assert.NotNull(image.Source);
                    Assert.True(Canvas.GetLeft(image) <= box.X && Canvas.GetTop(image) <= box.Y);
                    Assert.True(Canvas.GetLeft(image) + image.Width >= box.Right && Canvas.GetTop(image) + image.Height >= box.Bottom);
                }
                Assert.Equal(FlowDirection.LeftToRight, window.PixelLayer.FlowDirection);
                // A point of the window, in its units, is the display's pixel
                // the pixel layer puts there, at the scale the window has.
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
                var far = window.Surface.TranslatePoint(new Point(window.Surface.ActualWidth, window.Surface.ActualHeight), window.PixelLayer);
                Assert.Equal(Display.Width, far.X, 3);
                Assert.Equal(Display.Height, far.Y, 3);
                var some = window.Surface.TranslatePoint(new Point(100, 50), window.PixelLayer);
                Assert.Equal(100 * dpi.DpiScaleX, some.X, 3);
                Assert.Equal(50 * dpi.DpiScaleY, some.Y, 3);
                System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PadForgeTouchControllerArrangeScale.txt"),
                    $"the test host's surface ran at {dpi.DpiScaleX:F3} x {dpi.DpiScaleY:F3}");
            });
        }

        [Fact]
        public void ThePanel_OpensWhereItCoversNoControl_AndStaysWhereItWasPut()
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
                Rect Panel() => new(Canvas.GetLeft(window.Tools) * dpi.DpiScaleX, Canvas.GetTop(window.Tools) * dpi.DpiScaleY,
                    window.Tools.ActualWidth * dpi.DpiScaleX, window.Tools.ActualHeight * dpi.DpiScaleY);
                var panel = Panel();
                Assert.True(panel.Width > 0 && panel.Height > 0);
                for (int i = 0; i < s.Count; i++)
                {
                    var r = s.RectOf(i);
                    Assert.False(panel.IntersectsWith(new Rect(r.X, r.Y, r.W, r.H)), $"the panel opens over control {i}");
                }
                // A pick makes it taller, and it stays where it was.
                s.Pick(0);
                Pump();
                Assert.Equal(panel.Location, Panel().Location);
            });
        }

        /// <summary>The surface as it is drawn, picked control, grid and
        /// panel, in the display's pixels: a dot of the grid lies whole on a
        /// place a middle snaps to, with the veil between the dots. The
        /// picture is left in the temporary folder to be looked at.</summary>
        [Fact]
        public void TheSurfaceDrawn_ShowsEachGridDotOnItsPlace()
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                s.Pick(s.Pad.Controls.FindIndex(w => w.Kind == TouchControllerControlKinds.Stick));
                Pump();
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
                var root = (FrameworkElement)window.Content;
                int pw = (int)Math.Round(root.ActualWidth * dpi.DpiScaleX), ph = (int)Math.Round(root.ActualHeight * dpi.DpiScaleY);
                var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, System.Windows.Media.PixelFormats.Pbgra32);
                picture.Render(root);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
                using (var file = System.IO.File.Create(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PadForgeTouchControllerArrange.png")))
                    png.Save(file);
                Assert.Equal(Display.Width, pw);
                var pixels = new byte[pw * ph * 4];
                picture.CopyPixels(pixels, pw * 4, 0);
                int Bright(double x, double y)
                {
                    int at = ((int)Math.Floor(y) * pw + (int)Math.Floor(x)) * 4;
                    return pixels[at] + pixels[at + 1] + pixels[at + 2];
                }
                // A place clear of every control's marks, of the grip, of the
                // panel and of the middle lines.
                var (ox, oy) = window.GridOrigin;
                double step = s.GridStep;
                var panel = new Rect(Canvas.GetLeft(window.Tools) * dpi.DpiScaleX, Canvas.GetTop(window.Tools) * dpi.DpiScaleY,
                    window.Tools.ActualWidth * dpi.DpiScaleX, window.Tools.ActualHeight * dpi.DpiScaleY);
                bool Clear(double px, double py)
                {
                    var around = new Rect(px - step, py - step, 2 * step, 2 * step);
                    if (around.IntersectsWith(panel) || Math.Abs(px - s.Width / 2) < step || Math.Abs(py - s.Height / 2) < step) return false;
                    var g = s.GripRect;
                    if (around.IntersectsWith(new Rect(g.X, g.Y, g.W, g.H))) return false;
                    for (int i = 0; i < s.Count; i++)
                    {
                        var r = s.RectOf(i);
                        if (around.IntersectsWith(new Rect(r.X - step, r.Y - step, r.W + 2 * step, r.H + 2 * step))) return false;
                    }
                    return true;
                }
                double x = double.NaN, y = double.NaN;
                for (int k = 2; k < 80 && double.IsNaN(x); k++)
                    for (int m = 2; m < 45 && double.IsNaN(x); m++)
                        if (Clear(ox + k * step, oy + m * step)) { x = ox + k * step; y = oy + m * step; }
                Assert.False(double.IsNaN(x), "no clear place on the grid");
                int dot = Bright(x, y), between = Bright(x + step / 2, y + step / 2);
                Assert.True(dot > between + 30, $"the dot at {x:F1},{y:F1} reads {dot}, the veil beside it {between}");
                // Each side of the place is dot, so the dot is whole there.
                Assert.True(Bright(x - 1, y) > between + 10 && Bright(x + 0.9, y) > between + 10, "the dot is cut at its place");
                Assert.True(Bright(x, y - 1) > between + 10, "the dot is cut at its place");
            });
        }

        [Fact]
        public void TheGridsDots_AreWhereAControlsMiddleSnaps()
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                var (ox, oy) = window.GridOrigin;
                double step = s.GridStep;
                // 1920 / 2 is no whole number of 21.6 steps: the dots start
                // off the screen's edge, where the middle's lines put them.
                Assert.True(ox > 0 && ox < step);
                for (int k = 0; k < 40; k++)
                {
                    Assert.Equal(ox + k * step, s.SnapMiddle(ox + k * step, s.Width), 6);
                    Assert.Equal(oy + k * step, s.SnapMiddle(oy + k * step, s.Height), 6);
                }
                var tile = Assert.IsType<System.Windows.Media.DrawingBrush>(window.GridDots.Fill);
                Assert.Equal(new Rect(ox - step / 2, oy - step / 2, step, step), tile.Viewport);
                Assert.Equal(Visibility.Visible, window.MiddleDown.Visibility);
                Assert.Equal(s.Width / 2, Canvas.GetLeft(window.MiddleDown) + window.MiddleDown.Width / 2, 6);
            });
        }

        /// <summary>A drag draws only the control it moves, each move in
        /// less than a frame of a 60 Hz screen: the button and the largest
        /// control, the left stick, on a 1920 by 1080 screen and on a 3840
        /// by 2160 one. A move is timed with the window's layout and its
        /// render pass, which hands the frame to WPF's render thread. What
        /// that thread then takes to put the frame on the screen is not in
        /// the time. It is the window thread's processor time, so the time
        /// other programs keep it waiting does not count.</summary>
        [Theory]
        [InlineData(1920, 1080, TouchControllerControlKinds.Button)]
        [InlineData(1920, 1080, TouchControllerControlKinds.Stick)]
        [InlineData(3840, 2160, TouchControllerControlKinds.Button)]
        [InlineData(3840, 2160, TouchControllerControlKinds.Stick)]
        public void ADragThroughTheSurface_MovesTheControl_AndDrawsOnlyIt(int width, int height, string kind)
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                int i = s.Pad.Controls.FindIndex(w => w.Kind == kind);
                // Grid off, so every move of the mouse moves the box.
                window.GridBox.IsChecked = false;
                var from = s.RectOf(i);
                var at = MiddleOf(from);
                var others = Enumerable.Range(0, s.Count).Where(k => k != i).Select(k => window.ControlImages[k].Source).ToArray();
                int drawn = window.Drawings;
                window.PointerDown(TouchControllerArrangeWindow.MousePointer, at);
                // The pick draws the picked control again, ringed.
                Assert.Equal(drawn + 1, window.Drawings);
                Assert.Equal(i, s.Picked);
                const int moves = 60;
                double before = ProcessorTime();
                for (int k = 1; k <= moves; k++)
                {
                    window.PointerMove(TouchControllerArrangeWindow.MousePointer, new Point(at.X + k * 5, at.Y - k));
                    window.Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
                }
                double perMove = (ProcessorTime() - before) / moves;
                Assert.Equal(drawn + 1 + moves, window.Drawings);
                Assert.True(window.Tools.Opacity < 1 && !window.Tools.IsHitTestVisible, "the panel stays in the way of a drag");
                window.PointerUp(TouchControllerArrangeWindow.MousePointer);
                Assert.Equal(others, Enumerable.Range(0, s.Count).Where(k => k != i).Select(k => window.ControlImages[k].Source).ToArray());
                Assert.Equal(1.0, window.Tools.Opacity);
                Assert.True(window.Tools.IsHitTestVisible);
                var to = s.RectOf(i);
                Assert.True(to.X > from.X + 200);
                var image = window.ControlImages[i];
                Assert.True(Canvas.GetLeft(image) <= to.X && Canvas.GetLeft(image) + image.Width >= to.Right, "the drawing stayed behind its control");
                string line = $"a drag's move of the {kind}, drawn again with the window's layout and render pass: {perMove:F3} ms of processor time on this PC, {width}x{height}, the full gamepad";
                _out.WriteLine(line);
                System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"PadForgeTouchControllerArrangeBench-{width}-{kind}.txt"), line);
                Assert.True(perMove < 16, line);
            }, display: new TouchControllerDisplay("", 0, 0, width, height));
        }

        [Fact]
        public void ADisplayTurnedDuringADrag_IsTakenWhenTheDragEnds()
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                var at = MiddleOf(s.RectOf(0));
                window.PointerDown(7, at, touch: true);
                window.PointerMove(7, new Point(at.X + 80, at.Y));
                // The display turns: the window and its pixel layer cover it
                // at once, and the drag goes on in the old screen's numbers.
                // (Windows keeps a window no taller than the PC's screens
                // together, which a test's turned display off every monitor
                // can pass, so the layer is what is read here.)
                PadForge.Common.Crosshairs.DisplayBounds.Seam = _ => new Int32Rect(0, 0, 1080, 1920);
                window.ScreenMoved();
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                GetWindowRect(hwnd, out var r);
                Assert.Equal(1080, r.Right - r.Left);
                Assert.Equal(1080.0, window.PixelLayer.Width);
                Assert.Equal(1920.0, window.PixelLayer.Height);
                Assert.Equal(1920.0, s.Width);
                window.PointerMove(7, new Point(at.X + 120, at.Y));
                Assert.Equal(PadPlacement.Sideways, s.Shown.Face);
                window.PointerUp(7);
                // Lifted, the pad is the turned screen's: its upright
                // arrangement, drawn whole.
                Assert.Equal(1080.0, s.Width);
                Assert.Equal(PadPlacement.Upright, s.Shown.Face);
                for (int i = 0; i < s.Count; i++)
                    Assert.True(s.RectOf(i).Right <= 1080 + 0.01 && s.RectOf(i).Bottom <= 1920 + 0.01);
                Assert.Equal(s.Count, window.ControlImages.Count);
            });
        }

        [Fact]
        public void TheMouse_WaitsForWindowsDragDistance_AtTheWindowsScale()
        {
            var was = TouchControllerArrangeWindow.DragDistanceSeam;
            uint asked = 0;
            TouchControllerArrangeWindow.DragDistanceSeam = dpi => { asked = dpi; return (9, 7); };
            try
            {
                Run((_, window, _, _) =>
                {
                    var s = window.Session;
                    var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
                    Assert.Equal((uint)Math.Round(dpi.PixelsPerInchX), asked);
                    int i = s.Pad.Controls.FindIndex(w => w.Kind == TouchControllerControlKinds.Button);
                    var from = s.RectOf(i);
                    var at = MiddleOf(from);
                    window.PointerDown(TouchControllerArrangeWindow.MousePointer, at);
                    window.PointerMove(TouchControllerArrangeWindow.MousePointer, new Point(at.X + 8, at.Y + 6));
                    Assert.False(s.ToolsAside);
                    window.PointerMove(TouchControllerArrangeWindow.MousePointer, new Point(at.X + 8, at.Y + 7));
                    Assert.True(s.ToolsAside);
                    window.PointerUp(TouchControllerArrangeWindow.MousePointer);
                });
            }
            finally { TouchControllerArrangeWindow.DragDistanceSeam = was; }
            // Without the seam, Windows' own distance at 96 DPI and at 144.
            var (x96, y96) = TouchControllerArrangeWindow.DragDistanceAt(96);
            var (x144, y144) = TouchControllerArrangeWindow.DragDistanceAt(144);
            Assert.True(x96 >= 1 && y96 >= 1, $"{x96}x{y96} at 96 DPI");
            Assert.True(x144 >= x96 && y144 >= y96, $"{x144}x{y144} at 144 DPI, {x96}x{y96} at 96");
        }

        [Fact]
        public void AFullPad_SaysHowManyControlsAPadHolds()
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                while (s.Count < TouchControllerArrangeSession.MostControls) Assert.True(s.Add(TouchControllerControlKinds.Button, 0));
                Assert.False(window.AddButton.IsEnabled);
                Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    PadForge.Resources.Strings.Strings.Instance.TouchController_Arrange_Full_Format, TouchControllerArrangeSession.MostControls), window.NoticeText.Text);
                Assert.Contains(TouchControllerArrangeSession.MostControls.ToString(System.Globalization.CultureInfo.CurrentCulture), window.NoticeText.Text);
                Assert.Equal(TouchControllerArrangeSession.NameMost, window.NameBox.MaxLength);
                Assert.Equal(TouchControllerArrangeSession.LabelMost, window.LabelBox.MaxLength);
            }, display: new TouchControllerDisplay("", 0, 0, 3840, 2160));
        }

        [Fact]
        public void AddsList_HoldsEveryKind_ByTheSlotEachMapsTo_AndAddsWhatIsPicked()
        {
            Run((_, window, _, _) =>
            {
                var choices = window.AddChoices().ToList();
                Assert.Equal(TouchControllerArrangeWindow.AddableButtons.Select(c => (TouchControllerControlKinds.Button, c)),
                    choices.Where(c => c.Kind == TouchControllerControlKinds.Button));
                Assert.Equal(new[] { 0, 3 }, choices.Where(c => c.Kind == TouchControllerControlKinds.Stick).Select(c => c.Code));
                Assert.Equal(new[] { 2, 5 }, choices.Where(c => c.Kind == TouchControllerControlKinds.Slider).Select(c => c.Code));
                Assert.Single(choices, c => c.Kind == TouchControllerControlKinds.Dpad);
                Assert.Single(choices, c => c.Kind == TouchControllerControlKinds.Touch);
                Assert.DoesNotContain(choices, c => c.Kind == TouchControllerControlKinds.Button && c.Code == 16);
                var stick = window.AddMenu.Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>())
                    .Single(m => m.Tag is ValueTuple<string, int> t && t.Item1 == TouchControllerControlKinds.Stick && t.Item2 == 3);
                int n = window.Session.Count;
                stick.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(n + 1, window.Session.Count);
                Assert.Equal(n, window.Session.Picked);
                // New Sticks is floating in this look.
                Assert.Equal(TouchControllerControl.StickFloating, window.Session.Pad.Controls[n].Choices.StickMode);
                Assert.Equal(n + 1, window.ControlImages.Count);
                Assert.Equal(Visibility.Visible, window.StickChoice.Visibility);
                Assert.True(window.StickFloating.IsChecked);
            });
        }

        [Fact]
        public void ThePanelsParts_DriveTheSession()
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                Assert.False(window.RemoveButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, window.PickedRow.Visibility);
                // The starter keeps both arrangements, and this screen's is its own.
                Assert.Equal(Visibility.Visible, window.AutoFitButton.Visibility);

                int dpad = s.Pad.Controls.FindIndex(w => w.Kind == TouchControllerControlKinds.Dpad);
                window.PointerDown(TouchControllerArrangeWindow.MousePointer, MiddleOf(s.RectOf(dpad)));
                window.PointerUp(TouchControllerArrangeWindow.MousePointer);
                Assert.Equal(Visibility.Visible, window.PickedRow.Visibility);
                Assert.Equal(Visibility.Visible, window.DpadChoice.Visibility);
                Assert.Equal(Visibility.Collapsed, window.StickChoice.Visibility);
                window.DpadFour.IsChecked = true;
                Assert.Equal(4, s.Pad.Controls[dpad].Choices.DpadWays);
                window.LabelBox.Text = "Move";
                Assert.Equal("Move", s.Pad.Controls[dpad].Label);

                window.NameBox.Text = "Couch";
                Assert.Equal("Couch", s.Result().Name);
                window.GridBox.IsChecked = false;
                Assert.False(s.Grid);
                Assert.Equal(Visibility.Collapsed, window.GridDots.Visibility);
                window.GridBox.IsChecked = true;
                Assert.Equal(Visibility.Visible, window.GridDots.Visibility);

                Assert.True(window.RemoveButton.IsEnabled);
                int n = s.Count;
                window.RemoveButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(n - 1, s.Count);
                Assert.Equal(n - 1, window.ControlImages.Count);
                Assert.False(window.RemoveButton.IsEnabled);

                window.AutoFitButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.False(s.Shown.Own);
                Assert.Equal(Visibility.Collapsed, window.AutoFitButton.Visibility);
                Assert.Equal(Visibility.Visible, window.NoticeText.Visibility);
                Assert.Equal(PadForge.Resources.Strings.Strings.Instance.TouchController_Arrange_Fitted, window.NoticeText.Text);
            });
        }

        [Fact]
        public void TheKeyboard_MovesThePickedControl()
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                Assert.True(window.PressKey(Key.PageDown, size: false));
                Assert.Equal(0, s.Picked);
                var from = s.RectOf(0);
                Assert.True(window.PressKey(Key.Down, size: false));
                Assert.True(s.RectOf(0).Y > from.Y);
                Assert.True(window.PressKey(Key.Right, size: true));
                Assert.True(s.RectOf(0).W >= from.W);
                int n = s.Count;
                Assert.True(window.PressKey(Key.Delete, size: false));
                Assert.Equal(n - 1, s.Count);
                Assert.False(window.PressKey(Key.A, size: false));
            });
        }

        [Fact]
        public void TheAddMenusKeys_StayTheMenus_AfterAnAdd()
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                var first = window.AddMenu.Items.OfType<MenuItem>().First();
                var entry = first.Items.OfType<MenuItem>().First();
                int n = s.Count;
                entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(n, s.Picked);
                var from = s.RectOf(n);
                foreach (object source in new object[] { window.AddMenu, first, entry })
                {
                    Assert.False(window.KeyFrom(source, Key.Down, size: false));
                    Assert.False(window.KeyFrom(source, Key.PageDown, size: false));
                    Assert.False(window.KeyFrom(source, Key.Delete, size: false));
                }
                Assert.Equal(n + 1, s.Count);
                Assert.Equal(n, s.Picked);
                Assert.Equal(from, s.RectOf(n));
                // The surface's own keys still move the picked control.
                Assert.True(window.KeyFrom(window.Surface, Key.Down, size: false));
                Assert.True(s.RectOf(n).Y > from.Y);
            });
        }

        [Fact]
        public void Cancel_EndsTheArrange_WithNothingHandedBack()
        {
            Run((host, window, calls, handed) =>
            {
                window.CancelButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                Assert.Equal(1, calls());
                Assert.Null(handed());
                Assert.False(host.IsArranging);
                Assert.False(window.IsVisible);
                // Ended once: a Cancel after it hands nothing more.
                host.Cancel();
                Assert.Equal(1, calls());
            });
        }

        [Fact]
        public void AWindowClosedByWindows_IsACancel()
        {
            Run((host, window, calls, handed) =>
            {
                window.Close();
                Pump();
                Assert.Equal(1, calls());
                Assert.Null(handed());
                Assert.False(host.IsArranging);
            });
        }

        [Fact]
        public void DoneOnAPadWithNoControl_KeepsArranging_AndSaysWhy()
        {
            Run((host, window, calls, _) =>
            {
                var s = window.Session;
                while (s.Count > 0)
                {
                    s.Pick(0);
                    s.Remove();
                }
                window.DoneButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(0, calls());
                Assert.True(host.IsArranging);
                Assert.Equal(ArrangeNotice.NeedsControl, s.Notice);
                Assert.Equal(PadForge.Resources.Strings.Strings.Instance.TouchController_Arrange_NeedsControl, window.NoticeText.Text);
                // Adding a control clears the line.
                Assert.True(s.Add(TouchControllerControlKinds.Button, 0));
                Assert.Equal(ArrangeNotice.None, s.Notice);
            });
        }

        [Fact]
        public void TheGrip_ShowsAndMovesThroughTheSurface()
        {
            Run((_, window, _, _) =>
            {
                var s = window.Session;
                var g = s.GripRect;
                Assert.Equal(g.X, Canvas.GetLeft(window.GripMark));
                Assert.Equal(g.W, window.GripMark.Width);
                var at = MiddleOf(g);
                window.PointerDown(9, at, touch: true);
                window.PointerMove(9, new Point(at.X + 300, at.Y + 400));
                Assert.Equal(ArrangeDrag.Grip, s.Drag);
                window.PointerUp(9);
                Assert.True(s.GripRect.Y > g.Y + 300);
                Assert.Equal(s.GripRect.Y, Canvas.GetTop(window.GripMark));
            });
        }
    }
}
