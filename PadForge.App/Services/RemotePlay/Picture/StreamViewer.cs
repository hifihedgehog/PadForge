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
    /// <exception cref="NotSupportedException">The card has none.</exception>
    internal delegate IPictureEncoder EncoderMaker(StreamGpu gpu, EncoderPlan plan, int rate, bool processor, EncodedPicture output);

    /// <summary>
    /// One viewer of one display: an encoder of its own, at its own size and
    /// pace. What the network and the user say goes in as flags. The display's
    /// thread (<see cref="DisplayStream"/>) reads them and does the work.
    /// </summary>
    internal sealed class StreamViewer
    {
        /// <summary>That much trouble within a minute, and the card's encoder
        /// is left for the processor's, or the viewer gets no picture.</summary>
        private const int MostTroubles = 3;
        private const long TroubleLife = 60 * MediaClock.Second;

        /// <summary>The card's encoder is tried again that long after the viewer
        /// left it, and each time it is left again after twice as long.</summary>
        internal const long FirstAway = 60 * MediaClock.Second;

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
            public IPictureEncoder Encoder;
            /// <summary>Why it did not open, or null.</summary>
            public Exception Refused;
            /// <summary>The picture at the viewer's size, before it becomes
            /// NV12.</summary>
            public nint Picture;
            public readonly PictureRate Rate = new();
            /// <summary>For the last pictures the moment each one shows, and
            /// its share of the rate in bits.</summary>
            public readonly (long Time, double Share)[] Given = new (long, double)[64];
            public long Number, LastGiven;
            /// <summary>The picture that has to be a key frame and has not come
            /// out yet, or 0.</summary>
            public long WholeAsked;
            /// <summary>It does not do what it is asked.</summary>
            public volatile string Fault;
        }

        private readonly MediaSender _sender;
        private readonly string _profile;
        private readonly EncoderMaker _open;
        private readonly PicturePace _pace = new();
        private readonly PictureLines _lines = new();
        private readonly Queue<long> _troubles = new();
        private volatile Encoding _encoding;
        private volatile StreamWish _wish;
        private volatile bool _connected, _resting, _ended;
        private int _wantsWhole, _wishes;
        private Task<Encoding> _opening;
        private long _openAt, _lastTime, _nextLines;
        private int _mostRate;
        /// <summary>The device whose card this viewer has left for the
        /// processor, for how long, and when it tries the card again.</summary>
        private StreamGpu _left;
        private long _away, _tryAt;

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
        public void End() { _ended = true; Wake?.Invoke(); }

        // ─────────────────────────────────────────────
        //  On the display's thread
        // ─────────────────────────────────────────────

        /// <summary>It waits for its encoder or its connection.</summary>
        public bool Starting => _opening != null || !_connected;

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
            // A picture that would only stand behind the last one is not made. The next one has more to show.
            long waits = (long)(_sender.Waiting * MediaClock.Second) - MediaClock.Second / fps;
            nint surface = waits > 0 ? 0 : e.Encoder.Next(now);
            if (surface == 0)
            {
                _pace.Wait(now + Math.Max(waits, MediaClock.Millisecond));
                return;
            }

            int rate = e.Rate.Ask(_sender.Rate.Target, fps, e.Number == 0 ? 0 : now - e.LastGiven);
            e.Encoder.SetRate(rate);
            var (width, height) = (e.Encoder.Plan.Width, e.Encoder.Plan.Height);
            pictures.Paint(e.Picture, width, height, _wish.Pointer);
            pictures.Work.ToNv12(e.Picture, surface, width, height);
            pictures.Gpu.Flush();

            long number = e.Number + 1;
            bool whole = Interlocked.Exchange(ref _wantsWhole, 0) != 0;
            // The moment the change was on the PC's screen. A repeat, and a picture that has stood there for longer, count from now.
            // So does this viewer's first one. The device may have watched another display until now, and seen a newer change there.
            long time = _lastTime != 0 && pictures.Time > now - PicturePace.Quiet ? pictures.Time : now;
            _lastTime = Math.Max(time, _lastTime + MediaClock.Millisecond);
            e.Given[number % e.Given.Length] = (_lastTime, rate / (double)fps);
            if (whole && number > 1 && e.WholeAsked == 0) Volatile.Write(ref e.WholeAsked, number);
            e.Encoder.Submit(number, whole && number > 1, _pace.IsNew(looks), now);
            (e.Number, e.LastGiven) = (number, now);
            _pace.Went(number, looks, whole, fps, now);
        }

        /// <summary>Sees to it that there is an encoder of the right size on
        /// the right device. Opening one takes 50 to 150 ms, so another thread
        /// does it, and the present one goes on meanwhile.</summary>
        private void Prepare(DisplayPictures pictures, long now)
        {
            if (_encoding is { } former && former.On != pictures.Gpu) Let(pictures);
            if (_opening is { IsCompleted: true } done)
            {
                _opening = null;
                Take(done.Result, pictures, now);
            }
            if ((_encoding?.Encoder.Fault ?? _encoding?.Fault) is { } fault) Trouble(fault, pictures, now);
            if (_opening != null || now < _openAt) return;
            bool processor = OnProcessor(pictures.Gpu, now);
            var wanted = Plan(pictures, processor, now);
            if (_encoding is { } e && e.OnProcessor == processor && e.Encoder.Plan == wanted) return;

            var made = new Encoding { On = pictures.Gpu, OnProcessor = processor };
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
            // The display has another device by now, and this says nothing about that one.
            if (made.On != pictures.Gpu) made.Encoder?.Dispose();
            else if (made.Refused == null)
            {
                Let(pictures);
                _encoding = made; // before its picture, so that it is let go of when the card has no room for that
                var plan = made.Encoder.Plan;
                made.Picture = pictures.Gpu.Texture(plan.Width, plan.Height, FORMAT_B8G8R8A8_UNORM, StreamGpu.ShaderDraws | StreamGpu.ShaderReads);
                // It starts with a whole picture, also of a screen that stands still.
                Volatile.Write(ref _wantsWhole, 1);
            }
            else if (!made.OnProcessor && (made.Refused is NotSupportedException || _encoding is { OnProcessor: true }))
            {
                SdlDiagLog.WriteLine("REMOTE PLAY encoder: " + made.Refused.Message);
                LeaveCard(pictures.Gpu, made.Refused is NotSupportedException, now);
            }
            else Trouble(made.Refused.Message, pictures, now);
        }

        private bool OnProcessor(StreamGpu gpu, long now) => _left == gpu && now < _tryAt;

        private EncoderPlan Plan(DisplayPictures pictures, bool processor, long now)
        {
            var wish = _wish;
            var limits = processor ? QualityLimits.OnProcessor(wish.Quality) : QualityLimits.Of(wish.Quality);
            int fps = Math.Min(limits.Fps, wish.Fps);
            (int Width, int Height) Size(int lines) => PictureSize.Fit(pictures.Width, pictures.Height, wish, Math.Min(limits.Lines, lines));
            var full = Size(int.MaxValue);
            int most = limits.RateOf(full, fps);
            if (most != _mostRate) _sender.Rate.SetMost(_mostRate = most);
            if (now >= _nextLines && _encoding is { } e)
            {
                _nextLines = now + 100 * MediaClock.Millisecond;
                // A game slower than the plan has more bits for each picture. Under 60 the network may be what holds them up.
                int often = Math.Min(fps, Math.Max(60, (int)e.Rate.Often(now)));
                _lines.Look(Math.Min(full.Width, full.Height), lines => PictureLines.Least(Size(lines), often), _sender.Rate.Target, e.Rate.Lately(now), e.Rate.Over, now);
            }
            var (width, height) = Size(_lines.Most);
            return new EncoderPlan(width, height, fps, most, _profile);
        }

        /// <summary>An encoder failed or did not open. The card lets a program
        /// have so many of them, and the viewer's own may be the one too many, so
        /// it goes too.</summary>
        private void Trouble(string what, DisplayPictures pictures, long now)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY encoder: " + what);
            Let(pictures);
            _troubles.Enqueue(now);
            while (now - _troubles.Peek() > TroubleLife) _troubles.Dequeue();
            _openAt = now + _troubles.Count * 100 * MediaClock.Millisecond;
            if (_troubles.Count < MostTroubles) return;
            if (!OnProcessor(pictures.Gpu, now))
            {
                LeaveCard(pictures.Gpu, false, now);
                return;
            }
            End();
            Failed?.Invoke(RemotePlayEnd.Failed);
        }

        /// <summary>The processor encodes for this viewer from now on. The card
        /// is tried again later, because it may only have been full.</summary>
        /// <param name="none">It has no encoder, so there is nothing to try
        /// again.</param>
        private void LeaveCard(StreamGpu gpu, bool none, long now)
        {
            _away = _left == gpu ? _away * 2 : FirstAway;
            (_left, _tryAt, _openAt) = (gpu, none ? long.MaxValue : now + _away, now);
            _troubles.Clear();
        }

        /// <summary>Lets go of its encoder.</summary>
        public void Let(DisplayPictures pictures)
        {
            if (_encoding is not { } e) return;
            _encoding = null;
            pictures?.Work?.Forget();
            Release(ref e.Picture);
            e.Encoder.Dispose();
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
            if (from != _encoding || _ended) return;
            var (time, share) = from.Given[number % from.Given.Length];
            bool whole = H264Headers.StartWith(bytes);
            if (whole) bytes = H264Headers.Complete(bytes);
            if (Volatile.Read(ref from.WholeAsked) is > 0 and var asked && number >= asked)
            {
                if (whole) Volatile.Write(ref from.WholeAsked, 0);
                else if (number - asked >= LatestWhole) from.Fault = "it makes no key frame";
            }
            _sender.SendVideo(bytes, time);
            from.Rate.CameOut(bytes.Length * 8, share, MediaClock.Now);
            _pace.CameOut(number, bytes.Length * 8, share);
        }
    }
}
