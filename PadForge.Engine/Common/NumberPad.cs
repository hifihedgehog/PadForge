using System;

namespace PadForge.Engine.Common
{
    /// <summary>
    /// The number pad while Num Lock is on and Shift is held. A key of it is an
    /// arrow then, and Windows lets go of Shift before it, so that programs get
    /// the arrow alone, and presses Shift again afterwards. So Shift comes up
    /// while the user holds it. The hook sees this and so does Raw Input. A
    /// mapping names the key that the user pressed.
    ///
    /// <para>AutoHotkey tells the made-up Shift by its scan code too (hook.cpp,
    /// SC_FAKE_LSHIFT and SC_FAKE_RSHIFT), and pairs the digits and the arrows by
    /// their scan codes (keyboard_mouse.h, SC_NUMPADDEL to SC_NUMPAD9). The order
    /// of the events was measured on Windows 11, for the hook and for Raw
    /// Input.</para>
    /// </summary>
    internal static class NumberPad
    {
        /// <summary>In the scan code that a hook sees of a Shift that Windows let
        /// go of or pressed again.</summary>
        internal const uint MadeUp = 0x200;

        // By scan code, from the 7 to the decimal key. Minus and Plus lie
        // between, and Shift changes neither.
        private const int First = 0x47;
        private static ReadOnlySpan<byte> Digits => [0x67, 0x68, 0x69, 0, 0x64, 0x65, 0x66, 0, 0x61, 0x62, 0x63, 0x60, 0x6E];
        private static ReadOnlySpan<byte> Arrows => [0x24, 0x26, 0x21, 0, 0x25, 0x0C, 0x27, 0, 0x23, 0x28, 0x22, 0x2D, 0x2E];

        /// <summary>Whether a key by that scan code is one of them.</summary>
        internal static bool Has(int makeCode, bool e0)
            => !e0 && (uint)(makeCode - First) < (uint)Digits.Length && Digits[makeCode - First] != 0;

        /// <summary>The digit of such a key, whichever of the two Windows calls
        /// it. 0 for every other key.</summary>
        internal static int DigitOf(int vk, int makeCode, bool e0)
        {
            int at = makeCode - First;
            return Has(makeCode, e0) && (vk == Digits[at] || vk == Arrows[at]) ? Digits[at] : 0;
        }

        /// <summary>The index (<see cref="RawInputListener.KeyIndex"/>) of a key
        /// that goes down. While Windows has let go of Shift, one of these is the
        /// digit.</summary>
        internal static int NameOf(int vk, int makeCode, bool e0, bool isShiftLetGo)
            => isShiftLetGo && DigitOf(vk, makeCode, e0) is not 0 and int digit ? digit : RawInputListener.KeyIndex(vk, makeCode, e0);
    }
}
