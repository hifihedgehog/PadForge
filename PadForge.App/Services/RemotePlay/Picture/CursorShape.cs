using System.Runtime.InteropServices;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>
    /// The pointer's shape from its handle, in the form Desktop Duplication
    /// calls masked color or color. libwebrtc reads the two bitmaps the same way
    /// (modules/desktop_capture/win/cursor.cc) and paints what would invert the
    /// screen black. Here it inverts.
    /// </summary>
    internal static unsafe class CursorShape
    {
        /// <summary>DXGI_OUTDUPL_POINTER_SHAPE_TYPE: four bytes a pixel with
        /// alpha 0 for a color that covers and 255 for one that is XOR with the
        /// screen, or with an alpha of its own.</summary>
        public const int Masked = 4, Color = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo { public int IsIcon, HotX, HotY; public nint Mask, Color; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Bitmap { public int Type, Width, Height, Stride; public ushort Planes, Bits; public nint Data; }

        /// <summary>The shape, or null when the handle has none any
        /// more.</summary>
        public static (int Type, int Width, int Height, int HotX, int HotY, byte[] Pixels)? Read(nint cursor)
        {
            if (!GetIconInfo(cursor, out var info)) return null;
            nint dc = GetDC(0);
            try
            {
                Bitmap size;
                if (GetObjectW(info.Mask, sizeof(Bitmap), &size) == 0) return null;
                int width = size.Width, height = size.Height, count = width * height;
                uint[] mask = Pixels(dc, info.Mask, width, height), color;
                if (mask == null) return null;
                bool hasAlpha = false;
                if (info.Color != 0)
                {
                    color = Pixels(dc, info.Color, width, height);
                    if (color == null) return null;
                    foreach (uint v in color) hasAlpha |= v >> 24 != 0;
                }
                else
                {
                    // Black and white: the mask, and below it the colors.
                    height /= 2;
                    count /= 2;
                    color = mask[count..];
                }
                if (!hasAlpha)
                    for (int i = 0; i < count; i++) color[i] = color[i] & 0xFFFFFF | ((mask[i] & 0xFFFFFF) != 0 ? 0xFF000000 : 0);
                return (hasAlpha ? Color : Masked, width, height, info.HotX, info.HotY, MemoryMarshal.AsBytes(color.AsSpan(0, count)).ToArray());
            }
            finally
            {
                ReleaseDC(0, dc);
                DeleteObject(info.Mask);
                if (info.Color != 0) DeleteObject(info.Color);
            }
        }

        /// <summary>A bitmap from the top down, four bytes a pixel.</summary>
        private static uint[] Pixels(nint dc, nint bitmap, int width, int height)
        {
            uint[] pixels = new uint[width * height];
            int* header = stackalloc int[10] { 40, width, -height, 32 << 16 | 1, 0, 0, 0, 0, 0, 0 }; // BITMAPINFOHEADER
            fixed (uint* p = pixels) return GetDIBits(dc, bitmap, 0, (uint)height, p, header, 0) == height ? pixels : null;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetIconInfo(nint icon, out IconInfo info);

        [DllImport("user32.dll")]
        private static extern nint GetDC(nint window);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(nint window, nint dc);

        [DllImport("gdi32.dll")]
        private static extern int GetObjectW(nint handle, int size, void* data);

        [DllImport("gdi32.dll")]
        private static extern int GetDIBits(nint dc, nint bitmap, uint first, uint lines, void* bits, void* info, uint usage);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(nint handle);
    }
}
