using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>Opens an encoder.</summary>
    /// <param name="gpu">The encoder's own share of the device. It goes with the
    /// encoder, also when this fails.</param>
    /// <param name="processor">Windows' own encoder, which works on the
    /// processor, in place of the graphics card's.</param>
    /// <exception cref="NotSupportedException">The card has none for that
    /// codec.</exception>
    internal delegate IPictureEncoder EncoderMaker(StreamGpu gpu, EncoderPlan plan, int rate, bool processor, EncodedPicture output);

    /// <summary>
    /// One viewer of one display: an encoder of its own, at its own size and
    /// pace. What the network and the user say goes in as flags. The display's
    /// thread (<see cref="DisplayStream"/>) reads them and does the work.
    ///
    /// <para>The picture is HEVC where the graphics card encodes that and the
    /// viewer decodes it. Else it is H.264, from the card, or from the
    /// processor where the card has no encoder or its own keeps failing. A
    /// viewer that decodes HEVC alone gets that or nothing. A change from one to
    /// another is a new encoder, whose first picture is a key frame.</para>
    /// </summary>
    internal sealed class StreamViewer
    {
        /// <summary>That much trouble within a minute, and the viewer does
        /// without HEVC, then without the card's encoders, and then without a
        /// picture. HEVC that opens and fails so often is not tried
        /// again.</summary>
        private const int MostTroubles = 3;
        private const long TroubleLife = 60 * MediaClock.Second;

        /// <summary>What the viewer left on the card is tried again after that
        /// long, and each time it is left again after twice as long.</summary>
        internal const long FirstAway = 60 * MediaClock.Second;

        /// <summary>The card counts an encoder until it has closed. A viewer
        /// waits for the end of its own that long at most, since NVIDIA's takes
        /// five seconds now and then.</summary>
        internal const long LongestClosing = MediaClock.Second;

        /// <summary>A key frame that is asked for comes at once or with one of
        /// the next pictures. A viewer that waits for one shows nothing
        /// new.</summary>
        private const int LatestWhole = 3;

        /// <summary>One encoder and what belongs to it alone. An encoder that
        /// has been replaced may still hand over a picture.</summary>
        private sealed class Encoding
        {
            /// <summary>The device it was opened for.</summary>
            public StreamGpu On;
            public bool OnProcessor;
            public EncoderPlan Wanted;
            public PictureCodec Codec => Wanted.Codec;
            public IPictureEncoder Encoder;
            /// <summary>Another one of this viewer's was still closing on the
            /// card when it was to be opened there.</summary>
            public bool Beside;
            /// <summary>Why it did not open, or null.</summary>
            public Exception Refused;
            /// <summary>The picture at the viewer's size, before it becomes
            /// NV12 or P010.</summary>
            public nint Picture;
            /// <summary>What an HDR stream says of the display's light
            /// (<see cref="DisplayPictures.Light"/>).</summary>
            public volatile byte[] Light;
            public readonly PictureRate Rate = new();
            /// <summary>For the last pictures the moment each one shows, and
            /// its share of the rate in bits.</summary>
            public readonly (long Time, double Share, bool Fresh)[] Given = new (long, double, bool)[64];
            public long Number, LastGiven;
            /// <summary>The picture that has to be a key frame and has not come
            /// out yet, or 0.</summary>
            public long WholeAsked;
            /// <summary>It does not do what it is asked.</summary>
            public volatile string Fault;
        }

        /// <summary>What this viewer does without on one graphics card: its
        /// encoders, HEVC, HEVC's large pictures, its 10 bits for HDR, or more than
        /// 120 pictures a second. An encoder that hangs the card costs the device,
        /// and the next device is of the same card. So it goes by the
        /// card.</summary>
        private sealed class Left
        {
            /// <summary>The card's <see cref="StreamGpu.Luid"/>.</summary>
            private long? _card;
            private long _away;
            private int _failed;

            /// <summary>Then it is tried again.</summary>
            public long Until;

            public bool On(StreamGpu gpu, long now) => _card == gpu.Luid && now < Until;

            /// <param name="forGood">There is nothing to try again.</param>
            public void Leave(StreamGpu gpu, bool forGood, long now)
            {
                (_away, _failed) = _card == gpu.Luid ? (_away * 2, _failed) : (FirstAway, 0);
                (_card, Until) = (gpu.Luid, forGood ? long.MaxValue : now + _away);
            }

            /// <summary>It opened and failed at its work. A card that was busy for
            /// half a second does that too, so it gets two more
            /// tries.</summary>
            public void Fail(StreamGpu gpu, long now)
            {
                Leave(gpu, _card == gpu.Luid && _failed + 1 >= MostTroubles, now);
                _failed++;
            }

            /// <summary>It was no reason to do without. The next time counts as
            /// the first.</summary>
            public void Forget() => _card = null;
        }

        private readonly MediaSender _sender;
        private readonly string _profile;
        private readonly EncoderMaker _open;
        private readonly PicturePace _pace = new();
        private readonly PictureLines _lines = new();
        private readonly Queue<long> _troubles = new();
        private readonly Left _cardLeft = new(), _hevcLeft = new(), _largeLeft = new(), _quickLeft = new(), _hdrLeft = new();
        /// <summary>The card refused even the least. It is asked for everything
        /// once more, because it may only have been full.</summary>
        private bool _again;
        /// <summary>The card's encoders that this viewer let go of and that have
        /// not closed yet. After a refusal it waits for them until that
        /// moment.</summary>
        private readonly List<IPictureEncoder> _closing = new();
        private long _closeBy;
        /// <summary>Held while a picture goes to the sender. So an encoder or a
        /// viewer that is over has sent its last one whole before another one's
        /// first.</summary>
        private readonly object _sending = new();
        private volatile Encoding _encoding;
        private volatile StreamWish _wish;
        private volatile bool _connected, _resting, _ended;
        private int _wantsWhole, _wishes;
        private Task<Encoding> _opening;
        private long _openAt, _lastTime;
        private int _mostRate;

        /// <param name="profile">The first four digits of the H.264 profile the
        /// viewer takes.</param>
        /// <param name="open">Test seam: what opens its encoders.</param>
        public StreamViewer(MediaSender sender, string profile, StreamWish wish, EncoderMaker open = null)
        {
            (_sender, _profile, _open) = (sender, profile, open ?? Open);
            Wish = wish;
        }

        private static IPictureEncoder Open(StreamGpu gpu, EncoderPlan plan, int rate, bool processor, EncodedPicture output)
            => processor ? new SoftwareEncoder(gpu, plan, rate, output) : new HardwareEncoder(gpu, plan, rate, output);

        // ─────────────────────────────────────────────
        //  From any thread
        // ─────────────────────────────────────────────

        /// <summary>Wakes the display's thread.</summary>
        public Action Wake;

        /// <summary>This viewer gets no picture, and why. Called on the
        /// display's thread.</summary>
        public Action<RemotePlayEnd> Failed;

        /// <summary>The PC's displays may be others now. Called on the
        /// display's thread.</summary>
        public Action DisplaysChanged;

        /// <summary>Whether Windows keeps the desktop to itself. The last
        /// picture stays with the viewer meanwhile. Called at every turn of the
        /// display's thread.</summary>
        public Action<bool> Held;

        public StreamWish Wish
        {
            get => _wish;
            set
            {
                _wish = value;
                // The pointer may have another size on a screen that stands still.
                Interlocked.Increment(ref _wishes);
                Wake?.Invoke();
            }
        }

        /// <summary>Pictures may leave now.</summary>
        public void Connected() { _connected = true; Wake?.Invoke(); }

        /// <summary>The viewer lost something.</summary>
        public void WantWhole() { Volatile.Write(ref _wantsWhole, 1); Wake?.Invoke(); }

        /// <summary>Whether nobody looks at the viewer's page now. It starts
        /// again with a key frame.</summary>
        public bool Resting
        {
            get => _resting;
            set
            {
                if (_resting && !value) Volatile.Write(ref _wantsWhole, 1);
                _resting = value;
                Wake?.Invoke();
            }
        }

        public bool Ended => _ended;

        /// <summary>No picture of this viewer's leaves any more.</summary>
        public void End()
        {
            lock (_sending) _ended = true;
            Wake?.Invoke();
        }

        // ─────────────────────────────────────────────
        //  On the display's thread
        // ─────────────────────────────────────────────

        /// <summary>It waits for its encoder or its connection.</summary>
        public bool Starting => _opening != null || !_connected;

        /// <summary>The most pictures a second it gets now.</summary>
        public int Fps => _encoding?.Encoder.Plan.Fps ?? 0;

        /// <summary>No picture may leave before that moment.</summary>
        public long Due => _pace.Due;

        /// <summary>The moment from which it needs a picture, or
        /// long.MaxValue.</summary>
        /// <param name="change">Counts the display's changes.</param>
        public long Need(long change)
            => _encoding == null || !_connected ? long.MaxValue : _pace.Need(change + Volatile.Read(ref _wishes), Volatile.Read(ref _wantsWhole) != 0);

        /// <summary>Gives the viewer the display's picture if it needs one
        /// now.</summary>
        public void Serve(DisplayPictures pictures, long change)
        {
            long now = MediaClock.Now, looks = change + Volatile.Read(ref _wishes);
            Prepare(pictures, now);
            var e = _encoding;
            if (e == null || now < Need(change)) return;
            int fps = e.Encoder.Plan.Fps;
            double often = _lines.Often(fps);
            // A picture that would only stand behind the last one is not made. The next one has more to show.
            long waits = (long)(_sender.Waiting * MediaClock.Second) - MediaClock.Second / fps;
            if (_lines.WaitsForTheWay(_sender.Rate, now)) waits = Math.Max(waits, MediaClock.Millisecond);
            nint surface = waits > 0 ? 0 : e.Encoder.Next(now);
            if (waits > 0) _lines.Held(now);
            if (surface == 0)
            {
                _pace.Wait(waits, now);
                return;
            }

            _lines.Went(now);
            _sender.Rate.PictureTime = 1000 / often;
            bool fresh = _pace.IsNew(looks);
            int rate = e.Rate.Ask(fresh ? _sender.Rate.Target : _sender.Rate.TargetOnce, fps, e.Number == 0 ? 0 : now - e.LastGiven, fresh ? often : Math.Min(often, PicturePace.Saving));
            rate = (int)Math.Min(rate, 8.0 * e.Encoder.Plan.MostPicture * fps);
            e.Encoder.SetRate(rate);
            var (width, height, hdr) = (e.Encoder.Plan.Width, e.Encoder.Plan.Height, e.Encoder.Plan.Hdr);
            pictures.Paint(e.Picture, width, height, _wish.Pointer, hdr);
            if (hdr) pictures.Work.ToP010(e.Picture, surface, width, height);
            else pictures.Work.ToNv12(e.Picture, surface, width, height);
            pictures.Gpu.Flush();
            if (hdr)
            {
                // The light goes out ahead of a whole picture alone, and another display of the same size and rate keeps the encoder.
                if (e.Light is { } former && !former.AsSpan().SequenceEqual(pictures.Light)) Volatile.Write(ref _wantsWhole, 1);
                e.Light = pictures.Light;
            }

            long number = e.Number + 1;
            bool whole = Interlocked.Exchange(ref _wantsWhole, 0) != 0;
            // The moment the change was on the PC's screen. A repeat, and a picture that has stood there for longer, count from now.
            // So does this viewer's first one. The device may have watched another display until now, and seen a newer change there.
            long time = _lastTime != 0 && pictures.Time > now - PicturePace.Quiet ? pictures.Time : now;
            _lastTime = Math.Max(time, _lastTime + MediaClock.Millisecond);
            e.Given[number % e.Given.Length] = (_lastTime, rate / (double)fps, fresh);
            if (whole && number > 1 && e.WholeAsked == 0) Volatile.Write(ref e.WholeAsked, number);
            e.Encoder.Submit(number, whole && number > 1, fresh, now);
            (e.Number, e.LastGiven) = (number, now);
            _pace.Went(number, looks, whole, often, width * height, now);
        }

        /// <summary>Sees to it that there is an encoder of the right codec and
        /// size on the right device. Opening one takes 50 to 150 ms, so another
        /// thread does it, and the present one goes on meanwhile.</summary>
        private void Prepare(DisplayPictures pictures, long now)
        {
            if (_closing.Count > 0)
            {
                _closing.RemoveAll(static e => e.Gone);
                if (_closing.Count == 0 && _openAt == _closeBy) _openAt = 0; // that wait was for their end alone
            }
            if (_encoding is { } former && former.On != pictures.Gpu)
            {
                Let(pictures);
                // One hang counts once. An encoder that was being opened meanwhile is the likelier cause, and Take counts that one.
                if (_opening == null) CountHang(former, pictures, now);
            }
            if (_opening is { IsCompleted: true } done)
            {
                _opening = null;
                Take(done.Result, pictures, now);
            }
            if ((_encoding?.Encoder.Fault ?? _encoding?.Fault) is { } fault) Broke(fault, _encoding.Wanted, false, pictures, now);
            if (_opening != null || now < _openAt) return;
            var wish = _wish;
            // The processor's encoder makes H.264 alone.
            bool processor = wish.H264 != null && _cardLeft.On(pictures.Gpu, now);
            if (Plan(pictures, wish, processor, now) is not { } wanted)
            {
                Fail();
                return;
            }
            if (_encoding is { } e && e.OnProcessor == processor && e.Encoder.Plan == wanted) return;

            var made = new Encoding { On = pictures.Gpu, OnProcessor = processor, Wanted = wanted, Beside = !processor && _closing.Count > 0 };
            if (wanted.Hdr) PictureWork.PrepareToSendHdr();
            var share = pictures.Gpu.Share();
            int rate = _sender.Rate.Target;
            _opening = Task.Run(() =>
            {
                try { made.Encoder = _open(share, wanted, rate, processor, (bytes, number) => CameOut(made, bytes, number)); }
                catch (Exception e) { made.Refused = e; }
                return made;
            });
        }

        /// <summary>Goes on with an encoder that was opened, or without one that
        /// was not.</summary>
        private void Take(Encoding made, DisplayPictures pictures, long now)
        {
            if (made.On != pictures.Gpu)
            {
                // The display has another device by now. This says nothing about that one, unless it is of the same card and the former one hung.
                if (made.Encoder != null) Close(made);
                CountHang(made, pictures, now);
                return;
            }
            if (made.Refused == null)
            {
                Let(pictures);
                _encoding = made; // before its picture, so that it is let go of when the card has no room for that
                _again = false;
                var plan = made.Encoder.Plan;
                made.Picture = pictures.Gpu.Texture(plan.Width, plan.Height, plan.Hdr ? FORMAT_R16G16B16A16_FLOAT : FORMAT_B8G8R8A8_UNORM, StreamGpu.ShaderDraws | StreamGpu.ShaderReads);
                // It starts with a whole picture, also of a screen that stands still.
                Volatile.Write(ref _wantsWhole, 1);
                return;
            }
            SdlDiagLog.WriteLine("REMOTE PLAY encoder: " + made.Refused.Message);
            bool none = made.Refused is NotSupportedException, hevc = made.Codec == PictureCodec.Hevc;
            // The card may only have been full, with one of this viewer's still closing. It is asked again when that has closed, and the present encoder goes on until then.
            if (made.Beside && !none && (_closing.Count == 0 || now < _closeBy))
            {
                _openAt = _closing.Count == 0 ? now : _closeBy;
                return;
            }
            // What not every card's encoder takes may be why it refused, and the same without it gets its try at once. When that is refused too, it was something else.
            bool Without(Left left, bool had)
            {
                if (!had)
                {
                    if (!_again) left.Forget();
                    return false;
                }
                if (made.Beside) return false;
                left.Leave(pictures.Gpu, false, now);
                return !_again; // the second time it goes without all of them, since the viewer waits for each try
            }
            // An older card's encoder for HEVC has no 10 bits, or ends at a smaller picture. Some of either codec refuse more than 120 pictures a second.
            if (hevc && !none && Without(_hdrLeft, made.Wanted.Hdr)) return;
            if (!made.OnProcessor && !none && Without(_quickLeft, made.Wanted.Fps > QualityLimits.SureFps)) return;
            if (hevc && !none && Without(_largeLeft, PictureSize.MayBeRefused(made.Wanted))) return;
            // An encoder that shows the picture without what was tried is not given up for another try.
            bool goesOn = hevc ? _wish.H264 != null && _encoding is { Codec: PictureCodec.H264 } : _encoding is { OnProcessor: true };
            if (!made.OnProcessor && (none || goesOn)) Leave(made.Codec, pictures.Gpu, none, now);
            else
            {
                _again = true;
                Trouble(pictures, now, made.Codec, refused: true);
            }
        }

        /// <summary>What the viewer's encoder has to be now, or null when it
        /// decodes nothing that this PC encodes.</summary>
        private EncoderPlan Plan(DisplayPictures pictures, StreamWish wish, bool processor, long now)
        {
            if ((!processor && wish.Hevc is { } hevc && !_hevcLeft.On(pictures.Gpu, now) ? hevc : wish.H264) is not { } codec) return null;
            if (codec.Codec == PictureCodec.Hevc && _largeLeft.On(pictures.Gpu, now)) codec = PictureSize.Sure(codec);
            var limits = processor ? QualityLimits.OnProcessor(wish.Quality, wish.Picked.Fps > 0) : QualityLimits.Of(wish.Quality);
            int shown = Math.Min(limits.Fps, wish.Fps);
            if (codec.Rate > 0) shown = Math.Min(shown, Math.Max(codec.Rate, 30));
            int fps = pictures.Rate > 0 ? Math.Min(shown, pictures.Rate) : shown;
            if (_quickLeft.On(pictures.Gpu, now)) fps = Math.Min(fps, QualityLimits.SureFps);
            (int Width, int Height) Size(int lines) => PictureSize.Fit(pictures.Width, pictures.Height, wish, Math.Min(limits.Lines, lines), codec);
            var full = Size(int.MaxValue);
            // Where the display draws fewer pictures than the viewer shows, each of them has more bits, up to the quality's own rate.
            int most = wish.Picked.Bits > 0 ? wish.Picked.Bits
                : Math.Max(limits.RateOf(full, fps), Math.Min(limits.Rate, limits.RateOf(full, Math.Min(shown, QualityLimits.SureFps))));
            if (codec.Bits > 0) most = Math.Min(most, Math.Max(codec.Bits, 1_000_000));
            if (most != _mostRate) _sender.Rate.SetMost(_mostRate = most);
            double Each(int lines) => PictureLines.Least(Size(lines), 1, codec.Codec);
            (_lines.PickedLines, _lines.PickedOften) = (wish.Picked.Lines > 0, wish.Picked.Fps > 0);
            _lines.Follow(_sender.Rate, Math.Min(full.Width, full.Height), Each, fps, _encoding?.Rate, pictures.Motion, now);
            var (width, height) = _lines.PickedLines ? full : Size(_lines.Most);
            var plan = new EncoderPlan(width, height, fps, most, _profile, codec.Codec)
            {
                Hdr = codec is { Codec: PictureCodec.Hevc, Hdr: true } && pictures.Hdr && HardwareEncoder.Takes10Bits(pictures.Gpu.Card) && !_hdrLeft.On(pictures.Gpu, now),
            };
            // Another number makes another encoder, so it stands there only where it counts.
            int largest = _sender.MostPicture;
            return HardwareEncoder.Buffer(plan) > largest ? plan with { MostPicture = largest } : plan;
        }

        /// <summary>An encoder was on a device that has ended, or was being opened
        /// there. When the device's own work hung the card, and the display is still
        /// on that card, the encoder has failed.</summary>
        private void CountHang(Encoding e, DisplayPictures pictures, long now)
        {
            if (!e.OnProcessor && e.On.Hung && e.On.Luid == pictures.Gpu.Luid) Broke(e.Wanted.Format + " hung the graphics card", e.Wanted, true, pictures, now);
        }

        /// <summary>An encoder failed at its work. Under a plan of more than 120
        /// pictures a second that is the likeliest reason, and the same codec goes
        /// on at 120. Else HDR goes on in 8 bits. Else a viewer that also takes
        /// H.264 goes on without HEVC at once. After a hang it does without all of
        /// them, since a game may not live through a second one.</summary>
        private void Broke(string why, EncoderPlan plan, bool hung, DisplayPictures pictures, long now)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY encoder: " + why);
            bool quick = plan.Fps > QualityLimits.SureFps, hdr = plan.Hdr && (!quick || hung);
            if (quick) _quickLeft.Fail(pictures.Gpu, now);
            if (hdr) _hdrLeft.Fail(pictures.Gpu, now);
            if ((quick || hdr) && !hung)
            {
                Let(pictures);
                _openAt = now;
            }
            else if (plan.Codec == PictureCodec.Hevc && _wish.H264 != null)
            {
                Let(pictures);
                _hevcLeft.Fail(pictures.Gpu, now);
                _openAt = now; // also when the next one for HEVC was to wait
                _troubles.Clear(); // they were HEVC's
            }
            else Trouble(pictures, now, plan.Codec, refused: false);
        }

        /// <summary>An encoder failed or did not open. The card lets a program
        /// have so many of them, and the viewer's own may be the one too many, so
        /// it goes too. After a refusal the next one waits until the card counts
        /// the former one no longer (<see cref="LongestClosing"/>). Else it waits a
        /// moment, since a card that is busy fails at the next one too.</summary>
        private void Trouble(DisplayPictures pictures, long now, PictureCodec codec, bool refused)
        {
            Let(pictures);
            _troubles.Enqueue(now);
            while (now - _troubles.Peek() > TroubleLife) _troubles.Dequeue();
            _openAt = now + _troubles.Count * 100 * MediaClock.Millisecond;
            if (refused && _closing.Count > 0) _openAt = Math.Max(_openAt, _closeBy);
            if (_troubles.Count < MostTroubles) return;
            if (_wish.H264 != null && !LeftFor(codec).On(pictures.Gpu, now))
            {
                Leave(codec, pictures.Gpu, false, now);
                if (refused) _quickLeft.Forget(); // the next one may take it
            }
            else Fail();
        }

        /// <summary>This PC has no picture for the viewer.</summary>
        private void Fail()
        {
            End();
            Failed?.Invoke(RemotePlayEnd.Failed);
        }

        /// <summary>What the viewer does without when the card has no encoder for
        /// that codec: HEVC, or all of the card's encoders.</summary>
        private Left LeftFor(PictureCodec codec) => codec == PictureCodec.Hevc ? _hevcLeft : _cardLeft;

        /// <summary>The viewer goes on without HEVC, or with the processor's
        /// encoder. The card is tried again later, because it may only have been
        /// full.</summary>
        /// <param name="none">It has no encoder for that codec, so there is
        /// nothing to try again.</param>
        private void Leave(PictureCodec codec, StreamGpu gpu, bool none, long now)
        {
            LeftFor(codec).Leave(gpu, none, now);
            _openAt = now;
            _again = false;
            _troubles.Clear();
        }

        /// <summary>Lets go of its encoder.</summary>
        public void Let(DisplayPictures pictures)
        {
            if (_encoding is not { } e) return;
            lock (_sending) _encoding = null;
            pictures?.Work?.Forget();
            Release(ref e.Picture);
            Close(e);
        }

        /// <summary>Closes an encoder, and keeps one of the card's in mind until
        /// that is over.</summary>
        private void Close(Encoding e)
        {
            e.Encoder.Dispose();
            if (e.OnProcessor) return;
            _closing.Add(e.Encoder);
            _closeBy = MediaClock.Now + LongestClosing;
        }

        /// <summary>The same, and of one that is still being opened. For a viewer
        /// that has ended, and for one whose page nobody sees: a card has only so
        /// many encoders, and a phone can lie in the dark for hours.</summary>
        public void LetAll(DisplayPictures pictures)
        {
            Let(pictures);
            _opening?.ContinueWith(t => t.Result.Encoder?.Dispose());
            _opening = null;
        }

        // ─────────────────────────────────────────────
        //  On the encoder's thread
        // ─────────────────────────────────────────────

        private void CameOut(Encoding from, ReadOnlySpan<byte> bytes, long number)
        {
            lock (_sending)
            {
                if (from != _encoding || _ended) return;
                var (time, share, fresh) = from.Given[number % from.Given.Length];
                bool hevc = from.Codec == PictureCodec.Hevc, whole = hevc ? HevcHeaders.StartWith(bytes) : H264Headers.StartWith(bytes);
                if (whole) bytes = hevc ? HevcHeaders.Complete(bytes, from.Wanted.Hdr ? from.Light : null) : H264Headers.Complete(bytes);
                if (Volatile.Read(ref from.WholeAsked) is > 0 and var asked && number >= asked)
                {
                    if (whole) Volatile.Write(ref from.WholeAsked, 0);
                    else if (number - asked >= LatestWhole) from.Fault = "it makes no key frame";
                }
                _sender.SendVideo(bytes, time, from.Codec, !fresh && !whole);
                from.Rate.CameOut(bytes.Length * 8, share, MediaClock.Now, whole, fresh);
                _pace.CameOut(number, bytes.Length * 8, share);
            }
        }
    }
}
