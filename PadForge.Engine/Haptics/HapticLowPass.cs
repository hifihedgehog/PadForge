using System;

namespace PadForge.Engine.Haptics
{
    /// <summary>
    /// A fourth-order Butterworth low-pass for stereo blocks, two biquads a
    /// channel (Robert Bristow-Johnson's Audio EQ Cookbook, "LPF", with the
    /// quality factors of a fourth-order Butterworth). It stands aside when
    /// the cutoff is zero or lies above what the rate can carry. One caller.
    /// </summary>
    public sealed class HapticLowPass
    {
        private const double FirstQ = 0.54119610, SecondQ = 1.30656296;

        private readonly int _rate;
        private readonly Biquad[] _stages = new Biquad[4];
        private int _cutoff;

        public HapticLowPass(int sampleRate) => _rate = sampleRate;

        public void Reset()
        {
            for (int i = 0; i < _stages.Length; i++) _stages[i].Z1 = _stages[i].Z2 = 0;
        }

        public void Process(Span<float> stereo, int cutoffHz)
        {
            if (cutoffHz <= 0 || cutoffHz >= _rate * 0.45)
            {
                if (_cutoff != 0) Reset();
                _cutoff = 0;
                return;
            }
            if (cutoffHz != _cutoff)
            {
                _cutoff = cutoffHz;
                Set(ref _stages[0], FirstQ);
                Set(ref _stages[1], SecondQ);
                Set(ref _stages[2], FirstQ);
                Set(ref _stages[3], SecondQ);
            }
            for (int i = 0; i + 1 < stereo.Length; i += 2)
            {
                stereo[i] = (float)_stages[1].Next(_stages[0].Next(stereo[i]));
                stereo[i + 1] = (float)_stages[3].Next(_stages[2].Next(stereo[i + 1]));
            }
        }

        private void Set(ref Biquad stage, double q)
        {
            double w = 2 * Math.PI * _cutoff / _rate, alpha = Math.Sin(w) / (2 * q), cos = Math.Cos(w), a0 = 1 + alpha;
            stage.B0 = (1 - cos) / 2 / a0;
            stage.B1 = (1 - cos) / a0;
            stage.A1 = -2 * cos / a0;
            stage.A2 = (1 - alpha) / a0;
        }

        /// <summary>Transposed direct form II. The third coefficient of the
        /// numerator equals the first.</summary>
        private struct Biquad
        {
            public double B0, B1, A1, A2, Z1, Z2;

            public double Next(double x)
            {
                double y = B0 * x + Z1;
                Z1 = B1 * x - A1 * y + Z2;
                Z2 = B0 * x - A2 * y;
                if (Z1 < 1e-15 && Z1 > -1e-15) Z1 = 0;                // no denormals after the last sample
                if (Z2 < 1e-15 && Z2 > -1e-15) Z2 = 0;
                return y;
            }
        }
    }
}
