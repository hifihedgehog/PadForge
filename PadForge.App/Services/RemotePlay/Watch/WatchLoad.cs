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

        /// <summary>A codec as the other PC hears of it, with no larger and no
        /// quicker pictures than this. That PC always keeps to what is said here,
        /// while a size or a rate that the user picked takes the place of the
        /// window's.</summary>
        public LinkCodec Hold(LinkCodec codec)
        {
            // An entry may mean a picture that lies or one that stands, and this PC was slow with one of them.
            if (!codec.AsIs && Width != Height && Width > Height != codec.Width > codec.Height) codec = codec with { Width = codec.Height, Height = codec.Width };
            return codec with
            {
                Width = Math.Min(Width, codec.Width), Height = Math.Min(Height, codec.Height),
                Rate = Rate < (codec.Rate > 0 ? codec.Rate : double.MaxValue) ? (int)Math.Round(Rate) : codec.Rate,
            };
        }
    }

    /// <summary>What the other PC hears of this one's decoder, besides what the
    /// graphics card says of itself.</summary>
    /// <param name="Most">This PC has not kept up with more.</param>
    /// <param name="H264Alone">The user picked H.264.</param>
    internal sealed record WatchTakes(WatchRoom Most, bool H264Alone);

    /// <summary>
    /// Whether this PC is slower than the stream, by the rule of Remote Play's
    /// page in a browser (js/play_picture.js). Once a second it compares what
    /// came with what was decoded. After three slow seconds in a row this PC
    /// takes 120 pictures a second at most, then 60, and then the next smaller
    /// picture. At 120 a page first leaves HEVC, because a phone's processor may
    /// be what decodes it. Here only the graphics card does. A new stream and a new
    /// size have three seconds to start. A still screen sends few pictures, so
    /// it says nothing. What the network loses is not this PC's fault, and the
    /// other one sees that and sends less by itself.
    /// </summary>
    internal struct WatchLoad
    {
        private const int Enough = 20, Patience = 3;

        /// <summary>More than so many pictures came in a second, and then this PC
        /// takes so many.</summary>
        private static ReadOnlySpan<(int Above, int Take)> Rates => new (int, int)[] { (130, 120), (75, 60) };

        /// <summary>The lines of a picture that a slow PC takes
        /// instead.</summary>
        private static ReadOnlySpan<int> Steps => [2880, 2160, 1440, 1080, 720, 540];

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
            foreach (var (above, take) in Rates)
                if (came * MediaClock.Second / took > above) return WatchRoom.All with { Rate = take };
            int low = Math.Min(size.Width, size.Height);
            foreach (int lines in Steps)
                if (lines < low) return WatchRoom.All with { Width = (int)Math.Round((double)size.Width * lines / low), Height = (int)Math.Round((double)size.Height * lines / low) };
            return null;
        }
    }
}
