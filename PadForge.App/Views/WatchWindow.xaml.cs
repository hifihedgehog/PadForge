using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Common.Crosshairs;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;
using PadForge.Services.TouchController;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace PadForge.Views
{
    /// <summary>
    /// The window in which the user watches another PC and plays on it. What it
    /// says and offers is its <see cref="WatchSession"/>'s. The window has the
    /// picture's place, full screen, and the keyboard and mouse that go over.
    ///
    /// <para>The picture is a window of its own that Windows draws over all that
    /// WPF draws here. So the bar has a strip of its own above the picture, and
    /// in full screen it is a popup, which is a window too.</para>
    /// </summary>
    public partial class WatchWindow : FluentWindow
    {
        /// <summary>Set by the test host: no window, no popup, and no player but
        /// a test's own. A test's window counts as the one in front.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>The shape of most displays, until the other PC has said its
        /// own.</summary>
        private const double Usual = 16.0 / 9;

        /// <summary>So near the display's top edge, in DIPs, the pointer brings
        /// the bar.</summary>
        private const double TopEdge = 2;

        private const int WM_SYSCOMMAND = 0x0112, SC_SCREENSAVE = 0xF140;
        private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

        private readonly Func<LinkWatch, WatchPlayer> _play;
        private readonly WatchCapture _capture;
        private readonly WatchOutputs _outputs;
        /// <summary>Runs in full screen until the pointer has rested for so
        /// long.</summary>
        private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromSeconds(3) };

        private WatchPlayer _player;
        /// <summary>Where the window put itself, until the other PC has said the
        /// shape of its display.</summary>
        private WatchPlace? _first;
        private bool _fullScreen, _barShows;
        /// <summary>What the window was before full screen.</summary>
        private WindowState _before;
        private Point _pointer;

        /// <param name="name">The other PC, as the user knows it.</param>
        /// <param name="view">What the user picked for it before.</param>
        /// <param name="volume">0 to 100.</param>
        /// <param name="watch">Makes a watch for a picture of that width and
        /// height, in pixels, on a display of that refresh rate.</param>
        /// <param name="play">Test seam: makes the player of a watch.</param>
        /// <param name="take">Test seam: makes what gives the keyboard and the
        /// mouse to the stream that runs.</param>
        /// <param name="outputs">Test seam: how each output of this PC is
        /// heard.</param>
        internal WatchWindow(string name, RemotePlayView view, int volume, Func<int, int, double, LinkWatch> watch,
            Func<LinkWatch, WatchPlayer> play = null, Func<Func<PlayInputSender>, WatchCapture> take = null, WatchOutputs outputs = null)
        {
            InitializeComponent();
            _outputs = outputs ?? WatchOutputs.Shared;
            Session = new WatchSession(name, view, volume, () =>
            {
                var room = Room();
                return watch(room.Width, room.Height, room.Rate);
            }, action => Dispatcher.BeginInvoke(action))
            {
                OnScreen = () => _player?.Showing,
                // A graphics card that cannot decode it leaves nothing to do about
                // it, so nothing is said then.
                HdrNow = () => _player is { Showing: not null } player && player.HdrHere == player.HdrDisplay ? (player.HdrHere, player.ShowsHdr) : null,
                Output = new WatchOutput(_outputs),
            };
            Session.Output.Reshaped += () => _player?.Reshape();
            PlayInputSender To() => Session.Watch is { State: LinkWatchState.Watching } running ? running.Input : null;
            _capture = take?.Invoke(To) ?? new WatchCapture(To);
            _play = play ?? (OffLimitsForTest ? null : made => new WatchPlayer(made));
            ShowName();
            Root.DataContext = Session;

            Session.PropertyChanged += Follow;
            Session.Leaves += Close;
            // A new one may run already when the end of the last one is told.
            _capture.Ended += _ => Session.Captured = _capture.Runs;
            Stage.SizeChanged += (_, _) => TellRoom();
            StateChanged += (_, _) => _player?.LookNow();
            Strip.FullScreenAsked += () => IsFullScreen = true;
            Bar.FullScreenAsked += () => IsFullScreen = false;
            Bar.Needed += ShowBar;
            // In the middle of the top edge. From right to left, a target's
            // corner is its right one.
            FullScreenBar.CustomPopupPlacementCallback = (bar, stage, _) =>
                [new(new Point((FlowDirection == FlowDirection.RightToLeft ? -stage.Width - bar.Width : stage.Width - bar.Width) / 2, 0), PopupPrimaryAxis.None)];
            _rest.Tick += (_, _) => Rests();
        }

        internal WatchSession Session { get; }

        private void ShowName()
        {
            Title = Session.Name + " - PadForge";
            HeadName.Text = Session.Name;
        }

        private IntPtr Handle => new WindowInteropHelper(this).Handle;

        // ─────────────────────────────────────────────
        //  Open and close
        // ─────────────────────────────────────────────

        /// <summary>Shows the window and asks the other PC.</summary>
        /// <param name="beside">The window whose button was pressed. A window
        /// without a place opens on its display.</param>
        /// <param name="kept">Where this PC's window stood the last time, or
        /// null.</param>
        internal void Open(Window beside, WatchPlace? kept)
        {
            Place = kept;
            if (!OffLimitsForTest)
            {
                new WindowInteropHelper(this).EnsureHandle();
                Head.Measure(new Size(MinWidth, double.PositiveInfinity));
                var area = FlyoutPlacement.Of(beside);
                void Put()
                {
                    if (kept is { } place) PutBack(place);
                    else PutFirst(area, Usual);
                }
                Put();
                if (kept is { Maximized: true }) WindowState = WindowState.Maximized;
                Show();
                // On a display of another scale Windows gives the window another
                // size on its way there.
                if (WindowState == WindowState.Normal) Put();
            }
            Session.Begin();
        }

        internal void PutFirst(FlyoutPlacement.WorkArea area, double shape)
        {
            Fit(area);
            Move(WatchPlace.First(area, shape, Head.DesiredSize.Height, new Size(MinWidth, MinHeight)));
            _first = Stands();
        }

        /// <summary>Where the window stood, or on the display nearest to that
        /// when its own is gone.</summary>
        internal void PutBack(WatchPlace place)
        {
            Move(place);
            var area = FlyoutPlacement.Of(this);
            Fit(area);
            Move(place.Inside(area));
        }

        /// <summary>A small display can have less room than the window's least
        /// size.</summary>
        private void Fit(FlyoutPlacement.WorkArea area)
            => (MinWidth, MinHeight) = (Math.Min(MinWidth, area.Width / area.Scale), Math.Min(MinHeight, area.Height / area.Scale));

        private void Move(WatchPlace to) => SetWindowPos(Handle, IntPtr.Zero, to.Left, to.Top, to.Width, to.Height, SWP_NOZORDER | SWP_NOACTIVATE);

        private WatchPlace Stands()
        {
            GetWindowRect(Handle, out RECT r);
            return new WatchPlace(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }

        /// <summary>The window takes the shape of the other PC's display, once
        /// that is known, unless the user has given it another place or size.
        /// While it is minimized, maximized or in full screen it has none to
        /// change, and it takes the shape when it is back.</summary>
        private void TakeShape()
        {
            if (_first == null || WindowState != WindowState.Normal || Session.Proportions is not { } shape) return;
            if (_first == Stands()) PutFirst(FlyoutPlacement.Of(this), shape);
            _first = null;
        }

        /// <summary>Where this PC's window stands the next time, or null while
        /// nobody knows better than <see cref="WatchPlace.First"/>. A window that
        /// closes sets it.</summary>
        internal WatchPlace? Place { get; private set; }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (Handle == IntPtr.Zero) return;
            var place = WindowState == WindowState.Normal ? Stands() : StoodBefore();
            if (place != _first) Place = place;
        }

        /// <summary>The place from before the window was maximized, minimized or
        /// in full screen. WPF gives it in DIPs.</summary>
        private WatchPlace StoodBefore()
        {
            var (before, scale) = (RestoreBounds, VisualTreeHelper.GetDpi(this).DpiScaleX);
            return new WatchPlace((int)Math.Round(before.Left * scale), (int)Math.Round(before.Top * scale),
                (int)Math.Round(before.Width * scale), (int)Math.Round(before.Height * scale),
                (_fullScreen ? _before : WindowState) == WindowState.Maximized);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            Session.PropertyChanged -= Follow;
            _rest.Stop();
            FullScreenBar.IsOpen = false;
            _capture.Dispose();
            Session.End();
            Session.Output.End();
            PutAway();
        }

        // ─────────────────────────────────────────────
        //  The picture
        // ─────────────────────────────────────────────

        private void Follow(object sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(WatchSession.Name): ShowName(); break;
                case nameof(WatchSession.Watch): TakeWatch(); break;
                case nameof(WatchSession.Panel): TakePanel(); break;
                case nameof(WatchSession.CanControl): if (!Session.CanControl) _capture.End(); break;
                case nameof(WatchSession.Captured): ShowBar(); break;
                case nameof(WatchSession.Sound) or nameof(WatchSession.Volume) or nameof(WatchSession.Channels) or nameof(WatchSession.Fit) or nameof(WatchSession.Hdr):
                    Tune();
                    break;
                case nameof(WatchSession.Displays): TakeShape(); break;
                case nameof(WatchSession.Quality) or nameof(WatchSession.Resolution) or nameof(WatchSession.FrameRate) or nameof(WatchSession.Codec) or nameof(WatchSession.Most):
                    Tune();
                    TellRoom();
                    break;
            }
        }

        /// <summary>Another watch, or none after an end. The last picture stays
        /// until the panel hides it, or the window would be black for a
        /// moment.</summary>
        private void TakeWatch()
        {
            if (Session.Watch == null && Screen.Visibility == Visibility.Visible) return;
            PutAway();
            if (Session.Watch is not { } watch || _play == null) return;
            Behind.Source = null;
            var player = _player = _play(watch);
            player.Shows += Session.PictureShows;
            player.Fails += Session.PictureFails;
            player.Moves += TellRoom;
            player.Lags += Session.PictureLags;
            player.ShapeOf = _outputs.ShapeOf;
            player.OutputChanged += () => Dispatcher.BeginInvoke(() => { if (player == _player) TakeOutput(); });
            TakeOutput(); // the speaker has a thread of its own, and may have been first
            Tune();
            Screen.Child = player.Element;
        }

        /// <summary>The speaker is open on another output, which has settings of
        /// its own.</summary>
        private void TakeOutput()
        {
            var (id, name, channels) = _player.Output;
            Session.Output.Take(id, name, channels);
        }

        private void PutAway()
        {
            _player?.Dispose();
            _player = null;
        }

        private void Tune()
        {
            if (_player == null) return;
            _player.Sound = Session.Sound;
            _player.Volume = Session.Volume / 100.0;
            _player.Channels = Session.Channels;
            _player.Hdr = Session.Hdr;
            _player.Fill = Session.Fit == RemotePlayFit.Fill;
            _player.Takes = Session.Takes;
        }

        private void TakePanel()
        {
            if (Session.Panel == null)
            {
                Screen.Visibility = Visibility.Visible;
                return;
            }
            if (Screen.Visibility != Visibility.Visible) return;
            Behind.Source = _player?.Still() ?? Behind.Source;
            Stage.Cursor = null;
            // The picture lies over the panel until that is drawn. The window
            // would be black for a moment otherwise.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (Session.Panel == null) return;
                Screen.Visibility = Visibility.Hidden;
                if (Session.Watch == null) PutAway();
            });
        }

        /// <summary>The room for the picture, in the pixels and at the refresh rate
        /// of the display, or what the user's picks and this PC make of
        /// that.</summary>
        private WatchRoom Room()
        {
            // The strip above the picture can still be on the display that the
            // window comes from.
            GetWindowRect(Screen.Child is HwndHost { Handle: not 0 } picture ? picture.Handle : Handle, out RECT at);
            Session.Hertz = TouchControllerOverlay.RefreshAt(at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top);
            var dpi = VisualTreeHelper.GetDpi(this);
            return Session.Room((int)Math.Round(Stage.ActualWidth * dpi.DpiScaleX), (int)Math.Round(Stage.ActualHeight * dpi.DpiScaleY));
        }

        /// <summary>The other PC sends its picture for this room. A minimized
        /// window has none, and keeps the one it had.</summary>
        private void TellRoom()
        {
            if (WindowState == WindowState.Minimized) return;
            var room = Room();
            Session.Watch?.Resize(room.Width, room.Height, room.Rate);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            TellRoom();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            if (ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark) SayDark(true);
            HwndSource.FromHwnd(Handle)?.AddHook((IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                handled |= HoldsOff(message, wParam);
                return IntPtr.Zero;
            });
        }

        /// <summary>Windows fills what a window has not drawn yet, at its start
        /// and for a frame or two at a new size, with white, or with black once
        /// the window has said that it is dark. The main window's backdrop says
        /// so for it, and this window has none.</summary>
        private void SayDark(bool dark)
        {
            int said = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref said, sizeof(int));
        }

        /// <summary>Windows asks the window in front before it starts the screen
        /// saver. While the picture shows, the answer is no.</summary>
        internal bool HoldsOff(int message, IntPtr command)
            => message == WM_SYSCOMMAND && (command.ToInt64() & 0xFFF0) == SC_SCREENSAVE && Session.Panel == null;

        // ─────────────────────────────────────────────
        //  Keyboard and mouse
        // ─────────────────────────────────────────────

        private void Picture_Click(object sender, RoutedEventArgs e)
        {
            Session.Clicked(_capture.Start(Handle));
            ShowBar();
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            _capture.End();
            BarShows = false;
            if (Strip.Flyout is { IsOpen: true } open) open.IsOpen = false;
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            if (Stage.IsMouseOver && PressPicture(e.StylusDevice == null)) e.Handled = true;
        }

        /// <summary>A press on the picture. A finger and a pen take no keyboard
        /// and no mouse, and without the right to control the other PC the mouse
        /// takes none either. In full screen such a press brings the bar with
        /// its note, since a finger cannot rest at the top edge. False for a
        /// press that goes on to a click.</summary>
        internal bool PressPicture(bool byMouse)
        {
            if (Session.Panel != null || byMouse && Session.CanControl) return false;
            ShowBar();
            return true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointerAt(e.GetPosition(Stage));
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (Press(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, e.IsRepeat)) e.Handled = true;
        }

        /// <summary>A key while this PC has its keyboard. True for the window's
        /// own keys.</summary>
        internal bool Press(Key key, ModifierKeys with = ModifierKeys.None, bool again = false)
        {
            if ((key, with) is (Key.F11, ModifierKeys.None) or (Key.Enter, ModifierKeys.Alt))
            {
                if (!again) IsFullScreen = !IsFullScreen;
                return true;
            }
            if (!_fullScreen) return false;
            bool atBar = BarShows && Bar.IsKeyboardFocusWithin;
            if (key == Key.Escape)
            {
                if (atBar) BarShows = false;
                else IsFullScreen = false;
                return true;
            }
            if (key != Key.Tab || Session.Panel != null || atBar) return false;
            ShowBar();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { Bar.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); });
            return true;
        }

        // ─────────────────────────────────────────────
        //  Full screen
        // ─────────────────────────────────────────────

        /// <summary>The picture alone, on all of the display the window is
        /// on.</summary>
        internal bool IsFullScreen
        {
            get => _fullScreen;
            set
            {
                if (value == _fullScreen) return;
                if (value)
                {
                    // The picture lies on black in a light theme too.
                    SayDark(true);
                    _before = WindowState;
                    WindowStyle = WindowStyle.None;
                    foreach (var state in MainWindow.FullScreenEnterPath(WindowState)) WindowState = state;
                    _fullScreen = true;
                }
                else
                {
                    _fullScreen = false;
                    WindowStyle = WindowStyle.SingleBorderWindow;
                    // Through Normal, as on the way in: a maximized window would
                    // keep the place it had over the taskbar.
                    WindowState = WindowState.Normal;
                    WindowState = _before;
                    SayDark(ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark);
                }
                Head.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
                // wpf-ui's title bar takes the pointer where it was, even while
                // it is collapsed.
                HeadBar.IsHitTestVisible = !value;
                LieOnDisplay();
                if (value)
                {
                    // The bar's popup takes its place once, when it opens.
                    UpdateLayout();
                    ShowBar();
                    return;
                }
                BarShows = false;
                _rest.Stop();
                Stage.Cursor = null;
            }
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            if (_fullScreen && WindowState == WindowState.Normal)
            {
                // Windows took the window out of full screen, as the Windows key
                // with Down does.
                _before = WindowState.Normal;
                IsFullScreen = false;
            }
            else LieOnDisplay();
            // The shape may have come, and the room may have changed, while the
            // window was minimized. The way out of full screen can pass through
            // Normal to Maximized, so this waits for the state it ends in.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                TakeShape();
                TellRoom();
            });
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            LieOnDisplay();
        }

        /// <summary>Lays the picture on the display's own pixels. The frame of a
        /// maximized window hangs over the display's edges, and wpf-ui keeps the
        /// content on the display by numbers for the main display's scale, which
        /// can be a pixel off on another one. A minimized window lies far off
        /// every display.</summary>
        private void LieOnDisplay()
        {
            if (!_fullScreen || WindowState == WindowState.Minimized) return;
            var window = Stands();
            var over = Overhang(window, DisplayBounds.At(window.Left + window.Width / 2, window.Top + window.Height / 2), VisualTreeHelper.GetDpi(this).DpiScaleX);
            for (var above = VisualTreeHelper.GetParent(Root); above != null; above = VisualTreeHelper.GetParent(above))
            {
                if (above is not ClientAreaBorder frame) continue;
                // Windows 10 draws a line around the window. It lies on the part
                // that hangs over.
                var line = frame.BorderThickness;
                frame.SetCurrentValue(Border.PaddingProperty, new Thickness(Math.Max(0, over.Left - line.Left), Math.Max(0, over.Top - line.Top),
                    Math.Max(0, over.Right - line.Right), Math.Max(0, over.Bottom - line.Bottom)));
                return;
            }
        }

        /// <summary>How far a window hangs over its display on each side, in
        /// DIPs.</summary>
        internal static Thickness Overhang(WatchPlace window, Int32Rect display, double scale) => new(
            Math.Max(0, display.X - window.Left) / scale,
            Math.Max(0, display.Y - window.Top) / scale,
            Math.Max(0, window.Left + window.Width - display.X - display.Width) / scale,
            Math.Max(0, window.Top + window.Height - display.Y - display.Height) / scale);

        /// <summary>The bar is there in full screen.</summary>
        internal bool BarShows
        {
            get => _barShows;
            private set
            {
                if (value == _barShows) return;
                _barShows = value;
                if (!value && Bar.IsKeyboardFocusWithin) Focus();
                FullScreenBar.IsOpen = value && !OffLimitsForTest;
            }
        }

        /// <summary>Brings the bar for as long as the user needs it. It says how
        /// to get the keyboard and the mouse back, too, so it also comes when
        /// they go over.</summary>
        private void ShowBar()
        {
            if (!_fullScreen || !(IsActive || OffLimitsForTest)) return;
            BarShows = true;
            Moves();
        }

        /// <summary>The pointer is there now. WPF says so after a change of the
        /// layout as well, so the same place is no move.</summary>
        internal void PointerAt(Point place)
        {
            if (!_fullScreen || place == _pointer) return;
            _pointer = place;
            if (place.Y < TopEdge) ShowBar();
            else Moves();
        }

        private void Moves()
        {
            Stage.Cursor = null;
            _rest.Stop();
            _rest.Start();
        }

        /// <summary>The pointer has not moved for a while. The bar goes, unless
        /// the user is at it, and the pointer goes from the picture. While the
        /// keyboard and the mouse work on the other PC, the pointer may stand
        /// on the bar and nobody is at it.</summary>
        internal void Rests()
        {
            if (Bar.InUse && !Session.Captured) return;
            _rest.Stop();
            BarShows = false;
            if (Session.Panel == null) Stage.Cursor = Cursors.None;
        }
    }
}
