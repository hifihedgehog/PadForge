using System;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine.Sound;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The controller-audio DSP chain (#347): crossfeed, parametric EQ, and
    /// the limiter that stops a gain-positive EQ from clipping the Opus
    /// encoder downstream.
    ///
    /// <para>Crossfeed is a port of Boris Mikhaylov's bs2b as vendored in
    /// openal-soft (core/bs2b.cpp, MIT). The coefficient derivation is checked
    /// here by its own strongest property rather than by re-listing the
    /// constants: the lowpass and the highboost sum to EXACTLY unity at DC,
    /// which is what the g = 1 / (1 - G_hi + G_lo) normalization is for. Any
    /// error in any of the five coefficients moves that sum off 1.</para>
    /// </summary>
    public class MirrorDspTests
    {
        /// <summary>One NaN sample latched the crossfeed's four IIR histories,
        /// and SetParams keeps them for an unchanged level, so every later
        /// block came out NaN after the bad value was gone. The history now
        /// resets at the end of the block that went non-finite.</summary>
        [Fact]
        public void Crossfeed_RecoversFromANaNSample()
        {
            var cf = new CrossfeedStage();
            cf.SetParams(CrossfeedStage.Bs2bDefault, Rate);
            var bad = new float[64];
            bad[10] = float.NaN;
            cf.Process(bad, 32);

            var clean = new float[64];
            for (int i = 0; i < clean.Length; i++) clean[i] = 0.25f;
            cf.Process(clean, 32);
            Assert.All(clean, s => Assert.True(float.IsFinite(s)));
        }

        /// <summary>The limiter's envelope latched NaN the same way, which
        /// left only the hard clamp in place. It now resets.</summary>
        [Fact]
        public void Limiter_RecoversFromANaNSample()
        {
            var lim = new LimiterStage();
            lim.SetParams(true, 0.5f, Rate);
            var bad = new float[8];
            bad[2] = float.NaN;
            lim.Process(bad, 4);

            var env = typeof(LimiterStage).GetField("_env",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.Equal(0f, (float)env.GetValue(lim));

            var loud = new float[4800];
            for (int i = 0; i < loud.Length; i++) loud[i] = 0.9f;
            lim.Process(loud, loud.Length / 2);
            Assert.All(loud, s => Assert.True(float.IsFinite(s)));
            // The gain riding is back: right after the loud burst the
            // envelope still attenuates a signal under the ceiling, where a
            // NaN envelope passed it at full gain.
            var quiet = new float[] { 0.4f, 0.4f };
            lim.Process(quiet, 1);
            Assert.True(quiet[0] < 0.3f);
        }

        private const int Rate = 48000;

        private static float[] Interleave(float[] l, float[] r)
        {
            var b = new float[l.Length * 2];
            for (int i = 0; i < l.Length; i++) { b[i * 2] = l[i]; b[i * 2 + 1] = r[i]; }
            return b;
        }

        // ───────────────────────── crossfeed ─────────────────────────

        /// <summary>THE COEFFICIENT CHECK. Feed DC and the output converges to
        /// the same DC, on both channels, for every level. This is exact, not
        /// approximate, and it fails if any of the five coefficients or the g
        /// normalization is wrong.</summary>
        [Theory]
        [InlineData(CrossfeedStage.LowCrossfeed)]
        [InlineData(CrossfeedStage.MiddleCrossfeed)]
        [InlineData(CrossfeedStage.HighCrossfeed)]
        [InlineData(CrossfeedStage.LowEasy)]
        [InlineData(CrossfeedStage.MiddleEasy)]
        [InlineData(CrossfeedStage.HighEasy)]
        [InlineData(CrossfeedStage.JanMeier)]
        [InlineData(CrossfeedStage.Bs2bDefault)]
        public void Crossfeed_DcGain_IsUnity(int level)
        {
            var cf = new CrossfeedStage();
            cf.SetParams(level, Rate);

            const int n = 24000;                    // half a second, well past settling
            var buf = new float[n * 2];
            for (int i = 0; i < n * 2; i++) buf[i] = 0.5f;
            cf.Process(buf, n);

            // Settled tail, not the transient at the start.
            Assert.Equal(0.5f, buf[(n - 1) * 2], 4);
            Assert.Equal(0.5f, buf[(n - 1) * 2 + 1], 4);
        }

        /// <summary>Same coefficient check at the custom level, across the
        /// corners and the middle of libbs2b's own accepted ranges
        /// (BS2B_MINFCUT 300 to BS2B_MAXFCUT 2000, BS2B_MINFEED 1.0 dB to
        /// BS2B_MAXFEED 15.0 dB). The presets exercise a handful of points on
        /// the derivation. Custom exposes the whole surface, so the surface is
        /// what has to hold unity.</summary>
        [Theory]
        [InlineData(300, 1.0)]
        [InlineData(300, 15.0)]
        [InlineData(2000, 1.0)]
        [InlineData(2000, 15.0)]
        [InlineData(700, 4.5)]
        [InlineData(1100, 8.0)]
        public void Crossfeed_Custom_DcGain_IsUnity(int cutHz, double feedDb)
        {
            var cf = new CrossfeedStage();
            cf.SetParams(CrossfeedStage.Custom, Rate, cutHz, (float)feedDb);

            const int n = 24000;
            var buf = new float[n * 2];
            for (int i = 0; i < n * 2; i++) buf[i] = 0.5f;
            cf.Process(buf, n);

            Assert.Equal(0.5f, buf[(n - 1) * 2], 4);
            Assert.Equal(0.5f, buf[(n - 1) * 2 + 1], 4);
        }

        /// <summary>Custom at the library's own default pair is the
        /// bs2b-default preset, sample for sample. That is the check that the
        /// custom path shares the preset path's derivation rather than
        /// carrying a second one that merely looks similar.</summary>
        [Fact]
        public void Crossfeed_Custom_AtDefaultPair_MatchesTheDefaultPreset()
        {
            var preset = new CrossfeedStage();
            preset.SetParams(CrossfeedStage.Bs2bDefault, Rate);
            var custom = new CrossfeedStage();
            custom.SetParams(CrossfeedStage.Custom, Rate, 700f, 4.5f);

            const int n = 512;
            var a = new float[n * 2];
            var b = new float[n * 2];
            for (int i = 0; i < n; i++)
            {
                a[i * 2] = b[i * 2] = (float)Math.Sin(i * 0.07);
                a[i * 2 + 1] = b[i * 2 + 1] = (float)Math.Sin(i * 0.011);
            }
            preset.Process(a, n);
            custom.Process(b, n);

            for (int i = 0; i < n * 2; i++) Assert.Equal(a[i], b[i], 6);
        }

        /// <summary>Out-of-range knobs clamp into libbs2b's accepted window
        /// instead of falling through to whatever init() would substitute. A
        /// value the UI shows and the DSP silently replaces is the failure
        /// this guards.</summary>
        [Fact]
        public void Crossfeed_Custom_OutOfRangeParams_ClampToTheLibraryRange()
        {
            var low = new CrossfeedStage();
            low.SetParams(CrossfeedStage.Custom, Rate, 10f, 0.01f);
            var atMin = new CrossfeedStage();
            atMin.SetParams(CrossfeedStage.Custom, Rate,
                            CrossfeedStage.MinCutHz, (float)CrossfeedStage.MinFeedDb);

            var high = new CrossfeedStage();
            high.SetParams(CrossfeedStage.Custom, Rate, 96000f, 200f);
            var atMax = new CrossfeedStage();
            atMax.SetParams(CrossfeedStage.Custom, Rate,
                            CrossfeedStage.MaxCutHz, (float)CrossfeedStage.MaxFeedDb);

            AssertSameOutput(low, atMin);
            AssertSameOutput(high, atMax);
        }

        private static void AssertSameOutput(CrossfeedStage x, CrossfeedStage y)
        {
            const int n = 256;
            var a = new float[n * 2];
            var b = new float[n * 2];
            for (int i = 0; i < n; i++)
            {
                a[i * 2] = b[i * 2] = (float)Math.Sin(i * 0.05);
                a[i * 2 + 1] = b[i * 2 + 1] = (float)Math.Cos(i * 0.03);
            }
            x.Process(a, n);
            y.Process(b, n);
            for (int i = 0; i < n * 2; i++) Assert.Equal(a[i], b[i], 6);
        }

        /// <summary>A mono signal stays mono. The speaker paths route a mono
        /// downmix, so this is what makes the stage harmless there without a
        /// special case.</summary>
        [Fact]
        public void Crossfeed_MonoIn_StaysMono()
        {
            var cf = new CrossfeedStage();
            cf.SetParams(CrossfeedStage.HighEasy, Rate);

            var rnd = new Random(1234);
            const int n = 4096;
            var mono = Enumerable.Range(0, n).Select(_ => (float)(rnd.NextDouble() * 2 - 1)).ToArray();
            var buf = Interleave(mono, mono);
            cf.Process(buf, n);

            for (int i = 0; i < n; i++)
                Assert.Equal(buf[i * 2], buf[i * 2 + 1], 6);
        }

        /// <summary>The point of the stage: a hard-panned left signal reaches
        /// the right channel. Without this it is an expensive no-op.</summary>
        [Fact]
        public void Crossfeed_HardPanned_BleedsIntoTheOtherEar()
        {
            var cf = new CrossfeedStage();
            cf.SetParams(CrossfeedStage.HighEasy, Rate);

            const int n = 4096;
            var buf = new float[n * 2];
            for (int i = 0; i < n; i++) buf[i * 2] = 0.8f;   // left only, DC

            cf.Process(buf, n);

            float right = buf[(n - 1) * 2 + 1];
            Assert.True(Math.Abs(right) > 0.05f,
                $"crossfeed produced no opposite-channel signal (right={right})");
        }

        /// <summary>Off is bit-exact passthrough, not "nearly" passthrough.</summary>
        [Fact]
        public void Crossfeed_Off_LeavesTheBufferUntouched()
        {
            var cf = new CrossfeedStage();
            cf.SetParams(CrossfeedStage.Off, Rate);
            Assert.False(cf.Active);

            var buf = new float[] { 0.1f, -0.2f, 0.3f, -0.4f };
            var copy = (float[])buf.Clone();
            cf.Process(buf, 2);
            Assert.Equal(copy, buf);
        }

        /// <summary>Reset drops history, so a stream discontinuity cannot ring
        /// stale state into new audio. Same input after a reset gives the same
        /// output as a fresh stage.</summary>
        [Fact]
        public void Crossfeed_Reset_ClearsHistory()
        {
            var a = new CrossfeedStage(); a.SetParams(CrossfeedStage.HighEasy, Rate);
            var b = new CrossfeedStage(); b.SetParams(CrossfeedStage.HighEasy, Rate);

            var noise = new float[512 * 2];
            var rnd = new Random(7);
            for (int i = 0; i < noise.Length; i++) noise[i] = (float)(rnd.NextDouble() * 2 - 1);

            a.Process((float[])noise.Clone(), 512);   // dirty a's history
            a.Reset();

            var x1 = (float[])noise.Clone();
            var x2 = (float[])noise.Clone();
            a.Process(x1, 512);
            b.Process(x2, 512);
            Assert.Equal(x2, x1);
        }

        // ───────────────────────── parametric EQ ─────────────────────────

        /// <summary>What a pad's sound is set to. A ceiling of 0 is the limiter
        /// switched off.</summary>
        public sealed record Pad(string Bands = null, float PreampDb = 0, int Crossfeed = 0, int CutHz = 700, double FeedDb = 4.5, int Ceiling = 0)
        {
            internal void Bring(MirrorChain chain) =>
                chain.Configure(Crossfeed, false, Bands, PreampDb, Ceiling > 0, Ceiling, CutHz, FeedDb);
        }

        /// <summary>The sound on its way to a controller: 10 ms at a time, and
        /// past a chain that has nothing to do.</summary>
        private static float[] Play(MirrorChain chain, float[] sound)
        {
            for (int at = 0; at < sound.Length; at += 960)
            {
                var read = sound.AsSpan(at, Math.Min(960, sound.Length - at));
                if (chain.Active) chain.Process(read, read.Length / 2);
            }
            return sound;
        }

        /// <summary>A tone of 0.3 on the left side alone, so that crossfeed has
        /// something to do.</summary>
        private static float[] Tone(double hz, int from, int frames)
        {
            var sound = new float[frames * 2];
            for (int i = 0; i < frames; i++) sound[i * 2] = (float)(0.3 * Math.Sin(2 * Math.PI * hz * (from + i) / Rate));
            return sound;
        }

        /// <summary>A pad's chain with these bands alone, behind the 20 ms in
        /// which they come in.</summary>
        private static MirrorChain Equalizer(params EqBand[] bands)
        {
            var chain = new MirrorChain(Rate);
            new Pad(EqBandCodec.Encode(bands)).Bring(chain);
            Play(chain, new float[2 * Rate / 50]);
            return chain;
        }

        [Fact]
        public void Eq_NoBands_IsInactive() => Assert.False(Equalizer().Active);

        /// <summary>A 0 dB peaking band is the identity, so it is dropped
        /// rather than costing a biquad per sample per channel.</summary>
        [Fact]
        public void Eq_ZeroGainPeak_IsDropped()
        {
            Assert.False(Equalizer(new EqBand { Type = EqBandType.Peaking, FrequencyHz = 1000, GainDb = 0f }).Active);
        }

        /// <summary>A boost at the band frequency raises that tone's level,
        /// and a cut lowers it. Measured on a settled sine rather than on
        /// coefficients, so it survives any future change of filter library.</summary>
        [Theory]
        [InlineData(+9f, true)]
        [InlineData(-9f, false)]
        public void Eq_PeakingBand_MovesItsOwnFrequency(float gainDb, bool louder)
        {
            const float f = 1000f;
            float Rms(float[] b)
            {
                double s = 0; int n = 0;
                for (int i = b.Length; i > b.Length / 2; i -= 2) { s += b[i - 2] * b[i - 2]; n++; }
                return (float)Math.Sqrt(s / n);
            }

            const int n2 = 24000;
            var dry = new float[n2 * 2];
            for (int i = 0; i < n2; i++)
            {
                float v = (float)(0.4 * Math.Sin(2 * Math.PI * f * i / Rate));
                dry[i * 2] = v; dry[i * 2 + 1] = v;
            }
            var wet = (float[])dry.Clone();

            var eq = Equalizer(new EqBand { Type = EqBandType.Peaking, FrequencyHz = f, GainDb = gainDb, Q = 1.0f });
            Assert.True(eq.Active);
            eq.Process(wet, n2);

            float dryRms = Rms(dry), wetRms = Rms(wet);
            if (louder) Assert.True(wetRms > dryRms * 1.5f, $"boost did not raise level ({wetRms} vs {dryRms})");
            else Assert.True(wetRms < dryRms * 0.75f, $"cut did not lower level ({wetRms} vs {dryRms})");
        }

        /// <summary>A disabled band contributes nothing.</summary>
        [Fact]
        public void Eq_DisabledBand_IsSkipped()
        {
            Assert.False(Equalizer(new EqBand { Enabled = false, Type = EqBandType.Peaking, FrequencyHz = 1000, GainDb = 12f }).Active);
        }

        /// <summary>How many dB louder a pad with that band plays a tone of
        /// that frequency, from its answer to one single sample.</summary>
        private static double PlayedDb(EqBand band, double hz)
        {
            var eq = Equalizer(band);
            var buf = new float[Rate * 2];
            buf[0] = buf[1] = 1f;
            eq.Process(buf, Rate);
            double re = 0, im = 0;
            for (int i = 0; i < Rate; i++)
            {
                re += buf[i * 2] * Math.Cos(2 * Math.PI * hz * i / Rate);
                im += buf[i * 2] * Math.Sin(2 * Math.PI * hz * i / Rate);
            }
            return 20 * Math.Log10(Math.Sqrt(re * re + im * im));
        }

        /// <summary>The Q of a shelf is the one of the file it came from and of
        /// the curve on the page. It was taken for the cookbook's shelf slope,
        /// so an AutoEq shelf of 5.5 dB with Q 0.7 played 0.4 dB beside its
        /// curve, and one of 12 dB with Q 2 played 4 dB beside it.</summary>
        [Theory]
        [InlineData(EqBandType.LowShelf, 105f)]
        [InlineData(EqBandType.HighShelf, 10000f)]
        public void Eq_AShelfPlaysTheCurveThePageDraws(EqBandType type, float shelfHz)
        {
            foreach (float gain in new[] { -24f, -4.2f, 5.5f, 12f, 24f })
                foreach (float q in new[] { 0.4f, 0.7f, 1.2f, 2f, 5f })
                {
                    var band = new EqBand { Type = type, FrequencyHz = shelfHz, GainDb = gain, Q = q };
                    foreach (double times in new[] { 0.3, 0.6, 0.8, 1, 1.2, 1.9 })
                    {
                        double drawn = EqResponse.MagnitudeDb(new[] { band }, shelfHz * times, Rate), played = PlayedDb(band, shelfHz * times);
                        Assert.True(Math.Abs(drawn - played) < 0.1, $"{type} {gain} dB Q {q} at {shelfHz * times} Hz: {played} dB played, {drawn} dB drawn");
                    }
                }
        }

        /// <summary>A narrow shelf with a high gain has no slope in the
        /// cookbook: the root of a negative number made every number of the
        /// filter NaN, and the controller was silent until somebody changed the
        /// band.</summary>
        [Theory]
        [InlineData(5f, 12f)]
        [InlineData(2f, 24f)]
        [InlineData(EqBand.MaxQ, EqBand.MaxGainDb)]
        public void Eq_ANarrowShelfWithAHighGainStillPlays(float q, float gainDb)
        {
            foreach (var type in new[] { EqBandType.LowShelf, EqBandType.HighShelf })
                foreach (float gain in new[] { gainDb, -gainDb })
                {
                    var eq = Equalizer(new EqBand { Type = type, FrequencyHz = 1000f, GainDb = gain, Q = q });
                    var buf = new float[4800 * 2];
                    for (int i = 0; i < 4800; i++) buf[i * 2] = buf[i * 2 + 1] = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * i / Rate));
                    eq.Process(buf, 4800);
                    Assert.All(buf, v => Assert.True(float.IsFinite(v)));
                    Assert.Contains(buf, v => Math.Abs(v) > 0.001f);
                }
        }

        /// <summary>How far a tone of 0.3 moves from one sample to the next
        /// at most, on either side: before the pad is set a second time, in the
        /// 20 ms after it, and when it is over.</summary>
        private static (double Before, double There, double After) Steps(double hz, Pad first, Pad second)
        {
            const int n = 24000;
            double before = 0, there = 0, after = 0;
            // The second setting comes at several places of the wave.
            for (int at = n / 2; at < n / 2 + 500; at += 41)
            {
                var chain = new MirrorChain(Rate);
                first.Bring(chain);
                var sound = Play(chain, Tone(hz, 0, at));
                second.Bring(chain);
                sound = sound.Concat(Play(chain, Tone(hz, at, n - at))).ToArray();
                for (int i = n / 4 * 2; i < n * 2; i++)
                {
                    double step = Math.Abs(sound[i] - sound[i - 2]);
                    if (i < at * 2) before = Math.Max(before, step);
                    else if (i < (at + Rate / 50) * 2) there = Math.Max(there, step);
                    else if (i > (n - n / 5) * 2) after = Math.Max(after, step);
                }
            }
            return (before, there, after);
        }

        private static void AssertNoJump(string what, double hz, Pad first, Pad second)
        {
            var (before, there, after) = Steps(hz, first, second);
            Assert.True(there <= Math.Max(before, after) * 1.25, $"{what}, {hz} Hz: a step of {there} where {before} and {after} are the most");
        }

        // The first bands of AutoEq's profile for the Sennheiser HD 800.
        private static Pad Headphone(float shelfHz = 105f, float shelfDb = 6.4f, float peakHz = 1928f, int bands = 4) => new(EqBandCodec.Encode(new[]
        {
            new EqBand { Type = EqBandType.LowShelf, FrequencyHz = shelfHz, GainDb = shelfDb, Q = 0.7f },
            new EqBand { FrequencyHz = peakHz, GainDb = 3.5f, Q = 1.28f },
            new EqBand { FrequencyHz = 176f, GainDb = -2f, Q = 0.58f },
            new EqBand { Type = EqBandType.HighShelf, FrequencyHz = 10000f, GainDb = -4.2f, Q = 0.7f },
        }[..bands]));

        /// <summary>The worker of the controllers' sound hands a pad its
        /// settings again every five seconds. Filters that have heard nothing
        /// took the place of the running ones each time, and a tone of 50 Hz
        /// jumped a hundred times as far as it ever moves from one sample to
        /// the next.</summary>
        [Theory]
        [InlineData(50)]
        [InlineData(100)]
        [InlineData(440)]
        [InlineData(3000)]
        public void Eq_TheSameBandsAgain_ChangeNoSample(double hz)
        {
            var (before, there, _) = Steps(hz, Headphone(), Headphone());
            Assert.True(there <= before * 1.0001, $"{hz} Hz: a step of {there} where {before} is the most");
        }

        /// <summary>The same for the whole chain of a pad: the preamp,
        /// crossfeed and the limiter keep their state too.</summary>
        [Fact]
        public void TheChain_TheSameSettingsAgain_ChangeNoSample()
        {
            var pad = Headphone() with { PreampDb = -3, Crossfeed = CrossfeedStage.Custom, CutHz = 650, FeedDb = 9.5, Ceiling = 50 };
            MirrorChain once = new(Rate), again = new(Rate);
            pad.Bring(once);
            pad.Bring(again);
            var random = new Random(5);
            for (int block = 0; block < 40; block++)
            {
                var a = new float[960];
                for (int i = 0; i < a.Length; i++) a[i] = (float)(random.NextDouble() * 1.6 - 0.8);
                var b = (float[])a.Clone();
                once.Process(a, 480);
                if (block % 3 == 1) pad.Bring(again);
                again.Process(b, 480);
                Assert.Equal(a, b);
            }
        }

        /// <summary>A band that is dragged on the curve is set at each move of
        /// the mouse. The new filters go on from what the old ones
        /// heard.</summary>
        [Theory]
        [InlineData(50)]
        [InlineData(100)]
        [InlineData(440)]
        [InlineData(3000)]
        public void Eq_ABandThatMoves_MakesNoJump(double hz)
        {
            foreach (var moved in new[] { Headphone(shelfHz: 115f), Headphone(shelfDb: 7.4f), Headphone(peakHz: 2100f), Headphone(bands: 3) })
                AssertNoJump("a band moves", hz, Headphone(), moved);
        }

        // ───────────────────────── the chain of a pad ─────────────────────────

        private const string Shelf = "LSC:105:6:0.7:1", Peak = "PK:60:-9:1:1";

        public static TheoryData<string, Pad, Pad> Changes => new()
        {
            { "the equalizer comes", new(), new(Shelf) },
            { "the equalizer goes", new(Shelf), new() },
            { "the equalizer goes before the limiter", new(Shelf, -3, Ceiling: 98), new(Ceiling: 98) },
            { "a band goes", new(Shelf + "|" + Peak), new(Peak) },
            { "the preamp", new(Shelf, -6), new(Shelf, 3) },
            { "crossfeed comes", new(), new(Crossfeed: CrossfeedStage.JanMeier) },
            { "crossfeed goes", new(Crossfeed: CrossfeedStage.JanMeier), new() },
            { "another crossfeed", new(Crossfeed: CrossfeedStage.HighCrossfeed), new(Crossfeed: CrossfeedStage.JanMeier) },
            { "crossfeed's cutoff", new(Crossfeed: CrossfeedStage.Custom), new(Crossfeed: CrossfeedStage.Custom, CutHz: 710) },
            { "crossfeed's feed", new(Crossfeed: CrossfeedStage.Custom), new(Crossfeed: CrossfeedStage.Custom, FeedDb: 5) },
            { "the limiter comes", new(), new(Ceiling: 20) },
            { "the limiter goes", new(Ceiling: 20), new() },
        };

        /// <summary>Whatever the user changes while a controller plays comes in
        /// over 20 ms, as in Remote Play. Without that way between them, a low
        /// tone falls to half its height from one sample to the next when the
        /// equalizer goes off.</summary>
        [Theory]
        [MemberData(nameof(Changes))]
        public void TheChain_AChangeWhileItPlays_MakesNoJump(string what, Pad first, Pad second)
        {
            foreach (double hz in new[] { 50.0, 440 }) AssertNoJump(what, hz, first, second);
        }

        /// <summary>A chain with nothing switched on is passed over, so it does
        /// not hear how the sound goes on and ends. What is switched on after
        /// that begins anew. An equalizer that went on from the sound it heard
        /// last would play the end of it into the silence.</summary>
        [Theory]
        [InlineData(Shelf)]
        [InlineData("PK:31:6.9:1.41:1")]
        [InlineData("PK:20:12:10:1")]
        public void TheChain_SwitchedOnAgainInSilence_IsSilent(string bands)
        {
            var chain = new MirrorChain(Rate);
            new Pad(bands).Bring(chain);
            Play(chain, Tone(50, 0, 12100));
            new Pad().Bring(chain);
            Play(chain, Tone(50, 12100, 1540));
            Assert.False(chain.Active);
            new Pad(bands).Bring(chain);
            Assert.Equal(0, Play(chain, new float[9600]).Max(Math.Abs));
        }

        /// <summary>While nobody changes a setting, each sample is what the
        /// preamp, crossfeed, the equalizer and the limiter make of it one after
        /// the other, with each filter's result rounded to single precision. A
        /// band at 24 kHz and above plays at the highest frequency a band may
        /// have.</summary>
        [Fact]
        public void TheChain_PlaysItsPartsOneAfterTheOther()
        {
            const string bands = Shelf + "|" + Peak + "|PK:30000:6:1:1|LP:26000:0:0.7:1|HSC:10000:-4.2:0.7:1";
            var chain = new MirrorChain(Rate);
            new Pad(bands, -3.5f, CrossfeedStage.Custom, 650, 9.5, 60).Bring(chain);
            var crossfeed = new CrossfeedStage();
            crossfeed.SetParams(CrossfeedStage.Custom, Rate, 650, 9.5f);
            var highest = EqBandCodec.Decode(bands.Replace(":30000:", ":21600:").Replace(":26000:", ":21600:"));
            var filters = new EqFilters(EqFilters.Of(highest, Rate), 2, single: true);
            var limiter = new LimiterStage();
            limiter.SetParams(true, 0.6f, Rate);
            float preamp = (float)Math.Pow(10, -3.5 / 20);

            var random = new Random(11);
            int heard = 0;
            // The Bluetooth of a DualSense takes 512 frames at a time, and some more or fewer when it catches up.
            foreach (int frames in new[] { 480, 512, 516, 508 })
                for (int read = 0; read < 20; read++, heard += frames)
                {
                    var sound = new float[frames * 2];
                    for (int i = 0; i < sound.Length; i++) sound[i] = (float)(random.NextDouble() * 1.8 - 0.9);
                    var parts = sound.Select(v => v * preamp).ToArray();
                    crossfeed.Process(parts, frames);
                    filters.Process(parts);
                    limiter.Process(parts, frames);
                    chain.Process(sound, frames);
                    // The settings come in over the first 20 ms.
                    if (heard >= Rate / 50) Assert.Equal(parts, sound);
                }
        }

        /// <summary>A pad gets its settings again every five seconds, and the
        /// same ones make nothing new.</summary>
        [Fact]
        public void TheChain_TheSameSettingsAgain_AllocateNothing()
        {
            var chain = new MirrorChain(Rate);
            var pad = Headphone() with { PreampDb = -3, Crossfeed = CrossfeedStage.Custom, CutHz = 650, FeedDb = 9.5, Ceiling = 50 };
            const int times = 2000;
            for (int i = 0; i < times; i++) pad.Bring(chain);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < times; i++) pad.Bring(chain);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            // The smallest object takes 24 bytes, and the runtime may make something of its own once.
            Assert.True(allocated < 24 * times, $"{allocated} bytes for {times} times");
        }

        /// <summary>With nothing switched on there is nothing to do, and neither
        /// is there 20 ms after the last thing was switched off. Crossfeed is for
        /// headphones, so for a speaker it is nothing either.</summary>
        [Fact]
        public void TheChain_WithNothingSwitchedOn_HasNothingToDo()
        {
            var chain = new MirrorChain(Rate);
            Assert.False(chain.Active);
            new Pad().Bring(chain);
            Assert.False(chain.Active);
            chain.Configure(CrossfeedStage.JanMeier, true, string.Empty, 0, false, 98);
            Assert.False(chain.Active);

            new Pad(Shelf, -3, CrossfeedStage.JanMeier, Ceiling: 98).Bring(chain);
            Assert.True(chain.Active);
            Play(chain, Tone(50, 0, 4800));
            new Pad().Bring(chain);
            Play(chain, Tone(50, 4800, 960));
            Assert.False(chain.Active);
        }

        // ───────────────────────── limiter ─────────────────────────

        /// <summary>THE GUARANTEE. The ceiling is never exceeded, on any
        /// sample, however hot the input. Gain riding reduces how often the
        /// clamp is reached; the clamp is what makes the ceiling true, because
        /// there is no lookahead to catch a transient.</summary>
        [Fact]
        public void Limiter_NeverExceedsTheCeiling()
        {
            var lim = new LimiterStage();
            lim.SetParams(true, 0.9f, Rate);

            var rnd = new Random(99);
            const int n = 48000;
            var buf = new float[n * 2];
            for (int i = 0; i < n * 2; i++) buf[i] = (float)(rnd.NextDouble() * 8 - 4);   // wildly over full scale
            // a step transient the envelope cannot have anticipated
            for (int i = 1000; i < 1010; i++) { buf[i * 2] = 40f; buf[i * 2 + 1] = -40f; }

            lim.Process(buf, n);

            foreach (var v in buf)
                Assert.True(Math.Abs(v) <= 0.9f + 1e-6f, $"limiter let {v} through a 0.9 ceiling");
        }

        /// <summary>The limiter leaves a frame alone in which it has nothing to
        /// do. Each sample is the same as if it had worked on all of them, in a
        /// quiet sound, in a loud one, on the way from one to the other, and next
        /// to a sample that is no number.</summary>
        [Fact]
        public void Limiter_PlaysEachSampleAsItsFormulaSays()
        {
            const int n = 48000;
            const float ceiling = 0.9f;
            var random = new Random(23);
            var sound = new float[n * 2];
            for (int i = 0; i < sound.Length; i++) sound[i] = (float)((random.NextDouble() * 2 - 1) * (1 + 0.6 * Math.Sin(2 * Math.PI * i / 30000)));
            (sound[40000], sound[40001], sound[40004], sound[40005], sound[60000]) = (2, float.NaN, 3, -0f, float.NegativeInfinity);

            float attack = 1f - (float)Math.Exp(-1.0 / (1.0 * 0.001 * Rate)), release = 1f - (float)Math.Exp(-1.0 / (80.0 * 0.001 * Rate)), env = 0;
            var formula = (float[])sound.Clone();
            int alone = 0, held = 0;
            for (int i = 0; i < n; i++)
            {
                float peak = Math.Max(Math.Abs(formula[i * 2]), Math.Abs(formula[i * 2 + 1]));
                env += (peak > env ? attack : release) * (peak - env);
                float gain = env > ceiling ? ceiling / env : 1f;
                for (int side = 0; side < 2; side++) formula[i * 2 + side] = Math.Clamp(formula[i * 2 + side] * gain, -ceiling, ceiling);
                if (gain == 1f && peak <= ceiling) alone++; else held++;
                if (i % 480 == 479 && (!float.IsFinite(env) || env < 1e-20f)) env = 0;
            }

            var limiter = new LimiterStage();
            limiter.SetParams(true, ceiling, Rate);
            for (int at = 0; at < n; at += 480) limiter.Process(sound.AsSpan(at * 2, 960), 480);
            Assert.Equal(formula.Select(BitConverter.SingleToInt32Bits), sound.Select(BitConverter.SingleToInt32Bits));
            Assert.True(alone > n / 10 && held > n / 10, $"{alone} frames alone and {held} held");
        }

        /// <summary>Disabled is bit-exact passthrough.</summary>
        [Fact]
        public void Limiter_Off_LeavesTheBufferUntouched()
        {
            var lim = new LimiterStage();
            lim.SetParams(false, 0.9f, Rate);
            var buf = new float[] { 3f, -3f, 0.1f, -0.1f };
            var copy = (float[])buf.Clone();
            lim.Process(buf, 2);
            Assert.Equal(copy, buf);
        }

        /// <summary>Quiet material passes without gain reduction, so the
        /// limiter is not a compressor on everything.</summary>
        [Fact]
        public void Limiter_QuietSignal_PassesUnchanged()
        {
            var lim = new LimiterStage();
            lim.SetParams(true, 0.9f, Rate);
            const int n = 2048;
            var buf = new float[n * 2];
            for (int i = 0; i < n; i++)
            {
                float v = (float)(0.2 * Math.Sin(2 * Math.PI * 440 * i / Rate));
                buf[i * 2] = v; buf[i * 2 + 1] = v;
            }
            var copy = (float[])buf.Clone();
            lim.Process(buf, n);
            for (int i = 0; i < buf.Length; i++)
                Assert.Equal(copy[i], buf[i], 5);
        }

        // ───────────── the contract every stage owes the lane ─────────────

        /// <summary>As many frames as went in come out, and what lies behind
        /// them in the buffer stays. The Bluetooth lane rate-matches against an
        /// adaptive cushion, so a stage that changed the frame count would not
        /// merely sound wrong, it would fight that control loop.</summary>
        [Fact]
        public void EveryStage_PreservesFrameCount()
        {
            const int n = 777;
            var crossfeed = new CrossfeedStage();
            crossfeed.SetParams(CrossfeedStage.HighEasy, Rate);
            var limiter = new LimiterStage();
            limiter.SetParams(true, 0.9f, Rate);
            var chain = new MirrorChain(Rate);
            new Pad("PK:800:6:0.707:1", 2, CrossfeedStage.HighEasy, Ceiling: 20).Bring(chain);
            foreach (var process in new Action<float[], int>[] { (b, f) => crossfeed.Process(b, f), (b, f) => limiter.Process(b, f), (b, f) => chain.Process(b, f) })
                for (int times = 0; times < 3; times++)
                {
                    var buf = new float[(n + 10) * 2];
                    Array.Fill(buf, 0.25f);
                    process(buf, n);
                    Assert.All(buf[..(n * 2)], v => Assert.True(float.IsFinite(v)));
                    Assert.All(buf[(n * 2)..], v => Assert.Equal(0.25f, v));
                }
        }

        // ───────────────────────── AutoEq import ─────────────────────────

        private const string Sennheiser = @"
Preamp: -6.7 dB
Filter 1: ON LSC Fc 105 Hz Gain 5.5 dB Q 0.70
Filter 2: ON PK Fc 1050 Hz Gain -3.5 dB Q 1.20
Filter 3: ON HSC Fc 10000 Hz Gain 2.0 dB Q 0.70
Filter 4: OFF PK Fc 4000 Hz Gain 1.0 dB Q 2.00
";

        [Fact]
        public void AutoEq_ParsesBandsTypesAndPreamp()
        {
            var (bands, preamp) = AutoEqProfile.Parse(Sennheiser);
            Assert.Equal(-6.7f, preamp, 2);
            Assert.Equal(4, bands.Count);

            Assert.Equal(EqBandType.LowShelf, bands[0].Type);
            Assert.Equal(105f, bands[0].FrequencyHz, 2);
            Assert.Equal(5.5f, bands[0].GainDb, 2);
            Assert.Equal(0.70f, bands[0].Q, 2);

            Assert.Equal(EqBandType.Peaking, bands[1].Type);
            Assert.Equal(-3.5f, bands[1].GainDb, 2);

            Assert.Equal(EqBandType.HighShelf, bands[2].Type);

            Assert.False(bands[3].Enabled);   // the OFF row round-trips as disabled
        }

        /// <summary>A pasted profile is user input. One unparseable line must
        /// not lose the other twenty.</summary>
        [Fact]
        public void AutoEq_SkipsJunkWithoutLosingGoodBands()
        {
            var (bands, _) = AutoEqProfile.Parse(
                "hello\nFilter 1: ON PK Fc 100 Hz Gain 1.0 dB Q 1.0\n???\nFilter 2: ON XX Fc 200 Hz Gain 1.0 dB Q 1.0\nFilter 3: ON PK Fc 300 Hz Gain 2.0 dB Q 1.0\n");
            Assert.Equal(2, bands.Count);      // the unknown XX type is dropped
            Assert.Equal(100f, bands[0].FrequencyHz, 2);
            Assert.Equal(300f, bands[1].FrequencyHz, 2);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   \n  \n")]
        public void AutoEq_EmptyInput_IsEmptyNotAnException(string text)
        {
            var (bands, preamp) = AutoEqProfile.Parse(text);
            Assert.Empty(bands);
            Assert.Equal(0f, preamp);
        }

        /// <summary>Parsed bands drive the EQ, which is the whole point of
        /// supporting the format.</summary>
        [Fact]
        public void AutoEq_ParsedProfile_BuildsAWorkingEq()
        {
            var (bands, _) = AutoEqProfile.Parse(Sennheiser);
            Assert.True(Equalizer(bands.ToArray()).Active);
        }
    }
}
