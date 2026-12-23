using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// The place of another PC's picture in PadForge's window. It is a window of
    /// its own, which the picture's thread draws into, so WPF has nothing to do
    /// for a picture. It is disabled, so Windows gives the mouse to the window
    /// around it (Chromium's ui/gl/child_window_win.cc does the same).
    /// </summary>
    internal sealed unsafe class WatchHost : HwndHost
    {
        private const string Class = "PadForgeRemotePlayPicture";

        private readonly Action _changed;
        private long _size;
        private nint _window;
        private int _changes;

        /// <param name="changed">Called on the interface's thread after each
        /// change of what is read here.</param>
        public WatchHost(Action changed)
        {
            _changed = changed;
            IsEnabled = Focusable = false;
            // WPF gives a hidden window no size. The first picture is drawn before the window is shown, and at its size.
            SizeChanged += (_, _) =>
            {
                const uint SameOrder = 4, NoActivation = 0x10;
                if (!IsVisible) SetWindowPos(Handle, 0, 0, 0, 0, 0, SameOrder | NoActivation); // WPF puts its own numbers in
            };
        }

        /// <summary>0 while there is none.</summary>
        public nint Window => Volatile.Read(ref _window);

        /// <summary>The window's size in pixels.</summary>
        public (int Width, int Height) Size
        {
            get
            {
                long size = Volatile.Read(ref _size);
                return ((int)(size >> 16), (int)(size & 0xFFFF));
            }
        }

        /// <summary>Another number after each <see cref="Again"/>.</summary>
        public int Changes => Volatile.Read(ref _changes);

        protected override HandleRef BuildWindowCore(HandleRef parent)
        {
            const uint Child = 0x40000000, Disabled = 0x08000000, ClipsSiblings = 0x04000000, ClipsChildren = 0x02000000;
            const int BlackBrush = 4, ExtendedStyle = -20;
            nint program = GetModuleHandleW(0), window;
            fixed (char* name = Class)
            {
                var shape = new WindowClass
                {
                    Size = sizeof(WindowClass), Procedure = NativeLibrary.GetExport(GetModuleHandleW("user32.dll"), "DefWindowProcW"),
                    Program = program, Background = GetStockObject(BlackBrush), Name = name,
                };
                RegisterClassExW(&shape); // it stays, and the next time Windows says that it is there
                window = CreateWindowExW(0, name, null, Child | Disabled | ClipsSiblings | ClipsChildren, 0, 0, 0, 0, parent.Handle, 0, program, 0);
            }
            if (window == 0) throw new Win32Exception();
            // A window from right to left, as in Arabic, hands that on. A picture has no such side.
            SetWindowLongPtrW(window, ExtendedStyle, 0);
            Volatile.Write(ref _window, window);
            _changed();
            return new HandleRef(this, window);
        }

        protected override nint WndProc(nint window, int message, nint wide, nint low, ref bool handled)
        {
            const int NewSize = 0x0005, Shown = 0x0018, Gone = 0x0082; // WM_SIZE, WM_SHOWWINDOW, WM_NCDESTROY
            switch (message)
            {
                case NewSize:
                    Volatile.Write(ref _size, (low & 0xFFFF) << 16 | low >> 16 & 0xFFFF);
                    Again();
                    break;
                case Shown when wide != 0: Again(); break;
                case Gone: Lost(); break;
            }
            return base.WndProc(window, message, wide, low, ref handled);
        }

        /// <summary>The picture has to be drawn again: the window has another
        /// size, or it was hidden, or the user wants the picture another
        /// way.</summary>
        public void Again()
        {
            Interlocked.Increment(ref _changes);
            _changed();
        }

        private void Lost()
        {
            Volatile.Write(ref _window, 0);
            _changed();
        }

        protected override void DestroyWindowCore(HandleRef window)
        {
            Lost();
            DestroyWindow(window.Handle);
        }

        /// <summary>WNDCLASSEXW.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct WindowClass
        {
            public int Size;
            public uint Style;
            public nint Procedure;
            public int ClassExtra, WindowExtra;
            public nint Program, Icon, Cursor, Background;
            public char* Menu, Name;
            public nint SmallIcon;
        }

        [DllImport("user32.dll")]
        private static extern ushort RegisterClassExW(WindowClass* shape);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern nint CreateWindowExW(uint extended, char* name, char* title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint program, nint parameter);

        [DllImport("user32.dll")]
        private static extern nint SetWindowLongPtrW(nint window, int what, nint value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(nint window, nint behind, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(nint window);

        [DllImport("gdi32.dll")]
        private static extern nint GetStockObject(int which);

        [DllImport("kernel32.dll")]
        private static extern nint GetModuleHandleW(nint name);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern nint GetModuleHandleW(string name);
    }
}
