using System;
using System.ComponentModel;
using System.Xml.Serialization;

namespace PadForge.Engine.Data
{
    /// <summary>
    /// Links a physical input device (identified by <see cref="InstanceGuid"/>)
    /// to a virtual controller slot (identified by <see cref="MapTo"/>)
    /// and a mapping configuration (identified by <see cref="PadSettingChecksum"/>).
    /// 
    /// One UserSetting per device-to-slot assignment. Multiple devices can map to the
    /// same slot (combined in Step 4), and a device can map to multiple slots
    /// (one UserSetting per slot, same InstanceGuid, different MapTo).
    /// </summary>
    public class UserSetting : INotifyPropertyChanged
    {
        // ─────────────────────────────────────────────
        //  Identity — links device to slot
        // ─────────────────────────────────────────────

        /// <summary>
        /// Instance GUID of the physical device this setting applies to.
        /// Must match <see cref="UserDevice.InstanceGuid"/>.
        /// </summary>
        [XmlElement]
        public Guid InstanceGuid
        {
            get => _instanceGuid;
            set
            {
                bool changed = value != _instanceGuid;
                _instanceGuid = value;
                _instanceGuidString = null;
                if (changed) RaiseAssignmentNotice();
            }
        }

        /// <summary>Raised on the writer's thread when a record's device or
        /// slot changes, and by the settings list when a record joins or
        /// leaves it, so a worker that follows the assignments can sleep
        /// between changes. Handlers must not block.</summary>
        public static event Action AssignmentNotice;

        /// <summary>Raises <see cref="AssignmentNotice"/>, each handler in its
        /// own try, so one that throws keeps no later one from running.</summary>
        public static void RaiseAssignmentNotice()
        {
            var handlers = AssignmentNotice;
            if (handlers == null) return;
            foreach (Action handler in Delegate.EnumerateInvocationList(handlers))
            {
                try { handler(); } catch { }
            }
        }
        private Guid _instanceGuid;
        private string _instanceGuidString;

        /// <summary>
        /// Cached <see cref="Guid.ToString()"/> form of <see cref="InstanceGuid"/>.
        /// The per-pass mapping loop (Step 3) passes the guid as a string to the
        /// per-target descriptor reads, and stringifying it per device per tick
        /// is pure GC pressure on the rate-holding thread. Invalidated when
        /// <see cref="InstanceGuid"/> is assigned.
        /// </summary>
        [XmlIgnore]
        public string InstanceGuidString => _instanceGuidString ??= _instanceGuid.ToString();

        /// <summary>
        /// Human-readable instance name at the time this setting was created.
        /// Used for display when the device is offline.
        /// </summary>
        [XmlElement]
        public string InstanceName { get; set; } = string.Empty;

        /// <summary>
        /// Product GUID of the device. Used for matching when instance GUIDs
        /// change (e.g., device plugged into a different USB port).
        /// </summary>
        [XmlElement]
        public Guid ProductGuid { get; set; }

        /// <summary>
        /// Human-readable product name.
        /// </summary>
        [XmlElement]
        public string ProductName { get; set; } = string.Empty;

        // ─────────────────────────────────────────────
        //  Slot assignment
        // ─────────────────────────────────────────────

        private int _mapTo = -1;

        /// <summary>
        /// Virtual controller slot index this device is mapped to (0–15).
        /// A value of -1 means the device is not mapped to any slot.
        /// </summary>
        [XmlElement]
        public int MapTo
        {
            get => _mapTo;
            set
            {
                if (_mapTo != value)
                {
                    _mapTo = value;
                    // What was cleared on the slot it leaves stays there.
                    UnmappedInputs = null;
                    OnPropertyChanged(nameof(MapTo));
                    RaiseAssignmentNotice();
                }
            }
        }

        // ─────────────────────────────────────────────
        //  PadSetting linkage
        // ─────────────────────────────────────────────

        /// <summary>
        /// Checksum string that links this UserSetting to a <see cref="PadSetting"/>
        /// record. PadSettings are stored separately and shared across settings that
        /// use the same mapping configuration.
        /// </summary>
        [XmlElement]
        public string PadSettingChecksum { get; set; } = string.Empty;

        // ─────────────────────────────────────────────
        //  Enabled / ordering
        // ─────────────────────────────────────────────

        /// <summary>
        /// Whether this device-to-slot mapping is enabled.
        /// Disabled mappings are skipped in the pipeline.
        /// </summary>
        [XmlElement]
        public bool IsEnabled { get; set; } = true;

        // ─────────────────────────────────────────────
        //  An owed default: a Bliss-Box port's or a Wii Remote's
        // ─────────────────────────────────────────────

        /// <summary>
        /// What a Bliss-Box port still owes this slot: a default built while
        /// the port had nothing to place its controls through, an assignment's
        /// or a live profile change's fill, or the button pressure rows of a
        /// change to the DualShock 3 (SIXAXIS): Full. The port completes it
        /// once it can be placed (DeviceService.AutoMapIdentifiedPort). Clear
        /// All, a paste, Copy From and Force Raw Joystick Mode drop it. None
        /// writes nothing.
        ///
        /// <para>A Wii Remote assigned with nothing plugged into it owes the
        /// rows of an extension under the same name, and the first extension
        /// completes it (BlissBoxRuntime.ExtensionOwed).</para>
        /// </summary>
        [XmlElement]
        [DefaultValue(BlissBoxOwedMapping.None)]
        public BlissBoxOwedMapping BlissBoxOwed { get; set; }

        /// <summary>
        /// The slot's targets the user bound, recorded or cleared while
        /// <see cref="BlissBoxOwed"/> was pending. Its completion leaves them
        /// as the user left them. Null when none.
        /// </summary>
        [XmlArray]
        [XmlArrayItem("Target")]
        public string[] BlissBoxKeptTargets { get; set; }

        /// <summary>
        /// The controller a Bliss-Box port's rows on this slot were last made
        /// for (BlissBoxGamepadMap.Key), such as "121 4 8". A change of preset
        /// with nothing in the port goes by it (BlissBoxRuntime.MapFor), so the
        /// rows move, and one the user cleared stays cleared, as with the
        /// controller still in the port. Null for any other device and for a
        /// port no controller was in yet, which writes nothing.
        /// </summary>
        [XmlElement]
        public string BlissBoxMappedFor { get; set; }

        /// <summary>
        /// True when the first settings load after HIDMaestro 2.4.1 could not
        /// fill this plain DualShock 3 (SIXAXIS) slot's pressure rows from the
        /// pad's saved record (DualShock3PressureFill): a record with no SDL
        /// GUID, or no record of the pad on this PC. The rows are filled once
        /// the pad connects, or at a change to a DualShock 3 preset with the
        /// pad there, as a change to the Full preset filled them before.
        /// False writes nothing.
        /// </summary>
        [XmlElement]
        [DefaultValue(false)]
        public bool DualShock3PressureOwed { get; set; }

        /// <summary>
        /// The inputs the device listed when its automatic rows on this slot
        /// were made (AutoMappedInputs), such as "Axis 0-5;Button 0-10;POV 0".
        /// The device's row can list more later: the Touch Controller shows a
        /// pad with more controls, a phone's pad is rebuilt, a program
        /// declares a new shape, a Wii Remote takes a Nunchuk and then a
        /// Classic Controller. What it lists beyond this text is mapped then,
        /// where the slot's targets are empty (DeviceService.MapAddedInputs),
        /// so a row the user cleared stays cleared. Null takes no part and
        /// writes nothing: a setting from before the text existed, one whose
        /// rows are the user's own word, after Clear All, a paste, Copy From
        /// or Force Raw Joystick Mode, and one Remove Mine put back. A phone's
        /// setting that reads its touchpad is given the text once, when the
        /// phone gains a right trackpad (DeviceService.KeepInputsOfOneTouchpad).
        /// </summary>
        [XmlElement]
        public string AutoMappedInputs { get; set; }

        /// <summary>
        /// The inputs of this device without the row the automap gives them,
        /// such as "Button 10;?Button 14;ButtonQuickAccess=Button 11". The
        /// first is one whose row the user cleared on an Extended preset with
        /// numbered rows, and one after a question mark was left out by an
        /// older version. The last names a control the user cleared on a
        /// preset whose rows are controls, with the input the automap gives
        /// it. A preset without a row for it shows nothing of it, so the
        /// presets after that one go by this text
        /// (DeviceService.RowsTheUserCleared and
        /// DeviceService.FillEmptyPresetMappingsForSlot). An input counts until
        /// a row reads it, a control until its row is filled, and both until
        /// the device gets its rows on the slot anew. Null when there is none,
        /// which writes nothing.
        /// </summary>
        [XmlElement]
        public string UnmappedInputs { get; set; }

        // ─────────────────────────────────────────────
        //  Metadata
        // ─────────────────────────────────────────────

        /// <summary>Date when this setting was created.</summary>
        [XmlElement]
        public DateTime DateCreated { get; set; } = DateTime.Now;

        /// <summary>Date when this setting was last modified.</summary>
        [XmlElement]
        public DateTime DateUpdated { get; set; } = DateTime.Now;

        // ─────────────────────────────────────────────
        //  Runtime-only fields (not serialized)
        //  Used by InputManager pipeline Steps 2–4.
        // ─────────────────────────────────────────────

        /// <summary>
        /// The mapped gamepad output state computed in Step 3.
        /// Written by the background thread, read by Step 4.
        /// </summary>
        [XmlIgnore]
        public Gamepad OutputState { get; set; }

        /// <summary>
        /// Raw mapped state: axis-selected and Y-negated but BEFORE center offset,
        /// deadzone, anti-deadzone, linear, and max range processing.
        /// Used by the UI preview to apply its own pipeline without double-processing.
        /// </summary>
        [XmlIgnore]
        public Gamepad RawMappedState { get; set; }

        /// <summary>
        /// The mapped Extended raw output state computed in Step 3 for custom Extended slots.
        /// Only populated when the slot uses Extended with Custom preset.
        /// Written by the background thread, read by Step 4.
        /// </summary>
        [XmlIgnore]
        public RawHidState RawHidOutputState { get; set; }

        /// <summary>
        /// The mapped MIDI raw output state computed in Step 3 for MIDI slots.
        /// Written by the background thread, read by Step 4.
        /// </summary>
        [XmlIgnore]
        public MidiRawState MidiRawOutputState { get; set; }

        /// <summary>Poll-thread-owned scratch for the Extended/Nintendo raw
        /// map (never published: the UI and Step 4 read
        /// <see cref="RawHidOutputState"/>, whose instances stay immutable
        /// after publish). The mapper builds here every tick and publishes a
        /// fresh copy only when the content changed, so an idle slot
        /// allocates nothing.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public RawHidState RawHidScratch;

        /// <summary>Same contract for the MIDI raw map.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public MidiRawState MidiRawScratch;

        /// <summary>
        /// The mapped KBM raw output state computed in Step 3 for KeyboardMouse slots.
        /// Written by the background thread, read by Step 4.
        /// </summary>
        [XmlIgnore]
        public KbmRawState KbmRawOutputState { get; set; }

        /// <summary>
        /// The mapped VR raw output state computed in Step 3 for Vr slots.
        /// All-value struct, so assignment publishes atomically enough for
        /// the Step 4 reader (the KBM discipline).
        /// Written by the background thread, read by Step 4.
        /// </summary>
        [XmlIgnore]
        public VrRawState VrRawOutputState { get; set; }

        /// <summary>
        /// The Motion Pitch, Yaw and Roll rows' values for this device
        /// (#475), computed in Step 3 on slots that carry motion and stamped
        /// with the pass that computed them. Step 4 combines only the current
        /// pass's values, so a device that drops mid-turn stops turning the
        /// slot instead of holding its last deflection.
        /// </summary>
        [XmlIgnore]
        public PadForge.Engine.Common.MotionRowValues MotionRowsOutputState { get; set; }

        /// <summary>
        /// This device's button pressure rows (discussion #476), computed in
        /// Step 3 on a slot whose preset carries pressure. Like
        /// <see cref="OutputState"/> it holds its last value while the device
        /// is briefly unavailable and goes to rest when the device leaves.
        /// </summary>
        [XmlIgnore]
        public PadForge.Engine.Common.ButtonPressureState PressureOutputState { get; set; }

        /// <summary>
        /// PlayStation touchpad output state for this device.
        /// Written by the background thread, read by Step 4.
        /// </summary>
        [XmlIgnore]
        public TouchpadState TouchpadOutputState { get; set; }

        /// <summary>
        /// Cached PadSetting reference. Set by SettingsManager during settings load.
        /// </summary>
        [XmlIgnore]
        internal PadSetting _cachedPadSetting;

        /// <summary>
        /// Retrieves the PadSetting linked to this UserSetting.
        /// Returns the cached PadSetting set via <see cref="SetPadSetting"/>.
        /// </summary>
        public PadSetting GetPadSetting()
        {
            return _cachedPadSetting;
        }

        /// <summary>
        /// Sets the cached PadSetting for this user setting.
        /// Called by SettingsManager during settings load and sync. The
        /// device's rows come with it, so nothing cleared before counts
        /// (<see cref="UnmappedInputs"/>). A settings load and a loaded profile
        /// bring a text of their own, and set it after this.
        /// </summary>
        public void SetPadSetting(PadSetting ps)
        {
            _cachedPadSetting = ps;
            UnmappedInputs = null;
        }

        // ─────────────────────────────────────────────
        //  INotifyPropertyChanged
        // ─────────────────────────────────────────────

        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

    }

    /// <summary>What a Bliss-Box port still owes one of its slots
    /// (<see cref="UserSetting.BlissBoxOwed"/>).</summary>
    [Flags]
    public enum BlissBoxOwedMapping
    {
        None = 0,

        /// <summary>The port's default mapping, filled where the slot's
        /// fields are empty: owed by an assignment, or by a live profile
        /// change's fill.</summary>
        Default = 1,

        /// <summary>The ten button pressure rows of a change to the
        /// DualShock 3 (SIXAXIS): Full, filled where empty.</summary>
        Pressure = 2,
    }
}
