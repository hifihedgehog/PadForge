using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PadForge.Engine.Common.BlissBox;
using SDL3;
using static SDL3.SDL;

namespace PadForge.Engine
{
    /// <summary>
    /// Wraps an SDL joystick (and optionally its Gamepad overlay) to provide
    /// unified device access: open/close, state polling, rumble, GUID construction,
    /// and device object enumeration.
    ///
    /// Each physical device is represented by one <see cref="SdlDeviceWrapper"/> instance
    /// that is opened by <see cref="Open(uint)"/> and released by <see cref="Dispose"/>.
    /// </summary>
    public class SdlDeviceWrapper : ISdlInputDevice
    {
        // ─────────────────────────────────────────────
        //  Properties
        // ─────────────────────────────────────────────

        /// <summary>Raw SDL joystick handle. Always valid when the device is open.</summary>
        public IntPtr Joystick { get; private set; } = IntPtr.Zero;

        /// <summary>SDL Gamepad handle. May be IntPtr.Zero if the device is not recognized as a gamepad.</summary>
        public IntPtr GameController { get; private set; } = IntPtr.Zero;

        private uint _sdlInstanceId;

        /// <summary>SDL instance ID (unique per device connection session). 0 = invalid.
        /// Internal setter so identity tests can fabricate a claimant wrapper
        /// without opening a native device.</summary>
        public uint SdlInstanceId
        {
            get => _sdlInstanceId;
            internal set
            {
                _sdlInstanceId = value;
                if (value != 0) ConnectionId = value;
            }
        }

        /// <summary>The SDL instance the wrapper was last opened on, kept after
        /// Dispose clears <see cref="SdlInstanceId"/>, so a holder of the
        /// disposed wrapper can still match it to a fresh wrapper on the same
        /// connection (<see cref="Data.UserDevice.SameConnection"/>). SDL never
        /// reuses an instance ID (SDL_GetNextObjectID counts up).</summary>
        public uint ConnectionId { get; private set; }

        /// <summary>Number of axes reported by SDL.</summary>
        public int NumAxes { get; private set; }

        /// <summary>Number of buttons reported by SDL.</summary>
        public int NumButtons { get; private set; }

        /// <summary>Number of hat switches reported by SDL.</summary>
        public int NumHats { get; private set; }

        /// <summary>Whether the device supports rumble vibration. A
        /// Bliss-Box port has it while Read Bliss-Box Adapters is on, whatever
        /// SDL found (#469): the adapter's own motor commands drive it, and
        /// which controller is plugged in changes without a reopen. With the
        /// switch off it is SDL's answer again, so a port without an SDL
        /// motor path is not written every poll.</summary>
        public bool HasRumble
        {
            get => _hasRumble || BlissBoxApi.OwnsRumble(VendorId, ProductId);
            private set => _hasRumble = value;
        }

        private bool _hasRumble;

        /// <summary>Whether SDL says a joystick rumbles: its properties'
        /// SDL_PROP_JOYSTICK_CAP_RUMBLE_BOOLEAN. A test stands its own
        /// answer in.</summary>
        internal static Func<IntPtr, bool> RumbleCapabilityReader = ReadRumbleCapability;

        private static bool ReadRumbleCapability(IntPtr joystick)
        {
            uint props = SDL_GetJoystickProperties(joystick);
            return props != 0 && SDL_GetBooleanProperty(props, SDL_PROP_JOYSTICK_CAP_RUMBLE_BOOLEAN, false);
        }

        /// <summary>How long a joystick without rumble waits before SDL is
        /// asked again whether it has it.</summary>
        internal const long RumbleCapabilityRereadMs = 5000;

        private long _lastRumbleCapabilityReadTick;

        /// <summary>Raised on the poll thread when a joystick gains its rumble
        /// capability after the open, so the Devices row and the controller
        /// page's tabs read it again.</summary>
        public static event Action<SdlDeviceWrapper> RumbleFoundAfterOpen;

        /// <summary>Takes a rumble capability SDL found after the open. SDL
        /// sets the property on a joystick that is already open: the fork's
        /// Bluetooth Switch 2 driver when a recovery finds the vibration
        /// characteristic the connect could not, as when the link dropped
        /// during the setup (BLE_FinishRestore,
        /// SDL_ble_switch2joystick.c:2464-2485), and the HID drivers through
        /// HIDAPI_UpdateDeviceProperties (SDL_hidapijoystick.c:1076-1090),
        /// as the PS5 driver does when enhanced mode becomes available
        /// (SDL_hidapi_ps5.c:850-886 at 50bbb8d7b4). The open read the property once, so
        /// a pad SDL rumbles that got the capability late had none in
        /// PadForge until it was opened again. A joystick without rumble is
        /// asked again every <see cref="RumbleCapabilityRereadMs"/>. A
        /// capability already found is kept. True when this call found it.</summary>
        internal bool TakeLateRumbleCapability(long now)
        {
            if (_hasRumble || Joystick == IntPtr.Zero) return false;
            if (now - _lastRumbleCapabilityReadTick < RumbleCapabilityRereadMs) return false;
            _lastRumbleCapabilityReadTick = now;
            if (!RumbleCapabilityReader(Joystick)) return false;
            _hasRumble = true;
            SdlDiagLog.WriteLine($"Rumble found after the open: vid={VendorId:X4} pid={ProductId:X4}");
            RumbleFoundAfterOpen?.Invoke(this);
            return true;
        }

        /// <summary>Whether the device exposes per-trigger ("impulse") rumble motors
        /// (Xbox One / Elite / Series).</summary>
        public bool HasRumbleTriggers { get; private set; }

        /// <summary>SDL haptic device handle. Non-zero when haptic FFB is available (and rumble is not).</summary>
        public IntPtr Haptic { get; private set; } = IntPtr.Zero;

        /// <summary>Haptic handle exposed via ISdlInputDevice interface.</summary>
        public IntPtr HapticHandle => Haptic;

        /// <summary>Bitmask of supported haptic features (SDL_HAPTIC_* flags).</summary>
        public uint HapticFeatures { get; private set; }

        /// <summary>Number of haptic axes (1 for wheels, 2+ for joysticks).</summary>
        public int NumHapticAxes { get; private set; }

        /// <summary>True if the device has a haptic FFB handle open.</summary>
        public bool HasHaptic => Haptic != IntPtr.Zero;

        /// <summary>Best haptic strategy for this device (chosen at open time).</summary>
        public HapticEffectStrategy HapticStrategy { get; private set; } = HapticEffectStrategy.None;

        /// <summary>
        /// Total number of raw joystick buttons as reported by SDL (before gamepad remapping).
        /// For gamepad devices this may be higher than <see cref="NumButtons"/> (11), exposing
        /// extra native buttons like DualSense touchpad click or mic button.
        /// </summary>
        public int RawButtonCount { get; private set; }

        /// <summary>A Wii Remote with an extension, read as a gamepad: its own
        /// buttons are listed and read at
        /// <see cref="WiiRemoteIdentity.OwnButtonsPosition"/>.</summary>
        private bool HasWiiRemoteButtons => GameController != IntPtr.Zero
            && WiiRemoteIdentity.HasOwnButtonsBesideExtension(VendorId, ProductId, RawButtonCount);

        /// <summary>
        /// Raw joystick button indices that are already consumed by the gamepad mapping.
        /// These are excluded from the extra raw button passthrough to avoid double-reporting.
        /// </summary>
        private HashSet<int> _mappedRawButtonIndices;

        /// <summary>The raw inputs of a device read as a gamepad that neither
        /// the mapping nor the raw passthrough carries, or null.</summary>
        private UnmappedRawInputs _unmappedRawInputs;

        /// <summary>
        /// Sparse list of button positions that this device actually exposes.
        /// For SDL3-recognized gamepads: 0-10 always, plus 11-21 only when
        /// <c>SDL_GamepadHasButton</c> reports the corresponding extended
        /// button (Misc1, paddles, Touchpad, Misc2-6) is present, plus any
        /// raw passthrough indices ≥22 that aren't already consumed by the
        /// gamepad mapping, 32-38 for a Wii Remote's own buttons beside its
        /// extension, and the positions of <see cref="UnmappedRawInputs"/>.
        /// For raw joystick devices: 0..NumButtons-1.
        /// Computed once at <see cref="Open"/> time and used by the Devices
        /// preview to avoid showing button slots the device doesn't have.
        /// </summary>
        /// <para>Null until <see cref="Open"/> computes it, because an empty
        /// array now means "this device has no buttons" rather than "nobody
        /// has asked yet".</para>
        public int[] SupportedButtonIndices { get; private set; }

        /// <summary>The axis twin of <see cref="SupportedButtonIndices"/>: the
        /// standard slots this pad physically has (SDL_GamepadHasAxis) plus the
        /// real extras and the positions of <see cref="UnmappedRawInputs"/>.
        /// Shipped to Remote Link consumers via the v7 tail so a
        /// stickless pad never advertises phantom stick axes remotely.</summary>
        public int[] SupportedAxisIndices { get; private set; }

        /// <summary>Native SDL_Gamepad pointer when opened as a Gamepad
        /// (i.e. <see cref="GameController"/> is non-zero).  Returns
        /// IntPtr.Zero for devices opened as raw joysticks only.  Used by
        /// the DualSense passthrough dispatcher.</summary>
        public IntPtr GamepadHandle => GameController;

        private readonly int[] _faceLabels = { -1, -1, -1, -1 };

        /// <summary>The label SDL gives one of this gamepad's face buttons,
        /// SDL_GAMEPAD_BUTTON_SOUTH to NORTH (<c>SDL_GetGamepadButtonLabel</c>),
        /// one of the SDL_GAMEPAD_BUTTON_LABEL_* values. South is A on an Xbox
        /// or a GameCube pad, CROSS on a PlayStation pad and B on a Nintendo
        /// pad. East is X on a GameCube pad and B on an Xbox pad. UNKNOWN for
        /// a device opened as a raw joystick. Each is read once, on the poll
        /// thread or for the list another PC is sent, since a pad's face style
        /// never changes while it is open (SDL_gamepad.c keeps it on the
        /// gamepad). SDL takes its joystick lock for the read, so any thread
        /// may ask.</summary>
        public int FaceButtonLabel(int button)
        {
            if (button < SDL_GAMEPAD_BUTTON_SOUTH || button > SDL_GAMEPAD_BUTTON_NORTH) return SDL_GAMEPAD_BUTTON_LABEL_UNKNOWN;
            if (_faceLabels[button] >= 0) return _faceLabels[button];
            var pad = GameController;
            if (pad == IntPtr.Zero) return SDL_GAMEPAD_BUTTON_LABEL_UNKNOWN;
            try { _faceLabels[button] = SDL_GetGamepadButtonLabel(pad, button); }
            catch (EntryPointNotFoundException) { _faceLabels[button] = SDL_GAMEPAD_BUTTON_LABEL_UNKNOWN; }
            return _faceLabels[button];
        }

        /// <summary>Whether the device has a gyroscope sensor.</summary>
        public bool HasGyro { get; private set; }

        /// <summary>Whether this is a bare Wii Remote whose IR camera PadForge
        /// surfaces as an "IR Pointer" source (issue #146).</summary>
        public bool HasIrCamera { get; private set; }

        /// <summary>Whether this is a Wii Balance Board (issue #146).</summary>
        public bool IsBalanceBoard { get; private set; }

        /// <summary>The driver's property with a board's calibration
        /// (SDL_hidapi_wii.c).</summary>
        private const string BalanceCalibrationProperty = "SDL.joystick.wii.balance_board_calibration";

        private string _balanceCalibration;

        /// <summary>A Wii Balance Board's calibration, 48 hex digits. SDL is asked
        /// until the driver has it. A board's never changes, so it is kept from
        /// then on.</summary>
        public string BalanceCalibration
        {
            get
            {
                var joystick = Joystick;
                if (_balanceCalibration == null && IsBalanceBoard && joystick != IntPtr.Zero)
                {
                    uint props = SDL_GetJoystickProperties(joystick);
                    if (props != 0) _balanceCalibration = SDL_GetStringProperty(props, BalanceCalibrationProperty, null);
                }
                return _balanceCalibration;
            }
        }

        /// <summary>Whether this is a standalone right Joy-Con whose NIR camera
        /// PadForge surfaces as an "IR Brightness" cover/proximity source
        /// (issue #151).</summary>
        public bool HasJoyConIr { get; private set; }

        /// <summary>Whether a Ring-Con on this right Joy-Con's rail can drive the
        /// "Ring-Con Squeeze" and "Ring-Con Pull" sources (hifihedgehog/SDL#33
        /// Part 13): the Joy-Con identity above plus the strain axis the fork
        /// adds as axis 7.</summary>
        public bool HasRingCon { get; private set; }

        /// <summary>Whether this is a Namco GunCon 2, 0B9A:016A (hifihedgehog/SDL#33
        /// Part 9). The fork reads it as a joystick whose axes 0 and 1 are the
        /// raw beam counts, which PadForge scales to the screen.</summary>
        public bool IsGunCon2 { get; private set; }

        /// <summary>Whether this is a Logitech WingMan Warrior whose spin dial
        /// the fork reports as ball 0's horizontal motion
        /// (hifihedgehog/SDL#33 Part 5). The dial drives the "Mouse Motion X"
        /// source.</summary>
        public bool HasSpinDial { get; private set; }

        /// <summary>Switch 2 magnetometer stream (#271 item 5). Raw wire
        /// units on wrapper-local fields rather than CustomInputState, so
        /// the Remote Link codec (whose Block enum is full) is untouched:
        /// the compass fusion consumes them through an App-layer provider.</summary>
        public bool HasSwitch2Magnetometer { get; private set; }
        public float Switch2MagX { get; private set; }
        public float Switch2MagY { get; private set; }
        public float Switch2MagZ { get; private set; }
        /// <summary>False until the first nonzero sample: the stream is
        /// inactive before the sensor warms up (the mouse reader's
        /// all-zero idiom), and a zero triple must not feed the compass.</summary>
        public bool Switch2MagActive { get; private set; }

        /// <summary>Whether this is a Joy-Con 2 (L or R) whose optical mouse
        /// sensor PadForge surfaces as "Mouse Motion X/Y" sources (issue #154).
        /// True when the fork's BLE Switch 2 driver posts the sensor counters
        /// on joystick axes 6/7 (SDL#8, raw axis count 8).</summary>
        public bool HasJoyCon2Mouse { get; private set; }

        /// <summary>Cycles the motion sensors off and back on. The SDL
        /// fork starts a Wii Remote's IR camera on the enable edge
        /// (SDL_hidapi_wii.c SetJoystickSensorsEnabled, EnableIR), so a
        /// bounce is one more start, and the toggle sets the driver's own
        /// retry delays back to the first (hifihedgehog/SDL#39). Since SDL
        /// 1a5e167f12 neither edge waits on the remote (hifihedgehog/SDL#40),
        /// see <see cref="StepIrCameraCheck"/>. A right Joy-Con's NIR camera
        /// needs no bounce: the fork follows its hint on every update
        /// (SDL_hidapi_switch.c UpdateIR).
        /// Both open paths enable the sensors, so both are cycled.
        /// Gyro/accel streams resume immediately; one bounce costs a few
        /// sensor frames.</summary>
        public void BounceMotionSensors()
        {
            IntPtr gamepad = GameController;
            if (gamepad != IntPtr.Zero)
            {
                if (HasGyro) SDL_SetGamepadSensorEnabled(gamepad, SDL_SENSOR_GYRO, false);
                if (HasAccel) SDL_SetGamepadSensorEnabled(gamepad, SDL_SENSOR_ACCEL, false);
                if (HasGyroAux) SDL_SetGamepadSensorEnabled(gamepad, SDL_SENSOR_GYRO_L, false);
                if (HasAccelAux) SDL_SetGamepadSensorEnabled(gamepad, SDL_SENSOR_ACCEL_L, false);
                if (HasGyro) SDL_SetGamepadSensorEnabled(gamepad, SDL_SENSOR_GYRO, true);
                if (HasAccel) SDL_SetGamepadSensorEnabled(gamepad, SDL_SENSOR_ACCEL, true);
                if (HasGyroAux) SDL_SetGamepadSensorEnabled(gamepad, SDL_SENSOR_GYRO_L, true);
                if (HasAccelAux) SDL_SetGamepadSensorEnabled(gamepad, SDL_SENSOR_ACCEL_L, true);
                return;
            }
            IntPtr joystick = Joystick;
            if (joystick == IntPtr.Zero) return;
            if (HasGyro) SDL_SetJoystickSensorEnabled(joystick, SDL_SENSOR_GYRO, false);
            if (HasAccel) SDL_SetJoystickSensorEnabled(joystick, SDL_SENSOR_ACCEL, false);
            if (HasGyroAux) SDL_SetJoystickSensorEnabled(joystick, SDL_SENSOR_GYRO_L, false);
            if (HasAccelAux) SDL_SetJoystickSensorEnabled(joystick, SDL_SENSOR_ACCEL_L, false);
            if (HasGyro) SDL_SetJoystickSensorEnabled(joystick, SDL_SENSOR_GYRO, true);
            if (HasAccel) SDL_SetJoystickSensorEnabled(joystick, SDL_SENSOR_ACCEL, true);
            if (HasGyroAux) SDL_SetJoystickSensorEnabled(joystick, SDL_SENSOR_GYRO_L, true);
            if (HasAccelAux) SDL_SetJoystickSensorEnabled(joystick, SDL_SENSOR_ACCEL_L, true);
        }

        /// <summary>Whether this device has an NFC reader the SDL fork can
        /// drive (issue #241/#248, SDL#15): the classic Switch right
        /// Joy-Con (PID 0x2007), the Pro Controller (PID 0x2009), and the
        /// combined Joy-Con pair (synthetic PID 0x2008), whose right child
        /// carries the MCU. The reader is only powered when NFC is armed
        /// and the SDL_HINT_JOYSTICK_HIDAPI_SWITCH_NFC hint is set; this
        /// flag just says the hardware can. Read via
        /// SDL_GetGamepadNfcTagUid.</summary>
        public bool HasNfcReader { get; private set; }

        /// <summary>Total raw joystick axis count (before the gamepad layout pins
        /// <see cref="NumAxes"/> to 6). SDL's convention is that device-specific
        /// analog data beyond the six standard gamepad axes rides raw joystick axes
        /// 6+ (e.g. upstream's PS3 driver posts the DualShock 3 pressure buttons on
        /// axes 6-15). Captured at open, mirroring <see cref="RawButtonCount"/>.</summary>
        public int RawAxisCount { get; private set; }

        /// <summary>True when a gamepad-opened device carries raw joystick axes
        /// beyond the standard six that should be surfaced as generic "Axis N"
        /// mapping sources for the user to bind (issue #193). Excludes devices whose
        /// extra axes are already surfaced as dedicated sensor sources (Wii IR
        /// pointer, Joy-Con NIR / mouse): a raw IR-dot coordinate or wrapping mouse
        /// counter is not a usable, settling axis, and those readers already keep it
        /// out of the generic Axis[] array. So this is "expose the extra analog axes,
        /// except the ones already claimed as processed sensor sources".</summary>
        public bool HasExtraGenericAxes { get; private set; }

        /// <summary>Whether the device has an accelerometer sensor.</summary>
        public bool HasAccel { get; private set; }

        /// <summary>Whether the device exposes the auxiliary (left-side)
        /// accelerometer, SDL_SENSOR_ACCEL_L (issue #199): the Nunchuk on a
        /// Nunchuk-attached Wii Remote, the left half of a combined Joy-Con
        /// pair.</summary>
        public bool HasAccelAux { get; private set; }

        /// <summary>Whether the device exposes the auxiliary (left-side)
        /// gyroscope, SDL_SENSOR_GYRO_L (issue #252): the left half of a
        /// combined Joy-Con pair. Only the Switch drivers register it
        /// (SDL_hidapi_switch.c SetEnhancedModeAvailable, and the gen-2
        /// twin), and on a pair the PRIMARY gyro is the right half, so this
        /// is the second physical sensor rather than a duplicate. The Wii
        /// Nunchuk has no gyro, so unlike <see cref="HasAccelAux"/> this
        /// never fires for a Nunchuk.</summary>
        public bool HasGyroAux { get; private set; }

        /// <summary>Whether the device has a touchpad (DS4/DualSense/Steam Deck).</summary>
        public bool HasTouchpad { get; private set; }

        /// <summary>Number of touchpad surfaces SDL reports for this device
        /// (Steam Controller 2026 / Steam Deck = 2; DualSense / DS4 = 1).
        /// Sourced from the per-pad finger-count scratch sized at open time.
        /// Persisted onto UserDevice so the mapping picker keeps both pads
        /// even when the device is offline.</summary>
        public int NumTouchpads => _padFingerCounts?.Length ?? (HasTouchpad ? 1 : 0);

        /// <summary>Per-pad finger counts from SDL_GetNumGamepadTouchpadFingers,
        /// captured at open time. Persisted onto UserDevice so the picker offers
        /// only the fingers each pad actually supports, even when offline.</summary>
        public int[] TouchpadFingerCounts => _padFingerCounts ?? System.Array.Empty<int>();

        /// <summary>Per-channel capsense capability from SDL_GamepadHasCapSense
        /// (fork API, SDL_gamepad.h since 3.6.0), indexed by the
        /// SDL_GAMEPAD_CAPSENSE_* constants (left stick / right stick /
        /// left grip / right grip). Null when no channel exists, so the
        /// per-frame fill and the CustomInputState allocation stay free for
        /// the overwhelmingly common capsense-less device.</summary>
        private bool[] _capSenseChannels;

        /// <summary>The capsense channels this pad has, as a bitmask over the
        /// SDL_GAMEPAD_CAPSENSE_* indices (bit 0 left stick, 1 right stick, 2
        /// left grip, 3 right grip). Persisted onto UserDevice like the
        /// touchpad finger counts, so the pad's own picker group and the
        /// automap offer only the sensors it has, even offline.</summary>
        public int CapSenseChannelMask
        {
            get
            {
                var channels = _capSenseChannels;
                if (channels == null) return 0;
                int mask = 0;
                for (int c = 0; c < channels.Length && c < 31; c++)
                    if (channels[c]) mask |= 1 << c;
                return mask;
            }
        }

        /// <summary>Human-readable device name.</summary>
        public string Name { get; private set; } = string.Empty;

        /// <summary>USB Vendor ID.</summary>
        public ushort VendorId { get; private set; }

        /// <summary>USB Product ID.</summary>
        public ushort ProductId { get; private set; }

        /// <summary>Device file system path (may be empty on some platforms).</summary>
        public string DevicePath { get; private set; } = string.Empty;

        /// <summary>The original SDL identity path, before native-path enrichment.</summary>
        public string SdlDevicePath { get; private set; } = string.Empty;

        /// <summary>SDL joystick type classification.</summary>
        public SDL_JoystickType JoystickType { get; private set; } = SDL_JoystickType.SDL_JOYSTICK_TYPE_UNKNOWN;

        /// <summary>Device serial number (e.g. Bluetooth MAC address). May be empty.</summary>
        public string SerialNumber { get; private set; } = string.Empty;

        /// <summary>Firmware version as SDL reports it, 0 when unknown. SDL's
        /// DualSense, GIP, Xbox One, Switch (Bluetooth) and Flydigi drivers
        /// fill it (hifihedgehog/SDL#42), and its XInput driver does for a pad
        /// GameInput lists (hifihedgehog/SDL#44). It is read at open and again
        /// on the battery's 5 s cadence, since a driver can learn it after
        /// open: the GIP driver from a firmware reply that comes late.</summary>
        public ushort FirmwareVersion { get; private set; }

        /// <summary>The whole firmware version GameInput reports for an XInput
        /// pad, as text ("5.17.3202.0"), from <see cref="XInputFirmwareProperty"/>
        /// (hifihedgehog/SDL#46). <see cref="FirmwareVersion"/> keeps only its
        /// first two parts. Empty when SDL sets none. Read with
        /// <see cref="FirmwareVersion"/>.</summary>
        public string FirmwareText { get; private set; } = string.Empty;

        /// <summary>The fork's joystick property for an XInput pad's GameInput
        /// firmware version, major.minor.build.revision in decimal
        /// (hifihedgehog/SDL#46).</summary>
        internal const string XInputFirmwareProperty = "SDL.joystick.xinput.firmware";

        /// <summary>The property's text when it holds four dot-separated
        /// decimal parts of 0 to 65535 each, the shape of a GameInputVersion.
        /// Anything else reads as empty.</summary>
        internal static string ParseFirmwareText(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 23)
                return string.Empty;
            string[] parts = text.Split('.');
            if (parts.Length != 4)
                return string.Empty;
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.Length > 5)
                    return string.Empty;
                foreach (char c in part)
                    if (c < '0' || c > '9')
                        return string.Empty;
                if (int.Parse(part, System.Globalization.CultureInfo.InvariantCulture) > ushort.MaxValue)
                    return string.Empty;
            }
            return text;
        }

        /// <summary>The properties the SDL PadForge ships sets on an Xbox
        /// Elite's joystick for its paddle route (SDL_xinput_paddle.cpp): the
        /// route's data is available, and why it is not.</summary>
        internal const string PaddleDataAvailableProperty = "SDL.joystick.xinput.paddle.data_available";
        internal const string PaddleErrorProperty = "SDL.joystick.xinput.paddle.error";

        /// <summary>A count the fork's route publishes on every report of a
        /// route that runs (SDL_xinput_paddle.cpp, Report). Its presence
        /// means the route started.</summary>
        internal const string PaddleReceivedProperty = "SDL.joystick.xinput.paddle.received_20";

        /// <summary>The reason SDL gives, in its own words, when the paddle
        /// route of this device did not start, or null while it runs, after
        /// it ran, or when the device has none. Reads the properties at the
        /// call and changes nothing. A route that ran is left out: its data
        /// reads unavailable for a moment at each re-arm while a reason from
        /// before can still be set, and the line would then say "off" for a
        /// route that runs.</summary>
        public string PaddleRouteOffReason()
        {
            var joystick = Joystick;
            if (joystick == IntPtr.Zero) return null;
            uint props = SDL_GetJoystickProperties(joystick);
            if (props == 0) return null;
            // An absent property reads its default, true: no route, no line.
            if (SDL_GetNumberProperty(props, PaddleReceivedProperty, -1) != -1) return null;
            return PaddleReasonOf(SDL_GetBooleanProperty(props, PaddleDataAvailableProperty, true),
                SDL_GetStringProperty(props, PaddleErrorProperty, null));
        }

        /// <summary>The reason to show: SDL's text while it says the route's
        /// data is not available and gives a reason, else null.</summary>
        public static string PaddleReasonOf(bool dataAvailable, string error)
            => dataAvailable || string.IsNullOrWhiteSpace(error) ? null : error.Trim();

        private static string ReadFirmwareText(IntPtr joystick)
        {
            uint props = SDL_GetJoystickProperties(joystick);
            return props != 0
                ? ParseFirmwareText(SDL_GetStringProperty(props, XInputFirmwareProperty, null))
                : string.Empty;
        }

        /// <summary>The product version SDL reports, 0 when unknown: the USB
        /// release number (bcdDevice) over USB, the PnP ID product version over
        /// Bluetooth LE.</summary>
        public ushort ProductVersion { get; private set; }

        /// <summary>SDL joystick GUID string (32 hex chars) used for gamecontrollerdb matching.</summary>
        public string SdlGuid { get; private set; } = string.Empty;

        /// <summary>Which SDL Windows backend produced this joystick, read
        /// from the GUID's driver-signature byte (SDL_CreateJoystickGUID puts
        /// it at data[14], hex chars 28-29 of the GUID string): 'x' XInput,
        /// 'h' HIDAPI, 'g' GameInput (the Xbox One instruments its raw
        /// report path lists by default, SDL_gameinputjoystick.cpp:456),
        /// 'v' a virtual joystick (SDL_virtualjoystick.c, the joysticks
        /// PadForge's own readers attach), and DirectInput leaves it zero.
        /// Any other byte prints as hex.
        /// The name cannot tell a pad's views apart (#395: one Vader 5 Pro
        /// arrives as three or four joysticks, two of them named alike).</summary>
        public string Backend => BackendFromGuid(SdlGuid);

        public static string BackendFromGuid(string sdlGuid)
        {
            if (string.IsNullOrEmpty(sdlGuid) || sdlGuid.Length < 30) return "unknown";
            if (!int.TryParse(sdlGuid.AsSpan(28, 2), System.Globalization.NumberStyles.HexNumber, null, out int sig))
                return "unknown";
            return sig switch
            {
                'x' => "xinput",
                'h' => "hidapi",
                'g' => "gameinput",
                'v' => "virtual",
                0 => "dinput",
                _ => $"0x{sig:X2}",
            };
        }

        /// <summary>
        /// Deterministic instance GUID for this device, derived from VID+PID+Serial
        /// (when serial is available) or device path. Used to match saved settings
        /// to physical devices.
        /// </summary>
        public Guid InstanceGuid { get; private set; } = Guid.Empty;

        /// <summary>The identity this device would have without its serial:
        /// its device path with its vendor and product id, the key of an
        /// entry saved before it reported one. Guid.Empty when it has no
        /// serial, since then <see cref="InstanceGuid"/> is that key already
        /// (#562).</summary>
        public Guid PathInstanceGuid { get; private set; } = Guid.Empty;

        /// <summary>The path identity behind <see cref="PathInstanceGuid"/>:
        /// what <see cref="BuildInstanceGuid"/> gives the path with no serial,
        /// or Guid.Empty for a device with no serial, no path, or an SDL
        /// XInput slot path, which names no device of its own. A Wii Remote
        /// on a Mayflash DolphinBar had no serial until fork 491d46db5d gave
        /// it one from its calibration (hifihedgehog/SDL#47), so its saved
        /// entry is keyed by the bar slot's path, and this finds it the first
        /// time the remote arrives with a serial.</summary>
        public static Guid BuildPathInstanceGuid(string sdlDevicePath, ushort vid, ushort pid, string serial)
        {
            if (string.IsNullOrEmpty(serial) || string.IsNullOrEmpty(sdlDevicePath)
                || sdlDevicePath.StartsWith("XInput#", StringComparison.OrdinalIgnoreCase))
                return Guid.Empty;
            return BuildInstanceGuid(sdlDevicePath, vid, pid, 0);
        }

        /// <summary>Replaces this connection's identity GUID with a
        /// session-scoped one. Called by the device resolver ONLY when the
        /// serial-derived identity collided with a DIFFERENT live device
        /// (two units reporting the identical serial string, a real clone
        /// pad shape, make the same GUID). The wrapper must carry the
        /// minted identity BEFORE UserDevice.LoadFromSdlDevice runs,
        /// because LoadInstance stamps the row's InstanceGuid from the
        /// wrapper and would otherwise clobber the disambiguated row back
        /// onto the colliding key.</summary>
        public void OverrideInstanceGuid(Guid sessionGuid)
        {
            if (sessionGuid != Guid.Empty) InstanceGuid = sessionGuid;
        }

        /// <summary>
        /// Product GUID derived from VID/PID for device identification
        /// and settings matching.
        /// </summary>
        public Guid ProductGuid { get; private set; } = Guid.Empty;

        /// <summary>True if the device was recognized and opened as an SDL Gamepad.</summary>
        public bool IsGameController => GameController != IntPtr.Zero;

        /// <summary>True if the device handle is still valid and attached.</summary>
        public bool IsAttached
        {
            get
            {
                if (Joystick == IntPtr.Zero)
                    return false;
                return SDL_JoystickConnected(Joystick);
            }
        }

        private bool _disposed;

        // ─────────────────────────────────────────────
        //  Open / Close
        // ─────────────────────────────────────────────

        /// <summary>Whether a device opens through SDL's gamepad mapping:
        /// whenever SDL has one, except for a Bliss-Box port that PadForge
        /// reads raw (<see cref="BlissBoxApi.ReadsRaw"/>, #469).</summary>
        public static bool OpensAsGamepad(bool sdlMapsIt, ushort vendorId, ushort productId)
            => sdlMapsIt && !BlissBoxApi.ReadsRaw(vendorId, productId);

        /// <summary>Whether PadForge reads a joystick SDL lists as a joystick
        /// until SDL starts again, whatever SDL maps (#600): a device whose
        /// user's row was removed when SDL had read it as a joystick before.
        /// SDL keeps a mapping once given and has no call that takes one away,
        /// and it starts again with only the rows PadForge gives it then. Null
        /// reads none so.</summary>
        public static Func<uint, bool> ReadsRawThisSession;

        /// <summary>Whether a joystick SDL maps keeps the raw read a saved
        /// assignment was made with: SDL started to map it, through a new row
        /// or a driver that now claims it, and opened as a gamepad its inputs
        /// would come back renumbered. Null keeps none.</summary>
        public static Func<uint, bool> KeepsSavedRawRead;

        /// <summary>Whether this joystick opened raw for
        /// <see cref="KeepsSavedRawRead"/>.</summary>
        public bool KeptSavedRawRead { get; private set; }

        /// <summary>
        /// Opens the SDL device with the given instance ID.
        /// Attempts to open as a Gamepad first (if SDL recognizes it);
        /// falls back to raw Joystick mode. Populates all public properties.
        /// </summary>
        /// <param name="instanceId">SDL instance ID from SDL_GetJoysticks().</param>
        /// <returns>True if the device was opened successfully.</returns>
        public bool Open(uint instanceId)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SdlDeviceWrapper));

            // Close any previously opened device on this wrapper.
            CloseInternal();
            SdlDevicePath = string.Empty;

            // Try Gamepad first for better mapping support. A Bliss-Box port
            // opens raw while Read Bliss-Box Adapters is on (#469), and so
            // does a joystick that keeps the raw read of its saved assignment.
            bool sdlMaps = OpensAsGamepad(SDL_IsGamepad(instanceId),
                SDL_GetJoystickVendorForID(instanceId), SDL_GetJoystickProductForID(instanceId));
            KeptSavedRawRead = sdlMaps && KeepsSavedRawRead?.Invoke(instanceId) == true;
            if (sdlMaps && !KeptSavedRawRead && ReadsRawThisSession?.Invoke(instanceId) != true)
            {
                GameController = SDL_OpenGamepad(instanceId);
                Array.Fill(_faceLabels, -1);
                if (GameController != IntPtr.Zero)
                {
                    Joystick = SDL_GetGamepadJoystick(GameController);
                }
            }

            // Fall back to raw joystick if Gamepad failed or wasn't recognized.
            if (Joystick == IntPtr.Zero)
            {
                GameController = IntPtr.Zero;
                Joystick = SDL_OpenJoystick(instanceId);
            }

            if (Joystick == IntPtr.Zero)
                return false;

            // Populate properties from the opened joystick handle.
            SdlInstanceId = SDL_GetJoystickID(Joystick);
            Name = SDL_GetJoystickName(Joystick);
            VendorId = SDL_GetJoystickVendor(Joystick);
            ProductId = SDL_GetJoystickProduct(Joystick);
            JoystickType = SDL_GetJoystickType(Joystick);
            SdlDevicePath = SDL_GetJoystickPath(Joystick);
            DevicePath = SdlDevicePath;
            SerialNumber = SDL_GetJoystickSerial(Joystick) ?? string.Empty;
            FirmwareVersion = SDL_GetJoystickFirmwareVersion(Joystick);
            FirmwareText = ReadFirmwareText(Joystick);
            ProductVersion = SDL_GetJoystickProductVersion(Joystick);
            SdlGuid = GetJoystickGUIDString(Joystick);

            uint props = SDL_GetJoystickProperties(Joystick);

            // Always capture the raw joystick button/axis counts before any gamepad
            // override pins NumAxes/NumButtons to the standardized layout.
            RawButtonCount = SDL_GetNumJoystickButtons(Joystick);
            RawAxisCount = SDL_GetNumJoystickAxes(Joystick);

            // When opened as a Gamepad, report the standardized layout counts
            // so that GetDeviceObjects() and the UI reflect the remapped layout
            // instead of the raw HID descriptor. This matches GetGamepadState().
            if (GameController != IntPtr.Zero)
            {
                NumAxes = 6;     // LX, LY, LT, RX, RY, RT
                NumButtons = 22; // 22 standardized slots, SDL3 canonical order:
                                 //   0-10  std XInput (A/B/X/Y/LB/RB/Back/Start/LS/RS/Guide)
                                 //   11    Misc1
                                 //   12-15 RPaddle1 / LPaddle1 / RPaddle2 / LPaddle2
                                 //   16    Touchpad click (SDL_GAMEPAD_BUTTON_TOUCHPAD)
                                 //   17-21 Misc2-Misc6
                NumHats = 1;     // D-pad synthesized from gamepad buttons

                // Parse the gamepad mapping to find which raw button indices are
                // already consumed. These will be excluded from the extra raw button
                // passthrough to avoid double-reporting (e.g., DS3 b11→RB, b12→Guide).
                string mapping = GetGamepadMapping(GameController);
                _mappedRawButtonIndices = ParseMappedButtonIndices(mapping);
                _unmappedRawInputs = UnmappedRawInputs.For(VendorId, ProductId, SdlGuid, RawButtonCount, RawAxisCount, mapping);
            }
            else
            {
                NumAxes = SDL_GetNumJoystickAxes(Joystick);
                NumButtons = RawButtonCount;
                NumHats = SDL_GetNumJoystickHats(Joystick);
                _mappedRawButtonIndices = null;
                _unmappedRawInputs = null;
            }

            SupportedButtonIndices = ComputeSupportedButtonIndices();

            // SDL3 may return a raw VID/PID string (e.g., "0x16c0/0x05e1") for devices
            // not in its internal database. Fall back to the Windows HID product string.
            if (IsRawVidPidName(Name))
            {
                string hidName = TryGetHidProductString(DevicePath);
                if (hidName != null)
                    Name = hidName;
            }

            // Check rumble support via properties system (replaces SDL_JoystickHasRumble).
            HasRumble = (props != 0 && SDL_GetBooleanProperty(props, SDL_PROP_JOYSTICK_CAP_RUMBLE_BOOLEAN, false))
                // Hardware fact OR'd in, the way HasRumbleTriggers is for Xbox
                // One+ pads below: a Padix PSX/USB converter (Buffalo BSGC101 /
                // BSGC201) has two motors behind a 9-byte output report that
                // PadForge writes itself (PadixConverterRawHidWriter). SDL only
                // reports rumble for it when Buffalo's DirectInput effect plug-in
                // is installed, and PadForge never drives that plug-in, so the
                // flag must not depend on it. This allocates ForceFeedbackState
                // and shows the Force Feedback group with no vendor package (#440).
                || PadixConverterIdentity.IsPlayStationConverter(VendorId, ProductId);
            // HAPTICDIAG (2026-07-24 rumble regression): ForceFeedbackState
            // .SetDeviceForces drops every rumble when HasRumble and
            // HasHaptic are both false, silently. That gate was invisible,
            // so log the capability once per open.
            if (VendorId == 0x057E)
                SdlDiagLog.WriteLine(
                    $"HAPTICDIAG caps vid=057E pid={ProductId:X4} hasRumble={HasRumble} props={props != 0}");
            // Trigger rumble: SDL property OR'd with a hardware fact —
            // every Microsoft Xbox One+ controller has impulse-trigger
            // motors regardless of what SDL's current backend reports.
            // PadForge writes those triggers via XboxImpulseHidWriter
            // (raw HID) so we don't depend on SDL to expose the
            // capability. The Impulse Triggers group is gated on HasRumbleTriggers,
            // so this also unblocks the group whenever the controller is
            // connected.
            HasRumbleTriggers =
                (props != 0 && SDL_GetBooleanProperty(props, SDL_PROP_JOYSTICK_CAP_TRIGGER_RUMBLE_BOOLEAN, false))
                || XboxControllerIdentity.IsImpulseTriggerDevice(VendorId, ProductId);

            // Detect and enable motion sensors (gyro / accelerometer).
            if (GameController != IntPtr.Zero)
            {
                HasGyro = SDL_GamepadHasSensor(GameController, SDL_SENSOR_GYRO);
                HasAccel = SDL_GamepadHasSensor(GameController, SDL_SENSOR_ACCEL);
                if (HasGyro) SDL_SetGamepadSensorEnabled(GameController, SDL_SENSOR_GYRO, true);
                if (HasAccel) SDL_SetGamepadSensorEnabled(GameController, SDL_SENSOR_ACCEL, true);

                // Auxiliary (left-side) accelerometer (issue #199): the Wii
                // Nunchuk on a Nunchuk-attached remote, or the left half of a
                // combined Joy-Con pair. Upstream SDL has delivered it as
                // SDL_SENSOR_ACCEL_L since 2022 (SDL_hidapi_wii.c registers it
                // alongside the remote-body accel; SDL_hidapi_switch.c on the
                // pair's left child); PadForge simply never read it.
                HasAccelAux = SDL_GamepadHasSensor(GameController, SDL_SENSOR_ACCEL_L);
                if (HasAccelAux) SDL_SetGamepadSensorEnabled(GameController, SDL_SENSOR_ACCEL_L, true);
                // Auxiliary (left-side) gyroscope (issue #252): the left
                // Joy-Con of a combined pair. Registered only by the Switch
                // drivers; probing is the state-driven test, so no PID gate.
                HasGyroAux = SDL_GamepadHasSensor(GameController, SDL_SENSOR_GYRO_L);
                if (HasGyroAux) SDL_SetGamepadSensorEnabled(GameController, SDL_SENSOR_GYRO_L, true);

                // Capacitive touch channels (fork API): stick-top touch on
                // Steam Controller-family devices, grip capsense on the SC
                // 2026. Probe once at open; only allocate the per-channel
                // capability map when at least one channel exists.
                for (int c = 0; c < SDL_GAMEPAD_CAPSENSE_COUNT; c++)
                {
                    if (SDL_GamepadHasCapSense(GameController, c))
                    {
                        _capSenseChannels ??= new bool[SDL_GAMEPAD_CAPSENSE_COUNT];
                        _capSenseChannels[c] = true;
                    }
                }

                int numPads = SDL_GetNumGamepadTouchpads(GameController);
                HasTouchpad = numPads > 0;
                if (HasTouchpad)
                {
                    // Per-pad scratch for contact-ID synthesis. SDL3 doesn't
                    // expose HID contact IDs via SDL_GetGamepadTouchpadFinger,
                    // so we synthesize them: a per-pad monotonic counter
                    // increments each time a finger slot transitions from
                    // up to down. The currently-assigned ID for each slot
                    // is held across polling ticks and copied into each
                    // reset, reused state buffer.
                    _padFingerCounts = new int[numPads];
                    _padContactIdNext = new int[numPads];
                    _padCurrentContactIds = new int[numPads][];
                    for (int p = 0; p < numPads; p++)
                    {
                        int nf = SDL_GetNumGamepadTouchpadFingers(GameController, p);
                        if (nf <= 0) nf = 1;
                        _padFingerCounts[p] = nf;
                        _padCurrentContactIds[p] = new int[nf];
                        for (int f = 0; f < nf; f++) _padCurrentContactIds[p][f] = -1;
                    }
                    // An SInput pad's second touchpad click is not always Misc 2
                    // (#584): SDL's mapping puts it after the pad's misc buttons
                    // and a dual-stage trigger's two clicks, so it is read where
                    // that mapping binds it.
                    if (numPads >= 2 && SInputControllerIdentity.IsSInput(VendorId, ProductId))
                        _secondPadClickPosition = SInputSecondTouchpadClickPosition(GetGamepadMapping(GameController));
                }
            }
            else
            {
                // A device SDL opens as a joystick only, with no gamepad
                // mapping, can carry motion too: the Myo's IMU, the Rift
                // DK1's and the Windows Mixed Reality controllers'
                // (hifihedgehog/SDL#33 Parts 7 and 12). The joystick calls
                // reach the sensors the gamepad calls above wrap.
                HasGyro = SDL_JoystickHasSensor(Joystick, SDL_SENSOR_GYRO);
                HasAccel = SDL_JoystickHasSensor(Joystick, SDL_SENSOR_ACCEL);
                HasAccelAux = SDL_JoystickHasSensor(Joystick, SDL_SENSOR_ACCEL_L);
                HasGyroAux = SDL_JoystickHasSensor(Joystick, SDL_SENSOR_GYRO_L);
                if (HasGyro) SDL_SetJoystickSensorEnabled(Joystick, SDL_SENSOR_GYRO, true);
                if (HasAccel) SDL_SetJoystickSensorEnabled(Joystick, SDL_SENSOR_ACCEL, true);
                if (HasAccelAux) SDL_SetJoystickSensorEnabled(Joystick, SDL_SENSOR_ACCEL_L, true);
                if (HasGyroAux) SDL_SetJoystickSensorEnabled(Joystick, SDL_SENSOR_GYRO_L, true);
            }

            // Wii Remote IR camera + Wii Balance Board (issue #146). Both are
            // Nintendo VID 0x057E, and the board enumerates as a Wii Remote
            // (PID 0x0306), so the board is told apart by its SDL name. Enabling the
            // accel sensor above also powers the IR camera in the SDL hidapi_wii
            // driver, which posts the two IR dots on dedicated joystick axes 6-9
            // (SDL#6 follow-up commit 9bc667a642), working for a bare remote AND for
            // one with a Nunchuk or Classic Controller (report 0x37, Basic IR).
            bool isWiiVendor = VendorId == 0x057E;
            IsBalanceBoard = isWiiVendor && !string.IsNullOrEmpty(Name)
                && Name.IndexOf("Balance Board", StringComparison.OrdinalIgnoreCase) >= 0;
            // A camera-capable Wii Remote is a configuration the driver gives the
            // four extra IR axes (raw joystick axis count 10): the bare remote, or
            // the remote with a Nunchuk or Classic Controller. Wii U Pro and Balance
            // Board stay at 6 axes. A decoded extension spends axes 6 and up on its
            // own controls, and the drum kit reports 13 axes with its pads' hit
            // velocities on 6-11, so the count alone would read those as IR dots
            // and hide them from the generic axes (WiiRemoteIdentity). Reading the
            // raw joystick axis count (not NumAxes, which is pinned to 6 for a
            // gamepad-opened device) confirms the DLL posts the IR axes.
            HasIrCamera = WiiRemoteIdentity.CarriesIrCamera(VendorId, Name) && !IsBalanceBoard
                && Joystick != IntPtr.Zero && SDL_GetNumJoystickAxes(Joystick) >= 10;

            // Right Joy-Con NIR camera (issue #151). The SDL fork's hidapi_switch
            // gives a STANDALONE right Joy-Con (VID 0x057E PID 0x2007, not a
            // combined pair) one extra joystick axis beyond the six gamepad axes
            // (raw axis count 7, SDL#7 commit 10f9d8a3f0) and posts the MCU's
            // average-intensity byte there once the camera powers (hint + sensors
            // enabled). Same detection idiom as the Wii IR axes above: the raw
            // joystick axis count is the stable signal the SDL contract defines.
            // PID 0x2007 = standalone right Joy-Con; 0x2008 = combined gen-1
            // pair, whose right half runs the same camera machine and posts
            // on the shared joystick's axis 6 since SDL#26 (#275). The
            // naxes >= 7 contract keeps a pre-#26 DLL and the gen-2 pair
            // (PID 0x2068, mouse sensor, 6 axes) excluded either way, and
            // this gate doubles as the HasExtraGenericAxes exclusion below,
            // so without it a pair's IR axis would leak into the generic
            // "Axis 7" source and poison the input-activity detectors.
            HasJoyConIr = VendorId == 0x057E
                && (ProductId == 0x2007 || ProductId == 0x2008)
                && Joystick != IntPtr.Zero && SDL_GetNumJoystickAxes(Joystick) >= 7;

            // Ring-Con strain (hifihedgehog/SDL#33 Part 13): the fork gives
            // every right Joy-Con, alone or as the right half of a gen-1
            // pair, an eighth axis for it (SDL_RingCon_AxisCount), so a DLL
            // without the Ring-Con leaves the source unoffered.
            HasRingCon = HasJoyConIr && RawAxisCount >= 8;

            // GunCon 2 (hifihedgehog/SDL#33 Part 9): X and Y on axes 0 and 1.
            // The EMS LCD TopGun shares the ID and, when SDL reads it, the
            // same layout (docs/README-guncon.md).
            IsGunCon2 = VendorId == 0x0B9A && ProductId == 0x016A
                && Joystick != IntPtr.Zero && RawAxisCount >= 2;

            UpdateSpinDialCapability(Joystick != IntPtr.Zero ? SDL_GetNumJoystickBalls(Joystick) : 0);

            // Joy-Con 2 optical mouse sensor (issue #154). The fork's BLE Switch 2
            // driver posts the sensor's absolute 16-bit counters on joystick axes
            // 6/7 for a Joy-Con 2 L (PID 0x2067) or R (PID 0x2066) when its mouse
            // hint is set (SDL#8, raw axis count 8). Same raw-naxes contract idiom
            // as the Wii IR axes and the Joy-Con NIR scalar above.
            // Switch 2 magnetometer (#271 item 5, SDL#25 fork b3202619ce).
            // The BLE driver posts the raw int16 sample on the three axes
            // AFTER whichever mouse axes exist; the raw axis count is the
            // availability contract (6 neither, 8 mouse, 9 magnetometer,
            // 11 both, SDL_ble_switch2joystick.c BLE_PostMagnetometerAxes).
            // Joy-Con 2 decode paths only; the Pro 2 decoder is not wired
            // (fork's own scope note), and BLE devices never combine, so
            // the PIDs are the two singles.
            UpdateSwitch2AxisCapabilities();

            // NFC reader (issue #241/#248, SDL#15). The NFC/IR MCU lives on
            // the classic Switch right Joy-Con (PID 0x2007) and Pro
            // Controller (PID 0x2009). The combined pair (synthetic PID
            // 0x2008, SDL_hidapijoystick.c:1306) contains a right Joy-Con,
            // and SDL propagates the combined joystick to every child
            // (SDL_hidapijoystick.c:989-992), so the right child posts the
            // tag UID onto the pair's joystick exactly like its GYRO_R.
            // Gated on GameController != 0 because the tag getter is a
            // gamepad-layer call. Switch 2 controllers are excluded: no
            // reference reads their NFC on PC and there is no working code
            // over any transport (verified 2026-07-24), so PadForge offers
            // no NFC affordance the fork cannot back.
            HasNfcReader = VendorId == 0x057E
                && (ProductId == 0x2007 || ProductId == 0x2008 || ProductId == 0x2009)
                && GameController != IntPtr.Zero;

            // Generic extra joystick axes (issue #193). A gamepad-opened device may
            // report raw joystick axes beyond the standard six that carry ordinary
            // analog inputs. Upstream SDL's own PS3 driver does exactly this: it
            // posts the DualShock 3's 10 button-pressure values on axes 6-15. A DS3
            // in DsHidMini SDF mode reaches us the same way. Surface those as generic
            // "Axis N" sources for the user to map. Exclude the sensor-camera devices
            // detected above: their extra axes are IR-dot / mouse-counter / brightness
            // data with their own dedicated sources, not usable raw axes, and a
            // never-settling sensor value in the generic Axis[] array would poison
            // the input-activity detectors (recorder / sticky-shift / idle).
            UpdateExtraAxisCapabilities();

            // AFTER HasExtraGenericAxes, never before: the axis list's upper
            // bound IS that flag, so computing it earlier silently truncated
            // every pad to the standardized six. A DualShock 3 lost all ten of
            // its button-pressure axes that way. Harmless while the list only
            // shipped to Remote Link consumers, load-bearing the moment the
            // preview, the mapping picker and CapAxeCount started reading it.
            SupportedAxisIndices = ComputeSupportedAxisIndices();

            // Always try the haptic API for force feedback devices (joysticks,
            // wheels, etc.). Some report HasRumble=true via SDL properties but
            // only actually work through the haptic effect system. The routing
            // in ForceFeedbackState prefers HasHaptic when available.
            OpenHaptic();

            // Build stable GUIDs for settings matching.
            ProductGuid = BuildProductGuid(VendorId, ProductId);
            InstanceGuid = BuildInstanceGuid(SdlDevicePath, VendorId, ProductId, instanceId, SerialNumber, SdlGuid);
            PathInstanceGuid = BuildPathInstanceGuid(SdlDevicePath, VendorId, ProductId, SerialNumber);

            // Some bridged devices (the DS3 over BthPS3 / WinUSB) expose no SDL path
            // because they are virtual joysticks, but they DO connect over a real
            // interface. Surface that path for display + transport classification AFTER
            // the identity is fixed above, so the differing per-transport paths never
            // reach BuildInstanceGuid (the identity stays on the stable SDL GUID).
            if (string.IsNullOrEmpty(DevicePath))
            {
                var extPath = ExternalDevicePathProvider?.Invoke(SdlInstanceId);
                if (!string.IsNullOrEmpty(extPath)) DevicePath = extPath;
            }

            return true;
        }

        /// <summary>
        /// Internal close that releases SDL handles without setting _disposed.
        /// Haptic must be closed before the joystick it was opened from.
        /// </summary>
        private void CloseInternal()
        {
            // Close haptic first — it depends on the joystick handle.
            if (Haptic != IntPtr.Zero)
            {
                SDL_CloseHaptic(Haptic);
                Haptic = IntPtr.Zero;
                HapticFeatures = 0;
                HapticStrategy = HapticEffectStrategy.None;
            }

            if (GameController != IntPtr.Zero)
            {
                SDL_CloseGamepad(GameController);
                GameController = IntPtr.Zero;
                Array.Fill(_faceLabels, -1);
                // CloseGamepad also closes the underlying joystick.
                Joystick = IntPtr.Zero;
            }
            else if (Joystick != IntPtr.Zero)
            {
                SDL_CloseJoystick(Joystick);
                Joystick = IntPtr.Zero;
            }

            // A closed joystick holds no rumble, so a reopen starts with
            // nothing to renew.
            lock (_rumbleSync)
            {
                _heldRumble = default;
                _heldTriggerRumble = default;
                _rumbleWriter = null;
            }

            // Reset NFC pulse/edge state so a wrapper that is closed and
            // reopened (Open supports this) cannot inherit a stale press or
            // suppress the first equal UID from the prior connection.
            // Harmless when the app reconnect path makes a fresh
            // wrapper instead.
            _nfcPrevUid = null;
            if (_nfcPulseUntil != null) Array.Clear(_nfcPulseUntil, 0, _nfcPulseUntil.Length);

            // The IR camera check and the accelerometer seed it reads belong
            // to the connection: a reopened remote's camera starts again.
            _irCheckStarted = false;
            _irReportSeen = false;
            _irCheckGaveUp = false;
            _irBounces = 0;
            _irAccelSeeded = false;

            // Same reason, wider scope: every capability flag and probe
            // result below is stamped by Open from the handle it just got.
            // A reopen that lands on a device without gyro, a touchpad, or
            // the extended buttons would otherwise keep the previous
            // connection's answers, and the read paths gate on exactly these.
            HasGyro = false;
            HasAccel = false;
            HasGyroAux = false;
            HasAccelAux = false;
            HasTouchpad = false;
            _padFingerCounts = null;
            _secondPadClickPosition = -1;
            _capSenseChannels = null;
            _extButtonPresent = null;
            _balanceCalibration = null;

            SdlInstanceId = 0;
        }

        /// <summary>
        /// Attempts to open the SDL haptic subsystem from the current joystick handle.
        /// Queries supported features and picks the best effect strategy:
        /// LeftRight > Sine > Constant.
        /// </summary>
        private void OpenHaptic()
        {
            if (Joystick == IntPtr.Zero)
                return;

            // Every exit below logs one HAPTICDIAG line. The #282 support
            // thread promised the wheel's three deciding facts (PID, haptic
            // axis count, spring support) would surface from inside PadForge,
            // and this is the only place all three are in hand. The early
            // exits matter as much as success: each was previously silent,
            // and a wheel that dies in one of them is indistinguishable in
            // the ring from a wheel that never opened at all.
            IntPtr h = SDL_OpenHapticFromJoystick(Joystick);
            if (h == IntPtr.Zero)
            {
                // NOT a failure, and it must not be worded as one. Most
                // gamepads expose no SDL haptic interface at all: a
                // DualSense rumbles through the Sony sole-writer path and
                // never touches this subsystem, so every Sony pad reached
                // here on every run. Saying FAILED put two error-class
                // lines into every diagnostics harvest and made the
                // zero-error acceptance bar unmeetable by construction.
                // The line still prints, because #282 needs the VID:PID
                // of a wheel that dies here, but it now says what it
                // means: this device has no haptic interface to open.
                SdlDiagLog.WriteLine($"HAPTICDIAG open {VendorId:X4}:{ProductId:X4} none (device exposes no SDL haptic interface)");
                return;
            }

            uint features = SDL_GetHapticFeatures(h);

            if (features == 0)
            {
                SdlDiagLog.WriteLine($"HAPTICDIAG open {VendorId:X4}:{ProductId:X4} zero feature mask, closing");
                SDL_CloseHaptic(h);
                return;
            }

            // For devices that already have simple rumble (gamepads), skip haptic
            // unless they lack LeftRight support — simple rumble via SDL_RumbleJoystick
            // is more reliable for gamepads.
            if (HasRumble && (features & SDL_HAPTIC_LEFTRIGHT) != 0)
            {
                // Gamepad with LeftRight haptic — simple rumble works fine, skip haptic.
                SdlDiagLog.WriteLine($"HAPTICDIAG open {VendorId:X4}:{ProductId:X4} skipped (gamepad LeftRight rumble path), features=0x{features:X}");
                SDL_CloseHaptic(h);
                return;
            }

            Haptic = h;
            HapticFeatures = features;
            NumHapticAxes = SDL_GetNumHapticAxes(h);
            SdlDiagLog.WriteLine(
                $"HAPTICDIAG open {VendorId:X4}:{ProductId:X4} axes={NumHapticAxes}"
                + $" features=0x{features:X} spring={((features & SDL_HAPTIC_SPRING) != 0 ? 1 : 0)}"
                + $" constant={((features & SDL_HAPTIC_CONSTANT) != 0 ? 1 : 0)}");

            // Pick the best strategy for translating dual-motor rumble into haptic effects.
            if ((features & SDL_HAPTIC_LEFTRIGHT) != 0)
                HapticStrategy = HapticEffectStrategy.LeftRight;
            else if ((features & SDL_HAPTIC_SINE) != 0)
                HapticStrategy = HapticEffectStrategy.Sine;
            else if ((features & SDL_HAPTIC_CONSTANT) != 0)
                HapticStrategy = HapticEffectStrategy.Constant;
            else
            {
                // Device has haptic support but no usable effect types.
                SdlDiagLog.WriteLine($"HAPTICDIAG open {VendorId:X4}:{ProductId:X4} no usable effect type in 0x{features:X}, closing");
                SDL_CloseHaptic(h);
                Haptic = IntPtr.Zero;
                HapticFeatures = 0;
                return;
            }


            // Set gain to maximum if the device supports it.
            if ((features & SDL_HAPTIC_GAIN) != 0)
                SDL_SetHapticGain(h, 100);
        }

        // ─────────────────────────────────────────────
        //  State reading
        // ─────────────────────────────────────────────

        /// <summary>
        /// Reads the current input state of the device and returns it as a
        /// <see cref="CustomInputState"/>. Call <see cref="SDL_UpdateJoysticks"/>
        /// before calling this method (typically once per frame for all devices).
        ///
        /// SDL axes are signed (-32768 to 32767). This method converts them to
        /// unsigned (0 to 65535) by subtracting <see cref="short.MinValue"/>,
        /// matching the convention used by the mapping pipeline.
        ///
        /// SDL hats are bitmasks. This method converts them to centidegrees
        /// (-1 for centered), matching the DirectInput POV convention.
        /// </summary>
        /// <returns>A new <see cref="CustomInputState"/> snapshot, or null if the device is not attached.</returns>
        public CustomInputState GetCurrentState(bool forceRaw = false)
        {
            if (Joystick == IntPtr.Zero)
                return null;

            // A physically detached handle still "reads" — SDL returns signed 0
            // for every axis, which the unsigned conversion turns into 32768
            // (center). For a wheel pedal mapped as an inverted trigger that
            // center becomes 65535-32768 = 32767 (~50% engaged) during the
            // disconnect-debounce window, and Step 3 stamps it into the slot
            // output. Detachment is permanent for this handle (a replug gets a
            // new SDL instance), so refuse the read; Step 2 treats null as a
            // failed read and marks the device offline, keeping the last GOOD
            // input state. A device read through the gamepad API takes its
            // whole read in one SDL call (hifihedgehog/SDL#58), the connection
            // included, before any pooled state is touched.
            bool gamepadRead = !forceRaw && GameController != IntPtr.Zero;
            SDL_GamepadSnapshot snapshot = default;
            if (gamepadRead)
            {
                if (!SDL_GetGamepadSnapshot(GameController, out snapshot) || snapshot.connected == 0)
                    return null;
            }
            else if (!SDL_JoystickConnected(Joystick))
            {
                return null;
            }

            // When the device is opened as a Gamepad, use the gamepad API to read
            // through SDL's built-in mapping layer (gamecontrollerdb). This remaps
            // DualSense, DualShock, Switch Pro, etc. to the standardized Xbox layout
            // so the same auto-mapping works for all recognized controllers.
            // ForceRaw bypasses this for devices whose SDL mapping is wrong
            // (e.g., DsHidMini DS3 in SDF mode).
            CustomInputState state = gamepadRead
                ? GetGamepadState(in snapshot)
                : GetJoystickState();

            // Wii Remote IR pointer rides dedicated raw joystick axes 6-9 (SDL#6
            // follow-up 9bc667a642), which the gamepad mapping does not surface, so
            // it is read joystick-direct here regardless of which path built the state.
            if (HasIrCamera && state != null)
                ReadIrPointer(state);

            // Right Joy-Con NIR camera scalar rides dedicated joystick axis 6
            // (SDL#7), also outside the gamepad mapping, so it is read
            // joystick-direct the same way.
            if (HasJoyConIr && state != null)
                ReadJoyConIr(state);

            // Ring-Con strain rides joystick axis 7, outside the gamepad
            // mapping as well.
            if (HasRingCon && state != null)
                ReadRingCon(state);

            // GunCon 2 beam counts, scaled to the screen over the raw axes
            // they arrived on, by this gun's calibration. The trigger is
            // button 0 (docs/README-guncon.md in the fork).
            if (IsGunCon2 && state != null)
            {
                short gunX = SDL_GetJoystickAxis(Joystick, 0);
                short gunY = SDL_GetJoystickAxis(Joystick, 1);
                RecordGunCon2Trigger(gunX, gunY, state.Buttons[0]);
                ApplyGunCon2(state, gunX, gunY, GunCon2Calibration);
            }

            // Joy-Con 2 optical mouse counters ride dedicated joystick axes 6/7
            // (SDL#8), read joystick-direct the same way.
            if (HasJoyCon2Mouse && state != null)
                ReadJoyCon2Mouse(state);

            // WingMan Warrior spin dial, the same lane.
            if (HasSpinDial && state != null)
                ReadSpinDial(state);

            // Switch 2 magnetometer (#271 item 5): raw int16 sample on the
            // three axes after the mouse pair, read joystick-direct into
            // the wrapper-local fields (never CustomInputState, see the
            // property comment).
            if (HasSwitch2Magnetometer)
                ReadSwitch2Magnetometer();

            // NFC tag reader (issue #241). Read gamepad-layer, gated on the
            // arming provider so the MCU stays off (and this stays a no-op)
            // until a slot arms an NFC trigger.
            if (HasNfcReader && state != null)
                ReadNfcTag(state);

            // Voice phrases (issue #317): a microphone-bearing pad carries its
            // registered phrases as extra named buttons on ITSELF, the same way
            // the NFC read above rides the real device. The app layer wires the
            // augment when voice macros exist; until then a read pays one null
            // check.
            if (state != null)
                ExternalVoiceAugment?.Invoke(InstanceGuid, state);

            // Firmware, on the battery's 5 s cadence and on both read paths:
            // a driver can publish it after open, so the value read at open
            // is read again.
            long now = System.Environment.TickCount64;
            if (now - _lastFirmwareReadTick > 5000)
            {
                _lastFirmwareReadTick = now;
                FirmwareVersion = SDL_GetJoystickFirmwareVersion(Joystick);
                FirmwareText = ReadFirmwareText(Joystick);
            }

            // Rumble, for the same reason and on both read paths: a driver
            // can find it after the open.
            TakeLateRumbleCapability(now);

            return state;
        }

        /// <summary>App-layer hook that stamps pulsing voice-phrase buttons
        /// into a mic-bearing pad's state (issue #317). Static so the engine
        /// carries no reference to the app's recognition service.</summary>
        public static Action<Guid, CustomInputState> ExternalVoiceAugment;

        // ─── NFC tag reader (issue #241, SDL#15) ───
        // The Engine wrapper cannot see the App-side NfcTagRegistry, so the
        // App wires these providers at startup (the SourceCoercion provider
        // idiom). All null until wired, which keeps the Engine standalone.

        /// <summary>True when any slot has armed an NFC trigger, so the MCU
        /// should be powered and the tag getter polled. App-wired.</summary>
        public static Func<bool> NfcArmedProvider;
        /// <summary>Resolves a tag UID to its stable NfcTagRegistry button
        /// (0 = registered nowhere / use Any only, &gt;0 = that tag's button,
        /// -1 = unregistered). App-wired to NfcTagRegistry.ButtonForUid.</summary>
        public static Func<string, int> NfcTagButtonResolver;
        /// <summary>Highest registry button in use, so the NfcTag array spans
        /// every registered tag. App-wired to NfcTagRegistry.MaxButtonInUse.</summary>
        public static Func<int> NfcTagSpanProvider;
        /// <summary>Raised (rising edge only) when a controller reads a tag,
        /// so the registration flow can capture a controller-sourced UID the
        /// same way it captures a PC/SC reader's. App-wired.</summary>
        public static Action<string> NfcTagDetectedForRegistration;

        /// <summary>Tag-button hold, mirroring NfcReaderDevice.PulseMs: a
        /// held tag streams present from the getter, so the button stays
        /// pressed while the tag rests and releases this long after removal,
        /// smoothing any single-poll gap into a clean momentary edge.</summary>
        private const int NfcPulseMs = 175;
        private long[] _nfcPulseUntil;
        private string _nfcPrevUid;

        private void ReadNfcTag(CustomInputState state)
        {
            long now = Environment.TickCount64;
            var armed = NfcArmedProvider;
            if (armed == null || !armed())
            {
                // Not armed: FULLY reset the pulse and edge state, not just
                // the output array. A stale deadline left in _nfcPulseUntil
                // would otherwise resurrect a false press when NFC re-arms.
                // The array stays allocated (cleared) so the
                // codec still omits it and consumers read "no NFC".
                _nfcPrevUid = null;
                if (_nfcPulseUntil != null) Array.Clear(_nfcPulseUntil, 0, _nfcPulseUntil.Length);
                if (state.NfcTag != null) Array.Clear(state.NfcTag, 0, state.NfcTag.Length);
                return;
            }

            _nfcPulseUntil ??= new long[CustomInputState.MaxButtons];

            if (SDL_TryGetGamepadNfcTagUid(GameController, out string uid)
                && !string.IsNullOrEmpty(uid))
            {
                // Rising edge for registration, tied to the SAME pulse window
                // as the exposed button: raise only when the tag
                // is different or the Any-tag pulse had lapsed (a real
                // absence, not one dropped poll the fork's own 2 s debounce
                // would bridge). A resting tag never re-raises.
                bool anyPressed = _nfcPulseUntil[0] != 0 && now < _nfcPulseUntil[0];
                if (!anyPressed || !string.Equals(uid, _nfcPrevUid, StringComparison.Ordinal))
                {
                    try { NfcTagDetectedForRegistration?.Invoke(uid); } catch { }
                }
                _nfcPrevUid = uid;
                long until = now + NfcPulseMs;
                _nfcPulseUntil[0] = until; // Any NFC Tag
                int button = NfcTagButtonResolver?.Invoke(uid) ?? -1;
                if (button > 0 && button < _nfcPulseUntil.Length)
                    _nfcPulseUntil[button] = until;
            }
            // A single absent poll does NOT clear _nfcPrevUid: the pulse holds
            // the button through a dropped poll, so the edge tracker holds too.
            // It clears below once the Any pulse actually lapses.

            // Expire deadlines across the WHOLE pulse array (not just the
            // current span), so a span that shrank and later regrew cannot
            // inherit a stale deadline on a reused button.
            for (int b = 0; b < _nfcPulseUntil.Length; b++)
                if (_nfcPulseUntil[b] != 0 && now >= _nfcPulseUntil[b])
                    _nfcPulseUntil[b] = 0;

            // Size the tag array to span every registered button (1 = "Any"
            // plus the highest tag button) and write each button's state.
            int span = 1 + Math.Max(0, NfcTagSpanProvider?.Invoke() ?? 0);
            if (span > CustomInputState.MaxButtons) span = CustomInputState.MaxButtons;
            if (state.NfcTag == null || state.NfcTag.Length != span)
                state.NfcTag = new bool[span];
            for (int b = 0; b < span; b++)
                state.NfcTag[b] = _nfcPulseUntil[b] != 0;

            if (_nfcPulseUntil[0] == 0) _nfcPrevUid = null;
        }

        // Joy-Con 2 optical mouse sensor (issue #154). The fork's BLE Switch 2
        // driver posts the sensor's ABSOLUTE 16-bit X/Y counters on joystick
        // axes 6/7, bit-preserved as Sint16 (SDL#8; report 0x05 bytes 0x10-0x13
        // per switch2_controller_research hid_reports.md, cross-confirmed by
        // joycon2cpp GetRawOpticalMouse, joycon2mouse joycon.py:105-106, and
        // jc2mouse driver.py:71-74). PadForge derives per-poll deltas with
        // 16-bit wraparound, the jc2mouse delta_u16 idiom (driver.py:174-176):
        // the counter wraps at 0x10000, so the signed 16-bit difference is the
        // true motion for any delta under half the counter range. The first
        // read only primes the previous value (joycon2mouse's None guard), so
        // connect never emits a spurious jump from counter 0.
        // Poll-thread only: the poll loop is the sole GetCurrentState caller
        // (Remote Link ships the poll snapshot instead of reading the wrapper,
        // so a second caller can no longer split the motion or tear this
        // baseline pair), which is why these fields need no synchronization.
        private int _jc2MousePrevX, _jc2MousePrevY;
        private bool _jc2MouseHasPrev;

        internal void UpdateSwitch2AxisCapabilities()
        {
            bool supported = VendorId == 0x057E && (ProductId == 0x2066 || ProductId == 0x2067)
                && Joystick != IntPtr.Zero;
            HasJoyCon2Mouse = supported && (RawAxisCount == 8 || RawAxisCount >= 11);
            HasSwitch2Magnetometer = supported && RawAxisCount >= (HasJoyCon2Mouse ? 11 : 9);
        }

        /// <summary>WingMan Warrior spin dial (hifihedgehog/SDL#33 Part 5):
        /// ball 0, which a DLL without the fork's serial driver never
        /// reports.</summary>
        internal void UpdateSpinDialCapability(int ballCount)
        {
            HasSpinDial = SpinDialIdentity.HasSpinDial(Name)
                && Joystick != IntPtr.Zero && ballCount > 0;
        }

        internal void UpdateExtraAxisCapabilities()
        {
            HasExtraGenericAxes = GameController != IntPtr.Zero && RawAxisCount > 6
                && !HasIrCamera && !HasJoyConIr && !HasJoyCon2Mouse && !HasSwitch2Magnetometer;
        }

        internal int Switch2MagnetometerAxisBase => HasJoyCon2Mouse ? 8 : 6;

        /// <summary>Reads the magnetometer axes after the optional mouse pair.
        /// An all-zero triple marks the stream inactive.</summary>
        private void ReadSwitch2Magnetometer()
        {
            int magBase = Switch2MagnetometerAxisBase;
            short mx = SDL_GetJoystickAxis(Joystick, magBase);
            short my = SDL_GetJoystickAxis(Joystick, magBase + 1);
            short mz = SDL_GetJoystickAxis(Joystick, magBase + 2);
            if (mx == 0 && my == 0 && mz == 0)
            {
                Switch2MagActive = false;
                return; // fields keep their last sample; Active gates use
            }
            Switch2MagX = mx;
            Switch2MagY = my;
            Switch2MagZ = mz;
            Switch2MagActive = true;
        }

        private void ReadJoyCon2Mouse(CustomInputState state)
        {
            ushort curX = (ushort)SDL_GetJoystickAxis(Joystick, 6);
            ushort curY = (ushort)SDL_GetJoystickAxis(Joystick, 7);
            // All-zero counters = optical stream not active yet (jc2mouse's
            // _optical_active idiom, driver.py:594-595; ReadIrPointer carries
            // the same all-zero guard). Without this, the one-time priming
            // poll can capture (0,0) during the sensor's warm-up window and
            // the first real absolute counter then emits a spurious
            // one-frame jump of up to half the counter range. Re-priming on
            // every all-zero read keeps the baseline aligned with the first
            // ACTIVE report (jc2mouse resets its baselines on mouse-mode
            // entry for the same reason, driver.py:2501-2502). A live
            // counter pair crossing exactly (0,0) mid-stream costs one
            // dropped motion frame, not a jump.
            if (curX == 0 && curY == 0)
            {
                _jc2MouseHasPrev = false;
                return; // state fields stay 0 while the stream is inactive
            }
            if (!_jc2MouseHasPrev)
            {
                _jc2MousePrevX = curX;
                _jc2MousePrevY = curY;
                _jc2MouseHasPrev = true;
                return; // state fields stay 0 for the priming poll
            }
            state.JoyCon2MouseDX = (short)(curX - _jc2MousePrevX);
            state.JoyCon2MouseDY = (short)(curY - _jc2MousePrevY);
            _jc2MousePrevX = curX;
            _jc2MousePrevY = curY;
        }

        // The WingMan Warrior's dial is relative: each packet carries the
        // counts turned since the last one, -256 to 255 (Linux warrior.c
        // reports them as REL_DIAL). The fork posts them as ball 0's
        // horizontal motion (SDL_serial_warrior_proto.c), SDL sums the
        // motion until SDL_GetJoystickBall reads and clears it
        // (SDL_joystick.c), and this is the only read, so every count lands
        // in exactly one poll. Logitech's driver turned the spinner the way
        // a mouse's horizontal motion turns, so the counts ride the mouse
        // lane unscaled. Poll-thread only, like the mouse read above.
        private void ReadSpinDial(CustomInputState state)
        {
            if (SDL_GetJoystickBall(Joystick, 0, out int dx, out int dy))
            {
                state.JoyCon2MouseDX = dx;
                state.JoyCon2MouseDY = dy;
            }
        }

        // The SDL fork posts the right Joy-Con MCU's average-intensity byte
        // (buf[53], 0-255) on dedicated joystick axis 6, scaled 0..32767
        // (SDL_hidapi_switch.c HandleMcuIRReport, SDL#7 commit 10f9d8a3f0). The
        // axis reads 0 while the camera is off, so no sentinel handling is
        // needed: normalize the positive range to 0..1 and clamp any negative
        // (never posted by the fork) to 0.
        private void ReadJoyConIr(CustomInputState state)
        {
            short raw = SDL_GetJoystickAxis(Joystick, 6);
            state.JoyConIrIntensity = raw <= 0 ? 0f : raw / 32767f;
        }

        /// <summary>Strain distance from rest that reads as a full squeeze or a
        /// full pull: eight steps of the strain's high byte, which is the byte
        /// Ringcon-Driver and osc-ringcon read. osc-ringcon spreads its fully
        /// squeezed and fully pulled output over 7..24 around 15 (main.rs), and
        /// Ringcon-Driver calls 7 steps from its rest of 10 a heavy press or
        /// pull (Main.cpp). No source decodes a calibration from the ring, so
        /// one scale serves every ring.</summary>
        internal const int RingConFullScale = 0x0800;

        // The fork posts the Ring-Con's signed 16-bit strain (bytes 39-40 of
        // report 0x30) on joystick axis 7 and its first nonzero value after
        // polling starts as SDL_PROP_JOYSTICK_SWITCH_RINGCON_REST_NUMBER. Both
        // read 0 while no Ring-Con polls (docs/README-ringcon.md).
        private void ReadRingCon(CustomInputState state)
        {
            short raw = SDL_GetJoystickAxis(Joystick, 7);
            if (raw == 0)
                return;
            uint props = SDL_GetJoystickProperties(Joystick);
            long rest = props != 0
                ? SDL_GetNumberProperty(props, SDL_PROP_JOYSTICK_SWITCH_RINGCON_REST_NUMBER, 0)
                : 0;
            state.RingConStrain = NormalizeRingConStrain(raw, rest);
        }

        /// <summary>Ring-Con flex from a raw strain and the rest the fork
        /// captured: (raw - rest) / <see cref="RingConFullScale"/>, clamped to
        /// -1..+1. A strain whose high byte is 0 reads 0: osc-ringcon reports
        /// no Ring-Con and sends its idle value on one (joycon.rs), and the
        /// fork's doc names that byte as what a ring leaving the rail may
        /// show. The fork already holds the axis through all-zero samples. A
        /// rest of 0, or one with a zero high byte, is none yet and reads 0.</summary>
        internal static float NormalizeRingConStrain(short raw, long rest)
        {
            if ((raw & 0xFF00) == 0 || (rest >= 0 && rest <= 0xFF))
                return 0f;
            float v = (raw - rest) / (float)RingConFullScale;
            return v > 1f ? 1f : v < -1f ? -1f : v;
        }

        /// <summary>The window this gun's beam counts scale by: the calibration
        /// its device record carries (UserDevice.GunCalibration), or the PC
        /// tools' starting window until one is set. The UI thread replaces it
        /// and the poll thread reads it, and the object is immutable.</summary>
        public GunCon2Calibration GunCon2Calibration
        {
            get => System.Threading.Volatile.Read(ref _gunCon2Calibration);
            set => System.Threading.Volatile.Write(ref _gunCon2Calibration, value ?? GunCon2Calibration.Default);
        }
        private GunCon2Calibration _gunCon2Calibration = GunCon2Calibration.Default;

        // The latest trigger pull, for the calibration screen: the raw counts
        // read in the poll that saw the trigger go down, in bits 0-15 and
        // 16-31, and a pull count in bits 32-47 so the screen can tell a new
        // pull from the one it already took. 0 until the first pull. The
        // screen samples at display rate, and a quick pull could fall
        // between two of its samples, so the poll thread latches it.
        private long _gunCon2Pull;
        private ushort _gunCon2Pulls;
        private bool _gunCon2TriggerWasDown;

        /// <summary>Latches a trigger pull with the counts read in the same
        /// poll. Poll-thread only.</summary>
        internal void RecordGunCon2Trigger(short rawX, short rawY, bool triggerDown)
        {
            if (triggerDown && !_gunCon2TriggerWasDown)
            {
                _gunCon2Pulls++;
                long packed = (ushort)rawX | ((long)(ushort)rawY << 16) | ((long)_gunCon2Pulls << 32);
                System.Threading.Volatile.Write(ref _gunCon2Pull, packed);
            }
            _gunCon2TriggerWasDown = triggerDown;
        }

        /// <summary>The latest trigger pull: the raw counts at the pull and a
        /// count that changes with each one. False before the first.</summary>
        public bool TryGetGunCon2Pull(out short rawX, out short rawY, out int pull)
        {
            long packed = System.Threading.Volatile.Read(ref _gunCon2Pull);
            rawX = (short)(packed & 0xFFFF);
            rawY = (short)((packed >> 16) & 0xFFFF);
            pull = (int)((packed >> 32) & 0xFFFF);
            return packed != 0;
        }

        /// <summary>Whether raw counts land on the picture. Off screen when X
        /// is 10 or less or Y is 5 or less: GunconUSB counts a reading as on
        /// the screen only past those values and reads X 0 as off screen, and
        /// an idle gun with no CRT reports X 1 and Y 5
        /// (docs/README-guncon.md).</summary>
        public static bool GunCon2OnScreen(short rawX, short rawY) => rawX > 10 && rawY > 5;

        /// <summary>The GunCon 2's aim from its beam counts: -1..+1 per axis with
        /// X -1 at the left edge and Y -1 at the top, the IR pointer's
        /// convention, over the calibration's window (the PC tools' starting
        /// window when none is given).</summary>
        internal static (float X, float Y, bool OnScreen) GunCon2Aim(short rawX, short rawY,
            GunCon2Calibration calibration = null)
        {
            if (!GunCon2OnScreen(rawX, rawY))
                return (0f, 0f, false);
            var c = calibration ?? GunCon2Calibration.Default;
            float x = (rawX - c.MinX) / (float)(c.MaxX - c.MinX) * 2f - 1f;
            float y = (rawY - c.MinY) / (float)(c.MaxY - c.MinY) * 2f - 1f;
            return (Math.Clamp(x, -1f, 1f), Math.Clamp(y, -1f, 1f), true);
        }

        /// <summary>Writes the GunCon 2's aim into the state twice. Axes 0 and 1
        /// carry it across the whole stick range, centered while the gun sees
        /// no screen, so a stick mapping aims with no setup. WiiIrState carries
        /// it for the IR pointer sources the picker offers as the gun's aim and
        /// off-screen inputs, which drive the absolute cursor and the reload
        /// read. The IR pointer read stretches its input by IrMarginStretch,
        /// because a Wii Remote's tracked aim cannot reach the screen edge. The
        /// gun's aim already spans the screen, so it is stored divided by the
        /// stretch and the read restores it. Its window already places it on
        /// the picture, so it is marked calibrated and the read adds no
        /// Pointer group bar offset, which a Copy From of a Wii Remote's settings
        /// would otherwise carry onto a gun that has no Pointer group to clear
        /// it.</summary>
        internal static void ApplyGunCon2(CustomInputState state, short rawX, short rawY,
            GunCon2Calibration calibration = null)
        {
            var (x, y, onScreen) = GunCon2Aim(rawX, rawY, calibration);
            short sx = (short)Math.Round(x * 32767f);
            short sy = (short)Math.Round(y * 32767f);
            state.Axis[0] = (ushort)(sx - short.MinValue);
            state.Axis[1] = (ushort)(sy - short.MinValue);
            state.Ir.X = x / PadForge.Engine.Common.Mapping.SourceCoercion.IrMarginStretchX;
            state.Ir.Y = y / PadForge.Engine.Common.Mapping.SourceCoercion.IrMarginStretchY;
            state.Ir.Detected = onScreen;
            state.Ir.Calibrated = onScreen;
        }

        // The SDL hidapi_wii driver posts the two IR dots on DEDICATED joystick
        // axes 6-9 (SDL#6 follow-up 9bc667a642), separate from the gamepad sticks so
        // an extension (Nunchuk/Classic) keeps axes 0-3: axis6 = dot0_x (0..1023),
        // axis7 = dot0_y (0..767), axis8 = dot1_x, axis9 = dot1_y, with -1 meaning
        // "dot not detected". The two dots are the two sensor-bar LEDs; their
        // midpoint is the aim point. Works for a bare remote (Extended IR, 0x33) and
        // one with an extension (Basic IR, 0x37). Both feed the same axes 6-9.
        private void ReadIrPointer(CustomInputState state)
        {
            var (bButton, homeButton) = WiiRemoteIdentity.RemoteButtons(Name);
            bool trigger = SDL_GetJoystickButton(Joystick, bButton);
            System.Threading.Volatile.Write(ref _wiiHomeHeld, SDL_GetJoystickButton(Joystick, homeButton));

            // The fork posts SDL's accelerometer X as the remote's own X
            // negated and SDL's Y as the remote's Z
            // (SDL_hidapi_wii.c HandleWiiRemoteAccelData).
            bool accel = state.Accel != null && state.Accel.Length > 1;
            short d0x = SDL_GetJoystickAxis(Joystick, 6);
            short d0y = SDL_GetJoystickAxis(Joystick, 7);
            short d1x = SDL_GetJoystickAxis(Joystick, 8);
            short d1y = SDL_GetJoystickAxis(Joystick, 9);
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            var (x, y, detected, calibrated) = StepIrPointer(
                d0x, d0y, d1x, d1y,
                accel ? -state.Accel[0] : 0f,
                accel ? state.Accel[1] : 0f,
                now,
                trigger);
            if (StepIrCameraCheck(d0x, d0y, d1x, d1y, _irAccelSeeded, now))
                ScheduleIrCameraBounce();

            // Pointer group tuning (sensor-bar offset, smoothing) is applied at
            // the SLOT-scoped read (SourceCoercion.ReadTunedIrPointer), not
            // here: this wrapper is per-device and one remote can feed several
            // virtual controllers, each with its own Pointer group settings
            // (issue #146 follow-up). state.Ir carries the screen-aligned aim.
            state.Ir.Detected = detected;
            if (detected)
            {
                state.Ir.X = x;
                state.Ir.Y = y;
                state.Ir.Calibrated = calibrated;
            }
        }

        /// <summary>One poll of the IR pointer from the two dot slots, the
        /// remote's own accelerometer X and Z (m/s²), the poll's Stopwatch
        /// time and B: the aim, twist-compensated (#485), mapped through the
        /// light-gun calibration when there is one, whether it was, and the
        /// shot latched for the calibration screen. Poll-thread only. Split
        /// from <see cref="ReadIrPointer"/> so it runs without SDL.</summary>
        internal (float X, float Y, bool Detected, bool Calibrated) StepIrPointer(short d0x, short d0y, short d1x, short d1y,
            float accelX, float accelZ, long timestamp, bool trigger)
        {
            // The accelerometer is smoothed on every poll, seen or not, so a
            // remote turned over while it cannot see the bar starts its next
            // track the right way up.
            StepIrAccel(accelX, accelZ, timestamp);

            var (x, y, detected) = ComputeIrAim(d0x, d0y, d1x, d1y);
            if (!detected)
            {
                // Tracking ended: the next pair picks its left LED afresh,
                // as Touchmote resets leftPoint on a lost pair.
                _irLeftDot = -1;
                RecordWiiPointerShot(0f, 0f, onScreen: false, trigger);
                return (0f, 0f, false, false);
            }

            // Twist compensation, Touchmote's pointer_considerRotation: the
            // orientation, read when tracking starts, picks the left LED,
            // which holds while tracking lasts, and the aim turns about the
            // camera's center by the dot pair's angle.
            if (_irLeftDot < 0)
            {
                _irOrientation = UpdateIrOrientation(_irOrientation, _irAccelX, _irAccelZ);
                _irLeftDot = PickIrLeftDot(_irOrientation, d0x, d0y, d1x, d1y);
            }
            // Clamped to the picture, as the light-gun and 4IR forks'
            // rotatePoint clamps its half-scale point to 0.5.
            (x, y) = RotateIrAim(x, y, IrPairAngle(_irLeftDot, d0x, d0y, d1x, d1y));
            x = Math.Clamp(x, -1f, 1f);
            y = Math.Clamp(y, -1f, 1f);

            // The calibration screen's shot is the compensated aim before the
            // calibration maps it, which is what the fit runs on.
            RecordWiiPointerShot(x, y, onScreen: true, trigger);

            // A calibrated remote aims through its window, stored divided by
            // the read's margin stretch, which restores it (ApplyGunCon2's
            // convention).
            var calibration = WiiPointerCalibration;
            if (calibration == null)
                return (x, y, true, false);
            (x, y) = ApplyWiiPointerCalibration(x, y, calibration);
            return (x, y, true, true);
        }

        // ── The IR camera's start (#484) ──
        // The fork starts a Wii Remote's camera from the sensor-enable edge:
        // reports 0x13 and 0x1a and five register writes, each sent once the
        // remote acknowledges the one before it (SDL_hidapi_wii.c EnableIR,
        // SendCameraStep). Before SDL 7678c1115b a write that timed out left
        // the camera off for the connection, since only the next sensor
        // toggle or a reopen tried again and Open enables the sensors once:
        // the aim lost after a remote reconnected while every button worked
        // (discussion #484). The driver now starts a failed camera again
        // after 1, 2 and 4 s and then every 8 s, and reads the camera bit in
        // a status report (hifihedgehog/SDL#39). Since 1a5e167f12 the start
        // runs on the driver's update loop and waits on nothing
        // (hifihedgehog/SDL#40). This check stays as a backstop that records
        // the start in the log. The fork posts every IR report on axes 6-9 as
        // a dot or -1, and SDL starts them at 0, so four zeros while the
        // accelerometer reports mean no IR report has come. The check then
        // bounces the sensors, which starts the camera once more and sets the
        // driver's delays back. Poll-thread state.

        /// <summary>How long the camera has after the remote's first report
        /// to send its first IR report. A start is seven writes, each sent
        /// once the one before it is acknowledged, and a write still without
        /// its acknowledgment 250 ms after it went out goes again, four sends
        /// in all (SDL_hidapi_wii.c WII_WRITE_PATIENCE_MS, UpdateWrites). Each
        /// later bounce waits twice as long as the one before.</summary>
        internal const int IrCameraFirstCheckMs = 3000;

        /// <summary>Bounces per connection. Each cuts the motion streams for a
        /// few frames, and the driver keeps retrying on its own, so after
        /// these the camera is left to the driver's retries.</summary>
        internal const int IrCameraMaxBounces = 3;

        private bool _irCheckStarted;
        private bool _irReportSeen;
        private bool _irCheckGaveUp;
        private int _irBounces;
        private long _irCheckStart;
        private long _irBounceDue;
        private int _irBouncing;

        /// <summary>Whether this poll should bounce the sensors to start the
        /// IR camera, from the four dot axes, whether the remote's
        /// accelerometer has reported and the poll's Stopwatch time. The
        /// clock starts at the remote's first report, so a remote that sends
        /// nothing, which a bounce cannot help, is never bounced. An IR report
        /// on any axis ends the check for the connection. Split from
        /// <see cref="ReadIrPointer"/> so it runs without SDL.</summary>
        internal bool StepIrCameraCheck(short d0x, short d0y, short d1x, short d1y, bool reporting, long now)
        {
            if (_irReportSeen)
                return false;
            if (d0x != 0 || d0y != 0 || d1x != 0 || d1y != 0)
            {
                _irReportSeen = true;
                if (_irBounces > 0)
                    SdlDiagLog.WriteLine($"WIIIR {Name} SDL#{SdlInstanceId} camera started after {_irBounces} bounce(s), {IrCameraSeconds(now):F1} s after the remote's first report");
                return false;
            }
            if (!reporting)
                return false;
            if (!_irCheckStarted)
            {
                _irCheckStarted = true;
                _irCheckStart = now;
                _irBounceDue = now + IrCameraTicks(IrCameraFirstCheckMs);
                return false;
            }
            if (_irCheckGaveUp || now < _irBounceDue)
                return false;
            if (_irBounces >= IrCameraMaxBounces)
            {
                _irCheckGaveUp = true;
                SdlDiagLog.WriteLine($"WIIIR {Name} SDL#{SdlInstanceId} no IR report {IrCameraSeconds(now):F1} s after the remote's first report and {_irBounces} bounces, so the camera is left to the driver's retries");
                return false;
            }
            _irBounces++;
            _irBounceDue = now + IrCameraTicks(IrCameraFirstCheckMs << _irBounces);
            SdlDiagLog.WriteLine($"WIIIR {Name} SDL#{SdlInstanceId} no IR report {IrCameraSeconds(now):F1} s after the remote's first report, bouncing the sensors ({_irBounces} of {IrCameraMaxBounces})");
            return true;
        }

        private static long IrCameraTicks(int ms) => ms * System.Diagnostics.Stopwatch.Frequency / 1000;

        private double IrCameraSeconds(long now) => (now - _irCheckStart) / (double)System.Diagnostics.Stopwatch.Frequency;

        /// <summary>Bounces the sensors on a worker, one bounce at a time.
        /// Before SDL 1a5e167f12 the driver's camera start waited on
        /// acknowledged writes under SDL's joystick lock. It waits on nothing
        /// now (hifihedgehog/SDL#40), and the worker only keeps the sensor
        /// calls off the poll thread.</summary>
        private void ScheduleIrCameraBounce()
        {
            if (System.Threading.Interlocked.Exchange(ref _irBouncing, 1) != 0)
                return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    if (!_disposed)
                        BounceMotionSensors();
                }
                catch
                {
                    // A remote closing under the bounce: its next arrival checks again.
                }
                finally
                {
                    System.Threading.Volatile.Write(ref _irBouncing, 0);
                }
            });
        }

        // ── Twist compensation (#485) ──
        // A port of Touchmote's pointer_considerRotation, on by default in
        // every Touchmote variant (base ScreenPositionCalculator.cs 103-147 and
        // 175-180). Poll-thread state: GetCurrentState is the wrapper's only
        // caller of ReadIrPointer.

        /// <summary>The remote's own X (across its face) and Z (out of its
        /// face), m/s², smoothed on every poll. The fork posts SDL's X as the
        /// remote's X negated and SDL's Y as the remote's Z
        /// (SDL_hidapi_wii.c HandleWiiRemoteAccelData).</summary>
        private float _irAccelX, _irAccelZ;
        private bool _irAccelSeeded;
        private long _irAccelTicks;

        /// <summary>0 upright, 2 upside down, 1 and 3 on a side.</summary>
        private int _irOrientation;

        /// <summary>The dot slot that is the left LED while the pair is
        /// tracked, -1 between tracks.</summary>
        private int _irLeftDot = -1;

        /// <summary>The IR report period Touchmote smooths over: one 0.9 to
        /// 0.1 step per 10 ms report.</summary>
        private const double IrReportSeconds = 0.010;

        /// <summary>Touchmote's orientation margin: 5 of the remote's 25
        /// accelerometer counts per g (the fork's 100 per g in 10-bit),
        /// 0.2 g.</summary>
        internal const float IrOrientationMargin = 0.2f * 9.80665f;

        /// <summary>Touchmote's accelerometer smoothing, 0.9 to 0.1 per report,
        /// spread over the polls between reports so the poll rate does not
        /// change it. It runs on every poll, with the bar seen or not, because
        /// the fork posts the accelerometer with every report that carries it
        /// (SDL_hidapi_wii.c HandleWiiRemoteAccelData), and both IR reports it
        /// asks for, 0x33 and 0x37, carry it.
        /// Touchmote smooths only frames with a pair, so a remote turned over
        /// while it cannot see the bar starts its next track with the
        /// orientation of before the turn.
        /// A gap with no polls counts as one report. Seeded with the first
        /// sample that carries data: Touchmote's fields start at 0, which reads
        /// upside down on the first acquisition and flips the first track's
        /// aim, and the zeros before the sensor's first report are no sample.
        /// A remote whose accelerometer the fork does not report never seeds
        /// and stays upright.</summary>
        private void StepIrAccel(float ax, float az, long now)
        {
            if (!_irAccelSeeded)
            {
                if (ax == 0f && az == 0f)
                {
                    _irAccelTicks = now;
                    return;
                }
                _irAccelX = ax;
                _irAccelZ = az;
                _irAccelSeeded = true;
            }
            else
            {
                double dt = Math.Min((now - _irAccelTicks) / (double)System.Diagnostics.Stopwatch.Frequency, IrReportSeconds);
                float a = (float)(1.0 - Math.Pow(0.9, Math.Max(dt, 0) / IrReportSeconds));
                _irAccelX += (ax - _irAccelX) * a;
                _irAccelZ += (az - _irAccelZ) * a;
            }
            _irAccelTicks = now;
        }

        /// <summary>Touchmote's orientation pick from the smoothed accelerometer
        /// in the remote's own axes: upright (0) or upside down (2) when Z
        /// leads, on a side (3 for +X, 1 for -X) when X leads. The current
        /// orientation's axis gets the margin, and a reading under the margin
        /// changes nothing.</summary>
        internal static int UpdateIrOrientation(int orientation, float accelX, float accelZ)
        {
            float absx = Math.Abs(accelX), absz = Math.Abs(accelZ);
            if (orientation == 0 || orientation == 2) absx -= IrOrientationMargin;
            if (orientation == 1 || orientation == 3) absz -= IrOrientationMargin;
            if (absz >= absx)
            {
                if (absz > IrOrientationMargin)
                    orientation = accelZ > 0 ? 0 : 2;
            }
            else if (absx > IrOrientationMargin)
            {
                orientation = accelX > 0 ? 3 : 1;
            }
            return orientation;
        }

        /// <summary>Which dot slot is the left LED in an orientation,
        /// Touchmote's table over raw camera pixels: the smaller X upright, the
        /// larger X upside down, the larger Y in orientation 1 and the smaller Y
        /// in 3. Ties go to dot 1, as Touchmote's comparisons do.</summary>
        internal static int PickIrLeftDot(int orientation, short d0x, short d0y, short d1x, short d1y)
            => orientation switch
            {
                1 => d0y > d1y ? 0 : 1,
                2 => d0x > d1x ? 0 : 1,
                3 => d0y < d1y ? 0 : 1,
                _ => d0x < d1x ? 0 : 1,
            };

        /// <summary>The angle of the left-to-right dot vector in raw camera
        /// pixels, atan2(dy, dx), Touchmote's smoothedRotation. Two dots on one
        /// pixel give 0 where Touchmote's normalization would give NaN.</summary>
        internal static float IrPairAngle(int leftDot, short d0x, short d0y, short d1x, short d1y)
        {
            int lx = leftDot == 0 ? d0x : d1x, ly = leftDot == 0 ? d0y : d1y;
            int rx = leftDot == 0 ? d1x : d0x, ry = leftDot == 0 ? d1y : d0y;
            return (float)Math.Atan2(ry - ly, rx - lx);
        }

        /// <summary>Turns the screen-aligned aim about the camera's center by
        /// the dot pair's angle: Touchmote's rotatePoint (x cos - y sin,
        /// x sin + y cos) on the mirrored point, which the light-gun and 4IR
        /// forks reach by negating the angle on the unmirrored point. The turn
        /// runs in camera pixels. A twist turns the picture about its center in
        /// pixels, which are square, 1024 by 768 over a 4:3 picture (Dolphin's
        /// camera, Camera.h 109-116), and the pair's angle is measured in
        /// pixels, but the aim divides X by half the camera's width and Y by
        /// half its height. Every Touchmote variant turns that unevenly scaled
        /// point, which moves an off-center aim as the remote twists: an aim
        /// halfway to the screen's edge drifts 4 percent of the screen's height
        /// at a 30-degree twist, and 8 percent of its width on a remote held on
        /// its side. So the aim goes to pixel units, turns, and comes
        /// back.</summary>
        internal static (float X, float Y) RotateIrAim(float x, float y, float angle)
        {
            const double HalfWidth = 1023.5 / 2, HalfHeight = 767.5 / 2;
            double s = Math.Sin(angle), c = Math.Cos(angle);
            double px = x * HalfWidth, py = y * HalfHeight;
            return ((float)((px * c - py * s) / HalfWidth), (float)((px * s + py * c) / HalfHeight));
        }

        // ── Light-gun calibration (#485), the GunCon 2's flow ──

        /// <summary>Pointer counts per unit of aim, the camera's 1024 by 768
        /// pixels over the aim's -1..+1 span. The calibration window is kept
        /// in these counts, where the GunCon window's 16-count minimum span is
        /// a similar share of the picture.</summary>
        internal const float WiiPointerCountsX = 512f;
        internal const float WiiPointerCountsY = 384f;

        /// <summary>This remote's light-gun window from its device record
        /// (UserDevice.GunCalibration), or null for the default aim range. The
        /// UI thread replaces it and the poll thread reads it, and the object
        /// is immutable.</summary>
        public GunCon2Calibration WiiPointerCalibration
        {
            get => System.Threading.Volatile.Read(ref _wiiPointerCalibration);
            set => System.Threading.Volatile.Write(ref _wiiPointerCalibration, value);
        }
        private GunCon2Calibration _wiiPointerCalibration;

        /// <summary>A twist-compensated aim mapped through the remote's window:
        /// the window's edges are the picture's, as GunCon2Aim reads them,
        /// clamped to the picture, then divided by the IR read's margin
        /// stretch, which restores it.</summary>
        internal static (float X, float Y) ApplyWiiPointerCalibration(float aimX, float aimY, GunCon2Calibration c)
        {
            float x = (aimX * WiiPointerCountsX - c.MinX) / (c.MaxX - c.MinX) * 2f - 1f;
            float y = (aimY * WiiPointerCountsY - c.MinY) / (c.MaxY - c.MinY) * 2f - 1f;
            return (Math.Clamp(x, -1f, 1f) / PadForge.Engine.Common.Mapping.SourceCoercion.IrMarginStretchX,
                    Math.Clamp(y, -1f, 1f) / PadForge.Engine.Common.Mapping.SourceCoercion.IrMarginStretchY);
        }

        // The latest B press, for the calibration screen: the aim in pointer
        // counts in bits 0-15 and 16-31, a press count in 32-47 and whether
        // the pair was tracked in bit 48. 0 until the first press. The screen
        // samples at display rate, so the poll thread latches the press, as
        // it latches the GunCon 2's pull.
        private long _wiiShot;
        private ushort _wiiShots;
        private bool _wiiTriggerWasDown;
        private bool _wiiHomeHeld;

        /// <summary>Latches a B press with the aim read in the same poll.
        /// Poll-thread only.</summary>
        internal void RecordWiiPointerShot(float aimX, float aimY, bool onScreen, bool triggerDown)
        {
            if (triggerDown && !_wiiTriggerWasDown)
            {
                _wiiShots++;
                short cx = (short)Math.Round(aimX * WiiPointerCountsX);
                short cy = (short)Math.Round(aimY * WiiPointerCountsY);
                long packed = (ushort)cx | ((long)(ushort)cy << 16) | ((long)_wiiShots << 32)
                    | (onScreen ? 1L << 48 : 0L);
                System.Threading.Volatile.Write(ref _wiiShot, packed);
            }
            _wiiTriggerWasDown = triggerDown;
        }

        /// <summary>The latest B press: the aim in pointer counts, whether the
        /// remote saw the sensor bar, and a count that changes with each press.
        /// False before the first.</summary>
        public bool TryGetWiiPointerShot(out short countsX, out short countsY, out bool onScreen, out int shot)
        {
            long packed = System.Threading.Volatile.Read(ref _wiiShot);
            countsX = (short)(packed & 0xFFFF);
            countsY = (short)((packed >> 16) & 0xFFFF);
            shot = (int)((packed >> 32) & 0xFFFF);
            onScreen = (packed & (1L << 48)) != 0;
            return packed != 0;
        }

        /// <summary>Whether the remote's Home is down, for the calibration
        /// screen's cancel.</summary>
        public bool WiiHomeHeld => System.Threading.Volatile.Read(ref _wiiHomeHeld);

        /// <summary>Screen-aligned aim from the two raw IR dot slots. The aim
        /// exists ONLY when BOTH sensor-bar dots are visible: every proven
        /// pointer reference computes the aim as the midpoint of a dot PAIR
        /// and treats fewer than two dots as out of reach (Touchmote
        /// ScreenPositionCalculator.cs:89-160, foundMidpoint requires a
        /// Found i/j pair, !foundMidpoint returns OutOfReach; same scan in
        /// Ryochan7-lightgun :207-315 and Suegrini-4IR :183-291, and
        /// WiimoteLib-Trihy itself zeroes IRState.Midpoint unless sensors
        /// 0 AND 1 are both Found, Wiimote.cs:663-672). A
        /// single-dot fallback is NOT allowed: when one LED leaves the
        /// camera view the midpoint would snap to the surviving dot, half a
        /// dot-separation away, and a steady sweep would re-walk that span
        /// of the screen (the #203 bench "double walk"). Shared with the
        /// unit tests.</summary>
        internal static (float X, float Y, bool Detected) ComputeIrAim(
            short d0x, short d0y, short d1x, short d1y)
        {
            // Before the first IR report arrives, SDL axes read their default 0,
            // which is indistinguishable from "dot at pixel (0,0)" per axis. All
            // four at exactly 0 means both dots on the same pixel, which is
            // physically impossible for two sensor-bar LEDs, so treat it as
            // "no report yet" rather than yanking the pointer to a corner on
            // connect (seen on first hardware contact, 2026-07-01 log).
            if (d0x == 0 && d0y == 0 && d1x == 0 && d1y == 0)
                return (0f, 0f, false);

            if (d0x < 0 || d0y < 0 || d1x < 0 || d1y < 0)
                return (0f, 0f, false); // fewer than two dots: out of reach

            float sx = (d0x + d1x) * 0.5f;
            float sy = (d0y + d1y) * 0.5f;

            // Camera frame is 1024x768. Normalize the dot midpoint to the [-1..+1]
            // stick range. X is mirrored, Y is NOT. Confirmed against the proven
            // Wii-pointer references: Touchmote ScreenPositionCalculator.cs:173 does
            // `relativePosition.X = 1 - X` (mirror) and applies no Y inversion (only a
            // sensor-bar pixel offset, lines 162-171), and WiimoteLib Wiimote.cs:653/658
            // normalizes both axes as raw/1023.5 and raw/767.5 with no flip. All four
            // Touchmote variants agree. So screen-aligned aim is X mirrored, Y direct:
            // X = -1 left / +1 right, Y = -1 top / +1 bottom.
            float nx = sx / 1023.5f;
            float ny = sy / 767.5f;
            float x = (0.5f - nx) * 2f;   // mirrored
            float y = (ny - 0.5f) * 2f;   // not flipped
            return (Math.Clamp(x, -1f, 1f), Math.Clamp(y, -1f, 1f), true);
        }

        // Pooled state buffers.
        // Two per-wrapper CustomInputState instances, alternated per read.
        // The published instance must stay intact for exactly one tick
        // for ud.OldInputState's idle compare. No consumer holds it longer,
        // so two buffers
        // suffice. ResetForReuse restores exact fresh-construction
        // semantics (reflection-guarded by CustomInputStateMirrorTests),
        // so decoders that rely on fresh-zero fields stay correct.
        // Cross-thread preview readers may observe mixed-adjacent-tick
        // values while a buffer is rewritten, the same acceptance
        // GyroCalibratorService and TouchpadOverlayDevice document.
        private PooledInputStatePair _statePool;

        private CustomInputState NextPooledState() => _statePool.Next();

        /// <summary>
        /// The controls of a gamepad read through SDL's mapping, from its
        /// snapshot (SDL_GetGamepadSnapshot), which holds what
        /// SDL_GetGamepadAxis, SDL_GetGamepadButton and SDL_GetJoystickButton
        /// return. Axes 0 to 5, buttons 0 to 21 with position 16 left to the
        /// touchpad block when the device has a touchpad, the raw buttons past
        /// 21 the mapping leaves free, a Wii Remote's own buttons beside its
        /// extension (<see cref="WiiRemoteIdentity.OwnButtonsPosition"/>), the
        /// buttons of <paramref name="unmapped"/>, and POV 0 from the D-pad.
        /// </summary>
        internal static void ReadSnapshotControls(in SDL_GamepadSnapshot snapshot, CustomInputState state,
            bool[] extPresent, bool hasTouchpad, int rawCount, HashSet<int> mappedRawButtons,
            bool wiiRemoteButtons = false, UnmappedRawInputs unmapped = null)
        {
            // --- Axes ---
            // Read standardized gamepad axes and reorder to match the auto-mapping layout:
            //   CustomInputState Axis[0..5] = LX, LY, LT, RX, RY, RT
            //   SDL gamepad axis enum       = LX(0), LY(1), RX(2), RY(3), LT(4), RT(5)

            // Stick axes: signed -32768..32767 → unsigned 0..65535
            short lx = snapshot.Axis(SDL_GAMEPAD_AXIS_LEFTX);
            short ly = snapshot.Axis(SDL_GAMEPAD_AXIS_LEFTY);
            short rx = snapshot.Axis(SDL_GAMEPAD_AXIS_RIGHTX);
            short ry = snapshot.Axis(SDL_GAMEPAD_AXIS_RIGHTY);

            state.Axis[0] = (ushort)(lx - short.MinValue);  // LX
            state.Axis[1] = (ushort)(ly - short.MinValue);  // LY
            state.Axis[3] = (ushort)(rx - short.MinValue);  // RX
            state.Axis[4] = (ushort)(ry - short.MinValue);  // RY

            // Trigger axes: gamepad API returns 0..32767 (0=released, 32767=full).
            // Scale to 0..65535 unsigned to match the convention used by the mapping pipeline.
            short lt = snapshot.Axis(SDL_GAMEPAD_AXIS_LEFT_TRIGGER);
            short rt = snapshot.Axis(SDL_GAMEPAD_AXIS_RIGHT_TRIGGER);
            state.Axis[2] = (int)(lt * 65535L / 32767);     // LT
            state.Axis[5] = (int)(rt * 65535L / 32767);     // RT

            // --- Buttons ---
            // Reorder from SDL gamepad button enum to the auto-mapping layout:
            //   [0]=A(South), [1]=B(East), [2]=X(West), [3]=Y(North),
            //   [4]=LB, [5]=RB, [6]=Back, [7]=Start, [8]=LS, [9]=RS, [10]=Guide
            state.Buttons[0] = snapshot.Button(SDL_GAMEPAD_BUTTON_SOUTH);
            state.Buttons[1] = snapshot.Button(SDL_GAMEPAD_BUTTON_EAST);
            state.Buttons[2] = snapshot.Button(SDL_GAMEPAD_BUTTON_WEST);
            state.Buttons[3] = snapshot.Button(SDL_GAMEPAD_BUTTON_NORTH);
            state.Buttons[4] = snapshot.Button(SDL_GAMEPAD_BUTTON_LEFT_SHOULDER);
            state.Buttons[5] = snapshot.Button(SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER);
            state.Buttons[6] = snapshot.Button(SDL_GAMEPAD_BUTTON_BACK);
            state.Buttons[7] = snapshot.Button(SDL_GAMEPAD_BUTTON_START);
            state.Buttons[8] = snapshot.Button(SDL_GAMEPAD_BUTTON_LEFT_STICK);
            state.Buttons[9] = snapshot.Button(SDL_GAMEPAD_BUTTON_RIGHT_STICK);
            state.Buttons[10] = snapshot.Button(SDL_GAMEPAD_BUTTON_GUIDE);

            // Suppress Guide when Back+Start are both pressed. Windows/XInput
            // synthesizes a Guide button press from this combo when the app has focus.
            if (state.Buttons[6] && state.Buttons[7] && state.Buttons[10])
                state.Buttons[10] = false;

            // --- Extended gamepad buttons (positions 11-21) ---
            // Indices 11-21 follow SDL3's SDL_GamepadButton enum order
            // (skipping the four DPad slots, which PadForge synthesizes
            // into POV[0] below). The snapshot holds false for buttons the
            // device lacks, as SDL_GetGamepadButton does. Positions the
            // open-time presence probe found absent are left as
            // ResetForReuse cleared them, false.
            // Position 16 is reserved for SDL_GAMEPAD_BUTTON_TOUCHPAD. The
            // touchpad section of GetGamepadState writes it when the device
            // has a touchpad, and it stays false otherwise.
            for (int pos = 11; pos <= 21; pos++)
            {
                // The touchpad block owns position 16 when a touchpad
                // surface exists, so both readers see one coherent click
                // sample. Without one it owns nothing: HasTouchpad comes from
                // SDL_GetNumGamepadTouchpads while the position is advertised
                // from SDL_GamepadHasButton, a MAPPING check, so a mapping
                // that declares the touchpad button on a device SDL registers
                // no pad for left "Touchpad 0 Click" in the picker reading
                // false forever. Read it here in exactly that case.
                if (pos == 16 && hasTouchpad) continue;
                if (extPresent != null && !extPresent[pos]) continue;
                state.Buttons[pos] = snapshot.Button(GamepadButtonForPosition(pos));
            }

            // --- Extra raw buttons ---
            // Append raw joystick buttons beyond the 22 standardized gamepad
            // positions (0-10 PadForge standard + 11-21 SDL extended). This
            // exposes native device buttons that aren't part of any SDL
            // gamepad button enum for use as macro triggers. Skip indices
            // already consumed by the gamepad mapping to avoid double-
            // reporting. MaxButtons is the snapshot's 256.
            for (int i = 22; i < rawCount && i < CustomInputState.MaxButtons; i++)
            {
                if (mappedRawButtons != null && mappedRawButtons.Contains(i))
                    continue;
                state.Buttons[i] = snapshot.JoystickButton(i);
            }

            // --- A Wii Remote's own buttons beside its extension ---
            // They are raw 15 to 21, below the loop above, and no mapping of an
            // extension binds them. The remote's D-pad is raw 22 to 25 and came
            // in with that loop.
            if (wiiRemoteButtons)
                for (int i = 0; i < WiiRemoteIdentity.OwnButtonCount; i++)
                    state.Buttons[WiiRemoteIdentity.OwnButtonsPosition + i] =
                        snapshot.JoystickButton(WiiRemoteIdentity.OwnButtonsRaw + i);

            // --- Raw buttons below 22 that the mapping leaves out ---
            if (unmapped != null)
                foreach (int raw in unmapped.Buttons)
                    state.Buttons[UnmappedRawInputs.ButtonsPosition + raw] = snapshot.JoystickButton(raw);

            // --- D-pad → POV[0] ---
            // Synthesize a POV hat from the four D-pad buttons.
            bool up = snapshot.Button(SDL_GAMEPAD_BUTTON_DPAD_UP);
            bool down = snapshot.Button(SDL_GAMEPAD_BUTTON_DPAD_DOWN);
            bool left = snapshot.Button(SDL_GAMEPAD_BUTTON_DPAD_LEFT);
            bool right = snapshot.Button(SDL_GAMEPAD_BUTTON_DPAD_RIGHT);
            state.Povs[0] = DpadToCentidegrees(up, down, left, right);
        }

        /// <summary>
        /// The primary touchpad's click: the snapshot's touchpad button when
        /// the mapping has one, otherwise the click read from finger pressure.
        /// </summary>
        internal static bool PrimaryTouchpadClick(in SDL_GamepadSnapshot snapshot, bool mapped, bool pressureClick)
            => mapped ? snapshot.Button(SDL_GAMEPAD_BUTTON_TOUCHPAD) : pressureClick;

        /// <summary>
        /// Reads input through SDL's gamepad mapping layer, from the snapshot
        /// GetCurrentState took. Produces a standardized CustomInputState
        /// layout that matches CreateDefaultPadSetting:
        ///   Axes: [0]=LX, [1]=LY, [2]=LT, [3]=RX, [4]=RY, [5]=RT
        ///   Buttons: [0]=A, [1]=B, [2]=X, [3]=Y, [4]=LB, [5]=RB,
        ///            [6]=Back, [7]=Start, [8]=LS, [9]=RS, [10]=Guide
        ///   POV[0]: D-pad synthesized from gamepad D-pad buttons.
        /// </summary>
        private CustomInputState GetGamepadState(in SDL_GamepadSnapshot snapshot)
        {
            var state = NextPooledState();

            // The sticks, triggers, buttons, raw buttons past the mapping and
            // the D-pad, from the snapshot GetCurrentState took.
            ReadSnapshotControls(in snapshot, state, _extButtonPresent, HasTouchpad,
                RawButtonCount, _mappedRawButtonIndices, HasWiiRemoteButtons, _unmappedRawInputs);

            // --- Extra raw axes ---
            // Append raw joystick axes beyond the six standardized gamepad axes,
            // the same passthrough shape as the extra raw buttons (issue
            // #193). SDL posts device-specific analog data on axes 6+ (e.g. the
            // DualShock 3's pressure buttons), which the gamepad mapping does not
            // surface. Gated to HasExtraGenericAxes so the sensor-camera devices
            // (Wii IR / Joy-Con), whose axes 6+ are dedicated non-settling sensor
            // data read into their own fields, are left out of the generic array.
            // Signed SDL range → unsigned 0..65535, same convention as the sticks.
            if (HasExtraGenericAxes)
            {
                int extraCount = Math.Min(RawAxisCount, CustomInputState.MaxAxis);
                for (int i = 6; i < extraCount; i++)
                    state.Axis[i] = (ushort)(SDL_GetJoystickAxis(Joystick, i) - short.MinValue);
            }

            // --- Raw axes below 6 that the mapping leaves out ---
            _unmappedRawInputs?.ReadAxes(Joystick, state);

            // --- Sensors (gyro / accelerometer) ---
            if (HasGyro)
                SDL_GetGamepadSensorData(GameController, SDL_SENSOR_GYRO, state.Gyro, 3);
            if (HasAccel)
                SDL_GetGamepadSensorData(GameController, SDL_SENSOR_ACCEL, state.Accel, 3);
            if (HasAccelAux)
                SDL_GetGamepadSensorData(GameController, SDL_SENSOR_ACCEL_L, state.AccelAux, 3);
            if (HasGyroAux)
                SDL_GetGamepadSensorData(GameController, SDL_SENSOR_GYRO_L, state.GyroAux, 3);

            // --- Capsense (stick-top / grip touch, fork API) ---
            if (_capSenseChannels != null)
            {
                if (state.CapSense == null || state.CapSense.Length != SDL_GAMEPAD_CAPSENSE_COUNT)
                    state.CapSense = new bool[SDL_GAMEPAD_CAPSENSE_COUNT];
                for (int c = 0; c < SDL_GAMEPAD_CAPSENSE_COUNT; c++)
                {
                    if (_capSenseChannels[c])
                        state.CapSense[c] = SDL_GetGamepadCapSense(GameController, c);
                }
            }

            // --- Touchpad (DS4/DualSense/Steam Deck/Steam Controller/Triton) ---
            if (HasTouchpad && _padFingerCounts != null)
            {
                int numPads = _padFingerCounts.Length;
                if (state.Touchpads == null || state.Touchpads.Length != numPads)
                    state.Touchpads = new TouchpadInputState[numPads];
                bool primaryClick = false;
                for (int p = 0; p < numPads; p++)
                {
                    int nf = _padFingerCounts[p];
                    var tp = state.Touchpads[p];
                    if (tp == null || tp.MaxFingers != nf)
                        tp = new TouchpadInputState(nf);
                    var currIds = _padCurrentContactIds[p];
                    for (int f = 0; f < nf; f++)
                    {
                        if (SDL_GetGamepadTouchpadFinger(GameController, p, f,
                                out bool fDown, out float fx, out float fy, out float fp))
                        {
                            tp.FingerX[f] = fx;
                            tp.FingerY[f] = fy;
                            tp.FingerPressure[f] = fp;
                            tp.FingerDown[f] = fDown;

                            // Contact-ID synthesis. SDL3 doesn't surface HID
                            // contact IDs; we infer them from slot up/down
                            // transitions. On a rising edge, allocate a
                            // new ID from the per-pad counter; on a falling
                            // edge, clear to -1. Steady state holds the
                            // previously-assigned ID.
                            if (fDown && currIds[f] < 0)
                                currIds[f] = _padContactIdNext[p]++;
                            else if (!fDown && currIds[f] >= 0)
                                currIds[f] = -1;
                            tp.FingerContactId[f] = currIds[f];
                        }
                    }
                    // Per-pad click. Pad 0 reads SDL_GAMEPAD_BUTTON_TOUCHPAD
                    // (state.Buttons[16] in PadForge's layout). Multi-touchpad
                    // devices like the Triton (Steam Controller 2026) expose
                    // additional pad clicks through MISC2..MISC6 per the
                    // touchpad-click-as-button recipe; map them here too.
                    // Pressure fallback for a pad whose click SDL's mapping
                    // does not bind. The gen-1 Steam Controller is the case:
                    // its generated mapping is paddle1/paddle2 only, no
                    // touchpad and no misc2 (SDL_gamepad.c:1610, against the
                    // Deck's and Triton's touchpad:b17,misc2:b16 at 1612 and
                    // 1615), while its driver registers two pads and encodes
                    // the click purely in pressure: 0.5 for a finger down,
                    // plus another 0.5 when clicked (SDL_hidapi_steam.c
                    // 1730-1732 for the left pad, 1750-1752 for the right).
                    // Both its "Touchpad N Click" descriptors therefore read
                    // false forever while the pads physically click. Gated on
                    // the button being unmapped, because a DualSense reports
                    // full pressure for a resting finger and would otherwise
                    // read as clicked on touch.
                    bool pressureClick = false;
                    if (IsSteamControllerGen1)
                        for (int f = 0; f < nf; f++)
                            if (tp.FingerDown[f] && tp.FingerPressure[f] > 0.75f) { pressureClick = true; break; }

                    if (p == 0)
                    {
                        bool mapped = _extButtonPresent != null && _extButtonPresent.Length > 16 && _extButtonPresent[16];
                        primaryClick = PrimaryTouchpadClick(in snapshot, mapped, pressureClick);
                        tp.Clicked = primaryClick;
                    }
                    else
                    {
                        // Pads 1..5 continue through MISC2..MISC6, which is
                        // positions 17..21. The comment above has promised
                        // this since the touchpad-click-as-button recipe, but
                        // only p == 1 was implemented, so a third pad's click
                        // could never go true on a device that exposes one.
                        // An SInput pad's second click sits where SDL's
                        // mapping put it (#584, _secondPadClickPosition).
                        int pos = p == 1 && _secondPadClickPosition > 0 ? _secondPadClickPosition : 16 + p;
                        if (pos <= 21 && state.Buttons.Length > pos)
                        {
                            bool mapped = _extButtonPresent != null
                                && _extButtonPresent.Length > pos && _extButtonPresent[pos];
                            tp.Clicked = mapped ? state.Buttons[pos] : pressureClick;
                        }
                        else
                        {
                            tp.Clicked = pressureClick;
                        }
                    }
                    state.Touchpads[p] = tp;
                }

                // Buttons[16] = primary touchpad click, kept current with
                // the gamepad button so existing readers (Touchpad 0 Click
                // descriptor, virtual-DualSense output) continue to work
                // unchanged. It is the value the p==0 branch read from the
                // snapshot, so both readers see one click sample.
                state.Buttons[16] = primaryClick;
            }

            // Every button position is settled by here, including the
            // touchpad click, so the trace sees exactly what consumers will.
            TraceButtonSurface(state);

            // --- Battery (refresh ~once per 5s; battery doesn't change at poll rate) ---
            long now = System.Environment.TickCount64;
            if (GameController != IntPtr.Zero && now - _lastBatteryReadTick > 5000)
            {
                _lastBatteryReadTick = now;
                int powerState = SDL_GetGamepadPowerInfo(GameController, out int percent);
                _cachedBatteryPercent = percent;
                _cachedBatteryCharging = powerState == SDL_POWERSTATE_CHARGING
                                      || powerState == SDL_POWERSTATE_CHARGED;

                // SDL has no battery channel for virtual joysticks (no power setter in
                // the virtual API), so devices bridged from a native transport publish
                // through this provider instead, keyed by SDL instance id. Only
                // consulted when SDL itself reports unknown.
                if (_cachedBatteryPercent < 0)
                {
                    var ext = ExternalPowerInfoProvider?.Invoke(SdlInstanceId);
                    if (ext.HasValue)
                    {
                        _cachedBatteryPercent = ext.Value.Percent;
                        _cachedBatteryCharging = ext.Value.Charging;
                    }
                }
            }
            state.BatteryPercent = _cachedBatteryPercent;
            state.BatteryCharging = _cachedBatteryCharging;

            return state;
        }

        /// <summary>Battery source for devices whose power state SDL cannot see
        /// (virtual joysticks bridged from a native transport, e.g. the Bluetooth
        /// DualShock 3). Keyed by SDL instance id; return null when the id isn't
        /// yours. Wired by the app layer.</summary>
        public static Func<uint, (int Percent, bool Charging)?> ExternalPowerInfoProvider { get; set; }

        /// <summary>Real interface path for a device whose SDL path is empty because it is
        /// a virtual joystick bridged from a native transport (the DS3 over BthPS3 / WinUSB).
        /// Keyed by SDL instance id; return null when the id isn't yours. Consulted only
        /// after the identity GUID is fixed, so it never affects device identity. Wired by
        /// the app layer.</summary>
        public static Func<uint, string> ExternalDevicePathProvider { get; set; }

        private long _lastBatteryReadTick;
        private int _cachedBatteryPercent = -1;
        private bool _cachedBatteryCharging;
        private long _lastFirmwareReadTick;

        // Per-touchpad scratch, sized once at OpenInternal time when
        // HasTouchpad is true. _padFingerCounts is the per-pad finger
        // slot count from SDL_GetNumGamepadTouchpadFingers; the contact-
        // ID counter and per-slot current ID survive across polling ticks
        // while each reused CustomInputState is reset before the next read.
        private int[] _padFingerCounts;
        private int[] _padContactIdNext;
        private int[][] _padCurrentContactIds;

        /// <summary>The PadForge button position of an SInput pad's second
        /// touchpad click, 17 to 21, or -1 to read it at Misc 2 as on every
        /// other pad. Stamped at open (#584).</summary>
        private int _secondPadClickPosition = -1;

        /// <summary>
        /// Where SDL's mapping puts an SInput pad's second touchpad click, as
        /// a PadForge button position (Misc 2 is 17, Misc 6 is 21), or -1.
        ///
        /// <para>SDL's SInput driver sends the two touchpad clicks as
        /// consecutive joystick buttons, report bits 22 and 23 in order
        /// (SDL_hidapi_sinput.c:842-864, which numbers the buttons by the
        /// pad's usage masks), and SDL's mapping binds the first to
        /// <c>touchpad</c> and the next to a misc button
        /// (SDL_gamepad.c:1124-1128). Which misc depends on the pad: the misc
        /// buttons before it and a dual-stage trigger's two clicks move it
        /// past Misc 2 (:1068-1078). On OpenPuck's shape, dual-stage triggers
        /// and two touchpads (OpenPuck mode_sinput.cpp:155-185), it is Misc 5.
        /// So the click is the misc button bound to the joystick button after
        /// the touchpad's.</para>
        /// </summary>
        internal static int SInputSecondTouchpadClickPosition(string mapping)
        {
            if (string.IsNullOrEmpty(mapping)) return -1;
            var segments = mapping.Split(',');
            int touchpadButton = -1;
            foreach (var segment in segments)
            {
                if (segment.StartsWith("touchpad:b", StringComparison.Ordinal)
                    && int.TryParse(segment.AsSpan(10), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out int b))
                {
                    touchpadButton = b;
                    break;
                }
            }
            if (touchpadButton < 0) return -1;
            string next = "b" + (touchpadButton + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var segment in segments)
            {
                // "miscK:bN", K from 2 to 6.
                if (segment.Length == 6 + next.Length
                    && segment.StartsWith("misc", StringComparison.Ordinal)
                    && segment[4] >= '2' && segment[4] <= '6'
                    && segment[5] == ':'
                    && string.CompareOrdinal(segment, 6, next, 0, next.Length) == 0)
                    return 15 + (segment[4] - '0');
            }
            return -1;
        }

        /// <summary>
        /// Parses the SDL gamepad mapping string to find which raw button indices (bN)
        /// are consumed by the mapping. Returns a set of those indices.
        /// </summary>
        private static HashSet<int> ParseMappedButtonIndices(string mapping)
        {
            var indices = new HashSet<int>();
            if (mapping == null) return indices;

            // Mapping format: "GUID,name,a:b2,b:b1,...,platform:Windows,"
            // We need to find all "bN" values (button bindings).
            foreach (var segment in mapping.Split(','))
            {
                int colonIdx = segment.IndexOf(':');
                if (colonIdx < 0) continue;
                string value = segment.Substring(colonIdx + 1);
                if (value.Length > 1 && value[0] == 'b' && int.TryParse(value.Substring(1), out int btnIdx))
                    indices.Add(btnIdx);
            }
            return indices;
        }

        /// <summary>
        /// Reads raw joystick input (no gamepad remapping). Used for non-gamepad devices
        /// and for devices not recognized in SDL's gamecontrollerdb.
        /// </summary>
        private CustomInputState GetJoystickState()
        {
            var state = NextPooledState();

            // --- Axes ---
            // Raw joystick mode reads every axis the device actually exposes, not
            // PadForge's presentation count. For a gamepad-opened device NumAxes is
            // clamped to the standardized 6, so a device carrying extra analog axes
            // (a DsHidMini GPJ DS3 node reports 8: axes 4-7 are the face-button
            // pressures) would drop everything past axis 5 in raw mode. Drive the
            // read off RawAxisCount (SDL's true SDL_GetNumJoystickAxes) whenever the
            // device has surfaced extra generic axes. Sensor devices (Wii / Joy-Con)
            // stay on NumAxes so their non-settling camera axes are not pulled into
            // Axis[] (their dedicated readers own those), and raw-opened joysticks
            // already have NumAxes == RawAxisCount so this is a no-op for them.
            // First MaxAxis axes go into Axis[], overflow goes into Sliders[].
            int effectiveAxes = HasExtraGenericAxes ? RawAxisCount : NumAxes;
            int axisCount = Math.Min(effectiveAxes, CustomInputState.MaxAxis + CustomInputState.MaxSliders);
            for (int i = 0; i < axisCount; i++)
            {
                short raw = SDL_GetJoystickAxis(Joystick, i);
                // Convert signed SDL range to unsigned: -32768→0, 0→32768, 32767→65535
                int unsigned = (ushort)(raw - short.MinValue);

                if (i < CustomInputState.MaxAxis)
                {
                    state.Axis[i] = unsigned;
                }
                else
                {
                    int sliderIndex = i - CustomInputState.MaxAxis;
                    if (sliderIndex < CustomInputState.MaxSliders)
                        state.Sliders[sliderIndex] = unsigned;
                }
            }

            // --- Hats (POV) ---
            int hatCount = Math.Min(NumHats, state.Povs.Length);
            for (int i = 0; i < hatCount; i++)
            {
                byte hat = SDL_GetJoystickHat(Joystick, i);
                state.Povs[i] = HatToCentidegrees(hat);
            }

            // --- Buttons ---
            // Prefer RawButtonCount so devices with more raw HID buttons than
            // the 22 standardized gamepad slots (e.g., flight sticks, fight
            // sticks, force-raw DS3 via DsHidMini) populate every native
            // button. NumButtons (22) is the standardized-range cap and is
            // only the fallback when RawButtonCount is unavailable.
            int btnCount = Math.Min(
                RawButtonCount > 0 ? RawButtonCount : NumButtons,
                state.Buttons.Length);
            for (int i = 0; i < btnCount; i++)
            {
                state.Buttons[i] = SDL_GetJoystickButton(Joystick, i);
            }
            // The rows a Wii Remote with an extension lists for its own buttons
            // read in the forced raw mode too.
            if (HasWiiRemoteButtons)
                for (int i = 0; i < WiiRemoteIdentity.OwnButtonCount; i++)
                    state.Buttons[WiiRemoteIdentity.OwnButtonsPosition + i] =
                        SDL_GetJoystickButton(Joystick, WiiRemoteIdentity.OwnButtonsRaw + i);
            _unmappedRawInputs?.CopyFromRaw(state);

            // --- Sensors ---
            // A device opened as a joystick only, and a gamepad read raw
            // through ForceRaw, whose Gyro group stays live. Joystick is the
            // gamepad's own joystick for the latter, and the gamepad sensor
            // calls are these calls on it (SDL_gamepad.c).
            if (HasGyro)
                SDL_GetJoystickSensorData(Joystick, SDL_SENSOR_GYRO, state.Gyro, 3);
            if (HasAccel)
                SDL_GetJoystickSensorData(Joystick, SDL_SENSOR_ACCEL, state.Accel, 3);
            if (HasAccelAux)
                SDL_GetJoystickSensorData(Joystick, SDL_SENSOR_ACCEL_L, state.AccelAux, 3);
            if (HasGyroAux)
                SDL_GetJoystickSensorData(Joystick, SDL_SENSOR_GYRO_L, state.GyroAux, 3);

            return state;
        }

        // ─────────────────────────────────────────────
        //  Rumble (SDL only)
        //
        //  SDL caps the duration of one rumble call at 0xFFFF ms
        //  (SDL_MAX_RUMBLE_DURATION_MS, SDL_sysjoystick.h:294), and its
        //  update loop stops the motors once that time runs out
        //  (SDL_joystick.c:1678-1681, the trigger motors at :1691-1694).
        //  PadForge holds a level until it changes, as XInput does, so a
        //  call made with uint.MaxValue is held here and renewed before the
        //  cap (RenewHeldRumble, #572). A call that repeats the level SDL
        //  holds only moves the end time and never reaches the driver
        //  (SDL_joystick.c:3226-3229, :3272-3274, and SDL_gamepad.c:4965
        //  for the trigger motors), so a renewal sends the device nothing.
        // ─────────────────────────────────────────────

        /// <summary>SDL's cap on one rumble call in milliseconds,
        /// SDL_MAX_RUMBLE_DURATION_MS (SDL_sysjoystick.h:294).</summary>
        internal const uint SdlRumbleCapMs = 0xFFFF;

        /// <summary>How old a held level gets before it is renewed: half of
        /// SDL's cap, so a late poll still lands well inside it.</summary>
        internal const long RumbleRenewAfterMs = SdlRumbleCapMs / 2;

        /// <summary>A level SDL holds for this device that has to outlast
        /// one call, and when SDL last took it.</summary>
        private struct HeldRumble
        {
            internal bool On;
            internal ushort A, B;
            internal long At;

            /// <summary>The hold a call leaves: a nonzero level asked for
            /// longer than SDL's cap is held, anything else is not.</summary>
            internal static HeldRumble After(ushort a, ushort b, uint durationMs, long now) => new()
            {
                On = durationMs > SdlRumbleCapMs && (a != 0 || b != 0),
                A = a,
                B = b,
                At = now,
            };
        }

        private readonly object _rumbleSync = new();
        private HeldRumble _heldRumble, _heldTriggerRumble;

        /// <summary>Who plays this pad's rumble in SDL's place, or null for
        /// SDL (<see cref="GiveRumbleTo"/>).</summary>
        private Action<ushort, ushort> _rumbleWriter;

        private int _zeroSideRumbles;

        /// <summary>How many rumble calls SDL took with a side at zero. Each
        /// one that changes SDL's level empties the sample buffer of that grip
        /// on a 2026 Steam Controller, whose haptic stream looks here
        /// (HapticToneService). Any thread.</summary>
        public int ZeroSideRumbles => System.Threading.Volatile.Read(ref _zeroSideRumbles);

        /// <summary>The SDL calls and the clock the rumble path uses. Tests
        /// replace them.</summary>
        internal Func<IntPtr, ushort, ushort, uint, bool> RumbleJoystickCall = SDL_RumbleJoystick;
        internal Func<IntPtr, ushort, ushort, uint, bool> RumbleTriggersCall = SDL_RumbleGamepadTriggers;
        internal Func<long> RumbleClock = () => Environment.TickCount64;

        /// <summary>Every level of the main motors goes to SDL through here,
        /// under <see cref="_rumbleSync"/>.</summary>
        private bool SdlRumble(ushort lowFreq, ushort highFreq, uint durationMs)
        {
            bool sent = RumbleJoystickCall(Joystick, lowFreq, highFreq, durationMs);
            if (sent && (lowFreq == 0 || highFreq == 0)) System.Threading.Interlocked.Increment(ref _zeroSideRumbles);
            return sent;
        }

        /// <summary>Steam Deck (Valve 0x28DE:0x1205) rumble headroom.
        /// Discussion #179 brackets a 16-bit wrap in the firmware's
        /// 0xEB rumble-emulation gain stage: intensity 83% (54,394)
        /// still rises, 84% (55,049) collapses to ~1%, so a downstream
        /// multiplier in (1.1905, 1.2048] wraps the product past
        /// 65,535. Neither our chain (fully clamped) nor SDL's Deck
        /// driver (verbatim Uint16 pass-through into
        /// MsgSimpleRumbleCmd, SDL_hidapi_steamdeck.c:420-438) nor the
        /// Linux hid-steam driver (verbatim magnitudes, same
        /// left_gain=2/right_gain=0 pair, hid-steam.c
        /// steam_haptic_rumble) scales the value, so the wrap lives
        /// past the wire. The ceiling is 54,394, the reporter's
        /// hardware-PROVEN rising point (the bracket leaves
        /// 54,395-55,049 untested, so anything higher could still
        /// wrap at full slider). Pre-scaling keeps the whole range
        /// monotonic: 100% maps to 54,394, which the firmware's ~1.2x
        /// stage lands near actual full strength. Hypothesis-under-test
        /// against closed firmware, derived from the reporter's
        /// empirical bracket.</summary>
        private const double DeckRumbleHeadroom = 54394.0 / 65535.0;

        private bool IsSteamDeck => VendorId == 0x28DE && ProductId == 0x1205;

        /// <summary>Gen-1 Steam Controller (CHELL 0x1101, wired D0G 0x1102,
        /// BT D0G 0x1105/0x1106, dongle 0x1142), the same PID set
        /// HapticToneService gates on. Its driver is the ONLY one that
        /// encodes a pad click in touchpad pressure: 0.5 for a finger down
        /// plus another 0.5 when clicked (SDL_hidapi_steam.c 1730-1732 and
        /// 1750-1752). Every other driver sends a flat 1.0 for a plain touch
        /// (ps4 1055, ps5 1436, shield 368) or a raw analog value (sinput
        /// 1030), so a pressure-derived click must never be inferred for
        /// them.</summary>
        private bool IsSteamControllerGen1 => VendorId == 0x28DE
            && ProductId is 0x1101 or 0x1102 or 0x1105 or 0x1106 or 0x1142;

        /// <summary>
        /// Sends rumble to the device via SDL_RumbleJoystick.
        /// </summary>
        /// <param name="lowFreq">Low-frequency (heavy) motor intensity (0–65535).</param>
        /// <param name="highFreq">High-frequency (light) motor intensity (0–65535).</param>
        /// <param name="durationMs">Rumble duration in milliseconds.</param>
        /// <returns>True if rumble was applied successfully.</returns>
        public bool SetRumble(ushort lowFreq, ushort highFreq, uint durationMs = uint.MaxValue)
        {
            if (!HasRumble || Joystick == IntPtr.Zero)
                return false;

            // A Padix PSX/USB converter's motors belong to PadForge's own
            // writer (PadixConverterRawHidWriter). With Buffalo's effect plug-in
            // installed, SDL's DirectInput rumble would load that plug-in into
            // the process and start a pulsed Sine effect beside the direct
            // report, a second writer on the same motors. Every SDL rumble call
            // for these devices is inert, including the zero at shutdown (#440).
            if (PadixConverterIdentity.IsPlayStationConverter(VendorId, ProductId))
                return false;

            // A Bliss-Box port's motors belong to the adapter's own commands
            // while Read Bliss-Box Adapters is on (#469). SDL's DirectInput
            // path would average both motors into one sine effect beside them.
            if (BlissBoxApi.OwnsRumble(VendorId, ProductId))
                return false;

            if (IsSteamDeck)
            {
                lowFreq = (ushort)(lowFreq * DeckRumbleHeadroom);
                highFreq = (ushort)(highFreq * DeckRumbleHeadroom);
            }

            // Under the lock the renewal takes, so a renewal never puts back
            // a level this call just replaced.
            lock (_rumbleSync)
            {
                if (_rumbleWriter is { } writer)
                {
                    writer(lowFreq, highFreq);
                    _heldRumble = HeldRumble.After(lowFreq, highFreq, durationMs, RumbleClock());
                    return true;
                }
                bool sent = SdlRumble(lowFreq, highFreq, durationMs);
                // A refused call leaves SDL's level as it was, and the hold
                // with it.
                if (sent) _heldRumble = HeldRumble.After(lowFreq, highFreq, durationMs, RumbleClock());
                return sent;
            }
        }

        /// <summary>Sets the impulse-trigger motors through SDL's gamepad
        /// handle, held past SDL's cap like <see cref="SetRumble"/>.</summary>
        public bool SetTriggerRumble(ushort left, ushort right, uint durationMs = uint.MaxValue)
        {
            if (GameController == IntPtr.Zero)
                return false;
            lock (_rumbleSync)
            {
                bool sent = RumbleTriggersCall(GameController, left, right, durationMs);
                if (sent) _heldTriggerRumble = HeldRumble.After(left, right, durationMs, RumbleClock());
                return sent;
            }
        }

        /// <summary>Asks SDL for a held level again before SDL's cap ends it
        /// (#572). Whatever set the level, a slot's force, a Remote Link
        /// peer's relayed frame or a Bliss-Box hand-back, the device keeps it
        /// until the next call changes it. A renewal that SDL refuses is
        /// tried again a half cap later rather than on every poll.</summary>
        public void RenewHeldRumble()
        {
            long now = RumbleClock();
            lock (_rumbleSync)
            {
                if (_heldRumble.On && _rumbleWriter == null && now - _heldRumble.At >= RumbleRenewAfterMs)
                {
                    if (Joystick != IntPtr.Zero)
                        SdlRumble(_heldRumble.A, _heldRumble.B, uint.MaxValue);
                    _heldRumble.At = now;
                }
                if (_heldTriggerRumble.On && now - _heldTriggerRumble.At >= RumbleRenewAfterMs)
                {
                    if (GameController != IntPtr.Zero)
                        RumbleTriggersCall(GameController, _heldTriggerRumble.A, _heldTriggerRumble.B, uint.MaxValue);
                    _heldTriggerRumble.At = now;
                }
            }
        }

        /// <summary>Hands the pad's rumble to somebody who plays it in SDL's
        /// place: the 2026 Steam Controller's grips play it among the haptic
        /// samples (HapticToneService), and SDL's own rumble report would
        /// stop those. From here on every level goes to
        /// <paramref name="writer"/>, the one in force first. It is called
        /// under the lock that orders the levels, so it only takes note of
        /// them, and it hears no duration, since every level PadForge sets
        /// holds until the next one. A rumble SDL was playing is
        /// stopped.</summary>
        public void GiveRumbleTo(Action<ushort, ushort> writer)
        {
            lock (_rumbleSync)
            {
                if (_rumbleWriter == writer) return;
                if (_rumbleWriter == null && _heldRumble.On && Joystick != IntPtr.Zero) SdlRumble(0, 0, 0);
                _rumbleWriter = writer;
                if (_heldRumble.On) writer(_heldRumble.A, _heldRumble.B);
            }
        }

        /// <summary>Gives the rumble back to SDL, which goes on with the
        /// level in force. Nothing happens once somebody else has it, or the
        /// pad was closed.</summary>
        public void TakeRumbleFrom(Action<ushort, ushort> writer)
        {
            lock (_rumbleSync)
            {
                if (_rumbleWriter != writer) return;
                _rumbleWriter = null;
                if (!_heldRumble.On || Joystick == IntPtr.Zero) return;
                SdlRumble(_heldRumble.A, _heldRumble.B, uint.MaxValue);
                _heldRumble.At = RumbleClock();
            }
        }

        /// <summary>
        /// Player-identity idle floor (#191): pushes the 0-based player
        /// index into SDL so drivers with player LEDs light them (Switch
        /// family subcommand 0x30, Wii's 4-LED map, Switch 2's bulk
        /// command). ALLOWLISTED to Nintendo (VID 0x057E): SDL's PS4/PS5
        /// drivers respond to this call by writing their own player
        /// lightbar defaults, which would fight PadForge's sole-writer
        /// Sony dispatcher, and every other Windows backend is a no-op
        /// stub (the Xbox 360 ring is owned by the OS XUSB driver with
        /// no public setter). Known limit: SDL's combined Joy-Con pair
        /// driver has an empty SetDevicePlayerIndex, so a paired set
        /// (synthetic PID 0x2008) is a silent no-op until the fork
        /// carries a forward-to-children patch. Singles, Pro, Switch 2,
        /// and Wii light correctly.
        ///
        /// The DualShock 3 (Sony 0x054C:0x0268) is also allowed, but ONLY on the USB
        /// SXS path: SDL's sixaxis driver lights LED 1-4 from the player index
        /// (SDL_hidapi_ps3.c HIDAPI_DriverPS3_UpdateLEDsSonySixaxis, effects[8 - idx]=1).
        /// The Bluetooth DS3 shares the same VID/PID but is an SDL *virtual* joystick
        /// whose LED is owned by Ds3DirectService.SetPlayerNumber, so it is excluded
        /// here to keep exactly one writer per transport. Not opened to other Sony PIDs:
        /// SDL's PS4/PS5 drivers would fight the sole-writer Sony dispatcher.
        ///
        /// SInput pads (#584) are allowed too. SDL gives every gamepad a player
        /// index of its own when it is added (SDL_joystick.c:3656-3661) and the
        /// SInput driver sends it to the pad's player LED, plus one, when the pad
        /// opens (SDL_hidapi_sinput.c:685-703), so without this call the LED shows
        /// SDL's connection order rather than the slot.
        /// </summary>
        public bool SetPlayerIndex(int playerIndex)
        {
            if (Joystick == IntPtr.Zero) return false;
            if (VendorId == 0x057E || SInputControllerIdentity.IsSInput(VendorId, ProductId))
                return SDL_SetJoystickPlayerIndex(Joystick, playerIndex);
            if (VendorId == 0x054C && ProductId == 0x0268 &&
                !SDL_IsJoystickVirtual(SdlInstanceId))
                return SDL_SetJoystickPlayerIndex(Joystick, playerIndex);
            return false;
        }

        /// <summary>
        /// HOME button LED brightness for the Switch family (#226, the
        /// #209 Guide LED's Nintendo lane). Mechanism only: the family
        /// gate lives in SwitchHomeLedSetter, whose worker is the sole
        /// caller. SDL routes this to
        /// HIDAPI_DriverSwitch_SetJoystickLED, which scales max(r,g,b)
        /// onto 0-100 and holds subcommand 0x38's 4-bit intensity steady
        /// (SDL_hidapi_switch.c SetHomeLED), so an equal-RGB write
        /// carries plain brightness. The combined pair driver forwards
        /// to both children and the right Joy-Con acts
        /// (SDL_hidapi_combined.c). Devices without the home LED refuse
        /// inside SDL's own type check and return false. The subcommand
        /// ACK wait in the Switch driver blocks the caller ~30-100 ms
        /// while holding SDL's global joystick lock, so call this from a
        /// dedicated worker, never the poll or UI thread. A stale
        /// closed handle fails safely (SDL_joystick.c
        /// CHECK_JOYSTICK_MAGIC is an SDL_ObjectValid lookup, not a
        /// deref).
        /// </summary>
        public bool SetHomeLedBrightness(int percent)
        {
            if (Joystick == IntPtr.Zero) return false;
            byte v = HomeLedPercentToByte(percent);
            return SDL_SetJoystickLED(Joystick, v, v, v);
        }

        /// <summary>0-100 percent to the equal-RGB LED byte. Ceiling is
        /// deliberate: SDL recovers percent as (int)((v / 255.0f) *
        /// 100.0f) (SDL_hidapi_switch.c
        /// HIDAPI_DriverSwitch_SetJoystickLED), and v = ceil(p * 2.55)
        /// makes that round-trip exact for every p in 0..100 (v/2.55 sits
        /// in [p, p + 0.4), so the truncation lands on p), where plain
        /// rounding slips to p-1 on some values (99 to 98).</summary>
        internal static byte HomeLedPercentToByte(int percent)
        {
            percent = Math.Clamp(percent, 0, 100);
            return (byte)Math.Ceiling(percent * 255 / 100.0);
        }

        /// <summary>
        /// Stops all rumble on the device.
        /// </summary>
        public bool StopRumble()
        {
            return SetRumble(0, 0, 0);
        }

        /// <summary>Stops a rumble SDL started, past the gate that keeps SDL
        /// off a port whose motors PadForge writes itself. For the moment a
        /// Bliss-Box port's motors pass to the adapter's commands, so an
        /// effect SDL started before is not left running (#469). On a GPA the
        /// stop itself can reach a one-motor pad's command-5 routine, which
        /// the port's session clears in its first step with report 17 read
        /// (BlissBoxRuntime.TakeMotors). False when SDL refused the stop, true
        /// when it took it or there was nothing to stop.</summary>
        public bool StopSdlRumble()
        {
            if (Joystick == IntPtr.Zero || !_hasRumble)
                return true;
            lock (_rumbleSync)
            {
                bool stopped = SdlRumble(0, 0, 0);
                if (stopped) _heldRumble = default;
                return stopped;
            }
        }

        // ─────────────────────────────────────────────
        //  GUID construction
        // ─────────────────────────────────────────────

        /// <summary>
        /// Builds a synthetic product GUID from VID and PID.
        /// Used for device identification and settings matching.
        ///
        /// Layout (16 bytes):
        ///   bytes[0..1] = VID (little-endian)
        ///   bytes[2..3] = PID (little-endian)
        ///   bytes[4..15] = 0x00
        ///
        /// NOTE: This does NOT include the "PIDVID" signature at bytes 10-15.
        /// The PIDVID signature is only present in real DirectInput product GUIDs
        /// for XInput-over-DirectInput wrapper devices. Since we use SDL (not raw
        /// DirectInput), we detect XInput devices via SDL hints and VID/PID checks.
        /// </summary>
        public static Guid BuildProductGuid(ushort vid, ushort pid)
        {
            byte[] bytes = new byte[16];

            // VID in little-endian at bytes 0-1.
            bytes[0] = (byte)(vid & 0xFF);
            bytes[1] = (byte)((vid >> 8) & 0xFF);

            // PID in little-endian at bytes 2-3.
            bytes[2] = (byte)(pid & 0xFF);
            bytes[3] = (byte)((pid >> 8) & 0xFF);

            // Remaining bytes are zero — no PIDVID signature.

            return new Guid(bytes);
        }

        /// <summary>
        /// Builds a deterministic instance GUID for a physical device.
        /// Priority: VID+PID+Serial (stable across reboots for BT devices),
        /// then device path, then VID+PID+SDL instance ID as last resort.
        /// </summary>
        public static Guid BuildInstanceGuid(string devicePath, ushort vid, ushort pid, uint instanceId, string serial = null, string sdlGuid = null)
        {
            string identifier;
            bool isXInputPath = devicePath != null
                && devicePath.StartsWith("XInput#", StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(serial))
            {
                // Best: serial number (e.g. BT MAC) is stable across reboots/re-pairs.
                identifier = $"serial:{vid:X4}:{pid:X4}:{serial}";
            }
            else if (isXInputPath)
            {
                // SDL's "XInput#N" path is slot-dependent and SDL's GUID is
                // derived from a name that includes the slot number, so
                // neither is a stable identifier across slot reshuffles.
                // Look up the physical PnP instance for this VID/PID
                // (filtering out HIDMaestro-parented virtuals) — that path
                // contains the BT MAC or USB hub/port address and is
                // completely slot-independent.
                //
                // PadForge's SDL3 fork filters HIDMaestro virtual XInput slots
                // out of enumeration, so any XInput#N that reaches here is a
                // real controller. Resolve to the physical HID child's stable
                // PnP path (BT MAC / USB hub+port) so the identity survives
                // xinputhid slot reshuffles.
                //
                // Multi-match disambiguation: with two same-model controllers
                // (e.g. two Xbox Series BT pads paired at once), FindAll
                // returns both candidates in a deterministic order. We pick
                // by parsing the slot index out of the SDL XInput#N path so
                // each slot consistently maps to one of the two physicals,
                // and append :slot{slot} to the identifier so the two never
                // hash to the same GUID. Each PadForge entry binds to a slot;
                // when xinputhid reshuffles which physical sits in which slot
                // (reconnect, repair, USB hub event), per-pad settings follow
                // the slot — that's just XInput's behavior for same-model
                // duplicates, since the API doesn't expose a per-physical
                // signal for them.
                IReadOnlyList<string> candidates;
                try { candidates = StableXInputInstance.FindAll(vid, pid); }
                catch { candidates = Array.Empty<string>(); }

                if (candidates.Count > 0)
                {
                    int slot = ParseXInputSlot(devicePath);
                    int idx = candidates.Count == 1
                        ? 0
                        : (slot >= 0 ? Math.Min(slot, candidates.Count - 1) : 0);
                    string physicalPath = candidates[idx];

                    identifier = candidates.Count > 1
                        ? $"pnp:{physicalPath}:slot{(slot >= 0 ? slot : idx)}"
                        : $"pnp:{physicalPath}";
                }
                else if (!string.IsNullOrEmpty(sdlGuid) && !sdlGuid.All(c => c == '0'))
                {
                    identifier = $"sdlguid:{sdlGuid}";
                }
                else
                {
                    identifier = $"{devicePath}:{vid:X4}:{pid:X4}";
                }
            }
            else if (!string.IsNullOrEmpty(devicePath))
            {
                // Include VID/PID so different hardware sharing the same
                // path (e.g. two different Xbox controllers in XInput#0)
                // gets distinct identity.
                identifier = $"{devicePath}:{vid:X4}:{pid:X4}";
            }
            else if (!string.IsNullOrEmpty(sdlGuid) && !sdlGuid.All(c => c == '0'))
            {
                // No device path and no serial (an SDL virtual joystick like the DS3
                // bridge). SDL's joystick GUID is stable across reconnects (derived from
                // bus/vendor/product/name), whereas the instance id is session-specific
                // and shifts on every reattach, re-minting the identity and silently
                // dropping the slot mapping (the input stops passing through even though
                // the device previews live). Use the stable GUID.
                identifier = $"sdlguid:{sdlGuid}";
            }
            else
            {
                // Last resort: session-specific SDL instance ID.
                identifier = $"sdl:{vid:X4}:{pid:X4}:{instanceId}";
            }

            using (var md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(identifier));
                return new Guid(hash);
            }
        }

        /// <summary>
        /// Extracts the slot index from an SDL XInput-shaped device path
        /// (e.g. "XInput#0" → 0, "XInput#3" → 3). Returns -1 when the path
        /// doesn't match the expected shape. Used by
        /// <see cref="BuildInstanceGuid"/> to map SDL's slot numbering onto
        /// the lexicographically-sorted physical-instance list when more
        /// than one same-model controller is present.
        /// </summary>
        private static int ParseXInputSlot(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath)) return -1;
            const string prefix = "XInput#";
            if (!devicePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return -1;

            int start = prefix.Length;
            int end = start;
            while (end < devicePath.Length && devicePath[end] >= '0' && devicePath[end] <= '9')
                end++;
            if (end == start) return -1;

            return int.TryParse(devicePath.AsSpan(start, end - start), out int slot) ? slot : -1;
        }

        // ─────────────────────────────────────────────
        //  Device objects enumeration
        // ─────────────────────────────────────────────

        /// <summary>True when the last <see cref="GetDeviceObjects"/> found a
        /// joystick Raw Input's pump had not read yet, so a relative value
        /// DirectInput left out may be missing from its objects until they
        /// are read again (InputManager's device sweep).</summary>
        public bool RelativeAxesUnread { get; private set; }

        /// <summary>
        /// Builds an array of <see cref="DeviceObjectItem"/> describing each axis,
        /// hat, and button on the device. This is the SDL equivalent of
        /// DirectInput's GetObjects() call.
        ///
        /// Axes 0–5 are assigned the standard type GUIDs (XAxis, YAxis, ZAxis,
        /// RxAxis, RyAxis, RzAxis). Remaining axes get Slider GUIDs.
        /// Hats get PovController GUIDs. Buttons get Button GUIDs.
        /// </summary>
        public DeviceObjectItem[] GetDeviceObjects()
        {
            var items = BuildDeviceObjects();
            // A controller's relative values that SDL's DirectInput left out
            // (#600) follow SDL's axes as axes of PadForge's own, read from the
            // device's HID reports (RelativeHidAxes), so a spinner or a
            // trackball can be marked as moving relatively. Only what Raw
            // Input's pump has read is asked: a controller it has not read
            // yet lists none, and its objects are read again once it has
            // (RelativeAxesUnread).
            RelativeAxesUnread = false;
            if (GameController == IntPtr.Zero && !string.IsNullOrEmpty(SdlDevicePath))
            {
                int leftOut = 0;
                try
                {
                    if (!PadForge.Engine.Common.RelativeHidAxes.TryLeftOutRelative(SdlDevicePath, RawAxisCount, out leftOut))
                        RelativeAxesUnread = true;
                }
                catch { }
                leftOut = Math.Min(leftOut, Math.Max(0, CustomInputState.MaxAxis - RawAxisCount));
                if (leftOut > 0)
                {
                    var grown = new DeviceObjectItem[items.Length + leftOut];
                    Array.Copy(items, grown, items.Length);
                    for (int j = 0; j < leftOut; j++)
                    {
                        int axis = RawAxisCount + j;
                        grown[items.Length + j] = new DeviceObjectItem
                        {
                            InputIndex = axis,
                            ObjectTypeGuid = ObjectGuid.ZAxis,
                            Name = $"Axis {axis}",
                            ObjectType = DeviceObjectTypeFlags.RelativeAxis,
                            Offset = axis * 4,
                        };
                    }
                    items = grown;
                }
            }
            // A Bliss-Box port read raw carries the names of the controller
            // plugged into it, and its pressure axes and arrow buttons, from
            // the App's API sidecar (issue #469). One seam here keeps every
            // place that fills DeviceObjects in step.
            if (GameController == IntPtr.Zero
                && BlissBoxProtocol.IsPort(VendorId, ProductId)
                && BlissBoxApi.DeviceObjectsProvider is { } provide)
            {
                try { items = provide(this, items) ?? items; }
                catch { /* the joystick's own names stand */ }
            }
            return items;
        }

        private DeviceObjectItem[] BuildDeviceObjects()
        {
            int btnCount = Math.Max(NumButtons, RawButtonCount);
            int remoteButtons = HasWiiRemoteButtons ? WiiRemoteIdentity.OwnButtonCount : 0;
            // Extra generic axes (issue #193): raw joystick axes beyond the six
            // standardized gamepad axes, surfaced only for HasExtraGenericAxes
            // devices. Reserve their slots so the emit loop below can't overrun.
            int extraAxisCount = HasExtraGenericAxes
                ? Math.Max(0, Math.Min(RawAxisCount, CustomInputState.MaxAxis) - NumAxes)
                : 0;
            int totalObjects = NumAxes + extraAxisCount + NumHats + btnCount + remoteButtons
                + (_unmappedRawInputs == null ? 0 : _unmappedRawInputs.Axes.Length + _unmappedRawInputs.Buttons.Length);
            var items = new DeviceObjectItem[totalObjects];
            int index = 0;

            // Well-known axis GUIDs for the first 6 axes (matching DirectInput convention).
            Guid[] standardAxisGuids = new Guid[]
            {
                ObjectGuid.XAxis,
                ObjectGuid.YAxis,
                ObjectGuid.ZAxis,
                ObjectGuid.RxAxis,
                ObjectGuid.RyAxis,
                ObjectGuid.RzAxis
            };

            bool isGamepad = GameController != IntPtr.Zero;

            // --- Axes ---
            // For SDL3-recognized gamepads, skip standard axis positions the
            // device doesn't physically have (asked via SDL_GamepadHasAxis),
            // mirroring the button gate below. DeviceObjects is the capability
            // list CreateDefaultPadSetting's HasAxis() trusts, so a stickless
            // gamepad must not advertise phantom Left/Right Stick axes (which
            // read as a dead center). Raw joystick devices (isGamepad=false)
            // keep the flat enumeration unchanged.
            for (int i = 0; i < NumAxes; i++)
            {
                if (isGamepad && i < standardAxisGuids.Length)
                {
                    int sdlAxis = GamepadAxisForPosition(i);
                    if (sdlAxis < 0 || !SDL_GamepadHasAxis(GameController, sdlAxis))
                        continue;
                }

                var item = new DeviceObjectItem();
                item.InputIndex = i;

                if (i < standardAxisGuids.Length)
                {
                    item.ObjectTypeGuid = standardAxisGuids[i];
                    item.Name = isGamepad ? GetGamepadAxisName(i) : GetStandardAxisName(i);
                }
                else if (i < CustomInputState.MaxAxis)
                {
                    // Raw-opened joystick axes 6..23 land in Axis[] (GetJoystickState
                    // stores axis i in Axis[i] for i<24), so surface them as the Axis
                    // family ("Axis N"). The old Slider label routed them to the
                    // "Slider N" descriptor, which reads Sliders[] (written in exactly
                    // one place, GetJoystickState, only from raw axes 24+), so
                    // every axis past the standard six was DEAD on any device with
                    // fewer than 25 axes: flight sticks, wheels, HOTAS throttles. This
                    // is the raw-open counterpart to the gamepad extra-axis emit
                    // (issue #193). A non-Slider axis GUID keeps IsAxis true /
                    // IsSlider false. Only reached for isGamepad==false (a gamepad's
                    // NumAxes is 6, so its 6+ axes come from the #193 extra loop).
                    item.ObjectTypeGuid = ObjectGuid.ZAxis;
                    item.Name = $"Axis {i}";
                }
                else
                {
                    // True overflow: axes 24+ are the only ones GetJoystickState
                    // stores in Sliders[], so they keep the Slider family. Key
                    // InputIndex and the name on the Sliders[] STORAGE index
                    // (i - MaxAxis, 0..7), not the raw axis number: the
                    // "Slider N" descriptor reads state.Sliders[N], so a
                    // raw-axis-numbered descriptor ("Slider 24") fails the
                    // idx < MaxSliders guard and reads dead while the live
                    // value sits in Sliders[0..7]. The type gate (IsSlider vs
                    // IsAxis) keeps these from colliding with the axis
                    // objects that share low InputIndex values.
                    item.InputIndex = i - CustomInputState.MaxAxis;
                    item.ObjectTypeGuid = ObjectGuid.Slider;
                    item.Name = $"Slider {i - CustomInputState.MaxAxis}";
                }

                item.ObjectType = DeviceObjectTypeFlags.AbsoluteAxis;
                item.Offset = i * 4; // Simulated offset for identification.
                items[index++] = item;
            }

            // --- Extra generic axes (issue #193) ---
            // Raw joystick axes beyond the standardized six, emitted as the Axis
            // family (a non-Slider axis GUID: IsAxis stays true, IsSlider false) so
            // they round-trip through state.Axis[] via the "Axis N" descriptor
            // instead of the dead Slider path. A separate loop keeps the standard
            // axis loop and the hat/button Offset bases above unchanged; runs only
            // for HasExtraGenericAxes devices, where NumAxes is the gamepad 6.
            if (HasExtraGenericAxes)
            {
                int end = Math.Min(RawAxisCount, CustomInputState.MaxAxis);
                for (int i = NumAxes; i < end; i++)
                {
                    // Skip slots the report layout numbers but no hardware
                    // drives, the same gate ComputeSupportedAxisIndices
                    // applies. DeviceObjects is the capability list
                    // CreateDefaultPadSetting's HasAxis() trusts, so a phantom
                    // here becomes a mapping target that reads dead forever.
                    if (!IsRealExtraAxis(i)) continue;

                    var item = new DeviceObjectItem();
                    item.InputIndex = i;
                    item.ObjectTypeGuid = ObjectGuid.ZAxis; // any non-Slider axis GUID; only IsSlider is derived from it
                    item.Name = $"Axis {i}";
                    item.ObjectType = DeviceObjectTypeFlags.AbsoluteAxis;
                    item.Offset = i * 4;
                    items[index++] = item;
                }
            }

            // The raw axes below 6 that the mapping leaves out, at the
            // positions GetGamepadState gives them.
            foreach (int raw in _unmappedRawInputs?.Axes ?? Array.Empty<int>())
            {
                int position = UnmappedRawInputs.AxesPosition + raw;
                items[index++] = new DeviceObjectItem
                {
                    InputIndex = position,
                    ObjectTypeGuid = ObjectGuid.ZAxis,
                    Name = $"Axis {position}",
                    ObjectType = DeviceObjectTypeFlags.AbsoluteAxis,
                    Offset = position * 4,
                };
            }

            // --- Hats ---
            for (int i = 0; i < NumHats; i++)
            {
                var item = new DeviceObjectItem();
                item.InputIndex = i;
                item.ObjectTypeGuid = ObjectGuid.PovController;
                item.Name = isGamepad ? "D-Pad"
                    : NumHats == 1 ? "POV" : $"POV {i}";
                item.ObjectType = DeviceObjectTypeFlags.PointOfViewController;
                item.Offset = (NumAxes + i) * 4;
                items[index++] = item;
            }

            // --- Buttons ---
            // For SDL3-recognized gamepads, skip every standardized position
            // the device doesn't physically have (asked via
            // SDL_GamepadHasButton) so an Xbox 360 doesn't show "Misc 1" /
            // "Right Paddle 1" in the dropdown and a Move Navigation doesn't
            // show Square, Triangle, R1, Select, Start or R3. Positions 0-10
            // were once assumed universal; a partial pad declares a sparse
            // gamepad mask and SDL answers for those exactly as it does for
            // 11-21. Raw joystick devices (isGamepad=false) keep the flat
            // "Button N" enumeration unchanged.
            for (int i = 0; i < btnCount; i++)
            {
                bool include = true;
                if (isGamepad && i <= 21)
                {
                    int sdlButton = GamepadButtonForPosition(i);
                    include = sdlButton >= 0 && SDL_GamepadHasButton(GameController, sdlButton);
                }
                else if (isGamepad && _mappedRawButtonIndices != null)
                {
                    include = !_mappedRawButtonIndices.Contains(i);
                }
                if (!include) continue;

                var item = new DeviceObjectItem();
                item.InputIndex = i;
                item.ObjectTypeGuid = ObjectGuid.Button;
                item.Name = (isGamepad && i < NumButtons) ? GetGamepadButtonName(i) : $"Button {i}";
                item.ObjectType = DeviceObjectTypeFlags.PushButton;
                item.Offset = (NumAxes + NumHats + i) * 4;
                items[index++] = item;
            }

            // A Wii Remote's own buttons beside its extension, at the
            // positions ReadSnapshotControls gives them.
            for (int i = 0; i < remoteButtons; i++)
            {
                int position = WiiRemoteIdentity.OwnButtonsPosition + i;
                items[index++] = new DeviceObjectItem
                {
                    InputIndex = position,
                    ObjectTypeGuid = ObjectGuid.Button,
                    Name = $"Button {position}",
                    ObjectType = DeviceObjectTypeFlags.PushButton,
                    Offset = (NumAxes + NumHats + position) * 4,
                };
            }

            // The raw buttons below 22 that the mapping leaves out, likewise.
            foreach (int raw in _unmappedRawInputs?.Buttons ?? Array.Empty<int>())
            {
                int position = UnmappedRawInputs.ButtonsPosition + raw;
                items[index++] = new DeviceObjectItem
                {
                    InputIndex = position,
                    ObjectTypeGuid = ObjectGuid.Button,
                    Name = $"Button {position}",
                    ObjectType = DeviceObjectTypeFlags.PushButton,
                    Offset = (NumAxes + NumHats + position) * 4,
                };
            }

            // Trim if we skipped any axis or button. The caller iterates Length
            // and can't have nulls. index is the exact count actually written.
            if (index < items.Length)
            {
                var trimmed = new DeviceObjectItem[index];
                Array.Copy(items, trimmed, index);
                return trimmed;
            }
            return items;
        }

        /// <summary>
        /// Maps the SDL joystick type to an <see cref="InputDeviceType"/> constant
        /// for device classification in the settings and UI.
        /// </summary>
        public int GetInputDeviceType()
            => InputDeviceTypeFor(JoystickType, GameController != IntPtr.Zero, VendorId, ProductId, KeptSavedRawRead);

        /// <summary>The device class for SDL's joystick type. SDL types a
        /// Bliss-Box port a gamepad by its community mapping even when
        /// PadForge opens it raw (#469), and read raw it is a joystick: the
        /// gamepad auto-map and the trigger rest rule would misread its
        /// axes and buttons. So is a joystick that keeps the raw read of its
        /// saved assignment (<see cref="KeepsSavedRawRead"/>), which SDL
        /// types a gamepad by the mapping it now has.</summary>
        internal static int InputDeviceTypeFor(SDL_JoystickType type, bool openedAsGamepad, ushort vendorId, ushort productId,
            bool keptSavedRawRead = false)
        {
            if (!openedAsGamepad && type == SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD
                && (keptSavedRawRead || BlissBoxProtocol.IsPort(vendorId, productId)))
                return InputDeviceType.Joystick;
            return type switch
            {
                SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD => InputDeviceType.Gamepad,
                SDL_JoystickType.SDL_JOYSTICK_TYPE_WHEEL => InputDeviceType.Driving,
                SDL_JoystickType.SDL_JOYSTICK_TYPE_FLIGHT_STICK => InputDeviceType.Flight,
                SDL_JoystickType.SDL_JOYSTICK_TYPE_ARCADE_STICK => InputDeviceType.Joystick,
                SDL_JoystickType.SDL_JOYSTICK_TYPE_ARCADE_PAD => InputDeviceType.Gamepad,
                SDL_JoystickType.SDL_JOYSTICK_TYPE_DANCE_PAD => InputDeviceType.Supplemental,
                SDL_JoystickType.SDL_JOYSTICK_TYPE_GUITAR => InputDeviceType.Supplemental,
                SDL_JoystickType.SDL_JOYSTICK_TYPE_DRUM_KIT => InputDeviceType.Supplemental,
                SDL_JoystickType.SDL_JOYSTICK_TYPE_THROTTLE => InputDeviceType.Flight,
                _ => InputDeviceType.Joystick
            };
        }

        // ─────────────────────────────────────────────
        //  Hat conversion
        // ─────────────────────────────────────────────

        /// <summary>
        /// Converts an SDL hat bitmask to DirectInput-style centidegrees.
        /// -1 = centered (no direction pressed).
        /// 0 = up (north), 9000 = right (east), 18000 = down (south), 27000 = left (west).
        /// Diagonal directions are at 4500, 13500, 22500, 31500.
        /// </summary>
        /// <param name="hat">SDL hat bitmask value.</param>
        /// <returns>Angle in centidegrees (0–35900) or -1 for centered.</returns>
        public static int HatToCentidegrees(byte hat)
        {
            // Strip any extraneous bits.
            hat &= 0x0F;

            return hat switch
            {
                SDL_HAT_UP => 0,
                SDL_HAT_RIGHTUP => 4500,
                SDL_HAT_RIGHT => 9000,
                SDL_HAT_RIGHTDOWN => 13500,
                SDL_HAT_DOWN => 18000,
                SDL_HAT_LEFTDOWN => 22500,
                SDL_HAT_LEFT => 27000,
                SDL_HAT_LEFTUP => 31500,
                _ => -1  // SDL_HAT_CENTERED or any other value
            };
        }

        /// <summary>
        /// Converts four D-pad booleans to DirectInput-style centidegrees.
        /// Used by <see cref="GetGamepadState"/> to synthesize a POV hat
        /// from SDL gamepad D-pad buttons.
        /// </summary>
        public static int DpadToCentidegrees(bool up, bool down, bool left, bool right)
        {
            if (up && right) return 4500;
            if (right && down) return 13500;
            if (down && left) return 22500;
            if (left && up) return 31500;
            if (up) return 0;
            if (right) return 9000;
            if (down) return 18000;
            if (left) return 27000;
            return -1; // Centered
        }

        // ─────────────────────────────────────────────
        //  HID product string fallback
        //  SDL3 doesn't always return friendly device names — some devices
        //  get a raw "0xVVVV/0xPPPP" string. We query the Windows HID
        //  product string to recover the friendly name.
        // ─────────────────────────────────────────────

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("hid.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool HidD_GetProductString(
            IntPtr hidDeviceObject, byte[] buffer, uint bufferLength);

        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        /// <summary>
        /// Checks if a device name looks like a raw VID/PID string (e.g., "0x16c0/0x05e1")
        /// that SDL3 returns for devices not in its internal database.
        /// </summary>
        private static bool IsRawVidPidName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length < 11)
                return false;

            return name.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && name.Contains('/');
        }

        /// <summary>
        /// Attempts to read the HID product string from a device path.
        /// Returns null if the path is invalid or the query fails.
        /// </summary>
        private static string TryGetHidProductString(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath))
                return null;

            try
            {
                IntPtr handle = CreateFile(
                    devicePath,
                    0,  // No access rights needed for HidD_GetProductString
                    3,  // FILE_SHARE_READ | FILE_SHARE_WRITE
                    IntPtr.Zero,
                    3,  // OPEN_EXISTING
                    0,
                    IntPtr.Zero);

                if (handle == IntPtr.Zero || handle == INVALID_HANDLE_VALUE)
                    return null;

                try
                {
                    byte[] buffer = new byte[512];
                    if (HidD_GetProductString(handle, buffer, (uint)buffer.Length))
                    {
                        // Route raw HID product strings through the
                        // sanitizer so embedded nulls / control chars /
                        // garbage bytes from cheap USB descriptors don't
                        // crash XmlSerializer at save time (issue #53).
                        return DeviceNameSanitizer.Clean(
                            Encoding.Unicode.GetString(buffer));
                    }
                    return null;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch
            {
                return null;
            }
        }

        // ─────────────────────────────────────────────
        //  Helpers
        // ─────────────────────────────────────────────

        /// <summary>
        /// Returns a human-readable name for standard axis indices 0–5 (raw joystick devices).
        /// Uses DirectInput-style naming matching joy.cpl.
        /// </summary>
        private static string GetStandardAxisName(int axisIndex)
        {
            return axisIndex switch
            {
                0 => "X Axis",
                1 => "Y Axis",
                2 => "Z Axis",
                3 => "X Rotation",
                4 => "Y Rotation",
                5 => "Z Rotation",
                _ => $"Axis {axisIndex}"
            };
        }

        /// <summary>
        /// Returns a gamepad-friendly axis name for indices 0–5.
        /// Order matches PadForge internal mapping: LX, LY, LT, RX, RY, RT.
        /// </summary>
        private static string GetGamepadAxisName(int axisIndex)
            => GamepadObjectNames.Axis(axisIndex);

        /// <summary>
        /// Returns a gamepad-friendly button name for the standardized gamepad
        /// button positions (0-10 standard + 11-21 extended). The extended
        /// positions are read via the SDL gamepad API in
        /// <see cref="GetGamepadState"/>; SDL returns false for buttons the
        /// device doesn't have, so callers should also gate inclusion in
        /// device-object enumeration on <see cref="SDL_GamepadHasButton"/>.
        /// </summary>
        private static string GetGamepadButtonName(int buttonIndex)
            => GamepadObjectNames.Button(buttonIndex);

        /// <summary>Open-time presence of extended positions 11-21 (from
        /// the SDL_GamepadHasButton probe); null before the probe runs.</summary>
        private bool[] _extButtonPresent;

        // Button-surface trace while diagnostics are enabled.
        // BTNEDGE uses PadForge gamepad positions. RAWBTNEDGE uses SDL
        // joystick indices. Their numbers have no implied correspondence.
        // Observe both independently so a raw edge remains visible when the
        // gamepad mapping drops it. SDL state is downstream of driver parsing.
        // A working button must produce an edge in the same log window before
        // the absence of another edge can support a diagnosis.
        private bool[] _diagPrevButtons;
        private bool[] _diagPrevRawButtons;
        private bool _diagSurfaceLogged;
        internal Func<IntPtr, int, bool> DiagnosticRawButtonReader = SDL_GetJoystickButton;

        private void TraceButtonSurface(CustomInputState state)
        {
            if (!SdlDiagLog.IsMirroring) return;

            if (!_diagSurfaceLogged)
            {
                _diagSurfaceLogged = true;
                var sup = SupportedButtonIndices;
                var ext = new System.Text.StringBuilder();
                if (_extButtonPresent != null)
                    for (int i = 11; i < _extButtonPresent.Length; i++)
                        if (_extButtonPresent[i]) ext.Append(i).Append(' ');
                SdlDiagLog.WriteLine(
                    "BTNSURFACE " + (Name ?? "?")
                    + " numButtons=" + NumButtons
                    + " rawButtons=" + RawButtonCount
                    + " hasTouchpad=" + HasTouchpad
                    + " supported=[" + string.Join(",", sup ?? System.Array.Empty<int>()) + "]"
                    + " extPresent=[" + ext.ToString().TrimEnd() + "]");
            }

            _diagPrevButtons ??= new bool[CustomInputState.MaxButtons];
            for (int i = 0; i < CustomInputState.MaxButtons && i < state.Buttons.Length; i++)
            {
                if (state.Buttons[i] == _diagPrevButtons[i]) continue;
                _diagPrevButtons[i] = state.Buttons[i];
                SdlDiagLog.WriteLine(
                    "BTNEDGE pos=" + i + " gp=" + (state.Buttons[i] ? 1 : 0)
                    + " dev=" + (Name ?? "?"));
            }

            if (Joystick == IntPtr.Zero || RawButtonCount <= 0) return;
            if (_diagPrevRawButtons == null || _diagPrevRawButtons.Length != RawButtonCount)
                _diagPrevRawButtons = new bool[RawButtonCount];
            for (int i = 0; i < RawButtonCount; i++)
            {
                bool down;
                try { down = DiagnosticRawButtonReader(Joystick, i); }
                catch { continue; }
                if (down == _diagPrevRawButtons[i]) continue;
                _diagPrevRawButtons[i] = down;
                SdlDiagLog.WriteLine(
                    "RAWBTNEDGE index=" + i + " down=" + (down ? 1 : 0)
                    + " dev=" + (Name ?? "?"));
            }
        }

        /// <summary>The axis twin of <see cref="ComputeSupportedButtonIndices"/>.
        /// NumAxes is pinned to 6 for EVERY SDL-recognized gamepad, so it says
        /// nothing about which sticks and triggers the pad physically has. The
        /// object enumeration already asks SDL_GamepadHasAxis before emitting a
        /// standard slot; this records the same answer so a consumer sharing
        /// this device over Remote Link can apply it too.</summary>
        private int[] ComputeSupportedAxisIndices()
        {
            var list = new System.Collections.Generic.List<int>(NumAxes);
            int standard = Math.Min(NumAxes, 6);
            for (int i = 0; i < standard; i++)
            {
                if (GameController != IntPtr.Zero)
                {
                    int sdlAxis = GamepadAxisForPosition(i);
                    if (sdlAxis < 0 || !SDL_GamepadHasAxis(GameController, sdlAxis)) continue;
                }
                list.Add(i);
            }
            // Extra generic axes past the standardized block, minus any the
            // pad carries in its report layout without the hardware behind
            // them.
            int top = HasExtraGenericAxes
                ? Math.Min(RawAxisCount, CustomInputState.MaxAxis)
                : NumAxes;
            for (int i = 6; i < top; i++)
                if (IsRealExtraAxis(i)) list.Add(i);
            foreach (int raw in _unmappedRawInputs?.Axes ?? Array.Empty<int>())
                list.Add(UnmappedRawInputs.AxesPosition + raw);
            return list.ToArray();
        }

        /// <summary>Whether a generic axis past the standardized block has
        /// hardware behind it, or is only an artifact of a shared report
        /// layout.
        ///
        /// <para>The extras exist because upstream SDL's PS3 driver posts the
        /// DualShock 3's ten button-pressure values on axes 6-15, and
        /// PadForge's own DS3 path mirrors that layout byte for byte. The
        /// Move Navigation shares the DS3's report and so its numbering, but
        /// has no Square, Triangle or R1 behind it: hid-sony calls it "a
        /// partial DS3 [that] uses the same HID report and hence the same
        /// keymap indices, however not all axes/buttons are physically
        /// present" (hid-sony.c:373-377), and moveonpc's Navigation report
        /// table lists no byte at those offsets at all, so they read zero
        /// forever.</para>
        ///
        /// <para>The numbering deliberately stays fixed rather than closing
        /// the gaps: "Axis 10" has to keep meaning L1 on both pads, or a
        /// stored mapping would change meaning with the device it was made
        /// on. Only the phantoms drop out of the list.</para></summary>
        private bool IsRealExtraAxis(int index)
        {
            // PlayStation Move Navigation Controller.
            if (VendorId == 0x054C && ProductId == 0x042F)
                return index != 8 && index != 9 && index != 11;
            return true;
        }

        /// <summary>
        /// Builds the sparse list of button positions this device exposes,
        /// used to populate <see cref="SupportedButtonIndices"/>. For SDL3
        /// gamepads, positions 11-21 are gated on <c>SDL_GamepadHasButton</c>
        /// so an Xbox 360 (no paddles, no Misc, no touchpad) reports just
        /// 0-10, while a DualSense Edge reports 0-10 plus its actual
        /// paddle / Mute / touchpad slots. Raw passthrough indices ≥22 are
        /// included only when not already consumed by the gamepad mapping
        /// (matches <see cref="GetGamepadState"/>'s passthrough loop), and the
        /// buttons of <see cref="UnmappedRawInputs"/> follow at their own
        /// positions.
        /// Non-gamepad devices get a dense 0..NumButtons-1 list.
        /// </summary>
        private int[] ComputeSupportedButtonIndices()
        {
            int max = Math.Min(NumButtons, CustomInputState.MaxButtons);
            var list = new System.Collections.Generic.List<int>(max);

            if (GameController != IntPtr.Zero)
            {
                // The standard eleven are not universal. A partial pad
                // declares a sparse gamepad mask and SDL answers for 0-10
                // exactly as it does for the extended slots below. c905cde0
                // left this block dense because every pad on the list then
                // had all eleven; the Move Navigation (five of them), the
                // PS Move (eight) and the VR controllers are the
                // counterexamples.
                for (int i = 0; i < 11 && i < max; i++)
                {
                    int stdButton = GamepadButtonForPosition(i);
                    if (stdButton >= 0 && !SDL_GamepadHasButton(GameController, stdButton))
                        continue;
                    list.Add(i);
                }

                _extButtonPresent = new bool[22];
                for (int i = 11; i <= 21 && i < max; i++)
                {
                    int sdlButton = GamepadButtonForPosition(i);
                    if (sdlButton >= 0 && SDL_GamepadHasButton(GameController, sdlButton))
                    {
                        list.Add(i);
                        _extButtonPresent[i] = true;
                    }
                }

                int rawCount = Math.Min(RawButtonCount, CustomInputState.MaxButtons);
                for (int i = 22; i < rawCount; i++)
                {
                    if (_mappedRawButtonIndices != null && _mappedRawButtonIndices.Contains(i))
                        continue;
                    list.Add(i);
                }

                if (HasWiiRemoteButtons)
                    for (int i = 0; i < WiiRemoteIdentity.OwnButtonCount; i++)
                        list.Add(WiiRemoteIdentity.OwnButtonsPosition + i);
            }
            else
            {
                for (int i = 0; i < max; i++)
                    list.Add(i);
            }
            foreach (int raw in _unmappedRawInputs?.Buttons ?? Array.Empty<int>())
                list.Add(UnmappedRawInputs.ButtonsPosition + raw);

            return list.ToArray();
        }

        /// <summary>
        /// Maps a DeviceObjects axis position (LX/LY/LT/RX/RY/RT order, matching
        /// <see cref="GetGamepadAxisName"/> and the CustomInputState Axis[] layout)
        /// to the SDL gamepad axis enum, so axis-object enumeration can gate on
        /// <see cref="SDL_GamepadHasAxis"/> the way the button path gates on
        /// SDL_GamepadHasButton. Returns -1 for non-standard positions.
        /// </summary>
        private static int GamepadAxisForPosition(int position)
        {
            return position switch
            {
                0 => SDL_GAMEPAD_AXIS_LEFTX,
                1 => SDL_GAMEPAD_AXIS_LEFTY,
                2 => SDL_GAMEPAD_AXIS_LEFT_TRIGGER,
                3 => SDL_GAMEPAD_AXIS_RIGHTX,
                4 => SDL_GAMEPAD_AXIS_RIGHTY,
                5 => SDL_GAMEPAD_AXIS_RIGHT_TRIGGER,
                _ => -1
            };
        }

        /// <summary>
        /// Maps a PadForge button position (0-21) to the SDL gamepad button
        /// enum it reads from. Used by <see cref="GetDeviceObjects"/> to skip
        /// positions whose backing button isn't physically present on the
        /// device (so an Xbox 360 doesn't show "Misc 1" / "Right Paddle 1"
        /// in the dropdown). Positions 11-21 follow SDL's
        /// <c>SDL_GamepadButton</c> enum order (Misc1, paddles R1/L1/R2/L2,
        /// Touchpad, Misc2-Misc6), skipping the four DPad slots that
        /// PadForge synthesizes into POV[0].
        /// </summary>
        private static int GamepadButtonForPosition(int position)
        {
            return position switch
            {
                0 => SDL_GAMEPAD_BUTTON_SOUTH,
                1 => SDL_GAMEPAD_BUTTON_EAST,
                2 => SDL_GAMEPAD_BUTTON_WEST,
                3 => SDL_GAMEPAD_BUTTON_NORTH,
                4 => SDL_GAMEPAD_BUTTON_LEFT_SHOULDER,
                5 => SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER,
                6 => SDL_GAMEPAD_BUTTON_BACK,
                7 => SDL_GAMEPAD_BUTTON_START,
                8 => SDL_GAMEPAD_BUTTON_LEFT_STICK,
                9 => SDL_GAMEPAD_BUTTON_RIGHT_STICK,
                10 => SDL_GAMEPAD_BUTTON_GUIDE,
                11 => SDL_GAMEPAD_BUTTON_MISC1,
                12 => SDL_GAMEPAD_BUTTON_RIGHT_PADDLE1,
                13 => SDL_GAMEPAD_BUTTON_LEFT_PADDLE1,
                14 => SDL_GAMEPAD_BUTTON_RIGHT_PADDLE2,
                15 => SDL_GAMEPAD_BUTTON_LEFT_PADDLE2,
                16 => SDL_GAMEPAD_BUTTON_TOUCHPAD,
                17 => SDL_GAMEPAD_BUTTON_MISC2,
                18 => SDL_GAMEPAD_BUTTON_MISC3,
                19 => SDL_GAMEPAD_BUTTON_MISC4,
                20 => SDL_GAMEPAD_BUTTON_MISC5,
                21 => SDL_GAMEPAD_BUTTON_MISC6,
                _ => -1
            };
        }

        // ─────────────────────────────────────────────
        //  IDisposable
        // ─────────────────────────────────────────────

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
                return;

            CloseInternal();
            _disposed = true;
        }

        ~SdlDeviceWrapper()
        {
            Dispose(false);
        }
    }

    /// <summary>
    /// Strategy for translating dual-motor rumble values into SDL haptic effects.
    /// Chosen at device open time based on the device's supported feature flags.
    /// </summary>
    public enum HapticEffectStrategy
    {
        None,
        LeftRight,
        Sine,
        Constant
    }
}
