using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Engine.Sound;
using PadForge.Services.RemotePlay.Sound;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// The sound of another PC on this PC's speaker. The speaker is open while
    /// sound comes and the user wants to hear it. A thread of its own opens and
    /// closes it, which can take a Bluetooth headset a second, and rests
    /// meanwhile. A PC without an output has the picture alone.
    ///
    /// <para>The other PC is asked for as many channels as the output has, or as
    /// the user wants. What comes is put onto the output's own channels
    /// (<see cref="SoundQueue"/>). Where more were put into fewer, it is kept
    /// within full scale. Then it is shaped as the user wants to hear this
    /// output, and then turned down.</para>
    ///
    /// <para>Windows has some headphones as 7.1. When the user picks stereo for
    /// one, its front pair plays that, and crossfeed is there as on any other
    /// headphone.</para>
    /// </summary>
    internal sealed class WatchSound : IDisposable
    {
        /// <summary>The speaker is closed after so long without a packet. The
        /// other PC sends silence too, so then it sends nothing at
        /// all.</summary>
        private const long Quiet = 2 * MediaClock.Second;

        /// <summary>Another output is ready to be heard by then.</summary>
        private const long Settling = 200 * MediaClock.Millisecond;

        /// <summary>The speaker is opened once in that time at most. A PC may
        /// have no output, one program may keep it to itself, and one that is
        /// broken stops as soon as it is open.</summary>
        private const long Retry = MediaClock.Second;

        /// <summary>After an output was unplugged, the next one is looked for so
        /// often until <see cref="Retry"/> is over. Windows may need a moment to
        /// pick it.</summary>
        private const long Soon = 50 * MediaClock.Millisecond;

        private readonly SpeakerMaker _open;
        private readonly Func<(string Id, string Name, int Channels)> _find;
        private readonly PlayedHere _here;
        private readonly Action<int> _ask;
        private readonly MediaWait _wait = new();
        private volatile Played _played;
        private volatile Heard _output = new(string.Empty, string.Empty, 0);
        private volatile int _channels;
        private volatile bool _on = true, _waitsForSound, _reshapes, _over;
        private long _came;
        private double _volume = 1;

        /// <summary>The volume the speaker's thread has reached.</summary>
        private float _reached;

        /// <summary>An output, as <see cref="Output"/> tells of it.</summary>
        private sealed record Heard(string Id, string Name, int Channels);

        /// <summary>What an open speaker plays.</summary>
        private sealed class Played(int channels)
        {
            internal readonly SoundQueue Queue = new(channels);
            internal readonly SoundLimiter Limiter = new(channels);
            internal readonly SoundShaper Shaper = new(RtpOpus.SampleRate, channels);
            /// <summary>A sound with more channels came for it. What fits it is
            /// played as loud as it came.</summary>
            internal volatile bool Mixes;
            internal int Channels => channels;

            /// <summary>It has more channels and plays stereo. The thread that
            /// plays goes over from one to the other.</summary>
            internal bool IsPair;
            internal readonly SoundShaper PairShaper = new(RtpOpus.SampleRate, RtpOpus.Channels);
            private readonly SoundLimiter _pairLimiter = new(RtpOpus.Channels);
            private float[] _pair = [];

            /// <summary>Makes stereo of the sound, shapes that, and gives it to the
            /// front pair.</summary>
            internal void Pair(Span<float> sound)
            {
                int length = sound.Length / channels * RtpOpus.Channels;
                if (_pair.Length < length) _pair = new float[length];
                var pair = _pair.AsSpan(0, length);
                SoundLayout.Fold(sound, channels, pair, RtpOpus.Channels);
                _pairLimiter.Process(pair);
                PairShaper.Process(pair);
                SoundLayout.Fold(pair, RtpOpus.Channels, sound, channels);
            }
        }

        // The thread's own.
        private ISpeaker _speaker;
        private string _said;
        private int _asked = RtpOpus.Channels;
        private (string Id, string Name, int Channels) _told = (string.Empty, string.Empty, 0);
        /// <summary>The speaker is not opened before that moment.</summary>
        private long _openAt;
        /// <summary>When the open one makes room for another, or 0.</summary>
        private long _leavesAt;
        /// <summary>When the open one was opened, and until when the next one is
        /// looked for every <see cref="Soon"/>.</summary>
        private long _openedAt, _hurriesUntil;

        /// <param name="open">Test seam: what opens the speaker.</param>
        /// <param name="here">Test seam: the windows that play here.</param>
        /// <param name="ask">Takes the number of channels that the other PC is to
        /// be asked for, each time it is another one. Stereo needs no word.
        /// Called on the speaker's thread.</param>
        /// <param name="find">Test seam: what looks for the output before the
        /// first sound.</param>
        public WatchSound(SpeakerMaker open = null, PlayedHere here = null, Action<int> ask = null, Func<(string Id, string Name, int Channels)> find = null)
        {
            (_open, _here, _ask) = (open ?? Speaker.Open, here ?? PlayedHere.Shared, ask);
            _find = find ?? (open == null ? Speaker.Find : null);
            new Thread(Run) { IsBackground = true, Name = "Remote Play speaker" }.Start();
        }

        /// <summary>Off closes the speaker.</summary>
        public bool On
        {
            get => _on;
            set
            {
                _on = value;
                _wait.Wake();
            }
        }

        /// <summary>From 0 to 1, for this sound alone. Windows' mixer does not
        /// change.</summary>
        public double Volume
        {
            get => Volatile.Read(ref _volume);
            set => Volatile.Write(ref _volume, Math.Clamp(value, 0, 1));
        }

        /// <summary>How many channels the user wants: 2, 6 or 8, or 0 for as many
        /// as the output has.</summary>
        public int Channels
        {
            get => _channels;
            set
            {
                if (value == _channels) return;
                _channels = value;
                _wait.Wake();
            }
        }

        /// <summary>How the user wants to hear the output with that ID, or null
        /// for as it comes. Called on the speaker's own thread.</summary>
        public Func<string, SoundShape> ShapeOf;

        /// <summary>Test seam: the time of the packets and of the
        /// speaker.</summary>
        internal Func<long> Clock = () => MediaClock.Now;

        /// <summary>The settings of the open output are others now. They are heard
        /// within a tenth of a second.</summary>
        public void Reshape()
        {
            _reshapes = true;
            _wait.Wake();
        }

        /// <summary>The ID of the output that plays or played last, its name, and
        /// how many channels it plays: 2, 6 or 8, and 2 when the user picked
        /// stereo. Empty before the first one.</summary>
        public (string Id, string Name, int Channels) Output
        {
            get
            {
                var output = _output;
                return (output.Id, output.Name, _channels == RtpOpus.Channels ? Math.Min(output.Channels, _channels) : output.Channels);
            }
        }

        /// <summary><see cref="Output"/> is another one. Raised on the speaker's
        /// thread.</summary>
        public event Action OutputChanged;

        /// <summary>One packet as it came.</summary>
        public void Put(LinkSound sound)
        {
            Volatile.Write(ref _came, MediaClock.Now);
            if (_played is { } played)
            {
                if (sound.Channels > played.Channels) played.Mixes = true;
                played.Queue.Put(sound.Sequence, sound.Opus, Clock(), sound.IsFirst, sound.Channels);
            }
            if (!_on || !_waitsForSound) return;
            _waitsForSound = false;
            _wait.Wake();
        }

        /// <summary>It returns at once, and the speaker is closed a moment
        /// later.</summary>
        public void Dispose()
        {
            _over = true;
            _wait.Wake();
        }

        private void Run()
        {
            // The first request can say then how many channels this PC plays, and the settings of its output can be seen.
            try { if (_find?.Invoke() is { Id.Length: > 0 } found) Take(found); }
            catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY speaker: no output yet: " + e.Message); }
            while (!_over)
            {
                try { Turn(); }
                catch (Exception e)
                {
                    if (e.Message != _said) SdlDiagLog.WriteLine("REMOTE PLAY speaker: " + (_said = e.Message));
                    Close();
                }
            }
            Close();
            _here.Set(this, false);
            _wait.Dispose();
        }

        private void Turn()
        {
            long now = MediaClock.Now, end = Volatile.Read(ref _came) + Quiet;
            bool wanted = _on && now < end;
            Tell();
            if (_reshapes)
            {
                _reshapes = false;
                Shape(_played);
            }
            if (_speaker is { Changed: true } && _leavesAt == 0) _leavesAt = Math.Max(now + Settling, _openAt); // it goes on meanwhile
            if (_speaker is { Unplugged: true } && now - _openedAt > Retry) (_leavesAt, _hurriesUntil) = (now, now + Retry); // it does not
            if (_speaker != null && (!wanted || _leavesAt != 0 && now >= _leavesAt)) Close();
            // Said until the speaker is closed, and before it opens, so that the capture without it starts as early as it can. A linked PC
            // that listens already still gets the first quarter of a second.
            _here.Set(this, wanted);
            if (!wanted)
            {
                _waitsForSound = true;
                _wait.Rest();
                return;
            }
            if (_speaker == null && now >= _openAt)
            {
                _openAt = now + (now < _hurriesUntil ? Soon : Retry);
                Played played = null;
                _speaker = _open(output => Play(Volatile.Read(ref played), output), _wait.Wake);
                Take(_speaker.Output);
                var ready = new Played(_output.Channels);
                Shape(ready);
                Volatile.Write(ref played, ready);
                _played = ready;
                _speaker.Start();
                (_openedAt, _openAt, _hurriesUntil, _said) = (now, now + Retry, 0, null);
            }
            _wait.Until(_speaker == null ? _openAt : _leavesAt != 0 ? _leavesAt : end);
        }

        private void Close()
        {
            var speaker = _speaker;
            (_speaker, _played, _leavesAt) = (null, null, 0);
            speaker?.Dispose();
        }

        private void Take((string Id, string Name, int Channels) output)
        {
            _output = new Heard(output.Id, output.Name, output.Channels);
            Tell();
        }

        /// <summary>Tells the window of another output, and the other PC how many
        /// channels it is to send.</summary>
        private void Tell()
        {
            if (Output is var output && output != _told)
            {
                _told = output;
                OutputChanged?.Invoke();
            }
            int channels = _channels != 0 ? _channels : _output.Channels != 0 ? _output.Channels : RtpOpus.Channels;
            if (channels == _asked) return;
            _asked = channels;
            _ask?.Invoke(channels);
        }

        /// <summary>Gives the sound the shape that belongs to its
        /// output.</summary>
        private void Shape(Played played)
        {
            if (played == null) return;
            try
            {
                var shape = ShapeOf?.Invoke(_output.Id);
                played.Shaper.Set(shape);
                played.PairShaper.Set(shape);
            }
            catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY speaker: no shape: " + e); } // it goes on as before
        }

        /// <summary>Called on the speaker's thread.</summary>
        private void Play(Played played, Span<float> output)
        {
            if (played == null)
            {
                output.Clear();
                return;
            }
            played.Queue.Take(output, Clock());
            bool goesOver = (played.Channels > RtpOpus.Channels && _channels == RtpOpus.Channels) != played.IsPair;
            if (played.IsPair) played.Pair(output);
            else
            {
                if (played.Mixes) played.Limiter.Process(output);
                if (played.Shaper.Active) played.Shaper.Process(output);
            }
            if (goesOver) played.IsPair = !played.IsPair;
            // Where stereo takes the place of all channels, or they take its place, the sound goes down and comes up again.
            float from = _reached, to = goesOver ? 0 : (float)Volume;
            _reached = to;
            if (from == 1 && to == 1) return;
            // Another volume at once would be a click.
            for (int i = 0; i < output.Length; i++) output[i] *= from + (to - from) * i / output.Length;
        }
    }
}
