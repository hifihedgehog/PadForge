using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Resources.Strings;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Views
{
    /// <summary>The flyout of <see cref="WatchBar"/> beside the volume: how loud
    /// the other PC is, with how many channels it comes, and what this PC's output
    /// keeps for itself.</summary>
    public partial class WatchSoundSettings : UserControl
    {
        /// <summary>What the fields of a band take in one line.</summary>
        private const double BandWidth = 576;

        public static readonly DependencyProperty IsNarrowProperty =
            DependencyProperty.Register(nameof(IsNarrow), typeof(bool), typeof(WatchSoundSettings));

        public WatchSoundSettings()
        {
            InitializeComponent();
            Crossfeed.ItemsSource = Crossfeeds(Strings.Instance);
            Eq.SizeChanged += (_, e) => IsNarrow = e.NewSize.Width < BandWidth;
            // A number that was typed counts, though the flyout closes before its
            // box has lost the focus.
            IsVisibleChanged += (_, _) => { if (!IsVisible) Commit(); };
        }

        /// <summary>The fields of a band need two lines.</summary>
        public bool IsNarrow
        {
            get => (bool)GetValue(IsNarrowProperty);
            private set => SetValue(IsNarrowProperty, value);
        }

        /// <summary>A file was picked, or none. The flyout closed when Windows
        /// asked for it, so it is to be opened again.</summary>
        internal event Action Asked;

        private WatchSession Session => (WatchSession)DataContext;

        /// <summary>A crossfeed as the user picks it: its name, and the cutoff and
        /// the feed that bs2b has for it.</summary>
        internal sealed record CrossfeedChoice(string Name, string Values = null)
        {
            public override string ToString() => Values == null ? Name : Name + " " + Values;
        }

        /// <summary>In the order of <see cref="Engine.Sound.SoundShape.CrossfeedLevel"/>.
        /// "Jan Meier" and "C. Moy" are names, and the numbers are the ones that
        /// bs2b.h has, so they stay as they are in every language.</summary>
        private static CrossfeedChoice[] Crossfeeds(Strings s) =>
        [
            new(s.Pad_Audio_Crossfeed_Off),
            new(s.Pad_Audio_Crossfeed_Low, "360 Hz · 6.0 dB"),
            new(s.Pad_Audio_Crossfeed_Middle, "500 Hz · 4.5 dB"),
            new(s.Pad_Audio_Crossfeed_High, "700 Hz · 3.0 dB"),
            new(s.Pad_Audio_Crossfeed_LowEasy, "360 Hz · 8.4 dB"),
            new(s.Pad_Audio_Crossfeed_MiddleEasy, "500 Hz · 7.2 dB"),
            new(s.Pad_Audio_Crossfeed_HighEasy, "C. Moy · 700 Hz · 6.0 dB"),
            new("Jan Meier", "650 Hz · 9.5 dB"),
            new(s.Pad_Audio_Crossfeed_Bs2bDefault, "700 Hz · 4.5 dB"),
            new(s.Pad_Audio_Crossfeed_Custom),
        ];

        private void Channels_Checked(object sender, RoutedEventArgs e)
            => Session.Channels = int.Parse((string)((FrameworkElement)sender).Tag, CultureInfo.InvariantCulture);

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Key == Key.Enter && e.OriginalSource is TextBox) Commit();
        }

        private void Commit()
        {
            foreach (var typed in BindingOperations.GetSourceUpdatingBindings(this)) typed.UpdateSource();
        }

        private void ImportFile_Click(object sender, RoutedEventArgs e)
        {
            Session.Output.Shape.ImportAutoEqFileCommand.Execute(null);
            Asked?.Invoke();
        }

        /// <summary>Shows what the import did, in a flyout that was opened again
        /// for it.</summary>
        internal void ShowImport()
        {
            ImportStatus.BringIntoView();
            if (!KeyboardPopup.FromKeyboard) return;
            ImportFile.Focus();
            LiveText.Announce(ImportStatus);
        }

        /// <summary>Takes a band away. Its button goes with it, so the focus goes
        /// on to the next band's, or to the button for a new one.</summary>
        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            var band = ((FrameworkElement)sender).DataContext;
            int place = BandList.Items.IndexOf(band);
            Session.Output.Shape.RemoveEqBandCommand.Execute(band);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                int left = BandList.Items.Count;
                var next = left > 0 && BandList.ItemContainerGenerator.ContainerFromIndex(Math.Min(place, left - 1)) is FrameworkElement row
                    ? (UIElement)BandList.ItemTemplate.FindName("Remove", row) : AddBand;
                next.Focus();
            });
        }
    }
}
