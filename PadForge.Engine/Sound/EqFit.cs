using System;
using System.Collections.Generic;

namespace PadForge.Engine.Sound
{
    /// <summary>
    /// Finds the bands that sound like a curve. The file of a graphic
    /// equalizer names the level at many frequencies, and the equalizer here
    /// has bands.
    ///
    /// <para>The bands begin evenly over everything there is to hear. Then the
    /// method of Levenberg and Marquardt moves the frequency, the gain and the
    /// Q of all of them at once, until what they do together lies on the
    /// curve. Over AutoEq's published files that leaves a twentieth of a dB on
    /// average.</para>
    /// </summary>
    internal static class EqFit
    {
        private const int Bands = 31;
        private const double LowHz = 20, HighHz = 20000;
        private const double MaxGainDb = 20, MinQ = 0.2, MaxQ = 10;

        private const int Points = 256;
        private const int Rounds = 40;

        // The unknowns of a band, one behind the other: its frequency and its Q in octaves, so that a step is as large for a low one as
        // for a high one, and its gain in dB. Behind all bands stands the preamp.
        private const int Hz = 0, Gain = 1, Q = 2, Each = 3;
        private const int Preamp = Bands * Each, Unknowns = Preamp + 1;

        /// <summary>A little of each gain counts as an error, in dB. Without it
        /// two bands beside each other may work against each other with large
        /// gains and win nothing.</summary>
        private const double GainCosts = 0.01;

        /// <param name="curve">Rising frequencies with their level in dB. The
        /// level runs straight between two of them over the logarithm of the
        /// frequency, and stays as it is before the first and after the last, as
        /// Equalizer APO takes it (helpers/GainIterator.cpp).</param>
        public static (List<EqBand> Bands, double PreampDb) Of(IReadOnlyList<(double Hz, double Db)> curve)
        {
            var places = new double[Points];
            var wanted = new double[Points];
            double middle = 0;
            for (int i = 0, at = 0; i < Points; i++)
            {
                double hz = LowHz * Math.Pow(HighHz / LowHz, i / (Points - 1.0));
                places[i] = Biquad.Place(hz, EqBand.EditorSampleRate);
                while (at < curve.Count && curve[at].Hz < hz) at++;
                if (at == 0 || at == curve.Count) wanted[i] = curve[Math.Max(0, at - 1)].Db;
                else
                {
                    var (left, right) = (curve[at - 1], curve[at]);
                    wanted[i] = left.Db + (right.Db - left.Db) * Math.Log(hz / left.Hz) / Math.Log(right.Hz / left.Hz);
                }
                middle += wanted[i] / Points;
            }

            var x = new double[Unknowns];
            double apart = Math.Log2(HighHz / LowHz) / (Bands - 1);
            for (int band = 0; band < Bands; band++)
            {
                x[band * Each + Hz] = Math.Log2(LowHz) + band * apart;
                // Each band reaches over its neighbors.
                x[band * Each + Q] = -Math.Log2(2 * Math.Sinh(Math.Log(2) / 2 * 1.7 * apart));
            }
            x[Preamp] = middle;

            var slopes = new double[Points, Unknowns];
            var errors = new double[Points];
            var square = new double[Unknowns, Unknowns];
            var damped = new double[Unknowns, Unknowns];
            var side = new double[Unknowns];
            double cost = Cost(x, places, wanted, errors), damping = 0.01;
            for (int round = 0; round < Rounds; round++)
            {
                Slopes(x, places, slopes);
                for (int i = 0; i < Unknowns; i++)
                {
                    bool gain = i < Preamp && i % Each == Gain;
                    for (int j = 0; j <= i; j++)
                    {
                        double sum = 0;
                        for (int k = 0; k < Points; k++) sum += slopes[k, i] * slopes[k, j];
                        square[i, j] = sum;
                    }
                    if (gain) square[i, i] += GainCosts;
                }
                bool better = false;
                while (!better && damping < 1e8)
                {
                    for (int i = 0; i < Unknowns; i++)
                    {
                        side[i] = i < Preamp && i % Each == Gain ? GainCosts * x[i] : 0;
                        for (int k = 0; k < Points; k++) side[i] += slopes[k, i] * errors[k];
                        for (int j = 0; j <= i; j++) damped[i, j] = square[i, j];
                        damped[i, i] += damping * (square[i, i] + 1e-3);
                    }
                    Solve(damped, side);
                    var next = new double[Unknowns];
                    for (int i = 0; i < Unknowns; i++) next[i] = Within(i, x[i] - side[i]);
                    var left = new double[Points];
                    double costs = Cost(next, places, wanted, left);
                    better = costs < cost;
                    damping = better ? Math.Max(damping / 4, 1e-9) : damping * 4;
                    if (better) (x, errors, cost) = (next, left, costs);
                }
                if (!better) break;
            }

            var bands = new List<EqBand>();
            for (int band = 0; band < Bands; band++)
            {
                var found = Band(x, band);
                found.FrequencyHz = MathF.Round(found.FrequencyHz, 1);
                found.GainDb = MathF.Round(found.GainDb, 2);
                found.Q = MathF.Round(found.Q, 2);
                if (Math.Abs(found.GainDb) >= 0.05f) bands.Add(found);
            }
            bands.Sort((a, b) => a.FrequencyHz.CompareTo(b.FrequencyHz));
            return (bands, Math.Round(x[Preamp], 2));
        }

        private static double Within(int unknown, double value) => unknown == Preamp ? value : (unknown % Each) switch
        {
            Hz => Math.Clamp(value, Math.Log2(LowHz), Math.Log2(HighHz)),
            Gain => Math.Clamp(value, -MaxGainDb, MaxGainDb),
            _ => Math.Clamp(value, Math.Log2(MinQ), Math.Log2(MaxQ)),
        };

        private static EqBand Band(double[] x, int band) => new()
        {
            FrequencyHz = (float)Math.Pow(2, x[band * Each + Hz]),
            GainDb = (float)x[band * Each + Gain],
            Q = (float)Math.Pow(2, x[band * Each + Q]),
        };

        /// <summary>How far the bands are from the curve at each
        /// point.</summary>
        private static double Cost(double[] x, double[] places, double[] wanted, double[] errors)
        {
            double cost = 0;
            for (int k = 0; k < Points; k++) errors[k] = x[Preamp] - wanted[k];
            for (int band = 0; band < Bands; band++)
            {
                var filter = Biquad.Of(Band(x, band), EqBand.EditorSampleRate);
                for (int k = 0; k < Points; k++) errors[k] += filter.Decibels(places[k]);
                cost += GainCosts * x[band * Each + Gain] * x[band * Each + Gain];
            }
            foreach (double error in errors) cost += error * error;
            return cost;
        }

        /// <summary>How much each unknown moves the level at each
        /// point.</summary>
        private static void Slopes(double[] x, double[] places, double[,] slopes)
        {
            const double little = 1.0 / 1024;
            for (int k = 0; k < Points; k++) slopes[k, Preamp] = 1;
            for (int i = 0; i < Preamp; i++)
            {
                double was = x[i];
                x[i] = was + little;
                var more = Biquad.Of(Band(x, i / Each), EqBand.EditorSampleRate);
                x[i] = was - little;
                var less = Biquad.Of(Band(x, i / Each), EqBand.EditorSampleRate);
                x[i] = was;
                for (int k = 0; k < Points; k++) slopes[k, i] = (more.Decibels(places[k]) - less.Decibels(places[k])) / (2 * little);
            }
        }

        /// <summary>Solves the equations by Cholesky's method. The matrix is
        /// the same on both sides of its diagonal, and only the lower half is
        /// there.</summary>
        private static void Solve(double[,] matrix, double[] side)
        {
            for (int i = 0; i < Unknowns; i++)
                for (int j = 0; j <= i; j++)
                {
                    double sum = matrix[i, j];
                    for (int k = 0; k < j; k++) sum -= matrix[i, k] * matrix[j, k];
                    matrix[i, j] = i == j ? Math.Sqrt(Math.Max(sum, 1e-12)) : sum / matrix[j, j];
                }
            for (int i = 0; i < Unknowns; i++)
            {
                for (int k = 0; k < i; k++) side[i] -= matrix[i, k] * side[k];
                side[i] /= matrix[i, i];
            }
            for (int i = Unknowns - 1; i >= 0; i--)
            {
                for (int k = i + 1; k < Unknowns; k++) side[i] -= matrix[k, i] * side[k];
                side[i] /= matrix[i, i];
            }
        }
    }
}
