using System;
using System.Collections.Generic;

namespace PadForge.Engine.Sound
{
    /// <summary>
    /// The bands of an equalizer as filters, one behind the other, for any
    /// number of channels. What one filter gives is what the next one hears,
    /// so the last two samples are kept once for each place between two of
    /// them (the cookbook's direct form 1).
    /// </summary>
    internal sealed class EqFilters
    {
        private readonly Biquad[] _filters;
        private readonly int _channels;
        private readonly bool _single;

        /// <summary>For each channel, and in it for each place from the input
        /// to the output, the last sample and the one before it.</summary>
        private readonly double[] _history;

        /// <param name="single">Each filter's result is rounded to single
        /// precision before it goes on.</param>
        public EqFilters(Biquad[] filters, int channels, bool single = false)
        {
            (_filters, _channels, _single) = (filters, channels, single);
            _history = new double[channels * (filters.Length + 1) * 2];
        }

        public int Count => _filters.Length;

        /// <summary>The filters of the bands that change the sound. A band of
        /// 0 dB does not, so it costs nothing.</summary>
        public static Biquad[] Of(IReadOnlyList<EqBand> bands, int rate)
        {
            if (bands == null || rate < 1) return [];
            var filters = new List<Biquad>(bands.Count);
            foreach (var band in bands)
            {
                if (band is not { Enabled: true } || EqBand.HasGain(band.Type) && Math.Abs(band.GainDb) < 0.01f) continue;
                filters.Add(Biquad.Of(band, rate));
            }
            return filters.ToArray();
        }

        /// <summary>Whether its filters are these.</summary>
        public bool Has(ReadOnlySpan<Biquad> filters) => filters.SequenceEqual(_filters);

        /// <summary>Begins where the one before it stands. A place that both
        /// have keeps its two samples. A filter that is new begins as though it
        /// had let everything through until now.</summary>
        public void GoOnFrom(EqFilters before)
        {
            int step = (_filters.Length + 1) * 2, steps = (before._filters.Length + 1) * 2;
            for (int channel = 0; channel < _channels; channel++)
                for (int at = 0; at < step; at += 2)
                    before._history.AsSpan(channel * steps + Math.Min(at, steps - 2), 2).CopyTo(_history.AsSpan(channel * step + at, 2));
        }

        public void Forget() => Array.Clear(_history);

        /// <param name="samples">Whole frames, one channel after the other,
        /// changed in place.</param>
        public void Process(Span<float> samples)
        {
            int step = (_filters.Length + 1) * 2;
            if (_filters.Length == 0)
            {
                // What the first filter that comes will have heard.
                for (int i = Math.Max(0, samples.Length - 2 * _channels); i < samples.Length; i++)
                {
                    int at = i % _channels * step;
                    (_history[at], _history[at + 1]) = (samples[i], _history[at]);
                }
                return;
            }
            for (int channel = 0; channel < _channels; channel++)
            {
                var history = _history.AsSpan(channel * step, step);
                for (int i = channel; i < samples.Length; i += _channels) samples[i] = (float)Next(samples[i], history);
                // A filter's tail would go on into numbers so small that the processor takes a hundred times as long for each, and one
                // sample that is no number would never leave.
                foreach (ref double v in history)
                    if (!double.IsFinite(v) || Math.Abs(v) < 1e-20) v = 0;
            }
        }

        private double Next(double x, Span<double> history)
        {
            double x1 = history[0], x2 = history[1];
            (history[0], history[1]) = (x, x1);
            for (int i = 0, at = 2; i < _filters.Length; i++, at += 2)
            {
                ref readonly var f = ref _filters[i];
                double y1 = history[at], y2 = history[at + 1];
                double y = f.B0 * x + f.B1 * x1 + f.B2 * x2 - f.A1 * y1 - f.A2 * y2;
                if (_single) y = (float)y;
                (history[at], history[at + 1]) = (y, y1);
                (x, x1, x2) = (y, y1, y2);
            }
            return x;
        }
    }
}
