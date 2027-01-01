using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PadForge.Common.Shells;
using PadForge.Controls;
using PadForge.Resources.Strings;

namespace PadForge.Views.Controls
{
    /// <summary>The picture of one side in the colorway builder. It writes
    /// what is set into the draft's picture (<see cref="ShellDraftPicture"/>)
    /// and tells the dialog.</summary>
    public partial class ColorwaySideEditor : UserControl
    {
        private ShellDraftPicture _picture;
        private string _family, _standard;
        private Action _changed;
        private bool _loading = true;

        public ColorwaySideEditor() => InitializeComponent();

        /// <summary>The chosen picture as it was read, or null for none. It
        /// is read once for each file.</summary>
        internal BitmapSource Source { get; private set; }

        /// <summary>Shows a side's picture for changing.
        /// <paramref name="standard"/> is the part it covers by
        /// itself.</summary>
        internal void Attach(ShellDraftPicture picture, string family, string title, string standard, Action changed)
        {
            _picture = picture;
            _family = family;
            _standard = standard;
            _changed = changed;
            Head.Text = title;
            // Both sides have the same rows, so a screen reader hears with
            // each control which side it is for.
            AutomationProperties.SetName(FromFileButton, title + ", " + Strings.Instance.ThemeBuilder_FromFile);
            AutomationProperties.SetName(NoPictureButton, title + ", " + Strings.Instance.ThemeBuilder_NoPicture);
            foreach (var control in PlacePanel.Children.OfType<Panel>().SelectMany(row => row.Children.OfType<FrameworkElement>()))
            {
                if (control is SettingResetButton reset)
                {
                    reset.SettingLabel = title + ", " + reset.SettingLabel;
                    if (standard == ShellRegions.Back) AutomationProperties.SetAutomationId(reset, AutomationProperties.GetAutomationId(reset) + "_Back");
                }
                else if (AutomationProperties.GetName(control) is { Length: > 0 } name) AutomationProperties.SetName(control, title + ", " + name);
            }
            foreach (var part in ShellParts.ForPictures(family))
            {
                string label = ShellParts.Label(family, part);
                var box = new CheckBox { Content = label, Tag = part, Margin = new Thickness(0, 0, 16, 6), MinWidth = 0 };
                AutomationProperties.SetName(box, title + ", " + label);
                box.Checked += Cover_Changed;
                box.Unchecked += Cover_Changed;
                CoverBoxes.Children.Add(box);
            }
            Source = picture.Bytes == null ? null : ShellPictures.Read(picture.Bytes);
            ShowState();
        }

        /// <summary>The controls as the draft has it.</summary>
        internal void ShowState()
        {
            _loading = true;
            try
            {
                bool any = _picture.Bytes != null;
                PlacePanel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                NoneNote.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
                NoPictureButton.IsEnabled = any;
                SizeSlider.Value = _picture.Placement.Size;
                AcrossSlider.Value = _picture.Placement.OffsetX;
                DownSlider.Value = _picture.Placement.OffsetY;
                TurnSlider.Value = _picture.Placement.Turn;
                foreach (var box in CoverBoxes.Children.OfType<CheckBox>()) box.IsChecked = _picture.On.Contains((string)box.Tag);
            }
            finally
            {
                _loading = false;
            }
        }

        /// <summary>Takes a picture file. False when it holds no picture
        /// Windows reads.</summary>
        internal bool Take(byte[] bytes)
        {
            var source = ShellPictures.Read(bytes);
            if (source == null) return false;
            Source = source;
            _picture.Take(bytes);
            ShowState();
            _changed();
            return true;
        }

        private void FromFile_Click(object sender, RoutedEventArgs e)
        {
            var owner = Window.GetWindow(this);
            byte[] bytes = Choose(owner);
            if (bytes != null && !Take(bytes)) Failed(owner);
        }

        internal static void Failed(Window owner) => ConfirmDialog.Notice(owner, owner?.Title, Strings.Instance.ThemeBuilder_PictureFailed);

        /// <summary>The bytes of a picture file the user picks. Null when he
        /// picks none. A file that cannot be read says so and is
        /// none.</summary>
        internal static byte[] Choose(Window owner)
        {
            var dialog = new OpenFileDialog { Filter = Strings.Instance.ThemeBuilder_PictureFilter, CheckFileExists = true };
            if (dialog.ShowDialog(owner) != true) return null;
            try
            {
                if (new FileInfo(dialog.FileName).Length <= MaxChosenBytes) return File.ReadAllBytes(dialog.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
            }
            Failed(owner);
            return null;
        }

        /// <summary>The largest picture file that is read. What a colorway
        /// file keeps of it is cut to the side and far smaller.</summary>
        internal const long MaxChosenBytes = 128L * 1024 * 1024;

        private void NoPicture_Click(object sender, RoutedEventArgs e)
        {
            Source = null;
            _picture.Take(null);
            ShowState();
            FromFileButton.Focus();
            _changed();
        }

        private void Place_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;
            _picture.Placement = new ShellPlacement(SizeSlider.Value, AcrossSlider.Value, DownSlider.Value, TurnSlider.Value).Held();
            _changed();
        }

        private void Cover_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            var box = (CheckBox)sender;
            _picture.Cover((string)box.Tag, box.IsChecked == true);
            _changed();
        }

        private void ResetSetting_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string setting }) return;
            var standard = ShellPlacement.Start;
            if (setting == "Size") SizeSlider.Value = standard.Size;
            if (setting == "Across") AcrossSlider.Value = standard.OffsetX;
            if (setting == "Down") DownSlider.Value = standard.OffsetY;
            if (setting == "Turn") TurnSlider.Value = standard.Turn;
            if (setting != "Covers") return;
            foreach (var box in CoverBoxes.Children.OfType<CheckBox>()) box.IsChecked = (string)box.Tag == _standard;
        }
    }
}
