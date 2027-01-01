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
            if (bands == null || bands.Count == 0) return 0;
            double total = 1.0;
            foreach (var b in bands)
            {
                if (b == null || !b.Enabled) continue;
                total *= Magnitude(b, freqHz, sampleRate);
            }
            return 20.0 * Math.Log10(Math.Max(total, 1e-6));
        }

        /// <summary>Linear magnitude of one band at one frequency.</summary>
        public static double Magnitude(EqBand b, double freqHz, int sampleRate)
            => Biquad.Of(b, sampleRate).Magnitude(Math.Clamp(freqHz, 1.0, sampleRate * 0.5 - 1), sampleRate);
    }
}
