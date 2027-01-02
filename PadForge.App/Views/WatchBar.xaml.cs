using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using PadForge.Common;

namespace PadForge.Views
{
    /// <summary>The bar of a <see cref="WatchWindow"/>. Its data is the window's
    /// session.</summary>
    public partial class WatchBar : UserControl
    {
        public static readonly DependencyProperty InFullScreenProperty =
            DependencyProperty.Register(nameof(InFullScreen), typeof(bool), typeof(WatchBar));

        /// <summary>The room around a flyout's surface, for its shadow.</summary>
        private const double Around = 10;

        private FrameworkElement _closedUnder;
        private long _closedAt;

        /// <summary>The least width at which the slider can be used. In less
        /// it does not show.</summary>
        private const double LeastSlider = 32;

        /// <summary>The three buttons with a symbol and the room around them
        /// and beside the words that leave the full screen.</summary>
        private const double Symbols = 3 * 36 + 16 + 12 + 4;

        public WatchBar()
        {
            InitializeComponent();
            // A flyout is a window of its own, and goes with its bar.
            Volume.SizeChanged += (_, e) => Volume.Visibility = e.NewSize.Width < LeastSlider ? Visibility.Hidden : Visibility.Visible;
            StopButton.SizeChanged += (_, _) => InvalidateMeasure();
            IsVisibleChanged += (_, _) => { if (!IsVisible && Flyout != null) Flyout.IsOpen = false; };
        }

        /// <summary>The words that leave the full screen have what the
        /// buttons leave them, so Stop is always whole.</summary>
        protected override Size MeasureOverride(Size room)
        {
            LeaveButton.MaxWidth = Math.Max(0, room.Width - Symbols - StopButton.DesiredSize.Width);
            return base.MeasureOverride(room);
        }

        /// <summary>The bar that comes in full screen, with the way out of
        /// it.</summary>
        public bool InFullScreen
        {
            get => (bool)GetValue(InFullScreenProperty);
            set => SetValue(InFullScreenProperty, value);
        }

        /// <summary>The button for full screen was pressed, to go in or
        /// out.</summary>
        internal event Action FullScreenAsked;

        /// <summary>The bar has something to show, and may be away.</summary>
        internal event Action Needed;

        /// <summary>The flyout that was opened last.</summary>
        internal Popup Flyout { get; private set; }

        /// <summary>The user is at the bar. The keyboard counts only while it is
        /// what the user works with: a focus that a click left behind would hold
        /// the bar forever.</summary>
        internal bool InUse => Flyout?.IsOpen == true || IsMouseOver || (IsKeyboardFocusWithin && KeyboardPopup.FromKeyboard);

        private void FullScreen_Click(object sender, RoutedEventArgs e) => FullScreenAsked?.Invoke();

        private void Settings_Click(object sender, RoutedEventArgs e) => Press(SettingsButton, () => Open(SettingsButton, new WatchPictureSettings(), AlongRight));

        private void SoundSettings_Click(object sender, RoutedEventArgs e) => Press(SoundSettingsButton, () => OpenSound());

        private WatchSoundSettings OpenSound()
        {
            var settings = new WatchSoundSettings();
            // The window that asks for a file takes the focus from this one, and
            // the flyout closes, with the bar in full screen.
            settings.Asked += () =>
            {
                Needed?.Invoke();
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    var shown = Flyout.IsOpen || !IsVisible ? settings : OpenSound();
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, shown.ShowImport);
                });
            };
            Open(SoundSettingsButton, settings, AlongLeft);
            return settings;
        }

        /// <summary>A press on the button closes its open flyout first, and then
        /// its click comes here.</summary>
        private void Press(FrameworkElement button, Action open)
        {
            if (button != _closedUnder || Environment.TickCount64 - _closedAt >= 300) open();
        }

        /// <param name="along">Where its surface lies beside its button, from the
        /// sizes of both.</param>
        private void Open(FrameworkElement button, UserControl settings, Func<Size, Size, double> along)
        {
            settings.DataContext = DataContext;
            var content = new Grid { Margin = new Thickness(Around) };
            // The shadow lies on a layer of its own under the surface, as in the
            // app's other flyouts.
            content.Children.Add(new Border
            {
                Style = (Style)FindResource("FlyoutSurface"),
                Effect = new DropShadowEffect { BlurRadius = 8, Opacity = 0.3, ShadowDepth = 2 },
            });
            content.Children.Add(settings);
            var flyout = Flyout = new Popup
            {
                Child = content,
                FlowDirection = FlowDirection,
                Language = Language,
                PlacementTarget = button,
                Placement = PlacementMode.Custom,
                // The sizes come in the display's pixels and without the room
                // around the surface, and the place is that of the room's corner.
                CustomPopupPlacementCallback = (popup, under, _) =>
                    [new(new Point(along(popup, under) - Around * VisualTreeHelper.GetDpi(button).DpiScaleX, under.Height), PopupPrimaryAxis.Horizontal)],
                StaysOpen = false,
                AllowsTransparency = true,
            };
            // It has no parent, so its keys and clicks never reach the window,
            // where Escape ends full screen. What a part of the window inherits
            // is given to it here.
            TextDirection.SetWatch(flyout, TextDirection.GetWatch(this));
            flyout.Closed += (_, _) => (_closedUnder, _closedAt) = (button, Environment.TickCount64);
            KeyboardPopup.Wire(flyout, button, content);
            flyout.IsOpen = !WatchWindow.OffLimitsForTest;
        }

        /// <summary>Under the button, with the outer edges in one line. From
        /// right to left, a target's corner is its right one, and the outer edge
        /// is the left one.</summary>
        private double AlongRight(Size popup, Size button) => FlowDirection == FlowDirection.RightToLeft ? -button.Width : button.Width - popup.Width;

        /// <summary>The same for a button at the bar's other end.</summary>
        private double AlongLeft(Size popup, Size button) => FlowDirection == FlowDirection.RightToLeft ? -popup.Width : 0;
    }
}
