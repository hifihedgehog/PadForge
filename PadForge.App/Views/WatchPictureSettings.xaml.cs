using System.Windows;
using System.Windows.Controls;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Views
{
    /// <summary>The flyout of <see cref="WatchBar"/>: quality, display, how the
    /// picture lies in the window and the pointer's size.</summary>
    public partial class WatchPictureSettings : UserControl
    {
        public WatchPictureSettings() => InitializeComponent();

        private void Quality_Checked(object sender, RoutedEventArgs e)
            => ((WatchSession)DataContext).Quality = (RemotePlayQuality)((FrameworkElement)sender).Tag;

        private void Fit_Checked(object sender, RoutedEventArgs e)
            => ((WatchSession)DataContext).Fit = (RemotePlayFit)((FrameworkElement)sender).Tag;
    }
}
