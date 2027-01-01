using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using PadForge.Common.TouchController;
using PadForge.Common.Input;
using PadForge.Engine;
using static PadForge.Services.TouchController.OverlayNative;

namespace PadForge.Services.TouchController
{
    /// <summary>
    /// The Touch Controller's windows (#599): the overlay host the service
    /// drives. Each cluster of the pad's controls is one plain Win32 window,
    /// placed in pixels on the chosen display as the crosshairs' windows are
    /// (PixelOverlay, OverlayPlacement), and the grip and its menu are two
    /// more. They are made as the magnifier's windows are (MagnifierNative),
    /// with WS_EX_LAYERED, WS_EX_TOPMOST, WS_EX_NOACTIVATE and
    /// WS_EX_TOOLWINDOW and never WS_EX_TRANSPARENT, shown without
    /// activation, and they answer WM_MOUSEACTIVATE with MA_NOACTIVATE and
    /// WM_POINTERACTIVATE with PA_NOACTIVATE, so the game keeps the focus.
    /// Each is drawn through UpdateLayeredWindowIndirect from PadRenderer,
    /// which keeps alpha of at least 1 inside the hit shapes and 0
    /// elsewhere: Windows hands a touch on a pixel of alpha 0 to the window
    /// below.
    ///
    /// <para>Every window lives on one thread of its own that runs its own
    /// message loop (<see cref="Loop"/>). It reads WM_POINTERDOWN, UPDATE, UP and
    /// CAPTURECHANGED, answers each and every other pointer message with 0
    /// (WM_POINTERDOWN's page: a pointer message passed to DefWindowProc
    /// becomes a gesture or a mouse click, and consuming some and passing
    /// the rest is undefined), and writes the device's state itself
    /// (TouchPlay), so the engine sees a touch on its next pass with no UI
    /// timer between. Press and hold, tap feedback and the touch visuals
    /// are off for each window: the tablet flags in answer to
    /// WM_TABLET_QUERYSYSTEMGESTURESTATUS and as the window's property, as
    /// WPF's HwndStylusInputProvider answers for an element with them off,
    /// and SetWindowFeedbackSetting off for the touch kinds.</para>
    ///
    /// <para>The service's calls come on the interface's thread and are
    /// posted to the overlay's thread, which carries them out in order. No
    /// call waits for the other thread. The thread sleeps in GetMessage
    /// while nothing is touched, with one timer at the soonest deadline
    /// while a pad is up: the once-a-second check that keeps the windows
    /// on top and hears exclusive full screen, a fade, a grip's hold, a
    /// touch area's click.</para>
    /// </summary>
    public sealed class TouchControllerOverlay : ITouchControllerOverlayHost
    {
        /// <summary>Set by the test host (TestHostFences): every window lies
        /// off every monitor, so the desktop's touches and clicks never reach
        /// one. A place a test sets is no proof (DialogWindow's fence).</summary>
        internal static bool OffLimitsForTest;

        /// <summary>Where a test host's windows go: the scene's top-left at
        /// this point, far outside any monitor.</summary>
        internal const int OffMonitor = -32000;

        /// <summary>How long the grip is held before the pad hides while it
        /// is held, and a touch that lifts sooner is a tap.</summary>
        internal const int GripHoldMs = 500;

        /// <summary>How long the grip's menu stays open untouched.</summary>
        internal const int MenuOpenMs = 5000;

        /// <summary>The fade's length, PPSSPP's half second
        /// (GamepadEmu.cpp, UpdateGamepadOpacity).</summary>
        internal const int FadeMs = 500;

        private const int FadeStepMs = 50;

        /// <summary>How often the windows are put back on top and exclusive
        /// full screen is checked: the Screen Overlay's once a second.</summary>
        internal const int TendMs = 1000;

        /// <summary>How often Fade While Another Device Plays looks at the
        /// other devices.</summary>
        internal const int OtherLookMs = 100;

        /// <summary>A pad stays up this long after its last touch before
        /// another device's play fades it.</summary>
        internal const int OtherQuietMs = 1000;

        /// <summary>The pointer id the mouse's left button plays as.</summary>
        internal const uint MouseId = uint.MaxValue;

        /// <summary>The refresh rate a display that reports none is drawn
        /// at (DEVMODE's dmDisplayFrequency of 0 or 1 is the hardware's
        /// default).</summary>
        internal const int DefaultRefreshHz = 60;

        /// <summary>The most frames a second the pad is drawn at, on a
        /// display that refreshes faster. Most games show 60 frames a second,
        /// and a 240 Hz panel drawn at its own rate draws four times as
        /// often for frames the game does not change: a stick dragged at 240
        /// reports a second took 15.6% of a core so. The device is written on
        /// every report all the same, so a touch reaches the engine at once.
        /// A display slower than this keeps its own rate.</summary>
        internal const int MostFramesPerSecond = 60;

        /// <summary>How long the displays settle before the service hears of
        /// a change: one report for the burst of messages a change sends to
        /// every top-level window.</summary>
        internal const int DisplaySettleMs = 250;

        private const uint WM_WORK = WM_APP + 1;
        private static readonly UIntPtr TimerId = new(1);

        private const string WindowClass = "PadForgeTouchController";
        private const string WindowTitle = "PadForge Touch Controller";

        private static readonly object s_classLock = new();
        private static bool s_classRegistered;
        private static readonly WndProc s_wndProc = StaticWndProc;

        // The windows of the thread that runs this code, by handle. Each
        // host's windows live on its own thread.
        [ThreadStatic] private static Dictionary<IntPtr, Window> t_windows;
        [ThreadStatic] private static TouchControllerOverlay t_host;

        private readonly Func<InputManager> _engine;
        private readonly ConcurrentQueue<Action> _work = new();
        private ITouchControllerCommands _commands;
        private Thread _thread;
        private IntPtr _control;

        // ── The overlay thread's own state ──
        private TouchControllerShow _show;
        private TouchPlay _play;
        private readonly List<Window> _clusters = new();
        private Window _grip, _menu;
        private int[] _windowOf = Array.Empty<int>();
        private string[] _menuWords = Array.Empty<string>();
        private readonly Dictionary<uint, Route> _routes = new();
        private readonly HashSet<IntPtr> _confidentSources = new();
        private bool _covered, _otherPlays, _mouseDown;
        private IntPtr _mouseWindow;
        private long _displaysDue = long.MinValue;
        // One present a frame of the pad's display (FramesPerSecondOf): when the last frame
        // was drawn, and when the next one is due while a look is waiting.
        private double _framePeriodMs = 1000.0 / DefaultRefreshHz;
        private long _lastFrame = long.MinValue, _frameDue = long.MinValue;
        private double _fade = 1;
        private long _lastTend = long.MinValue, _lastOtherLook = long.MinValue, _lastFadeStep = long.MinValue;
        private bool _gripPressed, _gripHolding;
        private long _gripDownAt;
        private double _gripDownX, _gripDownY, _gripMoved;
        private long _menuUntil = long.MinValue;
        private int _menuRow = -1;
        private bool _menuPressed;
        private long _armedFor = long.MinValue;
        private byte[] _part = Array.Empty<byte>();

        private enum Route { Play, Grip, Menu, Palm, None }

        private enum Kind { Cluster, Grip, Menu }

        private sealed class Window
        {
            internal IntPtr Hwnd, Dc, Bitmap, Bits, Old;
            internal Kind Kind;
            internal int[] Controls = Array.Empty<int>();
            internal PadPixelRect Place;
            internal byte[] Buffer = Array.Empty<byte>();
            internal bool Shown;
        }

        /// <summary>Takes the engine of the moment, read on the overlay's
        /// thread when Press Rumble pulses.</summary>
        public TouchControllerOverlay(Func<InputManager> engine) => _engine = engine;

        // ── ITouchControllerOverlayHost, on the interface's thread ──

        public void Attach(ITouchControllerCommands commands) => _commands = commands;

        public void Show(TouchControllerShow show)
        {
            if (show == null) return;
            var words = MenuWords();
            Post(() => { _menuWords = words; ShowNow(show); });
        }

        public void Update(TouchControllerShow show)
        {
            if (show == null) return;
            var words = MenuWords();
            Post(() => { _menuWords = words; UpdateNow(show); });
        }

        public void TakeDown() => Post(TakeDownNow);

        /// <summary>The grip menu's rows in the language in use, read on
        /// the interface's thread with each call.</summary>
        private static string[] MenuWords()
        {
            var s = PadForge.Resources.Strings.Strings.Instance;
            return new[] { s.TouchController_Grip_Hide, s.Extras_TouchController_Arrange, s.TouchController_Grip_SwitchPad };
        }

        // ── The thread ──

        private void Post(Action action)
        {
            EnsureThread();
            _work.Enqueue(action);
            var control = Volatile.Read(ref _control);
            if (control != IntPtr.Zero) PostMessage(control, WM_WORK, IntPtr.Zero, IntPtr.Zero);
        }

        private void EnsureThread()
        {
            if (_thread != null) return;
            lock (_work)
            {
                if (_thread != null) return;
                var thread = new Thread(Run) { IsBackground = true, Name = "Touch Controller" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                _thread = thread;
            }
        }

        private void Run()
        {
            t_host = this;
            t_windows = new Dictionary<IntPtr, Window>();
            try
            {
                if (!EnsureClass())
                {
                    PadForge.Engine.SdlDiagLog.WriteLine("Touch Controller: RegisterClassEx failed, error " + Marshal.GetLastWin32Error());
                    return;
                }
                var hwnd = CreateWindowEx(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, WindowClass, WindowTitle, WS_POPUP,
                    0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
                if (hwnd == IntPtr.Zero)
                {
                    PadForge.Engine.SdlDiagLog.WriteLine("Touch Controller: CreateWindowEx failed for the thread's window, error " + Marshal.GetLastWin32Error());
                    return;
                }
                // A hidden top-level window: it hears WM_DISPLAYCHANGE, which
                // every top-level window is sent, while no pad is up. It is
                // published with a full fence before the queue is read, so
                // the read cannot pass the publication, and a call posted
                // while it was made is read here or wakes the loop.
                Interlocked.Exchange(ref _control, hwnd);
                Drain();
                Loop();
            }
            finally
            {
                TakeDownNow();
                if (_frameTimer != IntPtr.Zero) { CloseHandle(_frameTimer); _frameTimer = IntPtr.Zero; }
                // PadRenderer's WPF objects made a dispatcher on this thread.
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }

        // The frame timer: a waitable timer of high resolution, so a frame
        // due between reports is drawn at its deadline. SetTimer waits at
        // least 10 ms and no finer than the system timer.
        private IntPtr _frameTimer;
        private long _frameTimerFor = long.MinValue;

        /// <summary>
        /// The thread's message loop. With no frame due it sleeps in
        /// GetMessage, as an idle pad should. With a frame due it waits for
        /// the frame timer or the next message together
        /// (MsgWaitForMultipleObjectsEx with QS_ALLINPUT and
        /// MWMO_INPUTAVAILABLE, so a message already seen but not taken still
        /// wakes it), takes every message waiting with PeekMessage, and draws
        /// the frame when the timer is signaled. The timer is set with
        /// SetWaitableTimerEx to the frame's deadline and fires once.
        /// </summary>
        private void Loop()
        {
            _frameTimer = NoFrameTimerForTest ? IntPtr.Zero
                : CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, SYNCHRONIZE | TIMER_MODIFY_STATE);
            if (_frameTimer == IntPtr.Zero && !NoFrameTimerForTest)
            {
                // Before Windows 10 1803 a high-resolution timer cannot be
                // made: an ordinary one waits to the system timer's tick.
                PadForge.Engine.SdlDiagLog.WriteLine("Touch Controller: a high-resolution timer could not be made, error " + Marshal.GetLastWin32Error());
                _frameTimer = CreateWaitableTimerExW(IntPtr.Zero, null, 0, SYNCHRONIZE | TIMER_MODIFY_STATE);
            }
            var handles = new[] { _frameTimer };
            while (true)
            {
                long due = _frameDue;
                if (due == long.MinValue || _frameTimer == IntPtr.Zero)
                {
                    if (GetMessage(out var msg, IntPtr.Zero, 0, 0) <= 0) return;
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                    continue;
                }
                if (due != _frameTimerFor)
                {
                    // Relative, in 100 ns units; a deadline already passed
                    // fires at once.
                    long relative = -Math.Max(1, (due - Now) * 10_000);
                    if (!SetWaitableTimerEx(_frameTimer, ref relative, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0))
                    {
                        PadForge.Engine.SdlDiagLog.WriteLine("Touch Controller: SetWaitableTimerEx failed, error " + Marshal.GetLastWin32Error());
                        FrameTimerFired();
                        continue;
                    }
                    _frameTimerFor = due;
                    FrameTimerArmedForTest?.Invoke(due);
                }
                uint woke = MsgWaitForMultipleObjectsEx(1, handles, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                if (woke == WAIT_OBJECT_0)
                {
                    _frameTimerFor = long.MinValue;
                    FrameTimerFired();
                    continue;
                }
                while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE))
                {
                    if (msg.message == WM_QUIT) return;
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
        }

        /// <summary>The frame timer was signaled: the waiting looks are drawn
        /// when their frame is due. A timer that fired for a frame drawn since
        /// by a report finds nothing due.</summary>
        private void FrameTimerFired()
        {
            try
            {
                if (_show != null && _frameDue != long.MinValue)
                {
                    long now = Now;
                    if (now >= _frameDue) DrawFrame(now);
                }
            }
            catch (Exception e) { PadForge.Engine.SdlDiagLog.WriteLine("Touch Controller: " + e.Message); }
            Arm();
        }

        private static bool EnsureClass()
        {
            lock (s_classLock)
            {
                if (s_classRegistered) return true;
                var wc = new WNDCLASSEX
                {
                    cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
                    hInstance = GetModuleHandle(null),
                    lpszClassName = WindowClass,
                };
                s_classRegistered = RegisterClassEx(ref wc) != 0;
                return s_classRegistered;
            }
        }

        private void Drain()
        {
            while (_work.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception e) { PadForge.Engine.SdlDiagLog.WriteLine("Touch Controller: " + e.Message); }
            }
            Arm();
        }

        private static IntPtr StaticWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            var host = t_host;
            if (host == null) return DefWindowProc(hwnd, msg, wParam, lParam);
            try { return host.WndProcOf(hwnd, msg, wParam, lParam); }
            catch (Exception e)
            {
                PadForge.Engine.SdlDiagLog.WriteLine("Touch Controller: " + e.Message);
                return IsPointerMessage(msg) ? IntPtr.Zero : DefWindowProc(hwnd, msg, wParam, lParam);
            }
        }

        private static bool IsPointerMessage(uint msg) => msg >= WM_POINTERUPDATE && msg <= WM_POINTERHWHEEL;

        private IntPtr WndProcOf(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (hwnd == _control)
            {
                switch (msg)
                {
                    case WM_WORK: Drain(); return IntPtr.Zero;
                    case WM_TIMER:
                        // The timer repeats until it is set again: Arm sets
                        // it to the next deadline, or kills it.
                        Tick();
                        Arm();
                        return IntPtr.Zero;
                    case WM_DISPLAYCHANGE:
                        DisplaysChanged();
                        Arm();
                        return IntPtr.Zero;
                }
                return DefWindowProc(hwnd, msg, wParam, lParam);
            }
            if (!t_windows.TryGetValue(hwnd, out var w))
            {
                // A window of the class still being made or already let go:
                // a pointer message is answered all the same, never passed on
                // to become a gesture or a click.
                return IsPointerMessage(msg) ? IntPtr.Zero : DefWindowProc(hwnd, msg, wParam, lParam);
            }
            var result = Handle(w, msg, wParam, lParam, out bool handled);
            if (handled) Arm();
            return handled ? result : DefWindowProc(hwnd, msg, wParam, lParam);
        }

        /// <summary>One message to one of the pad's windows. Test seam: a
        /// test hands synthetic pointer messages here, on this thread.</summary>
        private IntPtr Handle(Window w, uint msg, IntPtr wParam, IntPtr lParam, out bool handled)
        {
            handled = true;
            switch (msg)
            {
                case WM_MOUSEACTIVATE: return (IntPtr)MA_NOACTIVATE;
                case WM_POINTERACTIVATE: return (IntPtr)PA_NOACTIVATE;
                case WM_TABLET_QUERYSYSTEMGESTURESTATUS: return (IntPtr)TabletFlags;
                case WM_POINTERDOWN:
                case WM_POINTERUPDATE:
                case WM_POINTERUP:
                    OnPointer(w, msg, PointerIdOf(wParam));
                    return IntPtr.Zero;
                case WM_POINTERCAPTURECHANGED:
                    LosePointer(PointerIdOf(wParam));
                    return IntPtr.Zero;
                case WM_POINTERENTER:
                case WM_POINTERLEAVE:
                case WM_POINTERWHEEL:
                case WM_POINTERHWHEEL:
                    return IntPtr.Zero;
                case WM_LBUTTONDOWN:
                case WM_MOUSEMOVE:
                case WM_LBUTTONUP:
                    OnMouse(w, msg, lParam);
                    return IntPtr.Zero;
                case WM_CAPTURECHANGED:
                    if (_mouseDown) { _mouseDown = false; _mouseWindow = IntPtr.Zero; LosePointer(MouseId); }
                    return IntPtr.Zero;
                case WM_DISPLAYCHANGE:
                case WM_DPICHANGED:
                    // The service places the pad again when its display
                    // moved or changed size, so the size Windows suggests
                    // for a new scale is not taken.
                    DisplaysChanged();
                    return IntPtr.Zero;
            }
            handled = false;
            return IntPtr.Zero;
        }

        /// <summary>One report for a burst: every top-level window hears
        /// the same WM_DISPLAYCHANGE, and a display that is plugged in or
        /// turned sends several. The report goes once the burst has been
        /// quiet for <see cref="DisplaySettleMs"/>.</summary>
        private void DisplaysChanged()
        {
            if (_show == null) return;
            _displaysDue = Now + DisplaySettleMs;
        }

        // ── Show, Update, TakeDown ──

        /// <summary>The thread's clock in milliseconds: the performance
        /// counter, since Environment.TickCount64 moves in steps of the
        /// system timer (about 15.6 ms), longer than a frame of a 120 or
        /// 240 Hz display.</summary>
        private long Now => ClockForTest?.Invoke() ?? System.Diagnostics.Stopwatch.GetTimestamp() / TicksPerMs;

        private static readonly long TicksPerMs = Math.Max(1, System.Diagnostics.Stopwatch.Frequency / 1000);

        /// <summary>The thread's clock as the frames read it.</summary>
        internal long NowForTest => Now;

        private void ShowNow(TouchControllerShow show)
        {
            EndGrip(report: false);
            CloseMenu();
            DestroyAll();
            _routes.Clear();
            _show = show;
            if (_play == null || !ReferenceEquals(_play.Device, show.Device)) _play = new TouchPlay(show.Device);
            _play.SlideBetweenButtons = show.Look.SlideBetweenButtons;
            _play.Begin(show.Scene);
            _play.Changes.Clear();
            // The touches of the windows before are dropped and nothing
            // writes for them any more, so this thread lets the device go.
            show.Device.ReleaseAll();
            _covered = false;
            _fade = 1;
            _shownAt = Now;
            _framePeriodMs = 1000.0 / FramesPerSecondOf(show.Display);
            _lastFrame = long.MinValue;
            _frameDue = long.MinValue;
            _otherPlays = false;
            _lastOtherLook = long.MinValue;
            if (!show.HiddenToGrip) BuildClusters();
            BuildGrip();
            // After every Show, a game in exclusive full screen is reported
            // again (ITouchControllerCommands.ReportExclusiveFullScreen).
            _lastTend = long.MinValue;
            Tend(Now);
        }

        private void UpdateNow(TouchControllerShow show)
        {
            if (_show == null || show.Version != _show.Version) { ShowNow(show); return; }
            var before = _show;
            _show = show;
            _play.SlideBetweenButtons = show.Look.SlideBetweenButtons;
            if (show.HiddenToGrip)
            {
                // The pad hides: its touches go, the grip's own stays, since
                // a hold of the grip is what hid it.
                DropPlay();
                DestroyClusters();
                _play.Begin(show.Scene);
                _play.Changes.Clear();
                show.Device.ReleaseAll();
            }
            else if (before.HiddenToGrip || !_play.Carry(show.Scene))
            {
                // Shown again, or placed elsewhere by a new Size.
                DropPlay();
                DestroyClusters();
                _play.Begin(show.Scene);
                _play.Changes.Clear();
                show.Device.ReleaseAll();
                BuildClusters();
            }
            else
            {
                // The same controls in the same places: a new look, new
                // labels or a new face. The touches stay.
                _play.Changes.Clear();
                foreach (var w in _clusters) { Affinity(w); Render(w); }
            }
            BuildGrip();
            if (_menu != null) { Affinity(_menu); RenderMenu(); }
        }

        private void TakeDownNow()
        {
            EndGrip(report: false);
            CloseMenu();
            DestroyAll();
            _routes.Clear();
            var show = _show;
            _show = null;
            _play?.Begin(null);
            _covered = false;
            _displaysDue = long.MinValue;
            _frameDue = long.MinValue;
            show?.Device.ReleaseAll();
            if (_control != IntPtr.Zero) KillTimer(_control, TimerId);
            _armedFor = long.MinValue;
            // The drawing memory goes with the pad: the thread lives on
            // while PadForge runs, and the next Show makes what it draws.
            PadRenderer.ForgetThreadTargets();
            OverlayArt.ForgetThreadTargets();
            _part = Array.Empty<byte>();
        }

        /// <summary>Every touch on the controls dropped, routes and all; the
        /// grip's and the menu's stay.</summary>
        private void DropPlay()
        {
            _play?.Clear();
            var gone = new List<uint>();
            foreach (var (id, route) in _routes) if (route is Route.Play or Route.Palm) gone.Add(id);
            foreach (var id in gone) _routes.Remove(id);
        }

        // ── Windows ──

        /// <summary>Where the scene's top-left is on the screen: the
        /// display's corner, or far off every monitor in a test host.</summary>
        internal (int X, int Y) Origin
            => OffLimitsForTest ? (OffMonitor, OffMonitor) : (_show?.Display.Left ?? 0, _show?.Display.Top ?? 0);

        private void BuildClusters()
        {
            var scene = _show.Scene;
            _windowOf = new int[scene.Count];
            Array.Fill(_windowOf, -1);
            foreach (var cw in scene.ClusterWindows())
            {
                var w = Create(Kind.Cluster, cw.Place);
                if (w == null) continue;
                w.Controls = cw.Controls;
                foreach (int i in cw.Controls) _windowOf[i] = _clusters.Count;
                _clusters.Add(w);
                Render(w);
            }
            foreach (var w in _clusters) Raise(w);
        }

        private void DestroyClusters()
        {
            foreach (var w in _clusters) Destroy(w);
            _clusters.Clear();
            _windowOf = Array.Empty<int>();
        }

        private void DestroyAll()
        {
            DestroyClusters();
            if (_grip != null) { Destroy(_grip); _grip = null; }
            if (_menu != null) { Destroy(_menu); _menu = null; }
        }

        private Window Create(Kind kind, PadPixelRect place)
        {
            if (place.W <= 0 || place.H <= 0) return null;
            var (ox, oy) = Origin;
            var hwnd = CreateWindowEx(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, WindowClass, WindowTitle,
                WS_POPUP, ox + place.X, oy + place.Y, place.W, place.H, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                PadForge.Engine.SdlDiagLog.WriteLine("Touch Controller: CreateWindowEx failed for the " + kind + ", error " + Marshal.GetLastWin32Error());
                return null;
            }
            var w = new Window { Hwnd = hwnd, Kind = kind, Place = place, Buffer = new byte[place.W * place.H * 4] };
            var header = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = place.W,
                biHeight = -place.H,
                biPlanes = 1,
                biBitCount = 32,
            };
            w.Bitmap = CreateDIBSection(IntPtr.Zero, ref header, 0, out w.Bits, IntPtr.Zero, 0);
            w.Dc = CreateCompatibleDC(IntPtr.Zero);
            if (w.Bitmap == IntPtr.Zero || w.Dc == IntPtr.Zero || w.Bits == IntPtr.Zero)
            {
                Destroy(w);
                return null;
            }
            w.Old = SelectObject(w.Dc, w.Bitmap);
            t_windows[hwnd] = w;
            // Press and hold, tap feedback, touch visuals and flicks off.
            SetProp(hwnd, TabletPenServiceProperty, (IntPtr)TabletFlags);
            foreach (int feedback in TouchFeedbackKinds)
            {
                int off = 0;
                SetWindowFeedbackSetting(hwnd, feedback, 0, sizeof(int), ref off);
            }
            Affinity(w);
            return w;
        }

        private void Destroy(Window w)
        {
            if (w.Hwnd != IntPtr.Zero)
            {
                if (_mouseDown && _mouseWindow == w.Hwnd)
                {
                    // Its WM_CAPTURECHANGED reaches a window no longer read.
                    _mouseDown = false;
                    _mouseWindow = IntPtr.Zero;
                    LosePointer(MouseId);
                    ReleaseCapture();
                }
                t_windows?.Remove(w.Hwnd);
                // SetProp's page: every property a window was given is
                // removed before the window is destroyed.
                RemoveProp(w.Hwnd, TabletPenServiceProperty);
                DestroyWindow(w.Hwnd);
                w.Hwnd = IntPtr.Zero;
            }
            if (w.Dc != IntPtr.Zero)
            {
                if (w.Old != IntPtr.Zero) SelectObject(w.Dc, w.Old);
                DeleteDC(w.Dc);
                w.Dc = IntPtr.Zero;
            }
            if (w.Bitmap != IntPtr.Zero) { DeleteObject(w.Bitmap); w.Bitmap = IntPtr.Zero; }
            w.Shown = false;
        }

        /// <summary>Hide From Recordings: the window shows on the screen and
        /// is left out of screenshots, recordings and streams
        /// (WDA_EXCLUDEFROMCAPTURE).</summary>
        private void Affinity(Window w)
        {
            if (w?.Hwnd == IntPtr.Zero || _show == null) return;
            SetWindowDisplayAffinity(w.Hwnd, _show.Look.HideFromRecordings ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }

        /// <summary>Shown without activation, on top of the topmost windows.</summary>
        private static void Raise(Window w)
        {
            if (w == null || w.Hwnd == IntPtr.Zero) return;
            if (!w.Shown) ShowWindow(w.Hwnd, SW_SHOWNOACTIVATE);
            SetWindowPos(w.Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            w.Shown = true;
        }

        private IEnumerable<Window> AllWindows()
        {
            foreach (var w in _clusters) yield return w;
            if (_grip != null) yield return _grip;
            if (_menu != null) yield return _menu;
        }

        // ── Drawing ──

        private PadRenderOptions Options => new() { Opacity = _show.Look.Opacity, Fade = _fade, HitFill = true };

        private void Render(Window w)
        {
            PadRenderer.Render(_show.Scene, w.Controls, w.Place, Options, w.Buffer);
            Present(w, null);
        }

        /// <summary>The window's buffer to the screen, the whole of it or
        /// only <paramref name="dirty"/>, in the window's pixels.</summary>
        private void Present(Window w, PadPixelRect? dirty)
        {
            if (w.Hwnd == IntPtr.Zero) return;
            int stride = w.Place.W * 4;
            if (dirty is { } d)
                for (int y = d.Y; y < d.Bottom; y++)
                    Marshal.Copy(w.Buffer, y * stride + d.X * 4, w.Bits + y * stride + d.X * 4, d.W * 4);
            else Marshal.Copy(w.Buffer, 0, w.Bits, w.Buffer.Length);

            var (ox, oy) = Origin;
            var dst = new POINT { X = ox + w.Place.X, Y = oy + w.Place.Y };
            var size = new SIZE { Cx = w.Place.W, Cy = w.Place.H };
            var src = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            var rect = dirty is { } r ? new RECT { Left = r.X, Top = r.Y, Right = r.Right, Bottom = r.Bottom } : default;
            bool presented = false;
            var pins = new[] { GCHandle.Alloc(dst, GCHandleType.Pinned), GCHandle.Alloc(size, GCHandleType.Pinned),
                GCHandle.Alloc(src, GCHandleType.Pinned), GCHandle.Alloc(blend, GCHandleType.Pinned), GCHandle.Alloc(rect, GCHandleType.Pinned) };
            try
            {
                var info = new UPDATELAYEREDWINDOWINFO
                {
                    cbSize = Marshal.SizeOf<UPDATELAYEREDWINDOWINFO>(),
                    pptDst = pins[0].AddrOfPinnedObject(),
                    psize = pins[1].AddrOfPinnedObject(),
                    hdcSrc = w.Dc,
                    pptSrc = pins[2].AddrOfPinnedObject(),
                    pblend = pins[3].AddrOfPinnedObject(),
                    dwFlags = ULW_ALPHA,
                    prcDirty = dirty != null ? pins[4].AddrOfPinnedObject() : IntPtr.Zero,
                };
                presented = UpdateLayeredWindowIndirect(w.Hwnd, ref info);
                if (!presented)
                    PadForge.Engine.SdlDiagLog.WriteLine("Touch Controller: UpdateLayeredWindowIndirect failed, error " + Marshal.GetLastWin32Error());
            }
            finally
            {
                foreach (var pin in pins) pin.Free();
            }
            PresentedForTest?.Invoke(w.Kind.ToString(), dirty ?? new PadPixelRect(0, 0, w.Place.W, w.Place.H), presented);
        }

        /// <summary>
        /// The looks that changed reach the screen at most once a frame of
        /// the pad's display, at its refresh rate up to
        /// <see cref="MostFramesPerSecond"/>. The device is written on every pointer message,
        /// so the engine sees each one at once, but a touch screen reports
        /// 120 to 240 times a second and the screen shows 60 or so frames:
        /// drawing every report would draw frames no one sees. A change that
        /// comes a refresh or more after the last frame is drawn now; one that
        /// comes sooner waits for the frame timer at the next refresh (Loop),
        /// and every
        /// change until then joins it. TouchPlay lists each control once with
        /// the look it was last drawn in, so the frame draws again the parts
        /// where it was and where it is, and shows the last state. Nothing is
        /// scheduled while nothing waits.
        /// </summary>
        private void DrawSoon(long now)
        {
            if (_play == null || _play.Changes.Count == 0) return;
            if (Since(_lastFrame, now) >= _framePeriodMs) DrawFrame(now);
            else if (_frameDue == long.MinValue) _frameDue = _lastFrame + (long)Math.Ceiling(_framePeriodMs);
        }

        private void DrawFrame(long now)
        {
            _frameDue = long.MinValue;
            _lastFrame = now;
            RenderChanges();
        }

        /// <summary>The refresh rate of the display the pad is on, in hertz:
        /// DEVMODE's dmDisplayFrequency for the display's current mode
        /// (EnumDisplaySettings with ENUM_CURRENT_SETTINGS), by the device
        /// name of the monitor that holds the display's rectangle. 0 and 1
        /// are the hardware's default and read as <see cref="DefaultRefreshHz"/>.</summary>
        internal int RefreshOf(TouchControllerDisplay display)
        {
            if (RefreshForTest != null) return Math.Max(1, RefreshForTest());
            return RefreshAt(display.Left, display.Top, display.Width, display.Height);
        }

        /// <summary>The refresh rate of the display that holds most of a
        /// rectangle, in hertz (<see cref="RefreshOf"/>).</summary>
        internal static int RefreshAt(int left, int top, int width, int height)
        {
            var rect = new RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
            var monitor = MonitorFromRect(ref rect, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfoEx(monitor, ref info)) return DefaultRefreshHz;
            return RefreshOf(info.szDevice) is > 0 and var hertz ? hertz : DefaultRefreshHz;
        }

        /// <summary>The refresh rate of the display with that Windows name, in
        /// hertz, or 0 when Windows does not say.</summary>
        internal static int RefreshOf(string device)
        {
            var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
            return EnumDisplaySettings(device, ENUM_CURRENT_SETTINGS, ref mode) && mode.dmDisplayFrequency > 1 ? (int)mode.dmDisplayFrequency : 0;
        }

        /// <summary>Test seam: the display's refresh rate in place of
        /// Windows'.</summary>
        internal Func<int> RefreshForTest;

        /// <summary>The frames a second the pad is drawn at on its display:
        /// the display's refresh rate, at most
        /// <see cref="MostFramesPerSecond"/>.</summary>
        internal int FramesPerSecondOf(TouchControllerDisplay display) => Math.Min(MostFramesPerSecond, RefreshOf(display));

        /// <summary>The controls whose looks changed, each window drawn again
        /// over the union of its controls' changed parts only.</summary>
        private void RenderChanges()
        {
            var changes = _play.Changes;
            if (changes.Count == 0) return;
            var scene = _show.Scene;
            var union = new PadPixelRect?[_clusters.Count];
            foreach (var (i, before) in changes)
            {
                int wi = i < _windowOf.Length ? _windowOf[i] : -1;
                if (wi < 0) continue;
                var part = scene.DirtyBetween(i, before, scene.Looks[i]);
                if (part.W <= 0 || part.H <= 0) continue;
                union[wi] = union[wi] is { } u ? Union(u, part) : part;
            }
            changes.Clear();
            for (int wi = 0; wi < _clusters.Count; wi++)
            {
                if (union[wi] is not { } part) continue;
                var w = _clusters[wi];
                var clip = Intersect(part, w.Place);
                if (clip.W <= 0 || clip.H <= 0) continue;
                int bytes = clip.W * clip.H * 4;
                if (_part.Length < bytes) _part = new byte[bytes];
                PadRenderer.Render(scene, scene.ControlsMeeting(clip, w.Controls), clip, Options, _part);
                int stride = w.Place.W * 4;
                for (int y = 0; y < clip.H; y++)
                    Buffer.BlockCopy(_part, y * clip.W * 4, w.Buffer, (clip.Y - w.Place.Y + y) * stride + (clip.X - w.Place.X) * 4, clip.W * 4);
                Present(w, new PadPixelRect(clip.X - w.Place.X, clip.Y - w.Place.Y, clip.W, clip.H));
            }
        }

        private static PadPixelRect Union(PadPixelRect a, PadPixelRect b)
        {
            int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
            return new PadPixelRect(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
        }

        private static PadPixelRect Intersect(PadPixelRect a, PadPixelRect b)
        {
            int x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y);
            int r = Math.Min(a.Right, b.Right), btm = Math.Min(a.Bottom, b.Bottom);
            return r > x && btm > y ? new PadPixelRect(x, y, r - x, btm - y) : default;
        }

        // ── The grip and its menu ──

        /// <summary>A unit of the display: a hundredth of its shorter side,
        /// the pads' own unit (PadPlacement.Short).</summary>
        private double Unit => Math.Max(1, Math.Min(_show.Scene.ScreenWidth, _show.Scene.ScreenHeight) / PadPlacement.Short);

        /// <summary>The grip's window in the scene's pixels and its bar
        /// inside the window. The bar is PadGripMark's, the size and place
        /// Arrange draws and moves: the top's middle, or where the pad keeps
        /// it for the arrangement in play, inside the display. The window
        /// reaches past the bar on every side, as far as the display, so a
        /// thumb that lands just off it still takes the grip.</summary>
        internal (PadPixelRect Window, Rect Mark) GripPlace()
        {
            double reach = Math.Max(10, 3 * Unit);
            double sw = _show.Scene.ScreenWidth, sh = _show.Scene.ScreenHeight;
            var mark = PadGripMark.Rect(PadGripMark.Of(PadPlacement.Read(_show.Pad), _show.Scene.Placement.Face, sw, sh), sw, sh);
            int x = (int)Math.Floor(Math.Max(0, mark.X - reach)), y = (int)Math.Floor(Math.Max(0, mark.Y - reach));
            int right = (int)Math.Ceiling(Math.Min(sw, mark.Right + reach)), bottom = (int)Math.Ceiling(Math.Min(sh, mark.Bottom + reach));
            return (new PadPixelRect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y)), new Rect(mark.X - x, mark.Y - y, mark.W, mark.H));
        }

        private void BuildGrip()
        {
            var (place, _) = GripPlace();
            if (_grip != null && _grip.Place != place)
            {
                // A grip held while its window goes is let go with it.
                if (_gripPressed) EndGrip(report: true);
                Destroy(_grip);
                _grip = null;
            }
            _grip ??= Create(Kind.Grip, place);
            if (_grip == null) return;
            Affinity(_grip);
            RenderGrip();
            Raise(_grip);
        }

        private void RenderGrip()
        {
            if (_grip == null || _show == null) return;
            var (_, mark) = GripPlace();
            double opacity = _show.HiddenToGrip ? OverlayArt.DimmedOpacity : Math.Max(OverlayArt.DimmedOpacity, _show.Look.Opacity * _fade);
            if (_gripPressed) opacity = 1;
            OverlayArt.DrawGrip(_grip.Buffer, _grip.Place.W, _grip.Place.H, mark, _show.Scene.Palette, _gripPressed, opacity);
            Present(_grip, null);
        }

        private double RowHeight => Math.Max(44, 9 * Unit);
        private double MenuPad => Math.Max(6, 1.5 * Unit);

        /// <summary>The menu's window, below the grip, or above it when the
        /// grip sits low.</summary>
        internal PadPixelRect MenuPlace()
        {
            var (g, _) = GripPlace();
            double u = Unit;
            int w = (int)Math.Ceiling(Math.Max(180, 34 * u));
            int h = (int)Math.Ceiling(_menuWords.Length * RowHeight + 2 * MenuPad);
            double sw = _show.Scene.ScreenWidth, sh = _show.Scene.ScreenHeight;
            int x = (int)Math.Round(Math.Clamp(g.X + g.W / 2.0 - w / 2.0, 0, Math.Max(0, sw - w)));
            int below = g.Bottom + (int)Math.Round(u);
            int y = below + h <= sh ? below : Math.Max(0, g.Y - (int)Math.Round(u) - h);
            return new PadPixelRect(x, y, Math.Min(w, (int)sw), Math.Min(h, (int)sh));
        }

        private void OpenMenu()
        {
            if (_show == null || _menu != null) return;
            _menu = Create(Kind.Menu, MenuPlace());
            if (_menu == null) return;
            _menuRow = -1;
            _menuUntil = Now + MenuOpenMs;
            RenderMenu();
            Raise(_menu);
        }

        private void CloseMenu()
        {
            if (_menu != null) { Destroy(_menu); _menu = null; }
            _menuRow = -1;
            _menuPressed = false;
            _menuUntil = long.MinValue;
            var gone = new List<uint>();
            foreach (var (id, route) in _routes) if (route == Route.Menu) gone.Add(id);
            foreach (var id in gone) _routes.Remove(id);
        }

        private void RenderMenu()
        {
            if (_menu == null || _show == null) return;
            OverlayArt.DrawMenu(_menu.Buffer, _menu.Place.W, _menu.Place.H, _menuWords, _menuRow, _show.Scene.Palette,
                _show.Scene.Face, RowHeight, MenuPad);
            Present(_menu, null);
        }

        private int MenuRowAt(double x, double y)
        {
            if (_menu == null) return -1;
            double lx = x - _menu.Place.X, ly = y - _menu.Place.Y;
            for (int r = 0; r < _menuWords.Length; r++)
            {
                var row = OverlayArt.RowRect(r, _menu.Place.W, RowHeight, MenuPad);
                if (row.Contains(lx, ly)) return r;
            }
            return -1;
        }

        private void GripDown(uint id, double x, double y, long now)
        {
            if (_gripPressed) return;
            _gripPressed = true;
            _gripHolding = false;
            _gripDownAt = now;
            _gripDownX = x;
            _gripDownY = y;
            _gripMoved = 0;
            RenderGrip();
        }

        private void GripMove(double x, double y)
            => _gripMoved = Math.Max(_gripMoved, Math.Sqrt((x - _gripDownX) * (x - _gripDownX) + (y - _gripDownY) * (y - _gripDownY)));

        private void GripUp(long now)
        {
            bool holding = _gripHolding;
            bool tap = !holding && now - _gripDownAt < GripHoldMs && _gripMoved <= Math.Max(8, 3 * Unit);
            EndGrip(report: true);
            if (!tap || _show == null) return;
            if (_show.HiddenToGrip) { CloseMenu(); _commands?.ShowFromGrip(); }
            else if (_menu != null) CloseMenu();
            else OpenMenu();
        }

        /// <summary>The grip let go: a hold that hid the pad shows it again
        /// when <paramref name="report"/>. A Show and a TakeDown end the hold
        /// themselves, so they report nothing.</summary>
        private void EndGrip(bool report)
        {
            bool holding = _gripHolding;
            int version = _show?.Version ?? 0;
            _gripPressed = false;
            _gripHolding = false;
            var gone = new List<uint>();
            foreach (var (id, route) in _routes) if (route == Route.Grip) gone.Add(id);
            foreach (var id in gone) _routes.Remove(id);
            RenderGrip();
            if (holding && report) _commands?.HoldHidden(version, false);
        }

        private void MenuPress(uint id, double x, double y)
        {
            _menuPressed = true;
            _menuRow = MenuRowAt(x, y);
            _menuUntil = Now + MenuOpenMs;
            RenderMenu();
        }

        private void MenuMove(double x, double y)
        {
            int row = MenuRowAt(x, y);
            if (row == _menuRow) return;
            _menuRow = row;
            RenderMenu();
        }

        private void MenuRelease(double x, double y, bool lifted)
        {
            int row = lifted ? MenuRowAt(x, y) : -1;
            bool chosen = row >= 0 && row == _menuRow;
            _menuPressed = false;
            _menuRow = -1;
            if (!chosen)
            {
                RenderMenu();
                return;
            }
            CloseMenu();
            switch (row)
            {
                case 0: _commands?.HideToGrip(); break;
                case 1: _commands?.Arrange(); break;
                case 2: _commands?.SwitchPad(1); break;
            }
        }

        // ── Pointers ──

        /// <summary>A pointer's place and flags as GetPointerInfo gives them:
        /// screen pixels (ptPixelLocation), POINTER_FLAGS and the source
        /// device's handle.</summary>
        internal readonly record struct PointerReading(int X, int Y, uint Flags, IntPtr Source);

        /// <summary>Test seam: a pointer's reading in place of
        /// GetPointerInfo's, so a test's synthetic messages carry their
        /// places. Null in production.</summary>
        internal Func<uint, PointerReading?> PointerSeam;

        private bool Read(uint id, out PointerReading reading)
        {
            if (PointerSeam != null)
            {
                var seamed = PointerSeam(id);
                reading = seamed ?? default;
                return seamed != null;
            }
            if (!GetPointerInfo(id, out var info))
            {
                reading = default;
                return false;
            }
            reading = new PointerReading(info.ptPixelLocation.X, info.ptPixelLocation.Y, info.pointerFlags, info.sourceDevice);
            return true;
        }

        private void OnPointer(Window w, uint msg, uint id)
        {
            if (!Read(id, out var p))
            {
                if (msg == WM_POINTERUP) LosePointer(id);
                return;
            }
            uint flags = p.Flags;
            if ((flags & POINTER_FLAG_CANCELED) != 0) { LosePointer(id); return; }
            // A palm: a contact the device marks as not intended. A device
            // that never marks confidence is taken at its word for every
            // contact, so a screen without the mark keeps working; once one
            // has marked a contact, its unmarked contacts are palms. A
            // contact that loses the mark while held is let go.
            if ((flags & POINTER_FLAG_CONFIDENCE) != 0) _confidentSources.Add(p.Source);
            bool palm = (flags & POINTER_FLAG_CONFIDENCE) == 0 && _confidentSources.Contains(p.Source);
            var (ox, oy) = Origin;
            double x = p.X - ox + 0.5, y = p.Y - oy + 0.5;
            Dispatch(w, msg, id, x, y, palm);
        }

        private void OnMouse(Window w, uint msg, IntPtr lParam)
        {
            // A touch's or a pen's mouse message: its pointer messages are
            // read already.
            if (((uint)(long)GetMessageExtraInfo() & SIGNATURE_MASK) == MI_WP_SIGNATURE) return;
            double x = w.Place.X + LowSigned(lParam) + 0.5, y = w.Place.Y + HighSigned(lParam) + 0.5;
            switch (msg)
            {
                case WM_LBUTTONDOWN:
                    _mouseDown = true;
                    _mouseWindow = w.Hwnd;
                    SetCapture(w.Hwnd);
                    Dispatch(w, WM_POINTERDOWN, MouseId, x, y, false);
                    break;
                case WM_MOUSEMOVE:
                    if (_mouseDown) Dispatch(w, WM_POINTERUPDATE, MouseId, x, y, false);
                    break;
                case WM_LBUTTONUP:
                    if (!_mouseDown) break;
                    _mouseDown = false;
                    _mouseWindow = IntPtr.Zero;
                    Dispatch(w, WM_POINTERUP, MouseId, x, y, false);
                    ReleaseCapture();
                    break;
            }
        }

        /// <summary>A pointer's message, at (x, y) in the scene's pixels: a
        /// pointer belongs to what it landed on, the controls, the grip or
        /// the menu, for its whole life.</summary>
        private void Dispatch(Window w, uint msg, uint id, double x, double y, bool palm)
        {
            if (_show == null) return;
            long now = Now;
            if (msg == WM_POINTERDOWN)
            {
                if (_routes.ContainsKey(id)) LosePointer(id);
                var route = palm ? Route.Palm : w.Kind switch
                {
                    Kind.Grip => Route.Grip,
                    Kind.Menu => Route.Menu,
                    _ => Route.Play,
                };
                if (route == Route.Grip && _gripPressed) route = Route.None;
                _routes[id] = route;
                switch (route)
                {
                    case Route.Play:
                    {
                        // The device first: a faded pad's first touch lands
                        // before the pad is drawn back.
                        bool pressed = _play.Down(id, x, y, now);
                        if (_fade < 1) WakeFromFade(now);
                        else DrawSoon(now);
                        if (pressed) Feedback();
                        break;
                    }
                    case Route.Grip:
                        GripDown(id, x, y, now);
                        break;
                    case Route.Menu:
                        MenuPress(id, x, y);
                        break;
                }
                return;
            }
            if (!_routes.TryGetValue(id, out var r)) return;
            if (palm && r == Route.Play)
            {
                LosePointer(id);
                _routes[id] = Route.Palm;
                return;
            }
            bool up = msg == WM_POINTERUP;
            switch (r)
            {
                case Route.Play:
                {
                    bool pressed = false;
                    if (up) _play.Up(id, now);
                    else pressed = _play.Move(id, x, y, now);
                    DrawSoon(now);
                    if (pressed) Feedback();
                    break;
                }
                case Route.Grip:
                    if (up) GripUp(now);
                    else GripMove(x, y);
                    break;
                case Route.Menu:
                    if (up) MenuRelease(x, y, lifted: true);
                    else MenuMove(x, y);
                    break;
            }
            if (up) _routes.Remove(id);
        }

        /// <summary>A pointer gone without an up: canceled, or its capture
        /// lost (WM_POINTERCAPTURECHANGED). What it held is let go.</summary>
        private void LosePointer(uint id)
        {
            if (!_routes.TryGetValue(id, out var r)) return;
            _routes.Remove(id);
            switch (r)
            {
                case Route.Play:
                    _play.Lose(id);
                    DrawSoon(Now);
                    break;
                case Route.Grip:
                    EndGrip(report: true);
                    break;
                case Route.Menu:
                    MenuRelease(0, 0, lifted: false);
                    break;
            }
        }

        // ── Press Sound and Press Rumble ──

        /// <summary>Test seam: told of each press's feedback, sound and
        /// rumble, in place of playing it.</summary>
        internal Action<bool, bool> FeedbackForTest;

        /// <summary>A press's click and pulse, once the device is written:
        /// posted to the thread pool, since the first sound opens an audio
        /// output under the sound service's lock.</summary>
        private void Feedback()
        {
            var look = _show.Look;
            if (!look.PressSound && !look.PressRumble) return;
            if (FeedbackForTest != null) { FeedbackForTest(look.PressSound, look.PressRumble); return; }
            bool sound = look.PressSound, rumble = look.PressRumble;
            var engine = _engine;
            ThreadPool.UnsafeQueueUserWorkItem(_ => TouchControllerPressFeedback.Play(sound, rumble, engine?.Invoke()), null);
        }

        // ── Time: fades, the grip's hold, the click, the once-a-second tend ──

        /// <summary>Test seam: the clock in place of the performance counter's
        /// milliseconds.</summary>
        internal Func<long> ClockForTest;

        /// <summary>Test seam: whether a game in exclusive full screen covers
        /// the pad's display, in place of Windows'.</summary>
        internal Func<bool> CoveredForTest;

        private void WakeFromFade(long now)
        {
            if (_fade >= 1) return;
            _fade = 1;
            _lastFadeStep = now;
            foreach (var w in _clusters) Render(w);
            RenderGrip();
            // The whole windows hold every look now.
            _play?.Changes.Clear();
            _lastFrame = now;
            _frameDue = long.MinValue;
        }

        private void Tick()
        {
            if (_show == null) return;
            long now = Now;
            _play?.Tick(now);
            if (_frameDue != long.MinValue && now >= _frameDue) DrawFrame(now);
            else if (_play != null) DrawSoon(now);
            if (_gripPressed && !_gripHolding && !_show.HiddenToGrip && now - _gripDownAt >= GripHoldMs)
            {
                // Held: the pad hides while the grip is held.
                _gripHolding = true;
                CloseMenu();
                _commands?.HoldHidden(_show.Version, true);
            }
            if (_menu != null && !_menuPressed && now >= _menuUntil) CloseMenu();
            if (_displaysDue != long.MinValue && now >= _displaysDue)
            {
                _displaysDue = long.MinValue;
                // A new mode can change the refresh rate and nothing else, and
                // the service then places nothing again.
                if (_show != null) _framePeriodMs = 1000.0 / FramesPerSecondOf(_show.Display);
                _commands?.ReportDisplayChanged();
            }
            if (_show == null) return;
            var look = _show.Look;
            if (look.FadeWhileOtherPlays && !_show.HiddenToGrip && Since(_lastOtherLook, now) >= OtherLookMs)
            {
                _lastOtherLook = now;
                _otherPlays = _show.AnotherDevicePlays?.Invoke() == true;
            }
            StepFade(now);
            if (Since(_lastTend, now) >= TendMs) Tend(now);
        }

        /// <summary>The fade the rules ask for now: none while a touch is
        /// down or soon after one, and a fade to nothing after Fade When
        /// Idle's seconds without a touch, or while another device on the
        /// pad's virtual controller plays. A faded pad keeps its hit shapes,
        /// so the first touch lands and brings it back.</summary>
        internal static bool FadedNow(TouchControllerLook look, int contacts, bool gripHeld, long sinceTouchMs, bool otherPlays)
        {
            if (contacts > 0 || gripHeld) return false;
            if (look.FadeIdleSeconds > 0 && sinceTouchMs >= look.FadeIdleSeconds * 1000L) return true;
            return look.FadeWhileOtherPlays && otherPlays && sinceTouchMs >= OtherQuietMs;
        }

        private long SinceTouch(long now)
        {
            return Since(Math.Max(_play?.LastTouchMs ?? long.MinValue, _shownAt), now);
        }

        private long _shownAt = long.MinValue;

        /// <summary>The time from <paramref name="since"/> to now, endless
        /// for a time that never was (long.MinValue).</summary>
        private static long Since(long since, long now) => since == long.MinValue ? long.MaxValue : now - since;

        private void StepFade(long now)
        {
            if (_show == null || _show.HiddenToGrip || _clusters.Count == 0) return;
            bool faded = FadedNow(_show.Look, _play.ContactCount, _gripPressed, SinceTouch(now), _otherPlays);
            double target = faded ? 0 : 1;
            if (_fade == target) return;
            if (target > _fade) { WakeFromFade(now); return; }
            if (Since(_lastFadeStep, now) < FadeStepMs) return;
            _lastFadeStep = now;
            _fade = Math.Max(0, _fade - (double)FadeStepMs / FadeMs);
            foreach (var w in _clusters) Render(w);
            RenderGrip();
        }

        /// <summary>Once a second while a pad is up: back above a game that
        /// went on top (the Screen Overlay's check, KeepAboveOthers), and a
        /// look at exclusive full screen. Windows sends no notice when a
        /// full-screen program starts or stops
        /// (SHQueryUserNotificationState's remarks), so it is asked. A
        /// covering game is reported for the page's status card, and the
        /// windows stay up and keep taking touches (TouchControllerAbsence's
        /// contract): how a game that runs borderless under full-screen
        /// optimizations answers is not known, so the pad and its grip never
        /// step aside on the signal. The touches down are dropped, since the
        /// service lets every control go.</summary>
        private void Tend(long now)
        {
            _lastTend = now;
            if (_show == null) return;
            bool covered = CoveredNow();
            if (covered != _covered)
            {
                _covered = covered;
                if (covered)
                {
                    EndGrip(report: true);
                    DropPlay();
                    DrawSoon(now);
                    _show.Device.ReleaseAll();
                }
                _commands?.ReportExclusiveFullScreen(_show.Version, covered);
            }
            if (!OffLimitsForTest)
                foreach (var w in AllWindows())
                    if (w.Shown) PadForge.Views.ScreenOverlay.KeepAboveOthers(w.Hwnd, PadForge.Views.ScreenOverlay.IsOurWindow);
        }

        /// <summary>Whether a Direct3D program runs in exclusive full screen
        /// with its window on the pad's display. The state is the whole
        /// session's, so a game on another display hides nothing.</summary>
        private bool CoveredNow()
        {
            if (CoveredForTest != null) return CoveredForTest();
            if (OffLimitsForTest) return false;
            if (!InExclusiveFullScreen()) return false;
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            var monitor = MonitorFromWindow(foreground, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return false;
            var d = _show.Display;
            return info.rcMonitor.Left == d.Left && info.rcMonitor.Top == d.Top
                   && info.rcMonitor.Right - info.rcMonitor.Left == d.Width && info.rcMonitor.Bottom - info.rcMonitor.Top == d.Height;
        }

        /// <summary>One timer at the soonest deadline while a pad is up, none
        /// while nothing is. Without a frame timer the loop waits only in
        /// GetMessage, so a waiting frame's deadline is one of them.</summary>
        private void Arm()
        {
            if (_control == IntPtr.Zero) return;
            if (_show == null)
            {
                if (_armedFor != long.MinValue) { KillTimer(_control, TimerId); _armedFor = long.MinValue; }
                return;
            }
            long now = Now;
            long due = _lastTend == long.MinValue ? now : _lastTend + TendMs;
            due = Math.Min(due, _play?.NextDeadline ?? long.MaxValue);
            if (_gripPressed && !_gripHolding) due = Math.Min(due, _gripDownAt + GripHoldMs);
            if (_menu != null && !_menuPressed) due = Math.Min(due, _menuUntil);
            if (_displaysDue != long.MinValue) due = Math.Min(due, _displaysDue);
            if (_frameTimer == IntPtr.Zero && _frameDue != long.MinValue) due = Math.Min(due, _frameDue);
            var look = _show.Look;
            if (!_show.HiddenToGrip && _clusters.Count > 0)
            {
                long since = SinceTouch(now);
                bool faded = FadedNow(look, _play.ContactCount, _gripPressed, since, _otherPlays);
                if (faded && _fade > 0) due = Math.Min(due, _lastFadeStep == long.MinValue ? now : _lastFadeStep + FadeStepMs);
                else if (!faded && _fade < 1) due = now;
                if (!faded && look.FadeIdleSeconds > 0 && _play.ContactCount == 0 && !_gripPressed && since != long.MaxValue)
                    due = Math.Min(due, now - since + look.FadeIdleSeconds * 1000L);
                if (look.FadeWhileOtherPlays) due = Math.Min(due, _lastOtherLook == long.MinValue ? now : _lastOtherLook + OtherLookMs);
            }
            due = Math.Max(due, now + 1);
            if (due == _armedFor) return;
            _armedFor = due;
            SetTimer(_control, TimerId, (uint)Math.Min(int.MaxValue, due - now), IntPtr.Zero);
        }

        // ── Test seams ──

        /// <summary>Runs <paramref name="action"/> on the overlay's thread
        /// after everything posted before it, and waits for it.</summary>
        internal void OnThreadForTest(Action action)
        {
            if (ReferenceEquals(Thread.CurrentThread, _thread)) { action(); return; }
            using var done = new ManualResetEventSlim();
            Exception failure = null;
            Post(() =>
            {
                try { action(); }
                catch (Exception e) { failure = e; }
                finally { done.Set(); }
            });
            if (!done.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("The overlay's thread did not answer.");
            if (failure != null) throw new InvalidOperationException(failure.Message, failure);
        }

        /// <summary>The touch thread's drawing memory: PadRenderer's and
        /// OverlayArt's targets, PadRenderer's hit marks and the part
        /// buffer's size in bytes.</summary>
        internal (int RendererTargets, bool Marks, int ArtTargets, int PartBytes) DrawingKeptForTest()
        {
            var kept = (0, false, 0, 0);
            OnThreadForTest(() =>
            {
                var (targets, marks) = PadRenderer.ThreadKeepsForTest();
                kept = (targets, marks, OverlayArt.ThreadTargetsForTest(), _part.Length);
            });
            return kept;
        }

        /// <summary>Test seam: the loop makes no frame timer, as when both
        /// CreateWaitableTimerExW calls fail. Set before the first call.</summary>
        internal bool NoFrameTimerForTest;

        /// <summary>Waits until every call posted so far has run.</summary>
        internal void FlushForTest() => OnThreadForTest(() => { });

        /// <summary>The windows up, in order: the clusters, the grip, the
        /// menu. Each with its kind, its place in the scene's pixels, its
        /// handle and whether it shows.</summary>
        internal List<(string Kind, PadPixelRect Place, IntPtr Hwnd, bool Shown, int[] Controls)> WindowsForTest()
        {
            var list = new List<(string, PadPixelRect, IntPtr, bool, int[])>();
            OnThreadForTest(() =>
            {
                foreach (var w in AllWindows()) list.Add((w.Kind.ToString(), w.Place, w.Hwnd, w.Shown, w.Controls));
            });
            return list;
        }

        /// <summary>A message to one of the windows, handed to its window
        /// procedure on the overlay's thread, as Windows would dispatch it.</summary>
        internal IntPtr SendForTest(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            IntPtr result = IntPtr.Zero;
            OnThreadForTest(() => result = WndProcOf(hwnd, msg, wParam, lParam));
            return result;
        }

        /// <summary>A message to one of the windows, handed to its window
        /// procedure on the overlay's thread without waiting, as Windows
        /// posts input: the bench's paced reports.</summary>
        internal void PostForTest(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
            => Post(() => WndProcOf(hwnd, msg, wParam, lParam));

        /// <summary>Runs the timer's work now, at the test's clock.</summary>
        internal void TickForTest() => OnThreadForTest(Tick);

        /// <summary>Told of every part of a window put on the screen: the
        /// window's kind, the part, in the window's pixels, and whether
        /// UpdateLayeredWindowIndirect took it.</summary>
        internal Action<string, PadPixelRect, bool> PresentedForTest;

        /// <summary>Told of each frame deadline the high-resolution frame
        /// timer is armed for, in the clock's milliseconds.</summary>
        internal Action<long> FrameTimerArmedForTest;

        /// <summary>The scene's looks as drawn, read on the thread.</summary>
        internal PadControlLook[] LooksForTest()
        {
            PadControlLook[] looks = null;
            OnThreadForTest(() => looks = _show == null ? Array.Empty<PadControlLook>() : (PadControlLook[])_show.Scene.Looks.Clone());
            return looks;
        }

        /// <summary>When the next frame is due, or long.MinValue when no
        /// look waits to be drawn.</summary>
        internal long FrameDueForTest()
        {
            long due = 0;
            OnThreadForTest(() => due = _frameDue);
            return due;
        }

        /// <summary>When the timer is set to wake the thread next, on the
        /// test's clock, or long.MinValue when it is not set.</summary>
        internal long ArmedForTest()
        {
            long due = 0;
            OnThreadForTest(() => due = _armedFor);
            return due;
        }

        /// <summary>The fade drawn now and whether the windows stepped aside
        /// for exclusive full screen.</summary>
        internal (double Fade, bool Covered) StateForTest()
        {
            (double, bool) state = default;
            OnThreadForTest(() => state = (_fade, _covered));
            return state;
        }

        /// <summary>Ends the thread: every window down and the device let
        /// go, then the loop quits. A test host's hosts end with it.</summary>
        internal void CloseForTest()
        {
            if (_thread == null) return;
            Post(() =>
            {
                TakeDownNow();
                DestroyWindow(_control);
                PostQuitMessageNative(0);
            });
            _thread.Join(TimeSpan.FromSeconds(30));
        }

        [DllImport("user32.dll", EntryPoint = "PostQuitMessage")]
        private static extern void PostQuitMessageNative(int code);
    }
}
