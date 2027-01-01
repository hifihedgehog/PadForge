using System.Runtime.InteropServices;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>The display that the picture's window is on.</summary>
    internal interface IWatchDisplay : IDisposable
    {
        /// <summary>False when the window is on another one by now, or when this
        /// PC's displays have changed. HDR that was switched on or off is such a
        /// change.</summary>
        bool Holds(nint window);

        /// <summary>It shows HDR.</summary>
        bool Hdr { get; }

        /// <summary>Names the graphics card that drives it.</summary>
        long Card { get; }

        /// <summary>A device on that card.</summary>
        StreamGpu Open();

        /// <summary>Returns at its next refresh.</summary>
        void WaitForRefresh();

        /// <summary>Keeps it on although nobody touches this PC, for as long as
        /// the thread that asks for it lives.</summary>
        void StayOn(bool on);
    }

    /// <summary>The same through DXGI.</summary>
    internal sealed unsafe class WatchDisplay : IWatchDisplay
    {
        private const uint Nearest = 2; // MONITOR_DEFAULTTONEAREST

        private readonly nint _monitor;
        private nint _factory, _adapter, _output;
        private long _refreshed;

        public WatchDisplay(nint window)
        {
            _monitor = MonitorFromWindow(window, Nearest);
            var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
            GetMonitorInfoW(_monitor, ref info);
            FindOutput(new string(info.Name), out _adapter, out _output, out _, out _factory);
            Hdr = IsHdr(_output);
        }

        public bool Holds(nint window) => MonitorFromWindow(window, Nearest) == _monitor && IsCurrent(_factory);

        public bool Hdr { get; }

        public long Card => StreamGpu.LuidOf(_adapter);

        public StreamGpu Open() => new(_adapter);

        public void WaitForRefresh()
        {
            const int OnePicture = 16;
            const long AtOnce = MediaClock.Millisecond / 4;
            int hr = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(_output, 10))(_output); // IDXGIOutput::WaitForVBlank
            // It comes back at once while the display is off, and when it was unplugged (Chromium's ui/gl/vsync_thread_win.cc).
            if (hr < 0 || MediaClock.Now - _refreshed < AtOnce) Thread.Sleep(OnePicture);
            _refreshed = MediaClock.Now;
        }

        public void StayOn(bool on)
        {
            const uint Continuous = 0x80000000, SystemRequired = 1, DisplayRequired = 2;
            SetThreadExecutionState(on ? Continuous | SystemRequired | DisplayRequired : Continuous);
        }

        public void Dispose()
        {
            Release(ref _output);
            Release(ref _adapter);
            Release(ref _factory);
        }

        /// <summary>MONITORINFOEXW.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            private fixed int _places[8];
            private uint _flags;
            public fixed char Name[32];
        }

        [DllImport("user32.dll")]
        private static extern nint MonitorFromWindow(nint window, uint otherwise);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint state);
    }

    /// <summary>
    /// Tells the picture's thread when the display takes its next picture.
    /// Windows has no event for that, only a call that waits, so a thread of its
    /// own makes it. It rests until somebody asks, and nobody does while the
    /// other PC's screen stands still.
    /// </summary>
    internal sealed class WatchBeat : IDisposable
    {
        private readonly MediaWait _asked = new();
        private readonly IWatchDisplay _display;
        private readonly Action _came;
        private long _at;
        private volatile bool _over;

        /// <param name="display">Disposed of when the last wait has
        /// ended.</param>
        /// <param name="came">Called at the refresh that was asked
        /// for.</param>
        public WatchBeat(IWatchDisplay display, Action came)
        {
            (_display, _came) = (display, came);
            new Thread(Run) { IsBackground = true, Name = "Remote Play refresh", Priority = ThreadPriority.Highest }.Start();
        }

        public void Ask() => _asked.Wake();

        /// <summary>When the refresh was, once, and 0 before it.</summary>
        public long Take() => Interlocked.Exchange(ref _at, 0);

        private void Run()
        {
            while (true)
            {
                _asked.Rest();
                if (_over) break;
                _display.WaitForRefresh();
                Volatile.Write(ref _at, MediaClock.Now);
                _came();
            }
            _asked.Dispose();
            _display.Dispose();
        }

        public void Dispose()
        {
            _over = true;
            _asked.Wake();
        }
    }
}
