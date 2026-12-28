using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Views
{
    public partial class ProfilesPage : UserControl
    {
        public ProfilesPage()
        {
            InitializeComponent();
            // A file dropped from Explorer while PadForge runs with rights
            // the shell lacks (ShellDrop). The target's visibility event
            // keeps it.
            _ = new ShellDrop(ProfileGridHost, ImportDroppedFiles);
            // The drop tile shares the cards' grid through a
            // CompositeCollection, and its CollectionContainer sits outside
            // the visual tree, so a DataContext binding cannot reach the
            // profiles. Hand it the collection directly whenever the view
            // model lands, as Home does for its cards.
            DataContextChanged += (_, e) =>
            {
                if (e.NewValue is SettingsViewModel vm)
                    ProfilesCollectionContainer.Collection = vm.ProfileItems;
            };
            ShowStarters();
            Loaded += (_, _) =>
            {
                Strings.CultureChanged -= ShowStarters;
                Strings.CultureChanged += ShowStarters;
                ShowStarters();
            };
            Unloaded += (_, _) => Strings.CultureChanged -= ShowStarters;
        }

        // ─────────────────────────────────────────────
        //  External Control (#366, #600)
        // ─────────────────────────────────────────────

        /// <summary>Hands the External Control card the view model that
        /// holds Automation's switch and level (#600), whose one line the
        /// card prints. The page's own view model is the Settings one, and
        /// Automation is an extra. MainWindow calls it once at startup.</summary>
        public void BindAutomationState(DashboardViewModel dashboard)
        {
            AutomationStateHost.DataContext = dashboard;
        }

        /// <summary>Raised by the External Control card's button, which opens
        /// the Automation extra's page.</summary>
        public event EventHandler OpenAutomationRequested;

        private void OpenAutomation_Click(object sender, RoutedEventArgs e)
            => OpenAutomationRequested?.Invoke(this, EventArgs.Empty);

        // ─────────────────────────────────────────────
        //  Starter profiles (#574)
        // ─────────────────────────────────────────────

        /// <summary>How many starter profiles the page shows: the catalog's
        /// first four, one row of tiles on the board. Get Profiles lists
        /// them all.</summary>
        internal const int StarterTileCount = 4;

        /// <summary>Set by MainWindow: adds a starter profile to the user's
        /// profiles, as Save Profile does in Get Profiles.</summary>
        internal Action<StarterProfileInfo> AddStarter { get; set; }

        private string _lastStarterKey;
        private long _lastStarterAt;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        /// <summary>A tile reads its words from the strings as it is made,
        /// so a change of language makes the tiles again.</summary>
        private void ShowStarters()
            => StarterTiles.ItemsSource = StarterProfileCatalog.All.Take(StarterTileCount).ToArray();

        /// <summary>Whether a click on a starter's tile adds its profile.
        /// The second click of a double click on one tile does not, nor does
        /// a held Enter's repeat: each would add the profile again under a
        /// numbered name.</summary>
        internal static bool AddsStarter(string key, string lastKey, long now, long lastAt, long doubleClickMs)
            => !string.Equals(key, lastKey, StringComparison.Ordinal) || now - lastAt > doubleClickMs;

        private void StarterTile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not StarterProfileInfo info) return;
            long now = Environment.TickCount64;
            bool adds = AddsStarter(info.Key, _lastStarterKey, now, _lastStarterAt, GetDoubleClickTime());
            _lastStarterKey = info.Key;
            _lastStarterAt = now;
            if (adds) AddStarter?.Invoke(info);
        }

        // ─────────────────────────────────────────────
        //  The cards (#574)
        // ─────────────────────────────────────────────

        /// <summary>A double click on a card loads its profile. The card's Load
        /// button does it from the keyboard.</summary>
        private void ProfileCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2 || DataContext is not SettingsViewModel vm) return;
            if ((sender as FrameworkElement)?.DataContext is not ProfileListItem item) return;
            if (!vm.LoadProfileCommand.CanExecute(item)) return;
            vm.LoadProfileCommand.Execute(item);
            e.Handled = true;
        }

        /// <summary>Opens a card's More menu under its button, on the card's own
        /// profile. A context menu is outside the page's tree, so it is handed
        /// the card's item for its gates and its items' clicks.</summary>
        private void CardMore_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.ContextMenu == null) return;
            button.ContextMenu.DataContext = button.DataContext;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        }

        /// <summary>A More menu's item runs its command on the card's profile.</summary>
        private void ProfileMenu_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not SettingsViewModel vm) return;
            if (sender is not FrameworkElement { DataContext: ProfileListItem item, Tag: string action }) return;
            ICommand command = action switch
            {
                "Edit" => vm.EditProfileCommand,
                "SaveAs" => vm.SaveAsProfileCommand,
                "SaveHere" => vm.SaveSetupHereCommand,
                "Export" => vm.ExportProfileCommand,
                "Delete" => vm.DeleteProfileCommand,
                _ => null,
            };
            if (command?.CanExecute(item) == true) command.Execute(item);
        }

        /// <summary>Raised by a controller's picture on the active profile's
        /// card, with the controller's slot: the picture opens that
        /// controller's page.</summary>
        public event EventHandler<int> ControllerOpenRequested;

        private void ProfileStill_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ProfileController controller })
                ControllerOpenRequested?.Invoke(this, controller.Slot);
        }

        /// <summary>The drop tile opens Get Profiles on Import a File, as the board links it.</summary>
        private void DropTile_Click(object sender, RoutedEventArgs e)
            => (DataContext as SettingsViewModel)?.GetProfilesCommand.Execute("File");

        // ─────────────────────────────────────────────
        //  Drop-zone import (#175)
        // ─────────────────────────────────────────────

        /// <summary>Set by MainWindow: consumes a dropped profile file through
        /// the same code path as Get Profiles' Import a File.</summary>
        internal Action<string> ImportProfileFile { get; set; }

        /// <summary>A file Import a File takes: a .pfprofile, or another
        /// tool's config (#561), whose content then decides. Get Profiles'
        /// drop zone takes the same files.</summary>
        internal static bool IsImportableFile(string file)
            => file != null
               && (file.EndsWith(PadForge.Common.ProfileTransfer.FileExtension, StringComparison.OrdinalIgnoreCase)
                   || PadForge.Common.ConfigImport.ForeignConfigImporter.HandlesFile(file));

        /// <summary>True when the drag carries at least one importable file.</summary>
        internal static bool IsProfileFileDrag(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return false;
            return e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                   files.Any(IsImportableFile);
        }

        private void ProfileList_DragEnter(object sender, DragEventArgs e)
        {
            bool valid = IsProfileFileDrag(e);
            e.Effects = valid ? DragDropEffects.Copy : DragDropEffects.None;
            ProfileDropOverlay.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
            e.Handled = true;
        }

        private void ProfileList_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = IsProfileFileDrag(e) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void ProfileList_DragLeave(object sender, DragEventArgs e)
        {
            ProfileDropOverlay.Visibility = Visibility.Collapsed;
        }

        private void ProfileList_Drop(object sender, DragEventArgs e)
        {
            ProfileDropOverlay.Visibility = Visibility.Collapsed;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            ImportDroppedFiles(files);
            e.Handled = true;
        }

        /// <summary>The files of a drop on the tile or the cards, from WPF's
        /// drop or the shell's: each one Import a File takes is
        /// imported.</summary>
        private void ImportDroppedFiles(string[] files)
        {
            foreach (var file in files)
            {
                if (IsImportableFile(file))
                    ImportProfileFile?.Invoke(file);
            }
        }

        // ─────────────────────────────────────────────
        //  Profile shortcuts
        // ─────────────────────────────────────────────

        /// <summary>Set by MainWindow to enable shortcut recording.</summary>
        internal InputService InputService { get; set; }

        /// <summary>Set by MainWindow to trigger settings save on shortcut changes.</summary>
        internal Action OnShortcutsChanged { get; set; }

        private void AddShortcut_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not SettingsViewModel vm) return;

            var data = new GlobalMacroData { SwitchMode = SwitchProfileMode.Next };
            var shortcut = new ProfileShortcutViewModel(data, OnDeleteShortcut, OnShortcutChanged);
            vm.ProfileShortcuts.Add(shortcut);
            SaveShortcutsToSettings(vm);
        }

        private void OnDeleteShortcut(ProfileShortcutViewModel shortcut)
        {
            if (DataContext is not SettingsViewModel vm) return;
            // A row deleted while it records ends its recording here: the
            // timer and the hold on global macros would run on to the
            // timeout for a row that is gone.
            if (ReferenceEquals(_recordingShortcut, shortcut)) CancelRecording();
            vm.ProfileShortcuts.Remove(shortcut);
            SaveShortcutsToSettings(vm);
        }

        private void OnShortcutChanged(ProfileShortcutViewModel _)
        {
            if (DataContext is SettingsViewModel vm)
                SaveShortcutsToSettings(vm);
        }

        private void SaveShortcutsToSettings(SettingsViewModel vm)
        {
            SettingsManager.GlobalMacros = vm.ProfileShortcuts
                .Select(s => s.Data)
                .ToArray();
            OnShortcutsChanged?.Invoke();
        }

        // Persistent ProfileChoices / DeviceChoices stay alive across the
        // shortcut row's lifetime; rebuild on DropDownOpened so newly-saved
        // profiles / newly-connected devices surface without needing a
        // shortcut row teardown. Mirrors the pattern used elsewhere (e.g.
        // MicLedDevicePicker_DropDownOpened in PadPage.xaml.cs).
        private void ProfileChoices_DropDownOpened(object sender, EventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ProfileShortcutViewModel shortcut)
                shortcut.RebuildProfileChoices();
        }

        private void DeviceChoices_DropDownOpened(object sender, EventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ProfileShortcutViewModel shortcut)
                shortcut.RebuildDeviceChoices();
        }

        // ─────────────────────────────────────────────
        //  Shortcut button recording
        // ─────────────────────────────────────────────

        private ProfileShortcutViewModel _recordingShortcut;
        private DispatcherTimer _recordTimer;
        private TriggerButtonEntry[] _lastRecordedEntries;
        /// <summary>What was held together, however unevenly it is let
        /// go.</summary>
        private RecordedCombo<TriggerButtonEntry> _recordedCombo;
        /// <summary>The combo that was on the shortcut before recording began.
        /// Starting a Learn clears TriggerEntries so the capture starts from
        /// empty, and without this the existing combo was simply destroyed:
        /// canceling or timing out left the shortcut with no trigger at all.</summary>
        private TriggerButtonEntry[] _preRecordEntries;
        private Dictionary<Guid, int[]> _recordAxisBaselines;
        /// <summary>The wheels of the mice that are connected.</summary>
        private RecordedWheel _recordWheel;
        private const float AxisRecordDeltaThreshold = 0.25f;
        /// <summary>How far a mouse's wheel turns before it is recorded, and
        /// the shortcut's point from the middle: a little over half a
        /// notch.</summary>
        private const float WheelDelta = RecordedWheel.Threshold / 65535f;
        private DateTime _recordStartTime;
        private const double RecordTimeoutSeconds = 5;

        private void ShortcutLearn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.DataContext is not ProfileShortcutViewModel shortcut)
                return;

            if (shortcut.IsRecording)
            {
                // Stop control (#175 item 8): a click during recording ends
                // the capture through the same path the timeout takes, so it
                // keeps the last-held combo (or cancels when nothing was
                // pressed yet) instead of dead-returning.
                if (_recordingShortcut == shortcut)
                    StopRecording();
                else
                    shortcut.CancelRecording(); // Stale flag, no live session.
                return;
            }

            // A recording on another shortcut ends as Stop ends it, since its
            // row shows what it has recorded. So does one of another recorder.
            if (_recordingShortcut != null)
                StopRecording();
            OneRecording.Begin(StopRecording);

            _recordingShortcut = shortcut;
            _lastRecordedEntries = null;
            _recordedCombo = new RecordedCombo<TriggerButtonEntry>(IsTheRecorded, input => input.PovIndex < 0 ? -1 : input.PovAngle);
            _preRecordEntries = shortcut.Data.TriggerEntries;
            shortcut.IsRecording = true;
            shortcut.Data.TriggerEntries = null;

            // Capture axis baselines for all devices so we detect movement, not resting position.
            _recordAxisBaselines = new Dictionary<Guid, int[]>();
            var devices = SettingsManager.UserDevices?.Items;
            if (devices != null)
            {
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    foreach (var ud in devices)
                    {
                        if (ud.IsOnline && ud.InputState?.Axis != null)
                            _recordAxisBaselines[ud.InstanceGuid] = (int[])ud.InputState.Axis.Clone();
                    }
                    var picked = shortcut.Data.TriggerDeviceGuid;
                    _recordWheel = new RecordedWheel(devices, device => device.CapType == PadForge.Engine.InputDeviceType.Keyboard
                        && (picked == Guid.Empty || device.InstanceGuid == picked));
                }
            }

            _recordStartTime = DateTime.UtcNow;
            InputService?.SetSuppressGlobalMacros(true);

            _recordTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _recordTimer.Tick += RecordTimer_Tick;
            _recordTimer.Start();
        }

        /// <summary>Whether an input held now is a recorded one: the same
        /// button, axis and way, or hat, on the same device.</summary>
        private static bool IsTheRecorded(TriggerButtonEntry held, TriggerButtonEntry recorded)
            => held.DeviceInstanceGuid == recorded.DeviceInstanceGuid
               && held.IsAxis == recorded.IsAxis && held.AxisIndex == recorded.AxisIndex && held.AxisDirection == recorded.AxisDirection
               && held.ButtonIndex == recorded.ButtonIndex && held.PovIndex == recorded.PovIndex;

        private void StopRecording()
        {
            // Clear ended it before the next tick, and what it cleared stays
            // cleared.
            if (_recordingShortcut is { IsRecording: false })
            {
                CancelRecording();
                return;
            }
            _recordTimer?.Stop();
            if (_recordingShortcut != null && _lastRecordedEntries != null && _lastRecordedEntries.Length > 0)
            {
                _recordingShortcut.SetLearnedButtons(_lastRecordedEntries);
            }
            else
            {
                // Sibling of the restore in CancelRecording, and the one that
                // actually fires most often: this is the TIMEOUT path, where
                // the user pressed nothing. Learn cleared TriggerEntries at
                // start, so without putting the backup back the shortcut is
                // left with no trigger at all.
                if (_recordingShortcut != null
                    && (_recordingShortcut.Data.TriggerEntries == null
                        || _recordingShortcut.Data.TriggerEntries.Length == 0))
                {
                    _recordingShortcut.Data.TriggerEntries = _preRecordEntries;
                }
                _recordingShortcut?.CancelRecording();
            }
            _preRecordEntries = null;
            _recordingShortcut = null;
            _lastRecordedEntries = null;
            _recordAxisBaselines = null;
            _recordWheel?.Dispose();
            _recordWheel = null;
            ResumeShortcuts();
        }

        /// <summary>Lets the shortcuts answer again as a recording ends. The
        /// engine looked at none of them meanwhile, and the buttons are mostly
        /// still held. So every shortcut counts as held until the engine looks
        /// again, and none runs before its buttons were let go once: not the
        /// recorded one, and no other on some of the same buttons.</summary>
        private void ResumeShortcuts()
        {
            foreach (var shortcut in SettingsManager.GlobalMacros ?? Array.Empty<GlobalMacroData>())
                shortcut.WasTriggerActive = true;
            InputService?.SetSuppressGlobalMacros(false);
        }

        private void RecordTimer_Tick(object sender, EventArgs e)
        {
            if (_recordingShortcut == null)
            {
                _recordTimer?.Stop();
                return;
            }

            // Clear ended the recording.
            if (!_recordingShortcut.IsRecording)
            {
                CancelRecording();
                return;
            }

            // Auto-stop after timeout — saves last-held combo.
            double elapsed = (DateTime.UtcNow - _recordStartTime).TotalSeconds;
            if (elapsed >= RecordTimeoutSeconds)
            {
                StopRecording();
                return;
            }

            // Show countdown in the combo display.
            int remaining = (int)Math.Ceiling(RecordTimeoutSeconds - elapsed);
            _recordingShortcut.RecordingCountdown = remaining;

            // Scan devices for pressed buttons and update the live display.
            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null) return;

            var filterGuid = _recordingShortcut.Data.TriggerDeviceGuid;
            var entries = new System.Collections.Generic.List<TriggerButtonEntry>();

            lock (SettingsManager.UserDevices.SyncRoot)
            {
                foreach (var ud in devices)
                {
                    if (!ud.IsOnline || ud.InputState == null) continue;
                    if (filterGuid != Guid.Empty && ud.InstanceGuid != filterGuid) continue;
                    // Skip merged/aggregate devices when scanning "Any Device" — they
                    // duplicate child device buttons. But allow if explicitly selected.
                    if (filterGuid == Guid.Empty && ud.DevicePath != null && ud.DevicePath.StartsWith("aggregate://")) continue;

                    // Detect pressed buttons.
                    var buttons = ud.InputState.Buttons;
                    for (int i = 0; i < buttons.Length; i++)
                    {
                        if (buttons[i])
                        {
                            if (RecordedClick.Is(ud, i, _recordingShortcut) || RecordedAny.IsBesideItsOwn(ud, buttons, i)) continue;
                            entries.Add(new TriggerButtonEntry
                            {
                                ButtonIndex = i,
                                DeviceInstanceGuid = ud.InstanceGuid,
                                DeviceProductGuid = ud.ProductGuid
                            });
                        }
                    }

                    // Detect hats, the D-pad of a gamepad among them.
                    var povs = ud.InputState.Povs;
                    for (int i = 0; i < povs.Length; i++)
                    {
                        if (povs[i] >= 0)
                        {
                            entries.Add(new TriggerButtonEntry
                            {
                                ButtonIndex = -1,
                                PovIndex = i,
                                PovAngle = povs[i],
                                DeviceInstanceGuid = ud.InstanceGuid,
                                DeviceProductGuid = ud.ProductGuid
                            });
                        }
                    }

                    // Detect axes that moved significantly from their baseline.
                    var axes = ud.InputState.Axis;
                    if (axes != null && _recordAxisBaselines != null
                        && _recordAxisBaselines.TryGetValue(ud.InstanceGuid, out var baseline))
                    {
                        // Scan the slots the pad actually populates. The count
                        // alone stopped being a valid upper bound once the axis
                        // list went sparse: a Move Navigation reports ten axes
                        // whose highest slot is 15, so a dense 0..count-1 scan
                        // would miss its L1 and every d-pad pressure axis.
                        var axisSlots = ud.CapAxisIndices;
                        int axisCount = axisSlots != null && axisSlots.Length > 0
                            ? axisSlots.Length
                            : (ud.CapAxeCount > 0 ? Math.Min(ud.CapAxeCount, axes.Length) : axes.Length);
                        for (int n = 0; n < axisCount; n++)
                        {
                            int i = axisSlots != null && axisSlots.Length > 0 ? axisSlots[n] : n;
                            if (i >= axes.Length || i >= baseline.Length) continue;
                            // The way of the pointer to Stop is no input.
                            if (ud.IsMouse && i < 2) continue;
                            bool wheel = ud.IsMouse && i == RecordedWheel.Axis;
                            float rawDelta = (wheel ? _recordWheel?.Take(ud.InstanceGuid, ud.InputState) ?? 0 : axes[i] - baseline[i]) / 65535f;
                            float absDelta = Math.Abs(rawDelta);
                            if (absDelta >= (wheel ? WheelDelta : AxisRecordDeltaThreshold))
                            {
                                // Determine direction from baseline movement.
                                var direction = rawDelta > 0
                                    ? AxisTriggerDirection.Positive
                                    : AxisTriggerDirection.Negative;

                                float currentNormalized = axes[i] / 65535f;
                                // For positive: threshold is slightly below recorded position.
                                // For negative: threshold is slightly above recorded position.
                                // This ensures the center rest position (~0.5) doesn't trigger.
                                // A trigger rests at 0, so one recorded with a light pull fires
                                // from a light pull, and from 0.6 at the latest. A wheel's pedal
                                // can read as the center until it is first touched. A mouse's
                                // wheel fires from one notch, and may have gone back already.
                                float triggerThreshold = wheel
                                    ? 0.5f + Math.Sign(rawDelta) * WheelDelta
                                    : direction == AxisTriggerDirection.Positive
                                    ? PadForge.Common.Input.InputManager.AxisRestsAtZero("Axis " + i, ud)
                                        ? Math.Min(0.6f, currentNormalized - 0.05f)
                                        : Math.Max(0.6f, currentNormalized - 0.05f)   // Must be well above center
                                    : Math.Min(0.4f, currentNormalized + 0.05f);  // Must be well below center

                                entries.Add(new TriggerButtonEntry
                                {
                                    IsAxis = true,
                                    AxisIndex = i,
                                    AxisThreshold = triggerThreshold,
                                    AxisDirection = direction,
                                    DeviceInstanceGuid = ud.InstanceGuid,
                                    DeviceProductGuid = ud.ProductGuid
                                });
                            }
                        }
                    }
                }
            }

            // Update live display if buttons are pressed.
            var combo = _recordedCombo.Look(entries);
            // A trigger pulled on takes its point along, up to 0.6. A stick's
            // point lies there or beyond.
            foreach (var held in entries)
                if (held.IsAxis && held.AxisDirection == AxisTriggerDirection.Positive && held.AxisThreshold <= 0.6f
                    && combo.Find(k => IsTheRecorded(held, k)) is { } kept && kept.AxisThreshold < held.AxisThreshold)
                    kept.AxisThreshold = held.AxisThreshold;
            if (entries.Count > 0)
            {
                _lastRecordedEntries = combo.ToArray();
                // Temporarily set entries for display, but don't save yet.
                _recordingShortcut.Data.TriggerEntries = _lastRecordedEntries;
                _recordingShortcut.NotifyComboChanged();
            }
        }

        private void CancelRecording()
        {
            _recordTimer?.Stop();
            // Put back what Learn cleared. Both exits from a recording that
            // captured nothing, the explicit cancel and the timeout, land
            // here, and neither restored the combo the user already had.
            // What the user cleared meanwhile stays cleared.
            if (_recordingShortcut is { IsRecording: true }
                && (_recordingShortcut.Data.TriggerEntries == null
                    || _recordingShortcut.Data.TriggerEntries.Length == 0))
            {
                _recordingShortcut.Data.TriggerEntries = _preRecordEntries;
            }
            _preRecordEntries = null;
            _recordingShortcut?.CancelRecording();
            _recordingShortcut = null;
            _recordAxisBaselines = null;
            _recordWheel?.Dispose();
            _recordWheel = null;
            ResumeShortcuts();
        }
    }
}
