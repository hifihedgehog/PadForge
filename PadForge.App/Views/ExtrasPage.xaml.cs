using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Controls;

namespace PadForge.Views
{
    /// <summary>
    /// The Extras page (#574): a catalog of the optional features and a page
    /// for each. The catalog and the sixteen pages are panels of one scroll view,
    /// and this class shows one of them at a time.
    ///
    /// <para>An extra is named by its key (<see cref="Keys"/>). The key names
    /// its tile (key + "Tile"), its page (key + "Page") and, where the page
    /// has one, its More row (key + "More").</para>
    ///
    /// <para>Every extra's page has one frame, as its board draws it: the way
    /// back to the catalog, a head with the extra's square, its name and one
    /// line, its switch and reset, then a status card, the cards of
    /// settings, a More card that opens the rest in place, and a note whose
    /// bracketed words link to the Devices page or to a controller's Macros
    /// &amp; Menus.</para>
    /// </summary>
    public partial class ExtrasPage : UserControl
    {
        /// <summary>The extras in catalog order: More Ways to Play, Send It
        /// Elsewhere, On Screen, With Other Programs.</summary>
        public static readonly IReadOnlyList<string> Keys = new[]
        {
            "WebController", "RemotePlay", "HeadTracking", "GameTelemetry", "TwitchChat",
            "RemoteLink", "MotionServer", "GameMods",
            "Overlays", "TouchpadOverlay", "TouchController", "ScreenOverlay", "Crosshair", "Magnifier",
            "Automation", "Plugins",
        };

        /// <summary>Back to the catalog from an extra's page: Alt+Left and
        /// the keyboard's Back key, as in a browser and in Windows Settings.
        /// A command of its own and not NavigationCommands.BrowseBack, whose
        /// gestures include Backspace: pressed in one of the pages'
        /// read-only address boxes, which do not take it, Backspace would
        /// leave the page.</summary>
        private static readonly RoutedCommand BackCommand = new RoutedCommand("ExtrasBack", typeof(ExtrasPage),
            new InputGestureCollection { new KeyGesture(Key.Left, ModifierKeys.Alt), new KeyGesture(Key.BrowserBack) });

        public ExtrasPage()
        {
            InitializeComponent();
            CommandBindings.Add(new CommandBinding(BackCommand,
                (_, e) => { ShowCatalog(); e.Handled = true; },
                (_, e) => { e.CanExecute = CurrentExtra != null; e.Handled = true; }));
            // A file dropped from Explorer on the Plugins page while PadForge
            // runs with rights the shell lacks (#600 item 18, ShellDrop).
            _pluginDrop = new ShellDrop(this, DropPluginFiles, () => CurrentExtra == "Plugins");
            IsVisibleChanged += (_, _) => { FollowDisplays(); FollowTouchController(); FollowOverlays(); FollowRemotePlay(); };
            DataContextChanged += (_, _) => FollowTouchController();
            Loaded += (_, _) => FollowWindow(Window.GetWindow(this));
            Unloaded += (_, _) => FollowWindow(null);
            // The Scripts card keeps its own rows, checked each time it
            // shows (#600 item 26).
            AutomationScriptsCard.DataContext = ScriptsCardModel;
            AutomationScriptsCard.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) _ = ScriptsCardModel.RefreshAsync();
            };
        }

        /// <summary>The Scripts card's rows (#600 item 26).</summary>
        internal ViewModels.ScriptLibraryRows ScriptsCardModel { get; } = new ViewModels.ScriptLibraryRows();

        /// <summary>The key of the extra whose page is showing, or null while
        /// the catalog is.</summary>
        public string CurrentExtra { get; private set; }

        /// <summary>Raised after an extra's page or the catalog shows. The
        /// window's connected mark hides while Automation's page shows
        /// (#600 item 13).</summary>
        public event EventHandler ExtraShown;

        /// <summary>Shows the catalog. Coming back from an extra's page, the
        /// keyboard focus goes to that extra's tile, so the next Tab goes on
        /// from where the user left.</summary>
        public void ShowCatalog()
        {
            string from = CurrentExtra;
            Show(null);
            if (from != null && FindName(from + "Tile") is ExtraTile tile)
                FocusWhenShown(() => tile.FocusOpen());
        }

        /// <summary>Whether an extra of that key has a page here.</summary>
        public bool HasPage(string key) => key != null && FindName(key + "Page") is FrameworkElement;

        /// <summary>Shows one extra's page, or the catalog for null. An
        /// unknown key changes nothing and returns false.</summary>
        public bool Show(string key)
        {
            if (key != null && !HasPage(key)) return false;
            CatalogView.Visibility = key == null ? Visibility.Visible : Visibility.Collapsed;
            foreach (string k in Keys)
                if (FindName(k + "Page") is FrameworkElement page)
                    page.Visibility = k == key ? Visibility.Visible : Visibility.Collapsed;
            CurrentExtra = key;
            PageScroll.ScrollToTop();
            FollowDisplays();
            _pluginDrop.Follow();
            FollowTouchController();
            FollowOverlays();
            FollowRemotePlay();
            RefreshAutomationPage();
            ExtraShown?.Invoke(this, EventArgs.Empty);
            return true;
        }

        /// <summary>The Overlays page asks whether RivaTuner runs each time
        /// it shows and each time PadForge's window is activated, for the
        /// line under its Output choice (#623). A user who starts RivaTuner
        /// in another window comes back to a page that stayed visible.
        /// Nothing asks on a timer.</summary>
        private void FollowOverlays()
        {
            if (IsVisible && CurrentExtra == "Overlays")
                (DataContext as ViewModels.DashboardViewModel)?.RefreshRivaTunerStatus();
        }

        /// <summary>The Remote Play page's times name today, so they are read
        /// again when it shows and when PadForge's window is
        /// activated.</summary>
        private void FollowRemotePlay()
        {
            if (IsVisible && CurrentExtra == "RemotePlay")
                (DataContext as ViewModels.DashboardViewModel)?.RemotePlay.Refresh();
        }

        // The window the page is loaded in, whose activation the Overlays
        // and the Remote Play page follow.
        private Window _window;

        private void FollowWindow(Window window)
        {
            if (_window != null) _window.Activated -= OnWindowActivated;
            _window = window;
            if (window != null) window.Activated += OnWindowActivated;
        }

        private void OnWindowActivated(object sender, EventArgs e)
        {
            FollowOverlays();
            FollowRemotePlay();
        }

        private void Tile_OpenRequested(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is ExtraTile tile && Open(tile.Key)) e.Handled = true;
        }

        /// <summary>The link in the Remote Play page's Watch Another
        /// PC.</summary>
        private void RemoteLinkLink_Click(object sender, RoutedEventArgs e) => Open("RemoteLink");

        /// <summary>Goes to an extra's page from a tile or a link here, which
        /// had the focus and is gone from the screen then. The way back is the
        /// page's first control, so the focus goes there.</summary>
        private bool Open(string key)
        {
            if (!Show(key)) return false;
            var page = (FrameworkElement)FindName(key + "Page");
            FocusWhenShown(() => page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
            return true;
        }

        private void Back_Click(object sender, RoutedEventArgs e) => ShowCatalog();

        /// <summary>The mouse's Back button goes back to the catalog.</summary>
        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseDown(e);
            if (e.ChangedButton != MouseButton.XButton1 || CurrentExtra == null) return;
            ShowCatalog();
            e.Handled = true;
        }

        /// <summary>Runs after the panel just shown has been laid out, since
        /// a collapsed panel's controls cannot take the focus.</summary>
        private void FocusWhenShown(Func<bool> focus)
            => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => focus()));

        /// <summary>Raised by the Devices link in the notes of the Head Tracking
        /// and Game Telemetry pages.</summary>
        public event EventHandler OpenDevicesRequested;

        /// <summary>Raised by the Macros &amp; Menus link in the Overlays page's note.</summary>
        public event EventHandler OpenMenusRequested;

        private void DevicesLink_Click(object sender, RoutedEventArgs e)
            => OpenDevicesRequested?.Invoke(this, EventArgs.Empty);

        private void MenusLink_Click(object sender, RoutedEventArgs e)
            => OpenMenusRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Opens the custom telemetry formats (#531) and keeps the
        /// list the user saved.</summary>
        private void GameTelemetryFormatsButton_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DashboardViewModel vm) return;
            var dlg = new CustomTelemetryFormatsDialog(vm.GameTelemetryFormats) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() == true && dlg.Result != null)
                vm.GameTelemetryFormats = dlg.Result;
        }

        /// <summary>Opens the chat command words (#555), as the Twitch Chat row
        /// on the Devices page does.</summary>
        private void ManageChatCommands_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new ChatCommandsDialog { Owner = Window.GetWindow(this) };
            dlg.ShowDialog();
        }

        /// <summary>Rename beside a paired PC: the caret goes into its name with
        /// the name selected, as a macro's rename button does on the
        /// controller page.</summary>
        private void PeerRename_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not TextBox box) return;
            box.Focus();
            box.SelectAll();
        }

        // ─────────────────────────────────────────────
        //  Crosshair and Magnifier (#585)
        // ─────────────────────────────────────────────

        /// <summary>Chooses an Image crosshair's picture: any picture Windows
        /// reads. It shows at its own size until the size is changed.</summary>
        private void CrosshairPicture_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ViewModels.CrosshairItem item) return;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = PadForge.Resources.Strings.Strings.Instance.Extras_Crosshair_PictureFilter,
                Title = item.Title,
                CheckFileExists = true,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            item.UsePicture(PadForge.Common.IconPackageManager.MakeStoredPath(dialog.FileName));
        }

        private DispatcherTimer _displayTimer;

        /// <summary>The Display boxes take in a display plugged in or out, once
        /// a second while the Crosshair or the Magnifier page is on the
        /// screen, as the Lighting group's box does.</summary>
        private void FollowDisplays()
        {
            if (!IsVisible || CurrentExtra is not ("Crosshair" or "Magnifier" or "TouchController"))
            {
                _displayTimer?.Stop();
                return;
            }
            if (_displayTimer == null)
            {
                _displayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _displayTimer.Tick += (_, _) =>
                {
                    if (DataContext is not ViewModels.DashboardViewModel dash) return;
                    foreach (var crosshair in dash.Crosshairs) crosshair.RefreshDisplays();
                    dash.Magnifier.RefreshDisplays();
                    dash.TouchControllerPage.RefreshDisplays();
                };
            }
            _displayTimer.Start();
        }

        // ─────────────────────────────────────────────
        //  Touch Controller (#599)
        // ─────────────────────────────────────────────

        private ViewModels.TouchControllerPage _touchPage;

        /// <summary>The Touch Controller's rows and pictures are made while
        /// its page is the one open, and drawn at the display's scale under
        /// the page. A page that stands in no window (a picture of it) counts
        /// as shown once it is the one open. Remove's question is
        /// PadForge's own confirmation.</summary>
        private void FollowTouchController()
        {
            var page = (DataContext as ViewModels.DashboardViewModel)?.TouchControllerPage;
            if (!ReferenceEquals(page, _touchPage) && _touchPage != null)
            {
                _touchPage.PageShown = false;
                _touchPage.ConfirmRemove = null;
            }
            _touchPage = page;
            if (page == null) return;
            page.ConfirmRemove = ConfirmPadRemove;
            bool shown = CurrentExtra == "TouchController" && (IsVisible || PresentationSource.FromVisual(this) == null);
            if (shown) page.PictureScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            page.PageShown = shown;
        }

        /// <summary>The pictures follow the display's scale when the window
        /// moves to another display.</summary>
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (_touchPage != null) _touchPage.PictureScale = newDpi.DpiScaleX;
        }

        private bool ConfirmPadRemove(string name, IReadOnlyList<string> profiles)
        {
            var s = PadForge.Resources.Strings.Strings.Instance;
            string list = string.Join(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ListSeparator + " ", profiles);
            return ConfirmDialog.Show(Window.GetWindow(this), s.Extras_TouchController_RemoveTitle,
                string.Format(System.Globalization.CultureInfo.CurrentCulture, s.Extras_TouchController_RemoveMessage_Format, name, list),
                s.Common_Remove);
        }

        /// <summary>A button whose menu opens under it: Remote Play's Pause,
        /// the Touch Controller's New Pad and the dots of an assistant's
        /// row.</summary>
        private void MenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement button || button.ContextMenu is not { } menu) return;
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.DataContext = button.DataContext;
            menu.IsOpen = true;
        }

        /// <summary>Windows' Touch page, where its three- and four-finger
        /// gestures are turned off. Windows has no switch for one
        /// window.</summary>
        internal const string TouchSettingsUri = "ms-settings:devices-touch";

        private void OpenTouchSettings_Click(object sender, RoutedEventArgs e)
            => PadForge.Common.ShellLaunch.TryStart(new System.Diagnostics.ProcessStartInfo { FileName = TouchSettingsUri, UseShellExecute = true }, out _);

        // ─────────────────────────────────────────────
        //  Automation (#600)
        // ─────────────────────────────────────────────

        /// <summary>Save a Library…, under the Scripts card's More: one Save
        /// dialog whose file types are the libraries PadForge carries. The
        /// type the user leaves picked is the library written, by
        /// a <c>--install</c> copy, which the page does not wait
        /// on.</summary>
        private async void SaveAutomationLibrary_Click(object sender, RoutedEventArgs e)
        {
            var all = PadForge.Services.Automation.AutomationLibraries.All;
            var s = PadForge.Resources.Strings.Strings.Instance;
            string title = s.Extras_Automation_SaveLibrary.TrimEnd('…');
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = title,
                Filter = LibraryFilter(all),
                FilterIndex = 1,
                FileName = all[0].FileName,
                DefaultExt = System.IO.Path.GetExtension(all[0].FileName),
                AddExtension = true,
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            var picked = all[Math.Clamp(dialog.FilterIndex, 1, all.Count) - 1];
            string file = dialog.FileName;
            PadForge.Services.Automation.IAutomationLibraries libraries = PadForge.Services.Automation.AutomationLibraries.Instance;
            try
            {
                await System.Threading.Tasks.Task.Run(() => libraries.Save(picked.Kind, file));
            }
            catch (Exception)
            {
                // The install's own words are English, and say what the
                // command line says: the notice says it in the user's.
                ConfirmDialog.Notice(Window.GetWindow(this), title, s.Extras_Automation_NotSaved);
            }
        }

        /// <summary>The Save dialog's file types, one for each library, in
        /// the order given.</summary>
        internal static string LibraryFilter(IReadOnlyList<PadForge.Services.Automation.AutomationLibrary> libraries)
            => string.Join("|", System.Linq.Enumerable.Select(libraries, l => l.Filter));

        /// <summary>Export Activity…: the record as text, where the user
        /// picks. Activity leaves memory only this way or inside a problem
        /// recording (#600 item 12).</summary>
        private async void ExportAutomationActivity_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DashboardViewModel vm) return;
            var s = PadForge.Resources.Strings.Strings.Instance;
            string title = s.Extras_Automation_ExportTitle;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = title,
                FileName = ActivityFileName(DateTime.Now),
                DefaultExt = ".txt",
                Filter = s.Extras_Automation_ExportFilter + "|*.txt",
                AddExtension = true,
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            string file = dialog.FileName;
            string text = vm.AutomationActivityText() ?? string.Empty;
            // Written in this process (UserSave.FileAsync).
            if (!await ExportActivityAsync(text, file))
                ConfirmDialog.Notice(Window.GetWindow(this), title, s.Extras_Automation_NotSaved);
        }

        /// <summary>The activity as UTF-8 text with its mark, saved as the
        /// user. True when it is saved.</summary>
        internal static System.Threading.Tasks.Task<bool> ExportActivityAsync(string text, string file)
            => PadForge.Services.UserSave.FileAsync(stream =>
            {
                var utf8 = new System.Text.UTF8Encoding(true);
                byte[] mark = utf8.GetPreamble(), body = utf8.GetBytes(text ?? string.Empty);
                stream.Write(mark, 0, mark.Length);
                stream.Write(body, 0, body.Length);
            }, file);

        /// <summary>Export Activity…'s name in the Save box, in the user's
        /// language, with the time it was asked for.</summary>
        internal static string ActivityFileName(DateTime when)
            => string.Format(System.Globalization.CultureInfo.CurrentCulture, PadForge.Resources.Strings.Strings.Instance.Extras_Automation_ExportFileName_Format,
                when.ToString("yyyy-MM-dd HHmm", System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>The Automation page asks which assistant programs are on
        /// this PC each time it shows (#600 item 9).</summary>
        private void RefreshAutomationPage()
        {
            if (CurrentExtra == "Automation" && DataContext is ViewModels.DashboardViewModel vm)
                _ = vm.RefreshAssistantRowsAsync();
        }

        // ── Plugins (#600) ──

        // A file being read for a confirmation: a second press waits for it.
        private bool _describingPlugin;

        /// <summary>The path, signer and SHA-256 the confirmation shows, read
        /// off the interface's thread: a large file's hash and the signature
        /// check hold no page. Null when the file cannot be read.</summary>
        private async System.Threading.Tasks.Task<ViewModels.PluginApproval> DescribePluginAsync(ViewModels.IPluginsPageActions actions, string path)
        {
            _describingPlugin = true;
            try { return await DescribeOffTheInterfaceThread(actions, path); }
            finally { _describingPlugin = false; }
        }

        internal static System.Threading.Tasks.Task<ViewModels.PluginApproval> DescribeOffTheInterfaceThread(ViewModels.IPluginsPageActions actions, string path)
            => System.Threading.Tasks.Task.Run(() => actions.Describe(path));

        /// <summary>Add a Plugin…: the file picker, then PadForge's own
        /// confirmation with the file's path, signer and SHA-256, Cancel the
        /// default. The plugin is added for the bytes the confirmation
        /// showed.</summary>
        private void AddPlugin_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DashboardViewModel vm || vm.PluginActions is null) return;
            if (_describingPlugin) return;
            var s = PadForge.Resources.Strings.Strings.Instance;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = s.Plugins_Confirm_Title,
                Filter = s.Plugins_Add_Filter,
                CheckFileExists = true,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            AddPluginFile(dialog.FileName);
        }

        /// <summary>A file dropped on the Plugins page (#600 item 18) is
        /// offered as a copy, a folder or several files are not.</summary>
        private void PluginsPage_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = DroppedPluginFile(e.Data) != null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        /// <summary>A dropped file goes through the same confirmation as Add
        /// a Plugin….</summary>
        private void PluginsPage_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true && e.Data.GetData(DataFormats.FileDrop) is string[] files)
                DropPluginFiles(files);
        }

        /// <summary>Takes the shell's drop on the Plugins page in a copy with
        /// rights the shell lacks (ShellDrop).</summary>
        private readonly ShellDrop _pluginDrop;

        /// <summary>The files of a drop on the Plugins page, from WPF's drop
        /// or the shell's: one file goes through the same confirmation as
        /// Add a Plugin…, a folder or several files do nothing.</summary>
        private void DropPluginFiles(string[] files)
        {
            string path = files is { Length: 1 } && System.IO.File.Exists(files[0]) ? files[0] : null;
            if (path == null || _describingPlugin) return;
            if (DataContext is not ViewModels.DashboardViewModel vm || vm.PluginActions is null) return;
            AddPluginFile(path);
        }

        /// <summary>The one file a drop carries, or null.</summary>
        internal static string DroppedPluginFile(IDataObject data)
        {
            if (data?.GetDataPresent(DataFormats.FileDrop) != true) return null;
            if (data.GetData(DataFormats.FileDrop) is not string[] files || files.Length != 1) return null;
            return System.IO.File.Exists(files[0]) ? files[0] : null;
        }

        /// <summary>The confirmation for a file the user picked or dropped,
        /// then the add.</summary>
        private async void AddPluginFile(string path)
        {
            if (DataContext is not ViewModels.DashboardViewModel vm || vm.PluginActions is not { } actions) return;
            var s = PadForge.Resources.Strings.Strings.Instance;
            var owner = Window.GetWindow(this);
            string name = System.IO.Path.GetFileName(path);
            if (actions.Has(path))
            {
                ConfirmDialog.Notice(owner, s.Plugins_Confirm_Title, string.Format(s.Plugins_Already_Format, name));
                return;
            }
            var approval = await DescribePluginAsync(actions, path);
            if (approval == null)
            {
                ConfirmDialog.Notice(owner, s.Plugins_Confirm_Title, string.Format(s.Plugins_NotRead_Format, name));
                return;
            }
            if (!ConfirmDialog.Show(owner, s.Plugins_Confirm_Title, s.Plugins_Confirm_Message, s.Plugins_Confirm_Add,
                    ApprovalDetail(approval), ConfirmKind.Primary)) return;
            if (!actions.Add(approval)) ConfirmDialog.Notice(owner, s.Plugins_Confirm_Title, s.Plugins_Full);
        }

        /// <summary>Approve and Restart… on a plugin whose file changed,
        /// before its start or while it runs: the same confirmation, for the
        /// bytes it holds now. A running plugin is ended and started again
        /// on the new bytes.</summary>
        private async void ApprovePlugin_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DashboardViewModel vm || vm.PluginActions is not { } actions) return;
            if ((sender as FrameworkElement)?.DataContext is not ViewModels.PluginRowItem row) return;
            if (_describingPlugin) return;
            var s = PadForge.Resources.Strings.Strings.Instance;
            var owner = Window.GetWindow(this);
            var approval = await DescribePluginAsync(actions, row.Path);
            if (approval == null)
            {
                ConfirmDialog.Notice(owner, s.Plugins_Confirm_AgainTitle, string.Format(s.Plugins_NotRead_Format, System.IO.Path.GetFileName(row.Path)));
                return;
            }
            if (ConfirmDialog.Show(owner, s.Plugins_Confirm_AgainTitle, s.Plugins_Confirm_Changed, s.Plugins_Confirm_Approve,
                    ApprovalDetail(approval), ConfirmKind.Primary))
                actions.Approve(row, approval);
        }

        /// <summary>The confirmation's lines: the path, the signer and the
        /// SHA-256.</summary>
        internal static string ApprovalDetail(ViewModels.PluginApproval approval)
        {
            var s = PadForge.Resources.Strings.Strings.Instance;
            return string.Format(s.Plugins_Confirm_File_Format, approval.Path) + "\n"
                + (approval.Signer != null ? string.Format(s.Plugins_Confirm_Signer_Format, approval.Signer) : s.Plugins_Confirm_Unsigned) + "\n"
                + string.Format(s.Plugins_Confirm_Sha_Format, approval.Sha256);
        }

        // A recording being read for Replay: a second press waits for it.
        private bool _readingRecording;

        /// <summary>The recording read off the interface's thread: a file of
        /// many megabytes of text holds no page while it is inflated and
        /// read. It is put in place on the page's own thread.</summary>
        private async System.Threading.Tasks.Task<ViewModels.RecordingRead> ReadRecordingAsync(ViewModels.IPluginsPageActions actions, string path)
        {
            _readingRecording = true;
            try { return await ReadRecordingOffTheInterfaceThread(actions, path); }
            finally { _readingRecording = false; }
        }

        internal static System.Threading.Tasks.Task<ViewModels.RecordingRead> ReadRecordingOffTheInterfaceThread(ViewModels.IPluginsPageActions actions, string path)
            => System.Threading.Tasks.Task.Run(() => actions.ReadRecording(path));

        /// <summary>Open a Recording…: a problem recording for Replay, as a
        /// .zip or a .log.</summary>
        private async void OpenRecording_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DashboardViewModel vm || vm.PluginActions is not { } actions) return;
            if (_readingRecording) return;
            var s = PadForge.Resources.Strings.Strings.Instance;
            var owner = Window.GetWindow(this);
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = s.Plugins_Replay_Open.TrimEnd('…'),
                Filter = s.Plugins_Replay_Filter,
                CheckFileExists = true,
            };
            if (dialog.ShowDialog(owner) != true) return;
            var read = await ReadRecordingAsync(actions, dialog.FileName);
            if (actions.OpenRecording(read) is { } reason)
                ConfirmDialog.Notice(owner, s.Plugins_Replay, ReplayNotOpenedLine(reason, System.IO.Path.GetFileName(dialog.FileName)));
        }

        /// <summary>The notice for a recording Replay did not open, by the
        /// reason ReplayFile.Read gave: no recording or one whose bytes the
        /// reader refused, too many devices, no device's input, or a file
        /// that could not be read, the line for any other word too.</summary>
        internal static string ReplayNotOpenedLine(string reason, string file)
        {
            var s = PadForge.Resources.Strings.Strings.Instance;
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            return reason switch
            {
                "not-a-recording" or "malformed" => string.Format(culture, s.Plugins_Replay_NotARecording_Format, file),
                "too-many-devices" => string.Format(culture, s.Plugins_Replay_TooManyDevices_Format, file, PadForge.Services.Plugins.ReplayFile.MostDevices),
                "no-devices" => string.Format(culture, s.Plugins_Replay_NoInput_Format, file),
                _ => string.Format(culture, s.Plugins_Replay_Unreadable_Format, file),
            };
        }

        /// <summary>Save the Plugin Kit…: a folder of example plugins in the
        /// folder the user picks.</summary>
        private async void SavePluginKit_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ViewModels.DashboardViewModel vm || vm.PluginActions is not { } actions) return;
            var s = PadForge.Resources.Strings.Strings.Instance;
            string title = s.Plugins_Kit_Save.TrimEnd('…');
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            if (await actions.SaveKitAsync(dialog.FolderName) == null)
                ConfirmDialog.Notice(Window.GetWindow(this), title, s.Plugins_Kit_NotSaved);
        }

        /// <summary>Enter keeps a paired PC's new name and Escape puts the old
        /// one back. Focus leaving the box keeps it too (its binding updates on
        /// LostFocus).</summary>
        private void PeerName_KeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not TextBox box) return;
            if (e.Key == Key.Enter)
            {
                box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
                e.Handled = true;
            }
        }
    }
}
