using System;
using System.Collections.Generic;

namespace PadForge.Engine
{
    /// <summary>
    /// The Touch Controller's axes, buttons and hat (#599), by their
    /// canonical slot numbers in SDL's gamepad layout (axes 0 Left X to 5
    /// Right Trigger, buttons as <see cref="CustomInputState"/> numbers them,
    /// one hat): the part of <see cref="TouchControllerSurface"/> a pad's
    /// sticks, triggers, buttons and D-pad provide. The device lists exactly
    /// what the showing pad's controls provide, so the picker offers only
    /// inputs the pad can send and the Devices page draws the pad that
    /// exists. Button 16, the touchpad's click, is the touch area's, so it is
    /// never on this list. Immutable: a change makes a new surface.
    /// </summary>
    public sealed class GamepadSurface
    {
        /// <summary>The gamepad layout's six axes.</summary>
        public const int AxisSlots = 6;

        /// <summary>The standard XInput-shaped buttons, A to Guide.</summary>
        public const int StandardButtons = 11;

        /// <summary>The touchpad click's slot.</summary>
        public const int TouchpadClick = 16;

        /// <summary>The last of the gamepad layout's extended buttons, Misc
        /// 6: as far as the device's slot range reaches
        /// (<see cref="ExtendedMax"/>, TouchControllerDevice.NumButtons).</summary>
        public const int LastExtendedButton = 21;

        internal static readonly Guid[] AxisGuids =
        {
            ObjectGuid.XAxis,  ObjectGuid.YAxis,  ObjectGuid.ZAxis,
            ObjectGuid.RxAxis, ObjectGuid.RyAxis, ObjectGuid.RzAxis
        };

        internal static readonly string[] AxisNames =
            { "Left X", "Left Y", "Left Trigger", "Right X", "Right Y", "Right Trigger" };

        internal static readonly string[] ButtonNames =
            { "A", "B", "X", "Y", "Left Shoulder", "Right Shoulder", "Back", "Start", "Left Stick Button", "Right Stick Button", "Guide" };

        /// <summary>No axes, no buttons and no hat.</summary>
        public static readonly GamepadSurface Empty = new(Array.Empty<int>(), Array.Empty<int>(), false);

        private GamepadSurface(int[] axes, int[] buttons, bool hasPov)
        {
            Axes = axes;
            Buttons = buttons;
            HasPov = hasPov;
        }

        /// <summary>The surface of those axes, buttons and hat: axes inside
        /// the six slots, buttons inside the state's range and not the
        /// touchpad click, each once and in order.</summary>
        public static GamepadSurface Of(IEnumerable<int> axes, IEnumerable<int> buttons, bool hasPov)
        {
            var a = new SortedSet<int>();
            if (axes != null)
                foreach (int x in axes) if (x >= 0 && x < AxisSlots) a.Add(x);
            var b = new SortedSet<int>();
            if (buttons != null)
                foreach (int x in buttons) if (x >= 0 && x < CustomInputState.MaxButtons && x != TouchpadClick) b.Add(x);
            var axisList = new int[a.Count];
            a.CopyTo(axisList);
            var buttonList = new int[b.Count];
            b.CopyTo(buttonList);
            return new GamepadSurface(axisList, buttonList, hasPov);
        }

        /// <summary>The axes, in order. Empty when the pad has none, which
        /// is a claim of none (ISdlInputDevice.SupportedAxisIndices).</summary>
        public int[] Axes { get; }

        /// <summary>The buttons, in order, without the touchpad click.</summary>
        public int[] Buttons { get; }

        /// <summary>Whether the pad has a D-pad, its one hat.</summary>
        public bool HasPov { get; }

        public bool HasAxis(int axis) => Array.BinarySearch(Axes, axis) >= 0;

        public bool HasButton(int button) => Array.BinarySearch(Buttons, button) >= 0;

        /// <summary>The buttons the Devices page shows, in order: the
        /// surface's, and the touchpad click when the pad has a touchpad.</summary>
        public int[] ButtonIndices(bool touchpad)
        {
            var list = new List<int>(Buttons.Length + 1);
            list.AddRange(Buttons);
            if (touchpad) list.Add(TouchpadClick);
            list.Sort();
            return list.ToArray();
        }

        /// <summary>The highest extended button (11 to
        /// <see cref="LastExtendedButton"/>, the touchpad click aside) on the
        /// surface, or -1: what the pad's slot range reaches past the
        /// standard eleven.</summary>
        public int ExtendedMax
        {
            get
            {
                int max = -1;
                foreach (int b in Buttons)
                    if (b > StandardButtons - 1 && b <= LastExtendedButton && b != TouchpadClick && b > max) max = b;
                return max;
            }
        }

        /// <summary>Each axis, button and the hat as a mapping source, named
        /// as the gamepad layout names them. The touchpad's fingers and click
        /// are not here: the mapping picker lists a touchpad's own sources
        /// once, from its touchpad.</summary>
        public DeviceObjectItem[] Objects()
        {
            var items = new DeviceObjectItem[Axes.Length + Buttons.Length + (HasPov ? 1 : 0)];
            int i = 0;
            foreach (int a in Axes)
                items[i++] = new DeviceObjectItem
                {
                    InputIndex = a,
                    ObjectTypeGuid = AxisGuids[a],
                    Name = AxisNames[a],
                    ObjectType = DeviceObjectTypeFlags.AbsoluteAxis,
                    Offset = a * 4
                };
            foreach (int b in Buttons)
                items[i++] = new DeviceObjectItem
                {
                    InputIndex = b,
                    ObjectTypeGuid = ObjectGuid.Button,
                    Name = b < StandardButtons ? ButtonNames[b] : GamepadObjectNames.Button(b),
                    ObjectType = DeviceObjectTypeFlags.PushButton,
                    Offset = (AxisSlots + b) * 4
                };
            if (HasPov)
                items[i] = new DeviceObjectItem
                {
                    InputIndex = 0,
                    ObjectTypeGuid = ObjectGuid.PovController,
                    Name = "D-Pad",
                    ObjectType = DeviceObjectTypeFlags.PointOfViewController,
                    Offset = (AxisSlots + StandardButtons) * 4
                };
            return items;
        }

        /// <summary>Whether two surfaces have the same axes, buttons and hat.</summary>
        public bool SameAs(GamepadSurface other)
            => other != null && HasPov == other.HasPov
               && Axes.AsSpan().SequenceEqual(other.Axes) && Buttons.AsSpan().SequenceEqual(other.Buttons);
    }
}
