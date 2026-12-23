using System;

namespace PadForge.Engine.Common
{
    /// <summary>
    /// The part a keyboard or mouse has in "All Keyboards (Merged)" or "All
    /// Mice (Merged)" when PadForge reads it without Raw Input: one taken with
    /// Use Only in PadForge, a TouchSense mouse on WinUSB, or a touchpad read
    /// alone. The merged rows add up Raw Input's records and such a device
    /// sends none, so taking a mouse from Windows also took it from every
    /// mapping on the merged row, which are the only mappings a reWASD import
    /// makes for a keyboard and a mouse.
    ///
    /// <para>The device's row joins when the device pass registers it and
    /// leaves when its reader stops. What a member holds is kept here, apart
    /// from the Raw Input states a stop of the listener or a pause of the
    /// mice clears.</para>
    /// </summary>
    public sealed class MergedInput
    {
        private static readonly object s_sync = new();

        // The members' held keys and buttons, each array replaced whole by a
        // join or a leave, so a read of the merged row takes no lock.
        private static volatile bool[][] s_keyboards = Array.Empty<bool[]>();
        private static volatile bool[][] s_mice = Array.Empty<bool[]>();

        private readonly bool[] _held;
        private readonly bool _mouse;
        private volatile bool _joined;

        private MergedInput(bool[] held, bool mouse)
        {
            _held = held;
            _mouse = mouse;
        }

        /// <summary>A keyboard, by the array its row keeps its keys in,
        /// numbered as every keyboard row's buttons are.</summary>
        public static MergedInput Keyboard(bool[] keys) => new(keys, mouse: false);

        /// <summary>A mouse, which hands over each of its reports
        /// (<see cref="Report"/>).</summary>
        public static MergedInput Mouse() => new(new bool[5], mouse: true);

        public void Join() => Set(true);

        public void Leave() => Set(false);

        private void Set(bool joined)
        {
            lock (s_sync)
            {
                if (_joined == joined) return;
                _joined = joined;
                if (_mouse) s_mice = Changed(s_mice);
                else s_keyboards = Changed(s_keyboards);
            }

            bool[][] Changed(bool[][] members)
                => joined ? [.. members, _held] : Array.FindAll(members, held => held != _held);
        }

        /// <summary>One report of a mouse: what it moved, its two wheels in
        /// Windows' units (120 to a notch, up and right positive) and the
        /// buttons down, bit n - 1 for HID button n. Nothing until the mouse
        /// has joined.</summary>
        public void Report(int dx, int dy, int wheel, int wheelH, int buttons)
        {
            if (!_joined) return;
            RawInputListener.AddMergedMotion(dx, dy, wheel, wheelH);
            // A mouse row's order is left, middle, right, then the side
            // buttons.
            _held[0] = (buttons & 0x01) != 0;
            _held[1] = (buttons & 0x04) != 0;
            _held[2] = (buttons & 0x02) != 0;
            _held[3] = (buttons & 0x08) != 0;
            _held[4] = (buttons & 0x10) != 0;
        }

        /// <summary>Sets what the joined keyboards hold.</summary>
        internal static void AddKeys(bool[] dest, int count) => Add(s_keyboards, dest, count);

        /// <summary>Sets what the joined mice hold.</summary>
        internal static void AddButtons(bool[] dest, int count) => Add(s_mice, dest, count);

        private static void Add(bool[][] members, bool[] dest, int count)
        {
            foreach (var held in members)
                for (int i = 0; i < count; i++)
                    if (held[i]) dest[i] = true;
        }
    }
}
