using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PadForge.Common;
using PadForge.Common.Shells;
using PadForge.Common.Themes;
using PadForge.Controls;
using PadForge.Models3D;
using PadForge.Resources.Strings;
using PadForge.Views.Controls;

namespace PadForge.Views
{
    /// <summary>
    /// New Colorway and Edit Colorway: a colorway of the user's own, made
    /// of colors and pictures and saved as a file he can share. It works the
    /// way the theme builder does (<see cref="ThemeBuilderDialog"/>).
    /// <see cref="ShellDraft"/> holds what is set and every rule of it.
    /// </summary>
    public partial class ColorwayBuilderDialog : DialogWindow
    {
        /// <summary>One color row, or one letter of the letters' row.</summary>
        private sealed class Shade
        {
            internal string Part, Label;
            internal ToggleButton Swatch;
            internal Border Chip;
            internal TextBlock Sign;
            internal Wpf.Ui.Controls.TextBox Hex;
            /// <summary>The row in ColorRows. The picker opens under it.</summary>
            internal FrameworkElement Row;
        }

        // Where a part without a color starts in the picker.
        private static readonly Color NoColorStart = Color.FromRgb(0x80, 0x80, 0x80);

        // The id the preview's model asks the catalog for.
        private const string PreviewId = "?preview";

        // How wide a side's picture is cut for the preview.
        private const int PreviewPictureWidth = 1024;

        private readonly ShellDraft _draft;
        private readonly List<Shade> _shades = new();
        private readonly DispatcherTimer _previewTimer;
        private readonly bool _atName;
        private Shade _picking;
        private bool _loading = true, _leave;
        private ControllerModelBase _model;
        private ShellDefinition _shown;
        private Func<string, ShellDefinition> _userShell;

        /// <summary>The id of the colorway the user saved and wants worn, or
        /// null.</summary>
        internal string Used { get; private set; }

        internal ShellDraft Draft => _draft;

        /// <summary>Opens the builder over a window: on one of the user's
        /// files, or for a new colorway, which may start from another one.
        /// Gives the id to wear, or null.</summary>
        internal static string Show(Window owner, string family, ShellDefinition file, ShellDefinition from, bool atName = true)
        {
            var dialog = new ColorwayBuilderDialog(family, file, from, atName) { Owner = owner };
            dialog.ShowDialog();
            return dialog.Used;
        }

        internal ColorwayBuilderDialog(string family, ShellDefinition file, ShellDefinition from, bool atName = true)
        {
            InitializeComponent();
            var s = Strings.Instance;
            _atName = atName;
            _draft = file != null ? ShellDraft.Open(file) : ShellDraft.New(family, s.ColorwayBuilder_DefaultName, from);
            if (file != null) Title = s.Colorway_Edit;
            Subtitle = string.Format(s.ColorwayBuilder_Subtitle_Format, ShellParts.ControllerName(_draft.Family));

            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _previewTimer.Tick += (_, _) => _ = ShowPreviewAsync();
            NameBox.Text = _draft.Name;
            AuthorBox.Text = _draft.Author;
            AboutBox.Text = _draft.About;
            GlossSlider.Value = Math.Round(_draft.Gloss * 100);
            BuildColorRows();
            FrontPicture.Attach(_draft.Front, _draft.Family, s.ColorwayBuilder_FrontPicture, ShellRegions.Shell, QueuePreview);
            BackPicture.Attach(_draft.Back, _draft.Family, s.ColorwayBuilder_BackPicture, ShellRegions.Back, QueuePreview);
            foreach (var button in new[] { LayoutFromFileButton, NoLayoutButton })
                AutomationProperties.SetName(button, s.ColorwayBuilder_Layout + ", " + button.Content);
            ShowLayout();
            LayoutPanel.Visibility = ShellParts.HasLayout(_draft.Family) ? Visibility.Visible : Visibility.Collapsed;
            foreach (var shade in PickerColors) shade.AddValueChanged(Picker, OnPickerChanged);
            _loading = false;
            SetSaving();

            // The preview's model asks the catalog as every model does. While
            // the dialog is open the catalog answers with the draft. A thread
            // that draws a card can still hold this answer when the dialog has
            // closed, so the answer holds the user's files itself.
            var files = _userShell = ShellCatalog.UserShell;
            ShellCatalog.UserShell = id => id == PreviewId ? _shown : files?.Invoke(id);

            Loaded += (_, _) =>
            {
                if (_atName)
                {
                    NameBox.Focus();
                    NameBox.SelectAll();
                }
                else _shades.FirstOrDefault()?.Swatch.Focus();
                _ = ShowPreviewAsync();
            };
            Closed += (_, _) => LetGo();
        }

        private static IEnumerable<DependencyPropertyDescriptor> PickerColors
            => new[] { ColorPickerControl.RedProperty, ColorPickerControl.GreenProperty, ColorPickerControl.BlueProperty }
                .Select(p => DependencyPropertyDescriptor.FromProperty(p, typeof(ColorPickerControl)));

        private void LetGo()
        {
            _previewTimer.Stop();
            // The descriptors keep what listens to them for good.
            foreach (var shade in PickerColors) shade.RemoveValueChanged(Picker, OnPickerChanged);
            _shown = null;
            if (_userShell != null) ShellCatalog.UserShell = _userShell;
            _userShell = null;
            FrontView.Show(null);
            BackView.Show(null);
            _model?.Dispose();
            _model = null;
        }

        // ─────────────────────────────────────────────
        //  The words and the gloss
        // ─────────────────────────────────────────────

        private void Words_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            _draft.Name = NameBox.Text;
            _draft.Author = AuthorBox.Text;
            _draft.About = AboutBox.Text;
            SetSaving();
        }

        private void SetSaving() => SaveAsButton.IsEnabled = SaveAndUseButton.IsEnabled = _draft.CanSave;

        private void Gloss_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;
            _draft.Gloss = GlossSlider.Value / 100;
            QueuePreview();
        }

        private void ResetGloss_Click(object sender, RoutedEventArgs e) => GlossSlider.Value = 0;

        // ─────────────────────────────────────────────
        //  The colors
        // ─────────────────────────────────────────────

        private void BuildColorRows()
        {
            var s = Strings.Instance;
            foreach (var part in ShellParts.Of(_draft.Family)) AddColorRow(part);
            AddColorRow(ShellRegions.Letters);

            // The four letters by themselves, in one row.
            var letters = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var row = Row(s.ColorwayBuilder_EachLetter, null, letters, () =>
            {
                foreach (var letter in ShellParts.Letters) _draft.SetColor(letter, null);
                ShowLetters();
                QueuePreview();
            }, "Reset_?dialog_ColorwayEachLetter_59208");
            foreach (var letter in ShellParts.Letters)
            {
                string word = ShellParts.LetterLabel(_draft.Family, letter);
                var shade = new Shade { Part = letter, Label = s.ColorwayBuilder_EachLetter + ", " + word, Row = row };
                MakeSwatch(shade);
                shade.Swatch.ToolTip = word;
                shade.Sign = new TextBlock
                {
                    Text = SignOf(letter), FontSize = 12, FontWeight = FontWeights.SemiBold, FlowDirection = FlowDirection.LeftToRight,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                shade.Chip.Child = shade.Sign;
                letters.Children.Add(shade.Swatch);
                _shades.Add(shade);
                ShowShade(shade);
            }
        }

        /// <summary>The mark on the button itself: a letter, or the shape of
        /// a PlayStation button.</summary>
        private string SignOf(string letter)
        {
            string word = ShellParts.LetterLabel(_draft.Family, letter);
            if (word.Length == 1) return word;
            return letter switch { ShellRegions.LetterA => "✕", ShellRegions.LetterB => "○", ShellRegions.LetterX => "□", _ => "△" };
        }

        private void AddColorRow(string part)
        {
            var shade = new Shade { Part = part, Label = ShellParts.Label(_draft.Family, part) };
            MakeSwatch(shade);
            shade.Hex = new Wpf.Ui.Controls.TextBox
            {
                Style = (Style)FindResource("DialogTextBox"), Width = 136, MaxLength = 7, PlaceholderText = Strings.Instance.ColorwayBuilder_AsIs,
            };
            TextDirection.SetHoldsNumber(shade.Hex, true);
            AutomationProperties.SetName(shade.Hex, shade.Label);
            shade.Hex.TextChanged += (_, _) => OnHexChanged(shade);
            shade.Hex.LostFocus += (_, _) => WriteHex(shade);
            var end = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            end.Children.Add(shade.Swatch);
            end.Children.Add(shade.Hex);
            shade.Row = Row(shade.Label, ShellParts.Tip(part), end, () => SetShade(shade, null), "Reset_?dialog_Colorway_" + part);
            _shades.Add(shade);
            ShowShade(shade);
        }

        private FrameworkElement Row(string label, string tip, FrameworkElement end, Action reset, string resetId)
        {
            var row = new SettingRow { MinHeight = 38 };
            row.Children.Add(new TextBlock { Style = (Style)FindResource("DialogLabel"), Text = label, ToolTip = tip });
            row.Children.Add(end);
            var button = new SettingResetButton { SettingLabel = label };
            AutomationProperties.SetAutomationId(button, resetId);
            button.Click += (_, _) => reset();
            row.Children.Add(button);
            ColorRows.Children.Add(row);
            return row;
        }

        private void MakeSwatch(Shade shade)
        {
            shade.Chip = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1) };
            shade.Chip.SetResourceReference(Border.BorderBrushProperty, "SteelLineBrush");
            shade.Swatch = new ToggleButton
            {
                Content = shade.Chip, Padding = new Thickness(4), MinWidth = 0, MinHeight = 0, Margin = new Thickness(0, 0, 8, 0),
                ToolTip = Strings.Instance.ThemeBuilder_PickColor,
            };
            AutomationProperties.SetName(shade.Swatch, shade.Label + ", " + Strings.Instance.ThemeBuilder_PickColor);
            shade.Swatch.Checked += (_, _) => StartPicking(shade);
            shade.Swatch.Unchecked += (_, _) => { if (_picking == shade) StopPicking(); };
        }

        /// <summary>The color a row shows: its part's, or for a letter
        /// without its own the one for all letters.</summary>
        private Color? ColorOf(Shade shade) => shade.Sign != null ? _draft.LetterShown(shade.Part) : _draft.ColorOf(shade.Part);

        private void ShowShade(Shade shade)
        {
            PaintShade(shade);
            WriteHex(shade);
        }

        /// <summary>A row's chip in its color.</summary>
        private void PaintShade(Shade shade)
        {
            var color = ColorOf(shade);
            if (color is { } value)
            {
                var fill = new SolidColorBrush(value);
                fill.Freeze();
                shade.Chip.Background = fill;
            }
            else shade.Chip.Background = Brushes.Transparent;
            if (shade.Sign != null)
            {
                if (color is { } ground) shade.Sign.Foreground = ThemeColor.Luminance(ground) > 0.35 ? Brushes.Black : Brushes.White;
                else shade.Sign.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            }
        }

        private void ShowLetters()
        {
            foreach (var shade in _shades)
                if (shade.Sign != null) ShowShade(shade);
        }

        private void WriteHex(Shade shade)
        {
            if (shade.Hex == null) return;
            string text = _draft.ColorOf(shade.Part) is { } color ? ThemeColor.Format(color) : string.Empty;
            if (shade.Hex.Text == text) return;
            bool was = _loading;
            _loading = true;
            try { shade.Hex.Text = text; }
            finally { _loading = was; }
        }

        private void OnHexChanged(Shade shade)
        {
            if (_loading) return;
            string typed = shade.Hex.Text?.Trim();
            // An empty box leaves the part as it is.
            if (string.IsNullOrEmpty(typed))
            {
                if (_draft.ColorOf(shade.Part) != null) SetShade(shade, null, fromHex: true);
            }
            else if (ThemeColor.TryParse(typed, out Color color) && color != _draft.ColorOf(shade.Part)) SetShade(shade, color, fromHex: true);
        }

        /// <summary>A part's color changed by the user: its chip, its box,
        /// the picker when it is this part's, and the controller. A box that
        /// is typed in is left alone, since writing it moves the
        /// caret.</summary>
        private void SetShade(Shade shade, Color? value, bool fromHex = false, bool fromPicker = false)
        {
            _draft.SetColor(shade.Part, value);
            PaintShade(shade);
            if (!fromHex) WriteHex(shade);
            if (shade.Part == ShellRegions.Letters) ShowLetters();
            if (!fromPicker && _picking == shade) LoadPicker(value ?? NoColorStart);
            QueuePreview();
        }

        private void StartPicking(Shade shade)
        {
            foreach (var other in _shades)
                if (other != shade && other.Swatch.IsChecked == true) other.Swatch.IsChecked = false;
            _picking = shade;
            LoadPicker(ColorOf(shade) ?? NoColorStart);
            // The picker stands under the row it is for.
            ColorRows.Children.Remove(Picker);
            ColorRows.Children.Insert(ColorRows.Children.IndexOf(shade.Row) + 1, Picker);
            Picker.Visibility = Visibility.Visible;
            // Both are scrolled into view once the picker has its size, the
            // row first where there is no room for both.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (_picking != shade) return;
                double both = shade.Row.ActualHeight + Picker.Margin.Top + Picker.ActualHeight + Picker.Margin.Bottom;
                shade.Row.BringIntoView(new Rect(0, 0, shade.Row.ActualWidth, Math.Min(both, RowsScroll.ViewportHeight)));
            });
        }

        private void StopPicking()
        {
            _picking = null;
            Picker.Visibility = Visibility.Collapsed;
        }

        private void LoadPicker(Color value)
        {
            bool was = _loading;
            _loading = true;
            try
            {
                Picker.Red = value.R;
                Picker.Green = value.G;
                Picker.Blue = value.B;
            }
            finally { _loading = was; }
        }

        private void OnPickerChanged(object sender, EventArgs e)
        {
            if (_loading || _picking == null) return;
            var picked = Color.FromRgb(Picker.Red, Picker.Green, Picker.Blue);
            if (picked != ColorOf(_picking)) SetShade(_picking, picked, fromPicker: true);
        }

        // ─────────────────────────────────────────────
        //  The full layout
        // ─────────────────────────────────────────────

        private void LayoutFromFile_Click(object sender, RoutedEventArgs e)
        {
            byte[] bytes = ColorwaySideEditor.Choose(this);
            if (bytes != null && !TakeLayout(bytes)) ColorwaySideEditor.Failed(this);
        }

        /// <summary>Takes a painted layout. A PNG or a JPEG goes into the
        /// file as it is. Another kind of picture, or one too large for a
        /// file or too long to be painted, is saved anew at the template's
        /// size. False when it is no picture Windows reads.</summary>
        internal bool TakeLayout(byte[] bytes)
        {
            if (ShellPictures.Read(bytes) == null) return false;
            bool png = bytes[0] == 0x89 && bytes[1] == 0x50, jpeg = bytes[0] == 0xFF && bytes[1] == 0xD8;
            _draft.Layout = (png || jpeg) && bytes.Length <= ShellFile.MaxPictureBytes && BoundedBitmap.Opens(bytes, ShellComposer.LongestSide)
                ? bytes
                : ShellPictures.Encode(BoundedBitmap.FromBytes(bytes, ShellDraft.PictureWidth, ShellDraft.PictureWidth, scaleUp: false));
            ShowLayout();
            QueuePreview();
            return true;
        }

        private void NoLayout_Click(object sender, RoutedEventArgs e)
        {
            _draft.Layout = null;
            ShowLayout();
            LayoutFromFileButton.Focus();
            QueuePreview();
        }

        private void ShowLayout()
        {
            bool any = _draft.Layout != null;
            LayoutView.Source = any ? BoundedBitmap.FromBytes(_draft.Layout, 336, 336, scaleUp: false) : null;
            LayoutFrame.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            NoLayoutNote.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            NoLayoutButton.IsEnabled = any;
        }

        private void Template_Click(object sender, RoutedEventArgs e)
        {
            var s = Strings.Instance;
            var template = ShellComposer.Template(_draft.Family);
            if (template == null) return;
            var dialog = new SaveFileDialog
            {
                Filter = s.ColorwayBuilder_TemplateFilter,
                FileName = ThemeGallery.SafeFileName(ShellParts.ControllerName(_draft.Family)) + ".png",
                DefaultExt = ".png",
                AddExtension = true,
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(this) != true) return;
            Write(dialog.FileName, ThemePicture.EncodePng(template));
        }

        // ─────────────────────────────────────────────
        //  The controller, live
        // ─────────────────────────────────────────────

        private void QueuePreview()
        {
            if (_loading) return;
            _previewTimer.Stop();
            _previewTimer.Start();
        }

        /// <summary>Paints the controller as the draft has it, on both
        /// sides. The pictures are put together on a thread of their own, and
        /// the controller changes once they are ready.</summary>
        internal async Task ShowPreviewAsync()
        {
            _previewTimer.Stop();
            var wanted = _draft.Build(picture => Cut(picture, PreviewPictureWidth));
            wanted.Id = ShellCatalog.FilePrefix + PreviewId;
            _shown = wanted;
            var look = ShellLook.IsReady(_draft.Family, wanted.Id) ? null : await ShellLook.Prepare(_draft.Family, wanted.Id);
            // A later change paints it, or the dialog was closed.
            if (!ReferenceEquals(_shown, wanted)) return;
            var old = _model;
            _model = ControllerModelBase.Create(_draft.Family, wanted.Id, extraControls: true);
            GC.KeepAlive(look);
            FrontView.Show(_model.model3DGroup);
            BackView.Show(_model.model3DGroup);
            old?.Dispose();
        }

        /// <summary>A side's picture as it is placed, for the file or, less
        /// wide, for the preview. The preview's is kept until the picture is
        /// another one or is moved, so a color does not cut it again.</summary>
        private byte[] Cut(ShellDraftPicture picture, int width)
        {
            var source = (ReferenceEquals(picture, _draft.Front) ? FrontPicture : BackPicture).Source;
            if (source == null) return null;
            if (width == PreviewPictureWidth && _cuts.TryGetValue(picture, out var kept) && kept.Of == picture.Bytes && kept.Placement == picture.Placement)
                return kept.Cut;
            var frame = ShellAtlasMap.FrameOf(_draft.Family);
            byte[] cut = ShellPictures.Encode(ShellPictures.Cut(source, picture, frame.SizeX / frame.SizeZ, width));
            if (width == PreviewPictureWidth) _cuts[picture] = (picture.Bytes, picture.Placement, cut);
            return cut;
        }

        private readonly Dictionary<ShellDraftPicture, (byte[] Of, ShellPlacement Placement, byte[] Cut)> _cuts = new();

        // ─────────────────────────────────────────────
        //  Saving and leaving
        // ─────────────────────────────────────────────

        private void SaveAs_Click(object sender, RoutedEventArgs e)
        {
            string path = AskPath();
            if (path != null && TrySave(path)) Title = Strings.Instance.Colorway_Edit;
        }

        private void SaveAndUse_Click(object sender, RoutedEventArgs e)
        {
            string path = _draft.Path ?? AskPath();
            if (path == null || !TrySave(path)) return;
            Used = UserShells.Files.FirstOrDefault(f => string.Equals(f.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))?.Id;
            _leave = true;
            DialogResult = true;
        }

        private string AskPath()
        {
            var dialog = new SaveFileDialog
            {
                Filter = Strings.Instance.Colorway_FileFilter,
                FileName = ColorwayMenu.FileNameOf(_draft.Name.Trim()),
                DefaultExt = ShellFile.Extension,
                AddExtension = true,
                OverwritePrompt = true,
                InitialDirectory = AppDomain.CurrentDomain.BaseDirectory,
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }

        /// <summary>Writes the colorway to a file and lists it. False when
        /// the file would be too large to be read again, cannot be written
        /// or cannot be read back, which a notice says. A file that could
        /// not be read again never takes the place of a good one.</summary>
        internal bool TrySave(string path)
        {
            TakeTyped();
            if (!_draft.CanSave) return false;
            byte[] file = ShellFile.Serialize(_draft.Build(picture => Cut(picture, ShellDraft.PictureWidth)));
            if (!ShellDraft.CanBeRead(file)) return Say(Strings.Instance.ColorwayBuilder_TooLarge);
            if (!Write(path, file)) return false;
            if (UserShells.Register(path, out ShellFault fault) == null) return Say(ColorwayChoices.AddFailedText(fault));
            _draft.WasSaved(path);
            return true;
        }

        /// <summary>A number box writes when it is left, and Enter and
        /// Escape leave none. What stands in one counts as typed.</summary>
        private void TakeTyped()
        {
            foreach (var waiting in BindingOperations.GetSourceUpdatingBindings(this)) waiting.UpdateSource();
        }

        /// <summary>What says that a file was not saved. A test takes the
        /// words in its place.</summary>
        internal Action<string> Tell;

        private bool Say(string why)
        {
            if (Tell != null) Tell(why);
            else ConfirmDialog.Notice(this, Title, why);
            return false;
        }

        private bool Write(string path, byte[] bytes)
        {
            try
            {
                ThemeFile.WriteBytes(path, bytes);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                return Say(string.Format(Strings.Instance.Colorway_SaveFailed_Format, ex.Message));
            }
        }

        /// <summary>What asks before unsaved work is dropped. A test answers
        /// in its place.</summary>
        internal Func<bool> AskLeave;

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel || _leave) return;
            TakeTyped();
            if (!_draft.IsChanged) return;
            var s = Strings.Instance;
            bool leave = AskLeave?.Invoke() ?? ConfirmDialog.Show(this, Title, s.ColorwayBuilder_Unsaved, s.ColorwayBuilder_Discard);
            if (!leave) e.Cancel = true;
        }
    }
}
