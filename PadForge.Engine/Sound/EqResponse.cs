using System;
using System.Collections.Generic;

namespace PadForge.Engine.Sound
{
    /// <summary>Magnitude response of a band list, for drawing the curve. It
    /// comes out of the same <see cref="Biquad"/> the sound goes through, so
    /// the drawn curve is the curve that gets applied.</summary>
    public static class EqResponse
    {
        /// <summary>Summed response of every enabled band at one frequency,
        /// in dB. Pass and notch types contribute their real attenuation, so
        /// the curve shows what those actually do rather than drawing them
        /// flat.</summary>
        public static double MagnitudeDb(IReadOnlyList<EqBand> bands, double freqHz, int sampleRate)
        {
            Span<double> db = stackalloc double[1];
            MagnitudesDb(bands, [freqHz], db, sampleRate);
            return db[0];
        }

        /// <summary>The same at every frequency of a drawing. The filters are
        /// made once for all of them.</summary>
        /// <param name="db">As long as <paramref name="freqHz"/>.</param>
        public static void MagnitudesDb(IReadOnlyList<EqBand> bands, ReadOnlySpan<double> freqHz, Span<double> db, int sampleRate)
        {
            var filters = new List<Biquad>();
            if (bands != null)
                foreach (var b in bands)
                    if (b is { Enabled: true }) filters.Add(Biquad.Of(b, sampleRate));
            for (int i = 0; i < freqHz.Length; i++)
            {
                double place = Place(freqHz[i], sampleRate), total = 0;
                foreach (var filter in filters) total += filter.Decibels(place);
                db[i] = Math.Max(total, -120);
            }
        }

        /// <summary>Linear magnitude of one band at one frequency.</summary>
        public static double Magnitude(EqBand b, double freqHz, int sampleRate)
            => Math.Pow(10, Biquad.Of(b, sampleRate).Decibels(Place(freqHz, sampleRate)) / 20);

        private static double Place(double freqHz, int sampleRate) => Biquad.Place(Math.Clamp(freqHz, 1.0, sampleRate * 0.5 - 1), sampleRate);
    }
}
