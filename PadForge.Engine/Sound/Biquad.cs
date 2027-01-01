using System;

namespace PadForge.Engine.Sound
{
    /// <summary>
    /// The numbers of one second-order filter, as Robert Bristow-Johnson's
    /// Audio EQ Cookbook works them out
    /// (webaudio.github.io/Audio-EQ-Cookbook/audio-eq-cookbook.html), each
    /// divided by the cookbook's a0. It remembers no sound,
    /// <see cref="EqFilters"/> does that.
    /// </summary>
    public readonly record struct Biquad
    {
        private Biquad(double b0, double b1, double b2, double a0, double a1, double a2)
            => (B0, B1, B2, A1, A2) = (b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);

        public double B0 { get; }
        public double B1 { get; }
        public double B2 { get; }
        public double A1 { get; }
        public double A2 { get; }

        /// <summary>The filter of a band, within what a filter can be at that
        /// rate. The Q of a shelf is a Q too, as AutoEq (autoeq/peq.py) and
        /// Equalizer APO (filters/BiQuad.cpp) take it, and not the cookbook's
        /// shelf slope S.</summary>
        public static Biquad Of(EqBand band, int rate)
        {
            float q = Math.Clamp(band.Q, EqBand.MinQ, EqBand.MaxQ);
            float gain = Math.Clamp(band.GainDb, -EqBand.MaxGainDb, EqBand.MaxGainDb);
            double w0 = 2 * Math.PI * Math.Clamp(band.FrequencyHz, EqBand.MinFrequencyHz, EqBand.MaxFrequencyHz(rate)) / rate;
            double cos = Math.Cos(w0), sin = Math.Sin(w0);
            double a = Math.Pow(10, gain / 40);
            double alpha = sin / (2 * q);

            switch (band.Type)
            {
                case EqBandType.LowShelf:
                {
                    double s = 2 * Math.Sqrt(a) * alpha;
                    return new Biquad(a * ((a + 1) - (a - 1) * cos + s), 2 * a * ((a - 1) - (a + 1) * cos), a * ((a + 1) - (a - 1) * cos - s),
                                      (a + 1) + (a - 1) * cos + s, -2 * ((a - 1) + (a + 1) * cos), (a + 1) + (a - 1) * cos - s);
                }
                case EqBandType.HighShelf:
                {
                    double s = 2 * Math.Sqrt(a) * alpha;
                    return new Biquad(a * ((a + 1) + (a - 1) * cos + s), -2 * a * ((a - 1) + (a + 1) * cos), a * ((a + 1) + (a - 1) * cos - s),
                                      (a + 1) - (a - 1) * cos + s, 2 * ((a - 1) - (a + 1) * cos), (a + 1) - (a - 1) * cos - s);
                }
                case EqBandType.LowPass:
                    return new Biquad((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
                case EqBandType.HighPass:
                    return new Biquad((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
                case EqBandType.Notch:
                    return new Biquad(1, -2 * cos, 1, 1 + alpha, -2 * cos, 1 - alpha);
                default:
                    return new Biquad(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
            }
        }

        /// <summary>How many times louder a tone of that frequency
        /// gets.</summary>
        public double Magnitude(double hz, int rate)
        {
            double w = 2 * Math.PI * hz / rate;
            double cos1 = Math.Cos(w), sin1 = Math.Sin(w), cos2 = Math.Cos(2 * w), sin2 = Math.Sin(2 * w);
            double topR = B0 + B1 * cos1 + B2 * cos2, topI = B1 * sin1 + B2 * sin2;
            double bottomR = 1 + A1 * cos1 + A2 * cos2, bottomI = A1 * sin1 + A2 * sin2;
            double bottom = Math.Sqrt(bottomR * bottomR + bottomI * bottomI);
            return bottom < 1e-12 ? 1.0 : Math.Sqrt(topR * topR + topI * topI) / bottom;
        }
    }
}
