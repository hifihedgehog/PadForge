using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PadForge.Engine;
using PadForge.Engine.Common.BlissBox;
using PadForge.Engine.Data;
using PadForge.Services;

namespace PadForge.Common.Input
{
    /// <summary>
    /// The inputs a device listed when its automatic rows on a slot were made,
    /// as the text the assignment keeps
    /// (<see cref="UserSetting.AutoMappedInputs"/>):
    /// "Axis 0-5;Button 0-10,15;POV 0;Touchpad 0". These are the inputs the
    /// default mapping reads by number (SettingsManager.CreateDefaultPadSetting).
    /// </summary>
    internal static class AutoMappedInputs
    {
        private static readonly string[] Kinds = { "Axis", "Button", "POV", "Touchpad" };

        /// <summary>The text widened by what the device lists now. A device
        /// that has no list to go by leaves it as it is.</summary>
        internal static string With(string text, UserDevice ud)
        {
            var listed = Listed(ud);
            if (listed == null) return text;
            listed.UnionWith(Read(text));
            return Write(listed);
        }

        /// <summary>What the device lists now beyond the text, or
        /// null.</summary>
        internal static SortedSet<(int Kind, int Index)> Beyond(string text, UserDevice ud)
        {
            var listed = text == null ? null : Listed(ud);
            listed?.ExceptWith(Read(text));
            return listed is { Count: > 0 } ? listed : null;
        }

        /// <summary>The second of a device's touchpads, the right one of two
        /// trackpads.</summary>
        internal static readonly (int Kind, int Index) SecondTouchpad = (Array.IndexOf(Kinds, "Touchpad"), 1);

        /// <summary>The text of an assignment made while PadForge read a
        /// phone's two trackpads as one touchpad: what the phone lists now but
        /// the right trackpad and its click. Null where the phone has no list
        /// to go by.</summary>
        internal static string WithoutRightTrackpad(UserDevice phone)
        {
            var listed = Listed(phone);
            listed?.ExceptWith(new[] { SecondTouchpad, (Array.IndexOf(Kinds, "Button"), 17) });
            return listed == null ? null : Write(listed);
        }

        /// <summary>Whether a row's source reads one of
        /// <paramref name="inputs"/>.</summary>
        internal static bool Reads(string source, SortedSet<(int Kind, int Index)> inputs)
        {
            string[] words = SettingsService.StripSourcePrefix(source).Split(' ');
            return words.Length > 1 && int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                && inputs.Contains((Array.IndexOf(Kinds, words[0]), index));
        }

        /// <summary>The device's inputs of the four kinds, or null for a device
        /// whose default mapping is not made from its list: one with no
        /// gamepad layout, one in Force Raw Joystick Mode, and a Bliss-Box
        /// port, whose default follows the controller in it. One PadForge
        /// has not seen connected since it started has no list yet.</summary>
        private static SortedSet<(int Kind, int Index)> Listed(UserDevice ud)
        {
            if (ud?.DeviceObjects is not { Length: > 0 } objects || ud.ForceRawJoystickMode
                || BlissBoxProtocol.IsPort(ud.VendorId, ud.ProdId)
                || (ud.CapType != InputDeviceType.Gamepad && ControllerDatabaseMine.PlacementFor(ud) == null)) return null;
            var inputs = new SortedSet<(int Kind, int Index)>();
            foreach (var o in objects)
            {
                if (o == null) continue;
                if ((o.ObjectType & DeviceObjectTypeFlags.AbsoluteAxis) != 0) inputs.Add((0, o.InputIndex));
                if ((o.ObjectType & DeviceObjectTypeFlags.PushButton) != 0) inputs.Add((1, o.InputIndex));
                if ((o.ObjectType & DeviceObjectTypeFlags.PointOfViewController) != 0) inputs.Add((2, o.InputIndex));
            }
            for (int pad = 0; ud.HasTouchpad && pad < Math.Max(1, ud.CapTouchpadCount); pad++) inputs.Add((3, pad));
            return inputs;
        }

        private static string Write(SortedSet<(int Kind, int Index)> inputs)
        {
            var ranges = new List<(int Kind, int First, int Last)>();
            foreach (var (kind, index) in inputs)
            {
                if (ranges.Count > 0 && ranges[^1].Kind == kind && ranges[^1].Last == index - 1)
                    ranges[^1] = (kind, ranges[^1].First, index);
                else ranges.Add((kind, index, index));
            }
            return string.Join(";", ranges.GroupBy(r => r.Kind).Select(g => Kinds[g.Key] + " "
                + string.Join(",", g.Select(r => r.First == r.Last ? $"{r.First}" : $"{r.First}-{r.Last}"))));
        }

        private static SortedSet<(int Kind, int Index)> Read(string text)
        {
            var inputs = new SortedSet<(int Kind, int Index)>();
            foreach (string part in (text ?? string.Empty).Split(';'))
            {
                int space = part.IndexOf(' ');
                int kind = space < 0 ? -1 : Array.IndexOf(Kinds, part[..space]);
                if (kind < 0) continue;
                foreach (string range in part[(space + 1)..].Split(','))
                {
                    string[] ends = range.Split('-');
                    if (!int.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out int first)
                        || !int.TryParse(ends[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int last)) continue;
                    for (int i = first; i <= last && i < CustomInputState.MaxButtons; i++) inputs.Add((kind, i));
                }
            }
            return inputs;
        }
    }
}
