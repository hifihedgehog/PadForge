using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NAudio.Dsp;
using PadForge.Engine.Sound;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The files AutoEq publishes, and the lines that other programs write in
    /// the same format (<see cref="AutoEqProfile"/>).
    /// </summary>
    public class AutoEqProfileTests
    {
        private const int Rate = 48000;

        // AutoEq, results/oratory1990/over-ear/Sennheiser HD 600: its three files as they are.
        private const string Parametric = """
            Preamp: -6.3 dB
            Filter 1: ON LSC Fc 105 Hz Gain 6.5 dB Q 0.70
            Filter 2: ON PK Fc 125 Hz Gain -2.7 dB Q 0.55
            Filter 3: ON PK Fc 8445 Hz Gain 3.3 dB Q 1.61
            Filter 4: ON PK Fc 522 Hz Gain 0.7 dB Q 1.02
            Filter 5: ON PK Fc 1298 Hz Gain -1.2 dB Q 2.14
            Filter 6: ON HSC Fc 10000 Hz Gain -3.1 dB Q 0.70
            Filter 7: ON PK Fc 3158 Hz Gain -1.8 dB Q 3.67
            Filter 8: ON PK Fc 2166 Hz Gain 0.9 dB Q 3.32
            Filter 9: ON PK Fc 6639 Hz Gain 2.2 dB Q 5.82
            Filter 10: ON PK Fc 5433 Hz Gain -1.2 dB Q 5.70
            """;

        private const string FixedBand = """
            Preamp: -7.5 dB
            Filter 1: ON PK Fc 31 Hz Gain 6.9 dB Q 1.41
            Filter 2: ON PK Fc 62 Hz Gain 3.3 dB Q 1.41
            Filter 3: ON PK Fc 125 Hz Gain -1.1 dB Q 1.41
            Filter 4: ON PK Fc 250 Hz Gain -1.6 dB Q 1.41
            Filter 5: ON PK Fc 500 Hz Gain 0.6 dB Q 1.41
            Filter 6: ON PK Fc 1000 Hz Gain -0.8 dB Q 1.41
            Filter 7: ON PK Fc 2000 Hz Gain 0.1 dB Q 1.41
            Filter 8: ON PK Fc 4000 Hz Gain -1.0 dB Q 1.41
            Filter 9: ON PK Fc 8000 Hz Gain 3.9 dB Q 1.41
            Filter 10: ON PK Fc 16000 Hz Gain -6.5 dB Q 1.41
            """;

        private const string Graphic =
            "GraphicEQ: 20 -0.2; 21 -0.2; 22 -0.2; 23 -0.2; 24 -0.2; 26 -0.2; 27 -0.2; 29 -0.2; 30 -0.2; 32 -0.2; 34 -0.2; " +
            "36 -0.2; 38 -0.2; 40 -0.2; 43 -0.2; 45 -0.5; 48 -0.9; 50 -1.2; 53 -1.5; 56 -1.8; 59 -2.0; 63 -2.3; 66 -2.6; " +
            "70 -2.9; 74 -3.2; 78 -3.5; 83 -3.9; 87 -4.2; 92 -4.6; 97 -5.0; 103 -5.4; 109 -5.7; 115 -6.0; 121 -6.3; " +
            "128 -6.6; 136 -6.8; 143 -7.0; 151 -7.2; 160 -7.3; 169 -7.5; 178 -7.6; 188 -7.7; 199 -7.8; 210 -7.8; 222 -7.8; " +
            "235 -7.7; 248 -7.6; 262 -7.4; 277 -7.3; 292 -7.1; 309 -6.9; 326 -6.8; 345 -6.6; 364 -6.5; 385 -6.4; 406 -6.3; " +
            "429 -6.2; 453 -6.2; 479 -6.1; 506 -6.1; 534 -6.1; 565 -6.0; 596 -6.0; 630 -6.0; 665 -6.0; 703 -6.0; 743 -6.0; " +
            "784 -6.0; 829 -6.1; 875 -6.2; 924 -6.4; 977 -6.6; 1032 -6.7; 1090 -6.9; 1151 -7.1; 1216 -7.2; 1284 -7.3; " +
            "1357 -7.3; 1433 -7.3; 1514 -7.1; 1599 -6.9; 1689 -6.6; 1784 -6.3; 1885 -6.0; 1991 -5.8; 2103 -5.7; 2221 -5.7; " +
            "2347 -5.8; 2479 -6.1; 2618 -6.6; 2766 -7.0; 2921 -7.3; 3086 -7.6; 3260 -7.8; 3443 -7.7; 3637 -7.2; 3842 -6.3; " +
            "4058 -5.2; 4287 -4.6; 4528 -5.2; 4783 -6.2; 5052 -6.7; 5337 -6.8; 5637 -6.3; 5955 -5.2; 6290 -3.9; 6644 -3.1; " +
            "7018 -3.3; 7414 -3.6; 7831 -3.5; 8272 -3.3; 8738 -3.1; 9230 -3.1; 9749 -3.2; 10298 -3.4; 10878 -3.9; " +
            "11490 -4.5; 12137 -5.2; 12821 -6.0; 13543 -6.9; 14305 -8.0; 15110 -9.1; 15961 -10.4; 16860 -11.8; 17809 -13.3; " +
            "18812 -14.9; 19871 -16.6";

        // AutoEq, results/Headphone.com Legacy/over-ear/Sennheiser HD 595. Its step at 6 kHz is harder than most.
        private const string Steep =
            "GraphicEQ: 20 -0.2; 21 -0.2; 22 -0.2; 23 -0.2; 24 -0.2; 26 -0.2; 27 -0.2; 29 -0.2; 30 -0.2; 32 -0.2; 34 -0.2; " +
            "36 -0.2; 38 -0.2; 40 -0.2; 43 -0.2; 45 -0.2; 48 -0.2; 50 -0.3; 53 -0.5; 56 -0.4; 59 -0.6; 63 -1.4; 66 -1.5; " +
            "70 -0.5; 74 -0.8; 78 -2.1; 83 -3.0; 87 -3.5; 92 -4.0; 97 -4.4; 103 -4.9; 109 -5.3; 115 -5.6; 121 -5.9; " +
            "128 -6.4; 136 -6.8; 143 -7.1; 151 -7.3; 160 -7.4; 169 -7.5; 178 -7.9; 188 -8.1; 199 -8.3; 210 -8.4; 222 -8.5; " +
            "235 -8.5; 248 -8.6; 262 -8.5; 277 -8.4; 292 -8.3; 309 -8.2; 326 -8.1; 345 -7.8; 364 -7.6; 385 -7.6; 406 -7.4; " +
            "429 -7.1; 453 -6.9; 479 -7.1; 506 -7.2; 534 -7.3; 565 -7.4; 596 -7.4; 630 -7.5; 665 -6.8; 703 -6.5; 743 -6.9; " +
            "784 -7.0; 829 -7.0; 875 -7.0; 924 -7.2; 977 -7.3; 1032 -7.3; 1090 -7.1; 1151 -6.8; 1216 -6.5; 1284 -5.9; " +
            "1357 -5.2; 1433 -4.6; 1514 -4.1; 1599 -3.6; 1689 -3.1; 1784 -2.8; 1885 -3.0; 1991 -3.3; 2103 -3.7; 2221 -4.2; " +
            "2347 -4.6; 2479 -4.6; 2618 -4.7; 2766 -5.3; 2921 -6.5; 3086 -7.8; 3260 -8.7; 3443 -9.0; 3637 -8.5; 3842 -7.6; " +
            "4058 -6.0; 4287 -4.3; 4528 -3.7; 4783 -4.7; 5052 -5.4; 5337 -5.3; 5637 -3.8; 5955 -3.6; 6290 -5.0; 6644 -6.6; " +
            "7018 -6.0; 7414 -3.9; 7831 -3.7; 8272 -3.9; 8738 -3.6; 9230 -3.0; 9749 -2.3; 10298 -2.1; 10878 -2.6; " +
            "11490 -3.3; 12137 -4.0; 12821 -4.9; 13543 -6.0; 14305 -7.2; 15110 -8.5; 15961 -10.0; 16860 -11.6; 17809 -13.4; " +
            "18812 -15.3; 19871 -17.4";

        private static EqBand One(string line) => Assert.Single(AutoEqProfile.Parse(line).Bands);

        [Fact]
        public void ParametricEQ_IsReadAsItIs()
        {
            var (bands, preamp) = AutoEqProfile.Parse(Parametric);
            Assert.Equal(-6.3f, preamp);
            Assert.Equal(10, bands.Count);
            Assert.Equal((EqBandType.LowShelf, 105f, 6.5f, 0.7f), (bands[0].Type, bands[0].FrequencyHz, bands[0].GainDb, bands[0].Q));
            Assert.Contains(bands, b => b.Type == EqBandType.HighShelf && b.FrequencyHz == 10000);
            Assert.All(bands, b => Assert.True(b.Enabled));
        }

        [Fact]
        public void FixedBandEQ_GivesItsTenBands()
        {
            var (bands, preamp) = AutoEqProfile.Parse(FixedBand);
            Assert.Equal(-7.5f, preamp);
            Assert.Equal([31f, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000], bands.Select(b => b.FrequencyHz));
            Assert.All(bands, b => Assert.Equal((EqBandType.Peaking, 1.41f), (b.Type, b.Q)));
        }

        /// <summary>At half the rate that bands are edited at, a filter has
        /// nothing to hear. Only a low shelf and a high pass change what lies
        /// below them, so a band of another type stays out.</summary>
        [Theory]
        [InlineData("PK", 1, 0)]
        [InlineData("HSC", 1, 0)]
        [InlineData("LP", 1, 0)]
        [InlineData("NO", 1, 0)]
        [InlineData("LSC", 1, 1)]
        [InlineData("HP", 1, 1)]
        public void ABandAboveEverythingThereIsToHear_StaysOut(string type, int below, int above)
        {
            Assert.Equal(below, AutoEqProfile.Parse($"Filter 1: ON {type} Fc 23999 Hz Gain 3 dB Q 1").Bands.Count);
            Assert.Equal(above, AutoEqProfile.Parse($"Filter 1: ON {type} Fc 24000 Hz Gain 3 dB Q 1").Bands.Count);
        }

        /// <summary>The bands that stand for a curve sound like it: at most 31
        /// of them, and at every frequency from 20 Hz to 20 kHz close to the
        /// level the file asks for.</summary>
        [Theory]
        [InlineData(Graphic, 0.1, 0.5)]
        [InlineData(Steep, 0.3, 1.6)]
        // The example of Equalizer APO's reference, once as it stands there and once with decimal commas.
        [InlineData("GraphicEQ: 25 6; 40 4.5; 63 3; 100 1.5; 160 0; 250 0; 400 0; 630 0; 1000 0; 1600 0; 2500 0; 4000 0; 6300 1.5; 10000 3; 16000 3", 0.05, 0.3)]
        [InlineData("GraphicEQ: 25 6; 40 4,5; 63 3; 100 1,5; 160 0; 250 0; 400 0; 630 0; 1000 0; 1600 0; 2500 0; 4000 0; 6300 1,5; 10000 3; 16000 3", 0.05, 0.3)]
        [InlineData("GraphicEQ: 16000 -3; 20 2; 1000 -3; 200 2", 0.05, 0.3)]
        public void GraphicEQ_BecomesBandsThatSoundLikeIt(string file, double usual, double most)
        {
            var (bands, preamp) = AutoEqProfile.Parse(file);
            Assert.InRange(bands.Count, 1, 31);
            Assert.All(bands, b => Assert.Equal(EqBandType.Peaking, b.Type));

            if (!file.Contains('.')) file = file.Replace(',', '.');
            var curve = file["GraphicEQ: ".Length..].Split("; ").Select(p => p.Split(' ').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray()).OrderBy(p => p[0]).ToArray();
            // What is saved is text, so the bands go through it.
            bands = EqBandCodec.Decode(EqBandCodec.Encode(bands));
            const int points = 1000;
            double sum = 0;
            for (int i = 0; i < points; i++)
            {
                double hz = 20 * Math.Pow(1000, i / (points - 1.0));
                var (below, above) = (curve.LastOrDefault(p => p[0] <= hz) ?? curve[0], curve.FirstOrDefault(p => p[0] > hz) ?? curve[^1]);
                double way = below[0] < above[0] ? Math.Log(hz / below[0]) / Math.Log(above[0] / below[0]) : 0;
                double error = EqResponse.MagnitudeDb(bands, hz, Rate) + preamp - (below[1] + way * (above[1] - below[1]));
                Assert.True(Math.Abs(error) <= most, $"{error:F2} dB beside the curve at {hz:F0} Hz");
                sum += error * error;
            }
            Assert.True(Math.Sqrt(sum / points) <= usual, $"{Math.Sqrt(sum / points):F3} dB beside the curve on average");
        }

        /// <summary>A curve that is the same everywhere needs no band, and
        /// neither does one without a point.</summary>
        [Theory]
        [InlineData("GraphicEQ: 20 -3; 20000 -3", -3f)]
        [InlineData("GraphicEQ: 1000 -3", -3f)]
        [InlineData("GraphicEQ:", 0f)]
        [InlineData("GraphicEQ: flat", 0f)]
        [InlineData("GraphicEQ: 20 -1e999; 20000 -1e999", -60f)]
        public void GraphicEQ_AFlatCurve_IsAPreamp(string file, float level)
        {
            var (bands, preamp) = AutoEqProfile.Parse(file);
            Assert.Empty(bands);
            Assert.Equal(level, preamp);
        }

        /// <summary>The spellings of Equalizer APO, Room EQ Wizard and of
        /// countries with a decimal comma.</summary>
        [Theory]
        [InlineData("Filter 1: ON PK Fc 105,5 Hz Gain -3,5 dB Q 0,70", EqBandType.Peaking, 105.5, -3.5, 0.7)]
        [InlineData("Filter: ON PK Fc 105.5 Hz Gain -3.5 dB Q 0.70", EqBandType.Peaking, 105.5, -3.5, 0.7)]
        [InlineData("Filter  3: ON  PK       Fc   1,250 Hz  Gain  -5.0 dB  Q  4.00", EqBandType.Peaking, 1250, -5, 4)]
        [InlineData("Filter  3: ON  PK       Fc   1.250 Hz  Gain  -5,0 dB  Q  4,00", EqBandType.Peaking, 1250, -5, 4)]
        [InlineData("Filter 3: ON PK Fc 12\u00A0500 Hz Gain +2 dB Q 10.000", EqBandType.Peaking, 12500, 2, 10)]
        [InlineData("Filter 3: ON PK Fc 1,250.5 Hz Gain 2 dB Q 1", EqBandType.Peaking, 1250.5, 2, 1)]
        [InlineData("Filter 3: ON PK Fc 31.500 Hz Gain 2 dB Q 1", EqBandType.Peaking, 31.5, 2, 1)]
        [InlineData("Filter 4: ON Modal Fc 100 Hz Gain 3.0 dB Q 5.41 T60 target 100 ms", EqBandType.Peaking, 100, 3, 5.41)]
        [InlineData("Filter 2: ON PEQ Fc 100 Hz Gain 1.0 dB BW Oct 0.167", EqBandType.Peaking, 100, 1, 8.634)]
        [InlineData("Filter 1: ON LSC Fc 105 Hz Gain 5.5 dB Q 0.70", EqBandType.LowShelf, 105, 5.5, 0.7)]
        [InlineData("Filter 1: ON HSC Fc 10000 Hz Gain -4.2 dB Q 0.70", EqBandType.HighShelf, 10000, -4.2, 0.7)]
        [InlineData("Filter 1: ON LSQ Fc 105 Hz Gain 5.5 dB Q 0.70", EqBandType.LowShelf, 105, 5.5, 0.7)]
        [InlineData("Filter 1: ON HP Fc 20 Hz", EqBandType.HighPass, 20, 0, 0.707)]
        [InlineData("Filter 1: ON LPQ Fc 8000 Hz Q 1.2", EqBandType.LowPass, 8000, 0, 1.2)]
        [InlineData("Filter 1: ON NO Fc 50 Hz", EqBandType.Notch, 50, 0, 20)]
        public void AFilterLine_IsReadAsItIsMeant(string line, EqBandType type, double hz, double gain, double q)
        {
            var band = One(line);
            Assert.Equal(type, band.Type);
            Assert.Equal(hz, band.FrequencyHz, 1e-3 * hz);
            Assert.Equal(gain, band.GainDb, 1e-3);
            Assert.Equal(q, band.Q, 2e-3 * q);
        }

        /// <summary>A shelf may have a slope instead of a Q, and its frequency
        /// may be the corner instead of the middle. The filter is the one that
        /// Equalizer APO makes: the cookbook's with that slope, at the middle.
        /// 6 and 12 dB are the slopes 0.5 and 1.</summary>
        [Theory]
        [InlineData("LS Fc 300 Hz Gain 5.0 dB", 300, 5, 0.9)]
        [InlineData("LSC 10.8 dB Fc 300 Hz Gain 5.0 dB", 300, 5, 0.9)]
        [InlineData("LS 6dB Fc 50.0 Hz Gain 7.2 dB", 75.68, 7.2, 0.5)]
        [InlineData("LS 12dB Fc 2000 Hz Gain -5.0 dB", 2309.6, -5, 1)]
        [InlineData("LS 12 dB Fc 2000 Hz Gain -15.0 dB", 3079.9, -15, 1)]
        [InlineData("HS 6dB Fc 12000 Hz Gain 10.0 dB", 6748, 10, 0.5)]
        [InlineData("HS 12dB Fc 500 Hz Gain 5.0 dB", 432.98, 5, 1)]
        [InlineData("HSC 6 dB Fc 100 Hz Gain -6.0 dB", 100, -6, 0.5)]
        // Q 0.7 at 5.5 dB is a slope of 0.981.
        [InlineData("LS Fc 105 Hz Gain 5.5 dB Q 0.70", 123.38, 5.5, 0.9809)]
        public void AShelf_WithASlopeOrACorner_IsTheSameFilter(string line, float middle, float gain, float slope)
        {
            var band = One("Filter 1: ON " + line);
            var ours = new EqFilters([Biquad.Of(band, Rate)], 1);
            var theirs = band.Type == EqBandType.LowShelf ? BiQuadFilter.LowShelf(Rate, middle, slope, gain) : BiQuadFilter.HighShelf(Rate, middle, slope, gain);
            var random = new Random(3);
            var sound = Enumerable.Range(0, 4800).Select(_ => (float)(random.NextDouble() - 0.5)).ToArray();
            var heard = (float[])sound.Clone();
            ours.Process(heard);
            for (int i = 0; i < sound.Length; i++) Assert.Equal(theirs.Transform(sound[i]), heard[i], 2e-3f);
        }

        [Theory]
        [InlineData("# Filter 1: ON PK Fc 100 Hz Gain 3 dB Q 1")]
        [InlineData("Filter 1: ON None")]
        [InlineData("Filter 1: ON AP Fc 900 Hz Q 0.7")]
        [InlineData("Filter 1: ON BP Fc 900 Hz")]
        [InlineData("Filter 1: ON PK Gain 3 dB Q 1")]
        [InlineData("Filter 1: ON PK Fc 0 Hz Gain 3 dB Q 1")]
        [InlineData("Preamplifier: 3 dB")]
        [InlineData("20.00,-4.2,1.5")]
        public void ALineWithNothingForUs_IsSkipped(string line)
        {
            var (bands, preamp) = AutoEqProfile.Parse(line);
            Assert.Empty(bands);
            Assert.Equal(0, preamp);
        }

        [Fact]
        public void SeveralPreamps_AddUp()
            => Assert.Equal(-7.5f, AutoEqProfile.Parse("Preamp: -6 dB\r\nFilter 1: ON PK Fc 100 Hz Gain 3 dB Q 1\r\nPreamp: -2,5 dB\r\nPreamp: 1").PreampDb);

        /// <summary>Room correction has other filters for each ear. Taken
        /// together, both would boost twice.</summary>
        [Fact]
        public void FiltersForEachEar_TheLeftOnesCount()
        {
            var (bands, preamp) = AutoEqProfile.Parse(
                "Preamp: -3 dB\nChannel: L\nFilter 1: ON PK Fc 100 Hz Gain 3 dB Q 1\nChannel: R SUB\nPreamp: -4 dB\nFilter 1: ON PK Fc 120 Hz Gain 4 dB Q 1\n"
                + "Channel: 1 2\nFilter 2: ON PK Fc 200 Hz Gain 1 dB Q 1\nChannel: all\nFilter 3: ON PK Fc 300 Hz Gain 1 dB Q 1");
            Assert.Equal([100f, 200, 300], bands.Select(b => b.FrequencyHz));
            Assert.Equal(-3, preamp);
        }
    }
}
