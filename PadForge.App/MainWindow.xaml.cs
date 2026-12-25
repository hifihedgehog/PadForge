using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NavigationView = Wpf.Ui.Controls.NavigationView;
using NavigationViewItem = Wpf.Ui.Controls.NavigationViewItem;
using FontIcon = Wpf.Ui.Controls.FontIcon;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using PadForge.Views;

namespace PadForge
{
    /// <summary>
    /// MainWindow code-behind. Wires navigation, creates services, manages
    /// the application lifecycle (engine start/stop on window open/close).
    /// </summary>
    public partial class MainWindow
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Forces the window to the foreground even when another app owns focus.
        /// Briefly sets WPF Topmost to push above all windows, then clears it
        /// so the window behaves normally. No synthetic input injected.
        /// </summary>
        private void ForceToForeground(IntPtr hwnd)
        {
            Topmost = true;
            Activate();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
                () => Topmost = false);
        }

        private readonly MainViewModel _viewModel;
        private InputService _inputService;

        // Pumps SDL's event queue on the UI thread so hidapi controller hot-plug
        // works in-process (#116). See where it is started in the constructor.
        private System.Windows.Threading.DispatcherTimer _sdlPumpTimer;
        private SettingsService _settingsService;

        /// <summary>Exposes the app's SettingsService to dialogs / pages
        /// that need to persist runtime changes (e.g. the Import from
        /// Device dialog's import). Reachable via
        /// Application.Current.MainWindow cast.</summary>
        public SettingsService SettingsService => _settingsService;

        private RecorderService _recorderService;
        private DeviceService _deviceService;
        private Popup _typeBar;
        private DateTime _typeBarClosedAt;
        // The anchor of the type bar that closed last, so the click that closed
        // it reopens nothing while a click on another card's chip still opens.
        private UIElement _typeBarClosedAnchor;
        // Profile switcher flyout (#175 item 8): own open/close-debounce
        // pair so it never cross-suppresses the type bar.
        private Popup _profileSwitcherPopup;
        private DateTime _profilePopupClosedAt;

        /// <summary>When non-null, the next recording result goes to this mapping's NegSourceDescriptor.</summary>
        private MappingItem _pendingNegMapping;
        /// <summary>Saved positive descriptor while recording the negative direction.</summary>
        private string _savedPosDescriptor;
        /// <summary>The positive leg's own device identity, held across the
        /// negative recording. Completing a recording re-stamps the row from
        /// whichever device fired the negative, so restoring the descriptor
        /// alone left a two-device pair reading the negative device on both
        /// legs. Written and read together with the descriptor above.</summary>
        private string _savedPosDeviceGuid;
        private string _savedPosDeviceLabel;
        /// <summary>Set when the neg-first quadrant chain starts its second
        /// (positive) phase. PromoteNegDescriptorToExtraSource empties
        /// NegSourceDescriptor at the end of phase one, so the normal-path
        /// "neg isn't already mapped" emptiness check would re-prompt for the
        /// direction that was just recorded. The flag marks the row whose
        /// chain is already complete; consumed by the next completion.</summary>
        private MappingItem _negChainCompletedMapping;

        // #111 single-button recording for a non-Direct primary kind. The one
        // row Record button records the kind's own inputs. Ramp / Incremental
        // capture Up then Down in sequence. Invert On Hold captures the modifier.
        private enum KindRecStage { None, Up, Down }
        private MappingItem _kindRecordMapping;   // non-null while a kind record is in flight
        private KindRecStage _kindRecordStage;
        private System.Windows.Forms.NotifyIcon _notifyIcon;

        /// <summary>Shows a tray balloon (#293 low-battery). TRAP handled: the
        /// tray icon is Visible only while the window is hidden in the tray
        /// (or all the time with Always Show in System Tray on, #439), and
        /// ShowBalloonTip silently no-ops on an invisible icon, so the icon is
        /// shown transiently and restored ~12 s later unless the window
        /// minimized meanwhile.</summary>
        public void ShowTrayBalloon(string title, string text)
        {
            if (_notifyIcon == null) return;
            bool wasVisible = _notifyIcon.Visible;
            _notifyIcon.Visible = true;
            _notifyIcon.ShowBalloonTip(8000, title, text, System.Windows.Forms.ToolTipIcon.Warning);
            if (!wasVisible)
            {
                var restore = new System.Windows.Threading.DispatcherTimer
                { Interval = System.TimeSpan.FromSeconds(12) };
                restore.Tick += (s, e) =>
                {
                    restore.Stop();
                    // Keep the icon if the user minimized to tray meanwhile,
                    // or if Always Show in System Tray keeps it up (#439).
                    // Visibility, not window state: Close to Tray hides a
                    // window whose state is still Normal, so hiding the icon
                    // here removed the only way back to a running app.
                    if (_notifyIcon != null && IsVisible
                        && WindowState != WindowState.Minimized
                        && !_viewModel.Settings.AlwaysShowTrayIcon)
                        _notifyIcon.Visible = false;
                };
                restore.Start();
            }
        }
        private System.Windows.Threading.DispatcherTimer _driverStatusTimer;

        // Drag reorder state for sidebar controller cards.
        private Point _cardDragStartPoint;
        private System.Windows.Controls.Border _cardDragSource;
        private CardDragAdorner _dragAdorner;
        private InsertionLineAdorner _insertionAdorner;
        private System.Windows.Documents.AdornerLayer _dragAdornerLayer;

        /// <summary>
        /// Window-level PreviewMouseDown handler that drops WPF keyboard
        /// focus when the user clicks anywhere that doesn't legitimately
        /// need sustained keyboard input. Wired in the constructor; see
        /// the comment block there for the rationale (the assigned-
        /// devices ComboBox is the primary offender, but the same logic
        /// keeps focus from sticking on any control whose default
        /// keyboard handling would intercept the user's next key press).
        ///
        /// <para>Tunneling event: runs on the way down, before the
        /// click target's bubbling MouseDown handler. Our ClearFocus
        /// happens first; if the click target is an input element that
        /// genuinely needs focus, its own handler reasserts focus during
        /// the bubbling phase. Net effect: focus correctly tracks the
        /// most recently-clicked focusable input, and parks at "no
        /// focus" when the user clicks neutral surfaces.</para>
        ///
        /// <para>Preserve list = controls that consume keyboard input
        /// after the click and would otherwise be broken by losing
        /// focus mid-interaction:
        /// <list type="bullet">
        /// <item><c>ComboBox</c> — text-search and arrow navigation</item>
        /// <item><c>TextBoxBase</c> (TextBox, RichTextBox) — text entry</item>
        /// <item><c>PasswordBox</c> — password entry</item>
        /// <item><c>ListBox</c> / <c>ListView</c> — arrow-key item selection</item>
        /// </list>
        /// Other controls (Button, CheckBox, Slider, RadioButton, tabs,
        /// nav items, Border, Grid, TextBlock, etc.) either fire their
        /// effect on click without needing follow-up keyboard input, or
        /// don't take keyboard focus at all.</para>
        ///
        /// <para>Walk includes both visual and logical tree: ComboBoxes
        /// dropped down via popup live in a separate visual tree, but
        /// their template parts inside the main window do live in the
        /// visual tree. TreeWalk.Parent routes ContentElements (Run,
        /// Hyperlink) through the logical tree, because
        /// VisualTreeHelper.GetParent THROWS on them rather than
        /// returning null: clicking the slot type badge, whose label is
        /// built from inline Runs, reported the Run as OriginalSource
        /// and crashed this handler (discussion #333). The additional
        /// logical-tree fallback covers templated content roots whose
        /// visual parent is null.</para>
        /// </summary>
        private static void MainWindow_PreviewMouseDown_ClearFocus(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (ClickTargetPreservesFocus(e.OriginalSource as System.Windows.DependencyObject))
                return;
            System.Windows.Input.Keyboard.ClearFocus();
        }

        /// <summary>The walk itself, internal so a test can drive it with a
        /// ContentElement seed (the #333 crash shape) without synthesizing
        /// mouse events.</summary>
        internal static bool ClickTargetPreservesFocus(System.Windows.DependencyObject d)
        {
            while (d != null)
            {
                if (d is System.Windows.Controls.ComboBox
                    || d is System.Windows.Controls.Primitives.TextBoxBase
                    || d is System.Windows.Controls.PasswordBox
                    || d is System.Windows.Controls.ListBox)
                    return true;

                var parent = PadForge.Common.TreeWalk.Parent(d);
                if (parent == null && d is System.Windows.FrameworkElement fe)
                    parent = System.Windows.LogicalTreeHelper.GetParent(fe);
                d = parent;
            }
            return false;
        }

        public MainWindow()
        {
            InitializeComponent();

            // The fullscreen icon's foreground follows the title bar's
            // button foreground. Bound HERE with an explicit Source:
            // TrailingContent is re-parented into the TitleBar template's
            // own namescope, so any XAML binding (FindAncestor or
            // ElementName) evaluated before the tree connected and logged
            // a BINDERR on every launch.
            FullScreenIcon.SetBinding(System.Windows.Controls.TextBlock.ForegroundProperty,
                new System.Windows.Data.Binding(nameof(AppTitleBar.ButtonsForeground)) { Source = AppTitleBar });

            // Steel ground tracks the theme from first paint (#175). The
            // XAML default is Visible, which is wrong when the app starts
            // in Light.
            UpdateSteelLayer();

            // Pre-v4 builds kept a marker file beside the exe. Nothing reads it,
            // and only PadForge.xml and crash.log belong there.
            try { System.IO.File.Delete(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PadForge.firstrun")); } catch { }

            // wpfui's TitleBarButton fires its Command twice on a finger tap
            // because two paths converge: a Win32 hwnd hook catches WM_NCLBUTTONUP
            // (NC area, via WM_NCHITTEST returning HTMAXBUTTON / HTMINBUTTON /
            // HTCLOSE) and calls InvokeClick(); AND WPF promotes the same touch
            // event up through Stylus → Mouse → Button.Click. Maximize is
            // bistate so the second click reverses the action — minimize and
            // close hide their second click because the target disappears.
            //
            // The Win32 path is the one we want to keep (it's how Snap Layouts
            // hover and the proper NC-area drag work). Suppress the WPF path
            // by consuming touch events at the TitleBar before they propagate
            // into the buttons. Stylus.IsPressAndHoldEnabled on the window
            // doesn't help here because the bug isn't press-and-hold; it's
            // straight touch promotion.
            AppTitleBar.PreviewTouchDown += (_, e) => e.Handled = true;
            AppTitleBar.PreviewTouchUp   += (_, e) => e.Handled = true;

            // Click-outside-clears-keyboard-focus.
            //
            // WPF's default: keyboard focus stays on whatever was last
            // clicked-into until the user clicks another focusable
            // element. The assigned-devices ComboBox at the top of the
            // controller page is the worst offender — once focused, its
            // built-in arrow-key navigation and letter-key text-search
            // swallow keys aimed at anything else. After mapping a key
            // and trying to test the mapping, the user's test presses
            // shift the dropdown selection (each letter / arrow jumps
            // the ComboBox to a different device entry) instead of
            // visibly exercising the mapping.
            //
            // Clicking the surrounding page should drop ComboBox focus
            // — but Grid / StackPanel / Border aren't focusable, so a
            // click on them doesn't move WPF's keyboard focus off the
            // ComboBox. This handler simulates the click-outside-clears-
            // focus behavior every other Windows app has by default.
            //
            // Preserve focus only when the click hits something that
            // legitimately needs sustained keyboard input (text entry,
            // ComboBox text-search, list arrow navigation). Clear focus
            // for everything else (background canvas, labels, buttons
            // whose handlers fire on click without follow-up keyboard
            // input, etc.).
            PreviewMouseDown += MainWindow_PreviewMouseDown_ClearFocus;

            // Wire NavigationView events in code-behind (WPF UI uses TypedEventHandler).
            NavView.SelectionChanged += NavView_SelectionChanged;
            // ItemInvoked fires even when SelectsOnInvoked=false (used for
            // AddController). Wired here ONLY. BuildNavigationItems used to
            // subscribe it a second time.
            NavView.ItemInvoked += NavView_ItemInvoked;



            // Fallback click handler — WPF UI's SelectionChanged may not fire
            // without TargetPageType navigation. Catch clicks directly.
            NavView.PreviewMouseLeftButtonUp += (s, e) =>
            {
                // Walk up from the clicked element to find the NavigationViewItem.
                var elem = e.OriginalSource as DependencyObject;
                while (elem != null)
                {
                    if (elem is NavigationViewItem nvi && nvi.Tag != null)
                    {
                        ActivateNavItem(nvi);
                        break;
                    }
                    // TreeWalk, not VisualTreeHelper: OriginalSource can be
                    // an inline Run, and GetParent throws on those (#333).
                    elem = PadForge.Common.TreeWalk.Parent(elem);
                }
            };

            // The keyboard path: Enter or Space on a focused entry. wpf-ui
            // starts navigation from a key press only for an entry with a
            // TargetPageType (NavigationViewItem.OnClick), and these entries
            // navigate by tag, so a key press on one did nothing. A button
            // inside a slot card keeps its own Enter and Space: only the
            // focused entry itself is handled.
            NavView.PreviewKeyDown += (s, e) =>
            {
                if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space)
                    || System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None)
                    return;
                if (System.Windows.Input.Keyboard.FocusedElement is NavigationViewItem nvi && nvi.Tag != null)
                {
                    ActivateNavItem(nvi);
                    e.Handled = true;
                }
            };

            // The UI Automation path: Invoke or Select on an entry, from a
            // screen reader's touch or scan mode or from a UI script. The
            // entry's list raises this on it (NavItemsControl).
            NavView.AddHandler(PadForge.Controls.NavItemsControl.ItemInvokedEvent, new RoutedEventHandler((s, e) =>
            {
                if (e.OriginalSource is NavigationViewItem nvi && nvi.Tag != null)
                    ActivateNavItem(nvi);
            }));

            // Close the type bar on window events.
            LocationChanged += (_, _) => CloseTypeBar();
            SizeChanged += (_, _) => CloseTypeBar();
            Deactivated += (_, _) => CloseTypeBar();

            // Create root ViewModel.
            _viewModel = new MainViewModel();
            DataContext = _viewModel;
            // The engine foot is the sidebar's PaneFooter, a value of the
            // NavigationView and no child of this window until wpf-ui's
            // template takes it in. Handing it the view model by name keeps
            // its bindings from waiting on that.
            EngineFootHalo.DataContext = _viewModel;

            // Set child DataContexts.
            HomePageView.DataContext = _viewModel.Dashboard;
            // The Extras page shows the same view model's extras (#574).
            ExtrasPageView.DataContext = _viewModel.Dashboard;
            DevicesPageView.DataContext = _viewModel.Devices;
            SettingsPageView.DataContext = _viewModel.Settings;
            ProfilesPageView.DataContext = _viewModel.Settings;
            // The About page shows the version and the update state the
            // Settings page holds, and runs the same update commands (#574).
            AboutPageView.DataContext = _viewModel.Settings;
            // PadPage too: the pages are instantiated eagerly (visibility-
            // toggled, not navigated), so PadPage's whole binding tree
            // evaluates at window realization. Without a pad context it
            // inherits this window's MainViewModel and every path fails
            // (479 distinct binding path errors in one second on the
            // 2026-07-12 launch trace). Navigation re-points it at the
            // selected pad.
            if (_viewModel.Pads.Count > 0)
                PadPageView.DataContext = _viewModel.Pads[0];
            // The pad page's header shows the slot's power button, state
            // word and stage chips from the slot's summary (#574), the one
            // its Home card shows.
            PadPageView.BindSlotState(_viewModel.Dashboard);
            // A VR slot's header says SteamVR's state, which the settings
            // view model holds and this window refreshes.
            PadPageView.BindSteamVrState(_viewModel.Settings);

            // Create services.
            _settingsService = new SettingsService(_viewModel);
            // A card opened further or folded back (#574) is interface
            // state the settings file keeps. CardFoldState raises this for
            // a real change only, never while the file loads. The save it
            // leads to raises no message unless a setting changed too.
            CardFoldState.Changed += (_, _) => _settingsService.MarkViewStateDirty();
            _inputService = new InputService(_viewModel) { SettingsService = _settingsService };
            // The Touch Controller's Arrange (#599), on the screen the pad
            // is played on.
            _inputService.TouchController.ArrangeHost = new Services.TouchController.TouchControllerArrangeHost(_viewModel);
            // Crash / ProcessExit net: quiet all hardware outputs so an
            // abnormal exit can't leave a pad rumbling (discussion #179).
            App.PanicQuiesce = () => _inputService.PanicQuiesceOutputs();
            _recorderService = new RecorderService(_viewModel);
            // Expose the recorder to PadPage so the shift activator dialog
            // can use freeform recording for its Record buttons.
            Views.PadPage.Recorder = _recorderService;
            Views.PadPage.InputService = _inputService;
            _deviceService = new DeviceService(_viewModel, _settingsService);
            _inputService.DeviceAssignments = _deviceService;
            // A Bluetooth enumerator Windows cannot load is said here whatever
            // restarted the radio. Read once as well: the startup's driver
            // update can end before this window is made.
            Ds3DriverInstaller.EnumeratorHeldChanged += PostBluetoothHeld;
            PostBluetoothHeld();
            // Per-device calibrate-gyro button on the Devices page goes
            // through this static reference to reach the shared
            // GyroCalibratorService.
            Views.DevicesPage.InputService = _inputService;
            Views.SettingsPage.InputService = _inputService;
            InitializeProblemRecorder();
            ProfilesPageView.InputService = _inputService;
            ProfilesPageView.OnShortcutsChanged = SaveProfileShortcuts;
            // The External Control card says what Automation allows, which
            // the Extras view model holds, and its button opens Automation's
            // page (#600).
            ProfilesPageView.BindAutomationState(_viewModel.Dashboard);
            ProfilesPageView.OpenAutomationRequested += (s, e) => OpenExtra("Automation");
            // Drop-zone import (#175): dropped profile files run the same
            // consumer as Get Profiles' Import a File.
            ProfilesPageView.ImportProfileFile = ImportProfileFromFile;
            // A starter's tile on the page adds its profile as Get
            // Profiles' Save Profile does, and the message line says so.
            ProfilesPageView.AddStarter = info => _viewModel.StatusText = string.Format(
                Strings.Instance.Status_StarterImported_Format, AddWorkshopProfile(info.Build(), false));
            _inputService.ToggleMainWindow = () => Dispatcher.Invoke(() =>
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;

                if (!IsVisible)
                {
                    RestoreFromTray();
                    ForceToForeground(hwnd);
                }
                else if (WindowState == WindowState.Minimized || !IsActive)
                {
                    // Minimized or behind other windows — bring to foreground.
                    if (_isFullScreen)
                    {
                        WindowStyle = WindowStyle.None;
                        WindowState = WindowState.Maximized;
                    }
                    else
                        WindowState = WindowState.Normal;
                    Activate();
                    ForceToForeground(hwnd);
                }
                else
                {
                    // Foreground and visible: minimize. A window in its
                    // shutdown goes to the taskbar, never to the tray.
                    if (_viewModel.Settings.MinimizeToTray && !_shutdownStarted)
                    {
                        Hide();
                        if (_notifyIcon != null) _notifyIcon.Visible = true;
                    }
                    else
                        WindowState = WindowState.Minimized;
                }
            });

            // Bulk VC enable/disable from a profile-shortcut combo (#91). The
            // rule and the setter are in ToggleAllControllersEnabled, beside
            // the command that turns them all one way (MainWindow.Automation.cs).
            _inputService.ToggleVCsDisabled = () => Dispatcher.Invoke(ToggleAllControllersEnabled);

            // Wire driver uninstall guards. Both read the PERSISTED slot
            // topology (SlotCreated plus the per-type order lists), the same
            // source the sidebar rail builds from, rather than walking the
            // pad view models for an OutputType. A guard that
            // depends on view-model population can read "no MIDI slots" while
            // the rail is showing one.
            _viewModel.Settings.HasAnyMidiSlots = () =>
                SettingsManager.HasCreatedSlotOfType(VirtualControllerType.Midi);
            _viewModel.Settings.HasAnyVrSlots = () =>
                SettingsManager.HasCreatedSlotOfType(VirtualControllerType.Vr);
            _viewModel.Settings.HasAnyHidHideDevices = () =>
            {
                var devices = SettingsManager.UserDevices;
                if (devices == null) return false;
                lock (devices.SyncRoot)
                {
                    foreach (var ud in devices.Items)
                        if (ud.HidHideEnabled) return true;
                }
                return false;
            };

            // Wire settings commands.
            _viewModel.Settings.SaveRequested += (s, e) =>
            {
                _settingsService.Save();
                // Refresh default snapshot so future profile reverts use the latest saved state.
                if (SettingsManager.ActiveProfileId == null)
                    _inputService.RefreshDefaultSnapshot();
                // Recalculate input suppression sets after save pushes ViewModel mappings to PadSettings.
                _inputService.ApplyDeviceHiding();
            };
            _settingsService.AutoSaved += (s, e) =>
            {
                if (SettingsManager.ActiveProfileId == null)
                    _inputService.RefreshDefaultSnapshot();
                // Recalculate input suppression sets after save pushes ViewModel mappings to PadSettings.
                _inputService.ApplyAutomaticDeviceHiding();
            };
            _viewModel.Settings.ReloadRequested += (s, e) =>
            {
                _settingsService.Reload();
                // Reload replaces the global macro store wholesale, and the
                // Profiles page rows are built from it once, in the constructor.
                // Without the rebuild the page kept the pre-reload rows and the
                // next row edit wrote those stale rows straight back over the
                // reloaded ones. Same clear the reset path performs.
                _viewModel.Settings.ProfileShortcuts.Clear();
                LoadProfileShortcuts();
                // The mappings came from the file, so what Input Hiding holds
                // back is worked out anew, as after a save and a reset.
                _inputService.ApplyDeviceHiding();
                // The lighting came from it too, and the settings of a device
                // the page does not show ask for no pass.
                UserEffectsDispatcher.RequestFullRefreshAll();
            };
            _viewModel.Settings.ResetRequested += (s, e) =>
            {
                // Reset to Defaults also tears down every virtual controller
                // (user report 2026-07-06: the left rail and dashboard kept
                // their slots after a reset, which is not "defaults"). Same
                // per-slot sequence as the delete buttons, highest slot first
                // so each removal's kernel-slot bubble-down cascade never
                // re-shuffles a slot this loop is about to delete anyway.
                if (_viewModel.SelectedPadIndex >= 0)
                    SelectNavItemByTag("Home");
                for (int i = PadForge.Common.Input.InputManager.MaxPads - 1; i >= 0; i--)
                {
                    if (!SettingsManager.SlotCreated[i]) continue;
                    bool hadActiveVc = _inputService.IsHmVcAt(i);
                    var info = _deviceService.DeleteSlot(i);
                    _inputService.OnSlotDeleted(i, info.Type, info.OldGroupPosition,
                        deletedSlotHadActiveVc: hadActiveVc);
                }
                _settingsService.ResetToDefaults();
                // Strip driver-side HidHide cloaks now. The reset wiped
                // every per-device HidHideEnabled record and the app
                // whitelist, but the desired-state diff only runs inside
                // ApplyDeviceHiding, and store clears fire none of the
                // property-changed hooks that normally trigger it. The
                // purge covers the diff's blind spot: cloaks persisted by
                // "keep cloaks between launches" in a session where the
                // engine never started are not in the in-process managed
                // set, so the diff alone would leave them asserted.
                _inputService.PurgeStaleHidHideCloaks();
                _inputService.ApplyDeviceHiding();
                _viewModel.Devices.RefreshSlotButtons();
                _inputService.RefreshDeviceList();
                _viewModel.RefreshNavControllerItems();
            };
            _viewModel.Settings.OpenSettingsFolderRequested += OnOpenSettingsFolder;
            _viewModel.Settings.ThemeChanged += OnThemeChanged;
            // A look also goes on when a theme file changes on disk, when the
            // active profile brings its game's look and while the builder is
            // open, and any of them can change the ground (#591).
            PadForge.Common.Themes.ThemeManager.Applied += (_, _) => { if (CheckAccess()) UpdateSteelLayer(); };
            // The web controller's pages take the look in force (#591).
            PadForge.Common.Themes.ThemeManager.Applied += (_, _) => PadForge.Common.Themes.WebThemeSheet.Refresh();
            PadForge.Common.Themes.ThemeManager.ListEdited += (_, _) => _settingsService.MarkDirty();
            // A Steam profile's game look follows the active profile (#591).
            PadForge.Common.Themes.GameLooks.Start(Dispatcher);
            _viewModel.Settings.NewProfileRequested += OnNewProfile;
            _viewModel.Settings.SaveAsProfileRequested += OnSaveAsProfile;
            _viewModel.Settings.DeleteProfileRequested += OnDeleteProfile;
            _viewModel.Settings.ExportProfileRequested += OnExportProfile;
            _viewModel.Settings.SaveSetupHereRequested += OnSaveSetupHere;
            _viewModel.Settings.EditProfileRequested += OnEditProfile;
            _viewModel.Settings.LoadProfileRequested += OnLoadProfile;
            _viewModel.Settings.RevertToDefaultRequested += OnRevertToDefault;
            _viewModel.Settings.GetProfilesRequested += (_, tab) => ShowGetProfiles(tab);
            _viewModel.Settings.ClearWorkshopCacheRequested += OnClearWorkshopCache;
            _viewModel.Settings.CheckWorkshopUpdatesRequested += OnCheckWorkshopUpdates;

            // Persist Settings VM changes (theme, polling, checkboxes) and handle login toggle.
            _viewModel.Settings.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(SettingsViewModel.StartAtLogin))
                    Common.StartupHelper.SetStartupEnabled(_viewModel.Settings.StartAtLogin);

                if (e.PropertyName == nameof(SettingsViewModel.DiagnosticsLoggingEnabled))
                    Common.DiagnosticsLogControl.Apply(_viewModel.Settings.DiagnosticsLoggingEnabled);

                // The problem recorder's two switches (#600) reach it as they
                // change, and as the settings load.
                if (e.PropertyName == nameof(SettingsViewModel.ProblemRecordingKeepLastMinute))
                    Services.ProblemRecorder.Instance.KeepLastMinute = _viewModel.Settings.ProblemRecordingKeepLastMinute;
                if (e.PropertyName == nameof(SettingsViewModel.ProblemRecordingHideTypedKeys))
                    Services.ProblemRecorder.Instance.MaskTypedKeys = _viewModel.Settings.ProblemRecordingHideTypedKeys;
                if (e.PropertyName == nameof(SettingsViewModel.ProblemRecordingLeaveOut))
                    Services.ProblemRecorder.Instance.Parts = _viewModel.Settings.ProblemRecordingParts;

                if (e.PropertyName == nameof(SettingsViewModel.FlydigiEnhancedProtocol))
                    Common.Input.InputManager.ApplyFlydigiEnhancedProtocol(_viewModel.Settings.FlydigiEnhancedProtocol);
                // (#519) Off closes the keyboard screens' sessions and gives a
                // G19 screen PadForge bound back to Windows, engine running or
                // not.
                if (e.PropertyName == nameof(SettingsViewModel.KeyboardScreensEnabled))
                    _inputService?.KeyboardScreensSwitched(_viewModel.Settings.KeyboardScreensEnabled);
                // Home's offer follows its switch at once (#574): off takes
                // the offer off the page, and on brings back one still owed.
                if (e.PropertyName == nameof(SettingsViewModel.AssignOfferHome))
                    _inputService?.ReEvaluateHomeOffer();
                // (#439) Always Show in System Tray keeps the tray icon up while
                // the window is open. Follow the toggle live, and leave the icon
                // alone while the window is hidden in the tray, where it is
                // already up.
                if (e.PropertyName == nameof(SettingsViewModel.AlwaysShowTrayIcon)
                    && _notifyIcon != null && IsVisible)
                    _notifyIcon.Visible = _viewModel.Settings.AlwaysShowTrayIcon;

                if (e.PropertyName is nameof(SettingsViewModel.SelectedThemeIndex)
                     or nameof(SettingsViewModel.SelectedThemeId)
                     or nameof(SettingsViewModel.AutoStartEngine)
                     or nameof(SettingsViewModel.MinimizeToTray)
                     or nameof(SettingsViewModel.CloseToTray)
                     or nameof(SettingsViewModel.AlwaysShowTrayIcon)
                     or nameof(SettingsViewModel.CheckForUpdatesAutomatically)
                     or nameof(SettingsViewModel.InstallUpdatesAutomatically)
                     or nameof(SettingsViewModel.IncludePreReleaseUpdates)
                     or nameof(SettingsViewModel.StartMinimized)
                     or nameof(SettingsViewModel.DiagnosticsLoggingEnabled)
                     or nameof(SettingsViewModel.ProblemRecordingKeepLastMinute)
                     or nameof(SettingsViewModel.ProblemRecordingHideTypedKeys)
                     or nameof(SettingsViewModel.ProblemRecordingLeaveOut)
                     or nameof(SettingsViewModel.ProblemRecordingSaveFolder)
                     or nameof(SettingsViewModel.StartAtLogin)
                     or nameof(SettingsViewModel.EnablePollingOnFocusLoss)
                     or nameof(SettingsViewModel.PollingRateHz)
                     or nameof(SettingsViewModel.PollingRatePick)
                     or nameof(SettingsViewModel.PollingRatePickOwed)
                     or nameof(SettingsViewModel.PollingRateChosen)
                     or nameof(SettingsViewModel.HmInactivityDestroyTimeoutSeconds)
                     or nameof(SettingsViewModel.EnableInputHiding)
                     or nameof(SettingsViewModel.HandheldButtonsEnabled)
                     or nameof(SettingsViewModel.AssignOfferNewDevice)
                     or nameof(SettingsViewModel.AssignOfferEmptySlot)
                     or nameof(SettingsViewModel.AssignOfferHome)
                     or nameof(SettingsViewModel.BatteryNotifyEnabled)
                     or nameof(SettingsViewModel.BatteryNotifyThreshold)
                     or nameof(SettingsViewModel.BatteryNotifyVibrate)
                     or nameof(SettingsViewModel.BatteryNotifyRepeatMinutes)
                     or nameof(SettingsViewModel.BatteryNotifyFull)
                     or nameof(SettingsViewModel.KeepHidHideCloaksBetweenLaunches)
                     or nameof(SettingsViewModel.FlydigiEnhancedProtocol)
                     or nameof(SettingsViewModel.GKeysEnabled)
                     or nameof(SettingsViewModel.AnalogKeyboardsEnabled)
                     or nameof(SettingsViewModel.BlissBoxEnabled)
                     or nameof(SettingsViewModel.KeyboardScreensEnabled)
                     or nameof(SettingsViewModel.NovintFalconEnabled)
                     or nameof(SettingsViewModel.Use2DControllerView)
                     or nameof(SettingsViewModel.EnableAutoProfileSwitching)
                     or nameof(SettingsViewModel.EnableCommunityConfigLookup)
                     or nameof(SettingsViewModel.ShowLegacyWorkshopConfigs))
                    _settingsService.MarkDirty();
                // The Home cards and the Devices page's panel show a
                // controller as its page does, so a switch between the 3D
                // view and the 2D one gives them the other picture now.
                if (e.PropertyName == nameof(SettingsViewModel.Use2DControllerView))
                    _inputService?.RefreshPictures();
            };
            // A profile's card shows its controllers' pictures. Cards that
            // have other controllers to show are given theirs.
            _viewModel.Settings.ProfileControllersChanged += (_, _) => _inputService?.RefreshProfilePictures();

            // Persist DSU / head tracking / Remote Link / web controller /
            // overlay settings on change (Dashboard VM). This list must cover
            // every DashboardViewModel property LoadAppSettings restores and
            // BuildAppSettings writes: a persisted property missing here
            // changes live state but never marks the file dirty, so a normal
            // close (which saves only when IsDirty) silently discards it. The
            // Remote Link trio was missing.
            _viewModel.Dashboard.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName is nameof(DashboardViewModel.EnableDsuMotionServer)
                     or nameof(DashboardViewModel.DsuMotionServerPort)
                     or nameof(DashboardViewModel.EnableGameModServer)
                     or nameof(DashboardViewModel.GameModServerPort)
                     or nameof(DashboardViewModel.GameModDsxStandIn)
                     or nameof(DashboardViewModel.EnableGameTelemetry)
                     or nameof(DashboardViewModel.GameTelemetryPort)
                     or nameof(DashboardViewModel.GameTelemetryFormat)
                     or nameof(DashboardViewModel.GameTelemetryCustomFormat)
                     or nameof(DashboardViewModel.GameTelemetryForwardPort)
                     or nameof(DashboardViewModel.GameTelemetryFullSpeed)
                     or nameof(DashboardViewModel.GameTelemetryFormats)
                     or nameof(DashboardViewModel.EnableTwitchChat)
                     or nameof(DashboardViewModel.TwitchChatChannel)
                     or nameof(DashboardViewModel.TwitchChatClaimApprovalIndex)
                     or nameof(DashboardViewModel.HeadTrackingEnabled)
                     or nameof(DashboardViewModel.HeadTrackingUdpPort)
                     or nameof(DashboardViewModel.HeadTrackingFreeTrack)
                     or nameof(DashboardViewModel.HeadTrackingOpenXr)
                     or nameof(DashboardViewModel.SelectedOpenXrRuntime)
                     or nameof(DashboardViewModel.HeadTrackingRotationRange)
                     or nameof(DashboardViewModel.HeadTrackingTranslationRange)
                     or nameof(DashboardViewModel.HeadTrackingRangeYaw)
                     or nameof(DashboardViewModel.HeadTrackingRangePitch)
                     or nameof(DashboardViewModel.HeadTrackingRangeRoll)
                     or nameof(DashboardViewModel.HeadTrackingRangeX)
                     or nameof(DashboardViewModel.HeadTrackingRangeY)
                     or nameof(DashboardViewModel.HeadTrackingRangeZ)
                     or nameof(DashboardViewModel.EnableWebController)
                     or nameof(DashboardViewModel.WebControllerPort)
                     or nameof(DashboardViewModel.EnableWebControllerPlainHttp)
                     or nameof(DashboardViewModel.WebControllerPlainHttpPort)
                     or nameof(DashboardViewModel.WebControllerPlainHttpLocalOnly)
                     or nameof(DashboardViewModel.WebControllerAccessCode)
                     or nameof(DashboardViewModel.EnableRemotePlay)
                     or nameof(DashboardViewModel.RemotePlayNewController)
                     or nameof(DashboardViewModel.RemotePlayMute)
                     or nameof(DashboardViewModel.EnableRemoteLink)
                     or nameof(DashboardViewModel.AutoReconnect)
                     or nameof(DashboardViewModel.RemoteLinkPort)
                     or nameof(DashboardViewModel.EnableTouchpadOverlay)
                     or nameof(DashboardViewModel.TouchpadOverlayOpacity)
                     or nameof(DashboardViewModel.TouchpadOverlayMonitor)
                     or nameof(DashboardViewModel.TouchpadOverlayLeft)
                     or nameof(DashboardViewModel.TouchpadOverlayTop)
                     or nameof(DashboardViewModel.TouchpadOverlayWidth)
                     or nameof(DashboardViewModel.TouchpadOverlayHeight)
                     or nameof(DashboardViewModel.EnableTouchController)
                     or nameof(DashboardViewModel.TouchControllerPadId)
                     or nameof(DashboardViewModel.TouchControllerOpacity)
                     or nameof(DashboardViewModel.TouchControllerFadeIdleSeconds)
                     or nameof(DashboardViewModel.TouchControllerFadeWhileOtherPlays)
                     or nameof(DashboardViewModel.TouchControllerSize)
                     or nameof(DashboardViewModel.TouchControllerLabels)
                     or nameof(DashboardViewModel.TouchControllerNewSticks)
                     or nameof(DashboardViewModel.TouchControllerNewDpadWays)
                     or nameof(DashboardViewModel.TouchControllerSlideBetweenButtons)
                     or nameof(DashboardViewModel.TouchControllerPressSound)
                     or nameof(DashboardViewModel.TouchControllerPressRumble)
                     or nameof(DashboardViewModel.TouchControllerDisplay)
                     or nameof(DashboardViewModel.TouchControllerHideFromRecordings)
                     or nameof(DashboardViewModel.ScreenOverlays)
                     or nameof(DashboardViewModel.Crosshairs)
                     or nameof(DashboardViewModel.Magnifier)
                     or nameof(DashboardViewModel.EnableMenuOverlay)
                     or nameof(DashboardViewModel.EnableShiftLayerFlyout)
                     or nameof(DashboardViewModel.EnableProfileOverlay)
                     or nameof(DashboardViewModel.EnableDeviceDisconnectedOverlay)
                     or nameof(DashboardViewModel.EnableDeviceConnectedOverlay)
                     or nameof(DashboardViewModel.EnableControllersOverlay)
                     or nameof(DashboardViewModel.EnableUnmappedDeviceOverlay)
                     or nameof(DashboardViewModel.UnmappedDeviceOverlayKinds)
                     or nameof(DashboardViewModel.OverlayDurationSeconds)
                     or nameof(DashboardViewModel.OverlayOutput)
                     or nameof(DashboardViewModel.HeadTrackingLastSources)
                     or nameof(DashboardViewModel.OverlaysLastShown)
                     or nameof(DashboardViewModel.ScreenOverlaysLastOn)
                     or nameof(DashboardViewModel.CrosshairsLastOn)
                     or nameof(DashboardViewModel.HomeCards)
                     or nameof(DashboardViewModel.EnableAutomation)
                     or nameof(DashboardViewModel.AutomationLevel)
                     or nameof(DashboardViewModel.EnablePlugins)
                     or nameof(DashboardViewModel.PluginListRevision)
                     or nameof(DashboardViewModel.TestControllerOn)
                     or nameof(DashboardViewModel.PluginValuesRevision)
                     or nameof(DashboardViewModel.ReplayOn)
                     or nameof(DashboardViewModel.ReplayRepeat))
                    _settingsService.MarkDirty();
                // A "Mouse Travel" source shows Lock at Speed only while
                // Game Telemetry is on (#600), so the rows hear the switch.
                if (e.PropertyName == nameof(DashboardViewModel.EnableGameTelemetry))
                    foreach (var pad in _viewModel.Pads) pad.RaiseMouseTravelRoadChanged();
            };

            // A Touch Controller pad saved or removed by Arrange or the Pads
            // card (#599) is a change of PadForge.xml, as a theme list's edit
            // is. MarkDirty takes any thread.
            PadForge.Common.TouchController.TouchControllerPads.Changed += _settingsService.MarkDirty;

            // A save of the settings may follow a mapping edit, whose words a
            // Touch Controller pad shows when its labels follow the mapping.
            _settingsService.AutoSaved += (_, _) => _inputService?.TouchController?.MappingMayHaveChanged();

            // The Touch Controller's windows over the game (#599). Press
            // Rumble reaches the engine of the moment.
            _inputService.TouchController.OverlayHost = new PadForge.Services.TouchController.TouchControllerOverlay(() => _inputService?.Engine);

            // Wire HidHide install/uninstall commands.
            _viewModel.Settings.InstallHidHideRequested += async (s, e) => await RunDriverOperationAsync(
                Strings.Instance.Status_InstallingHidHide, DriverInstaller.InstallHidHide, RefreshHidHideStatus);
            _viewModel.Settings.UninstallHidHideRequested += async (s, e) => await RunDriverOperationAsync(
                Strings.Instance.Status_UninstallingHidHide, DriverInstaller.UninstallHidHide, RefreshHidHideStatus);

            // Removing HIDMaestro from the PC (#516, #518).
            _viewModel.Settings.UninstallHIDMaestroRequested += async (s, e) => await UninstallHIDMaestroAsync();

            // Removing BthPS3 from the PC.
            _viewModel.Settings.UninstallBthPS3Requested += async (s, e) => await UninstallBthPS3Async();

            // Wire HidHide whitelist add (file browser).
            _viewModel.Settings.AddWhitelistPathRequested += (s, e) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = Strings.Instance.FileDialog_SelectWhitelist,
                    Filter = Strings.Instance.FileDialog_ExeFilter,
                    CheckFileExists = true
                };
                if (dlg.ShowDialog(this) == true)
                {
                    string path = dlg.FileName;
                    if (!_viewModel.Settings.HidHideWhitelistPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                    {
                        _viewModel.Settings.HidHideWhitelistPaths.Add(path);
                        _viewModel.Settings.RaiseWhitelistChanged();
                    }
                }
            };

            // Wire HidHide whitelist changes → re-apply device hiding.
            _viewModel.Settings.WhitelistChanged += (s, e) =>
            {
                _inputService?.ApplyDeviceHiding();
                // And persist it. The whitelist took effect immediately but
                // never marked the settings dirty, so a session whose only
                // change was a whitelist edit discarded it on close and the
                // path was gone on next launch.
                //
                // Marked HERE rather than at the mutation site because this
                // event is the funnel every whitelist change already raises,
                // and the LOAD path (SettingsService's Clear-and-repopulate)
                // deliberately does not raise it, so this cannot dirty the
                // file merely by reading it.
                _settingsService?.MarkDirty();
            };

            // Wire serial controller adds and removes (#33) -> SDL's serial
            // hint, then persist. The load path applies the list itself and
            // raises nothing, as the whitelist's does.
            _viewModel.Settings.SerialControllersChanged += (s, e) =>
            {
                Common.Input.InputManager.ApplySerialControllers(_viewModel.Settings.SerialControllers);
                _settingsService?.MarkDirty();
            };

            // The same for DJI remotes added by address (#33 Part 6).
            _viewModel.Settings.DjiRemoteHostsChanged += (s, e) =>
            {
                Common.Input.InputManager.ApplyDjiRemoteHosts(_viewModel.Settings.DjiRemoteHosts);
                _settingsService?.MarkDirty();
            };

            // Wire the Steam-free SteamVR install (#49): steamcmd anonymous
            // app_update 250820 into C:\SteamVR + HIDMaestro path hint. The
            // payload is several GB, so the overlay text warns about the
            // wait.
            _viewModel.Settings.InstallSteamVrRequested += async (s, e) =>
            {
                _viewModel.SetStatus(Strings.Instance.Status_DownloadingSteamVR, persist: true);
                DriverOverlayText.Text = Strings.Instance.Status_DownloadingInstallingSteamVR;
                DriverOverlay.Visibility = Visibility.Visible;
                try
                {
                    await DriverInstaller.InstallSteamVRAsync(_viewModel.Settings.SteamVrInstallDir);
                    _viewModel.StatusText = Strings.Instance.Common_Ready;
                }
                catch (Exception ex)
                {
                    LogDriverFailure(ex);
                    _viewModel.SetStatus(string.Format(Strings.Instance.Status_SteamVRInstallFailed_Format, DescribeDriverFailure(ex)), persist: true);
                }
                finally
                {
                    DriverOverlay.Visibility = Visibility.Collapsed;
                    RefreshMidiServicesStatus();
                }
            };

            // Uninstall for the Steam-free SteamVR install PadForge itself
            // created. Gated three ways: the button only renders for an
            // owned install (HIDMaestro hint, not Steam's registry), a live
            // vrserver refuses up front rather than deleting the runtime out
            // from under itself, and the 5+ GB deletion sits behind an
            // explicit confirm naming the exact directory.
            _viewModel.Settings.UninstallSteamVrRequested += async (s, e) =>
            {
                // The id list and one wait per process, with a limited query
                // only for ids not seen before. A walk of the
                // kernel's process records cost 240 to 360 ms on a PC with
                // 9,000 threads, on this, the UI thread.
                if (PadForge.Common.Input.ProcessPresence.RunningAmong(new[] { "vrserver" }).Count > 0)
                {
                    _viewModel.SetStatus(Strings.Instance.Status_SteamVRRunningCloseFirst, persist: true);
                    return;
                }
                string ownedDir = DriverInstaller.GetOwnedSteamVrDir();
                if (ownedDir == null) { RefreshMidiServicesStatus(); return; }
                bool confirmed = Views.ConfirmDialog.Show(this,
                    Strings.Instance.Settings_SteamVRUninstall_Title,
                    string.Format(Strings.Instance.Settings_SteamVRUninstallConfirm_Message, ownedDir),
                    Strings.Instance.Common_Uninstall);
                if (!confirmed) return;
                await RunDriverOperationAsync(
                    Strings.Instance.Status_UninstallingSteamVR,
                    DriverInstaller.UninstallSteamVR,
                    RefreshMidiServicesStatus);
            };

            // The install, then the switch that moves MIDI onto the runtime:
            // the next probe picks it, MIDI input reopens through it, and
            // Step 5 rebuilds the MIDI slots on ports of their own. Both run
            // on the operation's worker, not the UI thread, since the reset
            // waits behind a probe that hangs on a dead service. An
            // installer PadForge could not follow is marked there for the
            // card's refresh (MidiRuntimeSwitch.RunInstall).
            _viewModel.Settings.InstallMidiRuntimeRequested += async (s, e) =>
            {
                await RunDriverOperationAsync(
                    Strings.Instance.Status_DownloadingInstallingMidi,
                    () => Common.Input.MidiRuntimeSwitch.RunInstall(
                        DriverInstaller.InstallMidiRuntime,
                        () => _inputService?.SwitchMidiApi()),
                    RefreshMidiServicesStatus);
            };

            _viewModel.Settings.UninstallMidiServicesRequested += async (s, e) =>
            {
                // Microsoft's bundle takes its MIDI Settings app, console
                // and PowerShell module with it, and Microsoft no longer
                // offers any of them, so that removal asks first, as a
                // profile delete and the SteamVR uninstall do (#175).
                if (DriverInstaller.MidiUninstallIsIrreversible(DriverInstaller.FindMidiRuntime().Owner)
                    && !Views.ConfirmDialog.Show(this,
                        Strings.Instance.Settings_MidiUninstallBundle_Title,
                        Strings.Instance.Settings_MidiUninstallBundleConfirm_Message,
                        Strings.Instance.Common_Uninstall))
                    return;

                // This removes the App SDK runtime only, and what it holds
                // meanwhile follows the API in use
                // (MidiRuntimeSwitch.RunUninstall). Under the in-box API
                // nothing in this process reaches the runtime, so nothing is
                // held. Under the legacy API MIDI keeps running on its WinMM
                // ports, and only a fresh start of Windows MIDI Services is
                // held off: the check that follows a refused start, and any
                // probe after a reset, would load the runtime again.
                // Otherwise the runtime may be loaded. The uninstall guard
                // prevents this when MIDI slots are active, but MIDI *input*
                // enumeration (issue #128) loads the runtime whenever it is
                // the API in use, so those connections are torn down first,
                // then the runtime is released and kept released, so nothing
                // opens new sessions on it while its uninstaller removes it.
                // All of it runs on the operation's worker, since a release
                // waits behind a probe that hangs on a dead service. One that
                // does not finish in time keeps the uninstaller from starting
                // and undoes itself.
                await RunDriverOperationAsync(
                    Strings.Instance.Status_UninstallingMidi,
                    () => Common.Input.MidiRuntimeSwitch.RunUninstall(
                        () => (DriverInstaller.UninstallMidiRuntime(out var exited), exited),
                        () => _inputService?.ShutdownMidiInputs(),
                        () => _inputService?.ResumeMidiInputs(),
                        () => Dispatcher.BeginInvoke(new Action(RefreshMidiServicesStatus))),
                    RefreshMidiServicesStatus);
            };

            // The Keyboard Screens card (#519).
            WireKeyboardScreens();
            WireFlydigiScreen();

            // The Novint Falcon card and a Falcon row's Calibrate Reach on
            // the Devices page (#521).
            WireFalcon();

            // Wire device service events (assign to slot, hide, etc.).
            _deviceService.WireEvents();

            // Refresh PadPage dropdowns and Devices-page slot buttons after assignment changes.
            _deviceService.DeviceAssignmentChanged += (s, e) =>
                _inputService.RefreshAfterDeviceAssignmentChange();

            // Re-apply device hiding when a toggle changes.
            _deviceService.DeviceHidingStateChanged += (s, e) =>
            {
                _inputService.ApplyDeviceHiding();
                _inputService.RefreshMappingDropdowns();
                _viewModel.Settings.RefreshDriverGuards();
            };

            // Engine signaled an HM virtual controller's inactivity timeout
            // fired (all mapped devices offline past the configured threshold).
            // Tear down only the inactive slot's live VC (so its kernel
            // slot frees) and run the Xbox bubble-up cascade. The slot
            // configuration (mappings, profile, devices, SlotCreated,
            // SlotEnabled, SlotOrders position) is durable and stays in
            // PadForge.xml. The slot transitions to "awaiting devices"
            // and recreates its VC automatically when its mapped devices
            // come back online.
            _inputService.SlotInactivityTimedOut += (s, padIndex) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _inputService.OnSlotInactivityTimedOut(padIndex);
                }));
            };

            // Wire devices page refresh.
            _viewModel.Devices.RefreshRequested += (s, e) =>
            {
                _inputService.RefreshDeviceList();
                _viewModel.StatusText = Strings.Instance.Status_DeviceListRefreshed;
            };

            // Opt-in driver switch (hifihedgehog/SDL#33 Part 15). The cost is
            // stated before a move and nothing is asked before a restore.
            _viewModel.Devices.DriverBindRequested += async (s, e) => await SwitchDriverAsync(bind: true);
            _viewModel.Devices.ICadeModeRequested += (s, asPad) => SetICadeMode(asPad);
            _viewModel.Devices.UsioLayoutRequested += (s, layout) => SetUsioLayout(layout);
            _viewModel.Devices.BlissBoxActionRequested += async (s, action) => await OnBlissBoxActionAsync(action);
            _viewModel.Devices.DriverRestoreRequested += async (s, e) => await SwitchDriverAsync(bind: false);

            // Wire devices page Bluetooth pairing (Wii controllers, issue #116).
            _viewModel.Devices.PairRequested += (s, e) =>
            {
                var dialog = new Views.PairDeviceDialog(_viewModel.Settings) { Owner = this };
                dialog.ShowDialog();
                // A just-paired Wii controller is grabbed by SDL mid-pairing and
                // dropped. Force SDL to cleanly re-open it so it appears without
                // an app restart (#116).
                // Gated on a Wii pairing having actually landed: the re-scan
                // toggles the Wii driver off and on for about eleven seconds,
                // which drops every connected Wii Remote, and it used to run on
                // a canceled dialog and on the DualShock 3 and Move ceremonies,
                // which leave that driver alone.
                if (dialog.PairedWii)
                    _inputService.RescanWiiControllers();
                _inputService.RefreshDeviceList();
                _viewModel.StatusText = Strings.Instance.Status_DeviceListRefreshed;
            };

            // Pump SDL's event queue on the UI thread (the SDL_Init thread).
            // Each pump runs SDL's joystick update, where SDL enumerates again
            // after Windows has told its hidapi of a device interface that
            // arrived or left (InputManager.PumpSdlEvents). Without this, a
            // device that drops on a read hiccup never returns and a
            // freshly paired one never appears until an app restart (#116).
            _sdlPumpTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = System.TimeSpan.FromMilliseconds(100)
            };
            _sdlPumpTimer.Tick += (s, e) => _inputService.PumpSdlEvents();
            _sdlPumpTimer.Start();

            // Wire test rumble for each pad (both motors, or individual).
            foreach (var pad in _viewModel.Pads)
            {
                // Assignment offer banner: Assign takes the same entry point
                // as drag-and-drop, so auto-map, hiding defaults, Workshop
                // tuning, and the roster refresh all run exactly as they do
                // for a dropped device.
                pad.AssignOfferAccepted += (s, guid) =>
                {
                    if (s is PadViewModel pvm)
                        _deviceService.AssignDeviceToSlot(guid, pvm.PadIndex);
                };
                pad.TestRumbleRequested += (s, e) =>
                {
                    if (s is PadViewModel pvm)
                        _inputService.SendTestRumble(pvm.PadIndex, pvm.SelectedMappedDevice?.InstanceGuid);
                };
                pad.TestLeftMotorRequested += (s, e) =>
                {
                    if (s is PadViewModel pvm)
                        _inputService.SendTestMotor(pvm, left: true);
                };
                pad.TestRightMotorRequested += (s, e) =>
                {
                    if (s is PadViewModel pvm)
                        _inputService.SendTestMotor(pvm, left: false);
                };
                pad.TestLeftImpulseTriggerRequested += (s, e) =>
                {
                    if (s is PadViewModel pvm)
                        _inputService.SendTestImpulseTrigger(pvm.PadIndex, pvm.SelectedMappedDevice?.InstanceGuid, true, false);
                };
                pad.TestRightImpulseTriggerRequested += (s, e) =>
                {
                    if (s is PadViewModel pvm)
                        _inputService.SendTestImpulseTrigger(pvm.PadIndex, pvm.SelectedMappedDevice?.InstanceGuid, false, true);
                };

                // v3.3: Gyro group calibrate / reset wired to the slot's
                // currently-selected mapped device. Both bias AND tuning
                // are per-(device, slot) on the PadSetting; the handlers
                // look up the slot's PadSetting via the same key the
                // mapping editor uses (InstanceGuid + slot index).
                pad.GyroCalibrateRequested += async (s, e) =>
                {
                    if (s is not PadViewModel pvm) return;
                    // Busy-guard (round eight, R6): the MaxValue hold IS
                    // the in-flight flag, so a double-click cannot start
                    // two samplers racing each other's labels and writes.
                    if (pvm.GyroCalibrationLabelHoldUntilUtc == DateTime.MaxValue) return;
                    var selected = pvm.SelectedMappedDevice;
                    if (selected == null || selected.InstanceGuid == Guid.Empty) return;
                    var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(selected.InstanceGuid);
                    if (ud == null || !ud.HasGyro) return;
                    var us = PadForge.Common.Input.SettingsManager.FindSettingByInstanceGuidAndSlot(selected.InstanceGuid, pvm.PadIndex);
                    var ps = us?.GetPadSetting();
                    if (ps == null) return;
                    var calibratedGuid = selected.InstanceGuid;
                    int generation = pvm.GyroCalibrationGeneration;
                    // Hold the label for the run (round seven, R1): the
                    // 30 Hz tick otherwise clobbers "Calibrating…" within
                    // one frame, and a motion-rejected run looked exactly
                    // like nothing happening, so the Calibrate button read
                    // as dead.
                    pvm.GyroCalibrationLabelHoldUntilUtc = DateTime.MaxValue;
                    pvm.GyroCalibrationLabel = PadForge.Resources.Strings.Strings.Instance.Settings_GyroCalibrating;
                    // A pass already owns this profile (round eleven).
                    // Auto-calibration fires on device connect and runs
                    // 1.5 s, which is exactly when a user plugs in a gyro
                    // pad and reaches for this button, and the calibrator
                    // refuses a second concurrent pass. Round eleven showed
                    // that pass and dropped the press. The press now waits
                    // it out and runs its own (#472): only a press may take
                    // a DualShock 3's large yaw offset, so the automatic
                    // pass can fail on a pad the press calibrates.
                    long waitUntil = Environment.TickCount64 + 6000;
                    while (GyroCalibratorService.IsSampling(ps) && Environment.TickCount64 < waitUntil)
                        await System.Threading.Tasks.Task.Delay(50);
                    // The selection, a Reset, or a profile switch that
                    // replaced this PadSetting voids the press.
                    if (pvm.SelectedMappedDevice?.InstanceGuid != calibratedGuid
                        || pvm.GyroCalibrationGeneration != generation
                        || !ReferenceEquals(PadForge.Common.Input.SettingsManager
                            .FindSettingByInstanceGuidAndSlot(calibratedGuid, pvm.PadIndex)?.GetPadSetting(), ps))
                    {
                        pvm.GyroCalibrationLabelHoldUntilUtc = DateTime.MinValue;
                        return;
                    }
                    // Still owned after the cap: show the run that IS
                    // happening, as round eleven did, rather than blaming a
                    // still pad for the refusal.
                    if (GyroCalibratorService.IsSampling(ps))
                    {
                        pvm.GyroCalibrationLabelHoldUntilUtc = DateTime.UtcNow.AddSeconds(2);
                        return;
                    }
                    bool ok = false;
                    try { ok = await _inputService.GyroCalibrator.RecalibrateAsync(ud, ps, deliberate: true); }
                    catch { }
                    // Post-await re-validation (round eight, R6): if the
                    // pad's selection moved to a DIFFERENT device during
                    // the run, neither banner belongs to what is now on
                    // screen. Just release the hold; the tick shows the
                    // current device's own state.
                    // A Reset during the run voids this result (round
                    // nine, R5): the write-guard already discarded the
                    // measurement, so reporting "Couldn't calibrate"
                    // would blame the user's own abort, and would sit on
                    // top of whatever the Reset's own auto-fire produced.
                    if (pvm.SelectedMappedDevice?.InstanceGuid != calibratedGuid
                        || pvm.GyroCalibrationGeneration != generation)
                    {
                        pvm.GyroCalibrationLabelHoldUntilUtc = DateTime.MinValue;
                        return;
                    }
                    if (ok)
                    {
                        // Write the fresh label DIRECTLY (round eight,
                        // R6): the 30 Hz tick is skipped while the window
                        // is minimized, the page hidden, or the selection
                        // non-motion, and delegating to it left
                        // "Calibrating…" pinned indefinitely in those
                        // states.
                        // Format from the stamp the run just wrote, not
                        // DateTime.Now (round nine, R10): the two are read
                        // an instant apart and disagree across a minute
                        // boundary, and after an aux-only upgrade (which
                        // leaves the primary stamp untouched) "now" would
                        // claim a calibration that was never stamped.
                        var shown = DateTime.TryParse(ps.GyroCalibratedAtUtc,
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind, out var stamped)
                            ? stamped.ToLocalTime()
                            : DateTime.Now;
                        pvm.GyroCalibrationLabel = string.Format(
                            PadForge.Resources.Strings.Strings.Instance.Settings_GyroLastCalibrated_Format,
                            shown);
                        pvm.GyroCalibrationLabelHoldUntilUtc = DateTime.MinValue;
                    }
                    else
                    {
                        pvm.GyroCalibrationLabel = PadForge.Resources.Strings.Strings.Instance.Settings_GyroCalibrateFailed;
                        pvm.GyroCalibrationLabelHoldUntilUtc = DateTime.UtcNow.AddSeconds(5);
                    }
                };
                pad.GyroResetCalibrationRequested += (s, e) =>
                {
                    if (s is not PadViewModel pvm) return;
                    var selected = pvm.SelectedMappedDevice;
                    if (selected == null || selected.InstanceGuid == Guid.Empty) return;
                    var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(selected.InstanceGuid);
                    if (ud == null || !ud.HasGyro) return;
                    var us = PadForge.Common.Input.SettingsManager.FindSettingByInstanceGuidAndSlot(selected.InstanceGuid, pvm.PadIndex);
                    var ps = us?.GetPadSetting();
                    if (ps == null) return;
                    // Void any in-flight manual run BEFORE clearing the
                    // data, so its completion releases quietly instead of
                    // blaming the user for their own abort (round nine,
                    // R5), and release the label hold so the tick governs
                    // again.
                    pvm.GyroCalibrationGeneration++;
                    // Release the label hold ONLY when no manual run owns
                    // it (round ten): the MaxValue hold doubles as the
                    // busy-guard, so clearing it mid-run re-admitted the
                    // Calibrate button, whose start was then refused by
                    // the per-profile in-flight guard and rendered as
                    // "Couldn't calibrate" on a perfectly healthy pad.
                    // A run that owns the hold releases it itself, and
                    // the generation bump above already voids its result.
                    if (pvm.GyroCalibrationLabelHoldUntilUtc != DateTime.MaxValue)
                        pvm.GyroCalibrationLabelHoldUntilUtc = DateTime.MinValue;
                    _inputService.GyroCalibrator.ResetCalibration(ps);
                    _inputService.ClearGyroAutoCalibLatch(ud.InstanceGuid, pvm.PadIndex);
                    pvm.GyroCalibrationLabel = PadForge.Resources.Strings.Strings.Instance.Settings_GyroNeverCalibrated;
                    // Keep the tooltip's promise (round eight, R8): fire
                    // the auto-calibration scan now instead of waiting for
                    // the next incidental device event. Any in-flight run
                    // is refused by the calibrator's per-profile
                    // in-flight guard, and its own result is discarded by
                    // the write-guard, so this cannot double-sample or
                    // revert the reset (round nine, R4/R5).
                    _inputService.RequestGyroAutoCalibration();
                };

                // Record button on the Aim Engage picker. Toggles like
                // the mapping table's per-row record: idle click starts
                // a freeform recorder session, click again while
                // recording cancels. Result lands directly in
                // GyroAimEngageButton + DeviceGuid.
                pad.GyroAimEngageRecordRequested += (s, e) =>
                {
                    if (s is not PadViewModel pvm) return;
                    if (pvm.GyroAimEngageRecording)
                    {
                        _recorderService.CancelRecording();
                        pvm.GyroAimEngageRecording = false;
                        return;
                    }
                    pvm.GyroAimEngageRecording = true;
                    // Callback param order matches RecorderService.CompleteRecording's
                    // fb(fbGuid, fbDesc) call site — deviceGuid first, descriptor second.
                    _recorderService.StartRecordingFreeform(pvm.PadIndex, (deviceGuid, descriptor) =>
                    {
                        pvm.GyroAimEngageButton = descriptor ?? "";
                        pvm.GyroAimEngageDeviceGuid = deviceGuid ?? "";
                        pvm.GyroAimEngageRecording = false;
                        _settingsService.MarkDirty();
                    });
                };

                // Record button in the menu editor's host picker (#9 B-17).
                // Same freeform-recorder toggle as the Aim Engage picker
                // above; the recorded descriptor folds onto a host choice
                // (stick axes / stick click pick the stick, any touchpad
                // read picks the pad) and inputs with no hover surface are
                // ignored.
                pad.MenuHostRecordRequested += (s, e) =>
                {
                    if (s is not PadViewModel pvm) return;
                    var menu = pvm.SelectedMenu;
                    if (menu == null) return;
                    if (menu.HostRecording)
                    {
                        _recorderService.CancelRecording();
                        menu.HostRecording = false;
                        return;
                    }
                    // Four targets share the one freeform recorder: the
                    // opener fold, the Custom steer axes, and the Click
                    // input. The command aimed PendingRecordTarget before
                    // raising; capture it so a re-aim mid-record cannot
                    // misroute the callback.
                    var target = menu.PendingRecordTarget;
                    menu.BeginRecordAfterStart(target, () =>
                    {
                        _recorderService.StartRecordingFreeform(pvm.PadIndex, (deviceGuid, descriptor) =>
                        {
                            menu.HostRecording = false;
                            if (menu.TryApplyRecorded(target, descriptor))
                                _settingsService.MarkDirty();
                        });
                        return _recorderService.IsRecording;
                    });
                };

                // A keyboard menu's rows (#566): a press, or two inputs held
                // together, for a control or for Opens With. A second click
                // on the row that records stops it, and a click on another
                // row moves the recording there.
                pad.MenuKeyboardRecordRequested += (s, row) =>
                {
                    if (s is not PadViewModel pvm) return;
                    var menu = pvm.SelectedMenu;
                    if (menu == null || row == null) return;
                    bool same = ReferenceEquals(menu.RecordingKeyboardRow, row) && !menu.KeyboardMapAllActive;
                    if (menu.RecordingKeyboardRow != null || menu.HostRecording)
                    {
                        _recorderService.CancelRecording();
                        menu.HostRecording = false;
                        menu.RecordingKeyboardRow = null;
                        menu.KeyboardMapAllActive = false;
                        if (same) return;
                    }
                    RecordKeyboardRow(pvm, menu, row);
                };

                // Map All: each control of the layout in turn, the Mappings
                // section's Map All for the keyboard. A click while it runs stops it.
                pad.MenuKeyboardMapAllRequested += (s, e) =>
                {
                    if (s is not PadViewModel pvm) return;
                    var menu = pvm.SelectedMenu;
                    if (menu == null || !menu.IsKeyboard) return;
                    if (menu.KeyboardMapAllActive || menu.RecordingKeyboardRow != null || menu.HostRecording)
                    {
                        _recorderService.CancelRecording();
                        menu.HostRecording = false;
                        menu.RecordingKeyboardRow = null;
                        menu.KeyboardMapAllActive = false;
                        return;
                    }
                    if (menu.KeyboardControlRows.Count == 0) return;
                    RecordKeyboardRow(pvm, menu, menu.KeyboardControlRows[0], mapAll: true);
                };

                // Record button on the Mouse Gestures card's custom
                // activation picker (discussion #216). Same freeform-recorder
                // toggle as the Aim Engage picker above; the VM setters push
                // the pair into the active mouse's MouseGestureSettings entry
                // and the PropertyChanged hook marks dirty + refreshes the
                // mapping list picker.
                pad.MouseGestureCustomEngageRecordRequested += (s, e) =>
                {
                    if (s is not PadViewModel pvm) return;
                    if (pvm.MouseGestureCustomEngageRecording)
                    {
                        _recorderService.CancelRecording();
                        pvm.MouseGestureCustomEngageRecording = false;
                        return;
                    }
                    pvm.MouseGestureCustomEngageRecording = true;
                    _recorderService.StartRecordingFreeform(pvm.PadIndex, (deviceGuid, descriptor) =>
                    {
                        pvm.MouseGestureCustomEngageButton = descriptor ?? "";
                        pvm.MouseGestureCustomEngageDeviceGuid = deviceGuid ?? "";
                        pvm.MouseGestureCustomEngageRecording = false;
                        _settingsService.MarkDirty();
                    });
                };

                // Record button on the haptic-mirror engage picker (#185).
                // Same freeform-recorder toggle as the Aim Engage picker above;
                // the result lands on the SELECTED device's DeviceConfig
                // (resolved at callback time, so a device switch mid-recording
                // writes to whichever config is then active, like every other
                // DeviceConfig-backed control).
                pad.MirrorEngageRecordRequested += (s, e) =>
                {
                    if (s is not PadViewModel pvm) return;
                    if (pvm.MirrorEngageRecording)
                    {
                        _recorderService.CancelRecording();
                        pvm.MirrorEngageRecording = false;
                        return;
                    }
                    pvm.MirrorEngageRecording = true;
                    _recorderService.StartRecordingFreeform(pvm.PadIndex, (deviceGuid, descriptor) =>
                    {
                        var cfg = pvm.DeviceConfig;
                        if (cfg != null)
                        {
                            cfg.AudioMirrorEngageButton = descriptor ?? "";
                            cfg.AudioMirrorEngageDeviceGuid = deviceGuid ?? "";
                            pvm.OnMirrorEngageSelectedInputRefresh();
                        }
                        pvm.MirrorEngageRecording = false;
                        _settingsService.MarkDirty();
                    });
                };

                // Record buttons on the two Trigger Routing activators (#102).
                // Same freeform-recorder toggle as the Aim Engage picker above.
                pad.LeftTriggerRouteActivatorRecordRequested += (s, e) =>
                {
                    if (s is not PadViewModel pvm) return;
                    if (pvm.LeftTriggerRouteActivatorRecording)
                    {
                        _recorderService.CancelRecording();
                        pvm.LeftTriggerRouteActivatorRecording = false;
                        return;
                    }
                    pvm.LeftTriggerRouteActivatorRecording = true;
                    _recorderService.StartRecordingFreeform(pvm.PadIndex, (deviceGuid, descriptor) =>
                    {
                        pvm.LeftTriggerRouteActivator = descriptor ?? "";
                        pvm.LeftTriggerRouteActivatorDeviceGuid = deviceGuid ?? "";
                        pvm.LeftTriggerRouteActivatorRecording = false;
                        _settingsService.MarkDirty();
                    });
                };

                pad.RightTriggerRouteActivatorRecordRequested += (s, e) =>
                {
                    if (s is not PadViewModel pvm) return;
                    if (pvm.RightTriggerRouteActivatorRecording)
                    {
                        _recorderService.CancelRecording();
                        pvm.RightTriggerRouteActivatorRecording = false;
                        return;
                    }
                    pvm.RightTriggerRouteActivatorRecording = true;
                    _recorderService.StartRecordingFreeform(pvm.PadIndex, (deviceGuid, descriptor) =>
                    {
                        pvm.RightTriggerRouteActivator = descriptor ?? "";
                        pvm.RightTriggerRouteActivatorDeviceGuid = deviceGuid ?? "";
                        pvm.RightTriggerRouteActivatorRecording = false;
                        _settingsService.MarkDirty();
                    });
                };
            }

            // Wire recorder for each pad's mapping rows.
            // Also listen for CollectionChanged so new mappings (from RebuildMappings) get wired.
            foreach (var pad in _viewModel.Pads)
            {
                var capturedPad = pad;

                // Wire existing mappings.
                foreach (var mapping in pad.Mappings)
                    WireMappingItemEvents(mapping, capturedPad);

                // Re-wire when mappings are rebuilt (OutputType or Extended config change).
                pad.Mappings.CollectionChanged += (s, e) =>
                {
                    if (e.NewItems != null)
                    {
                        foreach (MappingItem mi in e.NewItems)
                            WireMappingItemEvents(mi, capturedPad);
                    }
                };

                // Pad setting changes (deadzones, force feedback, etc.) trigger autosave.
                pad.PropertyChanged += (s, e) =>
                {
                    // Touchpad-gesture properties get the full
                    // MarkDirty + Sync + RefreshAvailableInputsForSlot
                    // treatment so the picker re-reads PadSetting and
                    // the next save commits the Touchpad group's toggle.
                    //
                    // CRITICAL: this branch MUST NOT trip for the
                    // non-touchpad scalar / gyro fields below. During
                    // startup load (LoadPadSettingToViewModel), those
                    // scalars get set from PadSetting one by one — if
                    // we called Sync for each of them, Sync would write
                    // the VM's transient touchpad-fields defaults (all
                    // false) into PadSetting BEFORE
                    // LoadTouchpadGestureSettingsForActiveDevice ever
                    // runs to populate them from the loaded entry.
                    // Result: on every relaunch, the loaded TouchpadSettings
                    // entry gets clobbered by the VM's empty defaults
                    // and persisted as false. The toggle reverts.
                    bool isTouchpadField = e.PropertyName is
                        nameof(PadViewModel.TouchpadGesturesEnabled) or
                        nameof(PadViewModel.TouchpadGestureMode) or
                        nameof(PadViewModel.TouchpadCooldownMs) or
                        nameof(PadViewModel.TouchpadEnableFourWaySwipes) or
                        nameof(PadViewModel.TouchpadEnableEightWaySwipes) or
                        nameof(PadViewModel.TouchpadSwipeDistanceThreshold) or
                        nameof(PadViewModel.TouchpadSwipeTimeWindowMs) or
                        nameof(PadViewModel.TouchpadEnableRadialZones) or
                        nameof(PadViewModel.TouchpadRadialZoneCount) or
                        nameof(PadViewModel.TouchpadRadialCenterDeadzone) or
                        nameof(PadViewModel.TouchpadEnableTouchSpots) or
                        nameof(PadViewModel.TouchpadEnableTaps) or
                        nameof(PadViewModel.TouchpadTapTimeWindowMs) or
                        nameof(PadViewModel.TouchpadMultiTapGapMs) or
                        nameof(PadViewModel.TouchpadEnableLongPress) or
                        nameof(PadViewModel.TouchpadLongPressTimeWindowMs) or
                        nameof(PadViewModel.TouchpadEnableTwoFingerSwipes) or
                        nameof(PadViewModel.TouchpadEnablePinchSpread) or
                        nameof(PadViewModel.TouchpadEnableRotate) or
                        nameof(PadViewModel.TouchpadEnableThreeFingerGestures) or
                        nameof(PadViewModel.TouchpadEnableFourFingerGestures) or
                        nameof(PadViewModel.TouchpadEnableFiveFingerGestures) or
                        nameof(PadViewModel.TouchpadEnableShapeGestures) or
                        nameof(PadViewModel.TouchpadGestureMatchThreshold) or
                        nameof(PadViewModel.TouchpadEnableJoystickOutput) or
                        nameof(PadViewModel.TouchpadJoystickMaxRadius) or
                        nameof(PadViewModel.TouchpadJoystickInnerDeadzone) or
                        nameof(PadViewModel.TouchpadJoystickDPadMode) or
                        nameof(PadViewModel.TouchpadJoystickDPadActivationThreshold) or
                        nameof(PadViewModel.TouchpadMouseSensitivityX) or
                        nameof(PadViewModel.TouchpadMouseSensitivityY) or
                        nameof(PadViewModel.TouchpadMouseInvertX) or
                        nameof(PadViewModel.TouchpadMouseInvertY) or
                        // Absolute-pointer region (#9 B-15). Without these
                        // the card's edits never mark dirty and revert on
                        // restart (the Motion Lean lesson, audit lens 1m F2).
                        // All FOUR: a center-only edit is just as losable as
                        // a size-only one.
                        nameof(PadViewModel.TouchpadTapMaxMotion) or
                        nameof(PadViewModel.TouchpadLongPressMaxMotion) or
                        nameof(PadViewModel.TouchpadTwoFingerSwipeAngularTolerance) or
                        nameof(PadViewModel.TouchpadPinchThreshold) or
                        nameof(PadViewModel.TouchpadRotateThresholdDegrees) or
                        nameof(PadViewModel.TouchpadPointerRegionSizeX) or
                        nameof(PadViewModel.TouchpadPointerRegionSizeY) or
                        nameof(PadViewModel.TouchpadPointerRegionCenterX) or
                        nameof(PadViewModel.TouchpadPointerRegionCenterY) or
                        nameof(PadViewModel.TouchpadSwipeHapticsEnabled) or
                        nameof(PadViewModel.TouchpadSwipeHapticsIntensity) or
                        nameof(PadViewModel.TouchpadClickHapticsEnabled) or
                        nameof(PadViewModel.TouchpadClickHapticsIntensity);

                    if (isTouchpadField)
                    {
                        _settingsService.MarkDirty();
                        if (s is PadViewModel pvm2)
                        {
                            // Order matters: the VM setter fires this
                            // PropertyChanged BEFORE its tail-call
                            // SyncTouchpadGestureSettingsToActiveDevice
                            // writes the new value into
                            // PadSetting.TouchpadSettings. Calling Sync
                            // explicitly first ensures PadSetting is up
                            // to date when the picker re-reads it.
                            pvm2.SyncTouchpadGestureSettingsToActiveDevice();
                            _inputService?.RefreshAvailableInputsForSlot(pvm2);
                        }
                        return;
                    }

                    // Mouse-gesture fields (#200): same contract as the
                    // touchpad branch above. PropertyChanged fires before the
                    // setter's tail-call Sync, so Sync runs explicitly here,
                    // then MarkDirty queues the autosave.
                    bool isMouseGestureField = e.PropertyName is
                        nameof(PadViewModel.MouseGesturesEnabled) or
                        nameof(PadViewModel.MouseGestureButtons) or
                        nameof(PadViewModel.MouseGestureCustomEngageButton) or
                        nameof(PadViewModel.MouseGestureCustomEngageDeviceGuid) or
                        nameof(PadViewModel.MouseGestureFlickThreshold) or
                        nameof(PadViewModel.MouseGestureCooldownMs);

                    if (isMouseGestureField)
                    {
                        _settingsService.MarkDirty();
                        if (s is PadViewModel pvmMouse)
                        {
                            // Sync first (PropertyChanged fires before the
                            // setter's tail-call Sync), then rebuild the
                            // mapping list picker so newly-checked gesture
                            // buttons' entries appear (and unchecked ones
                            // disappear) immediately.
                            pvmMouse.SyncMouseGestureSettingsToActiveDevice();
                            _inputService?.RefreshAvailableInputsForSlot(pvmMouse);
                        }
                        return;
                    }

                    // Scalar tuning fields — deadzones, sticks, triggers,
                    // FFB, audio rumble, constant force, gyro. Just mark
                    // dirty; the next autosave's UpdatePadSettingsFromViewModels
                    // pass writes them all to PadSetting from the VM.
                    if (e.PropertyName is
                        nameof(PadViewModel.LeftDeadZoneX) or nameof(PadViewModel.LeftDeadZoneY) or
                        nameof(PadViewModel.RightDeadZoneX) or nameof(PadViewModel.RightDeadZoneY) or
                        nameof(PadViewModel.LeftAntiDeadZoneX) or nameof(PadViewModel.LeftAntiDeadZoneY) or
                        nameof(PadViewModel.RightAntiDeadZoneX) or nameof(PadViewModel.RightAntiDeadZoneY) or
                        nameof(PadViewModel.LeftLinear) or nameof(PadViewModel.RightLinear) or
                        nameof(PadViewModel.LeftSensitivityCurveX) or nameof(PadViewModel.LeftSensitivityCurveY) or
                        nameof(PadViewModel.RightSensitivityCurveX) or nameof(PadViewModel.RightSensitivityCurveY) or
                        nameof(PadViewModel.LeftTriggerSensitivityCurve) or nameof(PadViewModel.RightTriggerSensitivityCurve) or
                        nameof(PadViewModel.LeftMaxRangeX) or nameof(PadViewModel.LeftMaxRangeY) or
                        nameof(PadViewModel.RightMaxRangeX) or nameof(PadViewModel.RightMaxRangeY) or
                        nameof(PadViewModel.LeftCenterOffsetX) or nameof(PadViewModel.LeftCenterOffsetY) or
                        nameof(PadViewModel.RightCenterOffsetX) or nameof(PadViewModel.RightCenterOffsetY) or
                        nameof(PadViewModel.LeftTriggerDeadZone) or nameof(PadViewModel.RightTriggerDeadZone) or
                        nameof(PadViewModel.LeftTriggerAntiDeadZone) or nameof(PadViewModel.RightTriggerAntiDeadZone) or
                        nameof(PadViewModel.LeftTriggerMaxRange) or nameof(PadViewModel.RightTriggerMaxRange) or
                        nameof(PadViewModel.ForceOverallGain) or nameof(PadViewModel.LeftMotorStrength) or
                        nameof(PadViewModel.RightMotorStrength) or nameof(PadViewModel.SwapMotors) or
                        nameof(PadViewModel.TriggerRumbleFold) or
                        nameof(PadViewModel.WheelRotationRange) or nameof(PadViewModel.WheelRotationRangeEnabled) or
                        nameof(PadViewModel.WheelAutoCenter) or
                        nameof(PadViewModel.WheelRpmLeds) or
                        // Wheel centering (#588), per-(device, slot).
                        nameof(PadViewModel.CenteringMode) or nameof(PadViewModel.CenteringVehicle) or
                        nameof(PadViewModel.CenteringSpeedSource) or nameof(PadViewModel.CenteringFixedSpeed) or
                        nameof(PadViewModel.CenteringWeight) or nameof(PadViewModel.CenteringOnCenter) or
                        nameof(PadViewModel.CenteringAssist) or nameof(PadViewModel.CenteringDamping) or
                        nameof(PadViewModel.CenteringFriction) or nameof(PadViewModel.CenteringGrip) or
                        nameof(PadViewModel.CenteringWheelTorque) or nameof(PadViewModel.CenteringWheelRange) or
                        nameof(PadViewModel.FalconFeel) or nameof(PadViewModel.FalconSpring) or
                        nameof(PadViewModel.FalconKickButton) or nameof(PadViewModel.FalconKick) or
                        nameof(PadViewModel.FalconShake) or nameof(PadViewModel.FalconBraceButton) or
                        nameof(PadViewModel.FalconPreloadButton) or nameof(PadViewModel.FalconGravity) or
                        nameof(PadViewModel.FalconForceCap) or
                        nameof(PadViewModel.ImpulseOverallGain) or
                        nameof(PadViewModel.ImpulseLeftStrength) or nameof(PadViewModel.ImpulseRightStrength) or
                        nameof(PadViewModel.ImpulseSwapTriggers) or
                        nameof(PadViewModel.AtVibrationToImpulse) or
                        nameof(PadViewModel.AudioRumbleEnabled) or nameof(PadViewModel.AudioRumbleSensitivity) or
                        nameof(PadViewModel.AudioRumbleCutoffHz) or nameof(PadViewModel.AudioRumbleLeftMotor) or
                        nameof(PadViewModel.AudioRumbleRightMotor) or
                        nameof(PadViewModel.AudioRumbleTriggersEnabled) or
                        nameof(PadViewModel.AudioRumbleTriggersSensitivity) or nameof(PadViewModel.AudioRumbleTriggersCutoffHz) or
                        nameof(PadViewModel.AudioRumbleLeftTrigger) or nameof(PadViewModel.AudioRumbleRightTrigger) or
                        nameof(PadViewModel.ConstantForceEnabled) or
                        nameof(PadViewModel.ConstantForceX) or nameof(PadViewModel.ConstantForceY) or
                        nameof(PadViewModel.ConstantTriggerForceEnabled) or
                        nameof(PadViewModel.ConstantTriggerForceLeft) or nameof(PadViewModel.ConstantTriggerForceRight) or
                        // Trigger rumble routing (#102). Per-trigger Source / Mode / Scale / Activator,
                        // all per-(device, slot). Without these the card's edits never mark dirty and
                        // revert on restart (the Activator descriptor is also marked dirty by its record
                        // handler, but the dropdowns and scale need this gate too).
                        nameof(PadViewModel.LeftTriggerRouteSource) or nameof(PadViewModel.RightTriggerRouteSource) or
                        nameof(PadViewModel.LeftTriggerRouteMode) or nameof(PadViewModel.RightTriggerRouteMode) or
                        nameof(PadViewModel.LeftTriggerRouteScale) or nameof(PadViewModel.RightTriggerRouteScale) or
                        nameof(PadViewModel.LeftTriggerRouteActivator) or nameof(PadViewModel.RightTriggerRouteActivator) or
                        nameof(PadViewModel.LeftTriggerRouteActivatorDeviceGuid) or nameof(PadViewModel.RightTriggerRouteActivatorDeviceGuid) or
                        nameof(PadViewModel.LeftTriggerRouteActivatorMode) or nameof(PadViewModel.RightTriggerRouteActivatorMode) or
                        nameof(PadViewModel.OutputType) or
                        // Gyro group: v3.3 + JoyShockMapper-canon fields all per-(device, slot).
                        nameof(PadViewModel.GyroSensitivityH) or nameof(PadViewModel.GyroSensitivityV) or
                        nameof(PadViewModel.GyroDeadZoneDegPerSec) or nameof(PadViewModel.GyroSmoothingAlpha) or
                        nameof(PadViewModel.GyroAcceleration) or nameof(PadViewModel.GyroOutputCurve) or
                        nameof(PadViewModel.GyroSensitivityUnits) or nameof(PadViewModel.GyroEasyAimStickThreshold) or
                        nameof(PadViewModel.GyroSpace) or nameof(PadViewModel.MotionGrip) or
                        // Gyro Tilt envelope card (#292), per-(device, slot).
                        nameof(PadViewModel.GyroTiltRangeDeg) or nameof(PadViewModel.GyroTiltInnerDz) or
                        nameof(PadViewModel.GyroPlayerSpaceYawRelaxFactor) or
                        nameof(PadViewModel.GyroWorldSpaceSideReductionThreshold) or
                        nameof(PadViewModel.GyroTighteningThresholdDegPerSec) or
                        nameof(PadViewModel.GyroSmoothingThresholdDegPerSec) or
                        nameof(PadViewModel.GyroSmoothingWindowMs) or
                        nameof(PadViewModel.GyroRealWorldCalibration) or
                        nameof(PadViewModel.GyroAimEngageButton) or nameof(PadViewModel.GyroAimEngageDeviceGuid) or
                        nameof(PadViewModel.GyroAimEngageMode) or nameof(PadViewModel.GyroEngageStickSide) or
                        nameof(PadViewModel.GyroActivation) or nameof(PadViewModel.GyroRecenterOnEngage) or
                        nameof(PadViewModel.GyroEngageStickDirection) or
                        nameof(PadViewModel.IrSensorBarPos) or nameof(PadViewModel.IrSensorBarCompPercent) or
                        nameof(PadViewModel.IrSmoothingPercent) or
                        nameof(PadViewModel.PointerMode) or nameof(PadViewModel.PointerFpsSpeed) or
                        nameof(PadViewModel.Model3DAppearances) or
                        nameof(PadViewModel.GyroInvertPitch) or nameof(PadViewModel.GyroInvertYaw) or
                        nameof(PadViewModel.GyroInvertRoll) or
                        nameof(PadViewModel.GyroCompassYaw) or
                        nameof(PadViewModel.GyroSimulation) or nameof(PadViewModel.GyroSimulationSmoothingMs) or
                        nameof(PadViewModel.GyroApplyTuningToPassthrough) or
                        // Steering at-lock feedback (#94) — per-slot toggles + tunables.
                        nameof(PadViewModel.SteeringAngleRumbleEnabled) or
                        nameof(PadViewModel.SteeringAngleRumbleAxis) or
                        nameof(PadViewModel.SteeringAngleRumbleStrength) or
                        nameof(PadViewModel.SteeringAngleRumbleDeadzone) or
                        nameof(PadViewModel.SteeringAngleRumbleMotor) or
                        nameof(PadViewModel.SteeringLockRumbleEnabled) or
                        nameof(PadViewModel.SteeringLockTriggerVibEnabled) or
                        nameof(PadViewModel.SteeringLockLightbarEnabled) or
                        nameof(PadViewModel.SteeringLockATResistanceEnabled) or
                        nameof(PadViewModel.SteeringLockPulseMs) or
                        nameof(PadViewModel.SteeringLockLightbarColor) or
                        nameof(PadViewModel.SteeringLockLightbarColorSource) or
                        nameof(PadViewModel.SteeringLockLightbarPaletteCsv) or
                        nameof(PadViewModel.SteeringLockLightbarHoldMs) or
                        nameof(PadViewModel.SteeringLockLightbarFadeMs) or
                        // Motion Lean steering tunables. Without these, edits
                        // to only this card never dirtied settings and were
                        // lost on exit (audit lens 1m, F2).
                        nameof(PadViewModel.MotionSteerInnerDz) or
                        nameof(PadViewModel.MotionSteerOuterDz) or
                        nameof(PadViewModel.MotionSteerOrientIndex) or
                        // Flick Stick card tunables (#225), same per-(device,
                        // slot) extended-mapping persistence as Motion Lean.
                        nameof(PadViewModel.FlickCountsPer360) or
                        nameof(PadViewModel.FlickTime) or
                        nameof(PadViewModel.FlickThreshold) or
                        nameof(PadViewModel.FlickSnapMode) or
                        nameof(PadViewModel.FlickSnapStrength) or
                        nameof(PadViewModel.FlickForwardDeadzone) or
                        nameof(PadViewModel.FlickSmoothing) or
                        nameof(PadViewModel.FlickOnEngage) or
                        nameof(PadViewModel.FlickRotationOffset))
                    {
                        _settingsService.MarkDirty();
                    }
                    // Grip (#392): the hold changed, so the captured resting
                    // grips (the gravity estimate, the lean and tilt neutrals)
                    // are in the old frame. Re-reference the ONE device whose
                    // grip changed, the device the page is editing, and only
                    // on a user edit: a PadSetting load (device selection,
                    // profile switch) mirrors stored state and must not drop
                    // every device's estimate on the slot.
                    if (e.PropertyName == nameof(PadViewModel.MotionGrip)
                        && InputService.ShouldRecenterOnGripChange(capturedPad))
                        _inputService?.RecenterMotionForSelectedDevice(capturedPad);
                };

                // Extended custom stick/trigger config changes (indices 2+) trigger autosave.
                pad.ConfigItemDirtyCallback = () => _settingsService.MarkDirty();

                // Structural menu edits (add / remove / duplicate, kind,
                // cell count, center, enabled) change which "Menu N Item K"
                // descriptors exist, so the slot's input pickers rebuild.
                // Label / name typing does not fire this.
                pad.MenusStructureChanged = () => _inputService?.RefreshAvailableInputsForSlot(capturedPad);

                // Steering-mode change (incl. Reset all) re-stamps the engine MappingSets now
                // so the stick stops/starts steering immediately, not on the 2s autosave.
                pad.SteeringModeChangedCallback = () => _settingsService.PushUiExtraSourcesIntoSlotMappingSets();

                // ExtendedConfig property changes (preset, counts) trigger autosave.
                pad.ExtendedConfig.PropertyChanged += (s, e) => _settingsService.MarkDirty();

                // KbmConfig property changes (SOCD mode / pairs) trigger autosave.
                pad.KbmConfig.PropertyChanged += (s, e) => _settingsService.MarkDirty();

                // MidiConfig property changes (channel, velocity, CC/note ranges)
                // trigger autosave. The PadPage MIDI fields write straight into
                // this nested object, which raises PropertyChanged on itself and
                // not on the PadViewModel, so without this anchor a MIDI-only
                // edit never marked the file dirty and close discarded it.
                pad.MidiConfig.PropertyChanged += (s, e) => _settingsService.MarkDirty();

                // DeviceConfig changes (Lighting group, Adaptive Triggers group)
                // — autosave + sync audio capture when audio-to-lightbar
                // toggles. Audio-to-lightbar reuses the same WASAPI capture
                // as audio-rumble, so the capture lifecycle gates on either
                // feature being on for any created slot.
                // Forwarded event follows the per-device DeviceConfig
                // anchor across SelectedMappedDevice swaps. Subscribing
                // to pad.ActiveDeviceConfigPropertyChanged instead
                // of pad.DeviceConfig.PropertyChanged means edits
                // on whichever device the user has selected route here.
                pad.ActiveDeviceConfigPropertyChanged += (s, e) =>
                {
                    // The macro override fields are runtime state the engine
                    // writes on every lightbar macro fire, seven writes a shot,
                    // and the file does not carry any of them. Marking dirty for
                    // them ran the whole two-tier autosave: a quarter-second
                    // view-model push for as long as the macro repeated, then a
                    // full serialize and disk write after it stopped.
                    if (e.PropertyName is not (nameof(ViewModels.DeviceSlotConfig.MacroOverrideR)
                        or nameof(ViewModels.DeviceSlotConfig.MacroOverrideG)
                        or nameof(ViewModels.DeviceSlotConfig.MacroOverrideB)
                        or nameof(ViewModels.DeviceSlotConfig.MacroOverrideStartUtc)
                        or nameof(ViewModels.DeviceSlotConfig.MacroOverrideHoldEndUtc)
                        or nameof(ViewModels.DeviceSlotConfig.MacroOverrideExpiresAtUtc)
                        or nameof(ViewModels.DeviceSlotConfig.MacroOverrideHoldMode)))
                        _settingsService.MarkDirty();
                    if (e.PropertyName == nameof(ViewModels.DeviceSlotConfig.AudioLightbarEnabled))
                        _inputService.SyncAudioBassDetector();
                    // Guide Button LED (#209): apply mode / brightness
                    // edits immediately instead of waiting for the 30 s
                    // slow lane. The writers change-detect, so dragging
                    // the slider costs one device write per new value.
                    if (e.PropertyName == nameof(ViewModels.DeviceSlotConfig.GuideLedMode)
                        || e.PropertyName == nameof(ViewModels.DeviceSlotConfig.GuideLedBrightness))
                        _inputService.ApplyGuideLeds();
                };
            }

            // Recorder completion marks settings dirty + clear flash + advance Map All.
            _recorderService.RecordingCompleted += (s, result) =>
            {
                _settingsService.MarkDirty();
                var activePad = _viewModel.SelectedPad;
                if (activePad == null) return;

                // #111 audit fix B (backstop). If a different mapping's recording
                // completed while a kind recording was pending on another row, clear
                // that orphaned state so its Record button leaves Stop. Skipped during
                // the kind's own Up->Down sequence, where result.Mapping is the kind row.
                if (_kindRecordMapping != null && !ReferenceEquals(result.Mapping, _kindRecordMapping))
                {
                    _kindRecordMapping.IsRecording = false;
                    _kindRecordMapping = null;
                    _kindRecordStage = KindRecStage.None;
                }

                // ─────────────────────────────────────────────────────────
                //  REGRESSION GUARD: the device picked in the header's
                //  Driven by list must NOT influence
                //  which physical device a recorded mapping is attached to.
                //
                //  The mapping list + the controller preview are PER-VC, not
                //  per-device. When the user records (preview quadrant click,
                //  per-row Record button, Map All), RecorderService listens to
                //  EVERY device assigned to the slot and the first one to fire
                //  wins — `RecorderService.CompleteRecording` then stamps the
                //  row (or extra source) with that winning device's GUID via
                //  `PrimarySourceDeviceGuid` / `MappingSourceItem.DeviceGuid`.
                //  That is the authoritative device assignment.
                //
                //  Therefore: do NOT re-stamp `PrimarySourceDeviceGuid` here
                //  from `activePad.SelectedMappedDevice`. A previous change did
                //  exactly that ("stamp from the dropdown so the row is
                //  device-correct immediately") and it OVERWROTE the correct
                //  winning-device GUID with whatever device was picked in the
                //  header, so a button physically pressed on device A
                //  would get filed under device B. The row is already
                //  device-correct the moment CompleteRecording returns; the
                //  only thing that genuinely needed fixing was the per-VC
                //  MappingSet being stale until the next debounced save (see
                //  CommitRecordedMappingSet below).
                //
                //  `deviceGuid` here is ONLY a fallback for display-text
                //  resolution when a row somehow has no recorded device origin
                //  yet — it is never written back onto the mapping.
                // ─────────────────────────────────────────────────────────
                Guid deviceGuid = activePad.SelectedMappedDevice?.InstanceGuid ?? Guid.Empty;

                // Pick the device whose DeviceObjects metadata is used to turn
                // a raw descriptor ("Button 5") into a friendly label ("A"):
                // the device that actually fired the recording (CompleteRecording
                // stamped its GUID on the row), NOT the device picked in the
                // header. Falls back to the header's device only when the row has no
                // recorded device origin — e.g. a Map All Y first-phase row
                // whose primary slot is still empty.
                Guid ResolveGuidFor(MappingItem m)
                    => (m != null && Guid.TryParse(m.PrimarySourceDeviceGuid, out var g) && g != Guid.Empty)
                        ? g : deviceGuid;

                // Push the just-recorded UI state into the in-memory per-VC
                // MappingSet right now, rather than waiting for the debounced
                // SaveToFile to call PushUiExtraSourcesIntoSlotMappingSets.
                // The Mappings DataGrid binds to the per-VC MappingItems (which
                // are already current after recording), but RefreshMappingsCore
                // re-hydrates those items FROM the MappingSet — so until the
                // MappingSet catches up, a section switch / a change of the device picked in the header /
                // device-assignment change would re-read stale rows. Committing
                // here keeps the MappingSet authoritative immediately, which is
                // the actual fix for "the Mappings table doesn't reflect what I
                // just recorded until I toggle the device dropdown".
                void CommitRecordedMappingSet() => _settingsService.PushUiExtraSourcesIntoSlotMappingSets();

                // ─────────────────────────────────────────────────────────
                //  Extra-source recording: the result targeted a source that
                //  was ADDED to the row, not the row's primary. This happens
                //  when:
                //    • the user clicked a stick quadrant on a row whose
                //      primary is already an analog axis (see the
                //      ControllerElementRecordRequested handler — recording
                //      another input there must NOT clobber the axis), or
                //    • the user used the per-row "+ Add source → Record"
                //      affordance on a multi-source row.
                //
                //  In both cases the correct behavior is: append the recorded
                //  source to the row (if it isn't already there — the per-row
                //  affordance adds it before recording, the quadrant path
                //  passes a detached MappingSourceItem so it lands here),
                //  commit, and STOP. We must NOT fall through to the primary-
                //  recording / bipolar-auto-prompt logic below: that would
                //  re-sync the PRIMARY's SelectedInput against this extra
                //  source's descriptor and could re-prompt for the negative
                //  direction — i.e. it would clobber the existing primary,
                //  which is exactly the bug this branch exists to prevent.
                // ─────────────────────────────────────────────────────────
                if (result.ExtraSource != null)
                {
                    var parent = result.Mapping;
                    // A Param recording (Up / Down / Modifier) only updated a field on
                    // an existing source. That source is an extra, or the row's primary
                    // kind holder which is NOT in ExtraSources. Adding it here would
                    // spawn a stray secondary row (#111). Only new-source paths append.
                    if (!result.IsParamRecording
                        && parent != null && !parent.ExtraSources.Contains(result.ExtraSource))
                        parent.ExtraSources.Add(result.ExtraSource);  // fires EnsureCombineModeDefault + WireExtraSource via CollectionChanged
                    CommitRecordedMappingSet();

                    // #111 single-button kind recording. After the Up key lands,
                    // auto-advance to capture Down with the same Record button so
                    // the user never juggles separate record controls.
                    if (result.IsParamRecording && _kindRecordMapping != null
                        && ReferenceEquals(_kindRecordMapping, parent))
                    {
                        if (_kindRecordStage == KindRecStage.Up)
                        {
                            _kindRecordStage = KindRecStage.Down;
                            _recorderService.StartRecordingExtraSourceParam(
                                parent, result.ExtraSource, activePad.PadIndex,
                                RecorderService.ParamTarget.Down, followUp: true);
                            if (_recorderService.IsRecording)
                            {
                                activePad.CurrentRecordingTarget = parent.TargetSettingName;
                                _viewModel.SetStatus(string.Format(
                                    Strings.Instance.Status_RecordKindDown_Format, parent.TargetLabel), persist: true);
                                return; // keep recording; Down phase is live
                            }
                        }
                        // Down captured (or single-shot modifier, or Down failed to
                        // start): the sequence is done. Drop the row's Stop state.
                        _kindRecordStage = KindRecStage.None;
                        // Re-check. StartRecordingExtraSourceParam above can run
                        // callbacks that clear this field, so the null test at
                        // the top of the block does not still hold here.
                        if (_kindRecordMapping != null)
                        {
                            _kindRecordMapping.IsRecording = false;
                            _kindRecordMapping = null;
                        }
                    }

                    if (activePad.IsMapAllActive)
                        activePad.OnMapAllItemCompleted();
                    else
                        activePad.CurrentRecordingTarget = null;
                    return;
                }

                // ── Neg-recording mode: redirect result to NegSourceDescriptor ──
                if (_pendingNegMapping != null)
                {
                    var negMapping = _pendingNegMapping;
                    _pendingNegMapping = null;

                    if (result.Type == MapType.Axis && negMapping.HasNegDirection)
                    {
                        // A full analog axis covers both directions,
                        // so write it to the primary descriptor and clear neg.
                        negMapping.LoadDescriptor(result.Descriptor);
                        negMapping.NegSourceDescriptor = string.Empty;
                        _savedPosDescriptor = null;
                        var rgAxis = ResolveGuidFor(negMapping);
                        if (rgAxis != Guid.Empty)
                            InputService.ResolveDisplayText(negMapping, rgAxis);
                        negMapping.SyncSelectedInputFromDescriptor();
                        CommitRecordedMappingSet();

                        _viewModel.StatusText = string.Format(Strings.Instance.Status_Recorded_Format, negMapping.TargetLabel, negMapping.SourceDisplayText);

                        if (activePad.IsMapAllActive)
                            activePad.OnMapAllItemCompleted();
                        else
                            activePad.CurrentRecordingTarget = null;
                        return;
                    }

                    // Button recorded — write to neg descriptor.
                    // The recorder always writes to SourceDescriptor (line 358 of RecorderService),
                    // so undo that: redirect the value to NegSourceDescriptor instead.
                    negMapping.NegSourceDescriptor = result.Descriptor;
                    bool hadSavedPos = _savedPosDescriptor != null;
                    if (hadSavedPos)
                    {
                        // Came from auto-prompt (pos already recorded) — restore saved positive.
                        negMapping.SourceDescriptor = _savedPosDescriptor;
                        _savedPosDescriptor = null;
                    }
                    else
                    {
                        // First recording for this axis (e.g., Y first phase in Map All).
                        // The recorder contaminated SourceDescriptor — clear it so only
                        // NegSourceDescriptor holds this recording.
                        negMapping.SourceDescriptor = string.Empty;
                    }

                    var rgNeg = ResolveGuidFor(negMapping);
                    if (rgNeg != Guid.Empty)
                    {
                        InputService.ResolveDisplayText(negMapping, rgNeg);
                        InputService.ResolveNegDisplayText(negMapping, rgNeg);
                    }
                    negMapping.SyncSelectedInputFromDescriptor();

                    // Issue #61 — promote the freshly-recorded Neg into a
                    // visible ExtraSource on the row so the table reflects
                    // the bipolar pair immediately, without the user having
                    // to change the device picked in the header to trigger a load-time
                    // migration. CompleteRecording already stamped the row's
                    // device origin from the device that fired, so the
                    // promoted source inherits the correct DeviceGuid.
                    negMapping.PromoteNegDescriptorToExtraSource();

                    // Only NOW may the positive leg's device go back on the row:
                    // the promote above reads the primary device to stamp the
                    // negative source, so the negative device has to still be
                    // there when it runs.
                    if (hadSavedPos)
                    {
                        negMapping.PrimarySourceDeviceGuid = _savedPosDeviceGuid;
                        negMapping.PrimarySourceDeviceLabel = _savedPosDeviceLabel;
                        if (Guid.TryParse(_savedPosDeviceGuid, out var rgPos) && rgPos != Guid.Empty)
                            InputService.ResolveDisplayText(negMapping, rgPos);
                    }
                    _savedPosDeviceGuid = null;
                    _savedPosDeviceLabel = null;

                    if (!hadSavedPos && negMapping.HasNegDirection && !activePad.IsMapAllActive)
                    {
                        // Came from a neg-quadrant click — now auto-prompt for the positive direction.
                        // (Map All handles the second phase itself via MapAllRecordingNeg.)
                        bool isXAxis = negMapping.TargetSettingName.Contains("AxisX")
                            || negMapping.TargetLabel.EndsWith(" X", StringComparison.Ordinal);
                        string dirHint = isXAxis ? Strings.Instance.Status_DirectionRight : Strings.Instance.Status_DirectionDown;
                        _viewModel.SetStatus(string.Format(Strings.Instance.Status_NowMap_Format, negMapping.TargetLabel, dirHint), persist: true);

                        // Switch to the Mappings picture so the 3D directional arrow is visible.
                        activePad.SelectedConfigTab = 0;

                        // Update recording target to pos for flash/arrow.
                        activePad.CurrentRecordingTarget = negMapping.TargetSettingName;

                        // Start recording. The result goes to SourceDescriptor by the
                        // normal path, on the devices the negative half listened to. It waits for
                        // the previous POV/button press to be let go.
                        // Mark the chain so the pos completion doesn't re-prompt
                        // for the neg that phase one just promoted into extras.
                        _savedPosDescriptor = null;
                        _negChainCompletedMapping = negMapping;
                        CommitRecordedMappingSet();
                        _recorderService.StartFollowUpRecording(negMapping, activePad.PadIndex);
                        return;
                    }

                    CommitRecordedMappingSet();
                    _viewModel.StatusText = string.Format(Strings.Instance.Status_Recorded_Format, negMapping.TargetLabel, negMapping.SourceDisplayText);

                    if (activePad.IsMapAllActive)
                    {
                        if (!hadSavedPos)
                        {
                            // Y axis first phase came through _pendingNegMapping (neg=up recorded).
                            // Tell Map All a second phase (pos=down) is still needed.
                            activePad.MapAllRecordingNeg = true;
                        }
                        else
                        {
                            // X axis: both pos and neg were recorded in one round
                            // (normal path auto-prompted neg). Clear the flag so
                            // OnMapAllItemCompleted advances to the next mapping.
                            activePad.MapAllRecordingNeg = false;
                        }
                        activePad.OnMapAllItemCompleted();
                    }
                    else
                        activePad.CurrentRecordingTarget = null;
                    return;
                }

                // ── Normal recording ──
                bool negChainDone = ReferenceEquals(result.Mapping, _negChainCompletedMapping);
                _negChainCompletedMapping = null;
                var rgNormal = ResolveGuidFor(result.Mapping);
                if (rgNormal != Guid.Empty)
                    InputService.ResolveDisplayText(result.Mapping, rgNormal);
                result.Mapping.SyncSelectedInputFromDescriptor();

                // If a directional input (button, POV, slider) was recorded for a bidirectional axis,
                // auto-prompt for neg direction (but only if neg isn't already mapped — avoids
                // re-prompting after a neg-quadrant click that already auto-prompted for pos).
                if (result.Type != MapType.Axis && result.Mapping.HasNegDirection
                    && string.IsNullOrEmpty(result.Mapping.NegSourceDescriptor)
                    && !negChainDone)
                {
                    // Save the positive descriptor before the recorder overwrites it.
                    _savedPosDescriptor = result.Mapping.SourceDescriptor;
                    _savedPosDeviceGuid = result.Mapping.PrimarySourceDeviceGuid;
                    _savedPosDeviceLabel = result.Mapping.PrimarySourceDeviceLabel;
                    _pendingNegMapping = result.Mapping;

                    // Neg X = left, Neg Y = up (Y inverted by NegateAxis in Step 3).
                    // Motion Yaw and Motion Roll (#475) turn left and right.
                    bool isXAxis2 = result.Mapping.TargetSettingName.Contains("AxisX")
                        || result.Mapping.TargetLabel.EndsWith(" X", StringComparison.Ordinal)
                        || result.Mapping.TargetSettingName is Engine.Data.MappingSetMigrator.MotionYawTarget
                            or Engine.Data.MappingSetMigrator.MotionRollTarget;
                    string dirHint = isXAxis2 ? Strings.Instance.Status_DirectionLeft : Strings.Instance.Status_DirectionUp;
                    _viewModel.SetStatus(string.Format(Strings.Instance.Status_NowMap_Format, result.Mapping.TargetLabel, dirHint), persist: true);

                    if (activePad.IsMapAllActive)
                    {
                        activePad.MapAllRecordingNeg = true;
                        // Update the Map All overlay prompt to show the correct direction.
                        int idx = activePad.MapAllCurrentIndex;
                        activePad.MapAllPromptText = string.Format(Strings.Instance.Status_MapPrompt_Format, result.Mapping.TargetLabel, dirHint, idx + 1, activePad.Mappings.Count);
                    }

                    // Switch to the Mappings picture so the 3D directional arrow is visible.
                    activePad.SelectedConfigTab = 0;

                    // Update the recording target to the neg setting for flash/arrow.
                    activePad.CurrentRecordingTarget = result.Mapping.NegSettingName;

                    // Start recording again for the neg direction, on the
                    // devices the positive half listened to. It waits for the
                    // previous POV/button press to be let go. The first half is
                    // stored now, so a reload meanwhile reads it back.
                    CommitRecordedMappingSet();
                    _recorderService.StartFollowUpRecording(result.Mapping, activePad.PadIndex, negRecording: true);
                    return;
                }

                // If a full analog axis was recorded for a bidirectional target, clear neg (axis covers both directions).
                if (result.Mapping.HasNegDirection && result.Type == MapType.Axis)
                {
                    result.Mapping.NegSourceDescriptor = string.Empty;
                }

                CommitRecordedMappingSet();
                _viewModel.StatusText = string.Format(Strings.Instance.Status_Recorded_Format, result.Mapping.TargetLabel, result.Mapping.SourceDisplayText);

                if (activePad.IsMapAllActive)
                    activePad.OnMapAllItemCompleted();
                else
                    activePad.CurrentRecordingTarget = null;
            };

            // A recording dropped unanswered (#566): the user's stop, a
            // timeout, or another record button starting one. The menu
            // editor's record buttons leave their Recording state on their
            // callbacks, which never run now (MainViewModel.ClearMenuRecordings).
            _recorderService.RecordingCanceled += (s, e) => _viewModel.ClearMenuRecordings();

            // A recording that could not start says why on the line under
            // the controller's picture, where the click was (#574). Before
            // this the status line at the window's foot was the only word,
            // and a click on a control with no device connected looked like
            // a click that did nothing.
            _recorderService.RecordingRefused += (padIndex, reason) =>
            {
                if (padIndex >= 0 && padIndex < _viewModel.Pads.Count)
                    _viewModel.Pads[padIndex].ShowRecordRefusal(reason);
            };

            // Recording timeout clears flash + advances Map All.
            _recorderService.RecordingTimedOut += (s, e) =>
            {
                DropOtherDirection();

                // #111 kind recording (Ramp / Incremental / Invert-On-Hold):
                // the row's IsRecording is set by hand at the start site
                // because RecorderService only marks the param extraSource,
                // and CancelRecording deliberately leaves the mapping alone
                // when an extraSource is active. Without this, a timed-out
                // kind record left the row's button stuck showing Stop and
                // the stale mapping latched until an unrelated recording
                // completed (round 34).
                if (_kindRecordMapping != null)
                {
                    _kindRecordMapping.IsRecording = false;
                    _kindRecordMapping = null;
                    _kindRecordStage = KindRecStage.None;
                }

                var activePad = _viewModel.SelectedPad;
                if (activePad != null)
                {
                    if (activePad.IsMapAllActive)
                        activePad.OnMapAllItemCompleted();
                    else
                        activePad.CurrentRecordingTarget = null;
                    // Aim Engage Record button: timeout also clears the
                    // recording flag so the icon flips back to Record.
                    if (activePad.GyroAimEngageRecording)
                        activePad.GyroAimEngageRecording = false;
                    // Trigger Routing activator record buttons (#102).
                    if (activePad.LeftTriggerRouteActivatorRecording)
                        activePad.LeftTriggerRouteActivatorRecording = false;
                    if (activePad.RightTriggerRouteActivatorRecording)
                        activePad.RightTriggerRouteActivatorRecording = false;
                    // Haptic-mirror engage record button (#185).
                    if (activePad.MirrorEngageRecording)
                        activePad.MirrorEngageRecording = false;
                    // Mouse-gesture custom activation record button (#216).
                    if (activePad.MouseGestureCustomEngageRecording)
                        activePad.MouseGestureCustomEngageRecording = false;
                    // The menu editor's record buttons are left by the
                    // RecordingCanceled handler above: a timeout cancels
                    // first, and the cancel drops their callback.
                }
            };

            // Wire click-to-record from controller visual elements.
            PadPageView.ControllerElementRecordRequested += (s, targetName) =>
            {
                var padVm = _viewModel.SelectedPad;
                if (padVm == null) return;

                // Any new click abandons a half-finished quadrant chain.
                DropOtherDirection();

                // Toggle: if already recording this element, cancel.
                if (padVm.CurrentRecordingTarget == targetName)
                {
                    StopRowRecording(padVm);
                    return;
                }

                // Check if this is a neg target (e.g., "LeftThumbAxisXNeg").
                bool isNegTarget = targetName.EndsWith("Neg", StringComparison.Ordinal);
                string posTargetName = isNegTarget ? targetName.Substring(0, targetName.Length - 3) : targetName;

                var mapping = padVm.Mappings.FirstOrDefault(m =>
                    string.Equals(m.TargetSettingName, posTargetName, StringComparison.OrdinalIgnoreCase));
                if (mapping == null) return;

                // RecorderService listens to EVERY device on the slot (the
                // first to fire wins). The device picked in the header has no bearing
                // on what gets recorded; see the big REGRESSION GUARD comment
                // in the RecordingCompleted handler above.

                // ─────────────────────────────────────────────────────────
                //  Don't let a quadrant click clobber an already-mapped axis.
                //
                //  If a bipolar stick-axis row (HasNegDirection) already has a
                //  full analog axis / slider as its primary, the user clicking
                //  one of the directional quadrants and recording a button is
                //  asking to ADD a button-direction ON TOP of the axis — not
                //  to replace the axis. The default primary-recording path
                //  would overwrite SourceDescriptor with the button (and, for
                //  the neg quadrant, also clear the primary), destroying the
                //  axis mapping. Instead, route the recording into a NEW extra
                //  source:
                //    • Pass a DETACHED MappingSourceItem (not yet in
                //      mapping.ExtraSources). RecorderService.CompleteRecording
                //      writes the descriptor/device/Invert onto it, then the
                //      RecordingCompleted handler appends it to the row (which
                //      is also what triggers EnsureCombineModeDefault so the
                //      row picks MaxAbs and the axis + button coexist). If the
                //      user cancels / times out, the detached item is simply
                //      discarded — nothing to clean up.
                //    • negRecording: isNegTarget so a button recorded for the
                //      negative quadrant is stored with Invert=true → the
                //      engine reads a press as the −1 (negative) direction.
                //
                //  Empty primaries, or button-class primaries, keep the classic
                //  "first mapping fills the primary; neg quadrant fills
                //  NegSourceDescriptor (then auto-prompts for the positive)"
                //  flow untouched — see the neg-recording branch in
                //  RecordingCompleted. We deliberately scope this to ANALOG
                //  primaries only: that is the precise case where the old
                //  behavior silently destroyed an existing mapping.
                // ─────────────────────────────────────────────────────────
                if (mapping.HasNegDirection && DescriptorIsAnalogAxis(mapping.SourceDescriptor))
                {
                    var extra = new MappingSourceItem
                    {
                        Kind = "Direct",
                        DeadZone = mapping.MappingDeadZone,
                        // Descriptor / DeviceGuid / Invert are filled in by
                        // RecorderService.CompleteRecording once an input fires.
                    };
                    _recorderService.StartRecordingExtraSource(mapping, extra, padVm.PadIndex,
                        negRecording: isNegTarget);
                    if (_recorderService.IsRecording)
                        padVm.CurrentRecordingTarget = targetName;
                    return;
                }

                if (isNegTarget)
                    _pendingNegMapping = mapping;

                _recorderService.StartRecording(mapping, padVm.PadIndex,
                    negRecording: isNegTarget);

                // Only show arrow/flash if recording actually started (device available).
                if (_recorderService.IsRecording)
                    padVm.CurrentRecordingTarget = targetName;
            };

            // A click on a cell of the mappings list records for the cell's
            // row, listening to the cell's device alone. On a tag it records
            // that input again. Beside the tags it records another input: the
            // row's first when the row has none, else a new source that joins
            // the row only once an input lands, so a recording that is
            // canceled or runs out leaves nothing behind. A click on a cell
            // of a row that is recording stops the recording.
            PadPageView.ListCellRecordRequested += (s, cell) =>
            {
                var padVm = _viewModel.SelectedPad;
                var row = cell.Row;
                if (padVm == null || row == null) return;
                DropOtherDirection();
                if (_recorderService.IsRecording && row.IsRowRecording)
                {
                    StopRowRecording(padVm);
                    return;
                }
                _recorderService.ListenOnly = cell.Device;
                try
                {
                    if (cell.Tag != null)
                    {
                        var holder = cell.Tag.Line?.ModeHolder;
                        switch (cell.Tag.Key)
                        {
                            case MappingSourceItem.ParamRecordTarget.Up: holder?.RecordParamUpCommand.Execute(null); break;
                            case MappingSourceItem.ParamRecordTarget.Down: holder?.RecordParamDownCommand.Execute(null); break;
                            case MappingSourceItem.ParamRecordTarget.Modifier: holder?.RecordParamModifierCommand.Execute(null); break;
                            default: cell.Tag.Line?.LineRecordCommand.Execute(null); break;
                        }
                    }
                    else if (!row.HasAnySource)
                    {
                        row.ToggleRecordCommand.Execute(null);
                    }
                    else
                    {
                        // The same convention the row's own Record follows on
                        // a Y axis, so the two agree on which way is up.
                        bool isYAxis = row.HasNegDirection
                            && (row.TargetSettingName.Contains("AxisY")
                                || row.TargetLabel.EndsWith(" Y", StringComparison.Ordinal)
                                || row.TargetSettingName == Engine.Data.MappingSetMigrator.MotionPitchTarget);
                        var extra = new MappingSourceItem { Kind = "Direct", DeadZone = row.MappingDeadZone };
                        _recorderService.StartRecordingExtraSource(row, extra, padVm.PadIndex, negRecording: isYAxis);
                    }
                }
                finally { _recorderService.ListenOnly = Guid.Empty; }
                if (_recorderService.IsRecording && string.IsNullOrEmpty(padVm.CurrentRecordingTarget))
                    padVm.CurrentRecordingTarget = row.TargetSettingName;
            };

            // Wire Map All events for each pad.
            foreach (var pad in _viewModel.Pads)
            {
                var capturedPad = pad;
                pad.MapAllRecordRequested += (s, mapping) =>
                {
                    // Y axes record neg (up in game) first due to NegateAxis inversion.
                    // Pre-set _pendingNegMapping so the recorder result goes to NegSourceDescriptor.
                    // For Extended custom sticks: label ends with " Y" (e.g. "Stick 1 Y").
                    bool isYAxis = mapping.HasNegDirection
                        && (mapping.TargetSettingName.Contains("AxisY")
                            || mapping.TargetLabel.EndsWith(" Y", StringComparison.Ordinal)
                            || mapping.TargetSettingName == Engine.Data.MappingSetMigrator.MotionPitchTarget);
                    bool isYFirstPhase = isYAxis && !capturedPad.MapAllRecordingNeg;
                    DropOtherDirection();
                    if (isYFirstPhase)
                        _pendingNegMapping = mapping;

                    // For non-Y bidirectional axes (X), clear stale neg descriptor so the
                    // auto-prompt for the opposite direction fires after the first button
                    // is recorded (auto-prompt is gated by NegSourceDescriptor being empty).
                    if (mapping.HasNegDirection && !isYAxis)
                        mapping.NegSourceDescriptor = string.Empty;

                    _recorderService.StartRecording(mapping, capturedPad.PadIndex,
                        negRecording: isYFirstPhase);
                };
                pad.MapAllCancelRequested += (s, e) => StopRowRecording(capturedPad);
            }

            // Wire macro trigger recording for each pad.
            foreach (var pad in _viewModel.Pads)
            {
                var capturedPad = pad;

                // Wire existing macros.
                foreach (var macro in pad.Macros)
                {
                    WireMacroRecording(macro, capturedPad.PadIndex);
                    WireMacroDirty(macro);
                }

                // Wire macros added later + mark dirty on add/remove.
                pad.Macros.CollectionChanged += (s, e) =>
                {
                    if (e.NewItems != null)
                    {
                        foreach (MacroItem macro in e.NewItems)
                        {
                            WireMacroRecording(macro, capturedPad.PadIndex);
                            WireMacroDirty(macro);
                        }
                    }
                    _settingsService.MarkDirty();
                };
            }

            // Wire copy/paste/copy-from for each pad.
            foreach (var pad in _viewModel.Pads)
            {
                var capturedPad = pad;
                pad.CopySettingsRequested += (s, e) => OnCopySettings(capturedPad);
                pad.PasteSettingsRequested += (s, e) => OnPasteSettings(capturedPad, e as PasteTextEventArgs);
                pad.CopyFromRequested += (s, e) => OnCopyFrom(capturedPad);
                pad.CopyMacroRequested += (s, e) => OnCopyMacro(capturedPad);
                pad.PasteMacroRequested += (s, e) => OnPasteMacro(capturedPad, e as PasteTextEventArgs);
                pad.CopyMacroFromRequested += (s, e) => OnCopyMacroFrom(capturedPad);
            }

            // MIDI availability is probed before the rail is built. The cached
            // Settings.IsMidiAvailable starts false, and the rail's seven-tile
            // type switcher once read it per card, so building first painted a
            // MIDI Services machine's first rail without the MIDI tile. The
            // type bar now reads it when it opens (discussion #543), and the
            // early probe still gives both view-models their first value
            // before anything shows. Safe this early: the method only writes
            // the two view-models and null-guards _navHome, which
            // BuildNavigationItems creates.
            RefreshMidiServicesStatus();

            // Build the sidebar navigation items dynamically.
            BuildNavigationItems();

            // Add a Controller (#574): its tiles make a controller driven by
            // the device Driven By names, and the X and Escape close it. Home's
            // tile opens it, Use It on Home's offer opens it for that device,
            // and Home's first page makes a controller from its own tiles for
            // the controller it names, or opens it from the link to the other
            // types. The first page's foot opens the Devices page and Get
            // Profiles on its ready-made starters.
            AddControllerView.TypeChosen += (s, type) => CreateController(type,
                (AddControllerView.DataContext as AddControllerViewModel)?.SelectedDevice ?? Guid.Empty);
            AddControllerView.CloseRequested += (s, e) => CloseAddController(returnFocus: true, restoreNav: true);
            AddControllerHost.CloseRequested += (s, e) => CloseAddController(returnFocus: true, restoreNav: true);
            HomePageView.AddControllerRequested += (s, e) => OpenAddController(Guid.Empty, HomePageView.AddControllerCardElement);
            HomePageView.HomeOfferUseRequested += (s, args) => OpenAddController(args.Device, args.Anchor);
            HomePageView.FirstRunTypeChosen += (s, type) => CreateController(type, _viewModel.Dashboard.FirstRunDeviceGuid);
            HomePageView.FirstRunMoreTypesRequested += (s, opener) => OpenAddController(_viewModel.Dashboard.FirstRunDeviceGuid, opener);
            HomePageView.FirstRunPairRequested += (s, e) => SelectNavItemByTag("Devices");
            HomePageView.FirstRunProfileRequested += (s, e) => ShowGetProfiles(GetProfilesTab.Starters);
            // Search (#574): the title bar's box, Ctrl+K and the dialog.
            WireSearch();

            // Home turns back to its first page when the last controller goes:
            // it names a controller at once, not at the next device walk.
            _viewModel.Dashboard.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(DashboardViewModel.IsFirstRun) && _viewModel.Dashboard.IsFirstRun)
                    _inputService?.ReEvaluateFirstRunDevice();
            };

            // Wire the active-profile pill (#175 item 8): click opens the
            // switcher flyout under the title bar, and an applied
            // auto-switch flares it. The title bar is the pill's only
            // home (#574), as the status bar was before it. The pad-page
            // copy read as a per-pad profile selector (user report
            // 2026-07-05), but profiles are global.
            // The title bar can deliver one finger tap as two clicks, which
            // is why FullScreenBtn_Click drops a second one inside
            // TouchClickDebounceMs. The switcher toggles too: a second click
            // would close the flyout the first one opened.
            TitleProfilePill.Clicked += (s, e) =>
            {
                long now = Environment.TickCount64;
                if (now - _lastProfilePillClickTick < TouchClickDebounceMs) return;
                _lastProfilePillClickTick = now;
                ShowProfileSwitcherPopup(TitleProfilePill, PlacementMode.Bottom);
            };
            _inputService.AutoProfileSwitchApplied += () =>
                TitleProfilePill.Flare();

            // The Devices page's Use It and New Controller (#574): Add a
            // Controller opens with the device picked to drive the new
            // controller, as Home's offer opens it.
            DevicesPageView.NewControllerRequested += (s, args) => OpenAddController(args.Device, args.Anchor);

            // An extra that is in use opens its own page, and Open Extras
            // opens the catalog, which is where arriving at Extras from
            // another page lands (NavigateToTag).
            HomePageView.ExtraOpenRequested += (s, key) =>
            {
                SelectNavItemByTag("Extras");
                ExtrasPageView.Show(key);
            };
            HomePageView.OpenExtrasRequested += (s, e) => SelectNavItemByTag("Extras");
            // Add Device on a card with none mapped: the Devices page, as
            // the controller page's own Add Device opens.
            HomePageView.AddDeviceRequested += (s, e) => SelectNavItemByTag("Devices");
            // The notes under an extra's cards (#574): Devices, where the Head
            // Tracker and Game Telemetry rows are, and Macros & Menus, where a
            // menu's own place, size and opacity are set.
            ExtrasPageView.OpenDevicesRequested += (s, e) => SelectNavItemByTag("Devices");
            ExtrasPageView.OpenMenusRequested += (s, e) => OpenFirstControllerMenus();

            // Home's delete and toggle events. The X on a controller's
            // card and Delete in the pad page's More menu (#574) delete it
            // as the X on its sidebar pill does.
            HomePageView.DeleteSlotRequested += (s, slotIndex) => DeleteSlotDeferred(slotIndex);
            PadPageView.DeleteRequested += (s, slotIndex) => DeleteSlotDeferred(slotIndex);

            HomePageView.SlotEnabledToggled += (s, args) =>
            {
                _deviceService.SetSlotEnabled(args.SlotIndex, args.IsEnabled);
                AfterSlotPowerChange();
            };

            // The pad page's header carries the same switch (#574), and its
            // Add Device button opens the page where a device is given to a
            // controller.
            PadPageView.SlotEnabledToggled += (s, args) =>
            {
                _deviceService.SetSlotEnabled(args.SlotIndex, args.IsEnabled);
                AfterSlotPowerChange();
            };
            PadPageView.AddDeviceRequested += (s, e) => SelectNavItemByTag("Devices");
            // The X on a device's pill under Driven by, confirmed (#611): the
            // same step as the controller's chip under Used By.
            PadPageView.UnassignDeviceRequested += (s, a) => _deviceService.SetDeviceSlotAssignment(a.Device, a.SlotIndex, false);

            // The engine commands of Automation start and stop the engine
            // through the same two methods (MainWindow.Automation.cs).
            HomePageView.EngineToggleRequested += (s, e) => ToggleEngine();

            // A Home card's type chip opens the type bar under its card
            // (discussion #543), and the bar runs ChangeSlotType.
            HomePageView.SlotTypeChipClicked += (s, args) =>
                ShowTypeBar(args.Card, PlacementMode.Bottom, args.SlotIndex, args.Chip);

            HomePageView.SlotSwapRequested += (s, args) =>
            {
                _inputService.SwapSlots(args.PadIndexA, args.PadIndexB);
                _settingsService.MarkDirty();
            };

            HomePageView.SlotMoveRequested += (s, args) =>
            {
                _inputService.MoveSlot(args.SourcePadIndex, args.TargetVisualPos);
                _settingsService.MarkDirty();
            };

            HomePageView.SlotCardClicked += (s, slotIndex) =>
            {
                NavigateToSlot(slotIndex);
                if (PadPage.KeyboardWasLast()) PadPageView.TakeFocus();
            };

            // A controller's picture on the active profile's card opens
            // that controller's page, as its Home card does.
            ProfilesPageView.ControllerOpenRequested += (s, slotIndex) =>
            {
                NavigateToSlot(slotIndex);
                if (PadPage.KeyboardWasLast()) PadPageView.TakeFocus();
            };

            // Window events.
            Loaded += OnLoaded;
            Closing += OnClosing;
            StateChanged += OnStateChanged;
            LocationChanged += OnLocationOrSizeChanged;
            SizeChanged += OnLocationOrSizeChanged;

            // Live language switching: refresh sidebar nav items when culture changes.
            Strings.CultureChanged += OnCultureChanged;

            // ── Early initialization (before window is shown) ──
            // Settings must be loaded before Show() so App.OnStartup can
            // decide whether to show the window at all (start-minimized-to-tray).
            _settingsService.Initialize();

            // Only now does RemoteLink.IdentityProtection hold the persisted
            // choice, so this is the earliest point the dropdown can show it.
            _inputService?.SeedIdentityProtectionDisplay();

            // Load profile shortcuts after settings are loaded.
            LoadProfileShortcuts();

            // First-run legacy driver cleanup (v2 → v3 upgrade path).
            Dispatcher.BeginInvoke(new Action(MaybeOfferLegacyDriverCleanup),
                System.Windows.Threading.DispatcherPriority.Loaded);

            // Restore main window position/size/state.
            var mw = _viewModel.Settings;
            // (-1, -1) is the legacy "never saved" sentinel (SettingsViewModel
            // defaults). ANY other value is a real saved position, negative
            // coordinates included: a monitor left of or above the primary has
            // negative virtual-desktop coordinates, and the old "both >= 0"
            // gate silently discarded those users' position on every launch
            // while still restoring size (round 34). Requiring the restored
            // rect to intersect the CURRENT virtual screen also stops a
            // position saved on a since-removed monitor from stranding the
            // window offscreen, which the old gate could not catch either.
            if (mw.MainWindowLeft != -1 || mw.MainWindowTop != -1)
            {
                double rw = mw.MainWindowWidth > 0 ? mw.MainWindowWidth : Width;
                double rh = mw.MainWindowHeight > 0 ? mw.MainWindowHeight : Height;
                var saved = new Rect(mw.MainWindowLeft, mw.MainWindowTop, rw, rh);
                var desktop = new Rect(
                    SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                if (saved.IntersectsWith(desktop))
                {
                    Left = mw.MainWindowLeft;
                    Top = mw.MainWindowTop;
                }
            }
            if (mw.MainWindowWidth > 0) Width = mw.MainWindowWidth;
            if (mw.MainWindowHeight > 0) Height = mw.MainWindowHeight;
            if (!mw.MainWindowFullScreen && mw.MainWindowState == 2)
                WindowState = WindowState.Maximized;

            // Sync StartAtLogin with actual registry state (user may have removed it externally).
            _viewModel.Settings.StartAtLogin = Common.StartupHelper.IsStartupEnabled();

            SetupNotifyIcon();

            // Expose where the window first is for App.OnStartup: what this
            // copy's command line says (--show, --minimized, --tray), and the
            // Start Minimized settings where it says nothing (#600).
            var firstWindow = FirstWindowState(App.StartupRequest.Window,
                _viewModel.Settings.StartMinimized, _viewModel.Settings.MinimizeToTray);
            ShouldStartMinimized = firstWindow == CommandLineSwitches.WindowStart.Minimized;
            ShouldStartMaximized = firstWindow == CommandLineSwitches.WindowStart.Maximized;
            ShouldStartMinimizedToTray = firstWindow == CommandLineSwitches.WindowStart.Tray;
            // A start to the tray shows no window and runs OnLoaded, which
            // hooks the renderability handlers, only at its first show. Until
            // then the probe says the window draws nothing and is not in front.
            if (ShouldStartMinimizedToTray)
                PadForge.Common.AmbientMotionProbe.Instance.MarkStartedWithoutWindow();

            // If starting minimized to tray, make the tray icon visible now.
            // With Always Show in System Tray on the icon stays up from the
            // start (#439), so Exit in its menu never needs the window closed.
            if (ShouldStartMinimizedToTray || _viewModel.Settings.AlwaysShowTrayIcon)
                _notifyIcon.Visible = true;

            // Per-group ordering is built into settings load now (see
            // SlotOrders.RebuildFromCurrentTopology in SettingsService).
            // Nothing to do here at startup.

            // Detect drivers early so power icons show correct colors even when
            // starting minimized to tray (where OnLoaded never fires).
            // RefreshMidiServicesStatus already ran above the rail build, which
            // is where it has to be: the rail reads its cached result.
            // ARM64 only: upstream's x64 setup ships a watchdog service that
            // takes the HidHide class filter entries back out when the driver
            // behind them is not running, because such an entry can stop
            // keyboards and mice from starting. The ARM64 install has no such
            // service, so the same check runs here. Off the UI thread: it asks
            // the Service Control Manager one question, and reads the registry
            // and starts a tool only when the answer is a bad one.
            if (PadForge.Engine.PlatformSupport.IsArm64Machine)
                _ = Task.Run(HidHideArm64Installer.RemoveDanglingFilters);

            RefreshHidHideStatus();
            RefreshHIDMaestroStatus();
            RefreshBthPS3Status();
            StartDriverStatusTimer();

            // Same reason as the two above: this used to sit in the loaded
            // handler, which a start-to-tray session never runs, so the device
            // arrival hook and the shutdown refusal stayed unwired for the whole
            // session unless the user happened to open the window. The helper
            // forces the window handle itself, and a window keeps that handle
            // across hide and show, so wiring here holds for the session.
            SetupHidArrivalHook();

            // Status decay (#175 item 7): every StatusText write cancels any
            // fade in progress and restores full opacity, so fresh text never
            // inherits a dimmed or mid-animation state.
            _viewModel.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.StatusText))
                {
                    StatusMessageLine.BeginAnimation(UIElement.OpacityProperty, null);
                    StatusMessageLine.Opacity = 1.0;
                    // A screen reader hears a new message once the binding
                    // has put it on screen.
                    if (!string.IsNullOrEmpty(_viewModel.StatusText))
                        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(AnnounceStatus));
                }
                // The nav flames read engine-level state (IsEngineRunning
                // and the idle-following HasActiveSlots) but re-render only
                // on per-slot property changes, so an engine idle/stop
                // transition alone left every flame stale at its last heat
                // (part of the owner's 2026-07-24 idle-vs-forging
                // contradiction). Re-render the rail on those transitions.
                else if (e.PropertyName is nameof(MainViewModel.HasActiveSlots)
                         or nameof(MainViewModel.IsEngineRunning))
                {
                    RefreshAllControllerNavItems();
                }
                // Opening a virtual controller's page is itself a reason to
                // re-check the assignment offer: a device already connected
                // when you navigate to an empty slot should still be offered,
                // and no device event fires on a mere navigation.
                else if (e.PropertyName == nameof(MainViewModel.SelectedNavTag))
                {
                    _inputService?.ReEvaluateAssignOffersForNav();
                }
            };

            // Populate the sidebar and Home with saved slots regardless of engine state,
            // so virtual controllers are visible for configuration even when the engine is off.
            _viewModel.RefreshNavControllerItems();
            RefreshDashboardActiveSlots();

            // Virtual controllers are created on demand by the engine
            // (CreateHMaestroController) when slots become active. No
            // pre-creation needed at startup.
            // Automation (#600). The host is made here, with the settings
            // loaded and before the engine: its pipe is served for as long
            // as the app runs, engine or no engine, and the steps of this
            // copy's own command line run through its command set.
            StartAutomationHost();
            // Plugins (#600) connect over the host's pipe, and start with the
            // engine while the Plugins switch is on.
            StartPlugins();

            // --engine on or off decides whether the engine starts, whatever
            // Start Engine Automatically says.
            bool startEngine = App.StartupRequest.Engine ?? _viewModel.Settings.AutoStartEngine;

            // A controller turned off on the command line never appears.
            RunStartSteps(CommandLineSwitches.StartPhase.BeforeEngine);

            // Before any engine takes a touchpad nobody kept again.
            _inputService.GiveBackTouchpadsNobodyKept(startEngine);
            // What a crash left mute has its sound again, engine or no engine.
            _inputService.Mute.Follow();

            if (startEngine)
            {
                // A profile and a recording wait for the engine: they run at
                // the tail of its start.
                _inputService.StepsForTheFirstStart = () => RunStartSteps(CommandLineSwitches.StartPhase.AfterEngine);
                _inputService.Start();
            }
            else
            {
                // The engine is not to start, so they run at once.
                RunStartSteps(CommandLineSwitches.StartPhase.AfterEngine);
            }

            CheckOptedInDrivers();

            // If the App.OnStartup orphan-sweep task is still running, show
            // a startup overlay so the user sees "Cleaning up previous
            // session…" rather than a blank-looking window. Hide the
            // overlay as soon as the task finishes. Skip the overlay when
            // the task completed before we got here (common case — no
            // orphans means the sweep returns in milliseconds) so there's
            // no flash on a normal launch.
            var sweep = App.OrphanSweepTask;
            if (sweep != null && !sweep.IsCompleted)
            {
                StartupOverlay.Visibility = System.Windows.Visibility.Visible;
                sweep.ContinueWith(_ =>
                {
                    StartupOverlay.Visibility = System.Windows.Visibility.Collapsed;
                }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
            }

            // In-app updates (#457). Started here rather than in OnLoaded,
            // which never fires for a launch straight to the tray.
            _updateController = new Services.UpdateController(_viewModel, ExitForUpdate);
            _updateController.Start();
            // The Controller Database row of the same card (#600).
            _controllerDatabaseController = new Services.ControllerDatabaseController(_viewModel, _settingsService.MarkDirty,
                () => _inputService?.RefreshDeviceList());
            _controllerDatabaseController.Start();
        }

        private Services.UpdateController _updateController;
        private Services.ControllerDatabaseController _controllerDatabaseController;

        /// <summary>The installer is running and waits for this process to
        /// exit, so close for real, past Close to System Tray, through the
        /// same shutdown the tray's Exit takes.</summary>
        private void ExitForUpdate()
        {
            PrepareForExit();
            Close();
        }

        // ─────────────────────────────────────────────
        //  Opt-in driver switch (hifihedgehog/SDL#33 Part 15)
        // ─────────────────────────────────────────────

        /// <summary>Moves the selected device to PadForge's WinUSB driver, or
        /// gives Windows its driver back, and records the opted-in IDs for the
        /// start-up check. A keyboard (#549) or mouse taken from Windows
        /// records its takeover instead, and after its switch the Keep
        /// prompt gives it back to Windows unless the user keeps it.</summary>
        private async System.Threading.Tasks.Task SwitchDriverAsync(bool bind)
        {
            var devices = _viewModel.Devices;
            // A precision touchpad's switch changes no driver.
            if (devices.TouchpadSwitch != null)
            {
                await SwitchTouchpadAsync(bind);
                return;
            }
            var offer = devices.DriverOffer;
            if (offer == null || devices.DriverBusy || (bind ? offer.Bind == null : !offer.Restore)) return;
            bool mouse = offer.Kind == Services.VendorUsbDriverInstaller.OptInKind.Mouse;
            bool taken = mouse || offer.Kind == Services.VendorUsbDriverInstaller.OptInKind.Keyboard;
            // A keyboard or mouse taken from Windows is named as its row
            // names it. Another kind's name is the one its package gives
            // Device Manager.
            var row = devices.SelectedDevice;
            string name = taken && !string.IsNullOrWhiteSpace(row?.DeviceName)
                ? row.DeviceName
                : Services.VendorUsbDriverInstaller.NameOf(offer.Kind);
            Action<string> log = m => PadForge.Engine.SdlDiagLog.WriteLine("VendorUSB: " + m);

            // Said before the confirm, which speaks of the one device that
            // was chosen: Windows would move another of its model with it.
            devices.DriverBusy = true;
            var nodes = await System.Threading.Tasks.Task.Run(Services.VendorUsbDriverInstaller.ListPresentUsbNodes);
            // The collections on a taken device's node are read off the UI
            // thread, and its confirm is worded on it, in the language the
            // page shows.
            string cost = !bind ? null
                : taken ? TakeoverCost(offer.Kind, await System.Threading.Tasks.Task.Run(() =>
                    Services.WinUsbKeyboardBinding.WhatLeaves(offer.NodeId, offer.Kind)))
                : DriverCost(offer.Kind);
            if (bind && (TakesOthersAlong(offer, nodes, log)
                    || !Views.ConfirmDialog.Show(this, Strings.Instance.Devices_DriverConfirmTitle,
                        cost, Strings.Instance.Devices_DriverSwitch, taken ? name : null)))
            {
                devices.DriverBusy = false;
                return;
            }

            _viewModel.SetStatus(string.Format(Strings.Instance.Status_DriverSwitching_Format, name));
            if (bind)
            {
                // Listed again: the confirm can stay open for any length
                // of time, and the bind acts on what is plugged in now.
                nodes = await System.Threading.Tasks.Task.Run(Services.VendorUsbDriverInstaller.ListPresentUsbNodes);
                if (TakesOthersAlong(offer, nodes, log))
                {
                    devices.DriverBusy = false;
                    return;
                }
            }

            // A taken device's takeover is recorded before its bind, so the
            // device pass opens it under its own row the moment Windows lets
            // it go. A bind that fails takes it back. It is pending until the
            // user keeps it, in the file at once and not through the quiet
            // timer, and a one-shot boot task stands by, so a crash, a power cut
            // or a Windows restart during the prompt still gives the device
            // back (Services.GiveBackTask). With no such task the bind is not
            // made.
            Common.Input.WinUsbKeyboards.KeyboardTakeoverEntry takeover = null;
            if (bind && taken && row != null)
            {
                takeover = new Common.Input.WinUsbKeyboards.KeyboardTakeoverEntry
                {
                    NodeId = offer.NodeId,
                    BindId = offer.Bind.Value.BindId,
                    RowId = row.InstanceGuid.ToString(),
                    Name = row.DeviceName,
                    VendorId = row.VendorId,
                    ProductId = row.ProductId,
                    Kind = mouse ? Common.Input.WinUsbKeyboards.KeyboardTakeoverEntry.MouseKind : null,
                    Pending = true,
                };
                AddKeyboardTakeover(takeover);
                _settingsService?.Save();
                string bindId = takeover.BindId;
                if (!await System.Threading.Tasks.Task.Run(() => Services.GiveBackTask.RegisterKeyboard(bindId, log)))
                {
                    RemoveKeyboardTakeover(offer.NodeId);
                    _settingsService?.Save();
                    devices.DriverBusy = false;
                    _viewModel.SetStatus(string.Format(Strings.Instance.Status_DriverBindFailed_Format, name), persist: true);
                    return;
                }
            }

            bool takenBack = false;
            bool ok = await System.Threading.Tasks.Task.Run(() =>
            {
                if (!bind) return Services.VendorUsbDriverInstaller.Restore(offer.NodeId, log, default);
                if (Services.VendorUsbDriverInstaller.Bind(offer.Bind.Value, offer.NodeId, nodes, log, default, offer.From, offer.Kind))
                    return true;
                // A program that holds the device open refuses its restart.
                // Windows then sets the package for the next start of
                // Windows and keeps the old driver running, after a switch
                // the user is told failed and, for a keyboard, with no Keep
                // prompt (#549, measured with Lenovo Legion Toolkit holding
                // a laptop keyboard). The package is taken back, so nothing
                // changes at that start.
                takenBack = Services.VendorUsbDriverInstaller.Restore(offer.NodeId, log, default);
                return false;
            });
            string format = bind
                ? (ok ? Strings.Instance.Status_DriverBound_Format : Strings.Instance.Status_DriverBindFailed_Format)
                : (ok ? Strings.Instance.Status_DriverRestored_Format : Strings.Instance.Status_DriverRestoreFailed_Format);
            bool persist = !ok;

            if (taken)
            {
                if (bind && !ok && takeover != null)
                {
                    // A package that could not be taken back can still take
                    // the device at the next start of Windows, so only the
                    // record goes. The boot task removes that package, or
                    // finds none, and deletes itself.
                    if (takenBack) await EndKeyboardTakeoverAsync(offer.NodeId, log);
                    else
                    {
                        RemoveKeyboardTakeover(offer.NodeId);
                        _settingsService?.Save();
                    }
                }
                else if (!bind && ok) await EndKeyboardTakeoverAsync(offer.NodeId, log);

                // The automatic undo, while the page is still busy. Someone
                // whose only keyboard or mouse was just taken cannot answer,
                // and the prompt's end gives the device back to Windows.
                if (bind && ok)
                {
                    if (Views.KeepDriverDialog.Show(this, name, KeepDriverSeconds, mouse))
                    {
                        string kept = offer.Bind.Value.BindId;
                        await System.Threading.Tasks.Task.Run(() => Services.GiveBackTask.Delete(kept, log));
                        ConfirmKeyboardTakeovers(kept);
                    }
                    else
                    {
                        _viewModel.SetStatus(string.Format(Strings.Instance.Status_DriverSwitching_Format, name));
                        bool restored = await System.Threading.Tasks.Task.Run(() =>
                            Services.VendorUsbDriverInstaller.Restore(offer.NodeId, log, default));
                        // A restore that failed stays pending, with its boot
                        // task, for the next try.
                        if (restored) await EndKeyboardTakeoverAsync(offer.NodeId, log);
                        format = restored
                            ? Strings.Instance.Status_DriverKeepExpired_Format
                            : Strings.Instance.Status_DriverRestoreFailed_Format;
                        persist = true;
                    }
                }

                // Removing a package moves every device it serves, so another
                // of the model is back on Windows' driver too.
                if (ok && (!bind || format == Strings.Instance.Status_DriverKeepExpired_Format))
                    await DropTakeoversWindowsHasBackAsync();
            }
            else if (ok)
            {
                var ids = _viewModel.Settings.WinUsbOptIns;
                if (bind)
                {
                    if (!ids.Contains(offer.Bind.Value.BindId, StringComparer.OrdinalIgnoreCase))
                        ids.Add(offer.Bind.Value.BindId);
                }
                else
                {
                    // Every opted-in ID that names the restored node leaves
                    // the list, so the start-up check stops watching it.
                    var node = nodes.FirstOrDefault(n => string.Equals(n.InstanceId, offer.NodeId, StringComparison.OrdinalIgnoreCase));
                    foreach (var id in ids.Where(i => node.InstanceId != null && Services.VendorUsbDriverInstaller.Names(node, i)).ToList())
                        ids.Remove(id);
                }
                _settingsService?.MarkDirty();
            }
            devices.DriverBusy = false;
            _viewModel.SetStatus(string.Format(format, name), persist: persist);
            devices.RefreshDriverOffer();
        }

        /// <summary>Marks the selected keyboard as a pad in iCade mode, or
        /// turns a marked pad back into a keyboard (hifihedgehog/SDL#33
        /// Part 16). The fork re-reads SDL_JOYSTICK_ICADE_DEVICES at once:
        /// the keyboard leaves PadForge's keyboard list and the pad's
        /// joystick arrives, or the other way around. The letters keep
        /// reaching the program in front either way.</summary>
        private void SetICadeMode(bool asPad)
        {
            var row = _viewModel.Devices.SelectedDevice;
            if (row == null || row.VendorId == 0) return;
            var pads = _viewModel.Settings.ICadePads;
            if (asPad)
            {
                if (!Common.Input.ICadePads.Lists(pads, row.VendorId, row.ProductId))
                    pads.Add(Common.Input.ICadePads.Entry(row.VendorId, row.ProductId));
            }
            else
            {
                foreach (var pair in pads.Where(p => Common.Input.ICadePads.TryParse(p, out ushort v, out ushort d)
                             && v == row.VendorId && d == row.ProductId).ToList())
                    pads.Remove(pair);
            }
            Common.Input.InputManager.ApplyICadePads(pads);
            _settingsService?.MarkDirty();
            row.ShowReadAsICade = !asPad;
            row.ShowReadAsKeyboard = asPad;
            _viewModel.SetStatus(string.Format(asPad
                ? Strings.Instance.Status_ICadeOn_Format
                : Strings.Instance.Status_ICadeOff_Format, row.DeviceName));
        }

        /// <summary>Reads the Namco USIO in the chosen layout from now on
        /// (hifihedgehog/SDL#33 Part 14). The board opens again in it: its
        /// joysticks leave and the other layout's arrive.</summary>
        private void SetUsioLayout(string layout)
        {
            string value = Common.Input.InputManager.NormalizeUsioLayout(layout);
            _viewModel.Settings.UsioLayout = value;
            Common.Input.InputManager.ApplyUsioLayout(value, reopen: true);
            _settingsService?.MarkDirty();
            _viewModel.SetStatus(value == Common.Input.InputManager.UsioTekken
                ? Strings.Instance.Status_UsioTekken
                : Strings.Instance.Status_UsioTaiko);
        }

        /// <summary>Whether the bind on offer would move another device of
        /// the model with the chosen one, which it is then not made for
        /// (VendorUsbDriverInstaller.WhyNotBind). Says so on the message line
        /// when it would, with what to do about it.</summary>
        private bool TakesOthersAlong(Services.VendorUsbDriverInstaller.OptInOffer offer,
            System.Collections.Generic.IReadOnlyList<Services.VendorUsbDriverInstaller.UsbNode> nodes, Action<string> log)
        {
            if (Services.VendorUsbDriverInstaller.WhyNotBind(offer.Bind.Value, offer.NodeId, nodes, offer.From, out string why, offer.Kind)
                != Services.VendorUsbDriverInstaller.BindRefusal.OthersPluggedIn)
                return false;
            log(why);
            _viewModel.SetStatus(offer.Kind == Services.VendorUsbDriverInstaller.OptInKind.Keyboard
                ? Strings.Instance.Status_DriverBindOthersPluggedIn_Keyboard
                : Strings.Instance.Status_DriverBindOthersPluggedIn, persist: true);
            return true;
        }

        /// <summary>How long the Keep prompt waits before it gives a
        /// keyboard back to Windows (#549), the time Windows' own display
        /// settings wait before they undo a change nobody kept.</summary>
        internal const int KeepDriverSeconds = 15;

        /// <summary>The confirm of a keyboard (#549) or mouse taken from
        /// Windows: what the switch takes, then what else leaves Windows
        /// with it, read from the HID collections on the device's node
        /// (<see cref="Services.WinUsbKeyboardBinding.WhatLeaves(string, Services.VendorUsbDriverInstaller.OptInKind)"/>),
        /// then Hide from Games' warning about the only keyboard or mouse,
        /// or the only keyboard or mouse when the other goes along, then
        /// the undo that follows.</summary>
        internal static string TakeoverCost(Services.VendorUsbDriverInstaller.OptInKind kind,
            Services.WinUsbKeyboardBinding.Takes takes)
        {
            var s = Strings.Instance;
            bool mouse = kind == Services.VendorUsbDriverInstaller.OptInKind.Mouse;
            var parts = new System.Collections.Generic.List<string> { mouse ? s.Devices_DriverConfirm_Mouse : s.Devices_DriverConfirm_Keyboard };
            var names = new System.Collections.Generic.List<string>();
            if (takes.HasFlag(Services.WinUsbKeyboardBinding.Takes.Keyboard)) names.Add(s.Devices_DriverTakes_Keyboard);
            if (takes.HasFlag(Services.WinUsbKeyboardBinding.Takes.Mouse)) names.Add(s.Devices_DriverTakes_Mouse);
            if (takes.HasFlag(Services.WinUsbKeyboardBinding.Takes.MediaKeys)) names.Add(s.Devices_DriverTakes_MediaKeys);
            if (takes.HasFlag(Services.WinUsbKeyboardBinding.Takes.SystemKeys)) names.Add(s.Devices_DriverTakes_SystemKeys);
            if (takes.HasFlag(Services.WinUsbKeyboardBinding.Takes.GameController)) names.Add(s.Devices_DriverTakes_GameController);
            if (takes.HasFlag(Services.WinUsbKeyboardBinding.Takes.VendorControls)) names.Add(s.Devices_DriverTakes_VendorControls);
            if (takes.HasFlag(Services.WinUsbKeyboardBinding.Takes.Other)) names.Add(s.Devices_DriverTakes_Other);
            if (names.Count > 0) parts.Add(string.Format(s.Devices_DriverTakes_Format, string.Join(", ", names)));
            bool both = takes.HasFlag(mouse ? Services.WinUsbKeyboardBinding.Takes.Keyboard : Services.WinUsbKeyboardBinding.Takes.Mouse);
            parts.Add(string.Format(s.Devices_WarnHide_Format,
                both ? s.Devices_DriverKind_KeyboardOrMouse : mouse ? s.Devices_DeviceKind_Mouse : s.Devices_DeviceKind_Keyboard));
            parts.Add(string.Format(mouse ? s.Devices_DriverKeepNote_Mouse_Format : s.Devices_DriverKeepNote_Format, KeepDriverSeconds));
            return string.Join("\n\n", parts);
        }

        /// <summary>How long a touchpad's switch waits for its capture to
        /// settle, the time the driver switch gives Windows to start a
        /// bound device's interface.</summary>
        internal const int TouchpadSettleMs = 5000;

        /// <summary>Takes a precision touchpad from Windows for PadForge to
        /// read alone, or gives it back (Use Only in PadForge on the
        /// touchpad's two rows). No driver changes: while the engine runs,
        /// HidHide hides the touchpad's collection and PadForge opens it
        /// (InputService.Touchpads.cs). The confirm, the Keep prompt and the
        /// give-back follow the keyboard's and mouse's switch.</summary>
        private async System.Threading.Tasks.Task SwitchTouchpadAsync(bool take)
        {
            var devices = _viewModel.Devices;
            var offer = devices.TouchpadSwitch;
            if (offer == null || devices.DriverBusy || take == offer.Taken) return;
            var ud = Common.Input.SettingsManager.FindDeviceByInstanceGuid(offer.TouchpadRow);
            if (ud == null) return;
            string name = string.IsNullOrWhiteSpace(offer.Name) ? ud.InstanceName : offer.Name;

            if (take)
            {
                // The switch needs HidHide, Hide Devices from Games and the
                // engine. A missing one is named before anything is asked.
                string missing = !_viewModel.Settings.IsHidHideInstalled ? Strings.Instance.Status_TouchpadNeedsHidHide
                    : !_viewModel.Settings.EnableInputHiding ? Strings.Instance.Status_TouchpadNeedsInputHiding
                    : !_viewModel.IsEngineRunning ? Strings.Instance.Status_TouchpadNeedsEngine
                    : null;
                if (missing != null)
                {
                    _viewModel.SetStatus(missing, persist: true);
                    return;
                }
            }

            devices.DriverBusy = true;
            if (take && !Views.ConfirmDialog.Show(this, Strings.Instance.Devices_DriverBind_OnlyInPadForge,
                    TouchpadCost(), Strings.Instance.Devices_DriverBind_OnlyInPadForge, name))
            {
                devices.DriverBusy = false;
                return;
            }

            _viewModel.SetStatus(string.Format(Strings.Instance.Status_TouchpadSwitching_Format, name));
            bool ok = await SetTouchpadOnlyInPadForgeAsync(ud, take);
            string format = take
                ? (ok ? Strings.Instance.Status_TouchpadTaken_Format : Strings.Instance.Status_TouchpadTakeFailed_Format)
                : (ok ? Strings.Instance.Status_TouchpadGivenBack_Format : Strings.Instance.Status_TouchpadGiveBackFailed_Format);
            bool persist = !ok;
            if (take && !ok)
            {
                // A take PadForge could not read is given back at once, so the
                // touchpad is never left hidden with nothing reading it.
                await SetTouchpadOnlyInPadForgeAsync(ud, false);
            }
            // The automatic undo, while the page is still busy. Someone whose
            // only pointer was just taken cannot click Keep with it, and the
            // prompt's end gives the touchpad back to Windows.
            else if (take && !Views.KeepDriverDialog.Show(this, name, KeepDriverSeconds, touchpad: true))
            {
                _viewModel.SetStatus(string.Format(Strings.Instance.Status_TouchpadSwitching_Format, name));
                bool back = await SetTouchpadOnlyInPadForgeAsync(ud, false);
                format = back
                    ? Strings.Instance.Status_TouchpadKeepExpired_Format
                    : Strings.Instance.Status_TouchpadGiveBackFailed_Format;
                persist = true;
            }
            else if (take)
            {
                ud.TouchpadKeepPending = false;
                _settingsService?.Save();
            }
            devices.DriverBusy = false;
            _viewModel.SetStatus(string.Format(format, name), persist: persist);
            devices.RefreshDriverOffer();
        }

        /// <summary>Sets a touchpad row's switch, hands it to the hiding pass,
        /// and waits for the touchpad's capture to settle: PadForge holding
        /// the touchpad for a take, Windows having it back for a give-back,
        /// with HidHide's list read to say so. True when it settled that way
        /// within <see cref="TouchpadSettleMs"/>.</summary>
        private async System.Threading.Tasks.Task<bool> SetTouchpadOnlyInPadForgeAsync(Engine.Data.UserDevice ud, bool on)
        {
            ud.TouchpadOnlyInPadForge = on;
            // A take stays pending until the user keeps it, in the file before
            // the hide and not through the quiet timer, so a session that dies
            // during the prompt ends with the touchpad given back.
            ud.TouchpadKeepPending = on;
            var row = _viewModel.Devices.FindByGuid(ud.InstanceGuid);
            if (row != null) row.TouchpadOnlyInPadForge = on;
            _settingsService?.MarkDirty();
            if (on) _settingsService?.Save();
            _inputService.ApplyAutomaticDeviceHiding();
            // A give-back that leaves a hide on has given nothing back, and
            // the apply's sync takes off only this session's hides.
            if (!on && !_inputService.TakeTouchpadHideOff(ud)) return false;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < TouchpadSettleMs)
            {
                await System.Threading.Tasks.Task.Delay(100);
                var capture = _inputService.TouchpadCaptureOf(ud);
                if (on)
                {
                    if (capture != null && capture.IsReading) return true;
                    // A capture that failed already gave the touchpad back
                    // (InputService.OnTouchpadCaptureChanged).
                    if (capture?.CaptureState == Engine.Tablets.TabletCaptureState.Failed || !ud.TouchpadOnlyInPadForge)
                        return false;
                }
                else
                {
                    // No capture: the hiding pass or the check above restarted
                    // the collection for Windows (TouchpadCapture.RestartForWindows).
                    if (capture == null || capture.CaptureState == Engine.Tablets.TabletCaptureState.Shared) return true;
                    if (capture.CaptureState == Engine.Tablets.TabletCaptureState.Failed) return false;
                }
            }
            return false;
        }

        /// <summary>The confirm of a touchpad's switch: what it does, Hide
        /// from Games' warning about the only pointer, and the undo that
        /// follows.</summary>
        internal static string TouchpadCost()
        {
            var s = Strings.Instance;
            return string.Join("\n\n",
                s.Devices_TouchpadConfirm,
                string.Format(s.Devices_WarnHide_Format, s.Devices_DriverKind_MouseOrTouchpad),
                string.Format(s.Devices_TouchpadKeepNote_Format, KeepDriverSeconds));
        }

        /// <summary>Records a keyboard's takeover in place of any earlier
        /// one of its node, and hands the list to the device pass and the
        /// input hooks (#549).</summary>
        private void AddKeyboardTakeover(Common.Input.WinUsbKeyboards.KeyboardTakeoverEntry entry)
        {
            var list = _viewModel.Settings.KeyboardTakeovers;
            for (int i = list.Count - 1; i >= 0; i--)
                if (string.Equals(list[i].NodeId, entry.NodeId, StringComparison.OrdinalIgnoreCase)) list.RemoveAt(i);
            list.Add(entry);
            Common.Input.WinUsbKeyboards.KeyboardTakeovers.Apply(list);
            _settingsService?.MarkDirty();
        }

        /// <summary>Drops a node's takeover, so its keyboard is an ordinary
        /// keyboard again to the device pass and the input hooks.</summary>
        private void RemoveKeyboardTakeover(string nodeId)
        {
            var list = _viewModel.Settings.KeyboardTakeovers;
            bool removed = false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(list[i].NodeId, nodeId, StringComparison.OrdinalIgnoreCase)) continue;
                list.RemoveAt(i);
                removed = true;
            }
            if (!removed) return;
            Common.Input.WinUsbKeyboards.KeyboardTakeovers.Apply(list);
            _settingsService?.MarkDirty();
        }

        /// <summary>The end of a takeover whose package is gone. Its record and
        /// the boot task of its ID go together, the record in the file at
        /// once.</summary>
        private async System.Threading.Tasks.Task EndKeyboardTakeoverAsync(string nodeId, Action<string> log)
        {
            string bindId = _viewModel.Settings.KeyboardTakeovers
                .FirstOrDefault(e => string.Equals(e.NodeId, nodeId, StringComparison.OrdinalIgnoreCase))?.BindId;
            RemoveKeyboardTakeover(nodeId);
            _settingsService?.Save();
            if (bindId != null) await System.Threading.Tasks.Task.Run(() => Services.GiveBackTask.Delete(bindId, log));
        }

        /// <summary>The user kept a switch: no takeover of its ID is pending any
        /// more, in the file at once.</summary>
        private void ConfirmKeyboardTakeovers(string bindId)
        {
            var list = _viewModel.Settings.KeyboardTakeovers;
            Services.WinUsbKeyboardBinding.ConfirmKept(list, bindId);
            Common.Input.WinUsbKeyboards.KeyboardTakeovers.Apply(list);
            _settingsService?.Save();
        }

        /// <summary>Drops the takeovers of nodes found off PadForge's driver, so
        /// each keyboard is an ordinary one again to the hooks (#549), in the
        /// file at once. The boot task stays: a look at the nodes cannot see a
        /// package still set for the next start of Windows, and the task deletes
        /// itself at that start.</summary>
        private void DropMovedTakeovers(IReadOnlyCollection<Common.Input.WinUsbKeyboards.KeyboardTakeoverEntry> moved)
        {
            if (moved.Count == 0) return;
            foreach (var entry in moved) RemoveKeyboardTakeover(entry.NodeId);
            _settingsService?.Save();
        }

        /// <summary>Drops every takeover whose node a restore moved back to
        /// Windows' driver with the one it was asked for: DiUninstallDriver
        /// moves every device the package serves. That device types again, so
        /// its stale takeover would only gate off its Consume and Hide and hide
        /// its offer. Asked for a few times, since the other node restarts on
        /// its own schedule.</summary>
        private async System.Threading.Tasks.Task DropTakeoversWindowsHasBackAsync()
        {
            for (int look = 0; look < 3 && _viewModel.Settings.KeyboardTakeovers.Count > 0; look++)
            {
                await System.Threading.Tasks.Task.Delay(500);
                var nodes = await System.Threading.Tasks.Task.Run(Services.VendorUsbDriverInstaller.ListPresentUsbNodes);
                DropMovedTakeovers(Services.WinUsbKeyboardBinding.MovedBack(_viewModel.Settings.KeyboardTakeovers.ToList(), nodes));
            }
        }

        /// <summary>What the switch to PadForge's driver takes from a
        /// device, stated before the user agrees to it. A kind with no arm
        /// here is refused, so one appended later is never confirmed under
        /// another kind's cost.</summary>
        private static string DriverCost(Services.VendorUsbDriverInstaller.OptInKind kind) => kind switch
        {
            Services.VendorUsbDriverInstaller.OptInKind.Xbox360Pad => Strings.Instance.Devices_DriverConfirm_Xbox360Pad,
            Services.VendorUsbDriverInstaller.OptInKind.Xbox360Receiver => Strings.Instance.Devices_DriverConfirm_Xbox360Receiver,
            Services.VendorUsbDriverInstaller.OptInKind.IntelBaseStation => Strings.Instance.Devices_DriverConfirm_IntelBaseStation,
            Services.VendorUsbDriverInstaller.OptInKind.Prodikeys => Strings.Instance.Devices_DriverConfirm_Prodikeys,
            Services.VendorUsbDriverInstaller.OptInKind.TouchSenseMouse => Strings.Instance.Devices_DriverConfirm_TouchSenseMouse,
            // The switch itself states the rest (TakeoverCost).
            Services.VendorUsbDriverInstaller.OptInKind.Keyboard => Strings.Instance.Devices_DriverConfirm_Keyboard,
            Services.VendorUsbDriverInstaller.OptInKind.Mouse => Strings.Instance.Devices_DriverConfirm_Mouse,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        /// <summary>Part 15's rule 4: Windows can hand an opted-in device its
        /// own driver again, from its INF directory or Windows Update, so a
        /// few seconds into each start PadForge says which ones it
        /// did. Before that wait, a takeover nobody kept when the last session
        /// ended goes back to Windows (#549 Safeguard 2), and a keyboard or
        /// mouse left on PadForge's driver with no record gets one, whether or
        /// not an engine starts to look for it.</summary>
        private void CheckOptedInDrivers()
        {
            GiveBackFlydigiScreenBindings();
            var ids = _viewModel.Settings.WinUsbOptIns.ToList();
            var takeovers = _viewModel.Settings.KeyboardTakeovers
                .Select(Common.Input.WinUsbKeyboards.KeyboardTakeovers.Copy).ToList();
            Action<string> log = m => PadForge.Engine.SdlDiagLog.WriteLine("VendorUSB: " + m);
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var orphans = Services.WinUsbKeyboardBinding.FindOrphans(ids);
                if (orphans != null && orphans.Count > 0)
                    _ = Dispatcher.BeginInvoke(new Action(() => _inputService.AdoptTakeovers(orphans)));
                if (ids.Count == 0 && takeovers.Count == 0) return;

                foreach (var entry in Services.WinUsbKeyboardBinding.PendingToRestore(takeovers,
                             Services.VendorUsbDriverInstaller.ListPresentUsbNodes()))
                {
                    if (!Services.VendorUsbDriverInstaller.Restore(entry.NodeId, log, default)) continue;
                    // Said here, so the look below does not say Windows did it.
                    takeovers.Remove(entry);
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _ = EndKeyboardTakeoverAsync(entry.NodeId, log);
                        _viewModel.SetStatus(string.Format(Strings.Instance.Status_DriverKeepExpired_Format,
                            string.IsNullOrWhiteSpace(entry.Name)
                                ? Services.VendorUsbDriverInstaller.NameOf(entry.IsMouse
                                    ? Services.VendorUsbDriverInstaller.OptInKind.Mouse
                                    : Services.VendorUsbDriverInstaller.OptInKind.Keyboard)
                                : entry.Name), persist: true);
                    }));
                }

                await System.Threading.Tasks.Task.Delay(8000);
                var nodes = Services.VendorUsbDriverInstaller.ListPresentUsbNodes();
                var moved = ids.Count == 0
                    ? new System.Collections.Generic.List<string>()
                    : Services.VendorUsbDriverInstaller.MovedBack(ids, nodes);
                var movedKeyboards = Services.WinUsbKeyboardBinding.MovedBack(takeovers, nodes);
                if (moved.Count == 0 && movedKeyboards.Count == 0) return;
                string names = string.Join(", ", moved
                    .Select(Services.VendorUsbDriverInstaller.KindOfId)
                    .Where(k => k != null)
                    .Select(k => Services.VendorUsbDriverInstaller.NameOf(k.Value))
                    .Concat(movedKeyboards.Select(e => string.IsNullOrWhiteSpace(e.Name)
                        ? Services.VendorUsbDriverInstaller.NameOf(Services.VendorUsbDriverInstaller.OptInKind.Keyboard)
                        : e.Name))
                    .Distinct());
                bool onWindowsDriver = Services.WinUsbKeyboardBinding.AllOnWindowsDriver(movedKeyboards, nodes);
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    DropMovedTakeovers(movedKeyboards);
                    _viewModel.SetStatus(string.Format(onWindowsDriver
                        ? Strings.Instance.Status_DriverMovedBack_Format
                        : Strings.Instance.Status_DriverLeft_Format, names), persist: true);
                }));
            });
        }

        /// <summary>Whether the app should start minimized (to taskbar).</summary>
        public bool ShouldStartMinimized { get; private set; }

        /// <summary><c>--maximized</c> (#600 item 44): the window first shows
        /// maximized.</summary>
        public bool ShouldStartMaximized { get; private set; }

        /// <summary>Whether the app should start hidden to the system tray.</summary>
        public bool ShouldStartMinimizedToTray { get; private set; }

        // ─────────────────────────────────────────────
        //  Lifecycle
        // ─────────────────────────────────────────────

        /// <summary>The driver status timer's pass (DriverStatusLane): the
        /// driver reads while the window is shown, the duties always.</summary>
        private Services.DriverStatusLane _driverStatus;

        private void StartDriverStatusTimer()
        {
            if (_driverStatusTimer != null) return;
            _driverStatus = new Services.DriverStatusLane(
                () => PadForge.Common.AmbientMotionProbe.Instance.IsWindowHidden,
                ReadDriverCards,
                () =>
                {
                    // The MIDI read carries the switch an install PadForge
                    // started owes, and a hidden window owes it too. With no
                    // install pending it reads nothing.
                    if (!Common.Input.MidiRuntimeSwitch.InstallPending) return;
                    try { TakePendingMidiSwitch(DriverInstaller.IsMidiRuntimeInstalled()); }
                    catch { }
                },
                () =>
                {
                    // Bench sections (UiThreadMeter, PADFORGE_DIAG only).
                    ulong lap = Services.UiThreadMeter.Mark();
                    // A touchpad or tablet a refused HidHide write kept from
                    // Windows, or a hide a release could not take off.
                    _inputService?.RetryOwedGiveBacks();
                    Services.UiThreadMeter.Lap(ref lap, "status.givebacks");
                    // Status decay (#175 item 7) rides this always-on 5 s lane
                    // (started in the constructor, never stopped) instead of a
                    // timer of its own. The engine's 30 Hz UI timer would be
                    // the wrong host: it dies with the engine, and "Engine
                    // stopped." would burn in exactly like the bug being fixed.
                    SweepStatusMessage();
                    Services.UiThreadMeter.Lap(ref lap, "status.sweep");
                });
            // A recording made while the window is hidden reads its two
            // drivers itself (RecorderHost.FactLines).
            Services.RecorderHost.DriverCardsOwed = () => _driverStatus.Owed;
            PadForge.Common.AmbientMotionProbe.Instance.WindowHiddenChanged += (_, _) =>
            {
                if (!PadForge.Common.AmbientMotionProbe.Instance.IsWindowHidden) EnsureDriverStatusCurrent();
            };
            _driverStatusTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _driverStatusTimer.Tick += (s, ev) => _driverStatus.Tick();
            _driverStatusTimer.Start();
        }

        /// <summary>Every driver the Settings page's Drivers card shows.</summary>
        private void ReadDriverCards()
        {
            // Bench sections (UiThreadMeter, PADFORGE_DIAG only).
            ulong lap = Services.UiThreadMeter.Mark();
            RefreshHidHideStatus();
            Services.UiThreadMeter.Lap(ref lap, "status.hidhide");
            // The engine installs HIDMaestro with its first virtual
            // controller, so the card follows it here.
            RefreshHIDMaestroStatus();
            Services.UiThreadMeter.Lap(ref lap, "status.hidmaestro");
            // A pairing installs BthPS3. Two service reads, and the
            // driver database only after a device change or PadForge's
            // own BthPS3 install or removal.
            RefreshBthPS3Status();
            Services.UiThreadMeter.Lap(ref lap, "status.bthps3");
            RefreshMidiServicesStatus();
            Services.UiThreadMeter.Lap(ref lap, "status.midi+steamvr");
        }

        /// <summary>Makes the driver reads a hidden window's status timer
        /// owes, at the window's show and before a reader that runs while the
        /// window is hidden. Nothing when none is owed. The Devices rows copy
        /// HidHide's presence when they are filled, so a change these reads
        /// find is copied to them here.</summary>
        private void EnsureDriverStatusCurrent()
        {
            bool hidHide = _viewModel.Settings.IsHidHideInstalled;
            if (_driverStatus?.EnsureCurrent() != true) return;
            bool now = _viewModel.Settings.IsHidHideInstalled;
            if (now == hidHide) return;
            foreach (var row in _viewModel.Devices.Devices)
                row.IsHidHideAvailable = now;
        }

        /// <summary>
        /// Clears an info-class status message once it has outlived its
        /// ~5 s decay window (#175 item 7). Persistent messages (failures,
        /// active prompts) are left alone until the next write. With OS
        /// animations on, a short opacity fade runs first and the clear
        /// happens on its Completed callback, which re-checks eligibility
        /// so a write landing mid-fade survives at full opacity.
        /// </summary>
        private void SweepStatusMessage()
        {
            if (!_viewModel.IsStatusDecayDue) return;
            if (!MotionEnabled)
            {
                _viewModel.ClearDecayedStatus();
                return;
            }
            var fade = new System.Windows.Media.Animation.DoubleAnimation(
                1.0, 0.0, TimeSpan.FromMilliseconds(250));
            fade.Completed += (s, ev) =>
            {
                _viewModel.ClearDecayedStatus();  // no-op if restamped mid-fade
                StatusMessageLine.BeginAnimation(UIElement.OpacityProperty, null);
                StatusMessageLine.Opacity = 1.0;
            };
            StatusMessageLine.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // Restore fullscreen after window is fully rendered — setting WindowStyle.None
            // in the constructor gets overridden by FluentWindow initialization.
            if (_viewModel.Settings.MainWindowFullScreen)
            {
                _isFullScreen = true;
                WindowStyle = WindowStyle.None;
                WindowState = WindowState.Maximized;
                FullScreenIcon.Text = "\uE73F";
                FullScreenBtn.IsOn = true;
            }

            // Ambient-motion gate: an animation that never ends pays WPF's
            // fixed per-frame pipeline cost (about 18% of a core at 60fps,
            // measured in isolation 2026-07-16) even when the app is
            // buried behind a game. Foreground state flips the probe, and
            // the marquees and the halos' breath, which listen to it, follow.
            Activated += (_, _) => SetAmbientMotion(true);
            Deactivated += (_, _) => SetAmbientMotion(false);
            // Both signals, because either one alone is a lie. StateChanged
            // misses minimize to tray, which calls Hide() and never touches
            // WindowState, and IsVisibleChanged misses an ordinary minimize,
            // where the window stays visible by WPF's reckoning. Reported by
            // HaraDaya (#303): the app sat at roughly 12% CPU while in the
            // tray because every display gate reads the flag this sets.
            StateChanged += (_, _) => UpdateWindowRenderability();
            IsVisibleChanged += (_, _) => UpdateWindowRenderability();
            // The state the window loads in, read once: a start minimized to
            // the taskbar raises no state change after these hooks, and a
            // start to the tray loads at its first show, after the show's
            // visibility change.
            UpdateWindowRenderability();

            SetupNativeTooltip();

            // The native window hooks moved to the constructor, beside the
            // driver detection, for the reason stated there.

            // Driver detection and timer are initialized in the constructor so they
            // work even when starting minimized to tray (where OnLoaded never fires).

            // Populate diagnostic info.
            // With the commit count and hash a dev build is named by, so a
            // report from one says exactly which build it came from (#457).
            _viewModel.Settings.ApplicationVersion = Services.BuildIdentity.Display;
            _viewModel.Settings.VersionNumber = Services.BuildIdentity.VersionText(Services.BuildIdentity.Version);
            _viewModel.Settings.RuntimeVersion = Environment.Version.ToString();

            // Check SDL3.dll availability. The number alone: its row's
            // label already says SDL.
            try
            {
                var sdlVersion = SDL3.SDL.SDL_Linked_Version();
                _viewModel.Settings.SdlVersion = $"{sdlVersion.major}.{sdlVersion.minor}.{sdlVersion.patch}";
            }
            catch (DllNotFoundException)
            {
                _viewModel.Settings.SdlVersionState = SettingsViewModel.SdlVersionKind.NotFound;
                _viewModel.SetStatus(Strings.Instance.Status_SDL3NotFoundDownloadAgain, persist: true);
            }
            catch
            {
                _viewModel.Settings.SdlVersionState = SettingsViewModel.SdlVersionKind.Unknown;
            }

            // Select the first nav item. Through the helper, not a bare
            // IsActive write: nothing else is active at startup so the
            // clear is a no-op today, and leaving the bare-setter shape in
            // the file is how it got copied to the two places that needed
            // the clear and did not have it (discussion #340).
            if (NavView.MenuItems.Count > 0
                && NavView.MenuItems[0] is NavigationViewItem first
                && first.Tag?.ToString() is string firstTag)
                SetNavActiveByTag(firstTag);
        }

        private async void MaybeOfferLegacyDriverCleanup()
        {
            // async void entry point scheduled via Dispatcher.BeginInvoke —
            // any exception that escapes here unwinds through the dispatcher
            // and shows a user-facing "unexpected error" dialog. Wrap the
            // whole flow (including the pre-dialog registry reads, which
            // can throw on permission / corrupt-hive edge cases) so a
            // detection failure never pops the unhandled-exception UI.
            try
            {
                if (_viewModel.Settings.LegacyDriverCleanupOffered) return;

                bool hasExtended = DriverInstaller.IsExtendedInstalled();
                bool hasViGEm = DriverInstaller.GetViGEmVersion() != null;
                if (!hasExtended && !hasViGEm)
                {
                    _viewModel.Settings.LegacyDriverCleanupOffered = true;
                    _settingsService?.MarkDirty();
                    return;
                }

                var found = new System.Collections.Generic.List<string>();
                if (hasViGEm) found.Add("ViGEmBus");
                if (hasExtended) found.Add("vJoy");

                // Ensure window is visible so the dialog isn't hidden behind tray mode.
                if (!IsVisible) { try { Show(); } catch (InvalidOperationException) { } }
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();

                if (Views.ConfirmDialog.Show(this, Strings.Instance.LegacyCleanup_Title,
                        string.Format(Strings.Instance.LegacyCleanup_Prompt_Format, string.Join(", ", found)),
                        Strings.Instance.Common_Uninstall, cancelText: Strings.Instance.Common_KeepLegacyDrivers))
                {
                    // Both uninstalls used to run right here, on the UI thread.
                    // This method is entered via Dispatcher.BeginInvoke and the
                    // modal confirm returns on the dispatcher's thread, so a
                    // driver removal (elevation prompt, service
                    // stop, device-node teardown) froze the whole window with no
                    // overlay and no progress until it returned. Route them
                    // through the same helper every other driver operation uses:
                    // it shows the overlay, runs the work on a worker thread and
                    // restores status afterwards.
                    //
                    // The helper reports failures as status text and does not
                    // rethrow, so the exception is captured inside the operation
                    // to keep this flow's modal error. It is a one-time offer
                    // whose failure needs to be seen, not a line of status that
                    // scrolls past.
                    //
                    // Each driver gets its own try. They shared one, so a
                    // ViGEmBus uninstall that failed skipped vJoy entirely,
                    // and the user was told about one driver while the other
                    // was never attempted.
                    var cleanupErrors = new List<string>();
                    await RunDriverOperationAsync(
                        Strings.Instance.Status_RemovingLegacyDrivers,
                        () =>
                        {
                            if (hasViGEm)
                            {
                                try { DriverInstaller.UninstallViGEmBus(); }
                                catch (Exception ex) { cleanupErrors.Add(DescribeDriverFailure(ex)); }
                            }
                            if (hasExtended)
                            {
                                try { DriverInstaller.UninstallVJoy(); }
                                catch (Exception ex) { cleanupErrors.Add(DescribeDriverFailure(ex)); }
                            }
                        },
                        () => { });

                    if (cleanupErrors.Count > 0)
                    {
                        Views.ConfirmDialog.Notice(this, Strings.Instance.LegacyCleanup_Title,
                            string.Format(Strings.Instance.LegacyCleanup_Failed_Format,
                                string.Join(Environment.NewLine, cleanupErrors)),
                            closeText: Strings.Instance.Common_OK);
                    }
                }

                _viewModel.Settings.LegacyDriverCleanupOffered = true;
                _settingsService?.MarkDirty();
            }
            catch
            {
                // Detection or prompt failed. Swallowing here is correct —
                // a legacy-cleanup offer glitch should never surface as an
                // unhandled-exception dialog on first launch. The next
                // launch will retry since LegacyDriverCleanupOffered is
                // only flipped on success paths above.
            }
        }

        private bool _shutdownComplete;
        private bool _shutdownStarted;
        private bool _exitRequested;

        internal void PrepareForExit() => _exitRequested = true;

        /// <summary>A Windows restart or sign-out is under way: the touchpads
        /// go back to Windows before the session ends.</summary>
        internal void ReleaseTouchpadsForSessionEnd() => _inputService?.ReleaseTouchpadsNow();

        /// <summary>The same for a PC that is mute because somebody watches
        /// it.</summary>
        internal void EndMuteForSessionEnd() => _inputService?.Mute.End();

        /// <summary>Takes what is still being typed as if its box had been
        /// left. Closing from the title bar moves no focus, so a box that
        /// writes when it is left would keep it to itself. A box that waits a
        /// second after a change, as a port's does, waits no longer.</summary>
        internal static void CommitEdits(Window window)
        {
            if ((System.Windows.Input.Keyboard.FocusedElement ?? System.Windows.Input.FocusManager.GetFocusedElement(window)) is TextBox typing)
                System.Windows.Input.FocusManager.SetFocusedElement(System.Windows.Input.FocusManager.GetFocusScope(typing), null);
            foreach (var waiting in System.Windows.Data.BindingOperations.GetSourceUpdatingBindings(window)) waiting.UpdateSource();
        }

        private async void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_shutdownComplete)
                return; // Second close call after async shutdown. Let it through.

            e.Cancel = true;
            if (_shutdownStarted) return;

            if (!_exitRequested && _notifyIcon?.Icon != null && _viewModel.Settings.CloseToTray)
            {
                HideToTray();
                return;
            }

            _shutdownStarted = true;

            try
            {
                // This copy is closing. A second copy that finds no control
                // pipe from here waits for the exit and takes it for what it
                // is, and no program's command runs into the teardown (#600).
                App.InstanceSignal?.MarkClosing();
                // While everything stands, since a port that was typed last
                // restarts its server.
                CommitEdits(this);
                // The plugins end first, while the pipe they speak on stands.
                StopPlugins();
                StopWebDoor();
                _automation?.Dispose();
                _requestCard?.Close();
                _requestCard = null;
                _watchWindows?.CloseAll();

                // A problem recording that still runs is stopped and its
                // file finished while everything it describes is here (#600).
                Services.ProblemRecorder.Instance.Shutdown();

                // Stop HID arrival notifications first. Shutdown tears down the
                // virtual controllers, which is itself a burst of device removals
                // and arrivals, and re-applying the cloak partway through that is
                // pointless work against state that is being dismantled.
                if (_comPortNotify != IntPtr.Zero)
                {
                    try { UnregisterDeviceNotification(_comPortNotify); } catch { }
                    _comPortNotify = IntPtr.Zero;
                }
                if (_hidNotify != IntPtr.Zero)
                {
                    try { UnregisterDeviceNotification(_hidNotify); } catch { }
                    _hidNotify = IntPtr.Zero;
                }
                if (_radioNotify != IntPtr.Zero)
                {
                    try { UnregisterDeviceNotification(_radioNotify); } catch { }
                    _radioNotify = IntPtr.Zero;
                }

                // Show shutdown overlay and ensure window is visible.
                ShutdownOverlay.Visibility = System.Windows.Visibility.Visible;
                if (WindowState == WindowState.Minimized || !IsVisible)
                {
                    try { Show(); } catch (InvalidOperationException) { }
                    WindowState = WindowState.Normal;
                }

                // A PC that is mute for Remote Play has its sound again, before
                // the save that forgets it.
                _inputService?.Mute.End();

                // Save settings synchronously (fast, UI-bound data).
                if (_settingsService.IsDirty)
                    _settingsService.Save();

                // Stop driver status polling.
                _driverStatusTimer?.Stop();
                _driverStatusTimer = null;

                // Cancel any in-flight Workshop update check.
                _workshopUpdateCts?.Cancel();
                // And any app update check or download (#457).
                _updateController?.Dispose();
                // And a controller database download (#600).
                _controllerDatabaseController?.Dispose();

                // Stop the SDL event pump BEFORE the disposal Task.Run below reaches
                // SDL_Quit: the 100ms pump fires SDL_PumpEvents/SDL_UpdateJoysticks on
                // the UI thread, and left running it races SDL teardown on the worker
                // thread (undefined SDL concurrency -> intermittent crash-on-exit).
                _sdlPumpTimer?.Stop();
                _sdlPumpTimer = null;

                // Dispose tray icon and helper window.
                if (_notifyIcon != null)
                {
                    _notifyIcon.Visible = false;
                    _notifyIcon.Dispose();
                    _notifyIcon = null;
                }
                if (_trayMenuHost != null)
                {
                    _trayMenuHost.Close();
                    _trayMenuHost = null;
                }

                // Unwire device service.
                _deviceService?.UnwireEvents();

                // Run the slow shutdown work (controller disposal, Extended node removal) off the UI thread.
                // The MIDI teardown is bounded: a dead MIDI service can hold
                // it, and a teardown that misses its bound is left to the
                // process's exit so PadForge still closes.
                await System.Threading.Tasks.Task.Run(() =>
                {
                    _recorderService?.Dispose();
                    _inputService?.Dispose();
                    Common.Input.MidiVirtualController.ShutdownForExit();
                    // A restart of the Bluetooth radio or a repair of Windows'
                    // Bluetooth enumerator that runs now gives back what it
                    // took before PadForge ends.
                    Ds3DriverInstaller.CloseRepairs(Ds3DriverInstaller.ExitRepairWaitMs);
                });

                // All done — close for real.
                _shutdownComplete = true;
                Close();
            }
            catch
            {
                _shutdownStarted = false;
                throw;
            }
        }

        // ─────────────────────────────────────────────
        //  Navigation
        // ─────────────────────────────────────────────

        // SVG path data for controller type icons — shared via ControllerIcons static class.
        private const string XboxSvgPath = Common.ControllerIcons.XboxSvgPath;
        private const string DS4SvgPath = Common.ControllerIcons.DS4SvgPath;
        private const string SwitchSvgPath = Common.ControllerIcons.SwitchSvgPath;
        private const string ExtendedSvgPath = Common.ControllerIcons.ExtendedSvgPath;


        /// <summary>Static nav items whose Content must be refreshed on culture change.</summary>
        private NavigationViewItem _navHome, _navProfiles, _navDevices, _navExtras;

        /// <summary>The word Controllers over the sidebar's slot entries
        /// (#574). A text, not an entry: it takes no click and no selection,
        /// and it is a heading to a screen reader.</summary>
        private System.Windows.Controls.TextBlock _navControllersLabel;

        /// <summary>Index in NavView.MenuItems where the first controller entry goes (after Home, Devices, Profiles, Extras and the Controllers label).</summary>
        private const int ControllerInsertIndex = 5;

        /// <summary>Re-entrancy guard for <see cref="RebuildControllerSection"/>.</summary>
        private bool _rebuildingControllerSection;

        /// <summary>Tracks PropertyChanged subscriptions so they can be unsubscribed on rebuild.</summary>
        private readonly List<(System.ComponentModel.INotifyPropertyChanged Source, System.ComponentModel.PropertyChangedEventHandler Handler)> _navItemHandlers = new();

        /// <summary>
        /// Programmatically builds the NavigationView menu items.
        /// Static items: Home, Devices, Profiles, Extras, and the Controllers label.
        /// Dynamic items: controller entries + "Add" button, rebuilt when NavControllerItems changes.
        /// </summary>
        private void BuildNavigationItems()
        {
            // Card drag-reorder: NavView-level handlers for threshold, movement, and drop.
            NavView.PreviewMouseMove += OnNavViewDragMove;
            NavView.PreviewMouseLeftButtonUp += OnNavViewDragEnd;
            NavView.PreviewKeyDown += OnNavViewDragKeyDown;

            // ItemInvoked is already wired once with the other NavigationView
            // events during construction. Subscribing again here made the
            // handler run TWICE per nav click, so NavigateToTag and its
            // mapping-grid rehydration both ran twice.

            NavView.MenuItems.Clear();

            // A sidebar entry's line icon (#574), one of the geometries
            // in Resources/Shell.xaml. It carries no color of its own: the
            // entry's template gives it the quiet color, and ember while
            // its entry is the selected one.
            PadForge.Controls.DecorativeStrokeIcon NavIcon(string geometryKey)
                => new PadForge.Controls.DecorativeStrokeIcon
                {
                    Data = (System.Windows.Media.Geometry)FindResource(geometryKey),
                };

            // Home (#574), where the Dashboard was. Its AutomationId is still
            // Nav_Dashboard: the ids are what UI tools select by, and #574
            // keeps every one of them.
            _navHome = new NavigationViewItem
            {
                Content = Strings.Instance.Home_Title,
                Tag = "Home",
                Icon = NavIcon("NavHomeGeometry")
            };
            SetNavAutomationId(_navHome, "Dashboard");
            NavView.MenuItems.Add(_navHome);

            // Devices, ahead of Profiles since #574: what is plugged in
            // comes before what is saved.
            _navDevices = new NavigationViewItem
            {
                Content = Strings.Instance.Devices_Title,
                Tag = "Devices",
                Icon = NavIcon("NavDevicesGeometry")
            };
            SetNavAutomationId(_navDevices, "Devices");
            NavView.MenuItems.Add(_navDevices);

            // Profiles.
            _navProfiles = new NavigationViewItem
            {
                Tag = "Profiles",
                Icon = NavIcon("NavProfilesGeometry"),
                Content = Strings.Instance.Profiles_Title
            };
            SetNavAutomationId(_navProfiles, "Profiles");
            NavView.MenuItems.Add(_navProfiles);

            // Extras (#574): the optional features that were the Dashboard's
            // Services cards. Three squares and a plus sign.
            _navExtras = new NavigationViewItem
            {
                Content = Strings.Instance.Extras_Title,
                Tag = "Extras",
                Icon = NavIcon("NavExtrasGeometry")
            };
            SetNavAutomationId(_navExtras, "Extras");
            NavView.MenuItems.Add(_navExtras);

            // The word Controllers over the slot entries (#574). wpf-ui walks
            // MenuItems for NavigationViewItems alone (NavigationView.Base.cs,
            // AddItemsToDictionaries and UpdateMenuItemsTemplate), and so does
            // every loop here, so a text among them is drawn and otherwise
            // left alone. The rebuild below keeps everything ahead of
            // ControllerInsertIndex, this label included.
            _navControllersLabel = new System.Windows.Controls.TextBlock
            {
                Text = Strings.Instance.Home_Controllers,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(12, 14, 12, 6),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            _navControllersLabel.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            System.Windows.Automation.AutomationProperties.SetHeadingLevel(_navControllersLabel,
                System.Windows.Automation.AutomationHeadingLevel.Level2);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_navControllersLabel, "Nav_ControllersLabel");
            NavView.MenuItems.Add(_navControllersLabel);

            // Controller entries. None at first. They are populated dynamically.
            RebuildControllerSection();

            // Subscribe to the single "done" event instead of CollectionChanged.
            // Deferred to Background priority so the NavigationView's internal
            // ItemsRepeater completes ALL pending layout/render passes before we
            // tear down and rebuild MenuItems. Normal priority can still interleave
            // with layout, causing the ItemsRepeater's cached index to go stale and
            // crash in ViewManager.GetElementFromElementFactory (MeasureOverride).
            _viewModel.NavControllerItemsRefreshed += (s, e) =>
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() =>
                    {
                        LeavePageOfMissingController();
                        RebuildControllerSection();
                        RefreshDashboardActiveSlots();
                        _viewModel.Devices.RefreshSlotButtons();
                        // SlotOrders changed — recompute every device row's
                        // badge numbers so they track the Home cards'
                        // visual ordering, not the original create order.
                        _viewModel.Devices.RefreshAllSlotBadges();
                        _inputService.RefreshProfileTopology();
                    }));

            // Subscribe to OutputType changes on each pad to refresh sidebar
            // and profile topology badges (type change doesn't add/remove slots
            // so NavControllerItemsRefreshed won't fire — call topology directly).
            foreach (var pad in _viewModel.Pads)
            {
                pad.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(PadViewModel.OutputType))
                    {
                        _viewModel.RefreshNavControllerItems();
                        _inputService.RefreshProfileTopology();
                    }
                };
            }
        }

        private void OnCultureChanged()
        {
            if (_navHome != null) _navHome.Content = Strings.Instance.Home_Title;
            if (_navProfiles != null) _navProfiles.Content = Strings.Instance.Profiles_Title;
            if (_navDevices != null) _navDevices.Content = Strings.Instance.Devices_Title;
            if (_navExtras != null) _navExtras.Content = Strings.Instance.Extras_Title;
            if (_navControllersLabel != null) _navControllersLabel.Text = Strings.Instance.Home_Controllers;

            // Footer items. Use x:Name references directly.
            NavSettings.Content = Strings.Instance.Settings_Title;
            NavAbout.Content = Strings.Instance.About_Title;

            // Refresh "Add Controller" and controller card labels by rebuilding the dynamic section.
            RebuildControllerSection();

            // Persist the language change.
            _settingsService.MarkDirty();
        }

        /// <summary>
        /// Rebuilds only the controller section of the sidebar: the entries
        /// after the Controllers label (ControllerInsertIndex). Home, Devices,
        /// Profiles, Extras, the label and the footer items stay.
        ///
        /// Uses a re-entrancy guard because <see cref="RefreshNavControllerItems"/> fires
        /// CollectionChanged once for Clear() and once per Add(), each of which would
        /// re-trigger this method. The guard ensures only one rebuild occurs.
        ///
        /// Saves and restores the NavView selection tag, so the controller
        /// entries taken out and added again leave the open page selected.
        /// </summary>
        private void RebuildControllerSection()
        {
            if (_rebuildingControllerSection) return;
            if (_isDraggingCard)
            {
                // Queue it. Dropping the request outright meant a rebuild
                // raised mid-drag (a device arriving, a slot changing type)
                // was lost, and the rail kept showing the pre-change cards
                // until something else asked for a rebuild. EndCardDrag
                // replays this.
                _rebuildPendingAfterDrag = true;
                return;
            }

            // Save current selection tag before tearing down items.
            string selectedTag = (NavView.SelectedItem as NavigationViewItem)?.Tag?.ToString();

            _rebuildingControllerSection = true;
            try
            {
                // Unsubscribe old PropertyChanged handlers to prevent leaks.
                foreach (var (source, handler) in _navItemHandlers)
                    source.PropertyChanged -= handler;
                _navItemHandlers.Clear();

                // Remove everything from ControllerInsertIndex onward.
                // This fires NavView_SelectionChanged for intermediate states —
                // the flag suppresses those events (see guard in that handler).
                while (NavView.MenuItems.Count > ControllerInsertIndex)
                    NavView.MenuItems.RemoveAt(ControllerInsertIndex);

                // Add controller entries for each active slot.
                foreach (var navItem in _viewModel.NavControllerItems)
                {
                    var menuItem = CreateControllerNavItem(navItem);
                    NavView.MenuItems.Add(menuItem);

                    var capturedMenuItem = menuItem;
                    var capturedNavItem = navItem;
                    System.ComponentModel.PropertyChangedEventHandler handler = (s, e) =>
                    {
                        if (e.PropertyName is nameof(NavControllerItemViewModel.InstanceLabel)
                            or nameof(NavControllerItemViewModel.IconKey)
                            or nameof(NavControllerItemViewModel.IsEnabled)
                            or nameof(NavControllerItemViewModel.SlotNumber)
                            or nameof(NavControllerItemViewModel.ConnectedDeviceCount)
                            or nameof(NavControllerItemViewModel.IsInitializing)
                            // Both of these steer the rendered output and were
                            // missing from the refresh list: ComputeFlameHeat
                            // branches on MappedDeviceCount, and the power
                            // tooltip chain branches on both. Changing either
                            // left the rail showing the previous flame and the
                            // previous tooltip until some OTHER property
                            // happened to fire.
                            or nameof(NavControllerItemViewModel.MappedDeviceCount)
                            or nameof(NavControllerItemViewModel.IsCreateFailed)
                            or nameof(NavControllerItemViewModel.IsVirtualControllerConnected)
                            // The card prints it (discussion #543).
                            or nameof(NavControllerItemViewModel.PresetName))
                        {
                            UpdateControllerNavItemContent(capturedMenuItem, capturedNavItem);
                        }
                    };
                    navItem.PropertyChanged += handler;
                    _navItemHandlers.Add((navItem, handler));
                }

                // "Add Controller" entry (visible if any controller type has remaining capacity).
                // Minified twin of Home's Add Controller card. It collapses to a bare "+".
                if (HasAnyControllerTypeCapacity())
                {
                    NavView.MenuItems.Add(BuildAddControllerNavItem());
                }

            }
            finally
            {
                _rebuildingControllerSection = false;
            }

            // Restore selection AFTER the guard is cleared so
            // NavView_SelectionChanged processes it normally. While Add a
            // Controller is open no entry is drawn as the current one, and
            // its close gives the sidebar back its current entry.
            if (!ShellDialogOpen && !string.IsNullOrEmpty(selectedTag))
            {
                // Styling only: the rebuild restores which item looks
                // selected and must not re-navigate. Falls back to the
                // Home when the previously selected tag is gone,
                // which is what deleting the open slot does.
                //
                // The hand-rolled search this replaces scanned only
                // MenuItems, so a rebuild while Settings or About was open
                // found no match, lit the Dashboard fallback, and left the
                // footer item lit too: the same double active bar as
                // discussion #340, reachable from any slot create, delete
                // or reorder.
                if (!SetNavActiveByTag(selectedTag))
                    SetNavActiveByTag("Home");
            }

            // Refresh uninstall button guards (disabled when slots of that type exist).
            _viewModel.Settings.RefreshDriverGuards();
        }

        /// <summary>
        /// Creates a NavigationViewItem with two-line content for a virtual controller slot.
        /// </summary>
        private NavigationViewItem CreateControllerNavItem(NavControllerItemViewModel navItem)
        {
            var menuItem = new NavigationViewItem
            {
                Tag = navItem.Tag,
            };
            SuppressBuiltInSelectionVisual(menuItem);
            System.Windows.Automation.AutomationProperties.SetName(menuItem, AccessibleNames.SlotTitle(navItem.SlotNumber));
            SetNavAutomationId(menuItem, navItem.Tag);
            UpdateControllerNavItemContent(menuItem, navItem);
            return menuItem;
        }

        /// <summary>Heat state for a slot's flame (#175): ember = engine
        /// running + VC live (or igniting), gold = enabled but engine
        /// stopped / awaiting devices, cold outline = slot disabled. The
        /// pill's flame and its type chip both read it.</summary>
        private void ComputeFlameHeat(NavControllerItemViewModel navItem, out bool lit, out bool cooling)
        {
            if (!navItem.IsEnabled) { lit = false; cooling = false; }
            else if (navItem.IsInitializing) { lit = true; cooling = false; }
            // Nothing mapped reads COLD (outline flame, steel rim), matching the
            // Home card's HasMappedDevices==false state. Without this, an empty
            // slot and a slot awaiting its assigned devices both looked gold/cooling.
            else if (navItem.MappedDeviceCount == 0) { lit = false; cooling = false; }
            else if (!_viewModel.IsEngineRunning) { lit = false; cooling = true; }
            else if (!navItem.IsVirtualControllerConnected) { lit = false; cooling = true; }
            // Engine idle with the VC parked (inactivity timeout 0 = never
            // destroy, all devices offline): idle is not forging. Gold,
            // agreeing with the instrument line's Idle instead of
            // contradicting it (owner repro 2026-07-24). Ordered after the
            // VC check so the ordinary awaiting state keeps its own gold.
            // With the timeout armed this state is transient: the engine
            // stays awake through the grace and the teardown lands here as
            // the not-connected branch above.
            else if (!_viewModel.HasActiveSlots) { lit = false; cooling = true; }
            else { lit = true; cooling = false; }
        }

        /// <summary>
        /// Builds the flame glyph for a slot's heat state (#175).
        /// lit: ember fill. cooling: gold fill. cold: outline only.
        /// Geometry comes from the shared FlameOuterGeometry resource
        /// (MDI "fire", with its own inner-tongue cutout).
        /// </summary>
        private static System.Windows.Controls.Grid BuildFlameGlyph(double size, bool lit, bool cooling)
        {
            var grid = new System.Windows.Controls.Grid { Width = size, Height = size };
            var flame = new System.Windows.Shapes.Path
            {
                FlowDirection = FlowDirection.LeftToRight,
                Data = (System.Windows.Media.Geometry)Application.Current.Resources["FlameOuterGeometry"],
                Stretch = System.Windows.Media.Stretch.Uniform
            };
            if (lit)
                flame.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "EmberBrush");
            else if (cooling)
                flame.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WaitBrush");
            else
            {
                flame.Fill = System.Windows.Media.Brushes.Transparent;
                flame.StrokeThickness = 1.1;
                flame.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextFillColorTertiaryBrush");
            }
            grid.Children.Add(flame);
            return grid;
        }

        /// <summary>The corner of a controller's pill: half its height.</summary>
        internal const double PillCorner = 19;

        /// <summary>How far the light around a forging pill reaches: the
        /// pane's inset at the pill's two ends (Shell.xaml, the 12 of the
        /// sidebar's grid), so the light is gone where the pane ends and
        /// nothing of it is cut.</summary>
        internal const double PillLightReach = 12;

        /// <summary>The brush of a pill's outline while it is not the
        /// selected one: soft ember while forging, gold while waiting, the
        /// pill's own hairline while cold.</summary>
        internal static string PillOutlineKey(bool lit, bool cooling)
            => lit ? "EmberRingSoftBrush" : cooling ? "WaitRingBrush" : "SteelPillLineBrush";

        /// <summary>Reduced motion (#175 item 98): one gate for every
        /// code-driven Forever animation in this window. Mirrors the OS
        /// animation preference. When false, callers hold a static effect
        /// at mid opacity instead of starting the loop.</summary>
        private static bool MotionEnabled => System.Windows.SystemParameters.ClientAreaAnimation;

        /// <summary>Carries a pill's delete X from the row builder to
        /// the pill's hover wiring inside one
        /// UpdateControllerNavItemContent pass (single-threaded UI build).</summary>
        private Wpf.Ui.Controls.Button _pendingSidebarDeleteBtn;

        /// <summary>
        /// Updates the Content and Icon of a controller NavigationViewItem.
        /// Compact card with rounded border: [Power] N [Type] #N [Preset ...] [X]
        /// </summary>
        private void UpdateControllerNavItemContent(NavigationViewItem menuItem, NavControllerItemViewModel navItem)
        {
            if (_isDraggingCard) return;
            // The entry's screen-reader name follows its slot number, as the
            // card does.
            System.Windows.Automation.AutomationProperties.SetName(menuItem, AccessibleNames.SlotTitle(navItem.SlotNumber));
            // The Preset the card prints, read after the name.
            System.Windows.Automation.AutomationProperties.SetHelpText(menuItem, navItem.PresetName ?? string.Empty);
            // Keyboard focus on a button of the old card returns to the same
            // button on the new one, so a key press that rebuilds the card (a
            // type change, the power toggle) leaves the focus where it was.
            string focusedId = menuItem.Content is Visual oldCard
                && System.Windows.Input.Keyboard.FocusedElement is FrameworkElement focused
                && oldCard.IsAncestorOf(focused)
                ? System.Windows.Automation.AutomationProperties.GetAutomationId(focused) : null;
            string iconKey = navItem.IconKey;
            bool isPlayStation = iconKey == "DS4ControllerIcon";
            bool isNintendo = iconKey == "NintendoControllerIcon";
            bool isExtended = iconKey == "ExtendedControllerIcon";
            bool isMidi = iconKey == "MidiControllerIcon";
            bool isKbm = iconKey == "KeyboardMouseControllerIcon";
            bool isVr = iconKey == "VrControllerIcon";

            var row = new System.Windows.Controls.DockPanel();

            // Delete button — docked right so it stays at the far end of the card.
            var deleteIcon = new PadForge.Controls.GlyphText
            {
                Text = "\uE711",
                FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
                FontSize = 9
            };
            deleteIcon.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var deleteBtn = new Wpf.Ui.Controls.Button
            {
                Content = deleteIcon,
                ToolTip = Strings.Instance.Main_DeleteVC,
                Tag = navItem.PadIndex,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0),
                // 22px plus Padding 2 keeps the shared chrome (local values
                // beat style setters), and the X never shrinks below 22.
                Width = 22,
                Height = 22,
                Padding = new Thickness(2),
            };
            deleteBtn.SetResourceReference(FrameworkElement.StyleProperty, "EmberIconButtonHot");
            // Tools find the card's delete button by this id, not by a name
            // that a translation or another button's tooltip could share.
            System.Windows.Automation.AutomationProperties.SetAutomationId(deleteBtn, "Nav_DeleteSlot");
            deleteBtn.Click += OnSidebarDeleteSlot;
            // The X is not part of the row. It sits over the row's end
            // (wired below, once the card exists), there only while the
            // pointer is on the card or the keyboard is on the button, so
            // the name has the row's whole width the rest of the time.
            _pendingSidebarDeleteBtn = deleteBtn;

            // Flame power toggle (#175): heat encodes liveness.
            // Ember = forging (enabled, engine running, VC live).
            // Gold = cooling (enabled but engine stopped / awaiting devices).
            // Outline = cold (disabled). Flashing ember = igniting.
            string powerTooltip;
            bool isInitializing = navItem.IsInitializing;
            ComputeFlameHeat(navItem, out bool lit, out bool cooling);
            if (!navItem.IsEnabled)
            {
                powerTooltip = Strings.Instance.Common_Disabled;
                isInitializing = false;
            }
            else if (isInitializing)
            {
                powerTooltip = Strings.Instance.Main_Initializing;
            }
            else if (navItem.MappedDeviceCount == 0)
            {
                // Mirror ComputeFlameHeat's nothing-mapped branch, which the
                // tooltip chain lacked: an EMPTY slot showed the cold outline
                // flame while its tooltip read "Awaiting devices", claiming it
                // was waiting for devices it does not have (round 34). The
                // flame's own comment says these two states must not look
                // alike, and the text has to agree with it.
                powerTooltip = Strings.Instance.Dashboard_NoDevice;
                isInitializing = false;
            }
            else if (!_viewModel.IsEngineRunning)
            {
                powerTooltip = Strings.Instance.Main_EngineStopped;
            }
            else if (navItem.IsCreateFailed)
            {
                // The truth outranks the awaiting-devices default: a failed
                // create with online devices is not waiting for anything.
                powerTooltip = Strings.Instance.Main_VcFailed;
            }
            else if (!navItem.IsVirtualControllerConnected)
            {
                // Gold reflects "no live VC" (slot has never created a VC, or
                // its VC was torn down by the HM-inactivity timeout). During
                // the grace period the VC is still alive even with devices
                // offline, so the flame stays ember until teardown.
                powerTooltip = Strings.Instance.Main_AwaitingDevices;
            }
            else if (!_viewModel.HasActiveSlots)
            {
                // Engine idle with the VC parked (timeout 0, devices
                // offline): idle, not forging, matching ComputeFlameHeat's
                // parked branch and the instrument line.
                powerTooltip = Strings.Instance.Common_Idle;
            }
            else
            {
                powerTooltip = Strings.Instance.Main_Active;
            }

            var flameGlyph = BuildFlameGlyph(16, lit, cooling);

            // Apply flashing opacity animation when igniting. Reduced motion
            // (#175 item 98, SystemParameters.ClientAreaAnimation): no flash
            // loop, the flame holds steady ember.
            if (isInitializing && MotionEnabled)
            {
                var flashAnimation = new System.Windows.Media.Animation.DoubleAnimation
                {
                    From = 1.0,
                    To = 0.15,
                    Duration = new Duration(TimeSpan.FromMilliseconds(500)),
                    AutoReverse = true,
                    RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever
                };
                flameGlyph.BeginAnimation(System.Windows.UIElement.OpacityProperty, flashAnimation);
            }

            // A StateToggleButton reads to a screen reader as a toggle, on
            // while the slot is enabled.
            var powerBtn = new PadForge.Controls.StateToggleButton
            {
                IsOn = navItem.IsEnabled,
                Content = flameGlyph,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Width = 28,
                Height = 28,
                MinWidth = 0,
                MinHeight = 0,
                ToolTip = powerTooltip,
                Tag = navItem.PadIndex,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            powerBtn.Click += OnSidebarPowerToggle;
            System.Windows.Automation.AutomationProperties.SetAutomationId(powerBtn, "Nav_SlotPower");
            // The toggle's name says what it switches, and its state tooltip
            // is the help text a screen reader reads after the state.
            System.Windows.Automation.AutomationProperties.SetName(powerBtn, Strings.Instance.Common_Enabled);
            row.Children.Add(powerBtn);

            // Global slot number. The pill reads "what this slot IS" (#175),
            // from the slot down: flame, number, type + instance, then the
            // Preset under that type.
            var slotNumber = new System.Windows.Controls.TextBlock
            {
                Text = $"{navItem.SlotNumber}",
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                // The 16px box holds two digits: "16" measures 12.9 in the
                // body face @12 with tabular figures, so slot 10-16 fits
                // without widening.
                Margin = new Thickness(2, 0, 0, 0),
                Width = 16,
                TextAlignment = TextAlignment.Center
            };
            System.Windows.Documents.Typography.SetNumeralAlignment(slotNumber, FontNumeralAlignment.Tabular);
            slotNumber.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            row.Children.Add(slotNumber);

            // Type + instance follow the number, so the row reads [Power] N
            // [Type] #N [Preset ...] [X]: the slot, its type, then the Preset
            // under that type (discussion #543, order set by the owner
            // 2026-10-30). The seven-tile switcher left the card: its buttons
            // covered the row, so only the two numbers opened the slot's page,
            // and a stray click changed the type outright. The active tile
            // stays as a chip, and a click on it opens the type bar
            // (ShowTypeBar). The chip draws the
            // type's own logo or MDL2 glyph at 13px. While the controller
            // runs the chip is ember with dark ink. Otherwise it is steel
            // with the text's color (#574).
            // A reference, never the brush of the moment: a theme switch
            // puts new brushes under these names and rebuilds no pill, so an
            // icon that held the old brush kept the old theme's color.
            string chipInk = lit ? "EmberInkBrush" : "TextFillColorPrimaryBrush";
            UIElement TypeLogo(string data)
            {
                var logo = new System.Windows.Shapes.Path
                {
                    FlowDirection = FlowDirection.LeftToRight,
                    Data = System.Windows.Media.Geometry.Parse(data),
                    Width = 13,
                    Height = 13,
                    Stretch = System.Windows.Media.Stretch.Uniform,
                };
                logo.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, chipInk);
                return logo;
            }
            UIElement TypeGlyph(string glyph)
            {
                var text = new PadForge.Controls.GlyphText
                {
                    Text = glyph,
                    FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
                    FontSize = 13,
                };
                text.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, chipInk);
                return text;
            }
            UIElement typeIcon = isPlayStation ? TypeLogo(DS4SvgPath)
                : isNintendo ? TypeLogo(SwitchSvgPath)
                : isExtended ? TypeLogo(ExtendedSvgPath)
                : isKbm ? TypeGlyph("\uE961")
                : isMidi ? TypeGlyph("\uE8D6")
                : isVr ? TypeGlyph("\uF119")
                : TypeLogo(XboxSvgPath);
            string typeName = isPlayStation ? Strings.Instance.ControllerType_PlayStation
                : isNintendo ? Strings.Instance.ControllerType_Nintendo
                : isExtended ? Strings.Instance.ControllerType_Extended
                : isKbm ? Strings.Instance.ControllerType_KeyboardMouse
                : isMidi ? Strings.Instance.ControllerType_MIDI
                : isVr ? Strings.Instance.ControllerType_VR
                : Strings.Instance.ControllerType_Xbox;
            var typeChip = new System.Windows.Controls.Button
            {
                Content = typeIcon,
                // 20 by 20 around the 13px icon.
                Width = 20,
                Height = 20,
                Padding = new Thickness(3),
                MinWidth = 0,
                MinHeight = 0,
                // 5px after the number's box, which stands 2px after the
                // power button's 28 by 28 box.
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = typeName,
                Tag = navItem.PadIndex,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            typeChip.SetResourceReference(FrameworkElement.StyleProperty, "MiniTypeButtonActiveStyle");
            typeChip.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, lit ? "EmberBrush" : "SteelLineBrush");
            System.Windows.Automation.AutomationProperties.SetAutomationId(typeChip, "Nav_SlotTypeChip");
            System.Windows.Automation.AutomationProperties.SetName(typeChip, typeName);
            typeChip.Click += (s, e) =>
            {
                e.Handled = true; // Prevent NavigationView selection change.
                ShowTypeBar(menuItem, PlacementMode.Right, navItem.PadIndex, typeChip);
            };
            row.Children.Add(typeChip);

            var instanceLabel = new System.Windows.Controls.TextBlock
            {
                // "#{n}" to match the slot card seg (#175 iter 71). The guard
                // covers an InstanceLabel that already carries the prefix.
                Text = string.IsNullOrEmpty(navItem.InstanceLabel) || navItem.InstanceLabel.Contains('#')
                    ? navItem.InstanceLabel
                    : "#" + navItem.InstanceLabel,
                // The body face with tabular figures, as the Home card's
                // instance label has it.
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                // Fixed box (user report 2026-07-06): an auto-width token
                // moved what follows it when the instance number gained a
                // digit, so stacked cards no longer lined up. 22 holds the
                // worst case ("#16" = 20.0 in the body face @12 with tabular
                // figures).
                Width = 22,
                TextAlignment = TextAlignment.Left
            };
            System.Windows.Documents.Typography.SetNumeralAlignment(instanceLabel, FontNumeralAlignment.Tabular);
            instanceLabel.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            row.Children.Add(instanceLabel);

            // Preset (discussion #543): the name the slot page's Preset chip
            // shows, what the slot IS. Last child, so it fills what the fixed
            // parts leave. It trims at rest and scrolls while the pointer is on
            // the card (bound below), and its tooltip carries the whole name.
            var presetLabel = new PadForge.Controls.MarqueeLabel
            {
                Text = navItem.PresetName,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            System.Windows.Documents.TextElement.SetFontSize(presetLabel, 13.0);
            presetLabel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
            row.Children.Add(presetLabel);

            // The pill (#574): a full-round outline around the row, as wide
            // as the sidebar's entries. The selected controller's pill takes
            // an ember outline and a warm fill. Of the others, a forging one
            // has a soft ember outline and wash, a waiting one a gold
            // outline, and a cold one the pill's own hairline, and each
            // lifts one step under the pointer. A forging pill stands in a
            // soft light, stronger for the selected one (the world-class
            // pass). The Border is also the drag, drop and click surface.
            bool picked = IsControllerTagSelected(navItem.Tag);
            var card = new System.Windows.Controls.Border
            {
                CornerRadius = new CornerRadius(PillCorner),
                MinHeight = 38,
                Padding = new Thickness(4, 0, 12, 0),
                BorderThickness = new Thickness(1),
                Tag = navItem.PadIndex,
                // With the entry's own 2 under it, 8 between pills.
                Margin = new Thickness(0, 0, 0, 6)
            };
            if (picked)
            {
                card.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "EmberBrush");
                card.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "EmberPickBrush");
            }
            else
            {
                card.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty,
                    PillOutlineKey(lit, cooling));
                void Rest()
                {
                    if (lit) card.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "EmberWashBrush");
                    else card.Background = System.Windows.Media.Brushes.Transparent;
                }
                Rest();
                card.MouseEnter += (s, e) => card.SetResourceReference(
                    System.Windows.Controls.Border.BackgroundProperty, "SteelPaneHoverBrush");
                card.MouseLeave += (s, e) => Rest();
            }

            if (!navItem.IsEnabled)
                card.Opacity = 0.6;
            else if (!lit && !cooling)
                card.Opacity = 0.72;   // cold: nothing mapped, the card recedes (Home parity)

            // The X over the row's end. Its host paints the pill's own
            // ground behind it, so the name's last letters do not show
            // through, and it follows the card's hover state (stable across
            // the card's child panels) and the button's keyboard focus. The
            // ground is two deep: the pane's color, and over it the wash a
            // forging pill wears at rest. Hidden, the X takes no press.
            var surface = new System.Windows.Controls.Grid();
            surface.Children.Add(row);
            if (_pendingSidebarDeleteBtn is Wpf.Ui.Controls.Button cardDeleteBtn)
            {
                _pendingSidebarDeleteBtn = null;
                var deleteWash = new System.Windows.Controls.Border
                {
                    Padding = new Thickness(6, 0, 0, 0),
                    Child = cardDeleteBtn,
                };
                var deleteHost = new System.Windows.Controls.Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Child = deleteWash,
                    Opacity = 0,
                    IsHitTestVisible = false,
                };
                void Show(bool shown)
                {
                    deleteHost.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,
                        picked ? "EmberPickBrush"
                        : card.IsMouseOver ? "SteelPaneHoverBrush"
                        : "SteelPaneBrush");
                    if (lit && !picked && !card.IsMouseOver)
                        deleteWash.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "EmberWashBrush");
                    else
                        deleteWash.Background = null;
                    deleteHost.Opacity = shown ? 1.0 : 0;
                    deleteHost.IsHitTestVisible = shown;
                }
                // A pointer shows the X by coming over the pill. A finger's
                // tap enters and presses in one gesture, so an X it revealed
                // would take that same tap and delete the controller, which
                // asks nothing first. A touch shows the X when its tap ends.
                card.MouseEnter += (s, e) => { if (e.StylusDevice == null) Show(true); };
                card.PreviewMouseLeftButtonUp += (s, e) => { if (e.StylusDevice != null) Show(true); };
                card.MouseLeave += (s, e) => Show(cardDeleteBtn.IsKeyboardFocused);
                cardDeleteBtn.GotKeyboardFocus += (s, e) => Show(true);
                cardDeleteBtn.LostKeyboardFocus += (s, e) => Show(card.IsMouseOver);
                surface.Children.Add(deleteHost);
            }
            // The light around a forging pill. It is the first of the
            // pill's children, so the row is drawn over it, and its margin
            // takes it out to the pill's own outline, past the padding and
            // the edge. It draws only outside that outline. It reaches as
            // far as the pane's inset and no farther, so it fades out at
            // the pane's two edges, where anything past them is cut.
            surface.Children.Insert(0, new PadForge.Controls.Halo
            {
                IsHitTestVisible = false,
                CornerRadius = PillCorner,
                Radius = PillLightReach,
                Strength = picked ? 0.18 : 0.07,
                Rim = picked ? 0.35 : 0,
                Margin = new Thickness(-5, -1, -13, -1),
                IsLit = lit,
            });
            card.Child = surface;

            // The Preset scrolls on the same card hover that reveals the X.
            presetLabel.SetBinding(PadForge.Controls.MarqueeLabel.ActiveProperty,
                new System.Windows.Data.Binding(nameof(UIElement.IsMouseOver)) { Source = card });

            // Drag reordering. Mouse-down recorded here, threshold + movement tracked at NavView level.
            card.PreviewMouseLeftButtonDown += OnCardDragStart;

            // Cross-panel: accept device drops from Devices page.
            card.AllowDrop = true;
            card.Drop += OnSidebarCardDrop;
            card.DragOver += OnSidebarCardDragOver;
            card.DragLeave += OnSidebarCardDragLeave;

            menuItem.Content = card;
            if (!string.IsNullOrEmpty(focusedId))
            {
                // Loaded runs after layout, once the new card is in the tree.
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                {
                    if (FindByAutomationId(card, focusedId) is UIElement again)
                        again.Focus();
                }));
            }
        }

        /// <summary>Opens what a sidebar entry stands for: Add a Controller,
        /// or the entry's page, marked active. A click, a key press and UI
        /// Automation's Invoke all come here. Any other entry closes Add a
        /// Controller.</summary>
        private void ActivateNavItem(NavigationViewItem nvi)
        {
            var tag = nvi.Tag.ToString();
            if (tag == "AddController")
                OpenAddController(Guid.Empty, nvi);
            else if (!_rebuildingControllerSection)
            {
                CloseAddController(returnFocus: false, restoreNav: false);
                CloseSearch(returnFocus: false, restoreNav: false);
                // Clear active state on all items, set on clicked one.
                foreach (var mi in NavView.MenuItems)
                    if (mi is NavigationViewItem other) other.IsActive = false;
                foreach (var mi in NavView.FooterMenuItems)
                    if (mi is NavigationViewItem other) other.IsActive = false;
                nvi.IsActive = true;
                // The Extras item opens the catalog, from one of the
                // extras' own pages too.
                if (tag == "Extras") ExtrasPageView.ShowCatalog();
                NavigateToTag(tag);
            }
        }

        /// <summary>The first element at or under root, in the visual tree,
        /// with this AutomationId, or null.</summary>
        private static FrameworkElement FindByAutomationId(DependencyObject root, string id)
        {
            if (root is FrameworkElement fe && System.Windows.Automation.AutomationProperties.GetAutomationId(fe) == id)
                return fe;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindByAutomationId(System.Windows.Media.VisualTreeHelper.GetChild(root, i), id) is FrameworkElement hit)
                    return hit;
            return null;
        }

        /// <summary>Re-renders every controller's pill. The flames read
        /// engine-level inputs (stopped, idle) that change without any
        /// per-slot property firing, so those transitions re-render here
        /// rather than leaving each flame stale at its last heat (the
        /// 2026-07-24 idle-vs-forging contradiction).</summary>
        private void RefreshAllControllerNavItems()
        {
            var navItems = _viewModel.NavControllerItems;
            if (navItems == null) return;

            foreach (var navItem in navItems)
                foreach (var mi in NavView.MenuItems)
                    if (mi is NavigationViewItem nvi && nvi.Tag?.ToString() == navItem.Tag)
                    {
                        UpdateControllerNavItemContent(nvi, navItem);
                        break;
                    }
        }

        /// <summary>Builds the sidebar's Add Controller entry, the small
        /// twin of Home's Add Controller tile (a dashed outline, a plus
        /// sign and the words). Every brush is a resource reference, so
        /// both themes track live.</summary>
        private NavigationViewItem BuildAddControllerNavItem()
        {
            var item = new NavigationViewItem
            {
                Tag = "AddController",
                Content = BuildAddControllerCard(),
            };
            SuppressBuiltInSelectionVisual(item);
            System.Windows.Automation.AutomationProperties.SetName(item, Strings.Instance.Main_AddController);
            SetNavAutomationId(item, "AddController");
            return item;
        }

        /// <summary>Gives a sidebar entry the stable AutomationId "Nav_" plus
        /// its tag (Nav_Dashboard, Nav_Pad1), which UI tools select it by. The
        /// entry's UIA node is WPF's DataItem wrapper, which reports the
        /// entry's own AutomationId (ItemAutomationPeer.GetAutomationIdCore).
        /// The names change with the language and the slot, the ids do
        /// not.</summary>
        private static void SetNavAutomationId(NavigationViewItem item, string tag)
            => System.Windows.Automation.AutomationProperties.SetAutomationId(item, "Nav_" + tag);

        /// <summary>Drives <see cref="PadForge.Common.AmbientMotionProbe"/>
        /// from window activation and minimize. The marquees and the halos'
        /// breath listen for the change in code.</summary>
        private static void SetAmbientMotion(bool active)
            => PadForge.Common.AmbientMotionProbe.Instance.IsAppActive = active;

        /// <summary>True when this tag is the focused controller page (a "PadN"
        /// tag equal to the app-wide selection).</summary>
        private bool IsControllerTagSelected(string tag)
            => !ShellDialogOpen && tag != null && tag.StartsWith("Pad") && tag == _viewModel.SelectedNavTag;

        // The controller tag whose pill is drawn as selected (null when a
        // page that is not a controller's is open), so a selection change
        // redraws only the pills it touches.
        private string _pickedControllerTag;

        /// <summary>On a controller selection change, redraws the two pills
        /// it touches: the newly selected one takes the ember outline and
        /// the warm fill, and the one selected before goes back to rest.</summary>
        private void RefreshControllerSelectionVisuals()
        {
            if (_navHome == null) return;
            // No pill is ringed while a dialog stands over the page area.
            string sel = ShellDialogOpen ? null : _viewModel.SelectedNavTag;
            if (sel == null || !sel.StartsWith("Pad")) sel = null;
            if (sel == _pickedControllerTag) return;
            string prev = _pickedControllerTag;
            _pickedControllerTag = sel;

            foreach (var mi in NavView.MenuItems)
            {
                if (mi is not NavigationViewItem nvi) continue;
                var t = nvi.Tag?.ToString();
                if (t == null || !t.StartsWith("Pad")) continue;
                if (t != prev && t != sel) continue;

                NavControllerItemViewModel navItem = null;
                if (_viewModel.NavControllerItems != null)
                    foreach (var n in _viewModel.NavControllerItems)
                        if (n.Tag == t) { navItem = n; break; }
                if (navItem != null) UpdateControllerNavItemContent(nvi, navItem);
            }
        }

        /// <summary>Clears the row fills of one sidebar entry (rest, selected,
        /// under the pointer, pressed), so a controller's pill and the Add
        /// Controller entry show only the outline and fill they draw
        /// themselves. The entry's template (PadNavigationViewItemTemplate
        /// in Resources/Shell.xaml) reads those fills from four resource
        /// keys, so shadowing the keys in the entry's own resources changes
        /// them for this entry alone. Home, Settings and the other plain
        /// entries never get this call and keep the row fills. What sits
        /// inside the entry looks these keys up through it and finds them
        /// clear, which is why a pill's lift reads SteelPaneHoverBrush.</summary>
        private static void SuppressBuiltInSelectionVisual(NavigationViewItem item)
        {
            var clear = System.Windows.Media.Brushes.Transparent;
            item.Resources["NavigationViewItemBackground"] = clear;
            item.Resources["NavigationViewItemBackgroundSelected"] = clear;
            item.Resources["NavigationViewItemBackgroundPointerOver"] = clear;
            item.Resources["NavigationViewItemBackgroundPressed"] = clear;
        }

        /// <summary>The Add Controller entry's card (#574): a dashed
        /// full-round outline the size of a controller's pill, with a plus
        /// sign and the words centered in it. Under the pointer the fill
        /// lifts one step, as a pill's does.</summary>
        private System.Windows.Controls.Border BuildAddControllerCard()
        {
            var plus = new System.Windows.Shapes.Path
            {
                FlowDirection = FlowDirection.LeftToRight,
                Data = (System.Windows.Media.Geometry)FindResource("PlusLineGeometry"),
                Width = 12,
                Height = 12,
                Stretch = System.Windows.Media.Stretch.Uniform,
                StrokeThickness = 1.6,
                StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
                StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            plus.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextFillColorSecondaryBrush");

            var label = new TextBlock
            {
                Text = Strings.Instance.Main_AddController,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            content.Children.Add(plus);
            content.Children.Add(label);

            // A Border cannot dash, so a Rectangle wears the dashed outline.
            var dash = new System.Windows.Shapes.Rectangle
            {
                RadiusX = 18,
                RadiusY = 18,
                StrokeThickness = 1,
                StrokeDashArray = new System.Windows.Media.DoubleCollection { 4, 3 },
                SnapsToDevicePixels = true,
            };
            dash.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "DashLineBrush");

            var grid = new Grid();
            grid.Children.Add(dash);
            grid.Children.Add(content);

            var card = new System.Windows.Controls.Border
            {
                // The pill's footprint, so the entry stacks with the
                // controllers above it. No Padding: the Rectangle fills the
                // card's bounds.
                CornerRadius = new CornerRadius(18),
                MinHeight = 36,
                Background = System.Windows.Media.Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = grid,
            };
            card.MouseEnter += (s, e) => card.SetResourceReference(
                System.Windows.Controls.Border.BackgroundProperty, "SteelPaneHoverBrush");
            card.MouseLeave += (s, e) => card.Background = System.Windows.Media.Brushes.Transparent;
            return card;
        }

        /// <summary>Handles sidebar power toggle button click.</summary>
        private void OnSidebarPowerToggle(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is System.Windows.Controls.Button btn && btn.Tag is int padIndex)
            {
                bool newState = !SettingsManager.SlotEnabled[padIndex];
                _deviceService.SetSlotEnabled(padIndex, newState);
                AfterSlotPowerChange();
            }
        }

        /// <summary>Every way of turning slots on or off ends here. Redraws
        /// both cards. The sidebar card rebuilds from its nav item. The Home
        /// card's flame reads its slot summary, which the engine's display
        /// timer refreshes, so with the engine stopped it kept the old state
        /// until the engine started (discussion #543). UpdatePadDeviceInfo
        /// refreshes the summaries after a slot is created for the same
        /// reason. The mappings of a slot that is off read nothing, so the
        /// keys and mouse they held go back to Windows here, ahead of the
        /// automatic save (InputService.CollectSuppressedInputs), and so does
        /// what its macros with no actions held. Its other macros go on
        /// running and keep their triggers.</summary>
        private void AfterSlotPowerChange()
        {
            _viewModel.RefreshNavControllerItems();
            _inputService.RefreshSlotSummaryProperties();
            _inputService.ApplyAutomaticDeviceHiding();
        }

        /// <summary>The HIDMaestro profile id to auto-map AGAINST when a slot is
        /// about to change output type.
        ///
        /// <para>The automap has profile-gated bindings: a physical mic button
        /// (SDL misc1) only lands on the virtual pad's mic mute when the target
        /// profile is a DualSense, and an Edge source's paddles and Fn pair only
        /// bind on a virtual Edge. Those gates read the profile id passed here.
        ///
        /// Every call site used to pass the slot's CURRENT id, which on a type
        /// change is the id of the type being LEFT. The OutputType setter
        /// replaces it with the new category's default, but that runs after the
        /// automap, so switching an Xbox slot to PlayStation auto-mapped every
        /// button EXCEPT mute: the gate saw an Xbox profile and skipped it,
        /// while assigning a pad to a slot that was already PlayStation mapped
        /// mute correctly (owner-reported). So a type CHANGE resolves the id the
        /// slot is about to have; re-picking the type a slot already has keeps
        /// its current profile, which may be a deliberate non-default choice
        /// such as dualsense-edge.</para></summary>
        private string ProfileIdForTypeChange(int padIndex, VirtualControllerType newType)
        {
            var pad = _viewModel?.Pads != null && padIndex >= 0 && padIndex < _viewModel.Pads.Count
                ? _viewModel.Pads[padIndex] : null;
            if (pad == null) return PadForge.Common.Input.InputManager.GetDefaultProfileId(newType);
            return pad.OutputType == newType
                ? pad.ProfileId
                : PadForge.Common.Input.InputManager.GetDefaultProfileId(newType);
        }

        /// <summary>Changes a slot's output type: the one type-change path. The
        /// type bar that a sidebar or Home card's type chip opens calls it
        /// (discussion #543). The two cards' seven tiles had their own copies,
        /// and the copies drifted. The Dashboard's never passed the slot's
        /// Extended layout, so a switch to an unlettered Extended profile such
        /// as Custom came up with no automap at all (CreateDefaultPadSetting's
        /// extended parameter). This path passes it, and keeps the Dashboard copy's
        /// explicit device-list and slot-badge refresh, which the sidebar's
        /// copy left to MoveSlotToGroupTail and the rail rebuild. Picking the
        /// type the slot already has changes nothing, where both copies re-ran
        /// the automap over the slot.</summary>
        private void ChangeSlotType(int padIndex, VirtualControllerType type)
        {
            if (padIndex < 0 || padIndex >= _viewModel.Pads.Count) return;
            var pad = _viewModel.Pads[padIndex];
            if (pad.OutputType == type) return;
            // MIDI needs its service and VR needs SteamVR, as the tiles did.
            // A hidden window's status timer reads no driver, so the reads
            // it owes come first.
            EnsureDriverStatusCurrent();
            if (type == VirtualControllerType.Midi && !_viewModel.Settings.IsMidiAvailable) return;
            if (type == VirtualControllerType.Vr && !PadForge.Common.Input.HMaestroVRController.IsAvailable()) return;
            // Per-type capacity belongs to the operation, not to each control
            // that can start it (SettingsManager.CanSlotTakeType).
            if (!SettingsManager.CanSlotTakeType(type, pi => _viewModel.Pads[pi].OutputType, padIndex))
                return;
            // Order is load-bearing (2026-07-22 automap-loss root cause):
            // ReAutoMapSlot authors the per-device legacy PadSettings, and the
            // MERGE must fold them into the slot MappingSet BEFORE OutputType
            // is set, because the setter's RebuildMappings rebuilds the grid
            // view from the set, and the save pipeline REGENERATES settings
            // from that view. With the old order (type first, merge after) the
            // view rebuilt from the pre-merge set showed every new-type target
            // as a sourceless skeleton, and the next view-driven save persisted
            // that skeleton over the merged truth and regenerated the SELECTED
            // device's PadSetting raw-less. Multi-controller Nintendo switches
            // lost their automaps exactly this way.
            SettingsManager.ReAutoMapSlot(padIndex, type, ProfileIdForTypeChange(padIndex, type),
                // The slot's layout, so an unlettered profile gets a raw
                // automap instead of the gamepad fields its surface never
                // reads. Only an Extended target reads it.
                pad.ExtendedConfig);
            SettingsService.RefreshMappingSetsFromLegacy();
            pad.OutputType = type;
            _inputService.MoveSlotToGroupTail(padIndex);
            // Stale-guard the Mappings view (PadViewModel.MappingsViewLoaded).
            // RefreshDeviceList below can re-select the slot's device and fire
            // the mapping-persisting save, and the flag keeps that save from
            // writing the pre-change view.
            pad.MappingsViewLoaded = false;
            _settingsService.MarkDirty();
            _inputService.RefreshDeviceList();
            _viewModel.Devices.RefreshSlotButtons();
            // Re-arm the grid from the merged set before returning. The stale
            // guard above only cleared on the next RefreshMappingsCore, and
            // nothing on this path promised one (RefreshDeviceList re-selects
            // only when the selection changed). Until it ran, every edit on the
            // slot's grid was skipped by the tier-1 push and never reached the
            // virtual controller (discussion #396: mappings made after a type
            // change took effect only after forging was restarted).
            InputService.RefreshMappingsToViewModel(pad);
        }

        /// <summary>
        /// Handles the sidebar delete button click for a virtual controller slot.
        /// </summary>
        private void OnSidebarDeleteSlot(object sender, RoutedEventArgs e)
        {
            e.Handled = true; // Prevent NavigationView selection change.
            if (sender is System.Windows.Controls.Button btn && btn.Tag is int slotIndex)
                DeleteSlotDeferred(slotIndex);
        }

        /// <summary>Deletes a controller, for all three places that offer
        /// it: the X on its sidebar pill, the X on its Home card and Delete
        /// in its page's More menu. Deferred to the next dispatcher pass:
        /// DeleteSlot fires DeviceAssignmentChanged, which rebuilds the
        /// sidebar's controller section and removes the entry whose button
        /// may be the one being clicked.</summary>
        private void DeleteSlotDeferred(int slotIndex)
        {
            Dispatcher.BeginInvoke(new Action(() => DeleteSlotNow(slotIndex)));
        }

        /// <summary>The delete itself, on the interface's thread and outside
        /// any click of the controller's own: the three places that offer
        /// Delete come here deferred, and an assistant's remove_controller
        /// at once (#600).</summary>
        private void DeleteSlotNow(int slotIndex)
        {
            // Leave the page of the controller being deleted.
            if (_viewModel.SelectedPadIndex == slotIndex)
                SelectNavItemByTag("Home");
            int open = _viewModel.SelectedPadIndex;

            // Capture VC-active state BEFORE the delete so the
            // bubble-down cascade in OnSlotDeleted knows whether the
            // removed slot was holding a kernel slot. If it was not,
            // the active VCs at higher positions do not need to bubble
            // down: an inactive neighbor's removal displaced none of
            // their kernel slots.
            bool hadActiveVc = _inputService.IsHmVcAt(slotIndex);
            var info = _deviceService.DeleteSlot(slotIndex);
            int moved = InputService.SlotAfterClosingUp(open);
            _inputService.OnSlotDeleted(slotIndex, info.Type, info.OldGroupPosition,
                deletedSlotHadActiveVc: hadActiveVc);
            _viewModel.Devices.RefreshSlotButtons();
            _inputService.RefreshDeviceList();
            // The controllers behind the deleted one closed up, and the open
            // page goes along with its own. Staying at the number showed
            // another controller there, or none.
            if (moved >= 0 && moved != open)
                NavigateToSlot(moved);
        }

        /// <summary>Goes to Home from the page of a controller that is not
        /// there. A profile with fewer controllers takes the last ones away,
        /// and the page of one of them stayed open behind the lit Home
        /// entry.</summary>
        private void LeavePageOfMissingController()
        {
            int open = _viewModel.SelectedPadIndex;
            if (open >= 0 && (open >= SettingsManager.SlotCreated.Length || !SettingsManager.SlotCreated[open]))
                SelectNavItemByTag("Home");
        }

        // ─────────────────────────────────────────────
        //  Sidebar card drag reordering (manual mouse capture)
        // ─────────────────────────────────────────────

        private bool _isDraggingCard;
        private bool _rebuildPendingAfterDrag;
        private int _dragSourcePadIndex;
        private int _dragSourceVisualPos;
        private int _dragDropIndex;
        private bool _dragIsSwapMode;       // true = swap with card under cursor; false = insert between cards
        private int _dragSwapTargetPadIndex = -1;
        private System.Windows.Controls.Border _dragSwapHighlight; // card currently highlighted for swap
        // The two values the drag paints over. A card's resting border is one of
        // three and its resting opacity one of three, so clearing to transparent
        // and full was right for neither, and a canceled drag rebuilds no
        // section, so the wrong value stood until something else redrew it.
        private System.Windows.Media.Brush _dragSwapHighlightPriorBrush;
        private double _cardDragSourcePriorOpacity = 1;

        /// <summary>Records the mouse-down point on a card border (per-card handler).</summary>
        private void OnCardDragStart(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var card = sender as System.Windows.Controls.Border;

            // Don't initiate drag from button clicks inside the card.
            if (e.OriginalSource is DependencyObject source && IsInsideButton(source, card))
            {
                _cardDragSource = null;
                return;
            }

            _cardDragStartPoint = e.GetPosition(null);
            _cardDragSource = card;
        }

        /// <summary>NavView-level: threshold check when idle, position tracking while dragging.</summary>
        private void OnNavViewDragMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
            {
                if (_isDraggingCard) EndCardDrag(cancel: true);
                _cardDragSource = null;
                return;
            }

            if (_isDraggingCard)
            {
                UpdateDragPosition(e.GetPosition(NavView));
                return;
            }

            if (_cardDragSource == null) return;

            Vector diff = _cardDragStartPoint - e.GetPosition(null);
            if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                BeginCardDrag();
            }
        }

        /// <summary>NavView-level: ends drag on mouse-up.</summary>
        private void OnNavViewDragEnd(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (_isDraggingCard)
            {
                EndCardDrag(cancel: false);
                e.Handled = true;
            }
            _cardDragSource = null;
        }

        /// <summary>NavView-level: cancels drag on Escape.</summary>
        private void OnNavViewDragKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (_isDraggingCard && e.Key == System.Windows.Input.Key.Escape)
            {
                EndCardDrag(cancel: true);
                e.Handled = true;
            }
        }

        private void BeginCardDrag()
        {
            if (_cardDragSource == null || _cardDragSource.Tag is not int padIndex) return;

            var cards = GetControllerCardBounds();
            if (cards.Count == 0) return;

            _dragSourcePadIndex = padIndex;
            _dragSourceVisualPos = cards.FindIndex(c => c.PadIndex == padIndex);
            if (_dragSourceVisualPos < 0) return;

            _dragAdornerLayer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(NavView);
            if (_dragAdornerLayer == null) return;

            // Snapshot the card visual before hiding.
            var snapshot = CaptureCardVisual(_cardDragSource);
            if (snapshot == null) return;

            // Compute mouse offset from card top-left so the adorner doesn't jump.
            var cardTopLeft = _cardDragSource.TranslatePoint(new Point(0, 0), NavView);
            var mousePos = System.Windows.Input.Mouse.GetPosition(NavView);
            var grabOffset = new Point(mousePos.X - cardTopLeft.X, mousePos.Y - cardTopLeft.Y);

            _dragAdorner = new CardDragAdorner(NavView, snapshot, _cardDragSource.RenderSize, grabOffset);
            _dragAdornerLayer.Add(_dragAdorner);

            var accentBrush = (System.Windows.Media.Brush)FindResource("SystemAccentColorSecondaryBrush");
            _insertionAdorner = new InsertionLineAdorner(NavView, accentBrush);
            _dragAdornerLayer.Add(_insertionAdorner);

            _cardDragSourcePriorOpacity = _cardDragSource.Opacity;
            _cardDragSource.Opacity = 0;
            _isDraggingCard = true;
            _dragDropIndex = _dragSourceVisualPos;
            System.Windows.Input.Mouse.Capture(NavView, System.Windows.Input.CaptureMode.SubTree);
        }

        private void UpdateDragPosition(Point navViewPos)
        {
            _dragAdorner?.UpdatePosition(navViewPos);

            var cards = GetControllerCardBounds();
            if (cards.Count == 0) return;

            // If cursor has moved outside the card column horizontally (e.g. dragged
            // into the main content area for cross-panel assignment), don't trigger
            // any swap/insert reordering — just clear indicators.
            {
                double colLeft = cards[0].Left;
                double colRight = cards[0].Left + cards[0].Width;
                if (navViewPos.X < colLeft - 20 || navViewPos.X > colRight + 20)
                {
                    _dragIsSwapMode = false;
                    _dragDropIndex = -1;
                    _dragSwapTargetPadIndex = -1;
                    ClearSwapHighlight();
                    _insertionAdorner?.Update(0, 0, 0, false);
                    return;
                }
            }

            // Edge zone = 25% of card height at top/bottom → insert between cards.
            // Middle zone = 50% of card height → swap with that card.
            const double edgeFraction = 0.25;

            bool isSwap = false;
            int swapCardIndex = -1;
            int dropIndex = cards.Count;

            for (int i = 0; i < cards.Count; i++)
            {
                double height = cards[i].Bottom - cards[i].Top;
                double edgeSize = height * edgeFraction;
                double topEdge = cards[i].Top + edgeSize;
                double bottomEdge = cards[i].Bottom - edgeSize;

                if (navViewPos.Y >= topEdge && navViewPos.Y <= bottomEdge)
                {
                    // Cursor is in the middle zone — swap mode.
                    if (i != _dragSourceVisualPos)
                    {
                        isSwap = true;
                        swapCardIndex = i;
                    }
                    else
                    {
                        // Source's own middle zone: pin dropIndex to the
                        // source's visual position so the insertion math
                        // resolves to "no move" instead of falling through
                        // to the default cards.Count (which would jam the
                        // card to the bottom on release).
                        dropIndex = _dragSourceVisualPos;
                    }
                    break;
                }
                else if (navViewPos.Y < topEdge)
                {
                    // Cursor is above this card's middle zone — insert before this card.
                    dropIndex = i;
                    break;
                }
                // else cursor is below this card's middle zone — continue to next card
            }

            // ── Type-group validation ──
            // Block cross-type reordering: only allow swap/insert within the same type group.
            var sourceType = _viewModel.Pads[_dragSourcePadIndex].OutputType;

            if (isSwap)
            {
                // Reject swap if target is a different type.
                if (_viewModel.Pads[cards[swapCardIndex].PadIndex].OutputType != sourceType)
                    isSwap = false;
            }

            if (!isSwap)
            {
                // Reject insertion outside the source's type group.
                if (!IsInsertionInSameTypeGroup(dropIndex, sourceType, cards))
                    dropIndex = -1;
            }

            _dragIsSwapMode = isSwap;

            if (isSwap)
            {
                // Swap mode: highlight target card, hide insertion line.
                _dragDropIndex = -1;
                _dragSwapTargetPadIndex = cards[swapCardIndex].PadIndex;
                _insertionAdorner?.Update(0, 0, 0, false);
                SetSwapHighlight(cards[swapCardIndex].PadIndex, true);
            }
            else
            {
                // Insert mode: show insertion line, clear swap highlight.
                _dragDropIndex = dropIndex;
                _dragSwapTargetPadIndex = -1;
                ClearSwapHighlight();

                bool noMove = dropIndex < 0 || dropIndex == _dragSourceVisualPos || dropIndex == _dragSourceVisualPos + 1;
                if (noMove || _insertionAdorner == null)
                {
                    _insertionAdorner?.Update(0, 0, 0, false);
                }
                else
                {
                    double lineY;
                    if (dropIndex == 0)
                        lineY = cards[0].Top - 1;
                    else if (dropIndex >= cards.Count)
                        lineY = cards[cards.Count - 1].Bottom + 1;
                    else
                        lineY = (cards[dropIndex - 1].Bottom + cards[dropIndex].Top) / 2;

                    _insertionAdorner.Update(lineY, cards[0].Left, cards[0].Width, true);
                }
            }
        }

        /// <summary>
        /// Returns true if the insertion point at <paramref name="insertionVisualPos"/>
        /// is adjacent to at least one card of the same type as <paramref name="sourceType"/>.
        /// </summary>
        private bool IsInsertionInSameTypeGroup(int insertionVisualPos, VirtualControllerType sourceType, List<CardBounds> cards)
        {
            if (insertionVisualPos < 0) return false;
            // Check the card above the insertion point.
            if (insertionVisualPos > 0)
            {
                int abovePad = cards[insertionVisualPos - 1].PadIndex;
                if (_viewModel.Pads[abovePad].OutputType == sourceType)
                    return true;
            }
            // Check the card below the insertion point.
            if (insertionVisualPos < cards.Count)
            {
                int belowPad = cards[insertionVisualPos].PadIndex;
                if (_viewModel.Pads[belowPad].OutputType == sourceType)
                    return true;
            }
            return false;
        }

        private void SetSwapHighlight(int padIndex, bool highlight)
        {
            // Clear previous highlight if it's a different card.
            if (_dragSwapHighlight != null && (_dragSwapHighlight.Tag is int prevPad) && prevPad != padIndex)
                ClearSwapHighlight();

            if (!highlight) { ClearSwapHighlight(); return; }

            // Find the card Border for this padIndex.
            foreach (var item in NavView.MenuItems)
            {
                if (item is NavigationViewItem nvi &&
                    nvi.Content is System.Windows.Controls.Border card &&
                    card.Tag is int idx && idx == padIndex)
                {
                    var accent = FindResource("SystemAccentColorSecondaryBrush") as System.Windows.Media.Brush
                              ?? System.Windows.Media.Brushes.DodgerBlue;
                    _dragSwapHighlightPriorBrush = card.BorderBrush;
                    card.BorderBrush = accent;
                    _dragSwapHighlight = card;
                    break;
                }
            }
        }

        private void ClearSwapHighlight()
        {
            if (_dragSwapHighlight == null) return;
            _dragSwapHighlight.BorderBrush = _dragSwapHighlightPriorBrush;
            _dragSwapHighlightPriorBrush = null;
            _dragSwapHighlight = null;
        }

        private void EndCardDrag(bool cancel)
        {
            System.Windows.Input.Mouse.Capture(null);
            _isDraggingCard = false;

            if (_cardDragSource != null)
                _cardDragSource.Opacity = _cardDragSourcePriorOpacity;

            ClearSwapHighlight();

            // Remove adorners.
            if (_dragAdornerLayer != null)
            {
                if (_dragAdorner != null) _dragAdornerLayer.Remove(_dragAdorner);
                if (_insertionAdorner != null) _dragAdornerLayer.Remove(_insertionAdorner);
            }
            _dragAdorner = null;
            _insertionAdorner = null;
            _dragAdornerLayer = null;

            if (!cancel)
            {
                bool handled = false;
                if (_dragIsSwapMode && _dragSwapTargetPadIndex >= 0)
                {
                    // Direct swap between two cards.
                    int srcPad = _dragSourcePadIndex;
                    int tgtPad = _dragSwapTargetPadIndex;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _inputService.SwapSlots(srcPad, tgtPad);
                        _settingsService.MarkDirty();
                    }));
                    handled = true;
                }
                else if (!_dragIsSwapMode && _dragDropIndex >= 0)
                {
                    // Insert mode: convert dropIndex to target visual position
                    // (still in GLOBAL sidebar coordinates here).
                    int targetGlobalPos;
                    if (_dragDropIndex <= _dragSourceVisualPos)
                        targetGlobalPos = _dragDropIndex;
                    else if (_dragDropIndex <= _dragSourceVisualPos + 1)
                        targetGlobalPos = _dragSourceVisualPos; // no move
                    else
                        targetGlobalPos = _dragDropIndex - 1;

                    if (targetGlobalPos != _dragSourceVisualPos)
                    {
                        // MoveSlot expects a position WITHIN the source's
                        // group's order list. Translate the global sidebar
                        // position to group-local by subtracting the count
                        // of cards in earlier groups. IsInsertionInSameTypeGroup
                        // upstream guarantees the target is in the same group
                        // as the source, so the translated position is in
                        // [0, group_size).
                        var sourceType = _viewModel.Pads[_dragSourcePadIndex].OutputType;
                        var cardsAtDrop = GetControllerCardBounds();
                        int startOfGroup = -1;
                        for (int i = 0; i < cardsAtDrop.Count; i++)
                        {
                            if (_viewModel.Pads[cardsAtDrop[i].PadIndex].OutputType == sourceType)
                            {
                                startOfGroup = i;
                                break;
                            }
                        }
                        if (startOfGroup >= 0)
                        {
                            int srcPad = _dragSourcePadIndex;
                            int tgtGroupLocalPos = targetGlobalPos - startOfGroup;
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                _inputService.MoveSlot(srcPad, tgtGroupLocalPos);
                                _settingsService.MarkDirty();
                            }));
                            handled = true;
                        }
                    }
                }

                // Cross-panel: sidebar card dropped over a Devices-page device card.
                if (!handled)
                    TryAssignDeviceFromSidebarDrop(_dragSourcePadIndex);
            }

            _cardDragSource = null;

            // Replay a rebuild that was requested while the drag was in
            // progress. The reorder above is queued (BeginInvoke), so this
            // rebuild runs first, on the order as it was, and the reorder's
            // own refresh (RefreshAfterSlotReorder, through
            // RefreshNavControllerItems) rebuilds the sidebar again once it
            // has run.
            if (_rebuildPendingAfterDrag)
            {
                _rebuildPendingAfterDrag = false;
                RebuildControllerSection();
            }
        }

        // ── Helpers ──

        private record struct CardBounds(int PadIndex, double Left, double Top, double Bottom, double Width);

        private List<CardBounds> GetControllerCardBounds()
        {
            var result = new List<CardBounds>();
            foreach (var item in NavView.MenuItems)
            {
                if (item is NavigationViewItem nvi &&
                    nvi.Content is System.Windows.Controls.Border card &&
                    card.Tag is int padIndex)
                {
                    try
                    {
                        var transform = card.TransformToVisual(NavView);
                        var topLeft = transform.Transform(new Point(0, 0));
                        result.Add(new CardBounds(padIndex, topLeft.X, topLeft.Y,
                            topLeft.Y + card.ActualHeight, card.ActualWidth));
                    }
                    catch { /* not in visual tree */ }
                }
            }
            return result;
        }

        private static System.Windows.Media.ImageSource CaptureCardVisual(System.Windows.Controls.Border card)
        {
            if (card.ActualWidth <= 0 || card.ActualHeight <= 0) return null;
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(card);
            int w = (int)Math.Ceiling(card.ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Ceiling(card.ActualHeight * dpi.DpiScaleY);
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY,
                System.Windows.Media.PixelFormats.Pbgra32);
            // Drawn through a VisualBrush at the origin. RTB.Render(card)
            // would draw the pill at its offset inside its parent, which
            // cuts the ghost.
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(
                    new System.Windows.Media.VisualBrush(card) { Stretch = System.Windows.Media.Stretch.None },
                    null, new System.Windows.Rect(0, 0, card.ActualWidth, card.ActualHeight));
            }
            rtb.Render(dv);
            return rtb;
        }

        private static bool IsInsideButton(DependencyObject source, DependencyObject boundary)
        {
            var current = source;
            while (current != null && current != boundary)
            {
                if (current is System.Windows.Controls.Button) return true;
                current = current is System.Windows.Media.Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        // ── Cross-panel drag assignment ──

        /// <summary>
        /// When a sidebar controller card is dropped over a Devices-page device card,
        /// assign that device to the controller slot.
        /// </summary>
        private void TryAssignDeviceFromSidebarDrop(int padIndex)
        {
            if (DevicesPageView.Visibility != Visibility.Visible) return;

            var screenPos = System.Windows.Forms.Control.MousePosition;
            var wpfPos = DevicesPageView.PointFromScreen(new Point(screenPos.X, screenPos.Y));

            // Hit-test the Devices page to find a device card Border.
            var hit = System.Windows.Media.VisualTreeHelper.HitTest(DevicesPageView, wpfPos);
            if (hit?.VisualHit == null) return;

            // Walk up from hit element to find a card Border whose DataContext is DeviceRowViewModel.
            DependencyObject current = hit.VisualHit;
            while (current != null)
            {
                if (current is FrameworkElement fe &&
                    fe.DataContext is ViewModels.DeviceRowViewModel device)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                        _deviceService.AssignDeviceToSlot(device.InstanceGuid, padIndex)));
                    return;
                }
                current = System.Windows.Media.VisualTreeHelper.GetParent(current);
            }
        }

        /// <summary>
        /// When Devices-page devices are dropped on a sidebar controller card,
        /// assign them to the controller slot: every device a drag of several
        /// picked rows carries (#611), or the one device.
        /// </summary>
        private void OnSidebarCardDrop(object sender, DragEventArgs e)
        {
            if (sender is not System.Windows.Controls.Border card) return;
            if (card.Tag is not int padIndex) return;

            Guid[] guids = DroppedDevices(e.Data);
            if (guids.Length > 0)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    foreach (var guid in guids)
                        _deviceService.AssignDeviceToSlot(guid, padIndex);
                }));
                e.Handled = true;
            }
        }

        /// <summary>The devices a drop carries: the list a drag of several
        /// picked rows sets (#611), else the one device every drag sets.</summary>
        internal static Guid[] DroppedDevices(IDataObject data)
        {
            if (data.GetDataPresent(Views.DevicesPage.DeviceGuidsFormat) && data.GetData(Views.DevicesPage.DeviceGuidsFormat) is Guid[] many && many.Length > 0)
                return many;
            if (data.GetDataPresent(Views.DevicesPage.DeviceGuidFormat) && data.GetData(Views.DevicesPage.DeviceGuidFormat) is Guid one)
                return new[] { one };
            return Array.Empty<Guid>();
        }

        private void OnSidebarCardDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("DeviceInstanceGuid"))
            {
                e.Effects = DragDropEffects.Link;
                e.Handled = true;

                // Highlight the card.
                if (sender is System.Windows.Controls.Border card && card.Tag is int padIndex)
                    SetSwapHighlight(padIndex, true);
            }
        }

        private void OnSidebarCardDragLeave(object sender, DragEventArgs e)
        {
            ClearSwapHighlight();
        }

        // ── Adorners ──

        /// <summary>Renders a bitmap snapshot of the dragged card following the cursor.</summary>
        private class CardDragAdorner : System.Windows.Documents.Adorner
        {
            private readonly System.Windows.Media.ImageBrush _brush;
            private readonly Size _size;
            private readonly Point _grabOffset;
            private Point _position;

            public CardDragAdorner(UIElement adornedElement, System.Windows.Media.ImageSource snapshot, Size cardSize, Point grabOffset)
                : base(adornedElement)
            {
                _brush = new System.Windows.Media.ImageBrush(snapshot);
                _size = cardSize;
                _grabOffset = grabOffset;
                IsHitTestVisible = false;
            }

            public void UpdatePosition(Point pos)
            {
                _position = pos;
                InvalidateVisual();
            }

            protected override void OnRender(System.Windows.Media.DrawingContext dc)
            {
                dc.DrawRectangle(_brush, null,
                    new Rect(
                        _position.X - _grabOffset.X,
                        _position.Y - _grabOffset.Y,
                        _size.Width, _size.Height));
            }
        }

        /// <summary>Draws a horizontal accent line at the insertion point between cards.</summary>
        private class InsertionLineAdorner : System.Windows.Documents.Adorner
        {
            private readonly System.Windows.Media.Brush _brush;
            private double _y, _x, _width;
            private bool _visible;

            public InsertionLineAdorner(UIElement adornedElement, System.Windows.Media.Brush accentBrush)
                : base(adornedElement)
            {
                _brush = accentBrush;
                IsHitTestVisible = false;
            }

            public void Update(double y, double x, double width, bool visible)
            {
                _y = y; _x = x; _width = width; _visible = visible;
                InvalidateVisual();
            }

            protected override void OnRender(System.Windows.Media.DrawingContext dc)
            {
                if (!_visible) return;
                dc.DrawRectangle(_brush, null, new Rect(_x, _y - 1, _width, 3));
            }
        }

        /// <summary>
        /// Returns true if at least one virtual controller type has remaining capacity.
        /// </summary>
        private bool HasAnyControllerTypeCapacity()
        {
            // Total active slots is the binding constraint (MaxPads = 16).
            // Per-group caps are also 16 each, so checking total is correct
            // for "Add Controller" availability.
            int total = 0;
            for (int i = 0; i < InputManager.MaxPads; i++)
                if (SettingsManager.SlotCreated[i]) total++;
            return total < InputManager.MaxPads;
        }

        /// <summary>
        /// Shows the type bar under a controller's type chip (discussion #543):
        /// the slot's type is lit, and a click on another runs ChangeSlotType.
        /// The opener takes the keyboard focus back when the bar closes, and
        /// defaults to the anchor.
        /// </summary>
        private void ShowTypeBar(UIElement anchor, PlacementMode placement, int slot, UIElement opener)
        {
            // If the bar is already open, close it instead of opening a duplicate.
            if (_typeBar != null && _typeBar.IsOpen)
            {
                _typeBar.IsOpen = false;
                _typeBar = null;
                return;
            }

            // Suppress reopening if this anchor's bar was just dismissed within
            // the same click cycle. Another anchor opens at once, so a click on a
            // second card's type chip opens that card's bar.
            if (ReferenceEquals(_typeBarClosedAnchor, anchor)
                && (DateTime.UtcNow - _typeBarClosedAt).TotalMilliseconds < 300)
                return;

            var popup = new Popup
            {
                StaysOpen = false,
                Placement = placement,
                PlacementTarget = anchor,
                AllowsTransparency = true
            };
            popup.Closed += (s, e) =>
            {
                _typeBar = null;
                _typeBarClosedAt = DateTime.UtcNow;
                _typeBarClosedAnchor = anchor;
            };
            _typeBar = popup;

            // Center the bar horizontally below the anchor when using Bottom placement.
            if (placement == PlacementMode.Bottom && anchor is FrameworkElement fe)
            {
                popup.Opened += (s, e) =>
                {
                    if (popup.Child is FrameworkElement popupContent)
                    {
                        popupContent.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                        double popupWidth = popupContent.DesiredSize.Width;
                        double anchorWidth = fe.ActualWidth;
                        popup.HorizontalOffset = (anchorWidth - popupWidth) / 2;
                    }
                };
            }

            // Separate shadow element pattern: shadow on an empty border behind,
            // content border on top without Effect (avoids corner artifacts).
            // Both are the raised steel surface, with the pill's edge (#574).
            // Resource references follow a change of theme while the bar is open.
            var container = new System.Windows.Controls.Grid { Margin = new Thickness(10) };

            var shadowBorder = new System.Windows.Controls.Border
            {
                CornerRadius = new CornerRadius(10),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 8,
                    Opacity = 0.3,
                    ShadowDepth = 2
                }
            };
            shadowBorder.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SteelRaisedBrush");
            container.Children.Add(shadowBorder);

            var border = new System.Windows.Controls.Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6),
                BorderThickness = new Thickness(1)
            };
            border.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SteelRaisedBrush");
            border.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "SteelPillLineBrush");
            container.Children.Add(border);

            // Dismiss on any click outside the bar.
            System.Windows.Input.MouseButtonEventHandler dismissHandler = (s, e) =>
            {
                if (!popup.IsOpen) return;
                if (e.OriginalSource is DependencyObject source)
                {
                    var parent = source;
                    while (parent != null)
                    {
                        if (parent == border) return;
                        // TreeWalk, not VisualTreeHelper: this fires for any
                        // click in the window while the bar is open, and
                        // OriginalSource can be an inline Run (#333).
                        parent = PadForge.Common.TreeWalk.Parent(parent);
                    }
                }
                popup.IsOpen = false;
            };
            PreviewMouseDown += dismissHandler;
            popup.Closed += (s, e) => PreviewMouseDown -= dismissHandler;

            var stack = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            AddRetypeButtons(stack, popup, slot);
            border.Child = stack;
            popup.Child = container;
            PadForge.Common.KeyboardPopup.Wire(popup, opener ?? anchor, container);
            popup.IsOpen = true;
        }

        /// <summary>Fills the type bar with one slot's choices (discussion
        /// #543). Each button is a SegmentButton, so a screen reader hears the
        /// slot's current type as the checked choice. That one is lit and only
        /// closes the bar. MIDI and VR say why they cannot be picked, in the
        /// words the tiles used.</summary>
        private void AddRetypeButtons(System.Windows.Controls.StackPanel stack, Popup popup, int padIndex)
        {
            var current = _viewModel.Pads[padIndex].OutputType;
            // The cached MIDI status the tiles read. RefreshMidiServicesStatus()
            // keeps it current on a 5 s timer while the window is shown, where
            // the live probe walks the HKLM uninstall key under both registry
            // views. The reads a hidden window owes come first.
            EnsureDriverStatusCurrent();
            bool hasMidi = _viewModel.Settings.IsMidiAvailable;
            bool hasSteamVr = PadForge.Common.Input.HMaestroVRController.IsAvailable();
            bool vrRoom = SettingsManager.CanSlotTakeType(VirtualControllerType.Vr,
                pi => _viewModel.Pads[pi].OutputType, padIndex);

            UIElement Logo(string data, bool active)
            {
                var path = new System.Windows.Shapes.Path
                {
                    FlowDirection = FlowDirection.LeftToRight,
                    Data = System.Windows.Media.Geometry.Parse(data),
                    Width = 28,
                    Height = 28,
                    Stretch = System.Windows.Media.Stretch.Uniform
                };
                path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, active ? "EmberInkBrush" : "TextFillColorPrimaryBrush");
                return path;
            }

            UIElement Glyph(string glyph, bool active)
            {
                var icon = new PadForge.Controls.GlyphText
                {
                    Text = glyph,
                    FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
                    FontSize = 28,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                icon.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, active ? "EmberInkBrush" : "TextFillColorPrimaryBrush");
                return icon;
            }

            void AddChoice(VirtualControllerType type, Func<bool, UIElement> icon, string name, string tip, bool available, string id)
            {
                bool active = type == current;
                bool offered = available || active;
                var content = icon(active);
                // An unavailable choice dims its icon.
                if (!offered) content.Opacity = 0.35;
                var choice = new PadForge.Controls.SegmentButton
                {
                    IsSelected = active,
                    Content = content,
                    Padding = new Thickness(8),
                    MinWidth = 0,
                    BorderThickness = new Thickness(0),
                    ToolTip = tip,
                    Tag = padIndex,
                    IsEnabled = offered,
                    Cursor = offered ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.No
                };
                // The reason an unavailable choice gives sits in its tooltip.
                System.Windows.Controls.ToolTipService.SetShowOnDisabled(choice, true);
                System.Windows.Automation.AutomationProperties.SetAutomationId(choice, "RetypeBtn_" + id);
                System.Windows.Automation.AutomationProperties.SetName(choice, name);
                // The lit choice wears the chip's tile, flat ember with dark
                // ink as every type chip the bar opens from (#574). The others
                // take the plain Button style, which SegmentButton reaches
                // through BaseStyle, its lift under the pointer included
                // (owner, 2026-10-30).
                if (active)
                {
                    choice.SetResourceReference(FrameworkElement.StyleProperty, "MiniTypeButtonActiveStyle");
                    choice.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "EmberBrush");
                }
                else
                    choice.Background = System.Windows.Media.Brushes.Transparent;
                choice.Click += (_, _) =>
                {
                    popup.IsOpen = false;
                    if (!active)
                        ChangeSlotType(padIndex, type);
                };
                stack.Children.Add(choice);
            }

            var text = Strings.Instance;
            AddChoice(VirtualControllerType.Xbox, a => Logo(XboxSvgPath, a),
                text.ControllerType_Xbox, text.ControllerType_Xbox, true, "Xbox");
            AddChoice(VirtualControllerType.PlayStation, a => Logo(DS4SvgPath, a),
                text.ControllerType_PlayStation, text.ControllerType_PlayStation, true, "PlayStation");
            AddChoice(VirtualControllerType.Nintendo, a => Logo(SwitchSvgPath, a),
                text.ControllerType_Nintendo, text.ControllerType_Nintendo, true, "Nintendo");
            AddChoice(VirtualControllerType.Extended, a => Logo(ExtendedSvgPath, a),
                text.ControllerType_Extended, text.ControllerType_Extended, true, "Extended");
            AddChoice(VirtualControllerType.KeyboardMouse, a => Glyph("\uE961", a),
                text.ControllerType_KeyboardMouse, text.ControllerType_KeyboardMouse, true, "KeyboardMouse");
            AddChoice(VirtualControllerType.Midi, a => Glyph("\uE8D6", a),
                text.ControllerType_MIDI, hasMidi ? text.ControllerType_MIDI : text.Main_MIDI_NotRunning,
                hasMidi, "Midi");
            AddChoice(VirtualControllerType.Vr, a => Glyph("\uF119", a),
                text.ControllerType_VR,
                !hasSteamVr ? text.Main_VR_RequiresSteamVR
                    : !vrRoom ? string.Format(text.Main_VR_Max_Format, SettingsManager.MaxVrSlots)
                    : text.ControllerType_VR,
                hasSteamVr && vrRoom, "Vr");
        }

        /// <summary>
        /// Shows the profile switcher flyout (#175 item 8) anchored at a
        /// profile pill. Mirrors ShowTypeBar's construction
        /// (raised-steel surface, separate shadow element, outside-click
        /// dismiss, live theme tracking); rows list every profile with a
        /// lit flame on the active one, and a click runs the same path as
        /// the Profiles page Load button.
        /// </summary>
        private void ShowProfileSwitcherPopup(UIElement anchor, PlacementMode placement = PlacementMode.Bottom)
        {
            // If the popup is already open, close it instead of opening a duplicate.
            if (_profileSwitcherPopup != null && _profileSwitcherPopup.IsOpen)
            {
                _profileSwitcherPopup.IsOpen = false;
                _profileSwitcherPopup = null;
                return;
            }

            // Suppress reopening if the popup was just dismissed within the same click cycle.
            if ((DateTime.UtcNow - _profilePopupClosedAt).TotalMilliseconds < 300)
                return;

            var popup = new Popup
            {
                StaysOpen = false,
                Placement = placement,
                PlacementTarget = anchor,
                AllowsTransparency = true
            };
            popup.Closed += (s, e) =>
            {
                _profileSwitcherPopup = null;
                _profilePopupClosedAt = DateTime.UtcNow;
            };
            _profileSwitcherPopup = popup;

            // Separate shadow element pattern: shadow on empty border behind,
            // content border on top without Effect (avoids corner artifacts).
            var container = new System.Windows.Controls.Grid { Margin = new Thickness(10) };

            var shadowBorder = new System.Windows.Controls.Border
            {
                CornerRadius = new CornerRadius(10),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 8,
                    Opacity = 0.3,
                    ShadowDepth = 2
                }
            };
            container.Children.Add(shadowBorder);

            var border = new System.Windows.Controls.Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6),
                // 1px stroke (#175): flyouts carry the same edge as cards.
                BorderThickness = new Thickness(1)
            };
            // The type bar's own surface, edge and corner, each by reference,
            // so the two flyouts of the shell match and both follow a theme
            // switch while open.
            shadowBorder.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SteelRaisedBrush");
            border.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SteelRaisedBrush");
            border.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "SteelPillLineBrush");
            container.Children.Add(border);

            // Dismiss on any click outside the popup content.
            System.Windows.Input.MouseButtonEventHandler dismissHandler = (s, e) =>
            {
                if (!popup.IsOpen) return;
                if (e.OriginalSource is DependencyObject source)
                {
                    var parent = source;
                    while (parent != null)
                    {
                        if (parent == border) return;
                        // TreeWalk, not VisualTreeHelper: this fires for any
                        // click in the window while the popup is open, and
                        // OriginalSource can be an inline Run (#333).
                        parent = PadForge.Common.TreeWalk.Parent(parent);
                    }
                }
                popup.IsOpen = false;
            };
            PreviewMouseDown += dismissHandler;
            popup.Closed += (s, e) => PreviewMouseDown -= dismissHandler;


            var stack = new System.Windows.Controls.StackPanel();

            // One row per profile (ProfileItems already includes the Default
            // entry). Flame grammar matches the Profiles page cards: lit
            // ember on the active row, cold outline on the rest.
            foreach (var item in _viewModel.Settings.ProfileItems)
            {
                var flame = new System.Windows.Shapes.Path
                {
                    FlowDirection = FlowDirection.LeftToRight,
                    Data = TryFindResource("FlameOuterGeometry") as System.Windows.Media.Geometry,
                    Width = 11,
                    Height = 13,
                    Stretch = System.Windows.Media.Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                if (item.IsActive)
                {
                    flame.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "EmberBrush");
                }
                else
                {
                    flame.Fill = System.Windows.Media.Brushes.Transparent;
                    flame.StrokeThickness = 1.1;
                    flame.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextFillColorTertiaryBrush");
                }

                // Body face set on the text itself (#175 font sweep): a
                // code-built Popup sits outside the window's tree, so the
                // window-level BodyFontFamily never inherits into it. By
                // resource reference, so it follows a change of face (#590).
                var name = PadForge.Common.TextFaces.Body(new System.Windows.Controls.TextBlock
                {
                    Text = item.Name,
                    MaxWidth = 240,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = item.Name,
                    VerticalAlignment = VerticalAlignment.Center
                });
                name.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                    item.IsActive ? "EmberHotBrush" : "TextFillColorPrimaryBrush");

                var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                row.Children.Add(flame);
                row.Children.Add(name);

                var rowBtn = new System.Windows.Controls.Button
                {
                    Content = row,
                    Background = System.Windows.Media.Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(8, 6, 8, 6),
                    MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(rowBtn,
                    "SwitchProfileBtn_" + (item.IsDefault ? "Default" : item.Id));
                var captured = item;
                rowBtn.Click += (s, e) =>
                {
                    popup.IsOpen = false;
                    ActivateProfileFromSwitcher(captured);
                };
                stack.Children.Add(rowBtn);
            }

            // Long profile lists scroll instead of running off-screen.
            // Visible bar per the app scrollbar canon (ComboBox dropdowns
            // keep theirs visible too).
            var scroller = new System.Windows.Controls.ScrollViewer
            {
                Content = stack,
                MaxHeight = 320,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Visible
            };
            border.Child = scroller;
            popup.Child = container;
            PadForge.Common.KeyboardPopup.Wire(popup, anchor, container);
            popup.IsOpen = true;
        }

        /// <summary>
        /// Applies a profile chosen in the switcher flyout: the same path
        /// as the Profiles page Load button (OnLoadProfile / OnRevertToDefault).
        /// All four manual paths, this one, those two, and the controller
        /// shortcut in InputService.UiTimer_Tick, note the manual override so
        /// auto-switching will not immediately fight the choice, and release
        /// any external hold a script placed.
        /// </summary>
        private void ActivateProfileFromSwitcher(ViewModels.ProfileListItem item)
        {
            if (item == null || item.IsActive) return;

            // Mirror of the shortcut manual path: record the override
            // BEFORE the switch, with the pre-switch active id.
            _inputService.NoteManualProfileSwitch();

            if (item.IsDefault)
            {
                OnRevertToDefault(this, EventArgs.Empty);
                return;
            }

            _inputService.LoadProfile(item.Id);
            var profile = SettingsManager.Profiles.Find(p => p.Id == item.Id);
            if (profile != null)
            {
                _viewModel.Settings.ActiveProfileInfo = profile.Name;
                _viewModel.StatusText = string.Format(Strings.Instance.Status_ProfileLoaded_Format, profile.Name);
            }
            _settingsService.MarkDirty();
        }

        /// <summary>
        /// Programmatically navigates to a controller slot page (e.g., "Pad1").
        /// </summary>
        private void NavigateToSlot(int slotIndex)
        {
            SelectNavItemByTag($"Pad{slotIndex + 1}");
        }

        /// <summary>The Overlays page's link to Macros &amp; Menus (#574): the
        /// first controller in the sidebar, on that section with the menus
        /// showing. With no controller, Home, where one is added.</summary>
        private void OpenFirstControllerMenus()
        {
            var first = _viewModel.NavControllerItems.FirstOrDefault();
            if (first == null)
            {
                SelectNavItemByTag("Home");
                return;
            }
            if (first.PadIndex >= 0 && first.PadIndex < _viewModel.Pads.Count)
                _viewModel.Pads[first.PadIndex].SelectedConfigTab = PadViewModel.MenusTabIndex;
            NavigateToSlot(first.PadIndex);
            // The link leaves the page with the Overlays page. From the
            // keyboard the focus goes into the section it opened.
            if (PadPage.KeyboardWasLast()) PadPageView.TakeSectionFocus();
        }

        // While Add a Controller is open no sidebar entry is drawn as the
        // current one, as its board draws the sidebar. Search's board draws
        // it the same.
        private bool _addControllerOpen;
        private bool _searchOpen;

        /// <summary>Whether a dialog stands over the page area.</summary>
        private bool ShellDialogOpen => _addControllerOpen || _searchOpen;

        private PadForge.Search.SearchService _searchService;
        private SearchViewModel _searchVm;
        private PadForge.Search.SearchNavigator _searchNavigator;

        /// <summary>The page Search reads for each of its sources.</summary>
        private FrameworkElement SearchPageOf(PadForge.Search.SearchPage page) => page switch
        {
            PadForge.Search.SearchPage.Pad => PadPageView,
            PadForge.Search.SearchPage.Settings => SettingsPageView,
            PadForge.Search.SearchPage.Extras => ExtrasPageView,
            PadForge.Search.SearchPage.Devices => DevicesPageView,
            PadForge.Search.SearchPage.Profiles => ProfilesPageView,
            _ => null,
        };

        /// <summary>Makes Search's service, view model and navigator, and
        /// wires the title bar's box, Ctrl+K and the dialog. The index is
        /// built once the window has loaded and is idle.</summary>
        private void WireSearch()
        {
            _searchService = new PadForge.Search.SearchService(_viewModel, SearchPageOf, BindPadPage);
            // A result's place, a Settings group and another controller's
            // value are read as text when Search opens. A change of language
            // while Search is open reads them again before the query runs
            // again.
            _searchVm = new SearchViewModel(_searchService.Query, () =>
            {
                if (!_searchOpen) return;
                _searchService.RefreshAvailability(otherControllers: false);
                ReadOtherControllersLater();
            });
            _searchNavigator = new PadForge.Search.SearchNavigator(_searchService, SearchPageOf, _viewModel,
                tag => SelectNavItemByTag(tag), NavigateToSlot, () => OpenAddController(Guid.Empty, TitleSearchBox));
            SearchPanelView.DataContext = _searchVm;
            _searchVm.OpenRequested += (s, result) =>
            {
                CloseSearch(returnFocus: false, restoreNav: true);
                _searchNavigator.Open(result);
            };
            _searchVm.CloseRequested += (s, e) => CloseSearch(returnFocus: true, restoreNav: true);
            SearchHost.CloseRequested += (s, e) => CloseSearch(returnFocus: true, restoreNav: true);
            SearchHost.SizeChanged += (s, e) => SearchPanelView.FitTo(SearchHost.ActualHeight);
            // Until the index is built Search answers with pages, controllers,
            // devices, profiles and the documentation. Settings and actions
            // join an open Search the moment it is.
            _searchService.IndexBuilt += (s, e) =>
            {
                if (!_searchOpen) return;
                _searchService.RefreshAvailability(otherControllers: false);
                _searchVm.Run(keepSelection: true);
                ReadOtherControllersLater();
            };
            TitleSearchBox.Click += (s, e) => OpenSearch();
            PreviewKeyDown += Window_SearchKey;
            PreviewMouseDown += Window_SearchOutsidePress;
            Loaded += (s, e) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(() => _searchService.BuildIndex(Dispatcher)));
            ShowSearchShortcut();
            Strings.CultureChanged += ShowSearchShortcut;
        }

        /// <summary>The title bar box's key label and its shortcut, in the
        /// language's own Ctrl.</summary>
        private void ShowSearchShortcut()
        {
            TitleSearchShortcut.Text = Strings.Instance.Key_Control + " K";
            System.Windows.Automation.AutomationProperties.SetAcceleratorKey(TitleSearchBox, Strings.Instance.Key_Control + "+K");
        }

        /// <summary>Ctrl+K opens Search from anywhere in the window. While it
        /// is open the panel's own handler selects the query's words.</summary>
        private void Window_SearchKey(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.K || System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control) return;
            if (_searchOpen) return;
            OpenSearch();
            e.Handled = true;
        }

        /// <summary>A press outside Search's dialog, on the sidebar or the
        /// title bar, closes it and goes on to what was pressed. A press on
        /// the title bar's box keeps it open, and the box's click puts the
        /// focus back in the query. The dialog's own ground closes it
        /// itself.</summary>
        private void Window_SearchOutsidePress(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!_searchOpen || e.OriginalSource is not DependencyObject source) return;
            for (var at = source; at != null; at = PadForge.Common.TreeWalk.Parent(at))
                if (at == SearchHost || at == TitleSearchBox) return;
            CloseSearch(returnFocus: false, restoreNav: true);
        }

        /// <summary>Opens Search (#574), from the title bar's box or Ctrl+K.
        /// Refused while an input is being recorded and while an overlay
        /// covers the window. The controller page is bound to a made slot
        /// first when it is not, so its settings can be found. Which entries
        /// show is read now, and the last query of the session runs
        /// again.</summary>
        internal void OpenSearch()
        {
            if (_recorderService?.IsRecording == true) return;
            if (DriverOverlay.Visibility == Visibility.Visible || ShutdownOverlay.Visibility == Visibility.Visible
                || StartupOverlay.Visibility == Visibility.Visible)
                return;
            if (_searchOpen)
            {
                SearchPanelView.FocusQuery();
                return;
            }
            CloseAddController(returnFocus: false, restoreNav: true);
            CloseTypeBar();
            if (PadPageView.DataContext is not PadViewModel bound || bound.PadIndex < 0 || bound.PadIndex >= InputManager.MaxPads
                || !SettingsManager.SlotCreated[bound.PadIndex])
            {
                foreach (var navItem in _viewModel.NavControllerItems)
                {
                    if (navItem.PadIndex < 0 || navItem.PadIndex >= _viewModel.Pads.Count || !SettingsManager.SlotCreated[navItem.PadIndex]) continue;
                    BindPadPage(_viewModel.Pads[navItem.PadIndex]);
                    break;
                }
            }
            // The bound controller and the other pages are read now, and the
            // other controllers once Search has drawn.
            _searchService.RefreshAvailability(otherControllers: false);
            _searchVm.Run();
            SearchHost.Open(System.Windows.Input.Keyboard.FocusedElement);
            _searchOpen = true;
            ReadOtherControllersLater();
            SetNavActiveByTag(null);
            RefreshControllerSelectionVisuals();
            SetPagesTabStop(false);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
            {
                SearchPanelView.FitTo(SearchHost.ActualHeight);
                SearchPanelView.FocusQuery();
            }));
        }

        /// <summary>Reads the other controllers once Search has drawn, unless
        /// it has closed by then, and runs the query again on the answers,
        /// keeping the picked result.</summary>
        private void ReadOtherControllersLater()
            => _searchService.ReadOtherControllersLater(Dispatcher, () => _searchOpen, () => _searchVm.Run(keepSelection: true));

        /// <summary>Closes Search. A result that opens takes the focus to
        /// its place, so only Escape, the Esc key label and the ground give
        /// it back to where it was.</summary>
        private void CloseSearch(bool returnFocus, bool restoreNav)
        {
            if (!_searchOpen) return;
            SearchHost.Close(returnFocus);
            _searchOpen = false;
            SetPagesTabStop(true);
            if (restoreNav) SetNavActiveByTag(_viewModel.SelectedNavTag);
            RefreshControllerSelectionVisuals();
        }

        /// <summary>Opens Add a Controller (#574). <paramref name="device"/> is
        /// the device the new controller takes, or Empty to offer the connected
        /// game controllers no controller uses. <paramref name="opener"/> takes
        /// the focus back when it closes.</summary>
        internal void OpenAddController(Guid device, IInputElement opener)
        {
            CloseTypeBar();
            CloseSearch(returnFocus: false, restoreNav: true);
            if (AddControllerHost.IsOpen) return;
            AddControllerView.DataContext = BuildAddController(device);
            AddControllerHost.Open(opener);
            _addControllerOpen = true;
            SetNavActiveByTag(null);
            RefreshControllerSelectionVisuals();
            SetPagesTabStop(false);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
                new Action(AddControllerView.FocusFirstChoice));
        }

        /// <summary>Closes Add a Controller. A close that navigates leaves the
        /// sidebar to the navigation. The X and Escape give it back its
        /// current entry.</summary>
        private void CloseAddController(bool returnFocus, bool restoreNav)
        {
            if (!AddControllerHost.IsOpen) return;
            AddControllerHost.Close(returnFocus);
            _addControllerOpen = false;
            SetPagesTabStop(true);
            if (restoreNav) SetNavActiveByTag(_viewModel.SelectedNavTag);
            RefreshControllerSelectionVisuals();
            AddControllerView.DataContext = null;
        }

        /// <summary>Makes a controller of <paramref name="type"/>, driven by
        /// <paramref name="device"/> when it is not Empty, and opens its page:
        /// what the popup's buttons did, for Add a Controller and for Home's
        /// first page. The close gives the sidebar back its current entry, so
        /// a create that fails leaves it as it was, and the new controller's
        /// page then takes it. A tile pressed from the keyboard hides the
        /// control that had the focus, so the page takes the focus.</summary>
        private void CreateController(VirtualControllerType type, Guid device)
        {
            bool fromKeyboard = PadPage.KeyboardWasLast();
            CloseAddController(returnFocus: false, restoreNav: true);
            int newSlot = _deviceService.CreateSlot(type);
            if (newSlot < 0) return;
            if (device != Guid.Empty)
            {
                _deviceService.AssignDeviceToSlot(device, newSlot);
                _inputService.ReEvaluateHomeOffer();
            }
            int nav = FindLastSlotOfType(type);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                NavigateToSlot(nav >= 0 ? nav : newSlot);
                if (fromKeyboard) PadPageView.TakeFocus();
            }));
        }

        /// <summary>What Add a Controller shows: the device given, or every
        /// unused game controller, and the seven types counted as the popup
        /// counted them.</summary>
        private AddControllerViewModel BuildAddController(Guid device)
        {
            var guids = device != Guid.Empty ? new List<Guid> { device } : _inputService.UnusedGameControllers();
            var choices = new List<DrivenByChoice>();
            foreach (var guid in guids)
            {
                var row = _viewModel.Devices.FindByGuid(guid);
                var ud = SettingsManager.FindDeviceByInstanceGuid(guid);
                string name = (ud != null ? InputService.LocalizedDeviceName(ud) ?? ud.ResolvedName : null) ?? row?.DeviceName;
                choices.Add(DrivenByChoice.For(guid, name, row?.IsBluetoothLink == true,
                    row?.HasBattery == true ? row.BatteryText : null, choices.Count, row?.BatteryGlyph));
            }
            var counts = new Dictionary<VirtualControllerType, int>();
            int total = 0;
            for (int i = 0; i < InputManager.MaxPads; i++)
            {
                if (!SettingsManager.SlotCreated[i]) continue;
                total++;
                var type = _viewModel.Pads[i].OutputType;
                counts[type] = counts.TryGetValue(type, out int n) ? n + 1 : 1;
            }
            // MIDI's tile gives the Settings card's reason (S1-5): the
            // service, a driver, or the runtime's uninstaller.
            return AddControllerViewModel.Build(choices, t => counts.TryGetValue(t, out int c) ? c : 0, total,
                _viewModel.Settings.IsMidiAvailable, PadForge.Common.Input.HMaestroVRController.IsAvailable(),
                _viewModel.Settings.IsMidiAvailable ? null : _viewModel.Settings.MidiServicesDetailText);
        }

        /// <summary>Takes the pages out of the Tab order while a dialog stands
        /// over them, and puts them back after. They stay drawn under its
        /// ground rather than collapsed: a collapsed controller page unloads
        /// its views, and loading them again is slow.</summary>
        private void SetPagesTabStop(bool on)
        {
            foreach (var page in new FrameworkElement[] { HomePageView, PadPageView, DevicesPageView, ExtrasPageView,
                         SettingsPageView, ProfilesPageView, AboutPageView })
            {
                if (on) page.ClearValue(System.Windows.Input.KeyboardNavigation.TabNavigationProperty);
                else System.Windows.Input.KeyboardNavigation.SetTabNavigation(page, System.Windows.Input.KeyboardNavigationMode.None);
            }
        }

        /// <summary>
        /// Returns the slot at the TAIL of the type's group order list, or -1
        /// if none. Used after CreateSlot to navigate to the newly added slot,
        /// which CreateSlot appends to that order list.
        ///
        /// <para>Pad INDEX order is not group order: CreateSlot reuses the
        /// first free pad index, so after a middle-slot delete the new slot's
        /// index is lower than its same-type siblings. Scanning indices then
        /// returned a pre-existing slot and the Add-Controller handlers
        /// navigated the user to someone else's config (round 34).</para>
        /// </summary>
        private int FindLastSlotOfType(VirtualControllerType type)
        {
            var order = SettingsManager.SlotOrders.GetOrderFor(type);
            for (int p = order.Count - 1; p >= 0; p--)
            {
                int pad = order[p];
                if (pad >= 0 && pad < InputManager.MaxPads
                    && SettingsManager.SlotCreated[pad]
                    && _viewModel.Pads[pad].OutputType == type)
                    return pad;
            }
            // Types with no order list (MIDI / KeyboardMouse) keep the old
            // index scan: they have no group-order concept to be wrong about.
            int last = -1;
            for (int i = 0; i < InputManager.MaxPads; i++)
                if (SettingsManager.SlotCreated[i] && _viewModel.Pads[i].OutputType == type)
                    last = i;
            return last;
        }

        /// <summary>
        /// Selects a NavigationViewItem by its Tag string.
        /// </summary>
        /// <returns>True when an item carried <paramref name="tag"/>. A caller
        /// with a fallback asks for it on false rather than re-implementing
        /// the search, which is how the rail ended up with hand-rolled copies
        /// that set an item active without clearing the others.</returns>
        private bool SelectNavItemByTag(string tag)
        {
            bool found = SetNavActiveByTag(tag);

            // Navigate content (WPF UI doesn't reliably fire SelectionChanged).
            NavigateToTag(tag);
            return found;
        }

        /// <summary>The styling half of <see cref="SelectNavItemByTag"/>:
        /// makes exactly one rail item wear the active bar, and navigates
        /// nowhere. Split out for the rail rebuild, which restores the
        /// previous item's styling without wanting a fresh navigation and
        /// its page-swap side effects.</summary>
        private bool SetNavActiveByTag(string tag)
            => ApplyNavActive(NavView.MenuItems, NavView.FooterMenuItems, tag);

        /// <summary>
        /// Makes exactly one rail item across BOTH collections wear the
        /// active bar.
        ///
        /// <para>Both collections is the whole point. Settings and About
        /// live in FooterMenuItems, so a sweep over MenuItems alone clears
        /// nothing in the footer and leaves a footer item lit beside the
        /// newly activated one, which is the two-orange-bars report in
        /// discussion #340.</para>
        ///
        /// <para>Static and collection-agnostic so the rule is testable
        /// without standing up the window.</para>
        /// </summary>
        /// <returns>True when some item carried <paramref name="tag"/>.
        /// False leaves NOTHING active, which is why the rail rebuild asks
        /// again with its fallback rather than trusting one call.</returns>
        internal static bool ApplyNavActive(
            System.Collections.IEnumerable menuItems,
            System.Collections.IEnumerable footerItems,
            string tag)
        {
            foreach (var mi in menuItems)
                if (mi is NavigationViewItem other) other.IsActive = false;
            foreach (var mi in footerItems)
                if (mi is NavigationViewItem other) other.IsActive = false;

            // A null or empty tag matches NOTHING. Without this an item
            // carrying no Tag compares equal to it (both sides null) and
            // would light up, which is the opposite of "nothing is
            // selected". The clear above still runs, so the rail ends
            // honestly dark and a caller with a fallback asks again.
            if (string.IsNullOrEmpty(tag)) return false;

            foreach (var mi in menuItems)
            {
                if (mi is NavigationViewItem nvi && nvi.Tag?.ToString() == tag)
                {
                    nvi.IsActive = true;
                    return true;
                }
            }
            foreach (var mi in footerItems)
            {
                if (mi is NavigationViewItem nvi && nvi.Tag?.ToString() == tag)
                {
                    nvi.IsActive = true;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Handles clicks on non-selectable NavigationView items (e.g. "Add Controller").
        /// SelectsOnInvoked=false prevents the blue indicator from moving to these items,
        /// but ItemInvoked still fires, and re-sends the current page's tag.
        /// </summary>
        private void NavView_ItemInvoked(NavigationView sender,
            RoutedEventArgs args)
        {
            // Add a Controller and every page open through ActivateNavItem,
            // which a click (the constructor's PreviewMouseLeftButtonUp
            // handler walks up the tree to the item), a key press and UI
            // Automation's Invoke all reach. A check here once cast
            // args.OriginalSource to NavigationViewItem, and for ItemInvoked
            // that source is the inner content element, never the item, so it
            // could not fire.

            // Fallback navigation: if SelectionChanged didn't fire, handle it here.
            if (sender.SelectedItem is NavigationViewItem selected)
            {
                var tag = selected.Tag?.ToString() ?? "Home";
                if (!_rebuildingControllerSection)
                    NavigateToTag(tag);
            }
        }

        private void CloseTypeBar()
        {
            if (_typeBar != null && _typeBar.IsOpen)
            {
                _typeBar.IsOpen = false;
                _typeBar = null;
            }
        }

        /// <summary>Announces the message line's text, a polite live region.
        /// The line shows messages, which can repeat, so each one is announced
        /// as it is set, on the conditions every live line shares
        /// (LiveText.Announce).</summary>
        private void AnnounceStatus() => PadForge.Common.LiveText.Announce(StatusMessageText);

        private void BrandingBar_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ChangedButton == System.Windows.Input.MouseButton.Left)
                DragMove();
        }

        private bool _isFullScreen;
        private IntPtr _nativeTooltip;

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
            int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private struct TOOLINFO
        {
            public int cbSize;
            public int uFlags;
            public IntPtr hwnd;
            public IntPtr uId;
            public RECT rect;
            public IntPtr hinst;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPTStr)]
            public string lpszText;
            public IntPtr lParam;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct RECT { public int left, top, right, bottom; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public int message;
            public IntPtr wParam;
            public IntPtr lParam;
            public int time;
            public int pt_x;
            public int pt_y;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetMessageTime();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetCursorPos(out System.Drawing.Point lpPoint);


        /// <summary>Publishes whether the window can render anything, which is
        /// what every display-lane rate gate actually wants to know. Minimized
        /// and hidden both mean no, and minimize to tray produces the hidden
        /// case without ever changing WindowState.</summary>
        private void UpdateWindowRenderability()
        {
            PadForge.Common.AmbientMotionProbe.Instance.ApplyWindowState(
                WindowState == WindowState.Minimized, IsVisible, IsActive);
        }

        // ── HID arrival hook, so the cloak does not wait on SDL ──
        //
        // HidHide blocks by an EXACT device-instance-path string compare of
        // whatever is being opened (HidHide Logic.c:634, no wildcards and no
        // container resolution), and Bluetooth mints a NEW path on every
        // reconnect. Fourteen dead PID_0CE6 paths had accumulated on the
        // owner's machine, one live. So a path can never be blacklisted in
        // advance, and the only thing that matters is how fast we react once
        // it appears.
        //
        // The cloak was once applied from the SDL device-change handler,
        // which runs only after SDL_UpdateJoysticks (the call that surfaces a
        // new device) has run on the UI pump's tick. That left a window on
        // every reconnect in which Windows and any running game can
        // enumerate the pad before it is hidden, which is the intermittent
        // "sees it briefly through the cloak" reported 2026-08-15.
        //
        // Windows already tells us sooner. WM_DEVICECHANGE for the HID
        // interface class arrives at PnP time, so the cloak is applied off
        // that instead and no longer inherits SDL's cadence.
        private IntPtr _hidNotify = IntPtr.Zero;
        private IntPtr _comPortNotify = IntPtr.Zero;
        private IntPtr _radioNotify = IntPtr.Zero;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;

        /// <summary>A serial port's arrival and removal, for the lighting
        /// families that talk through one (IOwnLookFamily).</summary>
        private static readonly Guid GUID_DEVINTERFACE_COMPORT =
            new("86E0D1E0-8089-11D0-9CE4-08003E301F73");
        private const int DBT_DEVTYP_DEVICEINTERFACE = 0x00000005;
        private const int DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;
        private static readonly Guid GUID_DEVINTERFACE_HID =
            new("4D1E55B2-F16F-11CF-88CB-001111000030");

        [System.Runtime.InteropServices.StructLayout(
            System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size;
            public int dbcc_devicetype;
            public int dbcc_reserved;
            public Guid dbcc_classguid;
            public short dbcc_name;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern IntPtr RegisterDeviceNotification(
            IntPtr recipient, IntPtr notificationFilter, int flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool UnregisterDeviceNotification(IntPtr handle);

        /// <summary>Subscribes to HID-class device arrival so the cloak is
        /// applied at PnP time rather than on SDL's next enumeration.</summary>
        private void SetupHidArrivalHook()
        {
            // Starting minimized to tray, the window has no HWND yet and
            // PresentationSource.FromVisual answers null, which skipped the
            // registration silently for the whole session: the cloak then
            // fell back to SDL's 500 ms notice, the exact lag this hook
            // exists to beat. Force the handle instead; a WPF window keeps
            // its HWND across Hide/Show, so the registration holds.
            var handle = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
            var source = System.Windows.Interop.HwndSource.FromHwnd(handle);
            if (source == null) return;

            var filter = new DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
                dbcc_classguid = GUID_DEVINTERFACE_HID,
            };
            filter.dbcc_size = System.Runtime.InteropServices.Marshal.SizeOf(filter);

            IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(filter.dbcc_size);
            try
            {
                System.Runtime.InteropServices.Marshal.StructureToPtr(filter, buffer, false);
                _hidNotify = RegisterDeviceNotification(
                    source.Handle, buffer, DEVICE_NOTIFY_WINDOW_HANDLE);
                filter.dbcc_classguid = GUID_DEVINTERFACE_COMPORT;
                System.Runtime.InteropServices.Marshal.StructureToPtr(filter, buffer, false);
                _comPortNotify = RegisterDeviceNotification(
                    source.Handle, buffer, DEVICE_NOTIFY_WINDOW_HANDLE);
                // A Bluetooth radio's arrival, for the PSM patch watch (#602).
                filter.dbcc_classguid = Ds3DriverInstaller.RadioInterface;
                System.Runtime.InteropServices.Marshal.StructureToPtr(filter, buffer, false);
                _radioNotify = RegisterDeviceNotification(
                    source.Handle, buffer, DEVICE_NOTIFY_WINDOW_HANDLE);
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
            }

            // The hook goes in whether or not the class registrations took:
            // Windows sends DBT_DEVNODES_CHANGED to every top-level window, so
            // DeviceChanges still counts a node that came or went without them.
            source.AddHook(OnDeviceChangeMessage);
            source.AddHook(OnQueryEndSession);
        }

        /// <summary>Set in WM_QUERYENDSESSION's lParam when the app is being
        /// asked to close so an install or update can proceed, rather than
        /// because Windows is shutting down.</summary>
        private const int ENDSESSION_CLOSEAPP = 0x00000001;
        private const int WM_QUERYENDSESSION = 0x0011;

        /// <summary>
        /// Refuses Restart Manager's request to close PadForge, and nothing
        /// else.
        ///
        /// <para>An installer that finds its files held by a running process
        /// asks Restart Manager to close that process, and RM asks GUI apps by
        /// sending WM_QUERYENDSESSION with ENDSESSION_CLOSEAPP. Removing
        /// Windows MIDI Services did exactly this: RM closed PadForge to reach
        /// the SDK dlls, and the app vanished mid-click with no crash.log and
        /// no managed fault, because it never crashed. The Application event
        /// log recorded RM shutting it down at the moment of each uninstall.</para>
        ///
        /// <para>Releasing the dlls first is not a fix available here. The MIDI
        /// SDK's runtime is WinRT-activated, and an activated WinRT dll stays
        /// mapped for the life of the process no matter what the bootstrapper's
        /// Dispose does. Refusing the request is the part PadForge controls,
        /// and it makes the installer schedule the held files for removal
        /// instead of taking the app down to get at them.</para>
        ///
        /// <para>ENDSESSION_CLOSEAPP is the whole guard. A real logoff, restart
        /// or shutdown does not set it, falls straight through, and closes
        /// PadForge normally. Refusing those would wedge the machine.</para>
        /// </summary>
        private IntPtr OnQueryEndSession(
            IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_QUERYENDSESSION && ((long)lParam & ENDSESSION_CLOSEAPP) != 0)
            {
                handled = true;
                return IntPtr.Zero;   // FALSE: this app declines to be closed.
            }
            return IntPtr.Zero;
        }

        private IntPtr OnDeviceChangeMessage(
            IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Every device change, whatever its kind, for the threads that
            // look for a device only when one changed (DeviceChanges).
            if (msg == WM_DEVICECHANGE) PadForge.Common.Input.DeviceChanges.Changed();
            // Arrival only. Removal cannot un-hide anything, and the blacklist
            // keeps stale entries harmlessly: they name paths that no longer
            // resolve. Re-applying is idempotent, SyncManagedDevices writes
            // only the diff, so a burst of arrivals costs one registry write.
            if (msg == WM_DEVICECHANGE && (int)wParam == DBT_DEVICEARRIVAL)
            {
                try { _inputService?.ApplyAutomaticDeviceHiding(); }
                catch { /* a notification must never take the window down */ }
            }
            // An arrival is how a device lit on its own is found when it has
            // no row to announce it, a light strip or a headset (#494): the
            // peripheral host walks the present HID collections again. A
            // removal asks too: a device with no row that sends nothing while
            // its color holds would otherwise stay on its dead handle until
            // the next periodic walk. The ask does no more there than set a
            // flag and wake the host's link thread.
            if (msg == WM_DEVICECHANGE && (int)wParam is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE)
            {
                try { _inputService?.RequestPeripheralRescan(); }
                catch { }
            }
            // A Bluetooth radio that arrives after launch is watched for
            // BthPS3's refusals from its arrival (#602). Two fields of the
            // notice tell it from every other arrival.
            if (msg == WM_DEVICECHANGE && PsmAutoDisableWatch.IsRadioArrival(wParam, lParam))
            {
                try { Ds3PairingService.OnBluetoothRadioArrived(); }
                catch { }
            }
            return IntPtr.Zero;
        }

        private void SetupNativeTooltip()
        {
            var source = System.Windows.PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
            if (source == null) return;

            const int WS_POPUP = unchecked((int)0x80000000);
            const int TTS_ALWAYSTIP = 0x01;
            const int TTS_NOPREFIX = 0x02;
            const int WS_EX_TOPMOST = 0x08;

            _nativeTooltip = CreateWindowEx(WS_EX_TOPMOST, "tooltips_class32", "",
                WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX,
                0, 0, 0, 0, source.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            if (_nativeTooltip == IntPtr.Zero) return;

            // Add a non-tracking tool with the button's client rect.
            AddNativeTooltipTool(source.Handle);

            // The tool's hit rect is BAKED at registration, and the title-bar
            // button moves with the window's right edge, so a single
            // registration went stale on the first resize: the relayed
            // WM_MOUSEMOVE carries current coordinates that no longer fall
            // inside the recorded rect, and the tooltip stopped appearing
            // (round 34). Re-register on geometry and DPI changes.
            // AddNativeTooltipTool already sends TTM_DELTOOL before
            // TTM_ADDTOOL, which is exactly what makes this safe to repeat.
            SizeChanged += (s, ev) => AddNativeTooltipTool(source.Handle);
            DpiChanged += (s, ev) => AddNativeTooltipTool(source.Handle);

            // Relay mouse messages so the tooltip handles delay/positioning natively.
            FullScreenBtn.MouseMove += (s, ev) => RelayMouseMessage(source.Handle, 0x0200); // WM_MOUSEMOVE
            FullScreenBtn.MouseLeave += (s, ev) => RelayMouseMessage(source.Handle, 0x02A3); // WM_MOUSELEAVE
        }

        private void AddNativeTooltipTool(IntPtr hwnd)
        {
            var source = System.Windows.PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            var topLeft = FullScreenBtn.TransformToAncestor(this).Transform(new System.Windows.Point(0, 0));
            var sz = FullScreenBtn.RenderSize;

            var ti = new TOOLINFO();
            ti.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(TOOLINFO));
            ti.uFlags = 0; // no TTF_SUBCLASS, no TTF_TRACK — we relay manually
            ti.hwnd = hwnd;
            ti.uId = (IntPtr)9999;
            ti.rect.left = (int)(topLeft.X * dpiX);
            ti.rect.top = (int)(topLeft.Y * dpiY);
            ti.rect.right = (int)((topLeft.X + sz.Width) * dpiX);
            ti.rect.bottom = (int)((topLeft.Y + sz.Height) * dpiY);
            ti.lpszText = Strings.Instance.Main_FullScreen;

            var pti = System.Runtime.InteropServices.Marshal.AllocHGlobal(ti.cbSize);
            try
            {
                System.Runtime.InteropServices.Marshal.StructureToPtr(ti, pti, false);
                SendMessage(_nativeTooltip, 0x0433, IntPtr.Zero, pti); // TTM_DELTOOLW (remove old)
                SendMessage(_nativeTooltip, 0x0432, IntPtr.Zero, pti); // TTM_ADDTOOLW
            }
            finally
            {
                // The struct holds a marshaled string, so StructureToPtr
                // allocated a native copy into the block and FreeHGlobal
                // releases only the block. The control copies the text when
                // the tool is added, so destroying it here is safe. This runs
                // on every size and DPI change, which is once per layout pass
                // during a drag-resize.
                System.Runtime.InteropServices.Marshal.DestroyStructure<TOOLINFO>(pti);
                System.Runtime.InteropServices.Marshal.FreeHGlobal(pti);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref System.Drawing.Point lpPoint);

        private void RelayMouseMessage(IntPtr hwnd, int msgType)
        {
            GetCursorPos(out var screenPt);
            var clientPt = screenPt;
            ScreenToClient(hwnd, ref clientPt);

            var msg = new MSG();
            msg.hwnd = hwnd;
            msg.message = msgType;
            msg.wParam = IntPtr.Zero;
            msg.lParam = (IntPtr)((clientPt.Y << 16) | (clientPt.X & 0xFFFF));
            msg.time = GetMessageTime();
            msg.pt_x = screenPt.X;
            msg.pt_y = screenPt.Y;

            var pMsg = System.Runtime.InteropServices.Marshal.AllocHGlobal(
                System.Runtime.InteropServices.Marshal.SizeOf(typeof(MSG)));
            try
            {
                System.Runtime.InteropServices.Marshal.StructureToPtr(msg, pMsg, false);
                SendMessage(_nativeTooltip, 0x0407, IntPtr.Zero, pMsg); // TTM_RELAYEVENT
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(pMsg);
            }
        }

        // Touch-input debounce for toggle buttons. On a touchscreen, a single
        // finger tap generates both a touch event chain and a promoted mouse
        // click, so Click fires twice for one tap. The toggle then flips and
        // flips back, making the tap appear to do nothing. Track the last
        // invocation tick and swallow a second invocation that lands within
        // TouchClickDebounceMs of the first. Mouse clicks on a regular
        // pointer aren't affected — they don't fire back-to-back that fast.
        private const int TouchClickDebounceMs = 400;
        private long _lastFullScreenClickTick;
        private long _lastMaximizeClickTick;
        private long _lastProfilePillClickTick;

        /// <summary>Where the window was before full screen took it, so
        /// leaving full screen puts it back rather than always dropping it
        /// to a small window. Session-scoped: a full screen restored at
        /// startup has no earlier state to return to and keeps the old
        /// Normal behavior.</summary>
        private WindowState _preFullScreenState = WindowState.Normal;

        private void FullScreenBtn_Click(object sender, RoutedEventArgs e)
        {
            long now = Environment.TickCount64;
            if (now - _lastFullScreenClickTick < TouchClickDebounceMs) return;
            _lastFullScreenClickTick = now;

            if (_isFullScreen)
            {
                // Exit full screen, back to wherever it came from.
                _isFullScreen = false;
                WindowStyle = WindowStyle.SingleBorderWindow;
                WindowState = _preFullScreenState;
                FullScreenIcon.Text = "\uE740";
                FullScreenBtn.IsOn = false;
            }
            else
            {
                // Enter full screen.
                //
                // The bounce through Normal is the whole fix (discussion
                // #342). Assigning Maximized to a window that is ALREADY
                // maximized is a no-op, so WPF never recomputes the frame
                // under the new borderless style: the icon changed, the
                // window did not, and the feature read as dead from a
                // maximized window. Three presses got there, because press
                // two exits to Normal and press three finally performs a
                // real Normal to Maximized transition.
                //
                // Startup restore never hit this. OnLoaded's path runs with
                // the window deliberately left Normal (the saved-state
                // restore skips Maximized while MainWindowFullScreen is
                // set), so its transition was always a real one.
                _preFullScreenState = WindowState;
                _isFullScreen = true;
                var path = FullScreenEnterPath(WindowState);
                WindowStyle = WindowStyle.None;
                foreach (var st in path) WindowState = st;
                FullScreenIcon.Text = "\uE73F";
                FullScreenBtn.IsOn = true;
            }
            _viewModel.Settings.MainWindowFullScreen = _isFullScreen;
            _settingsService.MarkDirty();
        }

        /// <summary>The WindowState assignments, in order, that take a
        /// window from <paramref name="current"/> into borderless full
        /// screen.
        ///
        /// <para>From a maximized window it is TWO steps. Assigning
        /// Maximized to an already-maximized window is a no-op, so WPF
        /// never recomputes the frame under the new borderless style and
        /// the window keeps its old geometry while the button's icon
        /// flips. Bouncing through Normal makes the second assignment a
        /// real transition (discussion #342).</para>
        ///
        /// <para>From any other state one assignment is already a real
        /// transition, and the extra bounce would be a visible flash.</para></summary>
        internal static WindowState[] FullScreenEnterPath(WindowState current)
            => current == WindowState.Maximized
                ? new[] { WindowState.Normal, WindowState.Maximized }
                : new[] { WindowState.Maximized };

        private void TitleBar_MaximizeClicked(Wpf.Ui.Controls.TitleBar sender, RoutedEventArgs args)
        {
            long now = Environment.TickCount64;
            if (now - _lastMaximizeClickTick < TouchClickDebounceMs) return;
            _lastMaximizeClickTick = now;

            if (_isFullScreen)
            {
                // Exit full screen before TitleBar toggles maximize/restore.
                _isFullScreen = false;
                WindowStyle = WindowStyle.SingleBorderWindow;
                FullScreenIcon.Text = "\uE740";
                FullScreenBtn.IsOn = false;
                // And record it. The button path saves this; leaving through
                // the title bar did not, so the saved flag stayed true and the
                // next launch came up full screen, which also suppressed the
                // saved maximized restore.
                _viewModel.Settings.MainWindowFullScreen = false;
                _settingsService.MarkDirty();
            }
        }

        private void TitleBar_CloseClicked(Wpf.Ui.Controls.TitleBar sender, RoutedEventArgs args)
        {
            // Handled via OnClosing for tray minimize support.
        }

        private void NavView_SelectionChanged(NavigationView sender,
            RoutedEventArgs args)
        {
            CloseTypeBar();

            if (_rebuildingControllerSection)
                return;

            if (NavView.SelectedItem is NavigationViewItem item)
                NavigateToTag(item.Tag?.ToString() ?? "Home");
        }

        private void NavigateToTag(string tag)
        {
            // A change of page closes Add a Controller. Only a change: the
            // sidebar re-sends the current page's tag on every click in it
            // (NavView_ItemInvoked), the click on Add Controller included.
            if (tag != _viewModel.SelectedNavTag)
            {
                CloseAddController(returnFocus: false, restoreNav: false);
                CloseSearch(returnFocus: false, restoreNav: false);
            }

            // Update ViewModel navigation state.
            _viewModel.SelectedNavTag = tag;

            // Redraw the sidebar pills the selection change touches.
            RefreshControllerSelectionVisuals();

            // Swap visible page.
            HomePageView.Visibility = tag == "Home" ? Visibility.Visible : Visibility.Collapsed;
            // Home shows a theme's whole picture through its engine card.
            // A page of solid cards shows the header strip (#591).
            ThemeBackdropView.IsWhole = tag == "Home";
            DevicesPageView.Visibility = tag == "Devices" ? Visibility.Visible : Visibility.Collapsed;
            // Coming to Extras from another page lands on the catalog, as a
            // category in Windows Settings opens on its list. Only then: the
            // sidebar raises this for the selected page on any click in it
            // (NavView_ItemInvoked), and a click on Add Controller must not
            // close the extra's page the user is on. A click on the Extras
            // item itself goes back to the catalog in ActivateNavItem.
            if (tag == "Extras" && ExtrasPageView.Visibility != Visibility.Visible) ExtrasPageView.ShowCatalog();
            ExtrasPageView.Visibility = tag == "Extras" ? Visibility.Visible : Visibility.Collapsed;
            ProfilesPageView.Visibility = tag == "Profiles" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPageView.Visibility = tag == "Settings" ? Visibility.Visible : Visibility.Collapsed;
            AboutPageView.Visibility = tag == "About" ? Visibility.Visible : Visibility.Collapsed;

            bool isPad = tag.StartsWith("Pad") && tag.Length >= 4 && int.TryParse(tag.Substring(3), out _);
            PadPageView.Visibility = isPad ? Visibility.Visible : Visibility.Collapsed;

            // Tell DashboardViewModel which controller's page is open (-1 for
            // none): the page's header reads that slot's summary.
            int selectedPadIndex = -1;
            if (isPad && int.TryParse(tag.Substring(3), out int selPad1Based))
                selectedPadIndex = selPad1Based - 1;
            _viewModel.Dashboard?.SetSelectedPad(selectedPadIndex);

            // Update PadPage DataContext to the selected pad.
            if (isPad && _viewModel.SelectedPad is { } padVm)
                BindPadPage(padVm);

            // Notify InputService which pages are visible (for optimization).
            _inputService.IsDevicesPageVisible = tag == "Devices";
            _inputService.IsPadPageVisible = isPad;
            _inputService.IsHomePageVisible = tag == "Home";
            _inputService.IsProfilesPageVisible = tag == "Profiles";
        }

        /// <summary>Binds the controller page to a controller: navigation's
        /// step, Search's when it opens on a page that is no controller's,
        /// and Search's as it reads each other controller's page in
        /// turn.</summary>
        private void BindPadPage(PadViewModel padVm)
        {
            if (padVm == null) return;
            // The page shows the stored rows. Copying them into its
            // view changes nothing, so it marks nothing changed: it
            // did, and each visit to a controller's page saved the
            // settings file and raised the saved message.
            if (_settingsService != null)
                _settingsService.MirrorOnly(() => InputService.RefreshMappingsToViewModel(padVm));
            else
                InputService.RefreshMappingsToViewModel(padVm);
            var selected = padVm.SelectedMappedDevice;
            if (selected != null && selected.InstanceGuid != Guid.Empty)
                _inputService.RefreshAvailableInputsForSlot(padVm);
            PadPageView.DataContext = padVm;
        }

        // ─────────────────────────────────────────────
        //  Settings handlers
        // ─────────────────────────────────────────────

        private void OnOpenSettingsFolder(object sender, EventArgs e)
        {
            string folder = System.IO.Path.GetDirectoryName(_settingsService.SettingsFilePath);
            if (!string.IsNullOrEmpty(folder) && System.IO.Directory.Exists(folder))
            {
                PadForge.Common.ShellLaunch.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
            }
        }

        private void OnNewProfile(object sender, EventArgs e)
        {
            var dialog = new Views.ProfileDialog { Owner = this };
            dialog.ForNew(_viewModel);
            if (dialog.ShowDialog() != true) return;

            string name = dialog.ProfileName;
            string exePaths = string.Join("|", dialog.ExecutablePaths);
            var profile = _inputService.CreateEmptyProfile(name, exePaths, dialog.PollingOverrideHz);

            var listItem = new ViewModels.ProfileListItem
            {
                Id = profile.Id,
                Name = profile.Name,
                Executables = InputService.FormatExePaths(exePaths),
                ExecutablePaths = exePaths,
            };
            SettingsService.UpdateTopologyCounts(listItem, profile.SlotCreated, profile.SlotControllerTypes, profile.SlotProfileIds, profile.SlotModel3DAppearances);
            _viewModel.Settings.ProfileItems.Add(listItem);
            _settingsService.MarkDirty();
            _viewModel.StatusText = string.Format(Strings.Instance.Status_ProfileCreatedEmpty_Format, name);
        }

        private void OnSaveAsProfile(object sender, EventArgs e)
        {
            var dialog = new Views.ProfileDialog { Owner = this };
            dialog.ForSaveAs(_viewModel);
            if (dialog.ShowDialog() != true) return;

            string name = dialog.ProfileName;
            string exePaths = string.Join("|", dialog.ExecutablePaths);
            var snapshot = _inputService.CreateSnapshotProfile(name, exePaths, dialog.PollingOverrideHz);

            var listItem = new ViewModels.ProfileListItem
            {
                Id = snapshot.Id,
                Name = snapshot.Name,
                Executables = InputService.FormatExePaths(exePaths),
                ExecutablePaths = exePaths,
            };
            SettingsService.UpdateTopologyCounts(listItem, snapshot.SlotCreated, snapshot.SlotControllerTypes, snapshot.SlotProfileIds, snapshot.SlotModel3DAppearances);
            _viewModel.Settings.ProfileItems.Add(listItem);
            _settingsService.MarkDirty();
            _viewModel.StatusText = string.Format(Strings.Instance.Status_ProfileCreated_Format, name);
        }

        private void OnDeleteProfile(object sender, EventArgs e)
        {
            var selected = _viewModel.Settings.SelectedProfile;
            // The command's CanExecute already blocks the built-in Default.
            // The gate stays here too so no other invoker can destroy it.
            if (selected == null || selected.IsDefault) return;

            // Destructive-verb guard (#175 phase 2 item 1c): deleting a
            // profile destroys its saved slot/mapping snapshot, so ask
            // first through the shared confirm.
            // The title is the question and names the profile, as the
            // board writes it. The line under it names the auto-switch rule
            // only for a profile that has games.
            // Deleting the profile in force puts the default in force: a
            // program's card names what that would turn on (#600).
            bool confirmed = Views.ConfirmDialog.Show(
                this,
                string.Format(Strings.Instance.Profiles_DeleteConfirmTitle_Format, selected.Name),
                string.IsNullOrEmpty(selected.ExecutablePaths)
                    ? Strings.Instance.Profiles_DeleteConfirmNoGames
                    : Strings.Instance.Profiles_DeleteConfirmGames,
                Strings.Instance.Common_Delete,
                starts: () => _inputService.DeleteNetworkStarts(selected.Id).Extras.Select(Services.Automation.AssistantToolWords.TurnsOn).ToList());
            if (!confirmed) return;
            DeleteListedProfile(selected);
        }

        /// <summary>Deletes a profile the list holds, once the user or the
        /// request card agreed: the profile, its game look's picture when no
        /// other profile wears it, its list entry, and the default in force
        /// when it was the active one. The Delete button and an assistant's
        /// delete_profile both come here (#600).</summary>
        private void DeleteListedProfile(ViewModels.ProfileListItem selected)
        {
            int lookAppId = SettingsManager.Profiles.Find(p => p.Id == selected.Id)?.GameLook?.AppId ?? 0;
            bool wasActive = _inputService.DeleteProfile(selected.Id);
            // The deleted profile's game look (#591): its picture goes when
            // no other profile wears that game's look.
            PadForge.Common.Themes.GameLooks.Release(lookAppId);
            _viewModel.Settings.ProfileItems.Remove(selected);
            if (ReferenceEquals(_viewModel.Settings.SelectedProfile, selected))
                _viewModel.Settings.SelectedProfile = null;
            if (wasActive)
                _viewModel.Settings.ActiveProfileInfo = Strings.Instance.Profile_Default;
            _settingsService.MarkDirty();
            _viewModel.StatusText = string.Format(Strings.Instance.Status_ProfileDeleted_Format, selected.Name);
        }

        /// <summary>Save Current Setup Here (#574): asks, then the live setup
        /// replaces what the card's profile holds, and its card shows the new
        /// controllers. The profile keeps its name, games, polling override
        /// and screen pictures.</summary>
        private void OnSaveSetupHere(object sender, EventArgs e)
        {
            var selected = _viewModel.Settings.SelectedProfile;
            // The command's CanExecute already refuses Default and the active
            // profile. The gate stays here too so no other invoker can
            // overwrite them.
            if (selected == null || selected.IsDefault || selected.IsActive) return;
            // The live setup's extras that listen on the network go into the
            // profile: a program's card names each with the profile (#600).
            var into = SettingsManager.Profiles.Find(p => p.Id == selected.Id);
            bool confirmed = Views.ConfirmDialog.Show(
                this,
                Strings.Instance.Profiles_SaveHere,
                string.Format(Strings.Instance.Profiles_SaveHereConfirm_Format, selected.Name),
                Strings.Instance.Profiles_SaveHereConfirm_Action,
                starts: () => Services.Automation.AssistantScan.SaveHereLines(into, _viewModel.Dashboard));
            if (!confirmed) return;
            var stored = _inputService.SaveCurrentSetupInto(selected.Id);
            if (stored == null) return;
            SettingsService.UpdateTopologyCounts(selected, stored.SlotCreated, stored.SlotControllerTypes, stored.SlotProfileIds, stored.SlotModel3DAppearances);
            _settingsService.MarkDirty();
            _viewModel.StatusText = string.Format(Strings.Instance.Status_ProfileSetupSaved_Format, selected.Name);
        }

        /// <summary>Exports the selected profile (with its referenced
        /// sound packages bundled) to a shareable .pfprofile file.</summary>
        private void OnExportProfile(object sender, EventArgs e)
        {
            var selected = _viewModel.Settings.SelectedProfile;
            if (selected == null) return;

            // Fold the live edits into whichever snapshot owns them first, the
            // same call every profile switch makes. Export reads stored state,
            // and the only thing that refreshed it was the delayed autosave, so
            // an export taken during an editing burst shipped the profile's
            // pre-edit mappings.
            _inputService.SaveActiveProfileState();

            // The Default entry is not a stored row. Its state is PARKED in the
            // pending snapshot whenever a named profile is active, and the call
            // above refreshed that snapshot when Default itself is active.
            // Taking a fresh snapshot instead exported whichever profile
            // happened to be running and labeled it Default.
            ProfileData profile;
            string exportName = selected.Name;
            if (selected.IsDefault)
            {
                profile = SettingsManager.PendingDefaultSnapshot
                          ?? _inputService.SnapshotCurrentProfile();
                if (profile == null) return;
            }
            else
            {
                profile = SettingsManager.Profiles.Find(p => p.Id == selected.Id);
                if (profile == null) return;
                exportName = profile.Name;
            }

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = Strings.Instance.Profiles_Export,
                FileName = exportName + PadForge.Common.ProfileTransfer.FileExtension,
                Filter = string.Format(Strings.Instance.FileDialog_ProfileFilter_Format, PadForge.Common.ProfileTransfer.FileExtension),
            };
            if (dlg.ShowDialog() != true) return;
            // The parked Default snapshot is live state the revert path
            // applies, so it carries the export name for the write only.
            // Stamping the display name into it permanently would persist a
            // localized name into the saved snapshot.
            string priorName = profile.Name;
            string priorPicture = profile.DreamcastPicture;
            string priorScreenPicture = profile.KeyboardScreenPicture;
            try
            {
                profile.Name = exportName;
                // The Default profile's Dreamcast screen picture lives in the
                // settings file (#469), not on its snapshot, so it rides the
                // export the same way the name does, for the write only. Its
                // keyboard screen picture (#519) does the same.
                if (selected.IsDefault)
                {
                    profile.DreamcastPicture = _viewModel.Settings.DefaultProfileDreamcastPicture;
                    profile.KeyboardScreenPicture = _viewModel.Settings.DefaultProfileKeyboardScreenPicture;
                }
                PadForge.Common.ProfileTransfer.Export(profile, dlg.FileName);
                _viewModel.StatusText = string.Format(Strings.Instance.Status_ProfileExported_Format, exportName);
            }
            catch (Exception ex)
            {
                _viewModel.SetStatus(ex.Message, persist: true);
            }
            finally
            {
                profile.Name = priorName;
                profile.DreamcastPicture = priorPicture;
                profile.KeyboardScreenPicture = priorScreenPicture;
            }
        }

        /// <summary>Whether the foreground watcher switches by game: the page's
        /// switch, or the watcher's own flag, which follows the page at the
        /// next save (#600).</summary>
        private bool SwitchingByGame() => _viewModel.Settings.EnableAutoProfileSwitching || SettingsManager.EnableAutoProfileSwitching;

        /// <summary>Opens Get Profiles on a tab (#574): starter profiles, community
        /// configs and files from another tool in one window. What lands goes
        /// through AddWorkshopProfile or ImportProfileFile, so a starter, a
        /// config or a file becomes an ordinary editable profile through
        /// identical steps (name dedup, registry add, list item with its type
        /// chips, MarkDirty), and the message line says what came in. With the
        /// community opt-in off, the Community tab opens on its cold state and
        /// its enable action flips the same persisted setting the Settings
        /// card toggles.</summary>
        internal void ShowGetProfiles(ViewModels.GetProfilesTab tab)
        {
            var dlg = new Views.GetProfilesDialog(_viewModel.Settings, tab) { Owner = this };
            dlg.ProfileSink = AddWorkshopProfile;
            // The saved profile holds what its config turns on: a program's
            // card names each listener with the profile, and with games while
            // Switch Profiles by Game is on what the default holds, which the
            // watcher returns to (#600). Save and Apply puts it in force too,
            // whose card names no less.
            Func<IReadOnlyList<string>> saves = () => Services.Automation.AssistantScan.ImportLines(
                dlg.CommunityPanel.PendingProfile, SwitchingByGame(), _viewModel.Dashboard);
            PadForge.Common.Reach.SetStarts(dlg.SaveApplyButton, saves);
            PadForge.Common.Reach.SetStarts(dlg.SaveButton, saves);
            dlg.FileImporter = ImportProfileFile;
            dlg.ShowDialog();
            if (!string.IsNullOrEmpty(dlg.StatusText))
                _viewModel.StatusText = dlg.StatusText;
        }

        /// <summary>The Profiles page's drop (#175): one file read and
        /// registered as Get Profiles reads it. A refusal stays on the message
        /// line until the next message.</summary>
        private void ImportProfileFromFile(string filePath)
        {
            var result = ImportProfileFile(filePath, this);
            if (!string.IsNullOrEmpty(result.Problem))
                _viewModel.SetStatus(result.Problem, persist: true);
            else if (!string.IsNullOrEmpty(result.StatusText))
                _viewModel.StatusText = result.StatusText;
        }

        /// <summary>Reads one profile file and registers it (#561, #574). A
        /// .pfprofile's bundled sound packages land next to the exe and
        /// register, and the profile joins the registry under a name no other
        /// profile has. Another tool's config translates, and Import Profile
        /// shows what it comes to over <paramref name="owner"/>: the profile
        /// lands through the Workshop's sink when the user accepts. The active
        /// profile stays as it was either way.</summary>
        internal Views.ProfileFileResult ImportProfileFile(string filePath, Window owner)
        {
            if (!filePath.EndsWith(PadForge.Common.ProfileTransfer.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                var result = PadForge.Common.ConfigImport.ForeignConfigImporter.Translate(filePath);
                if (result.Refused)
                    return new Views.ProfileFileResult(null, Strings.Get(result.RefusedKey));

                var dlg = new Views.ImportConfigDialog(filePath, result) { Owner = owner ?? this };
                dlg.ImportSink = AddWorkshopProfile;
                // The profile holds what the config turns on: a program's card
                // names each listener with the profile, and with games while
                // Switch Profiles by Game is on what the default holds (#600).
                PadForge.Common.Reach.SetStarts(dlg.ImportButton,
                    () => Services.Automation.AssistantScan.ImportLines(result.Profile, SwitchingByGame(), _viewModel.Dashboard));
                dlg.ShowDialog();
                return dlg.ImportedProfileName == null
                    ? new Views.ProfileFileResult(null, null)
                    : new Views.ProfileFileResult(string.Format(Strings.Instance.Status_WorkshopImported_Format,
                        dlg.ImportedProfileName, result.Report.CleanCount, result.Report.PartialCount, result.Report.SkippedCount), null);
            }

            var profile = PadForge.Common.ProfileTransfer.Import(filePath, out var packages);
            if (profile == null)
                return new Views.ProfileFileResult(null, Strings.Instance.Status_ProfileImportFailed);

            // Dedup the display name against existing profiles.
            profile.Name = SettingsManager.UniqueProfileName(profile.Name);

            SettingsManager.Profiles.Add(profile);
            var listItem = new ViewModels.ProfileListItem
            {
                Id = profile.Id,
                Name = profile.Name,
                Executables = InputService.FormatExePaths(profile.ExecutableNames ?? string.Empty),
                ExecutablePaths = profile.ExecutableNames ?? string.Empty,
            };
            SettingsService.UpdateTopologyCounts(listItem, profile.SlotCreated, profile.SlotControllerTypes, profile.SlotProfileIds, profile.SlotModel3DAppearances);
            _viewModel.Settings.ProfileItems.Add(listItem);
            _settingsService.MarkDirty();
            return new Views.ProfileFileResult(
                string.Format(Strings.Instance.Status_ProfileImported_Format, profile.Name, packages.Count), null);
        }

        /// <summary>Purges the Workshop cache directory (Settings card button).</summary>
        private void OnClearWorkshopCache(object sender, EventArgs e)
        {
            try
            {
                new PadForge.SteamWorkshop.Cache.SteamWorkshopCache().Clear();
                _viewModel.StatusText = Strings.Instance.Status_WorkshopCacheCleared;
            }
            catch (Exception ex)
            {
                _viewModel.SetStatus(ex.Message, persist: true);
            }
        }

        /// <summary>Non-null while an update check runs. Doubles as the
        /// reentrancy guard and is canceled by OnClosing so an in-flight
        /// Steam query never outlives shutdown.</summary>
        private System.Threading.CancellationTokenSource _workshopUpdateCts;

        /// <summary>Checks every Workshop-imported profile for a newer
        /// Workshop version (#9 Phase D): batch-queries
        /// GetPublishedFileDetails over the stored SteamWorkshopSource ids
        /// and compares time_updated. Results ride the status line, except
        /// when something is stale, which gets a dialog listing the profiles
        /// and offering Get Profiles' Community tab as the re-import route.
        /// With the opt-in off this never touches the network.</summary>
        private async void OnCheckWorkshopUpdates(object sender, EventArgs e)
        {
            if (!_viewModel.Settings.EnableCommunityConfigLookup)
            {
                _viewModel.StatusText = Strings.Instance.Status_WorkshopUpdatesOptInRequired;
                return;
            }
            if (_workshopUpdateCts != null) return;

            var imported = SettingsManager.Profiles
                .Where(p => p.WorkshopSource != null && p.WorkshopSource.PublishedFileId != 0)
                .Select(p => (p.Name, Source: p.WorkshopSource))
                .ToList();
            if (imported.Count == 0)
            {
                _viewModel.StatusText = Strings.Instance.Status_WorkshopNoImportedProfiles;
                return;
            }

            _workshopUpdateCts = new System.Threading.CancellationTokenSource();
            var ct = _workshopUpdateCts.Token;
            _viewModel.StatusText = Strings.Instance.Status_WorkshopCheckingUpdates;
            try
            {
                var gate = new PadForge.SteamWorkshop.DelegateSteamWorkshopGate(
                    () => _viewModel.Settings.EnableCommunityConfigLookup);
                var client = new PadForge.SteamWorkshop.Api.SteamRemoteStorageClient(gate);
                var ids = imported.Select(x => (long)x.Source.PublishedFileId).Distinct().ToList();
                var details = await client.GetDetailsAsync(ids, ct);
                if (ct.IsCancellationRequested) return;

                var freshById = new Dictionary<ulong, PadForge.SteamWorkshop.Api.Dto.PublishedFileDetails>();
                foreach (var d in details)
                {
                    // Per-item result 1 is OK. Removed or banned items come
                    // back with another code and stay unreported.
                    if (d.Result == 1 && ulong.TryParse(d.PublishedFileId, out var id))
                        freshById[id] = d;
                }

                var stale = new List<string>();
                foreach (var (name, source) in imported)
                {
                    if (freshById.TryGetValue(source.PublishedFileId, out var fresh) &&
                        fresh.TimeUpdated > source.TimeUpdated)
                    {
                        string title = string.IsNullOrWhiteSpace(fresh.Title) ? source.Title : fresh.Title;
                        stale.Add(string.Format(Strings.Instance.Workshop_UpdateRow_Format, name, title));
                    }
                }

                // Count what the store actually answered for. A removed,
                // banned or omitted item never reaches the fresh map, so
                // reporting the imported total said "N checked" about profiles
                // nothing checked and called them current.
                if (stale.Count == 0)
                {
                    _viewModel.StatusText = string.Format(
                        Strings.Instance.Status_WorkshopProfilesCurrent_Format,
                        imported.Count(x => freshById.ContainsKey(x.Source.PublishedFileId)));
                    return;
                }

                _viewModel.StatusText = string.Empty;
                if (Views.ConfirmDialog.Show(this, Strings.Instance.Workshop_UpdatesTitle,
                        Strings.Instance.Workshop_UpdatesBody, Strings.Instance.Profiles_BrowseCommunity,
                        detail: string.Join("\n", stale), kind: Views.ConfirmKind.Primary,
                        cancelText: Strings.Instance.Common_Close))
                    ShowGetProfiles(ViewModels.GetProfilesTab.Community);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Shutdown canceled the query. Nothing to report.
            }
            catch (System.Net.Http.HttpRequestException)
            {
                _viewModel.SetStatus(Strings.Instance.Workshop_ErrorBody, persist: true);
            }
            catch (System.Threading.Tasks.TaskCanceledException)
            {
                // HttpClient timeout, not user cancellation (that case is
                // filtered above). Same calm connectivity sentence as the
                // browse dialog's error matrix.
                _viewModel.SetStatus(Strings.Instance.Workshop_ErrorBody, persist: true);
            }
            catch (Exception ex)
            {
                _viewModel.SetStatus(ex.Message, persist: true);
            }
            finally
            {
                _workshopUpdateCts?.Dispose();
                _workshopUpdateCts = null;
            }
        }

        /// <summary>Registers a Workshop-translated profile through the same
        /// steps the .pfprofile Import path takes (name dedup, registry add,
        /// list item with its type chips, MarkDirty), then optionally loads
        /// it as the active profile. Returns the deduped display name.</summary>
        private string AddWorkshopProfile(Services.ProfileData profile, bool applyAfter)
        {
            // The preview named this same name (ImportConfigDialog.PreviewName).
            profile.Name = SettingsManager.UniqueProfileName(profile.Name);

            SettingsManager.Profiles.Add(profile);
            var listItem = new ViewModels.ProfileListItem
            {
                Id = profile.Id,
                Name = profile.Name,
                Executables = InputService.FormatExePaths(profile.ExecutableNames ?? string.Empty),
                ExecutablePaths = profile.ExecutableNames ?? string.Empty,
            };
            SettingsService.UpdateTopologyCounts(listItem, profile.SlotCreated, profile.SlotControllerTypes, profile.SlotProfileIds, profile.SlotModel3DAppearances);
            _viewModel.Settings.ProfileItems.Add(listItem);
            _settingsService.MarkDirty();

            if (applyAfter)
            {
                // Applying from Get Profiles is a manual switch, the same
                // as the Load button and the title bar's switcher: it records
                // the override and releases any scripted hold. This lane was
                // the one that did not.
                _inputService.NoteManualProfileSwitch();
                _inputService.LoadProfile(profile.Id);
                _viewModel.Settings.ActiveProfileInfo = profile.Name;
                _settingsService.MarkDirty();
            }

            return profile.Name;
        }

        private void OnEditProfile(object sender, EventArgs e)
        {
            var selected = _viewModel.Settings.SelectedProfile;
            if (selected == null) return;

            var profile = SettingsManager.Profiles.Find(p => p.Id == selected.Id);
            if (profile == null) return;

            var dialog = new Views.ProfileDialog { Owner = this };
            dialog.LoadForEdit(profile, _viewModel);
            // A profile that knows its Steam game can wear the game's look
            // (#591): one imported from the Community tab, or one that
            // already wears a look.
            int lookAppId = profile.GameLook?.AppId ?? profile.WorkshopSource?.AppId ?? 0;
            if (lookAppId > 0)
                dialog.OfferGameLook(lookAppId, profile.GameLook?.Game ?? profile.WorkshopSource?.GameName, profile.GameLook, SteamArt);
            if (dialog.ShowDialog() != true) return;

            string newName = dialog.ProfileName;
            string newExePaths = string.Join("|", dialog.ExecutablePaths);
            _inputService.EditProfile(selected.Id, newName, newExePaths, dialog.PollingOverrideHz);
            if (dialog.GameLookOffered) TakeGameLookChoice(selected.Id, dialog);

            selected.Name = newName;
            selected.Executables = InputService.FormatExePaths(newExePaths);
            selected.ExecutablePaths = newExePaths;
            if (SettingsManager.ActiveProfileId == selected.Id)
                _viewModel.Settings.ActiveProfileInfo = newName;
            _settingsService.MarkDirty();
            _viewModel.StatusText = string.Format(Strings.Instance.Status_ProfileUpdated_Format, newName);
        }

        private PadForge.Common.Themes.SteamGameArt _steamArt;

        /// <summary>A Steam game's library art for a profile's look (#591),
        /// behind the Community tab's own switch.</summary>
        private PadForge.Common.Themes.SteamGameArt SteamArt
            => _steamArt ??= new PadForge.Common.Themes.SteamGameArt(() => _viewModel.Settings.EnableCommunityConfigLookup);

        /// <summary>Gives a profile the game look its dialog answered with
        /// (#591): a look made there has its picture kept, a look turned
        /// off lets its picture go when no other profile wears it, and the
        /// look in force follows at once when the profile is the active
        /// one.</summary>
        private void TakeGameLookChoice(string profileId, Views.ProfileDialog dialog)
        {
            var profile = SettingsManager.Profiles.Find(p => p.Id == profileId);
            if (profile == null) return;
            int before = profile.GameLook?.AppId ?? 0;
            PadForge.Common.Themes.GameLooks.Keep(dialog.MadeGameLook);
            profile.GameLook = dialog.GameLook;
            if (before > 0 && before != (profile.GameLook?.AppId ?? 0))
                PadForge.Common.Themes.GameLooks.Release(before);
            PadForge.Common.Themes.GameLooks.Refresh();
        }

        private void OnLoadProfile(object sender, EventArgs e)
        {
            var selected = _viewModel.Settings.SelectedProfile;
            if (selected == null) return;

            if (selected.IsDefault) { OnRevertToDefault(sender, e); return; }

            // A user pressing Load is a manual switch, so it records the
            // override and releases any external hold, the same as the
            // title bar's switcher and a controller shortcut. Called BEFORE
            // the switch: the override id is the pre-switch active id.
            _inputService.NoteManualProfileSwitch();
            _inputService.LoadProfile(selected.Id);
            var profile = SettingsManager.Profiles.Find(p => p.Id == selected.Id);
            if (profile != null)
            {
                _viewModel.Settings.ActiveProfileInfo = profile.Name;
                _viewModel.StatusText = string.Format(Strings.Instance.Status_ProfileLoaded_Format, profile.Name);
            }
            _settingsService.MarkDirty();
        }

        private void OnRevertToDefault(object sender, EventArgs e)
        {
            // Same manual-switch rule as OnLoadProfile. Reaching Default by
            // hand releases an external hold too.
            _inputService.NoteManualProfileSwitch();
            _inputService.RevertToDefaultProfile();
            _viewModel.Settings.ActiveProfileInfo = Strings.Instance.Profile_Default;
            _viewModel.StatusText = Strings.Instance.Status_ProfileRevertedDefault;
            _settingsService.MarkDirty();
        }

        private void LoadProfileShortcuts()
        {
            var shortcuts = SettingsManager.GlobalMacros;
            if (shortcuts == null) return;

            foreach (var data in shortcuts)
            {
                var vm = new ViewModels.ProfileShortcutViewModel(data,
                    s => { _viewModel.Settings.ProfileShortcuts.Remove(s); SaveProfileShortcuts(); },
                    _ => SaveProfileShortcuts());
                _viewModel.Settings.ProfileShortcuts.Add(vm);
            }
        }

        private void SaveProfileShortcuts()
        {
            SettingsManager.GlobalMacros = _viewModel.Settings.ProfileShortcuts
                .Select(s => s.Data)
                .ToArray();
            _settingsService.MarkDirty();
        }

        /// <summary>Ends a row's recording at the user's word, with all it
        /// had still to record: a stick's other direction, a mode's next key.
        /// Map All goes on with its next row, as it does when a row's time
        /// runs out.</summary>
        private void StopRowRecording(PadViewModel pad)
        {
            _recorderService.CancelRecording();
            DropOtherDirection();
            // #111 clear any in-flight single-button kind recording so a
            // re-click starts fresh and the row button leaves its Stop state.
            if (_kindRecordMapping != null)
            {
                _kindRecordMapping.IsRecording = false;
                _kindRecordMapping = null;
                _kindRecordStage = KindRecStage.None;
            }
            if (pad.IsMapAllActive)
            {
                pad.MapAllRecordingNeg = false;
                pad.OnMapAllItemCompleted();
            }
            else
                pad.CurrentRecordingTarget = null;
        }

        /// <summary>Forgets the direction a stick's axis was still to record.
        /// Kept past the recording it belongs to, it would send the next
        /// press of another row into the axis.</summary>
        private void DropOtherDirection()
        {
            _pendingNegMapping = null;
            _savedPosDescriptor = null;
            _savedPosDeviceGuid = null;
            _savedPosDeviceLabel = null;
            _negChainCompletedMapping = null;
        }

        /// <summary>
        /// Wires StartRecordingRequested, StopRecordingRequested, and PropertyChanged
        /// for a single MappingItem. Called both on initial setup and when Mappings
        /// are rebuilt (OutputType change, Extended config change).
        /// </summary>
        private void WireMappingItemEvents(MappingItem mapping, PadViewModel capturedPad)
        {
            mapping.StartRecordingRequested += (s, e) =>
            {
                if (s is MappingItem mi)
                {
                    DropOtherDirection();
                    // #111 audit fix B. A fresh recording supersedes any in-flight
                    // kind recording on another row. Clear that row's stuck Stop
                    // state so its button does not linger showing "recording".
                    if (_kindRecordMapping != null && !ReferenceEquals(_kindRecordMapping, mi))
                    {
                        _kindRecordMapping.IsRecording = false;
                        _kindRecordMapping = null;
                        _kindRecordStage = KindRecStage.None;
                    }

                    // #111 non-Direct primary kind. The one Record button drives
                    // the kind's own inputs, never a conflicting Direct descriptor.
                    // Ramp / Incremental record Up then Down (see the sequential
                    // advance in RecordingCompleted). Invert On Hold records the
                    // single modifier. The per-direction pickers stay for manual
                    // edits, but there is only ever one Record button on the row.
                    var pk = mi.PrimaryKindSource;
                    if (pk != null && !mi.IsPrimaryDescriptor)
                    {
                        var firstTarget = pk.UsesUpDownKeys
                            ? RecorderService.ParamTarget.Up
                            : RecorderService.ParamTarget.Modifier;
                        _kindRecordMapping = mi;
                        _kindRecordStage = pk.UsesUpDownKeys ? KindRecStage.Up : KindRecStage.None;
                        mi.IsRecording = true;
                        _recorderService.StartRecordingExtraSourceParam(mi, pk, capturedPad.PadIndex, firstTarget);
                        if (_recorderService.IsRecording)
                        {
                            capturedPad.CurrentRecordingTarget = mi.TargetSettingName;
                            _viewModel.SetStatus(pk.UsesUpDownKeys
                                ? string.Format(Strings.Instance.Status_RecordKindUp_Format, mi.TargetLabel)
                                : string.Format(Strings.Instance.Status_RecordingPrompt_Format, mi.TargetLabel), persist: true);
                        }
                        else
                        {
                            mi.IsRecording = false;
                            _kindRecordMapping = null;
                            _kindRecordStage = KindRecStage.None;
                        }
                        return;
                    }

                    // Y axes: record neg (up in game) first due to NegateAxis inversion.
                    // For standard gamepad: TargetSettingName contains "AxisY".
                    // For Extended custom sticks: TargetSettingName is "RawAxisN" — check label for "Y".
                    //
                    // negRecording=true on Y axes is what makes ShouldAutoInvert
                    // return axisPositive (instead of !axisPositive) so an UP
                    // press records as non-inverted on the user-facing Y-axis
                    // convention. Any sibling record button on the same row
                    // (e.g. the per-source Record on an ExtraSource — see
                    // WireExtraSource below) must mirror this isYAxis check
                    // or the two buttons will record the same physical press
                    // with opposite Invert flags.
                    bool isYAxis = mi.HasNegDirection
                        && (mi.TargetSettingName.Contains("AxisY")
                            || mi.TargetLabel.EndsWith(" Y", StringComparison.Ordinal)
                            || mi.TargetSettingName == Engine.Data.MappingSetMigrator.MotionPitchTarget);
                    if (isYAxis)
                        _pendingNegMapping = mi;

                    _recorderService.StartRecording(mi, capturedPad.PadIndex,
                        negRecording: isYAxis);

                    // Only show arrow/flash if recording actually started (device available).
                    if (_recorderService.IsRecording)
                        capturedPad.CurrentRecordingTarget = isYAxis ? mi.NegSettingName : mi.TargetSettingName;
                }
            };
            mapping.StopRecordingRequested += (s, e) => StopRowRecording(capturedPad);

            // Mapping descriptor changes (inversion, half-axis, source) trigger autosave.
            mapping.PropertyChanged += (s, e) =>
            {
                // The user's own binding of a row, picked, recorded or
                // cleared, is the row as the user wants it, so whatever a
                // Bliss-Box port still owes the slot leaves it alone. A
                // reload sets these properties too, so only an edit counts.
                if (e.PropertyName is nameof(MappingItem.SourceDescriptor)
                        or nameof(MappingItem.NegSourceDescriptor)
                        or nameof(MappingItem.PrimarySourceDeviceGuid)
                    && !InputService.SuppressMappingEditPush && !InputService.VmMappingsStale)
                    DeviceService.KeepAuthoredRow(capturedPad.PadIndex, capturedPad.ActiveLayerMask, mapping.TargetSettingName, mapping.NegSettingName);

                if (e.PropertyName is nameof(MappingItem.SourceDescriptor)
                    or nameof(MappingItem.NegSourceDescriptor)
                    or nameof(MappingItem.IsInverted)
                    or nameof(MappingItem.IsHalfAxis)
                    or nameof(MappingItem.IsBidirectional)
                    or nameof(MappingItem.MappingDeadZone)
                    or nameof(MappingItem.GyroSensitivity)
                    or nameof(MappingItem.MouseCursorSensitivity)
                    or nameof(MappingItem.IrPointerSensitivity)
                    or nameof(MappingItem.Sensitivity)
                    or nameof(MappingItem.PrimarySourceDeviceGuid)
                    or nameof(MappingItem.CombineMode)
                    or nameof(MappingItem.CombineExpression)
                    or nameof(MappingItem.NoInherit)
                    or nameof(MappingItem.TrimDeadzone)
                    or nameof(MappingItem.TrimRate)
                    or nameof(MappingItem.TrimResetOnRelease)
                    or nameof(MappingItem.MotionResponse)
                    or nameof(MappingItem.MotionSpeed)
                    or nameof(MappingItem.MotionMinSpeed)
                    or nameof(MappingItem.MotionAngle)
                    or nameof(MappingItem.MotionDeadzone)
                    or nameof(MappingItem.InvertOutput)
                    or nameof(MappingItem.ParamAccel)
                    or nameof(MappingItem.ParamCurveExponent)
                    or nameof(MappingItem.ParamRangeOuter)
                    or nameof(MappingItem.ParamAntiDeadzone)
                    or nameof(MappingItem.ParamStickDeadZoneShape)
                    or nameof(MappingItem.ParamStickDeadZoneInner)
                    or nameof(MappingItem.GateDescriptor)
                    or nameof(MappingItem.Gate2Descriptor)
                    or nameof(MappingItem.TravelSteerDeviceGuid)
                    or nameof(MappingItem.ParamTravelCounts)
                    or nameof(MappingItem.ParamTravelCentering)
                    or nameof(MappingItem.ParamTravelReturnTime)
                    or nameof(MappingItem.ParamTravelSteer)
                    or nameof(MappingItem.ParamTravelSmoothingMs)
                    or nameof(MappingItem.ParamTravelLockAtSpeed)
                    or nameof(MappingItem.ParamMouseSpeedSensitivity)
                    or nameof(MappingItem.ParamMouseBackToCenter)
                    or nameof(MappingItem.ParamMousePositionAnchor)
                    or nameof(MappingItem.ParamAxisRelative))
                {
                    _settingsService.MarkDirty();

                    // Dirty-gate trap (#155): MarkDirty only schedules a
                    // 250 ms debounced save, so the domain MappingSet the
                    // engine reads (and that RefreshMappingsCore mirrors
                    // BACK into the VM) still holds the pre-edit value. If a
                    // reload fires inside that window (device select, layer
                    // switch, or a device blip on a churning rig), it
                    // reverts the just-made edit from the stale domain and
                    // the following save then persists the revert. Unchecking
                    // Reset on Release was lost exactly this way. Push the
                    // per-row-shape fields to the domain immediately, the
                    // same idiom device selection already uses, so the
                    // domain never trails the VM. The SuppressMappingEditPush
                    // guard skips this while RefreshMappingsCore is itself
                    // mutating the VM (its own setters raise PropertyChanged),
                    // so the push never re-enters mid-reload with a
                    // half-cleared row and clobbers the shared domain object.
                    if (!InputService.SuppressMappingEditPush
                        && e.PropertyName is nameof(MappingItem.CombineMode)
                        or nameof(MappingItem.CombineExpression)
                        or nameof(MappingItem.NoInherit)
                        or nameof(MappingItem.TrimDeadzone)
                        or nameof(MappingItem.TrimRate)
                        or nameof(MappingItem.TrimResetOnRelease)
                        or nameof(MappingItem.MotionResponse)
                        or nameof(MappingItem.MotionSpeed)
                        or nameof(MappingItem.MotionMinSpeed)
                        or nameof(MappingItem.MotionAngle)
                        or nameof(MappingItem.MotionDeadzone))
                        _settingsService.PushUiExtraSourcesIntoSlotMappingSets();
                }
            };

            // Phase 2C — wire record events for ExtraSources rows. New
            // sources added to the collection get the same wiring so
            // their per-row record buttons trigger cross-device recording
            // through the parent MappingItem.
            //
            // negRecording parity with the primary Record button (see the
            // mapping.StartRecordingRequested handler above): Y-axis targets
            // pass negRecording=true so ShouldAutoInvert returns axisPositive
            // (rather than !axisPositive) for a Y-axis target. Without this
            // the extra source records an UP press as Invert=true (the
            // !axisPositive branch) while the primary records the same UP
            // press as Invert=false (the axisPositive branch). The two
            // record buttons on the same row are supposed to agree on the
            // convention; the parameter has to match.
            void WireExtraSource(MappingSourceItem msi)
            {
                msi.StartRecordingRequested += (s, e) =>
                {
                    DropOtherDirection();
                    bool isYAxisExtra = mapping.HasNegDirection
                        && (mapping.TargetSettingName.Contains("AxisY")
                            || mapping.TargetLabel.EndsWith(" Y", StringComparison.Ordinal)
                            || mapping.TargetSettingName == Engine.Data.MappingSetMigrator.MotionPitchTarget);
                    _recorderService.StartRecordingExtraSource(mapping, msi, capturedPad.PadIndex,
                        negRecording: isYAxisExtra);
                };
                msi.StopRecordingRequested += (s, e) => StopRowRecording(capturedPad);
                // Record on an added source whose mode reads keys takes them
                // in turn, Up and then Down, or the modifier: the sequence the
                // first source's Record runs, here for this source. The
                // completion handler advances it by the row and the source the
                // key landed on, so it needs no word of which source began it.
                msi.StartKeysRecordingRequested += (s, e) =>
                {
                    DropOtherDirection();
                    if (_kindRecordMapping != null && !ReferenceEquals(_kindRecordMapping, mapping))
                        _kindRecordMapping.IsRecording = false;
                    _kindRecordMapping = mapping;
                    _kindRecordStage = msi.UsesUpDownKeys ? KindRecStage.Up : KindRecStage.None;
                    _recorderService.StartRecordingExtraSourceParam(mapping, msi, capturedPad.PadIndex,
                        msi.UsesUpDownKeys ? RecorderService.ParamTarget.Up : RecorderService.ParamTarget.Modifier);
                    if (!_recorderService.IsRecording)
                    {
                        _kindRecordMapping = null;
                        _kindRecordStage = KindRecStage.None;
                    }
                };
                msi.StartParamRecordingRequested += (s, e) =>
                {
                    DropOtherDirection();
                    // One key alone ends a sequence that was waiting for its
                    // next key, or its completion would run on to that key.
                    if (_kindRecordMapping != null)
                    {
                        _kindRecordMapping.IsRecording = false;
                        _kindRecordMapping = null;
                        _kindRecordStage = KindRecStage.None;
                    }
                    var t = e.Target switch
                    {
                        MappingSourceItem.ParamRecordTarget.Up       => RecorderService.ParamTarget.Up,
                        MappingSourceItem.ParamRecordTarget.Down     => RecorderService.ParamTarget.Down,
                        MappingSourceItem.ParamRecordTarget.Modifier => RecorderService.ParamTarget.Modifier,
                        _ => RecorderService.ParamTarget.None,
                    };
                    _recorderService.StartRecordingExtraSourceParam(mapping, msi, capturedPad.PadIndex, t);
                };
                msi.PropertyChanged += (s, e) =>
                {
                    // Picking another source keeps the row, as the primary's
                    // pick does, and so does a stateful kind or its keys,
                    // which carry no descriptor of their own (Ramp,
                    // Incremental, Invert on Hold).
                    if (e.PropertyName is nameof(MappingSourceItem.DeviceGuid)
                            or nameof(MappingSourceItem.Descriptor)
                            or nameof(MappingSourceItem.Kind)
                            or nameof(MappingSourceItem.ParamUp)
                            or nameof(MappingSourceItem.ParamDown)
                            or nameof(MappingSourceItem.ParamModifier)
                            or nameof(MappingSourceItem.ParamUpDeviceGuid)
                            or nameof(MappingSourceItem.ParamDownDeviceGuid)
                            or nameof(MappingSourceItem.ParamModifierDeviceGuid)
                        && !InputService.SuppressMappingEditPush && !InputService.VmMappingsStale)
                        DeviceService.KeepAuthoredRow(capturedPad.PadIndex, capturedPad.ActiveLayerMask, mapping.TargetSettingName, mapping.NegSettingName);
                    if (e.PropertyName is nameof(MappingSourceItem.DeviceGuid)
                        or nameof(MappingSourceItem.Descriptor)
                        or nameof(MappingSourceItem.DescriptorDeviceGuid)
                        or nameof(MappingSourceItem.Invert)
                        or nameof(MappingSourceItem.HalfAxis)
                        or nameof(MappingSourceItem.Bidirectional)
                        or nameof(MappingSourceItem.DeadZone)
                        or nameof(MappingSourceItem.GyroSensitivity)
                        or nameof(MappingSourceItem.MouseCursorSensitivity)
                        or nameof(MappingSourceItem.IrPointerSensitivity)
                        or nameof(MappingSourceItem.Sensitivity)
                        or nameof(MappingSourceItem.Kind)
                        or nameof(MappingSourceItem.ParamUp)
                        or nameof(MappingSourceItem.ParamDown)
                        or nameof(MappingSourceItem.ParamRate)
                        or nameof(MappingSourceItem.ParamSticky)
                        or nameof(MappingSourceItem.ParamMin)
                        or nameof(MappingSourceItem.ParamMax)
                        or nameof(MappingSourceItem.ParamModifier)
                        or nameof(MappingSourceItem.ParamUpDeviceGuid)
                        or nameof(MappingSourceItem.ParamDownDeviceGuid)
                        or nameof(MappingSourceItem.ParamModifierDeviceGuid)
                        or nameof(MappingSourceItem.ParamAttackTime)
                        or nameof(MappingSourceItem.ParamReleaseTime)
                        or nameof(MappingSourceItem.ParamAutocenter)
                        or nameof(MappingSourceItem.ParamReverseMultiplier)
                        or nameof(MappingSourceItem.ParamRapidTriggerDistance)
                        or nameof(MappingSourceItem.InvertOutput)
                        or nameof(MappingSourceItem.ParamAccel)
                        or nameof(MappingSourceItem.ParamCurveExponent)
                        or nameof(MappingSourceItem.ParamRangeOuter)
                        or nameof(MappingSourceItem.ParamAntiDeadzone)
                        or nameof(MappingSourceItem.ParamStickDeadZoneShape)
                        or nameof(MappingSourceItem.ParamStickDeadZoneInner)
                        or nameof(MappingSourceItem.GateDescriptor)
                        or nameof(MappingSourceItem.Gate2Descriptor)
                        or nameof(MappingSourceItem.TravelSteerDeviceGuid)
                        or nameof(MappingSourceItem.ParamTravelCounts)
                        or nameof(MappingSourceItem.ParamTravelCentering)
                        or nameof(MappingSourceItem.ParamTravelReturnTime)
                        or nameof(MappingSourceItem.ParamTravelSteer)
                        or nameof(MappingSourceItem.ParamTravelSmoothingMs)
                        or nameof(MappingSourceItem.ParamTravelLockAtSpeed)
                        or nameof(MappingSourceItem.ParamMouseSpeedSensitivity)
                        or nameof(MappingSourceItem.ParamMouseBackToCenter)
                        or nameof(MappingSourceItem.ParamMousePositionAnchor)
                        or nameof(MappingSourceItem.ParamAxisRelative))
                        _settingsService.MarkDirty();
                };
            }
            foreach (var msi in mapping.ExtraSources) WireExtraSource(msi);
            // The primary's kind holder (#111 follow-up) records its Up/Down/Modifier
            // keys and marks dirty through the same wiring as an extra source.
            if (mapping.PrimaryKindSource != null) WireExtraSource(mapping.PrimaryKindSource);
            mapping.ExtraSources.CollectionChanged += (s, e) =>
            {
                if (e.NewItems != null)
                    foreach (MappingSourceItem msi in e.NewItems)
                        WireExtraSource(msi);
                // Adding or removing a source binds the row too.
                if (!InputService.SuppressMappingEditPush && !InputService.VmMappingsStale)
                    DeviceService.KeepAuthoredRow(capturedPad.PadIndex, capturedPad.ActiveLayerMask, mapping.TargetSettingName, mapping.NegSettingName);
                _settingsService.MarkDirty();
            };
            // Clear on a row that held nothing changes no property above, and
            // is the user's word on the row all the same.
            mapping.Cleared += (s, e) =>
            {
                if (!InputService.SuppressMappingEditPush && !InputService.VmMappingsStale
                    && DeviceService.KeepAuthoredRow(capturedPad.PadIndex, capturedPad.ActiveLayerMask, mapping.TargetSettingName, mapping.NegSettingName))
                    _settingsService.MarkDirty();
            };
        }

        /// <summary>True when a mapping descriptor names an analog axis or
        /// slider (with or without an I/H prefix) — a continuous input, not
        /// a button / POV / touchpad. Used to decide whether a stick-quadrant
        /// recording should be added alongside the primary as an extra source
        /// instead of overwriting it.</summary>
        private static bool DescriptorIsAnalogAxis(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return false;
            string d = descriptor;
            if (d.StartsWith("IH", StringComparison.OrdinalIgnoreCase))
                d = d.Substring(2);
            else if (d.StartsWith("I", StringComparison.OrdinalIgnoreCase) && d.Length > 1 && !char.IsDigit(d[1])
                     && !PadForge.Engine.Common.Mapping.SourceCoercion.IsPrefixExemptDescriptor(d))
                d = d.Substring(1);
            else if (d.StartsWith("H", StringComparison.OrdinalIgnoreCase) && d.Length > 1 && !char.IsDigit(d[1]))
                d = d.Substring(1);
            // "Axis N" / "Slider N" plus the abstract Gamepad sticks /
            // triggers that canonicalize to one (#9), so a recording over
            // an alias primary joins it instead of overwriting it.
            return PadForge.Engine.Common.Mapping.SourceCoercion.IsGenericSensitivityDescriptor(d);
        }

        private void WireMacroRecording(MacroItem macro, int padIndex)
        {
            macro.RecordTriggerRequested += (s, e) =>
            {
                if (s is MacroItem mi)
                {
                    if (mi.IsRecordingTrigger)
                        _inputService.StartMacroTriggerRecording(mi, padIndex);
                    else
                        _inputService.StopMacroTriggerRecording();
                }
            };

            // Wire per-variable RecordRequested for the custom-expression
            // editor, both for variables present at load time and for any
            // added later via the "+ Add Variable" button.
            foreach (var v in macro.TriggerExpressionVariables)
                WireExpressionVariableRecording(v, padIndex);
            macro.TriggerExpressionVariables.CollectionChanged += (s, e) =>
            {
                if (e.NewItems != null)
                    foreach (MacroExpressionVariable v in e.NewItems)
                        WireExpressionVariableRecording(v, padIndex);
            };

            // Wire per-action device-axis source recording (the volume /
            // mouse / pressure-turbo pickers' Record buttons), same
            // load-time-plus-added pattern as the variables above.
            foreach (var a in macro.Actions)
                WireActionAxisSourceRecording(a, padIndex);
            macro.Actions.CollectionChanged += (s, e) =>
            {
                if (e.NewItems != null)
                    foreach (MacroAction a in e.NewItems)
                        WireActionAxisSourceRecording(a, padIndex);
            };
        }

        private void WireActionAxisSourceRecording(MacroAction action, int padIndex)
        {
            if (action == null) return;
            action.RecordSourceRequested += (s, e) =>
            {
                if (s is not MacroAction a) return;
                if (a.IsRecordingSource)
                    _inputService.StartMacroActionAxisRecording(a, padIndex);
                else
                    _inputService.StopMacroActionAxisRecording();
            };
        }

        private void WireExpressionVariableRecording(MacroExpressionVariable variable, int padIndex)
        {
            if (variable == null) return;
            variable.RecordRequested += (s, e) =>
            {
                if (s is not MacroExpressionVariable v) return;
                if (v.IsRecording)
                    _inputService.StartExpressionVariableRecording(v, padIndex);
                else
                    _inputService.StopExpressionVariableRecording();
            };
        }

        /// <summary>
        /// Wires a macro and its actions to trigger auto-save on any property change.
        /// </summary>
        private void WireMacroDirty(MacroItem macro)
        {
            macro.PropertyChanged += (s, e) => _settingsService.MarkDirty();
            foreach (var action in macro.Actions)
                action.PropertyChanged += (s, e) => _settingsService.MarkDirty();
            macro.Actions.CollectionChanged += (s, e) =>
            {
                if (e.NewItems != null)
                    foreach (MacroAction action in e.NewItems)
                        action.PropertyChanged += (s2, e2) => _settingsService.MarkDirty();
                _settingsService.MarkDirty();
            };
            // Custom-expression variables: any rebind should mark the
            // settings file dirty so the new binding round-trips through
            // SaveToFile.
            foreach (var v in macro.TriggerExpressionVariables)
                v.PropertyChanged += (s, e) => _settingsService.MarkDirty();
            macro.TriggerExpressionVariables.CollectionChanged += (s, e) =>
            {
                if (e.NewItems != null)
                    foreach (MacroExpressionVariable v in e.NewItems)
                        v.PropertyChanged += (s2, e2) => _settingsService.MarkDirty();
                _settingsService.MarkDirty();
            };
        }

        private void OnThemeChanged(object sender, int themeIndex)
        {
            // ThemeManager is the one place a look is put on (#591):
            // PadForge's own look of that index, or the picked theme over its
            // own base. It pins Ember after the theme apply (#175), and its
            // Applied event re-evaluates the steel ground.
            PadForge.Common.Themes.ThemeManager.Apply(themeIndex, _viewModel.Settings.SelectedThemeId);
        }

        // Ember steel ground is a dark-theme surface. In Light the Mica
        // backdrop stands alone (#175).
        private void UpdateSteelLayer()
        {
            bool dark = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme()
                        == Wpf.Ui.Appearance.ApplicationTheme.Dark;
            SteelLayer.Visibility = dark ? Visibility.Visible : Visibility.Collapsed;
        }

        // ─────────────────────────────────────────────
        //  System tray
        // ─────────────────────────────────────────────

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ChangeWindowMessageFilter(uint message, uint dwFlag);

        private const uint MSGFLT_ADD = 1;

        private void SetupNotifyIcon()
        {
            // Explorer sends "TaskbarCreated" to every top-level window when its
            // taskbar comes up, at sign-in and after Explorer restarts, and the
            // tray icon adds itself again on it (WinForms NotifyIcon,
            // WmTaskbarCreated). Explorer runs without administrator rights and
            // PadForge with them, so Windows keeps that message out until it is
            // let through (UIPI). Without it, an icon added before the taskbar
            // is up, which a start at sign-in can do, never shows. Only this
            // message is let through, to every window of the process, as
            // AutoHotkey lets WM_CANCELMODE through (AutoHotkey.cpp).
            ChangeWindowMessageFilter(RegisterWindowMessage("TaskbarCreated"), MSGFLT_ADD);
            _notifyIcon = new System.Windows.Forms.NotifyIcon();
            _notifyIcon.Text = Strings.Instance.Common_PadForge;

            // Load icon from the running executable.
            var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(exePath))
                _notifyIcon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);

            // Use WPF ContextMenu for themed tray menu (no WinForms ContextMenuStrip).
            _notifyIcon.MouseClick += (s, e) =>
            {
                if (e.Button == System.Windows.Forms.MouseButtons.Right)
                    Dispatcher.BeginInvoke(() => ShowTrayContextMenu());
            };

            // Double-click to restore.
            _notifyIcon.DoubleClick += (s, e) => RestoreFromTray();
        }

        /// <summary>Invisible helper window that keeps WPF UI styles available for the tray context menu
        /// even when the main window is hidden.</summary>
        private Window _trayMenuHost;

        private void ShowTrayContextMenu()
        {
            // Ensure the invisible host window exists so the context menu inherits WPF UI styles.
            if (_trayMenuHost == null)
            {
                _trayMenuHost = new Window
                {
                    Width = 0, Height = 0,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    AllowsTransparency = true,
                    Opacity = 0,
                };
                _trayMenuHost.Show();
            }

            var menu = new System.Windows.Controls.ContextMenu
            {
                PlacementTarget = _trayMenuHost,
                Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            };

            // One list for the menu and the catalog's entries (#600).
            foreach (var item in PadForge.Services.Catalog.TrayMenu.Items)
            {
                // Mark the Recording shows only while a problem recording
                // runs or the last minute is kept (#600), and Stop Remote
                // Play while somebody watches.
                if (!PadForge.Services.Catalog.TrayMenu.Shows(item.Key)) continue;
                if (item.SeparatorBefore) menu.Items.Add(new System.Windows.Controls.Separator());
                var menuItem = new System.Windows.Controls.MenuItem
                {
                    Header = Strings.Get(item.StringKey),
                    FontWeight = item.Bold ? FontWeights.SemiBold : FontWeights.Normal,
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(menuItem, "Tray_" + item.Key);
                PadForge.Common.Reach.SetClass(menuItem, item.Reach);
                menuItem.Click += item.Key switch
                {
                    "Show" => (s, e) => RestoreFromTray(),
                    "Exit" => (s, e) => ExitFromTray(),
                    "Mark" => (s, e) => Services.ProblemRecorder.Instance.Mark(),
                    "StopRemotePlay" => (s, e) => _viewModel.Dashboard.RemotePlay.StopAllCommand.Execute(null),
                    _ => throw new InvalidOperationException("The tray menu has no work for " + item.Key + "."),
                };
                menu.Items.Add(menuItem);
            }

            menu.IsOpen = true;
        }

        private void OnStateChanged(object sender, EventArgs e)
        {
            // A window in its shutdown stays where the user can see it: the
            // close shows it under the shutdown overlay and has let go of the
            // tray icon, as RestoreFromTray says.
            if (WindowState == WindowState.Minimized && _viewModel.Settings.MinimizeToTray && !_shutdownStarted)
            {
                Hide();
                if (_notifyIcon != null) _notifyIcon.Visible = true;
            }

            // Persist window state (Normal or Maximized, not Minimized).
            if (WindowState != WindowState.Minimized)
            {
                _viewModel.Settings.MainWindowState = (int)WindowState;
                _settingsService.MarkDirty();
            }
        }

        private void OnLocationOrSizeChanged(object sender, EventArgs e)
        {
            // Only save when in Normal state (Maximized position/size is system-managed).
            if (WindowState != WindowState.Normal) return;
            var mw = _viewModel.Settings;
            mw.MainWindowLeft = Left;
            mw.MainWindowTop = Top;
            mw.MainWindowWidth = Width;
            mw.MainWindowHeight = Height;
            _settingsService.MarkDirty();
        }

        private bool _isRestoring;

        /// <param name="forceForward">Whether a full-screen window is pushed
        /// over the others, as the tray's own Show does. A caller's show
        /// takes the front only with the right it lent (CallerShow).</param>
        private void RestoreFromTray(bool forceForward = true)
        {
            // Reentrancy only. This used to bail on visibility as well, but a
            // window minimized to the TASKBAR is still visible by the toolkit's
            // reckoning, so with Always Show in System Tray on, the tray's Show
            // and its double-click did nothing at all.
            if (_isRestoring) return;
            // A window in its shutdown is never brought back: the close shows
            // it itself, under the shutdown overlay, and has let go of the
            // tray icon. A second start's show, maximize, the window hotkey
            // and an assistant's bring-forward all reach this, and one that
            // came during a shutdown threw on the gone icon (2026-11-26).
            if (_shutdownStarted) return;
            _isRestoring = true;
            try
            {
                bool wasHidden = !IsVisible;
                if (_isFullScreen)
                    WindowStyle = WindowStyle.None;
                if (wasHidden) Show();
                // Only a hidden or minimized window needs a state change. A
                // visible background window keeps whatever state it has, or
                // bringing it forward would un-maximize it.
                if (wasHidden || WindowState == WindowState.Minimized)
                    WindowState = _isFullScreen ? WindowState.Maximized : WindowState.Normal;
                Activate();
                // (#439) The icon stays up with Always Show in System Tray on, so
                // Exit in its menu is one click away without closing the window.
                if (_notifyIcon != null) _notifyIcon.Visible = _viewModel.Settings.AlwaysShowTrayIcon;
                if (_isFullScreen && forceForward)
                    ForceToForeground(new System.Windows.Interop.WindowInteropHelper(this).Handle);

                // Re-apply theme so TitleBar ButtonsForeground updates (stale when
                // the window was never rendered, e.g. start-minimized-to-tray).
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
                {
                    OnThemeChanged(this, _viewModel.Settings.SelectedThemeIndex);

                    // Re-install the constructor's binding rather than clearing
                    // the property: there is no markup binding underneath to fall
                    // back to, so clearing destroyed the only one and the white
                    // fallback that followed became a permanent local value the
                    // theme could never overwrite. The icon then stayed white in
                    // the light theme for the rest of the session after any tray
                    // restore.
                    FullScreenIcon.SetBinding(System.Windows.Controls.TextBlock.ForegroundProperty,
                        new System.Windows.Data.Binding(nameof(AppTitleBar.ButtonsForeground)) { Source = AppTitleBar });
                });
            }
            finally { _isRestoring = false; }
        }

        // ─────────────────────────────────────────────
        //  Copy / Paste / Copy From
        // ─────────────────────────────────────────────

        private void OnCopySettings(PadViewModel padVm)
        {
            var ps = _inputService.GetCurrentPadSetting(padVm.PadIndex);
            if (ps == null && !SettingsManager.SlotCreated[padVm.PadIndex])
            {
                _viewModel.SetStatus(Strings.Instance.Status_NoDeviceToCopyFrom, persist: true);
                return;
            }

            try
            {
                ps = SlotAppearancePersistence.CreateClipboardSetting(padVm, ps);
                var copyOutputType = padVm.OutputType;
                bool copyIsExtended = copyOutputType is VirtualControllerType.Extended
                    or VirtualControllerType.Nintendo
                    /* raw-surface types always use the dynamic layout */;
                // The profile names a lettered slot's wire, which a Paste onto
                // another layout reads its raw rows by.
                ps.SlotProfileId = padVm.ProfileId;

                // Snapshot the slot's full MappingSet so Copy → Paste carries
                // every device's contribution — not just the slot's currently-
                // selected device's slice. Preserves source DeviceGuids so a
                // multi-device slot round-trips intact. The device-scoped slice
                // is dropped to keep the paste path unambiguous; the whole-slot
                // snapshot supersedes it.
                ps.SlotMultiSourceRows = InputService.ExtractAllRowsForSlot(padVm.PadIndex);
                ps.DeviceScopedMultiSourceRows = null;

                // Bundle the per-slot config tabs (Lighting / Adaptive Triggers /
                // Mic LED / Player LED / audio-reactive / palette for PlayStation,
                // custom layout for Extended, CC + note layout for MIDI). These
                // live on PadViewModel, not PadSetting, so the clipboard JSON
                // carries them as opaque DTO-serialized strings on PadSetting and
                // OnPasteSettings unpacks + applies via SettingsService.
                var jsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = false };
                var psConfigs = SlotAppearancePersistence.FilterClipboardDeviceConfigs(ps,
                    _settingsService.BuildDeviceConfigSnapshotForSlot(padVm.PadIndex));
                if (psConfigs != null && psConfigs.Length > 0)
                    ps.SlotDeviceConfigsJson = System.Text.Json.JsonSerializer.Serialize(psConfigs, jsonOpts);
                var extCfg = _settingsService.BuildExtendedConfigSnapshotForSlot(padVm.PadIndex);
                if (extCfg != null)
                    ps.SlotExtendedConfigJson = System.Text.Json.JsonSerializer.Serialize(extCfg, jsonOpts);
                var midiCfg = _settingsService.BuildMidiConfigSnapshotForSlot(padVm.PadIndex);
                if (midiCfg != null)
                    ps.SlotMidiConfigJson = System.Text.Json.JsonSerializer.Serialize(midiCfg, jsonOpts);
                var kbmCfg = _settingsService.BuildKbmConfigSnapshotForSlot(padVm.PadIndex);
                if (kbmCfg != null)
                    ps.SlotKbmConfigJson = System.Text.Json.JsonSerializer.Serialize(kbmCfg, jsonOpts);

                // Carry the slot's shift authoring (activators + Base appearance)
                // so Copy / Paste includes shift layers like Copy From (#119).
                ps.SlotShiftActivatorsJson = InputService.BuildShiftLayerSnapshotJson(padVm.PadIndex);

                // Carry the slot's menus (#9 B-17) the same way. Menus live on
                // the MappingSet like shift authoring, so Copy must snapshot
                // them or Paste loses the menu editor.
                ps.SlotMenusJson = InputService.BuildMenusSnapshotJson(padVm.PadIndex);

                // And the last of the MappingSet's not-Rows family: rumble
                // audio (#236), gamepad SOCD (#240) and Keep Awake (#270).
                // Every other container copy already carried these. The
                // clipboard did not, so Copy / Paste dropped three cards while
                // the tooltip claimed to carry all settings. The row-paste
                // path re-seeds the DESTINATION's copies across the fresh-set
                // swap, which is correct on its own and reads as a deliberate
                // exclusion until you look for the carry leg and find none.
                ps.SlotSetExtrasJson = InputService.BuildSlotSetExtrasJson(padVm.PadIndex);

                // And the slot's macros, through the same envelope the Macros
                // tab's own clipboard uses (#112). They were left out when the
                // Macros tab sat visibly apart and the omission explained
                // itself. It no longer does: the tooltip says all settings and
                // every other whole-slot transfer carries them.
                //
                // ALWAYS written, even when the slot has none, because Paste
                // replaces. A source with zero macros must produce a
                // destination with zero macros, the same way an empty rows
                // list does. Writing the field only when non-empty would make
                // "copy a clean slot over a busy one" keep the busy slot's
                // macros, which is the append semantics this leg exists to
                // avoid. Absence of the field still means "older clipboard,
                // leave mine alone" on the paste side.
                var macroData = new List<MacroData>(padVm.Macros.Count);
                foreach (var m in padVm.Macros)
                    macroData.Add(SettingsService.BuildMacroDataForMacro(m, padVm.PadIndex));
                ps.SlotMacrosJson = SettingsService.SerializeMacrosToClipboard(macroData.ToArray(), padVm.SlotMenus());

                // Bundle EVERY device's PadSetting on the source slot so
                // per-device tuning (deadzones, sensitivity, FFB, Gyro,
                // TouchpadSettings) round-trips for all devices, not just
                // the currently-selected one. Paste matches each entry to
                // a target-slot device by InstanceGuid first, ProductGuid
                // fallback. Outer `ps` still carries the selected device's
                // tuning for legacy compat with older paste payloads.
                var perDevice = InputService.BuildPerDeviceSettingsSnapshot(
                    padVm.PadIndex, copyOutputType, copyIsExtended);
                ps.SlotPerDeviceSettingsJson = System.Text.Json.JsonSerializer.Serialize(
                    perDevice ?? Array.Empty<PadForge.Engine.Data.PerDeviceSettingsEntry>(), jsonOpts);

                PadForge.Common.ShellLaunch.SetClipboardText(ps.ToJson(copyOutputType, copyIsExtended));
                _viewModel.StatusText = Strings.Instance.Status_SettingsCopied;
            }
            catch (Exception ex)
            {
                _viewModel.SetStatus(string.Format(Strings.Instance.Status_CopyFailed_Format, ex.Message), persist: true);
            }
        }

        /// <param name="given">The text a program's Paste carries, the text
        /// its question card read (#600). A person's Paste carries none and
        /// reads the clipboard here.</param>
        private void OnPasteSettings(PadViewModel padVm, PasteTextEventArgs given = null)
        {
            try
            {
                string json = given != null ? given.Text : Clipboard.GetText();
                var ps = PadSetting.FromJson(json,
                    out VirtualControllerType srcType, out bool srcIsExtended);
                if (ps == null)
                {
                    _viewModel.SetStatus(Strings.Instance.Status_InvalidClipboard, persist: true);
                    return;
                }

                SlotAppearancePersistence.ApplyClipboardSetting(padVm, ps);

                var targetType = padVm.OutputType;
                bool targetIsExtended = targetType is VirtualControllerType.Extended
                    or VirtualControllerType.Nintendo
                    /* raw-surface types always use the dynamic layout */;

                // Whole-slot snapshot → replace the target's MappingSet
                // wholesale BEFORE the PadSetting tuning copy. Preserves
                // source DeviceGuids so a paste onto a slot with the same
                // devices restores both devices' contributions. The
                // ApplyPadSettingToCurrentDeviceTranslated call below would
                // otherwise route only the device-scoped slice through
                // ApplyMultiSourceRowsToCurrentDevice, retargeting all
                // sources onto the currently-selected device.
                // From a slot of another layout the Base rows land by
                // position and the target keeps its shift layers
                // (InputService.ReplaceBaseRowsTranslated).
                //
                // The table replaces this slot's whole on a shared layout,
                // but for a Nintendo slot against a Valve one, whose rows
                // land by placement like any two layouts' (copiesWhole).
                // Copied whole from another wire of the same pads, a Switch
                // 2 Pro's onto a Switch Pro's, everything in it that names
                // a raw position moves by role (wire), where an index names
                // another control.
                var targetLayout = InputService.SlotLayoutOf(padVm);
                var copiedFrom = InputService.ClipboardSlotLayout(ps, srcType, srcIsExtended);
                bool copiesWhole = InputService.CopiesWhole(copiedFrom, targetLayout);
                var wire = InputService.WireMoveOf(copiedFrom, targetLayout);
                var layersBefore = PadForge.Views.PadPage.DeclaredLayers(padVm.PadIndex);
                var menusBefore = padVm.SlotMenus();
                InputService.ApplySlotRowsFromClipboard(padVm.PadIndex, ps,
                    srcType, srcIsExtended, InputService.SlotLayoutOf(padVm));

                // Apply the slot's shift authoring (activators + Base appearance)
                // on a same-layout paste, after the row replace above rebuilt the
                // MappingSet. Matches Copy From so shift layers round-trip (#119).
                if (!string.IsNullOrEmpty(ps.SlotShiftActivatorsJson) && copiesWhole)
                {
                    InputService.ApplyShiftLayerSnapshotJson(padVm.PadIndex, ps.SlotShiftActivatorsJson);
                }
                // A pasted layer whose name the slot had no layer under starts
                // without the gyro activation and key colors a layer gone
                // before left there. The device settings below carry the
                // pasted ones.
                PadForge.Views.PadPage.DropLeftoversOfNewLayers(padVm.PadIndex, layersBefore, _viewModel.Pads);

                // Restore the slot's menus after the row replace, same gate and
                // ordering as the shift authoring above. Wiped otherwise: the
                // fresh rows-only MappingSet from ApplySlotMappingSetFromRows
                // carries no menus (#9 B-17 clipboard round-trip).
                if (!string.IsNullOrEmpty(ps.SlotMenusJson) && copiesWhole)
                {
                    InputService.ApplyMenusSnapshotJson(padVm.PadIndex, ps.SlotMenusJson);
                    // An older clipboard carries no macros and leaves this
                    // slot's own, whose Open Menu steps then follow its menus by
                    // name (#630).
                    padVm.SettleOpenMenus(padVm.Macros, menusBefore);
                }

                // Rumble audio, gamepad SOCD and Keep Awake, same ordering as
                // the two above and for the same reason. NOT gated on the
                // layout out here: only SOCD's pair grammar is slot-type
                // dependent, so the gate is passed IN and applied to that
                // field alone. Blanket-gating this the way menus are would
                // drop a bass-shaker setup on any cross-type paste for a
                // reason that has nothing to do with bass shakers.
                if (!string.IsNullOrEmpty(ps.SlotSetExtrasJson))
                {
                    InputService.ApplySlotSetExtrasJson(padVm.PadIndex, ps.SlotSetExtrasJson,
                        copiesWhole, wire);
                }

                // Macros. REPLACE, not append: every other surface this paste
                // touches (rows, shift, menus, the config bags, the three
                // cards above) replaces, and a paste that replaced everything
                // except macros would double the list on every re-paste. The
                // macro list's own Copy From appends, but that is an explicit
                // "add these to mine"; slot Paste is "make this slot look like
                // that one". A payload with no macros clears the destination's
                // for the same reason an empty rows list does.
                //
                // Each macro goes through the same load and layer re-scope the
                // single-macro paste and Copy From use (audit 2026-07-25 C8).
                // The trigger bits travel VERBATIM: what the destination type
                // sets is the display style, the custom-button width and the raw
                // profile id, not the button values, so an Xbox to Extended copy
                // keeps the source's trigger buttons and may read as inert until
                // it is re-bound. A layer the destination does not declare is
                // dropped rather than left gating the macro on a foreign slot's
                // layer, an Open Menu step takes the destination's menu of the
                // same name, and the trigger device travels verbatim too: the
                // runtime treats a device that is not on the slot as inert.
                ApplySlotMacrosFromClipboard(padVm, ps.SlotMacrosJson);

                _inputService.ApplyPadSettingToCurrentDeviceTranslated(
                    padVm.PadIndex, ps,
                    srcType, srcIsExtended,
                    targetType, targetIsExtended, copiedFrom: copiedFrom);

                // Unpack the per-slot config tabs that traveled through the
                // clipboard JSON as opaque strings on PadSetting. Same semantics
                // as the in-process Copy From: device features copy whatever
                // the slot types (physical-device passthrough), a device the
                // source slot lacked keeps its own Control This Device's
                // Lighting switch and Lighting Hold, and Extended / MIDI are
                // gated on matching slot type by their Apply methods.
                if (!string.IsNullOrEmpty(ps.SlotDeviceConfigsJson))
                {
                    try
                    {
                        var psConfigs = System.Text.Json.JsonSerializer.Deserialize<ViewModels.DeviceSlotConfigData[]>(ps.SlotDeviceConfigsJson);
                        _settingsService.ApplyDeviceSlotConfigsToSlot(padVm.PadIndex,
                            SlotAppearancePersistence.FilterClipboardDeviceConfigs(ps, psConfigs));
                    }
                    catch { /* malformed payload — Lighting tab paste skipped */ }
                }
                if (!string.IsNullOrEmpty(ps.SlotExtendedConfigJson))
                {
                    try
                    {
                        var extCfg = System.Text.Json.JsonSerializer.Deserialize<ViewModels.ExtendedSlotConfigData>(ps.SlotExtendedConfigJson);
                        _settingsService.ApplyExtendedConfigToSlot(padVm.PadIndex, extCfg);
                    }
                    catch { /* malformed payload — Extended layout paste skipped */ }
                }
                if (!string.IsNullOrEmpty(ps.SlotMidiConfigJson))
                {
                    try
                    {
                        var midiCfg = System.Text.Json.JsonSerializer.Deserialize<ViewModels.MidiSlotConfigData>(ps.SlotMidiConfigJson);
                        _settingsService.ApplyMidiConfigToSlot(padVm.PadIndex, midiCfg);
                    }
                    catch { /* malformed payload — MIDI layout paste skipped */ }
                }
                if (!string.IsNullOrEmpty(ps.SlotKbmConfigJson))
                {
                    try
                    {
                        var kbmCfg = System.Text.Json.JsonSerializer.Deserialize<ViewModels.KbmSlotConfigData>(ps.SlotKbmConfigJson);
                        _settingsService.ApplyKbmConfigToSlot(padVm.PadIndex, kbmCfg);
                    }
                    catch { /* malformed payload, SOCD paste skipped */ }
                }

                // Restore each source device's tuning by instance GUID, then by
                // product GUID for another unit of the same model. Unmatched
                // entries are skipped. An explicit empty list carries no device
                // tuning. Older payloads retain their top-level settings.
                if (!string.IsNullOrEmpty(ps.SlotPerDeviceSettingsJson))
                {
                    try
                    {
                        var perDevice = System.Text.Json.JsonSerializer.Deserialize<
                            PadForge.Engine.Data.PerDeviceSettingsEntry[]>(ps.SlotPerDeviceSettingsJson);
                        _inputService.ApplyPerDeviceSettingsToSlot(padVm.PadIndex, perDevice,
                            srcType, srcIsExtended, targetType, targetIsExtended, copiedFrom);
                    }
                    catch { /* malformed payload, per-device paste skipped */ }
                }

                // Rebuild the shift-layer tab strip so pasted layers show up
                // immediately instead of being invisible until relaunch (#119).
                var pastedMs = SettingsManager.SlotMappingSets != null
                    && padVm.PadIndex >= 0 && padVm.PadIndex < SettingsManager.SlotMappingSets.Length
                    ? SettingsManager.SlotMappingSets[padVm.PadIndex] : null;
                padVm.RebuildLayerTabs(pastedMs?.ShiftActivators);
                // Refresh the menu editor from the restored set so pasted menus
                // show up immediately instead of staying invisible until relaunch.
                padVm.ReloadMenus();
                // Same for the Bass Shakers group (#236). The data flow used to
                // be that the paste preserved the DESTINATION's config, so
                // this reload only re-anchored the card onto the fresh set.
                // It now carries the SOURCE's (ApplySlotSetExtrasJson), so the
                // reload is what makes the pasted shaker setup visible without
                // a relaunch, the same job it does for menus above.
                padVm.ReloadRumbleAudio();
                // And the SOCD card (#240), same lifetime.
                padVm.ReloadSocd();
                // Keep Awake (#270) reads MappingSet.KeepAwake* through
                // getters on the live set, so it needs the same nudge the
                // three cards above do. It was absent from this list only
                // because nothing used to change those fields on a paste.
                padVm.ReloadKeepAwake();

                // The shaker RENDERER has to hear about the new config too,
                // not only the card. ReloadRumbleAudio is a view refresh, and
                // ReconcileCore snapshots sets[slot].RumbleAudio by reference
                // on its own cadence: the 5 s timer, the card's debounced
                // edits, and the profile apply, which kicks this for the same
                // reason ("a shifted voice rendered the pack now living at its
                // OLD index ... until the next timer pass"). The paste is a
                // third reference swap and without this kick it rendered the
                // destination's old endpoint, gain and voices for up to five
                // seconds after the new ones were installed. Async, WASAPI
                // work must not run here.
                if (!string.IsNullOrEmpty(ps.SlotSetExtrasJson))
                    PadForge.Common.Input.RumbleAudioService.RequestReconcile();

                _settingsService.MarkDirty();
                _viewModel.StatusText = Strings.Instance.Status_SettingsPasted;
            }
            catch (Exception ex)
            {
                _viewModel.SetStatus(string.Format(Strings.Instance.Status_PasteFailed_Format, ex.Message), persist: true);
            }
        }

        // ── Macro clipboard (#112) ──

        private void OnCopyMacro(PadViewModel padVm)
        {
            try
            {
                var macro = padVm.SelectedMacro;
                if (macro == null) return;
                PadForge.Common.ShellLaunch.SetClipboardText(CopiedMacroText(padVm, macro));
                _viewModel.StatusText = Strings.Instance.Status_MacroCopied;
            }
            catch (Exception ex)
            {
                _viewModel.SetStatus(string.Format(Strings.Instance.Status_CopyFailed_Format, ex.Message), persist: true);
            }
        }

        /// <summary>The text of the last macro copied, and the menus its
        /// controller had, live. The text names a menu as it was called at the
        /// copy, so a Paste of it reads these instead, and a menu that took
        /// another name since is still found.</summary>
        private static (string Text, IReadOnlyList<PadForge.Engine.Menus.MenuDefinitionEntry> Menus) s_copiedMacro;

        /// <summary>A macro as Copy puts it on the clipboard. Internal, with
        /// <see cref="PasteMacros"/>, so the tests can drive the two without the
        /// clipboard.</summary>
        internal static string CopiedMacroText(PadViewModel padVm, MacroItem macro)
        {
            var data = SettingsService.BuildMacroDataForMacro(macro, padVm.PadIndex);
            string text = SettingsService.SerializeMacrosToClipboard(new[] { data }, padVm.SlotMenus());
            s_copiedMacro = (text, padVm.SlotMenus()?.ToList());
            return text;
        }

        /// <summary>True when ANY slot's layer set declares the mask, so a
        /// copied or pasted macro may keep its scope. Round four (R11)
        /// widened this from destination-only: the runtime gate honors a
        /// mask the macro's own slot does not declare (the split-config
        /// fallback), so the old rule stripped scopes the engine supports,
        /// including on a SAME-slot paste of an imported macro, ungating
        /// it globally. Only a true orphan (no slot declares it) is
        /// stripped, and missing machinery fails OPEN, matching the gate:
        /// keeping a scope is never data loss, destroying one is.</summary>
        internal static bool DestinationDeclaresLayer(PadForge.ViewModels.PadViewModel padVm, string mask)
        {
            if (string.IsNullOrEmpty(mask)) return true;
            if (string.Equals(mask, "Base", StringComparison.Ordinal)) return true;
            var sets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            if (sets == null) return true; // no layer machinery: fail open, like the gate
            var destSet = padVm != null && padVm.PadIndex >= 0 && padVm.PadIndex < sets.Length
                ? sets[padVm.PadIndex] : null;
            foreach (var set in sets)
            {
                var acts = set?.ShiftActivators;
                if (acts == null) continue;
                bool declares = false;
                foreach (var a in acts)
                {
                    if (a == null) continue;
                    if (string.Equals(a.LayerMask, mask, StringComparison.Ordinal)
                        || PadForge.Common.Input.InputManager.PipeListContains(a.CycleLayers, mask))
                    { declares = true; break; }
                }
                if (!declares) continue;
                // The destination's own set always counts. A FOREIGN slot
                // counts only when it is the same import (round five, X17):
                // keeping a mask an unrelated pad happens to own leaves the
                // macro gated by that pad's controller and unrepresentable
                // in the destination's own picker.
                if (ReferenceEquals(set, destSet)) return true;
                if (destSet != null
                    && PadForge.Common.Input.InputManager.SlotSharesImportDomain(destSet, mask))
                    return true;
            }
            return false;
        }

        /// <param name="given">The text a program's Paste carries, the text
        /// its question card read (#600). A person's Paste carries none and
        /// reads the clipboard here.</param>
        private void OnPasteMacro(PadViewModel padVm, PasteTextEventArgs given = null)
        {
            try
            {
                if (!PasteMacros(padVm, given != null ? given.Text : Clipboard.GetText()))
                {
                    _viewModel.SetStatus(Strings.Instance.Status_MacroClipboardInvalid, persist: true);
                    return;
                }
                _settingsService.MarkDirty();
                _viewModel.StatusText = Strings.Instance.Status_MacroPasted;
            }
            catch (Exception ex)
            {
                _viewModel.SetStatus(string.Format(Strings.Instance.Status_PasteFailed_Format, ex.Message), persist: true);
            }
        }

        /// <summary>Adds the macros of a clipboard text to a controller and
        /// picks the last of them. False when the text is not one of
        /// macros.</summary>
        internal static bool PasteMacros(PadViewModel padVm, string text)
        {
            var env = SettingsService.TryParseMacroClipboard(text);
            if (env == null) return false;
            var macros = MacrosFromClipboard(padVm, env, text == s_copiedMacro.Text ? s_copiedMacro.Menus : env.SourceMenus());
            foreach (var macro in macros) padVm.Macros.Add(macro);
            if (macros.Count > 0) padVm.SelectedMacro = macros[^1];
            return true;
        }

        /// <summary>The macros of a clipboard as the controller they are pasted
        /// on takes them, for both Pastes. <paramref name="menus"/> is the menus
        /// of the controller they came from, or null where the clipboard names
        /// none.</summary>
        private static List<MacroItem> MacrosFromClipboard(PadViewModel padVm, SettingsService.MacroClipboardEnvelope env,
            IReadOnlyList<PadForge.Engine.Menus.MenuDefinitionEntry> menus)
        {
            var macros = new List<MacroItem>(env.Macros.Length);
            foreach (var md in env.Macros)
            {
                if (md == null) continue;
                var macro = SettingsService.LoadMacroFromData(md, padVm.OutputType, padVm.ExtendedConfig?.ButtonCount, padVm.ProfileId);
                macro.PadIndex = padVm.PadIndex;
                // A layer scope belongs to the SOURCE slot's layer set
                // (audit 2026-07-25, C8). Carrying it across slots left
                // the copy gated on a foreign slot's layer through the
                // split-config fallback, and on a slot with no layers
                // the picker could not show or clear it. Keep the mask
                // only when the destination declares it.
                if (!DestinationDeclaresLayer(padVm, macro.LayerMask)) macro.LayerMask = "";
                macros.Add(macro);
            }
            // A menu's number belongs to the source slot too, and counts from 1
            // on every slot, so a step finds its menu here by name (#630).
            padVm.SettleOpenMenus(macros, menus);
            return macros;
        }

        /// <summary>A controller as a Copy From row and its subtitle name it:
        /// the pair its own page shows in its header, "Xbox #1". The mapping
        /// and the macro Copy From read the same (#112).</summary>
        internal static string CopyFromSlotName(PadViewModel pad) => $"{pad.OutputTypeDisplayName} #{pad.TypeInstanceLabel}";

        /// <summary>A device's name for a Copy From row: the name the user
        /// gave it, else its product's, else nothing.</summary>
        private static string CopyFromDeviceName(Guid device)
        {
            if (device == Guid.Empty) return string.Empty;
            var ud = SettingsManager.FindDeviceByInstanceGuid(device);
            string name = ud?.InstanceName;
            if (string.IsNullOrEmpty(name)) name = ud?.ProductName;
            return name ?? string.Empty;
        }

        /// <summary>The slot Paste's macro leg. Internal so the tests can drive
        /// it without the clipboard; the rules it applies are the ones the
        /// single-macro paste and Copy From already apply, see the call site.
        /// A null or unparseable payload is a no-op rather than a clear: the
        /// clipboard came from a build that did not carry macros, and
        /// wiping the destination's on that evidence would be destructive for
        /// no reason. A PRESENT payload with zero macros is a different case
        /// and clears, because Copy writes the field unconditionally so that
        /// Paste can replace: copying a clean slot over a busy one must
        /// produce a clean slot.</summary>
        internal static void ApplySlotMacrosFromClipboard(PadViewModel padVm, string json)
        {
            if (padVm == null || string.IsNullOrEmpty(json)) return;
            var env = SettingsService.TryParseMacroClipboard(json);
            if (env == null) return;

            // Macro sounds are keyed to the MacroItem objects being replaced,
            // so a looping sound would have no owner left to stop it. Both
            // other whole-slot clear sites stop first for exactly this reason
            // (LoadMacros with StopAll for every pad, the slot delete with
            // StopSlot for its own). This one is slot-scoped, so StopSlot:
            // StopAll would silence every OTHER slot's running macros for a
            // paste that only touches this one.
            PadForge.Common.Input.SoundMacroService.StopSlot(padVm.PadIndex);
            padVm.Macros.Clear();
            foreach (var macro in MacrosFromClipboard(padVm, env, env.SourceMenus()))
                padVm.Macros.Add(macro);
            padVm.SelectedMacro = padVm.Macros.Count > 0 ? padVm.Macros[padVm.Macros.Count - 1] : null;
        }

        /// <summary>VC-level macro Copy From (#112): pick another virtual controller
        /// and append its macros to this one. Mirrors the header More's Copy From, which
        /// is VC-to-VC. A copied macro whose trigger is bound to a device not present on
        /// this VC pastes with that trigger unresolved (re-record it), same as Paste.</summary>
        private void OnCopyMacroFrom(PadViewModel padVm)
        {
            // Same dialog and naming as the mappings' Copy From, but listing
            // virtual controllers that have macros rather than mappings (#112).
            var entries = new List<CopyFromDialog.DeviceEntry>();
            for (int i = 0; i < _viewModel.Pads.Count; i++)
            {
                if (i == padVm.PadIndex) continue;
                var src = _viewModel.Pads[i];
                if (src.Macros.Count == 0) continue;

                Guid donor = src.SelectedMappedDevice?.InstanceGuid
                    ?? (src.MappedDevices.FirstOrDefault()?.InstanceGuid ?? Guid.Empty);
                entries.Add(new CopyFromDialog.DeviceEntry
                {
                    Name = CopyFromSlotName(src),
                    Detail = CopyFromDeviceName(donor),
                    InstanceGuid = donor,
                    SourceSlot = i,
                });
            }

            if (entries.Count == 0)
            {
                _viewModel.SetStatus(Strings.Instance.Status_MacroNoSource, persist: true);
                return;
            }

            var dialog = new CopyFromDialog(entries,
                string.Format(Strings.Instance.CopyFrom_MacrosSubtitle_Format, CopyFromSlotName(padVm))) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.SelectedEntry == null) return;

            int srcSlot = dialog.SelectedEntry.SourceSlot;
            if (srcSlot < 0 || srcSlot >= _viewModel.Pads.Count) return;
            CopyMacros(_viewModel.Pads[srcSlot], padVm);
            _settingsService.MarkDirty();
            _viewModel.StatusText = Strings.Instance.Status_MacroCopiedFrom;
        }

        /// <summary>Adds a copy of every macro of one controller to another and
        /// picks the last of them. Internal so the tests can drive it without
        /// the picker.</summary>
        internal static void CopyMacros(PadViewModel source, PadViewModel padVm)
        {
            // Hold-pair identifiers are allocated per source profile, counting
            // from one, not per slot, so two profiles' first pairs both carry
            // one. Appending one slot's pairs beside another's let a cancel or
            // an unlatch reach a pair that had nothing to do with the leg that
            // fired. Each copied pair takes one fresh identifier past the
            // highest already here, so its two legs stay together and neither
            // lands on one this slot is using.
            int nextPairId = 0;
            foreach (var present in padVm.Macros)
                if (present != null && present.PairId > nextPairId) nextPairId = present.PairId;
            var copiedPairIds = new Dictionary<int, int>();

            var clones = new List<MacroItem>();
            foreach (var macro in source.Macros.ToList())
            {
                var data = SettingsService.BuildMacroDataForMacro(macro, padVm.PadIndex);
                var clone = SettingsService.LoadMacroFromData(data, padVm.OutputType, padVm.ExtendedConfig?.ButtonCount, padVm.ProfileId);
                clone.PadIndex = padVm.PadIndex;
                if (clone.PairId != 0)
                {
                    if (!copiedPairIds.TryGetValue(clone.PairId, out int fresh))
                        copiedPairIds[clone.PairId] = fresh = ++nextPairId;
                    clone.PairId = fresh;
                }
                // Same rule as the paste path above (audit C8).
                if (!DestinationDeclaresLayer(padVm, clone.LayerMask)) clone.LayerMask = "";
                clones.Add(clone);
            }
            // And the paste path's rule for the menus the steps open (#630).
            padVm.SettleOpenMenus(clones, source.SlotMenus());
            foreach (var clone in clones) padVm.Macros.Add(clone);
            if (clones.Count > 0) padVm.SelectedMacro = clones[^1];
        }

        private void OnCopyFrom(PadViewModel padVm)
        {
            // Flush all pad UIs to storage so source PadSettings reflect current state.
            _inputService.FlushAllPadViewModels();

            // Build list of all devices that have configured settings.
            var entries = new List<CopyFromDialog.DeviceEntry>();
            // Mappings are stored per-slot (in the slot's MappingSet) since the
            // multi-source merge, so Copy From lists one entry per source slot
            // rather than one per assigned device: a slot with N devices used
            // to surface N duplicates of the same row. Per-device tuning
            // (deadzones / FFB / sensitivity) still differs; we pick the slot's
            // currently-selected device as the tuning donor for each entry.
            // Unmapped devices (MapTo < 0) keep one entry per device since they
            // have no slot to dedupe under.
            var slotChosenDevice = new Dictionary<int, Guid>();
            var settings = SettingsManager.UserSettings?.Items;
            if (settings != null)
            {
                // Snapshot under the UserSettings lock, then build entries OUTSIDE it.
                // AddEntry's unmapped path calls FindDeviceByInstanceGuid (which takes
                // UserDevices.SyncRoot); holding UserSettings.SyncRoot while doing so
                // inverts the canonical UserDevices->UserSettings order and can deadlock
                // against the dashboard timer.
                List<UserSetting> snapshot;
                lock (SettingsManager.UserSettings.SyncRoot) { snapshot = settings.ToList(); }
                {
                    foreach (var us in snapshot)
                    {
                        // Skip this slot entirely — can't Copy From self.
                        if (us.MapTo == padVm.PadIndex) continue;

                        var ps = us.GetPadSetting();
                        // Eligibility: the slot's per-VC MappingSet is the v3
                        // source of truth (PadSetting descriptors mirror only
                        // the currently-visible layer, so a slot whose UI is
                        // sitting on an empty shift layer would falsely test
                        // as "not configured" via PadSetting.HasAnyMapping).
                        bool slotHasRows = us.MapTo >= 0 && InputService.SlotHasAnyMapping(us.MapTo);
                        if (ps == null) continue;
                        if (!slotHasRows && !ps.HasAnyMapping) continue;

                        // For mapped slots, dedupe: only one entry per source
                        // slot, donor = the slot's currently-selected device,
                        // falling back to the first device we encounter with a
                        // valid PadSetting.
                        if (us.MapTo >= 0)
                        {
                            if (slotChosenDevice.ContainsKey(us.MapTo)) continue;

                            Guid donor = Guid.Empty;
                            if (us.MapTo < _viewModel.Pads.Count)
                                donor = _viewModel.Pads[us.MapTo].SelectedMappedDevice?.InstanceGuid ?? Guid.Empty;

                            // Promote the donor's UserSetting if it's not the
                            // current iteration's `us` — otherwise this `us` is
                            // the chosen donor.
                            if (donor != Guid.Empty && donor != us.InstanceGuid)
                            {
                                var donorUs = snapshot.FirstOrDefault(
                                    u => u != null && u.MapTo == us.MapTo && u.InstanceGuid == donor);
                                if (donorUs != null)
                                {
                                    var donorPs = donorUs.GetPadSetting();
                                    if (donorPs != null && (slotHasRows || donorPs.HasAnyMapping))
                                    {
                                        AddEntry(entries, donorUs, donorPs);
                                        slotChosenDevice[us.MapTo] = donor;
                                        continue;
                                    }
                                }
                            }

                            AddEntry(entries, us, ps);
                            slotChosenDevice[us.MapTo] = us.InstanceGuid;
                        }
                        else
                        {
                            // Unmapped (MapTo < 0) — one entry per device.
                            AddEntry(entries, us, ps);
                        }
                    }
                }
            }

            foreach (int slot in SlotAppearancePersistence.UnlistedCopySlots(
                _viewModel.Pads, padVm.PadIndex, slotChosenDevice.Keys))
            {
                var source = _viewModel.Pads[slot];
                var donor = new UserSetting
                {
                    MapTo = slot,
                    InstanceGuid = source.SelectedMappedDevice?.InstanceGuid ?? Guid.Empty,
                };
                AddEntry(entries, donor, SlotAppearancePersistence.CreateClipboardSetting(
                    source, _inputService.GetCurrentPadSetting(slot)));
            }

            void AddEntry(List<CopyFromDialog.DeviceEntry> list, UserSetting us, PadSetting ps)
            {
                var outputType = VirtualControllerType.Xbox;
                bool isExtended = false;
                if (us.MapTo >= 0 && us.MapTo < _viewModel.Pads.Count)
                {
                    var srcPad = _viewModel.Pads[us.MapTo];
                    outputType = srcPad.OutputType;
                    isExtended = outputType is VirtualControllerType.Extended
                        or VirtualControllerType.Nintendo;
                }

                // The first line names the controller, not the device: the
                // mappings copy is per controller since the multi-source
                // merge, so a row reads as its page's header does, "Xbox #1",
                // over the device that drives it. A device on no controller
                // (MapTo < 0) has no controller to name, so its own name
                // leads and the second line says it is not assigned.
                string device = CopyFromDeviceName(us.InstanceGuid);
                string primary, detail;
                if (us.MapTo >= 0 && us.MapTo < _viewModel.Pads.Count)
                {
                    primary = CopyFromSlotName(_viewModel.Pads[us.MapTo]);
                    detail = device;
                }
                else
                {
                    primary = string.IsNullOrEmpty(device) ? us.InstanceGuid.ToString() : device;
                    detail = Strings.Instance.CopyFrom_Unassigned;
                }

                list.Add(new CopyFromDialog.DeviceEntry
                {
                    Name = primary,
                    Detail = detail,
                    InstanceGuid = us.InstanceGuid,
                    PadSetting = ps,
                    OutputType = outputType,
                    IsExtended = isExtended,
                    SourceSlot = us.MapTo,
                });
            }

            if (entries.Count == 0)
            {
                _viewModel.SetStatus(Strings.Instance.Status_NoOtherDevices, persist: true);
                return;
            }

            var dialog = new CopyFromDialog(entries,
                string.Format(Strings.Instance.CopyFrom_Subtitle_Format, CopyFromSlotName(padVm))) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.SelectedEntry != null)
            {
                var srcEntry = dialog.SelectedEntry;
                var targetOutputType = padVm.OutputType;
                bool targetIsExtended = targetOutputType is VirtualControllerType.Extended
                    or VirtualControllerType.Nintendo
                    /* raw-surface types always use the dynamic layout */;

                // Issue #61 — "Copy From" is a SLOT-level copy. Replace this
                // slot's per-VC MappingSet with the SOURCE slot's wholesale
                // (every device's sources, all extra sources, combine modes,
                // Custom formulas) — the device the user picked in the dialog
                // only identifies which slot to copy from. The old behavior
                // copied just the picked device's slice, so a slot whose
                // source rows mixed devices (e.g. a gamepad axis + keyboard
                // buttons on the same stick row) lost the keyboard half.
                // Same layout boundary the clipboard paste applies before it
                // replaces rows wholesale. Without it, copying a MIDI or a
                // keyboard and mouse slot onto a gamepad slot installed the
                // source layout's target names verbatim. The next branch
                // translates them.
                //
                // The boundary is the one a Paste draws (InputService.CopiesWhole):
                // a Nintendo slot against a Valve one goes the translated
                // way too, and a table copied whole from another wire of the
                // same pads moves by role (InputService.WireMoveOf). The
                // source slot's layout carries its profile, which names its
                // wire. An entry whose slot has no view model is read by its
                // type alone.
                bool otherSlot = srcEntry.SourceSlot >= 0 && srcEntry.SourceSlot != padVm.PadIndex;
                var targetLayout = InputService.SlotLayoutOf(padVm);
                var sourceLayout = otherSlot && srcEntry.SourceSlot < _viewModel.Pads.Count
                    ? InputService.SlotLayoutOf(_viewModel.Pads[srcEntry.SourceSlot])
                    : new InputService.SlotLayout(srcEntry.OutputType, srcEntry.IsExtended);
                var layersBefore = PadForge.Views.PadPage.DeclaredLayers(padVm.PadIndex);
                if (otherSlot && InputService.CopiesWhole(sourceLayout, targetLayout))
                {
                    var menusBefore = padVm.SlotMenus();
                    InputService.ReplaceSlotMappingSet(padVm.PadIndex, srcEntry.SourceSlot,
                        InputService.WireMoveOf(sourceLayout, targetLayout));
                    // This slot keeps its macros and takes the source's menus,
                    // so an Open Menu step follows its menu by name (#630).
                    padVm.SettleOpenMenus(padVm.Macros, menusBefore);
                    // Don't also run the per-device multi-source merge below.
                    // ReplaceSlotMappingSet already set the whole table, and
                    // merging the picked device's slice on top would just
                    // reorder its sources.
                    srcEntry.PadSetting.DeviceScopedMultiSourceRows = null;
                }
                else if (otherSlot && srcEntry.SourceSlot < _viewModel.Pads.Count)
                {
                    // Another layout. The source slot's Base rows land by
                    // position, its rumble audio and Keep Awake cross, and
                    // this slot keeps its shift layers, menus and SOCD pairs,
                    // as a Paste from that slot leaves them
                    // (InputService.ReplaceBaseRowsTranslated). The rows
                    // carry every device's sources, so no device slice
                    // follows.
                    InputService.TranslateSlotMappingSet(padVm.PadIndex, srcEntry.SourceSlot,
                        sourceLayout, targetLayout);
                    srcEntry.PadSetting.DeviceScopedMultiSourceRows = null;
                }
                else if (srcEntry.SourceSlot >= 0)
                {
                    // Niche: copying from a different device on THIS SAME slot.
                    // Can't wholesale-replace (source == target slot), so fall
                    // back to merging the picked device's slice onto whichever
                    // device receives the copy.
                    srcEntry.PadSetting.DeviceScopedMultiSourceRows =
                        InputService.ExtractDeviceScopedRowsForSlot(srcEntry.SourceSlot, srcEntry.InstanceGuid);
                }
                // As a Paste does: a copied layer whose name this slot had no
                // layer under starts without what a layer gone before left on
                // its devices, before the copy writes the source's.
                PadForge.Views.PadPage.DropLeftoversOfNewLayers(padVm.PadIndex, layersBefore, _viewModel.Pads);

                // Pick the device on THIS slot that receives the per-device
                // tuning copy (deadzones / sensitivity / FFB, plus the legacy
                // single-source descriptors which RefreshMappingsCore now
                // ignores in favor of the MappingSet). If the source device
                // is also mapped to this slot, copy onto that same device —
                // so "Copy From [a gamepad on another slot]" lands on the
                // matching gamepad here instead of being re-tagged onto
                // whatever's selected (e.g. the slot's keyboard, which has no
                // analog axes — that re-tag produced phantom "keyboard Axis 0"
                // sources, doubled every row, and overwrote hand-crafted
                // multi-source rows). Falls back to the selected device when
                // the source device isn't on this slot.
                Guid? targetDeviceOverride = null;
                bool sourceDeviceOnThisSlot = false;
                if (SettingsManager.UserSettings?.Items != null)
                {
                    lock (SettingsManager.UserSettings.SyncRoot)
                    {
                        foreach (var u in SettingsManager.UserSettings.Items)
                        {
                            if (u != null && u.InstanceGuid == srcEntry.InstanceGuid && u.MapTo == padVm.PadIndex)
                            { sourceDeviceOnThisSlot = true; break; }
                        }
                    }
                }
                if (sourceDeviceOnThisSlot)
                    targetDeviceOverride = srcEntry.InstanceGuid;

                ApplyCopyFromSettings(_inputService, _settingsService, padVm, srcEntry,
                    targetOutputType, targetIsExtended, targetDeviceOverride, otherSlot ? sourceLayout : null);

                // Rebuild the target slot's shift-layer tab strip from the
                // freshly-copied activators so layers authored on the source
                // slot show up here instead of being invisible until the next
                // app launch.
                var targetMs = SettingsManager.SlotMappingSets != null
                    && padVm.PadIndex >= 0 && padVm.PadIndex < SettingsManager.SlotMappingSets.Length
                    ? SettingsManager.SlotMappingSets[padVm.PadIndex] : null;
                padVm.RebuildLayerTabs(targetMs?.ShiftActivators);
                // Refresh the menu editor so menus carried by ReplaceSlotMappingSet
                // show up immediately instead of staying invisible until relaunch.
                padVm.ReloadMenus();
                // Same for the Bass Shakers group (#236): its config rides the
                // copied MappingSet.
                padVm.ReloadRumbleAudio();
                // And for the shakers' sound, as after a Paste. Without this
                // they kept the slot's old device, gains and tones for up to
                // five seconds.
                if (otherSlot)
                    PadForge.Common.Input.RumbleAudioService.RequestReconcile();
                // And the SOCD card (#240), same lifetime.
                padVm.ReloadSocd();
                // Keep Awake (#270) rides the same swapped set. The paste path
                // reloads it for this reason and this one was missing it, so
                // the card kept showing the destination's old values while the
                // copied ones were live.
                padVm.ReloadKeepAwake();

                _settingsService.MarkDirty();
                _viewModel.StatusText = Strings.Instance.Status_SettingsCopiedFromDevice;
            }
        }

        internal static void ApplyCopyFromSettings(InputService input, SettingsService settings,
            PadViewModel padVm, CopyFromDialog.DeviceEntry srcEntry,
            VirtualControllerType targetOutputType, bool targetIsExtended, Guid? targetDeviceOverride = null,
            InputService.SlotLayout? copiedFrom = null)
        {
            // copiedFrom is the layout of the slot the entry sits on, where
            // that is another slot: each device's own raw entries then move
            // with the rows onto this slot's wire.
            input.ApplyPadSettingToCurrentDeviceTranslated(
                padVm.PadIndex, srcEntry.PadSetting,
                srcEntry.OutputType, srcEntry.IsExtended,
                targetOutputType, targetIsExtended,
                targetDeviceOverride, copiedFrom);

            // Apply EVERY source-slot device's per-device tuning, not
            // just the one the dialog highlighted. Match by InstanceGuid
            // first (perfect round-trip), ProductGuid fallback (same model,
            // different unit). The dialog's SelectedEntry only identifies
            // WHICH slot to copy from; the slot's per-device tuning for
            // gyro, Touchpad group settings, deadzones, etc. comes along
            // for every device.
            if (srcEntry.SourceSlot >= 0 && srcEntry.SourceSlot != padVm.PadIndex)
            {
                var perDevice = InputService.BuildPerDeviceSettingsSnapshot(
                    srcEntry.SourceSlot, srcEntry.OutputType, srcEntry.IsExtended);
                if (perDevice != null && perDevice.Length > 0)
                    input.ApplyPerDeviceSettingsToSlot(padVm.PadIndex, perDevice,
                        srcEntry.OutputType, srcEntry.IsExtended,
                        targetOutputType, targetIsExtended, copiedFrom);
            }

            // PadSetting carries deadzones, sensitivity, FFB, mapping
            // descriptors. The per-slot config tabs (Lighting / custom
            // Extended layout / MIDI CC+note layout) live on PadViewModel,
            // not PadSetting — clone those explicitly so a "Copy From"
            // actually copies the whole slot, not just half.
            if (srcEntry.SourceSlot >= 0)
                settings.CopySlotConfigsAcrossSlots(srcEntry.SourceSlot, padVm.PadIndex);
            else
                SlotAppearancePersistence.ApplyLegacyDeviceSetting(padVm, srcEntry.PadSetting);
        }

        // ─────────────────────────────────────────────
        //  Driver install/uninstall helpers
        // ─────────────────────────────────────────────

        /// <summary>Records one keyboard row (#566): a press, or an axis on a
        /// pointer's X and Y rows. Opens With records a touchpad gesture too,
        /// which the controls cannot read while the keyboard holds the
        /// controller at rest. With <paramref name="mapAll"/>, Map All runs:
        /// the row's completion records the next control, and the status line
        /// names each one with its place in the list. The row's Recording
        /// state and Map All are set after the recorder starts: starting it
        /// cancels any recording another record button left running, and that
        /// cancel clears every keyboard row's state (RecordingCanceled).</summary>
        private void RecordKeyboardRow(PadViewModel pvm, MenuEditorItem menu, KeyboardInputRow row, bool mapAll = false)
        {
            void Done(bool applied)
            {
                menu.RecordingKeyboardRow = null;
                if (applied)
                    _settingsService.MarkDirty();
                if (!menu.KeyboardMapAllActive) return;
                int next = menu.KeyboardControlRows.IndexOf(row) + 1;
                if (next <= 0 || next >= menu.KeyboardControlRows.Count)
                {
                    menu.KeyboardMapAllActive = false;
                    _viewModel.SetStatus(Strings.Instance.Menu_Keyboard_MapAll_Done, persist: false);
                    return;
                }
                RecordKeyboardRow(pvm, menu, menu.KeyboardControlRows[next], mapAll: true);
            }
            if (row.RecordsAnAxis)
                _recorderService.StartRecordingFreeform(pvm.PadIndex,
                    (guid, descriptor) => Done(menu.TryApplyKeyboardAxis(row, descriptor, guid)));
            else
                _recorderService.StartRecordingPress(pvm.PadIndex,
                    press => Done(menu.TryApplyKeyboardPress(row, press)), takesGestures: row.IsOpensWith);
            // No device to record from: the recorder said so on the status
            // line and started nothing.
            if (!_recorderService.IsRecording)
            {
                menu.RecordingKeyboardRow = null;
                menu.KeyboardMapAllActive = false;
                return;
            }
            menu.KeyboardMapAllActive = mapAll;
            menu.RecordingKeyboardRow = row;
            int index = menu.KeyboardControlRows.IndexOf(row);
            if (mapAll && index >= 0)
                _viewModel.SetStatus(string.Format(Strings.Instance.Menu_Keyboard_MapAll_Prompt_Format,
                    row.Label, index + 1, menu.KeyboardControlRows.Count), persist: true);
        }

        /// <summary>
        /// What went wrong in a driver operation, worded for the user. An
        /// installer's failure carries an exit code or a timeout, and a stop
        /// on one of PadForge's own checks carries its reason. Their own
        /// messages are English fallbacks for the log, so both are worded
        /// here in the UI language. Anything else keeps the message it came
        /// with.
        /// </summary>
        internal static string DescribeDriverFailure(Exception ex)
            => ex is InstallerFailedException failed
                ? (failed.NotTracked
                    ? Strings.Instance.Status_InstallerNotTracked
                    : failed.TimedOut
                        ? Strings.Instance.Status_InstallerTimedOut
                        : string.Format(Strings.Instance.Status_InstallerExitCode_Format, failed.ExitCode))
                : ex is DriverCheckException check ? DescribeDriverCheck(check)
                : ex is HidHideSetupException setup
                    ? (setup.Failure == HidHideSetupFailure.DriverDidNotStart
                        ? Strings.Instance.Status_HidHideDriverDidNotStart
                        : Strings.Instance.Status_HidHideFilterStillListed)
                : ex.Message;

        /// <summary>A stop on one of PadForge's own checks, in the UI
        /// language. steamcmd's own words stay in steamcmd's
        /// language.</summary>
        internal static string DescribeDriverCheck(DriverCheckException check)
        {
            var s = Strings.Instance;
            return check.Failure switch
            {
                DriverCheckFailure.VcRedistUnsigned => s.Status_VcRedistUnsigned,
                DriverCheckFailure.MidiRuntimeHashMismatch => s.Status_MidiRuntimeHashMismatch,
                DriverCheckFailure.NoMidiRuntime => s.Status_NoMidiRuntimeToRemove,
                DriverCheckFailure.VcRuntimeHeld => s.Status_VcRuntimeHeld,
                DriverCheckFailure.VcRuntimeStillOld => string.Format(s.Status_VcRuntimeStillOld_Format, check.Detail),
                DriverCheckFailure.VcRedistStillRunning => s.Status_VcRedistStillRunning,
                DriverCheckFailure.MidiReleaseTimedOut => s.Status_MidiReleaseTimedOut,
                DriverCheckFailure.MidiReleaseTimedOutOnDriver => s.Status_MidiReleaseTimedOutDriver,
                DriverCheckFailure.NoOwnedSteamVr => s.Status_NoOwnedSteamVRToRemove,
                DriverCheckFailure.SteamVrRunning => s.Status_SteamVRRunningCloseFirst,
                DriverCheckFailure.SteamVrFolderIsDriveRoot => string.Format(s.Status_SteamVRFolderIsDriveRoot_Format, check.Detail),
                DriverCheckFailure.SteamVrNotRemoved => string.Format(s.Status_SteamVRNotRemoved_Format, check.Detail),
                DriverCheckFailure.SteamVrLocationNotFull => s.Status_SteamVRLocationNotFull,
                DriverCheckFailure.SteamVrLocationIsDriveRoot => s.Status_SteamVRLocationIsDriveRoot,
                DriverCheckFailure.SteamCmdTimedOut => s.Status_SteamCmdTimedOut,
                DriverCheckFailure.SteamVrDidNotLand => string.Format(s.Status_SteamVRDidNotLand_Format, check.Detail, check.Output),
                DriverCheckFailure.Strike7SdkHashMismatch => s.Status_Strike7SdkHashMismatch,
                DriverCheckFailure.Vc2008RuntimeMissing => s.Status_Vc2008RuntimeMissing,
                DriverCheckFailure.FalconDriverPackageMissing => string.Format(s.Status_FalconDriverPackageMissing_Format, check.Detail),
                DriverCheckFailure.FalconNotPluggedIn => s.Status_FalconNotPluggedIn,
                DriverCheckFailure.FalconOnAnotherDriver => string.Format(s.Status_FalconOnAnotherDriver_Format, check.Detail),
                DriverCheckFailure.FalconDriverDeclined => s.Status_FalconDriverDeclined,
                DriverCheckFailure.FalconDriverNotBound => s.Status_FalconDriverNotBound,
                _ => check.Message,
            };
        }

        /// <summary>
        /// Runs a driver install/uninstall operation on a background thread,
        /// then refreshes the driver status on the UI thread.
        /// </summary>
        private async Task RunDriverOperationAsync(string statusMessage, Action operation, Action refreshStatus)
        {
            _viewModel.SetStatus(statusMessage, persist: true);
            DriverOverlayText.Text = statusMessage;
            DriverOverlay.Visibility = Visibility.Visible;
            try
            {
                await Task.Run(operation);
                _viewModel.StatusText = Strings.Instance.Common_Ready;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // ERROR_CANCELLED: the user declined the UAC prompt. Every
                // other Win32 failure (a policy that blocks msiexec, a
                // missing file) used to land here too and read as a cancel.
                // Those now reach the general catch and show their reason.
                _viewModel.StatusText = Strings.Instance.Status_OperationCanceled;
            }
            catch (InstallerFailedException ex) when (ex.UserCanceled)
            {
                // Cancel pressed on the installer's own progress window.
                _viewModel.StatusText = Strings.Instance.Status_OperationCanceled;
            }
            catch (Exception ex)
            {
                LogDriverFailure(ex);
                _viewModel.SetStatus(string.Format(Strings.Instance.Status_DriverOperationFailed_Format, DescribeDriverFailure(ex)), persist: true);
            }
            finally
            {
                DriverOverlay.Visibility = Visibility.Collapsed;
            }
            refreshStatus();
        }

        /// <summary>Writes a failed driver operation to the diagnostics log in
        /// English, with the exception's type. The status line words the
        /// failure in the UI language, so the log is where its English
        /// sentence is read.</summary>
        internal static void LogDriverFailure(Exception ex)
            => Engine.SdlDiagLog.WriteLine($"DRIVER operation failed: {ex.GetType().Name}: {ex.Message}");

        /// <summary>The engine stop Home's toggle runs on a worker,
        /// kept until the next one replaces it.</summary>
        private Task _engineStopTask;

        /// <summary>Home's Stopping state, shown at once for a stop
        /// that runs on a worker.</summary>
        private void ShowEngineStopping()
        {
            _viewModel.IsEngineRunning = false;
            _viewModel.Dashboard.EngineStateKey = "Stopping";
            _viewModel.Dashboard.EngineStatus = Strings.Instance.Common_Stopping;
            _viewModel.SetStatus(Strings.Instance.Status_StoppingEngine, persist: true);
        }

        /// <summary>
        /// Removes HIDMaestro from the PC (#516, #518), after the user
        /// confirmed it against HIDMaestro's own preview.
        ///
        /// <para>The engine stops first, through the stop Home's
        /// toggle runs, which removes PadForge's virtual controllers and
        /// disposes its HIDMaestro context. HIDMaestro would remove those
        /// controllers anyway, but a controller PadForge still held would
        /// stay an object with no device behind it, and the engine could
        /// create another while the removal ran. A stop the toggle already
        /// started is waited out, since its teardown still holds them. The
        /// engine stays stopped. Starting it installs HIDMaestro again, as
        /// HIDMaestro's docs/UNINSTALL.md says a program may.</para>
        ///
        /// <para>The removal runs on the driver operation's worker, behind
        /// its overlay, for seconds to minutes (HMUninstall.Run). Every item
        /// goes to the diagnostics log. A removal that could not take
        /// everything lists what stayed and why.</para>
        /// </summary>
        private async Task UninstallHIDMaestroAsync()
        {
            if (!Views.UninstallHIDMaestroDialog.Confirm(this,
                    includeUsbip => Task.Run(() => HIDMaestroRemoval.Preview(includeUsbip)),
                    out bool includeUsbip))
                return;

            bool stopEngine = _viewModel.IsEngineRunning;
            if (stopEngine) ShowEngineStopping();
            var pendingStop = _engineStopTask;

            HIDMaestro.HMUninstallReport report = null;
            await RunDriverOperationAsync(Strings.Instance.Status_RemovingHIDMaestro, () =>
            {
                // A stop that failed has nothing left to wait for.
                try { pendingStop?.Wait(); } catch { }
                report = HIDMaestroRemoval.Run(includeUsbip, stopEngine ? _inputService.Stop : null);
            }, RefreshHIDMaestroStatus);
            if (stopEngine) RebuildControllerSection();

            // No report: the operation failed and its status line says why,
            // or the test host, which removes nothing, answered.
            if (report == null) return;
            HIDMaestroRemoval.Log(report);
            string line = HIDMaestroRemoval.StatusLine(report);
            _viewModel.SetStatus(line, persist: true);
            if (report.Status == HIDMaestro.HMUninstallStatus.Failed)
                Views.UninstallHIDMaestroDialog.ShowReport(this, report, line);
        }

        /// <summary>Lights the Settings card's HIDMaestro status and the
        /// installed driver's version from the driver store, never from an
        /// HIDMaestro context (HIDMaestroRemoval.IsDriverInstalled).</summary>
        private void RefreshHIDMaestroStatus()
        {
            bool installed = HIDMaestroRemoval.IsDriverInstalled(out string version);
            _viewModel.Settings.IsHIDMaestroInstalled = installed;
            _viewModel.Settings.HIDMaestroVersion = version;
        }

        /// <summary>
        /// Removes BthPS3 from the PC, after the user confirmed it against
        /// the removal's preview (BthPS3Removal).
        ///
        /// <para>The engine stops first, through the stop Home's toggle
        /// runs, which closes every PlayStation 3, Move and Navigation
        /// controller PadForge reads through BthPS3 or WinUSB, and binds no
        /// WinUSB driver while the removal runs. A stop the toggle already
        /// started is waited out. The engine stays stopped, as after the
        /// HIDMaestro removal.</para>
        ///
        /// <para>The removal runs on the driver operation's worker, behind
        /// its overlay. Every step and item goes to the diagnostics log. A
        /// removal that could not take everything lists what stayed and
        /// why.</para>
        /// </summary>
        private async Task UninstallBthPS3Async()
        {
            if (!Views.UninstallBthPS3Dialog.Confirm(this, () => Task.Run(BthPS3Removal.Preview)))
                return;

            bool stopEngine = _viewModel.IsEngineRunning;
            if (stopEngine) ShowEngineStopping();
            var pendingStop = _engineStopTask;

            BthPS3Removal.Report report = null;
            await RunDriverOperationAsync(Strings.Instance.Status_RemovingBthPS3, () =>
            {
                // A stop that failed has nothing left to wait for.
                try { pendingStop?.Wait(); } catch { }
                report = BthPS3Removal.Run(stopEngine ? _inputService.Stop : null);
            }, RefreshBthPS3Status);
            if (stopEngine) RebuildControllerSection();

            // No report: the operation failed and its status line says why.
            if (report == null) return;
            BthPS3Removal.Log(report);
            string line = BthPS3Removal.StatusLine(report);
            _viewModel.SetStatus(line, persist: true);
            // A removal that ran restarted the radio. An enumerator that did
            // not load after it keeps every classic Bluetooth device away, so
            // that is what the line says then.
            if (report.Status is not (BthPS3Removal.RemovalStatus.Blocked or BthPS3Removal.RemovalStatus.Nothing))
                SayBluetoothHeld();
            if (report.Status == BthPS3Removal.RemovalStatus.Failed)
                Views.UninstallBthPS3Dialog.ShowReport(this, report, line);
        }

        /// <summary>The held enumerator's line, while it was the last thing
        /// this window said of it. Null while the enumerator runs.</summary>
        private string _bluetoothHeldLine;

        /// <summary>Posted, never waited for: the change comes from a thread
        /// that holds the radio's locks.</summary>
        private void PostBluetoothHeld() => Dispatcher.BeginInvoke(SayBluetoothHeld);

        /// <summary>Puts the held enumerator's line on the message line, and
        /// takes it off once the enumerator runs, unless something else has
        /// been said since.</summary>
        private void SayBluetoothHeld()
        {
            string shown = _bluetoothHeldLine;
            _bluetoothHeldLine = Ds3DriverInstaller.EnumeratorHeld(out string heldBy) ? Ds3PairingService.BluetoothHeldText(heldBy) : null;
            if (_bluetoothHeldLine != null) _viewModel.SetStatus(_bluetoothHeldLine, persist: true);
            else if (shown != null && _viewModel.StatusText == shown) _viewModel.StatusText = string.Empty;
        }

        /// <summary>Lights the Settings card's BthPS3 status from the two
        /// drivers (Ds3DriverInstaller.IsAnyBthPs3DriverInstalled), and its
        /// version from the BthPS3.sys the profile driver's service names
        /// (Ds3DriverInstaller.InstalledBthPs3Version).</summary>
        private void RefreshBthPS3Status()
        {
            _viewModel.Settings.IsBthPS3Installed = Ds3DriverInstaller.IsAnyBthPs3DriverInstalled();
            Version v = Ds3DriverInstaller.InstalledBthPs3Version();
            _viewModel.Settings.BthPS3Version = v == null ? null : v.Major + "." + v.Minor + "." + Math.Max(0, v.Build);
        }

        /// <summary>
        /// Rebuilds Home's SlotSummaries from SettingsManager state.
        /// Used at startup and when slots change while the engine is off.
        /// </summary>
        private void RefreshDashboardActiveSlots()
        {
            // Iterate per-group in the fixed visual order so Home
            // matches the sidebar's per-group rendering. Slot indices are
            // stable identifiers; group order owns the layout.
            var activeSlots = new System.Collections.Generic.List<int>();
            int totalActive = 0;
            foreach (var groupType in Engine.VirtualControllerGroups.InOrder)
            {
                foreach (int padIndex in SettingsManager.SlotOrders.GetOrderFor(groupType))
                {
                    if (padIndex < 0 || padIndex >= InputManager.MaxPads) continue;
                    if (!SettingsManager.SlotCreated[padIndex]) continue;
                    activeSlots.Add(padIndex);
                    totalActive++;
                }
            }
            // Total active slots is bounded by MaxPads. Per-group caps don't
            // matter for "Add Controller" availability when the global cap is
            // the binding constraint.
            bool canAddMore = totalActive < InputManager.MaxPads;
            _viewModel.Dashboard.RefreshActiveSlots(activeSlots, canAddMore);
        }

        private void RefreshHidHideStatus()
        {
            try
            {
                bool installed = DriverInstaller.TryGetHidHideStatus(out string version);
                _viewModel.Settings.IsHidHideInstalled = installed;
                _viewModel.Settings.HidHideVersion = version ?? string.Empty;
            }
            catch
            {
                _viewModel.Settings.IsHidHideInstalled = false;
            }
        }

        /// <summary>One repair attempt per session is enough: the paths do
        /// not drift while PadForge runs, and the install path only rewrites
        /// them at install time, which does its own containment.</summary>
        private bool _steamVrPathsChecked;

        /// <summary>Shows or hides the output-port picker on every MIDI bar.
        /// Only the legacy API reads the port.</summary>
        private void SetPadsLegacyMidi(bool legacy)
        {
            foreach (var pad in _viewModel.Pads)
                pad.IsLegacyMidi = legacy;
        }

        /// <summary>An install PadForge stopped following moves MIDI onto the
        /// runtime once it is in place, as an install that finished in time
        /// does. Off the UI thread, since the reset waits behind a probe that
        /// hangs on a dead service. Not while an uninstall holds anything:
        /// the status timer keeps running through it, the registry still
        /// lists the runtime, and the engine reads no API, or the legacy one,
        /// only because the runtime is held.</summary>
        private void TakePendingMidiSwitch(bool runtimeInstalled)
        {
            if (Common.Input.MidiRuntimeSwitch.TakePendingSwitch(runtimeInstalled,
                    Common.Input.MidiVirtualController.ActiveApi,
                    Common.Input.MidiVirtualController.IsHeldForUninstall))
                System.Threading.Tasks.Task.Run(() => _inputService?.SwitchMidiApi());
        }

        private void RefreshMidiServicesStatus()
        {
            try
            {
                // One uninstall-key walk per refresh. Whether the older
                // runtime is installed feeds the API prediction, the card's
                // version line and its Uninstall button.
                bool runtimeInstalled = DriverInstaller.IsMidiRuntimeInstalled();
                TakePendingMidiSwitch(runtimeInstalled);
                // The registry's answer until the engine's probe has run,
                // then the probe's. Where neither Windows MIDI Services API
                // starts, the engine takes the legacy API. A probe that found
                // nothing it could start reads as not running, and so does
                // MIDI held released for the runtime's uninstall. Reading the
                // probe's cached answer never blocks.
                var (api, notStarted) = Common.Input.MidiApiSelection.ForCard(
                    Common.Input.MidiApiSelection.PredictForUi(runtimeInstalled),
                    Common.Input.MidiVirtualController.ActiveApi,
                    Common.Input.MidiVirtualController.ProbeFailed,
                    Common.Input.MidiVirtualController.IsSuppressedForUninstall);
                _viewModel.Settings.MidiNotRunningReason = Common.Input.MidiVirtualController.NotRunningReason;
                _viewModel.Settings.MidiInBoxFailure = Common.Input.MidiVirtualController.InBoxActivationFailure;
                _viewModel.Settings.MidiUninstallerRunning = Common.Input.MidiRuntimeSwitch.UninstallerRunning;
                _viewModel.Settings.IsMidiRuntimeInstalled = runtimeInstalled;
                _viewModel.Settings.MidiRuntimeVersion =
                    runtimeInstalled ? (DriverInstaller.GetMidiRuntimeVersion() ?? string.Empty) : string.Empty;
                _viewModel.Settings.CanInstallMidiRuntime =
                    Common.Input.MidiApiSelection.CanOfferRuntimeInstall(runtimeInstalled);
                _viewModel.Settings.MidiApiNotStarted = notStarted;
                _viewModel.Settings.ActiveMidiApi = api;
                SetPadsLegacyMidi(api == Common.Input.MidiApiKind.Legacy);
            }
            catch
            {
                _viewModel.Settings.MidiApiNotStarted = false;
                _viewModel.Settings.CanInstallMidiRuntime = false;
                _viewModel.Settings.ActiveMidiApi = Common.Input.MidiApiKind.None;
                SetPadsLegacyMidi(false);
            }

            // SteamVR presence rides the same refresh cadence (VR slot
            // type gate, issue #49). The probe caches internally.
            bool steamVr = PadForge.Common.Input.HMaestroVRController.IsAvailable();
            _viewModel.Settings.IsSteamVrInstalled = steamVr;
            // Repair an install made before PadForge started containing these
            // paths, so its config and log stop living beside the drive root.
            // No-ops once they are inside, and never touches a Steam-client
            // SteamVR, so it is free to ride this cadence.
            if (steamVr && !_steamVrPathsChecked)
            {
                _steamVrPathsChecked = true;
                try
                {
                    if (DriverInstaller.ContainOwnedSteamVrDataPaths())
                        Engine.SdlDiagLog.WriteLine(
                            "VR moved SteamVR's config and log inside the install folder");
                }
                catch { }
            }
            // Status tiers past "installed" (#287): the Settings card's
            // SteamVR row reads the background consumer and the VR slots'
            // SDK pipes itself, so the refresh only raises its notification.
            // The Dashboard's driver strip, which carried the same tiers,
            // is gone.
            _viewModel.Settings.RefreshSteamVrStatus();
            // Ownership (the Steam-free shape PadForge created) gates the
            // uninstall button; a Steam-client install never reads as owned.
            try { _viewModel.Settings.IsSteamVrOwned = DriverInstaller.GetOwnedSteamVrDir() != null; }
            catch { _viewModel.Settings.IsSteamVrOwned = false; }
        }

    }
}
