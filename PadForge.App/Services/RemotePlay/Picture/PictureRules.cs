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
        /// <summary>What was picked by hand, each 0 where it was not: lines,
        /// pictures a second and bits a second.</summary>
        public (int Lines, int Fps, int Bits) Picked { get; init; }

        /// <summary>The largest picture it decodes in HEVC. Null when it decodes
        /// none, or H.264 is its favorite or was picked.</summary>
        public LinkCodec? Hevc { get; init; }

        /// <summary>The same in H.264. Null when it decodes none.</summary>
        public LinkCodec? H264 { get; init; } = default(LinkStreamWish).Codecs[0];

        /// <summary>With a viewer's numbers, which may be anything. One that does
        /// not say how many pictures a second it shows gets 60. What the user picked
        /// by hand counts in place of the viewer's screen, so a phone can show the
        /// sharper picture that it zooms into. What was left open is as in the best
        /// quality.</summary>
        /// <param name="room">For the picture, in the viewer's own pixels, with
        /// its pictures a second and what it decodes, its favorite
        /// first.</param>
        /// <param name="hevc">Whether its connection has a number for
        /// HEVC.</param>
        public static StreamWish Of(RemotePlayView view, LinkStreamWish room, bool hevc)
        {
            var codecs = room.Codecs;
            int h264 = Array.FindIndex(codecs, c => c.Codec == PictureCodec.H264), h265 = Array.FindIndex(codecs, c => c.Codec == PictureCodec.Hevc);
            var (lines, fps, bits, codec) = view.Custom ? (view.Lines, view.Frames, view.Kbit * 1000, view.Codec) : default;
            if (!hevc || h265 > 0 && codec != RemotePlayCodec.Hevc || h264 >= 0 && codec == RemotePlayCodec.H264) h265 = -1;
            return new(view.Custom ? RemotePlayQuality.Best : view.Quality,
                lines > 0 ? int.MaxValue : Math.Clamp(Math.Max(room.Width, room.Height), 256, 7680),
                lines > 0 ? lines : Math.Clamp(Math.Min(room.Width, room.Height), 128, 4320),
                fps > 0 ? fps : room.Rate > 0 ? Math.Clamp((int)Math.Round(room.Rate), 30, QualityLimits.MostFps) : 60, (float)view.Pointer)
            {
                Picked = (lines, fps, bits),
                Hevc = h265 < 0 ? null : codecs[h265],
                H264 = h264 < 0 ? null : codecs[h264],
            };
        }
    }

    /// <summary>The most a quality gives: lines, pictures a second, bits a
    /// second, and bits for one pixel of one picture.</summary>
    /// <param name="Much">So many pixels a second have 1.6 times the rate, and more
    /// of them more.</param>
    internal readonly record struct QualityLimits(int Lines, int Fps, int Rate, double Each, double Much)
    {
        /// <summary>The most pictures a second that this PC gives by itself. A linked
        /// PC hears it with the stream. More have to be picked by hand, because few
        /// cards encode more of a large picture.</summary>
        public const int MostFps = 240;

        /// <summary>4K at 60 pictures a second, 1080 lines at 240, and 720 lines at
        /// 240.</summary>
        private const double Sharp = 3840.0 * 2160 * 60, Quick = 1280.0 * 720 * 240;

        /// <summary>So many every card's encoder takes. Intel's for H.264 refuses
        /// more than 172 (vpl-gpu-rt, mfx_h264_enc_common_hw.cpp), and AMD names
        /// 120 as the most for its own (AMF, AMF_Video_Encode_API.md).</summary>
        public const int SureFps = 120;

        public static QualityLimits Of(RemotePlayQuality quality) => quality switch
        {
            RemotePlayQuality.Best => new(int.MaxValue, int.MaxValue, 50_000_000, 0.4, Sharp),
            RemotePlayQuality.Fastest => new(720, int.MaxValue, 10_000_000, 0.2, Quick),
            _ => new(1080, 60, 20_000_000, 0.2, Sharp),
        };

        /// <summary>The same where the processor encodes. 1080 lines 60 times a
        /// second cost a whole core of a fast one, and either half of that costs
        /// half. Who picked the pictures a second by hand can have all of
        /// it.</summary>
        /// <param name="picked">Whether somebody did.</param>
        public static QualityLimits OnProcessor(RemotePlayQuality quality, bool picked = false)
            => quality == RemotePlayQuality.Best ? new(1080, picked ? 60 : 30, 20_000_000, 0.4, Sharp) : new(720, 60, 10_000_000, 0.2, Sharp);

        /// <summary>The most bits a second for pictures of that size. More would
        /// add little to them, and a slow device has to take them all. Moonlight
        /// starts 720 lines at 60 pictures a second with 10 Mbit/s, 1080 with 20,
        /// 1440 with 40 and 2160 with 80, and has 80 for 1440 at 240
        /// (app/settings/streamingpreferences.cpp). So the rate is the quality's own
        /// up to 1440 lines at 60. From there on twice the pixels a second get 1.6
        /// times the bits, since each of them is smaller or changes less from one
        /// picture to the next. A hard scene in 4K at 60 had 38.9 dB at 50 Mbit/s and
        /// 41.7 at 80.</summary>
        public int RateOf((int Width, int Height) size, int fps)
        {
            double pixels = (double)size.Width * size.Height * fps;
            return (int)Math.Round(Math.Max(Math.Min(Each * pixels, Math.Max(Rate, 1.6 * Rate * Math.Pow(pixels / Much, 2 / 3.0))), 1_000_000));
        }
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

        /// <summary>The repeats end after two seconds, whatever they still add. On
        /// a thin line that would leave a page of text blurred for good, so there
        /// they go on until the picture has had the bits to be sharp, for two
        /// minutes at most.</summary>
        internal const long Settling = 2 * MediaClock.Second, LongestSettling = 120 * MediaClock.Second;

        /// <summary>Bits a pixel that make any picture sharp. NVIDIA's encoder has
        /// nothing left to add to a page of text after 1.7 of them in HEVC and 2.5
        /// in H.264.</summary>
        internal const double Sharp = 3;

        /// <summary>That many small pictures in a row, and the encoder has
        /// nothing left to add. Small is under a fortieth of a picture's share
        /// of the rate, 1 kB at 20 Mbit/s and 60 pictures a second. On a thin line
        /// it is an empty one that had room for four times as much. That says less,
        /// so it takes more of them. An encoder that has sent more than its share
        /// saves for a while, and its small pictures count from when that is made
        /// up for.</summary>
        internal const int SmallInARow = 3, EmptyInARow = 12, SmallShare = 40, EmptyShare = 4;

        /// <summary>So many repeats a second get a picture sharp as fast as more
        /// would. After an empty one they come more slowly.</summary>
        internal const int Repeats = 60, Saving = 15;

        private readonly object _gate = new();
        private long _seen = -1, _first, _settleFrom, _last;
        private int _small, _pixels;
        private double _bits, _debt;
        private bool _empty;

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
            lock (_gate)
            {
                if (_small >= EmptyInARow) return long.MaxValue;
                long next = Math.Max(Math.Max(Due, _settleFrom), _last + MediaClock.Second / (_empty ? Saving : Repeats));
                return next < _settleFrom + (_bits < Sharp * _pixels ? LongestSettling : Settling) ? next : long.MaxValue;
            }
        }

        /// <summary>A picture went into the encoder.</summary>
        /// <param name="number">Counts the pictures, from 1.</param>
        /// <param name="whole">It is a key frame, which starts coarse
        /// again.</param>
        /// <param name="pixels">In one picture.</param>
        public void Went(long number, long change, bool whole, double fps, int pixels, long now)
        {
            lock (_gate)
            {
                if (whole || change != _seen)
                {
                    _seen = change;
                    _settleFrom = now + Quiet;
                    (_first, _small, _bits) = (number, 0, 0);
                }
                if (number == 1) _debt = 0; // another encoder
                (_last, _pixels) = (now, pixels);
            }
            // A display of 60.02 pictures a second has all of them pass at 60.
            Due = Math.Max(Due + (long)(MediaClock.Second / (fps * 1.03)), now);
        }

        /// <summary>A picture came out, on the encoder's thread.</summary>
        /// <param name="share">Its share of the rate, in bits too.</param>
        public void CameOut(long number, double bits, double share)
        {
            lock (_gate)
            {
                _debt = Math.Max(0, _debt + bits - share);
                // What a picture costs in which nothing changes: 300 bits at 240 lines, and 1,600 at 1080.
                _empty = bits < 600 + _pixels / 500.0;
                bool small = bits * SmallShare < share;
                if (number < _first) return;
                _bits += bits;
                if (!small && !(_empty && bits * EmptyShare < share)) _small = 0;
                else if (_debt == 0) _small += small ? EmptyInARow / SmallInARow : 1;
            }
        }

        /// <summary>No picture while the line is taken. It is looked at again
        /// after a twentieth of a second at the latest. What stands in it may have
        /// been given up by then.</summary>
        /// <param name="waits">For how long it seems to be taken.</param>
        public void Wait(long waits, long now) => Due = now + Math.Clamp(waits, MediaClock.Millisecond, 50 * MediaClock.Millisecond);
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
        private double _asked, _sent, _lately, _often, _whole, _fresh;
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
        /// <param name="often">Pictures a second that are made, where a thin line
        /// gets fewer of them than were named.</param>
        public int Ask(int target, int fps, long gap, double often = double.PositiveInfinity)
            => (int)Math.Min(target * Math.Clamp(gap * (double)fps / MediaClock.Second, 1, Math.Max(MostShares(fps), 1.2 * fps / often)) / Over, int.MaxValue);

        /// <summary>How much more than asked for came out during the last
        /// seconds, 1 to 2. libwebrtc corrects its encoders the same way
        /// (video/encoder_bitrate_adjuster.cc).</summary>
        public double Over { get { lock (_gate) return _asked == 0 ? 1 : Math.Clamp(_sent / _asked, 1, 2); } }

        /// <summary>Bits a second that came out during the last second.</summary>
        public double Lately(long now) { lock (_gate) return _lately * Fade(now, MediaClock.Second); }

        /// <summary>Pictures that came out during the last second.</summary>
        public double Often(long now) { lock (_gate) return _often * Fade(now, MediaClock.Second); }

        /// <summary>Bits of the last key picture, or 0 before there was
        /// one.</summary>
        public double Whole { get { lock (_gate) return _whole; } }

        /// <summary>Bits that a picture with something new took lately, or 0 before
        /// there was one. A cheap one counts at once and dear ones bit by bit. So a
        /// page that gets sharp in lumps is a cheap one, and a game at its coarsest
        /// is not.</summary>
        public double Fresh { get { lock (_gate) return _fresh; } }

        /// <param name="whole">It is a key picture.</param>
        /// <param name="fresh">It shows something new.</param>
        public void CameOut(int bits, double share, long now, bool whole = false, bool fresh = true)
        {
            lock (_gate)
            {
                if (whole) _whole = bits;
                else if (fresh) _fresh = _fresh == 0 ? bits : Math.Min(bits, 1.5 * _fresh);
                double fade = Fade(now, Memory), second = Fade(now, MediaClock.Second);
                (_asked, _sent, _lately, _often) = (_asked * fade + share, _sent * fade + bits, _lately * second + bits, _often * second + 1);
                _time = now;
            }
        }

        private double Fade(long now, double memory) => Math.Exp((_time - now) / memory);
    }

    /// <summary>
    /// How much of a display is drawn anew. Windows names the parts that each
    /// change drew. A game draws all of it each time. A desktop in which a line
    /// of text grows draws next to nothing, and its picture costs little at any
    /// size once it is sharp. Used from the display's thread.
    /// </summary>
    internal sealed class ScreenMotion
    {
        private const double Memory = MediaClock.Second / 2;

        // So many times it was drawn lately, and so many whole displays all of it comes to. It counts as a game until it has been watched.
        private double _times = 120, _whole = 120;
        private long _time;

        /// <param name="part">What the change drew of it, 0 to 1.</param>
        /// <param name="times">So many times it was drawn since the last change
        /// that was told.</param>
        public void Drew(double part, int times, long now)
        {
            double kept = Kept(now);
            (_times, _whole, _time) = (_times * kept + times, _whole * kept + times * part, now);
        }

        /// <summary>So many times a second it is drawn.</summary>
        public double Often(long now) => _times * Kept(now) * (MediaClock.Second / Memory);

        /// <summary>What is new of it each time, 0 to 1.</summary>
        public double Part => _whole / _times;

        private double Kept(long now)
        {
            if (_time == 0) _time = now;
            return Math.Exp((_time - now) / Memory);
        }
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
    /// only looks softer. Only what the display draws anew counts as motion, so a
    /// desktop has all its lines on a thin line too, and so does a screen that
    /// stands still. At 360 lines and fewer a thin line also gets fewer pictures a
    /// second, down to ten.
    ///
    /// <para>What the user picked by hand stays, and the other one of the two
    /// gives way.</para>
    /// </summary>
    internal sealed class PictureLines
    {
        /// <summary>The user picked the lines, or the pictures a second.</summary>
        public bool PickedLines, PickedOften;

        /// <summary>A size bears so many seconds without any bits. What is missing
        /// counts by its square, so with half of what it needs it bears four times as
        /// many, and with a little less than that it stays. And so many seconds with
        /// enough for the next size bring that one, or half as many with twice as
        /// much.</summary>
        private const double ShortMost = 0.6, Little = 0.15, SpareMost = 5;

        /// <summary>The size at the start is a guess for a game, and a page of text
        /// takes far less. So where the line has enough for all lines, the first size
        /// after the guess comes the sooner the more there is, up to this many times
        /// what it takes.</summary>
        private const double Ample = 8;

        /// <summary>A game's menu may stand still while the game draws it again and
        /// again. Then more lines are a try. One that was too much within ten
        /// seconds makes the wait for the next one twice as long, up to a
        /// minute.</summary>
        private const double TryMost = 60;
        private const long TryFor = 10 * MediaClock.Second;

        /// <summary>A larger size begins with a key picture, and nothing else comes
        /// until the line has carried that. So it may take that many seconds of the
        /// line. One that is as coarse as it gets has that many times what
        /// <see cref="Least"/> says, or less.</summary>
        private const double KeyMost = 1.2, Coarse = 2.7;

        /// <summary>A picture in motion that is as coarse as it gets takes so much of
        /// what <see cref="Least"/> says.</summary>
        private const double Coarsest = 0.43;

        /// <summary>A smaller size makes all of the picture coarse again, also what
        /// stood still and was sharp. So where little is new a size bears up to this
        /// many seconds more, and a page that is scrolled for a moment keeps
        /// it.</summary>
        private const double StillMost = 3;

        private static readonly int[] s_steps = [2880, 2160, 1440, 1080, 720, 540, 360, 240];

        /// <summary>From here down the pictures a second follow the rate too. Above
        /// a smaller picture is the better way out. A size is given up when it has
        /// not enough for that many a second.</summary>
        private const int Small = 360, Smooth = 30;

        /// <summary>Fewer pictures a second are no motion any more.</summary>
        internal const int Fewest = 10;

        /// <summary>A far way that has not said by then what it carries goes on
        /// with the guess.</summary>
        internal const long LongestGuess = 2 * MediaClock.Second;

        /// <summary>A way that carries so much begins with all lines, as a near
        /// one does. A near one that carries less than the other number gets the
        /// size for it at once.</summary>
        private const int Plenty = 7_500_000, Thin = 2_000_000;

        /// <summary>A picture that was held back counts as motion for so long.</summary>
        private const long HeldFor = 300 * MediaClock.Millisecond;

        private long _looked, _next, _firstAt, _heldAt = long.MinValue / 2;
        private double _often = double.PositiveInfinity;
        /// <summary>What was missing so far and for how long, and what there was to
        /// spare. A rate swings, above all with a phone's network, and what counts
        /// is what comes together over time.</summary>
        private double _short, _shortFor, _spare, _wait = SpareMost;
        private long _tried;
        /// <summary>How much of each picture is new, 0 to 1, by what the pictures
        /// cost at a size that was too much for the line. 0 as long as the display
        /// tells enough.</summary>
        private double _shown;
        /// <summary>What was missing so far by what the pictures cost. That swings
        /// from one to the next, now above what the display tells and now below it,
        /// so each of the two has its own sum.</summary>
        private double _dear;
        /// <summary>The pictures of a size may take more than the line carries
        /// although it has what <see cref="Least"/> says. When a size is lost to that
        /// within ten seconds, the way up goes by what they took, which is so many
        /// times what <see cref="Least"/> says, for so many seconds. That time doubles
        /// with each such loss, up to a minute, and begins anew once a size has lasted
        /// for one. It also begins anew with another codec, whose pictures take
        /// something else. That shows in what <see cref="Least"/> says.</summary>
        private double _dearer, _dearerFor, _least;
        private long _lostAt = long.MinValue / 2, _cameAt = long.MinValue / 2;
        /// <summary>It has been decided what the way may begin with.</summary>
        private bool _begun;
        /// <summary>The size now is a guess.</summary>
        private bool _guessed;

        /// <summary>The most lines now.</summary>
        public int Most { get; private set; } = int.MaxValue;

        /// <summary>The most pictures a second now, for a viewer that wants so
        /// many.</summary>
        public double Often(int fps) => PickedOften ? fps : Math.Min(_often, fps);

        /// <summary>Bits a second below which a picture of this size falls
        /// apart. libwebrtc's table for H.264 has 2.5 Mbit/s for 1080 lines at
        /// 30 pictures a second and 1.5 for 720, and the one for HEVC 1.5 and 1
        /// (rtc_base/experiments/encoder_info_settings.cc). This is the same
        /// per pixel.</summary>
        internal static double Least((int Width, int Height) size, double fps, PictureCodec codec)
            => (codec == PictureCodec.Hevc ? 0.028 : 0.045) * size.Width * size.Height * fps;

        /// <summary>The same, for no more pictures a second than a small picture
        /// has to have.</summary>
        private double Enough(int lines, Func<int, double> each, double fps) => each(lines) * (lines > Small || PickedOften ? fps : Math.Min(fps, Smooth));

        /// <summary>Goes by what the network carries: at the start by what is
        /// known or guessed of it, and then ten times a second.</summary>
        /// <param name="lines">The lines without a limit from here.</param>
        /// <param name="each">What <see cref="Least"/> says for one picture of that
        /// many lines.</param>
        /// <param name="fps">The most pictures a second the viewer gets.</param>
        /// <param name="sent">What the encoder sent, or null before there is
        /// one.</param>
        /// <param name="screen">What the display draws.</param>
        public void Follow(RateControl way, int lines, Func<int, double> each, int fps, PictureRate sent, ScreenMotion screen, long now)
        {
            int rate = way.Steady;
            if (!_begun && (way.IsFar || way.KnowsTheWay))
            {
                _begun = way.KnowsTheWay || _firstAt != 0 && now - _firstAt >= LongestGuess;
                // Between the first picture and the first report nothing new is known, and the rate is lower only because that picture's packets go
                // again. The report may show a near way whose handshake alone took long. That one has all its lines from then on.
                if (_begun || _firstAt == 0) Guess(lines, each, _begun && rate >= (way.IsFar ? Plenty : Thin) ? int.MaxValue : rate, Math.Min(fps, 60), now);
            }
            else if (now >= _next && sent != null)
            {
                _next = now + 100 * MediaClock.Millisecond;
                // A game slower than the plan has more bits for each picture. Above 60 there may be fewer of them than it draws, because some wait for the
                // line or the PC is busy. That may be over soon, so a larger size comes only with enough for all that the display draws.
                double part = screen.Part, draws = Math.Min(fps, screen.Often(now)), often = Math.Min(draws, Math.Max(60, sent.Often(now)));
                int present = Math.Min(Most, lines);
                bool Fits(int n) => Math.Min(sent.Whole / each(present), Coarse) * each(n) <= KeyMost * way.Carries;
                Look(lines, each, rate, sent.Lately(now), sent.Over, often, now, part, Fits, sent.Fresh, draws);
            }
        }

        /// <summary>A picture goes out now.</summary>
        public void Went(long now) { if (_firstAt == 0) _firstAt = now; }

        /// <summary>A picture that was due waits for the line. So a screen from
        /// which nothing comes is not still.</summary>
        public void Held(long now) => _heldAt = now;

        /// <summary>Whether the next picture waits until the first one has told
        /// how much a far way carries.</summary>
        public bool WaitsForTheWay(RateControl way, long now) => _firstAt != 0 && way.Guesses && now - _firstAt < LongestGuess;

        /// <summary>Takes the most lines that a guessed rate has enough for, as
        /// long as nobody has heard what the network carries.</summary>
        /// <param name="each">What <see cref="Least"/> says for one picture of that
        /// many lines.</param>
        /// <param name="fps">Pictures a second.</param>
        public void Guess(int lines, Func<int, double> each, double rate, int fps, long now)
        {
            if (PickedLines) { Slow(lines, each, rate, true, fps); return; }
            int most = rate >= Enough(lines, each, fps) ? int.MaxValue : Array.Find(s_steps, s => s < lines && rate >= Enough(s, each, fps)) is > 0 and var fits ? fits : s_steps[^1];
            if (most != Most) { Turn(most); _guessed = true; }
            Slow(Math.Min(Most, lines), each, rate, true, fps);
        }

        /// <param name="lines">The lines without a limit from here.</param>
        /// <param name="whole">What <see cref="Least"/> says for one picture of that
        /// many lines.</param>
        /// <param name="rate">What the network carries.</param>
        /// <param name="lately">What the encoder sent.</param>
        /// <param name="over"><see cref="PictureRate.Over"/>.</param>
        /// <param name="fps">Pictures a second.</param>
        /// <param name="part">What is new in each of them, 0 to 1, as the display
        /// says.</param>
        /// <param name="fits">Whether the line has room for a key picture of that
        /// many lines.</param>
        /// <param name="costs"><see cref="PictureRate.Fresh"/>.</param>
        /// <param name="draws">Pictures a second that a larger size would get, where
        /// those are more.</param>
        public void Look(int lines, Func<int, double> whole, double rate, double lately, double over, double fps, long now, double part = 1, Func<int, bool> fits = null, double costs = 0, double draws = 0)
        {
            // A picture costs no less than what is new of it takes at the coarsest. So a cheap one shows that little is new.
            double most = costs / (Coarsest * whole(Math.Min(Most, lines)));
            if (costs > 0) _shown = Math.Min(_shown, most);
            double each(int lines) => Math.Max(part, _shown) * whole(lines);
            double since = _looked == 0 ? 0 : Math.Min((now - _looked) / (double)MediaClock.Second, 0.25), least = whole(Small);
            _looked = now;
            if (least != _least) (_least, _dearerFor) = (least, 0);
            int present = Math.Min(Most, lines);
            bool moves = lately > 0.7 * rate || now - _heldAt < HeldFor;
            if (PickedLines) { Slow(lines, each, rate, moves, fps); return; }
            // In motion the encoder sends more than it was asked for only when it has no coarser setting left. On a screen that hardly changes a
            // picture was large because it got sharper. A size begins with a key picture, and for some seconds after it the encoder is asked for
            // less. So it counts only where the pictures behind that one take more than the line carries.
            // The display may say that less is new than there is. Then the pictures cost more than that, and what they cost is what they need.
            // One that waited for the line shows several changes and costs more as well. So it takes twice as much to tell.
            double told = Enough(present, n => part * whole(n), fps), takes = Enough(present, n => Math.Min(costs, whole(n)), fps);
            double needs = Math.Max(Math.Max(told, takes), 1), missing = 1 - rate / needs;
            bool costly = takes > 2 * told, coarsest = over >= 1.15 && part * fps >= Fewest && Enough(present, _ => costs, fps) > rate;
            missing = coarsest ? ShortMost : missing > Little ? missing * missing : Math.Min(missing, 0);
            double Sum(double sum, bool its) => !moves ? 0 : its || missing < 0 ? Math.Max(0, sum + missing * since) : sum;
            (_short, _dear) = (Sum(_short, !costly), Sum(_dear, costly));
            _shortFor = _short == 0 ? 0 : costly ? _shortFor : _shortFor + since;
            bool dear = _dear > 2 * ShortMost;
            if ((dear || _short > ShortMost + StillMost * (1 - part)) && Array.Find(s_steps, s => s < present) is > 0 and var fewer)
            {
                if (_tried != 0) (_wait, _tried) = (now - _tried < TryFor ? Math.Min(2 * _wait, TryMost) : SpareMost, 0);
                // Where the network carried not half of what that takes, it goes on to the next one at once. An encoder that has no coarser setting
                // left adds the same to the sum whatever is missing. So the sum does not tell then, and the rate does.
                double carried = coarsest ? rate : (1 - Math.Sqrt(_short / _shortFor)) * needs;
                if (dear) _shown = Math.Min(1, most);
                if (coarsest)
                    (_lostAt, _dearer, _dearerFor) = (now, costs / each(present), now - _cameAt < TryFor ? Math.Clamp(2 * _dearerFor, SpareMost, TryMost)
                        : now - _cameAt < TryMost * MediaClock.Second ? _dearerFor : 0);
                Turn(dear ? Array.Find(s_steps, s => s < present && rate >= Enough(s, each, fps)) is > 0 and var covered ? covered : s_steps[^1]
                    : carried < 0.5 * Enough(fewer, each, fps) && Array.Find(s_steps, s => s < fewer) is > 0 and var fewest ? fewest : fewer);
            }
            Slow(Math.Min(Most, lines), each, rate, moves, fps);
            if (present >= lines) return;
            double has = rate / 1.1, dearer = moves && now - _lostAt < _dearerFor * MediaClock.Second ? Math.Max(1, _dearer) : 1;
            double Needs(int n) => dearer * Enough(n, each, Math.Max(fps, draws));
            int more = Math.Min(Array.FindLast(s_steps, s => s > present) is > 0 and var next ? next : lines, lines);
            double covers = has / Math.Max(Needs(more), 1);
            _spare = Math.Max(0, (moves ? Math.Min(_spare, SpareMost) : _spare) + since * (covers >= 1 ? Math.Min(covers, _guessed && has >= Needs(lines) ? Ample : 2) : !moves ? 1 : 4 * (covers - 1)));
            bool Goes(int n) => (!moves || has >= Needs(n)) && (fits == null || fits(n));
            int to = Goes(lines) ? lines : Array.Find(s_steps, s => s < lines && Goes(s));
            if (to <= present) return;
            bool enough = has >= Needs(to);
            if (_spare <= (enough ? SpareMost : _wait)) return;
            if (!enough) _tried = now;
            _cameAt = now;
            Turn(to == lines ? int.MaxValue : to);
        }

        /// <summary>How many pictures a second a small one may have. Each gets half
        /// as much again as it needs down to thirty a second, then just that, and
        /// below it there are fewer of them. What costs less than it might gets
        /// them back bit by bit.</summary>
        private void Slow(int present, Func<int, double> each, double rate, bool moves, double fps)
        {
            if (present > Small && !PickedLines) { _often = double.PositiveInfinity; return; }
            double carries = rate / each(present), aim = Math.Max(Math.Max(Math.Min(Smooth, carries), carries / 1.5), Fewest);
            if (moves) _often = Math.Min(aim, double.IsInfinity(_often) ? aim : 1.1 * _often);
            else if (!double.IsInfinity(_often)) _often = 1.1 * _often < fps ? 1.1 * _often : double.PositiveInfinity;
        }

        private void Turn(int most) => (Most, _short, _shortFor, _dear, _spare, _guessed) = (most, 0, 0, 0, 0, false);
    }
}
