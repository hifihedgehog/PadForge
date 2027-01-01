using System;
using System.Collections.Generic;
using PadForge.Engine.Sound;

namespace PadForge.Common.Input
{
    /// <summary>The per-sink chain: crossfeed, then EQ, then the limiter.
    ///
    /// <para>The order is fixed and it matters. Crossfeed is a stereo-field
    /// operation and belongs on the signal before it is tone-shaped. The
    /// limiter goes last because it exists to catch what the EQ added, and it
    /// is the last thing between this chain and the Opus encoder.</para>
    ///
    /// <para>Owned by the Sink, configured off the audio thread from the
    /// per-device config, and called from SinkSource.Read after the macro,
    /// loopback and persona sources have been summed.</para></summary>
    internal sealed class MirrorChain
    {
        private readonly CrossfeedStage _cf = new();
        private readonly ParametricEqStage _eq = new();
        private readonly LimiterStage _lim = new();
        private volatile float _preamp = 1f;
        private volatile bool _any;

        public bool Active => _any;

        /// <summary>Brings every stage to these settings. Off the audio
        /// thread, at the config refresh cadence, never per read. That is every
        /// five seconds and mostly with the same settings as before, so a stage
        /// that has them already keeps what it heard.</summary>
        public void Configure(int crossfeedLevel, bool speakerPath,
                              IReadOnlyList<EqBand> bands, float preampDb,
                              bool limiterOn, float ceiling, int sampleRate,
                              float customCutHz = 700f, float customFeedDb = 4.5f)
        {
            // Crossfeed is skipped outright on the speaker paths. It would be
            // harmless there (a mono downmix stays mono through it) but it
            // would still cost four filters a sample to accomplish nothing.
            _cf.SetParams(speakerPath ? CrossfeedStage.Off : crossfeedLevel, sampleRate, customCutHz, customFeedDb);
            _eq.SetBands(bands, sampleRate);
            _lim.SetParams(limiterOn, ceiling, sampleRate);
            _preamp = preampDb == 0f ? 1f : (float)Math.Pow(10.0, Math.Clamp(preampDb, -30f, 12f) / 20.0);
            _any = _cf.Active || _eq.Active || _lim.Active || _preamp != 1f;
        }

        public void Reset()
        {
            _cf.Reset(); _eq.Reset(); _lim.Reset();
        }

        public void Process(Span<float> buf, int frames)
        {
            if (!_any || frames <= 0) return;
            float pre = _preamp;
            if (pre != 1f)
            {
                for (int i = 0, n = frames * 2; i < n; i++) buf[i] *= pre;
            }
            _cf.Process(buf, frames);
            _eq.Process(buf, frames);
            _lim.Process(buf, frames);
        }
    }
}
