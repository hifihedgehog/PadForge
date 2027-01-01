using System;
using System.Collections.Generic;

namespace PadForge.Engine.Sound
{
    /// <summary>Parametric EQ for a stereo sound (#347).
    ///
    /// <para>Filters are built off the audio thread and swapped in by one
    /// reference, so a band edit can never tear a filter mid-frame or click
    /// from a half-applied coefficient set.</para></summary>
    public sealed class ParametricEqStage : ISoundStage
    {
        /// <summary>The bands that were set last.</summary>
        private volatile EqFilters _filters = Make([]);
        private volatile bool _forget;

        /// <summary>The ones the sound goes through. The audio thread's
        /// own.</summary>
        private EqFilters _running = Make([]);

        public bool Active => _filters.Count > 0;

        /// <summary>The same bands again change nothing. Other ones go on from
        /// what the ones before them heard, because filters that have heard
        /// nothing would make the sound jump.</summary>
        public void SetBands(IReadOnlyList<EqBand> bands, int sampleRate)
        {
            var filters = EqFilters.Of(bands, sampleRate);
            if (!_filters.Has(filters)) _filters = Make(filters);
        }

        /// <summary>Each filter's result is rounded to single precision, as
        /// NAudio's BiQuadFilter does it. So a controller sounds sample for
        /// sample as it did with that one, except for the shelves, whose Q it
        /// took for a slope.</summary>
        private static EqFilters Make(Biquad[] filters) => new EqFilters(filters, 2, single: true);

        /// <summary>Takes hold with the next samples.</summary>
        public void Reset() => _forget = true;

        public void Process(Span<float> buf, int frames)
        {
            var filters = _filters;
            if (filters != _running)
            {
                filters.GoOnFrom(_running);
                _running = filters;
            }
            if (_forget)
            {
                _forget = false;
                filters.Forget();
            }
            filters.Process(buf[..(frames * 2)]);
        }
    }
}
