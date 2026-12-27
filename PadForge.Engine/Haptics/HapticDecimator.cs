using System;
using System.Numerics;

namespace PadForge.Engine.Haptics
{
    /// <summary>
    /// Stereo from 48 kHz down to a pad's own rate with one filter that
    /// treats every frequency alike: flat to 80 % of the new band, 60 dB
    /// down where the band ends and would fold back. A hit keeps its shape,
    /// since every part of it comes out equally late, by half the filter:
    /// 1.1 ms to 8 kHz, 2.3 ms to 4 kHz.
    ///
    /// <para>A windowed sinc with Kaiser's window (Oppenheim and Schafer,
    /// Discrete-Time Signal Processing, section 7.5.3). One reader.</para>
    /// </summary>
    public sealed class HapticDecimator
    {
        private const double StopDb = 60.0;

        private readonly float[] _taps;
        private float[] _left, _right;
        private int _quiet;

        public HapticDecimator(int factor)
        {
            if (factor < 1) throw new ArgumentOutOfRangeException(nameof(factor));
            Factor = factor;
            // The new band ends at half the new rate. The slope is centered
            // on it, 40 % of the band wide: what folds back from above it
            // lands above 80 % of the band, where the pad's grips do little.
            double band = 0.5 / factor, slope = 0.4 * band, cut = band;
            int half = (int)Math.Ceiling((StopDb - 7.95) / (2.285 * 2 * Math.PI * slope) / 2);
            double beta = 0.5842 * Math.Pow(StopDb - 21, 0.4) + 0.07886 * (StopDb - 21);
            if (StopDb > 50) beta = 0.1102 * (StopDb - 8.7);
            var taps = new double[2 * half + 1];
            double sum = 0;
            for (int i = 0; i < taps.Length; i++)
            {
                double t = i - half;
                double sinc = t == 0 ? 2 * cut : Math.Sin(2 * Math.PI * cut * t) / (Math.PI * t);
                double r = t / half;
                taps[i] = sinc * Bessel(beta * Math.Sqrt(Math.Max(0, 1 - r * r))) / Bessel(beta);
                sum += taps[i];
            }
            _taps = new float[taps.Length];
            for (int i = 0; i < taps.Length; i++) _taps[i] = (float)(taps[i] / sum);
            _left = new float[_taps.Length - 1 + 64 * factor];
            _right = new float[_left.Length];
            _quiet = _taps.Length;
        }

        /// <summary>Frames in for one frame out.</summary>
        public int Factor { get; }

        /// <summary>How late a sample comes out, in frames in.</summary>
        public int Delay => _taps.Length / 2;

        public void Reset()
        {
            Array.Clear(_left);
            Array.Clear(_right);
            _quiet = _taps.Length;
        }

        /// <summary>Turns <paramref name="source"/> into
        /// <paramref name="target"/>, both stereo. The source holds
        /// <see cref="Factor"/> frames for each frame of the
        /// target.</summary>
        public void Process(ReadOnlySpan<float> source, Span<float> target)
        {
            int into = target.Length / 2, from = into * Factor, past = _taps.Length - 1;
            if (source.Length < from * 2) throw new ArgumentException("The source is short.", nameof(source));
            source = source.Slice(0, from * 2);
            if (_quiet >= _taps.Length && source.IndexOfAnyExcept(0f) < 0)
            {
                target.Clear();                                       // silence in, and none of the past sounds on
                return;
            }
            if (_left.Length < past + from)
            {
                Array.Resize(ref _left, past + from);
                Array.Resize(ref _right, past + from);
            }
            for (int i = 0; i < from; i++)
            {
                float l = source[i * 2], r = source[i * 2 + 1];
                _left[past + i] = l;
                _right[past + i] = r;
                _quiet = l == 0f && r == 0f ? Math.Min(_quiet + 1, _taps.Length) : 0;
            }
            for (int i = 0; i < into; i++)
            {
                int start = (i + 1) * Factor - 1;
                target[i * 2] = Dot(_left.AsSpan(start, _taps.Length));
                target[i * 2 + 1] = Dot(_right.AsSpan(start, _taps.Length));
            }
            Array.Copy(_left, from, _left, 0, past);
            Array.Copy(_right, from, _right, 0, past);
        }

        /// <summary>The taps are the same read from either end, so the
        /// window needs no turning around.</summary>
        private float Dot(ReadOnlySpan<float> window)
        {
            int at = 0, width = Vector<float>.Count;
            var sums = Vector<float>.Zero;
            for (; at <= _taps.Length - width; at += width)
                sums += new Vector<float>(_taps, at) * new Vector<float>(window.Slice(at, width));
            float sum = Vector.Sum(sums);
            for (; at < _taps.Length; at++) sum += _taps[at] * window[at];
            return sum;
        }

        /// <summary>The modified Bessel function of order zero, by its
        /// series.</summary>
        private static double Bessel(double x)
        {
            double sum = 1, term = 1;
            for (int k = 1; k < 40; k++)
            {
                term *= x / (2 * k);
                sum += term * term;
            }
            return sum;
        }
    }
}
