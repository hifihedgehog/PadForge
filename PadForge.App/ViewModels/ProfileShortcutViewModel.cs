using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;

namespace PadForge.ViewModels
{
    public partial class ProfileShortcutViewModel : ObservableObject
    {
        private readonly Action<ProfileShortcutViewModel> _deleteCallback;
        private readonly Action<ProfileShortcutViewModel> _saveCallback;

        public ProfileShortcutViewModel(
            GlobalMacroData data,
            Action<ProfileShortcutViewModel> deleteCallback,
            Action<ProfileShortcutViewModel> saveCallback)
        {
            Data = data ?? new GlobalMacroData();
            _deleteCallback = deleteCallback;
            _saveCallback = saveCallback;

            DeleteCommand = new RelayCommand(() => _deleteCallback?.Invoke(this));
            ClearCommand = new RelayCommand(() =>
            {
                // A recording under way ends with it, and the page puts
                // nothing back (ProfilesPage.CancelRecording).
                IsRecording = false;
                Data.TriggerEntries = null;
                RaiseCombo();
                _saveCallback?.Invoke(this);
            });

            _switchMode = Data.SwitchMode;

            // Persistent collections + stable-identity wrapper items.
            // The previous "return a new ObservableCollection each getter"
            // pattern replaced the ItemsSource instance on every culture
            // refresh; ComboBox responded by clearing SelectedItem and
            // writing null back through the binding setters, wiping
            // Data.TargetProfileId / TriggerDeviceGuid / SwitchMode.
            // Keeping the collection instance stable and binding selection
            // to a non-localized ID (ProfileId / DeviceGuid / Mode) means
            // culture refresh just mutates the sentinel item's DisplayName
            // in place — WPF re-renders the displayed text without touching
            // selection.
            InitSwitchModes();
            RebuildProfileChoices();
            RebuildDeviceChoices();

            Strings.CultureChanged += OnCultureChanged;
        }

        private void OnCultureChanged()
        {
            // Update localized sentinel-item display names in place. Selection
            // by Mode / ProfileId / DeviceGuid is unaffected because no item
            // is added or removed.
            foreach (var item in _switchModes)
            {
                item.DisplayName = item.Mode switch
                {
                    SwitchProfileMode.Next => Strings.Instance.Profiles_ShortcutMode_Next,
                    SwitchProfileMode.Previous => Strings.Instance.Profiles_ShortcutMode_Previous,
                    SwitchProfileMode.Specific => Strings.Instance.Profiles_ShortcutMode_Specific,
                    SwitchProfileMode.ToggleWindow => Strings.Instance.Profiles_ShortcutMode_ToggleWindow,
                    SwitchProfileMode.ToggleVCsDisabled => Strings.Instance.Profiles_ShortcutMode_ToggleVCsDisabled,
                    _ => item.DisplayName,
                };
            }
            foreach (var p in _profileChoices)
            {
                if (string.IsNullOrEmpty(p.ProfileId))
                    p.DisplayName = Strings.Instance.Profile_Default;
            }
            RefreshDeviceNames();
            RaiseCombo();
            OnPropertyChanged(nameof(LearnButtonText));
        }

        public GlobalMacroData Data { get; }

        // ─────────────────────────────────────────────
        //  Switch mode
        // ─────────────────────────────────────────────

        private SwitchProfileMode _switchMode;
        public SwitchProfileMode SwitchMode
        {
            get => _switchMode;
            set
            {
                if (SetProperty(ref _switchMode, value))
                {
                    Data.SwitchMode = value;
                    OnPropertyChanged(nameof(IsSpecificMode));
                    _saveCallback?.Invoke(this);
                }
            }
        }

        public bool IsSpecificMode => _switchMode == SwitchProfileMode.Specific;

        private readonly ObservableCollection<SwitchProfileModeItem> _switchModes = new();
        public ObservableCollection<SwitchProfileModeItem> SwitchModes => _switchModes;

        private void InitSwitchModes()
        {
            _switchModes.Add(new SwitchProfileModeItem(SwitchProfileMode.Next, Strings.Instance.Profiles_ShortcutMode_Next));
            _switchModes.Add(new SwitchProfileModeItem(SwitchProfileMode.Previous, Strings.Instance.Profiles_ShortcutMode_Previous));
            _switchModes.Add(new SwitchProfileModeItem(SwitchProfileMode.Specific, Strings.Instance.Profiles_ShortcutMode_Specific));
            _switchModes.Add(new SwitchProfileModeItem(SwitchProfileMode.ToggleWindow, Strings.Instance.Profiles_ShortcutMode_ToggleWindow));
            _switchModes.Add(new SwitchProfileModeItem(SwitchProfileMode.ToggleVCsDisabled, Strings.Instance.Profiles_ShortcutMode_ToggleVCsDisabled));
        }

        // ─────────────────────────────────────────────
        //  Target profile (Specific mode)
        // ─────────────────────────────────────────────

        /// <summary>Stable-ID selection target for the Profile dropdown.
        /// Empty string represents the localized "Default" sentinel; any
        /// other value is a profile's <see cref="ProfileEntry.Id"/>.</summary>
        public string TargetProfileId
        {
            get => Data.TargetProfileId ?? "";
            set
            {
                string id = string.IsNullOrEmpty(value) ? null : value;
                if (Data.TargetProfileId == id) return;
                Data.TargetProfileId = id;
                OnPropertyChanged();
                _saveCallback?.Invoke(this);
            }
        }

        private readonly ObservableCollection<ProfileChoice> _profileChoices = new();
        public ObservableCollection<ProfileChoice> ProfileChoices => _profileChoices;

        /// <summary>Rebuilds <see cref="ProfileChoices"/> from
        /// <see cref="SettingsManager.Profiles"/>. The page's DropDownOpened
        /// handler calls this so newly-saved / deleted profiles surface
        /// without a shortcut row teardown.</summary>
        public void RebuildProfileChoices()
        {
            string currentId = Data.TargetProfileId;
            _profileChoices.Clear();
            _profileChoices.Add(new ProfileChoice("", Strings.Instance.Profile_Default));
            var profiles = SettingsManager.Profiles;
            if (profiles != null)
            {
                foreach (var p in profiles)
                    _profileChoices.Add(new ProfileChoice(p.Id, p.Name));
            }
            // Restore FIRST, then notify. The notify makes the ComboBox re-read
            // TargetProfileId, so raising it while Data still held the value a
            // binding write-back had cleared made the box re-match against that
            // cleared value. The restore on the next line then fixed the model
            // with nothing left to tell the view, so the selection rendered
            // empty until something else raised the property.
            Data.TargetProfileId = currentId; // restore in case binding write-back overwrote it
            OnPropertyChanged(nameof(TargetProfileId));
        }

        // ─────────────────────────────────────────────
        //  Trigger device
        // ─────────────────────────────────────────────

        /// <summary>Stable-ID selection target for the Device dropdown.
        /// <see cref="Guid.Empty"/> represents the localized "Any device"
        /// sentinel.</summary>
        public Guid TriggerDeviceGuid
        {
            get => Data.TriggerDeviceGuid;
            set
            {
                if (Data.TriggerDeviceGuid == value) return;
                Data.TriggerDeviceGuid = value;
                OnPropertyChanged();
                // A key names its device only where this one does not.
                OnPropertyChanged(nameof(ComboParts));
                _saveCallback?.Invoke(this);
            }
        }

        private readonly ObservableCollection<DeviceChoice> _deviceChoices = new();
        public ObservableCollection<DeviceChoice> DeviceChoices => _deviceChoices;

        /// <summary>Names every entry of <see cref="DeviceChoices"/> again in
        /// place, on a language change and on each walk of the device list
        /// (InputService.OnDevicesUpdated): a device that connected or left
        /// reads as it is now. No entry is added or removed, so the box keeps
        /// its pick.</summary>
        internal void RefreshDeviceNames()
        {
            foreach (var d in _deviceChoices)
                d.DisplayName = d.DeviceGuid == Guid.Empty
                    ? Strings.Instance.Profiles_ShortcutDevice_Any
                    : ChoiceName(d.DeviceGuid);
        }

        /// <summary>Rebuilds <see cref="DeviceChoices"/> from
        /// <see cref="SettingsManager.UserDevices"/>. Called from the page's
        /// DropDownOpened handler so newly-connected / disconnected devices
        /// surface without a shortcut row teardown. The connected devices are
        /// listed, and the shortcut's own device with them while it is not
        /// connected, or after Remove Device took its record, so the box
        /// shows the device the shortcut answers.</summary>
        public void RebuildDeviceChoices()
        {
            Guid currentGuid = Data.TriggerDeviceGuid;
            bool listed = currentGuid == Guid.Empty;
            _deviceChoices.Clear();
            _deviceChoices.Add(new DeviceChoice(Guid.Empty, Strings.Instance.Profiles_ShortcutDevice_Any));
            var devices = SettingsManager.UserDevices?.Items;
            if (devices != null)
            {
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    foreach (var ud in devices)
                    {
                        bool stored = ud.InstanceGuid == currentGuid;
                        if (!ud.IsOnline && !stored) continue;
                        listed |= stored;
                        string name = ChoiceName(ud);
                        if (!string.IsNullOrEmpty(name))
                            _deviceChoices.Add(new DeviceChoice(ud.InstanceGuid, name));
                    }
                }
            }
            if (!listed)
                _deviceChoices.Add(new DeviceChoice(currentGuid, Strings.Instance.Profiles_ShortcutDevice_Removed));
            // The stored device goes back first and the box reads it after,
            // the order the profile list below keeps: whatever the Clear()
            // wrote through the box is gone before anything reads it.
            Data.TriggerDeviceGuid = currentGuid;
            OnPropertyChanged(nameof(TriggerDeviceGuid));
        }

        // ─────────────────────────────────────────────
        //  Button combo
        // ─────────────────────────────────────────────

        /// <summary>The seconds left to record, "(4 s)" in the language's
        /// own form.</summary>
        private string Countdown
            => string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Strings.Instance.Profiles_ShortcutCountdown_Format, _recordingCountdown);

        public string ButtonComboDisplay
        {
            get
            {
                var entries = Data.TriggerEntries;
                if (_isRecording && (entries == null || entries.Length == 0))
                    return Strings.Instance.Profiles_ShortcutLearning + " " + Countdown;
                if (entries == null || entries.Length == 0)
                    return Strings.Instance.Common_None;

                bool anyGamepad = AnswersAnyGamepad;
                string combo = string.Join(" + ", entries.Select(e =>
                {
                    string name = NameOf(e);
                    string deviceName = anyGamepad ? null : ResolveDeviceName(e.DeviceInstanceGuid);
                    return deviceName != null ? $"{name} ({deviceName})" : name;
                }));
                return _isRecording ? combo + " " + Countdown : combo;
            }
        }

        /// <summary>The recorded inputs, one for each key the row draws
        /// (#574). A key names its device only where the row's own device
        /// does not: an input of the picked device needs no second
        /// mention, and neither does one of a gamepad with Any Connected
        /// Device picked, since every gamepad answers. Any other key says
        /// which device it was recorded on.</summary>
        public IReadOnlyList<ShortcutKeyPart> ComboParts
        {
            get
            {
                var entries = Data.TriggerEntries;
                if (entries == null || entries.Length == 0) return Array.Empty<ShortcutKeyPart>();
                bool anyGamepad = AnswersAnyGamepad;
                return entries.Select(e => new ShortcutKeyPart(NameOf(e),
                    anyGamepad || e.DeviceInstanceGuid == Data.TriggerDeviceGuid ? null : ResolveDeviceName(e.DeviceInstanceGuid))).ToArray();
            }
        }

        /// <summary>Whether every gamepad answers the shortcut: Any Connected
        /// Device is picked, and all its inputs were recorded on one
        /// gamepad.</summary>
        private bool AnswersAnyGamepad
            => Data.TriggerDeviceGuid == Guid.Empty && Data.TriggerEntries is { Length: > 0 } entries
               && entries.All(e => e.DeviceInstanceGuid == entries[0].DeviceInstanceGuid)
               && InputManager.IsAnyGamepad(FindDevice(entries[0].DeviceInstanceGuid));

        /// <summary>Whether any input is recorded.</summary>
        public bool HasCombo => Data.TriggerEntries is { Length: > 0 };

        /// <summary>What the row says after its keys: None while there are
        /// none, and while it records the seconds left, led by Recording
        /// until a button is held.</summary>
        public string ComboNote
        {
            get
            {
                if (_isRecording)
                    return HasCombo
                        ? Countdown
                        : Strings.Instance.Profiles_ShortcutLearning + " " + Countdown;
                return HasCombo ? string.Empty : Strings.Instance.Common_None;
            }
        }

        private static string NameOf(TriggerButtonEntry e) => e.IsAxis
            ? ResolveAxisName(e.AxisIndex, e.DeviceInstanceGuid, e.AxisDirection)
            : e.PovIndex >= 0 ? MacroItem.FormatPovTrigger(e.PovIndex + ":" + e.PovAngle)
            : ResolveButtonName(e.ButtonIndex, e.DeviceInstanceGuid);

        /// <summary>Every reading of the recorded inputs: the sentence, the
        /// keys and what stands after them.</summary>
        private void RaiseCombo()
        {
            OnPropertyChanged(nameof(ButtonComboDisplay));
            OnPropertyChanged(nameof(ComboParts));
            OnPropertyChanged(nameof(HasCombo));
            OnPropertyChanged(nameof(ComboNote));
        }

        /// <summary>
        /// Resolves a raw button index to a friendly name. Uses gamepad standard
        /// names (A, B, X, Y, etc.) for indices 0-10 on gamepad-type devices.
        /// </summary>
        private static string ResolveButtonName(int index, Guid deviceGuid)
        {
            // Standard gamepad button names (SDL gamepad API order, indices 0-10).
            bool isGamepad = false;
            var devices = SettingsManager.UserDevices?.Items;
            if (devices != null)
            {
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    var ud = devices.FirstOrDefault(d => d.InstanceGuid == deviceGuid);
                    if (ud != null)
                        isGamepad = ud.CapType == Engine.InputDeviceType.Gamepad;
                }
            }

            if (isGamepad && index >= 0 && index <= 10)
            {
                return index switch
                {
                    0 => "A",
                    1 => "B",
                    2 => "X",
                    3 => "Y",
                    4 => Strings.Instance.Btn_LeftShoulder,
                    5 => Strings.Instance.Btn_RightShoulder,
                    6 => Strings.Instance.Btn_Back,
                    7 => Strings.Instance.Btn_Start,
                    8 => Strings.Instance.Btn_LeftStickButton,
                    9 => Strings.Instance.Btn_RightStickButton,
                    10 => Strings.Instance.Btn_Guide,
                    _ => string.Format(Strings.Instance.Macro_Btn_Format, index + 1)
                };
            }

            // Keyboard: try to resolve virtual key name.
            if (devices != null)
            {
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    var ud = devices.FirstOrDefault(d => d.InstanceGuid == deviceGuid);
                    if (ud != null && ud.CapType == Engine.InputDeviceType.Keyboard)
                    {
                        if (Enum.IsDefined(typeof(VirtualKey), index))
                            return MacroAction.VirtualKeyDisplayName((VirtualKey)index);
                    }
                }
            }

            return string.Format(Strings.Instance.Macro_Btn_Format, index + 1);
        }

        private static string ResolveAxisName(int index, Guid deviceGuid, AxisTriggerDirection direction)
        {
            bool isGamepad = false;
            var devices = SettingsManager.UserDevices?.Items;
            if (devices != null)
            {
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    var ud = devices.FirstOrDefault(d => d.InstanceGuid == deviceGuid);
                    if (ud != null)
                        isGamepad = ud.CapType == Engine.InputDeviceType.Gamepad;
                }
            }

            string dirSuffix = direction == AxisTriggerDirection.Positive ? "+" : "–"; // + or –

            var s = Strings.Instance;
            if (isGamepad && index >= 0 && index <= 5)
            {
                string name = index switch
                {
                    0 => s.Btn_LeftStickX,
                    1 => s.Btn_LeftStickY,
                    2 => s.Btn_LeftTrigger,
                    3 => s.Btn_RightStickX,
                    4 => s.Btn_RightStickY,
                    _ => s.Btn_RightTrigger,
                };
                return name + " " + dirSuffix;
            }

            return string.Format(s.DevObj_AxisN, index) + " " + dirSuffix;
        }

        /// <summary>A key's device, named as the Devices page and Driven by
        /// name it: a merged row and a built-in plugin's device in the
        /// language in use.</summary>
        private static string ResolveDeviceName(Guid deviceGuid)
            => InputService.LocalizedDeviceName(FindDevice(deviceGuid));

        private static UserDevice FindDevice(Guid deviceGuid)
        {
            if (deviceGuid == Guid.Empty) return null;
            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null) return null;
            lock (SettingsManager.UserDevices.SyncRoot)
                return devices.FirstOrDefault(d => d.InstanceGuid == deviceGuid);
        }

        /// <summary>A device's entry in the Device picker, named as the
        /// Devices page names it.</summary>
        private static string ChoiceName(UserDevice ud)
        {
            string name = InputService.LocalizedDeviceName(ud);
            if (string.IsNullOrEmpty(name) || ud.IsOnline) return name;
            return string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Strings.Instance.Profiles_ShortcutDevice_NotConnected_Format, name);
        }

        /// <summary>The picker's name for the device
        /// <paramref name="deviceGuid"/>.</summary>
        private static string ChoiceName(Guid deviceGuid)
        {
            var ud = FindDevice(deviceGuid);
            return ud == null ? Strings.Instance.Profiles_ShortcutDevice_Removed : ChoiceName(ud);
        }

        // ─────────────────────────────────────────────
        //  Learn mode
        // ─────────────────────────────────────────────

        private bool _isRecording;
        public bool IsRecording
        {
            get => _isRecording;
            set
            {
                if (SetProperty(ref _isRecording, value))
                {
                    OnPropertyChanged(nameof(LearnButtonText));
                    OnPropertyChanged(nameof(LearnButtonIcon));
                    RaiseCombo();
                }
            }
        }

        /// <summary>The record button's name for a screen reader: the word
        /// its face draws, Stop while it records and Record otherwise
        /// (#574, the shared RecordFace).</summary>
        public string LearnButtonText => _isRecording
            ? Strings.Instance.Common_Stop
            : Strings.Instance.Common_Record;

        public string LearnButtonIcon => _isRecording ? "" : ""; // Stop : Record

        /// <summary>
        /// Called when Learn mode captures buttons. Sets TriggerEntries from
        /// the recorded per-button device associations.
        /// </summary>
        public void SetLearnedButtons(TriggerButtonEntry[] entries)
        {
            Data.TriggerEntries = entries;
            IsRecording = false;
            RaiseCombo();
            OnPropertyChanged(nameof(LearnButtonText));
            _saveCallback?.Invoke(this);
        }

        public void CancelRecording()
        {
            IsRecording = false;
            RaiseCombo();
        }

        /// <summary>Notifies the UI that the combo display changed (during live recording).</summary>
        public void NotifyComboChanged() => RaiseCombo();

        private int _recordingCountdown;
        /// <summary>Seconds remaining in the recording countdown.</summary>
        public int RecordingCountdown
        {
            get => _recordingCountdown;
            set
            {
                if (SetProperty(ref _recordingCountdown, value))
                    RaiseCombo();
            }
        }

        // ─────────────────────────────────────────────
        //  Commands
        // ─────────────────────────────────────────────

        public RelayCommand DeleteCommand { get; }
        public RelayCommand ClearCommand { get; }
    }

    /// <summary>One recorded input of a shortcut, as its row draws a key
    /// (#574): the input's name, and the device it is on where the row's
    /// own device does not say it.</summary>
    public sealed class ShortcutKeyPart
    {
        public ShortcutKeyPart(string name, string device)
        {
            Name = name ?? string.Empty;
            Device = device ?? string.Empty;
        }

        /// <summary>The input's name: Guide, Right Shoulder, LT+.</summary>
        public string Name { get; }

        /// <summary>The device the input is on, or empty.</summary>
        public string Device { get; }

        /// <summary>The device after the name on the key, two spaces in, or
        /// nothing.</summary>
        public string DeviceTail => Device.Length == 0 ? string.Empty : "  " + Device;
    }

    /// <summary>Mutable mode-list item — the Mode value is stable, the
    /// DisplayName updates in place on culture change so the persistent
    /// ItemsSource collection never has to be rebuilt.</summary>
    public class SwitchProfileModeItem : ObservableObject
    {
        public SwitchProfileMode Mode { get; }
        private string _displayName;
        public string DisplayName
        {
            get => _displayName;
            set => SetProperty(ref _displayName, value);
        }
        public SwitchProfileModeItem(SwitchProfileMode mode, string displayName)
        {
            Mode = mode;
            _displayName = displayName;
        }
        public override string ToString() => _displayName;
    }

    /// <summary>Mutable profile-list item — ProfileId is stable (empty
    /// string for the "Default" sentinel), DisplayName updates in place
    /// on culture change.</summary>
    public class ProfileChoice : ObservableObject
    {
        public string ProfileId { get; }
        private string _displayName;
        public string DisplayName
        {
            get => _displayName;
            set => SetProperty(ref _displayName, value);
        }
        public ProfileChoice(string profileId, string displayName)
        {
            ProfileId = profileId ?? "";
            _displayName = displayName;
        }
        public override string ToString() => _displayName;
    }

    /// <summary>Mutable device-list item — DeviceGuid is stable
    /// (<see cref="Guid.Empty"/> for the "Any device" sentinel),
    /// DisplayName updates in place on culture change.</summary>
    public class DeviceChoice : ObservableObject
    {
        public Guid DeviceGuid { get; }
        private string _displayName;
        public string DisplayName
        {
            get => _displayName;
            set => SetProperty(ref _displayName, value);
        }
        public DeviceChoice(Guid deviceGuid, string displayName)
        {
            DeviceGuid = deviceGuid;
            _displayName = displayName;
        }
        public override string ToString() => _displayName;
    }
}
