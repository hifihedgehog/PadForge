using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Common.Crosshairs;
using PadForge.Common.TouchController;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.ViewModels;

namespace PadForge.Services.TouchController
{
    /// <summary>How Show Touch Controller Pad picks its pad (#599). Saved by
    /// name.</summary>
    public enum TouchControllerPadStep
    {
        /// <summary>The pad of the name the macro gives.</summary>
        Named = 0,
        /// <summary>The next pad in the pads' order, round from the last.</summary>
        Next = 1,
        /// <summary>The previous pad, round from the first.</summary>
        Previous = 2,
    }

    /// <summary>
    /// The Touch Controller's state (#599), on the interface's thread: on or
    /// off with the profile, which pad shows, hidden to the grip or showing,
    /// arranging or not, the device's registration with each start of the
    /// engine, and why nothing shows. It drives the overlay host and the
    /// arrange host (<see cref="OverlayHost"/>, <see cref="ArrangeHost"/>),
    /// which show nothing until the app sets its own windows.
    ///
    /// <para>Every trigger (a setting, the profile, the store, the engine,
    /// the display, the grip, a macro) asks for one refresh, posted to the
    /// interface's thread, and the refresh reads everything as it stands
    /// then. A load or a profile switch writes the store and both profile
    /// settings one after another, and a refresh per write would show the
    /// old pad against the new store. Every refresh that changes the pad,
    /// the display or what shows lets every control go first.</para>
    ///
    /// <para>The touch windows are an input source, not a reader of the
    /// devices: they report nothing to the read gate and do not keep the UI
    /// timer from parking. Their own thread draws and writes the device, and
    /// everything they need from here reaches them by a call on a change.
    /// The one UI timer duty is Touch Controller While Held's lapse.</para>
    /// </summary>
    public sealed class TouchControllerService : ITouchControllerCommands, IDisposable
    {
        private readonly MainViewModel _vm;
        private readonly Dispatcher _dispatcher;
        private InputManager _manager;
        private bool _engineRunning;
        private bool _registered;
        private bool _closed;

        private bool _hiddenToGrip, _holdHidden, _whileHeld, _arranging, _exclusive;
        private int _refreshPosted;
        // 1 after a profile switch until a refresh places the windows again.
        private int _replacePending;
        // Above 0 while a host call runs: a command the host sends from
        // inside it is carried out after the call returns.
        private int _inHostCall;
        // The number of the Show that put up the windows now up. A hold or a
        // cover report sent by older windows is dropped.
        private int _version;
        // Ends the Arrange open now, once, whether or not its host calls
        // done.
        private Action _endArrange;

        // What the overlay host shows now.
        private bool _up;
        private TouchControllerPad _upPad;
        private TouchControllerDisplay _upDisplay;
        private TouchControllerLook _upLook;
        private bool _upHidden;
        private string[] _upLabels;
        private System.Windows.Media.FontFamily _upFace;
        private PadPalette _upPalette;
        private double _upPixelsPerDip;

        private ITouchControllerOverlayHost _overlay = new NullTouchControllerOverlayHost();
        private ITouchControllerArrangeHost _arrange = new NullTouchControllerArrangeHost();

        private readonly InputActivity _activity = new();

        public TouchControllerService(MainViewModel vm, Dispatcher dispatcher)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _overlay.Attach(this);
            _vm.Dashboard.PropertyChanged += OnDashboardChanged;
            TouchControllerPads.Changed += RequestRefresh;
            TouchControllerPads.Reloaded += RequestRefresh;
            UserSetting.AssignmentNotice += OnAssignmentNotice;
            SettingsManager.ActiveProfileChanged += OnActiveProfileChanged;
            PadForge.Resources.Strings.Strings.CultureChanged += RequestRefresh;
            PadForge.Common.Themes.ThemeTokens.Changed += OnLookChanged;
            foreach (var pad in _vm.Pads) pad.MappingsRebuilt += OnMappingsRebuilt;
            Status = StatusNow();
        }

        /// <summary>The device the pads play through, one for every pad and
        /// every start of the engine.</summary>
        public TouchControllerDevice Device { get; } = new TouchControllerDevice();

        /// <summary>The overlay host's windows. Setting it takes down what
        /// the last host showed and shows through the new one.</summary>
        public ITouchControllerOverlayHost OverlayHost
        {
            get => _overlay;
            set
            {
                var next = value ?? new NullTouchControllerOverlayHost();
                if (ReferenceEquals(next, _overlay)) return;
                Down();
                _overlay = next;
                HostCall(() => _overlay.Attach(this));
                RequestRefresh();
            }
        }

        /// <summary>The Arrange host's surface. Setting it ends an Arrange
        /// the last one has open as a Cancel.</summary>
        public ITouchControllerArrangeHost ArrangeHost
        {
            get => _arrange;
            set
            {
                var next = value ?? new NullTouchControllerArrangeHost();
                if (ReferenceEquals(next, _arrange)) return;
                CancelArrange();
                _arrange = next;
            }
        }

        /// <summary>What shows, or why nothing does.</summary>
        public TouchControllerStatus Status { get; private set; }

        /// <summary>Raised on the interface's thread when
        /// <see cref="Status"/> changes.</summary>
        public event EventHandler StatusChanged;

        // ── The engine and PadForge ──

        /// <summary>The engine started: the device joins its device list when
        /// a pad shows.</summary>
        public void EngineStarted(InputManager manager)
        {
            _manager = manager;
            _engineRunning = manager != null;
            _registered = false;
            RequestRefresh();
        }

        /// <summary>The engine is stopping: every control is let go, the
        /// device leaves the device list, an Arrange ends as a Cancel, Touch
        /// Controller While Held's hold ends with the engine that beat it,
        /// and the windows come down. Runs at once, before the engine is
        /// disposed.</summary>
        public void EngineStopped()
        {
            Device.ReleaseAll();
            CancelArrange();
            Unregister();
            _engineRunning = false;
            _manager = null;
            _whileHeld = false;
            Refresh();
        }

        /// <summary>PadForge is closing: everything let go and down, and the
        /// service hears nothing more. The hosts' windows belong to the
        /// interface's thread, and PadForge's close disposes the input
        /// service on a worker (MainWindow's Task.Run), so a call from
        /// another thread with a window up or an Arrange open is carried
        /// there and waited for. With nothing for a host to do, or a
        /// dispatcher that is shutting down, it ends where it is called.</summary>
        public void Dispose()
        {
            if (!_dispatcher.CheckAccess() && (_up || _arranging) && !_dispatcher.HasShutdownStarted)
            {
                _dispatcher.Invoke(Dispose);
                return;
            }
            if (_closed) return;
            Device.ReleaseAll();
            CancelArrange();
            Down();
            Unregister();
            _closed = true;
            _vm.Dashboard.PropertyChanged -= OnDashboardChanged;
            TouchControllerPads.Changed -= RequestRefresh;
            TouchControllerPads.Reloaded -= RequestRefresh;
            UserSetting.AssignmentNotice -= OnAssignmentNotice;
            SettingsManager.ActiveProfileChanged -= OnActiveProfileChanged;
            PadForge.Resources.Strings.Strings.CultureChanged -= RequestRefresh;
            PadForge.Common.Themes.ThemeTokens.Changed -= OnLookChanged;
            foreach (var pad in _vm.Pads) pad.MappingsRebuilt -= OnMappingsRebuilt;
        }

        // ── The macros (#599 ordinals 73, 74, 75), on the UI tick ──

        /// <summary>Toggle Touch Controller: the profile's switch flips.</summary>
        public void Toggle() => _vm.Dashboard.EnableTouchController = !_vm.Dashboard.EnableTouchController;

        /// <summary>Show Touch Controller Pad: the pad of that name, or the
        /// next or the previous one, shows, and the Touch Controller turns
        /// on. A name no pad has changes nothing.</summary>
        public void ShowPad(TouchControllerPadStep step, string name)
        {
            var dash = _vm.Dashboard;
            TouchControllerPad pad = step switch
            {
                TouchControllerPadStep.Next => TouchControllerPads.Step(dash.TouchControllerPadId, 1),
                TouchControllerPadStep.Previous => TouchControllerPads.Step(dash.TouchControllerPadId, -1),
                _ => TouchControllerPads.FindByName(name),
            };
            if (pad?.Id == null) return;
            dash.TouchControllerPadId = pad.Id;
            dash.EnableTouchController = true;
            _hiddenToGrip = false;
            RequestRefresh();
        }

        /// <summary>Touch Controller While Held: the chosen pad shows while
        /// the macro's input is held, over the switch and the grip's hide,
        /// and goes back to how it was when it is let go.</summary>
        public void SetWhileHeld(bool held)
        {
            if (_whileHeld == held) return;
            _whileHeld = held;
            RequestRefresh();
        }

        /// <summary>Whether Touch Controller While Held holds the pad up.</summary>
        public bool WhileHeld => _whileHeld;

        // ── The page ──

        /// <summary>Arranges a pad from the store on the chosen display. The
        /// pad that shows stays the one chosen.</summary>
        public void ArrangePad(string padId)
        {
            var pad = TouchControllerPads.Find(padId);
            if (pad != null) BeginArrange(pad, choose: false);
        }

        /// <summary>New Pad: a pad made from a starter, with the New Sticks
        /// and New D-Pads settings, arranged on the chosen display. Saved on
        /// Done, it is the pad that shows.</summary>
        public void ArrangeNewPad(TouchControllerStarter starter)
        {
            var dash = _vm.Dashboard;
            var pad = TouchControllerStarters.Make(starter, null, TouchControllerData.StickModeOf(dash.TouchControllerNewSticks), dash.TouchControllerNewDpadWays);
            BeginArrange(pad, choose: true);
        }

        private void BeginArrange(TouchControllerPad pad, bool choose)
        {
            if (_closed || _arranging) return;
            _arranging = true;
            Device.ReleaseAll();
            Down();
            var request = new TouchControllerArrangeRequest(pad.Clone(), DisplayOf(_vm.Dashboard.TouchControllerDisplay), LookOf(_vm.Dashboard));
            bool finished = false;
            Action ended = null;
            void End(TouchControllerPad saved)
            {
                if (finished) return;
                finished = true;
                if (ReferenceEquals(_endArrange, ended)) _endArrange = null;
                _arranging = false;
                if (saved?.Id != null && choose) _vm.Dashboard.TouchControllerPadId = saved.Id;
                RequestRefresh();
            }
            ended = () => End(null);
            _endArrange = ended;
            try
            {
                Refresh();
                HostCall(() => _arrange.Arrange(request, saved =>
                {
                    if (_dispatcher.CheckAccess()) End(saved);
                    else _dispatcher.BeginInvoke(new Action(() => End(saved)));
                }));
            }
            catch
            {
                // A host that throws arranges nothing: the pad shows again
                // and the next Arrange can start.
                End(null);
                throw;
            }
        }

        /// <summary>Ends the Arrange open now as a Cancel: the host's Cancel,
        /// then the end itself, for a host whose Cancel calls no done.</summary>
        private void CancelArrange()
        {
            if (!_arranging) return;
            var end = _endArrange;
            HostCall(() => _arrange.Cancel());
            end?.Invoke();
        }

        // ── The grip (ITouchControllerCommands), any thread ──

        public void HideToGrip() => OnUi(() => { _hiddenToGrip = true; Device.ReleaseAll(); Refresh(); });

        public void ShowFromGrip() => OnUi(() => { _hiddenToGrip = false; Refresh(); });

        public void Arrange() => OnUi(() =>
        {
            var pad = TouchControllerPads.Find(_vm.Dashboard.TouchControllerPadId);
            if (pad != null) BeginArrange(pad, choose: false);
        });

        public void SwitchPad(int step) => OnUi(() => ShowPad(step < 0 ? TouchControllerPadStep.Previous : TouchControllerPadStep.Next, null));

        // A hold and a report belong to the windows: one that arrives once
        // the windows are down (posted before the TakeDown, run after it)
        // goes with them.
        public void HoldHidden(int version, bool held) => OnUi(() =>
        {
            if (!_up || version != _version || _holdHidden == held) return;
            _holdHidden = held;
            if (held) Device.ReleaseAll();
            Refresh();
        });

        public void ReportExclusiveFullScreen(int version, bool covered) => OnUi(() =>
        {
            if (!_up || version != _version || _exclusive == covered) return;
            _exclusive = covered;
            if (covered) Device.ReleaseAll();
            Refresh();
        });

        /// <summary>A display was plugged in, removed, rotated or rescaled,
        /// as a window hears it (WM_DISPLAYCHANGE, WM_DPICHANGED). When the
        /// pad's display moved or changed size, every control is let go and
        /// the pad is placed again.</summary>
        public void ReportDisplayChanged() => OnUi(() =>
        {
            // A report for another display, or a DPI change that leaves this
            // one's pixels as they were, places nothing again.
            if (_up && DisplayOf(_vm.Dashboard.TouchControllerDisplay) == _upDisplay)
            {
                RequestRefresh();
                return;
            }
            Device.ReleaseAll();
            _upDisplay = null;
            Refresh();
        });

        private void OnUi(Action action)
        {
            if (_closed) return;
            if (_dispatcher.CheckAccess() && _inHostCall == 0) action();
            else _dispatcher.BeginInvoke(action);
        }

        /// <summary>Runs a call into a host. A command the host sends from
        /// inside it waits on the dispatcher until the call has
        /// returned.</summary>
        private void HostCall(Action call)
        {
            _inHostCall++;
            try { call(); }
            finally { _inHostCall--; }
        }

        // ── Triggers ──

        private void OnDashboardChanged(object sender, PropertyChangedEventArgs e)
        {
            string name = e.PropertyName;
            if (name == nameof(DashboardViewModel.EnableTouchController))
            {
                // A pad turned on shows, not hidden to the grip.
                if (_vm.Dashboard.EnableTouchController) _hiddenToGrip = false;
                RequestRefresh();
            }
            else if (name == nameof(DashboardViewModel.TouchControllerPadId)
                     || Array.IndexOf(DashboardViewModel.TouchControllerAppSettings, name) >= 0)
                RequestRefresh();
        }

        private void OnAssignmentNotice() => MappingMayHaveChanged();

        /// <summary>A profile switch, on the thread that made it: every
        /// control is let go now, and the next refresh places the windows
        /// again, the same pad or another, since the mapping under them
        /// changed.</summary>
        private void OnActiveProfileChanged()
        {
            if (_closed) return;
            Device.ReleaseAll();
            Interlocked.Exchange(ref _replacePending, 1);
            RequestRefresh();
        }

        private void OnMappingsRebuilt(object sender, EventArgs e) => MappingMayHaveChanged();

        /// <summary>A look put on: the pad is drawn in its tones.</summary>
        private void OnLookChanged(object sender, EventArgs e) => RequestRefresh();

        /// <summary>Asks for one refresh on the interface's thread. Any
        /// thread. Requests until it runs are one refresh.</summary>
        public void RequestRefresh()
        {
            if (_closed) return;
            if (Interlocked.Exchange(ref _refreshPosted, 1) != 0) return;
            try { _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Refresh)); }
            catch { Volatile.Write(ref _refreshPosted, 0); }
        }

        /// <summary>Test seam: runs a refresh that waits, now.</summary>
        internal void Flush()
        {
            if (Volatile.Read(ref _refreshPosted) != 0) Refresh();
        }

        // ── The refresh ──

        private void Refresh()
        {
            Volatile.Write(ref _refreshPosted, 0);
            if (_closed) return;
            var dash = _vm.Dashboard;
            bool on = dash.EnableTouchController || _whileHeld;
            string padId = dash.TouchControllerPadId ?? string.Empty;
            var pad = on && padId.Length > 0 ? TouchControllerPads.Find(padId) : null;
            var display = DisplayOf(dash.TouchControllerDisplay);
            bool replace = Interlocked.Exchange(ref _replacePending, 0) != 0;

            bool playable = on && pad != null && _engineRunning;
            if (!playable)
            {
                Device.ReleaseAll();
                Down();
                Unregister();
            }
            else
            {
                Device.SetSurface(TouchControllerPadSurface.Of(pad));
                Register();
                if (_arranging)
                {
                    // Arrange has the screen. The windows came down with it.
                }
                else
                {
                    var look = LookOf(dash);
                    var scene = SceneOf(pad, display, look);
                    bool samePad = _up && !replace && pad.SameAs(_upPad) && display == _upDisplay;
                    // New windows end the grip's hold with every other
                    // control the old ones held, and the old windows' report
                    // of a game in exclusive full screen: the new ones report
                    // a covering game again.
                    if (!samePad)
                    {
                        _holdHidden = false;
                        _exclusive = false;
                    }
                    bool hidden = (_hiddenToGrip || _holdHidden) && !_whileHeld;
                    // A refresh that changes nothing on the screen draws
                    // nothing: a save of other settings, a language with the
                    // same words.
                    if (!(samePad && SameForWindows(look, _upLook) && hidden == _upHidden && SameLabels(scene.Labels, _upLabels)
                          && Equals(scene.Face, _upFace) && Equals(scene.Palette, _upPalette) && scene.PixelsPerDip == _upPixelsPerDip))
                    {
                        if (!samePad) _version++;
                        var show = new TouchControllerShow(pad, scene, look, display, Device, AnotherDevicePlays, hidden, _version);
                        // A new pad, a pad changed elsewhere, a display placed
                        // again or the pad hiding: nothing stays held across
                        // it. A new look keeps the touches.
                        if (!samePad || (hidden && !_upHidden)) Device.ReleaseAll();
                        // What shows is noted first, so a host that throws
                        // partway is still taken down later.
                        _up = true;
                        _upPad = pad.Clone();
                        _upDisplay = display;
                        _upLook = look;
                        _upHidden = hidden;
                        _upLabels = (string[])scene.Labels.Clone();
                        _upFace = scene.Face;
                        _upPalette = scene.Palette;
                        _upPixelsPerDip = scene.PixelsPerDip;
                        if (samePad) HostCall(() => _overlay.Update(show));
                        else HostCall(() => _overlay.Show(show));
                    }
                }
            }

            var status = Compute(pad, on, padId, display);
            if (status != Status)
            {
                Status = status;
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Every control let go and every window down. The grip's
        /// hold and a report of a game in exclusive full screen end with the
        /// windows: after its next Show, the host reports each again while it
        /// holds.</summary>
        private void Down()
        {
            Device.ReleaseAll();
            bool up = _up;
            _up = false;
            if (up) HostCall(() => _overlay.TakeDown());
            _upPad = null;
            _holdHidden = false;
            _exclusive = false;
        }

        /// <summary>Whether two looks draw the windows alike: New Sticks and
        /// New D-Pads are Arrange's and the starters', not the windows'.</summary>
        private static bool SameForWindows(TouchControllerLook a, TouchControllerLook b)
            => a != null && b != null && a with { NewSticks = b.NewSticks, NewDpadWays = b.NewDpadWays } == b;

        private static bool SameLabels(string[] a, string[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            return true;
        }

        /// <summary>The status as everything stands, before any refresh.</summary>
        private TouchControllerStatus StatusNow()
        {
            var dash = _vm.Dashboard;
            bool on = dash.EnableTouchController || _whileHeld;
            string padId = dash.TouchControllerPadId ?? string.Empty;
            var pad = on && padId.Length > 0 ? TouchControllerPads.Find(padId) : null;
            return Compute(pad, on, padId, DisplayOf(dash.TouchControllerDisplay));
        }

        private TouchControllerStatus Compute(TouchControllerPad pad, bool on, string padId, TouchControllerDisplay display)
        {
            var absence = !on ? TouchControllerAbsence.Off
                : padId.Length == 0 ? TouchControllerAbsence.NoPadChosen
                : pad == null ? TouchControllerAbsence.PadMissing
                : !_engineRunning ? TouchControllerAbsence.EngineStopped
                : _exclusive ? TouchControllerAbsence.ExclusiveFullScreen
                : TouchControllerAbsence.None;
            bool hidden = (_hiddenToGrip || _holdHidden) && !_whileHeld;
            return new TouchControllerStatus(on, padId, pad?.Name, absence, hidden, _arranging, display);
        }

        private void Register()
        {
            if (_registered || _manager == null) return;
            _manager.RegisterTouchControllerDevice(Device);
            _registered = true;
        }

        private void Unregister()
        {
            if (!_registered) return;
            _registered = false;
            _manager?.UnregisterTouchControllerDevice(Device);
        }

        /// <summary>The settings as the hosts take them.</summary>
        internal static TouchControllerLook LookOf(DashboardViewModel d) => new(
            d.TouchControllerOpacity, d.TouchControllerFadeIdleSeconds, d.TouchControllerFadeWhileOtherPlays, d.TouchControllerSize,
            d.TouchControllerLabels, d.TouchControllerNewSticks, d.TouchControllerNewDpadWays, d.TouchControllerSlideBetweenButtons,
            d.TouchControllerPressSound, d.TouchControllerPressRumble, d.TouchControllerDisplay ?? string.Empty, d.TouchControllerHideFromRecordings);

        /// <summary>The display by its Windows name, or the primary display
        /// for an empty name or one no display has (DisplayBounds).</summary>
        internal static TouchControllerDisplay DisplayOf(string name)
        {
            var b = DisplayBounds.Of(name ?? string.Empty);
            return new TouchControllerDisplay(name ?? string.Empty, b.X, b.Y, b.Width, b.Height);
        }

        /// <summary>The pad placed on the display at the Size set, with its
        /// labels and the interface's face for its language.</summary>
        private PadScene SceneOf(TouchControllerPad pad, TouchControllerDisplay display, TouchControllerLook look)
        {
            var placement = PadPlacement.Place(PadPlacement.Read(pad), display.Width, display.Height, look.Size);
            var scene = new PadScene(pad, placement, display.Width, display.Height);
            var following = look.Labels == TouchControllerLabels.FollowMapping
                ? PadMappingLabels.Resolve(pad, Device.InstanceGuid, _vm) : null;
            var labels = PadLabels.For(pad, look.Labels, following);
            for (int i = 0; i < scene.Count; i++) scene.Labels[i] = labels[i];
            scene.Face = TextFaces.OwnNameFace(LanguageCatalog.Resolve(CultureInfo.CurrentUICulture));
            scene.Palette = PadPalette.OfLook();
            // The display's scale, for the smallest size a label is drawn at.
            scene.PixelsPerDip = PadForge.Views.OverlayPlacement.GetMonitorScaleAtPoint(
                display.Left + display.Width / 2, display.Top + display.Height / 2);
            // Each label's size and cut once, for every redraw to use.
            scene.FitLabels();
            return scene;
        }

        // ── Fade While Another Device Plays ──

        /// <summary>Whether a device assigned to the Touch Controller's
        /// virtual controller, the Touch Controller's own aside, sends input
        /// now, by the light the Devices page shows (InputActivity) on the
        /// state the engine last wrote. One caller thread at a time, the
        /// overlay's.</summary>
        private bool AnotherDevicePlays()
        {
            var self = Device.InstanceGuid;
            int slot = PadMappingLabels.SlotOf(self);
            if (slot < 0) return false;
            var others = new List<Guid>();
            var settings = SettingsManager.UserSettings;
            if (settings == null) return false;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                    if (us != null && us.MapTo == slot && us.InstanceGuid != self) others.Add(us.InstanceGuid);
            }
            if (others.Count == 0) return false;
            var devices = SettingsManager.UserDevices;
            if (devices == null) return false;
            long now = Environment.TickCount64;
            bool plays = false;
            lock (_activity)
            {
                foreach (var guid in others)
                {
                    UserDevice ud;
                    lock (devices.SyncRoot) ud = devices.Items.Find(d => d != null && d.InstanceGuid == guid && d.IsOnline);
                    if (ud == null) continue;
                    plays |= _activity.Look(guid, ud.InputState, ud.CapType == InputDeviceType.Gamepad, now);
                }
            }
            return plays;
        }

        // ── Following the Mapping ──

        /// <summary>The mapping may have changed: a save of the settings, an
        /// assignment, a controller's rows built again. Following the
        /// mapping, the labels are read again.</summary>
        public void MappingMayHaveChanged()
        {
            if (_vm.Dashboard.TouchControllerLabels == TouchControllerLabels.FollowMapping) RequestRefresh();
        }
    }
}
