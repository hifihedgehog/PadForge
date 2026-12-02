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
    /// <summary>
    /// Win11-flyout-styled window that shows a shift layer's icon, name and
    /// color. Visually matches ProfileSwitchOverlay: bottom-center of the
    /// work area of the monitor that holds the window in front
    /// (<see cref="FlyoutPlacement"/>), slides up from below the taskbar
    /// edge, themed background/border, and clicks pass through it.
    ///
    /// <para>The window shows what it is told and lets it go after
    /// <see cref="AutoDismissDelay"/> unless it is kept alive. How long a
    /// layer's flyout stays is the layer's own Flyout choice (#581), which
    /// <c>LayerFlyoutDirector</c> reads on InputService's UI timer: it calls
    /// <see cref="ShowLayer"/> for a layer, <see cref="KeepAlive"/> on every
    /// tick for a layer set to stay, and <see cref="HideFlyout"/> when a
    /// layer ends with nothing to follow it.</para>
    /// </summary>
    public partial class ShiftLayerFlyout : Window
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

        // Slide travel distance — enough to fully hide the flyout below the clip boundary.
        private const double SlideTravel = 80;

        // How long a flyout stays when nothing keeps it alive: the profile
        // flyout's two seconds. That is the whole life of a layer set to
        // For 2 Seconds and of Base's flyout. A layer set to While the Layer
        // Is On, the default in every mode, is kept alive on each tick of the
        // UI timer for as long as it is on, so this delay never runs out for
        // it (#581).
        private static readonly TimeSpan AutoDismissDelay = TimeSpan.FromSeconds(2);

        private readonly TranslateTransform _slideTransform;
        private readonly DispatcherTimer _autoDismissTimer;
        private bool _isSlidingOut;

        // Each ShowLayer counts one, so a slide out that ends after a show
        // hides nothing.
        private int _shows;

        // The monitor the flyout was last put on, for a window WPF sizes
        // again on a monitor of another scale.
        private FlyoutPlacement.WorkArea? _placedOn;

        /// <summary>Where the overlays show (#623): this window, RivaTuner,
        /// or both. InputService sets it before each show.</summary>
        internal OverlayOutput Output { get; set; } = OverlayOutput.Window;

        /// <summary>The RivaTuner entry the two flyouts share, or null in a
        /// test.</summary>
        internal RtssLines Rtss { get; set; }

        private bool UsesWindow => Output != OverlayOutput.RivaTuner;

        private bool UsesRivaTuner => Output != OverlayOutput.Window;

        // A layer shows, in the window, in RivaTuner or in both, from
        // ShowLayer until its time ends or HideFlyout ends it. With RivaTuner
        // alone the window is never shown, so its visibility cannot say.
        private bool _up;

        // This flyout's line was handed to RivaTuner.
        private bool _mirrored;

        // When the line was handed or last checked, for KeepAlive's check.
        private long _mirroredAt;

        public ShiftLayerFlyout()
        {
            InitializeComponent();

            _slideTransform = new TranslateTransform(0, SlideTravel);
            FlyoutPanel.RenderTransform = _slideTransform;

            _autoDismissTimer = new DispatcherTimer { Interval = AutoDismissDelay };
            _autoDismissTimer.Tick += OnAutoDismissTick;

            Loaded += OnLoaded;
            SizeChanged += (_, _) =>
            {
                if (IsVisible && _placedOn is { } area) FlyoutPlacement.Place(this, area);
            };
            // Through a change of scale, at the bottom center of the monitor
            // it was put on.
            FlyoutPlacement.KeepPlace(this, (width, height, _) => _placedOn is { } area ? FlyoutPlacement.BottomCenterInPixels(area, width, height) : null);
        }

        private void OnAutoDismissTick(object sender, EventArgs e)
        {
            _autoDismissTimer.Stop();
            HideFlyout();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            // Click-through + no activation + no taskbar/alt-tab presence.
            SetWindowLong(hwnd, GWL_EXSTYLE,
                exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT);

            var source = HwndSource.FromHwnd(hwnd);
            source?.AddHook(WndProc);

            ApplyTheme();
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
                var bg = new SolidColorBrush(Color.FromRgb(0x2D, 0x2E, 0x2E));
                ShadowBorder.Background = bg;
                ContentBorder.Background = bg;
                ContentBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x14, 0x15, 0x16));
                StatusIcon.Foreground = Brushes.White;
                LayerNameText.Foreground = Brushes.White;
            }
            else
            {
                var bg = new SolidColorBrush(Color.FromRgb(0xEF, 0xEF, 0xEF));
                ShadowBorder.Background = bg;
                ContentBorder.Background = bg;
                ContentBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0));
                StatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
                LayerNameText.Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
            }
        }

        // ── Slide animations ──────────────────────────────────

        private void SlideIn()
        {
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _slideTransform.Y = SlideTravel;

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

        /// <summary>Updates the displayed icon, layer name and dot color
        /// and shows the flyout, arming a 2-second auto-dismiss timer.
        /// Re-calling while visible refreshes the content and re-arms the
        /// timer (so a change from one layer to another gives the new one
        /// its own 2 seconds, or longer if the caller keeps it alive). An empty
        /// <paramref name="icon"/> falls back to the universal Shift
        /// glyph <c>⇧</c>. A picture icon (#471), a package entry or an
        /// image file, draws scaled into the glyph's spot, and one that no
        /// longer resolves falls back to ⇧ rather than showing its path.</summary>
        public void ShowLayer(string layerName, string colorHex, string icon)
        {
            _shows++;
            _up = true;
            ApplyTheme();
            var image = Common.MenuIconResolver.ResolveLayerIcon(icon, out string glyph);
            StatusImage.Source = image;
            StatusImage.Visibility = image != null ? Visibility.Visible : Visibility.Collapsed;
            StatusIcon.Visibility = image != null ? Visibility.Collapsed : Visibility.Visible;
            StatusIcon.Text = glyph;
            LayerNameText.Text = string.IsNullOrEmpty(layerName) ? "" : layerName;
            var dot = ParseColor(colorHex);
            ColorDot.Fill = dot ?? new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88));
            Mirror(dot?.Color);

            // A layer shown mid-slide-out, as when the user engages one
            // right as the dismiss timer fires: the outbound animation is
            // taken off and the flyout stands in place, not half off the
            // screen. The animation taken off its property still reports
            // its end, and the show count keeps that end from hiding this
            // show (HideFlyout).
            if (!UsesWindow)
            {
                // RivaTuner alone: no window, and one an earlier Output left
                // up goes (#623).
                if (Visibility == Visibility.Visible) HideWindowNow();
            }
            else
            {
                if (_isSlidingOut)
                {
                    _isSlidingOut = false;
                    _slideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                    _slideTransform.Y = 0;
                }

                if (Visibility != Visibility.Visible)
                    ShowFlyout();
            }

            // Always (re-)arm the dismiss timer — even on a content-only
            // refresh between layer transitions.
            _autoDismissTimer.Stop();
            _autoDismissTimer.Start();
        }

        /// <summary>Re-arms the auto-dismiss without touching the content,
        /// and once a second writes RivaTuner's line again when its entry
        /// does not hold it (#623). The caller sends it on every tick while a layer set to
        /// stay is on. A steady layer brings no new <see cref="ShowLayer"/>, so
        /// without it the flyout went two seconds in with the layer still
        /// on.
        ///
        /// <para>Does nothing while hidden or sliding out, so it can never
        /// resurrect a flyout that HideFlyout is in the middle of retiring,
        /// and says so: false means the flyout is not up. A caller that still
        /// wants the layer shown calls <see cref="ShowLayer"/> again, which
        /// is how a flyout that the timer took during a stall of the UI
        /// thread comes back.</para></summary>
        public bool KeepAlive()
        {
            if (!_up || _isSlidingOut) return false;
            // The Output changed while the layer stayed: false, so the
            // caller shows it again where it goes now (#623).
            if (UsesWindow != (Visibility == Visibility.Visible)) return false;
            if (Rtss != null && UsesRivaTuner != _mirrored) return false;
            // A layer that stays brings no new ShowLayer. Once a second the
            // entry is read, and the line is written again when RivaTuner
            // does not hold it: a write that found no RivaTuner or its lock
            // held, or a RivaTuner that started again since.
            if (Rtss != null && _mirrored && Environment.TickCount64 - _mirroredAt >= 1000)
            {
                _mirroredAt = Environment.TickCount64;
                Rtss.Recheck();
            }
            _autoDismissTimer.Stop();
            _autoDismissTimer.Start();
            return true;
        }

        /// <summary>Slides the flyout out and hides it, unless a layer was
        /// shown while it slid. Safe to call when already hidden. Cancels any
        /// pending auto-dismiss. A slide that is taken off its property can
        /// still report its end, as ProfileSwitchOverlay's SlideAway
        /// measured: WPF's BeginAnimation with no animation detaches the
        /// clock and leaves it running.</summary>
        public void HideFlyout()
        {
            _autoDismissTimer.Stop();
            // RivaTuner draws no slide: its line goes at once (#623).
            if (_mirrored)
            {
                Rtss?.SetLayer(null);
                _mirrored = false;
            }
            if (Visibility != Visibility.Visible)
            {
                // With RivaTuner alone there is no window to slide.
                _up = false;
                return;
            }
            if (_isSlidingOut)
                return;
            _isSlidingOut = true;
            int shows = _shows;
            SlideOut(() =>
            {
                if (shows != _shows) return;
                _isSlidingOut = false;
                _up = false;
                Hide();
            });
        }

        /// <summary>The Output choice changed while a layer may show
        /// (#623): a window RivaTuner alone no longer uses goes at once, and
        /// a line RivaTuner no longer shows is taken back.</summary>
        internal void FollowOutput(OverlayOutput output)
        {
            Output = output;
            if (!UsesWindow && Visibility == Visibility.Visible) HideWindowNow();
            if (!UsesRivaTuner && _mirrored)
            {
                Rtss?.SetLayer(null);
                _mirrored = false;
            }
        }

        /// <summary>Hands the layer's name to RivaTuner while the Output
        /// includes it, in the layer's color, and takes it back while it does
        /// not. RivaTuner has no icon to stand beside the name (#623).</summary>
        private void Mirror(Color? color)
        {
            if (Rtss == null) return;
            if (!UsesRivaTuner)
            {
                if (_mirrored) Rtss.SetLayer(null);
                _mirrored = false;
                return;
            }
            Rtss.SetLayer(new RtssLine(string.Format(Strings.Instance.Main_LayerLine_Format, LayerNameText.Text),
                color is Color c ? (c.R << 16) | (c.G << 8) | c.B : null));
            _mirrored = true;
            _mirroredAt = Environment.TickCount64;
        }

        /// <summary>The window goes with no slide, while the layer's time
        /// runs on.</summary>
        private void HideWindowNow()
        {
            _shows++;
            _isSlidingOut = false;
            _slideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _slideTransform.Y = SlideTravel;
            Hide();
        }

        private void ShowFlyout()
        {
            // The monitor of the window in front, as every flyout of the
            // family (#600 item 42).
            var area = FlyoutPlacement.Front();
            // The layer's color dot and its gap take 20 beside the line.
            LayerNameText.MaxWidth = Math.Max(FlyoutPlacement.LeastLine, FlyoutPlacement.LineWidth(area) - 20);

            UpdateLayout();
            Show();
            UpdateLayout();

            // Centered across the work area. The panel's bottom margin keeps
            // it above the taskbar.
            _placedOn = area;
            FlyoutPlacement.Place(this, area);

            SlideIn();
        }

        private static SolidColorBrush ParseColor(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return null;
            try
            {
                if (ColorConverter.ConvertFromString(hex) is Color c)
                    return new SolidColorBrush(c);
            }
            catch { }
            return null;
        }
    }
}
