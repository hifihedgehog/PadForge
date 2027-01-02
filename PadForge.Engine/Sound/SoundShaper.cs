using System;

namespace PadForge.Engine.Sound
{
    /// <summary>
    /// Changes a sound as a <see cref="SoundShape"/> says: the preamp, then
    /// crossfeed, the equalizer, and the limiter behind all of them. Another
    /// thread may hand over new settings at any moment.
    ///
    /// <para>It adds no delay. What goes in comes out in the same call, sample
    /// for sample at its place.</para>
    ///
    /// <para>The preamp and the equalizer work on each channel, the low one
    /// too, so all of them keep their level against each other. Crossfeed is
    /// for the two channels of a headphone and for nothing else. The limiter
    /// takes one gain for all channels from the loudest of them, so that
    /// nothing moves to another place.</para>
    ///
    /// <para>New settings come in over 20 ms. Meanwhile the sound goes through
    /// the old filters and through the new ones, and from one to the other.
    /// The sound's thread takes no lock and allocates nothing: whoever brings
    /// the settings makes the filters, and hands them over in one
    /// step.</para>
    /// </summary>
    public sealed class SoundShaper
    {
        private const double TurnSeconds = 0.02;

        /// <summary>So many frames go through the filters at once, enough for
        /// the 10 ms that an output takes at a time. After each part the filters
        /// drop what is too small to hear.</summary>
        private const int PartFrames = 512;

        private readonly bool _controller;
        private readonly int _turnFrames;
        private readonly object _setting = new();
        private Settings _settings;

        /// <summary>What was set last. The sound's thread goes over to it as
        /// soon as it has come all the way to the one before.</summary>
        private volatile Chain _wanted;
        private volatile bool _forget;

        // Only the sound's thread writes these.
        private volatile Chain _now;
        private volatile Chain _before;
        private readonly float[] _old;
        private int _turned;

        /// <param name="rate">Samples a second.</param>
        /// <param name="channels">In one frame: 2, 6 or 8, in the order of
        /// Windows.</param>
        /// <param name="controller">The sound is a controller's. There each
        /// filter's result is rounded to single precision, as NAudio's
        /// BiQuadFilter does it, and a band at half the rate and above plays at
        /// the highest frequency that a band may have. The equalizers that users
        /// have saved for their controllers are made for that sound.</param>
        public SoundShaper(int rate, int channels, bool controller = false)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
            (Rate, Channels, _controller) = (rate, channels, controller);
            _turnFrames = Math.Max(1, (int)(rate * TurnSeconds));
            _old = new float[PartFrames * channels];
            _settings = Settings.Of(null, channels);
            _now = _wanted = new Chain(_settings, rate, channels, controller);
        }

        public int Rate { get; }
        public int Channels { get; }

        /// <summary>Whether it changes anything. While it does not, a caller
        /// may leave <see cref="Process"/> out.</summary>
        public bool Active => _wanted.Changes || _now != _wanted || _before != null;

        /// <param name="shape">Read now, so a change of it later does nothing.
        /// Null leaves the sound as it comes.</param>
        public void Set(SoundShape shape)
        {
            var settings = Settings.Of(shape, Channels);
            lock (_setting)
            {
                if (settings == _settings) return;
                _settings = settings;
                _wanted = new Chain(settings, Rate, Channels, _controller);
            }
        }

        /// <param name="samples">Whole frames, one channel after the
        /// other.</param>
        public void Process(Span<float> samples)
        {
            bool active = Active;
            if (_forget)
            {
                _forget = false;
                _before = null;
                _now.Forget();
            }
            while (samples.Length >= Channels)
            {
                var wanted = _wanted;
                if (_before == null && _now != wanted)
                {
                    wanted.GoOnFrom(_now);
                    _turned = 0;
                    _before = _now;
                    _now = wanted;
                }
                int frames = Math.Min(samples.Length / Channels, _before == null ? PartFrames : Math.Min(PartFrames, _turnFrames - _turned));
                var part = samples[..(frames * Channels)];
                if (_before == null) _now.Process(part);
                else Turn(part);
                samples = samples[part.Length..];
            }
            // A caller may leave the sound that follows out of here, so what is set later does not go on from this one. By then
            // another may play, or none.
            if (active && !Active) _now.Forget();
        }

        /// <summary>Forgets the sound that was there before. Any thread may
        /// say it.</summary>
        public void Reset() => _forget = true;

        private void Turn(Span<float> part)
        {
            var old = _old.AsSpan(0, part.Length);
            part.CopyTo(old);
            _before.Process(old);
            _now.Process(part);
            for (int i = 0; i < part.Length;)
            {
                float way = ++_turned / (float)_turnFrames;
                way *= way * (3 - 2 * way);
                for (int channel = 0; channel < Channels; channel++, i++) part[i] = old[i] + (part[i] - old[i]) * way;
            }
            if (_turned == _turnFrames) _before = null;
        }

        /// <summary>What can be heard of a shape. Two that sound the same are
        /// equal.</summary>
        private readonly record struct Settings(double PreampDb, string Bands, int Crossfeed, float CutHz, float FeedDb, float Ceiling)
        {
            public static Settings Of(SoundShape shape, int channels)
            {
                if (shape == null) return new Settings(0, string.Empty, CrossfeedStage.Off, 0, 0, 0);
                int crossfeed = channels == 2 && shape.CrossfeedLevel is > CrossfeedStage.Off and <= CrossfeedStage.MaxLevel ? shape.CrossfeedLevel : CrossfeedStage.Off;
                bool custom = crossfeed == CrossfeedStage.Custom;
                return new Settings(
                    shape.EqEnabled && double.IsFinite(shape.EqPreampDb) ? Math.Clamp(shape.EqPreampDb, SoundShape.MinPreampDb, SoundShape.MaxPreampDb) : 0,
                    shape.EqEnabled ? shape.EqBands ?? string.Empty : string.Empty,
                    crossfeed,
                    custom ? shape.CrossfeedCutHz : 0,
                    custom ? (float)(double.IsFinite(shape.CrossfeedFeedDb) ? shape.CrossfeedFeedDb : SoundShape.DefaultCrossfeedFeedDb) : 0,
                    shape.LimiterEnabled ? Math.Clamp(shape.LimiterCeiling, SoundShape.MinLimiterCeiling, 100) / 100f : 0);
            }
        }

        /// <summary>The settings as filters, and what these have
        /// heard.</summary>
        private sealed class Chain
        {
            private readonly int _channels;
            private readonly float _preamp;
            private readonly CrossfeedStage _crossfeed = new();
            private readonly EqFilters _filters;
            private readonly LimiterStage _limiter;

            public Chain(Settings settings, int rate, int channels, bool controller)
            {
                _channels = channels;
                _preamp = (float)Math.Pow(10, settings.PreampDb / 20);
                _crossfeed.SetParams(settings.Crossfeed, rate, settings.CutHz, settings.FeedDb);
                var bands = EqBandCodec.Decode(settings.Bands);
                if (!controller) bands.RemoveAll(band => band.IsAbove(rate));
                _filters = new EqFilters(EqFilters.Of(bands, rate), channels, single: controller);
                _limiter = new LimiterStage(channels);
                _limiter.SetParams(settings.Ceiling > 0, settings.Ceiling, rate);
                Changes = _preamp != 1 || _crossfeed.Active || _filters.Count > 0 || _limiter.Active;
            }

            public bool Changes { get; }

            public void GoOnFrom(Chain before)
            {
                _crossfeed.GoOnFrom(before._crossfeed);
                _filters.GoOnFrom(before._filters);
                _limiter.GoOnFrom(before._limiter);
            }

            public void Forget()
            {
                _crossfeed.Reset();
                _filters.Forget();
                _limiter.Reset();
            }

            public void Process(Span<float> samples)
            {
                int frames = samples.Length / _channels;
                if (_preamp != 1)
                    foreach (ref float v in samples) v *= _preamp;
                _crossfeed.Process(samples, frames);
                _filters.Process(samples);
                _limiter.Process(samples, frames);
            }
        }
    }
}
