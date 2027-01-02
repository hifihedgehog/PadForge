using System;
using PadForge.Engine.Sound;

namespace PadForge.Common.Input
{
    /// <summary>The per-sink chain: the preamp, crossfeed, then EQ, then the
    /// limiter.
    ///
    /// <para>The order is fixed and it matters. Crossfeed is a stereo-field
    /// operation and belongs on the signal before it is tone-shaped. The
    /// limiter goes last because it exists to catch what the EQ added, and it
    /// is the last thing between this chain and the Opus encoder.</para>
    ///
    /// <para>The work is done by the <see cref="SoundShaper"/> that shapes
    /// Remote Play's sound too, so new settings come in over 20 ms.</para>
    ///
    /// <para>Owned by the Sink, configured off the audio thread from the
    /// per-device config, and called from SinkSource.Read after the macro,
    /// loopback and persona sources have been summed.</para></summary>
    internal sealed class MirrorChain
    {
        private readonly SoundShaper _shaper;

        /// <summary>Filled anew for each call of <see cref="Configure"/>. An
        /// equalizer that is off has no bands and a preamp of 0 there.</summary>
        private readonly SoundShape _shape = new() { EqEnabled = true };

        /// <param name="rate">Samples a second. The filters are made for it, so
        /// a sound of another rate needs another chain.</param>
        public MirrorChain(int rate) => _shaper = new SoundShaper(rate, 2, controller: true);

        /// <summary>While this is false there is nothing to do, and the audio
        /// thread passes the chain over.</summary>
        public bool Active => _shaper.Active;

        /// <summary>Brings the chain to these settings. Only the audio worker
        /// calls it, at the config refresh cadence, never per read. That is every
        /// five seconds and mostly with the same settings as before, which make
        /// nothing new.</summary>
        /// <param name="bands">As EqBandCodec writes them.</param>
        /// <param name="ceiling">In percent of full scale.</param>
        public void Configure(int crossfeedLevel, bool speakerPath,
                              string bands, float preampDb,
                              bool limiterOn, int ceiling,
                              int customCutHz = SoundShape.DefaultCrossfeedCutHz,
                              double customFeedDb = SoundShape.DefaultCrossfeedFeedDb)
        {
            // Crossfeed is skipped outright on the speaker paths. It would be
            // harmless there (a mono downmix stays mono through it) but it
            // would still cost four filters a sample to accomplish nothing.
            _shape.CrossfeedLevel = speakerPath ? CrossfeedStage.Off : crossfeedLevel;
            (_shape.CrossfeedCutHz, _shape.CrossfeedFeedDb) = (customCutHz, customFeedDb);
            (_shape.EqBands, _shape.EqPreampDb) = (bands, preampDb);
            (_shape.LimiterEnabled, _shape.LimiterCeiling) = (limiterOn, ceiling);
            _shaper.Set(_shape);
        }

        /// <summary>Forgets the sound that was there before, from any
        /// thread.</summary>
        public void Reset() => _shaper.Reset();

        public void Process(Span<float> buf, int frames) => _shaper.Process(buf[..(frames * 2)]);
    }
}
