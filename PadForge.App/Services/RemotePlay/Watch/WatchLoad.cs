using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>What this PC takes at most: the size of a picture in pixels, and
    /// pictures a second.</summary>
    internal readonly record struct WatchRoom(int Width, int Height, double Rate)
    {
        /// <summary>As much as the window has room for.</summary>
        public static readonly WatchRoom All = new(int.MaxValue, int.MaxValue, double.MaxValue);

        public WatchRoom Within(WatchRoom other) => new(Math.Min(Width, other.Width), Math.Min(Height, other.Height), Math.Min(Rate, other.Rate));
    }

    /// <summary>
    /// Whether this PC is slower than the stream, by the rule of Remote Play's
    /// page in a browser (js/play_picture.js). Once a second it compares what
    /// came with what was decoded. After three slow seconds in a row this PC
    /// takes 60 pictures a second at most, or else the next smaller picture. A
    /// page leaves HEVC before that, because a phone's processor may be what
    /// decodes it. Here only the graphics card does. A new stream and a new
    /// size have three seconds to start. A still screen sends few pictures, so
    /// it says nothing. What the network loses is not this PC's fault, and the
    /// other one sees that and sends less by itself.
    /// </summary>
    internal struct WatchLoad
    {
        private const int Enough = 20, Patience = 3, Smooth = 60, Quicker = 75;

        /// <summary>The lines of a picture that a slow PC takes
        /// instead.</summary>
        private static ReadOnlySpan<int> Steps => [1440, 1080, 720, 540];

        private long _at, _came, _lost, _decoded, _late;
        /// <summary>So many seconds in a row were slow. Below 0 it is the time to
        /// start.</summary>
        private int _slow;

        /// <summary>What this PC takes from now on, or null when that
        /// stays.</summary>
        /// <param name="decoded">Pictures since the player began.</param>
        /// <param name="late">How often the pictures that waited were thrown
        /// away. What follows until the next key frame is not among the
        /// pictures that came.</param>
        /// <param name="size">Of the picture on the screen.</param>
        public WatchRoom? Look(long now, in LinkWatchNumbers numbers, long decoded, long late, (int Width, int Height) size)
        {
            long took = now - _at, came = numbers.Pictures - _came;
            if (took < MediaClock.Second) return null;
            bool behind = came > Enough && decoded - _decoded < 0.95 * came || late != _late;
            _slow = _at == 0 ? -Patience : behind && numbers.Lost == _lost ? _slow + 1 : 0;
            (_at, _came, _lost, _decoded, _late) = (now, numbers.Pictures, numbers.Lost, decoded, late);
            if (_slow < Patience) return null;
            _slow = -Patience;
            if (came * MediaClock.Second / took > Quicker) return WatchRoom.All with { Rate = Smooth };
            int low = Math.Min(size.Width, size.Height);
            foreach (int lines in Steps)
                if (lines < low) return WatchRoom.All with { Width = (int)Math.Round((double)size.Width * lines / low), Height = (int)Math.Round((double)size.Height * lines / low) };
            return null;
        }
    }
}
