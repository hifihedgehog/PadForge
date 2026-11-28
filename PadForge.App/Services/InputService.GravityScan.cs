using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine.Data;

namespace PadForge.Services
{
    public partial class InputService
    {
        // ─────────────────────────────────────────────
        //  Who reads the gravity low-pass
        // ─────────────────────────────────────────────

        /// <summary>The words of every descriptor that reads the gravity
        /// low-pass, the shake envelope or the compass: Motion Lean and Motion
        /// Lean L, Motion Shake and Motion Shake L, Gyro Lean X and Y, Gyro
        /// Tilt X and Y. A string of the configuration that holds one, in any
        /// case, counts as a reader. It counts more than the engine reads,
        /// never less.</summary>
        internal static readonly string[] GravityWords = { "Lean", "Shake", "Tilt" };

        /// <summary>Whether a controller setting reads the low-pass: Player or
        /// World Space for the gyro, or the compass-anchored yaw.</summary>
        internal static bool PadSettingReadsGravity(PadSetting ps)
        {
            if (ps == null) return false;
            bool space = !string.IsNullOrEmpty(ps.GyroSpace) && !string.Equals(ps.GyroSpace, "Local", StringComparison.Ordinal);
            bool compass = !string.IsNullOrEmpty(ps.GyroCompassYaw) && !string.Equals(ps.GyroCompassYaw, "0", StringComparison.Ordinal);
            return space || compass;
        }

        /// <summary>Whether the configuration reads the low-pass anywhere: a
        /// controller setting of an assigned device, or a descriptor in a
        /// slot's mapping set, a slot's macros or a global macro.</summary>
        internal static bool ConfigReadsGravity(IEnumerable<UserSetting> settings, MappingSet[] sets,
            IEnumerable<IEnumerable<PadForge.ViewModels.MacroItem>> slotMacros, GlobalMacroData[] globalMacros)
        {
            if (settings != null)
                foreach (var us in settings)
                    if (us != null && us.MapTo >= 0 && PadSettingReadsGravity(us.GetPadSetting())) return true;
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            if (sets != null)
                foreach (var set in sets)
                    if (HoldsGravityWord(set, seen)) return true;
            if (slotMacros != null)
                foreach (var macros in slotMacros)
                    if (HoldsGravityWord(macros, seen)) return true;
            return HoldsGravityWord(globalMacros, seen);
        }

        private static readonly ConcurrentDictionary<Type, MemberInfo[]> s_gravityWalkMembers = new();

        /// <summary>Walks the configuration's own data types, the walk the
        /// engine's read gate makes (ConfigDeviceReferences), for a string
        /// that holds a gravity word.</summary>
        private static bool HoldsGravityWord(object value, HashSet<object> seen)
        {
            switch (value)
            {
                case null:
                    return false;
                case string text:
                    foreach (var word in GravityWords)
                        if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
                    return false;
            }
            var type = value.GetType();
            if (type.IsPrimitive || type.IsEnum || value is decimal || value is DateTime || value is TimeSpan || value is Guid) return false;
            if (!type.IsValueType && !seen.Add(value)) return false;
            if (value is IDictionary map)
            {
                foreach (DictionaryEntry entry in map)
                    if (HoldsGravityWord(entry.Key, seen) || HoldsGravityWord(entry.Value, seen)) return true;
                return false;
            }
            if (value is IEnumerable items)
            {
                foreach (var item in items)
                    if (HoldsGravityWord(item, seen)) return true;
                return false;
            }
            if (!ConfigDeviceReferences.Walks(type)) return false;
            foreach (var member in s_gravityWalkMembers.GetOrAdd(type, t => new List<MemberInfo>(ConfigDeviceReferences.Members(t)).ToArray()))
            {
                object got;
                try { got = member is FieldInfo f ? f.GetValue(value) : ((PropertyInfo)member).GetValue(value); }
                catch { return true; }
                if (HoldsGravityWord(got, seen)) return true;
            }
            return false;
        }

        // The scan's answer and the wake count it was taken at. Any request
        // for a pass may carry a change of the configuration (a profile, an
        // edit over the Automation pipe, a device assigned), so a pass after
        // one scans again.
        private bool _gravityReadConfigured = true;
        private long _gravityScanWakes = -1;

        /// <summary>Whether the configuration reads the low-pass now, scanned
        /// again after any request for a pass. A scan that meets a collection
        /// changing under it counts as a reader.</summary>
        private bool GravityReadConfigured()
        {
            long wakes = Interlocked.Read(ref _uiWakes);
            if (wakes == _gravityScanWakes) return _gravityReadConfigured;
            _gravityScanWakes = wakes;
            try
            {
                UserSetting[] settings;
                var all = SettingsManager.UserSettings;
                if (all == null) settings = Array.Empty<UserSetting>();
                else lock (all.SyncRoot) settings = new List<UserSetting>(all.Items).ToArray();
                var macros = new List<IEnumerable<PadForge.ViewModels.MacroItem>>(_mainVm.Pads.Count);
                foreach (var pad in _mainVm.Pads) macros.Add(pad.Macros);
                _gravityReadConfigured = ConfigReadsGravity(settings, SettingsManager.SlotMappingSets, macros, SettingsManager.GlobalMacros);
            }
            catch
            {
                _gravityReadConfigured = true;
            }
            return _gravityReadConfigured;
        }

    }
}
