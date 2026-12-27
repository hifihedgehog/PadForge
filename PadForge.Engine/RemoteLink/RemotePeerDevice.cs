using System;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace PadForge.Engine.RemoteLink
{
    /// <summary>
    /// Immutable description of one device a paired peer exposes, carried in the
    /// control-channel DEVICE_ADD message and used to build a <see cref="RemotePeerDevice"/>.
    /// </summary>
    public sealed class RemotePeerDeviceInfo
    {
        /// <summary>The peer's static-key fingerprint (SHA-256), hex. Salts this
        /// device's identity so two peers exposing the same controller type never
        /// alias each other through the ProductGuid reconnect fallback.</summary>
        public string PeerFingerprintHex { get; set; } = "";

        /// <summary>Stable id of the device on the peer's machine — stable across the
        /// remote program's restarts, not a session-local SDL instance id.</summary>
        public string PeerLocalDeviceId { get; set; } = "";

        public string Name { get; set; } = "Remote Device";
        public ushort VendorId { get; set; }
        public ushort ProductId { get; set; }
        public string SerialNumber { get; set; } = "";

        public int NumAxes { get; set; }
        public int NumButtons { get; set; }
        public int NumHats { get; set; }

        /// <summary>Raw HID button count, which for a gamepad exceeds the 22
        /// standardized SDL slots when the device has native buttons past the
        /// gamepad layout (fight sticks, extra paddles, force-raw DS3). The
        /// per-frame state codec already ships Buttons[0..N] by raw index;
        /// carrying this lets the consumer offer those extras in its mapping
        /// picker instead of capping at NumButtons. 0 means "same as
        /// NumButtons" (old peers, or a device with no extras).</summary>
        public int RawButtonCount { get; set; }

        /// <summary>Raw HID axis count, the axis twin of
        /// <see cref="RawButtonCount"/>. SDL puts device-specific analog data
        /// beyond the six standard gamepad axes on raw joystick axes 6+, and
        /// SdlDeviceWrapper already tracks this locally for exactly that
        /// reason. Without it crossing the wire, a remote device's extra axes
        /// were undiscoverable and the consumer's picker capped at NumAxes.
        /// 0 means "same as NumAxes" (old peers, or a device with no
        /// extras).</summary>
        public int RawAxisCount { get; set; }

        /// <summary>The raw axes past the standard six should surface as
        /// generic "Axis N" sources. Carried separately because it is NOT
        /// derivable from the counts: it deliberately excludes devices whose
        /// extra axes are already dedicated sensor sources (Wii IR pointer,
        /// Joy-Con NIR / mouse), where a raw coordinate would be noise in the
        /// picker. Rides caps2 bit 2 in the v3 tail.</summary>
        public bool HasExtraGenericAxes { get; set; }

        public bool HasRumble { get; set; }
        public bool HasRumbleTriggers { get; set; }
        /// <summary>The device exposes DirectInput-style haptic FFB (wheels, FFB sticks).
        /// Advertised so the consumer's ForceFeedbackState instantiates and the FFB
        /// pipeline runs for the remote device (issue #138 reverse output relay).</summary>
        public bool HasHaptic { get; set; }
        public bool HasGyro { get; set; }
        public bool HasAccel { get; set; }
        public bool HasAccelAux { get; set; }

        /// <summary>Aux (left-side) gyro: left Joy-Con of a pair (#252).</summary>
        public bool HasGyroAux { get; set; }
        public bool HasTouchpad { get; set; }
        public int NumTouchpads { get; set; }
        public int[] TouchpadFingerCounts { get; set; }
        public bool? TouchpadPressureSupported { get; set; }
        public bool? TouchpadClickSupported { get; set; }

        /// <summary>Whether the owner's device carries an NFC reader (#241).
        /// Rides the v3 capability tail, because the v1 caps byte was
        /// exhausted at bit 128. False from a peer that predates the tail,
        /// which correctly hides the sources rather than offering ones the
        /// old owner cannot serve.</summary>
        public bool HasNfcReader { get; set; }

        /// <summary>The peer device's input-device-type constant (see InputDeviceType).</summary>
        public int InputDeviceType { get; set; } = PadForge.Engine.InputDeviceType.Gamepad;

        /// <summary>Whether the owner reads the device in SDL's gamepad
        /// layout, the layout the "(Any Device)" Gamepad names read
        /// (InputManager.InSdlGamepadLayout on the owner's PC). The type does
        /// not say: SDL opens some wheels, flight sticks, arcade sticks and
        /// instrument pads through its gamepad API and types each for what it
        /// is, and a device typed a gamepad can be read outside the layout.
        /// Null leaves the answer to the type, a gamepad's or not, as every
        /// copy answered before this was carried: the wire holds one bit, set
        /// where the layout is not what the type says (caps2 bit 7 in the v3
        /// tail), so an owner from before the bit sends none and a peer from
        /// before it reads none. Kept in one field a thread reads whole: the
        /// link's receive thread refreshes it and the poll thread reads
        /// it.</summary>
        public bool? GamepadLayout
        {
            get => _gamepadLayout switch { 1 => true, 2 => false, _ => null };
            set => _gamepadLayout = value == null ? 0 : value.Value ? 1 : 2;
        }
        private volatile int _gamepadLayout;

        /// <summary>Whether the device is currently active on the owner (#138 live device
        /// sync). Carried in the DeviceList message so the consumer shows active/inactive.</summary>
        public bool Online { get; set; } = true;

        /// <summary>The owner's STABLE link slot for this device (#138 live device sync) —
        /// assigned once and kept while the device is shared, so a device hot-plugged after
        /// connect routes input/output by a slot that never shifts. Carried in the device
        /// list (handshake + periodic sync) so both ends agree on the routing slot.</summary>
        public byte Slot { get; set; }

        /// <summary>The mappable inputs forwarded from the peer device's own
        /// GetDeviceObjects(). When null/empty, they are made from the counts above.</summary>
        public DeviceObjectItem[] DeviceObjects { get; set; }

        /// <summary>The owner's REAL set of usable button indices, sparse.
        /// A gamepad reports 22 standardized slots but physically has only
        /// some of them: the owner gates slots 11-21 on SDL_GamepadHasButton,
        /// so a 2026 Steam Controller supports 18 of the 22. The consumer used
        /// to synthesize a dense 0..RawButtonCount-1 range and therefore
        /// listed buttons the device does not have (owner report: 22 shown,
        /// 18 real). Null means the peer predates the v6 tail, in which case
        /// the dense fallback is all we can do.</summary>
        public int[] SupportedButtonIndices { get; set; }

        /// <summary>The owner's real set of usable axis positions, sparse.
        /// Null means dense. Same reason as the button set: NumAxes is the
        /// standardized 6-slot gamepad space, not a count of what the pad
        /// physically has.</summary>
        public int[] SupportedAxisIndices { get; set; }

        /// <summary>The owner's SDL joystick GUID, so a peer's controller can
        /// be reported upstream with a complete dossier.</summary>
        public string SdlGuid { get; set; }

        /// <summary>The keys the owner's input picker lists for an analog
        /// keyboard (#468), in its order: the route's own list and every key
        /// the row has reported since. Null for every other device and from a
        /// peer that predates the v9 tail, where the catalog's list for the VID
        /// and PID stands in.</summary>
        public int[] AnalogKeyOrder { get; set; }

        /// <summary>For a Bliss-Box port the owner reads raw (#469): bit N set
        /// when native axis N rests at 0 and travels one way, because the
        /// controller in the owner's port names it a trigger. Null for every
        /// other device and from a peer that predates the v10 tail, where the
        /// port's native axes count as centered.</summary>
        public byte? BlissBoxRestMask { get; set; }

        /// <summary>A DualShock 3's identity as the owner names it
        /// ("address/source", Ds3UnitIdentity on the owner's PC), so a gyro
        /// calibration taken on this PC knows the pad and what serves its yaw,
        /// and a press may take the pad's large resting offset. This PC has no
        /// address of its own to read for a shared pad. Null for every other
        /// device and from a peer that predates the v11 tail, where the row's
        /// 0.15 rad/s rule stands.</summary>
        public string Ds3Identity { get; set; }

        /// <summary>The capacitive sensors the owner's pad has, as a bitmask
        /// over the SDL_GAMEPAD_CAPSENSE_* indices (the owner's
        /// UserDevice.CapSenseChannelMask): the stick tops of the Steam Deck
        /// and the 2026 Steam Controller, and the 2026 pad's grips. A pad's own
        /// picker group and the Valve automap list a sensor only where the mask
        /// has it. 0 for a pad with none and from a peer that predates the v12
        /// tail, where the sensors are offered under (Any Device) alone.</summary>
        public int CapSenseChannelMask { get; set; }

        /// <summary>True when the owner's pad carries voice phrases (the
        /// owner's UserDevice.HasVoicePhrases). A Bluetooth DualShock 4 does
        /// by its path, which a peer:// copy never has, so the copy needs the
        /// owner's answer to offer the phrases its owner recognizes. Null for
        /// a pad without phrases and from a peer that predates the v13 tail,
        /// where the copy keeps the answer its own identity gives.</summary>
        public bool? HasVoicePhrases { get; set; }

        /// <summary>The Device Dossier's FIRMWARE as the owner shows it. A
        /// peer has no open SDL device to read it from. Null from a peer that
        /// predates the v14 tail.</summary>
        public string FirmwareText { get; set; }

        /// <summary>The Device Dossier's REV as the owner shows it, the same
        /// way.</summary>
        public string ProductRevision { get; set; }

        /// <summary>Whether the owner's DualShock 4 is on Bluetooth, the owner's
        /// answer since a peer:// path has no link in it. Null for every other
        /// device and from a peer that predates it, which leaves the copy's
        /// rows as they were.</summary>
        public bool? OnBluetooth { get; set; }

        /// <summary>A Wii Balance Board's calibration as the owner's driver read
        /// it from the board, 48 hex digits
        /// (<see cref="ISdlInputDevice.BalanceCalibration"/>). The corners cross
        /// as raw counts, and only this says what a count weighs. Null for every
        /// other device, while the owner has none, and from a peer that predates
        /// the v15 tail, where the board reads from its raw counts.</summary>
        public string BalanceCalibration { get; set; }

        /// <summary>The owner's <see cref="ISdlInputDevice.ReadsSidewaysWheel"/>:
        /// false for a mouse row whose reader hands one wheel, a touchpad's
        /// mouse or a TouchSense mouse. True for every other device and from a
        /// peer that predates the v16 tail, as every reader answers unless it
        /// says otherwise.</summary>
        public bool ReadsSidewaysWheel { get; set; } = true;

        /// <summary>The letters on the pad's face buttons, as the owner reads
        /// them from SDL: 0 not said, 1 Xbox, 2 PlayStation, 3 Nintendo, 4
        /// GameCube. Not said from a peer that predates the v16 tail, where the
        /// vendor ID stands in.</summary>
        public byte LabelFamily { get; set; }

        /// <summary>True for a program's device that declares button 16 beside
        /// a touchpad on the owner's PC (ProgramDevice.OwnsButtonSixteen), so
        /// its first pad's click is not button 16. False from a peer that
        /// predates the v16 tail.</summary>
        public bool OwnsButtonSixteen { get; set; }

        /// <summary>True when the owner's frames carry what this device's
        /// relative axes have added up to
        /// (<see cref="CustomInputState.RelativeTotals"/>). A relative axis's
        /// own reading is its last movement, held, so a frame without the
        /// totals says nothing of how far it went. False from a peer that
        /// predates the v16 tail.</summary>
        public bool SendsRelativeTotals { get; set; }

        internal RemotePeerDeviceInfo CloneForSlot(byte slot)
        {
            var copy = (RemotePeerDeviceInfo)MemberwiseClone();
            copy.Slot = slot;
            return copy;
        }
    }

    /// <summary>
    /// Receive-side representation of a device attached to a paired peer
    /// (issue #138). Implements <see cref="ISdlInputDevice"/> so it flows through
    /// the standard 6-step pipeline exactly like a local source — the transport's
    /// receive thread decodes each datagram into this device's state, and Step 2
    /// reads it through <see cref="GetCurrentState"/>.
    ///
    /// Two behaviors matter for correctness:
    ///  - Identity is salted by the peer fingerprint, so the non-peer-namespaced
    ///    ProductGuid reconnect fallback in FindOrCreateUserDevice can't migrate
    ///    one peer's slot/profile onto another peer sharing a controller type.
    ///  - <see cref="GetCurrentState"/> returns null once frames stop arriving for
    ///    longer than the stale window, the same contract SdlDeviceWrapper uses on
    ///    disconnect, so silent loss routes the device offline and releases held
    ///    inputs instead of latching the last frame forever.
    /// </summary>
    public sealed class RemotePeerDevice : ISdlInputDevice
    {
        private readonly object _stateLock = new object();
        private CustomInputState _currentState;
        private CustomInputState _back;

        private readonly Func<long> _nowTicks;
        private readonly long _staleTicks;
        private long _lastFrameTicks;
        private bool _everReceived;
        private volatile bool _connected;
        private volatile bool _disposed;

        // Swapped whole by RefreshSupportedSets, so a reader holding one keeps
        // a consistent array.
        private volatile int[] _supportedButtonIndices;
        private volatile int[] _supportedAxisIndices;

        public RemotePeerDeviceInfo Info { get; }
        public LinkConnectionLifetime Connection { get; internal set; }

        /// <summary>This device's slot id on the link (its index in the owner's exposed
        /// list, symmetric across both peers). The reverse output channel stamps this
        /// slot so the owner maps an inbound effect back to the right physical device.</summary>
        public byte LinkSlot { get; set; }

        /// <summary>Raised when the engine asks this source to rumble; the transport
        /// forwards it back to the peer to drive the physical device.</summary>
        public event Action<ushort, ushort> RumbleRequested;

        /// <param name="staleAfterMs">No-frame window after which GetCurrentState
        /// returns null (offline). The heartbeat runs at 30-60 Hz, so a multi-hundred-ms
        /// gap already means the link is gone; the transport's own timeout is the
        /// authoritative unregister, this is the in-pipeline safety net.</param>
        /// <param name="nowTicksProvider">Monotonic tick source (test seam). Defaults to Stopwatch.</param>
        public RemotePeerDevice(RemotePeerDeviceInfo info, int staleAfterMs = 3000, Func<long> nowTicksProvider = null)
        {
            Info = info ?? throw new ArgumentNullException(nameof(info));
            _nowTicks = nowTicksProvider ?? Stopwatch.GetTimestamp;
            _staleTicks = Stopwatch.Frequency * Math.Max(1, staleAfterMs) / 1000;

            Name = info.Name;
            VendorId = info.VendorId;
            ProductId = info.ProductId;
            // Never below the standardized count: a zero (an older peer) or a
            // device with no extras falls back to it. Snapshotted, unlike the
            // public property, to size the dense fallback array at
            // registration. RefreshSupportedSets sizes a new array from the
            // live count, and a reader holding the old one keeps its length.
            _rawButtonCount = Math.Max(info.NumButtons, info.RawButtonCount);

            DevicePath = $"peer://{Short(info.PeerFingerprintHex)}/{info.PeerLocalDeviceId}";
            InstanceGuid = Md5Guid($"pflink-dev:{info.PeerFingerprintHex}:{info.PeerLocalDeviceId}");
            ProductGuid = Md5Guid($"pflink-prod:{info.PeerFingerprintHex}:{info.VendorId:X4}:{info.ProductId:X4}:{info.InputDeviceType}");
            SdlInstanceId = SyntheticInstanceId.From(DevicePath);

            // The full raw button set is mappable, so support every index the
            // extras reach, not just the standardized 22.
            // Prefer the OWNER's real sparse set. Synthesizing a dense range
            // here listed buttons the physical device does not have.
            // Null means the owner said nothing (an older peer, or a device
            // that does not gate), and only then is a dense range synthesized.
            // An EMPTY set is the owner saying the device has none, which the
            // v8 tail carries precisely so it stops arriving here as dense.
            _supportedButtonIndices = ButtonSet(info, _rawButtonCount);
            _supportedAxisIndices = AxisSet(info);

            // Start centered (codec neutral) and live, so registration doesn't blip
            // offline before the first frame; the stale window then governs liveness.
            _currentState = CustomInputStateCodec.CreateNeutral();
            _back = CustomInputStateCodec.CreateNeutral();
            _lastFrameTicks = _nowTicks();
            _connected = true;
        }

        private static int[] ButtonSet(RemotePeerDeviceInfo info, int rawButtons)
        {
            if (info.SupportedButtonIndices != null) return (int[])info.SupportedButtonIndices.Clone();
            var dense = new int[Math.Max(0, rawButtons)];
            for (int i = 0; i < dense.Length; i++) dense[i] = i;
            return dense;
        }

        private static int[] AxisSet(RemotePeerDeviceInfo info)
        {
            if (info.SupportedAxisIndices != null) return (int[])info.SupportedAxisIndices.Clone();
            var dense = new int[Math.Max(0, Math.Max(info.NumAxes, info.RawAxisCount))];
            for (int i = 0; i < dense.Length; i++) dense[i] = i;
            return dense;
        }

        /// <summary>The device-list reconcile's refresh of the owner's button
        /// and axis sets, which move with the counts when the owner's device
        /// changes shape: a Bliss-Box port its switch reopens raw or through
        /// SDL's mapping (#469). A registration after it reads the new
        /// sets.</summary>
        internal void RefreshSupportedSets()
        {
            _supportedButtonIndices = ButtonSet(Info, RawButtonCount);
            _supportedAxisIndices = AxisSet(Info);
        }

        // ── ISdlInputDevice identity / capabilities ─────────────────────────

        public uint SdlInstanceId { get; }
        public string Name { get; }
        /// <summary>Live from the info object, the same contract the raw axis
        /// count and the serial below already keep. The device-list reconcile
        /// refreshes these counts in place on an already-registered device (a
        /// Joy-Con pair joining, a wheel gaining axes), and a constructor
        /// snapshot never saw any of it, so the raw axis count moved while the
        /// standardized one stayed at the value the device was born with. One
        /// capability, two answers. The private field below stays a snapshot,
        /// which sizes the dense button fallback at registration
        /// (<see cref="RefreshSupportedSets"/> sizes later ones from the live
        /// count).</summary>
        public int NumAxes => Info.NumAxes;
        public int NumButtons => Info.NumButtons;
        private readonly int _rawButtonCount;
        public int RawButtonCount => Math.Max(Info.NumButtons, Info.RawButtonCount);
        public int NumHats => Info.NumHats;
        public int[] SupportedButtonIndices => _supportedButtonIndices;
        /// <summary>The owner's real raw axis count. The interface defaults
        /// (RawAxisCount => NumAxes, HasExtraGenericAxes => false) silently
        /// capped a shared 16-axis device (DS3 in SDF mode, flight sticks) at
        /// 6 pickable axes on the consumer, even though both values were
        /// already CARRIED on the wire (v3 caps bit 2 + v4 tail) and the
        /// per-frame codec ships all 24 axes. UserDevice.LoadFromDevice
        /// computes the pickable inventory from exactly these two members.</summary>
        public int RawAxisCount => Math.Max(Info.NumAxes, Info.RawAxisCount);
        public bool HasExtraGenericAxes => Info.HasExtraGenericAxes;
        /// <summary>The owner's real axis set (v7 tail): the axis twin of
        /// <see cref="SupportedButtonIndices"/>. A stickless gamepad must not
        /// offer Left/Right Stick axes the default profile would auto-bind.</summary>
        public int[] SupportedAxisIndices => _supportedAxisIndices;
        /// <summary>The owner's SDL GUID (v7 tail), so the Devices page shows
        /// it and a mapping report filed for a peer's pad is complete.</summary>
        public string SdlGuid => Info.SdlGuid ?? string.Empty;
        public IntPtr GamepadHandle => IntPtr.Zero;
        public bool HasRumble => Info.HasRumble;
        public bool HasRumbleTriggers => Info.HasRumbleTriggers;
        // Advertised so the consumer's FFB pipeline (ForceFeedbackState) runs for a
        // remote wheel / FFB stick and its directional/condition output gets captured
        // and relayed to the owner. The owner re-creates the SDL haptic effect on the
        // real handle; the consumer never opens an SDL haptic for a peer device.
        public bool HasHaptic => Info.HasHaptic;
        public bool HasGyro => Info.HasGyro;
        public bool HasAccel => Info.HasAccel;
        public bool HasAccelAux => Info.HasAccelAux;
        public bool HasGyroAux => Info.HasGyroAux;
        public bool HasNfcReader => Info.HasNfcReader;
        public bool HasTouchpad => Info.HasTouchpad;
        public int NumTouchpads => Info.HasTouchpad ? Math.Max(1, Info.NumTouchpads) : 0;
        public int[] TouchpadFingerCounts => Info.TouchpadFingerCounts ?? Array.Empty<int>();
        /// <summary>The owner's answer, carried by the device list's v12 tail.
        /// The interface's default of 0 left a shared Steam Deck or 2026
        /// Steam Controller with no sensor in its own picker group and none
        /// for the Valve automap to bind.</summary>
        public int CapSenseChannelMask => Info.CapSenseChannelMask;
        /// <summary>The owner's, carried by the device list's v15 tail. Without
        /// it a shared Wii Balance Board weighed its raw counts, up to the whole
        /// range with nobody on it.</summary>
        public string BalanceCalibration => Info.BalanceCalibration;
        /// <summary>The owner's, carried by the device list's v16 tail.</summary>
        public bool ReadsSidewaysWheel => Info.ReadsSidewaysWheel;
        /// <summary>The owner's answer, carried by the device list's v13 tail.
        /// Without it a shared Bluetooth DualShock 4 offered no voice phrases,
        /// its peer:// path failing the Bluetooth test its owner's row passes.</summary>
        public bool? OwnerHasVoicePhrases => Info.HasVoicePhrases;
        /// <summary>The owner's FIRMWARE and REV, carried by the device list's
        /// v14 tail. Read live, since the list's refresh carries a version the
        /// owner learned after it opened the device.</summary>
        public string OwnerFirmware => Info.FirmwareText ?? string.Empty;
        public string OwnerProductRevision => Info.ProductRevision ?? string.Empty;
        /// <summary>The owner's DualShock 4 link, the same way. Null when the
        /// owner does not say.</summary>
        public bool? OwnerOnBluetooth => Info.OnBluetooth;
        public bool? TouchpadPressureSupported => Info.TouchpadPressureSupported;
        public bool? TouchpadClickSupported => Info.TouchpadClickSupported;
        public HapticEffectStrategy HapticStrategy => HapticEffectStrategy.None;
        public IntPtr HapticHandle => IntPtr.Zero;
        public uint HapticFeatures => 0;
        public int NumHapticAxes => 0;
        public bool IsAttached => _connected && !_disposed;
        public bool IsRetired => _disposed;
        public ushort VendorId { get; }
        public ushort ProductId { get; }
        public Guid InstanceGuid { get; }
        public Guid ProductGuid { get; }
        public string DevicePath { get; }
        /// <summary>Live read from Info: the device-list reconcile refreshes
        /// Info.SerialNumber in place for already-registered devices, and a
        /// constructor snapshot would never see it (audit F7).</summary>
        public string SerialNumber => Info.SerialNumber ?? "";

        public int GetInputDeviceType() => Info.InputDeviceType;

        // ── State plumbing ──────────────────────────────────────────────────

        /// <summary>
        /// Decode and apply one input datagram payload (the bytes the codec
        /// produced, after the transport opened the AEAD). Latest-wins: the back
        /// buffer is decoded then swapped in under the lock. A malformed frame is
        /// dropped and the last good state is held — the next heartbeat supersedes it.
        /// Returns true when a frame was applied.
        /// </summary>
        private ulong _lastAppliedTs;

        public bool ApplyFramePayload(ReadOnlySpan<byte> payload) => ApplyFrameInternal(payload, 0, checkOrder: false);

        /// <summary>Apply a frame, dropping it if its send timestamp is older than the
        /// last applied frame's — the anti-replay window accepts in-window reorders, so
        /// absolute newest-wins is enforced here.</summary>
        public bool ApplyFramePayload(ReadOnlySpan<byte> payload, ulong timestampUs) => ApplyFrameInternal(payload, timestampUs, checkOrder: true);

        private bool ApplyFrameInternal(ReadOnlySpan<byte> payload, ulong timestampUs, bool checkOrder)
        {
            if (_disposed) return false;
            lock (_stateLock)
            {
                if (checkOrder && _everReceived && timestampUs != 0 && timestampUs <= _lastAppliedTs)
                    return false; // reordered older frame — newest already applied
                if (!CustomInputStateCodec.DecodeInto(payload, _back)) return false;
                (_currentState, _back) = (_back, _currentState);
                _lastFrameTicks = _nowTicks();
                if (timestampUs != 0) _lastAppliedTs = timestampUs;
                _everReceived = true;
                return true;
            }
        }

        public CustomInputState GetCurrentState(bool forceRaw = false)
        {
            if (!IsAttached) return null;
            lock (_stateLock)
            {
                // Once frames have flowed, a silent gap past the stale window reads
                // as offline (null) so the pipeline neutralizes held inputs. Before
                // the first frame we report the centered baseline so a freshly
                // registered peer device doesn't flap offline while it waits.
                if (_everReceived && (_nowTicks() - _lastFrameTicks) > _staleTicks)
                    return null;
                // Copy into the caller-facing pooled pair instead of a
                // fresh Clone per poll. Under _stateLock because the
                // receive thread swaps _currentState/_back mid-copy
                // otherwise. The null-on-stale contract above is unchanged.
                var dst = _statePool.Next();
                _currentState.CopyInto(dst);
                return dst;
            }
        }

        // Pooled per-tick output (poll thread is the sole GetCurrentState
        // caller once the UI reads ud.InputState instead).
        private PadForge.Engine.PooledInputStatePair _statePool;

        public void SetConnected(bool connected) => _connected = connected;

        // ── Mapping surface ─────────────────────────────────────────────────

        public DeviceObjectItem[] GetDeviceObjects()
        {
            if (Info.DeviceObjects != null && Info.DeviceObjects.Length > 0)
                return Info.DeviceObjects;
            // The owner ships no objects for a keyboard or a mouse, because the
            // receiver builds them the way the owner's own wrapper does: the
            // same builders, so a key keeps its key name and a mouse button its
            // button name, never a gamepad label.
            return Info.InputDeviceType switch
            {
                PadForge.Engine.InputDeviceType.Keyboard => PadForge.Engine.SdlKeyboardWrapper.KeyObjects(_supportedButtonIndices),
                PadForge.Engine.InputDeviceType.Mouse => PadForge.Engine.SdlMouseWrapper.MouseObjects(),
                _ => SynthesizeObjects(),
            };
        }

        private DeviceObjectItem[] SynthesizeObjects()
        {
            // Emit every advertised axis, not just the first 6. A remote wheel /
            // flight stick exposes more than 6 axes (NumAxes is carried on the
            // device list and the per-frame state codec ships Axis[0..N]); capping
            // at 6 dropped those extra axes so they couldn't be mapped on the
            // consumer. The first 6 keep the standard X/Y/Z/Rx/Ry/Rz GUIDs; the
            // rest get Slider GUIDs with generic names, mirroring SdlDeviceWrapper.
            // The REAL inventory: every axis the owner ships (RawAxisCount
            // covers extras past the standardized 6), minus standard slots the
            // pad does not physically have (the sparse set).
            int axes = Math.Max(RawAxisCount, 0);
            var supportedAxes = _supportedAxisIndices;
            // Any non-null set is the answer, including an empty one: the owner
            // saying the pad has no axes is a different claim from the owner
            // saying nothing, and only the second one synthesizes a dense range.
            // Length is not part of the test. A set as long as the count but
            // naming different positions used to be emitted as 0..n-1.
            bool axesSparse = supportedAxes != null;
            // RawButtonCount, not NumButtons: emit a pickable object for every
            // raw button the owner ships, including the extras past the 22
            // standardized gamepad slots. Falls back to NumButtons for old
            // peers (RawButtonCount is maxed with it in the ctor).
            int buttons = Math.Max(RawButtonCount, 0);
            // Only the buttons the owner actually has, named the way the owner
            // names them. Emitting 0..RawButtonCount-1 with generic labels put
            // phantom entries in the consumer's picker and hid A/B/X/Y behind
            // "Button 1..N".
            var supported = _supportedButtonIndices;
            bool sparse = supported != null;
            int povs = Math.Max(NumHats, 0);
            // The names are a gamepad's where the owner reads the device in SDL's
            // gamepad layout (GamepadLayout, or the type where it says nothing).
            // Any other device, a pad the owner reads raw among them, has its
            // joystick's numbers, and its objects are named by them.
            bool gamepad = Info.GamepadLayout ?? Info.InputDeviceType == PadForge.Engine.InputDeviceType.Gamepad;
            int buttonSlots = sparse ? supported.Length : buttons;
            int axisSlots = axesSparse ? supportedAxes.Length : axes;
            var items = new DeviceObjectItem[axisSlots + buttonSlots + povs];
            int idx = 0, offset = 0;
            for (int a = 0; a < axisSlots; a++)
            {
                int i = axesSparse ? supportedAxes[a] : a;
                var item = new DeviceObjectItem
                {
                    InputIndex = i,
                    ObjectType = DeviceObjectTypeFlags.AbsoluteAxis,
                    Offset = (offset++) * 4
                };
                if (i < StandardAxisGuids.Length)
                {
                    item.ObjectTypeGuid = StandardAxisGuids[i];
                    // The shared table, so the label matches the owner's exact
                    // string and LocalizeObjectName's literal switch hits.
                    item.Name = gamepad ? GamepadObjectNames.Axis(i) : $"Axis {i}";
                }
                else if (i < CustomInputState.MaxAxis)
                {
                    // Axes 6..23 land in Axis[] (the frame codec's Axis block covers
                    // 0..23), so surface them as the Axis family: a Slider GUID routed
                    // them to "Slider N" descriptors, which read Sliders[] and were
                    // DEAD for these axes. A non-Slider axis GUID keeps IsAxis true /
                    // IsSlider false. Mirrors SdlDeviceWrapper's raw-open emit.
                    item.ObjectTypeGuid = ObjectGuid.ZAxis;
                    item.Name = $"Axis {i}";
                }
                else
                {
                    // True overflow: only axes 24+ live in Sliders[]. Key InputIndex
                    // and the name on the Sliders[] STORAGE index (i - MaxAxis), not
                    // the raw axis number. "Slider 24" fails the idx < MaxSliders
                    // guard and reads dead while the value sits in Sliders[0..7].
                    item.InputIndex = i - CustomInputState.MaxAxis;
                    item.ObjectTypeGuid = ObjectGuid.Slider;
                    item.Name = $"Slider {i - CustomInputState.MaxAxis}";
                }
                items[idx++] = item;
            }
            for (int b = 0; b < buttonSlots; b++)
            {
                int i = sparse ? supported[b] : b;
                items[idx++] = new DeviceObjectItem
                {
                    InputIndex = i,
                    ObjectTypeGuid = ObjectGuid.Button,
                    Name = gamepad ? GamepadButtonLabel(i, NumButtons) : $"Button {i}",
                    ObjectType = DeviceObjectTypeFlags.PushButton,
                    Offset = (offset++) * 4
                };
            }
            for (int i = 0; i < povs; i++)
                items[idx++] = new DeviceObjectItem
                {
                    InputIndex = i,
                    ObjectTypeGuid = ObjectGuid.PovController,
                    Name = !gamepad ? $"POV {i}" : povs > 1 ? $"D-Pad {i + 1}" : "D-Pad",
                    ObjectType = DeviceObjectTypeFlags.PointOfViewController,
                    Offset = (offset++) * 4
                };
            return items;
        }

        /// <summary>Names a standardized gamepad slot with the OWNER'S exact
        /// string (the shared GamepadObjectNames table, which SdlDeviceWrapper
        /// also uses), so the label localizes and the same pad reads the same
        /// on both machines. Raw extras keep the flat numbering.</summary>
        private static string GamepadButtonLabel(int i, int numButtons)
            => i >= numButtons ? $"Button {i}" : GamepadObjectNames.Button(i);

        // ── Feedback return path ────────────────────────────────────────────

        public bool SetRumble(ushort low, ushort high, uint durationMs = uint.MaxValue)
        {
            RumbleRequested?.Invoke(low, high);
            return true;
        }

        public bool StopRumble()
        {
            RumbleRequested?.Invoke(0, 0);
            return true;
        }

        public void Dispose()
        {
            _disposed = true;
            _connected = false;
        }

        // ── Helpers ─────────────────────────────────────────────────────────

        private static readonly Guid[] StandardAxisGuids =
        {
            ObjectGuid.XAxis, ObjectGuid.YAxis, ObjectGuid.ZAxis,
            ObjectGuid.RxAxis, ObjectGuid.RyAxis, ObjectGuid.RzAxis
        };

        private static string Short(string fingerprintHex)
            => string.IsNullOrEmpty(fingerprintHex) ? "anon"
               : fingerprintHex.Substring(0, Math.Min(8, fingerprintHex.Length));

        private static Guid Md5Guid(string identifier)
        {
            byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes(identifier));
            return new Guid(hash);
        }
    }
}
