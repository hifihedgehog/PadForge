using System.Runtime.InteropServices;
using System.Windows;
using PadForge.Common.Crosshairs;
using PadForge.Common.Input.OnScreenKeyboard;

namespace PadForge.Services.RemotePlay
{
    /// <summary>What Windows says of the desktop that the mouse and the keyboard
    /// of a watching device act on. A test has one of its own.</summary>
    internal class RemotePlayDesktop
    {
        /// <summary>Where a display is, by its Windows name.</summary>
        internal virtual Int32Rect BoundsOf(string display) => DisplayBounds.Of(display);

        /// <summary>The rectangle around all displays.</summary>
        internal virtual Int32Rect Whole => new(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
            GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));

        /// <summary>Whether the user has swapped the left and the right button,
        /// as for a mouse in the left hand.</summary>
        internal virtual bool ButtonsSwapped => GetSystemMetrics(SM_SWAPBUTTON) != 0;

        /// <summary>Whether this PC shows its pointer, and where that is on the
        /// desktop. Windows does not tell while a security prompt has the
        /// display.</summary>
        internal virtual (bool Shown, (int X, int Y)? At) Pointer
        {
            get
            {
                var now = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
                return GetCursorInfo(ref now) ? (IsShown(now.Flags, now.Shape, GetSystemMetrics(SM_MOUSEPRESENT) != 0), (now.X, now.Y)) : (true, null);
            }
        }

        /// <summary>False when a program has hidden the pointer, which it does by
        /// a count or, as many games do, by taking its shape away. After a touch,
        /// and on a PC without a mouse, Windows draws none, and no program has
        /// hidden it.</summary>
        internal static bool IsShown(int flags, nint shape, bool hasMouse)
        {
            const int Showing = 1, Suppressed = 2;
            return !hasMouse || (flags & Suppressed) != 0 || (flags & Showing) != 0 && shape != 0;
        }

        /// <summary>The virtual key a character is on in the layout of the window
        /// in front, with the keys it needs beside that one in the high byte: 1
        /// Shift, 2 Ctrl, 4 Alt. -1 for a character that is on none.</summary>
        internal virtual short KeyOf(char character) => VkKeyScanExW(character, OskWindowsKeyboard.ForegroundLayout());

        /// <summary>The virtual key that layout has at a place, given as a scan
        /// code with 0xE000 for the E0 flag. 0 for none.</summary>
        internal virtual ushort KeyAt(ushort place) => OskWindowsOutput.VirtualKeyOf(place, OskWindowsKeyboard.ForegroundLayout());

        private const int SM_MOUSEPRESENT = 19, SM_SWAPBUTTON = 23, SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

        [StructLayout(LayoutKind.Sequential)]
        internal struct CursorInfo { public int Size, Flags; public nint Shape; public int X, Y; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorInfo(ref CursorInfo info);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        private static extern short VkKeyScanExW(char character, nint layout);
    }
}
