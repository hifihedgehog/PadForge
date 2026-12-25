using PadForge.Engine.RemotePlay.Link;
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
        /// <summary>The largest picture it decodes in HEVC. Null when it decodes
        /// none, or H.264 is its favorite.</summary>
        public LinkCodec? Hevc { get; init; }

        /// <summary>The same in H.264. Null when it decodes none.</summary>
        public LinkCodec? H264 { get; init; } = default(LinkStreamWish).Codecs[0];

        /// <summary>With a viewer's numbers, which may be anything. One that does
        /// not say how many pictures a second it shows gets 60.</summary>
        /// <param name="room">For the picture, in the viewer's own pixels, with
        /// its pictures a second and what it decodes, its favorite
        /// first.</param>
        /// <param name="hevc">Whether its connection has a number for
        /// HEVC.</param>
        public static StreamWish Of(RemotePlayView view, LinkStreamWish room, bool hevc)
        {
            var codecs = room.Codecs;
            int h264 = Array.FindIndex(codecs, c => c.Codec == PictureCodec.H264);
            return new(view.Quality, Math.Clamp(Math.Max(room.Width, room.Height), 256, 7680), Math.Clamp(Math.Min(room.Width, room.Height), 128, 4320),
                room.Rate > 0 ? Math.Clamp((int)Math.Round(room.Rate), 30, 120) : 60, (float)view.Pointer)
            {
                Hevc = hevc && codecs[0].Codec == PictureCodec.Hevc ? codecs[0] : null,
                H264 = h264 < 0 ? null : codecs[h264],
            };
        }
    }

    /// <summary>The most a quality gives: lines, pictures a second, bits a
    /// second, and bits for one pixel of one picture.</summary>
    internal readonly record struct QualityLimits(int Lines, int Fps, int Rate, double Each)
    {
        public static QualityLimits Of(RemotePlayQuality quality) => quality switch
        {
            RemotePlayQuality.Best => new(int.MaxValue, 120, 50_000_000, 0.4),
            RemotePlayQuality.Fastest => new(720, 120, 10_000_000, 0.2),
            _ => new(1080, 60, 20_000_000, 0.2),
        };

        /// <summary>The same where the processor encodes. 1080 lines 60 times a
        /// second cost a whole core of a fast one, and either half of that costs
        /// half.</summary>
        public static QualityLimits OnProcessor(RemotePlayQuality quality)
            => quality == RemotePlayQuality.Best ? new(1080, 30, 20_000_000, 0.4) : new(720, 60, 10_000_000, 0.2);

        /// <summary>The most bits a second for pictures of that size. More would
        /// add little to them, and a slow device has to take them all. Moonlight
        /// starts 720 lines at 60 pictures a second with 10 Mbit/s and 1080 with
        /// 20 (app/settings/streamingpreferences.cpp).</summary>
        public int RateOf((int Width, int Height) size, int fps)
            => (int)Math.Clamp(Each * size.Width * size.Height * fps, 1_000_000, Rate);
    }

    internal static class PictureSize
    {
        /// <summary>The longest side every H.264 encoder and decoder of the
        /// last ten years takes.</summary>
        private const int Longest = 4096;

        /// <summary>The largest picture of HEVC's levels 5 to 5.2, which every
        /// encoder for it takes. AMD's and Intel's older ones end at 4096 by 2304
        /// and at 4096 by 4096 (Mesa, src/amd/common/ac_video.c, and Intel's
        /// media-driver, media_libva_caps.h).</summary>
        private const int SureLong = 4096, SureShort = 2176;

        /// <summary>A picture in HEVC is that wide at least. AMD's newest encoders
        /// for it take none that is narrower (Mesa, src/amd/common/ac_video.c, from
        /// VCN 5 on). That of a display that stands upright would be 360 wide on a
        /// thin line or in a small window.</summary>
        private const int LeastWidth = 384;

        /// <summary>Whether an older encoder for HEVC may refuse a picture for
        /// its size.</summary>
        public static bool MayBeRefused(EncoderPlan plan)
            => Math.Max(plan.Width, plan.Height) > SureLong || Math.Min(plan.Width, plan.Height) > SureShort;

        /// <summary>What a viewer decodes in HEVC, held to what every encoder
        /// takes.</summary>
        public static LinkCodec Sure(LinkCodec codec)
        {
            var (width, height) = codec.AsIs || codec.Width > codec.Height ? (codec.Width, codec.Height) : (codec.Height, codec.Width);
            return codec with { Width = Math.Min(width, SureLong), Height = Math.Min(height, SureShort) };
        }

        /// <summary>The largest picture of the display's shape that fits the
        /// viewer's screen and its decoder and has at most that many lines, all
        /// held the same way round. Only the size of a decoder that takes it as it
        /// is (<see cref="LinkCodec.AsIs"/>) is not turned, and an upright picture is
        /// no higher than that. In HEVC neither the screen nor the lines make
        /// it narrower than <see cref="LeastWidth"/>. It is never larger than the
        /// display: the viewer's screen enlarges it for nothing. An encoder wants
        /// even sides, and Intel's, AMD's and NVIDIA's take 256 by 128 and more.
        /// NVIDIA's decoder takes no HEVC of fewer than 144 lines (Chromium,
        /// media/gpu/windows/supported_profile_helpers.cc).</summary>
        /// <param name="codec">What the picture is encoded in, with the largest
        /// one the viewer decodes.</param>
        public static (int Width, int Height) Fit(int width, int height, StreamWish wish, int lines, LinkCodec codec)
        {
            bool hevc = codec.Codec == PictureCodec.Hevc;
            double Within(int longer, int shorter) => Math.Min(longer / (double)Math.Max(width, height), shorter / (double)Math.Min(width, height));
            double room = Within(wish.Long, Math.Min(wish.Short, lines));
            if (hevc) room = Math.Max(room, LeastWidth / (double)width);
            var (across, down) = codec.AsIs || (codec.Width > codec.Height) == (width > height) ? (codec.Width, codec.Height) : (codec.Height, codec.Width);
            int most = hevc ? int.MaxValue : Longest;
            double scale = Math.Min(1, Math.Min(room, Math.Min(Math.Min(across, most) / (double)width, Math.Min(down, most) / (double)height)));
            static int Even(double side, int least) => Math.Max((int)(side / 2 + 0.001) * 2, least);
            return (Even(width * scale, 256), Even(height * scale, hevc ? 144 : 128));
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

        /// <summary>Whether the viewer has not had this change yet.</summary>
        public bool IsNew(long change) => change != _seen;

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
        private double _asked, _sent, _lately, _often;
        private long _time;

        /// <summary>The most shares of the rate one picture may have: what the
        /// network carries in a thirtieth of a second, and two shares at
        /// least.</summary>
        internal static double MostShares(int fps) => Math.Max(2, fps / 30.0);

        /// <summary>Bits a second to ask for with the next picture. One that
        /// comes after twice the usual time gets twice the share, so a game at
        /// 30 pictures a second has the whole rate, whatever number is named.
        /// More than <see cref="MostShares"/> would be a burst after a quiet
        /// screen.</summary>
        /// <param name="target">What the network carries.</param>
        /// <param name="gap">Time since the last picture.</param>
        public int Ask(int target, int fps, long gap)
            => (int)(target * Math.Clamp(gap * (double)fps / MediaClock.Second, 1, MostShares(fps)) / Over);

        /// <summary>How much more than asked for came out during the last
        /// seconds, 1 to 2. libwebrtc corrects its encoders the same way
        /// (video/encoder_bitrate_adjuster.cc).</summary>
        public double Over { get { lock (_gate) return _asked == 0 ? 1 : Math.Clamp(_sent / _asked, 1, 2); } }

        /// <summary>Bits a second that came out during the last second.</summary>
        public double Lately(long now) { lock (_gate) return _lately * Fade(now, MediaClock.Second); }

        /// <summary>Pictures that came out during the last second.</summary>
        public double Often(long now) { lock (_gate) return _often * Fade(now, MediaClock.Second); }

        public void CameOut(int bits, double share, long now)
        {
            lock (_gate)
            {
                double fade = Fade(now, Memory), second = Fade(now, MediaClock.Second);
                (_asked, _sent, _lately, _often) = (_asked * fade + share, _sent * fade + bits, _lately * second + bits, _often * second + 1);
                _time = now;
            }
        }

        private double Fade(long now, double memory) => Math.Exp((_time - now) / memory);
    }

    /// <summary>
    /// How coarse the next picture is, for an encoder that takes that as a
    /// number and does not follow a rate: Windows' own, and the graphics card's
    /// for HEVC under Intel's older drivers. Six steps of the number halve the
    /// bytes, so the last pictures and their numbers tell what the next one will
    /// cost. One thread at a time uses it.
    /// </summary>
    internal sealed class PictureQp
    {
        /// <summary>Above 38 the pictures of a motion from Windows' own encoder
        /// fall apart, and get larger for it. A network that carries less gets
        /// fewer pictures.</summary>
        internal const int Finest = 20, Coarsest = 38;

        /// <summary>The same for HEVC, as Chromium has it
        /// (media/gpu/windows/mf_video_encoder_util.h).</summary>
        internal const int CoarsestHevc = 42;

        /// <summary>One much finer than the last adds detail everywhere at once,
        /// which costs as much as a key frame.</summary>
        internal const int LargestStep = 2;

        private readonly int _coarsest;
        // Bytes at number 0: of a picture in motion, of a repeat that gets sharper, and of a key frame.
        private double _moving, _sharper, _whole, _debt;
        private int _last;

        /// <param name="pixels">In one picture. Until there are some to learn
        /// from, a game's usual costs stand in.</param>
        public PictureQp(int pixels, int coarsest = Coarsest)
        {
            (_moving, _sharper, _whole) = (0.5 * pixels, 0.3 * pixels, 2.0 * pixels);
            _last = _coarsest = coarsest;
        }

        /// <param name="share">One picture's part of the rate in bytes. A key
        /// frame may have four.</param>
        /// <param name="fresh">It shows something new. A repeat adds detail only
        /// when it is finer than the last one.</param>
        public int Next(double share, bool key, bool fresh)
        {
            static double For(double cost, double bytes) => 6 * Math.Log2(cost / bytes);
            // Another scene costs as much as a key frame. No number is so fine that one would hold up more than twelve pictures.
            double qp = key ? For(_whole, 4 * share)
                : fresh ? Math.Max(For(_moving, Math.Clamp(share - _debt / 10, share * 0.5, share * 1.2)), Math.Max(For(_whole, 12 * share), _last - LargestStep))
                : Math.Clamp(For(_sharper, 2 * share), _last - LargestStep, _last - 1);
            return (int)Math.Ceiling(Math.Clamp(qp, Finest, _coarsest));
        }

        /// <summary>A picture came out. In motion one that cost more counts at
        /// once and one that cost less slowly, and so does one that was made
        /// finer.</summary>
        public void Took(int bytes, int qp, double share, bool key, bool fresh)
        {
            double cost = Math.Max(bytes, 1) * Math.Pow(2, qp / 6.0);
            if (key) _whole = cost;
            else if (fresh) _moving = cost > _moving && qp >= _last ? cost : _moving * 0.8 + cost * 0.2;
            else if (qp < _last) _sharper = cost;
            _debt = Math.Clamp(_debt + bytes - share, -2 * share, 12 * share);
            _last = qp;
        }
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
        /// 30 pictures a second and 1.5 for 720, and the one for HEVC 1.5 and 1
        /// (rtc_base/experiments/encoder_info_settings.cc). This is the same
        /// per pixel.</summary>
        internal static double Least((int Width, int Height) size, int fps, PictureCodec codec)
            => (codec == PictureCodec.Hevc ? 0.028 : 0.045) * size.Width * size.Height * fps;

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
