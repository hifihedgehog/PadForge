using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;
using PadForge.Views;

namespace PadForge.Tests
{
    /// <summary>
    /// The flyout of the window that shows another PC, opened for real: its keys,
    /// how it closes, and where it lies. All of it is on a desktop of its own that
    /// Windows never switches to. Nobody sees it, and no key and no pointer of the
    /// user's goes there. What the keys do comes from messages to the window.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class WatchFlyoutTests
    {
        /// <summary>Opened with a key, the flyout has the keyboard on its first
        /// control. Tab goes through all of it and begins again, and the arrows go
        /// to the neighbor. Escape closes a list that is open in it, and only that.
        /// The next one closes the flyout, and the button has the keyboard
        /// again.</summary>
        [Fact]
        public void TheFlyout_WorksWithTheKeyboard() => Unseen.Run((window, dispatcher) =>
        {
            window.Session.Custom = true;
            window.Activate();
            window.Strip.SettingsButton.Focus();
            Press(dispatcher, Key.Space);
            var flyout = Open(window, dispatcher);
            var settings = Inside<WatchPictureSettings>(flyout.Child).Single();
            Assert.True(window.Session.SettingsShow);

            var stops = new List<string>();
            do
            {
                stops.Add(Focused);
                Assert.True(settings.IsKeyboardFocusWithin, string.Join(", ", stops));
                Press(dispatcher, Key.Tab);
            } while (Focused != stops[0] && stops.Count < 50);
            Assert.Equal("Watch_Quality_LeastDelay", stops[0]);
            Assert.Equal(Inside<Control>(settings).Where(c => c.Focusable && c.IsTabStop && c.IsVisible).Select(AutomationProperties.GetAutomationId).Where(id => id != "").Order(), stops.Order());

            string Goes(Key key)
            {
                Press(dispatcher, key);
                return Focused;
            }
            Assert.Equal(["Watch_Quality_Balanced", "Watch_Quality_Best", "Watch_Quality_Balanced", "Watch_Quality_LeastDelay", "Watch_Resolution"],
                new[] { Key.Right, Key.Right, Key.Left, Key.Left, Key.Down }.Select(Goes).ToArray());

            var sizes = (ComboBox)Keyboard.FocusedElement;
            Press(dispatcher, Key.F4);
            Assert.True(sizes.IsDropDownOpen);
            Press(dispatcher, Key.Escape);
            Assert.Equal((false, true, "Watch_Resolution"), (sizes.IsDropDownOpen, flyout.IsOpen, Focused));
            Press(dispatcher, Key.Escape);
            Assert.Equal((false, false, "Watch_Settings"), (flyout.IsOpen, window.Session.SettingsShow, Focused));
        });

        /// <summary>Another window that comes to the front closes the flyout, as it
        /// closes the bar of full screen. It stays at the front, also when the
        /// flyout was opened with a key and gives the keyboard back to its
        /// button.</summary>
        [Fact]
        public void TheFlyout_ClosesWhenTheWindowIsLeft() => Unseen.Run((window, dispatcher) =>
        {
            window.Activate();
            foreach (var button in new[] { window.Strip.SettingsButton, window.Strip.SoundSettingsButton })
            {
                button.Focus();
                Press(dispatcher, Key.Space);
                var flyout = Open(window, dispatcher);
                Assert.True(((FrameworkElement)flyout.Child).IsKeyboardFocusWithin);
                var other = new Window { Style = null, Width = 200, Height = 200 };
                other.Show();
                Settle(dispatcher);
                Assert.Equal((false, true, false), (flyout.IsOpen, other.IsActive, window.IsActive));
                other.Close();
                Settle(dispatcher, 400);
                window.Activate();
                Settle(dispatcher);
            }
        });

        /// <summary>The flyout lies under its button, with the outer edges in one
        /// line, and all of it is on the display wherever the window stands. That
        /// holds when the rows of a picture made by hand come while it is open. On a
        /// display with less room than it takes, it has all of the display at most,
        /// and the control that has the keyboard is in sight.</summary>
        /// <param name="wide">The display's width in units of 1/96 inch. Everything
        /// is drawn in the size that it has there.</param>
        [Theory]
        [InlineData(1920, FlowDirection.LeftToRight)]
        [InlineData(1024, FlowDirection.LeftToRight)] // 2560 pixels at 250 %
        [InlineData(1024, FlowDirection.RightToLeft)]
        [InlineData(512, FlowDirection.LeftToRight)]  // 1280 pixels at 250 %
        public void TheFlyout_LiesOnItsDisplay(int wide, FlowDirection flow) => Unseen.Run((window, dispatcher) =>
        {
            var display = Display(window);
            double unit = display.Width / wide, scale = unit / VisualTreeHelper.GetDpi(window).DpiScaleX;
            var larger = new ScaleTransform(scale, scale);
            window.FlowDirection = flow;
            window.Root.LayoutTransform = larger;
            (window.MinWidth, window.MinHeight) = (0, 0);
            var size = new Size(Math.Min(720 * unit, display.Width), Math.Min(400 * unit, display.Height));

            Popup Opened(double left, double top)
            {
                Move(window, new Rect(new Point(left, top), size));
                window.Strip.SettingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var flyout = Open(window, dispatcher, larger);
                Assert.True(On(display, flyout), $"{Place(flyout)} on {display}");
                return flyout;
            }
            void Closes(Popup flyout)
            {
                flyout.IsOpen = false;
                Settle(dispatcher, 400); // a click within 300 ms of this is the press that closed it
            }
            foreach (bool custom in new[] { false, true })
            {
                window.Session.Custom = custom;
                // In a corner, half off the display, and where the flyout has all the room it takes.
                Closes(Opened(display.Right - size.Width, display.Bottom - size.Height));
                Closes(Opened(display.Left - size.Width / 2, display.Top));
            }

            window.Session.Custom = false;
            var flyout = Opened(display.Left + (display.Width - size.Width) / 2, display.Top);
            bool hasRoom = Place(flyout).Width < size.Width - 48 * unit;
            void LiesUnderItsButton()
            {
                Assert.True(On(display, flyout), $"{Place(flyout)} on {display}");
                if (!hasRoom) return;
                var (button, surface) = (Place(window.Strip.SettingsButton), Place(Inside<WatchPictureSettings>(flyout.Child).Single()));
                double apart = flow == FlowDirection.LeftToRight ? button.Right - surface.Right : surface.Left - button.Left;
                Assert.InRange(Math.Abs(apart), 0, 2);
                // The flyout's shadow takes ten units of the window, which the transform leaves as large as they are.
                Assert.InRange(surface.Top - button.Bottom, 0, 10 * VisualTreeHelper.GetDpi(window).DpiScaleY + 2);
            }
            LiesUnderItsButton();
            double before = Place(flyout).Height;
            window.Session.Custom = true;
            Settle(dispatcher);
            // On the smallest display it had all the room before that already.
            Assert.True(hasRoom ? Place(flyout).Height > before : Place(flyout).Height >= before, $"{before}, then {Place(flyout).Height}");
            LiesUnderItsButton();

            var settings = Inside<WatchPictureSettings>(flyout.Child).Single();
            settings.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            string first = Focused;
            do
            {
                Settle(dispatcher);
                var (at, sight) = (Place((FrameworkElement)Keyboard.FocusedElement), Place(settings));
                sight.Inflate(1, 1);
                Assert.True(sight.Contains(at), $"{Focused} at {at}, and {sight} is in sight");
                ((UIElement)Keyboard.FocusedElement).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            } while (Focused != first);
            Closes(flyout);
        });

        /// <summary>Lets the window do all that waits, and what comes of
        /// that.</summary>
        private static void Settle(Dispatcher dispatcher, int milliseconds = 100)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Background, (_, _) => frame.Continue = false, dispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        private static string Focused => Keyboard.FocusedElement is DependencyObject on ? AutomationProperties.GetAutomationId(on) : null;

        private static IEnumerable<T> Inside<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T one) yield return one;
                foreach (var deeper in Inside<T>(child)) yield return deeper;
            }
        }

        /// <summary>The test host keeps every popup closed. The one that the button
        /// has just made opens here.</summary>
        private static Popup Open(WatchWindow window, Dispatcher dispatcher, Transform larger = null)
        {
            var flyout = (Popup)typeof(WatchBar).GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Single(f => f.FieldType == typeof(Popup)).GetValue(window.Strip);
            if (larger != null) ((FrameworkElement)flyout.Child).LayoutTransform = larger;
            flyout.IsOpen = true;
            Settle(dispatcher);
            Assert.True(flyout.IsOpen);
            return flyout;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Sides { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public Sides Monitor, Work; public uint Flags; }

        [DllImport("user32.dll")] private static extern IntPtr GetFocus();
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr first, IntPtr second);
        [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint kind);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Sides at);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        /// <summary>What Windows posts to a window when a key goes down and up.
        /// Nothing is pressed.</summary>
        private static void Press(Dispatcher dispatcher, Key key)
        {
            const uint Down = 0x0100, Up = 0x0101;
            uint code = (uint)KeyInterop.VirtualKeyFromKey(key), scan = MapVirtualKeyW(code, 0) << 16 | 1;
            if (key is Key.Left or Key.Right or Key.Up or Key.Down) scan |= 1u << 24;
            PostMessageW(GetFocus(), Down, (IntPtr)code, (IntPtr)scan);
            PostMessageW(GetFocus(), Up, (IntPtr)code, unchecked((IntPtr)(int)(scan | 0xC0000000)));
            Settle(dispatcher);
        }

        private static Rect Of(Sides at) => new(at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top);

        private static Rect Display(Window window)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            Assert.True(GetMonitorInfoW(MonitorFromWindow(new WindowInteropHelper(window).Handle, 2), ref info));
            return Of(info.Monitor);
        }

        private static Rect Place(Popup flyout)
        {
            Assert.True(GetWindowRect(((HwndSource)PresentationSource.FromVisual(flyout.Child)).Handle, out var at));
            return Of(at);
        }

        private static Rect Place(FrameworkElement part) => new(part.PointToScreen(default), part.PointToScreen(new Point(part.ActualWidth, part.ActualHeight)));

        private static bool On(Rect display, Popup flyout) => display.Contains(Place(flyout));

        private static void Move(Window window, Rect to)
        {
            const uint NoOrder = 0x0004, NoActivate = 0x0010;
            Assert.True(SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, (int)to.Left, (int)to.Top, (int)to.Width, (int)to.Height, NoOrder | NoActivate));
        }

        /// <summary>A desktop that Windows never switches to, with a thread of its
        /// own. Programs keep windows on one that their user is not to see.</summary>
        private static class Unseen
        {
            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate uint Start(IntPtr nothing);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
            [DllImport("user32.dll")] private static extern bool SetThreadDesktop(IntPtr desktop);
            [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
            [DllImport("kernel32.dll")] private static extern IntPtr CreateThread(IntPtr security, IntPtr stack, Start start, IntPtr parameter, uint flags, IntPtr id);
            [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
            [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
            [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint kind);

            /// <summary>Shows the window there and runs the test. A session that
            /// may have no other desktop runs none.</summary>
            internal static void Run(Action<WatchWindow, Dispatcher> test)
            {
                const uint Everything = 0x10000000, ApartmentThreaded = 2, Limit = 120_000;
                IntPtr desktop = CreateDesktopW("PadForge.Tests.Unseen", IntPtr.Zero, IntPtr.Zero, 0, Everything, IntPtr.Zero);
                if (desktop == IntPtr.Zero) return;
                Exception failure = null;
                // .NET makes its threads ready for COM before their first line runs, and COM has a window then. A thread
                // with a window can take no other desktop, so Windows makes this one.
                Start start = _ =>
                {
                    if (!SetThreadDesktop(desktop)) failure = new InvalidOperationException("the thread did not get the desktop");
                    else if (CoInitializeEx(IntPtr.Zero, ApartmentThreaded) is < 0 and var hr) failure = Marshal.GetExceptionForHR(hr);
                    else failure = PageRenderDumpPages.BesideTheApp((_, dispatcher) => Show(test, dispatcher));
                    return 0;
                };
                IntPtr thread = CreateThread(IntPtr.Zero, IntPtr.Zero, start, IntPtr.Zero, 0, IntPtr.Zero);
                uint ended = WaitForSingleObject(thread, Limit);
                GC.KeepAlive(start);
                CloseHandle(thread);
                Assert.True(ended == 0, "the test of the flyout timed out");
                CloseDesktop(desktop);
                if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            }

            private static void Show(Action<WatchWindow, Dispatcher> test, Dispatcher dispatcher)
            {
                var window = new WatchWindow("Living Room", new RemotePlayView(), 100, (width, height, rate) => new LinkWatch(() => null, "aa", width, height, rate));
                window.Open(null, null);
                try
                {
                    // Without the right to control, no press gives the keyboard away.
                    window.Session.Hear("""{"type":"allowed","input":false,"displays":[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1440,"main":true},{"id":"\\\\.\\DISPLAY2","width":1920,"height":1080}]}""");
                    window.Session.Follow(LinkWatchState.Watching);
                    window.Session.PictureShows();
                    window.Show();
                    Settle(dispatcher);
                    test(window, dispatcher);
                }
                finally { window.Close(); }
            }
        }
    }
}
