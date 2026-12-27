using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PadForge.Engine
{
    /// <summary>
    /// The inputs a device sends that neither SDL's gamepad mapping nor
    /// PadForge's own raw numbers carry when it is read as a gamepad. That read
    /// takes the gamepad's controls, the raw buttons from 22 up and the raw
    /// axes from 6 up. The lowest keys of a Rock Band 3 keyboard, a guitar's
    /// frets, a tablet's pen and a light gun's trigger lie below those numbers,
    /// and SDL's mappings leave them out, because a gamepad has no such
    /// control.
    ///
    /// <para>They read at <see cref="ButtonsPosition"/> and
    /// <see cref="AxesPosition"/> plus their raw number. On the raw number
    /// itself they would stand on a gamepad's own controls. No automatic
    /// mapping reads these positions.</para>
    ///
    /// <para>The devices are named one by one. Many pads leave out the on/off
    /// twin of an analog trigger, and a recording of the trigger would take the
    /// twin.</para>
    /// </summary>
    public sealed class UnmappedRawInputs
    {
        /// <summary>Raw button n reads at this position plus n: past the 39 raw
        /// buttons of the keyboard and a Wii Remote's own buttons, and before
        /// the voice phrases.</summary>
        public const int ButtonsPosition = 100;

        /// <summary>Raw axis n reads at this position plus n: past the 15 raw
        /// axes of the guitar, and the six end where
        /// <see cref="CustomInputState.Axis"/> does.</summary>
        public const int AxesPosition = 18;

        /// <summary>The raw buttons, ascending.</summary>
        public int[] Buttons { get; }

        /// <summary>The raw axes, ascending.</summary>
        public int[] Axes { get; }

        private UnmappedRawInputs(int[] buttons, int[] axes) => (Buttons, Axes) = (buttons, axes);

        /// <summary>The device's inputs of this kind, or null for a device that
        /// has none.</summary>
        /// <param name="sdlGuid">SDL's GUID. Its byte 14 is the letter of the
        /// driver that reads the device, and byte 15 the driver's word for the
        /// kind of device.</param>
        /// <param name="mapping">The gamepad mapping in force. An input it
        /// names reads through the gamepad alone.</param>
        public static UnmappedRawInputs For(ushort vid, ushort pid, string sdlGuid, int rawButtons, int rawAxes, string mapping)
        {
            var (buttons, axes) = Table(vid, pid, GuidByte(sdlGuid, 14), GuidByte(sdlGuid, 15), rawButtons, rawAxes);
            if (buttons == null) return null;
            var named = (mapping ?? string.Empty).Split(',')
                .Select(s => s[(s.IndexOf(':') + 1)..].TrimStart('+', '-').TrimEnd('~')).ToHashSet();
            buttons = buttons.Where(i => i < rawButtons && !named.Contains("b" + i)).ToArray();
            axes = axes.Where(i => i < rawAxes && !named.Contains("a" + i)).ToArray();
            return buttons.Length + axes.Length > 0 ? new UnmappedRawInputs(buttons, axes) : null;
        }

        /// <summary>The raw buttons and axes by device, from the layouts in
        /// SDL_rb3pro_proto.h, SDL_hidapi_ps3ext_proto.h,
        /// SDL_hidapi_konami_p3io_proto.h, SDL_hidapi_xid_proto.h and
        /// SDL_hidapi_usio_proto.h. Inputs that a driver declares and never
        /// sets are not listed.</summary>
        private static (int[] Buttons, int[] Axes) Table(ushort vid, ushort pid, int driver, int kind, int rawButtons, int rawAxes)
            => (driver, vid, pid) switch
            {
                // Rock Band 3 keyboard: overdrive, the pedal and the keys C1 to
                // G#1. How hard five keys are hit, and the analog pedal.
                ('h', 0x12BA, 0x2330 or 0x2338) or ('h', 0x1BAD, 0x3330 or 0x3338) => (Span(11, 21), Span(0, 5)),
                ('x', _, _) when kind == 0x0F => (Span(11, 21), Span(0, 5)),
                // Rock Band 3 Pro guitar: solo, the pedal, the five fret
                // colors, the pedal's plug. The fret of each string.
                ('h', 0x12BA, 0x2430 or 0x2438 or 0x2530 or 0x2538)
                    or ('h', 0x1BAD, 0x3430 or 0x3438 or 0x3530 or 0x3538) => (Span(11, 18), Span(0, 5)),
                ('x', _, _) when kind == 0x19 => (Span(11, 18), Span(0, 5)),
                // uDraw GameTablet for PS3: the pen down, one finger, two
                // fingers. Where, how hard and how far apart.
                ('h', 0x20D6, 0xCB17) => (Span(11, 13), Span(0, 3)),
                // Top Shot Elite: the trigger, reload and which LEDs it sees.
                // The left LED's place. The right one's is raw axes 6 and 7.
                ('h', 0x12BA, 0x04A0) => (Span(11, 14), Span(4, 5)),
                // Top Shot Fearmaster: the trigger, which LEDs it sees and a
                // hand on the heart sensor. The places of both LEDs.
                ('h', 0x12BA, 0x04A1) => (new[] { 11, 13, 14, 15 }, Span(2, 5)),
                // Tony Hawk RIDE and SHRED: four infrared sensors and the
                // accelerometers of nose and tail.
                ('h', 0x12BA, 0x0400) or ('h', 0x1430, 0x0100) => (Array.Empty<int>(), Span(0, 5)),
                // A DDR cabinet's board: Test, Service and Coin.
                ('h', 0x1CCF, 0x8008) => (Span(9, 11), Array.Empty<int>()),
                // An original Xbox light gun, known by its kind and its counts:
                // light visible.
                ('h', _, _) when kind == 0x50 && rawButtons == 12 && rawAxes == 12 => (Span(11, 11), Array.Empty<int>()),
                // A Tekken cabinet's board: Test, Service and Coin.
                ('h', 0x0B9A, 0x0900 or 0x0910) when kind == 0x02 => (Span(6, 8), Array.Empty<int>()),
                _ => default,
            };

        private static int[] Span(int first, int last) => Enumerable.Range(first, last - first + 1).ToArray();

        private static int GuidByte(string guid, int index)
            => guid is { Length: 32 } && byte.TryParse(guid.AsSpan(index * 2, 2), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out byte value) ? value : -1;

        /// <summary>SDL's read of a raw axis. A test sets its own.</summary>
        internal static Func<IntPtr, int, short> RawAxisReader = SDL3.SDL.SDL_GetJoystickAxis;

        /// <summary>Reads the axes into their positions, SDL's signed range as
        /// 0..65535, the sticks' convention.</summary>
        internal void ReadAxes(IntPtr joystick, CustomInputState state)
        {
            foreach (int raw in Axes)
                state.Axis[AxesPosition + raw] = (ushort)(RawAxisReader(joystick, raw) - short.MinValue);
        }

        /// <summary>Fills the positions in a state of Force Raw Joystick Mode,
        /// where every raw number is read already, so a row on one of them
        /// reads in that mode too.</summary>
        internal void CopyFromRaw(CustomInputState state)
        {
            foreach (int raw in Buttons) state.Buttons[ButtonsPosition + raw] = state.Buttons[raw];
            foreach (int raw in Axes) state.Axis[AxesPosition + raw] = state.Axis[raw];
        }
    }
}
