using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Engine.Common;

namespace PadForge.Services
{
    public partial class InputService
    {
        // ─────────────────────────────────────────────
        //  The UI timer while the window cannot render
        // ─────────────────────────────────────────────

        /// <summary>The UI timer's interval while the window cannot render
        /// and no duty asks for its full rate. The dashboard lane's 1 s gate
        /// for a window that cannot render, which carries the server port
        /// retries, the 5 s battery and 30 s Guide LED lanes and the device
        /// overlays' walk all fall on these passes.</summary>
        internal const int ParkedIntervalMs = 1000;

        private bool _uiTimerParked;
        private int _uiPassPosted;
        private long _uiWakes;
        private long _uiWakesAtPassStart;
        private bool _inFollowUpPass;
        private Action _uiWakeTarget;

        /// <summary>Whether the window can render nothing, the probe's word.
        /// A test seam.</summary>
        internal Func<bool> WindowCannotRender = () => PadForge.Common.AmbientMotionProbe.Instance.IsWindowMinimized;

        /// <summary>Whether the UI timer is at <see cref="ParkedIntervalMs"/>.</summary>
        internal bool UiTimerParked => Volatile.Read(ref _uiTimerParked);

        /// <summary>The rule, pure for the tests: the timer parks only while
        /// the window cannot render and no duty needs a pass at its rate.</summary>
        internal static bool ShouldPark(bool windowCannotRender, bool dutyLive)
            => windowCannotRender && !dutyLive;

        /// <summary>Any thread: a duty has work now. While the timer runs at
        /// its rate the next tick takes it. While it is parked one pass is
        /// posted, and requests until that pass runs post nothing more.</summary>
        internal void RequestUiPass()
        {
            Interlocked.Increment(ref _uiWakes);
            if (!Volatile.Read(ref _uiTimerParked)) return;
            // A pass's own writes on this thread are taken by its end
            // (UpdateUiTimerRate), which runs one more pass at most.
            if (_inUiPass && _dispatcher.CheckAccess()) return;
            PostUiPass();
        }

        /// <summary>A pass runs on the window thread now.</summary>
        private bool _inUiPass;

        private void PostUiPass()
        {
            if (Interlocked.Exchange(ref _uiPassPosted, 1) != 0) return;
            try { _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(RunPostedUiPass)); }
            catch { Volatile.Write(ref _uiPassPosted, 0); }
        }

        private void RunPostedUiPass()
        {
            Volatile.Write(ref _uiPassPosted, 0);
            if (_uiTimer == null) return;
            UiTimer_Tick(null, EventArgs.Empty);
        }

        /// <summary>The pass running now is the timer's own tick, not one a
        /// request posted.</summary>
        private bool _uiPassIsTimerTick;

        /// <summary>At the start of each pass: the requests this pass takes,
        /// and whether the timer ticked it.</summary>
        private void NoteUiPassStart(object sender)
        {
            _uiWakesAtPassStart = Interlocked.Read(ref _uiWakes);
            _uiPassIsTimerTick = sender is DispatcherTimer;
            _inUiPass = true;
        }

        /// <summary>At the end of each pass: the timer's rate for what comes
        /// next. A request made during the pass, the pass's own profile
        /// switch among them, runs one more pass at once. That pass's own
        /// requests wait for the parked tick, so a pass that writes what it
        /// listens to cannot chain.</summary>
        private void UpdateUiTimerRate()
        {
            _inUiPass = false;
            var timer = _uiTimer;
            if (timer == null) return;
            // The duties are asked only while the window cannot render.
            bool cannotRender = WindowCannotRender();
            bool park = ShouldPark(cannotRender, cannotRender && UiDutyLive());
            if (!park)
            {
                UnparkUiTimer();
                return;
            }
            if (!_uiTimerParked)
            {
                timer.Interval = TimeSpan.FromMilliseconds(ParkedIntervalMs);
                Volatile.Write(ref _uiTimerParked, true);
            }
            // A request between this pass's start and the park above saw the
            // timer running and posted nothing.
            Interlocked.MemoryBarrier();
            bool asked = Interlocked.Read(ref _uiWakes) != _uiWakesAtPassStart;
            if (asked && !_inFollowUpPass)
                _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(RunFollowUpPass));
        }

        private void RunFollowUpPass()
        {
            if (_uiTimer == null) return;
            _inFollowUpPass = true;
            try { UiTimer_Tick(null, EventArgs.Empty); }
            finally { _inFollowUpPass = false; }
        }

        /// <summary>Back to the full rate: the window can render, or a duty
        /// needs it.</summary>
        private void UnparkUiTimer()
        {
            if (!_uiTimerParked) return;
            Volatile.Write(ref _uiTimerParked, false);
            if (_uiTimer != null) _uiTimer.Interval = TimeSpan.FromMilliseconds(UiTimerIntervalMs);
        }

        /// <summary>Whether a duty of the UI timer needs its full rate while
        /// the window cannot render. Each term is a duty that runs every
        /// tick while it has something up or something counting down; the
        /// rest come to the timer by a request (<see cref="UiWake"/>) or wait
        /// for the parked tick.</summary>
        internal bool UiDutyLive()
        {
            // The touchpad overlay is fed every tick while it shows.
            if (_touchpadOverlay?.IsVisible == true) return true;
            // Crosshairs and the magnifier: the hold, and staying on top.
            if (_crosshairs.Count > 0 || _magnifier?.IsShowing == true || _magnifierHeld) return true;
            // Touch Controller While Held's hold, which lapses a moment
            // after its last beat (#599). The touch windows themselves need
            // no pass: their own thread draws them and writes the device.
            if (_touchControllerHeld) return true;
            // Bliss-Box screens and keyboard screens hold their own four
            // passes a second.
            if (BlissBoxRuntime.Ports.Length > 0 || _dreamcastScreen != null) return true;
            if (_mainVm.Settings.KeyboardScreensEnabled || AnyScreenOverlayUp()
                || (_keyboardScreens?.AnyShow ?? false)) return true;
            // Web Menus phones.
            if (WebControllerServed) return true;
            if (_magCalGuid != Guid.Empty) return true;
            // Device overlays with a decision still counting.
            if (!_deviceOverlaysQuiet) return true;
            // A layer set to stay keeps its flyout up each tick.
            if (_layerFlyoutDirector.Holding) return true;
            // The radial menu's HUD and the On-Screen Keyboard while up.
            if (MenuOverlayUp() || _oskOwnerSlot >= 0 || _oskWindow?.IsVisible == true) return true;
            // Macro trigger and source recording.
            if (_recordingMacro != null || _recordingVariable != null || _recordingAxisSourceAction != null) return true;
            // A problem recording looks at the program in front four times
            // a second.
            if (ProblemRecorder.Instance.IsCapturing) return true;
            // The engine's idle rule: a Nintendo pad online (the NFC reader
            // and the Joy-Con camera arm and disarm on demand windows), a
            // virtual controller waiting for its teardown, a linked PC that
            // is connected and may get this PC's devices.
            if (_mcuPadOnline || _idleTeardownPending || _remoteLinkStream is { Runs: true }) return true;
            // The gravity low-pass that Player and World Space gyro, shake,
            // lean, tilt and the compass read is no term: while the timer is
            // parked the poll thread steps it on the timer's cadence
            // (StepSensorFiltersWhileParked).
            return false;
        }

        private bool MenuOverlayUp()
        {
            var snap = _inputManager?.ActiveMenuOverlay;
            if (snap != null && PadForge.Engine.Menus.MenuClock.NowMs - snap.StampMs <= 250) return true;
            return _menuOverlay?.IsVisible == true;
        }

        // ── Foreground changes ──

        private IntPtr _foregroundHook, _restoreHook;
        private WinEventDelegate _foregroundHookProc;

        /// <summary>Hooks one WinEvent for <see cref="_foregroundHookProc"/>,
        /// out of context. Null hooks it with Windows. A test seam.</summary>
        internal Func<uint, IntPtr> HookWinEvent;

        /// <summary>The window in front changed: auto profile switching, the
        /// foreground fact the engine's focus rule reads, and the On-Screen
        /// Keyboard's layout follow it, so a parked timer takes a pass.
        /// Windows raises no foreground event for a window restored from the
        /// taskbar, only the end of its minimize, so that event is hooked too.
        /// Two hooks, since a range from one to the other would take every
        /// event between them. Out of context, so Windows calls back on this
        /// thread.</summary>
        private void HookForegroundChanges()
        {
            if (_foregroundHook != IntPtr.Zero) return;
            _foregroundHookProc = (hook, evt, hwnd, idObject, idChild, thread, time) =>
            {
                // A window that has given the keyboard and the mouse to another
                // PC gives them back when it is not in front any more, also
                // when the user touches neither.
                InputHookManager.Capture.Look();
                RequestUiPass();
            };
            Func<uint, IntPtr> hookOne = HookWinEvent ?? (evt => SetWinEventHook(evt, evt, IntPtr.Zero,
                _foregroundHookProc, 0, 0, WinEventOutOfContext));
            _foregroundHook = hookOne(EventSystemForeground);
            _restoreHook = hookOne(EventSystemMinimizeEnd);
        }

        private void UnhookForegroundChanges()
        {
            if (_restoreHook != IntPtr.Zero) UnhookWinEvent(_restoreHook);
            _restoreHook = IntPtr.Zero;
            if (_foregroundHook == IntPtr.Zero) return;
            UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
            _foregroundHookProc = null;
        }

        private const uint EventSystemForeground = 0x0003;
        private const uint EventSystemMinimizeEnd = 0x0017;
        private const uint WinEventOutOfContext = 0x0000;

        private delegate void WinEventDelegate(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventDelegate proc, uint process, uint thread, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        // ── Start and stop ──

        private void AttachUiWakes()
        {
            _uiWakeTarget = RequestUiPass;
            UiWake.Attach(_uiWakeTarget);
            // A row going online or offline, from any writer: the idle state
            // and the device overlays read it.
            PadForge.Engine.Data.UserDevice.OnlineNotice += _uiWakeTarget;
            HookForegroundChanges();
            // The engine reads every device until each reader outside it has
            // reported, so this engine hears both at its start.
            var probe = PadForge.Common.AmbientMotionProbe.Instance;
            probe.WindowHiddenChanged += OnWindowHiddenChanged;
            ReportWindowShownTo(_inputManager, probe);
            ReportRemoteLinkShared();
        }

        private void DetachUiWakes()
        {
            if (_uiWakeTarget != null) UiWake.Detach(_uiWakeTarget);
            if (_uiWakeTarget != null) PadForge.Engine.Data.UserDevice.OnlineNotice -= _uiWakeTarget;
            UnhookForegroundChanges();
            PadForge.Common.AmbientMotionProbe.Instance.WindowHiddenChanged -= OnWindowHiddenChanged;
            Volatile.Write(ref _uiTimerParked, false);
        }

        private void OnWindowHiddenChanged(object sender, EventArgs e)
            => ReportWindowShownTo(_inputManager, PadForge.Common.AmbientMotionProbe.Instance);

        /// <summary>The engine's read gate hears whether the window is shown:
        /// hidden only in the tray, a minimized window counting as shown.</summary>
        internal static void ReportWindowShownTo(InputManager engine, PadForge.Common.AmbientMotionProbe probe)
            => engine?.ReportWindowShown(!probe.IsWindowHidden);

        /// <summary>The engine's read gate hears the devices Remote Link
        /// streams to other PCs, from the snapshot of what it shares. Any
        /// thread.</summary>
        private void ReportRemoteLinkShared()
        {
            var exposed = _remoteLinkExposedSnapshot;
            var devices = new PadForge.Engine.Data.UserDevice[exposed.Length];
            for (int i = 0; i < exposed.Length; i++) devices[i] = exposed[i].ud;
            ReportRemoteLinkSharedTo(_inputManager, devices);
        }

        /// <summary>The rule, for the tests: every shared row's device, a
        /// share with no row left out.</summary>
        internal static void ReportRemoteLinkSharedTo(InputManager engine, PadForge.Engine.Data.UserDevice[] shared)
        {
            if (engine == null) return;
            var guids = new System.Collections.Generic.List<Guid>(shared.Length);
            foreach (var ud in shared)
                if (ud != null) guids.Add(ud.InstanceGuid);
            engine.ReportRemoteLinkShared(guids);
        }
    }
}
