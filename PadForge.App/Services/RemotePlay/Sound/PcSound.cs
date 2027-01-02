using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Sound
{
    /// <summary>What hears the PC's sound.</summary>
    internal interface ISoundCapture : IDisposable
    {
        /// <summary>The sound is to be opened again, because the user picked
        /// another output or turned this one up or down.</summary>
        bool Changed { get; }

        /// <summary>Whether it leaves out what PadForge plays, and what the
        /// programs play that PadForge started.</summary>
        bool WithoutPadForge { get; }

        /// <summary>How many channels it hears: 2, 6 or 8.</summary>
        int Channels => RtpOpus.Channels;

        /// <summary>Waits for sound, that many milliseconds at most, and takes
        /// all there is: one channel after the other in the order of Windows, at
        /// 48 kHz. Empty when none came. It is good until the next
        /// call.</summary>
        ReadOnlySpan<float> Read(int millis);

        /// <summary>The moment right before the last <see cref="Read"/> took the
        /// sound. The thread may have stood still since.</summary>
        long TakenAt { get; }
    }

    /// <summary>
    /// The windows here that play another PC's sound. While a linked PC listens
    /// to this one too, their sound is left out of what it gets. Between two
    /// PCs that watch each other it would go round and round, and grow.
    /// </summary>
    internal sealed class PlayedHere
    {
        internal static readonly PlayedHere Shared = new();

        private readonly HashSet<object> _players = new();
        private volatile bool _any;

        internal bool Any => _any;

        internal void Set(object player, bool plays)
        {
            lock (_players)
            {
                if (plays) _players.Add(player);
                else _players.Remove(player);
                _any = _players.Count > 0;
            }
        }
    }

    /// <summary>
    /// The PC's sound for everyone who wants it. One capture serves them all,
    /// and one encoder each kind of sound that somebody takes. Their thread
    /// starts with the first listener and ends with the last one.
    ///
    /// <para>An output with more than two channels is heard with all of them.
    /// Whoever plays as many gets them, and everybody else a mix. Stereo is
    /// always the mix of <see cref="SoundMix"/> there, also while nobody takes
    /// more, so that it is as loud before somebody does as after. The sound of an
    /// output with two channels goes out as it is.</para>
    ///
    /// <para>While a window here plays another PC's sound and a linked PC
    /// listens, the capture leaves out PadForge's own sound. The linked PC may be
    /// the one that sound comes from, or pass it on to that one.</para>
    /// </summary>
    internal sealed class PcSound
    {
        /// <summary>The length of one packet, from Windows and to a
        /// viewer.</summary>
        private const long Packet = 10 * MediaClock.Millisecond;
        private const int PacketMillis = (int)(Packet / MediaClock.Millisecond);

        /// <summary>When Windows hands over nothing for this long, silence
        /// fills the gap. A viewer's player would draw out the last sound until
        /// it hears more.</summary>
        private const long Gap = 3 * Packet;

        /// <summary>The most silence that is made up at once. After a longer
        /// gap, as when the PC slept, the count goes on from the
        /// clock.</summary>
        private const long MostSilence = 10 * Packet;

        /// <summary>A step of more than this between two packets moves the
        /// viewers' timestamps (<see cref="MediaSender.SendAudio"/>). Shorter
        /// ones do not, so they add up.</summary>
        private const long Step = 2 * Packet;

        /// <summary>Another output is ready to be heard by then.</summary>
        private const long Settling = 200 * MediaClock.Millisecond;

        /// <summary>Between two tries on a PC that has no output, or whose
        /// output one program keeps to itself.</summary>
        private const long Retry = MediaClock.Second;

        /// <summary>The most milliseconds one waits to take over. The thread
        /// may be opening another.</summary>
        private const int LongestHandover = 1000;

        private static readonly float[] s_silence = new float[RtpOpus.FrameSamples * 8];

        /// <summary>Somebody who listens.</summary>
        private sealed class Listener(MediaSender viewer, bool linked)
        {
            internal readonly MediaSender Viewer = viewer;
            internal readonly bool Linked = linked;
            /// <summary>The kind it gets, or null before its first packet. The
            /// sound's thread has it.</summary>
            internal SoundKind? Gets;
        }

        private readonly object _gate = new();
        /// <summary>Held by whoever brings another capture, so that they come one
        /// after the other. The sound's thread never takes it.</summary>
        private readonly object _bringing = new();
        private readonly Func<ISoundCapture> _open, _openPast, _openWithout;
        private readonly PlayedHere _here;
        private readonly Func<long> _clock;
        private volatile Listener[] _listeners = [];
        private bool _runs;
        /// <summary>The one that is to take the present one's
        /// place.</summary>
        private volatile ISoundCapture _next;
        /// <summary>Windows cannot leave out PadForge. It is asked again in the
        /// next circle, or when the sound is opened anew.</summary>
        private volatile bool _refused;

        // The thread's own. The others see which capture it has.
        private volatile ISoundCapture _capture;
        private Task _swap;
        /// <summary>The encoders by <see cref="SoundKind"/>, null for a kind that
        /// nobody takes.</summary>
        private RtpOpus[] _opus;
        private readonly SoundMix[] _mixes = [new(2), new(6), new(8)];
        /// <summary>The channels of the last sound.</summary>
        private int _channels = RtpOpus.Channels;
        /// <summary>How many samples of each channel there were since a beat.
        /// There is one every 10 ms. All packets begin and end on one.</summary>
        private int _sinceBeat;
        private string _said;
        private bool _fills;
        /// <summary>The sound is not opened before that moment.</summary>
        private long _openAt;
        /// <summary>When the open one was found to be out of date, or
        /// 0.</summary>
        private long _changedAt;
        /// <summary>The moment up to which the PC was heard, or 0 before there
        /// was any sound.</summary>
        private long _until;
        /// <summary>Where the last piece that went out ends. That is after
        /// <see cref="_until"/> when the silence before it reached into
        /// it.</summary>
        private long _end;
        /// <summary>How much more sound the viewers have than the time that
        /// passed, or less when it is below 0. They count its samples, and each
        /// piece begins where its thread found it.</summary>
        private long _ahead;

        /// <param name="open">Test seam: what opens the PC's sound.</param>
        /// <param name="openPast">Test seam: what opens the sound that a mute
        /// does not silence.</param>
        /// <param name="openWithout">Test seam: what opens the sound without
        /// PadForge's own.</param>
        /// <param name="here">Test seam: the windows that play here.</param>
        /// <param name="clock">Test seam: the clock of the sound's
        /// thread.</param>
        internal PcSound(Func<ISoundCapture> open = null, Func<ISoundCapture> openPast = null, Func<ISoundCapture> openWithout = null, PlayedHere here = null,
            Func<long> clock = null)
        {
            _clock = clock ?? (() => MediaClock.Now);
            (_open, _openPast) = (open ?? SoundCapture.Open, openPast ?? SoundCapture.OpenPastMute);
            (_openWithout, _here) = (openWithout ?? SoundCapture.OpenWithoutPadForge, here ?? PlayedHere.Shared);
        }

        /// <summary>Whether PadForge's own sound would go round in a circle: a
        /// window here plays another PC's sound, and a linked PC plays what it
        /// gets from here.</summary>
        private bool Circle => _here.Any && Array.Exists(_listeners, l => l.Linked);

        /// <summary>Whether that capture is the right one now: without PadForge's
        /// own sound in a circle, and with it at any other time.</summary>
        private bool Fits(ISoundCapture capture) => capture.WithoutPadForge == Circle || _refused && !capture.WithoutPadForge;

        /// <summary>Starts or ends the sound for one viewer.</summary>
        /// <param name="linked">Whether it is a linked PC's window, which plays
        /// the sound on that PC.</param>
        internal void Listen(MediaSender viewer, bool on, bool linked = false)
        {
            lock (_gate)
            {
                _listeners = on ? [.. _listeners, new Listener(viewer, linked)] : [.. _listeners.Where(l => l.Viewer != viewer)];
                if (_runs || _listeners.Length == 0) return;
                _runs = true;
                new Thread(Run) { IsBackground = true, Name = "Remote Play sound", Priority = ThreadPriority.Highest }.Start();
            }
        }

        /// <summary>The PC's output is about to be muted, and its sound is
        /// silent for the viewers then too. A capture that hears past the mute
        /// takes the present one's place first. False when Windows has none.
        /// Throws when it only did not come to it this time: the new one broke,
        /// Windows gave no answer, or the sound's thread was still opening
        /// another.</summary>
        internal bool PassMute()
        {
            lock (_bringing)
            {
                // The one without PadForge hears past it too. When the circle is over, the output's own is on its way back.
                if (Circle && _capture is { WithoutPadForge: true }) return true;
                ISoundCapture past;
                try { past = _openPast(); }
                catch (Exception e) when (e is not TimeoutException)
                {
                    SdlDiagLog.WriteLine("REMOTE PLAY sound: no way past a mute: " + e.Message);
                    return false;
                }
                if (!Bring(past)) throw new TimeoutException("the sound that hears past a mute was not taken over in time");
                return true;
            }
        }

        /// <summary>A circle began or ended. Brings the capture for
        /// it.</summary>
        private void Swap()
        {
            lock (_bringing)
            {
                // The one that a mute brought meanwhile may do.
                if (_capture is not { } present || Fits(present)) return;
                ISoundCapture next;
                try { next = present.WithoutPadForge ? _open() : _openWithout(); }
                catch (Exception e) when (!present.WithoutPadForge)
                {
                    Refuse(e);
                    return;
                }
                Bring(next, () => !next.Changed && Fits(next));
            }
        }

        /// <summary>The capture for what goes on now. Throws when the PC has no
        /// sound to hear.</summary>
        private ISoundCapture Open()
        {
            _refused = false;
            if (!Circle) return _open();
            try { return _openWithout(); }
            catch (Exception e)
            {
                var usual = _open();
                Refuse(e);
                return usual;
            }
        }

        /// <summary>Windows cannot leave out PadForge, as before version 2004.
        /// The usual capture is heard, with the circle in it.</summary>
        private void Refuse(Exception why)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY sound: not without PadForge: " + why.Message);
            _refused = true;
        }

        /// <summary>Puts a capture in the present one's place, which goes on
        /// until this one is ready. False when it did not come to
        /// that.</summary>
        /// <param name="fits">Asked when it is ready.</param>
        private bool Bring(ISoundCapture next, Func<bool> fits = null)
        {
            try
            {
                for (long ready = MediaClock.Now + Settling; _listeners.Length > 0 && MediaClock.Now < ready;) next.Read(PacketMillis);
                if (fits?.Invoke() == false) return false;
                lock (_gate)
                {
                    if (_runs)
                    {
                        _next = next;
                        while (_runs && _next != null && Monitor.Wait(_gate, LongestHandover)) { }
                        if (_next == null) next = null;
                        _next = null;
                    }
                    return next == null || !_runs;
                }
            }
            finally { next?.Dispose(); }
        }

        private void Run()
        {
            while (true)
            {
                if (_listeners.Length == 0)
                {
                    Close(0);
                    _opus = null;
                    lock (_gate)
                        if (_listeners.Length == 0)
                        {
                            _runs = false;
                            Monitor.Pulse(_gate);
                            return;
                        }
                }
                try { Turn(); }
                catch (Exception e)
                {
                    if (e.Message != _said) SdlDiagLog.WriteLine("REMOTE PLAY sound: " + (_said = e.Message));
                    // An open one was cut off, as when its output is unplugged.
                    Close(_clock() + (_capture != null ? Settling : Retry));
                }
            }
        }

        private void Close(long openAt)
        {
            _capture?.Dispose();
            _capture = null;
            (_openAt, _changedAt) = (openAt, 0);
        }

        /// <summary>One packet, or one wait for it.</summary>
        private void Turn()
        {
            long now = _clock();
            if (_opus == null) (_opus, _until, _end, _ahead, _fills, _swap, _sinceBeat) = (new RtpOpus[Enum.GetValues<SoundKind>().Length], 0, 0, 0, false, null, 0);
            if (_next != null)
            {
                Close(0);
                lock (_gate)
                {
                    (_capture, _next) = (_next, null);
                    Monitor.Pulse(_gate);
                }
                // The former one told the viewers of all that came before now.
                _capture?.Read(0);
            }
            if (!Circle) _refused = false;
            if (_swap is { IsCompleted: true } swap)
            {
                _swap = null;
                // When it failed, the sound is opened anew, as when the present one breaks.
                swap.GetAwaiter().GetResult();
            }
            if (_swap == null && _capture != null && !Fits(_capture)) _swap = Task.Factory.StartNew(Swap, TaskCreationOptions.LongRunning);
            if (_capture is { Changed: true })
            {
                // The present one goes on meanwhile.
                if (_changedAt == 0) _changedAt = now;
                if (now - _changedAt >= Settling) Close(now);
            }
            if (_capture == null && now >= _openAt) (_capture, _said) = (Open(), null);

            ReadOnlySpan<float> sound = default;
            if (_capture != null)
            {
                sound = _capture.Read(PacketMillis);
                now = _capture.TakenAt;
            }
            else
            {
                Thread.Sleep(PacketMillis);
                now = _clock();
            }
            if (!sound.IsEmpty)
            {
                _channels = _capture.Channels;
                // After a stall some of it is from after that moment, but none is from after this one.
                long length = Length(sound.Length / _channels), begin = Math.Max(_until, now - length);
                if (_fills) Silence(begin);
                (_until, _fills) = (Math.Min(begin + length, _clock()), false);
                Push(sound, begin);
            }
            else if (_until != 0 && now - _until >= (_fills ? Packet : Gap))
            {
                Silence(now);
                _fills = true;
            }
        }

        /// <summary>Silence up to that moment. It is as much longer or shorter as
        /// the viewers have too little sound or too much, because nobody hears it
        /// there. Otherwise a thread that is late now and then would leave them
        /// further behind the clock with each short sound.</summary>
        private void Silence(long to)
        {
            // More than one step comes from a sound device whose clock is not quite the PC's. The viewers follow that while the sound plays.
            _ahead = Math.Clamp(_ahead, MediaClock.Millisecond - Step, Step - MediaClock.Millisecond);
            long from = Math.Max(_end + _ahead, to - MostSilence);
            int samples = (int)((to - from) * RtpOpus.SampleRate / MediaClock.Second);
            for (int at = 0, n; at < samples; at += n)
            {
                n = Math.Min(samples - at, RtpOpus.FrameSamples);
                Push(s_silence.AsSpan(0, n * _channels), from + Length(at));
            }
            _until = from + Length(samples);
        }

        /// <summary>How long so many samples of one channel are.</summary>
        private static long Length(int samples) => samples * MediaClock.Second / RtpOpus.SampleRate;

        /// <summary>Gives the sound to the encoder of each kind that somebody
        /// takes, in that kind's own number of channels.</summary>
        private void Push(ReadOnlySpan<float> sound, long time)
        {
            long step = time - _end;
            if (Math.Abs(step) <= Step) _ahead -= step;
            _end = time + Length(sound.Length / _channels);
            while (!sound.IsEmpty)
            {
                if (_sinceBeat == 0) Choose();
                int samples = Math.Min(sound.Length / _channels, RtpOpus.FrameSamples - _sinceBeat);
                var piece = sound[..(samples * _channels)];
                foreach (var mix in _mixes)
                {
                    ReadOnlySpan<float> mixed = default;
                    for (int i = 0; i < _opus.Length; i++)
                    {
                        if (_opus[i] == null || RtpOpus.ChannelsOf((SoundKind)i) != mix.Channels) continue;
                        if (mixed.IsEmpty) mixed = mix.Of(piece, _channels);
                        _opus[i].Push(mixed, time);
                    }
                }
                _sinceBeat = (_sinceBeat + samples) % RtpOpus.FrameSamples;
                sound = sound[piece.Length..];
                time += Length(samples);
            }
        }

        /// <summary>Gives each viewer the kind it takes now. One that had another
        /// goes over where a packet of both begins, so it misses nothing and
        /// hears nothing twice. Where a packet has 40 ms, that may take three
        /// more beats.</summary>
        private void Choose()
        {
            int taken = 0;
            foreach (var listener in _listeners)
            {
                var kind = listener.Viewer.SoundOf(_channels);
                if (listener.Gets != kind && (listener.Gets is not { } former || _opus[(int)former] is not { IsBetween: false }) && _opus[(int)kind] is not { IsBetween: false })
                {
                    _opus[(int)kind]?.Renew();
                    listener.Gets = kind;
                }
                if (listener.Gets is { } gets) taken |= 1 << (int)gets;
            }
            for (int i = 0; i < _opus.Length; i++)
            {
                var kind = (SoundKind)i;
                if ((taken >> i & 1) == 0) _opus[i] = null;
                else _opus[i] ??= new RtpOpus((packet, at) => Send(packet, at, kind), kind);
            }
        }

        private void Send(ReadOnlyMemory<byte> packet, long time, SoundKind kind)
        {
            int samples = RtpOpus.SamplesIn(packet.Span), channels = RtpOpus.ChannelsOf(kind);
            foreach (var listener in _listeners)
                if (listener.Gets == kind) listener.Viewer.SendAudio(packet, time, samples, channels);
        }
    }
}
