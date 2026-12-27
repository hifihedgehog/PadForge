using System;

namespace PadForge.Engine.Haptics
{
    /// <summary>
    /// The game's haptic samples between the thread they arrive on and the
    /// thread that plays them. A game's transfer brings 10 or 20 ms at
    /// once and a pad takes a few at a time, so a little waits here. The
    /// ring keeps that little small: it watches the lowest level it reaches
    /// between two transfers, lets go of what lies above
    /// <see cref="CushionFrames"/> while the samples are silent, and blends
    /// it away when they are not silent for long.
    ///
    /// <para>One writer and one reader. The lock is held for a copy of a
    /// few hundred samples and for nothing else.</para>
    /// </summary>
    public sealed class HapticPlayoutRing
    {
        /// <summary>The rate of a DualSense's audio.</summary>
        public const int Rate = 48000;

        /// <summary>A sample below this, of 32768, is silence (-54 dB).</summary>
        public const int SilentBelow = 64;

        private const int Capacity = 1 << 14;                        // 341 ms
        private const int Mask = Capacity - 1;
        private const int LeastCushion = Rate / 500;                 // 2 ms
        private const int MostCushion = Rate / 100;                  // 10 ms
        private const int CushionStep = Rate / 1000;                 // 1 ms
        private const int MostWaiting = Rate / 25;                   // 40 ms
        private const int Slack = Rate / 1000;                       // 1 ms
        private const int FirstWindow = Rate / 10, Window = Rate / 2;
        private const int WorthBlending = Rate / 100;                // 10 ms
        private const int BlendAfter = Rate;                         // 1 s without a silence to use
        private const int RampFrames = Rate / 1000;
        private const long ShortGap = 40 * RemotePlay.Media.MediaClock.Millisecond;

        private readonly short[] _samples = new short[Capacity * 2];
        private readonly object _gate = new();
        private long _written, _read;
        private long _lastWrite = long.MinValue / 2, _lastFelt = long.MinValue / 2, _drySince;
        private bool _playing, _dry = true;
        private int _transfer = Rate / 100;                          // how much the writer brings at once
        private int _cushion = LeastCushion, _low = int.MaxValue, _seen, _window = FirstWindow, _spare, _spareSince, _ramp;
        private readonly (long At, int Frames)[] _came = new (long, int)[8];
        private int _cameTurn;
        private float _holdLeft, _holdRight;

        /// <summary>What stays behind each read, in frames. It grows by a
        /// millisecond each time the ring ran dry in the middle of an
        /// effect, up to ten.</summary>
        public int CushionFrames { get { lock (_gate) return _cushion; } }

        public int Level { get { lock (_gate) return (int)(_written - _read); } }

        /// <summary>When the last samples arrived, silent or not.</summary>
        public long LastWrite { get { lock (_gate) return _lastWrite; } }

        /// <summary>When samples to feel last arrived.</summary>
        public long LastFelt { get { lock (_gate) return _lastFelt; } }

        /// <summary>Times the ring ran dry within an effect.</summary>
        public int Gaps { get; private set; }

        /// <summary>One window of stereo samples at 48 kHz, on the writer's
        /// thread. True when there is something in it to feel. While nobody
        /// plays, silence is let go of and the samples from the first felt
        /// one on wait.</summary>
        public bool Write(ReadOnlySpan<short> stereo, long now)
        {
            int frames = stereo.Length / 2;
            if (frames == 0) return false;
            bool felt = false;
            foreach (short s in stereo)
                if (s >= SilentBelow || s <= -SilentBelow) { felt = true; break; }
            lock (_gate)
            {
                _lastWrite = now;
                _transfer = frames;
                if (felt) _lastFelt = now;
                if (!_playing && !felt && _written == _read) return false;
                if (frames > Capacity)
                {
                    stereo = stereo.Slice((frames - Capacity) * 2);
                    frames = Capacity;
                }
                long over = _written + frames - _read - Capacity;
                if (over > 0) _read += over;                          // the oldest go
                int at = (int)(_written & Mask) * 2, first = Math.Min(stereo.Length, _samples.Length - at);
                stereo.Slice(0, first).CopyTo(_samples.AsSpan(at));
                stereo.Slice(first).CopyTo(_samples);
                _written += frames;
                _cameTurn = (_cameTurn + 1) % _came.Length;
                _came[_cameTurn] = (now, frames);
            }
            return felt;
        }

        /// <summary>The reader is about to play. Of what has waited, the
        /// newest 40 ms stay.</summary>
        public void Begin()
        {
            lock (_gate)
            {
                _playing = true;
                long over = _written - _read - MostWaiting;
                if (over > 0) _read += over;
                _low = int.MaxValue;
                _seen = _spare = _spareSince = 0;
                _window = FirstWindow;
                _dry = true;
            }
        }

        /// <summary>The reader stops. What is left belongs to an effect
        /// that is over.</summary>
        public void End()
        {
            lock (_gate)
            {
                _playing = false;
                _read = _written;
                _dry = true;
                _holdLeft = _holdRight = 0f;
            }
        }

        /// <summary>The next frames as floats from -1 to 1. It always fills
        /// <paramref name="stereo"/>: with nothing waiting the last sample
        /// dies away, which a hard cut to zero would turn into a
        /// knock.</summary>
        public void Read(Span<float> stereo, long now) => Read(stereo, now, 1, now);

        /// <summary>The same for a reader that takes several blocks at
        /// once. <paramref name="atOnce"/> reads of this size, this one
        /// included, would be done at the time <paramref name="even"/> by
        /// its clock, and from there on it reads as fast as the samples
        /// play. That time lies ahead while it fills a buffer, and behind
        /// when it comes late. What arrived since then will not be there
        /// when it is on time again.</summary>
        public void Read(Span<float> stereo, long now, int atOnce, long even)
        {
            int frames = stereo.Length / 2;
            lock (_gate)
            {
                int level = (int)(_written - _read);
                if (_dry && level > 0)
                {
                    // After a pause, playing goes on once what waits lasts
                    // until the next transfer. That is the cushion after
                    // the first one arrived.
                    if (!Lasts(level, frames * atOnce, even, now)) level = 0;
                    else
                    {
                        _dry = false;
                        _ramp = RampFrames;
                    }
                }

                int take = Math.Min(level, frames);
                if (_spare >= WorthBlending && _spareSince >= BlendAfter && level >= _spare + frames)
                {
                    Blend(stereo, frames);
                    take = frames;
                }
                else Copy(stereo, take);

                for (int i = 0; i < take && _ramp > 0; i++, _ramp--)
                {
                    float up = 1f - _ramp / (float)RampFrames;
                    stereo[i * 2] = stereo[i * 2] * up + _holdLeft;
                    stereo[i * 2 + 1] = stereo[i * 2 + 1] * up + _holdRight;
                    Fade();
                }
                if (take < frames)
                {
                    if (!_dry)
                    {
                        _dry = true;
                        _drySince = now;
                        if (now - _lastFelt < ShortGap && now - _lastWrite < ShortGap)
                        {
                            Gaps++;
                            _cushion = Math.Min(MostCushion, _cushion + CushionStep);
                        }
                    }
                    if (take > 0 && _ramp == 0)
                    {
                        _holdLeft = stereo[take * 2 - 2];
                        _holdRight = stereo[take * 2 - 1];
                    }
                    for (int i = take; i < frames; i++)
                    {
                        Fade();
                        stereo[i * 2] = _holdLeft;
                        stereo[i * 2 + 1] = _holdRight;
                    }
                    if (now - _drySince > ShortGap) _window = FirstWindow;
                    _low = int.MaxValue;
                    _seen = _spare = _spareSince = 0;
                    return;
                }
                KeepSmall(frames, Math.Min(now, even));
            }
        }

        /// <summary>Whether what waits lasts until the writer's next
        /// transfer, with the cushion to spare, when the next
        /// <paramref name="frames"/> have left by <paramref name="even"/>
        /// and what follows them leaves as fast as it plays. The end of an
        /// effect, with no transfer behind it, always does.</summary>
        private bool Lasts(int level, int frames, long even, long now)
        {
            if (now - _lastWrite >= ShortGap) return true;
            long due = _transfer - (even - _lastWrite) * Rate / RemotePlay.Media.MediaClock.Second;
            return level - frames - Math.Max(0, due) >= _cushion;
        }

        private void Fade()
        {
            _holdLeft *= 0.96f;
            _holdRight *= 0.96f;
            if (_holdLeft < 1e-4f && _holdLeft > -1e-4f) _holdLeft = 0f;
            if (_holdRight < 1e-4f && _holdRight > -1e-4f) _holdRight = 0f;
        }

        private void Copy(Span<float> stereo, int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                int at = (int)((_read + i) & Mask) * 2;
                stereo[i * 2] = _samples[at] / 32768f;
                stereo[i * 2 + 1] = _samples[at + 1] / 32768f;
            }
            _read += frames;
        }

        /// <summary>Reads across the spare frames: from the samples due now
        /// into the ones that lie <see cref="_spare"/> later.</summary>
        private void Blend(Span<float> stereo, int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                float later = (i + 1f) / (frames + 1), now = 1f - later;
                int a = (int)((_read + i) & Mask) * 2, b = (int)((_read + _spare + i) & Mask) * 2;
                stereo[i * 2] = (_samples[a] * now + _samples[b] * later) / 32768f;
                stereo[i * 2 + 1] = (_samples[a + 1] * now + _samples[b + 1] * later) / 32768f;
            }
            _read += _spare + frames;
            _spare = _spareSince = 0;
        }

        /// <summary>After a read that was <paramref name="due"/> then: what
        /// the lowest level of the last window left above the cushion goes,
        /// as soon as it is silent.</summary>
        private void KeepSmall(int frames, long due)
        {
            int level = (int)(_written - _read), onTime = level;
            for (int i = 0; i < _came.Length; i++)
                if (_came[i].At > due) onTime -= _came[i].Frames;
            if (onTime < _low) _low = Math.Max(0, onTime);
            _seen += frames;
            if (_seen >= _window)
            {
                int spare = _low - _cushion;
                if (spare <= Slack) _spare = _spareSince = 0;
                else _spare = spare;
                _low = int.MaxValue;
                _seen = 0;
                _window = Window;
            }
            if (_spare == 0) return;
            _spareSince += frames;
            int silent = 0, most = Math.Min(_spare, level);
            while (silent < most)
            {
                int at = (int)((_read + silent) & Mask) * 2;
                if (_samples[at] >= SilentBelow || _samples[at] <= -SilentBelow
                    || _samples[at + 1] >= SilentBelow || _samples[at + 1] <= -SilentBelow) break;
                silent++;
            }
            if (silent == 0) return;
            _read += silent;
            _spare -= silent;
            if (_low != int.MaxValue) _low = Math.Max(0, _low - silent);
            if (_spare == 0) _spareSince = 0;
        }
    }
}
