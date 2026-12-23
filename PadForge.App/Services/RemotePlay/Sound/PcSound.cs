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

        /// <summary>Waits for sound, that many milliseconds at most, and takes
        /// all there is: left and right by turns, at 48 kHz. Empty when none
        /// came. It is good until the next call.</summary>
        ReadOnlySpan<float> Read(int millis);
    }

    /// <summary>
    /// The PC's sound for everyone who wants it. One capture and one encoder
    /// serve them all. Their thread starts with the first listener and ends
    /// with the last one.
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

        /// <summary>Another output is ready to be heard by then.</summary>
        private const long Settling = 200 * MediaClock.Millisecond;

        /// <summary>Between two tries on a PC that has no output, or whose
        /// output one program keeps to itself.</summary>
        private const long Retry = MediaClock.Second;

        /// <summary>The most milliseconds one waits to take over. The thread
        /// may be opening another.</summary>
        private const int LongestHandover = 1000;

        private static readonly float[] s_silence = new float[Samples(MostSilence)];

        private readonly object _gate = new();
        private readonly Func<ISoundCapture> _open, _openPast;
        private volatile MediaSender[] _listeners = [];
        private bool _runs;
        /// <summary>The one that is to take the present one's
        /// place.</summary>
        private volatile ISoundCapture _next;

        // The thread's own.
        private ISoundCapture _capture;
        private RtpOpus _opus;
        private string _said;
        private bool _fills;
        /// <summary>The sound is not opened before that moment.</summary>
        private long _openAt;
        /// <summary>When the open one was found to be out of date, or
        /// 0.</summary>
        private long _changedAt;
        /// <summary>The moment up to which the viewers have sound, or 0 before
        /// there was any.</summary>
        private long _until;

        /// <param name="open">Test seam: what opens the PC's sound.</param>
        /// <param name="openPast">Test seam: what opens the sound that a mute
        /// does not silence.</param>
        internal PcSound(Func<ISoundCapture> open = null, Func<ISoundCapture> openPast = null)
            => (_open, _openPast) = (open ?? SoundCapture.Open, openPast ?? SoundCapture.OpenPastMute);

        /// <summary>Starts or ends the sound for one viewer.</summary>
        internal void Listen(MediaSender viewer, bool on)
        {
            lock (_gate)
            {
                _listeners = on ? [.. _listeners, viewer] : [.. _listeners.Where(l => l != viewer)];
                if (_runs || _listeners.Length == 0) return;
                _runs = true;
                new Thread(Run) { IsBackground = true, Name = "Remote Play sound", Priority = ThreadPriority.Highest }.Start();
            }
        }

        /// <summary>The PC's output is about to be muted, and its sound is
        /// silent for the viewers then too. A capture that hears past the mute
        /// takes the present one's place first. False when there is
        /// none.</summary>
        internal bool PassMute()
        {
            ISoundCapture past = null;
            try
            {
                past = _openPast();
                // The present one goes on until this one is ready.
                for (long ready = MediaClock.Now + Settling; _listeners.Length > 0 && MediaClock.Now < ready;) past.Read(PacketMillis);
                lock (_gate)
                {
                    if (_runs)
                    {
                        _next = past;
                        while (_runs && _next != null && Monitor.Wait(_gate, LongestHandover)) { }
                        if (_next == null) past = null;
                        _next = null;
                    }
                    return past == null || !_runs;
                }
            }
            catch (Exception e)
            {
                SdlDiagLog.WriteLine("REMOTE PLAY sound: no way past a mute: " + e.Message);
                return false;
            }
            finally { past?.Dispose(); }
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
                    Close(MediaClock.Now + (_capture != null ? Settling : Retry));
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
            long now = MediaClock.Now;
            if (_opus == null) (_opus, _until, _fills) = (new RtpOpus(Send), 0, false);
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
            if (_capture is { Changed: true })
            {
                // The present one goes on meanwhile.
                if (_changedAt == 0) _changedAt = now;
                if (now - _changedAt >= Settling) Close(now);
            }
            if (_capture == null && now >= _openAt) (_capture, _said) = (_open(), null);

            ReadOnlySpan<float> sound = default;
            if (_capture != null) sound = _capture.Read(PacketMillis);
            else Thread.Sleep(PacketMillis);
            now = MediaClock.Now;
            if (!sound.IsEmpty)
            {
                _opus.Push(sound, now - Length(sound.Length));
                (_until, _fills) = (now, false);
            }
            else if (_until != 0 && now - _until >= (_fills ? Packet : Gap))
            {
                long from = Math.Max(_until, now - MostSilence);
                int samples = Samples(now - from);
                _opus.Push(s_silence.AsSpan(0, samples), from);
                (_until, _fills) = (from + Length(samples), true);
            }
        }

        /// <summary>How many numbers so much time of sound has, in both
        /// channels together.</summary>
        private static int Samples(long time) => (int)(time * RtpOpus.SampleRate / MediaClock.Second) * RtpOpus.Channels;

        private static long Length(int samples) => samples / RtpOpus.Channels * MediaClock.Second / RtpOpus.SampleRate;

        private void Send(ReadOnlyMemory<byte> packet, long time)
        {
            foreach (var viewer in _listeners) viewer.SendAudio(packet, time);
        }
    }
}
