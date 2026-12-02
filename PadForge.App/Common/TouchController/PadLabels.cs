using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Common.TouchController
{
    /// <summary>
    /// The words on each control of a pad (#599), by the Labels setting:
    /// none, as written in the pad, or following the mapping.
    /// </summary>
    public static class PadLabels
    {
        // A button's slot by its short name, the gamepad layout's: the face
        // buttons, the shoulders, Back, Start, the stick clicks, Guide, the
        // Misc buttons and the paddles (right and left, first and second).
        // Slot 16 is the touch area's click, which no button is.
        private static readonly Dictionary<int, string> SlotNames = new()
        {
            [0] = "A", [1] = "B", [2] = "X", [3] = "Y", [4] = "LB", [5] = "RB", [6] = "Back", [7] = "Start",
            [8] = "LS", [9] = "RS", [10] = "Guide", [11] = "M1", [12] = "RP1", [13] = "LP1", [14] = "RP2", [15] = "LP2",
            [17] = "M2", [18] = "M3", [19] = "M4", [20] = "M5", [21] = "M6",
        };

        /// <summary>A control's label as written in the pad: a button's own
        /// label or its slot's name, a trigger's own
        /// label or LT, RT or AX and its axis, a touch area's own label or
        /// the touch area's tag, and a stick's or a D-pad's own label, which
        /// is none unless one was written.</summary>
        public static string AsWritten(TouchControllerControl w)
        {
            if (w == null) return null;
            string own = string.IsNullOrWhiteSpace(w.Label) ? null : w.Label;
            return w.Kind switch
            {
                TouchControllerControlKinds.Button => own ?? (SlotNames.TryGetValue(w.Code, out string name) ? name : "B" + w.Code),
                TouchControllerControlKinds.Slider => own ?? (w.Code == 2 ? "LT" : w.Code == 5 ? "RT" : "AX" + w.Code),
                TouchControllerControlKinds.Touch => own ?? Strings.Instance.TouchController_TouchAreaTag,
                _ => own,
            };
        }

        /// <summary>Every control's label under <paramref name="mode"/>.
        /// Following the mapping, a control the mapping gives no word for
        /// (<paramref name="following"/>'s entry null or empty) keeps its
        /// label as written.</summary>
        public static string[] For(TouchControllerPad pad, TouchControllerLabels mode, IReadOnlyList<string> following = null)
        {
            int n = pad?.Controls.Count ?? 0;
            var labels = new string[n];
            if (mode == TouchControllerLabels.None) return labels;
            for (int i = 0; i < n; i++)
            {
                string mapped = mode == TouchControllerLabels.FollowMapping && following != null && i < following.Count ? following[i] : null;
                labels[i] = !string.IsNullOrEmpty(mapped) ? mapped : AsWritten(pad.Controls[i]);
            }
            return labels;
        }
    }

    /// <summary>
    /// What each control of a pad does on the virtual controller the Touch
    /// Controller's device is assigned to (#599), in that controller's own
    /// glyph or name: the first Base row of the controller's mapping that
    /// reads the control, named as the controller's page names the row
    /// (MappingItem.TargetLabel, the picture's name where it has one), so a
    /// DualShock 4's A reads ✕ and a keyboard row reads its key. The
    /// mapping's own descriptors are read as the engine reads them: an
    /// "(Any Device)" source's "Gamepad A" is the device's Button 0
    /// (SourceCoercion.ResolveGamepadAlias), and a source's I and H marks are
    /// ways of reading the same axis. A button and a trigger are named; a
    /// stick and a D-pad have no words.
    /// </summary>
    public static class PadMappingLabels
    {
        /// <summary>The labels from one controller's mapping set.
        /// <paramref name="targetLabel"/> names a row's target, or gives null
        /// for one it has no name for, which leaves the target's own name.</summary>
        public static string[] Resolve(TouchControllerPad pad, MappingSet set, Guid device, Func<string, string> targetLabel)
        {
            int n = pad?.Controls.Count ?? 0;
            var labels = new string[n];
            if (set?.Rows == null || n == 0) return labels;
            for (int i = 0; i < n; i++)
            {
                string wanted = DescriptorOf(pad.Controls[i]);
                if (wanted == null) continue;
                foreach (var row in set.Rows)
                {
                    if (row == null || !string.Equals(row.LayerMask ?? "Base", "Base", StringComparison.Ordinal)) continue;
                    if (!Reads(row, device, wanted, pad.Controls[i].Kind == TouchControllerControlKinds.Touch)) continue;
                    string name = targetLabel?.Invoke(row.Target);
                    labels[i] = string.IsNullOrEmpty(name) ? row.Target : name;
                    break;
                }
            }
            return labels;
        }

        /// <summary>The labels for the virtual controller the device is
        /// assigned to, from the window's view models. Interface thread.
        /// Every label is null when the device is on no controller.</summary>
        public static string[] Resolve(TouchControllerPad pad, Guid device, MainViewModel vm)
        {
            int slot = SlotOf(device);
            var sets = SettingsManager.SlotMappingSets;
            if (slot < 0 || vm == null || slot >= vm.Pads.Count || sets == null || slot >= sets.Length)
                return new string[pad?.Controls.Count ?? 0];
            var mappings = vm.Pads[slot].Mappings;
            return Resolve(pad, sets[slot], device, target =>
            {
                foreach (var m in mappings)
                    if (string.Equals(m.TargetSettingName, target, StringComparison.Ordinal)) return m.BarLabel;
                return null;
            });
        }

        /// <summary>The lowest virtual controller the device is assigned to,
        /// or -1.</summary>
        public static int SlotOf(Guid device)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null) return -1;
            int slot = -1;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                    if (us != null && us.InstanceGuid == device && us.MapTo >= 0 && (slot < 0 || us.MapTo < slot))
                        slot = us.MapTo;
            }
            return slot;
        }

        /// <summary>The device's descriptor a control is read by, or null for
        /// a control that is named by none.</summary>
        internal static string DescriptorOf(TouchControllerControl w) => w.Kind switch
        {
            TouchControllerControlKinds.Button => "Button " + w.Code,
            TouchControllerControlKinds.Slider => "Axis " + w.Code,
            TouchControllerControlKinds.Touch => "Touchpad 0",
            _ => null,
        };

        /// <summary>Whether a row reads the control as the engine reads its
        /// sources: an Invert on Hold source is the row's modifier and reads
        /// no input (InputManager.IsRowModifierSource), an Incremental or
        /// Ramp source reads its two keys, each on its own controller
        /// (SourceKindRuntime.KeyDevice), a kind that leaves its descriptor
        /// unread on the row is passed over (InputManager.KindReadsDescriptor),
        /// and a bounded read reads the input inside it
        /// (BoundedReads.InnerOf).</summary>
        private static bool Reads(MappingRow row, Guid device, string wanted, bool touch)
        {
            if (row.Sources == null) return false;
            bool stickRead = InputManager.TargetIsBipolarAxis(row.Target);
            foreach (var source in row.Sources)
            {
                if (source == null) continue;
                string kind = source.Kind ?? "Direct";
                if (string.Equals(kind, "InvertOnHold", StringComparison.Ordinal)) continue;
                if (SourceEvaluator.UsesUpDownKeys(source))
                {
                    if (Names(source.ParamUp, SourceKindRuntime.KeyDevice(source.ParamUpDeviceGuid, source), device, wanted, touch)
                        || Names(source.ParamDown, SourceKindRuntime.KeyDevice(source.ParamDownDeviceGuid, source), device, wanted, touch))
                        return true;
                    continue;
                }
                if (!InputManager.KindReadsDescriptor(kind, stickRead)) continue;
                if (Names(source.Descriptor, source.DeviceGuid, device, wanted, touch)) return true;
            }
            return false;
        }

        /// <summary>Whether a descriptor read on <paramref name="deviceGuid"/>
        /// (empty for any controller on the slot) is the control.</summary>
        private static bool Names(string descriptor, string deviceGuid, Guid device, string wanted, bool touch)
        {
            if (string.IsNullOrWhiteSpace(descriptor)) return false;
            bool any = string.IsNullOrEmpty(deviceGuid);
            if (!any && !(Guid.TryParse(deviceGuid, out var g) && g == device)) return false;
            string d = Plain(BoundedReads.InnerOf(descriptor.Trim()));
            if (d == null) return false;
            return touch ? d.StartsWith(wanted, StringComparison.Ordinal) : string.Equals(d, wanted, StringComparison.Ordinal);
        }

        /// <summary>A descriptor as the device's own: an "(Any Device)"
        /// gamepad name resolved to its slot, and the I and H marks of an
        /// axis read taken off.</summary>
        internal static string Plain(string descriptor)
        {
            if (string.IsNullOrWhiteSpace(descriptor)) return null;
            string s = descriptor.Trim();
            if (s.StartsWith("Gamepad ", StringComparison.Ordinal))
                return SourceCoercion.ResolveGamepadAlias(s);
            if (s.StartsWith("IHAxis ", StringComparison.Ordinal)) return s.Substring(2);
            if (s.StartsWith("IAxis ", StringComparison.Ordinal) || s.StartsWith("HAxis ", StringComparison.Ordinal)) return s.Substring(1);
            return s;
        }
    }
}
