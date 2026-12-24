using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace PadForge.Engine.Common
{
    /// <summary>
    /// Manages WH_KEYBOARD_LL and WH_MOUSE_LL low-level hooks for suppressing
    /// mapped inputs from keyboards and mice: the keys and buttons in the
    /// active suppression sets, and the movement and wheel turns
    /// <see cref="MouseMotionConsume"/> holds. All other input passes through.
    ///
    /// <para>A key the hook eats reaches no program. A mouse event it eats
    /// still reaches the programs that read Raw Input
    /// (<see cref="MouseMotionConsume"/>).</para>
    ///
    /// <para>While another PC is watched and has this one's keyboard and mouse
    /// (<see cref="Capture"/>), the same two hooks keep all of it from this
    /// PC.</para>
    ///
    /// Hooks require a thread with a message pump. This class creates its own
    /// dedicated thread with a GetMessage loop.
    /// </summary>
    public class InputHookManager : IDisposable
    {
        // ─────────────────────────────────────────────
        //  P/Invoke
        // ─────────────────────────────────────────────

        private delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

        /// <summary>Set by the test assembly for the life of its process
        /// (PadForge.Tests DesktopInputOffLimits), never by the app. The
        /// desktop a test host runs on is its owner's: a keystroke, a click
        /// or a cursor move a test injected lands in whatever program has
        /// the focus, and a low-level hook puts the test host on the path of
        /// every key and button the PC reads. While this is set, each
        /// SendInput, SetCursorPos and SetWindowsHookEx of the app and the
        /// engine does nothing and answers as a failed call would. False in
        /// production, where every path is as it was.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>Whether this process leaves the desktop's input alone:
        /// true in the test host and nowhere else. The app's own SendInput
        /// and SetCursorPos calls ask it, since they cannot read the flag
        /// itself.</summary>
        public static bool DesktopInputOffLimits => OffLimitsForTest;

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")]
        private static extern IntPtr SetWindowsHookExNative(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

        /// <summary>The one way this class installs a hook. The test host
        /// installs none and is answered no handle.</summary>
        private static IntPtr SetWindowsHookExW(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId)
            => OffLimitsForTest ? IntPtr.Zero : SetWindowsHookExNative(idHook, lpfn, hMod, dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool PostThreadMessageW(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        // The clock of Windows' messages. Environment.TickCount leaves the time
        // out that the PC slept, from .NET 11 on.
        [DllImport("kernel32.dll")]
        private static extern uint GetTickCount();

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SendInput")]
        private static extern uint SendInputNative(uint nInputs, INPUT[] pInputs, int cbSize);

        /// <summary>The one way this class injects input. The test host
        /// injects none and is answered no event sent, as when the input is
        /// blocked.</summary>
        private static uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize)
            => OffLimitsForTest ? 0 : SendInputNative(nInputs, pInputs, cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        internal delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        private const uint EVENT_SYSTEM_DESKTOPSWITCH = 0x0020;
        private const uint WINEVENT_OUTOFCONTEXT = 0;

        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint MAPVK_VK_TO_VSC = 0;
        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint MOUSEEVENTF_XDOWN = 0x0080;
        private const uint MOUSEEVENTF_XUP = 0x0100;

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        // INPUT is a tagged union; the mouse member is the largest, so the
        // keyboard member is laid over the same explicit offsets.
        [StructLayout(LayoutKind.Explicit)]
        private struct INPUT
        {
            [FieldOffset(0)] public uint type;
            [FieldOffset(8)] public MOUSEINPUT mi;
            [FieldOffset(8)] public KEYBDINPUT ki;
        }

        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int HC_ACTION = 0;
        private const uint WM_QUIT = 0x0012;

        // Keyboard messages
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        // Mouse messages
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const int WM_MOUSEHWHEEL = 0x020E;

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
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public int pt_x;
            public int pt_y;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        // ─────────────────────────────────────────────
        //  Fields
        // ─────────────────────────────────────────────

        private IntPtr _keyboardHook;
        private IntPtr _mouseHook;
        private Thread _hookThread;
        private uint _hookThreadId;
        private volatile bool _running;
        private bool _disposed;

        // Keep delegates alive to prevent GC collection.
        private LowLevelHookProc _keyboardProc;
        private LowLevelHookProc _mouseProc;
        private WinEventProc _desktopProc;

        // Suppression sets the hooks read: volatile reference swap for
        // thread safety. Static so MergeHookedKeyState/MergeHookedMouseState
        // can read them. Each is the apply's static set
        // (SetSuppressedKeys/SetSuppressedMouseButtons) joined with the keys
        // of the layer macros whose layer gate the poll thread found open and
        // of the layer rows the engine evaluates now
        // (SetLayerGatedSuppression). The parts are kept apart so either
        // side replaces its own without the other's, under _suppressionLock.
        private static volatile HashSet<int> _suppressedVKeys = new();
        private static volatile HashSet<int> _suppressedMouseButtons = new();
        private static readonly object _suppressionLock = new();
        private static HashSet<int> _staticKeys = new();
        private static HashSet<int> _staticMouseButtons = new();
        private static HashSet<int> _gatedKeys = new();
        private static HashSet<int> _gatedMouseButtons = new();

        // True while the engine evaluates nothing (no poll loop yet, idle, a
        // focus suspension, the loop's exit): no row or macro reads a key
        // then, so the hooks eat none of the sets above. Set by the poll
        // thread (ConsumePaused), read before each set lookup.
        private static volatile bool _consumePaused = true;

        // Key/button state captured from suppressed inputs. A key the
        // keyboard hook eats never reaches RawInputListener, and its array
        // bridges that gap so the polling loop still sees it. A mouse button
        // the mouse hook eats does reach it (MouseMotionConsume).
        private static readonly bool[] _hookedKeyState = new bool[256];
        private static volatile bool _hasHookedKeys;
        private static readonly bool[] _hookedMouseState = new bool[5]; // L, M, R, X1, X2 (PressedButton)
        private static volatile bool _hasHookedMouse;

        // Keys and buttons whose down the hook let through to Windows and
        // whose up it has not seen yet. A key's down and up are decided as a
        // pair: the up, and any repeat down between, go the way the down
        // went, whatever the suppression set says by then. The set moves
        // under a held key when a layer engages or ends. An up swallowed
        // after its down went through would leave the key held down in
        // Windows, and an up let through after its down was swallowed would
        // reach programs with no down. A swallowed down is _hookedKeyState.
        // The hook thread's, and Raw Input's for a key that went past the hook
        // (WentPast). Cleared with the hooked state.
        private static readonly bool[] _passedKeyDown = new bool[256];
        private static readonly bool[] _passedMouseDown = new bool[5];

        // The keys of _passedKeyDown that the hooks have not seen go down.
        // Windows called them held when the hooks looked (NoteHeldKeys), and no
        // event of theirs has come since.
        private static readonly bool[] _noted = new bool[256];
        private static uint _notedAt;

        // What the keys went down as that the hook has seen, and Raw Input's
        // that went past it.
        private static readonly HeldKeys _heldKeys = new();

        /// <summary>The index of the key at a place that the hook holds back now,
        /// or 0. Raw Input has not heard of it.</summary>
        internal static int HeldBackAt(int place) => _heldKeys.At(place) is int key && _hookedKeyState[key] ? key : 0;

        // Windows has let go of the Shift that the user holds (NumberPad).
        private static volatile bool _shiftIsLetGo;

        /// <summary>Whether it has, also when the hook holds Shift back. Raw
        /// Input hears nothing of it then.</summary>
        internal static bool IsShiftLetGo => _shiftIsLetGo;

        /// <summary>Test seam: the clock that <see cref="NoteHeldKeys"/>
        /// reads, which is the one of the events.</summary>
        internal static Func<uint> NotedClock = GetTickCount;

        /// <summary>Gives the keyboard and the mouse to another PC while that
        /// one is watched in PadForge's window. One for the process, as the
        /// rest of what the hooks know.</summary>
        public static InputCapture Capture { get; } = NewCapture();

        private static InputCapture NewCapture()
        {
            var capture = new InputCapture(OnCapture);
            // The last key that went to the other PC is up, and the keyboards
            // may be read again.
            capture.HooksFree += RawInputListener.Listen;
            return capture;
        }

        // When each hook saw an event last while a capture runs, in the time of
        // Windows' messages, and whether an event went past them (Reached).
        private static volatile uint _keyboardSawAt, _mouseSawAt;
        private static volatile bool _lost;

        /// <summary>A capture begins or is over.</summary>
        private static void OnCapture(bool runs)
        {
            if (runs) _keyboardSawAt = _mouseSawAt = GetTickCount();
            RawInputListener.ListenForCapture(runs);
        }

        /// <summary>A new manager has seen no event, so no key is held
        /// through its hooks. The hook state is static, and what a stopped
        /// manager left is cleared here too.</summary>
        public InputHookManager()
        {
            ClearHookedState();
        }

        private static void ClearHookedState()
        {
            Array.Clear(_hookedKeyState, 0, 256);
            Array.Clear(_passedKeyDown, 0, 256);
            Array.Clear(_noted, 0, 256);
            _heldKeys.Clear();
            _shiftIsLetGo = false;
            _hasHookedKeys = false;
            Array.Clear(_hookedMouseState, 0, 5);
            Array.Clear(_passedMouseDown, 0, 5);
            _hasHookedMouse = false;
            Capture.NoteHeld(_ => false);
        }

        // ─────────────────────────────────────────────
        //  Handheld chords (issue #343)
        // ─────────────────────────────────────────────

        /// <summary>The chord engine both hooks feed, or null when no
        /// handheld chord is defined and no capture is armed. Static so the
        /// hook callbacks (which run on the hook thread against whichever
        /// manager instance is live) always see the one engine.</summary>
        private static volatile HandheldChordEngine _chordEngine;

        public static HandheldChordEngine ChordEngine
        {
            get => _chordEngine;
            set
            {
                // Only the hook may have the keys while a button is learned.
                if (_chordEngine is { } old) old.CapturingChanged -= RawInputListener.Listen;
                _chordEngine = value;
                if (value != null) value.CapturingChanged += RawInputListener.Listen;
                RawInputListener.Listen();
            }
        }

        /// <summary>Stamp carried in dwExtraInfo by every keystroke and
        /// click this class injects on the engine's behalf. The hook lets a
        /// stamped event through without feeding it back to the engine
        /// (AutoHotkey's KEY_IGNORE technique), so a replayed prefix key
        /// cannot be held a second time.</summary>
        public static readonly IntPtr ReplayTag = new IntPtr(0x50464843); // "PFHC"

        /// <summary>Stamp carried in dwExtraInfo by every key and mouse event
        /// PadForge sends through SendInput as mapping or macro output (the
        /// Keyboard + Mouse virtual controller and the macro emitters), and by
        /// the one that turns a display on (<see cref="WakeDisplay"/>).
        /// Absolute cursor positioning uses SetCursorPos, outside this
        /// SendInput tagging path. It is no physical
        /// input, so the hooks pass it straight on: never consumed, never
        /// recorded as a hooked key, never fed to the chords.
        /// The Raw Input reader drops it too, so the merged keyboard and mouse
        /// devices never read PadForge's own output back as input. It fits in
        /// 32 bits, the width of a Raw Input record's ExtraInformation.
        /// <see cref="ReplayTag"/> differs: a replayed prefix is a physical
        /// key, and it still takes consumption.</summary>
        public static readonly IntPtr OutputTag = new IntPtr(OutputTagValue);

        /// <summary><see cref="OutputTag"/> as a Raw Input record carries it.</summary>
        internal const uint OutputTagValue = 0x50464F55; // "PFOU"

        /// <summary>The engine queued a replay, a mask, or a timed hold.
        /// Raised on the hook thread; the listener must do the SendInput on
        /// its own thread, never inside the hook callback.</summary>
        public static event Action ChordWorkPending;

        // Replays drained inside the hook callback. The hook thread is the
        // only caller, so one list serves without a lock.
        private static readonly List<(int Code, bool Down, int Ident)> _hookReplays = new();

        /// <summary>Feeds one event to the chord engine. Returns true when
        /// the hook must swallow it. Our own tagged injections and other
        /// software's injected events (LLKHF_INJECTED / LLMHF_INJECTED)
        /// pass straight through: a firmware chord is physical, and a macro
        /// tool's Win+D is that tool's business. <paramref name="ident"/> is
        /// the physical key a held event replays as
        /// (<see cref="ReplayIdentity"/>), 0 for a mouse button.</summary>
        private static bool ChordSwallows(int code, bool isDown, IntPtr extraInfo, bool injected, int ident = 0)
        {
            var engine = _chordEngine;
            if (engine == null) return false;
            if (!engine.HasChords && !engine.IsCapturing) return false;
            if (injected || extraInfo == ReplayTag) return false;
            var decision = engine.OnEvent(code, isDown, Environment.TickCount64, ident);

            // Event-driven injections happen HERE, before this callback
            // returns, so a held prefix replays ahead of the foreign key
            // that ended it (typing "do" reaches the OS as "do") and the
            // mask key lands while the Win or Alt key is still physically
            // down. The injected events re-enter this hook carrying the
            // tag and skip the engine. Only the timed work (hold expiry,
            // capture idle) is left to the worker.
            try
            {
                if (engine.TakeWinMask()) InjectWinMask();
                engine.DrainReplays(_hookReplays);
                foreach (var (c, d, id) in _hookReplays) InjectReplay(c, d, id);
            }
            catch { }
            finally { _hookReplays.Clear(); }

            if (engine.HasPendingWork)
            {
                try { ChordWorkPending?.Invoke(); } catch { }
            }
            return decision == ChordDecision.Swallow;
        }

        private const uint LLKHF_EXTENDED = 0x01;
        private const uint LLKHF_INJECTED = 0x10;
        internal const uint LLMHF_INJECTED = 0x01;

        /// <summary>Injects one key or mouse-button event with the replay
        /// tag. <paramref name="code"/> is a VK code, or
        /// <see cref="HandheldChordDefinition.MouseCode"/> + button id.
        /// <paramref name="ident"/> is the physical key the event replays
        /// (<see cref="ReplayIdentity"/>), 0 when none was captured. Called
        /// from the hook callback for a replay an event ends, which must land
        /// before that event goes on (<see cref="ChordSwallows"/>), and from
        /// the replay worker for the timed ones.</summary>
        public static void InjectReplay(int code, bool down, int ident = 0)
        {
            var input = new INPUT[1];
            if (HandheldChordDefinition.IsMouse(code))
            {
                int button = code - HandheldChordDefinition.MouseCode;
                uint flags;
                uint data = 0;
                switch (button)
                {
                    case 0: flags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP; break;
                    case 1: flags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; break;
                    case 2: flags = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP; break;
                    case 3: flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; data = 1; break;
                    case 4: flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; data = 2; break;
                    default: return;
                }
                input[0].type = INPUT_MOUSE;
                input[0].mi = new MOUSEINPUT { dwFlags = flags, mouseData = data, dwExtraInfo = ReplayTag };
            }
            else
            {
                if (code < 0 || code > 0xFF) return;
                var (scan, flags) = ReplayKey(code, down, ident);
                input[0].type = INPUT_KEYBOARD;
                input[0].ki = new KEYBDINPUT
                {
                    wVk = (ushort)code,
                    wScan = scan,
                    dwFlags = flags,
                    dwExtraInfo = ReplayTag,
                };
            }
            SendInput(1, input, Marshal.SizeOf<INPUT>());
        }

        /// <summary>Turns on a display that Windows switched off, and ends a
        /// screen saver: a mouse event that moves the pointer by nothing.
        /// SetThreadExecutionState keeps a display on and turns none on,
        /// measured on Windows 11.</summary>
        public static void WakeDisplay()
        {
            var input = new INPUT[1];
            input[0].type = INPUT_MOUSE;
            input[0].mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_MOVE, dwExtraInfo = OutputTag };
            SendInput(1, input, Marshal.SizeOf<INPUT>());
        }

        /// <summary>The physical key a hook event names: its scan code, with
        /// 0x100 when LLKHF_EXTENDED is set, AutoHotkey's form (hook.cpp
        /// 196-214). A replay types this key, not the one its VK suggests:
        /// Numpad Enter shares VK_RETURN with Enter, the numpad's navigation
        /// keys with NumLock off share the cluster's VKs, and only the scan
        /// code and the flag tell them apart.</summary>
        internal static int ReplayIdentity(uint scanCode, uint flags)
            => (int)(scanCode & 0xFF) | ((flags & LLKHF_EXTENDED) != 0 ? 0x100 : 0);

        /// <summary>The scan code and flags a replayed key goes out with: the
        /// captured physical key when there is one, the way AutoHotkey's
        /// KeyEvent sends a VK with its scan code and takes the extended flag
        /// from the scan code's high byte (keyboard_mouse.cpp 1619-1620), else
        /// the VK's own scan code and the extended-key table (the Win mask's
        /// reserved 0xFF has neither).</summary>
        internal static (ushort Scan, uint Flags) ReplayKey(int code, bool down, int ident)
        {
            uint flags = down ? 0 : KEYEVENTF_KEYUP;
            ushort scan;
            if (ident != 0)
            {
                scan = (ushort)(ident & 0xFF);
                if ((ident & 0x100) != 0) flags |= KEYEVENTF_EXTENDEDKEY;
            }
            else
            {
                scan = code == 0xFF ? (ushort)0 : (ushort)MapVirtualKeyW((uint)code, MAPVK_VK_TO_VSC);
                if (IsExtendedKey(code)) flags |= KEYEVENTF_EXTENDEDKEY;
            }
            return (scan, flags);
        }

        /// <summary>Taps the reserved VK 0xFF while a Win key is down, so the
        /// shell sees "Win plus something" and does not open Start when the
        /// swallowed chord's Win key releases. A Win key that works on another
        /// PC is masked there (<see cref="InputCapture.Mask"/>).</summary>
        public static void InjectWinMask()
        {
            if (Capture.Mask()) return;
            InjectReplay(0xFF, true);
            InjectReplay(0xFF, false);
        }

        // Keys whose scan code carries the E0 prefix. Without the extended
        // flag SendInput types the numpad twin (Insert becomes Numpad 0), and
        // a media key's scan code reads as a letter to a game that reads scan
        // codes (Play/Pause is E0 22, and a bare 22 is G).
        public static bool IsExtendedKey(int vk) => vk switch
        {
            0xA3 or 0xA5 => true,           // RControl, RMenu
            0x2D or 0x2E => true,           // Insert, Delete
            0x24 or 0x23 => true,           // Home, End
            0x21 or 0x22 => true,           // PageUp, PageDown
            0x25 or 0x26 or 0x27 or 0x28 => true, // arrows
            0x5B or 0x5C or 0x5D => true,   // LWin, RWin, Apps
            0x90 or 0x6F => true,           // NumLock, Divide
            0x2C => true,                   // Snapshot
            // Browser, volume, media and launch keys, VK_BROWSER_BACK
            // (0xA6) through VK_LAUNCH_APP2 (0xB7): E0 6A, E0 69, E0 67,
            // E0 68, E0 65, E0 66, E0 32, E0 20, E0 2E, E0 30, E0 19, E0 10,
            // E0 24, E0 22, E0 6C, E0 6D, E0 6B and E0 21 (SDL's
            // windows_scancode_table).
            >= 0xA6 and <= 0xB7 => true,
            _ => false
        };

        /// <summary>The key an authored output index sends: the VK and
        /// whether it is extended. Every index is its own VK except Numpad
        /// Enter, which the keyboard state keeps at
        /// <see cref="RawInputListener.NumpadEnterKey"/>, a code Windows
        /// leaves unassigned, and which goes out as VK_RETURN with the
        /// extended flag. The Keyboard + Mouse virtual controller and the
        /// macro emitter send through this.</summary>
        public static (ushort Vk, bool Extended) OutputKey(int index)
            => index == RawInputListener.NumpadEnterKey
                ? ((ushort)0x0D, true)
                : ((ushort)index, IsExtendedKey(index));

        // ─────────────────────────────────────────────
        //  Public API
        // ─────────────────────────────────────────────

        /// <summary>
        /// Installs the low-level keyboard and mouse hooks on a dedicated message pump thread.
        /// </summary>
        public void Start()
        {
            if (_running) return;
            _running = true;
            _lost = false;

            // Not disposed via `using`: the hook thread captures this MRES
            // and calls `Set()` once SetWindowsHookExW returns. If `Wait` times
            // out below, the thread may still try to call Set() after we'd
            // have left the using block, throwing ObjectDisposedException on
            // a background thread. Leaking one MRES per Start() is acceptable
            // versus risking a crash on the (very rare) hook-install timeout.
#pragma warning disable CA2000
            var ready = new ManualResetEventSlim();
#pragma warning restore CA2000

            _hookThread = new Thread(() => HookThreadProc(ready))
            {
                Name = "InputHookManager",
                IsBackground = true,
                // Every key and every move of the mouse waits for this thread,
                // and Windows takes the hooks away when it is late too often.
                Priority = ThreadPriority.Highest
            };
            _hookThread.Start();

            // Wait for hooks to be installed before returning.
            if (!ready.Wait(TimeSpan.FromSeconds(5)))
                Debug.WriteLine("[InputHookManager] WARNING: Hook installation timed out after 5 seconds");
        }

        /// <summary>
        /// Removes the hooks and stops the message pump thread.
        /// </summary>
        public void Stop()
        {
            if (!_running) return;
            _running = false;
            Capture.Lose(WatchCaptureEnd.HookGone);

            // Post WM_QUIT to the hook thread's message loop.
            if (_hookThreadId != 0)
                PostThreadMessageW(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);

            _hookThread?.Join(TimeSpan.FromSeconds(2));
            _hookThread = null;
            _hookThreadId = 0;

            // Clear hooked state so stale keys/buttons don't persist.
            ClearHookedState();
        }

        /// <summary>Whether both hooks are in. Windows says nothing when it
        /// takes one away, so this holds until an event went past it
        /// (<see cref="Reached"/>).</summary>
        public bool IsWhole => _keyboardHook != IntPtr.Zero && _mouseHook != IntPtr.Zero && !_lost;

        /// <summary>
        /// A key or a button has reached PadForge's window. Windows takes a
        /// hook away that was too slow, and tells nobody. While a capture runs,
        /// the user would then type here and move the mouse there. An event
        /// carries the same time in the hook as in the message (KBDLLHOOKSTRUCT),
        /// so one that is younger than all the hook has seen went past it.
        /// </summary>
        /// <param name="keyboard">Which of the two hooks it belongs to. One can
        /// be gone alone.</param>
        /// <param name="time">The message's time.</param>
        public static void Reached(bool keyboard, uint time)
        {
            uint saw = keyboard ? _keyboardSawAt : _mouseSawAt;
            if (!Capture.Runs || unchecked((int)(time - saw)) <= LostMs) return;
            _lost = true;
            Capture.Lose(WatchCaptureEnd.HookGone);
        }

        /// <summary>Room for a clock that went on between the hook and the
        /// message.</summary>
        internal const int LostMs = 100;

        /// <summary>
        /// Updates the static set of keys to suppress from keyboard hooks, as
        /// keyboard state indices (RawInputListener.KeyIndex), the numbers a
        /// keyboard mapping's "Button N" carries.
        /// Pass an empty set to stop suppressing keyboard input.
        /// A key held through the hook keeps its state: its up goes the way
        /// its down went (<see cref="ConsumeKey"/>), so a key swallowed
        /// before it left the set stays held for the polling loop until its
        /// swallowed up.
        /// </summary>
        public void SetSuppressedKeys(HashSet<int> vkCodes)
        {
            lock (_suppressionLock)
            {
                _staticKeys = vkCodes ?? new HashSet<int>();
                _suppressedVKeys = Join(_staticKeys, _gatedKeys);
            }
        }

        /// <summary>
        /// Updates the static set of mouse button identifiers to suppress.
        /// Button IDs: 0=Left, 1=Middle, 2=Right, 3=XButton1, 4=XButton2, each
        /// the mouse's own button (<see cref="PressedButton"/>).
        /// Pass an empty set to stop suppressing mouse input. A held button
        /// keeps its state, as a key does.
        /// </summary>
        public void SetSuppressedMouseButtons(HashSet<int> buttons)
        {
            lock (_suppressionLock)
            {
                _staticMouseButtons = buttons ?? new HashSet<int>();
                _suppressedMouseButtons = Join(_staticMouseButtons, _gatedMouseButtons);
            }
        }

        /// <summary>The keys and buttons of the layer macros whose layer gate
        /// is open now and of the layer rows the engine evaluates now,
        /// published by the poll thread when they change. The
        /// hooks suppress them with the static sets until the next
        /// publish.</summary>
        public static void SetLayerGatedSuppression(HashSet<int> keys, HashSet<int> mouseButtons)
        {
            lock (_suppressionLock)
            {
                _gatedKeys = keys ?? new HashSet<int>();
                _gatedMouseButtons = mouseButtons ?? new HashSet<int>();
                _suppressedVKeys = Join(_staticKeys, _gatedKeys);
                _suppressedMouseButtons = Join(_staticMouseButtons, _gatedMouseButtons);
            }
        }

        /// <summary>True while the engine evaluates nothing, and then the
        /// hooks eat none of the consume sets, static or layer-gated. A key
        /// or button already held goes on the way its down went
        /// (<see cref="ConsumeKey"/>). Chord swallows and PadForge's own
        /// output are no consume set and are not affected. The poll thread sets it when it changes.</summary>
        public static bool ConsumePaused
        {
            get => _consumePaused;
            set => _consumePaused = value;
        }

        private static HashSet<int> Join(HashSet<int> staticSet, HashSet<int> gated)
        {
            if (gated.Count == 0) return staticSet;
            var joined = new HashSet<int>(staticSet);
            joined.UnionWith(gated);
            return joined;
        }

        /// <summary>
        /// Merges suppressed-key state into a destination boolean array.
        /// Called by keyboard wrappers to recover input that WH_KEYBOARD_LL
        /// prevented from reaching Raw Input (WM_INPUT is not generated for
        /// keys suppressed by a low-level hook).
        ///
        /// For suppressed keys, the hook state is authoritative (replaces dest)
        /// rather than OR-merged. This ensures the output accurately reflects
        /// the hook's key-up/key-down tracking for keys that WM_INPUT no longer
        /// receives, rather than letting a stale WM_INPUT true linger until the
        /// next state reset. A key whose down went through to Windows before
        /// it joined the set is the exception: WM_INPUT saw that down and
        /// sees its up, which the hook lets through too.
        /// </summary>
        public static void MergeHookedKeyState(bool[] dest, int count)
        {
            if (!_hasHookedKeys) return;
            int n = Math.Min(count, 256);
            var suppressed = _suppressedVKeys;
            for (int i = 0; i < n; i++)
            {
                if (suppressed.Contains(i) && !_passedKeyDown[i])
                    dest[i] = _hookedKeyState[i]; // Authoritative for suppressed keys
                else if (_hookedKeyState[i])
                    dest[i] = true;
            }
        }

        /// <summary>
        /// Merges suppressed mouse-button state into a destination boolean array.
        /// Raw Input reports a suppressed button as well, where a suppressed
        /// key (<see cref="MergeHookedKeyState"/>) is seen by the hook alone.
        /// Button IDs: 0=Left, 1=Middle, 2=Right, 3=X1, 4=X2.
        /// </summary>
        public static void MergeHookedMouseState(bool[] dest, int count)
        {
            if (!_hasHookedMouse) return;
            int n = Math.Min(count, 5);
            var suppressed = _suppressedMouseButtons;
            for (int i = 0; i < n; i++)
            {
                if (suppressed.Contains(i) && !_passedMouseDown[i])
                    dest[i] = _hookedMouseState[i]; // Authoritative for suppressed buttons
                else if (_hookedMouseState[i])
                    dest[i] = true;
            }
        }

        // ─────────────────────────────────────────────
        //  Hook thread
        // ─────────────────────────────────────────────

        private void HookThreadProc(ManualResetEventSlim ready)
        {
            _hookThreadId = GetCurrentThreadId();

            IntPtr hModule = GetModuleHandleW(null);

            // Must keep delegate references alive.
            _keyboardProc = KeyboardHookCallback;
            _mouseProc = MouseHookCallback;

            _keyboardHook = SetWindowsHookExW(WH_KEYBOARD_LL, _keyboardProc, hModule, 0);
            if (_keyboardHook == IntPtr.Zero)
                Debug.WriteLine($"InputHookManager: Failed to install keyboard hook (error {Marshal.GetLastWin32Error()})");

            _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, _mouseProc, hModule, 0);
            if (_mouseHook == IntPtr.Zero)
                Debug.WriteLine($"InputHookManager: Failed to install mouse hook (error {Marshal.GetLastWin32Error()})");

            // From here on every event waits for the loop below, so no key goes
            // down or up unseen after this look at them.
            IntPtr desktopHook = IntPtr.Zero;
            if (_keyboardHook != IntPtr.Zero)
            {
                NoteHeldKeys(IsHeldNow);
                _desktopProc = (hook, evt, hwnd, idObject, idChild, thread, time) => OnDesktopSwitch(IsHeldNow);
                desktopHook = WatchDesktop(_desktopProc);
            }

            ready.Set();

            // Run message pump until WM_QUIT.
            while (GetMessageW(out _, IntPtr.Zero, 0, 0))
            {
                // No dispatch needed — hooks don't require it.
            }

            // Clean up hooks.
            UnwatchDesktop(desktopHook);
            if (_keyboardHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }
            if (_mouseHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
        }

        /// <summary>Has the calling thread told when Windows goes to another
        /// desktop and when it comes back. The thread must take messages, and
        /// keep the delegate.</summary>
        internal static IntPtr WatchDesktop(WinEventProc proc)
            => SetWinEventHook(EVENT_SYSTEM_DESKTOPSWITCH, EVENT_SYSTEM_DESKTOPSWITCH, IntPtr.Zero, proc, 0, 0, WINEVENT_OUTOFCONTEXT);

        internal static void UnwatchDesktop(IntPtr watch)
        {
            if (watch != IntPtr.Zero) UnhookWinEvent(watch);
        }

        internal static bool IsHeldNow(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        /// <summary>The keys and the mouse's buttons that are held while the
        /// hooks see nothing yet. Their presses went to Windows, so their repeats
        /// and ups do too.
        /// Windows also calls keys held that the user does not hold: one that
        /// PadForge's own output holds, the other one of the two Enter keys, and
        /// one of the number pad that went down as a digit and came up as an
        /// arrow. <see cref="NotHeld"/> takes such a note back.</summary>
        internal static void NoteHeldKeys(Func<int, bool> isHeld)
        {
            // From Backspace on. Shift, Ctrl and Alt have a code for each side,
            // and the hook names no key by the code for both.
            for (int vk = 0x08; vk < 0xFF; vk++)
                _passedKeyDown[vk] = vk is < 0x10 or > 0x12 && isHeld(vk);
            // Windows has one code for the two Enter keys.
            _passedKeyDown[RawInputListener.NumpadEnterKey] = _passedKeyDown[0x0D];
            Array.Copy(_passedKeyDown, _noted, 256);
            // Where they are is not known.
            _heldKeys.Clear();
            _notedAt = NotedClock();
            Capture.NoteHeld(key => _passedKeyDown[key]);

            for (int i = 0; i < 5; i++)
                _passedMouseDown[i] = RawInputListener.IsButtonHeld(i, isHeld);
        }

        /// <summary>A key that was noted is not held by the user, or not any
        /// more. Its next press is a new one.</summary>
        private static void NotHeld(int key)
        {
            if ((uint)key >= 256 || !_noted[key]) return;
            _noted[key] = _passedKeyDown[key] = false;
            Capture.NotHeld(key);
        }

        /// <summary>An event of a noted key has come, so it was held. Of the two
        /// Enter keys it was this one then, and not the other.</summary>
        private static void WasHeld(int key)
        {
            if (!_noted[key]) return;
            _noted[key] = false;
            NotHeld(OtherEnter(key));
        }

        /// <summary>The other one of the two Enter keys, or -1.</summary>
        private static int OtherEnter(int key)
            => key == 0x0D ? RawInputListener.NumpadEnterKey : key == RawInputListener.NumpadEnterKey ? 0x0D : -1;

        /// <summary>What the chords call a key. They know the two Enter keys as
        /// one, as Windows does.</summary>
        private static int ChordCode(int key) => key == RawInputListener.NumpadEnterKey ? 0x0D : key;

        /// <summary>
        /// Raw Input's thread: a key that the reader has heard. While one of
        /// PadForge's own windows is in front, the keyboard hook hears no key
        /// (<see cref="RawInputListener.ListensToKeyboards"/>), so what it knows
        /// of held keys comes from here then. A key that goes down there is
        /// Windows' until it is up, wherever that happens. One that the hook held
        /// back is up when it comes up there. The buttons learned from a
        /// handheld's keys work there too, and Windows gets those keys as well.
        /// </summary>
        /// <param name="key">What it went down as (<see cref="HeldKeys"/>). What
        /// follows are the hook's codes for the event.</param>
        internal static void WentPast(int key, int vk, uint scanCode, bool e0, bool isDown, bool isInjected)
        {
            if ((uint)key >= 256 || !OwnWindowInFront()) return;
            if (!isInjected && _chordEngine is { HasChords: true } chords)
                chords.Watch(ChordCode(key), isDown, ReplayIdentity(scanCode, e0 ? LLKHF_EXTENDED : 0));
            Capture.WentPast(vk, scanCode, e0, isDown, isInjected);
            if (key is 0xA0 or 0xA1) _shiftIsLetGo = false;
            WasHeld(key);
            _heldKeys.Put(InputCapture.PlaceOf(vk, scanCode, e0, isInjected), isDown ? key : 0);
            _hookedKeyState[key] = false;
            _passedKeyDown[key] = isDown;
        }

        /// <summary>Test seam: whether one of PadForge's own windows is in
        /// front.</summary>
        internal static Func<bool> OwnWindowInFront = MouseMotionConsume.AsksWindowInFront;

        /// <summary>Windows went to another desktop or came back: the lock
        /// screen, a security prompt. The hooks see nothing of what is pressed
        /// and released there, so all they know of held keys is old.</summary>
        internal static void OnDesktopSwitch(Func<int, bool> isHeld)
        {
            Capture.Lose(WatchCaptureEnd.OtherDesktop);
            ClearHookedState();
            NoteHeldKeys(isHeld);
            // One that learns a button ends by itself when no key comes.
            if (_chordEngine is { IsCapturing: false } chords) chords.Reset();
        }

        // ─────────────────────────────────────────────
        //  Hook callbacks
        // ─────────────────────────────────────────────

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode == HC_ACTION)
            {
                int msg = (int)wParam;
                if (msg == WM_KEYDOWN || msg == WM_KEYUP || msg == WM_SYSKEYDOWN || msg == WM_SYSKEYUP)
                {
                    var kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    bool isDown = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
                    _keyboardSawAt = kb.time;
                    if (HandleKeyboardEvent((int)kb.vkCode, kb.scanCode, kb.flags, kb.dwExtraInfo, isDown, kb.time))
                        return (IntPtr)1; // Suppress
                }
            }
            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        /// <summary>The keyboard hook's whole decision for one event: true
        /// when the hook swallows it. Split from the callback so it runs
        /// without a hook.</summary>
        internal static bool HandleKeyboardEvent(int vk, uint scanCode, uint flags, IntPtr extraInfo, bool isDown, uint time = 0)
        {
            bool e0 = (flags & LLKHF_EXTENDED) != 0, isInjected = (flags & LLKHF_INJECTED) != 0;
            int key = RawInputListener.KeyIndex(vk, (int)scanCode, e0);

            // Windows lets go of Shift for a key of the number pad and presses it
            // again (NumberPad). The user does neither. When Windows presses it
            // after that key, the event looks like the user's.
            bool isMadeUp = false;
            if (key is 0xA0 or 0xA1)
            {
                bool hasMark = (scanCode & NumberPad.MadeUp) != 0;
                isMadeUp = hasMark || isDown && _shiftIsLetGo;
                _shiftIsLetGo = hasMark && !isDown;
            }

            // PadForge's own output is no physical key (OutputTag): it passes
            // before anything below can count it as one. Nor is a key PadForge's
            // own virtual HID keyboard sends, which arrives with no tag and no
            // injected flag (OwnHidOutput).
            if (extraInfo == OutputTag || !isInjected && !isMadeUp && OwnHidOutput.IsOwnKey(key, (int)scanCode, e0, isDown))
            {
                // It was this output that held the key when the hooks looked.
                if (!isDown)
                {
                    NotHeld(key);
                    NotHeld(OtherEnter(key));
                }
                return false;
            }

            if (!isMadeUp) key = _heldKeys.Take(InputCapture.PlaceOf(vk, scanCode, e0, isInjected), NumberPad.NameOf(vk, (int)scanCode, e0, isDown && _shiftIsLetGo), isDown);

            // A down this late is no repeat of a noted key. It is a new press. The
            // Ctrl that Windows makes up for AltGr is no press of the left Ctrl.
            if (isDown && !isMadeUp && scanCode != InputCapture.MadeUpCtrl && unchecked((int)(time - _notedAt)) > InputCapture.LongestRepeatMs) NotHeld(key);

            // Ctrl+Alt+Shift+Z gives the keyboard and the mouse back to this
            // PC. Nothing below may hold one of its keys before that. A
            // replayed key was asked about when the user pressed it.
            if (extraInfo != ReplayTag && Capture.Shortcut(vk, scanCode, e0, isDown, time, isInjected)) return true;

            // Handheld chords (#343) decide before consumption: a
            // swallowed chord key never reaches the shell, and a held
            // prefix key is replayed later with the tag above, as the
            // physical key it was, at which point it re-enters here and
            // takes the normal consumption path below. The key that started
            // the learning of a button may repeat still. Windows has it, and it
            // is not learned.
            bool startedIt = isDown && (uint)key < 256 && _passedKeyDown[key] && _chordEngine is { IsCapturing: true };
            if (!isMadeUp && !startedIt && ChordSwallows(ChordCode(key), isDown, extraInfo, isInjected, ReplayIdentity(scanCode, flags)))
            {
                // The press may be another's all the same: the chords hear nothing
                // of the shortcut's last key or of a key that was held before the
                // hooks, and know the two Enter keys as one. Whoever has the press,
                // the capture, a mapping or Windows, gets the up too.
                if ((uint)key >= 256) return true;
                _noted[key] = false;
                if (isDown) return true;
                Capture.Key(vk, scanCode, e0, isDown, time, isInjected);
                bool isWindows = _passedKeyDown[key];
                ConsumeKey(key, isDown);
                return !isWindows;
            }

            // A key that works on another PC is no mapped key of this one. What
            // another program sends counts as the user's too: a remote control
            // program, an on-screen keyboard. Passed, it would type into the
            // window that watches.
            var verdict = Capture.Key(vk, scanCode, e0, isDown, time, isInjected);
            if (verdict != CaptureVerdict.NotMine) return verdict == CaptureVerdict.Swallow;

            // It goes where the user's own press of Shift went.
            if (isMadeUp) return _hookedKeyState[key];
            return ConsumeKey(key, isDown);
        }

        /// <summary>Whether the hook swallows a key event: the key's index
        /// (<see cref="HeldKeys"/>) is in the suppression set. The event's
        /// own code is not that index for every key. Numpad Enter reaches the
        /// hook as VK_RETURN with LLKHF_EXTENDED (KBDLLHOOKSTRUCT), the flag
        /// libuiohook's keycode_to_scancode and AutoHotkey's hook read to tell
        /// it from Enter, and a mapping names it 0x88, so a consumed Numpad
        /// Enter typed on and a consumed Enter took Numpad Enter with it
        /// (#486). The set decides a fresh down only, and only while the
        /// engine evaluates (<see cref="ConsumePaused"/>): a key's repeats and
        /// its up go the way its down went (<see cref="_passedKeyDown"/>).</summary>
        private static bool ConsumeKey(int key, bool isDown)
        {
            if (key < 0 || key >= 256) return !_consumePaused && _suppressedVKeys.Contains(key);

            if (_hookedKeyState[key])
            {
                // The down was swallowed: so are its repeats and its up.
                if (!isDown) _hookedKeyState[key] = false;
                return true;
            }
            if (_passedKeyDown[key])
            {
                // The down went to Windows: so do its repeats and its up.
                if (!isDown) _passedKeyDown[key] = false;
                WasHeld(key);
                return false;
            }
            if (_consumePaused || !_suppressedVKeys.Contains(key))
            {
                if (isDown) _passedKeyDown[key] = true;
                return false;
            }

            // A swallowed key never reaches RawInputListener, since
            // WH_KEYBOARD_LL runs in the RIT before WM_INPUT is posted, so its
            // state is kept here for the polling loop to read. An up whose
            // down the hook never saw (a program sent it alone) is swallowed
            // as the set says and leaves the state up.
            _hookedKeyState[key] = isDown;
            _hasHookedKeys = true;
            return true;
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode == HC_ACTION)
            {
                int msg = (int)wParam;
                int buttonId = MouseMessageToButtonId(msg, lParam);
                if (buttonId >= 0)
                {
                    var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    _mouseSawAt = ms.time;
                    if (HandleMouseButton(buttonId, IsMouseDown(msg), ms.dwExtraInfo, ms.flags))
                        return (IntPtr)1; // Suppress
                }
                else if ((MouseMotionConsume.Mice.Length != 0 || Capture.Runs)
                         && msg is WM_MOUSEMOVE or WM_MOUSEWHEEL or WM_MOUSEHWHEEL)
                {
                    // Read in place: a mouse can send 8,000 of these a second.
                    MSLLHOOKSTRUCT ms;
                    unsafe { ms = *(MSLLHOOKSTRUCT*)lParam; }
                    _mouseSawAt = ms.time;
                    if (HandleMouseMotion(msg, ms.pt_x, ms.pt_y, ms.mouseData, ms.dwExtraInfo, ms.flags))
                        return (IntPtr)1; // Suppress
                }
            }
            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        /// <summary>The mouse hook's decision for a move or a wheel turn:
        /// true when the hook swallows it. A wheel message carries its signed
        /// distance in the high word of <paramref name="mouseData"/>.</summary>
        internal static bool HandleMouseMotion(int msg, int x, int y, uint mouseData, IntPtr extraInfo, uint flags)
        {
            bool isMove = msg == WM_MOUSEMOVE, sideways = msg == WM_MOUSEHWHEEL;
            int units = (short)(mouseData >> 16);
            // PadForge's own mouse output and a finger or a pen on this PC's
            // screen go on working here while another PC has the mouse.
            if (Capture.Runs && extraInfo != OutputTag && !OwnTouch.IsTouch(extraInfo))
            {
                if (isMove ? MouseMotionConsume.IsOwnMove(x, y, flags) : MouseMotionConsume.IsOwnWheel(sideways, flags)) return false;
                if (isMove ? Capture.Move() : Capture.Wheel(units, sideways)) return true;
            }
            return isMove
                ? MouseMotionConsume.HandleMove(x, y, flags, extraInfo)
                : MouseMotionConsume.HandleWheel(units, sideways, flags, extraInfo);
        }

        /// <summary>The button that was pressed, by the mouse's own order. Once
        /// the user has swapped the left and the right one, Windows gives the
        /// hook the other one's name (<see cref="RawInputListener.ButtonsSwapped"/>).
        /// The mappings, a handheld's chord with its replay, and PadForge's
        /// virtual mouse go by the one that was pressed. A finger's or a pen's
        /// click has no such button and keeps its name.</summary>
        private static int PressedButton(int buttonId, IntPtr extraInfo)
            => buttonId is 0 or 2 && !OwnTouch.IsTouch(extraInfo) && RawInputListener.ButtonsSwapped() ? 2 - buttonId : buttonId;

        /// <summary>The mouse hook's decision for one button event: true when
        /// the hook swallows it. <paramref name="asUsed"/> is the button as
        /// Windows names it to the hook. Split from the callback so it runs
        /// without a hook.</summary>
        internal static bool HandleMouseButton(int asUsed, bool isDown, IntPtr extraInfo, uint flags)
        {
            // PadForge's own output is no physical button (OutputTag), and
            // neither is a click of its own virtual HID mouse (OwnHidOutput).
            if (extraInfo == OutputTag) return false;
            int buttonId = PressedButton(asUsed, extraInfo);
            if ((flags & LLMHF_INJECTED) == 0 && OwnHidOutput.IsOwnButton(buttonId, isDown)) return false;
            // Nor is a touch of a device that watches this PC (OwnTouch). Its up
            // passes as well when it comes late.
            if ((uint)buttonId < 5 && OwnTouch.Made(extraInfo))
            {
                _passedMouseDown[buttonId] = isDown;
                return false;
            }
            if (_chordEngine != null
                && ChordSwallows(HandheldChordDefinition.MouseCode + buttonId, isDown, extraInfo, (flags & LLMHF_INJECTED) != 0))
                return true;
            if (!OwnTouch.IsTouch(extraInfo))
            {
                // The other PC gets the button as the user made it.
                var verdict = Capture.Button(asUsed, isDown);
                if (verdict != CaptureVerdict.NotMine) return verdict == CaptureVerdict.Swallow;
            }
            if (buttonId < 0 || buttonId >= 5) return !_consumePaused && _suppressedMouseButtons.Contains(buttonId);
            // A button's up goes the way its down went, as a key's does
            // (ConsumeKey).
            if (_hookedMouseState[buttonId])
            {
                if (!isDown) _hookedMouseState[buttonId] = false;
                return true;
            }
            if (_passedMouseDown[buttonId])
            {
                if (!isDown) _passedMouseDown[buttonId] = false;
                return false;
            }
            if (_consumePaused || !_suppressedMouseButtons.Contains(buttonId))
            {
                if (isDown) _passedMouseDown[buttonId] = true;
                return false;
            }
            // Kept so the button's up goes the way its down went.
            _hookedMouseState[buttonId] = isDown;
            _hasHookedMouse = true;
            return true;
        }

        private static bool IsMouseDown(int msg)
        {
            return msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN ||
                   msg == WM_MBUTTONDOWN || msg == WM_XBUTTONDOWN;
        }

        /// <summary>
        /// Maps a mouse message to a button ID.
        /// Returns -1 for non-button messages (mouse move, wheel).
        /// </summary>
        private static int MouseMessageToButtonId(int msg, IntPtr lParam)
        {
            switch (msg)
            {
                case WM_LBUTTONDOWN:
                case WM_LBUTTONUP:
                    return 0;
                case WM_MBUTTONDOWN:
                case WM_MBUTTONUP:
                    return 1;
                case WM_RBUTTONDOWN:
                case WM_RBUTTONUP:
                    return 2;
                case WM_XBUTTONDOWN:
                case WM_XBUTTONUP:
                    var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    int xButton = (int)(ms.mouseData >> 16);
                    return xButton == 1 ? 3 : xButton == 2 ? 4 : -1;
                default:
                    return -1;
            }
        }

        // ─────────────────────────────────────────────
        //  IDisposable
        // ─────────────────────────────────────────────

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            GC.SuppressFinalize(this);
        }
    }
}
