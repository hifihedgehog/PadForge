using System;
using System.Linq;
using PadForge.Common;
using PadForge.Resources.Strings;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Models2D;
using PadForge.ViewModels;

namespace PadForge.Services
{
    /// <summary>
    /// Service that handles device management operations triggered by the UI:
    ///   - Assigning a device to a controller slot
    ///   - Unassigning a device
    ///   - Hiding/showing devices
    ///   - Creating default mappings for newly assigned devices
    /// 
    /// Bridges <see cref="DevicesViewModel"/> commands → <see cref="SettingsManager"/>
    /// and <see cref="SettingsService"/>.
    /// </summary>
    public class DeviceService
    {
        private readonly MainViewModel _mainVm;
        private readonly SettingsService _settingsService;

        /// <summary>
        /// Raised after a device is assigned to or unassigned from a slot.
        /// MainWindow subscribes to refresh PadViewModel device info.
        /// </summary>
        public event EventHandler DeviceAssignmentChanged;

        /// <summary>
        /// Raised with a slot's number right before the slot is made, gets a
        /// device or is switched on. The engine cannot build its controller yet,
        /// so MainWindow has InputService give the engine the slot's type,
        /// preset and settings first.
        /// </summary>
        internal event Action<int> SlotStarting;

        public DeviceService(MainViewModel mainVm, SettingsService settingsService)
        {
            _mainVm = mainVm ?? throw new ArgumentNullException(nameof(mainVm));
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        }

        /// <summary>An import's lighting and audio settings for the device
        /// (#561, #589) live on its Lighting and Audio cards, which only the
        /// slot's view model holds.</summary>
        private void FoldDeviceStamps(int slotIndex, Guid deviceGuid)
        {
            var sets = SettingsManager.SlotMappingSets;
            if (sets == null || slotIndex < 0 || slotIndex >= sets.Length || slotIndex >= _mainVm.Pads.Count) return;
            if (!WorkshopTuningApplier.HasDeviceStamps(sets[slotIndex])) return;
            WorkshopTuningApplier.ApplyDeviceStamps(slotIndex, _mainVm.Pads[slotIndex].GetOrCreateDeviceConfig(deviceGuid));
        }

        /// <summary>
        /// Wires event handlers from the DevicesViewModel and PadViewModels
        /// to this service's handler methods.
        /// </summary>
        public void WireEvents()
        {
            _mainVm.Devices.ToggleSlotRequested += OnToggleSlot;
            _mainVm.Devices.RemoveDeviceRequested += OnRemoveDevice;
            _mainVm.Devices.DeviceHidingChanged += OnDeviceHidingChanged;
            _mainVm.Devices.ListHidingRequested += OnListHidingRequested;
            _mainVm.Devices.BatchSlotRequested += OnBatchSlotRequested;
        }

        /// <summary>
        /// Unwires event handlers.
        /// </summary>
        public void UnwireEvents()
        {
            _mainVm.Devices.ToggleSlotRequested -= OnToggleSlot;
            _mainVm.Devices.RemoveDeviceRequested -= OnRemoveDevice;
            _mainVm.Devices.DeviceHidingChanged -= OnDeviceHidingChanged;
            _mainVm.Devices.ListHidingRequested -= OnListHidingRequested;
            _mainVm.Devices.BatchSlotRequested -= OnBatchSlotRequested;
        }

        // ─────────────────────────────────────────────
        //  Assign to slot
        // ─────────────────────────────────────────────

        /// <summary>
        /// Assigns a device (by GUID) to a specific slot. Used by cross-panel drag-and-drop.
        /// </summary>
        public void AssignDeviceToSlot(Guid instanceGuid, int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= InputManager.MaxPads) return;

            var row = _mainVm.Devices.Devices
                .OfType<ViewModels.DeviceRowViewModel>()
                .FirstOrDefault(d => d.InstanceGuid == instanceGuid);
            if (row == null) return;

            // Check if already assigned to this slot.
            if (row.AssignedSlots.Contains(slotIndex)) return;

            _settingsService.FlushPendingDeviceEdits();

            // Auto-create the virtual controller slot if it doesn't exist yet.
            if (!SettingsManager.SlotCreated[slotIndex])
            {
                // Seed the category default, as CreateSlot does: the engine
                // falls back to this default silently when SlotProfileIds is
                // null, so without the seed the profile dropdown shows NO
                // selection on a slot that is in fact running the default.
                _mainVm.Pads[slotIndex].ProfileId =
                    InputManager.GetDefaultProfileId(_mainVm.Pads[slotIndex].OutputType);
                // The new slot's data is authored under that profile. When
                // the pad already carried it, the setter did not run and the
                // stamp a deleted slot left unknown would stay unknown.
                SettingsManager.StampNintendoWire(slotIndex, _mainVm.Pads[slotIndex].ProfileId);
                SlotStarting?.Invoke(slotIndex);
                SettingsManager.SlotCreated[slotIndex] = true;
                SettingsManager.SlotEnabled[slotIndex] = true;
                // A parked UI timer runs the engine's idle rule at once, also
                // when the assignment below returns early.
                UiWake.Request();
                SettingsManager.SlotOrders.Add(slotIndex, _mainVm.Pads[slotIndex].OutputType);
            }
            else
            {
                // A script can pick the preset of an empty slot and give it a
                // device before the next UI pass.
                SlotStarting?.Invoke(slotIndex);
            }

            var us = SettingsManager.AssignDeviceToSlot(instanceGuid, slotIndex);
            if (us == null) return;

            var udForGuid = SettingsManager.FindDeviceByInstanceGuid(instanceGuid);
            if (udForGuid != null) us.ProductGuid = udForGuid.ProductGuid;

            var existingPs = us.GetPadSetting();
            var outputType = _mainVm.Pads[slotIndex].OutputType;
            var slotProfileId = _mainVm.Pads[slotIndex].ProfileId;
            if (existingPs == null || IsForeignPadSetting(existingPs, udForGuid, outputType, slotProfileId))
            {
                if (existingPs != null)
                    SettingsService.StripDeviceFromSlot(instanceGuid, slotIndex);
                var ps = SettingsManager.CreateDefaultPadSetting(udForGuid, outputType, slotProfileId,
                    _mainVm.Pads[slotIndex].ExtendedConfig);
                us.SetPadSetting(ps);
                us.PadSettingChecksum = ps.PadSettingChecksum;
                // A Bliss-Box port with nothing to place its controls through
                // owes the slot its default. A fresh default replaces whatever
                // the assignment owed before.
                PadForge.Common.Input.BlissBoxRuntime.NoteOwedDefault(us, udForGuid, fresh: true);
            }
            else
            {
                FillEmptyAutoMappingsIfApplicable(existingPs, udForGuid, outputType, slotProfileId);
                // A Bliss-Box port with no placement answered nothing here.
                PadForge.Common.Input.BlissBoxRuntime.NoteOwedDefault(us, udForGuid, fresh: false);
            }

            // A Workshop import parks its device tuning on the slot
            // because it runs before any device exists. Now that one
            // does, fold those stamps into the device's OWN settings so
            // the existing cards show and edit them, and the engine has
            // one place to read instead of an invisible override.
            WorkshopTuningApplier.ApplyToAssignedDevice(slotIndex, us.GetPadSetting(), us.InstanceGuid.ToString());
            FoldDeviceStamps(slotIndex, us.InstanceGuid);

            row.SetAssignedSlots(SettingsManager.GetAssignedSlots(instanceGuid));

            // Auto-enable input hiding defaults for newly assigned devices.
            AutoEnableHidingDefaults(udForGuid, row);

            _settingsService.MarkDirty();
            SettingsService.RefreshMappingSetsFromLegacy();
            _mainVm.StatusText = string.Format(Strings.Instance.Status_DeviceAssigned_Format, row.DeviceName, ResolveDisplaySlotNumber(slotIndex));
            // A parked UI timer runs the engine's idle rule at once.
            UiWake.Request();
            DeviceAssignmentChanged?.Invoke(this, EventArgs.Empty);
            DeviceHidingStateChanged?.Invoke(this, EventArgs.Empty);
        }

        // ─────────────────────────────────────────────
        //  Toggle slot assignment (multi-slot)
        // ─────────────────────────────────────────────

        /// <summary>
        /// Toggles the selected device's assignment to a specific slot.
        /// Supports multi-slot: a device can be assigned to multiple slots.
        /// </summary>
        private void OnToggleSlot(object sender, int slotIndex)
        {
            var selectedRow = _mainVm.Devices.SelectedDevice;
            if (selectedRow == null) return;

            SetDeviceSlotAssignment(selectedRow.InstanceGuid, slotIndex,
                !SettingsManager.GetAssignedSlots(selectedRow.InstanceGuid).Contains(slotIndex));
        }

        /// <summary>A batch chip on the Devices page (#611): every picked
        /// device onto the slot or off it, each by the one-device step.</summary>
        private void OnBatchSlotRequested(object sender, (int PadIndex, bool Assign, IReadOnlyList<Guid> Devices) request)
        {
            foreach (var guid in request.Devices)
                SetDeviceSlotAssignment(guid, request.PadIndex, request.Assign);
            _mainVm.Devices.RefreshSlotButtons();
        }

        /// <summary>Hide from List or Show in List (#611): the state goes on
        /// each device's record, which the next fill of its row reads
        /// (InputService.PopulateDeviceRow), and the settings are saved. The
        /// device's input is untouched.</summary>
        private void OnListHidingRequested(object sender, (IReadOnlyList<Guid> Devices, bool Hidden) request)
        {
            bool any = false;
            foreach (var guid in request.Devices)
            {
                var ud = SettingsManager.FindDeviceByInstanceGuid(guid);
                if (ud == null || ud.HiddenFromList == request.Hidden) continue;
                ud.HiddenFromList = request.Hidden;
                any = true;
            }
            if (any) _settingsService.MarkDirty();
        }

        /// <summary>Set one route without changing the selected device. Repeated requests are no-ops.</summary>
        public bool SetDeviceSlotAssignment(Guid instanceGuid, int slotIndex, bool assigned)
        {
            if (slotIndex < 0 || slotIndex >= InputManager.MaxPads) return false;
            var row = _mainVm.Devices.FindByGuid(instanceGuid);
            if (row == null) return false;
            var current = SettingsManager.GetAssignedSlots(instanceGuid);
            row.SetAssignedSlots(current);
            if (current.Contains(slotIndex) == assigned) return true;
            if (assigned) AssignDeviceToSlot(instanceGuid, slotIndex);
            else UnassignFromSlot(row, slotIndex);
            return SettingsManager.GetAssignedSlots(instanceGuid).Contains(slotIndex) == assigned;
        }

        private void UnassignFromSlot(ViewModels.DeviceRowViewModel row, int slotIndex)
        {
            _settingsService.FlushPendingDeviceEdits();

            Guid instanceGuid = row.InstanceGuid;
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.RemoveAll(s => s.InstanceGuid == instanceGuid && s.MapTo == slotIndex);

            SettingsService.StripDeviceFromSlot(instanceGuid, slotIndex);
            _mainVm.Pads[slotIndex].RemoveDeviceConfig(instanceGuid);
            var remaining = SettingsManager.GetAssignedSlots(instanceGuid);
            if (remaining.Count == 0)
            {
                var device = SettingsManager.FindDeviceByInstanceGuid(instanceGuid);
                if (device != null)
                {
                    device.HidHideEnabled = false;
                    device.ConsumeInputEnabled = false;
                    row.HidHideEnabled = false;
                    row.ConsumeInputEnabled = false;
                }
            }
            row.SetAssignedSlots(remaining);
            _mainVm.StatusText = string.Format(Strings.Instance.Status_DeviceUnassignedSlot_Format,
                row.DeviceName, ResolveDisplaySlotNumber(slotIndex));
            _settingsService.MarkDirty();
            // A parked UI timer runs the engine's idle rule at once.
            UiWake.Request();
            DeviceAssignmentChanged?.Invoke(this, EventArgs.Empty);
            DeviceHidingStateChanged?.Invoke(this, EventArgs.Empty);
        }

        // ─────────────────────────────────────────────
        //  Remove device
        // ─────────────────────────────────────────────

        /// <summary>
        /// Removes a device and its associated settings entirely.
        /// The device record, any UserSettings pointing to it, and PadSettings
        /// are all deleted from SettingsManager. The virtual controller slot
        /// itself is NOT deleted. It remains as an empty slot. A keyboard
        /// screen's choices go with its row, and a Bliss-Box port's go back
        /// to the defaults, keeping the copy of the adapter's own picture.
        /// </summary>
        private void OnRemoveDevice(object sender, Guid instanceGuid)
        {
            _settingsService.FlushPendingDeviceEdits();

            SettingsManager.RemoveDevice(instanceGuid);
            foreach (var pad in _mainVm.Pads)
                pad.RemoveDeviceConfig(instanceGuid);
            KeyboardScreenService.Forget(_mainVm.Settings, instanceGuid);
            DreamcastScreenService.Forget(_mainVm.Settings, instanceGuid);
            _settingsService.MarkDirty();
            _mainVm.StatusText = Strings.Instance.Status_DeviceRemoved;

            // Refresh sidebar/Home device info (slot persists, just empty now).
            // A parked UI timer runs the engine's idle rule at once.
            UiWake.Request();
            DeviceAssignmentChanged?.Invoke(this, EventArgs.Empty);
        }

        // ─────────────────────────────────────────────
        //  Device hiding toggle
        // ─────────────────────────────────────────────

        /// <summary>
        /// Raised when a device's hiding toggle (HidHide or ConsumeInput) changes.
        /// InputService subscribes to re-apply device hiding.
        /// </summary>
        public event EventHandler DeviceHidingStateChanged;

        /// <summary>
        /// Handles a device hiding toggle change from the UI. Writes the new state
        /// to UserDevice and notifies listeners to re-apply hiding.
        /// </summary>
        private void OnDeviceHidingChanged(object sender, Guid instanceGuid)
        {
            var row = _mainVm.Devices.FindByGuid(instanceGuid);
            if (row == null) return;

            var ud = SettingsManager.FindDeviceByInstanceGuid(instanceGuid);
            if (ud != null)
            {
                ud.HidHideEnabled = row.HidHideEnabled;
                ud.ConsumeInputEnabled = row.ConsumeInputEnabled;
                // Force Raw Joystick Mode makes the device's mapping manual,
                // so nothing its Bliss-Box port owed a slot is filled.
                if (row.ForceRawJoystickMode && !ud.ForceRawJoystickMode)
                    CancelOwedMappingForDevice(instanceGuid);
                ud.ForceRawJoystickMode = row.ForceRawJoystickMode;
                ud.IdleDisconnectSeconds = Math.Max(0, row.IdleDisconnectMinutes) * 60;
                if (ud.MouseDpi != row.MouseDpi)
                {
                    ud.MouseDpi = row.MouseDpi;
                    // A source's line reads its travel in centimeters again.
                    PadForge.ViewModels.MouseDpiNotice.Instance.Raise();
                }
                ud.QuickChargeEnabled = row.QuickChargeEnabled;
                ud.GunCalibration = row.GunCalibration ?? string.Empty;
                // A connected gun scales its aim by the new window at once, and
                // so does a Wii Remote calibrated as a light gun (#485).
                if (ud.Device is PadForge.Engine.SdlDeviceWrapper gun)
                {
                    if (gun.IsGunCon2)
                        gun.GunCon2Calibration = PadForge.Engine.GunCon2Calibration.Parse(ud.GunCalibration);
                    else if (gun.HasIrCamera)
                        gun.WiiPointerCalibration = PadForge.Engine.GunCon2Calibration.TryParse(ud.GunCalibration, out var pointer)
                            ? pointer : null;
                }
            }

            _settingsService.MarkDirty();
            DeviceHidingStateChanged?.Invoke(this, EventArgs.Empty);
        }

        // ─────────────────────────────────────────────
        //  Unassign
        // ─────────────────────────────────────────────

        /// <summary>
        /// Unassigns a device from its current slot.
        /// </summary>
        /// <param name="instanceGuid">Device to unassign.</param>
        public void UnassignDevice(Guid instanceGuid)
        {
            _settingsService.FlushPendingDeviceEdits();

            SettingsManager.UnassignDevice(instanceGuid);

            // Strip every per-VC MappingSet source bound to this device.
            // Without this, an immediate reassign would still see the
            // device's prior auto-mapped / user-edited sources sitting
            // in the slot's MappingSet — they got carved out by the
            // legacy merge's "departed device" pass, but only once the
            // event-handler chain ran. Doing it synchronously here makes
            // unassign atomic: the device's mappings are GONE the moment
            // the call returns, and the autosave's PushUi pass can't
            // race in to write VM state back to the MappingSet before
            // the strip happens.
            SettingsService.StripDeviceFromAllSlots(instanceGuid);

            // The device's per-slot config (lighting, adaptive triggers,
            // audio chain) is per-assignment state and goes with the
            // assignment, for the same atomicity reason as the strip
            // above. UpdatePadDeviceInfo prunes too, on its next pass.
            foreach (var pad in _mainVm.Pads)
                pad.RemoveDeviceConfig(instanceGuid);

            var row = _mainVm.Devices.FindByGuid(instanceGuid);
            if (row != null)
                row.SetAssignedSlots(new System.Collections.Generic.List<int>());

            // Retiring EVERY route is the final-assignment case by definition, so
            // it owes the same cleanup the single-slot path does when the last
            // one leaves: hiding and consumption are assignment state, and a
            // device left flagged after its last route went stays cloaked with
            // nothing routing it.
            var device = SettingsManager.FindDeviceByInstanceGuid(instanceGuid);
            if (device != null)
            {
                device.HidHideEnabled = false;
                device.ConsumeInputEnabled = false;
                if (row != null)
                {
                    row.HidHideEnabled = false;
                    row.ConsumeInputEnabled = false;
                }
            }

            _settingsService.MarkDirty();

            // A parked UI timer runs the engine's idle rule at once.
            UiWake.Request();
            DeviceAssignmentChanged?.Invoke(this, EventArgs.Empty);
            DeviceHidingStateChanged?.Invoke(this, EventArgs.Empty);
        }

        // ─────────────────────────────────────────────
        //  Virtual controller slot management
        // ─────────────────────────────────────────────

        /// <summary>
        /// Creates the next available virtual controller slot with the specified type.
        /// Returns the slot index (0–15) or -1 if all slots are taken.
        /// </summary>
        public int CreateSlot(VirtualControllerType controllerType = VirtualControllerType.Xbox)
        {
            // Per-type capacity (VR is capped at one, see
            // SettingsManager.CanSlotTakeType). Guarding here means every
            // present and future caller inherits it.
            if (!SettingsManager.CanSlotTakeType(controllerType,
                    pi => _mainVm.Pads[pi].OutputType))
                return -1;

            for (int i = 0; i < InputManager.MaxPads; i++)
            {
                if (!SettingsManager.SlotCreated[i])
                {
                    _settingsService.FlushPendingDeviceEdits();

                    // Set OutputType BEFORE SlotCreated so that the PropertyChanged
                    // handler's call to RefreshNavControllerItems() sees SlotCreated[i]=false
                    // and doesn't trigger a premature sidebar rebuild.
                    _mainVm.Pads[i].OutputType = controllerType;

                    // Populate ProfileId with the category default so the
                    // profile-picker dropdown shows the selected default
                    // immediately on create. Engine-side CreateVirtualController
                    // falls back to the same default when SlotProfileIds is
                    // null, but that fallback is silent — without this the
                    // dropdown would show no selection until the user picks
                    // one manually.
                    _mainVm.Pads[i].ProfileId = InputManager.GetDefaultProfileId(controllerType);
                    // The new slot's data is authored under that profile.
                    // When the pad already carried the type and the profile
                    // (a slot deleted and created again), neither setter ran
                    // and the stamp the delete cleared would stay unknown,
                    // so the first live preset change read as a restore: a
                    // pick of the DualShock 3 Full filled no pressure rows.
                    SettingsManager.StampNintendoWire(i, _mainVm.Pads[i].ProfileId);

                    SlotStarting?.Invoke(i);
                    SettingsManager.SlotCreated[i] = true;
                    SettingsManager.SlotEnabled[i] = true;
                    // A parked UI timer runs the engine's idle rule at once.
                    UiWake.Request();
                    SettingsManager.SlotOrders.Add(i, controllerType);
                    _settingsService.MarkDirty();
                    DeviceAssignmentChanged?.Invoke(this, EventArgs.Empty);
                    return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// Deletes a virtual controller slot. Unassigns all devices from it.
        /// Returns the type of the deleted slot AND its pre-removal
        /// position in the matching group's order list so callers can
        /// drive the per-group <c>OnSlotDeleted</c> bubble-down cascade
        /// without re-querying after the order list has been mutated.
        /// </summary>
        public SlotDeletionInfo DeleteSlot(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= InputManager.MaxPads)
                return new SlotDeletionInfo(VirtualControllerType.Xbox, -1);

            // Capture before the reset wipes OutputType and SlotOrders.Remove
            // mutates the group's position list. Both are inputs to the
            // bubble-down cascade in InputService.OnSlotDeleted.
            var deletedType = _mainVm.Pads[slotIndex].OutputType;
            int oldPosition = SettingsManager.SlotOrders.GetOrderFor(deletedType).IndexOf(slotIndex);
            // The toast's slot number belongs in this same capture. It was the
            // one status message in this file using the raw slotIndex + 1 while
            // its three siblings resolve the DISPLAY number, so a reordered
            // slot was announced as deleted under a number the user never saw.
            // Resolving it after the removal below would not work either: the
            // slot is gone from the order by then.
            int displayNo = ResolveDisplaySlotNumber(slotIndex);

            _settingsService.FlushPendingDeviceEdits();

            SettingsManager.SlotCreated[slotIndex] = false;
            SettingsManager.SlotEnabled[slotIndex] = true; // Reset to default.
            // A parked UI timer runs the engine's idle rule at once.
            UiWake.Request();
            SettingsManager.SlotOrders.Remove(slotIndex, deletedType);
            // The slot's mapping data goes with it, so no wire owns the
            // index any more.
            SettingsManager.StampNintendoWire(slotIndex, null);

            // Reset PadViewModel so stale settings (deadzone, sensitivity, etc.)
            // don't leak into the next controller created in this slot.
            _mainVm.Pads[slotIndex].ResetAllSettings();

            // Clear the PadVm's selected device too — otherwise the mapping
            // grid retains the previously-loaded device's mapping rows even
            // after the UserSetting it was driven by has been removed. With
            // SelectedMappedDevice null, RebuildMappings produces an empty
            // grid and a new occupant of this slot starts clean.
            _mainVm.Pads[slotIndex].SelectedMappedDevice = null;
            InputService.LoadDefaultTuning(_mainVm.Pads[slotIndex]);

            // Unassign all devices mapped to this slot.
            // Remove entries that are ONLY mapped to this slot (orphans).
            // Keep entries that are also mapped to other slots via separate UserSetting instances.
            var settings = SettingsManager.UserSettings;
            if (settings != null)
            {
                lock (settings.SyncRoot)
                {
                    for (int i = settings.Items.Count - 1; i >= 0; i--)
                    {
                        var us = settings.Items[i];
                        if (us.MapTo == slotIndex)
                        {
                            // Remove entirely — no reason to keep a MapTo=-1 entry.
                            // If the device is later assigned to a new slot, a fresh
                            // UserSetting will be created by the assignment logic.
                            settings.Items.RemoveAt(i);
                        }
                    }
                }
            }

            _settingsService.MarkDirty();
            _mainVm.StatusText = string.Format(Strings.Instance.Status_VCDeleted_Format, displayNo);
            DeviceAssignmentChanged?.Invoke(this, EventArgs.Empty);
            return new SlotDeletionInfo(deletedType, oldPosition);
        }

        /// <summary>
        /// Sets the enabled state of a virtual controller slot. A parked UI
        /// timer takes it on the pass the wake posts, so the engine leaves or
        /// enters idle at once.
        /// </summary>
        public void SetSlotEnabled(int slotIndex, bool enabled)
        {
            if (slotIndex < 0 || slotIndex >= InputManager.MaxPads) return;

            // A script can change the type of a slot that is off and switch the
            // slot on before the next UI pass.
            if (enabled) SlotStarting?.Invoke(slotIndex);
            SettingsManager.SlotEnabled[slotIndex] = enabled;
            UiWake.Request();
            _settingsService.MarkDirty();
        }

        /// <summary>Maps a raw 0-based <paramref name="slotIndex"/> to the
        /// 1-based global slot number the user sees in the UI (badges,
        /// Home, sidebar, Pad page header). That ordering walks the
        /// VC type groups (Xbox → PlayStation → Extended → KbM → MIDI),
        /// so a PlayStation slot at padIndex=2 might be VC #1 in the UI
        /// — the prior <c>slotIndex + 1</c> form silently disagreed with
        /// every other display, producing the "Assigned to Virtual
        /// Controller 3" status while the user clicked badge #2. Falls
        /// back to <c>slotIndex + 1</c> when the slot isn't in any
        /// group's order list yet (auto-created during this same call).
        /// </summary>
        private static int ResolveDisplaySlotNumber(int slotIndex)
        {
            int global = SettingsManager.SlotOrders.GetGlobalSlotNumber(slotIndex);
            return global > 0 ? global : slotIndex + 1;
        }

        /// <summary>Runs the automap for <paramref name="profileId"/> over
        /// every device on a slot, filling targets that are EMPTY and
        /// leaving everything the user bound alone.
        ///
        /// <para>This is what a profile change within one output type needs.
        /// A type change re-authors the whole surface through
        /// SettingsManager.ReAutoMapSlot, but changing an Extended slot from
        /// one profile to another keeps the surface and only ADDS targets:
        /// the Steam Controller 2026 has a D-pad and a Quick Access button
        /// the Steam Deck's wire does not, and those rows came up empty
        /// because nothing re-ran the automap for them.</para>
        ///
        /// <para>A row the user cleared is empty too, and it stays empty
        /// (<see cref="RowsTheUserCleared"/>), as between two PlayStation
        /// presets (<see cref="FillEmptyPresetMappingsForSlot"/>).</para>
        ///
        /// <para>Snapshot the slot under the UserSettings lock and resolve
        /// devices outside it. FindDeviceByInstanceGuid takes the
        /// UserDevices lock, and taking it while holding UserSettings
        /// inverts the canonical order into an ABBA deadlock with the
        /// disconnect and migration paths.</para></summary>
        /// <param name="cleared">What the user cleared on the outgoing preset.
        /// Without it every empty target fills.</param>
        /// <param name="layout">The new preset's layout on an Extended slot. A
        /// numbered preset's raw rows are named by it.</param>
        public static void FillEmptyAutoMappingsForSlot(int padIndex,
            Engine.VirtualControllerType outputType, string profileId,
            System.Collections.Generic.Dictionary<Guid, ClearedRows> cleared = null,
            ViewModels.ExtendedSlotConfig layout = null)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null) return;

            var slot = new System.Collections.Generic.List<UserSetting>();
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                    if (us.MapTo == padIndex) slot.Add(us);
            }

            foreach (var us in slot)
            {
                var ud = SettingsManager.FindDeviceByInstanceGuid(us.InstanceGuid);
                var ps = us.GetPadSetting();
                if (ud == null || ps == null) continue;
                var map = PadForge.Common.Input.BlissBoxRuntime.MapFor(us, ud);
                var stay = cleared != null && cleared.TryGetValue(us.InstanceGuid, out var rows) ? rows : null;
                FillEmptyAutoMappingsIfApplicable(ps, ud, outputType, profileId, stay, map);
                ps.UpdateChecksum();
                us.PadSettingChecksum = ps.PadSettingChecksum;
                // A Bliss-Box port with nothing in it owes its default until
                // it can be placed. The rows its last controller has on this
                // preset are made above, so what is empty of them was cleared
                // and stays so. The next controller gets what it has beyond
                // them.
                if (PadForge.Common.Input.BlissBoxRuntime.DefaultOwed(ud))
                {
                    us.BlissBoxOwed |= BlissBoxOwedMapping.Default;
                    var kept = (us.BlissBoxKeptTargets ?? Array.Empty<string>()).Concat(stay?.Targets ?? Enumerable.Empty<string>());
                    if (map != null)
                        kept = kept.Concat(RawRowsOf(DefaultOn(ud, map, outputType, profileId, layout))
                            .Select(e => e.Key).Where(t => string.IsNullOrEmpty(ps.GetRawMapping(t))));
                    KeepTargets(us, kept);
                }
                else if (map != null) us.BlissBoxMappedFor = map.Key;
            }
        }

        /// <summary>The default mapping a device has on a slot, a Bliss-Box
        /// port's through <paramref name="map"/>
        /// (BlissBoxRuntime.MapFor).</summary>
        private static PadSetting DefaultOn(UserDevice ud, PadForge.Engine.Common.BlissBox.BlissBoxGamepadMap map,
            Engine.VirtualControllerType outputType, string profileId, ViewModels.ExtendedSlotConfig layout = null,
            bool pedalsByPlace = false)
            => map != null ? SettingsManager.CreateDefaultPadSetting(ud, outputType, profileId, layout, map, pedalsByPlace)
                : SettingsManager.CreateDefaultPadSetting(ud, outputType, profileId, layout, pedalsByPlace);

        /// <summary>Writes <see cref="UserSetting.BlissBoxKeptTargets"/>, null
        /// for none.</summary>
        private static void KeepTargets(UserSetting us, System.Collections.Generic.IEnumerable<string> targets)
        {
            var kept = targets.Distinct(StringComparer.Ordinal).ToArray();
            us.BlissBoxKeptTargets = kept.Length > 0 ? kept : null;
        }

        /// <summary>The rows of a Nintendo or an Extended preset that are no
        /// raw position: its touch surface and its motion.</summary>
        private static readonly string[] SurfaceTargets =
        {
            nameof(PadSetting.TouchpadX1), nameof(PadSetting.TouchpadY1), nameof(PadSetting.TouchpadContact1),
            nameof(PadSetting.TouchpadX2), nameof(PadSetting.TouchpadY2), nameof(PadSetting.TouchpadContact2),
            nameof(PadSetting.MotionGyro), nameof(PadSetting.MotionAccel),
        };

        /// <summary>What a live change of preset leaves empty on a device: the
        /// new preset's targets, and the inputs that get no row on it.</summary>
        public sealed record ClearedRows(System.Collections.Generic.HashSet<string> Targets,
            System.Collections.Generic.HashSet<string> Inputs);

        /// <summary>Reads what the user cleared on each device of a slot,
        /// before a live change of preset moves anything: each row the
        /// device's default on the outgoing preset maps and that is empty.
        ///
        /// <para>Between two presets whose rows name controls a raw row is
        /// followed by its control, as the move of the rows follows it, so a
        /// D-pad cleared on a hat stays cleared on four buttons. A numbered
        /// preset's rows name none. On the way to one or from one the input
        /// the default gave the row counts, and the new preset maps it
        /// nowhere.</para>
        ///
        /// <para>On the 2015 Steam Controller the right stick's click and the
        /// right trackpad's have one place. There a cleared one counts by its
        /// input on a device with two touchpads, so that the other can still
        /// have the place.</para>
        ///
        /// <para>The outgoing preset may have no row for what was cleared on
        /// an earlier one. Each device's setting keeps it from one change to
        /// the next (<see cref="UserSetting.UnmappedInputs"/>). A control
        /// counts until its row is filled, and an input until a row reads
        /// it.</para></summary>
        public static System.Collections.Generic.Dictionary<Guid, ClearedRows> RowsTheUserCleared(int padIndex,
            Engine.VirtualControllerType outputType, string fromProfileId, ViewModels.ExtendedSlotConfig fromLayout,
            string toProfileId)
        {
            var cleared = new System.Collections.Generic.Dictionary<Guid, ClearedRows>();
            bool Named(string profileId) => outputType == Engine.VirtualControllerType.Nintendo
                || Models2D.NintendoPreviewMap.IsLettered(profileId);
            bool fromNamed = Named(fromProfileId), toNamed = Named(toProfileId), byRole = fromNamed && toNamed;
            var rows = RowsOf(padIndex);
            var shared = Models2D.NintendoPreviewMap.SharedPlaceOf(fromProfileId);
            string sharedNext = Models2D.NintendoPreviewMap.SharedPlaceOf(toProfileId)?.Raw;

            foreach (var us in SettingsManager.GetSettingsForSlot(padIndex))
            {
                var ud = SettingsManager.FindDeviceByInstanceGuid(us.InstanceGuid);
                var ps = us.GetPadSetting();
                if (ud == null || ps == null) continue;
                var map = PadForge.Common.Input.BlissBoxRuntime.MapFor(us, ud);
                var made = MadeOn(rows, ud, map, outputType, fromProfileId, fromLayout);
                var stay = new ClearedRows(new(StringComparer.Ordinal), new(StringComparer.Ordinal));

                bool Empty(string target) => string.IsNullOrEmpty(SettingsManager.IsRawPosition(target) ? ps.GetRawMapping(target) : Field(ps, target))
                    && !ReadsOnBase(rows, us.InstanceGuid, t => t == target, _ => true);
                // The fill also gives a device the standard gamepad's rows.
                // They reach no control of an Extended preset, so an input
                // counts as read on a raw row alone.
                bool Reads(string input) => RawRowsOf(ps).Any(e => e.Value == input)
                    || ReadsOnBase(rows, us.InstanceGuid, SettingsManager.IsRawPosition, i => i == input);

                // The controls whose row the user cleared, those from earlier
                // presets first. The slot's set keeps an emptied motion row
                // by itself, on every preset.
                var controls = ClearedControlsOf(us);
                foreach (var target in SurfaceTargets)
                {
                    if (!Empty(target)) controls.Remove(target);
                    else if (Field(made, target) is { Length: > 0 } input)
                    {
                        if (MappingSetMigrator.IsMotionTarget(target)) stay.Targets.Add(target);
                        else controls[target] = input;
                    }
                }

                // The inputs nothing reads, those from earlier presets first.
                var unmapped = new System.Collections.Generic.Dictionary<string, bool>(StringComparer.Ordinal);
                void Note(string input, bool byTheUser)
                {
                    if (!Reads(input)) unmapped[input] = byTheUser || unmapped.GetValueOrDefault(input);
                }
                foreach (var (input, byTheUser) in UnmappedInputsOf(us))
                {
                    Note(input, byTheUser);
                    // A numbered row names no control. One the user gives the
                    // input there is his word on the control it was taken
                    // off as well.
                    if (!fromNamed && !unmapped.ContainsKey(input))
                        foreach (var control in controls.Where(c => c.Value == input).Select(c => c.Key).ToList()) controls.Remove(control);
                }

                var mapped = RawRowsOf(made).Select(e => (e.Key, e.Value)).ToList();
                // On a preset without a row for the device its rows are the
                // Custom preset's (RawDefault). Rows the user changed keep the
                // numbers they had, and a device put on the slot there has no
                // row. Neither tells what the user cleared.
                if (mapped.Count == 0 && !byRole && rows != null)
                {
                    var kept = RawDefault(ud, map, fromProfileId, fromLayout);
                    if (SourcesAsMade(rows, us.InstanceGuid, kept) != null) mapped.AddRange(kept.Select(e => (e.Key, e.Value)));
                }
                if (!fromNamed)
                {
                    // The rows in an older settings file can be ones a change
                    // of type made over a layout of eleven buttons. With every
                    // row after those empty, the automap never made them.
                    var first = RawDefault(ud, map, fromProfileId, new ViewModels.ExtendedSlotConfig());
                    var later = mapped.Where(e => !first.ContainsKey(e.Key)).ToList();
                    if (later.All(e => Empty(e.Key)))
                    {
                        mapped.RemoveAll(later.Contains);
                        foreach (var row in later) Note(row.Value, byTheUser: false);
                    }
                }
                foreach (var (target, input) in mapped)
                {
                    bool empty = Empty(target);
                    foreach (var (control, byDefault) in StandsFor(target, input))
                    {
                        if (control != null)
                        {
                            // A row that is empty because its input was cleared
                            // earlier is not one the user cleared.
                            if (!empty) controls.Remove(control);
                            else if (!unmapped.GetValueOrDefault(byDefault)) controls[control] = byDefault;
                        }
                        if (!empty || byRole) continue;
                        stay.Inputs.Add(byDefault);
                        Note(byDefault, byTheUser: true);
                    }
                }

                // Another controller can be in a Bliss-Box port than the one
                // its rows were made for. What was cleared of a control that
                // only the earlier one has is known from that one.
                if (fromNamed && map != null && PadForge.Common.Input.BlissBoxRuntime.MappedFor(us) is { } earlier && earlier != map)
                    foreach (var row in RawRowsOf(DefaultOn(ud, earlier, outputType, fromProfileId, fromLayout)))
                    {
                        if (mapped.Exists(e => e.Key == row.Key)) continue;
                        bool empty = Empty(row.Key);
                        foreach (var (control, input) in StandsFor(row.Key, row.Value))
                            if (control == null) continue;
                            else if (empty) controls.TryAdd(control, input);
                            else controls.Remove(control);
                    }

                // A mapped row's control, null on a numbered preset, and the
                // input the automap gives it. The place two controls share
                // stands for the control of each input the device has there
                // (SettingsManager.ControlOf). Empty it stands for the one it
                // was before, else for both with a device that has both
                // clicks, and for the one the automap's input belongs to with
                // any other.
                System.Collections.Generic.IEnumerable<(string Control, string Input)> StandsFor(string target, string input)
                {
                    if (target != shared?.Raw)
                    {
                        yield return (fromNamed ? Models2D.NintendoPreviewMap.ToPreview(target, fromProfileId) : null, input);
                        yield break;
                    }
                    string device = us.InstanceGuid.ToString(), stick = SettingsManager.StickClickOf(ud), pad = SettingsManager.RightPadClickOf(ud);
                    var row = rows?.Find(r => r?.Target == target && string.Equals(r.LayerMask ?? "Base", "Base", StringComparison.Ordinal));
                    var there = (row?.Sources ?? new()).Where(s => Guid.TryParse(s?.DeviceGuid, out var reads) && reads == us.InstanceGuid)
                        .Select(s => s.Descriptor)
                        .Append(PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(ps.GetRawMapping(target), out _, out _))
                        .Where(i => !string.IsNullOrEmpty(i))
                        .Select(i => SettingsManager.ControlOf(row, device, i, shared)).Distinct().ToList();
                    if (there.Count == 0)
                    {
                        if (row?.ControlBefore() is { } before) there.Add(before);
                        else if (pad != null && stick.Length > 0) there.AddRange(new[] { shared.Shares, shared.Named });
                        else there.Add(SettingsManager.ControlOf(null, device, input, shared));
                    }
                    foreach (string control in there)
                        yield return (control, control == shared.Shares ? stick.Length > 0 ? stick : input : pad ?? input);
                }

                // The new preset leaves a control it has empty. A numbered one
                // has none, and there the input counts in the control's place.
                // It counts as well on the one place of the two right clicks,
                // which the other click can still have with two touchpads.
                foreach (var (control, input) in controls)
                {
                    if (SurfaceTargets.Contains(control)) stay.Targets.Add(control);
                    else if (toNamed && Models2D.NintendoPreviewMap.ToRaw(control, toProfileId) is { } target)
                    {
                        if (target == sharedNext && ud.CapTouchpadCount > 1) stay.Inputs.Add(input);
                        else stay.Targets.Add(target);
                    }
                    else if (fromNamed && !toNamed) Note(input, byTheUser: true);
                }
                stay.Inputs.UnionWith(unmapped.Where(e => e.Value).Select(e => e.Key));
                KeepUnmapped(us, unmapped, controls);
                // The raw rows a port with nothing in it keeps are named on the
                // outgoing preset. Where the rows do not move by name, the fill
                // names the ones of the new preset
                // (FillEmptyAutoMappingsForSlot).
                if (!byRole && map != null && us.BlissBoxKeptTargets != null)
                    KeepTargets(us, us.BlissBoxKeptTargets.Where(t => !SettingsManager.IsRawPosition(t)));
                cleared[us.InstanceGuid] = stay;
            }
            return cleared;
        }

        /// <summary>The rows of a slot's mapping set, null without one.</summary>
        private static System.Collections.Generic.List<MappingRow> RowsOf(int padIndex)
            => SettingsManager.SlotMappingSets is { } sets && padIndex >= 0 && padIndex < sets.Length ? sets[padIndex]?.Rows : null;

        /// <summary>True when a Base row that <paramref name="target"/> picks
        /// has a source that reads an input of the device that
        /// <paramref name="input"/> picks. Without a device any source
        /// counts.</summary>
        internal static bool ReadsOnBase(System.Collections.Generic.IEnumerable<MappingRow> rows, Guid? device,
            Predicate<string> target, Predicate<string> input)
            => rows?.Any(r => r?.Sources != null && r.Target != null && target(r.Target)
                && string.Equals(r.LayerMask ?? "Base", "Base", StringComparison.Ordinal)
                && r.Sources.Any(s => !string.IsNullOrEmpty(s?.Descriptor) && input(s.Descriptor)
                    && (device == null || (Guid.TryParse(s.DeviceGuid, out var reads) && reads == device)))) ?? false;

        /// <summary>What the automap made for a device on the preset it is on.
        /// Through 7.0.0 a wheel's pedals had the triggers of their places in
        /// the list, so the left one was the accelerator. A device that still
        /// has a pedal's row from then was mapped that way.</summary>
        private static PadSetting MadeOn(System.Collections.Generic.IEnumerable<MappingRow> rows, UserDevice ud,
            PadForge.Engine.Common.BlissBox.BlissBoxGamepadMap map,
            Engine.VirtualControllerType outputType, string profileId, ViewModels.ExtendedSlotConfig layout)
        {
            var made = DefaultOn(ud, map, outputType, profileId, layout);
            var before = DefaultOn(ud, map, outputType, profileId, layout, pedalsByPlace: true);
            return RawRowsOf(before).Any(e => made.GetRawMapping(e.Key) != e.Value
                && ReadsOnBase(rows, ud.InstanceGuid, t => t == e.Key, i => i == e.Value)) ? before : made;
        }

        /// <summary>A mapping a setting holds in a field of its own.</summary>
        private static string Field(PadSetting ps, string target)
            => typeof(PadSetting).GetProperty(target)?.GetValue(ps) as string;

        /// <summary>The inputs of <see cref="UserSetting.UnmappedInputs"/>,
        /// true for one whose row the user cleared.</summary>
        private static System.Collections.Generic.Dictionary<string, bool> UnmappedInputsOf(UserSetting us)
        {
            var inputs = new System.Collections.Generic.Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (string part in UnmappedParts(us))
                if (!part.Contains('=')) inputs[part.TrimStart('?')] = part[0] != '?';
            return inputs;
        }

        /// <summary>The controls of <see cref="UserSetting.UnmappedInputs"/>,
        /// each with the input the automap gives the device there.</summary>
        private static System.Collections.Generic.Dictionary<string, string> ClearedControlsOf(UserSetting us)
        {
            var controls = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string part in UnmappedParts(us))
                if (part.Split('=') is [var control, var input]) controls[control] = input;
            return controls;
        }

        private static string[] UnmappedParts(UserSetting us)
            => (us.UnmappedInputs ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Writes both into <see cref="UserSetting.UnmappedInputs"/>,
        /// and null when there is neither.</summary>
        private static void KeepUnmapped(UserSetting us, System.Collections.Generic.Dictionary<string, bool> inputs,
            System.Collections.Generic.Dictionary<string, string> controls)
        {
            string text = string.Join(";", inputs.Select(e => e.Value ? e.Key : "?" + e.Key).Concat(controls.Select(e => e.Key + "=" + e.Value)));
            us.UnmappedInputs = text.Length > 0 ? text : null;
        }

        /// <summary>The raw rows a device's settings map.</summary>
        private static System.Collections.Generic.IEnumerable<RawMappingEntry> RawRowsOf(PadSetting ps)
            => (ps?.RawMappingEntries ?? Array.Empty<RawMappingEntry>())
                .Where(e => !string.IsNullOrEmpty(e?.Key) && !string.IsNullOrEmpty(e.Value) && SettingsManager.IsRawPosition(e.Key));

        /// <summary>Maps an Extended slot's devices again for a live change
        /// from or to a numbered preset, such as Custom. A numbered row has no
        /// role to move by, so a row that kept its number would drive another
        /// control: raw button 4 is where the automap puts the left bumper
        /// on Custom, and SInput's D-pad Up, and raw axis 2 is Custom's left
        /// trigger, and on a preset without triggers the right stick's X.
        ///
        /// <para>A device is mapped again when the two presets' automaps
        /// differ for it, or a control the user cleared has a row, and every
        /// raw row it has is as the automap made it on the outgoing preset
        /// (<see cref="SourcesAsMade"/>). One row the user bound, tuned or gave
        /// a way to combine keeps all of the device's rows at their numbers. An
        /// input whose row is empty is left out, and so is one without a row
        /// since an earlier preset (<see cref="UserSetting.UnmappedInputs"/>).
        /// A control the user cleared gets no row. The fill that follows makes
        /// a row for an input the automap never mapped and none for one the
        /// user cleared (<see cref="RowsTheUserCleared"/>, which the caller
        /// reads first). The caller merges the slot's set after.</para>
        ///
        /// <para>A preset that has no row for a device puts it on the rows of
        /// the Custom preset (<see cref="RawDefault"/>), which show nowhere
        /// there. The next preset maps it again from them.</para>
        ///
        /// <para>The rows of a Bliss-Box port are held against the automap of
        /// the controller in it, and against that of the one they were made
        /// for, which can have left the port.</para></summary>
        /// <param name="fromLayout">The outgoing preset's layout, and
        /// <paramref name="toLayout"/> the new one's. A numbered preset's
        /// default is made from them.</param>
        /// <param name="cleared">What the user cleared on the outgoing preset
        /// and on the ones before it.</param>
        public static void MapUntouchedDevicesAgain(int padIndex,
            string fromProfileId, ViewModels.ExtendedSlotConfig fromLayout,
            string toProfileId, ViewModels.ExtendedSlotConfig toLayout,
            System.Collections.Generic.Dictionary<Guid, ClearedRows> cleared)
        {
            var sets = SettingsManager.SlotMappingSets;
            var set = sets != null && padIndex >= 0 && padIndex < sets.Length ? sets[padIndex] : null;
            // The rows of a Workshop import are its own, and the merge adds
            // none to them.
            if (set?.Rows == null || set.Authoritative) return;
            var shared = Models2D.NintendoPreviewMap.SharedPlaceOf(fromProfileId);

            foreach (var us in SettingsManager.GetSettingsForSlot(padIndex))
            {
                var ud = SettingsManager.FindDeviceByInstanceGuid(us.InstanceGuid);
                var ps = us.GetPadSetting();
                if (ud == null || ps == null) continue;
                var stay = cleared.TryGetValue(us.InstanceGuid, out var rows) ? rows.Targets : new();
                foreach (var map in new[]
                {
                    PadForge.Common.Input.BlissBoxRuntime.MapFor(us, ud),
                    PadForge.Common.Input.BlissBoxRuntime.MappedFor(us),
                }.Distinct())
                {
                    var made = RawDefault(ud, map, fromProfileId, fromLayout, set.Rows);
                    // The one place of the right stick's click and the right
                    // trackpad's reads both on a device that has both. It reads
                    // one of them where the user cleared the other on an
                    // earlier preset, where that preset's two became one, and
                    // on an assignment of a PadForge that gave it one. None of
                    // that is a change of the user's on this preset.
                    string pad = shared == null ? null : SettingsManager.RightPadClickOf(ud);
                    bool OnShared(string input) => !string.IsNullOrEmpty(input)
                        && ReadsOnBase(set.Rows, us.InstanceGuid, t => t == shared?.Raw, i => i == input);
                    if (shared != null && SettingsManager.StickClickOf(ud) is var stick && OnShared(stick)) made[shared.Raw] = stick;
                    else if (OnShared(pad)) made[shared.Raw] = pad;
                    var sources = SourcesAsMade(set.Rows, us.InstanceGuid, made, pad == null ? null : (shared.Raw, pad));
                    if (sources == null) continue;
                    var next = RawDefault(ud, map, toProfileId, toLayout);
                    if (made.Count == next.Count && !made.Except(next).Any()
                        && !ReadsOnBase(set.Rows, us.InstanceGuid, stay.Contains, _ => true)) break;

                    var read = sources.Select(s => s.Descriptor).ToHashSet(StringComparer.Ordinal);
                    SettingsService.RemoveSourcesFromSet(set, sources.Contains);
                    SettingsManager.MoveRawEntries(ps, _ => null);
                    var unmapped = UnmappedInputsOf(us);
                    foreach (var (target, input) in next)
                        if (!stay.Contains(target)
                            && (read.Contains(input) || (!made.ContainsValue(input) && !unmapped.ContainsKey(input))))
                            ps.SetRawMapping(target, input);
                    ps.FlushRawMappings();
                    ps.UpdateChecksum();
                    us.PadSettingChecksum = ps.PadSettingChecksum;
                    break;
                }
            }
        }

        /// <summary>The raw rows the automap gives a device on an Extended
        /// preset: each target's input. Where a preset has no row for the
        /// device, as the presets without any control, they are the Custom
        /// preset's, and the page shows none of them. A Bliss-Box port's are
        /// those of the controller <paramref name="map"/> places. With the
        /// slot's <paramref name="mapped"/> rows they are the ones the device
        /// was mapped with (<see cref="MadeOn"/>).</summary>
        private static System.Collections.Generic.Dictionary<string, string> RawDefault(UserDevice ud,
            PadForge.Engine.Common.BlissBox.BlissBoxGamepadMap map, string profileId, ViewModels.ExtendedSlotConfig layout,
            System.Collections.Generic.IEnumerable<MappingRow> mapped = null)
        {
            var rows = On(profileId, layout);
            if (rows.Count > 0) return rows;
            const string custom = Common.Input.HMaestroProfileCatalog.CustomProfileId;
            var customLayout = new ViewModels.ExtendedSlotConfig();
            ViewModels.PadViewModel.SeedExtendedConfigFromProfile(customLayout, Common.Input.HMaestroProfileCatalog.GetProfileById(custom));
            return On(custom, customLayout);

            System.Collections.Generic.Dictionary<string, string> On(string id, ViewModels.ExtendedSlotConfig config)
                => RawRowsOf(MadeOn(mapped, ud, map, Engine.VirtualControllerType.Extended, id, config))
                    .ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        }

        /// <summary>The device's sources on a slot's raw rows, when each is
        /// the one <paramref name="made"/> gives its row, alone and untuned.
        /// Null when the device has none, or one the user bound, tuned or
        /// put on a shift layer, or one on a row that combines its inputs in
        /// another way than a second input's row starts with
        /// (<see cref="CombinesAsMade"/>): a row taken off loses its
        /// way.</summary>
        /// <param name="beside">A second input that the automap gives one of the
        /// rows.</param>
        private static System.Collections.Generic.HashSet<MappingSource> SourcesAsMade(
            System.Collections.Generic.IEnumerable<MappingRow> rows, Guid device,
            System.Collections.Generic.Dictionary<string, string> made, (string Target, string Input)? beside = null)
        {
            var sources = new System.Collections.Generic.HashSet<MappingSource>();
            var seen = new System.Collections.Generic.HashSet<(string Target, string Input)>();
            foreach (var row in rows)
            {
                if (row?.Sources == null || row.Target == null || !SettingsManager.IsRawPosition(row.Target)) continue;
                foreach (var source in row.Sources)
                {
                    if (source == null || !Guid.TryParse(source.DeviceGuid, out var reads) || reads != device) continue;
                    if (!string.Equals(row.LayerMask ?? "Base", "Base", StringComparison.Ordinal)
                        || !CombinesAsMade(row) || !seen.Add((row.Target, source.Descriptor))
                        || !(made.TryGetValue(row.Target, out string input) && IsPlain(source, input)
                            || row.Target == beside?.Target && IsPlain(source, beside?.Input))) return null;
                    sources.Add(source);
                }
            }
            return sources.Count > 0 ? sources : null;
        }

        /// <summary>True for a row that combines its inputs in no way of the
        /// user's. A merged row names no way, and the page writes OR on a
        /// button and MaxAbs on an axis when a second input comes to the
        /// row.</summary>
        internal static bool CombinesAsMade(MappingRow row)
            => string.IsNullOrEmpty(row.CombineMode) || row.CombineMode is "OR" or "MaxAbs";

        /// <summary>True when a source reads <paramref name="input"/> and
        /// everything else about it is as a new source has it.</summary>
        private static bool IsPlain(MappingSource source, string input)
        {
            var plain = new MappingSource { DeviceGuid = source.DeviceGuid, Descriptor = input };
            foreach (var p in typeof(MappingSource).GetProperties())
                if (p.CanWrite && !Equals(p.GetValue(source) ?? "", p.GetValue(plain) ?? "")) return false;
            return true;
        }

        /// <summary>The PlayStation targets whose default mapping depends on
        /// the preset (SettingsManager.CreateDefaultPadSetting): the DualSense
        /// family's Mic Mute, the Edge's paddles and Fn buttons, the touchpad
        /// on every preset whose report carries one, and the button pressure
        /// of the two DualShock 3 presets.</summary>
        internal static readonly string[] PresetGatedPlayStationTargets =
            new[]
            {
                nameof(PadSetting.ButtonMute),
                nameof(PadSetting.RightPaddle), nameof(PadSetting.LeftPaddle),
                nameof(PadSetting.RightFunction), nameof(PadSetting.LeftFunction),
                nameof(PadSetting.TouchpadX1), nameof(PadSetting.TouchpadY1), nameof(PadSetting.TouchpadContact1),
                nameof(PadSetting.TouchpadX2), nameof(PadSetting.TouchpadY2), nameof(PadSetting.TouchpadContact2),
                nameof(PadSetting.TouchpadClick),
            }.Concat(MappingSetMigrator.PressureTargets).ToArray();

        /// <summary>Fills, for a live change from one PlayStation preset to
        /// another, the empty fields of every device on a slot that the new
        /// preset's default maps and the outgoing preset's default leaves
        /// empty: the touchpad, Mic Mute and Edge rows a DualShock 3 preset
        /// withheld at assign, and the DualShock 3 presets' pressure rows. A
        /// field the outgoing default mapped and the user cleared on that
        /// wire stays cleared, past a preset without it too
        /// (<see cref="UserSetting.UnmappedInputs"/>), and every other binding
        /// stays as the user left it. The pressure rows of a slot the settings
        /// load owes them (<see cref="UserSetting.DualShock3PressureOwed"/>)
        /// were never there to clear, so they fill whatever the outgoing
        /// default maps, and the debt ends once they do. A Bliss-Box port with
        /// nothing in it is filled for the controller its rows were made for,
        /// and owes the pressure rows to the next one, but for the ones the
        /// user cleared. The slot is snapshot
        /// under the UserSettings lock and its devices resolved outside it,
        /// the order <see cref="FillEmptyAutoMappingsForSlot"/> gives for the
        /// same reason.
        ///
        /// <returns>True when a field was filled, so the caller merges the
        /// slot's set only when there is something to merge.</returns></summary>
        public static bool FillEmptyPresetMappingsForSlot(int padIndex, string fromProfileId, string toProfileId)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null) return false;
            bool any = false;
            var rows = RowsOf(padIndex);

            var slot = new System.Collections.Generic.List<UserSetting>();
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                    if (us.MapTo == padIndex) slot.Add(us);
            }

            foreach (var us in slot)
            {
                var ud = SettingsManager.FindDeviceByInstanceGuid(us.InstanceGuid);
                var ps = us.GetPadSetting();
                if (ud == null || ps == null) continue;
                var map = PadForge.Common.Input.BlissBoxRuntime.MapFor(us, ud);
                // A Bliss-Box port with no placement answers no pressure yet,
                // so the ten rows are owed until it can be placed, filled
                // where empty then.
                bool portEmpty = PadForge.Common.Input.BlissBoxRuntime.DefaultOwed(ud);
                if (portEmpty)
                    us.BlissBoxOwed |= BlissBoxOwedMapping.Pressure;
                var fresh = DefaultOn(ud, map, Engine.VirtualControllerType.PlayStation, toProfileId);
                if (fresh == null) continue;
                var outgoing = DefaultOn(ud, map, Engine.VirtualControllerType.PlayStation, fromProfileId);
                // The controller in a port can lack a pressure row the one
                // before it had, and the user cleared.
                var earlier = map != null && PadForge.Common.Input.BlissBoxRuntime.MappedFor(us) is { } before && before != map
                    ? DefaultOn(ud, before, Engine.VirtualControllerType.PlayStation, fromProfileId) : null;
                // A plain DualShock 3 slot whose pressure the settings load
                // could not fill never had its pressure rows, so the outgoing
                // default does not speak for them, as before HIDMaestro 2.4.1.
                bool owedPressure = us.DualShock3PressureOwed;
                bool changed = false, pressureFilled = false;
                var controls = ClearedControlsOf(us);
                foreach (var target in PresetGatedPlayStationTargets)
                {
                    bool pressure = MappingSetMigrator.IsPressureTarget(target), empty = string.IsNullOrEmpty(Field(ps, target));
                    string given = outgoing == null || (owedPressure && pressure) ? null : Field(outgoing, target);
                    if (string.IsNullOrEmpty(given) && earlier != null) given = Field(earlier, target);
                    // Of two devices on one row the second is in the set alone.
                    if (!empty || ReadsOnBase(rows, us.InstanceGuid, t => t == target, _ => true)) controls.Remove(target);
                    else if (!string.IsNullOrEmpty(given)) controls[target] = given;
                    string value = Field(fresh, target);
                    if (!empty || string.IsNullOrEmpty(value) || !string.IsNullOrEmpty(given) || controls.ContainsKey(target)) continue;
                    SettingsService.SetPadSettingProperty(ps, target, value);
                    changed = true;
                    pressureFilled |= pressure;
                }
                KeepUnmapped(us, UnmappedInputsOf(us), controls);
                if (portEmpty)
                    KeepTargets(us, (us.BlissBoxKeptTargets ?? Array.Empty<string>()).Concat(controls.Keys.Where(MappingSetMigrator.IsPressureTarget)));
                else if (map != null) us.BlissBoxMappedFor = map.Key;
                if (owedPressure && pressureFilled) us.DualShock3PressureOwed = false;
                if (!changed) continue;
                ps.UpdateChecksum();
                us.PadSettingChecksum = ps.PadSettingChecksum;
                any = true;
            }
            return any;
        }

        /// <summary>
        /// Completes what a Bliss-Box port owes each slot it is assigned to
        /// (<see cref="UserSetting.BlissBoxOwed"/>), now that its controls can
        /// be placed: through the controller identified in a port read raw
        /// (<paramref name="map"/>), or through SDL's gamepad mapping once a
        /// port read that way connects (<paramref name="map"/> null). The
        /// default fills the slot's empty fields, the pressure request only
        /// the ten pressure fields, and neither touches a target the user
        /// bound, recorded or cleared while it was owed
        /// (<see cref="UserSetting.BlissBoxKeptTargets"/>). The slot ends as
        /// an assignment made with the controller in the port would have left
        /// it, with the user's edits on top. A Wii Remote assigned with nothing
        /// plugged into it gets the rows of its first extension the same way
        /// (<see cref="PadForge.Common.Input.BlissBoxRuntime.ExtensionOwed"/>).
        ///
        /// <para>The request ends either way. A default with nothing left to
        /// fill, or a pressure request on a slot that no longer carries
        /// pressure, is not asked again. The caller flushes the grids' pending
        /// edits first, so a binding recorded a moment ago is in the
        /// setting.</para>
        /// </summary>
        /// <param name="slotShape">A slot's output type, profile and Extended
        /// layout, from its view model.</param>
        /// <param name="mapped">True when a slot's mapping changed, so the
        /// caller merges the sets and reloads the grids.</param>
        /// <returns>True when anything the port owed changed, so the caller
        /// saves.</returns>
        public static bool AutoMapIdentifiedPort(UserDevice ud, PadForge.Engine.Common.BlissBox.BlissBoxGamepadMap map,
            Func<int, (Engine.VirtualControllerType Type, string ProfileId, ViewModels.ExtendedSlotConfig Extended)> slotShape,
            out bool mapped)
        {
            mapped = false;
            if (ud == null || slotShape == null) return false;

            bool any = false;
            foreach (var us in AssignedSettings(ud))
            {
                var owed = us.BlissBoxOwed;
                if (owed == BlissBoxOwedMapping.None) continue;
                var kept = us.BlissBoxKeptTargets;
                us.BlissBoxOwed = BlissBoxOwedMapping.None;
                us.BlissBoxKeptTargets = null;
                us.AutoMappedInputs = AutoMappedInputs.With(us.AutoMappedInputs, ud);
                any = true;

                var (type, profileId, extended) = slotShape(us.MapTo);
                var fresh = SettingsManager.CreateDefaultPadSetting(ud, type, profileId, extended, map);
                if (fresh == null) continue;
                var existing = us.GetPadSetting();
                if (existing == null)
                {
                    // Every owed assignment carries one. An empty one keeps
                    // the request to its own fields.
                    existing = new PadSetting();
                    existing.UpdateChecksum();
                    us.SetPadSetting(existing);
                }
                if ((owed & BlissBoxOwedMapping.Default) != 0) us.BlissBoxMappedFor = map?.Key;
                bool changed = (owed & BlissBoxOwedMapping.Default) != 0
                    ? MergeEmptyFrom(existing, fresh, kept)
                    : FillEmptyTargets(existing, fresh, MappingSetMigrator.PressureTargets, kept);
                us.PadSettingChecksum = existing.PadSettingChecksum;
                mapped |= changed;
            }
            return any;
        }

        /// <summary>True when the port owes a slot it is assigned to anything
        /// (<see cref="UserSetting.BlissBoxOwed"/>), the slots
        /// <see cref="AutoMapIdentifiedPort"/> completes. The caller asks
        /// before flushing the grids' edits.</summary>
        public static bool PortHasOwedMapping(UserDevice ud)
        {
            if (ud == null) return false;
            foreach (var us in AssignedSettings(ud))
                if (us.BlissBoxOwed != BlissBoxOwedMapping.None) return true;
            return false;
        }

        /// <summary>Takes the controller in a Bliss-Box port for the one its
        /// rows on each slot were made for, where the settings name none
        /// (<see cref="UserSetting.BlissBoxMappedFor"/>): rows from before
        /// PadForge noted it. A default still owed is noted as it is made
        /// (<see cref="AutoMapIdentifiedPort"/>).</summary>
        /// <returns>True when a slot's was noted, so the caller saves.</returns>
        public static bool NoteMappedFor(UserDevice ud, PadForge.Engine.Common.BlissBox.BlissBoxGamepadMap map)
        {
            if (ud == null || map == null) return false;
            bool noted = false;
            foreach (var us in AssignedSettings(ud))
            {
                if (us.BlissBoxMappedFor != null || (us.BlissBoxOwed & BlissBoxOwedMapping.Default) != 0) continue;
                us.BlissBoxMappedFor = map.Key;
                noted = true;
            }
            return noted;
        }

        /// <summary>
        /// Maps what a device on a slot lists beyond the inputs its automatic
        /// rows there were made over (<see cref="UserSetting.AutoMappedInputs"/>):
        /// the Touch Controller shows a pad with more controls, a phone's pad
        /// is given a second stick, a Classic Controller takes the place of a
        /// Nunchuk. Each such input gets the targets an assignment made now
        /// would give it, where they are empty. A target whose default reads an
        /// input from before is left alone, so a row the user cleared stays
        /// cleared, and an input that goes away and comes back is not mapped
        /// twice. A phone's right trackpad also gets its part of the rows its
        /// left one had to itself (<see cref="GiveRightTrackpad"/>).
        /// </summary>
        /// <param name="slotShape">A slot's output type, profile and Extended
        /// layout, from its view model.</param>
        /// <returns>True when a slot's mapping changed, so the caller merges
        /// the sets and reloads the grids.</returns>
        public static bool MapAddedInputs(
            Func<int, (Engine.VirtualControllerType Type, string ProfileId, ViewModels.ExtendedSlotConfig Extended)> slotShape)
        {
            bool mapped = false;
            foreach (var (us, ud, added) in SettingsWithAddedInputs())
            {
                us.AutoMappedInputs = AutoMappedInputs.With(us.AutoMappedInputs, ud);
                var existing = us.GetPadSetting();
                if (existing == null) continue;
                var (type, profileId, extended) = slotShape(us.MapTo);
                mapped |= MergeEmptyFrom(existing, SettingsManager.CreateDefaultPadSetting(ud, type, profileId, extended),
                    only: source => AutoMappedInputs.Reads(source, added));
                us.PadSettingChecksum = existing.PadSettingChecksum;
                if (ud.IsTwoPadPhone && added.Contains(AutoMappedInputs.SecondTouchpad)
                    && SettingsManager.SlotMappingSets?.ElementAtOrDefault(us.MapTo) is { Authoritative: false } set)
                    mapped |= GiveRightTrackpad(set, us, profileId);
            }
            return mapped;
        }

        /// <summary>Gives the right one of a device's two trackpads its part
        /// of the rows made over one touchpad, as PadForge through 7.1.1 made a
        /// phone's: the second finger of a PlayStation controller, which was
        /// the left trackpad's, and the click where a controller has one place
        /// for two. That is the PlayStation touchpad's own, and the 2015 Steam
        /// Controller's for its right stick and right trackpad. A row the user
        /// set is left alone, and a click the user cleared on a numbered preset
        /// gets no place on the 2015 Steam Controller
        /// (<see cref="UserSetting.UnmappedInputs"/>).</summary>
        /// <returns>True when a row changed.</returns>
        internal static bool GiveRightTrackpad(MappingSet set, UserSetting us, string profileId = null)
        {
            string guid = us.InstanceGuid.ToString(), sharedClick = NintendoPreviewMap.ResolveAlias(profileId, "RightThumbButton") == "RightTouchpadClick"
                && !UnmappedInputsOf(us).GetValueOrDefault("Button 17") ? NintendoPreviewMap.ToRaw("RightTouchpadClick", profileId) : null;
            bool changed = false;
            foreach (var (target, was, right, beside) in new[]
            {
                (nameof(PadSetting.TouchpadX2), "Touchpad 0 Finger 1 X", "Touchpad 1 Finger 0 X", false),
                (nameof(PadSetting.TouchpadY2), "Touchpad 0 Finger 1 Y", "Touchpad 1 Finger 0 Y", false),
                (nameof(PadSetting.TouchpadContact2), "Touchpad 0 Finger 1 Down", "Touchpad 1 Finger 0 Down", false),
                (nameof(PadSetting.TouchpadClick), "Touchpad 0 Click", "Button 17", true),
                (sharedClick, "Button 9", "Button 17", true),
            })
            {
                MappingSource Read(MappingRow of, string input) => of.Sources.Find(s => s?.Descriptor == input
                    && string.Equals(s.DeviceGuid, guid, StringComparison.OrdinalIgnoreCase));
                var row = target == null ? null : set.Rows.Find(r => r?.Target == target && r.Sources != null
                    && string.Equals(r.LayerMask ?? "Base", "Base", StringComparison.Ordinal));
                if (row == null || Read(row, was) is not { } source || Read(row, right) != null) continue;
                if (!beside) source.Descriptor = right;
                else if (CombinesAsMade(row) && IsPlain(source, was))
                    row.Sources = new(row.Sources) { new() { DeviceGuid = guid, Descriptor = right } };
                else continue;
                changed = true;
            }
            return changed;
        }

        /// <summary>Gives every assignment of a phone made while PadForge read
        /// its two trackpads as one touchpad, here and in the profiles, the
        /// inputs it was made over, where it keeps none
        /// (<see cref="UserSetting.AutoMappedInputs"/>).
        /// <see cref="MapAddedInputs"/> then maps the right trackpad on each, a
        /// profile's once the profile is applied. An assignment that reads
        /// nothing of the touchpad, such as one the user cleared, gets none.
        /// Done once, when the phone first connects with two
        /// (<see cref="UserDevice.GainedRightTrackpad"/>).</summary>
        public static void KeepInputsOfOneTouchpad()
        {
            var (devices, settings) = (SettingsManager.UserDevices, SettingsManager.UserSettings);
            if (devices == null || settings == null) return;
            UserDevice[] phones;
            lock (devices.SyncRoot) phones = devices.Items.Where(d => d?.GainedRightTrackpad == true).ToArray();
            foreach (var phone in phones)
            {
                if (AutoMappedInputs.WithoutRightTrackpad(phone) is { } inputs)
                {
                    // By the product, the layout the phone shows: a page opened
                    // in another tab is another device, and takes the place of
                    // the one before.
                    bool Lacks(string kept, Guid product, Guid device, MappingSet[] sets, int slot) => kept == null && product == phone.ProductGuid
                        && sets?.ElementAtOrDefault(slot)?.Rows?.Exists(r => r?.Sources?.Exists(s =>
                            s?.Descriptor?.StartsWith("Touchpad 0 ", StringComparison.Ordinal) == true
                            && string.Equals(s.DeviceGuid, device.ToString(), StringComparison.OrdinalIgnoreCase)) == true) == true;
                    lock (settings.SyncRoot)
                        foreach (var us in settings.Items)
                            if (us != null && Lacks(us.AutoMappedInputs, us.ProductGuid, us.InstanceGuid, SettingsManager.SlotMappingSets, us.MapTo))
                                us.AutoMappedInputs = inputs;
                    foreach (var profile in SettingsManager.Profiles.Append(SettingsManager.PendingDefaultSnapshot))
                        foreach (var entry in profile?.Entries ?? Array.Empty<ProfileEntry>())
                            if (entry != null && Lacks(entry.AutoMappedInputs, entry.ProductGuid, entry.InstanceGuid, profile.SlotMappingSets, entry.MapTo))
                                entry.AutoMappedInputs = inputs;
                }
                phone.GainedRightTrackpad = false;
            }
        }

        /// <summary>Whether <see cref="MapAddedInputs"/> has anything to do.
        /// The caller asks before flushing the grids' edits.</summary>
        public static bool AnyAddedInputs() => SettingsWithAddedInputs().Count > 0;

        /// <summary>Each assignment whose device lists more than its text
        /// holds, with what the text lacks. The devices are resolved outside
        /// the UserSettings lock, the order
        /// <see cref="FillEmptyAutoMappingsForSlot"/> gives.</summary>
        private static System.Collections.Generic.List<(UserSetting Setting, UserDevice Device, System.Collections.Generic.SortedSet<(int, int)> Added)>
            SettingsWithAddedInputs()
        {
            var found = new System.Collections.Generic.List<(UserSetting, UserDevice, System.Collections.Generic.SortedSet<(int, int)>)>();
            var settings = SettingsManager.UserSettings;
            if (settings == null) return found;
            UserSetting[] kept;
            lock (settings.SyncRoot)
                kept = settings.Items.Where(us => us != null && us.MapTo >= 0 && us.AutoMappedInputs != null).ToArray();
            foreach (var us in kept)
            {
                var ud = SettingsManager.FindDeviceByInstanceGuid(us.InstanceGuid);
                if (AutoMappedInputs.Beyond(us.AutoMappedInputs, ud) is { } added) found.Add((us, ud, added));
            }
            return found;
        }

        /// <summary>The device's slot assignments, snapshot under the
        /// UserSettings lock.</summary>
        private static System.Collections.Generic.List<UserSetting> AssignedSettings(UserDevice ud)
        {
            var slots = new System.Collections.Generic.List<UserSetting>();
            var settings = SettingsManager.UserSettings;
            if (settings == null) return slots;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                    if (us.InstanceGuid == ud.InstanceGuid && us.MapTo >= 0) slots.Add(us);
            }
            return slots;
        }

        /// <summary>The user bound, recorded or cleared a row of
        /// <paramref name="slot"/>, so whatever a Bliss-Box port still owes
        /// the slot leaves the row's targets as the user left them. Every port
        /// on the slot keeps them, whichever device the row names: the user's
        /// pick replaces the row's source, a port's default included. A shift
        /// layer's rows carry no default, so an edit there keeps
        /// nothing.</summary>
        /// <returns>True when a port's kept targets changed, so the caller
        /// saves.</returns>
        public static bool KeepAuthoredRow(int slot, string layer, string target, string negTarget)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null || slot < 0) return false;
            if (!string.IsNullOrEmpty(layer) && !string.Equals(layer, "Base", StringComparison.Ordinal)) return false;
            bool changed = false;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                {
                    if (us == null || us.MapTo != slot || us.BlissBoxOwed == BlissBoxOwedMapping.None) continue;
                    var kept = new System.Collections.Generic.List<string>(us.BlissBoxKeptTargets ?? Array.Empty<string>());
                    int before = kept.Count;
                    foreach (var t in new[] { target, negTarget })
                        if (!string.IsNullOrEmpty(t) && !kept.Contains(t)) kept.Add(t);
                    if (kept.Count == before) continue;
                    us.BlissBoxKeptTargets = kept.ToArray();
                    changed = true;
                }
            }
            return changed;
        }

        /// <summary>The user replaced or cleared the slot's whole routing
        /// (Clear All, a paste, Copy From), so no Bliss-Box port owes the slot
        /// anything after, no pad its plain DualShock 3 pressure fill
        /// (<see cref="UserSetting.DualShock3PressureOwed"/>), what a
        /// device lists later is not mapped
        /// (<see cref="UserSetting.AutoMappedInputs"/>), and nothing cleared
        /// before counts (<see cref="UserSetting.UnmappedInputs"/>).</summary>
        /// <returns>True when anything owed was dropped, so the caller
        /// saves.</returns>
        public static bool CancelOwedMappingForSlot(int slot)
            => CancelOwedMappings(us => us.MapTo == slot);

        /// <summary>Force Raw Joystick Mode went on for the device. Its
        /// mapping is manual from then on, so nothing it owed a slot is
        /// filled.</summary>
        public static bool CancelOwedMappingForDevice(Guid instanceGuid)
            => CancelOwedMappings(us => us.InstanceGuid == instanceGuid);

        /// <summary>A paste or Copy From replaced one assignment's
        /// setting.</summary>
        public static bool CancelOwedMapping(UserSetting us)
        {
            if (us == null || (us.BlissBoxOwed == BlissBoxOwedMapping.None && us.BlissBoxKeptTargets == null
                    && !us.DualShock3PressureOwed && us.AutoMappedInputs == null && us.UnmappedInputs == null))
                return false;
            us.BlissBoxOwed = BlissBoxOwedMapping.None;
            us.BlissBoxKeptTargets = null;
            us.DualShock3PressureOwed = false;
            us.AutoMappedInputs = null;
            us.UnmappedInputs = null;
            return true;
        }

        /// <summary>Map All has asked the user for every Base row of the slot,
        /// so nothing cleared before counts
        /// (<see cref="UserSetting.UnmappedInputs"/>).</summary>
        /// <returns>True when there was one, so the caller saves.</returns>
        public static bool ForgetUnmappedInputs(int slot)
        {
            bool any = false;
            foreach (var us in SettingsManager.GetSettingsForSlot(slot))
            {
                any |= us.UnmappedInputs != null;
                us.UnmappedInputs = null;
            }
            return any;
        }

        private static bool CancelOwedMappings(Predicate<UserSetting> match)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null) return false;
            bool changed = false;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                    if (us != null && match(us)) changed |= CancelOwedMapping(us);
            }
            return changed;
        }

        /// <summary>Fills each of <paramref name="targets"/> that
        /// <paramref name="existingPs"/> leaves empty, outside
        /// <paramref name="keep"/>, from <paramref name="freshPs"/>.</summary>
        /// <returns>True when a field was filled.</returns>
        private static bool FillEmptyTargets(PadSetting existingPs, PadSetting freshPs,
            System.Collections.Generic.IEnumerable<string> targets, string[] keep)
        {
            bool changed = false;
            foreach (var target in targets)
            {
                if (keep != null && Array.IndexOf(keep, target) >= 0) continue;
                var prop = typeof(PadSetting).GetProperty(target);
                if (prop == null || !string.IsNullOrEmpty(prop.GetValue(existingPs) as string)) continue;
                string value = prop.GetValue(freshPs) as string;
                if (string.IsNullOrEmpty(value)) continue;
                prop.SetValue(existingPs, value);
                changed = true;
            }
            if (changed) existingPs.UpdateChecksum();
            return changed;
        }

        /// <summary>Defensive auto-map for an existing PadSetting on assign.
        /// Generates a fresh auto-map from <see cref="SettingsManager.CreateDefaultPadSetting"/>
        /// and copies any populated field over to <paramref name="existingPs"/>
        /// only when the corresponding field on <paramref name="existingPs"/>
        /// is empty. Preserves every user-authored value while guaranteeing
        /// that a Gamepad-CapType device gets its standard auto-map (ButtonA
        /// → Button 0, LeftThumbAxisX → Axis 0, etc.) AND its touchpad mapping
        /// when the slot is PlayStation, and a Touchpad-CapType device gets
        /// the touchpad mapping on PlayStation.
        ///
        /// <para>Why this exists as a separate "fill empties" path rather
        /// than relying on "if (existingPs == null) create defaults" alone:
        /// the engine writes per-VC <see cref="MappingSet"/> rows on save
        /// from each ViewModel's current state, then on next load each
        /// device's PadSetting is hydrated from a Sources slice the
        /// MappingSet drives. A device that landed on a slot whose
        /// MappingSet only had OTHER devices' rows (e.g. a touchpad
        /// previously assigned that left only touchpad rows in the per-VC
        /// MappingSet for slot 2) loads with an existing-but-empty
        /// PadSetting — the if/else would then SKIP the auto-map for the
        /// new device. The XML bug "DualSense assigned after Web Touchpad
        /// inherited the touchpad-only PadSetting" came from exactly this
        /// path.</para></summary>
        private static void FillEmptyAutoMappingsIfApplicable(PadSetting existingPs,
            UserDevice ud, Engine.VirtualControllerType outputType, string profileId = null,
            ClearedRows cleared = null, PadForge.Engine.Common.BlissBox.BlissBoxGamepadMap map = null)
        {
            if (existingPs == null || ud == null) return;
            PadForge.Engine.SdlDiagLog.WriteLine(
                $"FILLAUTO guid={ud.InstanceGuid.ToString().Substring(0, 8)} type={outputType}"
                // All three dictionary siblings: the merge below
                // handles Raw, Midi, and Kbm, so the pre-count must too.
                + $" preRows={(existingPs.RawMappingEntries?.Length ?? 0)
                    + (existingPs.MidiMappingEntries?.Length ?? 0)
                    + (existingPs.KbmMappingEntries?.Length ?? 0)}");

            var freshPs = DefaultOn(ud, map, outputType, profileId);
            if (freshPs == null) return;
            // The automap gives the one place of the two right clicks on the
            // 2015 Steam Controller to the stick's, for a device that has both.
            // With that one cleared the trackpad's takes it, and with both
            // cleared it stays empty below.
            if (cleared != null && NintendoPreviewMap.SharedPlaceOf(profileId) is { } shared
                && SettingsManager.RightPadClickOf(ud) is { } pad && cleared.Inputs.Contains(freshPs.GetRawMapping(shared.Raw)))
            {
                freshPs.SetRawMapping(shared.Raw, pad);
                freshPs.FlushRawMappings();
            }
            MergeEmptyFrom(existingPs, freshPs, cleared?.Targets
                .Concat(RawRowsOf(freshPs).Where(e => cleared.Inputs.Contains(e.Value)).Select(e => e.Key)).ToArray());
        }

        /// <summary>Copies onto every field <paramref name="existingPs"/>
        /// leaves empty what <paramref name="freshPs"/> sets there, the
        /// mapping dictionaries included. Every field it already sets stays,
        /// and so does every target in <paramref name="keep"/> and every one
        /// whose source <paramref name="only"/> turns down.</summary>
        /// <returns>True when a field was filled.</returns>
        private static bool MergeEmptyFrom(PadSetting existingPs, PadSetting freshPs, string[] keep = null,
            Predicate<string> only = null)
        {
            bool Kept(string target, string source) => (keep != null && Array.IndexOf(keep, target) >= 0)
                || (only != null && !only(source));
            bool changed = false;

            // Raw-surface automap (Nintendo): the positional defaults live
            // in the Extended mapping dictionary, which the string-property
            // reflection walk below cannot see. Merge missing keys first,
            // same fill-empty semantics: user-authored entries win.
            var freshExt = freshPs.RawMappingEntries;
            if (freshExt != null)
            {
                bool extChanged = false;
                foreach (var entry in freshExt)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.Key) || Kept(entry.Key, entry.Value)) continue;
                    if (!string.IsNullOrEmpty(existingPs.GetRawMapping(entry.Key))) continue;
                    existingPs.SetRawMapping(entry.Key, entry.Value);
                    extChanged = true;
                }
                if (extChanged) existingPs.FlushRawMappings();
                changed |= extChanged;
            }

            // MIDI and KBM automap surfaces are dictionary siblings of the
            // raw surface and equally invisible to the reflection walk.
            // Same fill-empty semantics.
            var freshMidi = freshPs.MidiMappingEntries;
            if (freshMidi != null)
            {
                bool midiChanged = false;
                foreach (var entry in freshMidi)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.Key) || Kept(entry.Key, entry.Value)) continue;
                    if (!string.IsNullOrEmpty(existingPs.GetMidiMapping(entry.Key))) continue;
                    existingPs.SetMidiMapping(entry.Key, entry.Value);
                    midiChanged = true;
                }
                if (midiChanged) existingPs.FlushMidiMappings();
                changed |= midiChanged;
            }
            var freshKbm = freshPs.KbmMappingEntries;
            if (freshKbm != null)
            {
                bool kbmChanged = false;
                foreach (var entry in freshKbm)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.Key) || Kept(entry.Key, entry.Value)) continue;
                    if (!string.IsNullOrEmpty(existingPs.GetKbmMapping(entry.Key))) continue;
                    existingPs.SetKbmMapping(entry.Key, entry.Value);
                    kbmChanged = true;
                }
                if (kbmChanged) existingPs.FlushKbmMappings();
                changed |= kbmChanged;
            }
            var freshVr = freshPs.VrMappingEntries;
            if (freshVr != null)
            {
                bool vrChanged = false;
                foreach (var entry in freshVr)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.Key) || Kept(entry.Key, entry.Value)) continue;
                    if (!string.IsNullOrEmpty(existingPs.GetVrMapping(entry.Key))) continue;
                    existingPs.SetVrMapping(entry.Key, entry.Value);
                    vrChanged = true;
                }
                if (vrChanged) existingPs.FlushVrMappings();
                changed |= vrChanged;
            }

            // Walk every copyable string mapping property and fill empty
            // ones on existingPs from freshPs. Reflection here mirrors the
            // pattern PadSetting.CopyFrom uses internally.
            var type = typeof(PadSetting);
            foreach (var prop in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (prop.PropertyType != typeof(string)) continue;
                if (!prop.CanRead || !prop.CanWrite) continue;
                if (prop.Name == nameof(PadSetting.PadSettingChecksum)) continue;
                string current = prop.GetValue(existingPs) as string;
                if (!string.IsNullOrEmpty(current)) continue;        // user-authored or already set
                string fresh = prop.GetValue(freshPs) as string;
                if (string.IsNullOrEmpty(fresh)) continue;           // auto-map didn't set this field
                if (Kept(prop.Name, fresh)) continue;
                prop.SetValue(existingPs, fresh);
                changed = true;
            }
            existingPs.UpdateChecksum();
            return changed;
        }

        /// <summary>The highest index+1 this device can legitimately carry on
        /// each input family, for the "is this descriptor past the device's
        /// inventory" test below.
        ///
        /// <para>Both counts prefer the RAW figure, and the axis side has to.
        /// CapAxeCount stopped being an upper bound the moment the axis list
        /// went sparse: it now carries how MANY slots a pad populates, not how
        /// high they go. A PlayStation Move Navigation records CapAxeCount 10
        /// against a highest real slot of 15, so its L1 and d-pad pressure
        /// axes read as out of inventory. That verdict does not merely warn.
        /// It strips the device from every slot and replaces the user's
        /// PadSetting with a fresh auto-map, and since the fresh map
        /// whitelists what it produces, the rows destroyed were exactly the
        /// hand-authored ones. CapButtonCount has the same sparse shape (a
        /// DualSense records 13 with a highest index of 16) and was already
        /// safe for this reason. A device can also read a number past its raw
        /// count, which the spans take from the recorded lists
        /// (<see cref="UserDevice.ButtonSpan"/>).</para>
        ///
        /// <para>Zero means unknown rather than empty, so the caller declines
        /// to guess. A device PadForge has never seen online has no raw counts
        /// and falls back to the cap ones.</para></summary>
        internal static (int Buttons, int Axes, int Povs) InventoryBounds(UserDevice ud)
        {
            if (ud == null) return (0, 0, 0);
            return (ud.RawButtonCount > 0 ? ud.ButtonSpan : ud.CapButtonCount,
                    ud.RawAxisCount > 0 ? ud.AxisSpan : ud.CapAxeCount,
                    ud.CapPovCount);
        }

        /// <summary>
        /// True when <paramref name="existingPs"/> carries a standard mapping
        /// descriptor that points at a button / axis / POV index this device
        /// doesn't physically expose. That means the PadSetting was authored for
        /// a DIFFERENT device — a Copy From across device kinds, or a mapping
        /// inherited from another device sharing the slot (e.g. a racing wheel's
        /// raw <c>Button 24</c> / <c>IAxis 3</c> descriptors landing on a
        /// DualSense, whose buttons stop at 21). On (re)assign such a PadSetting
        /// must be re-auto-mapped fresh rather than preserved by the fill-empty
        /// pass, which only touches empty fields and so leaves the foreign
        /// descriptors in place (the "assigning my DualSense to a wheel's slot
        /// only maps the Share button" report).
        ///
        /// <para>Only Gamepads have a canonical auto-map, so the check is gated
        /// to them; wheels / joysticks keep their recorded mapping. Descriptors
        /// the device's OWN fresh auto-map produces are whitelisted, so a clean
        /// gamepad mapping is never flagged even when its auto-mapped indices sit
        /// near the device's reported counts.</para>
        /// </summary>
        private static bool IsForeignPadSetting(PadSetting existingPs, UserDevice ud,
            Engine.VirtualControllerType outputType, string profileId = null)
        {
            if (existingPs == null || ud == null) return false;
            if (ud.CapType != InputDeviceType.Gamepad) return false;
            // A port read raw here with no placement gets an empty default,
            // and its cached CapType is the last session's, so there is
            // nothing to judge the setting against.
            if (PadForge.Common.Input.BlissBoxRuntime.ReadsRawHere(ud)
                && PadForge.Common.Input.BlissBoxRuntime.GamepadMapFor(ud) == null) return false;

            var (buttons, axes, povs) = InventoryBounds(ud);
            if (buttons <= 0 && axes <= 0 && povs <= 0) return false; // unknown inventory — don't guess

            var fresh = SettingsManager.CreateDefaultPadSetting(ud, outputType, profileId);
            var freshSet = new System.Collections.Generic.HashSet<string>(
                fresh != null ? fresh.GetAllMappingDescriptors() : new System.Collections.Generic.List<string>(),
                StringComparer.OrdinalIgnoreCase);

            foreach (var desc in existingPs.GetAllMappingDescriptors())
            {
                foreach (var rawPart in desc.Split('|'))
                {
                    string part = rawPart.Trim();
                    if (part.Length == 0 || freshSet.Contains(part)) continue;
                    if (!TryParseInputRef(part, out char kind, out int idx)) continue;
                    switch (kind)
                    {
                        case 'b': if (buttons > 0 && idx >= buttons) return true; break;
                        case 'a': if (axes    > 0 && idx >= axes)    return true; break;
                        case 'p': if (povs    > 0 && idx >= povs)    return true; break;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Parses a single input descriptor (after splitting compound '|' lists)
        /// into its kind ('b' button, 'a' axis, 'p' POV) and index. Mirrors the
        /// engine's <c>ParseDescriptor</c> prefix handling: an optional
        /// invert/half marker (<c>I</c>, <c>H</c>, <c>IH</c>) precedes the type
        /// word. Slider / motion / touchpad / unknown descriptors return false.
        /// </summary>
        private static bool TryParseInputRef(string s, out char kind, out int index)
        {
            kind = '\0';
            index = -1;
            if (string.IsNullOrEmpty(s)) return false;
            s = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(s.Trim(), out _, out _);

            var parts = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;
            switch (parts[0].ToLowerInvariant())
            {
                case "axis":   kind = 'a'; break;
                case "button": kind = 'b'; break;
                case "pov":    kind = 'p'; break;
                default: return false; // slider / unknown — not index-validated here
            }
            return int.TryParse(parts[1], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out index);
        }

        // ─────────────────────────────────────────────
        //  Auto-enable hiding defaults
        // ─────────────────────────────────────────────

        /// <summary>
        /// Sets default input hiding options when a device is newly assigned to a slot.
        /// Gamepads: HidHide auto-ON (if installed). Keyboards and mice get
        /// nothing turned on, because consuming someone's only keyboard or
        /// mouse locks them out of Windows. A row with no Hide from Games
        /// switch gets nothing either: the Test Controller, a replay, a web
        /// controller or a program's device has no HID instance to cloak,
        /// and a tick the user cannot see or clear held the HidHide
        /// uninstall back.
        /// </summary>
        internal static void AutoEnableHidingDefaults(UserDevice ud, DeviceRowViewModel row, Func<bool> hidHideAvailable = null)
        {
            if (ud == null || row == null || !row.ShowHidHideToggle) return;

            bool isGamepad = ud.CapType == InputDeviceType.Gamepad ||
                             ud.CapType == InputDeviceType.Joystick ||
                             ud.CapType == InputDeviceType.Driving ||
                             ud.CapType == InputDeviceType.Flight ||
                             ud.CapType == InputDeviceType.FirstPerson;

            if (isGamepad)
            {
                // Auto-enable HidHide if the driver is available.
                if ((hidHideAvailable ?? HidHideController.IsAvailable)())
                {
                    ud.HidHideEnabled = true;
                    row.HidHideEnabled = true;
                }
            }
            // Keyboards and mice: do NOT auto-enable consumption — blocking
            // someone's only mouse/keyboard locks them out of Windows.
        }

    }

    /// <summary>
    /// Pair of values returned by <see cref="DeviceService.DeleteSlot"/>:
    /// the deleted slot's <see cref="VirtualControllerType"/> and its
    /// pre-removal index in the matching group's order list. The position
    /// is captured before <c>SlotOrders.Remove</c> mutates the list so
    /// the bubble-down cascade in InputService.OnSlotDeleted knows which
    /// post-removal entries are survivors that just shifted up.
    /// <see cref="OldGroupPosition"/> is -1 when the slot wasn't in any
    /// order list (defensive; shouldn't happen in normal flow).
    /// </summary>
    public readonly record struct SlotDeletionInfo(
        VirtualControllerType Type,
        int OldGroupPosition);
}
