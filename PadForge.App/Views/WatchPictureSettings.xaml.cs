using System.Windows;
using System.Windows.Controls;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Views
{
    /// <summary>The flyout of <see cref="WatchBar"/>: quality, the values of a
    /// picture made by hand, HDR, display, how the picture lies in the window and
    /// the pointer's size.</summary>
    public partial class WatchPictureSettings : UserControl
    {
        public WatchPictureSettings()
        {
            InitializeComponent();
            // What comes each second is counted only while somebody can read it.
            IsVisibleChanged += (_, _) => { if (DataContext is WatchSession session) session.SettingsShow = IsVisible; };
        }

        private void Quality_Checked(object sender, RoutedEventArgs e)
            => ((WatchSession)DataContext).Quality = (RemotePlayQuality)((FrameworkElement)sender).Tag;

        private void Custom_Checked(object sender, RoutedEventArgs e) => ((WatchSession)DataContext).Custom = true;

        /// <summary>The user picked a quality, or the same one again. Either is
        /// for the full picture. The flyout checks its choice too when it opens,
        /// so that says nothing.</summary>
        private void Quality_Click(object sender, RoutedEventArgs e) => ((WatchSession)DataContext).Most = WatchRoom.All;

        private void Fit_Checked(object sender, RoutedEventArgs e)
            => ((WatchSession)DataContext).Fit = (RemotePlayFit)((FrameworkElement)sender).Tag;
    }
}
