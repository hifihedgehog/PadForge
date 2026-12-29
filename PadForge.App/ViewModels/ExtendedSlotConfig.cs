using System.ComponentModel;
using System.Xml.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using PadForge.Common.Input;

namespace PadForge.ViewModels
{
    /// <summary>
    /// Per-slot Extended configuration. Drives stick/trigger/POV/button counts,
    /// HID descriptor generation, and mapping item generation. Counts come from
    /// the active HIDMaestro profile and may be overridden by the user.
    /// DirectInput limit: 8 axes max (shared between sticks and triggers),
    /// 128 buttons, 4 POVs.
    /// </summary>
    public class ExtendedSlotConfig : ObservableObject
    {
        /// <summary>DirectInput maximum axis count (shared between sticks and triggers).</summary>
        public const int MaxAxes = 8;

        private int _thumbstickCount = 2;
        public int ThumbstickCount
        {
            get => _thumbstickCount;
            set
            {
                // Each stick uses 2 axes. Clamp so total axes (sticks*2 + triggers) <= MaxAxes.
                int maxSticks = (MaxAxes - _triggerCount) / 2;
                SetProperty(ref _thumbstickCount, Math.Clamp(value, 0, Math.Max(maxSticks, 0)));
            }
        }

        private int _triggerCount = 2;
        public int TriggerCount
        {
            get => _triggerCount;
            set
            {
                // Each trigger uses 1 axis. Clamp so total axes (sticks*2 + triggers) <= MaxAxes.
                int maxTriggers = MaxAxes - _thumbstickCount * 2;
                SetProperty(ref _triggerCount, Math.Clamp(value, 0, Math.Max(maxTriggers, 0)));
            }
        }

        private int _povCount = 1;
        public int PovCount
        {
            get => _povCount;
            set => SetProperty(ref _povCount, Math.Clamp(value, 0, 4));
        }

        private int _buttonCount = 11;
        public int ButtonCount
        {
            get => _buttonCount;
            set => SetProperty(ref _buttonCount, Math.Clamp(value, 0, 128));
        }

        private bool _customize;
        /// <summary>
        /// The switch over the Extended card's fields. Off, the default, the
        /// virtual controller is the preset as HIDMaestro has it, and the
        /// fields are ignored whatever they hold. On, each field is applied on
        /// top of the preset through HMProfileBuilder. A name or an ID of the
        /// user's leaves the preset's report as it is. A count or a force
        /// feedback switch that differs from the preset's replaces it with a
        /// plain one made from the counts (<see cref="SendsPlainReport"/>).
        /// </summary>
        public bool Customize
        {
            get => _customize;
            set => SetProperty(ref _customize, value);
        }

        private bool _oemNameOverride;
        /// <summary>
        /// Whether this slot claims the Windows DirectInput OEM-name table
        /// entry for its profile's VID:PID on create. When true, Step 5
        /// calls <see cref="HIDMaestro.HMOemNameOverride.Set"/> using
        /// <see cref="ProductString"/> as the label so joy.cpl and DirectInput
        /// UIs show that string instead of whatever Windows preloaded for
        /// the VID:PID (which wins over the profile's HID iProduct for
        /// common clone PIDs like 0079:0006 "PC TWIN SHOCK Gamepad").
        /// </summary>
        public bool OemNameOverride
        {
            get => _oemNameOverride;
            set => SetProperty(ref _oemNameOverride, value);
        }

        private bool _forceFeedbackEnabled = true;
        /// <summary>
        /// Whether the virtual controller has DirectInput force feedback, the
        /// HID PID 1.0 block of its descriptor. A picked preset sets it to what
        /// the preset's own report has. Set to anything else with
        /// <see cref="Customize"/> on, it gives the controller a plain report
        /// with the block or without it (<see cref="SendsPlainReport"/>). A
        /// change takes a live controller down and makes it again, since the
        /// descriptor is fixed when HIDMaestro creates it. With Customize off
        /// it does nothing and is kept for when Customize comes back on.
        /// </summary>
        public bool ForceFeedbackEnabled
        {
            get => _forceFeedbackEnabled;
            set => SetProperty(ref _forceFeedbackEnabled, value);
        }

        private bool _keepsPresetReport = true;
        /// <summary>
        /// Whether the controller sends its preset's own report until a count
        /// or the force feedback switch differs from the preset's. A picked
        /// preset sets it. Through 7.0.0 the report was made from the counts
        /// whenever <see cref="Customize"/> was on, even when a name was all
        /// the user had changed. A controller saved that way has it off and
        /// goes on sending the report a game knows it by.
        /// </summary>
        public bool KeepsPresetReport
        {
            get => _keepsPresetReport;
            set => SetProperty(ref _keepsPresetReport, value);
        }

        /// <summary>Whether the controller sends a plain report made from the
        /// counts, and not the one of <paramref name="preset"/>, the preset it
        /// has.</summary>
        internal bool SendsPlainReport(HIDMaestro.HMProfile preset)
            => Customize && HMaestroProfileCatalog.SendsPlainReport(preset, KeepsPresetReport,
                ThumbstickCount, TriggerCount, PovCount, ButtonCount, ForceFeedbackEnabled);

        /// <summary>Readies the settings for a layout that has nothing to do
        /// with the preset, as a device cloned one to one has. Its report is
        /// always made from the counts, and it has force feedback unless the
        /// user switched it off on a preset that has it.</summary>
        internal void TakePlainReport(HIDMaestro.HMProfile preset)
        {
            if (KeepsPresetReport && !HMaestroVirtualController.DescriptorHasPidFfbBlock(preset?.DescriptorHex))
                ForceFeedbackEnabled = true;
            KeepsPresetReport = false;
            Customize = true;
        }

        private string _productString = string.Empty;
        /// <summary>
        /// User product string. Empty means "use the active profile's name"
        /// (the box then displays the profile value). When
        /// <see cref="OemNameOverride"/> is enabled the name the card shows
        /// becomes the label pushed to the DirectInput OEM-name registry via
        /// <see cref="HIDMaestro.HMOemNameOverride.Set"/>.
        /// </summary>
        public string ProductString
        {
            get => _productString;
            set => SetProperty(ref _productString, value ?? string.Empty);
        }

        private int _vendorId;
        /// <summary>
        /// User VID override. 0 means "use the active profile's VID" (the box
        /// then displays the profile value). Customize-gated like the other
        /// override fields; applied at profile-build time via
        /// <c>HMProfileBuilder.Vid</c> so the live VC actually reports it.
        /// </summary>
        public int VendorId
        {
            get => _vendorId;
            set => SetProperty(ref _vendorId, value);
        }

        private int _productId;
        /// <summary>
        /// User PID override. 0 means "use the active profile's PID". Customize-
        /// gated; applied via <c>HMProfileBuilder.Pid</c>.
        /// </summary>
        public int ProductId
        {
            get => _productId;
            set => SetProperty(ref _productId, value);
        }

        private string _axesThatCountDown = string.Empty;
        /// <summary>
        /// The axes that counted down on the slot's preset when it was picked
        /// ("Y Z Rz"): the pedals of a wheel that sends its highest value for a
        /// released one, the throttles of some flight sticks, up and down on the
        /// plain Switch 2 Pro's sticks
        /// (<see cref="PadForge.Common.Input.HMaestroProfileCatalog.AxesThatCountDownOn"/>).
        /// HIDMaestro turns such an axis around, so a row moves the control the
        /// way the device does. It did not through 2.4.3, and a user may have
        /// set Invert on the row to make a game read it right. A controller
        /// saved then names no axis here, and the ones it does not name keep the
        /// direction they had
        /// (<see cref="PadForge.Common.Input.HMaestroProfileCatalog.AxesToTurnBack"/>).
        /// </summary>
        public string AxesThatCountDown
        {
            get => _axesThatCountDown;
            set => SetProperty(ref _axesThatCountDown, value ?? string.Empty);
        }

        /// <summary>Takes what the Product String box holds when it is left.
        /// The box shows the preset's own name while the user has set none,
        /// so that name is stored as no name of the user's: the next preset
        /// then goes out under its own.</summary>
        internal void TakeProductString(string text, string presets)
            => ProductString = string.Equals(text, presets, StringComparison.Ordinal) ? string.Empty : text;

        /// <summary>As <see cref="TakeProductString"/>, for the VID
        /// box.</summary>
        internal void TakeVendorId(int typed, int presets) => VendorId = typed == presets ? 0 : typed;

        /// <summary>As <see cref="TakeProductString"/>, for the PID
        /// box.</summary>
        internal void TakeProductId(int typed, int presets) => ProductId = typed == presets ? 0 : typed;

        /// <summary>Takes a stored name and stored IDs against the preset the
        /// slot has. A settings file can hold the preset's own as if the user
        /// had typed them, and they count as none of the user's here, as in
        /// the boxes. A preset that is not in the catalog leaves them as they
        /// are stored.</summary>
        internal void TakeStoredIdentity(ExtendedSlotConfigData stored, HIDMaestro.HMProfile preset)
        {
            TakeProductString(stored.ProductString ?? string.Empty,
                string.IsNullOrEmpty(preset?.ProductString) ? preset?.Name : preset.ProductString);
            TakeVendorId(stored.VendorId, preset?.VendorId ?? 0);
            TakeProductId(stored.ProductId, preset?.ProductId ?? 0);
        }

        /// <summary>Resets every field to its fresh-install default IN
        /// PLACE. The instance must never be replaced: MainWindow wires
        /// its MarkDirty autosave hook to this object's PropertyChanged
        /// once per pad at startup, and PadPage documents the same
        /// instance-stability invariant. Settings reset therefore
        /// mutates, exactly like <see cref="TakeStored"/> does on load.
        /// Order matters for the first three writes: the stick / trigger
        /// setters clamp against each other, so triggers drop to 0 first
        /// to guarantee the stick default isn't clamped away.</summary>
        public void ResetToDefaults()
        {
            TriggerCount = 0;
            ThumbstickCount = 2;
            TriggerCount = 2;
            PovCount = 1;
            ButtonCount = 11;
            Customize = false;
            OemNameOverride = false;
            ForceFeedbackEnabled = true;
            KeepsPresetReport = true;
            ProductString = string.Empty;
            VendorId = 0;
            ProductId = 0;
            AxesThatCountDown = string.Empty;
        }

        /// <summary>Takes every value of <paramref name="other"/> IN PLACE,
        /// for the reason <see cref="ResetToDefaults"/> gives. The sticks and
        /// the triggers are written when one of them differs, with the
        /// triggers at 0 on the way, since the two setters clamp against each
        /// other. A config that has the values already raises
        /// nothing.</summary>
        internal void TakeFrom(ExtendedSlotConfig other)
        {
            if (ThumbstickCount != other.ThumbstickCount || TriggerCount != other.TriggerCount)
            {
                TriggerCount = 0;
                ThumbstickCount = other.ThumbstickCount;
                TriggerCount = other.TriggerCount;
            }
            PovCount = other.PovCount;
            ButtonCount = other.ButtonCount;
            Customize = other.Customize;
            OemNameOverride = other.OemNameOverride;
            ForceFeedbackEnabled = other.ForceFeedbackEnabled;
            KeepsPresetReport = other.KeepsPresetReport;
            ProductString = other.ProductString;
            VendorId = other.VendorId;
            ProductId = other.ProductId;
            AxesThatCountDown = other.AxesThatCountDown;
        }

        /// <summary>The settings as the settings file, a profile and the
        /// clipboard hold them, for the controller at
        /// <paramref name="slotIndex"/>.</summary>
        internal ExtendedSlotConfigData ToStored(int slotIndex) => new()
        {
            SlotIndex = slotIndex,
            ThumbstickCount = ThumbstickCount,
            TriggerCount = TriggerCount,
            PovCount = PovCount,
            ButtonCount = ButtonCount,
            OemNameOverride = OemNameOverride,
            ProductString = ProductString,
            VendorId = VendorId,
            ProductId = ProductId,
            Customize = Customize,
            ForceFeedbackEnabled = ForceFeedbackEnabled,
            KeepsPresetReport = KeepsPresetReport,
            KeepsPresetReportSpecified = KeepsPresetReport || !Customize,
            AxesThatCountDown = AxesThatCountDown,
        };

        /// <summary>Takes stored settings IN PLACE, for the reason
        /// <see cref="ResetToDefaults"/> gives. <paramref name="preset"/> is
        /// the one <see cref="TakeStoredIdentity"/> reads the name and the IDs
        /// against. An entry with Customize off that does not say which report
        /// it is comes from an earlier version. Its controller sent the preset's
        /// own and keeps it when Customize comes on. Through 7.0.0 the force
        /// feedback switch stood on for every preset, so there a stored "on"
        /// says what the preset's report has, and a stored "off" is the
        /// user's.</summary>
        internal void TakeStored(ExtendedSlotConfigData stored, HIDMaestro.HMProfile preset)
        {
            // Triggers to zero FIRST: the two setters clamp against each
            // other over one axis budget, so writing sticks against a
            // leftover trigger count silently drops the last stick.
            TriggerCount = 0;
            ThumbstickCount = stored.ThumbstickCount;
            TriggerCount = stored.TriggerCount;
            PovCount = stored.PovCount;
            ButtonCount = stored.ButtonCount;
            OemNameOverride = stored.OemNameOverride;
            TakeStoredIdentity(stored, preset);
            bool saysWhich = stored.KeepsPresetReport || stored.KeepsPresetReportSpecified || stored.Customize;
            KeepsPresetReport = stored.KeepsPresetReport || !saysWhich;
            ForceFeedbackEnabled = stored.ForceFeedbackEnabled
                && (saysWhich || preset == null
                    || HMaestroVirtualController.DescriptorHasPidFfbBlock(preset.DescriptorHex));
            Customize = stored.Customize;
            AxesThatCountDown = stored.AxesThatCountDown;
        }

        /// <summary>Total Extended axes = ThumbstickCount * 2 + TriggerCount (max 8).</summary>
        public int TotalAxes => Math.Min(ThumbstickCount * 2 + TriggerCount, MaxAxes);

        /// <summary>Maximum thumbstick count given current TriggerCount.</summary>
        public int MaxThumbsticks => (MaxAxes - _triggerCount) / 2;

        /// <summary>Maximum trigger count given current ThumbstickCount.</summary>
        public int MaxTriggers => MaxAxes - _thumbstickCount * 2;

        /// <summary>
        /// Computes the interleaved axis layout: [StickX, StickY, Trigger] per group.
        /// Sticks and triggers alternate so standard convention holds (X,Y,Z → LX,LY,LT; RX,RY,RZ → RX,RY,RT).
        /// </summary>
        public void ComputeAxisLayout(out int[] stickAxisX, out int[] stickAxisY, out int[] triggerAxis)
        {
            stickAxisX = new int[ThumbstickCount];
            stickAxisY = new int[ThumbstickCount];
            triggerAxis = new int[TriggerCount];
            int interleave = Math.Min(ThumbstickCount, TriggerCount);

            for (int g = 0; g < interleave; g++)
            {
                stickAxisX[g] = g * 3;
                stickAxisY[g] = g * 3 + 1;
                triggerAxis[g] = g * 3 + 2;
            }

            int offset = interleave * 3;
            for (int i = interleave; i < ThumbstickCount; i++)
            {
                stickAxisX[i] = offset;
                stickAxisY[i] = offset + 1;
                offset += 2;
            }
            for (int i = interleave; i < TriggerCount; i++)
                triggerAxis[i] = offset++;
        }
    }

    /// <summary>
    /// Serializable DTO for persisting ExtendedSlotConfig in PadForge.xml.
    /// </summary>
    public class ExtendedSlotConfigData
    {
        [XmlAttribute] public int SlotIndex { get; set; }
        [XmlAttribute] public int ThumbstickCount { get; set; } = 2;
        [XmlAttribute] public int TriggerCount { get; set; } = 2;
        [XmlAttribute] public int PovCount { get; set; } = 1;
        [XmlAttribute] public int ButtonCount { get; set; } = 11;
        [XmlAttribute] public bool OemNameOverride { get; set; }
        [XmlAttribute] public string ProductString { get; set; } = string.Empty;
        // 0 = use the active profile's VID/PID (no override).
        [XmlAttribute] public int VendorId { get; set; }
        [XmlAttribute] public int ProductId { get; set; }
        [XmlAttribute] public bool Customize { get; set; }
        // Default true so v3.0.0/v3.0.1/v3.0.2 PadForge.xml files (which never
        // wrote this attribute) deserialize with FFB enabled.
        [XmlAttribute] public bool ForceFeedbackEnabled { get; set; } = true;
        // Not written while empty. Files through 7.0.0 never have it.
        [XmlAttribute, DefaultValue("")] public string AxesThatCountDown { get; set; } = string.Empty;
        // Written while true, and while false only with Customize off. An entry
        // without it and with Customize on says false by that. One without it
        // and with Customize off is an earlier version's: 7.1.0 wrote it while
        // true alone, and a version before that never
        // (ExtendedSlotConfig.TakeStored).
        [XmlAttribute] public bool KeepsPresetReport { get; set; }
        // Whether the entry says it. XmlSerializer writes the attribute by this
        // and sets it for one it reads. JSON has it as a value of its own.
        [XmlIgnore] public bool KeepsPresetReportSpecified { get; set; }
    }
}
