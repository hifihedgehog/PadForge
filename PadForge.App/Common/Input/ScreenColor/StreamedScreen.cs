using System;
using System.Threading;

namespace PadForge.Common.Input.ScreenColor
{
    /// <summary>
    /// The small pictures Remote Play makes of a display for the lighting while
    /// it reads that display. Windows gives a program one Desktop Duplication of
    /// a display. While any capture through Windows.Graphics.Capture runs beside
    /// it, Windows draws the pointer into the duplication's picture, measured on
    /// Windows 11 build 26200, and the pointer size a viewer picked does nothing.
    /// Before Windows 11 that capture also draws a yellow border around the
    /// display.
    /// </summary>
    internal sealed class StreamedScreen
    {
        private int _readers;

        /// <summary>The last one made, or null.</summary>
        public volatile ScreenFrame Newest;

        /// <summary>Windows keeps the desktop to itself for now.</summary>
        public volatile bool Held;

        /// <summary>Whether the lighting takes them. Remote Play makes none
        /// otherwise.</summary>
        public bool IsRead => Volatile.Read(ref _readers) > 0;

        public void Read(bool on) => Interlocked.Add(ref _readers, on ? 1 : -1);
    }

    /// <summary>One display for the lighting through
    /// <see cref="StreamedScreen"/>.</summary>
    internal sealed class StreamedGrabber : IScreenGrabber
    {
        private ScreenFrame _last;

        public string Kind => "Remote Play";
        public long LastWorkMs => 0;
        public string Output { get; }
        public StreamedScreen Screen { get; }

        public StreamedGrabber(StreamedScreen screen, string output)
        {
            if (screen.Held) throw new ScreenGrabberWaiting("Remote Play waits for the desktop on " + output);
            (Screen, Output) = (screen, output);
            screen.Read(true);
        }

        public ScreenGrabResult Grab(int timeoutMs, out ScreenFrame frame)
        {
            frame = null;
            if (Screen.Held) return ScreenGrabResult.Lost;
            var newest = Screen.Newest;
            if (newest == null || newest == _last)
            {
                Thread.Sleep(Math.Min(timeoutMs, 16));
                return ScreenGrabResult.NoChange;
            }
            frame = _last = newest;
            return ScreenGrabResult.Frame;
        }

        public void Dispose() => Screen.Read(false);
    }
}
