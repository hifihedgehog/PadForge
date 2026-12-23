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

        /// <summary>The virtual key a character is on in the layout of the window
        /// in front, with the keys it needs beside that one in the high byte: 1
        /// Shift, 2 Ctrl, 4 Alt. -1 for a character that is on none.</summary>
        internal virtual short KeyOf(char character) => VkKeyScanExW(character, OskWindowsKeyboard.ForegroundLayout());

        /// <summary>The virtual key that layout has at a place, given as a scan
        /// code with 0xE000 for the E0 flag. 0 for none.</summary>
        internal virtual ushort KeyAt(ushort place) => OskWindowsOutput.VirtualKeyOf(place, OskWindowsKeyboard.ForegroundLayout());

        private const int SM_SWAPBUTTON = 23, SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        private static extern short VkKeyScanExW(char character, nint layout);
    }
}
