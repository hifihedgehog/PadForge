using System;
using System.Runtime.InteropServices;

namespace PadForge.Services.TouchController
{
    /// <summary>
    /// The Win32 calls and values the Touch Controller's windows use (#599).
    /// Each value is the one Microsoft's page for the call or message
    /// states, named after the header's constant: winuser.h for the window,
    /// pointer and layered-window calls, tpcshrd.h for the tablet flags
    /// (WM_TABLET_QUERYSYSTEMGESTURESTATUS), shellapi.h for
    /// SHQueryUserNotificationState. The windows are made as the
    /// magnifier's are (MagnifierNative), on their own thread.
    /// </summary>
    internal static class OverlayNative
    {
        // ── Window styles (Extended Window Styles) ──
        internal const int WS_POPUP = unchecked((int)0x80000000);
        internal const int WS_EX_TOPMOST = 0x00000008;
        internal const int WS_EX_TOOLWINDOW = 0x00000080;
        internal const int WS_EX_LAYERED = 0x00080000;
        internal const int WS_EX_NOACTIVATE = 0x08000000;

        // ── Messages ──
        internal const uint WM_TIMER = 0x0113;
        internal const uint WM_DISPLAYCHANGE = 0x007E;
        internal const uint WM_MOUSEACTIVATE = 0x0021;
        internal const uint WM_MOUSEMOVE = 0x0200;
        internal const uint WM_LBUTTONDOWN = 0x0201;
        internal const uint WM_LBUTTONUP = 0x0202;
        internal const uint WM_CAPTURECHANGED = 0x0215;
        internal const uint WM_DPICHANGED = 0x02E0;
        internal const uint WM_POINTERUPDATE = 0x0245;
        internal const uint WM_POINTERDOWN = 0x0246;
        internal const uint WM_POINTERUP = 0x0247;
        internal const uint WM_POINTERENTER = 0x0249;
        internal const uint WM_POINTERLEAVE = 0x024A;
        internal const uint WM_POINTERACTIVATE = 0x024B;
        internal const uint WM_POINTERCAPTURECHANGED = 0x024C;
        internal const uint WM_POINTERWHEEL = 0x024E;
        internal const uint WM_POINTERHWHEEL = 0x024F;
        internal const uint WM_TABLET_QUERYSYSTEMGESTURESTATUS = 0x02C0 + 12;
        internal const uint WM_APP = 0x8000;

        internal const int MA_NOACTIVATE = 3;
        internal const int PA_NOACTIVATE = 3;

        // ── Pointer flags (Pointer Flags) ──
        internal const uint POINTER_FLAG_CONFIDENCE = 0x00004000;
        internal const uint POINTER_FLAG_CANCELED = 0x00008000;

        /// <summary>The tablet flags a window answers with, the ones WPF's
        /// HwndStylusInputProvider answers for an element with press and hold,
        /// tap feedback, touch feedback and flicks turned off.</summary>
        internal const int TabletFlags = 0x00000001 /* TABLET_DISABLE_PRESSANDHOLD */
                                         | 0x00000008 /* TABLET_DISABLE_PENTAPFEEDBACK */
                                         | 0x00000200 /* TABLET_DISABLE_TOUCHUIFORCEOFF */
                                         | 0x00010000 /* TABLET_DISABLE_FLICKS */;

        /// <summary>The window property that carries the same flags for the
        /// whole window (the page's SetTabletpenserviceProperties sample).</summary>
        internal const string TabletPenServiceProperty = "MicrosoftTabletPenServiceProperty";

        // ── FEEDBACK_TYPE, the touch kinds and the press and tap gesture ──
        internal static readonly int[] TouchFeedbackKinds =
        {
            1 /* FEEDBACK_TOUCH_CONTACTVISUALIZATION */, 7 /* FEEDBACK_TOUCH_TAP */, 8 /* FEEDBACK_TOUCH_DOUBLETAP */,
            9 /* FEEDBACK_TOUCH_PRESSANDHOLD */, 10 /* FEEDBACK_TOUCH_RIGHTTAP */, 11 /* FEEDBACK_GESTURE_PRESSANDTAP */,
        };

        // ── Show and place ──
        internal const int SW_SHOWNOACTIVATE = 4;
        internal const uint SWP_NOSIZE = 0x0001;
        internal const uint SWP_NOMOVE = 0x0002;
        internal const uint SWP_NOACTIVATE = 0x0010;
        internal static readonly IntPtr HWND_TOPMOST = new(-1);

        // ── Layered windows ──
        internal const uint ULW_ALPHA = 0x00000002;
        internal const byte AC_SRC_OVER = 0x00;
        internal const byte AC_SRC_ALPHA = 0x01;

        // ── SetWindowDisplayAffinity ──
        internal const uint WDA_NONE = 0x00000000;
        internal const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

        // ── QUERY_USER_NOTIFICATION_STATE ──
        internal const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

        /// <summary>The mark Windows puts in a mouse message's extra
        /// information when a touch or a pen made it (MI_WP_SIGNATURE, with
        /// its mask, from "System Events and Mouse Messages").</summary>
        internal const uint MI_WP_SIGNATURE = 0xFF515700;
        internal const uint SIGNATURE_MASK = 0xFFFFFF00;

        internal const uint MONITOR_DEFAULTTONEAREST = 2;

        // ── The frame timer (CreateWaitableTimerExW, SetWaitableTimerEx,
        // MsgWaitForMultipleObjectsEx, PeekMessageW) ──
        internal const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        internal const uint SYNCHRONIZE = 0x00100000;
        internal const uint TIMER_MODIFY_STATE = 0x0002;
        internal const uint INFINITE = 0xFFFFFFFF;
        internal const uint QS_ALLINPUT = 0x04FF;
        internal const uint MWMO_INPUTAVAILABLE = 0x0004;
        internal const uint WAIT_OBJECT_0 = 0;
        internal const uint PM_REMOVE = 0x0001;
        internal const uint WM_QUIT = 0x0012;

        /// <summary>EnumDisplaySettings' mode for the settings in force.</summary>
        internal const int ENUM_CURRENT_SETTINGS = -1;

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct SIZE { public int Cx, Cy; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT { public int Left, Top, Right, Bottom; }

        /// <summary>winuser.h POINTER_INFO, member by member.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct POINTER_INFO
        {
            public uint pointerType;
            public uint pointerId;
            public uint frameId;
            public uint pointerFlags;
            public IntPtr sourceDevice;
            public IntPtr hwndTarget;
            public POINT ptPixelLocation;
            public POINT ptHimetricLocation;
            public POINT ptPixelLocationRaw;
            public POINT ptHimetricLocationRaw;
            public uint dwTime;
            public uint historyCount;
            public int InputData;
            public uint dwKeyStates;
            public ulong PerformanceCount;
            public int ButtonChangeType;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        /// <summary>winuser.h UPDATELAYEREDWINDOWINFO.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct UPDATELAYEREDWINDOWINFO
        {
            public int cbSize;
            public IntPtr hdcDst;
            public IntPtr pptDst;
            public IntPtr psize;
            public IntPtr hdcSrc;
            public IntPtr pptSrc;
            public uint crKey;
            public IntPtr pblend;
            public uint dwFlags;
            public IntPtr prcDirty;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
            public uint lPrivate;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct WNDCLASSEX
        {
            public int cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        /// <summary>wingdi.h DEVMODEW, its display members in the union.</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public ushort dmSpecVersion;
            public ushort dmDriverVersion;
            public ushort dmSize;
            public ushort dmDriverExtra;
            public uint dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public uint dmDisplayOrientation;
            public uint dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel;
            public uint dmPelsWidth;
            public uint dmPelsHeight;
            public uint dmDisplayFlags;
            public uint dmDisplayFrequency;
            public uint dmICMMethod;
            public uint dmICMIntent;
            public uint dmMediaType;
            public uint dmDitherType;
            public uint dmReserved1;
            public uint dmReserved2;
            public uint dmPanningWidth;
            public uint dmPanningHeight;
        }

        internal delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern ushort RegisterClassEx(ref WNDCLASSEX wc);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);

        [DllImport("user32.dll")]
        internal static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[] handles, uint milliseconds, uint wakeMask, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string name, uint flags, uint access);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWaitableTimerEx(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg, IntPtr wakeContext, uint tolerableDelay);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr handle);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool TranslateMessage(ref MSG msg);

        [DllImport("user32.dll")]
        internal static extern IntPtr DispatchMessage(ref MSG msg);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint elapse, IntPtr proc);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool KillTimer(IntPtr hwnd, UIntPtr id);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ShowWindow(IntPtr hwnd, int cmd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd, ref UPDATELAYEREDWINDOWINFO info);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetPointerInfo(uint pointerId, out POINTER_INFO info);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowFeedbackSetting(IntPtr hwnd, int feedback, uint flags, uint size, ref int configuration);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr RemoveProp(IntPtr hwnd, string name);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetMessageExtraInfo();

        [DllImport("user32.dll")]
        internal static extern IntPtr SetCapture(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetMonitorInfoEx(IntPtr monitor, ref MONITORINFOEX info);

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

        [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE devMode);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);

        /// <summary>Whether a Direct3D program runs in exclusive full screen
        /// (QUNS_RUNNING_D3D_FULL_SCREEN: "A full-screen (exclusive mode)
        /// Direct3D application is running"). The state is the whole
        /// session's, on whichever display.</summary>
        internal static bool InExclusiveFullScreen()
            => SHQueryUserNotificationState(out int state) == 0 && state == QUNS_RUNNING_D3D_FULL_SCREEN;

        [DllImport("gdi32.dll")]
        internal static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        internal static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        internal static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER header, uint usage, out IntPtr bits, IntPtr section, uint offset);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr GetModuleHandle(string name);

        internal static uint PointerIdOf(IntPtr wParam) => (uint)((long)wParam & 0xFFFF);

        internal static int LowSigned(IntPtr lParam) => (short)((long)lParam & 0xFFFF);

        internal static int HighSigned(IntPtr lParam) => (short)(((long)lParam >> 16) & 0xFFFF);
    }
}
