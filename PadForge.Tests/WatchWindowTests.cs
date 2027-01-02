using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;
using PadForge.Views;
using Wpf.Ui.Appearance;

namespace PadForge.Tests
{
    /// <summary>
    /// The window that shows another PC, made and never shown: its keys, full
    /// screen and its bar, its place, and its end. What it says is in
    /// <see cref="WatchSessionTests"/>.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class WatchWindowTests
    {
        private static WatchWindow Open()
        {
            var window = new WatchWindow("Living Room", new RemotePlayView(), 100, (width, height, rate) => new LinkWatch(() => null, "aa", width, height, rate));
            window.Open(null, null);
            return window;
        }

        private static void Run(Action<WatchWindow, Dispatcher> test) => PageRenderDumpPages.WithApp((_, dispatcher) =>
        {
            var window = Open();
            try { test(window, dispatcher); }
            finally { window.Close(); }
        }, TimeSpan.FromMinutes(2), "the test of the watching window timed out");

        private static void Play(WatchWindow window)
        {
            window.Session.Hear("""{"type":"allowed","input":true,"displays":[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1440,"main":true},{"id":"\\\\.\\DISPLAY2","width":1920,"height":1080}]}""");
            window.Session.Follow(LinkWatchState.Watching);
            window.Session.PictureShows();
            Assert.Null(window.Session.Panel);
        }

        // ─────────────────────────────────────────────
        //  Full screen
        // ─────────────────────────────────────────────

        /// <summary>F11 goes into full screen and back, and so does Alt with
        /// Enter. Escape goes back. A key that is held down counts once, and all
        /// other keys are left alone.</summary>
        [Fact]
        public void TheKeys_OfFullScreen() => Run((window, _) =>
        {
            Assert.False(window.Press(Key.Escape));
            Assert.False(window.Press(Key.Tab));
            Assert.False(window.Press(Key.Enter));
            Assert.False(window.Press(Key.F11, ModifierKeys.Control));
            foreach (var (key, with) in new[] { (Key.F11, ModifierKeys.None), (Key.Enter, ModifierKeys.Alt) })
            {
                Assert.True(window.Press(key, with));
                Assert.True(window.IsFullScreen);
                Assert.True(window.Press(key, with, again: true));
                Assert.True(window.IsFullScreen);
                Assert.True(window.Press(key, with));
                Assert.False(window.IsFullScreen);
            }
            window.Press(Key.F11);
            Assert.False(window.Press(Key.A));
            Assert.True(window.Press(Key.Escape));
            Assert.False(window.IsFullScreen);
        });

        /// <summary>In full screen the picture is all there is. Afterward the
        /// window is what it was before, with its title bar and its
        /// strip.</summary>
        [Theory]
        [InlineData(WindowState.Normal)]
        [InlineData(WindowState.Maximized)]
        public void FullScreen_GoesBackToWhatTheWindowWas(WindowState before) => Run((window, _) =>
        {
            window.WindowState = before;
            void Is(bool full, WindowStyle style, WindowState state) => Assert.Equal((full, style, state, full ? Visibility.Collapsed : Visibility.Visible, !full, full),
                (window.IsFullScreen, window.WindowStyle, window.WindowState, window.Head.Visibility, window.HeadBar.IsHitTestVisible, window.BarShows));
            Is(false, WindowStyle.SingleBorderWindow, before);
            Click(window.Strip, "Watch_FullScreen");
            Is(true, WindowStyle.None, WindowState.Maximized);
            Click(window.Bar, "Watch_LeaveFullScreen");
            Is(false, WindowStyle.SingleBorderWindow, before);
        });

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

        private static bool SaysItIsDark(WatchWindow window)
        {
            const int DarkMode = 20;
            Assert.Equal(0, DwmGetWindowAttribute(new WindowInteropHelper(window).Handle, DarkMode, out int dark, sizeof(int)));
            return dark != 0;
        }

        /// <summary>Windows fills what a window has not drawn yet with white, or
        /// with black once the window has said that it is dark. A white frame
        /// showed around the picture on the way into full screen. The window
        /// says it before it changes, in a light theme too, and in a dark one
        /// from its start.</summary>
        [Theory]
        [InlineData(ApplicationTheme.Dark)]
        [InlineData(ApplicationTheme.Light)]
        public void FullScreen_HasNoWhiteFrame(ApplicationTheme theme) => Run((window, _) =>
        {
            PageRenderDump.ApplyTheme(theme);
            try
            {
                // It has a handle now, and nobody sees it, because it is never shown.
                new WindowInteropHelper(window).EnsureHandle();
                Assert.Equal(theme == ApplicationTheme.Dark, SaysItIsDark(window));
                var said = new List<bool>();
                void Changes(object sender, EventArgs e) => said.Add(SaysItIsDark(window));
                var style = DependencyPropertyDescriptor.FromProperty(Window.WindowStyleProperty, typeof(WatchWindow));
                style.AddValueChanged(window, Changes);
                window.IsFullScreen = true;
                window.IsFullScreen = false;
                style.RemoveValueChanged(window, Changes);
                Assert.Equal([true, true], said);
                // Its edges are the theme's again.
                Assert.Equal(theme == ApplicationTheme.Dark, SaysItIsDark(window));
            }
            finally { PageRenderDump.ApplyTheme(ApplicationTheme.Dark); }
        });

        /// <summary>The Windows key with Down takes the window out of full
        /// screen without asking. It gets its title bar back. A minimized window
        /// stays in full screen, and is there again when the user comes
        /// back.</summary>
        [Fact]
        public void WindowsTakesItOutOfFullScreen_AndTheTitleBarIsBack() => Run((window, _) =>
        {
            window.WindowState = WindowState.Maximized;
            window.IsFullScreen = true;
            // A window without a handle hears of no change by itself.
            void Windows(WindowState state)
            {
                window.WindowState = state;
                typeof(Window).GetMethod("OnStateChanged", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, [EventArgs.Empty]);
            }
            Windows(WindowState.Minimized);
            Assert.True(window.IsFullScreen);
            Windows(WindowState.Maximized);
            Assert.True(window.IsFullScreen);
            Windows(WindowState.Normal);
            Assert.Equal((false, WindowStyle.SingleBorderWindow, WindowState.Normal, Visibility.Visible),
                (window.IsFullScreen, window.WindowStyle, window.WindowState, window.Head.Visibility));
        });

        /// <summary>The bar is there when full screen begins, so the user sees
        /// the way out. It goes when the pointer rests, and the pointer with it.
        /// A move brings the pointer, and the top edge brings the bar.</summary>
        [Fact]
        public void TheBar_ComesAtTheTopEdge_AndGoesWhenThePointerRests() => Run((window, _) =>
        {
            Play(window);
            void Is(bool bar, Cursor pointer) => Assert.Equal((bar, pointer), (window.BarShows, window.Stage.Cursor));
            window.PointerAt(new Point(300, 0));
            Is(false, null);
            window.IsFullScreen = true;
            Is(true, null);
            window.Rests();
            Is(false, Cursors.None);
            window.PointerAt(new Point(300, 200));
            Is(false, null);
            window.Rests();
            // WPF says the same place again after a change of the layout.
            window.PointerAt(new Point(300, 200));
            Is(false, Cursors.None);
            window.PointerAt(new Point(300, 1));
            Is(true, null);
            window.Rests();
            window.IsFullScreen = false;
            Is(false, null);
        });

        /// <summary>The bar also comes when the keyboard and the mouse go over
        /// or come back, since it says how to get them back.</summary>
        [Fact]
        public void TheBar_ComesWithTheCapture() => Run((window, _) =>
        {
            Play(window);
            window.Session.Captured = true;
            Assert.False(window.BarShows);
            window.IsFullScreen = true;
            window.Rests();
            window.Session.Captured = false;
            Assert.True(window.BarShows);
            window.Rests();
            window.Session.Captured = true;
            Assert.True(window.BarShows);
        });

        /// <summary>While the other PC does not allow the keyboard and the mouse,
        /// a click into the picture does nothing. In full screen it brings the
        /// bar, which says why. A finger brings the bar in any case, since it
        /// cannot rest at the top edge.</summary>
        [Fact]
        public void APressThatTakesNothing_BringsTheBar() => Run((window, _) =>
        {
            void Is(bool byMouse, bool bar)
            {
                window.Rests();
                Assert.False(window.BarShows);
                Assert.Equal((bar, bar), (window.PressPicture(byMouse), window.BarShows));
            }
            Play(window);
            window.IsFullScreen = true;
            Is(byMouse: true, bar: false); // its click takes them
            Is(byMouse: false, bar: true);
            window.Session.Hear("""{"type":"input","on":false}""");
            Is(byMouse: true, bar: true);
            Is(byMouse: false, bar: true);
            window.Session.Follow(LinkWatchState.Interrupted);
            Is(byMouse: true, bar: false); // the panel has a button of its own
            Is(byMouse: false, bar: false);
        });

        /// <summary>A panel in full screen has a button, so the pointer comes
        /// back with it and stays.</summary>
        [Fact]
        public void ThePointerStays_WhileThePanelShows() => Run((window, _) =>
        {
            Play(window);
            window.IsFullScreen = true;
            window.Rests();
            Assert.Equal(Cursors.None, window.Stage.Cursor);
            window.Session.Follow(LinkWatchState.Ended, "stopped");
            Assert.Null(window.Stage.Cursor);
            window.Rests();
            Assert.Equal((false, null), (window.BarShows, window.Stage.Cursor));
        });

        /// <summary>Without a mouse: Tab brings the bar, and Tab goes through it
        /// and begins again. It stays as long as the keyboard is in it, and not
        /// while the keyboard works on the other PC. Escape puts it away, and
        /// the next one ends full screen.</summary>
        [Fact]
        public void TheBar_WorksWithTheKeyboard() => Run((window, dispatcher) =>
        {
            Play(window);
            window.IsFullScreen = true;
            window.Rests();
            Assert.True(window.Press(Key.Tab));
            Assert.True(window.BarShows);

            // The popup stays closed here, so its content gets a window that lies
            // off every monitor and is not activated.
            var content = (FrameworkElement)window.FullScreenBar.Child;
            window.FullScreenBar.Child = null;
            content.DataContext = window.Session;
            // The watching window has no display here whose width the bar could take.
            content.Width = 940;
            var host = new Window { Content = content, Width = 960, Height = 100, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false };
            KeyboardPopup.FromKeyboardForTest = () => true;
            try
            {
                host.Show();
                PageRenderDump.Settle(dispatcher);
                var order = new List<string>();
                window.Bar.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                for (int i = 0; i < 7; i++)
                {
                    var at = (UIElement)FocusManager.GetFocusedElement(host);
                    order.Add(AutomationProperties.GetAutomationId(at));
                    at.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                }
                Assert.Equal(new[] { "Watch_Sound", "Watch_Volume", "Watch_SoundSettings", "Watch_Settings", "Watch_LeaveFullScreen", "Watch_Stop", "Watch_Sound" }, order);
                Assert.True(window.Bar.IsKeyboardFocusWithin);
                Assert.False(window.Press(Key.Tab));
                window.Rests();
                Assert.True(window.BarShows);
                window.Session.Captured = true;
                window.Rests();
                Assert.False(window.BarShows);
                window.Session.Captured = false;
                window.Bar.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                Assert.True(window.Press(Key.Escape));
                Assert.Equal((false, true), (window.BarShows, window.IsFullScreen));
            }
            finally
            {
                KeyboardPopup.FromKeyboardForTest = null;
                host.Close();
            }
            Assert.True(window.Press(Key.Escape));
            Assert.False(window.IsFullScreen);
        });

        // ─────────────────────────────────────────────
        //  The picture
        // ─────────────────────────────────────────────

        /// <summary>The picture is hidden until it is drawn, and again when the
        /// panel has been drawn under it. It stays when it is back before that.
        /// Hidden, it keeps its size, so its first frame fits.</summary>
        [Fact]
        public void ThePicture_IsHiddenWhileThePanelShows() => Run((window, dispatcher) =>
        {
            void Is(Visibility picture) => Assert.Equal(picture, window.Screen.Visibility);
            Is(Visibility.Hidden);
            Play(window);
            Is(Visibility.Visible);
            window.Session.Hear("""{"type":"held","on":true}""");
            Is(Visibility.Visible);
            window.Session.Hear("""{"type":"held","on":false}""");
            PageRenderDump.Settle(dispatcher);
            Is(Visibility.Visible);
            window.Session.Hear("""{"type":"held","on":true}""");
            PageRenderDump.Settle(dispatcher);
            Is(Visibility.Hidden);
            window.Session.Hear("""{"type":"held","on":false}""");
            Is(Visibility.Visible);
        });

        /// <summary>Windows asks before it starts the screen saver. The answer is
        /// no as long as the picture shows, and only then.</summary>
        [Fact]
        public void TheScreenSaver_WaitsForThePicture() => Run((window, _) =>
        {
            const int Command = 0x0112;
            Assert.False(window.HoldsOff(Command, 0xF140));
            Play(window);
            Assert.True(window.HoldsOff(Command, 0xF140));
            // Windows uses the last four bits for itself.
            Assert.True(window.HoldsOff(Command, 0xF143));
            Assert.False(window.HoldsOff(Command, 0xF060));
            Assert.False(window.HoldsOff(0x0111, 0xF140));
            window.Session.Follow(LinkWatchState.Ended, "stopped");
            Assert.False(window.HoldsOff(Command, 0xF140));
        });

        /// <summary>A click into the picture asks for the keyboard and the mouse.
        /// It cannot be made without the right.</summary>
        [Fact]
        public void ThePicture_CanBeClickedWithTheRightOnly() => Run((window, dispatcher) =>
        {
            void Is(bool there, bool works)
            {
                PageRenderDump.Settle(dispatcher);
                Assert.Equal((there ? Visibility.Visible : Visibility.Collapsed, works), (window.Picture.Visibility, window.Picture.IsEnabled));
            }
            Is(false, false);
            Play(window);
            Is(true, true);
            Assert.Equal(window.Session.Note, AutomationProperties.GetName(window.Picture));
            window.Session.Hear("""{"type":"input","on":false}""");
            Is(true, false);
            window.Session.Follow(LinkWatchState.Interrupted);
            Is(false, false);
        });

        /// <summary>The next press of Enter gives the keyboard and the mouse to
        /// the other PC, so a user of the keyboard sees that it is the picture's
        /// turn. The picture's own window covers all that WPF draws on it, so
        /// that shows right above it, from one side to the other.</summary>
        [Fact]
        public void TheKeyboardsPlace_ShowsAboveThePicture() => Run((window, dispatcher) =>
        {
            const int Width = 800, Height = 600;
            Play(window);
            var content = (FrameworkElement)window.Content;
            window.Content = null;
            var ground = new AdornerDecorator { Child = content };
            ground.Measure(new Size(Width, Height));
            ground.Arrange(new Rect(0, 0, Width, Height));
            PageRenderDump.Settle(dispatcher);
            int top = (int)window.Stage.TranslatePoint(default, ground).Y;
            Assert.InRange(top, 40, 200);
            // The two rows of pixels above the picture.
            int[] Above()
            {
                ground.UpdateLayout();
                var drawn = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
                drawn.Render(ground);
                var pixels = new int[2 * Width];
                drawn.CopyPixels(new Int32Rect(0, top - 2, Width, 2), pixels, 4 * Width, 0);
                return pixels;
            }
            int[] before = Above();
            ShowFocus(window.Picture);
            Assert.Equal(2 * Width, Above().Zip(before).Count(p => p.First != p.Second));
        });

        /// <summary>Draws the keyboard's focus around an element, as WPF does for
        /// a user of the keyboard. Nothing takes the focus.</summary>
        internal static void ShowFocus(FrameworkElement on)
            => AdornerLayer.GetAdornerLayer(on).Add((Adorner)Activator.CreateInstance(
                typeof(KeyboardNavigation).GetNestedType("FocusVisualAdorner", BindingFlags.NonPublic), on, on.FocusVisualStyle));

        // ─────────────────────────────────────────────
        //  The controls
        // ─────────────────────────────────────────────

        /// <summary>A screen reader and an assistant find each control by its
        /// name, and an assistant by its ID.</summary>
        [Fact]
        public void EveryControl_HasANameAndAnId() => Run((window, dispatcher) =>
        {
            void Named(DependencyObject root, int least)
            {
                PageRenderDump.Settle(dispatcher);
                var controls = Controls(root).Where(c => c.Visibility == Visibility.Visible).ToList();
                Assert.True(controls.Count >= least, controls.Count + " controls");
                Assert.Empty(controls.Where(c => string.IsNullOrEmpty(UIElementAutomationPeer.CreatePeerForElement(c)?.GetName())).Select(AutomationProperties.GetAutomationId));
                var ids = controls.Select(AutomationProperties.GetAutomationId).ToList();
                Assert.All(ids, id => Assert.StartsWith("Watch_", id));
                Assert.Equal(ids.Distinct(), ids);
            }
            Named(window.Root, 6);
            Play(window);
            Named(window.Root, 7);
            Named(window.Bar, 6);
            Named(new WatchPictureSettings { DataContext = window.Session }, 9);
            window.Session.Custom = true;
            Named(new WatchPictureSettings { DataContext = window.Session }, 13);
        });

        /// <summary>This PC could not keep up, so it gets less. The flyout says
        /// so below the quality, and nothing changes when it opens. A click on
        /// the quality, though it is the same one again, is for the full
        /// picture.</summary>
        [Fact]
        public void TheFlyout_SaysThatThePictureIsLess() => Run((window, dispatcher) =>
        {
            var session = window.Session;
            session.Quality = RemotePlayQuality.Best;
            WatchPictureSettings Open()
            {
                var flyout = new WatchPictureSettings { DataContext = session };
                PageRenderDump.Settle(dispatcher);
                return flyout;
            }
            var before = Open();
            Assert.Equal(Visibility.Collapsed, before.QualityNote.Visibility);
            session.PictureLags(WatchRoom.All with { Rate = 60 });
            Assert.Equal((Visibility.Visible, session.LessNote), (before.QualityNote.Visibility, before.QualityNote.Text));
            Assert.NotNull(session.LessNote);

            var after = Open();
            Assert.Equal((Visibility.Visible, WatchRoom.All with { Rate = 60 }), (after.QualityNote.Visibility, session.Most));
            Click(after, "Watch_Quality_Best");
            Assert.Equal((Visibility.Collapsed, WatchRoom.All, RemotePlayQuality.Best), (after.QualityNote.Visibility, session.Most, session.Quality));
        });

        /// <summary>What is picked in the flyout reaches the session, and the
        /// flyout shows what was picked before.</summary>
        [Fact]
        public void TheFlyout_ShowsAndTakesThePicks() => Run((window, dispatcher) =>
        {
            Play(window);
            window.Session.Quality = RemotePlayQuality.Best;
            var flyout = new WatchPictureSettings { DataContext = window.Session };
            PageRenderDump.Settle(dispatcher);
            RadioButton Radio(string id) => (RadioButton)Find(flyout, id);
            Assert.True(Radio("Watch_Quality_Best").IsChecked);
            Assert.True(Radio("Watch_Fit_Whole").IsChecked);
            Radio("Watch_Quality_LeastDelay").IsChecked = true;
            Radio("Watch_Fit_Fill").IsChecked = true;
            Assert.Equal((RemotePlayQuality.Fastest, RemotePlayFit.Fill), (window.Session.Quality, window.Session.Fit));
            Assert.False(Radio("Watch_Quality_Best").IsChecked);

            var displays = (ComboBox)Find(flyout, "Watch_Display");
            Assert.Equal((Visibility.Visible, 3, 0), (displays.Visibility, displays.Items.Count, displays.SelectedIndex));
            displays.SelectedIndex = 2;
            Assert.Equal(2, window.Session.Display);
        });

        /// <summary>The fourth choice of the quality is a picture made by hand. Its
        /// rows and the line of what comes are there as long as it is picked. What is
        /// picked in them reaches the session, and stays picked when another display
        /// takes some of the choices away.</summary>
        [Fact]
        public void APictureMadeByHand_HasItsRows() => Run((window, dispatcher) =>
        {
            Play(window);
            var session = window.Session;
            var flyout = new WatchPictureSettings { DataContext = session };
            PageRenderDump.Settle(dispatcher);
            ComboBox[] rows = [.. new[] { "Watch_Resolution", "Watch_Frames", "Watch_Bitrate", "Watch_Codec" }.Select(id => (ComboBox)Find(flyout, id))];
            RadioButton[] qualities = [.. new[] { "LeastDelay", "Balanced", "Best", "Custom" }.Select(id => (RadioButton)Find(flyout, "Watch_Quality_" + id))];
            void Pick(int quality) => ((ISelectionItemProvider)new RadioButtonAutomationPeer(qualities[quality])).Select();
            void Are(int quality, params object[] picked)
            {
                PageRenderDump.Settle(dispatcher);
                Assert.Equal([quality], Enumerable.Range(0, qualities.Length).Where(at => qualities[at].IsChecked == true));
                Assert.Equal((quality == 3, quality == 3), (session.Custom, session.Quality == null));
                Assert.All(rows.Append<FrameworkElement>(flyout.NowLine), row => Assert.Equal(quality == 3 ? Visibility.Visible : Visibility.Collapsed, row.Visibility));
                if (picked.Length > 0) Assert.Equal(picked, rows.Select(row => row.SelectedItem));
            }
            Are(1);
            Pick(3);
            Are(3, "Automatic", "Automatic", "Automatic", "Automatic");
            foreach (var (row, label) in rows.Zip(["1080p", "90", "1.5", "HEVC"])) row.SelectedItem = label;
            Are(3, "1080p", "90", "1.5", "HEVC");
            Assert.Equal((1080, 90, 1500, RemotePlayCodec.Hevc), (session.View.Lines, session.View.Frames, session.View.Kbit, session.View.Codec));
            int before = rows[0].Items.Count;
            session.Display = 2;
            Are(3, "1080p", "90", "1.5", "HEVC");
            Assert.True(rows[0].Items.Count < before);
            Assert.Equal((1080, 90), (session.View.Lines, session.View.Frames));
            Pick(2);
            Are(2);
            session.Custom = true;
            Are(3, "1080p", "90", "1.5", "HEVC");
        });

        /// <summary>The flyout keeps its width when the rows of a picture made by
        /// hand come. A display can have less room than all of it takes. Then it
        /// scrolls, without another stop for the keyboard, and the choices of the
        /// quality go on in a second line.</summary>
        [Fact]
        public void TheFlyout_FitsASmallDisplay() => Run((window, dispatcher) =>
        {
            const double Any = double.PositiveInfinity, Low = 300, Less = 100;
            Play(window);
            var flyout = new WatchPictureSettings { DataContext = window.Session };
            Size Takes(double width, double height)
            {
                for (int i = 0; i < 2; i++) // rows come and go with the data, which is there only after a first layout
                {
                    flyout.Measure(new Size(width, height));
                    flyout.Arrange(new Rect(flyout.DesiredSize));
                    PageRenderDump.Settle(dispatcher);
                }
                return flyout.DesiredSize;
            }
            double width = Takes(Any, Any).Width;
            window.Session.Custom = true;
            var whole = Takes(Any, Any);
            Assert.InRange(whole.Width, width - 1, width + 1); // the word that is picked is bold
            Assert.Equal(0, flyout.Scroll.ScrollableHeight);
            Assert.Equal((Low, false), (Takes(Any, Low).Height, flyout.Scroll.Focusable));
            Assert.InRange(flyout.Scroll.ScrollableHeight, whole.Height - Low - 1, whole.Height - Low + 1);
            var narrow = Takes(width - Less, Any);
            Assert.True(narrow.Height > whole.Height);
            Assert.All(Controls(flyout), control => Assert.InRange(control.TranslatePoint(new Point(control.ActualWidth, 0), flyout).X, 0, width - Less));
        });

        /// <summary>The session hears when the flyout opens and closes, since it
        /// counts what comes only as long as somebody can read it.</summary>
        [Fact]
        public void TheFlyout_SaysThatItIsOpen() => Run((window, _) =>
        {
            const int Popup = unchecked((int)0x80000000); // WS_POPUP, without WS_VISIBLE
            var flyout = new WatchPictureSettings { DataContext = window.Session };
            Assert.False(window.Session.SettingsShow);
            using (new HwndSource(new HwndSourceParameters("PadForge test") { WindowStyle = Popup, Width = 600, Height = 500 }) { RootVisual = flyout })
                Assert.True(window.Session.SettingsShow);
            Assert.False(window.Session.SettingsShow);
        });

        /// <summary>The two buttons of settings make their flyouts, and the sound's
        /// button and slider are the session's.</summary>
        [Fact]
        public void TheStrip_IsTheSessions() => Run((window, dispatcher) =>
        {
            Play(window);
            PageRenderDump.Settle(dispatcher);
            Click(window.Strip, "Watch_Settings");
            Click(window.Strip, "Watch_SoundSettings");
            var sound = (ToggleButton)Find(window.Strip, "Watch_Sound");
            var volume = (Slider)Find(window.Strip, "Watch_Volume");
            Assert.Equal((true, 100.0, true), (sound.IsChecked, volume.Value, volume.IsEnabled));
            sound.IsChecked = false;
            volume.Value = 40;
            PageRenderDump.Settle(dispatcher);
            Assert.Equal((false, 40, false), (window.Session.Sound, window.Session.Volume, volume.IsEnabled));
        });

        // ─────────────────────────────────────────────
        //  The end
        // ─────────────────────────────────────────────

        /// <summary>Whatever happens at the moment, closing the window ends
        /// it.</summary>
        [Fact]
        public void TheWindow_ClosesInEachState() => PageRenderDumpPages.WithApp((_, dispatcher) =>
        {
            var ways = new List<(string What, Action<WatchWindow> Do)>
            {
                ("title bar", window => window.Close()),
                ("Stop", window => { Play(window); PageRenderDump.Settle(dispatcher); Click(window.Strip, "Watch_Stop"); }),
                ("Cancel", window => { PageRenderDump.Settle(dispatcher); Click(window.Cover, "Watch_Close"); }),
                ("full screen", window => { Play(window); window.IsFullScreen = true; window.Close(); }),
                ("no decoder", window => { window.Session.PictureFails(WatchPlayer.NoDecoder); PageRenderDump.Settle(dispatcher); Click(window.Cover, "Watch_Close"); }),
            };
            foreach (var state in Enum.GetValues<LinkWatchState>())
                ways.Add((state.ToString(), window => { window.Session.Follow(state); window.Close(); }));
            foreach (var (what, close) in ways)
            {
                var window = Open();
                int closed = 0;
                window.Closed += (_, _) => closed++;
                close(window);
                Assert.True((closed, window.Session.Watch, window.BarShows && window.FullScreenBar.IsOpen) is (1, null, false), what);
                // What was on its way comes to a window that is gone.
                window.Session.PictureShows();
                window.Session.Captured = true;
                PageRenderDump.Settle(dispatcher);
            }
        }, TimeSpan.FromMinutes(2), "the test of the watching window's end timed out");

        // ─────────────────────────────────────────────
        //  The place
        // ─────────────────────────────────────────────

        /// <summary>The first window is in the middle of the display, has the
        /// shape of the picture without bars, and is never larger than the
        /// display. The title bar and the strip take 89 above the
        /// picture.</summary>
        [Theory]
        // 1920 by 1080 with a taskbar: 16:9, 16:10, two displays wide, a display that stands.
        [InlineData(0, 0, 1920, 1032, 1.0, 16.0 / 9, 1310, 826)]
        [InlineData(0, 0, 1920, 1032, 1.0, 16.0 / 10, 1179, 826)]
        [InlineData(0, 0, 1920, 1032, 1.0, 32.0 / 9, 1536, 521)]
        [InlineData(0, 0, 1920, 1032, 1.0, 9.0 / 16, 720, 826)]
        // 3840 by 2160 at 150 %, to the left of the main display.
        [InlineData(-3840, -200, 0, 1888, 1.5, 16.0 / 9, 2732, 1670)]
        // Less room than the window's least size.
        [InlineData(0, 0, 640, 360, 1.0, 16.0 / 9, 640, 360)]
        public void TheFirstPlace_HasThePicturesShape(int left, int top, int right, int bottom, double scale, double shape, int width, int height)
        {
            var area = new FlyoutPlacement.WorkArea(left, top, right, bottom, scale);
            var place = WatchPlace.First(area, shape, 89, new Size(720, 400));
            Assert.Equal((width, height), (place.Width, place.Height));
            Assert.Equal((left + (right - left - width) / 2, top + (bottom - top - height) / 2), (place.Left, place.Top));
        }

        /// <summary>A window comes back where it stood. When its display is gone
        /// or has less room now, it comes as near to that as it can, and all of
        /// it is there.</summary>
        [Theory]
        // Unchanged. From a display to the right, and from one to the left. A display with less room.
        [InlineData(300, 100, 1310, 826, 300, 100, 1310, 826)]
        [InlineData(2500, 150, 1310, 826, 610, 150, 1310, 826)]
        [InlineData(-1800, -40, 1310, 826, 0, 0, 1310, 826)]
        [InlineData(100, 100, 2400, 1300, 0, 0, 1920, 1032)]
        public void AKeptPlace_IsAllOnTheDisplay(int left, int top, int width, int height, int newLeft, int newTop, int newWidth, int newHeight)
        {
            var kept = new WatchPlace(left, top, width, height, Maximized: true);
            Assert.Equal(new WatchPlace(newLeft, newTop, newWidth, newHeight, Maximized: true), kept.Inside(new FlyoutPlacement.WorkArea(0, 0, 1920, 1032, 1)));
        }

        /// <summary>A small display can have less room than the window's least
        /// size. All of the window is on it then, too.</summary>
        [Fact]
        public void ASmallDisplay_HasAllOfTheWindow() => Run((window, _) =>
        {
            new WindowInteropHelper(window).EnsureHandle();
            var area = FlyoutPlacement.Of(window);
            var small = area with { Right = area.Left + (int)(600 * area.Scale), Bottom = area.Top + (int)(300 * area.Scale) };
            var saved = FlyoutPlacement.MonitorSeam;
            FlyoutPlacement.MonitorSeam = _ => small;
            try { window.PutBack(new WatchPlace(area.Left + 40, area.Top + 50, (int)(800 * area.Scale), (int)(500 * area.Scale))); }
            finally { FlyoutPlacement.MonitorSeam = saved; }
            window.Close();
            Assert.Equal(new WatchPlace(small.Left, small.Top, small.Width, small.Height), window.Place);
        });

        /// <summary>The next window for the same PC opens where this one was
        /// closed, and maximized when it was. Full screen is not kept, only what
        /// the window was before it.</summary>
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void AWindowThatCloses_SaysWhereItStood(bool maximized, bool fullScreen) => Run((window, _) =>
        {
            Assert.Null(window.Place);
            // It has a handle now, and nobody sees it, because it is never shown.
            new WindowInteropHelper(window).EnsureHandle();
            var area = FlyoutPlacement.Of(window);
            var place = new WatchPlace(area.Left + 40, area.Top + 50, (int)(800 * area.Scale), (int)(500 * area.Scale));
            window.PutBack(place);
            if (maximized) window.WindowState = WindowState.Maximized;
            window.IsFullScreen = fullScreen;
            window.Close();
            Assert.Equal(place with { Maximized = maximized }, window.Place);
        });

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        private static void MoveTo(WatchWindow window, int left, int top)
        {
            const uint NoSize = 0x0001, NoOrder = 0x0004, NoActivate = 0x0010;
            Assert.True(SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, left, top, 0, 0, NoSize | NoOrder | NoActivate));
        }

        /// <summary>A window nobody sees tells of no change by itself.</summary>
        private static void Becomes(WatchWindow window, WindowState state)
        {
            window.WindowState = state;
            typeof(Window).GetMethod("OnStateChanged", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, [EventArgs.Empty]);
        }

        /// <summary>The first place, for a picture of 16 by 9, on the display
        /// that is there.</summary>
        private static (WatchPlace First, FlyoutPlacement.WorkArea Area) PutFirst(WatchWindow window)
        {
            new WindowInteropHelper(window).EnsureHandle();
            window.Head.Measure(new Size(window.MinWidth, double.PositiveInfinity));
            var area = FlyoutPlacement.Of(window);
            window.PutFirst(area, 16.0 / 9);
            return (First(window, area, 16.0 / 9), area);
        }

        private static WatchPlace First(WatchWindow window, FlyoutPlacement.WorkArea area, double shape)
            => WatchPlace.First(area, shape, window.Head.DesiredSize.Height, new Size(window.MinWidth, window.MinHeight));

        /// <summary>The user minimizes or maximizes the window, or takes full
        /// screen, while somebody at the other PC has yet to press Allow. The
        /// window takes the shape of that PC's display when it is a window
        /// again.</summary>
        [Theory]
        [InlineData(WindowState.Minimized, false)]
        [InlineData(WindowState.Maximized, false)]
        [InlineData(WindowState.Maximized, true)]
        public void TheShape_WaitsForTheWindow(WindowState meanwhile, bool fullScreen) => Run((window, dispatcher) =>
        {
            var (first, area) = PutFirst(window);
            // Windows keeps a minimized window far off every display.
            MoveTo(window, -32000, -32000);
            if (fullScreen) window.IsFullScreen = true;
            else Becomes(window, meanwhile);
            window.Session.Hear("""{"type":"allowed","input":true,"displays":[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1600,"main":true}]}""");
            PageRenderDump.Settle(dispatcher);

            MoveTo(window, first.Left, first.Top);
            if (fullScreen) window.IsFullScreen = false;
            Becomes(window, WindowState.Normal);
            PageRenderDump.Settle(dispatcher);
            window.Close();
            Assert.Equal(First(window, area, 1.6), window.Place);
            Assert.NotEqual(first, window.Place);
        });

        /// <summary>The window closes while it is minimized. Where it put itself
        /// is not kept, since the other PC never said its shape. Where the user
        /// put it is.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AMinimizedWindowThatCloses_KeepsOnlyTheUsersPlace(bool moved) => Run((window, _) =>
        {
            var (first, _) = PutFirst(window);
            if (moved) MoveTo(window, first.Left + 30, first.Top + 20);
            window.WindowState = WindowState.Minimized;
            window.Close();
            Assert.Equal(moved ? first with { Left = first.Left + 30, Top = first.Top + 20 } : (WatchPlace?)null, window.Place);
        });

        /// <summary>A maximized window hangs over the display by its frame. The
        /// picture is moved in by just as much, so each of its pixels is one of
        /// the display's.</summary>
        [Fact]
        public void ThePicture_IsMovedInByWhatHangsOver()
        {
            Assert.Equal(new Thickness(8, 8, 8, 8), WatchWindow.Overhang(new WatchPlace(-8, -8, 1936, 1096), new Int32Rect(0, 0, 1920, 1080), 1));
            Assert.Equal(new Thickness(8.8, 8.8, 8.8, 8.8), WatchWindow.Overhang(new WatchPlace(1909, -11, 2582, 1462), new Int32Rect(1920, 0, 2560, 1440), 1.25));
            Assert.Equal(default, WatchWindow.Overhang(new WatchPlace(0, 0, 1920, 1080), new Int32Rect(0, 0, 1920, 1080), 1));
            // Windows may leave a row free for a taskbar that hides.
            Assert.Equal(default, WatchWindow.Overhang(new WatchPlace(0, 0, 1920, 1079), new Int32Rect(0, 0, 1920, 1080), 1));
        }

        private static IEnumerable<FrameworkElement> Controls(DependencyObject root)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                if (child is Popup) continue;
                if (child is ButtonBase or Slider or ComboBox) yield return (FrameworkElement)child;
                else foreach (var below in Controls(child)) yield return below;
            }
        }

        private static FrameworkElement Find(DependencyObject root, string id) => Controls(root).Single(c => AutomationProperties.GetAutomationId(c) == id);

        private static void Click(DependencyObject root, string id)
        {
            var button = (ButtonBase)Find(root, id);
            if (button.Command != null) button.Command.Execute(null);
            else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
    }
}
