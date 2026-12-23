using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>What a viewer picked, and what its screen can show.</summary>
    /// <param name="Long">Its screen's longer side in its own pixels.</param>
    /// <param name="Short">The shorter one.</param>
    /// <param name="Fps">The most pictures a second it can show.</param>
    /// <param name="Pointer">How many times its own size the pointer
    /// is.</param>
    internal sealed record StreamWish(RemotePlayQuality Quality, int Long, int Short, int Fps, float Pointer)
    {
        /// <summary>With a page's numbers, which may be anything.</summary>
        public static StreamWish Of(RemotePlayView view, int width, int height, int fps)
            => new(view.Quality, Math.Clamp(Math.Max(width, height), 256, 7680), Math.Clamp(Math.Min(width, height), 128, 4320),
                Math.Clamp(fps, 30, 120), (float)view.Pointer);
    }

    /// <summary>The most a quality gives: lines, pictures a second and bits a
    /// second.</summary>
    internal readonly record struct QualityLimits(int Lines, int Fps, int Rate)
    {
        public static QualityLimits Of(RemotePlayQuality quality) => quality switch
        {
            RemotePlayQuality.Best => new(int.MaxValue, 120, 50_000_000),
            RemotePlayQuality.Fastest => new(720, 120, 10_000_000),
            _ => new(1080, 60, 20_000_000),
        };
    }

    internal static class PictureSize
    {
        /// <summary>The longest side every H.264 encoder and decoder of the
        /// last ten years takes.</summary>
        private const int Longest = 4096;

        /// <summary>The largest picture of the display's shape that fits the
        /// viewer's screen and has at most that many lines, both held the same
        /// way round. It is never larger than the display: the viewer's screen
        /// enlarges it for nothing. An encoder wants even sides, and Intel's,
        /// AMD's and NVIDIA's take 256 by 128 and more.</summary>
        public static (int Width, int Height) Fit(int width, int height, StreamWish wish, int lines)
        {
            double scale = Math.Min(1, Math.Min(Math.Min(wish.Long, Longest) / (double)Math.Max(width, height),
                Math.Min(wish.Short, lines) / (double)Math.Min(width, height)));
            static int Even(double side, int least) => Math.Max((int)(side / 2 + 0.001) * 2, least);
            return (Even(width * scale, 256), Even(height * scale, 128));
        }
    }

    /// <summary>
    /// When a viewer's next picture leaves. A change goes out at once, as long
    /// as the viewer gets no more pictures a second than it asked for. On a
    /// quiet screen the same picture goes out again a few times, because the
    /// last one of fast motion is coarse and each repeat adds to it. Then
    /// nothing is sent until the next change.
    /// </summary>
    internal sealed class PicturePace
    {
        /// <summary>A screen that has not changed for so long is quiet. Every
        /// game's pictures come faster.</summary>
        internal const long Quiet = 100 * MediaClock.Millisecond;

        /// <summary>The repeats end by then, whatever they still add.</summary>
        internal const long LongestSettling = 2 * MediaClock.Second;

        /// <summary>That many small pictures in a row, and the encoder has
        /// nothing left to add. Small is under a fortieth of a picture's share
        /// of the rate, 1 kB at 20 Mbit/s and 60 pictures a second.</summary>
        internal const int SmallInARow = 3, SmallShare = 40;

        private readonly object _gate = new();
        private long _seen = -1, _first, _settleFrom;
        private int _small;

        /// <summary>The moment from which another picture may leave.</summary>
        public long Due { get; private set; }

        /// <summary>The moment from which the viewer needs one, or
        /// long.MaxValue when it has what there is.</summary>
        /// <param name="change">Counts the display's changes.</param>
        /// <param name="key">The viewer lost something and asked for a whole
        /// picture.</param>
        public long Need(long change, bool key)
        {
            if (key || change != _seen) return Due;
            lock (_gate) if (_small >= SmallInARow) return long.MaxValue;
            return Due < _settleFrom + LongestSettling ? Math.Max(Due, _settleFrom) : long.MaxValue;
        }

        /// <summary>A picture went into the encoder.</summary>
        /// <param name="number">Counts the pictures, from 1.</param>
        /// <param name="whole">It is a key frame, which starts coarse
        /// again.</param>
        public void Went(long number, long change, bool whole, int fps, long now)
        {
            if (whole || change != _seen)
            {
                _seen = change;
                _settleFrom = now + Quiet;
                lock (_gate) (_first, _small) = (number, 0);
            }
            // A display of 60.02 pictures a second has all of them pass at 60.
            Due = Math.Max(Due + (long)(MediaClock.Second / (fps * 1.03)), now);
        }

        /// <summary>A picture came out, on the encoder's thread.</summary>
        /// <param name="share">One picture's share of the rate, in the unit of
        /// <paramref name="size"/>.</param>
        public void CameOut(long number, double size, double share)
        {
            lock (_gate)
                if (number >= _first) _small = size * SmallShare < share ? _small + 1 : 0;
        }

        /// <summary>No picture before that moment.</summary>
        public void Wait(long until) => Due = until;
    }

    /// <summary>
    /// The bit rate an encoder is asked for, so that what comes out is what the
    /// network carries. A hardware encoder gives each picture the asked rate
    /// over the named pictures a second, however seldom they come, and some
    /// send more than they were asked for.
    /// </summary>
    internal sealed class PictureRate
    {
        private const double Memory = 3 * MediaClock.Second;

        private readonly object _gate = new();
        private double _asked, _sent, _lately;
        private long _time;

        /// <summary>Bits a second to ask for with the next picture. One that
        /// comes after twice the usual time gets twice the share, so a game at
        /// 30 pictures a second has the whole rate at a named 60. More would be
        /// a burst after a quiet screen.</summary>
        /// <param name="target">What the network carries.</param>
        /// <param name="gap">Time since the last picture.</param>
        public int Ask(int target, int fps, long gap)
            => (int)(target * Math.Clamp(gap * (double)fps / MediaClock.Second, 1, 2) / Over);

        /// <summary>How much more than asked for came out during the last
        /// seconds, 1 to 2. libwebrtc corrects its encoders the same way
        /// (video/encoder_bitrate_adjuster.cc).</summary>
        public double Over { get { lock (_gate) return _asked == 0 ? 1 : Math.Clamp(_sent / _asked, 1, 2); } }

        /// <summary>Bits a second that came out during the last second.</summary>
        public double Lately(long now) { lock (_gate) return _lately * Fade(now, MediaClock.Second); }

        public void CameOut(int bits, double share, long now)
        {
            lock (_gate)
            {
                double fade = Fade(now, Memory);
                (_asked, _sent, _lately) = (_asked * fade + share, _sent * fade + bits, _lately * Fade(now, MediaClock.Second) + bits);
                _time = now;
            }
        }

        private double Fade(long now, double memory) => Math.Exp((_time - now) / memory);
    }

    /// <summary>
    /// How many lines the picture may have at the rate the network carries. A
    /// large picture at a low rate falls apart in motion, and a smaller one
    /// only looks softer. A still screen needs next to nothing at any size, so
    /// there it goes back to all its lines.
    /// </summary>
    internal sealed class PictureLines
    {
        internal const long Patience = MediaClock.Second, LongPatience = 5 * MediaClock.Second;

        private static readonly int[] s_steps = [2160, 1440, 1080, 720, 540, 360];

        private long _fineSince, _tightSince;
        private double _before;

        /// <summary>The most lines now.</summary>
        public int Most { get; private set; } = int.MaxValue;

        /// <summary>Bits a second below which a picture of this size falls
        /// apart. libwebrtc's table for H.264 has 2.5 Mbit/s for 1080 lines at
        /// 30 pictures a second and 1.5 for 720
        /// (rtc_base/experiments/encoder_info_settings.cc). This is the same
        /// per pixel.</summary>
        internal static double Least((int Width, int Height) size, int fps) => 0.045 * size.Width * size.Height * fps;

        /// <param name="lines">The lines without a limit from here.</param>
        /// <param name="least">What <see cref="Least"/> says for a picture of
        /// that many lines.</param>
        /// <param name="rate">What the network carries.</param>
        /// <param name="lately">What the encoder sent.</param>
        /// <param name="over"><see cref="PictureRate.Over"/>.</param>
        public void Look(int lines, Func<int, double> least, double rate, double lately, double over, long now)
        {
            if (_fineSince == 0) _fineSince = _tightSince = now;
            int present = Math.Min(Most, lines);
            bool moves = lately > 0.7 * rate, rises = rate > 1.01 * _before;
            _before = rate;
            // The encoder sends more than it was asked for only when it has no coarser setting left.
            if (!moves || (rises || rate >= least(present)) && over < 1.15) _fineSince = now;
            else if (now - _fineSince > Patience && Array.Find(s_steps, s => s < present) is > 0 and var fewer) Turn(fewer, now);
            if (present >= lines) return;
            int more = Math.Min(Array.FindLast(s_steps, s => s > present) is > 0 and var next ? next : lines, lines);
            if (moves && rate < 1.3 * least(more)) _tightSince = now;
            else if (now - _tightSince > LongPatience) Turn(moves && more < lines ? more : int.MaxValue, now);
        }

        private void Turn(int most, long now)
        {
            Most = most;
            _fineSince = _tightSince = now;
        }
    }
}
