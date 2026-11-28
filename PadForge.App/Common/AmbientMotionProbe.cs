using System.ComponentModel;

namespace PadForge.Common
{
    /// <summary>
    /// Bindable singleton carrying whether ambient (always-running) motion
    /// should animate right now. MainWindow drives <see cref="IsAppActive"/>
    /// from window activation and minimize state.
    ///
    /// <para>Why this exists: an isolated, profiled measurement (2026-07-16)
    /// showed that ONE permanently breathing glow costs ~18% of a CPU core at
    /// 60fps on the reference machine, independent of caching, window size,
    /// or which property animates. That is the fixed per-frame cost of WPF's
    /// animation/render pipeline, and it is paid even when the app is behind
    /// a game and nobody can see the glow. Gating ambient motion on
    /// foreground state keeps every effect exactly as designed whenever the
    /// user can see the app, and returns the whole animation budget whenever
    /// they cannot. Transitional animations (hover, ignite, flash) are not
    /// gated; they are finite and event-driven.</para>
    ///
    /// <para>Its readers are code: a marquee and a halo's breath each
    /// listen for the change, stop when the app leaves the foreground and
    /// start again when it comes back.</para>
    /// </summary>
    public sealed class AmbientMotionProbe : INotifyPropertyChanged
    {
        public static AmbientMotionProbe Instance { get; } = new AmbientMotionProbe();

        private bool _isAppActive = true;

        public bool IsAppActive
        {
            get => _isAppActive;
            set
            {
                if (_isAppActive == value) return;
                _isAppActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAppActive)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>True while the main window cannot render anything. Not
        /// bindable (no property change raised): consumed only by code-side rate
        /// gates that distinguish "nothing can render" from "deactivated but
        /// possibly visible beside the foreground app", where display lanes
        /// throttle less aggressively.
        ///
        /// <para>The name says minimized because that was the only case when
        /// it was written. HIDDEN counts too, and missing that was a real
        /// cost: minimize to tray calls Window.Hide() WITHOUT touching
        /// WindowState, so StateChanged never fires, this stayed false, and
        /// every gate reading it stayed open while the app was invisible in
        /// the tray. Reported by HaraDaya (#303) as roughly 12% CPU while
        /// minimized, which disappeared on switching away from a pad page,
        /// because the pad page's 30 Hz mapping refresh is gated on this and
        /// on the page being current.</para></summary>
        public bool IsWindowMinimized
        {
            get => _isWindowMinimized;
            set
            {
                if (_isWindowMinimized == value) return;
                _isWindowMinimized = value;
                RenderabilityChanged?.Invoke(this, System.EventArgs.Empty);
            }
        }

        private bool _isWindowMinimized;

        /// <summary>Raised on the UI thread when <see cref="IsWindowMinimized"/>
        /// changes, for code that must drop a per-frame subscription while
        /// the window draws nothing (<see cref="RenderingSubscription"/>).
        /// Bindings never see it.</summary>
        public event System.EventHandler RenderabilityChanged;

        private bool _awaitingFirstShow;

        /// <summary>A start that shows no window (to the tray). The handlers
        /// that keep this probe true are hooked when the window first loads,
        /// which such a start reaches only at its first show, so until then
        /// this says it: the window draws nothing and is not in front.</summary>
        public void MarkStartedWithoutWindow()
        {
            _awaitingFirstShow = true;
            IsWindowMinimized = true;
            IsAppActive = false;
            IsWindowHidden = true;
        }

        private bool _isWindowHidden;

        /// <summary>True while the main window is hidden, in the tray or not
        /// yet shown after a start to the tray. A minimized window is not
        /// hidden: the problem recorder and the gyro calibrator start from
        /// it. Raises <see cref="WindowHiddenChanged"/> on a change.</summary>
        public bool IsWindowHidden
        {
            get => _isWindowHidden;
            private set
            {
                if (_isWindowHidden == value) return;
                _isWindowHidden = value;
                WindowHiddenChanged?.Invoke(this, System.EventArgs.Empty);
            }
        }

        /// <summary>Raised on the UI thread when <see cref="IsWindowHidden"/>
        /// changes.</summary>
        public event System.EventHandler WindowHiddenChanged;

        /// <summary>True once after <see cref="MarkStartedWithoutWindow"/>,
        /// for the first state that renders: that window then reads as in
        /// front, as a window shown at the start does until its first
        /// activation change.</summary>
        internal bool TakeFirstShow()
        {
            bool first = _awaitingFirstShow;
            _awaitingFirstShow = false;
            return first;
        }

        /// <summary>The main window's state, from its state change, its
        /// visibility change and its load: a window that cannot render is
        /// not in front either, and one that renders again is in front when
        /// it is active, or at the first show of a start to the tray.</summary>
        public void ApplyWindowState(bool minimized, bool visible, bool active)
        {
            bool cannotRender = ComputeCannotRender(minimized, visible);
            // Hidden first: the engine reads every device again before the
            // display lanes that run when the window can render read them.
            IsWindowHidden = !visible;
            IsWindowMinimized = cannotRender;
            if (cannotRender) IsAppActive = false;
            else if (TakeFirstShow() | active) IsAppActive = true;
        }

        /// <summary>How long the UI timer's dashboard lane waits between
        /// refreshes: every tick while the app is in front, 200 ms while it
        /// is behind but can be seen, 1 s while the window cannot render. A
        /// deactivated window can sit in full view beside a game.</summary>
        internal long DashboardGateMs => IsAppActive ? 0 : IsWindowMinimized ? 1000 : 200;

        /// <summary>The rule for <see cref="IsWindowMinimized"/>, kept pure so
        /// it can be tested without a Window. A window that is minimized OR
        /// hidden renders nothing, and both must stop the display lanes.</summary>
        public static bool ComputeCannotRender(bool minimized, bool visible)
            => minimized || !visible;
    }
}
