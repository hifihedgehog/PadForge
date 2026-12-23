using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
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
            public IPictureEncoder Encoder;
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
        private readonly PicturePace _pace = new();
        private readonly PictureLines _lines = new();
        private readonly Queue<long> _troubles = new();
        private volatile Encoding _encoding;
        private volatile StreamWish _wish;
        private volatile bool _connected, _resting, _ended;
        private int _wantsWhole, _wishes;
        private Task<Encoding> _opening;
        private long _openAt, _lastTime, _nextLines;
        /// <summary>The device whose card has no encoder for this viewer, so
        /// the processor encodes.</summary>
        private StreamGpu _without;

        /// <param name="profile">The first four digits of the H.264 profile the
        /// viewer takes.</param>
        public StreamViewer(MediaSender sender, string profile, StreamWish wish)
        {
            (_sender, _profile) = (sender, profile);
            Wish = wish;
        }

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
                _sender.Rate.SetMost(QualityLimits.Of(value.Quality).Rate);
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
            if (e == null || e.On != pictures.Gpu || now < Need(change)) return;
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
            bool whole = Interlocked.Exchange(ref _wantsWhole, 0) != 0 || number == 1;
            // The moment the change was on the PC's screen. A repeat, and a picture that has stood there for longer, count from now.
            long time = pictures.Time > now - PicturePace.Quiet ? pictures.Time : now;
            _lastTime = Math.Max(time, _lastTime + MediaClock.Millisecond);
            e.Given[number % e.Given.Length] = (_lastTime, rate / (double)fps);
            if (whole && number > 1 && e.WholeAsked == 0) Volatile.Write(ref e.WholeAsked, number);
            if (!e.Encoder.Submit(number, whole && number > 1, _pace.IsNew(looks), now))
            {
                if (whole) Volatile.Write(ref _wantsWhole, 1);
                _pace.Wait(now + MediaClock.Millisecond);
                return;
            }
            (e.Number, e.LastGiven) = (number, now);
            _pace.Went(number, looks, whole, fps, now);
        }

        /// <summary>Sees to it that there is an encoder of the right size on
        /// the right device. Opening one takes 50 to 150 ms, so another thread
        /// does it, and the present one goes on meanwhile.</summary>
        private void Prepare(DisplayPictures pictures, long now)
        {
            if (_opening is { IsCompleted: true } done)
            {
                _opening = null;
                if (!done.IsCompletedSuccessfully)
                {
                    // The card lets a program have so many encoders. This viewer's own may be the one too many. Without
                    // one of its own the card has none for it.
                    bool own = _encoding != null;
                    Let(pictures);
                    Trouble(done.Exception.InnerException.Message, pictures.Gpu, !own, now);
                }
                else if (done.Result.On != pictures.Gpu) done.Result.Encoder.Dispose();
                else
                {
                    Let(pictures);
                    var plan = done.Result.Encoder.Plan;
                    done.Result.Picture = pictures.Gpu.Texture(plan.Width, plan.Height, FORMAT_B8G8R8A8_UNORM, StreamGpu.ShaderDraws | StreamGpu.ShaderReads);
                    _encoding = done.Result;
                }
            }
            if ((_encoding?.Encoder.Fault ?? _encoding?.Fault) is { } fault)
            {
                Let(pictures);
                Trouble(fault, pictures.Gpu, false, now);
            }
            if (_opening != null || now < _openAt) return;
            var wanted = Plan(pictures, now);
            if (_encoding is { } e && e.On == pictures.Gpu && e.Encoder.Plan == wanted) return;

            var made = new Encoding { On = pictures.Gpu };
            var share = pictures.Gpu.Share();
            int rate = _sender.Rate.Target;
            bool processor = _without == pictures.Gpu;
            _opening = Task.Run(() =>
            {
                EncodedPicture output = (bytes, number) => CameOut(made, bytes, number);
                made.Encoder = processor ? new SoftwareEncoder(share, wanted, rate, output) : new HardwareEncoder(share, wanted, rate, output);
                return made;
            });
        }

        private EncoderPlan Plan(DisplayPictures pictures, long now)
        {
            var wish = _wish;
            var limits = _without == pictures.Gpu ? QualityLimits.OnProcessor(wish.Quality) : QualityLimits.Of(wish.Quality);
            int fps = Math.Min(limits.Fps, wish.Fps);
            (int Width, int Height) Size(int lines) => PictureSize.Fit(pictures.Width, pictures.Height, wish, Math.Min(limits.Lines, lines));
            if (now >= _nextLines && _encoding is { } e)
            {
                _nextLines = now + 100 * MediaClock.Millisecond;
                var full = Size(int.MaxValue);
                _lines.Look(Math.Min(full.Width, full.Height), lines => PictureLines.Least(Size(lines), fps), _sender.Rate.Target, e.Rate.Lately(now), e.Rate.Over, now);
            }
            var (width, height) = Size(_lines.Most);
            return new EncoderPlan(width, height, fps, limits.Rate, _profile);
        }

        /// <param name="none">The card has no encoder for this viewer, so there
        /// is nothing to try again.</param>
        private void Trouble(string what, StreamGpu gpu, bool none, long now)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY encoder: " + what);
            _troubles.Enqueue(now);
            while (now - _troubles.Peek() > TroubleLife) _troubles.Dequeue();
            if (_without != gpu && (none || _troubles.Count >= MostTroubles))
            {
                _without = gpu;
                _troubles.Clear();
            }
            _openAt = now + _troubles.Count * 100 * MediaClock.Millisecond;
            if (_troubles.Count < MostTroubles) return;
            End();
            Failed?.Invoke(RemotePlayEnd.Failed);
        }

        /// <summary>Lets go of everything on the card.</summary>
        public void Let(DisplayPictures pictures)
        {
            if (_encoding is not { } e) return;
            _encoding = null;
            pictures?.Work?.Forget();
            Release(ref e.Picture);
            e.Encoder.Dispose();
        }

        /// <summary>The last call: it is off the display's list.</summary>
        public void Leave(DisplayPictures pictures)
        {
            _ended = true;
            Let(pictures);
            _opening?.ContinueWith(t => t.Result.Encoder.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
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
