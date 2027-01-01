using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Engine.Sound;
using PadForge.Services.RemotePlay.Picture;
using MediaClock = PadForge.Engine.RemotePlay.Media.MediaClock;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// The picture and the sound of a <see cref="LinkWatch"/> on this PC. It
    /// takes what the watch receives and turns its <see cref="LinkWatch.Tick"/>,
    /// on a thread of its own that also decodes the pictures and shows them in
    /// <see cref="Element"/>. The interface's thread waits for nothing here but
    /// <see cref="Still"/>.
    ///
    /// <para>While the window is minimized the other PC is asked to rest. What
    /// goes on then is the watch's Tick, four times a second, which keeps the
    /// connection.</para>
    /// </summary>
    internal sealed class WatchPlayer : IDisposable
    {
        /// <summary>A picture waits so long for the decoder at most. On a PC that
        /// is slower than the stream the picture would come later and later
        /// otherwise, and stay seconds late. When a lost packet comes after all,
        /// everything behind it comes with it, 48 pictures at a round trip of
        /// 400 ms. A graphics card is through with those sooner.</summary>
        private const long MostWait = 250 * MediaClock.Millisecond;

        /// <summary>The other PC is not asked before the graphics card of the
        /// window is known, because the request says what that decodes. Without a
        /// window or a display it is asked after this time, for H.264
        /// alone.</summary>
        private const long MostUntilTheCard = 500 * MediaClock.Millisecond;

        /// <summary>That many failures in a row, a second apart, and there will
        /// be no picture. A graphics driver is updated in less.</summary>
        private const int MostFailures = 10;

        /// <summary>The times between two calls of the watch's Tick: while a
        /// stream runs, while the other PC is looked for or asked, and while
        /// there is only to wait. The second is also the time between two looks
        /// at the window. <see cref="LookNow"/> cuts them short.</summary>
        private const long Quick = 5 * MediaClock.Millisecond, Slow = 100 * MediaClock.Millisecond, Slowest = 250 * MediaClock.Millisecond;

        private readonly LinkWatch _watch;
        private readonly WatchHost _host;
        private readonly WatchDecoder _decoder;
        private readonly WatchSound _sound;
        private readonly Func<nint, IWatchDisplay> _find;
        private readonly ManualResetEvent _done = new(false); // the card has done the picture it was given
        private readonly MediaWait _wait;

        /// <summary>Guards the queue. The watch is never called under it, because
        /// it hands pictures over under a lock of its own.</summary>
        private readonly object _gate = new();
        private readonly Queue<(LinkPicture Picture, long Since)> _waiting = new();
        private readonly long _mostWait;
        private int _late;
        private bool _due;
        private TaskCompletionSource<(uint[] Pixels, int Width, int Height)> _still;
        private volatile bool _fill, _over, _hdr = true, _hdrDisplay, _hdrHere, _showsHdr;
        private volatile WatchTakes _takes = new(WatchRoom.All, false);
        private volatile WatchShown _showing;

        // The rest belongs to the picture's thread.
        private LinkWatchState _state;
        private PlayInputSender _stream;
        private IWatchDisplay _display;
        private WatchBeat _beat;
        private WatchCard _card, _former;
        private WatchPace _pace;
        private WatchLoad _load;
        private LinkCodec _hevc;
        /// <summary>The <see cref="Takes"/> that the other PC has heard, and
        /// whether it may send HDR.</summary>
        private WatchTakes _heard;
        private bool _heardHdr;
        /// <summary>Of the picture in the decoder, and of the last one that came out
        /// of it.</summary>
        private PictureCodec _coming, _kept;
        private bool _begun, _minimized, _rests, _awake, _busy, _asked, _current, _told, _failed;
        private long _nextTick, _nextLook, _nextTry, _decoded, _shown;
        private int _changes, _failures;
        private volatile int _turns;

        /// <param name="find">Test seam: finds the display that a window is
        /// on.</param>
        /// <param name="open">Test seam: what opens the decoders.</param>
        /// <param name="speak">Test seam: what opens the speaker.</param>
        /// <param name="mostWait">Test seam: how long a picture waits for the
        /// decoder at most.</param>
        /// <param name="most">Test seam: the largest picture in HEVC that a
        /// graphics card decodes.</param>
        internal WatchPlayer(LinkWatch watch, Func<nint, IWatchDisplay> find = null, DecoderMaker open = null, SpeakerMaker speak = null, long mostWait = MostWait,
            Func<StreamGpu, LinkCodec> most = null)
        {
            (_watch, _mostWait) = (watch, mostWait);
            _find = find ?? (window => new WatchDisplay(window));
            _decoder = new WatchDecoder(NeedKeyFrame, open, most);
            _wait = new MediaWait(_done);
            _host = new WatchHost(LookNow);
            _sound = new WatchSound(speak, ask: channels => watch.Channels = channels);
            (watch.PictureReady, watch.SoundReady) = (OnPicture, _sound.Put);
            watch.MessageArrived += _ => LookNow();
            new Thread(Run) { IsBackground = true, Name = "Remote Play watch", Priority = ThreadPriority.Highest }.Start();
        }

        /// <summary>The picture, black where it does not fill the place. It is a
        /// window of its own, over everything that WPF draws there. So whoever
        /// has something else to show hides it, and does not collapse it, because
        /// the next picture is drawn at its size.</summary>
        internal FrameworkElement Element => _host;

        /// <summary>Off shows all of the picture, with black where the window has
        /// another shape. On covers the window, and what does not fit is cut off.
        /// A black line of a pixel or two stays where the picture is that much
        /// smaller than the window, because enlarging it would blur all of
        /// it.</summary>
        internal bool Fill
        {
            get => _fill;
            set
            {
                _fill = value;
                _host.Again();
            }
        }

        /// <summary>What this PC takes of each codec, besides what its graphics card
        /// says. The other PC hears of a change at once.</summary>
        internal WatchTakes Takes
        {
            get => _takes;
            set
            {
                if (value == _takes) return;
                _takes = value;
                LookNow();
            }
        }

        /// <summary>Whether the user wants HDR. It comes when
        /// <see cref="HdrHere"/> is true and the other PC's display shows it too.
        /// The other PC hears of a change at once, and a picture that is in the
        /// window is drawn again for it.</summary>
        internal bool Hdr
        {
            get => _hdr;
            set
            {
                if (value == _hdr) return;
                _hdr = value;
                LookNow();
            }
        }

        /// <summary>This PC can show HDR now: the display that the window is on
        /// does, and its graphics card decodes 10 bits. <see cref="Moves"/> tells
        /// of a change.</summary>
        internal bool HdrHere => _hdrHere;

        /// <summary>The display that the window is on shows HDR now, whatever the
        /// graphics card decodes.</summary>
        internal bool HdrDisplay => _hdrDisplay;

        /// <summary>The picture in <see cref="Element"/> came in HDR.</summary>
        internal bool ShowsHdr => _showing != null && _showsHdr;

        /// <summary>The picture in <see cref="Element"/>, or null until the stream
        /// that runs has shown one.</summary>
        internal WatchShown Showing => _showing;

        /// <summary>The first picture is in <see cref="Element"/>, after a start
        /// or after the watch was in another state than
        /// <see cref="LinkWatchState.Watching"/>. On the interface's
        /// thread.</summary>
        internal event Action Shows;

        /// <summary>The picture is on another display now, or on its first one.
        /// That may have another refresh rate. Or <see cref="HdrHere"/> has
        /// changed. On the interface's thread.</summary>
        internal event Action Moves;

        /// <summary>This PC is slower than the stream, and what it takes instead.
        /// On the interface's thread.</summary>
        internal event Action<WatchRoom> Lags;

        /// <summary>Why <see cref="Fails"/> comes: nothing on this PC decodes the
        /// picture, or its graphics card failed again and again.</summary>
        internal const string NoDecoder = "noDecoder", NoGraphics = "noGraphics";

        /// <summary>There will be no picture, and why. It comes once, on the
        /// interface's thread.</summary>
        internal event Action<string> Fails;

        /// <summary>Whether the other PC is heard. Off closes the
        /// speaker.</summary>
        internal bool Sound { get => _sound.On; set => _sound.On = value; }

        /// <summary>How loud it is, from 0 to 1, for this sound
        /// alone.</summary>
        internal double Volume { get => _sound.Volume; set => _sound.Volume = value; }

        /// <summary>The channels of the sound that the user picked: 2, 6 or 8, or 0
        /// for as many as the output has.</summary>
        internal int Channels { get => _sound.Channels; set => _sound.Channels = value; }

        /// <summary>How the user wants to hear the output with that ID. Asked on
        /// the speaker's threads.</summary>
        internal Func<string, SoundShape> ShapeOf { get => _sound.ShapeOf; set => _sound.ShapeOf = value; }

        /// <summary><see cref="ShapeOf"/> says something else of the open output
        /// now.</summary>
        internal void Reshape() => _sound.Reshape();

        /// <summary>The output it plays on, or the last one while the speaker is
        /// closed. Empty before the first.</summary>
        internal (string Id, string Name, int Channels) Output => _sound.Output;

        /// <summary><see cref="Output"/> is another one, on the speaker's
        /// thread.</summary>
        internal event Action OutputChanged
        {
            add => _sound.OutputChanged += value;
            remove => _sound.OutputChanged -= value;
        }

        /// <summary>The last picture in a small size, for the interface's thread.
        /// It waits a tenth of a second at most, and is null when there is
        /// none.</summary>
        internal BitmapSource Still()
        {
            var asked = new TaskCompletionSource<(uint[] Pixels, int Width, int Height)>();
            Volatile.Write(ref _still, asked);
            _wait.Wake();
            if (_over || !asked.Task.Wait(100) || asked.Task.Result.Pixels == null) return null;
            var (pixels, width, height) = asked.Task.Result;
            var still = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
            still.Freeze();
            return still;
        }

        /// <summary>The other PC said something, or the window was made, minimized
        /// or brought back. The picture's thread would notice that a moment later
        /// by itself.</summary>
        internal void LookNow()
        {
            Volatile.Write(ref _due, true);
            _wait.Wake();
        }

        /// <summary>How often the picture's thread has woken.</summary>
        internal int Turns => _turns;

        /// <summary>Ends the watch too. It returns at once, and
        /// <see cref="Element"/> goes a moment later.</summary>
        public void Dispose()
        {
            _over = true;
            _wait.Wake();
        }

        // ─────────────────────────────────────────────
        //  The network's side
        // ─────────────────────────────────────────────

        private void OnPicture(LinkPicture picture)
        {
            long now = MediaClock.Now;
            bool late;
            lock (_gate)
            {
                late = _waiting.TryPeek(out var first) && now - first.Since > _mostWait;
                if (!late && !_over)
                {
                    _waiting.Enqueue((picture, now));
                    picture = null;
                }
            }
            _wait.Wake();
            picture?.Dispose();
            if (!late) return;
            // None of them is of use any more. The picture goes on with what the other PC shows now.
            _late++;
            DropWaiting();
            _watch.NeedKeyFrame();
        }

        private LinkPicture Next()
        {
            lock (_gate) return _waiting.TryDequeue(out var next) ? next.Picture : null;
        }

        private int Waiting { get { lock (_gate) return _waiting.Count; } }

        /// <summary>The decoder begins anew. When the other PC was quicker than
        /// this one's graphics card, its key frame waits here
        /// already.</summary>
        private void NeedKeyFrame()
        {
            lock (_gate) if (_waiting.Any(w => w.Picture.IsKeyFrame)) return;
            _watch.NeedKeyFrame();
        }

        // ─────────────────────────────────────────────
        //  The picture's thread
        // ─────────────────────────────────────────────

        private void Run()
        {
            _nextTick = MediaClock.Now + MostUntilTheCard;
            while (!_over)
            {
                try { Turn(); }
                catch (Exception e)
                {
                    SdlDiagLog.WriteLine("REMOTE PLAY watch: " + e);
                    LetGoOfAll();
                    _nextTry = MediaClock.Now + MediaClock.Second;
                    if (++_failures >= MostFailures) Fail(NoGraphics);
                    Thread.Sleep(50);
                }
            }
            _watch.Dispose();
            _sound.Dispose();
            DropWaiting();
            LetGoOfAll();
            _beat?.Dispose();
            _host.Dispatcher.InvokeAsync(_host.Dispose); // not before the swap chain has left the window
            _wait.Dispose();
            _done.Dispose();
            SdlDiagLog.WriteLine($"REMOTE PLAY watch: {_shown} pictures given to the display, {_decoded - _shown} left out, {_late} times too late, {_turns} turns");
        }

        /// <summary>Everything of one device, which works or fails
        /// together.</summary>
        private void LetGoOfAll()
        {
            if (_busy) _done.WaitOne(1000); // the card is about to set it, and it goes when the player does
            _busy = false;
            _decoder.Dispose();
            LetGo(ref _former);
            LetGo(ref _card);
        }

        /// <summary>What has the window now.</summary>
        internal WatchCard Glass => _former ?? _card;

        private static void LetGo(ref WatchCard card)
        {
            card?.Dispose();
            card = null;
        }

        private void DropWaiting()
        {
            while (Next() is { } picture) picture.Dispose();
        }

        /// <summary>How long nothing is due for the watch. While a stream runs,
        /// packets are asked for again and reported. The other PC may also not
        /// have heard yet that a key is up, when the window is already
        /// minimized.</summary>
        private long Beat => _watch.Input is { } input && (!_rests || input.Unheard > 0) ? Quick
            : _minimized || _state == LinkWatchState.Waiting ? Slowest : Slow;

        private void Turn()
        {
            _turns++;
            long now = MediaClock.Now;
            bool due = Interlocked.Exchange(ref _due, false);
            if (!_begun)
            {
                Look(now);
                due = _begun = _card != null || now >= _nextTick;
                now = MediaClock.Now;
            }
            // Another codec is said at once, so that the other PC gets ready while the decoder for it opens below.
            if (due || now >= _nextTick || _decoder.Hevc != _hevc)
            {
                SayCodecs();
                _watch.Tick(now);
                Follow(_watch.State);
                _nextTick = now + Beat;
                if (due || now >= _nextLook)
                {
                    _nextLook = now + Slow;
                    Look(now);
                    if (_card != null && _load.Look(now, _watch.Numbers, _decoded, Volatile.Read(ref _late), _card.Size) is { } less) Tell(() => Lags?.Invoke(less));
                }
            }
            _decoder.Prepare(now); // the other PC has been asked by now, and gets its own things ready meanwhile
            bool done = _done.WaitOne(0), plays = _card != null && _card.Window == _host.Window;
            if (done) _done.Reset();
            if (plays) Play(done);
            if (Interlocked.Exchange(ref _still, null) is { } asked) asked.TrySetResult(Glass is { Shows: true } glass ? glass.Small(480) : default);
            _wait.Until(plays && !_busy && Waiting > 0 ? 0 : _state == LinkWatchState.Ended ? now + 3600 * MediaClock.Second : _nextTick);
        }

        /// <summary>The request says what this PC decodes, and the other PC hears
        /// of a change at the watch's next Tick. HEVC comes first, unless the user
        /// picked H.264. Pictures in H.264 may have any size, because the processor
        /// decodes those that the card does not. A PC that did not keep up takes
        /// less of both. HDR comes in HEVC alone, and only for a display that shows
        /// it.</summary>
        private void SayCodecs()
        {
            var takes = _takes;
            bool here = (_hdrDisplay = _display is { Hdr: true }) && _decoder.Hevc.Hdr, hdr = here && _hdr;
            if (here != _hdrHere)
            {
                _hdrHere = here;
                SdlDiagLog.WriteLine("REMOTE PLAY watch: " + (here ? "the window's display shows HDR, and the graphics card decodes it" : "HDR can no longer be shown here"));
                Tell(() => Moves?.Invoke());
            }
            if (_decoder.Hevc == _hevc && takes == _heard && hdr == _heardHdr) return;
            (_hevc, _heard, _heardHdr) = (_decoder.Hevc, takes, hdr);
            if (hdr) PictureWork.PrepareHdr();
            var h264 = default(LinkStreamWish).Codecs[0];
            LinkCodec[] codecs = _hevc.Width > 0 && !takes.H264Alone ? [_hevc with { Hdr = hdr }, h264] : [h264];
            _watch.Codecs = [.. codecs.Select(takes.Most.Hold)];
        }

        /// <summary>Does what a state of the watch asks for.</summary>
        private void Follow(LinkWatchState state)
        {
            if (state != _state)
            {
                // Another request may have begun, and the other PC not know yet that nobody looks. It hears so before a stream begins.
                if (state == LinkWatchState.Waiting && _minimized) _rests = false;
                _state = state;
                _nextLook = 0;
                _load = default;
            }
            // So it is with each new stream, whose sender is a new one. The states in between may have passed unseen. A window that
            // is back keeps what it said, for that may have been said in this very request, and is taken back below.
            if (_watch.Input is { } stream && stream != _stream)
            {
                _stream = stream;
                if (_minimized) _rests = false;
            }
            if (_minimized != _rests && _watch.Say(_minimized ? "{\"type\":\"rest\",\"on\":true}" : "{\"type\":\"rest\",\"on\":false}")) _rests = _minimized;
            if (state is not (LinkWatchState.Watching or LinkWatchState.Interrupted)) (_current, _showing) = (false, null);
            if (state != LinkWatchState.Watching) _told = false;
            else if (_current && !_told)
            {
                _told = true;
                Tell(() => Shows?.Invoke());
            }
        }

        private void Tell(Action what) => _host.Dispatcher.BeginInvoke(() => { if (!_over) what(); });

        private void Fail(string why)
        {
            if (_failed) return;
            _failed = true;
            Tell(() => Fails?.Invoke(why));
        }

        /// <summary>Follows the window: to the taskbar, to another display and
        /// to another graphics card.</summary>
        private void Look(long now)
        {
            const uint Root = 2; // GA_ROOT
            nint window = _host.Window;
            bool minimized = window != 0 && IsIconic(GetAncestor(window, Root));
            if (minimized != _minimized) (_minimized, _nextTick) = (minimized, now); // the other PC hears of it at once
            bool plays = _state is LinkWatchState.Watching or LinkWatchState.Interrupted;
            // Nobody may touch this PC while they watch or play with a controller.
            bool awake = plays && !minimized && !_failed;
            if (awake != _awake) _display?.StayOn(_awake = awake);
            if (_card?.Gpu is { Ended: true } gone) throw new InvalidOperationException($"the driver ended the device, 0x{gone.EndedBy:X8}");
            if (minimized || _failed || window == 0 || _begun && !plays && _state is not (LinkWatchState.Asking or LinkWatchState.Waiting or LinkWatchState.Starting)) return;
            if (_card?.Window == window && _display.Holds(window) || now < _nextTry) return;

            try { _display = _find(window); }
            catch (ScreenGrabberUnavailable)
            {
                _nextTry = now + MediaClock.Second; // no display is on, and nobody sees the picture
                return;
            }
            _beat?.Dispose();
            _beat = new WatchBeat(_display, _wait.Wake);
            _asked = false;
            Tell(() => Moves?.Invoke());
            if (_card?.Window == window && _card.Gpu.Luid == _display.Card) return;
            var card = new WatchCard(_display.Open(), window);
            // The last picture stays in the window until the new card has one.
            if (_card?.Shows == true) (_former, _card) = (_card, null);
            LetGo(ref _card);
            if (_former?.Window != window) LetGo(ref _former);
            _card = card;
            _pace = default;
            _load = default;
            _busy = false;
            _decoder.Use(card.Gpu);
        }

        /// <param name="done">The card has finished the picture it was
        /// given.</param>
        private void Play(bool done)
        {
            int changes = _host.Changes;
            bool hdr = _hdr && _display.Hdr;
            if ((changes != _changes || hdr != Glass.Hdr) && Glass is { Shows: true } glass)
            {
                var (width, height) = _host.Size;
                glass.Hdr = hdr;
                glass.Draw(width, height, _fill);
                glass.Present();
            }
            (_changes, _card.Hdr) = (changes, hdr);
            if (done && _busy)
            {
                _busy = false;
                _card.Keep();
                _kept = _coming;
                if (_pace.Ready(MediaClock.Now)) Show();
            }
            if (_beat.Take() is not 0 and var at)
            {
                _asked = false;
                if (_pace.Refreshed(at, MediaClock.Now)) Show();
            }
            if (!_busy && Next() is { } picture)
                using (picture)
                {
                    if (_decoder.Decode(picture.Data.Span, picture.Codec, picture.IsKeyFrame, _card.Coming, MediaClock.Now))
                    {
                        _card.Signal(_done);
                        (_busy, _coming) = (true, picture.Codec);
                        _decoded++;
                    }
                    else if (_decoder.Failed) Fail(NoDecoder);
                }
            if (_pace.WantsRefresh && !_asked)
            {
                _asked = true;
                _beat.Ask();
            }
        }

        private void Show()
        {
            LetGo(ref _former); // a window has one swap chain at a time
            var (width, height) = _host.Size;
            _card.Show(width, height, _fill);
            var (across, down) = _card.Size;
            _showsHdr = _card.CameInHdr;
            if (_showing is not { } shown || (shown.Width, shown.Height, shown.Codec) != (across, down, _kept)) _showing = new WatchShown(across, down, _kept);
            _current = true;
            _failures = 0;
            _shown++;
        }

        [DllImport("user32.dll")]
        private static extern nint GetAncestor(nint window, uint which);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(nint window);
    }
}
