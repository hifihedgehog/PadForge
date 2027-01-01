using System.Runtime.InteropServices;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>
    /// One display for everyone who watches it. A thread takes the display's
    /// changes and gives each viewer its picture. The thread starts with the
    /// first viewer and ends with the last one, and another stream takes the
    /// next.
    /// </summary>
    internal sealed class DisplayStream
    {
        /// <summary>How long one look waits for a change, in milliseconds.
        /// Windows has no way to cut that wait short, and a wish for a key
        /// frame stands behind it.</summary>
        private const int LongestLook = 16, LookWhileStarting = 4;

        /// <summary>That many failures within ten seconds end the
        /// stream.</summary>
        private const int MostFailures = 3;
        private const long FailureLife = 10 * MediaClock.Second;

        /// <summary>Without any display, or with one that cannot be read, the
        /// stream ends after this long. A change of the screen's mode, or of its
        /// cable, takes less.</summary>
        internal const long BareLife = 8 * MediaClock.Second;

        /// <summary>A change of the screen's mode is over by then. What still
        /// keeps the desktop from PadForge is a security prompt or the lock
        /// screen.</summary>
        private const long HeldAfter = MediaClock.Second;

        private readonly object _gate = new();
        private readonly List<StreamViewer> _viewers = new(), _now = new();
        private readonly MediaWait _wait = new();
        private readonly Queue<long> _failures = new();
        private bool _runs, _over, _awake;
        private long _change;

        /// <summary>The display's Windows name. Empty is the main
        /// display.</summary>
        public string Display { get; }

        public DisplayStream(string display) => Display = display;

        /// <summary>False when the stream has ended. A new one takes the
        /// viewer then.</summary>
        public bool Add(StreamViewer viewer)
        {
            viewer.Wake = _wait.Wake;
            lock (_gate)
            {
                if (_over) return false;
                _viewers.Add(viewer);
                if (!_runs) new Thread(Run) { IsBackground = true, Name = "Remote Play display", Priority = ThreadPriority.Highest }.Start();
                _runs = true;
            }
            _wait.Wake();
            return true;
        }

        private void Run()
        {
            DisplayPictures pictures = null;
            while (true)
            {
                try
                {
                    pictures ??= new DisplayPictures(Display);
                    if (!Turn(pictures)) break;
                }
                catch (Exception e)
                {
                    SdlDiagLog.WriteLine("REMOTE PLAY picture: " + e);
                    // Everything here belongs to one device, so all of it is made anew.
                    foreach (var viewer in _now) viewer.Let(pictures);
                    pictures?.Dispose();
                    pictures = null;
                    Failed(MediaClock.Now);
                    Thread.Sleep(50);
                }
            }
            pictures.Dispose();
            KeepAwake(false);
            _wait.Dispose();
        }

        /// <summary>One change, or one wait for it. False when nobody is
        /// left.</summary>
        private bool Turn(DisplayPictures pictures)
        {
            lock (_gate)
            {
                _now.Clear();
                for (int i = 0; i < _viewers.Count; i++)
                {
                    var viewer = _viewers[i];
                    // Asked once. Other threads end a viewer at any moment, and one that left the list unseen would keep its encoder.
                    if (viewer.Ended) _viewers.RemoveAt(i--);
                    else if (!viewer.Resting)
                    {
                        _now.Add(viewer);
                        continue;
                    }
                    viewer.LetAll(pictures);
                }
                if (_viewers.Count == 0) return !(_over = true);
            }
            KeepAwake(_now.Count > 0);
            if (_now.Count == 0)
            {
                pictures.Rest();
                _wait.Rest();
                return true;
            }

            // Until somebody may have a picture again, Windows gathers the changes.
            long due = long.MaxValue;
            foreach (var viewer in _now) due = Math.Min(due, viewer.Due);
            _wait.Until(due);
            long now = MediaClock.Now;
            int wait = LongestLook, quickest = 0;
            foreach (var viewer in _now)
            {
                quickest = Math.Max(quickest, viewer.Fps);
                if (viewer.Starting) wait = Math.Min(wait, LookWhileStarting);
                long need = pictures.HasPicture ? viewer.Need(_change) : long.MaxValue;
                if (need < now + LongestLook * MediaClock.Millisecond)
                    wait = Math.Min(wait, (int)Math.Max(0, (need - now + MediaClock.Millisecond - 1) / MediaClock.Millisecond));
            }
            pictures.Fps = quickest;
            if (pictures.Look(wait)) _change++;
            if (pictures.Opened)
            {
                pictures.Opened = false;
                foreach (var viewer in _now) viewer.DisplaysChanged?.Invoke();
                if (pictures.Bare != 0 && MediaClock.Now - pictures.Bare > BareLife) GiveUp(RemotePlayEnd.NoScreen);
            }
            if (pictures.Unread != 0 && MediaClock.Now - pictures.Unread > BareLife) GiveUp(RemotePlayEnd.Failed);
            bool held = pictures.Held != 0 && MediaClock.Now - pictures.Held > HeldAfter;
            foreach (var viewer in _now)
            {
                if (viewer.Ended) continue;
                viewer.Held?.Invoke(held);
                if (pictures.HasPicture) viewer.Serve(pictures, _change);
            }
            pictures.Shrink();
            return true;
        }

        private void Failed(long now)
        {
            _failures.Enqueue(now);
            while (now - _failures.Peek() > FailureLife) _failures.Dequeue();
            if (_failures.Count >= MostFailures) GiveUp(RemotePlayEnd.Failed);
        }

        private void GiveUp(RemotePlayEnd why)
        {
            SdlDiagLog.WriteLine($"REMOTE PLAY picture: {(Display.Length > 0 ? Display : "the main display")} gives none. {_now.Count} watching: {why}");
            foreach (var viewer in _now)
            {
                viewer.End();
                viewer.Failed?.Invoke(why);
            }
        }

        // ─────────────────────────────────────────────
        //  While somebody looks
        // ─────────────────────────────────────────────

        /// <summary>The display goes on and stays on. Windows draws nothing
        /// for one that is off. Windows 10 can put the PC to sleep all the
        /// same, so the PC is held awake too (Chromium,
        /// power_save_blocker_win.cc). The second part counts for this thread
        /// and ends with it. Meanwhile the card puts this program's work first
        /// (<see cref="Hurry"/>).</summary>
        private void KeepAwake(bool on)
        {
            const uint Continuous = 0x80000000, SystemRequired = 1, DisplayRequired = 2;
            if (on == _awake) return;
            _awake = on;
            Hurry(on);
            SetThreadExecutionState(on ? Continuous | SystemRequired | DisplayRequired : Continuous);
            if (on) InputHookManager.WakeDisplay();
        }

        private static readonly object s_gate = new();
        private static int s_running;

        /// <summary>The card lets this program's short work ahead of a game's
        /// long draws. With a few long ones the slowest of a hundred pictures
        /// took 5 ms in place of 12. Not the realtime class, which can freeze
        /// NVIDIA's encoder (Sunshine
        /// src/platform/windows/display_base.cpp).</summary>
        private static void Hurry(bool on)
        {
            const int Normal = 2, High = 4;
            const nint ThisProcess = -1;
            lock (s_gate)
            {
                s_running += on ? 1 : -1;
                D3DKMTSetProcessSchedulingPriorityClass(ThisProcess, s_running > 0 ? High : Normal);
            }
        }

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint state);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTSetProcessSchedulingPriorityClass(nint process, int priority);
    }
}
