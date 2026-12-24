using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using PadForge.Engine.Common;

namespace PadForge.Engine
{
    /// <summary>
    /// Receives keyboard and mouse input via Windows Raw Input API, even when
    /// the application window is not focused (RIDEV_INPUTSINK). Creates a hidden
    /// message-only window on a dedicated background thread.
    ///
    /// State is tracked per-device via <see cref="RAWINPUT.header.hDevice"/>,
    /// so arcade encoders and other multi-device setups get isolated input.
    /// </summary>
    public static class RawInputListener
    {
        // ─────────────────────────────────────────────
        //  Constants
        // ─────────────────────────────────────────────

        private const int WM_INPUT = 0x00FF;
        private const int WM_INPUT_DEVICE_CHANGE = 0x00FE;
        private const int WM_QUIT = 0x0012;
        /// <summary>Posted to the window when the mice or the keyboards are to
        /// be listened to again or no longer (<see cref="Listen"/>).</summary>
        private const int WM_APP_LISTEN = 0x8000 + 1;
        private const int WM_TIMER = 0x0113;
        private const long GIDC_ARRIVAL = 1, GIDC_REMOVAL = 2;

        private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
        private const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
        private const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;
        private const ushort HID_USAGE_GENERIC_JOYSTICK = 0x04;
        private const ushort HID_USAGE_GENERIC_GAMEPAD = 0x05;
        private const ushort HID_USAGE_GENERIC_MULTI_AXIS = 0x08;

        // Consumer Control collection (issue #168): media remotes, headset
        // strips, and keyboard media rows live on page 0x0C usage 0x01,
        // invisible to both the keyboard path (usages never become VKs) and
        // SDL (which deliberately excludes consumer collections).
        private const ushort HID_USAGE_PAGE_CONSUMER = 0x0C;
        private const ushort HID_USAGE_CONSUMER_CONTROL = 0x01;

        private const uint RIDEV_REMOVE = 0x00000001;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIDEV_DEVNOTIFY = 0x00002000;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIDI_PREPARSEDDATA = 0x20000005;

        private const uint RIM_TYPEMOUSE = 0;
        private const uint RIM_TYPEKEYBOARD = 1;
        private const uint RIM_TYPEHID = 2;

        private const ushort RI_KEY_BREAK = 0x0001;
        private const ushort RI_KEY_E0 = 0x0002;

        private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
        private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;
        private const ushort RI_MOUSE_RIGHT_BUTTON_DOWN = 0x0004;
        private const ushort RI_MOUSE_RIGHT_BUTTON_UP = 0x0008;
        private const ushort RI_MOUSE_MIDDLE_BUTTON_DOWN = 0x0010;
        private const ushort RI_MOUSE_MIDDLE_BUTTON_UP = 0x0020;
        private const ushort RI_MOUSE_BUTTON_4_DOWN = 0x0040;
        private const ushort RI_MOUSE_BUTTON_4_UP = 0x0080;
        private const ushort RI_MOUSE_BUTTON_5_DOWN = 0x0100;
        private const ushort RI_MOUSE_BUTTON_5_UP = 0x0200;
        private const ushort RI_MOUSE_WHEEL = 0x0400;
        private const ushort RI_MOUSE_HWHEEL = 0x0800;

        private static readonly IntPtr HWND_MESSAGE = new IntPtr(-3);

        // GetRawInputDeviceInfo commands
        private const uint RIDI_DEVICENAME = 0x20000007;
        private const uint RIDI_DEVICEINFO = 0x2000000b;

        // ─────────────────────────────────────────────
        //  P/Invoke Structs
        // ─────────────────────────────────────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWKEYBOARD
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct RAWMOUSE
        {
            [FieldOffset(0)]  public ushort usFlags;
            [FieldOffset(4)]  public uint ulButtons;        // union with usButtonFlags + usButtonData
            [FieldOffset(4)]  public ushort usButtonFlags;
            [FieldOffset(6)]  public ushort usButtonData;
            [FieldOffset(8)]  public uint ulRawButtons;
            [FieldOffset(12)] public int lLastX;
            [FieldOffset(16)] public int lLastY;
            [FieldOffset(20)] public uint ulExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public IntPtr lpszMenuName;
            public IntPtr lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int pt_x;
            public int pt_y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICELIST
        {
            public IntPtr hDevice;
            public uint dwType;
        }

        // RID_DEVICE_INFO — full union layout for reading VID/PID from the API.
        // Explicit layout overlays keyboard, mouse, and HID sub-structs at offset 8.
        [StructLayout(LayoutKind.Explicit)]
        private struct RID_DEVICE_INFO
        {
            [FieldOffset(0)] public uint cbSize;
            [FieldOffset(4)] public uint dwType;
            [FieldOffset(8)] public RID_DEVICE_INFO_MOUSE mouse;
            [FieldOffset(8)] public RID_DEVICE_INFO_KEYBOARD keyboard;
            [FieldOffset(8)] public RID_DEVICE_INFO_HID hid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RID_DEVICE_INFO_MOUSE
        {
            public uint dwId;
            public uint dwNumberOfButtons;
            public uint dwSampleRate;
            public int fHasHorizontalWheel;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RID_DEVICE_INFO_KEYBOARD
        {
            public uint dwType;
            public uint dwSubType;
            public uint dwKeyboardMode;
            public uint dwNumberOfFunctionKeys;
            public uint dwNumberOfIndicators;
            public uint dwNumberOfKeysTotal;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RID_DEVICE_INFO_HID
        {
            public uint dwVendorId;
            public uint dwProductId;
            public uint dwVersionNumber;
            public ushort usUsagePage;
            public ushort usUsage;
        }

        // ─────────────────────────────────────────────
        //  P/Invoke Functions
        // ─────────────────────────────────────────────

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterRawInputDevices(
            RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(
            IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputDeviceList(
            [Out] RAWINPUTDEVICELIST[] pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetRawInputDeviceInfoW(
            IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(
            uint dwExStyle, IntPtr lpClassName, string lpWindowName,
            uint dwStyle, int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpWndClass);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SetTimer(IntPtr hWnd, IntPtr id, uint ms, IntPtr proc);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool KillTimer(IntPtr hWnd, IntPtr id);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("hid.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool HidD_GetProductString(
            IntPtr hidDeviceObject, byte[] buffer, uint bufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetAttributes(
            IntPtr hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDD_ATTRIBUTES
        {
            public uint Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        // ─────────────────────────────────────────────
        //  Public Device Info
        // ─────────────────────────────────────────────

        /// <summary>
        /// Describes a Raw Input device (keyboard or mouse).
        /// </summary>
        public struct DeviceInfo
        {
            /// <summary>Raw Input device handle — stable for the device's connection lifetime.</summary>
            public IntPtr Handle;

            /// <summary>Human-readable name extracted from the device interface path.</summary>
            public string Name;

            /// <summary>Whether <see cref="Name"/> is the generic one
            /// <see cref="ExtractFriendlyName(string, uint, out bool)"/> falls
            /// back to, since neither a product string nor a registry name
            /// read.</summary>
            public bool NameIsFallback;

            /// <summary>Device interface path (e.g. \\?\HID#VID_1234&amp;PID_5678#...).</summary>
            public string DevicePath;

            /// <summary>Device type: 0 = mouse, 1 = keyboard.</summary>
            public uint Type;

            /// <summary>USB Vendor ID (from RIDI_DEVICEINFO → HID sub-struct). 0 if unavailable.</summary>
            public ushort VendorId;

            /// <summary>USB Product ID (from RIDI_DEVICEINFO → HID sub-struct). 0 if unavailable.</summary>
            public ushort ProductId;
        }

        // ─────────────────────────────────────────────
        //  Per-Device State
        // ─────────────────────────────────────────────

        /// <summary>The keys of one keyboard that are down.</summary>
        private sealed class KeyboardDeviceState
        {
            /// <summary>By index (<see cref="KeyIndex"/>).</summary>
            public readonly bool[] Keys = new bool[256];
            /// <summary>By place. Pump thread.</summary>
            public readonly HeldKeys Held = new();

            public void LetGo()
            {
                Array.Clear(Keys);
                Held.Clear();
            }
        }

        /// <summary>Per-keyboard key state, keyed by hDevice.</summary>
        private static readonly ConcurrentDictionary<IntPtr, KeyboardDeviceState> _keyboardStates = new();
        /// <summary>Values snapshot for the per-poll aggregate merge:
        /// ConcurrentDictionary's enumerator is a class, so the foreach in
        /// GetKeyboardState allocated one per poll per aggregate reader
        /// (~200 KB/s in the allocation trace). Rebuilt on device add
        /// (GetOrAdd miss); device removal never shrinks these maps at
        /// runtime, matching the dictionary's own lifetime.</summary>
        private static volatile KeyboardDeviceState[] _keyboardStatesValues = Array.Empty<KeyboardDeviceState>();

        // ── iCade host feed (hifihedgehog/SDL#33 Part 16) ──

        /// <summary>SDL's iCade driver turns the ION iCade, a Bluetooth
        /// keyboard that types one letter when a control is pressed and
        /// another when it is released, into a joystick. Windows gives a
        /// device class's Raw Input to one window per process, and this
        /// listener's window holds the keyboard class, so InputManager turns
        /// SDL's own registration off and every keyboard record reaches the
        /// driver through here. Tests swap the call.</summary>
        internal static Func<IntPtr, ushort, ushort, bool> ICadeFeed = SDL3.SDL.SDL_ICadeProcessRawKeyboard;

        /// <summary>Keyboards whose records the iCade driver claimed, keyed by
        /// hDevice. Written on the pump thread only, and concurrent so Stop
        /// can clear it with the other handle maps.</summary>
        private static readonly ConcurrentDictionary<IntPtr, byte> _iCadeKeyboards = new();

        // ── PadForge's own virtual devices ──

        /// <summary>True for a Raw Input device path that belongs to a device
        /// PadForge made through HIDMaestro, set by the app (InputManager.Start)
        /// to HidHideController's HIDMaestro test. Since HIDMaestro 1.12.0 a
        /// Keyboard + Mouse slot can type and point through a virtual HID
        /// keyboard and mouse, which Raw Input lists and reports like any
        /// other. They are the slot's output, so they get no device row and
        /// their records reach no keyboard, mouse or consumer state, merged or
        /// not: read back, a slot fed by "All Keyboards" would type into
        /// itself. SendInput output is told apart by its tag instead
        /// (<see cref="InputHookManager.OutputTagValue"/>), which a HID device
        /// cannot carry. Null leaves every device in, as tests run.</summary>
        public static Func<string, bool> IsOwnVirtualDevicePath { get; set; }

        /// <summary>The answer per device handle, so a record costs one
        /// lookup. An enumeration drops the handles no longer listed, so a
        /// handle Windows hands to a later device is asked again.</summary>
        private static readonly ConcurrentDictionary<IntPtr, bool> _ownVirtual = new();

        /// <summary>True when the device is one of PadForge's own virtual
        /// devices (<see cref="IsOwnVirtualDevicePath"/>).</summary>
        internal static bool IsOwnVirtualDevice(IntPtr hDevice)
        {
            var test = IsOwnVirtualDevicePath;
            if (test == null || hDevice == IntPtr.Zero) return false;
            return _ownVirtual.GetOrAdd(hDevice, h =>
            {
                try { return test(GetDeviceName(h) ?? string.Empty); }
                catch { return false; }
            });
        }

        /// <summary>For the tests: records the answer for a handle, or forgets
        /// it when <paramref name="own"/> is null.</summary>
        internal static void SetOwnVirtualDeviceForTests(IntPtr hDevice, bool? own)
        {
            if (own is bool b) _ownVirtual[hDevice] = b;
            else _ownVirtual.TryRemove(hDevice, out _);
        }

        /// <summary>Forgets the answers for handles a listing no longer has.</summary>
        private static void ForgetUnlisted(RAWINPUTDEVICELIST[] list, int count)
        {
            if (_ownVirtual.IsEmpty) return;
            var present = new HashSet<IntPtr>();
            for (int i = 0; i < count; i++) present.Add(list[i].hDevice);
            foreach (var h in _ownVirtual.Keys)
                if (!present.Contains(h)) _ownVirtual.TryRemove(h, out _);
        }

        /// <summary>Per-mouse state, keyed by hDevice.</summary>
        private static readonly ConcurrentDictionary<IntPtr, MouseDeviceState> _mouseStates = new();

        private class MouseDeviceState
        {
            public long DeltaX;
            public long DeltaY;
            public long ScrollDelta;
            public long ScrollDeltaH;
            public readonly bool[] Buttons = new bool[5];
        }

        /// <summary>Running totals of every mouse's counts and wheel units
        /// since the listener started, which nothing consumes (#600). The
        /// Source picker's Preview reads how far they moved between its
        /// own frames, so it follows the user's mouse while the engine's
        /// consumes stay the only ones.</summary>
        private static long _tapX, _tapY, _tapWheel, _tapWheelH;

        /// <summary>The running totals of every mouse's motion (X right, Y
        /// toward the user) and wheels (up, right), for a reader that must
        /// take nothing from the engine (#600). Any thread.</summary>
        public static (long x, long y, long wheel, long wheelH) MouseTotals()
            => (Interlocked.Read(ref _tapX), Interlocked.Read(ref _tapY),
                Interlocked.Read(ref _tapWheel), Interlocked.Read(ref _tapWheelH));

        /// <summary>Aggregate mouse state. Accumulates from all mice independently.</summary>
        private static readonly MouseDeviceState _aggregateMouseState = new();

        /// <summary>Counts and wheel units of a mouse that Raw Input does not
        /// list, into the merged mouse and the running totals
        /// (<see cref="MergedInput"/>). Any thread.</summary>
        internal static void AddMergedMotion(int dx, int dy, int wheel, int wheelH)
        {
            Add(ref _aggregateMouseState.DeltaX, ref _tapX, dx);
            Add(ref _aggregateMouseState.DeltaY, ref _tapY, dy);
            Add(ref _aggregateMouseState.ScrollDelta, ref _tapWheel, wheel);
            Add(ref _aggregateMouseState.ScrollDeltaH, ref _tapWheelH, wheelH);

            static void Add(ref long merged, ref long total, int units)
            {
                if (units == 0) return;
                Interlocked.Add(ref merged, units);
                Interlocked.Add(ref total, units);
            }
        }

        // ── Consumer Control state (issue #168) ──

        /// <summary>Per-device held-button state, keyed by hDevice and indexed
        /// by ConsumerUsageTable slot (fixed block + session-dynamic block).
        /// Consumer input reports carry the FULL currently-held usage set (not
        /// edges), so each report rebuilds the device's array from scratch.
        /// Getting this wrong latches every press forever.</summary>
        private static readonly ConcurrentDictionary<IntPtr, bool[]> _consumerStates = new();
        /// <summary>Same aggregate-merge snapshot as _keyboardStatesValues.</summary>
        private static volatile bool[][] _consumerStatesValues = Array.Empty<bool[]>();

        /// <summary>Same aggregate-merge snapshot, for the mouse button OR.</summary>
        private static volatile MouseDeviceState[] _mouseStatesValues = Array.Empty<MouseDeviceState>();

        /// <summary>Per-handle preparsed HID data for HidP_GetUsages, fetched
        /// once on first report (mirrors PrecisionTouchpadReader's cache).
        /// AllocHGlobal buffers, freed when the handle's device is removed
        /// (<see cref="OnDeviceChange"/>) and on Stop.</summary>
        private static readonly ConcurrentDictionary<IntPtr, IntPtr> _consumerPreparsed = new();

        /// <summary>Per-handle verdict of "is this a Consumer Control
        /// collection" (page 0x0C usage 0x01 per RIDI_DEVICEINFO). PTP reports
        /// go to their own window, but future registrations on this window
        /// might not, so the gate is cheap insurance.</summary>
        private static readonly ConcurrentDictionary<IntPtr, bool> _isConsumerHandle = new();

        /// <summary>Session-dynamic usage → slot index for usages not in the
        /// fixed table, appended after the fixed block up to DynamicSlack.</summary>
        private static readonly ConcurrentDictionary<ushort, int> _dynamicUsageSlots = new();
        private static int _nextDynamicSlot = ConsumerUsageTable.Fixed.Length;
        private static readonly object _dynamicSlotLock = new();

        /// <summary>Usages a device reports that got a session-dynamic slot,
        /// so wrappers can name them ("Consumer 0xNNNN"). Index into this by
        /// (slot - Fixed.Length).</summary>
        public static ushort GetDynamicSlotUsage(int slot)
        {
            foreach (var kvp in _dynamicUsageSlots)
                if (kvp.Value == slot) return kvp.Key;
            return 0;
        }

        private static volatile bool _running;
        private static IntPtr _hwnd;
        private static Thread _thread;

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        private static WndProcDelegate _wndProcDelegate;

        // ─────────────────────────────────────────────
        //  Public API — Lifecycle
        // ─────────────────────────────────────────────

        /// <summary>What a problem recording says of the reader (#600):
        /// reading, or not started and why.</summary>
        public static string Status => _hwnd != IntPtr.Zero ? "reading"
            : _startFailure != null ? "not started: " + _startFailure
            : _running ? "starting" : "not started";

        private static volatile string _startFailure;

        // ── Listening to the mice and the keyboards ──

        /// <summary>Set in the test host: no usage is registered or removed
        /// alone with Windows, so only a test's own seam reaches it.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>ERROR_ACCESS_DENIED, the answer of the registration in the
        /// test host.</summary>
        private const int RefusedInTestHost = 5;

        /// <summary>Test seam: handed the usage page, usage, flags and window
        /// of the one usage a change registers or takes away (RIDEV_REMOVE
        /// with no window), it answers 0 when Windows took it, else the
        /// error. Null asks Windows.</summary>
        internal static Func<ushort, ushort, uint, IntPtr, int> RegisterSeam;

        private static volatile bool _mouseListening = true;

        // Another PC has the keyboard and the mouse, and it wants the mouse's
        // counts (InputCapture).
        private static volatile bool _captureListening;

        /// <summary>When the last one gave them back.</summary>
        internal static long CaptureOverAt;

        private static bool ListensToMice => _mouseListening || _captureListening;

        /// <summary>
        /// Whether the keyboards are read here. While one of PadForge's own
        /// windows is in front, Windows passes PadForge's keyboard hook over as
        /// long as PadForge reads the keyboards through Raw Input. On Windows 11
        /// the hook then sees none of the keys, whichever way the usage is
        /// registered, and all of them without it. What a key does there comes
        /// from here then (<see cref="InputHookManager.WentPast"/>), but only the
        /// hook can hold one back. So the keyboards are the hook's alone while
        /// another PC has them, until the keys it had are up
        /// (<see cref="CaptureTailMs"/>), and while a handheld's button is learned.
        /// </summary>
        private static bool ListensToKeyboards => !_captureListening && CaptureTailMs == 0
            && InputHookManager.ChordEngine is not { IsCapturing: true };

        /// <summary>How long the keyboards stay away after a capture, in
        /// milliseconds: a key that went to the other PC is still down, and this
        /// one gets neither its repeats nor its up. One that never comes up,
        /// because its keyboard is gone, holds them no longer than Windows takes
        /// to repeat a key.</summary>
        private static int CaptureTailMs => !InputHookManager.Capture.NeedsHooks ? 0
            : (int)Math.Clamp(InputCapture.LongestRepeatMs - (Environment.TickCount64 - Volatile.Read(ref CaptureOverAt)), 0, InputCapture.LongestRepeatMs);

        /// <summary>Whether the mouse usage stands registered. Written on the
        /// pump thread, and by Stop once the pump is gone. Read by
        /// <see cref="SetMouseListening"/> on any thread.</summary>
        private static volatile bool _mouseRegistered;

        /// <summary>The same for the keyboards.</summary>
        private static volatile bool _keyboardRegistered;

        /// <summary>Whether the listener takes the mice's input. On from the
        /// start and after every Stop. Off, the mouse usage alone is taken
        /// away from Windows (RIDEV_REMOVE), so a moving mouse wakes the pump
        /// for nothing. The HID usages stay registered as they were, with
        /// their RIDEV_DEVNOTIFY arrival and removal notices. The mouse usage
        /// and the keyboard usage carry no RIDEV_DEVNOTIFY, and the mice
        /// are listed from GetRawInputDeviceList, which needs no
        /// registration, so the device lists see the mice come and go as
        /// before. The engine decides when nothing reads a mouse
        /// (InputManager.ReadGate). An ask for the state already asked for
        /// posts again while the registration differs from it, so a change
        /// Windows refused is tried again. Any thread.</summary>
        public static void SetMouseListening(bool listening)
        {
            if (_mouseListening == listening && _mouseRegistered == ListensToMice) return;
            _mouseListening = listening;
            Ask();
        }

        /// <summary>Another PC has the keyboard and the mouse, or not any more.
        /// The mice's input is taken for it, also when nothing here reads one,
        /// and the keyboards' is not. It does not wait for the engine's next
        /// pass, since the user goes on right away. Any thread.</summary>
        internal static void ListenForCapture(bool on)
        {
            // Where the pointer was before says nothing about a move from now on.
            _isPlaced = false;
            if (!on) Volatile.Write(ref CaptureOverAt, Environment.TickCount64);
            _captureListening = on;
            Listen();
        }

        /// <summary>Something changed that decides what is read here. Any
        /// thread.</summary>
        internal static void Listen()
        {
            // The change is written before this reads what is registered. The pump writes what it registered and then reads
            // what is needed, so one of the two sees a change that comes while Windows takes the one before.
            Interlocked.MemoryBarrier();
            if (_mouseRegistered != ListensToMice || _keyboardRegistered != ListensToKeyboards || CaptureTailMs > 0) Ask();
        }

        private static void Ask()
        {
            var post = ListenPostSeam;
            if (post != null) { post(); return; }
            IntPtr hwnd = _hwnd;
            if (hwnd != IntPtr.Zero) PostMessageW(hwnd, WM_APP_LISTEN, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>Test seam: run in place of the message
        /// <see cref="SetMouseListening"/> and <see cref="Listen"/> post to the
        /// pump. Null posts it.</summary>
        internal static Action ListenPostSeam;

        /// <summary>The state <see cref="SetMouseListening"/> asked for last.</summary>
        public static bool MouseListening => _mouseListening;

        /// <summary>Whether the mouse usage stands registered, for a test.</summary>
        internal static bool MouseRegisteredForTest => _mouseRegistered;

        /// <summary>Sets what the pump holds of the mouse registration, for a
        /// test: the state asked for and the state registered.</summary>
        internal static void SetMouseStateForTest(bool listening, bool registered)
        {
            _mouseListening = listening;
            _mouseRegistered = registered;
        }

        /// <summary>Whether the keyboard usage stands registered. A test sets it
        /// too.</summary>
        internal static bool KeyboardRegisteredForTest { get => _keyboardRegistered; set => _keyboardRegistered = value; }

        /// <summary>Brings the mouse registration to the state asked for.
        /// Pump thread, and the window is the pump's. Either way every mouse's
        /// buttons are let go: a button released while the mice were not
        /// listened to sent no release. On a resume the buttons held at that
        /// moment are then read once (<see cref="SeedHeldButtons"/>), after
        /// the registration, so a release that comes between the two arrives
        /// as a record and lets the button go.</summary>
        internal static void ApplyMouseListening(IntPtr hwnd)
        {
            bool listen = ListensToMice;
            if (listen == _mouseRegistered || !Change(HID_USAGE_GENERIC_MOUSE, listen, hwnd)) return;
            _mouseRegistered = listen;
            ReleaseMouseButtons();
            if (listen) SeedHeldButtons();
            Interlocked.MemoryBarrier();
            if (ListensToMice != listen) Ask();                        // see Listen
        }

        /// <summary>Brings the keyboard registration to the state that is
        /// needed. Pump thread, and the window is the pump's. Every key is let go
        /// either way. One that is held now comes up where this does not hear
        /// it, or went down there.</summary>
        internal static void ApplyKeyboardListening(IntPtr hwnd)
        {
            int tail = _captureListening ? 0 : CaptureTailMs;
            if (tail > 0) SetTimer(hwnd, CaptureTailTimer, (uint)tail, IntPtr.Zero);
            bool listen = ListensToKeyboards;
            if (listen == _keyboardRegistered || !Change(HID_USAGE_GENERIC_KEYBOARD, listen, hwnd)) return;
            _keyboardRegistered = listen;
            foreach (var keyboard in _keyboardStatesValues) keyboard.LetGo();
            _isShiftLetGo = false;
            Interlocked.MemoryBarrier();
            if (ListensToKeyboards != listen) Ask();                   // see Listen
        }

        private static readonly IntPtr CaptureTailTimer = 1;

        /// <summary>Registers one usage of the generic page or takes it away.
        /// False when Windows refused, and it stays as it was.</summary>
        private static bool Change(ushort usage, bool listen, IntPtr hwnd)
        {
            uint flags = listen ? RIDEV_INPUTSINK : RIDEV_REMOVE;
            int error = (RegisterSeam ?? RegisterUsage)(HID_USAGE_PAGE_GENERIC, usage, flags, listen ? hwnd : IntPtr.Zero);
            if (error != 0) SdlDiagLog.WriteLine($"Raw Input registration of usage {usage} with flags 0x{flags:X} refused: error {error}");
            return error == 0;
        }

        /// <summary>
        /// Windows went to another desktop or came back: the lock screen, a
        /// security prompt, what Ctrl+Alt+Del brings. Raw Input hears nothing of
        /// what is let go there, so the L of Win+L would stay pressed for a
        /// mapping until the user pressed it again. What Windows does not call
        /// held is up here too. Pump thread.
        /// </summary>
        internal static void OnDesktopSwitch(Func<int, bool> isHeld)
        {
            foreach (var keyboard in _keyboardStatesValues)
            {
                var keys = keyboard.Keys;
                for (int key = 0; key < keys.Length; key++)
                    // Windows has one code for the two Enter keys.
                    if (keys[key] && !isHeld(key == NumpadEnterKey ? 0x0D : key)) keys[key] = false;
                keyboard.Held.Keep(keys);
            }
            _isShiftLetGo = false;
            for (int i = 0; i < ButtonKeys.Length; i++)
            {
                if (isHeld(ButtonKeys[i])) continue;
                foreach (var mouse in _mouseStatesValues) mouse.Buttons[i] = false;
                _aggregateMouseState.Buttons[i] = _seededButtons[i] = false;
            }
            // These say all they hold with the next change.
            foreach (var keys in _consumerStatesValues) Array.Clear(keys);
        }

        // ── The buttons held when the mice are listened to again ──

        private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04, VK_XBUTTON1 = 0x05, VK_XBUTTON2 = 0x06;

        /// <summary>The virtual keys of the buttons in a mouse state's order:
        /// left, middle, right, X1, X2.</summary>
        private static readonly int[] ButtonKeys = { VK_LBUTTON, VK_MBUTTON, VK_RBUTTON, VK_XBUTTON1, VK_XBUTTON2 };

        /// <summary>The buttons read held at the last resume that no record
        /// has pressed or released since, in a mouse state's order. The merged
        /// mouse reads them, and so does <see cref="_seededMouse"/>. Written on
        /// the pump thread.</summary>
        private static readonly bool[] _seededButtons = new bool[5];

        /// <summary>The one mouse Raw Input listed at the last resume, which
        /// reads the held buttons as its own, or zero when there were none or
        /// several.</summary>
        private static IntPtr _seededMouse;

        /// <summary>Test seam: whether the button with the virtual key is held
        /// now. Null asks Windows (GetAsyncKeyState).</summary>
        internal static Func<int, bool> ButtonHeldSeam;

        /// <summary>Whether the user swapped the left and the right button.
        /// Windows swaps them on their way to the hooks and the programs. Raw
        /// Input and GetAsyncKeyState name the button that was pressed. A test
        /// sets its own.</summary>
        internal static Func<bool> ButtonsSwapped = () => GetSystemMetrics(SM_SWAPBUTTON) != 0;

        /// <summary>Test seam: the mice Raw Input lists now. Null asks
        /// Windows.</summary>
        internal static Func<IntPtr[]> PresentMiceSeam;

        /// <summary>The buttons PadForge's SendInput output holds now, one
        /// bit per button in a mouse state's order. Each button event the
        /// output queues sets or clears its bit, as Windows holds a button by
        /// its last event.</summary>
        private static int _ownHeldButtons;

        /// <summary>Notes a button event PadForge's SendInput output queues: the
        /// button's index in a mouse state's order (left, middle, right, X1,
        /// X2) and whether it goes down. Any thread.</summary>
        public static void NoteOwnButton(int index, bool down)
        {
            if ((uint)index >= 5) return;
            int bit = 1 << index;
            if (down) Interlocked.Or(ref _ownHeldButtons, bit);
            else Interlocked.And(ref _ownHeldButtons, ~bit);
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        /// <summary>Whether the user holds a button, by its index in a mouse
        /// state's order. Windows also reads held a button PadForge's own output
        /// holds, which is no input, so the buttons its SendInput output holds
        /// (<see cref="NoteOwnButton"/>) and the ones its virtual HID mice hold
        /// (<see cref="PadForge.Engine.Common.OwnHidOutput.HoldsButton"/>) are
        /// left out.</summary>
        /// <param name="isHeld">What Windows says of a virtual key.</param>
        internal static bool IsButtonHeld(int index, Func<int, bool> isHeld)
            => (Volatile.Read(ref _ownHeldButtons) & (1 << index)) == 0
                && !PadForge.Engine.Common.OwnHidOutput.HoldsButton(index) && isHeld(ButtonKeys[index]);

        /// <summary>Reads the buttons held now, once, and sets them on the
        /// merged mouse, and on the mouse itself when Raw Input lists one
        /// mouse. Windows answers for every mouse together, physical buttons
        /// as Raw Input reports them (GetAsyncKeyState), so with two or more
        /// mice no one mouse is given the buttons: a button held on one reads
        /// up on that mouse until it is pressed again.
        /// Pump thread, before any record that follows the resume.</summary>
        private static void SeedHeldButtons()
        {
            var held = ButtonHeldSeam ?? (vk => (GetAsyncKeyState(vk) & 0x8000) != 0);
            bool any = false;
            for (int i = 0; i < ButtonKeys.Length; i++)
                any |= _seededButtons[i] = IsButtonHeld(i, held);
            if (!any) return;
            var mice = PresentMice();
            _seededMouse = mice.Length == 1 ? mice[0] : IntPtr.Zero;
        }

        /// <summary>The mice Raw Input lists now, PadForge's own virtual mouse
        /// left out. Empty when the list could not be read.</summary>
        private static IntPtr[] PresentMice()
        {
            var seam = PresentMiceSeam;
            if (seam != null) return seam();
            if (OffLimitsForTest) return Array.Empty<IntPtr>();
            uint count = 0;
            uint size = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            if (ListDevices(null, ref count, size) != 0 || count == 0) return Array.Empty<IntPtr>();
            var list = new RAWINPUTDEVICELIST[count];
            uint got = ListDevices(list, ref count, size);
            if (got == unchecked((uint)-1)) return Array.Empty<IntPtr>();
            var mice = new List<IntPtr>();
            for (int i = 0; i < (int)got; i++)
                if (list[i].dwType == RIM_TYPEMOUSE && !IsOwnVirtualDevice(list[i].hDevice))
                    mice.Add(list[i].hDevice);
            return mice.ToArray();
        }

        /// <summary>Forgets the held buttons the last resume read.</summary>
        private static void ForgetSeededButtons()
        {
            Array.Clear(_seededButtons, 0, _seededButtons.Length);
            _seededMouse = IntPtr.Zero;
        }

        /// <summary>A record that presses or releases a button ends what the
        /// resume read of it: the record's state stands from then on.</summary>
        private static void EndSeeds(ushort buttonFlags)
        {
            if ((buttonFlags & (RI_MOUSE_LEFT_BUTTON_DOWN | RI_MOUSE_LEFT_BUTTON_UP)) != 0) _seededButtons[0] = false;
            if ((buttonFlags & (RI_MOUSE_MIDDLE_BUTTON_DOWN | RI_MOUSE_MIDDLE_BUTTON_UP)) != 0) _seededButtons[1] = false;
            if ((buttonFlags & (RI_MOUSE_RIGHT_BUTTON_DOWN | RI_MOUSE_RIGHT_BUTTON_UP)) != 0) _seededButtons[2] = false;
            if ((buttonFlags & (RI_MOUSE_BUTTON_4_DOWN | RI_MOUSE_BUTTON_4_UP)) != 0) _seededButtons[3] = false;
            if ((buttonFlags & (RI_MOUSE_BUTTON_5_DOWN | RI_MOUSE_BUTTON_5_UP)) != 0) _seededButtons[4] = false;
        }

        /// <summary>Registers one usage alone with Windows, or takes it away,
        /// as SDL's raw input thread turns its mouse on and off
        /// (SDL_windowsrawinput.c, UpdateRawInputDeviceFlags). 0 when Windows
        /// took it, else the error.</summary>
        private static int RegisterUsage(ushort usagePage, ushort usage, uint flags, IntPtr window)
        {
            if (OffLimitsForTest) return RefusedInTestHost;
            var devices = new[]
            {
                new RAWINPUTDEVICE
                {
                    usUsagePage = usagePage,
                    usUsage = usage,
                    dwFlags = flags,
                    hwndTarget = window,
                },
            };
            return RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()) ? 0 : Marshal.GetLastWin32Error();
        }

        /// <summary>Lets go of every mouse's buttons and the merged mouse's,
        /// the held buttons a resume read among them.</summary>
        private static void ReleaseMouseButtons()
        {
            foreach (var state in _mouseStatesValues)
                Array.Clear(state.Buttons, 0, state.Buttons.Length);
            Array.Clear(_aggregateMouseState.Buttons, 0, _aggregateMouseState.Buttons.Length);
            ForgetSeededButtons();
        }

        public static void Start()
        {
            if (_running) return;
            _running = true;
            _startFailure = null;

            _thread = new Thread(MessagePumpThread)
            {
                Name = "PadForge.RawInputListener",
                IsBackground = true
            };
            _thread.Start();
        }

        public static void Stop()
        {
            if (!_running) return;
            _running = false;

            if (_hwnd != IntPtr.Zero)
                PostMessageW(_hwnd, WM_QUIT, IntPtr.Zero, IntPtr.Zero);

            bool pumpExited = _thread?.Join(TimeSpan.FromSeconds(2)) ?? true;
            _thread = null;

            // The next Start registers the mice and the keyboards, and listens
            // to the mice.
            _mouseListening = true;
            _mouseRegistered = _keyboardRegistered = false;
            ForgetSeededButtons();

            _keyboardStates.Clear();
            _keyboardStatesValues = Array.Empty<KeyboardDeviceState>();
            _iCadeKeyboards.Clear();
            _mouseStates.Clear();
            _mouseStatesValues = Array.Empty<MouseDeviceState>();
            _consumerStates.Clear();
            _consumerStatesValues = Array.Empty<bool[]>();
            _consumerMaxUsages.Clear();
            _isConsumerHandle.Clear();
            _ownVirtual.Clear();
            // Free the preparsed buffers ONLY when the pump thread confirmed
            // exit. On a join timeout the thread may still be inside
            // HidP_GetUsages with one of these pointers, so freeing would be a
            // use-after-free; leak the few KB to process exit instead (the
            // same join-gated release the Wii speaker and NFC teardowns use).
            RelativeHidAxes.Clear(freeBuffers: pumpExited);
            // A handle Raw Input gives again later may name another device.
            RawReportTap.Clear();
            if (pumpExited)
            {
                foreach (var kvp in _consumerPreparsed)
                {
                    if (kvp.Value != IntPtr.Zero)
                        Marshal.FreeHGlobal(kvp.Value);
                }
            }
            _consumerPreparsed.Clear();

            // Reset aggregate mouse state.
            Interlocked.Exchange(ref _aggregateMouseState.DeltaX, 0);
            Interlocked.Exchange(ref _aggregateMouseState.DeltaY, 0);
            Interlocked.Exchange(ref _aggregateMouseState.ScrollDelta, 0);
            Interlocked.Exchange(ref _aggregateMouseState.ScrollDeltaH, 0);
            Array.Clear(_aggregateMouseState.Buttons, 0, _aggregateMouseState.Buttons.Length);
        }

        // ─────────────────────────────────────────────
        //  Public API — Device Enumeration
        // ─────────────────────────────────────────────

        /// <summary>Test seam, for the calling thread alone: asked before
        /// each device-list call, and false makes the call fail. Null asks
        /// Windows.</summary>
        [ThreadStatic] internal static Func<bool> ListSeam;

        /// <summary>GetRawInputDeviceList, through <see cref="ListSeam"/>.</summary>
        private static uint ListDevices(RAWINPUTDEVICELIST[] list, ref uint count, uint size)
        {
            var seam = ListSeam;
            if (seam != null && !seam()) return unchecked((uint)-1);
            return GetRawInputDeviceList(list, ref count, size);
        }

        /// <summary>What a listing holds before any device's name or ids are
        /// read: each handle Raw Input lists, with its type, and for a
        /// keyboard whether SDL's iCade claims it (a claimed keyboard gets no
        /// row, EnumerateDevicesByType). Sorted. One count and one fill of
        /// GetRawInputDeviceList, and the iCade query per keyboard, which
        /// moves no control. False when a list call failed.</summary>
        public static bool ReadHandles(List<(long Handle, uint Type, bool Claimed)> into)
        {
            into.Clear();
            uint numDevices = 0;
            uint structSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            if (ListDevices(null, ref numDevices, structSize) != 0) return false;
            if (numDevices == 0) return true;
            var deviceList = new RAWINPUTDEVICELIST[numDevices];
            uint result = ListDevices(deviceList, ref numDevices, structSize);
            if (result == unchecked((uint)-1)) return false;
            for (int i = 0; i < (int)result; i++)
            {
                var d = deviceList[i];
                bool claimed = d.dwType == RIM_TYPEKEYBOARD && ICadeFeed(d.hDevice, 0, RI_KEY_BREAK);
                into.Add((d.hDevice.ToInt64(), d.dwType, claimed));
            }
            into.Sort();
            return true;
        }

        /// <summary>
        /// Enumerates all currently connected Raw Input keyboard devices.
        /// Includes a synthetic "All Keyboards" aggregate device if multiple keyboards exist.
        /// </summary>
        public static DeviceInfo[] EnumerateKeyboards() => EnumerateKeyboards(out _);

        /// <summary>The keyboards, and whether Raw Input's list was read:
        /// false when a list call failed, and the keyboards are then only the
        /// aggregate.</summary>
        public static DeviceInfo[] EnumerateKeyboards(out bool listed)
        {
            var devices = EnumerateDevicesByType(RIM_TYPEKEYBOARD, out listed);

            // Always prepend the aggregate device.
            var result = new DeviceInfo[devices.Length + 1];
            result[0] = new DeviceInfo
            {
                Handle = AggregateKeyboardHandle,
                Name = "All Keyboards (Merged)",
                DevicePath = "aggregate://keyboards",
                Type = RIM_TYPEKEYBOARD
            };
            Array.Copy(devices, 0, result, 1, devices.Length);
            return result;
        }

        /// <summary>
        /// Enumerates all currently connected Raw Input mouse devices.
        /// Includes a synthetic "All Mice" aggregate device if multiple mice exist.
        /// </summary>
        public static DeviceInfo[] EnumerateMice() => EnumerateMice(out _);

        /// <summary>The mice, and whether Raw Input's list was read: false
        /// when a list call failed, and the mice are then only the
        /// aggregate.</summary>
        public static DeviceInfo[] EnumerateMice(out bool listed)
        {
            var devices = EnumerateDevicesByType(RIM_TYPEMOUSE, out listed);

            // Release buttons still held by mice that are GONE. Raw Input
            // synthesizes no button-up when a device disappears mid-click, and
            // nothing shrinks _mouseStates at runtime (the mouse is registered
            // without RIDEV_DEVNOTIFY, so no WM_INPUT_DEVICE_CHANGE arrives for
            // one). The
            // merged handle ORs every entry, so one dead entry pins the mapped
            // output ON for the process lifetime. This used to self-heal by
            // accident: the aggregate was a copy of a last-writer-wins bitmask,
            // so the next click on any surviving mouse cleared it. Reading it
            // as an OR removed that, which is why the sweep has to be explicit.
            //
            // Clear in place rather than removing the entry: the snapshot array
            // holds the same MouseDeviceState references, so the latch dies
            // whether or not that array has been rebuilt, and no Length/Count
            // staleness race is introduced. IntPtr.Zero is skipped because it
            // is the synthetic injected-input key, which never enumerates.
            // A list that could not be read says nothing of which mice are
            // gone: sweeping on it would treat every live mouse as absent and
            // release a button the user is holding. An empty list read whole
            // is skipped too: with no mice there is nothing to release.
            if (listed && devices.Length > 0 && !_mouseStates.IsEmpty)
            {
                var present = new HashSet<IntPtr>();
                for (int i = 0; i < devices.Length; i++) present.Add(devices[i].Handle);
                foreach (var kv in _mouseStates)
                {
                    if (kv.Key == IntPtr.Zero || present.Contains(kv.Key)) continue;
                    var buttons = kv.Value?.Buttons;
                    if (buttons != null) Array.Clear(buttons, 0, buttons.Length);
                }
            }

            // Always prepend the aggregate device.
            var result = new DeviceInfo[devices.Length + 1];
            result[0] = new DeviceInfo
            {
                Handle = AggregateMouseHandle,
                Name = "All Mice (Merged)",
                DevicePath = "aggregate://mice",
                Type = RIM_TYPEMOUSE
            };
            Array.Copy(devices, 0, result, 1, devices.Length);
            return result;
        }

        /// <summary>
        /// Enumerates all currently connected Consumer Control collections
        /// (issue #168), prepending the "All Consumer Controls" aggregate the
        /// same way the keyboard and mouse enumerations do.
        /// </summary>
        public static DeviceInfo[] EnumerateConsumerControls() => EnumerateConsumerControls(out _);

        /// <summary>The Consumer Control collections, and whether Raw
        /// Input's list was read: false when a list call failed, and the
        /// collections are then only the aggregate.</summary>
        public static DeviceInfo[] EnumerateConsumerControls(out bool listed)
        {
            listed = false;
            var matches = new List<DeviceInfo>
            {
                new DeviceInfo
                {
                    Handle = AggregateConsumerHandle,
                    Name = "All Consumer Controls (Merged)",
                    DevicePath = "aggregate://consumercontrols",
                    Type = RIM_TYPEHID
                }
            };

            uint numDevices = 0;
            uint structSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            if (ListDevices(null, ref numDevices, structSize) != 0)
                return matches.ToArray();
            if (numDevices == 0)
            {
                listed = true;
                return matches.ToArray();
            }

            var deviceList = new RAWINPUTDEVICELIST[numDevices];
            uint result = ListDevices(deviceList, ref numDevices, structSize);
            if (result == unchecked((uint)-1))
                return matches.ToArray();
            listed = true;

            ForgetUnlisted(deviceList, (int)result);
            for (int i = 0; i < (int)result; i++)
            {
                if (deviceList[i].dwType != RIM_TYPEHID)
                    continue;
                IntPtr hDevice = deviceList[i].hDevice;
                if (!_isConsumerHandle.GetOrAdd(hDevice, IsConsumerControlHandle))
                    continue;
                // A virtual keyboard's consumer collection is the slot's own
                // media-key output.
                if (IsOwnVirtualDevice(hDevice))
                    continue;

                string devicePath = GetDeviceName(hDevice);
                string friendlyName = ExtractFriendlyName(devicePath, RIM_TYPEHID, out bool nameFallback);
                GetDeviceVidPid(hDevice, devicePath, out ushort vid, out ushort pid);

                matches.Add(new DeviceInfo
                {
                    Handle = hDevice,
                    Name = friendlyName,
                    NameIsFallback = nameFallback,
                    DevicePath = devicePath ?? string.Empty,
                    Type = RIM_TYPEHID,
                    VendorId = vid,
                    ProductId = pid
                });
            }

            return matches.ToArray();
        }

        /// <summary>The devices of one type. <paramref name="listed"/> is
        /// false when a list call failed, the count call or the fill (a
        /// device that arrives between the two makes the fill fail), and the
        /// array is then empty without meaning none.</summary>
        private static DeviceInfo[] EnumerateDevicesByType(uint targetType, out bool listed)
        {
            listed = false;
            uint numDevices = 0;
            uint structSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();

            if (ListDevices(null, ref numDevices, structSize) != 0)
                return Array.Empty<DeviceInfo>();

            if (numDevices == 0)
            {
                listed = true;
                return Array.Empty<DeviceInfo>();
            }

            var deviceList = new RAWINPUTDEVICELIST[numDevices];
            uint result = ListDevices(deviceList, ref numDevices, structSize);
            if (result == unchecked((uint)-1))
                return Array.Empty<DeviceInfo>();
            listed = true;

            ForgetUnlisted(deviceList, (int)result);
            var matches = new List<DeviceInfo>();
            for (int i = 0; i < (int)result; i++)
            {
                if (deviceList[i].dwType != targetType)
                    continue;

                IntPtr hDevice = deviceList[i].hDevice;

                // PadForge's own virtual keyboard or mouse is output, not a
                // device to read (IsOwnVirtualDevicePath).
                if (IsOwnVirtualDevice(hDevice))
                    continue;

                // A keyboard SDL decodes as an iCade is the iCade joystick's
                // device, and none of its records reach the keyboard state
                // (ClaimedByICade), so it gets no keyboard row. The query
                // record, make code 0 with RI_KEY_BREAK, moves no control.
                if (targetType == RIM_TYPEKEYBOARD && ICadeFeed(hDevice, 0, RI_KEY_BREAK))
                    continue;

                string devicePath = GetDeviceName(hDevice);
                string friendlyName = ExtractFriendlyName(devicePath, targetType, out bool nameFallback);

                GetDeviceVidPid(hDevice, devicePath, out ushort vid, out ushort pid);

                matches.Add(new DeviceInfo
                {
                    Handle = hDevice,
                    Name = friendlyName,
                    NameIsFallback = nameFallback,
                    DevicePath = devicePath ?? string.Empty,
                    Type = targetType,
                    VendorId = vid,
                    ProductId = pid
                });
            }

            return matches.ToArray();
        }

        private static string GetDeviceName(IntPtr hDevice)
        {
            uint size = 0;
            GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, IntPtr.Zero, ref size);
            if (size == 0) return null;

            IntPtr buffer = Marshal.AllocHGlobal((int)size * 2); // chars are 2 bytes
            try
            {
                uint written = GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, buffer, ref size);
                if (written == unchecked((uint)-1) || written == 0)
                    return null;

                return Marshal.PtrToStringUni(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>
        /// Gets VID/PID for a Raw Input device. Tries three methods:
        ///   1. HidD_GetAttributes — opens the device path and reads HID attributes (most reliable for USB HID)
        ///   2. RIDI_DEVICEINFO — uses the Raw Input API to get the HID sub-struct
        ///   3. Device path parsing — extracts VID_xxxx&amp;PID_xxxx from the path string
        /// </summary>
        public static void GetDeviceVidPid(IntPtr hDevice, string devicePath, out ushort vendorId, out ushort productId)
        {
            vendorId = 0;
            productId = 0;

            // Method 1: HidD_GetAttributes — open device path, query HID driver directly.
            if (!string.IsNullOrEmpty(devicePath) && !devicePath.StartsWith("aggregate://"))
            {
                try
                {
                    IntPtr handle = CreateFile(
                        devicePath,
                        0, // No access rights needed for HidD_GetAttributes
                        3, // FILE_SHARE_READ | FILE_SHARE_WRITE
                        IntPtr.Zero,
                        3, // OPEN_EXISTING
                        0,
                        IntPtr.Zero);

                    if (handle != IntPtr.Zero && handle != INVALID_HANDLE_VALUE)
                    {
                        try
                        {
                            var attrs = new HIDD_ATTRIBUTES();
                            attrs.Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>();
                            if (HidD_GetAttributes(handle, ref attrs))
                            {
                                vendorId = attrs.VendorID;
                                productId = attrs.ProductID;
                                return;
                            }
                        }
                        finally
                        {
                            CloseHandle(handle);
                        }
                    }
                }
                catch { /* non-fatal — device may not be HID */ }
            }

            // Method 2: RIDI_DEVICEINFO — works if the device is reported as HID type.
            try
            {
                uint size = (uint)Marshal.SizeOf<RID_DEVICE_INFO>();
                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    Marshal.WriteInt32(buffer, (int)size); // cbSize
                    uint written = GetRawInputDeviceInfoW(hDevice, RIDI_DEVICEINFO, buffer, ref size);
                    if (written != unchecked((uint)-1) && written > 0)
                    {
                        var info = Marshal.PtrToStructure<RID_DEVICE_INFO>(buffer);
                        if (info.dwType == RIM_TYPEHID)
                        {
                            vendorId = (ushort)info.hid.dwVendorId;
                            productId = (ushort)info.hid.dwProductId;
                            return;
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch { /* non-fatal */ }

            // Method 3: Parse VID_xxxx&PID_xxxx from device path string.
            if (string.IsNullOrEmpty(devicePath)) return;
            string upper = devicePath.ToUpperInvariant();

            int vidIdx = upper.IndexOf("VID_");
            if (vidIdx >= 0 && vidIdx + 8 <= upper.Length &&
                ushort.TryParse(upper.Substring(vidIdx + 4, 4),
                    System.Globalization.NumberStyles.HexNumber, null, out ushort vid))
                vendorId = vid;

            int pidIdx = upper.IndexOf("PID_");
            if (pidIdx >= 0 && pidIdx + 8 <= upper.Length &&
                ushort.TryParse(upper.Substring(pidIdx + 4, 4),
                    System.Globalization.NumberStyles.HexNumber, null, out ushort pid))
                productId = pid;
        }

        /// <summary>
        /// Extracts a human-readable name from a Raw Input device path.
        /// Fallback chain:
        ///   1. HidD_GetProductString (USB HID devices)
        ///   2. Windows registry — USB parent device FriendlyName/DeviceDesc
        ///   3. Windows registry — device's own FriendlyName/DeviceDesc
        ///   4. VID:PID label
        ///   5. Generic "Keyboard" / "Mouse"
        /// </summary>
        public static string ExtractFriendlyName(string devicePath, uint type)
            => ExtractFriendlyName(devicePath, type, out _);

        /// <summary>The name, and in <paramref name="fallback"/> whether it is
        /// the VID:PID label or the generic one, since neither a product
        /// string nor a registry name read.</summary>
        public static string ExtractFriendlyName(string devicePath, uint type, out bool fallback)
        {
            fallback = false;
            string generic = type == RIM_TYPEKEYBOARD ? "Keyboard"
                : type == RIM_TYPEHID ? "Consumer Control"
                : "Mouse";
            if (string.IsNullOrEmpty(devicePath)) { fallback = true; return generic; }

            // 1. HID product string (works for some USB HID devices).
            string hidName = TryGetHidProductString(devicePath);
            if (hidName != null)
                return hidName;

            // 2. Registry: USB parent device name.
            //    HID child devices have generic names ("HID Keyboard Device"),
            //    but the USB parent has the actual product name.
            string regName = TryGetUsbParentDeviceName(devicePath);
            if (regName != null)
                return regName;

            // 3. Registry: device's own entry (PS/2, RDP, etc.)
            string selfName = TryGetRegistryDeviceName(devicePath);
            if (selfName != null)
                return selfName;

            // 4. VID:PID fallback.
            string upper = devicePath.ToUpperInvariant();
            string vid = null, pid = null;

            int vidIdx = upper.IndexOf("VID_");
            if (vidIdx >= 0 && vidIdx + 8 <= upper.Length)
                vid = upper.Substring(vidIdx + 4, 4);

            int pidIdx = upper.IndexOf("PID_");
            if (pidIdx >= 0 && pidIdx + 8 <= upper.Length)
                pid = upper.Substring(pidIdx + 4, 4);

            fallback = true;
            if (vid != null && pid != null)
                return $"{generic} ({vid}:{pid})";

            return generic;
        }

        /// <summary>
        /// Converts a Raw Input device path to a device instance ID and reads
        /// the device's own FriendlyName or DeviceDesc from the registry.
        /// Works for all device types (PS/2, RDP, virtual, etc.).
        /// </summary>
        private static string TryGetRegistryDeviceName(string devicePath)
        {
            string instanceId = DevicePathToInstanceId(devicePath);
            if (instanceId == null) return null;

            return ReadRegistryDeviceName($@"SYSTEM\CurrentControlSet\Enum\{instanceId}");
        }

        /// <summary>
        /// For HID devices (\\?\HID#VID_xxxx&amp;PID_xxxx#...), looks up the USB parent
        /// device (USB\VID_xxxx&amp;PID_xxxx\*) which typically has the actual product name
        /// (e.g., "Corsair K70 RGB" instead of "HID Keyboard Device").
        /// </summary>
        private static string TryGetUsbParentDeviceName(string devicePath)
        {
            try
            {
                string upper = devicePath.ToUpperInvariant();
                if (!upper.Contains("VID_") || !upper.Contains("PID_"))
                    return null;

                int vidIdx = upper.IndexOf("VID_");
                int pidIdx = upper.IndexOf("PID_");
                if (vidIdx < 0 || pidIdx < 0 || vidIdx + 8 > upper.Length || pidIdx + 8 > upper.Length)
                    return null;

                string vid = upper.Substring(vidIdx + 4, 4);
                string pid = upper.Substring(pidIdx + 4, 4);

                // Look up USB parent: HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_xxxx&PID_xxxx
                string usbKey = $@"SYSTEM\CurrentControlSet\Enum\USB\VID_{vid}&PID_{pid}";
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(usbKey);
                if (key == null) return null;

                // Iterate serial number subkeys to find a name.
                foreach (string subkeyName in key.GetSubKeyNames())
                {
                    string name = ReadRegistryDeviceName($@"{usbKey}\{subkeyName}");
                    if (name != null && !IsGenericDeviceName(name))
                        return name;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Reads FriendlyName or DeviceDesc from a registry key under HKLM.
        /// DeviceDesc format: "@input.inf,%string%;Actual Device Name"
        /// — the part after the last semicolon is the human-readable name.
        /// </summary>
        private static string ReadRegistryDeviceName(string regPath)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(regPath);
                if (key == null) return null;

                // Prefer FriendlyName (more specific when present).
                string friendly = key.GetValue("FriendlyName") as string;
                if (!string.IsNullOrWhiteSpace(friendly))
                {
                    string cleaned = CleanDeviceDesc(friendly);
                    if (!string.IsNullOrWhiteSpace(cleaned))
                        return cleaned;
                }

                // Fall back to DeviceDesc.
                string desc = key.GetValue("DeviceDesc") as string;
                if (!string.IsNullOrWhiteSpace(desc))
                {
                    string cleaned = CleanDeviceDesc(desc);
                    if (!string.IsNullOrWhiteSpace(cleaned))
                        return cleaned;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Converts a Raw Input device path to a PnP device instance ID.
        /// Example: \\?\HID#VID_046D&amp;PID_C52B#7&amp;1234&amp;0&amp;0000#{guid}
        ///       → HID\VID_046D&amp;PID_C52B\7&amp;1234&amp;0&amp;0000
        /// </summary>
        private static string DevicePathToInstanceId(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath))
                return null;

            string path = devicePath;

            // Strip \\?\ prefix.
            if (path.StartsWith(@"\\?\"))
                path = path.Substring(4);

            // Remove device interface GUID suffix ({...}).
            int guidIdx = path.LastIndexOf('{');
            if (guidIdx > 0)
                path = path.Substring(0, guidIdx);

            // Replace # with \ (device path uses # as separator).
            path = path.Replace('#', '\\');
            path = path.TrimEnd('\\');

            return string.IsNullOrEmpty(path) ? null : path;
        }

        /// <summary>
        /// Cleans a DeviceDesc or FriendlyName registry value.
        /// Format: "@driver.inf,%string_token%;Human Readable Name"
        /// Returns the part after the last semicolon.
        /// </summary>
        private static string CleanDeviceDesc(string desc)
        {
            if (string.IsNullOrEmpty(desc))
                return null;

            int idx = desc.LastIndexOf(';');
            string result = (idx >= 0 && idx + 1 < desc.Length)
                ? desc.Substring(idx + 1)
                : desc;

            return result.Trim();
        }

        /// <summary>
        /// Returns true if a device name is generic (not useful for identification).
        /// These are Windows default names that don't identify the specific hardware.
        /// </summary>
        private static bool IsGenericDeviceName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string lower = name.ToLowerInvariant();
            return lower.Contains("hid keyboard") ||
                   lower.Contains("hid-compliant") ||
                   lower.Contains("hid mouse") ||
                   lower.Contains("usb input device") ||
                   lower.Contains("usb composite device");
        }

        /// <summary>
        /// Attempts to read the HID product string from a device path.
        /// Returns null if the path is not a HID device or the query fails.
        /// </summary>
        private static string TryGetHidProductString(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath))
                return null;

            try
            {
                IntPtr handle = CreateFile(
                    devicePath,
                    0,  // No access rights needed for HidD_GetProductString
                    3,  // FILE_SHARE_READ | FILE_SHARE_WRITE
                    IntPtr.Zero,
                    3,  // OPEN_EXISTING
                    0,
                    IntPtr.Zero);

                if (handle == IntPtr.Zero || handle == INVALID_HANDLE_VALUE)
                    return null;

                try
                {
                    byte[] buffer = new byte[512];
                    if (HidD_GetProductString(handle, buffer, (uint)buffer.Length))
                    {
                        // Route raw HID product strings through the
                        // sanitizer so embedded nulls / control chars /
                        // garbage bytes from cheap USB descriptors don't
                        // crash XmlSerializer at save time (issue #53).
                        return DeviceNameSanitizer.Clean(
                            Encoding.Unicode.GetString(buffer));
                    }
                    return null;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch
            {
                return null;
            }
        }

        // ─────────────────────────────────────────────
        //  Public API — Per-Device State Access
        // ─────────────────────────────────────────────

        /// <summary>
        /// Sentinel handle for the "All Keyboards" aggregate device.
        /// </summary>
        public static readonly IntPtr AggregateKeyboardHandle = new IntPtr(-99);

        /// <summary>
        /// Sentinel handle for the "All Mice" aggregate device.
        /// Separate from keyboard to avoid cross-type lookup collisions.
        /// </summary>
        public static readonly IntPtr AggregateMouseHandle = new IntPtr(-98);

        /// <summary>
        /// Sentinel handle for the "All Consumer Controls" aggregate device
        /// (issue #168). Next free value after keyboard -99 and mouse -98.
        /// </summary>
        public static readonly IntPtr AggregateConsumerHandle = new IntPtr(-97);

        /// <summary>
        /// Copies the consumer-control button state for a specific device into
        /// the destination array (indexed by ConsumerUsageTable slot). Pass
        /// <see cref="AggregateConsumerHandle"/> for the OR-merged state of all
        /// consumer devices, mirroring <see cref="GetKeyboardState"/>.
        /// </summary>
        public static void GetConsumerState(IntPtr hDevice, bool[] dest, int count)
        {
            int n = Math.Min(count, ConsumerUsageTable.TotalSlots);

            if (hDevice == AggregateConsumerHandle)
            {
                var states = _consumerStatesValues;
                for (int k = 0; k < states.Length; k++)
                {
                    bool[] state = states[k];
                    int m = Math.Min(n, state.Length);
                    for (int i = 0; i < m; i++)
                    {
                        if (state[i])
                            dest[i] = true;
                    }
                }
                return;
            }

            if (_consumerStates.TryGetValue(hDevice, out bool[] devState))
                Array.Copy(devState, dest, Math.Min(n, devState.Length));
            // No input from this device yet: dest stays all-false (default).
        }

        /// <summary>
        /// Copies the keyboard state for a specific device into the destination array.
        /// Pass <see cref="AggregateKeyboardHandle"/> to get the OR-merged state of all keyboards.
        /// </summary>
        public static void GetKeyboardState(IntPtr hDevice, bool[] dest, int count)
        {
            int n = Math.Min(count, 256);

            if (hDevice == AggregateKeyboardHandle)
            {
                // Merge all keyboard states: any key down on any device → true.
                var states = _keyboardStatesValues;
                for (int k = 0; k < states.Length; k++)
                {
                    bool[] state = states[k].Keys;
                    for (int i = 0; i < n; i++)
                    {
                        if (state[i])
                            dest[i] = true;
                    }
                }
                MergedInput.AddKeys(dest, n);
                return;
            }

            if (_keyboardStates.TryGetValue(hDevice, out var keyboard))
                Array.Copy(keyboard.Keys, dest, n);
            // If device hasn't sent any input yet, dest stays all-false (default).
        }

        /// <summary>
        /// Atomically consumes accumulated mouse deltas for a specific device.
        /// Pass <see cref="AggregateKeyboardHandle"/> or <see cref="AggregateMouseHandle"/> to consume summed deltas from all mice.
        /// </summary>
        public static void ConsumeMouseDelta(IntPtr hDevice, out int dx, out int dy)
        {
            if (hDevice == AggregateMouseHandle)
            {
                dx = (int)Interlocked.Exchange(ref _aggregateMouseState.DeltaX, 0);
                dy = (int)Interlocked.Exchange(ref _aggregateMouseState.DeltaY, 0);
                return;
            }

            if (_mouseStates.TryGetValue(hDevice, out MouseDeviceState state))
            {
                dx = (int)Interlocked.Exchange(ref state.DeltaX, 0);
                dy = (int)Interlocked.Exchange(ref state.DeltaY, 0);
            }
            else
            {
                dx = 0;
                dy = 0;
            }
        }

        /// <summary>
        /// Atomically consumes accumulated scroll wheel delta for a specific device.
        /// </summary>
        public static int ConsumeMouseScroll(IntPtr hDevice)
        {
            if (hDevice == AggregateMouseHandle)
                return (int)Interlocked.Exchange(ref _aggregateMouseState.ScrollDelta, 0);
            if (_mouseStates.TryGetValue(hDevice, out MouseDeviceState state))
                return (int)Interlocked.Exchange(ref state.ScrollDelta, 0);
            return 0;
        }

        /// <summary>
        /// Atomically consumes the sideways wheel's accumulated units for a
        /// specific device (RI_MOUSE_HWHEEL, positive to the right), as
        /// <see cref="ConsumeMouseScroll"/> does the wheel's (#600).
        /// </summary>
        public static int ConsumeMouseScrollH(IntPtr hDevice)
        {
            if (hDevice == AggregateMouseHandle)
                return (int)Interlocked.Exchange(ref _aggregateMouseState.ScrollDeltaH, 0);
            if (_mouseStates.TryGetValue(hDevice, out MouseDeviceState state))
                return (int)Interlocked.Exchange(ref state.ScrollDeltaH, 0);
            return 0;
        }

        /// <summary>
        /// Copies mouse button states for a specific device.
        /// Pass <see cref="AggregateMouseHandle"/> to get OR-merged buttons from all mice.
        /// </summary>
        public static void GetMouseButtons(IntPtr hDevice, bool[] dest)
        {
            int n = Math.Min(dest.Length, 5);

            if (hDevice == AggregateMouseHandle)
            {
                // Merge at READ time over the live per-device states, the way
                // the keyboard aggregate does. The packet-time bitmask this
                // used to copy was last-writer-wins, not the OR this method
                // documents: one mouse's button-up cleared the shared bit while
                // another mouse was still holding that button. It also had no
                // way back down after an unplug, so a device that vanished
                // mid-press left the bit asserted with nothing left to clear it.
                // Clear first. The branch below overwrites dest wholesale via
                // Array.Copy, and the sole caller reuses one field buffer
                // across polls without clearing it, so an OR that merely adds
                // trues would latch a released button forever.
                Array.Clear(dest, 0, n);
                var states = _mouseStatesValues;
                for (int k = 0; k < states.Length; k++)
                {
                    bool[] buttons = states[k].Buttons;
                    for (int i = 0; i < n; i++)
                    {
                        if (buttons[i])
                            dest[i] = true;
                    }
                }
                MergedInput.AddButtons(dest, n);
                // The buttons held when the mice were listened to again,
                // which no record has pressed or released since.
                for (int i = 0; i < n; i++)
                    if (_seededButtons[i]) dest[i] = true;
                return;
            }

            if (_mouseStates.TryGetValue(hDevice, out MouseDeviceState state))
                Array.Copy(state.Buttons, dest, n);
            else if (hDevice == _seededMouse && hDevice != IntPtr.Zero)
                Array.Clear(dest, 0, n);
            // The one mouse listed at the resume holds what was held then.
            if (hDevice == _seededMouse && hDevice != IntPtr.Zero)
                for (int i = 0; i < n; i++)
                    if (_seededButtons[i]) dest[i] = true;
        }

        // ─────────────────────────────────────────────
        //  Message Pump Thread
        // ─────────────────────────────────────────────

        private static void MessagePumpThread()
        {
            // Assign the WndProc delegate exactly ONCE and keep it rooted for
            // the process lifetime. The window class "PadForgeRawInput" is
            // process-global and is never unregistered (Stop only destroys the
            // window), so its lpfnWndProc permanently points at THIS delegate's
            // thunk. Reassigning on a later Start() (engine Stop→Start) would
            // drop the only managed root to the original delegate; once GC
            // collected it, the next WM_INPUT into the reused class would call
            // a freed thunk → access violation. `??=` keeps the original alive.
            _wndProcDelegate ??= WndProc;
            IntPtr hInstance = GetModuleHandleW(null);
            string className = "PadForgeRawInput";
            IntPtr classNamePtr = Marshal.StringToHGlobalUni(className);

            try
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
                    hInstance = hInstance,
                    lpszClassName = classNamePtr
                };

                ushort atom = RegisterClassExW(ref wc);

                // Use atom if registration succeeded, otherwise reuse the
                // existing class by name (ERROR_CLASS_ALREADY_EXISTS after
                // a previous Start/Stop cycle).
                IntPtr classId = atom != 0 ? (IntPtr)atom : classNamePtr;

                _hwnd = CreateWindowExW(
                    0, classId, null, 0,
                    0, 0, 0, 0,
                    HWND_MESSAGE, IntPtr.Zero, hInstance, IntPtr.Zero);

                if (_hwnd == IntPtr.Zero)
                {
                    _startFailure = "Windows did not make its message window";
                    _running = false;
                    return;
                }

                var devices = new RAWINPUTDEVICE[]
                {
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = HID_USAGE_PAGE_GENERIC,
                        usUsage = HID_USAGE_GENERIC_KEYBOARD,
                        dwFlags = RIDEV_INPUTSINK,
                        hwndTarget = _hwnd
                    },
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = HID_USAGE_PAGE_GENERIC,
                        usUsage = HID_USAGE_GENERIC_MOUSE,
                        dwFlags = RIDEV_INPUTSINK,
                        hwndTarget = _hwnd
                    },
                    // Consumer Control (issue #168): same hidden window, same
                    // pump thread. RIDEV_NOLEGACY is a keyboard/mouse-only
                    // flag and is deliberately absent here.
                    // RIDEV_DEVNOTIFY on the HID collections: their removal
                    // drops what a handle holds (OnDeviceChange), as SDL's raw
                    // input reader registers its controllers
                    // (SDL_rawinputjoystick.c, RAWINPUT_RegisterNotifications).
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = HID_USAGE_PAGE_CONSUMER,
                        usUsage = HID_USAGE_CONSUMER_CONTROL,
                        dwFlags = RIDEV_INPUTSINK | RIDEV_DEVNOTIFY,
                        hwndTarget = _hwnd
                    },
                    // Joysticks, game pads and multi-axis controllers (#600):
                    // a trackball's or a spinner's relative values, which
                    // RelativeHidAxes adds up from the reports themselves.
                    // DirectInput, through which SDL reads such a device,
                    // hands only the last report's value. Raw Input reads
                    // beside DirectInput and takes nothing from it.
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = HID_USAGE_PAGE_GENERIC,
                        usUsage = HID_USAGE_GENERIC_JOYSTICK,
                        dwFlags = RIDEV_INPUTSINK | RIDEV_DEVNOTIFY,
                        hwndTarget = _hwnd
                    },
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = HID_USAGE_PAGE_GENERIC,
                        usUsage = HID_USAGE_GENERIC_GAMEPAD,
                        dwFlags = RIDEV_INPUTSINK | RIDEV_DEVNOTIFY,
                        hwndTarget = _hwnd
                    },
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = HID_USAGE_PAGE_GENERIC,
                        usUsage = HID_USAGE_GENERIC_MULTI_AXIS,
                        dwFlags = RIDEV_INPUTSINK | RIDEV_DEVNOTIFY,
                        hwndTarget = _hwnd
                    }
                };

                if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                {
                    _startFailure = "Windows refused its Raw Input registration of keyboards, mice, consumer controls, joysticks, game pads and multi-axis controllers";
                    DestroyWindow(_hwnd);
                    _hwnd = IntPtr.Zero;
                    _running = false;
                    return;
                }

                // The mice and the keyboards were registered with the rest. A
                // pause asked for before the window existed posted nothing, so
                // it is applied here, and a later one arrives as WM_APP_LISTEN.
                _mouseRegistered = _keyboardRegistered = true;
                ApplyMouseListening(_hwnd);
                ApplyKeyboardListening(_hwnd);

                InputHookManager.WinEventProc desktopProc = (_, _, _, _, _, _, _) => OnDesktopSwitch(InputHookManager.IsHeldNow);
                IntPtr desktopHook = InputHookManager.WatchDesktop(desktopProc);

                // The game controllers present now, read here on the pump so
                // the polling thread that opens one never lists a device
                // (RelativeHidAxes.LeftOutRelative). The ones that arrive
                // later come through WM_INPUT_DEVICE_CHANGE.
                RelativeHidAxes.LearnPresent();

                while (_running && GetMessageW(out MSG msg, IntPtr.Zero, 0, 0))
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }

                InputHookManager.UnwatchDesktop(desktopHook);
                GC.KeepAlive(desktopProc);
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
            finally
            {
                Marshal.FreeHGlobal(classNamePtr);
            }
        }

        // ─────────────────────────────────────────────
        //  Window Procedure
        // ─────────────────────────────────────────────

        private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            LoopWakes.Mark(LoopWakes.Site.RawInputMessage);
            if (msg == WM_INPUT)
            {
                ProcessRawInput(lParam);
                return IntPtr.Zero;
            }
            if (msg == WM_INPUT_DEVICE_CHANGE)
            {
                OnDeviceChange((long)wParam, lParam);
                return IntPtr.Zero;
            }
            if (msg is WM_APP_LISTEN or WM_TIMER)
            {
                if (msg == WM_TIMER) KillTimer(hWnd, wParam);
                ApplyMouseListening(hWnd);
                ApplyKeyboardListening(hWnd);
                return IntPtr.Zero;
            }
            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        /// <summary>A HID collection arrived or left (RIDEV_DEVNOTIFY): an
        /// arrival is read for its relative values, and a removal drops all
        /// the handle held, its layout and preparsed data, its consumer keys
        /// and their preparsed data, as SDL deletes a removed device
        /// (SDL_rawinputjoystick.c, RAWINPUT_WindowProc). Pump thread, which
        /// is the only reader of the preparsed data.</summary>
        internal static void OnDeviceChange(long change, IntPtr hDevice)
        {
            if (change == GIDC_ARRIVAL)
            {
                RelativeHidAxes.LayoutFor(hDevice);
                return;
            }
            if (change != GIDC_REMOVAL) return;
            RelativeHidAxes.Forget(hDevice);
            if (_consumerPreparsed.TryRemove(hDevice, out IntPtr preparsed) && preparsed != IntPtr.Zero)
                (ConsumerFreeSeam ?? Marshal.FreeHGlobal)(preparsed);
            _isConsumerHandle.TryRemove(hDevice, out _);
            _consumerMaxUsages.TryRemove(hDevice, out _);
            _ownVirtual.TryRemove(hDevice, out _);
            // Its held keys go too, so none stays pressed.
            if (_consumerStates.TryRemove(hDevice, out _))
                _consumerStatesValues = System.Linq.Enumerable.ToArray(_consumerStates.Values);
        }

        /// <summary>Frees a consumer collection's preparsed block in place of
        /// FreeHGlobal, for a test.</summary>
        internal static Action<IntPtr> ConsumerFreeSeam { get; set; }

        /// <summary>Puts a consumer collection's preparsed block in, for a
        /// test.</summary>
        internal static void PutConsumerPreparsedForTest(IntPtr hDevice, IntPtr preparsed)
            => _consumerPreparsed[hDevice] = preparsed;

        /// <summary>Puts held consumer keys in for a handle, for a test.</summary>
        internal static void PutConsumerStateForTest(IntPtr hDevice, bool[] keys)
        {
            _consumerStates[hDevice] = keys;
            _consumerStatesValues = System.Linq.Enumerable.ToArray(_consumerStates.Values);
        }

        /// <summary>True while a handle has consumer keys kept, for a test.</summary>
        internal static bool HasConsumerStateForTest(IntPtr hDevice) => _consumerStates.ContainsKey(hDevice);

        /// <summary>True while a consumer collection's preparsed block is
        /// kept, for a test.</summary>
        internal static bool HasConsumerPreparsedForTest(IntPtr hDevice) => _consumerPreparsed.ContainsKey(hDevice);

        // ─────────────────────────────────────────────
        //  Raw Input Processing (per-device)
        // ─────────────────────────────────────────────

        [ThreadStatic]
        private static byte[] _rawInputBuffer;

        private static void ProcessRawInput(IntPtr lParam)
        {
            uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            uint size = 0;

            GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
            if (size == 0) return;

            if (_rawInputBuffer == null || _rawInputBuffer.Length < (int)size)
                _rawInputBuffer = new byte[(int)size];

            GCHandle handle = GCHandle.Alloc(_rawInputBuffer, GCHandleType.Pinned);
            try
            {
                IntPtr pBuffer = handle.AddrOfPinnedObject();
                uint written = GetRawInputData(lParam, RID_INPUT, pBuffer, ref size, headerSize);
                if (written == unchecked((uint)-1)) return;

                var header = Marshal.PtrToStructure<RAWINPUTHEADER>(pBuffer);
                IntPtr dataPtr = IntPtr.Add(pBuffer, (int)headerSize);
                IntPtr hDevice = header.hDevice;

                if (header.dwType == RIM_TYPEKEYBOARD)
                {
                    var kb = Marshal.PtrToStructure<RAWKEYBOARD>(dataPtr);
                    ApplyKeyboardRecord(hDevice, kb.MakeCode, kb.Flags, kb.VKey, kb.ExtraInformation);
                }
                else if (header.dwType == RIM_TYPEMOUSE)
                {
                    var mouse = Marshal.PtrToStructure<RAWMOUSE>(dataPtr);
                    ApplyMouseRecord(hDevice, mouse.usFlags, mouse.usButtonFlags, mouse.usButtonData,
                        mouse.lLastX, mouse.lLastY, mouse.ulExtraInformation);
                }
                else if (header.dwType == RIM_TYPEHID)
                {
                    // A game controller's relative values (#600), then a
                    // Consumer Control's keys. Each passes over a handle
                    // that is not its kind. A recording that compares the
                    // collection with PadForge's reading keeps its newest
                    // reports (#600 item 32).
                    RelativeHidAxes.Process(hDevice, dataPtr);
                    ProcessConsumerInput(hDevice, dataPtr);
                    RawReportTap.Take(hDevice, dataPtr, written > headerSize ? (int)Math.Min(written - headerSize, (uint)int.MaxValue) : 0);
                }
            }
            finally
            {
                handle.Free();
            }
        }

        /// <summary>One mouse record into its device's state and the merged
        /// mouse's. Pump thread only. Split from the dispatch so it runs
        /// without Raw Input.</summary>
        internal static void ApplyMouseRecord(IntPtr hDevice, ushort usFlags, ushort buttonFlags,
            ushort buttonData, int lastX, int lastY, uint extraInformation)
        {
            // Any record that presses or releases a button ends what the
            // resume read of it, PadForge's own output included.
            if (buttonFlags != 0) EndSeeds(buttonFlags);

            // PadForge's own mouse output (InputHookManager.OutputTag) is no
            // input: the merged mouse must not read it back. Nor is a report of
            // its own virtual HID mouse, which carries no tag, or a click made
            // of its own touch (OwnTouch).
            if (extraInformation == PadForge.Engine.Common.InputHookManager.OutputTagValue
                || PadForge.Engine.Common.OwnTouch.Made(extraInformation)
                || IsOwnVirtualDevice(hDevice))
                return;

            // While another PC has the mouse, it moves, turns and presses
            // nothing here. What was held before still comes up.
            if (InputHookManager.Capture.Runs)
            {
                // A finger or a pen on this PC's screen is no mouse.
                if (!OwnTouch.IsTouch(extraInformation)) MoveThere(usFlags, lastX, lastY);
                buttonFlags &= RI_MOUSE_LEFT_BUTTON_UP | RI_MOUSE_RIGHT_BUTTON_UP | RI_MOUSE_MIDDLE_BUTTON_UP | RI_MOUSE_BUTTON_4_UP | RI_MOUSE_BUTTON_5_UP;
                (usFlags, lastX, lastY) = (0, 0, 0);
            }

            // Skip the motion of absolute-mode reports. Per the
            // Raw Input spec, MOUSE_MOVE_ABSOLUTE (usFlags bit 0)
            // means lLastX/lLastY are absolute coordinates in
            // 0..65535 over the active region, not relative
            // deltas. RDP's virtual mouse, Wacom tablets in
            // absolute mode, and some KVMs send these.
            // PadForge uses RawInput as a delta source for
            // gamepad-mapping aim and scroll. Added as a delta,
            // a 0..65535 jump produces wild spurious motion.
            // Skip only the DELTA, not the whole packet. This used to
            // `return` outright, which also threw away the button and
            // wheel state carried in the SAME report, so an
            // absolute-mode pointer (RDP's virtual mouse, a VM's guest
            // additions, a tablet, some KVMs) lost its clicks and its
            // scroll entirely rather than just its bogus jump. The
            // reasoning above applies to lLastX/lLastY and to nothing
            // else in this structure.
            bool absoluteMove = (usFlags & 1) != 0;

            // The mouse hook is told no device, so it asks who moved last and
            // whose wheel turned.
            if (absoluteMove || lastX != 0 || lastY != 0)
                MouseMotionConsume.NoteMove(hDevice, absoluteMove);

            MouseDeviceState state = _mouseStates.GetOrAdd(hDevice, _ => new MouseDeviceState());
            if (_mouseStatesValues.Length != _mouseStates.Count)
                _mouseStatesValues = System.Linq.Enumerable.ToArray(_mouseStates.Values);

            if (!absoluteMove)
            {
                if (lastX != 0)
                {
                    Interlocked.Add(ref state.DeltaX, lastX);
                    Interlocked.Add(ref _aggregateMouseState.DeltaX, lastX);
                    Interlocked.Add(ref _tapX, lastX);
                }
                if (lastY != 0)
                {
                    Interlocked.Add(ref state.DeltaY, lastY);
                    Interlocked.Add(ref _aggregateMouseState.DeltaY, lastY);
                    Interlocked.Add(ref _tapY, lastY);
                }
            }

            ushort flags = buttonFlags;
            if ((flags & RI_MOUSE_LEFT_BUTTON_DOWN) != 0) { state.Buttons[0] = true; _aggregateMouseState.Buttons[0] = true; }
            if ((flags & RI_MOUSE_LEFT_BUTTON_UP) != 0) { state.Buttons[0] = false; _aggregateMouseState.Buttons[0] = false; }
            if ((flags & RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0) { state.Buttons[1] = true; _aggregateMouseState.Buttons[1] = true; }
            if ((flags & RI_MOUSE_MIDDLE_BUTTON_UP) != 0) { state.Buttons[1] = false; _aggregateMouseState.Buttons[1] = false; }
            if ((flags & RI_MOUSE_RIGHT_BUTTON_DOWN) != 0) { state.Buttons[2] = true; _aggregateMouseState.Buttons[2] = true; }
            if ((flags & RI_MOUSE_RIGHT_BUTTON_UP) != 0) { state.Buttons[2] = false; _aggregateMouseState.Buttons[2] = false; }
            if ((flags & RI_MOUSE_BUTTON_4_DOWN) != 0) { state.Buttons[3] = true; _aggregateMouseState.Buttons[3] = true; }
            if ((flags & RI_MOUSE_BUTTON_4_UP) != 0) { state.Buttons[3] = false; _aggregateMouseState.Buttons[3] = false; }
            if ((flags & RI_MOUSE_BUTTON_5_DOWN) != 0) { state.Buttons[4] = true; _aggregateMouseState.Buttons[4] = true; }
            if ((flags & RI_MOUSE_BUTTON_5_UP) != 0) { state.Buttons[4] = false; _aggregateMouseState.Buttons[4] = false; }

            // A wheel's units are kept whole: a fine-scrolling wheel sends
            // steps smaller than a notch's 120 (WHEEL_DELTA), which add up
            // to the same total.
            if ((flags & RI_MOUSE_WHEEL) != 0)
            {
                short delta = (short)buttonData;
                Interlocked.Add(ref state.ScrollDelta, delta);
                Interlocked.Add(ref _aggregateMouseState.ScrollDelta, delta);
                Interlocked.Add(ref _tapWheel, delta);
                MouseMotionConsume.NoteWheel(hDevice, delta > 0
                    ? MouseParts.WheelUp : MouseParts.WheelDown);
            }
            // The sideways wheel (or a tilted wheel), right positive. The
            // report's usButtonData holds the delta of the wheel it flags.
            if ((flags & RI_MOUSE_HWHEEL) != 0)
            {
                short delta = (short)buttonData;
                Interlocked.Add(ref state.ScrollDeltaH, delta);
                Interlocked.Add(ref _aggregateMouseState.ScrollDeltaH, delta);
                Interlocked.Add(ref _tapWheelH, delta);
                MouseMotionConsume.NoteWheel(hDevice, delta > 0
                    ? MouseParts.WheelRight : MouseParts.WheelLeft);
            }
        }

        // Where a pointer that reports places was last, in pixels. Pump thread.
        private static volatile bool _isPlaced;
        private static int _placeX, _placeY;

        /// <summary>Hands a mouse's motion to the PC that has it. A remote
        /// control program, a tablet and a virtual PC's mouse report places, 0
        /// to 65535 across the screen (RAWMOUSE). What the other PC gets of them
        /// is the way between two places in this screen's pixels, as SDL makes
        /// it (SDL_windowsevents.c, WIN_HandleRawMouseInput).</summary>
        private static void MoveThere(ushort usFlags, int x, int y)
        {
            if ((usFlags & MOUSE_MOVE_ABSOLUTE) != 0)
            {
                bool all = (usFlags & MOUSE_VIRTUAL_DESKTOP) != 0;
                (x, y) = (Pixels(x, all ? SM_CXVIRTUALSCREEN : SM_CXSCREEN), Pixels(y, all ? SM_CYVIRTUALSCREEN : SM_CYSCREEN));
                (int fromX, int fromY) = _isPlaced ? (_placeX, _placeY) : (x, y);
                (_placeX, _placeY, _isPlaced) = (x, y, true);
                (x, y) = (x - fromX, y - fromY);
            }
            if (x != 0 || y != 0) InputHookManager.Capture.Moved(x, y);

            static int Pixels(int at, int metric) => (int)((long)at * (ScreenSizeSeam ?? GetSystemMetrics)(metric) / 65535);
        }

        /// <summary>Test seam: the screen's size by the number of its metric.
        /// Null asks Windows.</summary>
        internal static Func<int, int> ScreenSizeSeam;

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        private const ushort MOUSE_MOVE_ABSOLUTE = 1, MOUSE_VIRTUAL_DESKTOP = 2;
        private const int SM_CXSCREEN = 0, SM_CYSCREEN = 1, SM_SWAPBUTTON = 23, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

        /// <summary>The make code of a keyboard overrun record (RAWKEYBOARD).</summary>
        private const ushort KeyboardOverrunMakeCode = 0xFF;

        /// <summary>One keyboard record into its device's key state, unless the
        /// record belongs to an iCade or is no key. Pump thread only.</summary>
        internal static void ApplyKeyboardRecord(IntPtr hDevice, ushort makeCode, ushort flags, ushort vKey,
            uint extraInformation = 0)
        {
            bool isDown = (flags & RI_KEY_BREAK) == 0;
            bool isE0 = (flags & RI_KEY_E0) != 0;
            // The make code without its break bit, which the On-Screen
            // Keyboard sets on its records (RawInputDeviceKeyboard.cpp
            // 239-244), so its Shift lands on a side.
            int make = makeCode & 0x7F;

            // Windows lets go of Shift for a key of the number pad (NumberPad),
            // whoever pressed it. The record has that key's make code. When Windows
            // presses Shift again, it is that of whatever key is next. A program can
            // send a Shift with no make code at all.
            if (vKey == 0x10 && makeCode != KeyboardOverrunMakeCode && make != 0)
            {
                bool isMadeUp = make is not (0x2A or 0x36) && (_isShiftLetGo || NumberPad.Has(make, isE0));
                _isShiftLetGo = isMadeUp && !_isShiftLetGo;
                if (isMadeUp) return;
            }
            // A key of PadForge's own virtual HID keyboard is the slot's
            // output, and no keyboard state, merged or not, reads it back.
            if (IsOwnVirtualDevice(hDevice))
                return;

            // The iCade driver sees every record first, as the fork's driver
            // does (SDL_windowsevents.c, WIN_HandleRawKeyboardInput).
            if (ClaimedByICade(hDevice, makeCode, flags))
                return;

            // No key: PadForge's own output (InputHookManager.OutputTag), an
            // overrun, or a record with no VKey, which is half of an escaped
            // sequence, such as the fake Shift around PrintScreen. Microsoft's
            // RAWKEYBOARD sample and RawInputDemo's keyboard handler drop the
            // last two (RawInputDeviceKeyboard.cpp 228-235).
            if (extraInformation == PadForge.Engine.Common.InputHookManager.OutputTagValue
                || makeCode == KeyboardOverrunMakeCode || vKey >= 0xFF)
                return;

            var keyboard = _keyboardStates.GetOrAdd(hDevice, _ => new KeyboardDeviceState());
            if (_keyboardStatesValues.Length != _keyboardStates.Count)
                _keyboardStatesValues = System.Linq.Enumerable.ToArray(_keyboardStates.Values);

            // The hook's codes for the key. Here Num Lock and the right Shift come
            // without their flag, and Pause with the code of Ctrl. What Ctrl makes of
            // Num Lock is a Pause with the code of Num Lock.
            (int scan, bool isExtended) = (vKey, make) switch
            {
                (0x90 or 0x13, 0x45) or (0x10, 0x36) => (make, true),
                (0x13, 0x1D) => (0x45, false),
                _ => (make, isE0),
            };
            bool isInjected = hDevice == IntPtr.Zero;
            int place = InputCapture.PlaceOf(vKey, (uint)scan, isExtended, isInjected);
            // The hook knows of a key that it holds back, and of a Shift that it
            // does. Nothing of them comes here.
            int name = InputHookManager.HeldBackAt(place);
            if (name == 0) name = NumberPad.NameOf(vKey, scan, isExtended, isDown && (_isShiftLetGo || InputHookManager.IsShiftLetGo));
            int key = keyboard.Held.Take(place, name, isDown);
            InputHookManager.WentPast(key, vKey, (uint)scan, isExtended, isDown, isInjected);
            // One that went down just before the keyboards were the hook's
            // alone (ListensToKeyboards) is pressed for no mapping while another
            // PC has them.
            keyboard.Keys[key] = isDown && !InputHookManager.Capture.Runs;
        }

        // Windows has let go of the Shift that the user holds. Pump thread.
        private static bool _isShiftLetGo;

        /// <summary>The keyboard state index of Numpad Enter. Windows reports
        /// it as VK_RETURN, the main Enter key's code, with the E0 prefix, so
        /// it is kept apart at 0x88, a code Windows leaves unassigned.</summary>
        internal const int NumpadEnterKey = 0x88;

        /// <summary>The keyboard state index of a key from its virtual-key
        /// code, scan code and E0 prefix: the left or right code of a
        /// modifier reported neutral, Numpad Enter apart from Enter, and
        /// every other key at its own code. The low-level hook numbers what it
        /// swallows through this same table, so a mapping, the suppression
        /// set and the swallowed key's state name a key alike (#486). The
        /// lookup is hardcoded by scan code and E0, since MapVirtualKey is
        /// unreliable for this across Windows versions.</summary>
        internal static int KeyIndex(int vk, int makeCode, bool e0) => (vk, makeCode, e0) switch
        {
            (0x10, 0x2A, _) => 0xA0,   // LShift (scan 0x2A)
            (0x10, 0x36, _) => 0xA1,   // RShift (scan 0x36)
            (0x11, _, false) => 0xA2,  // LCtrl  (scan 0x1D, no E0)
            (0x11, _, true)  => 0xA3,  // RCtrl  (scan 0x1D + E0)
            (0x12, _, false) => 0xA4,  // LAlt   (scan 0x38, no E0)
            (0x12, _, true)  => 0xA5,  // RAlt   (scan 0x38 + E0)
            (0x0D, _, true)  => NumpadEnterKey, // Numpad Enter (VK_RETURN + E0)
            _ => vk,
        };

        /// <summary>True when SDL's iCade driver decodes the keyboard, which
        /// makes the record the iCade joystick's. The driver identifies a new
        /// keyboard 300 ms and 2 s after it arrives, so a letter pressed
        /// before that and released after would stay down here: the first
        /// claim for a handle clears what the handle holds. A handle the
        /// driver stops claiming, because the device left its list or a hint
        /// turned it off, is an ordinary keyboard again from that record on.
        /// Injected input arrives with handle 0 and is never an iCade.</summary>
        private static bool ClaimedByICade(IntPtr hDevice, ushort makeCode, ushort flags)
        {
            if (hDevice == IntPtr.Zero)
                return false;
            if (!ICadeFeed(hDevice, makeCode, flags))
            {
                _iCadeKeyboards.TryRemove(hDevice, out _);
                return false;
            }
            if (_iCadeKeyboards.TryAdd(hDevice, 0) && _keyboardStates.TryGetValue(hDevice, out var held))
                held.LetGo();
            return true;
        }

        // ─────────────────────────────────────────────
        //  Consumer Control processing (issue #168)
        // ─────────────────────────────────────────────

        /// <summary>Scratch usage buffer for HidP_GetUsages, pump-thread only.
        /// Grown to each handle's HidP-reported max usage-list length so a
        /// report never overflows it and gets silently dropped.</summary>
        [ThreadStatic]
        private static ushort[] _consumerUsageBuffer;

        /// <summary>Per-handle max simultaneous consumer usages, from
        /// HidP_MaxUsageListLength. Sizes the scratch buffer so the
        /// BUFFER_TOO_SMALL path (which drops the whole report) can't fire.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, int> _consumerMaxUsages = new();

        private static void ProcessConsumerInput(IntPtr hDevice, IntPtr dataPtr)
        {
            // Gate: only Consumer Control collections (page 0x0C usage 0x01).
            // Verdict cached per handle via RIDI_DEVICEINFO.
            if (!_isConsumerHandle.GetOrAdd(hDevice, IsConsumerControlHandle))
                return;
            // A virtual keyboard's media keys are a slot's output.
            if (IsOwnVirtualDevice(hDevice))
                return;

            IntPtr preparsed = _consumerPreparsed.GetOrAdd(hDevice, FetchPreparsedData);
            if (preparsed == IntPtr.Zero)
                return;

            // RAWHID layout at dataPtr: dwSizeHid (uint), dwCount (uint),
            // then dwCount raw reports of dwSizeHid bytes each.
            int sizeHid = Marshal.ReadInt32(dataPtr);
            int count = Marshal.ReadInt32(dataPtr, 4);
            if (sizeHid <= 0 || count <= 0)
                return;
            IntPtr reportPtr = IntPtr.Add(dataPtr, 8);

            bool[] state = _consumerStates.GetOrAdd(
                hDevice, _ => new bool[ConsumerUsageTable.TotalSlots]);
            if (_consumerStatesValues.Length != _consumerStates.Count)
                _consumerStatesValues = System.Linq.Enumerable.ToArray(_consumerStates.Values);

            // Size the scratch buffer to what HidP says this collection can
            // report at once (min 64), so an oversized frame is parsed, not
            // dropped whole.
            int maxUsages = _consumerMaxUsages.GetOrAdd(hDevice, h =>
            {
                uint max = HidP_MaxUsageListLength(HidP_Input, HID_USAGE_PAGE_CONSUMER, preparsed);
                return System.Math.Max(64, (int)max);
            });
            if (_consumerUsageBuffer == null || _consumerUsageBuffer.Length < maxUsages)
                _consumerUsageBuffer = new ushort[maxUsages];

            // Process every report in the batch in order, the same loop the
            // proven PTP reader runs over RAWHID batches. Each consumer report
            // carries the FULL currently-held usage set, so each one rebuilds
            // the device's state from scratch (state, not edges: treating
            // reports as press events would latch buttons forever).
            for (int r = 0; r < count; r++)
            {
                IntPtr report = IntPtr.Add(reportPtr, r * sizeHid);
                uint usageCount = (uint)_consumerUsageBuffer.Length;
                uint hr = HidP_GetUsages(HidP_Input, HID_USAGE_PAGE_CONSUMER, 0,
                    _consumerUsageBuffer, ref usageCount, preparsed,
                    report, (uint)sizeHid);
                // A report for a different report ID in the same collection is
                // not ours; skip it without disturbing state.
                if (hr == HIDP_STATUS_INCOMPATIBLE_REPORT_ID)
                    continue;
                // Any other failure means we can't read this (newest) frame.
                // Release rather than latch: a dropped momentary button self-
                // heals on the next report, a stuck one does not. This also
                // stops a failed LAST report from holding a stale held-set.
                if (hr != HIDP_STATUS_SUCCESS)
                {
                    System.Array.Clear(state, 0, state.Length);
                    continue;
                }

                System.Array.Clear(state, 0, state.Length);
                // The media keys are the other PC's too while it has the
                // keyboard.
                if (InputHookManager.Capture.Runs) continue;
                for (int i = 0; i < (int)usageCount; i++)
                {
                    int slot = ResolveConsumerSlot(_consumerUsageBuffer[i]);
                    if (slot >= 0 && slot < state.Length)
                        state[slot] = true;
                }
            }
        }

        private static int ResolveConsumerSlot(ushort usage)
        {
            int idx = ConsumerUsageTable.IndexOf(usage);
            if (idx >= 0) return idx;

            if (_dynamicUsageSlots.TryGetValue(usage, out int dyn))
                return dyn;

            lock (_dynamicSlotLock)
            {
                if (_dynamicUsageSlots.TryGetValue(usage, out dyn))
                    return dyn;
                if (_nextDynamicSlot >= ConsumerUsageTable.TotalSlots)
                    return -1; // slack exhausted, ignore the oddball usage
                dyn = _nextDynamicSlot++;
                _dynamicUsageSlots[usage] = dyn;
                return dyn;
            }
        }

        private static bool IsConsumerControlHandle(IntPtr hDevice)
        {
            try
            {
                uint size = (uint)Marshal.SizeOf<RID_DEVICE_INFO>();
                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    Marshal.WriteInt32(buffer, (int)size); // cbSize
                    uint written = GetRawInputDeviceInfoW(hDevice, RIDI_DEVICEINFO, buffer, ref size);
                    if (written == unchecked((uint)-1) || written == 0)
                        return false;
                    var info = Marshal.PtrToStructure<RID_DEVICE_INFO>(buffer);
                    return info.dwType == RIM_TYPEHID
                        && info.hid.usUsagePage == HID_USAGE_PAGE_CONSUMER
                        && info.hid.usUsage == HID_USAGE_CONSUMER_CONTROL;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Fetches preparsed HID data for a handle (caller caches).
        /// Mirrors PrecisionTouchpadReader's fetch. Returns IntPtr.Zero on
        /// failure; buffers are freed in Stop().</summary>
        private static IntPtr FetchPreparsedData(IntPtr hDevice)
        {
            try
            {
                uint ppSize = 0;
                GetRawInputDeviceInfoW(hDevice, RIDI_PREPARSEDDATA, IntPtr.Zero, ref ppSize);
                if (ppSize == 0) return IntPtr.Zero;
                IntPtr ppData = Marshal.AllocHGlobal((int)ppSize);
                if (GetRawInputDeviceInfoW(hDevice, RIDI_PREPARSEDDATA, ppData, ref ppSize) == unchecked((uint)-1))
                {
                    Marshal.FreeHGlobal(ppData);
                    return IntPtr.Zero;
                }
                return ppData;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private const int HidP_Input = 0;
        private const uint HIDP_STATUS_SUCCESS = 0x00110000;
        private const uint HIDP_STATUS_INCOMPATIBLE_REPORT_ID = 0xC0110100;

        [DllImport("hid.dll")]
        private static extern uint HidP_GetUsages(
            int ReportType, ushort UsagePage, ushort LinkCollection,
            [Out] ushort[] UsageList, ref uint UsageLength, IntPtr PreparsedData,
            IntPtr Report, uint ReportLength);

        [DllImport("hid.dll")]
        private static extern uint HidP_MaxUsageListLength(
            int ReportType, ushort UsagePage, IntPtr PreparsedData);
    }
}
