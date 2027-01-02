using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using PadForge.Common;
using PadForge.Common.Shells;
using PadForge.Common.Themes;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Views.Controls
{
    /// <summary>
    /// The colorway list of a controller's picture and what can be done with
    /// it. The 3D and the 2D view each have a picker and this menu beside
    /// it, and both go through here: the lines and their headings, their
    /// pictures, finding by typing, files dropped on the picture, and the
    /// menu's six actions. The user's files are handled the way Settings
    /// handles theme files (<see cref="ThemeGallery"/>).
    /// </summary>
    public partial class ColorwayMenu : UserControl
    {
        private ComboBox _picker;
        private TextBlock _note;
        private Func<PadViewModel> _slot;
        private List<ColorwayChoice> _choices = new();
        private bool _filling;
        private CancellationTokenSource _drawing;
        // The line the user looks at, which the drawing thread reads.
        private volatile int _looked;
        private string _typed = string.Empty;
        private readonly DispatcherTimer _typedOut = new() { Interval = TimeSpan.FromSeconds(1) };

        public ColorwayMenu()
        {
            InitializeComponent();
            _typedOut.Tick += (_, _) =>
            {
                _typedOut.Stop();
                _typed = string.Empty;
            };
        }

        /// <summary>The controller family the list is for, as a slot stores
        /// it.</summary>
        internal string Family { get; private set; }

        /// <summary>The folder of the 2D view's art, which the lines'
        /// pictures show then. Null in the 3D view.</summary>
        internal string Folder { get; private set; }

        internal IReadOnlyList<ColorwayChoice> Choices => _choices;

        private ColorwayChoice Picked => _picker?.SelectedItem as ColorwayChoice;

        private PadViewModel Slot => _slot?.Invoke();

        // ─────────────────────────────────────────────
        //  The picker
        // ─────────────────────────────────────────────

        /// <summary>Takes charge of a view's picker, and of the line of text
        /// under it, which says why the picked colorway is not the one that
        /// shows. Files dropped on <paramref name="dropZone"/> are
        /// added.</summary>
        internal void Attach(ComboBox picker, TextBlock note, FrameworkElement dropZone, Func<PadViewModel> slot)
        {
            _picker = picker;
            _note = note;
            _slot = slot;
            picker.IsTextSearchEnabled = false;
            picker.MaxDropDownHeight = 420;
            picker.ItemContainerStyle = (Style)Resources["ColorwayLineItem"];
            picker.ItemTemplateSelector = new LineSelector
            {
                Line = (DataTemplate)Resources["ColorwayLine"],
                Picked = (DataTemplate)Resources["ColorwayPickedLine"],
            };
            picker.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)Resources["ColorwayGroupHead"] });
            picker.SelectionChanged += Picker_SelectionChanged;
            picker.DropDownOpened += (_, _) => Draw();
            picker.DropDownClosed += (_, _) =>
            {
                _drawing?.Cancel();
                ColorwayPictures.Closed();
            };
            picker.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(List_ScrollChanged));
            picker.PreviewTextInput += Picker_PreviewTextInput;
            picker.PreviewKeyDown += Picker_PreviewKeyDown;

            dropZone.AllowDrop = true;
            dropZone.DragOver += (_, e) =>
            {
                e.Effects = FilesOf(e.Data).Any(IsShellFile) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            dropZone.Drop += (_, e) =>
            {
                e.Handled = true;
                AddDropped(FilesOf(e.Data));
            };
            // Windows keeps an Explorer drag from a window with
            // administrator rights, which PadForge's has.
            _ = new ShellDrop(dropZone, files => AddDropped(files));
        }

        /// <summary>Lists a family's colorways and picks the slot's. The 2D
        /// view names the <paramref name="folder"/> of its art.</summary>
        internal void Show(string family, List<ColorwayChoice> choices, string chosen, string folder = null)
        {
            Family = ColorwayChoices.KeyOf(family);
            Folder = folder;
            _choices = choices;
            _filling = true;
            try
            {
                var view = new ListCollectionView(choices);
                // One kind alone needs no heading over it.
                if (choices.Select(c => c.Kind).Distinct().Count() > 1)
                    view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ColorwayChoice.Group)));
                _picker.ItemsSource = view;
                _picker.SelectedItem = ColorwayChoices.Picked(choices, chosen);
                _note.Text = FaultNote(Picked) ?? string.Empty;
                _note.Visibility = _note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _filling = false;
            }
            bool paints = ColorwayChoices.CanPaint(family);
            _picker.Visibility = paints || choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            Visibility = paints ? Visibility.Visible : Visibility.Collapsed;
            if (_picker.IsDropDownOpen) Draw();
        }

        /// <summary>Picks the look the controller has without a choice. It
        /// stands where its name falls in the list, which runs from A to
        /// Z.</summary>
        internal void PickOwn() => _picker.SelectedItem = ColorwayChoices.Picked(_choices, null);

        /// <summary>What stands under the picker for a colorway that cannot
        /// be shown now, or null.</summary>
        internal static string FaultNote(ColorwayChoice picked)
            => picked == null || picked.Fault == ShellFault.None
                ? null
                : string.Format(Strings.Instance.Colorway_FaultNote_Format, picked.Name) + " " + picked.Note;

        private void Picker_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_filling || Picked == null || Slot == null) return;
            // The slot's PropertyChanged brings the view its new model.
            Slot.SetModelAppearance(Family, Picked.Id);
        }

        /// <summary>The pictures of the lines, made while the list is open.
        /// It opens on the picked line, so those around it come first, and
        /// after that those the list is scrolled to.</summary>
        private void Draw()
        {
            _drawing?.Cancel();
            _drawing = new CancellationTokenSource();
            _looked = Math.Max(0, _choices.IndexOf(Picked));
            ColorwayPictures.Fill(Family, _choices, () => _looked, Dispatcher, _drawing.Token, Folder);
        }

        // The lines are of one height but for a few, so the middle of what
        // shows tells the line there near enough.
        private void List_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.VerticalChange != 0 && e.ExtentHeight > 0)
                _looked = (int)((e.VerticalOffset + e.ViewportHeight / 2) / e.ExtentHeight * _choices.Count);
        }

        /// <summary>Typing goes to the next colorway with a word that starts
        /// with the letters: "fett" finds Boba Fett.</summary>
        private void Picker_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            // The space bar opens the list when nothing was typed before it.
            if (_typed.Length == 0 && e.Text == " ") return;
            Type(e.Text);
            e.Handled = true;
        }

        /// <summary>More letters of the name that is being looked for. The
        /// same letter again goes on to the next name with it.</summary>
        internal void Type(string text)
        {
            _typedOut.Stop();
            _typedOut.Start();
            bool again = _typed.Length > 0 && _typed.All(c => char.ToUpperInvariant(c) == char.ToUpperInvariant(text[0])) && text.Length == 1;
            _typed = again ? _typed : _typed + text;
            string looked = again ? text : _typed;
            int from = _choices.IndexOf(_picker.IsDropDownOpen ? Focused() ?? Picked : Picked);
            int found = ColorwayChoices.Find(_choices, looked, looked.Length == 1 ? from + 1 : from);
            if (found < 0) return;
            if (!_picker.IsDropDownOpen) _picker.SelectedItem = _choices[found];
            else if (_picker.ItemContainerGenerator.ContainerFromItem(_choices[found]) is ComboBoxItem line)
            {
                line.BringIntoView();
                line.Focus();
            }
        }

        private static ColorwayChoice Focused() => (Keyboard.FocusedElement as ComboBoxItem)?.Content as ColorwayChoice;

        // Delete on one of the user's files takes it off the list, as it
        // does on a theme file's tile. An open list closes before its
        // lines are made anew: the picker then has the keyboard, which
        // would leave it with the line.
        private void Picker_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete || Keyboard.Modifiers != ModifierKeys.None) return;
            var line = _picker.IsDropDownOpen ? Focused() : Picked;
            if (line?.IsFile != true) return;
            _picker.IsDropDownOpen = false;
            Remove(line);
            e.Handled = true;
        }

        /// <summary>The template of a line in the open list, and the one of
        /// the closed picker.</summary>
        private sealed class LineSelector : DataTemplateSelector
        {
            internal DataTemplate Line, Picked;

            public override DataTemplate SelectTemplate(object item, DependencyObject container)
                => item is not ColorwayChoice ? null
                    : container is FrameworkElement { TemplatedParent: ComboBoxItem } ? Line : Picked;
        }

        // ─────────────────────────────────────────────
        //  The menu
        // ─────────────────────────────────────────────

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            Menu.PlacementTarget = MoreButton;
            Menu.Placement = PlacementMode.Bottom;
            Menu.IsOpen = true;
        }

        // A right click and the Menu key open it too.
        private void Menu_Opened(object sender, RoutedEventArgs e) => SetMenu();

        /// <summary>What the menu can do with the picked colorway. Edit,
        /// Rename and Remove are for the user's files, and a file that
        /// cannot be read can only be removed.</summary>
        internal void SetMenu()
        {
            var picked = Picked;
            bool file = picked?.IsFile == true, whole = file && picked.Fault == ShellFault.None;
            EditItem.IsEnabled = whole;
            RenameItem.IsEnabled = whole;
            RemoveItem.IsEnabled = file;
            SaveCopyItem.IsEnabled = picked != null && ShellCatalog.Usable(Family, picked.Id) != null;
        }

        private Window Owner => Window.GetWindow(this);

        private void New_Click(object sender, RoutedEventArgs e) => Build(null, atName: true);

        private void Edit_Click(object sender, RoutedEventArgs e) => Build(PickedFile(), atName: false);

        private void Rename_Click(object sender, RoutedEventArgs e) => Build(PickedFile(), atName: true);

        private ShellDefinition PickedFile()
            => Picked is { IsFile: true } picked ? ShellCatalog.Usable(Family, picked.Id) : null;

        /// <summary>The builder: on one of the user's files, or for a new
        /// colorway that starts from the picked one when it is made of
        /// colors and pictures itself.</summary>
        private void Build(ShellDefinition file, bool atName)
        {
            var (family, slot) = (Family, Slot);
            var from = file == null && Picked != null ? ShellCatalog.Usable(family, Picked.Id) : null;
            string used = ColorwayBuilderDialog.Show(Owner, family, file, from, atName);
            if (used != null) slot?.SetModelAppearance(family, used);
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            var (family, slot) = (Family, Slot);
            var dialog = new OpenFileDialog { Filter = Strings.Instance.Colorway_FileFilter, CheckFileExists = true, Multiselect = true };
            if (dialog.ShowDialog(Owner) == true) Add(dialog.FileNames, family, slot);
        }

        private static bool IsShellFile(string path)
            => string.Equals(Path.GetExtension(path), ShellFile.Extension, StringComparison.OrdinalIgnoreCase);

        private static string[] FilesOf(IDataObject data)
            => data?.GetDataPresent(DataFormats.FileDrop) == true && data.GetData(DataFormats.FileDrop) is string[] files ? files : Array.Empty<string>();

        // Explorer waits until the drop returns, so what it brought is
        // added right after.
        private void AddDropped(string[] files)
        {
            var (family, slot) = (Family, Slot);
            var shells = files.Where(IsShellFile).ToArray();
            if (shells.Length > 0) Dispatcher.BeginInvoke(new Action(() => Add(shells, family, slot)));
        }

        /// <summary>Lists shell files where they are. The last one that is
        /// for this controller is picked. One for another controller is
        /// listed there, and a notice says so. The family and the slot are
        /// the ones the files were asked for: the slot can become another
        /// controller while a dialog is open, or this menu another slot's,
        /// as when the profile changes with the game.</summary>
        internal void Add(IReadOnlyList<string> files, string family, PadViewModel slot)
        {
            var s = Strings.Instance;
            string pick = null;
            var notes = new List<string>();
            foreach (string file in files)
            {
                var shell = UserShells.Register(file, out ShellFault fault);
                if (shell == null) notes.Add((files.Count > 1 ? Path.GetFileName(file) + ". " : string.Empty) + ColorwayChoices.AddFailedText(fault));
                else if (string.Equals(shell.Family, family, StringComparison.OrdinalIgnoreCase)) pick = shell.Id;
                else notes.Add(string.Format(s.Colorway_OtherController_Format, shell.Name, ShellParts.ControllerName(shell.Family)));
            }
            if (pick != null) slot?.SetModelAppearance(family, pick);
            if (notes.Count == 0) return;
            string said = string.Join(Environment.NewLine, notes);
            if (Tell != null) Tell(said);
            else ConfirmDialog.Notice(Owner, s.Pad_Colorway, said);
        }

        /// <summary>What says which files were not added here. A test takes
        /// the words in its place.</summary>
        internal Action<string> Tell;

        /// <summary>The name a colorway's file is offered under.</summary>
        internal static string FileNameOf(string name) => ThemeGallery.SafeFileName(name, "Colorway") + ShellFile.Extension;

        private void SaveCopy_Click(object sender, RoutedEventArgs e)
        {
            var s = Strings.Instance;
            var picked = Picked;
            byte[] copy = CopyOf(Family, picked?.Id);
            if (copy == null) return;
            var dialog = new SaveFileDialog
            {
                Filter = s.Colorway_FileFilter,
                FileName = FileNameOf(picked.Name),
                DefaultExt = ShellFile.Extension,
                AddExtension = true,
                OverwritePrompt = true,
                InitialDirectory = AppDomain.CurrentDomain.BaseDirectory,
            };
            if (dialog.ShowDialog(Owner) != true) return;
            try
            {
                ThemeFile.WriteBytes(dialog.FileName, copy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                ConfirmDialog.Notice(Owner, s.Pad_Colorway, string.Format(s.Colorway_SaveFailed_Format, ex.Message));
            }
        }

        /// <summary>What Save a Copy writes: the shell with what the list
        /// tells about it, in the user's language. The user's own file is
        /// written as it was read. Null for a colorway that is no
        /// shell.</summary>
        internal static byte[] CopyOf(string family, string id)
        {
            var shell = ShellCatalog.Usable(family, id);
            if (shell == null) return null;
            if (!ShellCatalog.IsUserId(id))
            {
                shell = shell.Copy();
                shell.About = ColorwayChoices.StoryOf(ColorwayChoices.KeyOf(family), id);
            }
            return ShellFile.Serialize(shell);
        }

        private void Remove_Click(object sender, RoutedEventArgs e) => Remove(Picked);

        /// <summary>Takes a file off the list. The file stays where it is,
        /// and a slot that wears it goes back to the controller's own
        /// look.</summary>
        internal void Remove(ColorwayChoice line)
        {
            if (line is not { IsFile: true }) return;
            if (ReferenceEquals(line, Picked)) Slot?.SetModelAppearance(Family, null);
            UserShells.Unregister(line.Id);
        }
    }
}
