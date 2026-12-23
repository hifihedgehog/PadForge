using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PadForge.Resources.Strings;
using PadForge.Services;

namespace PadForge.Views
{
    public partial class ProfileSwitchOverlay : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        private const string ProfileIcon = "\uE8F1";
        private const string InitializingIcon = "\uE895";
        private const string ActiveIcon = "\uE73E";
        private const string OfflineIcon = "\uE7BA";
        private const string VCsEnabledIcon = "\uE73E";   // the checkmark ActiveIcon draws
        private const string VCsDisabledIcon = "\uE7E8";  // Cancel glyph
        private const string WatchedIcon = "\uEA6C";      // Remote Play's own glyph

        // The slide's travel, which takes the flyout below the clip boundary.
        private const double SlideTravel = 80;

        // The amber of the offline line's glyph, which a device that
        // disconnects is drawn in too, and the green of the check for the
        // controllers turned on, which a device that connects takes. A device
        // no virtual controller uses shows its kind in the same gold (#623).
        // Green, gold and red are the app's colors for health.
        private static readonly Color OfflineAmber = Color.FromRgb(0xFF, 0xB9, 0x00);
        private static readonly Color EnabledGreen = Color.FromRgb(0x37, 0xC8, 0x52);
        private static readonly Color DisabledRed = Color.FromRgb(0xE8, 0x1B, 0x1C);

        /// <summary>How long a device overlay stays: one that connected the
        /// Duration, and a drop, a burst of drops or a device that keeps
        /// disconnecting, the overlay that matters more, twice as long (#600
        /// item 42, #623).</summary>
        internal static TimeSpan DeviceOverlayTime(bool connected, TimeSpan duration) => connected ? duration : duration + duration;

        /// <summary>How long the profile, the controllers turned on or off
        /// and a connect stay, from the Overlays page's Duration (#623).
        /// InputService sets it before each show.</summary>
        internal TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(ViewModels.DashboardViewModel.OverlayDurationStart);

        /// <summary>Where the overlays show (#623): this window, RivaTuner, or
        /// both. InputService sets it before each show. With RivaTuner alone
        /// the window stays hidden, and every state still runs its course on
        /// the same timers, since the device overlays take turns by
        /// them.</summary>
        internal OverlayOutput Output { get; set; } = OverlayOutput.Window;

        /// <summary>The RivaTuner entry the two flyouts share, or null in a
        /// test.</summary>
        internal RtssLines Rtss { get; set; }

        private bool UsesWindow => Output != OverlayOutput.RivaTuner;

        private bool UsesRivaTuner => Output != OverlayOutput.Window;

        // The monitor the flyout was last put on, for a window WPF sizes
        // again on a monitor of another scale.
        private FlyoutPlacement.WorkArea? _placedOn;

        private readonly DispatcherTimer _dismissTimer;
        private readonly DispatcherTimer _initMonitorTimer;
        private readonly TranslateTransform _slideTransform;
        private bool _showingInitializing;

        /// <summary>What the flyout shows, from the call that shows it until
        /// the window has slid away and is hidden, or until its time ends
        /// with RivaTuner alone. A profile switch keeps its state through
        /// Initializing, Forging and the offline line.</summary>
        private enum Showing { Nothing, Profile, VirtualControllers, DeviceOverlay, Watched }

        private Showing _showing;

        // Counts every state shown. A slide away that began under an earlier
        // state leaves the window to the one shown since.
        private int _shows;

        // A slide away runs: the dismiss timer has fired and the window has
        // not yet been hidden.
        private bool _slidingAway;

        /// <summary>Whether the flyout shows anything.</summary>
        public bool IsUp => _showing != Showing.Nothing;

        /// <summary>Whether what it shows is a device overlay (#600).</summary>
        public bool IsShowingDeviceOverlay => _showing == Showing.DeviceOverlay;

        /// <summary>Whether the shift-layer flyout, which stands in the same
        /// place, gives way to what it shows: a device overlay, or who
        /// started to watch this PC.</summary>
        public bool LayerGivesWay => _showing is Showing.DeviceOverlay or Showing.Watched;

        public Func<(bool anyInitializing, bool allReady)> CheckInitState { get; set; }
        public Func<bool> CheckAnyOffline { get; set; }

        public ProfileSwitchOverlay()
        {
            InitializeComponent();

            // Slide animation transform on the inner FlyoutPanel; ClipPanel clips it.
            _slideTransform = new TranslateTransform(0, SlideTravel);
            FlyoutPanel.RenderTransform = _slideTransform;

            Loaded += OnLoaded;
            SizeChanged += (_, _) =>
            {
                if (IsVisible && _placedOn is { } area) FlyoutPlacement.Place(this, area);
            };
            // Through a change of scale, at the bottom center of the monitor
            // it was put on.
            FlyoutPlacement.KeepPlace(this, (width, height, _) => _placedOn is { } area ? FlyoutPlacement.BottomCenterInPixels(area, width, height) : null);

            _dismissTimer = new DispatcherTimer { Interval = Duration };
            _initMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _initMonitorTimer.Tick += OnInitMonitorTick;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            // Clicks pass through to the game, as the shift-layer flyout's
            // do (#600 item 42).
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT);

            var source = HwndSource.FromHwnd(hwnd);
            source?.AddHook(WndProc);

            // No theme here. Every state that shows the window applies the
            // theme and then colors its own glyph, and the first load arrives
            // inside that state's ShowFlyout. A theme applied here took the
            // color away again: the first time the controllers were turned
            // on or off, and the first device overlay, drew a plain glyph.
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE) { handled = true; return (IntPtr)MA_NOACTIVATE; }
            return IntPtr.Zero;
        }

        private void ApplyTheme()
        {
            bool isDark = PadForge.Common.EmberTheme.DarkGround;

            if (isDark)
            {
                // Pixel-measured from native Win11 volume OSD.
                var bg = new SolidColorBrush(Color.FromRgb(0x2D, 0x2E, 0x2E));
                ShadowBorder.Background = bg;
                ContentBorder.Background = bg;
                ContentBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x14, 0x15, 0x16));
                StatusIcon.Foreground = Brushes.White;
                StatusText.Foreground = Brushes.White;
            }
            else
            {
                var bg = new SolidColorBrush(Color.FromRgb(0xEF, 0xEF, 0xEF));
                ShadowBorder.Background = bg;
                ContentBorder.Background = bg;
                ContentBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0));
                StatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
                StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
            }
        }

        // ── Slide animations ──────────────────────────────────

        private void SlideIn()
        {
            // Snap to off-screen position so the first rendered frame is hidden.
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _slideTransform.Y = SlideTravel;

            // Defer animation start until after the first render pass so WPF
            // doesn't coalesce the start and end into a single frame.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                var anim = new DoubleAnimation(SlideTravel, 0, TimeSpan.FromMilliseconds(300))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                _slideTransform.BeginAnimation(TranslateTransform.YProperty, anim);
            });
        }

        private void SlideOut(Action onCompleted)
        {
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, null);

            var anim = new DoubleAnimation(0, SlideTravel, TimeSpan.FromMilliseconds(250))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            anim.Completed += (_, _) => onCompleted?.Invoke();
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, anim);
        }

        // ── Public API ────────────────────────────────────────

        /// <summary>The timers stop and RivaTuner's line goes: the engine
        /// stops and the window closes.</summary>
        public void StopTimers()
        {
            _dismissTimer.Stop();
            _initMonitorTimer.Stop();
            Rtss?.SetFlyout(null);
        }

        /// <summary>The Output choice changed while the flyout may be up
        /// (#623): a window RivaTuner alone no longer uses goes at once, and
        /// what is up runs out its time.</summary>
        internal void FollowOutput(OverlayOutput output)
        {
            Output = output;
            if (!UsesWindow && IsVisible) HideWindowNow();
        }

        /// <summary>Show the Win11-volume-OSD-style flyout for a bulk virtual-controller
        /// enable/disable toggle (#91), for the Duration, with no init monitoring.
        /// The glyph reads at a glance even with the sound off. Enabled is a
        /// green checkmark and disabled a red Cancel glyph, the traffic-light
        /// convention of Windows' own on-screen displays.</summary>
        public void ShowVCsToggle(bool enabled)
        {
            _dismissTimer.Stop();
            _initMonitorTimer.Stop();
            _showingInitializing = false;
            _showing = Showing.VirtualControllers;

            ApplyTheme();
            ShowGlyph();
            StatusIcon.BeginAnimation(OpacityProperty, null);
            StatusIcon.Opacity = 1;
            StatusIcon.Text = enabled ? VCsEnabledIcon : VCsDisabledIcon;
            var color = enabled ? EnabledGreen : DisabledRed;
            StatusIcon.Foreground = new SolidColorBrush(color);
            StatusText.Text = enabled
                ? Strings.Instance.Main_VCsEnabled
                : Strings.Instance.Main_VCsDisabled;
            Mirror(StatusText.Text, color);

            ShowFlyout();

            _dismissTimer.Tick -= OnDismissThenClose;
            _dismissTimer.Tick -= OnDismissThenMonitorInit;
            _dismissTimer.Tick -= OnDismissThenCheckOffline;
            _dismissTimer.Tick += OnDismissThenClose;
            _dismissTimer.Interval = Duration;
            _dismissTimer.Start();
        }

        /// <summary>Says who started to watch this PC, under Remote Play's
        /// glyph, for twice the Duration, as a disconnect stays.</summary>
        public void ShowWatched(string text)
        {
            _dismissTimer.Stop();
            _initMonitorTimer.Stop();
            _showingInitializing = false;
            _showing = Showing.Watched;

            ApplyTheme();
            ShowGlyph();
            StatusIcon.BeginAnimation(OpacityProperty, null);
            StatusIcon.Opacity = 1;
            StatusIcon.Text = WatchedIcon;
            StatusText.Text = text;
            Mirror(text, null);

            ShowFlyout();

            _dismissTimer.Tick -= OnDismissThenClose;
            _dismissTimer.Tick -= OnDismissThenMonitorInit;
            _dismissTimer.Tick -= OnDismissThenCheckOffline;
            _dismissTimer.Tick += OnDismissThenClose;
            _dismissTimer.Interval = Duration + Duration;
            _dismissTimer.Start();
        }

        /// <summary>Shows one line about a device (#600): a device that
        /// disconnects under the offline line's glyph in its amber for twice
        /// the Duration, one that connects under the check in the green of
        /// Virtual Controllers Enabled for the Duration
        /// (<see cref="DeviceOverlayTime"/>). A device no virtual controller
        /// uses shows its kind's icon, <paramref name="kindGlyph"/> or the
        /// drawing <paramref name="kindShape"/>, in gold (#623). InputService
        /// words the line and shows one at a time, while the flyout shows
        /// nothing else.</summary>
        public void ShowDeviceOverlay(string text, bool connected, string kindGlyph = null, Geometry kindShape = null)
        {
            _dismissTimer.Stop();
            _initMonitorTimer.Stop();
            _showingInitializing = false;
            _showing = Showing.DeviceOverlay;

            ApplyTheme();
            StatusIcon.BeginAnimation(OpacityProperty, null);
            StatusIcon.Opacity = 1;
            Color color;
            if (kindGlyph != null || kindShape != null)
            {
                color = OfflineAmber;
                ShowKind(kindGlyph, kindShape, color);
            }
            else
            {
                color = connected ? EnabledGreen : OfflineAmber;
                ShowGlyph();
                StatusIcon.Text = connected ? VCsEnabledIcon : OfflineIcon;
                StatusIcon.Foreground = new SolidColorBrush(color);
            }
            StatusText.Text = text;
            Mirror(text, color);

            ShowFlyout();

            _dismissTimer.Tick -= OnDismissThenClose;
            _dismissTimer.Tick -= OnDismissThenMonitorInit;
            _dismissTimer.Tick -= OnDismissThenCheckOffline;
            _dismissTimer.Tick += OnDismissThenClose;
            _dismissTimer.Interval = DeviceOverlayTime(connected, Duration);
            _dismissTimer.Start();
        }

        /// <summary>Changes the device overlay on screen in place (#600 item
        /// 42): a device it names came back ("is back", the check in green),
        /// dropped again, or dropped once more on its count. The window does
        /// not slide in again. <paramref name="restartTime"/> gives the overlay
        /// its full time from now, as the new state's own overlay would have,
        /// and false keeps the time it has left, for a count that grew. An
        /// overlay that was sliding away stands again where it shows, and the
        /// end of that slide hides nothing. With no device overlay up, it is
        /// shown as a new one.</summary>
        public void UpdateDeviceOverlay(string text, bool connected, bool restartTime)
        {
            if (_showing != Showing.DeviceOverlay)
            {
                ShowDeviceOverlay(text, connected);
                return;
            }
            if (_slidingAway)
            {
                _shows++;
                _slidingAway = false;
                _slideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _slideTransform.Y = 0;
                restartTime = true;
            }

            var color = connected ? EnabledGreen : OfflineAmber;
            ShowGlyph();
            StatusIcon.Text = connected ? VCsEnabledIcon : OfflineIcon;
            StatusIcon.Foreground = new SolidColorBrush(color);
            StatusText.Text = text;
            Mirror(text, color);
            if (!restartTime) return;

            _dismissTimer.Stop();
            _dismissTimer.Tick -= OnDismissThenClose;
            _dismissTimer.Tick -= OnDismissThenMonitorInit;
            _dismissTimer.Tick -= OnDismissThenCheckOffline;
            _dismissTimer.Tick += OnDismissThenClose;
            _dismissTimer.Interval = DeviceOverlayTime(connected, Duration);
            _dismissTimer.Start();
        }

        public void ShowProfileName(string profileName)
        {
            _dismissTimer.Stop();
            _initMonitorTimer.Stop();
            _showingInitializing = false;
            _showing = Showing.Profile;

            ApplyTheme();
            ShowGlyph();
            StatusIcon.BeginAnimation(OpacityProperty, null);
            StatusIcon.Opacity = 1;
            StatusIcon.Text = ProfileIcon;
            StatusText.Text = profileName;
            // RivaTuner has no icon to stand beside the name (#623).
            Mirror(string.Format(Strings.Instance.Main_ProfileLine_Format, profileName), null);

            ShowFlyout();

            _dismissTimer.Tick -= OnDismissThenClose;
            _dismissTimer.Tick -= OnDismissThenMonitorInit;
            // The third handler has to come off too. Its sibling sites detach
            // all three before attaching one; this one detached two, so a
            // pending CheckOffline stayed subscribed and fired alongside the
            // MonitorInit handler on the next tick.
            _dismissTimer.Tick -= OnDismissThenCheckOffline;
            _dismissTimer.Tick += OnDismissThenMonitorInit;
            _dismissTimer.Interval = Duration;
            _dismissTimer.Start();
        }

        private void OnDismissThenMonitorInit(object sender, EventArgs e)
        {
            _dismissTimer.Stop();
            _dismissTimer.Tick -= OnDismissThenMonitorInit;
            _initMonitorTimer.Start();
        }

        private void OnInitMonitorTick(object sender, EventArgs e)
        {
            if (CheckInitState == null)
            {
                _initMonitorTimer.Stop();
                ShowActive();
                return;
            }

            var (anyInit, allReady) = CheckInitState();

            if (anyInit && !_showingInitializing)
                ShowInitializing();
            else if (allReady || (!anyInit && !allReady))
            {
                // Either all VCs are ready, or nothing is initializing anymore
                // (remaining slots may have offline devices). Show Active either way.
                _initMonitorTimer.Stop();
                ShowActive();
            }
        }

        private void ShowInitializing()
        {
            _showingInitializing = true;
            ShowGlyph();
            StatusIcon.Text = InitializingIcon;
            StatusText.Text = Strings.Instance.Main_Initializing;
            Mirror(StatusText.Text, null);

            var flash = new DoubleAnimation(1.0, 0.3, TimeSpan.FromMilliseconds(600))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase()
            };
            StatusIcon.BeginAnimation(OpacityProperty, flash);
            ShowFlyout();
        }

        private void ShowActive()
        {
            _showingInitializing = false;
            ShowGlyph();
            StatusIcon.BeginAnimation(OpacityProperty, null);
            StatusIcon.Opacity = 1;
            StatusIcon.Text = ActiveIcon;
            StatusText.Text = Strings.Instance.Main_Active;
            StatusIcon.SetResourceReference(ForegroundProperty, "SystemAccentColorPrimaryBrush");
            Mirror(StatusText.Text, null);

            ShowFlyout();

            _dismissTimer.Tick -= OnDismissThenMonitorInit;
            _dismissTimer.Tick -= OnDismissThenClose;
            _dismissTimer.Tick -= OnDismissThenCheckOffline;
            _dismissTimer.Tick += OnDismissThenCheckOffline;
            _dismissTimer.Interval = Duration;
            _dismissTimer.Start();
        }

        private void OnDismissThenCheckOffline(object sender, EventArgs e)
        {
            _dismissTimer.Stop();
            _dismissTimer.Tick -= OnDismissThenCheckOffline;

            if (CheckAnyOffline?.Invoke() == true)
                ShowOffline();
            else
                SlideAway();
        }

        private void ShowOffline()
        {
            ShowGlyph();
            StatusIcon.BeginAnimation(OpacityProperty, null);
            StatusIcon.Opacity = 1;
            StatusIcon.Text = OfflineIcon;
            StatusText.Text = Strings.Instance.Main_ControllersOffline;
            StatusIcon.Foreground = new SolidColorBrush(OfflineAmber);
            Mirror(StatusText.Text, OfflineAmber);

            ShowFlyout();

            _dismissTimer.Tick -= OnDismissThenMonitorInit;
            _dismissTimer.Tick -= OnDismissThenClose;
            _dismissTimer.Tick += OnDismissThenClose;
            _dismissTimer.Interval = Duration;
            _dismissTimer.Start();
        }

        private void OnDismissThenClose(object sender, EventArgs e)
        {
            _dismissTimer.Stop();
            _dismissTimer.Tick -= OnDismissThenClose;

            SlideAway();
        }

        /// <summary>The line's glyph in its place, and the kind icon out of
        /// it.</summary>
        private void ShowGlyph()
        {
            KindIcon.Visibility = Visibility.Collapsed;
            StatusIcon.Visibility = Visibility.Visible;
        }

        /// <summary>A device's kind in the glyph's place, in its color: the
        /// kind's glyph, or its drawing for a wheel or a joystick
        /// (#623).</summary>
        private void ShowKind(string glyph, Geometry shape, Color color)
        {
            KindIcon.Glyph = glyph ?? string.Empty;
            KindIcon.Shape = shape;
            KindIcon.Foreground = new SolidColorBrush(color);
            StatusIcon.Visibility = Visibility.Collapsed;
            KindIcon.Visibility = Visibility.Visible;
        }

        /// <summary>Hands the line to RivaTuner while the Output includes it,
        /// with its glyph's color, and takes the line back while it does
        /// not.</summary>
        private void Mirror(string text, Color? color)
        {
            if (Rtss == null) return;
            if (!UsesRivaTuner)
            {
                Rtss.SetFlyout(null);
                return;
            }
            Rtss.SetFlyout(new RtssLine(text, color is Color c ? (c.R << 16) | (c.G << 8) | c.B : null));
        }

        /// <summary>Slides the flyout out and hides the window, unless a
        /// state was shown while it slid. A slide that is taken off its
        /// property can still report its end: measured 2026-11-23, an
        /// animation replaced 60 ms in raised Completed at its own 250 ms.
        /// That end hid whatever had been shown in between. RivaTuner's line
        /// goes at once, since RivaTuner draws no slide, and with no window
        /// up the flyout's time ends here (#623).</summary>
        private void SlideAway()
        {
            Rtss?.SetFlyout(null);
            if (!IsVisible)
            {
                _slidingAway = false;
                _showing = Showing.Nothing;
                return;
            }
            int shows = _shows;
            _slidingAway = true;
            SlideOut(() =>
            {
                if (shows != _shows) return;
                _slidingAway = false;
                Hide();
                ApplyTheme();
                _showing = Showing.Nothing;
            });
        }

        /// <summary>The window goes with no slide, its state left to run out
        /// its time.</summary>
        private void HideWindowNow()
        {
            _shows++;
            _slidingAway = false;
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _slideTransform.Y = SlideTravel;
            Hide();
        }

        private void ShowFlyout()
        {
            // RivaTuner alone: the window stays hidden, and one an earlier
            // Output left up goes (#623).
            if (!UsesWindow)
            {
                if (IsVisible) HideWindowNow();
                else _shows++;
                return;
            }

            // The monitor of the window in front (#600 item 42).
            var area = FlyoutPlacement.Front();
            _shows++;
            _slidingAway = false;

            // One line that fits that monitor: a long name is cut with an
            // ellipsis where the flyout would run past the work area. The
            // panel's margins, the border, the padding and the glyph take 80,
            // and 16 more keep the flyout off the monitor's sides.
            StatusText.MaxWidth = FlyoutPlacement.LineWidth(area);

            UpdateLayout();
            Show();
            UpdateLayout();

            // Centered across the work area, the panel's bottom margin above
            // the taskbar.
            _placedOn = area;
            FlyoutPlacement.Place(this, area);

            SlideIn();
        }
    }
}
