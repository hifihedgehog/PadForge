using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>One picture on its way into an encoder.</summary>
    /// <param name="Number">Counts them, from 1.</param>
    /// <param name="Fresh">It shows something new.</param>
    /// <param name="Rate">Bits per second from this one on.</param>
    /// <param name="Given">When it was handed over.</param>
    internal readonly record struct FedPicture(long Number, bool Key, bool Fresh, int Rate, long Given);

    /// <summary>
    /// Hands one viewer's pictures to the graphics card's encoder on a thread of
    /// its own. The display's thread serves everybody who watches, and a call
    /// into the driver can fail or take seconds. Here that costs one viewer its
    /// picture and the others nothing. Sunshine has a thread for each session
    /// too (src/video.cpp, capture_async).
    /// </summary>
    internal sealed class PictureFeed
    {
        /// <summary>The encoder may read a texture after it took the picture, so
        /// there are several. One is free again when its own picture has come
        /// out.</summary>
        public const int Places = 6;

        /// <summary>An encoder that takes nothing or gives nothing for so long
        /// hangs. The slowest of 48,000 pictures in H.264 took 7.5 ms, and the
        /// slowest of 600 in HEVC 5.8 ms.</summary>
        private const long Patience = 500 * MediaClock.Millisecond;

        private readonly Func<FedPicture, bool> _into;
        private readonly FedPicture[] _held = new FedPicture[Places];
        private readonly MediaWait _wait = new();
        private readonly Thread _thread;
        private int _asked;
        private long _last, _taken, _cameOut, _refusedSince;
        private volatile string _fault;
        private volatile bool _over;

        /// <param name="into">Gives the encoder a picture. False while it takes
        /// none.</param>
        public PictureFeed(Func<FedPicture, bool> into)
        {
            _into = into;
            _thread = new Thread(Run) { IsBackground = true, Name = "Remote Play encoder feed", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        /// <summary>Why the encoder can go on no longer, or null.</summary>
        public string Fault => _fault;

        /// <summary>The first reason stays.</summary>
        public void Fail(string why) => _fault ??= why;

        // ─────────────────────────────────────────────
        //  From the encoder
        // ─────────────────────────────────────────────

        /// <summary>It asks for one more picture.</summary>
        public void Asked() => Interlocked.Increment(ref _asked);

        public void CameOut(long number) => Volatile.Write(ref _cameOut, number);

        // ─────────────────────────────────────────────
        //  From the display's thread, which never waits here
        // ─────────────────────────────────────────────

        /// <summary>The place for the next picture, or -1 while the encoder
        /// takes none.</summary>
        public int Next(long now)
        {
            long cameOut = Volatile.Read(ref _cameOut), taken = Volatile.Read(ref _taken), next = _last + 1;
            // An encoder may keep its newest picture until it gets another one. When two stay in, it hangs.
            if (_last >= cameOut + 2 && now - _held[(cameOut + 2) % Places].Given > Patience) Fail("a picture did not come out");
            if (Volatile.Read(ref _asked) > _last - taken && _held[next % Places].Number <= cameOut)
            {
                _refusedSince = 0;
                return (int)(next % Places);
            }
            if (_refusedSince == 0) _refusedSince = now;
            else if (now - _refusedSince > Patience) Fail("it takes no more pictures");
            return -1;
        }

        /// <summary>The picture stands in <see cref="Next"/>'s place.</summary>
        public void Give(FedPicture picture)
        {
            _held[picture.Number % Places] = picture;
            Volatile.Write(ref _last, picture.Number);
            _wait.Wake();
        }

        // ─────────────────────────────────────────────
        //  On its own thread
        // ─────────────────────────────────────────────

        private void Run()
        {
            try
            {
                while (!_over)
                {
                    long next = _taken + 1;
                    if (next > Volatile.Read(ref _last)) _wait.Rest();
                    // It asked for one and does not take it, which Chromium has seen. Its request stands until it does.
                    else if (!_into(_held[next % Places])) _wait.Until(MediaClock.Now + MediaClock.Millisecond);
                    else
                    {
                        Interlocked.Decrement(ref _asked);
                        Volatile.Write(ref _taken, next);
                    }
                }
            }
            catch (Exception e) { Fail(e.Message); }
            finally { _wait.Dispose(); }
        }

        // ─────────────────────────────────────────────
        //  The end
        // ─────────────────────────────────────────────

        /// <summary>Whether a picture went in and has not come out.</summary>
        public bool Pending => Volatile.Read(ref _cameOut) < Volatile.Read(ref _last);

        /// <summary>Nothing more goes in. False when a call into the encoder has
        /// not come back after that many milliseconds.</summary>
        public bool End(int millis)
        {
            _over = true;
            _wait.Wake();
            return _thread.Join(millis);
        }
    }
}
