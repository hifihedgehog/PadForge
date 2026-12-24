using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Sound;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// The sound of another PC on this PC's speaker. The speaker is open while
    /// sound comes and the user wants to hear it. A thread of its own opens and
    /// closes it, which can take a Bluetooth headset a second, and rests
    /// meanwhile. A PC without an output has the picture alone.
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

        private readonly SpeakerMaker _open;
        private readonly PlayedHere _here;
        private readonly MediaWait _wait = new();
        private volatile SoundQueue _queue;
        private volatile bool _on = true, _waitsForSound, _over;
        private long _came;
        private double _volume = 1;

        /// <summary>The volume the speaker's thread has reached.</summary>
        private float _reached;

        // The thread's own.
        private ISpeaker _speaker;
        private string _said;
        /// <summary>The speaker is not opened before that moment.</summary>
        private long _openAt;
        /// <summary>When the open one makes room for another, or 0.</summary>
        private long _leavesAt;

        /// <param name="open">Test seam: what opens the speaker.</param>
        /// <param name="here">Test seam: the windows that play here.</param>
        public WatchSound(SpeakerMaker open = null, PlayedHere here = null)
        {
            (_open, _here) = (open ?? Speaker.Open, here ?? PlayedHere.Shared);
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

        /// <summary>One packet as it came.</summary>
        public void Put(LinkSound sound)
        {
            long now = MediaClock.Now;
            Volatile.Write(ref _came, now);
            _queue?.Put(sound.Sequence, sound.Opus, now, sound.IsFirst);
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
            if (_speaker is { Changed: true } && _leavesAt == 0) _leavesAt = Math.Max(now + Settling, _openAt); // it goes on meanwhile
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
                _openAt = now + Retry;
                var queue = new SoundQueue();
                _speaker = _open(output => Play(queue, output), _wait.Wake);
                (_queue, _said) = (queue, null);
            }
            _wait.Until(_speaker == null ? _openAt : _leavesAt != 0 ? _leavesAt : end);
        }

        private void Close()
        {
            var speaker = _speaker;
            (_speaker, _queue, _leavesAt) = (null, null, 0);
            speaker?.Dispose();
        }

        /// <summary>Called on the speaker's thread.</summary>
        private void Play(SoundQueue queue, Span<float> output)
        {
            queue.Take(output, MediaClock.Now);
            float from = _reached, to = (float)Volume;
            _reached = to;
            if (from == 1 && to == 1) return;
            // Another volume at once would be a click.
            for (int i = 0; i < output.Length; i++) output[i] *= from + (to - from) * i / output.Length;
        }
    }
}
