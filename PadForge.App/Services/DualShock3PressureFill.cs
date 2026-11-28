using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;

namespace PadForge.Services
{
    /// <summary>
    /// Fills the pressure rows of a plain DualShock 3 (SIXAXIS) slot saved
    /// before HIDMaestro 2.4.1. From that version the plain preset's report
    /// 0x01 carries the ten pressure bytes, and an assignment maps the ten
    /// rows from a pad that reports pressure
    /// (SettingsManager.CreateDefaultPadSetting). A slot saved before it has
    /// the ten fields empty, because the preset had no rows to show, and a
    /// change to the Full preset then read them as rows the user cleared
    /// (DeviceService.FillEmptyPresetMappingsForSlot) and filled none, where
    /// it had filled all ten.
    ///
    /// <para>Each device on such a slot gets, in the fields it leaves empty,
    /// what an assignment to the plain preset gives it today, and the slot's
    /// mapping set gets the same sources the assignment's merge adds. It runs
    /// once per file and once per profile: the live slots of a settings file
    /// read without <see cref="SettingsFileData.DualShock3PressureFilled"/>,
    /// and every profile, stored or imported, read without
    /// <see cref="ProfileData.DualShock3PressureFilled"/>. Every save writes
    /// both marks, so a row the user clears later stays cleared. A set an
    /// import owns whole (<see cref="MappingSet.Authoritative"/>) gets
    /// nothing, as the preset change gives it nothing. A Bliss-Box port with no placement
    /// is owed the pressure, as the preset change owes it.</para>
    ///
    /// <para>A pad whose saved record the load cannot read pressure from,
    /// one with no SDL GUID (last read by a Remote Link peer older than the
    /// link's GUID tail, or by a build before PadForge kept the GUID), and a
    /// profile entry whose pad this PC has no record of (a profile from
    /// another PC, or one applied later to a pad that came back under
    /// another instance), is marked owed
    /// (<see cref="UserSetting.DualShock3PressureOwed"/>,
    /// <see cref="ProfileEntry.DualShock3PressureOwed"/>), its rows left
    /// empty. Its rows are filled when the pad connects
    /// (<see cref="CompleteOwed"/>), or at a change to a DualShock 3 preset
    /// with the pad there (DeviceService.FillEmptyPresetMappingsForSlot),
    /// the change that filled them before.</para>
    /// </summary>
    internal static class DualShock3PressureFill
    {
        internal const string PlainProfileId = "dualshock-3";

        /// <summary>True for a slot on the plain DualShock 3 (SIXAXIS)
        /// preset.</summary>
        internal static bool IsPlainSlot(VirtualControllerType type, string profileId)
            => type == VirtualControllerType.PlayStation
               && string.Equals(profileId, PlainProfileId, StringComparison.OrdinalIgnoreCase);

        /// <summary>Fills the live slots. <paramref name="slotShape"/> gives
        /// a slot's type and preset, from its view model. The slots are
        /// snapshot under the UserSettings lock and their devices resolved
        /// outside it, the order DeviceService.FillEmptyPresetMappingsForSlot
        /// gives. Returns the slots that changed, so the caller saves and
        /// rebuilds their grids from the sets, or null when none did.</summary>
        internal static List<int> FillLive(Func<int, (VirtualControllerType Type, string ProfileId)> slotShape)
        {
            var settings = SettingsManager.UserSettings;
            var created = SettingsManager.SlotCreated;
            var sets = SettingsManager.SlotMappingSets;
            if (settings == null || created == null || slotShape == null) return null;

            UserSetting[] snapshot;
            lock (settings.SyncRoot) snapshot = settings.Items.ToArray();

            List<int> changed = null;
            for (int slot = 0; slot < created.Length; slot++)
            {
                if (!created[slot]) continue;
                var (type, profileId) = slotShape(slot);
                if (!IsPlainSlot(type, profileId)) continue;
                var ms = sets != null && slot < sets.Length ? sets[slot] : null;
                if (ms?.Authoritative == true) continue;
                foreach (var us in snapshot)
                {
                    if (us == null || us.MapTo != slot) continue;
                    var ud = SettingsManager.FindDeviceByInstanceGuid(us.InstanceGuid);
                    var ps = us.GetPadSetting();
                    if (ps == null) continue;
                    bool owed = ud != null && BlissBoxRuntime.DefaultOwed(ud);
                    if (owed) us.BlissBoxOwed |= BlissBoxOwedMapping.Pressure;
                    var filled = ud == null ? null : FillFields(ps, ud, profileId);
                    if (filled != null)
                    {
                        ps.UpdateChecksum();
                        us.PadSettingChecksum = ps.PadSettingChecksum;
                        if (ms != null) AddSources(ms, slot, us.InstanceGuid, ps, filled);
                    }
                    else if (!owed && NoPressure(ps))
                    {
                        us.DualShock3PressureOwed = true;
                        owed = true;
                    }
                    if ((owed || filled != null) && changed?.Contains(slot) != true)
                        (changed ??= new List<int>()).Add(slot);
                }
            }
            if (changed != null)
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"CFG filled the pressure rows of plain DualShock 3 slot(s) {string.Join(", ", changed)}");
            return changed;
        }

        /// <summary>Fills a profile read without its mark, and marks it.
        /// Each entry gets its own copy of the setting it names, since
        /// entries share a setting by checksum and another device may share
        /// this one. True when anything changed.</summary>
        internal static bool FillProfile(ProfileData profile)
        {
            if (profile == null || !profile.DualShock3PressureOwed) return false;
            profile.DualShock3PressureOwed = false;
            if (profile.Entries == null || profile.PadSettings == null) return false;

            var padSettings = profile.PadSettings.ToList();
            var replaced = new List<string>();
            bool any = false;
            foreach (var entry in profile.Entries)
            {
                if (entry == null) continue;
                int slot = entry.MapTo;
                if (slot < 0 || profile.SlotCreated == null || slot >= profile.SlotCreated.Length
                    || !profile.SlotCreated[slot]) continue;
                string profileId = profile.SlotProfileIds != null && slot < profile.SlotProfileIds.Length
                    ? profile.SlotProfileIds[slot] : null;
                if (!IsPlainSlot(TypeOf(profile, slot), profileId)) continue;
                var ms = profile.SlotMappingSets != null && slot < profile.SlotMappingSets.Length
                    ? profile.SlotMappingSets[slot] : null;
                if (ms?.Authoritative == true) continue;
                var template = padSettings.FirstOrDefault(p => p?.PadSettingChecksum == entry.PadSettingChecksum);
                if (template == null) continue;
                var ud = SettingsManager.FindDeviceByInstanceGuid(entry.InstanceGuid);
                bool portOwed = ud != null && BlissBoxRuntime.DefaultOwed(ud);
                if (portOwed)
                {
                    entry.BlissBoxOwed |= BlissBoxOwedMapping.Pressure;
                    any = true;
                }
                var ps = template.CloneDeep();
                var filled = ud == null ? null : FillFields(ps, ud, profileId);
                if (filled == null)
                {
                    if (!portOwed && NoPressure(template))
                    {
                        entry.DualShock3PressureOwed = true;
                        any = true;
                    }
                    continue;
                }
                ps.UpdateChecksum();
                if (!padSettings.Any(p => p?.PadSettingChecksum == ps.PadSettingChecksum)) padSettings.Add(ps);
                replaced.Add(entry.PadSettingChecksum);
                entry.PadSettingChecksum = ps.PadSettingChecksum;
                // Null sets: a profile from before mapping sets, which
                // ApplyProfile rebuilds from the settings filled here.
                if (ms != null) AddSources(ms, slot, entry.InstanceGuid, ps, filled);
                any = true;
            }
            // A setting no entry names any more leaves the profile.
            padSettings.RemoveAll(p => p != null && replaced.Contains(p.PadSettingChecksum)
                && !profile.Entries.Any(e => e?.PadSettingChecksum == p.PadSettingChecksum));
            profile.PadSettings = padSettings.ToArray();
            if (any)
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"CFG filled the pressure rows of the plain DualShock 3 slots in '{profile.Name}'");
            return any;
        }

        /// <summary>True when a live assignment is owed its pressure
        /// (<see cref="UserSetting.DualShock3PressureOwed"/>). When none is,
        /// the device walk's ask costs this one pass over the
        /// assignments.</summary>
        internal static bool AnyOwed()
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null) return false;
            lock (settings.SyncRoot)
                foreach (var us in settings.Items)
                    if (us != null && us.DualShock3PressureOwed && us.MapTo >= 0) return true;
            return false;
        }

        /// <summary>Fills the owed pressure rows of each connected pad on a
        /// slot whose preset carries pressure (both DualShock 3 presets), from
        /// the pad itself, into its empty fields and the slot's set, and ends
        /// the debt whether the pad gave any: a connected pad answers for
        /// itself. A pad still offline stays owed, and so does one on a slot
        /// whose preset carries no pressure. Returns the slots that were
        /// filled, or null, and whether any debt changed, so the caller saves
        /// and rebuilds the filled slots' grids.</summary>
        internal static (List<int> Filled, bool Changed) CompleteOwed(
            Func<int, (VirtualControllerType Type, string ProfileId)> slotShape)
        {
            var settings = SettingsManager.UserSettings;
            var created = SettingsManager.SlotCreated;
            var sets = SettingsManager.SlotMappingSets;
            if (settings == null || slotShape == null) return (null, false);
            UserSetting[] owed;
            lock (settings.SyncRoot)
                owed = settings.Items.Where(us => us != null && us.DualShock3PressureOwed && us.MapTo >= 0).ToArray();

            List<int> filledSlots = null;
            bool changed = false;
            foreach (var us in owed)
            {
                int slot = us.MapTo;
                if (created != null && (slot >= created.Length || !created[slot])) continue;
                var (type, profileId) = slotShape(slot);
                if (type != VirtualControllerType.PlayStation || !HMaestroProfileCatalog.ReportCarriesPressure(profileId)) continue;
                var ud = SettingsManager.FindDeviceByInstanceGuid(us.InstanceGuid);
                if (ud?.Device == null) continue;
                var ps = us.GetPadSetting();
                if (ps == null) continue;
                us.DualShock3PressureOwed = false;
                changed = true;
                var ms = sets != null && slot < sets.Length ? sets[slot] : null;
                if (ms?.Authoritative == true) continue;
                var filled = FillFields(ps, ud, profileId);
                if (filled == null) continue;
                ps.UpdateChecksum();
                us.PadSettingChecksum = ps.PadSettingChecksum;
                if (sets != null && slot < sets.Length)
                    AddSources(ms ?? (sets[slot] = new MappingSet()), slot, us.InstanceGuid, ps, filled);
                if (filledSlots?.Contains(slot) != true) (filledSlots ??= new List<int>()).Add(slot);
            }
            if (filledSlots != null)
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"CFG filled the owed pressure rows of plain DualShock 3 slot(s) {string.Join(", ", filledSlots)}");
            return (filledSlots, changed);
        }

        /// <summary>True when none of the ten pressure fields is set: a slot
        /// saved before it had the rows.</summary>
        private static bool NoPressure(PadSetting ps)
        {
            foreach (var target in MappingSetMigrator.PressureTargets)
                if (!string.IsNullOrEmpty(typeof(PadSetting).GetProperty(target)?.GetValue(ps) as string)) return false;
            return true;
        }

        private static VirtualControllerType TypeOf(ProfileData profile, int slot)
            => profile.SlotControllerTypes != null && slot < profile.SlotControllerTypes.Length
               && Enum.IsDefined(typeof(VirtualControllerType), profile.SlotControllerTypes[slot])
                ? (VirtualControllerType)profile.SlotControllerTypes[slot]
                : VirtualControllerType.Xbox;

        /// <summary>Copies onto each pressure field <paramref name="ps"/>
        /// leaves empty what an assignment to the preset gives the device.
        /// The targets filled, or null when none was. A device that gives
        /// gamepad rows no sources gets none, since its fields would reach no
        /// row.</summary>
        private static List<string> FillFields(PadSetting ps, UserDevice ud, string profileId)
        {
            if (!SettingsService.IsControllerClassDevice(ud)) return null;
            var fresh = SettingsManager.CreateDefaultPadSetting(ud, VirtualControllerType.PlayStation, profileId);
            if (fresh == null) return null;
            List<string> filled = null;
            foreach (var target in MappingSetMigrator.PressureTargets)
            {
                var prop = typeof(PadSetting).GetProperty(target);
                if (prop == null || !string.IsNullOrEmpty(prop.GetValue(ps) as string)) continue;
                string value = prop.GetValue(fresh) as string;
                if (string.IsNullOrEmpty(value)) continue;
                prop.SetValue(ps, value);
                (filled ??= new List<string>()).Add(target);
            }
            return filled;
        }

        /// <summary>Gives the set the device's sources for the filled
        /// targets, built by the legacy migrator the assignment's merge
        /// builds them with. A Base row the device already has a source on,
        /// or one with a source that reads any device, keeps what it has.
        /// Sources and rows go in as new lists assigned by reference, since
        /// the poll thread reads a live set unlocked.</summary>
        private static void AddSources(MappingSet ms, int slot, Guid device, PadSetting ps, List<string> filled)
        {
            string guid = device.ToString();
            var rebuilt = MappingSetMigrator.BuildFromLegacy(slot,
                new List<(string, PadSetting, bool)> { (guid, ps, true) });
            List<MappingRow> added = null;
            foreach (var row in rebuilt.Rows)
            {
                if (row?.Sources == null || row.Sources.Count == 0 || !filled.Contains(row.Target)) continue;
                var existing = ms.Rows?.FirstOrDefault(r => r != null && r.Target == row.Target
                    && string.Equals(r.LayerMask ?? "Base", "Base", StringComparison.Ordinal));
                if (existing == null)
                {
                    (added ??= new List<MappingRow>()).Add(row);
                    continue;
                }
                var sources = existing.Sources ?? new List<MappingSource>();
                if (sources.Any(s => s != null
                        && (string.Equals(s.DeviceGuid, guid, StringComparison.OrdinalIgnoreCase)
                            || (PadForge.Engine.Common.Mapping.SourceEvaluator.IsDescriptorKind(s.Kind)
                                && string.IsNullOrEmpty(s.DeviceGuid)
                                && !string.IsNullOrWhiteSpace(s.Descriptor))))) continue;
                existing.Sources = new List<MappingSource>(sources.Concat(row.Sources));
            }
            if (added != null)
                ms.Rows = new List<MappingRow>((ms.Rows ?? new List<MappingRow>()).Concat(added));
        }
    }
}
