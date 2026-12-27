using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Resources.Strings;

namespace PadForge.ViewModels
{
    /// <summary>
    /// ViewModel for the Devices page. Shows a list of all detected input
    /// devices (online and offline) and raw input state for the selected device.
    /// </summary>
    public partial class DevicesViewModel : ViewModelBase
    {
        public DevicesViewModel()
        {
            Title = Strings.Instance.Devices_Title;
            // A device's lights becoming known shows its Map Key Lights
            // button (#557). The page lives as long as the app.
            PadForge.Common.Input.Peripherals.PeripheralLightMaps.Changed += OnKeyLightsChanged;
            PadForge.Common.Input.Peripherals.PeripheralOutputs.LinksChanged += OnKeyLightsChanged;
            SdlMapping = new SdlMappingCard(this);
        }

        /// <summary>The SDL Mapping card under Test Inputs (#600 item 45).</summary>
        public SdlMappingCard SdlMapping { get; }

        /// <summary>Raised on a backend's or the link pass's thread.</summary>
        private void OnKeyLightsChanged()
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() => SelectedDevice?.RefreshKeyLights()));
        }

        protected override void OnCultureChanged()
        {
            Title = Strings.Instance.Devices_Title;
            OnPropertyChanged(nameof(DriverBindText));
            OnPropertyChanged(nameof(DriverRestoreText));
            // The Test Inputs card's line and the Used By chips' names are
            // built from the string table.
            OnPropertyChanged(nameof(TestPressedLead));
            OnPropertyChanged(nameof(TestPressedTail));
            // The two touchpad previews' labels are worded from it too.
            OnPropertyChanged(nameof(TouchpadLabel));
            OnPropertyChanged(nameof(Touchpad2Label));
            RenamePressed();
            // The Head Tracker, Game Telemetry and Twitch Chat lines are
            // built from the string table once per row and status, and a
            // language change keeps both. Forgetting the row has the next
            // tick build each line again, in the new language.
            HeadTrackerStatusVersion = GameTelemetryStatusVersion = TwitchChatStatusVersion = -1;
            HeadTrackerStatusDevice = GameTelemetryStatusDevice = TwitchChatStatusDevice = null;
            foreach (var item in ActiveSlotItems)
                item.RaiseLabel();
            // The panel for several devices words its heading, its kinds and
            // its count of the rest from the string table too (#611).
            foreach (var item in BatchSlotItems)
                item.RaiseLabel();
            OnPropertyChanged(nameof(BatchTitle));
            OnPropertyChanged(nameof(BatchKinds));
            OnPropertyChanged(nameof(BatchMore));
            // The live preview keeps its rows through a language change, so
            // their names follow it here.
            foreach (var rows in new IEnumerable<NamedDisplayItem>[]
                { RawAxes, ConsumerButtons, HandheldButtons, NfcTags, VoicePhrases, AnalogKeys, BlissBoxPressure })
                foreach (var row in rows)
                    row.NameAgain();
        }

        // ─────────────────────────────────────────────
        //  Device list
        // ─────────────────────────────────────────────

        /// <summary>
        /// Collection of all known devices. Updated by InputService when
        /// the device list changes.
        /// </summary>
        public ObservableCollection<DeviceRowViewModel> Devices { get; } =
            new ObservableCollection<DeviceRowViewModel>();

        private DeviceRowViewModel _selectedDevice;

        /// <summary>
        /// The currently selected device in the device list.
        /// When selected, its raw input state is shown in the detail panel.
        /// </summary>
        public DeviceRowViewModel SelectedDevice
        {
            get => _selectedDevice;
            set
            {
                var previous = _selectedDevice;
                if (SetProperty(ref _selectedDevice, value))
                {
                    if (previous != null)
                    {
                        previous.PropertyChanged -= OnSelectedDevicePropertyChanged;
                        previous.ShowsHidingDriverSwitch = false;
                        previous.IsTouchpadMouse = false;
                        previous.ClearScriptIdNote();
                    }
                    if (value != null) value.PropertyChanged += OnSelectedDevicePropertyChanged;
                    FollowSelectedDevice(value);
                    OnPropertyChanged(nameof(HasSelectedDevice));
                    _removeDeviceCommand?.NotifyCanExecuteChanged();
                    _resetSelectedDeviceSettingCommand?.NotifyCanExecuteChanged();
                    RefreshSlotButtons();
                    RefreshDriverOffer();
                    RaisePanelFacts();
                }
            }
        }

        /// <summary>Whether a device is currently selected.</summary>
        public bool HasSelectedDevice => _selectedDevice != null;

        // ─────────────────────────────────────────────
        //  Opt-in driver switch (hifihedgehog/SDL#33 Part 15)
        // ─────────────────────────────────────────────

        private Services.VendorUsbDriverInstaller.OptInOffer _driverOffer;
        private bool _driverBusy;

        /// <summary>What the selected device's row offers: a move to
        /// PadForge's WinUSB driver, a restore of Windows' driver, or
        /// nothing.</summary>
        internal Services.VendorUsbDriverInstaller.OptInOffer DriverOffer => _driverOffer;

        /// <summary>Whether a kind's switch hides the device from Windows.
        /// A keyboard's (#549) and a mouse's do, so their buttons stand in
        /// the Input Hiding section with Hide from Games and Consume Mapped
        /// Inputs. Every other kind's stand with the device's other
        /// buttons.</summary>
        internal static bool Hides(Services.VendorUsbDriverInstaller.OptInKind kind)
            => kind is Services.VendorUsbDriverInstaller.OptInKind.Keyboard or Services.VendorUsbDriverInstaller.OptInKind.Mouse;

        private bool OfferHides => _driverOffer != null && Hides(_driverOffer.Kind);

        public bool ShowDriverBind => _driverOffer?.Bind != null && !_driverBusy && !OfferHides;
        public bool ShowDriverRestore => _driverOffer?.Restore == true && !_driverBusy && !OfferHides;

        /// <summary>The same two buttons for a kind that hides, in the Input
        /// Hiding section, and a precision touchpad's switch, which stands
        /// there too.</summary>
        public bool ShowHidingDriverBind => !_driverBusy
            && (_driverOffer?.Bind != null && OfferHides || _touchpadOffer != null && !_touchpadOffer.Taken);
        public bool ShowHidingDriverRestore => !_driverBusy
            && (_driverOffer?.Restore == true && OfferHides || _touchpadOffer?.Taken == true);

        /// <summary>A precision touchpad's switch, Use Only in PadForge, on its
        /// own row or on its mouse row: the touchpad row it acts on, that
        /// row's name, and whether PadForge reads the touchpad alone
        /// (UserDevice.TouchpadOnlyInPadForge). No driver changes: HidHide
        /// hides the touchpad's collection and PadForge reads it
        /// (InputService.Touchpads.cs).</summary>
        internal sealed record TouchpadOffer(Guid TouchpadRow, string Name, bool Taken);

        private TouchpadOffer _touchpadOffer;

        /// <summary>The touchpad switch the selected row offers, or null.</summary>
        internal TouchpadOffer TouchpadSwitch => _touchpadOffer;

        /// <summary>The restore button's text: a driver's restore, or a
        /// touchpad's give-back, which changes no driver.</summary>
        public string DriverRestoreText => _touchpadOffer != null
            ? Strings.Instance.Devices_TouchpadGiveBack
            : Strings.Instance.Devices_DriverRestore;

        public string DriverBindText => _touchpadOffer != null ? Strings.Instance.Devices_DriverBind_OnlyInPadForge : _driverOffer?.Kind switch
        {
            Services.VendorUsbDriverInstaller.OptInKind.Xbox360Pad => Strings.Instance.Devices_DriverBind_Xbox360Pad,
            Services.VendorUsbDriverInstaller.OptInKind.Xbox360Receiver => Strings.Instance.Devices_DriverBind_Xbox360Receiver,
            Services.VendorUsbDriverInstaller.OptInKind.IntelBaseStation => Strings.Instance.Devices_DriverBind_IntelBaseStation,
            Services.VendorUsbDriverInstaller.OptInKind.Prodikeys => Strings.Instance.Devices_DriverBind_Prodikeys,
            Services.VendorUsbDriverInstaller.OptInKind.TouchSenseMouse => Strings.Instance.Devices_DriverBind_TouchSenseMouse,
            // A keyboard's and a mouse's switch is one action, so one text.
            Services.VendorUsbDriverInstaller.OptInKind.Keyboard => Strings.Instance.Devices_DriverBind_OnlyInPadForge,
            Services.VendorUsbDriverInstaller.OptInKind.Mouse => Strings.Instance.Devices_DriverBind_OnlyInPadForge,
            _ => null,
        };

        /// <summary>True while a switch runs, which hides both buttons.</summary>
        public bool DriverBusy
        {
            get => _driverBusy;
            set
            {
                if (SetProperty(ref _driverBusy, value))
                    NotifyDriverOffer();
            }
        }

        /// <summary>Raised by the page's buttons. MainWindow states the cost,
        /// runs the switch and persists it, as it does for pairing.</summary>
        public event EventHandler DriverBindRequested;
        public event EventHandler DriverRestoreRequested;
        public void RequestDriverBind() => DriverBindRequested?.Invoke(this, EventArgs.Empty);
        public void RequestDriverRestore() => DriverRestoreRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Raised by "Read as iCade Controller" (true) and "Read as
        /// Keyboard" (false). MainWindow keeps the list and writes the hint
        /// (hifihedgehog/SDL#33 Part 16).</summary>
        public event EventHandler<bool> ICadeModeRequested;
        public void RequestICadeMode(bool asPad) => ICadeModeRequested?.Invoke(this, asPad);

        /// <summary>Raised by the Namco USIO rows' layout buttons with
        /// "tekken" or "taiko". MainWindow keeps the choice and has the board
        /// opened again in it (hifihedgehog/SDL#33 Part 14).</summary>
        public event EventHandler<string> UsioLayoutRequested;
        public void RequestUsioLayout(string layout) => UsioLayoutRequested?.Invoke(this, layout);

        /// <summary>Raised by a Bliss-Box port row's actions (issue #469).
        /// MainWindow owns the dialogs and the transfers.</summary>
        public event EventHandler<BlissBoxAction> BlissBoxActionRequested;
        public void RequestBlissBox(BlissBoxAction action) => BlissBoxActionRequested?.Invoke(this, action);

        /// <summary>Raised by a keyboard screen row's button (issue #519).
        /// MainWindow opens that screen's dialog.</summary>
        public event EventHandler KeyboardScreenRequested;
        public void RequestKeyboardScreen() => KeyboardScreenRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>A Flydigi Apex pad's screen dialog (#586).</summary>
        public event EventHandler FlydigiScreenRequested;
        public void RequestFlydigiScreen() => FlydigiScreenRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Raised by a Falcon row's Calibrate Reach (issue #521).
        /// MainWindow runs the sweep and keeps the result on the
        /// device.</summary>
        public event EventHandler FalconCalibrateRequested;
        public void RequestFalconCalibrate() => FalconCalibrateRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Clear Mod Effects on a controller's panel (#529): what
        /// the DSX game mods hold on every virtual controller it feeds ends,
        /// and its own settings return until a mod sends again.</summary>
        public void ClearModEffects()
        {
            var device = _selectedDevice;
            if (device == null) return;
            Common.Input.GameModEffects.ClearDevice(device.InstanceGuid);
            device.GameModLine = string.Empty;
        }

        /// <summary>A keyboard taken from Windows keeps its row and its ID
        /// (#549): its path changes to its WinUSB interface once PadForge
        /// opens it, and back after a restore. The switch the page offers
        /// follows the path, so the restore shows on the row that was just
        /// switched without selecting it again.</summary>
        private void OnSelectedDevicePropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DeviceRowViewModel.DevicePath) && ReferenceEquals(sender, _selectedDevice))
                RefreshDriverOffer();
            // The panel's cards show by what the selected row offers.
            if (ReferenceEquals(sender, _selectedDevice))
                RaisePanelFacts();
        }

        /// <summary>Reads the offer for the selected device. Only a row whose
        /// IDs belong to an opt-in device, or a keyboard row (#549), costs a
        /// sweep of the USB nodes. A device listed by its IDs keeps its own
        /// offer, so an Intel base station's keyboard row is offered the
        /// gamepads it has always been offered.</summary>
        public void RefreshDriverOffer()
        {
            var device = _selectedDevice;
            _touchpadOffer = null;
            if (device != null) device.IsTouchpadMouse = false;
            if (device == null)
                _driverOffer = null;
            else if (device.IsTouchpadRow)
            {
                _driverOffer = null;
                _touchpadOffer = new TouchpadOffer(device.InstanceGuid, device.DeviceName, device.TouchpadOnlyInPadForge);
            }
            else if (device.DeviceTypeKey == "Mouse" && !device.IsAggregate && !device.IsInternalVirtual
                     && TouchpadCollectionBeside(device) is { } touchpadId)
            {
                // A touchpad's mouse collection: the switch is the touchpad's,
                // never a WinUSB bind, which would take the whole touchpad
                // device from Windows' touchpad driver. It shows once the
                // touchpad's own row exists, which PadForge adds when it
                // first reads the touchpad, and its record stays after that.
                _driverOffer = null;
                device.IsTouchpadMouse = true;
                if (TouchpadRowOf(touchpadId) is { } touchpad)
                    _touchpadOffer = new TouchpadOffer(touchpad.InstanceGuid, touchpad.DeviceName, touchpad.TouchpadOnlyInPadForge);
            }
            else if (Services.VendorUsbDriverInstaller.IsOptInRow(device.VendorId, device.ProductId))
                _driverOffer = Services.VendorUsbDriverInstaller.QueryOptIn(device.VendorId, device.ProductId,
                    Services.VendorUsbDriverInstaller.ListPresentUsbNodes());
            else if ((device.DeviceTypeKey == "Keyboard" || device.DeviceTypeKey == "Mouse")
                     && !device.IsAggregate && !device.IsInternalVirtual)
            {
                // A taken device whose WinUSB row never opened still holds
                // its Raw Input path. Its restore comes from its takeover.
                var nodes = Services.VendorUsbDriverInstaller.ListPresentUsbNodes();
                _driverOffer = Services.WinUsbKeyboardBinding.QueryOffer(device.DevicePath, nodes,
                        kind: device.DeviceTypeKey == "Mouse"
                            ? Services.VendorUsbDriverInstaller.OptInKind.Mouse
                            : Services.VendorUsbDriverInstaller.OptInKind.Keyboard)
                    ?? Services.WinUsbKeyboardBinding.RestoreOffer(
                        Common.Input.WinUsbKeyboards.KeyboardTakeovers.ForRow(device.InstanceGuid), nodes);
            }
            else
                _driverOffer = null;
            NotifyDriverOffer();
        }

        /// <summary>Shows an offer worked out elsewhere, for a test.</summary>
        internal void ApplyDriverOffer(Services.VendorUsbDriverInstaller.OptInOffer offer)
        {
            _driverOffer = offer;
            NotifyDriverOffer();
        }

        /// <summary>Test seam: the touchpad collection beside a mouse row's
        /// collection, by instance ID. The device tree by default
        /// (TouchpadNodes.TouchpadOf).</summary>
        internal Func<string, string> TouchpadOfCollection = Common.Input.Touchpads.TouchpadNodes.TouchpadOf;

        /// <summary>The touchpad collection beside a mouse row's collection,
        /// when the row is a touchpad's mouse collection, or null.</summary>
        private string TouchpadCollectionBeside(DeviceRowViewModel mouseRow)
        {
            string id = HidHideController.DevicePathToInstanceId(mouseRow.DevicePath);
            if (id == null || !id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)) return null;
            string touchpad = TouchpadOfCollection(id);
            return touchpad == null || string.Equals(touchpad, id, StringComparison.OrdinalIgnoreCase) ? null : touchpad;
        }

        /// <summary>The row of a touchpad collection, or null.</summary>
        private DeviceRowViewModel TouchpadRowOf(string touchpadId)
        {
            foreach (var row in Devices)
                if (row.IsTouchpadRow && string.Equals(HidHideController.DevicePathToInstanceId(row.DevicePath), touchpadId,
                        StringComparison.OrdinalIgnoreCase))
                    return row;
            return null;
        }

        private void NotifyDriverOffer()
        {
            OnPropertyChanged(nameof(ShowDriverBind));
            OnPropertyChanged(nameof(ShowDriverRestore));
            OnPropertyChanged(nameof(ShowHidingDriverBind));
            OnPropertyChanged(nameof(ShowHidingDriverRestore));
            OnPropertyChanged(nameof(DriverBindText));
            OnPropertyChanged(nameof(DriverRestoreText));
            // The hiding rows are the row's, and a switched keyboard's row
            // shows neither of their toggles.
            if (_selectedDevice != null)
            {
                _selectedDevice.ShowsHidingDriverSwitch = ShowHidingDriverBind || ShowHidingDriverRestore;
                _selectedDevice.NotifyTakeoverChanged();
            }
            RaisePanelFacts();
        }

        // ─────────────────────────────────────────────
        //  Raw state display (structured, for selected device)
        // ─────────────────────────────────────────────

        /// <summary>Structured axis values for visual display (progress bars).</summary>
        public ObservableCollection<AxisDisplayItem> RawAxes { get; } = new();

        /// <summary>Structured button states for visual display (circles).</summary>
        public ObservableCollection<ButtonDisplayItem> RawButtons { get; } = new();

        /// <summary>Named NFC tag rows for the selected reader's live preview
        /// (issue #150): "Any NFC Tag" plus each registered tag, highlighting while
        /// tapped. Shown instead of the numbered-circle grid for NFC readers.</summary>
        public ObservableCollection<NfcTagDisplayItem> NfcTags { get; } = new();

        /// <summary>Structured POV hat values for visual display (compass).</summary>
        public ObservableCollection<PovDisplayItem> RawPovs { get; } = new();

        /// <summary>Keyboard key layout items for visual keyboard display.</summary>
        public ObservableCollection<KeyboardKeyItem> KeyboardKeys { get; } = new();

        private bool _isKeyboardDevice;
        /// <summary>Whether the currently selected device is a keyboard.</summary>
        public bool IsKeyboardDevice
        {
            get => _isKeyboardDevice;
            set => SetProperty(ref _isKeyboardDevice, value);
        }

        private bool _isMouseDevice;
        /// <summary>Whether the currently selected device is a mouse.</summary>
        public bool IsMouseDevice
        {
            get => _isMouseDevice;
            set => SetProperty(ref _isMouseDevice, value);
        }

        private bool _isTouchpadDevice;
        /// <summary>Whether the currently selected device is a touchpad.</summary>
        public bool IsTouchpadDevice
        {
            get => _isTouchpadDevice;
            set => SetProperty(ref _isTouchpadDevice, value);
        }

        private bool _isMidiDevice;
        /// <summary>Whether the currently selected device is a MIDI input
        /// device (drives the MidiPreviewView piano + CC preview, issue #128).</summary>
        public bool IsMidiDevice
        {
            get => _isMidiDevice;
            set => SetProperty(ref _isMidiDevice, value);
        }

        private bool _isAnalogKeyboardDevice;
        /// <summary>Whether the selected device is an analog keyboard (issue
        /// #468), which previews key depths instead of axes and buttons.</summary>
        public bool IsAnalogKeyboardDevice
        {
            get => _isAnalogKeyboardDevice;
            set => SetProperty(ref _isAnalogKeyboardDevice, value);
        }

        private bool _hasAnalogKeys;
        /// <summary>True once a key on the selected analog keyboard has moved,
        /// which swaps the "press a key" hint for the key chips.</summary>
        public bool HasAnalogKeys
        {
            get => _hasAnalogKeys;
            set => SetProperty(ref _hasAnalogKeys, value);
        }

        /// <summary>One chip per key the selected analog keyboard has reported
        /// since it was selected, in keyboard order, each with its live depth.
        /// A keyboard lists only the keys it has shown, so the preview is not a
        /// wall of a hundred idle keys.</summary>
        public ObservableCollection<AnalogKeyDisplayItem> AnalogKeys { get; } = new();

        private int[] _analogKeyOrder = System.Array.Empty<int>();

        /// <summary>Folds one poll's key depths into the chips: a key seen for
        /// the first time joins in keyboard order, and every chip takes its
        /// key's depth, 0 when the key is up.</summary>
        internal void UpdateAnalogKeys(PadForge.Engine.AnalogKeyInputState keys)
        {
            if (keys != null)
            {
                for (int i = 0; i < keys.Count; i++)
                {
                    int code = keys.Codes[i];
                    bool known = false;
                    foreach (var item in AnalogKeys)
                        if (item.Code == code) { known = true; break; }
                    if (known) continue;
                    int rank = System.Array.IndexOf(_analogKeyOrder, code);
                    if (rank < 0) rank = int.MaxValue;
                    int at = 0;
                    while (at < AnalogKeys.Count && AnalogKeys[at].Rank <= rank) at++;
                    AnalogKeys.Insert(at, new AnalogKeyDisplayItem
                    {
                        Code = code,
                        Rank = rank,
                        Wording = () => PadForge.Common.MappingDisplayResolver.AnalogKeyDisplayName(code),
                    });
                }
            }
            foreach (var item in AnalogKeys)
                item.Depth = keys?.Get(item.Code) ?? 0f;
            HasAnalogKeys = AnalogKeys.Count > 0;
        }

        /// <summary>A new key order for the selected analog keyboard, after it
        /// reported a key its list lacked or its owner's list over Remote Link
        /// changed: the chips shown take their rank in it and move to their
        /// place, and chips still to come are placed by it.</summary>
        internal void SetAnalogKeyOrder(int[] order)
        {
            _analogKeyOrder = order ?? System.Array.Empty<int>();
            foreach (var item in AnalogKeys)
            {
                int rank = System.Array.IndexOf(_analogKeyOrder, item.Code);
                item.Rank = rank < 0 ? int.MaxValue : rank;
            }
            // Insertion sort by rank with Move, so the chips keep their
            // instances and equal ranks keep their order.
            for (int i = 1; i < AnalogKeys.Count; i++)
            {
                int at = i;
                while (at > 0 && AnalogKeys[at - 1].Rank > AnalogKeys[i].Rank) at--;
                if (at != i) AnalogKeys.Move(i, at);
            }
        }

        private bool _hasBlissBoxPressure;
        /// <summary>A DualShock 2 is in the selected Bliss-Box port, so its
        /// twelve pressures show as chips (issue #469).</summary>
        public bool HasBlissBoxPressure
        {
            get => _hasBlissBoxPressure;
            set => SetProperty(ref _hasBlissBoxPressure, value);
        }

        /// <summary>One chip per pressure button, each with its live depth.</summary>
        public ObservableCollection<AnalogKeyDisplayItem> BlissBoxPressure { get; } = new();

        /// <summary>Folds report 21's twelve bytes into the chips, or clears
        /// them when no DualShock 2 is in the port. The names follow the
        /// pad's own order, each chip carrying its button's name alone,
        /// since the heading above them already says pressure.</summary>
        internal void UpdateBlissBoxPressure(byte[] pressure)
        {
            if (pressure == null)
            {
                if (BlissBoxPressure.Count > 0) BlissBoxPressure.Clear();
                HasBlissBoxPressure = false;
                return;
            }
            if (BlissBoxPressure.Count != pressure.Length)
            {
                BlissBoxPressure.Clear();
                var names = PadForge.Engine.Common.BlissBox.BlissBoxControllers.PressureNames;
                for (int i = 0; i < pressure.Length && i < names.Count; i++)
                {
                    string button = PressureButton(names[i]);
                    BlissBoxPressure.Add(new AnalogKeyDisplayItem
                    {
                        Code = i,
                        Rank = i,
                        Wording = () => PadForge.Common.MappingDisplayResolver.LocalizeObjectName(button),
                    });
                }
            }
            for (int i = 0; i < BlissBoxPressure.Count; i++)
                BlissBoxPressure[i].Depth = pressure[i] / 255.0;
            HasBlissBoxPressure = true;
        }

        /// <summary>"Triangle Pressure" as "Triangle".</summary>
        internal static string PressureButton(string pressureName)
        {
            const string suffix = " Pressure";
            return pressureName != null && pressureName.EndsWith(suffix, StringComparison.Ordinal)
                ? pressureName.Substring(0, pressureName.Length - suffix.Length)
                : pressureName;
        }

        private bool _isNfcDevice;
        /// <summary>Whether the selected device is an NFC reader (issue #150):
        /// drives the named tag preview list in place of the numbered button grid.</summary>
        public bool IsNfcDevice
        {
            get => _isNfcDevice;
            set => SetProperty(ref _isNfcDevice, value);
        }

        private bool _isMicrophoneDevice;
        /// <summary>Whether the selected device is a standalone microphone
        /// (issue #317): hides the numbered button grid, since every button
        /// it has is a named phrase shown in the Voice Macros section.</summary>
        public bool IsMicrophoneDevice
        {
            get => _isMicrophoneDevice;
            set => SetProperty(ref _isMicrophoneDevice, value);
        }

        private bool _showVoicePhrases;
        /// <summary>Whether the selected device carries voice phrases (a
        /// microphone row, or a Bluetooth DualSense whose embedded mic is
        /// not a system device): drives the Voice Macros section, the voice
        /// twin of the NFC Tags section.</summary>
        public bool ShowVoicePhrases
        {
            get => _showVoicePhrases;
            set => SetProperty(ref _showVoicePhrases, value);
        }

        /// <summary>Named voice phrase rows for the selected device's live
        /// preview (issue #317): "Any Phrase" plus each registered phrase,
        /// lighting while its button pulses. Reuses the NFC row item.</summary>
        public ObservableCollection<NfcTagDisplayItem> VoicePhrases { get; } = new();

        /// <summary>The raw-button base the current device's phrase buttons
        /// sit at (0 on a microphone row, the reserved pad range on a
        /// DualSense), kept so a registry change can rebuild in place.</summary>
        public int VoiceButtonBase { get; private set; } = -1;

        /// <summary>Rebuilds the Voice Macros rows: "Any Phrase" first, then
        /// each phrase at its stable index offset by the device's base.</summary>
        public void RebuildVoicePhrases(int buttonBase)
        {
            VoiceButtonBase = buttonBase;
            VoicePhrases.Clear();
            if (buttonBase < 0) return;
            VoicePhrases.Add(new NfcTagDisplayItem
            { Wording = () => Strings.Instance.Voice_AnyPhrase, Uid = string.Empty, Button = buttonBase });
            foreach (var v in PadForge.Common.Input.VoicePhraseRegistry.Phrases)
                VoicePhrases.Add(new NfcTagDisplayItem
                { Name = v.Name, Uid = v.Phrase, Button = buttonBase + v.Button });
        }

        private bool _isConsumerDevice;
        /// <summary>Whether the selected device is a Consumer Control
        /// collection (issue #168): drives the named button-chip preview in
        /// place of the numbered grid and the empty axes section.</summary>
        public bool IsConsumerDevice
        {
            get => _isConsumerDevice;
            set => SetProperty(ref _isConsumerDevice, value);
        }

        private bool _isHeadsetMotionDevice;
        /// <summary>Whether the selected device is a Sony headset head
        /// tracker (issue #188): collapses the raw Axes/Buttons sections,
        /// since a motion-only source has neither and the gyro readout is
        /// its whole preview.</summary>
        public bool IsHeadsetMotionDevice
        {
            get => _isHeadsetMotionDevice;
            set => SetProperty(ref _isHeadsetMotionDevice, value);
        }

        /// <summary>Named button chips for the Consumer Control preview
        /// (issue #168): the canonical table's localized names, plus any
        /// session-dynamic usages the device has reported.</summary>
        public ObservableCollection<ConsumerButtonDisplayItem> ConsumerButtons { get; } = new();

        private bool _isHandheldDevice;
        /// <summary>Whether the selected device is the handheld hidden
        /// buttons row (issue #343): drives the named button list in place
        /// of the numbered grid, the NFC treatment.</summary>
        public bool IsHandheldDevice
        {
            get => _isHandheldDevice;
            set => SetProperty(ref _isHandheldDevice, value);
        }

        private bool _isSystemMotionDevice;
        /// <summary>Whether the selected device is the machine's own motion
        /// sensor row (issue #343): motion only, so the raw Axes/Buttons
        /// sections collapse like the headset tracker's.</summary>
        public bool IsSystemMotionDevice
        {
            get => _isSystemMotionDevice;
            set => SetProperty(ref _isSystemMotionDevice, value);
        }

        private bool _isHeadTrackerDevice;
        /// <summary>Whether the selected device is the head tracker row
        /// (issue #355): six named axes, no buttons, plus a source line.</summary>
        public bool IsHeadTrackerDevice
        {
            get => _isHeadTrackerDevice;
            set => SetProperty(ref _isHeadTrackerDevice, value);
        }

        private bool _isFalconDevice;
        /// <summary>Whether the selected device is a Novint Falcon (#521):
        /// its handle draws as a dot in a square above the named axes.</summary>
        public bool IsFalconDevice
        {
            get => _isFalconDevice;
            set => SetProperty(ref _isFalconDevice, value);
        }

        private double _falconDotX = 0.5, _falconDotY = 0.5;
        /// <summary>The Falcon handle's Left/Right across the square, 0 to 1.</summary>
        public double FalconDotX
        {
            get => _falconDotX;
            set => SetProperty(ref _falconDotX, value);
        }

        /// <summary>The handle's Up/Down down the square, 0 to 1, up at 0.</summary>
        public double FalconDotY
        {
            get => _falconDotY;
            set => SetProperty(ref _falconDotY, value);
        }

        private string _headTrackerStatus = string.Empty;
        /// <summary>Which head-tracking source is live, for the details
        /// pane (issue #355). Written by InputService's panel lines, which
        /// clear it once a stopped engine retires the device.</summary>
        public string HeadTrackerStatus
        {
            get => _headTrackerStatus;
            set => SetProperty(ref _headTrackerStatus, value ?? string.Empty);
        }

        /// <summary>The device's StatusVersion the current
        /// <see cref="HeadTrackerStatus"/> was built from, -1 for none.</summary>
        internal int HeadTrackerStatusVersion { get; set; } = -1;

        /// <summary>The device instance that version belongs to. A reopen
        /// (a port change, a FreeTrack toggle) builds a NEW device whose
        /// StatusVersion restarts at 0, which collided with the cached 0 and
        /// left the pane showing the previous device's line: the old port in
        /// a "waiting on port N" message, or a FreeTrack failure that had
        /// since been fixed. Comparing the instance as well as the version
        /// is what makes the cache honest across a swap.</summary>
        internal object HeadTrackerStatusDevice { get; set; }

        private bool _isGameTelemetryDevice;
        /// <summary>Whether the selected device is the Game Telemetry row
        /// (issue #531): named axes and gears, plus the listener's line.</summary>
        public bool IsGameTelemetryDevice
        {
            get => _isGameTelemetryDevice;
            set => SetProperty(ref _isGameTelemetryDevice, value);
        }

        private string _gameTelemetryStatus = string.Empty;
        /// <summary>What the listener hears, for the details pane (issue
        /// #531): the line Extras and Home show. Written by InputService's panel
        /// lines, which clear it once a stopped engine retires the row.</summary>
        public string GameTelemetryStatus
        {
            get => _gameTelemetryStatus;
            set => SetProperty(ref _gameTelemetryStatus, value ?? string.Empty);
        }

        /// <summary>The device's StatusVersion and instance and the forward
        /// port the current <see cref="GameTelemetryStatus"/> was built
        /// from.</summary>
        internal int GameTelemetryStatusVersion { get; set; } = -1;
        internal object GameTelemetryStatusDevice { get; set; }
        internal int GameTelemetryStatusForward { get; set; } = -1;

        private bool _isTwitchChatDevice;
        /// <summary>Whether the selected device is the Twitch Chat row (issue
        /// #555): the command words as named chips, plus the chat's
        /// line.</summary>
        public bool IsTwitchChatDevice
        {
            get => _isTwitchChatDevice;
            set => SetProperty(ref _isTwitchChatDevice, value);
        }

        private string _twitchChatStatus = string.Empty;
        /// <summary>The channel the row reads, or why it reads nothing, the
        /// line Extras and Home show. Written by InputService's panel lines,
        /// which clear it once a stopped engine retires the row.</summary>
        public string TwitchChatStatus
        {
            get => _twitchChatStatus;
            set => SetProperty(ref _twitchChatStatus, value ?? string.Empty);
        }

        /// <summary>The row's status version and instance the current
        /// <see cref="TwitchChatStatus"/> was built from, the Game Telemetry
        /// row's cache pair.</summary>
        internal int TwitchChatStatusVersion { get; set; } = -1;
        internal object TwitchChatStatusDevice { get; set; }

        /// <summary>An axis's name from a row's own objects, or null.</summary>
        internal static string NamedAxis(IReadOnlyList<PadForge.Engine.DeviceObjectItem> objects, int slot)
        {
            if (objects == null) return null;
            foreach (var o in objects)
                if (o != null && !o.IsButton && o.InputIndex == slot
                    && (o.ObjectType & PadForge.Engine.DeviceObjectTypeFlags.Axis) != 0
                    && !string.IsNullOrEmpty(o.Name))
                    return o.Name;
            return null;
        }

        /// <summary>Named learned-button rows for the handheld preview
        /// (issue #343), each lighting while its button is down. Reuses the
        /// NFC row item; Uid carries the delivery description.</summary>
        public ObservableCollection<NfcTagDisplayItem> HandheldButtons { get; } = new();

        /// <summary>Rebuilds the handheld rows from the registry. Called on
        /// selection and whenever the registry changes.</summary>
        public void RebuildHandheldButtons()
        {
            HandheldButtons.Clear();
            foreach (var e in PadForge.Common.Input.HandheldButtonRegistry.Entries)
                HandheldButtons.Add(new NfcTagDisplayItem
                {
                    Name = e.Name,
                    Uid = PadForge.Common.Input.HandheldKeyNames.DescribeEntry(e),
                    Button = e.Button,
                });
        }

        /// <summary>
        /// Fills the named-button chips from a device's own object list.
        ///
        /// <para>The handheld row builds its chips from a registry. A VR
        /// controller and a Logitech G-Keys row already publish a name for
        /// every entry through GetDeviceObjects, and without this they fell
        /// to the numbered grid, so the G-Keys row showed Button 0 through
        /// Button 101 while its mapping picker named all 102.</para>
        ///
        /// <para>Each name is translated the way the mapping picker
        /// translates it, so a row that publishes English names (a keyboard
        /// screen's keys, a VR controller's controls) reads in the current
        /// language here too.</para>
        /// </summary>
        public void RebuildNamedButtons(IReadOnlyList<PadForge.Engine.DeviceObjectItem> objects)
        {
            HandheldButtons.Clear();
            if (objects == null) return;
            foreach (var o in objects)
            {
                if (o == null) continue;
                if (o.ObjectTypeGuid != PadForge.Engine.ObjectGuid.Button) continue;
                HandheldButtons.Add(new NfcTagDisplayItem
                {
                    Wording = () => PadForge.Common.MappingDisplayResolver.LocalizeObjectName(o.Name),
                    Uid = string.Empty,
                    Button = o.InputIndex,
                });
            }
        }

        /// <summary>True while the preview shows named chips instead of the
        /// numbered grid. Handheld rows, VR controllers and G-Keys rows all
        /// name every button they publish.</summary>
        private bool _showNamedButtons;
        public bool ShowNamedButtons
        {
            get => _showNamedButtons;
            set => SetProperty(ref _showNamedButtons, value);
        }

        /// <summary>Rebuilds the NFC tag preview rows from the registry: "Any NFC
        /// Tag" first, then each registered tag at its stable button index. Called on
        /// device selection and whenever the tag registry changes.</summary>
        public void RebuildNfcTags()
        {
            NfcTags.Clear();
            NfcTags.Add(new NfcTagDisplayItem { Wording = () => Strings.Instance.Mapping_NfcAnyTag, Uid = string.Empty, Button = 0 });
            foreach (var t in PadForge.Common.Input.NfcTagRegistry.Tags)
                NfcTags.Add(new NfcTagDisplayItem { Name = t.Name, Uid = t.Uid, Button = t.Button });
        }

        /// <summary>Live MIDI input state of the selected MIDI device, set
        /// each poll tick by InputService. MidiPreviewView (input mode)
        /// polls this every render frame. Null until the first message.</summary>
        public PadForge.Engine.MidiInputState LiveMidi { get; set; }

        private bool _hasTouchpadData;
        /// <summary>Whether the selected device has touchpad data to display.</summary>
        public bool HasTouchpadData
        {
            get => _hasTouchpadData;
            set => SetProperty(ref _hasTouchpadData, value);
        }

        // Touchpad finger positions (0-1 normalized) for the preview.
        // Up to 5 simultaneous contacts (Windows PTP max; SDL gamepad
        // touchpads typically expose 1-2). Touchpad click pressed
        // state is shown in the Buttons grid at slot 16
        // (SDL_GAMEPAD_BUTTON_TOUCHPAD), not on this preview's
        // background.
        private double _touchpadX0, _touchpadY0, _touchpadX1, _touchpadY1,
                       _touchpadX2, _touchpadY2, _touchpadX3, _touchpadY3,
                       _touchpadX4, _touchpadY4;
        private bool _touchpadDown0, _touchpadDown1, _touchpadDown2,
                     _touchpadDown3, _touchpadDown4;
        public double TouchpadX0 { get => _touchpadX0; set => SetProperty(ref _touchpadX0, value); }
        public double TouchpadY0 { get => _touchpadY0; set => SetProperty(ref _touchpadY0, value); }
        public double TouchpadX1 { get => _touchpadX1; set => SetProperty(ref _touchpadX1, value); }
        public double TouchpadY1 { get => _touchpadY1; set => SetProperty(ref _touchpadY1, value); }
        public double TouchpadX2 { get => _touchpadX2; set => SetProperty(ref _touchpadX2, value); }
        public double TouchpadY2 { get => _touchpadY2; set => SetProperty(ref _touchpadY2, value); }
        public double TouchpadX3 { get => _touchpadX3; set => SetProperty(ref _touchpadX3, value); }
        public double TouchpadY3 { get => _touchpadY3; set => SetProperty(ref _touchpadY3, value); }
        public double TouchpadX4 { get => _touchpadX4; set => SetProperty(ref _touchpadX4, value); }
        public double TouchpadY4 { get => _touchpadY4; set => SetProperty(ref _touchpadY4, value); }
        public bool TouchpadDown0 { get => _touchpadDown0; set => SetProperty(ref _touchpadDown0, value); }
        public bool TouchpadDown1 { get => _touchpadDown1; set => SetProperty(ref _touchpadDown1, value); }
        public bool TouchpadDown2 { get => _touchpadDown2; set => SetProperty(ref _touchpadDown2, value); }
        public bool TouchpadDown3 { get => _touchpadDown3; set => SetProperty(ref _touchpadDown3, value); }
        public bool TouchpadDown4 { get => _touchpadDown4; set => SetProperty(ref _touchpadDown4, value); }

        // Second touchpad surface (Steam Controller 2026 / Steam Deck / original
        // Steam Controller). Same 5-finger preview shape as the first pad; shown
        // only when HasSecondTouchpadData is true (device reports 2+ pads).
        private bool _hasSecondTouchpadData;
        /// <summary>Whether the selected device exposes a second touchpad surface.</summary>
        public bool HasSecondTouchpadData
        {
            get => _hasSecondTouchpadData;
            set { if (SetProperty(ref _hasSecondTouchpadData, value)) OnPropertyChanged(nameof(TouchpadLabel)); }
        }

        /// <summary>Label for the first touchpad preview. Numbered ("Touchpad 1")
        /// only on multi-pad devices, matching the mapping picker's 1-based pad
        /// numbering so the user can tell the two surfaces apart. Single-pad
        /// devices keep the plain "Touchpad".</summary>
        public string TouchpadLabel => HasSecondTouchpadData
            ? $"{PadForge.Resources.Strings.Strings.Instance.Btn_Touchpad} 1"
            : PadForge.Resources.Strings.Strings.Instance.Btn_Touchpad;
        /// <summary>Label for the second touchpad preview ("Touchpad 2").</summary>
        public string Touchpad2Label => $"{PadForge.Resources.Strings.Strings.Instance.Btn_Touchpad} 2";
        private double _pad2X0, _pad2Y0, _pad2X1, _pad2Y1, _pad2X2, _pad2Y2,
                       _pad2X3, _pad2Y3, _pad2X4, _pad2Y4;
        private bool _pad2Down0, _pad2Down1, _pad2Down2, _pad2Down3, _pad2Down4;
        public double Pad2X0 { get => _pad2X0; set => SetProperty(ref _pad2X0, value); }
        public double Pad2Y0 { get => _pad2Y0; set => SetProperty(ref _pad2Y0, value); }
        public double Pad2X1 { get => _pad2X1; set => SetProperty(ref _pad2X1, value); }
        public double Pad2Y1 { get => _pad2Y1; set => SetProperty(ref _pad2Y1, value); }
        public double Pad2X2 { get => _pad2X2; set => SetProperty(ref _pad2X2, value); }
        public double Pad2Y2 { get => _pad2Y2; set => SetProperty(ref _pad2Y2, value); }
        public double Pad2X3 { get => _pad2X3; set => SetProperty(ref _pad2X3, value); }
        public double Pad2Y3 { get => _pad2Y3; set => SetProperty(ref _pad2Y3, value); }
        public double Pad2X4 { get => _pad2X4; set => SetProperty(ref _pad2X4, value); }
        public double Pad2Y4 { get => _pad2Y4; set => SetProperty(ref _pad2Y4, value); }
        public bool Pad2Down0 { get => _pad2Down0; set => SetProperty(ref _pad2Down0, value); }
        public bool Pad2Down1 { get => _pad2Down1; set => SetProperty(ref _pad2Down1, value); }
        public bool Pad2Down2 { get => _pad2Down2; set => SetProperty(ref _pad2Down2, value); }
        public bool Pad2Down3 { get => _pad2Down3; set => SetProperty(ref _pad2Down3, value); }
        public bool Pad2Down4 { get => _pad2Down4; set => SetProperty(ref _pad2Down4, value); }

        private double _mouseMotionX, _mouseMotionY;
        public double MouseMotionX { get => _mouseMotionX; set => SetProperty(ref _mouseMotionX, value); }
        public double MouseMotionY { get => _mouseMotionY; set => SetProperty(ref _mouseMotionY, value); }

        private double _mouseScrollIntensity;
        /// <summary>Normalized scroll intensity: positive = up, negative = down. Range -1 to 1.</summary>
        public double MouseScrollIntensity { get => _mouseScrollIntensity; set => SetProperty(ref _mouseScrollIntensity, value); }

        private int _selectedButtonTotal;

        /// <summary>Total number of buttons on the selected device.</summary>
        public int SelectedButtonTotal
        {
            get => _selectedButtonTotal;
            set => SetProperty(ref _selectedButtonTotal, value);
        }

        private bool _hasRawData;

        /// <summary>Whether raw state data is available for the selected device.</summary>
        public bool HasRawData
        {
            get => _hasRawData;
            set
            {
                if (SetProperty(ref _hasRawData, value))
                    OnPropertyChanged(nameof(ShowTestCard));
            }
        }

        // Gyroscope / Accelerometer individual values

        private bool _hasGyroData;
        public bool HasGyroData { get => _hasGyroData; set => SetProperty(ref _hasGyroData, value); }

        private bool _hasAccelData;
        public bool HasAccelData { get => _hasAccelData; set => SetProperty(ref _hasAccelData, value); }

        private double _gyroX, _gyroY, _gyroZ;
        public double GyroX { get => _gyroX; set => SetProperty(ref _gyroX, value); }
        public double GyroY { get => _gyroY; set => SetProperty(ref _gyroY, value); }
        public double GyroZ { get => _gyroZ; set => SetProperty(ref _gyroZ, value); }

        private double _accelX, _accelY, _accelZ;
        public double AccelX { get => _accelX; set => SetProperty(ref _accelX, value); }
        public double AccelY { get => _accelY; set => SetProperty(ref _accelY, value); }
        public double AccelZ { get => _accelZ; set => SetProperty(ref _accelZ, value); }

        // Aux (left-side) accelerometer preview (#199): Nunchuk / left Joy-Con.

        private bool _hasAccelAuxData;
        public bool HasAccelAuxData { get => _hasAccelAuxData; set => SetProperty(ref _hasAccelAuxData, value); }

        private double _accelAuxX, _accelAuxY, _accelAuxZ;
        public double AccelAuxX { get => _accelAuxX; set => SetProperty(ref _accelAuxX, value); }
        public double AccelAuxY { get => _accelAuxY; set => SetProperty(ref _accelAuxY, value); }
        public double AccelAuxZ { get => _accelAuxZ; set => SetProperty(ref _accelAuxZ, value); }

        // Aux (left-side) gyro preview (#252): the left Joy-Con of a pair.
        // Paired with the accel readout above so a user can see WHICH half
        // a reading comes from before binding it.

        private bool _hasGyroAuxData;
        public bool HasGyroAuxData { get => _hasGyroAuxData; set => SetProperty(ref _hasGyroAuxData, value); }

        private double _gyroAuxX, _gyroAuxY, _gyroAuxZ;
        public double GyroAuxX { get => _gyroAuxX; set => SetProperty(ref _gyroAuxX, value); }
        public double GyroAuxY { get => _gyroAuxY; set => SetProperty(ref _gyroAuxY, value); }
        public double GyroAuxZ { get => _gyroAuxZ; set => SetProperty(ref _gyroAuxZ, value); }

        // v3.3: gyro UI moved to the pad page's Gyro group. Calibration
        // label, live rate readouts, sensitivity / deadzone / smoothing
        // / acceleration / curve / units sliders all live on PadViewModel
        // now (per-(device, slot) tuning matches FFB / Adaptive Triggers
        // / Lighting group pattern). DevicesViewModel intentionally has
        // no gyro UI state.

        /// <summary>Tracks which device's collections are currently populated.</summary>
        internal Guid LastRawStateDeviceGuid { get; set; }

        /// <summary>A Falcon axis's name (#521), the names its mapping picker
        /// shows.</summary>
        internal static string FalconAxisName(int slot)
        {
            var s = Strings.Instance;
            return slot switch
            {
                0 => s.Falcon_Axis_LeftRight,
                1 => s.Falcon_Axis_UpDown,
                2 => s.Falcon_Axis_InOut,
                _ => null,
            };
        }

        /// <summary>Localized name of a head tracker axis slot (#355), null
        /// past the six.</summary>
        internal static string HeadTrackerAxisName(int slot)
        {
            var s = Strings.Instance;
            return slot switch
            {
                0 => s.HeadTracker_Yaw,
                1 => s.HeadTracker_Pitch,
                2 => s.HeadTracker_Roll,
                3 => s.HeadTracker_X,
                4 => s.HeadTracker_Y,
                5 => s.HeadTracker_Z,
                _ => null,
            };
        }

        /// <summary>
        /// Rebuilds the raw state collections for a new device.
        /// <paramref name="buttonIndices"/> is the sparse list of button
        /// positions the device actually exposes — for SDL3 gamepads this
        /// skips extended slots (paddles, Misc buttons) the device doesn't
        /// have, so the preview only shows real buttons. Item Index values
        /// are stored verbatim and used by the InputService update loop
        /// to read the matching <c>state.Buttons[Index]</c>.
        /// </summary>
        internal void RebuildRawStateCollections(IReadOnlyList<int> axisIndices, IReadOnlyList<int> buttonIndices, int povCount, bool isKeyboard = false, bool isMouse = false, bool isTouchpad = false, bool isMidi = false, bool isNfc = false, IReadOnlyList<ConsumerButtonDisplayItem> consumerButtons = null, bool isHeadsetMotion = false, int voiceButtonBase = -1, bool isMicrophone = false, bool isHandheld = false, bool isSystemMotion = false, bool isHeadTracker = false, IReadOnlyList<PadForge.Engine.DeviceObjectItem> namedObjects = null, int[] analogKeyOrder = null, bool isFalcon = false, bool isGameTelemetry = false, bool isTwitchChat = false, bool gamepadLayout = false)
        {
            // The compact test (#574) for a device in SDL's gamepad layout.
            ResetGamepadTest(gamepadLayout);
            ResetLiveReadings();
            // Analog keyboards (#468): key chips, gathered as keys move.
            IsAnalogKeyboardDevice = analogKeyOrder != null;
            _analogKeyOrder = analogKeyOrder ?? System.Array.Empty<int>();
            AnalogKeys.Clear();
            HasAnalogKeys = false;
            IsNfcDevice = isNfc;
            IsHeadsetMotionDevice = isHeadsetMotion;
            if (isNfc) RebuildNfcTags(); else NfcTags.Clear();
            IsHandheldDevice = isHandheld;
            IsSystemMotionDevice = isSystemMotion;
            // Handheld rows and rows with named objects (VR controllers,
            // G-Keys) share the chip collection. Building the named chips and
            // then clearing that collection for every non-handheld row left
            // those rows with an empty chip panel and no numbered grid.
            if (isHandheld) RebuildHandheldButtons();
            else if (namedObjects != null) RebuildNamedButtons(namedObjects);
            else HandheldButtons.Clear();
            ShowNamedButtons = isHandheld || namedObjects != null;
            IsHeadTrackerDevice = isHeadTracker;
            if (!isHeadTracker) { HeadTrackerStatus = string.Empty; HeadTrackerStatusVersion = -1; HeadTrackerStatusDevice = null; }
            IsFalconDevice = isFalcon;
            FalconDotX = FalconDotY = 0.5;
            IsGameTelemetryDevice = isGameTelemetry;
            if (!isGameTelemetry) { GameTelemetryStatus = string.Empty; GameTelemetryStatusVersion = -1; GameTelemetryStatusDevice = null; GameTelemetryStatusForward = -1; }
            IsTwitchChatDevice = isTwitchChat;
            if (!isTwitchChat) { TwitchChatStatus = string.Empty; TwitchChatStatusVersion = -1; TwitchChatStatusDevice = null; }
            IsMicrophoneDevice = isMicrophone;
            ShowVoicePhrases = voiceButtonBase >= 0;
            RebuildVoicePhrases(voiceButtonBase);

            // Consumer Control (issue #168): named chips replace both the
            // numbered grid and the (empty) axes section, the same treatment
            // the NFC reader's tag list got in #150.
            bool isConsumer = consumerButtons != null;
            IsConsumerDevice = isConsumer;
            ConsumerButtons.Clear();
            if (isConsumer)
            {
                foreach (var b in consumerButtons)
                    ConsumerButtons.Add(b);
            }

            RawAxes.Clear();
            if (!isMouse && !isMidi && !isConsumer)
            {
                // Sparse, like the button list: Index is the real slot in
                // state.Axis[] and the label shows that same number, so a pad
                // with gaps reads "Axis 6, Axis 7, Axis 10" rather than
                // renumbering its inputs. A slot past the axes is a slider
                // (InputService.ResolveAxisIndices).
                int axisCount = axisIndices?.Count ?? 0;
                for (int i = 0; i < axisCount; i++)
                {
                    int slot = axisIndices[i];
                    // Head tracker axes carry their names (#355), like the
                    // picker: Head Yaw reads better than Axis 0.
                    string AxisName() => slot >= Engine.CustomInputState.MaxAxis ? string.Format(Strings.Instance.DevObj_Slider, slot - Engine.CustomInputState.MaxAxis)
                        : isHeadTracker ? HeadTrackerAxisName(slot)
                        : isFalcon ? FalconAxisName(slot)
                        // Telemetry axes carry their names too (#531): Speed,
                        // Brake, a custom variable's own.
                        : isGameTelemetry ? NamedAxis(namedObjects, slot) : null;
                    RawAxes.Add(new AxisDisplayItem { Index = slot, Wording = () => AxisName() ?? string.Format(Strings.Instance.Devices_Axis_Format, slot) });
                }
            }

            RawButtons.Clear();
            KeyboardKeys.Clear();
            IsKeyboardDevice = isKeyboard;
            IsMouseDevice = isMouse;
            IsTouchpadDevice = isTouchpad;

            IsMidiDevice = isMidi;
            if (isMidi)
            {
                // The MidiPreviewView (input mode) renders the piano + CCs
                // directly from LiveMidi; no per-key VM collections. Clear
                // the generic lists so a previously-selected gamepad's axes /
                // buttons / POV hats don't leak into the MIDI view.
                RawPovs.Clear();
                SelectedButtonTotal = 0;
                return;
            }

            int buttonCount = buttonIndices?.Count ?? 0;

            if (isKeyboard)
            {
                // Build positioned keyboard layout instead of flat button list.
                foreach (var key in KeyboardKeyItem.BuildLayout())
                    KeyboardKeys.Add(key);
            }
            else if (!isConsumer && namedObjects == null) // named rows use the chip list
            {
                // Mouse visual handles button display, but RawButtons still
                // needs entries so InputService can update IsPressed for the
                // mouse preview's left/middle/right/X1/X2 lookups by index.
                // DisplayNumber is the REAL state index, not the grid
                // ordinal. With ordinal numbering a sparse device lied about
                // its identifiers: the Wii Remote's raw D-pad duplicates
                // (buttons 22-25, positions 11-14 in the sparse list) showed
                // as "11-14" here while the mapping picker, the recorder, and
                // every stored descriptor call them Button 22-25. The owner
                // burned a bench round on that mismatch (disc #198 follow-up,
                // 2026-07-10). Preview numbering must match the mappable
                // names, gaps and all.
                for (int i = 0; i < buttonCount; i++)
                    RawButtons.Add(new ButtonDisplayItem { Index = buttonIndices[i], DisplayNumber = buttonIndices[i] });
            }

            RawPovs.Clear();
            for (int i = 0; i < povCount; i++)
                RawPovs.Add(new PovDisplayItem { Index = i });

            SelectedButtonTotal = buttonCount;
        }

        /// <summary>Clears all raw state display data.</summary>
        internal void ClearRawState()
        {
            ShowGamepadTest = false;
            RawAxes.Clear();
            RawButtons.Clear();
            RawPovs.Clear();
            KeyboardKeys.Clear();
            IsKeyboardDevice = false;
            IsMouseDevice = false;
            IsTouchpadDevice = false;
            IsMidiDevice = false;
            IsAnalogKeyboardDevice = false;
            HasAnalogKeys = false;
            AnalogKeys.Clear();
            IsNfcDevice = false;
            NfcTags.Clear();
            IsMicrophoneDevice = false;
            ShowVoicePhrases = false;
            VoicePhrases.Clear();
            ShowNamedButtons = false;
            IsConsumerDevice = false;
            IsHeadsetMotionDevice = false;
            IsHandheldDevice = false;
            IsSystemMotionDevice = false;
            IsHeadTrackerDevice = false;
            IsFalconDevice = false;
            FalconDotX = FalconDotY = 0.5;
            HeadTrackerStatus = string.Empty;
            HeadTrackerStatusVersion = -1;
            HeadTrackerStatusDevice = null;
            IsGameTelemetryDevice = false;
            GameTelemetryStatus = string.Empty;
            GameTelemetryStatusVersion = -1;
            GameTelemetryStatusDevice = null;
            GameTelemetryStatusForward = -1;
            IsTwitchChatDevice = false;
            TwitchChatStatus = string.Empty;
            TwitchChatStatusVersion = -1;
            TwitchChatStatusDevice = null;
            HandheldButtons.Clear();
            ConsumerButtons.Clear();
            ResetLiveReadings();
            HasRawData = false;
            HasGyroData = false;
            HasAccelData = false;
            HasAccelAuxData = false;
            HasGyroAuxData = false;
            HasTouchpadData = false;
            LastRawStateDeviceGuid = Guid.Empty;
        }

        /// <summary>Sets every live reading of the preview back to rest: the
        /// motion sensors, both touchpads' dots, the mouse's motion and the
        /// MIDI state. InputService writes them only while the row's device
        /// reads, so without this a row that does not read (one under Not
        /// Connected) showed the numbers and dots of the row opened
        /// before.</summary>
        private void ResetLiveReadings()
        {
            GyroX = GyroY = GyroZ = 0;
            AccelX = AccelY = AccelZ = 0;
            AccelAuxX = AccelAuxY = AccelAuxZ = 0;
            GyroAuxX = GyroAuxY = GyroAuxZ = 0;
            TouchpadX0 = TouchpadY0 = TouchpadX1 = TouchpadY1 = TouchpadX2 = TouchpadY2 = 0;
            TouchpadX3 = TouchpadY3 = TouchpadX4 = TouchpadY4 = 0;
            TouchpadDown0 = TouchpadDown1 = TouchpadDown2 = TouchpadDown3 = TouchpadDown4 = false;
            HasSecondTouchpadData = false;
            Pad2X0 = Pad2Y0 = Pad2X1 = Pad2Y1 = Pad2X2 = Pad2Y2 = 0;
            Pad2X3 = Pad2Y3 = Pad2X4 = Pad2Y4 = 0;
            Pad2Down0 = Pad2Down1 = Pad2Down2 = Pad2Down3 = Pad2Down4 = false;
            MouseMotionX = MouseMotionY = MouseScrollIntensity = 0;
            LiveMidi = null;
        }

        // ─────────────────────────────────────────────
        //  Commands
        // ─────────────────────────────────────────────

        private RelayCommand _refreshCommand;

        /// <summary>Command to force-refresh the device list.</summary>
        public RelayCommand RefreshCommand =>
            _refreshCommand ??= new RelayCommand(
                () => RefreshRequested?.Invoke(this, EventArgs.Empty));

        private RelayCommand _pairCommand;

        /// <summary>Command to open the Bluetooth pairing flow for controllers
        /// that need an in-app pairing ceremony (Wii controllers, issue #116).</summary>
        public RelayCommand PairCommand =>
            _pairCommand ??= new RelayCommand(
                () => PairRequested?.Invoke(this, EventArgs.Empty));

        private RelayCommand _removeDeviceCommand;

        /// <summary>
        /// Command to remove the selected device from the device list entirely.
        /// Removes the device record, any associated user settings, and the UI row.
        /// Works for both online and offline devices. Removing an online device
        /// also unassigns it from any slot and stops reading its input.
        /// </summary>
        public RelayCommand RemoveDeviceCommand =>
            _removeDeviceCommand ??= new RelayCommand(
                () => RemoveDevice(_selectedDevice),
                () => HasSelectedDevice);

        /// <summary>Removes one device's row, record and settings: the
        /// selected device's from the Details card, or any row's from the X
        /// at the row's end. The selection is cleared only when it was the
        /// device removed, so removing another row leaves the selected
        /// device and its panel in place.</summary>
        public void RemoveDevice(DeviceRowViewModel device)
        {
            if (device == null) return;
            Guid guid = device.InstanceGuid;
            Devices.Remove(device);
            if (ReferenceEquals(_selectedDevice, device))
                SelectedDevice = null;
            else if (_picked.Contains(device))
                SetPicked(_picked.FindAll(d => !ReferenceEquals(d, device)));
            RemoveDeviceRequested?.Invoke(this, guid);
            RefreshCounts();
        }

        /// <summary>Raised when a refresh is requested.</summary>
        public event EventHandler RefreshRequested;

        /// <summary>Raised when the user opens the Bluetooth pairing flow.</summary>
        public event EventHandler PairRequested;

        /// <summary>Raised when the user removes a device. Arg = instance GUID.</summary>
        public event EventHandler<Guid> RemoveDeviceRequested;

        /// <summary>Raised when the user toggles a slot assignment. Arg = slot index.</summary>
        public event EventHandler<int> ToggleSlotRequested;

        /// <summary>Raised when a device's input hiding toggle changes. Arg = instance GUID.</summary>
        public event EventHandler<Guid> DeviceHidingChanged;

        /// <summary>
        /// Notifies that a device's HidHide or ConsumeInput toggle was changed.
        /// </summary>
        public void NotifyDeviceHidingChanged(Guid instanceGuid)
        {
            DeviceHidingChanged?.Invoke(this, instanceGuid);
        }

        // ─────────────────────────────────────────────
        //  Dynamic slot buttons
        // ─────────────────────────────────────────────

        /// <summary>
        /// Dynamic list of virtual controller slot buttons for device assignment.
        /// Only includes created/active slots.
        /// </summary>
        public ObservableCollection<SlotButtonItem> ActiveSlotItems { get; } = new();

        private RelayCommand<int> _toggleSlotCommand;

        /// <summary>Asks before a chip takes devices off a controller, which
        /// drops their mappings there. The page sets it.</summary>
        internal Func<int, IReadOnlyList<DeviceRowViewModel>, bool> ConfirmUnassign;

        /// <summary>Whether a click on a chip goes ahead. Only one that takes
        /// devices off asks.</summary>
        private bool MayUnassign(SlotButtonItem chip, int padIndex, IReadOnlyList<DeviceRowViewModel> devices)
        {
            if (ConfirmUnassign == null || ConfirmUnassign(padIndex, devices)) return true;
            // The click turned the button off by itself, and the assignment
            // behind it stands.
            chip?.RaiseAssigned();
            return false;
        }

        /// <summary>Command to toggle the selected device's assignment to a slot.</summary>
        public RelayCommand<int> ToggleSlotCommand =>
            _toggleSlotCommand ??= new RelayCommand<int>(
                slotIndex =>
                {
                    var device = _selectedDevice;
                    bool Assigned() => device != null && SettingsManager.GetAssignedSlots(device.InstanceGuid).Contains(slotIndex);
                    bool takesOff = Assigned();
                    if (takesOff && !MayUnassign(ActiveSlotItems.FirstOrDefault(c => c.PadIndex == slotIndex), slotIndex, new[] { device }))
                        return;
                    // A profile or another PC can take the device off while the
                    // question stands, and the toggle would put it on again.
                    if (!takesOff || Assigned()) ToggleSlotRequested?.Invoke(this, slotIndex);
                    RefreshSlotButtons();
                },
                _ => HasSelectedDevice);

        /// <summary>
        /// Rebuilds <see cref="ActiveSlotItems"/> based on which virtual controller
        /// slots are created and whether the selected device is assigned to each.
        /// </summary>
        public void RefreshSlotButtons()
        {
            // Walk SlotOrders in type-group order (VirtualControllerGroups.
            // InOrder: Xbox, PlayStation, Nintendo, Extended, KbM, MIDI,
            // VR) so the assignment buttons match the
            // Home cards' visual order. Iterating raw padIndex here
            // would put a creation-order-first PlayStation before an
            // Xbox added later, even though the card layout shows Xbox
            // at #1. The walk's group type rides along so the pill can
            // wear the family's branded icon (#175 phase 2 item 12).
            var activeSlots = new System.Collections.Generic.List<(int PadIndex, Engine.VirtualControllerType Type)>();
            foreach (var groupType in Engine.VirtualControllerGroups.InOrder)
            {
                foreach (int padIndex in SettingsManager.SlotOrders.GetOrderFor(groupType))
                {
                    if (padIndex >= 0
                        && padIndex < InputManager.MaxPads
                        && SettingsManager.SlotCreated[padIndex])
                    {
                        activeSlots.Add((padIndex, groupType));
                    }
                }
            }

            // Get the selected device's current assignments.
            var assignedSlots = _selectedDevice != null
                ? SettingsManager.GetAssignedSlots(_selectedDevice.InstanceGuid)
                : new System.Collections.Generic.List<int>();

            // Compute 1-based slot numbers. A type change alone (same pad
            // index, new family) also counts as a structure change so the
            // pill's icon follows.
            bool structureChanged = activeSlots.Count != ActiveSlotItems.Count;
            if (!structureChanged)
            {
                for (int i = 0; i < activeSlots.Count; i++)
                {
                    if (ActiveSlotItems[i].PadIndex != activeSlots[i].PadIndex
                        || ActiveSlotItems[i].VcType != activeSlots[i].Type)
                    {
                        structureChanged = true;
                        break;
                    }
                }
            }

            if (structureChanged)
            {
                ActiveSlotItems.Clear();
                int num = 0;
                // A chip's name numbers the slot within its type (Xbox #2),
                // the sidebar's "#2": the walk is in type-group order, so a
                // count per type is the count within the group.
                var inType = new System.Collections.Generic.Dictionary<Engine.VirtualControllerType, int>();
                foreach (var slot in activeSlots)
                {
                    num++;
                    inType.TryGetValue(slot.Type, out int typeNumber);
                    inType[slot.Type] = ++typeNumber;
                    ActiveSlotItems.Add(new SlotButtonItem
                    {
                        PadIndex = slot.PadIndex,
                        SlotNumber = num,
                        VcType = slot.Type,
                        TypeNumber = typeNumber,
                        IsAssigned = assignedSlots.Contains(slot.PadIndex)
                    });
                }
            }
            else
            {
                foreach (var item in ActiveSlotItems)
                    item.IsAssigned = assignedSlots.Contains(item.PadIndex);
            }

            // New Controller and Use It make a controller, which takes a free
            // slot (MainWindow.HasAnyControllerTypeCapacity's rule).
            CanAddController = activeSlots.Count < InputManager.MaxPads;
            _toggleSlotCommand?.NotifyCanExecuteChanged();
            // Every path that makes, deletes or retypes a controller, or
            // changes an assignment, ends here, so the chips for several
            // picked devices follow too (#611).
            RefreshBatchSlots();
        }

        // ─────────────────────────────────────────────
        //  Helpers
        // ─────────────────────────────────────────────

        /// <summary>
        /// Finds a device row by instance GUID.
        /// </summary>
        public DeviceRowViewModel FindByGuid(Guid instanceGuid)
        {
            foreach (var d in Devices)
            {
                if (d.InstanceGuid == instanceGuid)
                    return d;
            }
            return null;
        }

        /// <summary>
        /// Re-runs SetAssignedSlots on every device row so the slot badges
        /// recompute their numbers within each type from the current SlotOrders. Call
        /// this any time the type-group order changes (slot create / delete /
        /// type change / swap / move). Without it, the badge numbers drift
        /// out of sync with the Home cards' visual ordering even
        /// though the assignments themselves haven't changed.
        /// </summary>
        public void RefreshAllSlotBadges()
        {
            foreach (var d in Devices)
            {
                if (d == null) continue;
                d.SetAssignedSlots(SettingsManager.GetAssignedSlots(d.InstanceGuid));
            }
        }
    }

    /// <summary>
    /// Represents a single virtual controller slot button on the Devices page.
    /// </summary>
    public class SlotButtonItem : ObservableObject
    {
        private int _padIndex;
        /// <summary>Zero-based pad slot index (0–15).</summary>
        public int PadIndex
        {
            get => _padIndex;
            set => SetProperty(ref _padIndex, value);
        }

        private int _slotNumber;
        /// <summary>1-based slot number among active slots. The chip's
        /// AutomationId reads it (Devices_UsedBy_{SlotNumber}).</summary>
        public int SlotNumber
        {
            get => _slotNumber;
            set => SetProperty(ref _slotNumber, value);
        }

        private int _typeNumber;
        /// <summary>The slot's number within its type, the sidebar's "#1".</summary>
        public int TypeNumber
        {
            get => _typeNumber;
            set
            {
                if (SetProperty(ref _typeNumber, value))
                    OnPropertyChanged(nameof(Label));
            }
        }

        /// <summary>The chip's name: the type's name in the language and the
        /// number within the type, "Xbox #1".</summary>
        public string Label => SlotTypeIconMap.NameFor(_vcType) + " #" + _typeNumber.ToString(System.Globalization.CultureInfo.CurrentCulture);

        /// <summary>The language changed: the name reads again.</summary>
        public void RaiseLabel() => OnPropertyChanged(nameof(Label));

        private bool _isAssigned;
        /// <summary>Whether the currently selected device is assigned to this
        /// slot. With several devices picked, whether every one of them is
        /// (#611).</summary>
        public bool IsAssigned
        {
            get => _isAssigned;
            set => SetProperty(ref _isAssigned, value);
        }

        /// <summary>The chip's button reads its state again.</summary>
        internal void RaiseAssigned() => OnPropertyChanged(nameof(IsAssigned));

        private bool _isPartly;
        /// <summary>With several devices picked, whether some of them are
        /// assigned to this slot and some are not (#611): the chip's ember
        /// edge.</summary>
        public bool IsPartly
        {
            get => _isPartly;
            set => SetProperty(ref _isPartly, value);
        }

        private Engine.VirtualControllerType _vcType;
        /// <summary>VC family of the slot, captured from the type-group walk.
        /// Drives the pill's branded icon (#175 phase 2 item 12).</summary>
        public Engine.VirtualControllerType VcType
        {
            get => _vcType;
            set
            {
                if (SetProperty(ref _vcType, value))
                {
                    OnPropertyChanged(nameof(TypeGeometry));
                    OnPropertyChanged(nameof(TypeGlyph));
                    OnPropertyChanged(nameof(Label));
                }
            }
        }

        /// <summary>Branded path geometry for the pill, null for glyph types.</summary>
        public System.Windows.Media.Geometry TypeGeometry => SlotTypeIconMap.GeometryFor(_vcType);

        /// <summary>MDL2 glyph for the non-vector types, empty otherwise.</summary>
        public string TypeGlyph => SlotTypeIconMap.GlyphFor(_vcType);
    }

    /// <summary>A row of the live preview with a name.</summary>
    public abstract class NamedDisplayItem : ObservableObject
    {
        private string _name = string.Empty;
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        private readonly Func<string> _wording;
        /// <summary>Makes the name in the language of the moment. A name the
        /// user gave has none.</summary>
        internal Func<string> Wording
        {
            init
            {
                _wording = value;
                Name = value();
            }
        }

        /// <summary>The language changed.</summary>
        internal void NameAgain()
        {
            if (_wording != null) Name = _wording();
        }
    }

    /// <summary>Visual display item for a single axis value.</summary>
    public class AxisDisplayItem : NamedDisplayItem
    {
        public int Index { get; set; }

        private double _normalizedValue;
        /// <summary>Axis value normalized to 0.0–1.0 range.</summary>
        public double NormalizedValue
        {
            get => _normalizedValue;
            set => SetProperty(ref _normalizedValue, value);
        }

        private int _rawValue;
        /// <summary>Raw axis value (0–65535).</summary>
        public int RawValue
        {
            get => _rawValue;
            set => SetProperty(ref _rawValue, value);
        }
    }

    /// <summary>Visual display item for a single button state.</summary>
    public class ButtonDisplayItem : ObservableObject
    {
        /// <summary>
        /// Underlying slot index into <c>state.Buttons[]</c>. May be sparse
        /// (e.g., 16 for a touchpad-click when the device skips earlier
        /// extended slots) and is not shown to the user.
        /// </summary>
        public int Index { get; set; }

        /// <summary>
        /// Displayed button number. Equals <see cref="Index"/> (the real
        /// state slot) so the preview agrees with the mapping picker and
        /// stored "Button N" descriptors. Sparse devices therefore show
        /// gaps, which is correct: the numbers are identifiers, not
        /// positions.
        /// </summary>
        public int DisplayNumber { get; set; }

        private bool _isPressed;
        /// <summary>Whether the button is currently pressed.</summary>
        public bool IsPressed
        {
            get => _isPressed;
            set => SetProperty(ref _isPressed, value);
        }
    }

    /// <summary>The actions a Bliss-Box port's row offers (issue #469).</summary>
    public enum BlissBoxAction
    {
        Player,
        DreamcastScreen,
        PakBackup,
        PakRestore,
        NativeArrows,
    }

    /// <summary>One key chip in an analog keyboard's live preview (issue
    /// #468): the key's name and how far it is pressed.</summary>
    public class AnalogKeyDisplayItem : NamedDisplayItem
    {
        public int Code { get; set; }

        /// <summary>Position in the keyboard's key order, for insertion.</summary>
        public int Rank { get; set; }

        private double _depth;
        /// <summary>0 at rest, 1 at the bottom of the press.</summary>
        public double Depth
        {
            get => _depth;
            set
            {
                if (SetProperty(ref _depth, value))
                {
                    OnPropertyChanged(nameof(IsPressed));
                    OnPropertyChanged(nameof(DepthText));
                }
            }
        }

        /// <summary>Lights the chip, the raw cell's pressed contract.</summary>
        public bool IsPressed => _depth > 0;

        /// <summary>The depth as the culture writes a whole percent.</summary>
        public string DepthText => _depth.ToString("P0", System.Globalization.CultureInfo.CurrentCulture);
    }

    /// <summary>One named chip in the Consumer Control live preview
    /// (issue #168): a canonical button ("Play/Pause", "Voice Command", the
    /// reporter's OK), highlighting while held. Shown instead of the numbered
    /// grid, the same replacement the NFC reader got in #150.</summary>
    public class ConsumerButtonDisplayItem : NamedDisplayItem
    {
        /// <summary>Slot index into <c>state.Buttons[]</c> (the canonical
        /// ConsumerUsageTable index, persistence-stable).</summary>
        public int Index { get; set; }

        private bool _isPressed;
        /// <summary>Whether the button is currently held.</summary>
        public bool IsPressed
        {
            get => _isPressed;
            set => SetProperty(ref _isPressed, value);
        }
    }

    /// <summary>One row in the NFC reader's live tag preview (issue #150): a
    /// registered tag (or "Any NFC Tag"), highlighting while its button pulses.</summary>
    public class NfcTagDisplayItem : NamedDisplayItem
    {
        public string Uid { get; set; } = string.Empty;
        /// <summary>Stable raw-button index this tag occupies (0 = Any NFC Tag).</summary>
        public int Button { get; set; }
        /// <summary>TickCount64 of the last tap. The feed holds <see cref="IsActive"/>
        /// for a visible window past the ~175 ms button pulse so it doesn't flicker.</summary>
        public long LastActiveTick { get; set; }

        private bool _isActive;
        /// <summary>True while this tag is lit in the preview (recently tapped).</summary>
        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }
    }

    /// <summary>Visual display item for a single keyboard key with position data.</summary>
    public class KeyboardKeyItem : ObservableObject
    {
        public int VKeyIndex { get; set; }
        public string Label { get; set; } = string.Empty;
        public double X { get; set; }
        public double Y { get; set; }
        public double KeyWidth { get; set; }
        public double KeyHeight { get; set; }

        private bool _isPressed;
        public bool IsPressed
        {
            get => _isPressed;
            set => SetProperty(ref _isPressed, value);
        }

        /// <summary>
        /// Builds a full ANSI QWERTY keyboard layout with numpad as positioned key items.
        /// Each key is mapped to its Windows Virtual Key code.
        /// Wrapped in a Viewbox in XAML so it auto-scales to the available width.
        /// </summary>
        public static ObservableCollection<KeyboardKeyItem> BuildLayout()
        {
            const double u = 24;  // unit size in pixels (1 standard key width)
            const double g = 2;   // gap between keys
            const double kh = 20; // key height
            const double rh = 22; // row height (key + gap)

            var keys = new ObservableCollection<KeyboardKeyItem>();

            void Add(int vk, string label, double xU, double y, double wU = 1, double hU = 1)
            {
                keys.Add(new KeyboardKeyItem
                {
                    VKeyIndex = vk,
                    Label = label,
                    X = xU * u,
                    Y = y,
                    KeyWidth = wU * u - g,
                    KeyHeight = hU * kh + (hU > 1 ? g : 0) // tall keys span the gap
                });
            }

            // ── Row 0: Esc, F1–F12, PrtSc / ScrLk / Pause cluster ──
            double y0 = 0;
            Add(0x1B, "Esc", 0, y0);
            for (int i = 0; i < 4; i++) Add(0x70 + i, $"F{i + 1}", 2 + i, y0);
            for (int i = 0; i < 4; i++) Add(0x74 + i, $"F{i + 5}", 6.5 + i, y0);
            for (int i = 0; i < 4; i++) Add(0x78 + i, $"F{i + 9}", 11 + i, y0);
            // PrtSc / ScrLk / Pause sit above the Ins / Home / PgUp nav
            // cluster at the same x-column (nx = 15.5). Every cap reads as
            // the printed legend of a US board, which this drawing is.
            Add(0x2C, "PrtSc", 15.5, y0);
            Add(0x91, "ScrLk", 16.5, y0);
            Add(0x13, "Pause", 17.5, y0);

            // ── Row 1: ` 1–0 - = Bksp ──
            double y1 = rh + 4; // extra gap after Fn row
            Add(0xC0, "`", 0, y1);
            for (int i = 1; i <= 9; i++) Add(0x30 + i, i.ToString(), i, y1);
            Add(0x30, "0", 10, y1);
            Add(0xBD, "-", 11, y1);
            Add(0xBB, "=", 12, y1);
            Add(0x08, "\u2190", 13, y1, 2); // ← arrow for Backspace

            // ── Row 2: Tab Q–P [ ] \ ──
            double y2 = y1 + rh;
            Add(0x09, "Tab", 0, y2, 1.5);
            int[] qRow = { 0x51, 0x57, 0x45, 0x52, 0x54, 0x59, 0x55, 0x49, 0x4F, 0x50 };
            string[] qLbl = { "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P" };
            for (int i = 0; i < 10; i++) Add(qRow[i], qLbl[i], 1.5 + i, y2);
            Add(0xDB, "[", 11.5, y2);
            Add(0xDD, "]", 12.5, y2);
            Add(0xDC, "\\", 13.5, y2, 1.5);

            // ── Row 3: Caps A–L ; ' Enter ──
            double y3 = y2 + rh;
            Add(0x14, "Caps", 0, y3, 1.75);
            int[] aRow = { 0x41, 0x53, 0x44, 0x46, 0x47, 0x48, 0x4A, 0x4B, 0x4C };
            string[] aLbl = { "A", "S", "D", "F", "G", "H", "J", "K", "L" };
            for (int i = 0; i < 9; i++) Add(aRow[i], aLbl[i], 1.75 + i, y3);
            Add(0xBA, ";", 10.75, y3);
            Add(0xDE, "'", 11.75, y3);
            Add(0x0D, "\u21B5", 12.75, y3, 2.25); // ↵ arrow for Enter

            // ── Row 4: Shift Z–M , . / Shift ──
            double y4 = y3 + rh;
            Add(0xA0, "Shift", 0, y4, 2.25);
            int[] zRow = { 0x5A, 0x58, 0x43, 0x56, 0x42, 0x4E, 0x4D };
            string[] zLbl = { "Z", "X", "C", "V", "B", "N", "M" };
            for (int i = 0; i < 7; i++) Add(zRow[i], zLbl[i], 2.25 + i, y4);
            Add(0xBC, ",", 9.25, y4);
            Add(0xBE, ".", 10.25, y4);
            Add(0xBF, "/", 11.25, y4);
            Add(0xA1, "Shift", 12.25, y4, 2.75);

            // ── Row 5: Ctrl Win Alt Space Alt Win Menu Ctrl ──
            double y5 = y4 + rh;
            Add(0xA2, "Ctrl", 0, y5, 1.25);
            Add(0x5B, "Win", 1.25, y5, 1.25);
            Add(0xA4, "Alt", 2.5, y5, 1.25);
            Add(0x20, "", 3.75, y5, 6.25);
            Add(0xA5, "Alt", 10, y5, 1.25);
            Add(0x5C, "Win", 11.25, y5, 1.25);
            // 0x5D is the context-menu key, which is what this row's own
            // comment calls it. "Fn" named a key that never reaches the system
            // as a virtual-key code at all.
            Add(0x5D, "Menu", 12.5, y5, 1.25);
            Add(0xA3, "Ctrl", 13.75, y5, 1.25);

            // ── Navigation cluster ──
            double nx = 15.5;
            Add(0x2D, "Ins", nx, y1);       Add(0x24, "Home", nx + 1, y1); Add(0x21, "PgUp", nx + 2, y1);
            Add(0x2E, "Del", nx, y2);       Add(0x23, "End", nx + 1, y2);  Add(0x22, "PgDn", nx + 2, y2);

            // ── Arrow keys ──
            Add(0x26, "\u25B2", nx + 1, y4);                                         // Up
            Add(0x25, "\u25C0", nx, y5);  Add(0x28, "\u25BC", nx + 1, y5);  Add(0x27, "\u25B6", nx + 2, y5); // Left Down Right

            // ── Numpad ──
            double np = 19;
            Add(0x90, "NumLk", np, y1);       Add(0x6F, "/", np + 1, y1);    Add(0x6A, "*", np + 2, y1);   Add(0x6D, "-", np + 3, y1);
            Add(0x67, "7", np, y2);         Add(0x68, "8", np + 1, y2);    Add(0x69, "9", np + 2, y2);
            Add(0x6B, "+", np + 3, y2, 1, 2); // tall key spanning 2 rows
            Add(0x64, "4", np, y3);         Add(0x65, "5", np + 1, y3);    Add(0x66, "6", np + 2, y3);
            Add(0x61, "1", np, y4);         Add(0x62, "2", np + 1, y4);    Add(0x63, "3", np + 2, y4);
            Add(0x88, "\u21B5", np + 3, y4, 1, 2); // NumEnter (custom VKey 0x88 via RawInput E0 translation)
            Add(0x60, "0", np, y5, 2);      Add(0x6E, ".", np + 2, y5);

            return keys;
        }

        /// <summary>
        /// Checks if a VKey is pressed. The Raw Input handler sets both
        /// generic (0x10/0x11/0x12) and specific L/R codes (0xA0–0xA5),
        /// so a direct array lookup is sufficient.
        /// </summary>
        public static bool IsVKeyPressed(bool[] buttons, int vk)
        {
            return vk < buttons.Length && buttons[vk];
        }
    }

    /// <summary>Visual display item for a single POV hat switch.</summary>
    public class PovDisplayItem : ObservableObject
    {
        public int Index { get; set; }

        private int _centidegrees = -1;
        /// <summary>POV value in centidegrees (0–35900), or -1 for centered.</summary>
        public int Centidegrees
        {
            get => _centidegrees;
            set
            {
                if (SetProperty(ref _centidegrees, value))
                {
                    OnPropertyChanged(nameof(IsCentered));
                    OnPropertyChanged(nameof(AngleDegrees));
                }
            }
        }

        /// <summary>Whether the POV is centered (no direction).</summary>
        public bool IsCentered => _centidegrees < 0;

        /// <summary>Direction in degrees (0–359) for rotation transforms.</summary>
        public double AngleDegrees => _centidegrees >= 0 ? _centidegrees / 100.0 : 0;
    }
}
