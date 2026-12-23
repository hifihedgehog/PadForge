using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Effects;
using PadForge.Common;

namespace PadForge.Views
{
    /// <summary>The bar of a <see cref="WatchWindow"/>. Its data is the window's
    /// session.</summary>
    public partial class WatchBar : UserControl
    {
        public static readonly DependencyProperty InFullScreenProperty =
            DependencyProperty.Register(nameof(InFullScreen), typeof(bool), typeof(WatchBar));

        private Popup _settings;
        private long _settingsClosedAt;

        public WatchBar()
        {
            InitializeComponent();
            // The flyout is a window of its own, and goes with its bar.
            IsVisibleChanged += (_, _) => { if (!IsVisible && _settings != null) _settings.IsOpen = false; };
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

        /// <summary>The user is at the bar. The keyboard counts only while it is
        /// what the user works with: a focus that a click left behind would hold
        /// the bar forever.</summary>
        internal bool InUse => _settings?.IsOpen == true || IsMouseOver || (IsKeyboardFocusWithin && KeyboardPopup.FromKeyboard);

        private void FullScreen_Click(object sender, RoutedEventArgs e) => FullScreenAsked?.Invoke();

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            // A press on the button closes the open flyout first, and then its
            // click comes here.
            if (Environment.TickCount64 - _settingsClosedAt < 300) return;
            var content = new Grid { Margin = new Thickness(10) };
            // The shadow lies on a layer of its own under the surface, as in the
            // app's other flyouts.
            content.Children.Add(new Border
            {
                Style = (Style)FindResource("FlyoutSurface"),
                Effect = new DropShadowEffect { BlurRadius = 8, Opacity = 0.3, ShadowDepth = 2 },
            });
            content.Children.Add(new WatchPictureSettings { DataContext = DataContext });
            _settings = new Popup
            {
                Child = content,
                FlowDirection = FlowDirection,
                PlacementTarget = SettingsButton,
                Placement = PlacementMode.Custom,
                CustomPopupPlacementCallback = (popup, button, _) => [new(new Point(AlongRight(popup, button), button.Height), PopupPrimaryAxis.Horizontal)],
                StaysOpen = false,
                AllowsTransparency = true,
            };
            _settings.Closed += (_, _) => _settingsClosedAt = Environment.TickCount64;
            KeyboardPopup.Wire(_settings, SettingsButton, content);
            _settings.IsOpen = !WatchWindow.OffLimitsForTest;
        }

        /// <summary>Under the button, with the outer edges in one line. From
        /// right to left, a target's corner is its right one, and the outer edge
        /// is the left one.</summary>
        private double AlongRight(Size popup, Size button) => FlowDirection == FlowDirection.RightToLeft ? -button.Width : button.Width - popup.Width;
    }
}
