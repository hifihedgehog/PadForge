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

        private static readonly float[] s_silence = new float[Samples(MostSilence)];

        private readonly object _gate = new();
        private readonly Func<ISoundCapture> _open;
        private volatile MediaSender[] _listeners = [];
        private bool _runs;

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
        internal PcSound(Func<ISoundCapture> open = null) => _open = open ?? SoundCapture.Open;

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

        private void Run()
        {
            while (true)
            {
                if (_listeners.Length == 0)
                {
                    Close(0);
                    _opus = null;
                    lock (_gate) if (_listeners.Length == 0) { _runs = false; return; }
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
            if (_capture is { Changed: true })
            {
                // The present one goes on meanwhile.
                if (_changedAt == 0) _changedAt = now;
                if (now - _changedAt >= Settling) Close(now);
            }
            if (_capture == null && now >= _openAt) (_capture, _said) = (_open(), null);

            const int Millis = (int)(Packet / MediaClock.Millisecond);
            ReadOnlySpan<float> sound = default;
            if (_capture != null) sound = _capture.Read(Millis);
            else Thread.Sleep(Millis);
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
