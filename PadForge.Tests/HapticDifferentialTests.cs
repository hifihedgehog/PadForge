using System;
using System.Collections.Generic;
using Xunit;
using PadForge.Engine.Haptics;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace PadForge.Tests
{
    /// <summary>
    /// Executed-evidence harness for issue #147. Where the cite-verify passes
    /// argue the code matches the references by reading, these tests RUN the
    /// device-independent logic and check the output: the encoder against an
    /// independent re-implementation of the joycon-singer formula, and the
    /// PCM->tone reducer against synthetic sine waves with a known pitch. This is
    /// the closest thing to a hardware confirmation for everything short of the
    /// actual actuator (the coil's acoustic response is the only residual).
    /// </summary>
    public class HapticDifferentialTests
    {
        private const int Rate = 8000;   // HapticToneService.ReduceRate
        private const int Tick = 80;     // HapticToneService.SamplesPerTick

        // ── Reducer: pitch detection on synthetic sines (the risky DSP) ──

        private static (float Hz, float Amp) DetectSine(float freq, float amp, int ticks = 30)
        {
            var r = new HapticToneReducer(Rate);
            var buf = new float[Tick];
            double ph = 0, dph = 2.0 * Math.PI * freq / Rate;
            (float Hz, float Amp) last = (0f, 0f);
            for (int t = 0; t < ticks; t++)
            {
                for (int i = 0; i < Tick; i++) { buf[i] = (float)(amp * Math.Sin(ph)); ph += dph; }
                last = r.Push(buf, Tick);
            }
            return last;
        }

        [Theory]
        [InlineData(45f)]    // low band that the short-lag-bias defect mispitched to ~1333 Hz
        [InlineData(55f)]
        [InlineData(73f)]
        [InlineData(90f)]
        [InlineData(110f)]
        [InlineData(147f)]
        [InlineData(220f)]
        [InlineData(330f)]
        [InlineData(440f)]
        [InlineData(587f)]
        [InlineData(784f)]
        public void Reducer_DetectsPureSinePitch_NoOctaveError(float freq)
        {
            var (hz, amp) = DetectSine(freq, 0.5f);
            Assert.True(amp > 0.1f, $"expected a voiced amplitude for a {freq} Hz tone, got {amp}");
            // The quantization is coarse (Hz = 8000/lag), so allow the nearest
            // achievable lag, but EXCLUDE octave errors (0.5x / 2x) and the
            // short-lag-bias failure (a low tone reported near maxFreq).
            Assert.InRange(hz, freq * 0.80f, freq * 1.22f);
        }

        [Fact]
        public void Reducer_Silence_ReportsZeroAmplitude()
        {
            var r = new HapticToneReducer(Rate);
            var buf = new float[Tick]; // all zero
            (float Hz, float Amp) last = (0f, 0f);
            for (int t = 0; t < 20; t++) last = r.Push(buf, Tick);
            Assert.Equal(0f, last.Amp);
        }

        [Theory]
        [InlineData(0)]    // phase-aligned beep onset
        [InlineData(3)]    // beep starts mid-tick (offset samples), worst-case alignment
        [InlineData(7)]
        [InlineData(40)]
        public void Reducer_AfterReset_BeepOnsetIsStable_NoGarble(int startOffset)
        {
            // Simulate the Audio group test beep (880 Hz) starting from an idle reducer.
            // Every voiced tick from the onset must report ~880 with NO octave error /
            // garble. "Hit or miss" garble = some onset tick lands on a wrong lag
            // because the autocorrelation window is too short.
            var r = new HapticToneReducer(Rate);
            var buf = new float[Tick];
            double ph = 2.0 * Math.PI * 880.0 / Rate * startOffset; // vary onset phase
            double dph = 2.0 * Math.PI * 880.0 / Rate;
            float prev = -1f;
            for (int t = 0; t < 12; t++)
            {
                for (int i = 0; i < Tick; i++) { buf[i] = (float)(1.0 * Math.Sin(ph)); ph += dph; }
                var (hz, amp) = r.Push(buf, Tick);
                if (amp <= 0.1f) continue;
                Assert.InRange(hz, 880f * 0.80f, 880f * 1.22f); // no octave error
                // Consecutive voiced ticks must not jump more than the Triton re-arm
                // threshold (3% + 1 Hz). A tick-to-tick jitter past that re-triggers
                // the 0x83 attack every tick = audible garble on a steady tone.
                if (prev > 0f)
                    Assert.True(Math.Abs(hz - prev) <= prev * 0.03f + 1f,
                        $"onset jitter {prev}->{hz} Hz exceeds the re-arm threshold (garble)");
                prev = hz;
            }
        }

        [Fact]
        public void Reducer_RealResampledTestBeep_PitchDoesNotJitter()
        {
            // Reproduce the EXACT Audio group test-beep chain that garbles on hardware:
            // 880 Hz full-scale sine @ 48 kHz -> mixer -> stereo->mono -> WDL resample
            // to 8 kHz -> reducer. The resampler's anti-aliasing ripple on a pure
            // full-scale tone is the layer the pure-8kHz onset test skipped. If the
            // per-tick pitch jumps past the Triton re-arm threshold, the 0x83 attack
            // re-floods every jittered tick -- the reported "garbled test tone".
            var mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)) { ReadFully = true };
            mixer.AddMixerInput(new SignalGenerator(48000, 2) { Type = SignalGeneratorType.Sin, Frequency = 880, Gain = 1.0 });
            var mono = new StereoToMonoSampleProvider(mixer) { LeftVolume = 0.5f, RightVolume = 0.5f };
            var resampled = new WdlResamplingSampleProvider(mono, 8000);

            var r = new HapticToneReducer(8000);
            var buf = new float[80];
            float prev = -1f;
            var pitches = new List<float>();
            for (int t = 0; t < 60; t++) // ~0.6 s of the beep
            {
                resampled.Read(buf, 0, 80);
                var (hz, amp) = r.Push(buf, 80);
                if (amp <= 0.1f) continue;
                pitches.Add(hz);
                if (prev > 0f)
                    Assert.True(Math.Abs(hz - prev) <= prev * 0.03f + 1f,
                        $"resampled-beep pitch jitter {prev}->{hz} Hz at tick {t} (garble). Sequence: {string.Join(",", pitches)}");
                prev = hz;
            }
            Assert.NotEmpty(pitches);
        }

        [Fact]
        public void Reducer_Amplitude_TracksInputLevel()
        {
            var (_, loud) = DetectSine(220f, 0.8f);
            var (_, soft) = DetectSine(220f, 0.1f);
            Assert.True(loud > soft, $"louder input must report a higher amplitude (loud {loud} vs soft {soft})");
            Assert.True(loud <= 1.0f, $"amplitude must clamp to 1.0, got {loud}");
        }

        // ── JoyCon encoder: independent re-implementation of rumble.h, diffed ──

        // Independent port of joycon-singer rumble.h encode_rumble, written fresh
        // from the formula (using the authoritative 0.12f amplitude threshold that
        // rumble_data_table.md:30 specifies, the same deliberate value PadForge
        // uses). A byte mismatch here means a transcription error (precedence,
        // cast point, shift, rounding mode) in one of the two writings.
        // It leaves the formula in two places, where the formula leaves the
        // table. Amplitude 0 is the stop group, as main_pc.cpp:222-226 sends
        // it. A code of 0x60 or less has no place in the high band
        // (rumble_data_table.md:21), and it goes there an octave up.
        private static byte[] RefEncodeJoyCon(float freq, float amp)
        {
            if (!(amp > 0f)) return new byte[] { 0x00, 0x01, 0x40, 0x40 };
            while (freq < 41.0f) freq *= 2.0f;
            while (freq > 626.0f) freq *= 0.5f;
            if (amp > 0.8f) amp = 0.8f;

            int encFreq = (int)MathF.Round(MathF.Log2(freq / 10.0f) * 32.0f, MidpointRounding.AwayFromZero);
            int high = encFreq <= 0x60 ? encFreq + 0x20 : encFreq;
            int hf = (high - 0x60) * 4;
            int lf = encFreq - 0x40;

            int encAmp = 0;
            if (amp > 0.23f) encAmp = (int)Math.Max(0f, MathF.Round(MathF.Log2(amp * 8.7f) * 32.0f, MidpointRounding.AwayFromZero));
            else if (amp > 0.12f) encAmp = (int)Math.Max(0f, MathF.Round(MathF.Log2(amp * 17.0f) * 16.0f, MidpointRounding.AwayFromZero));

            int hfAmp = encAmp * 2;
            int lfAmp = (encAmp >> 1) + 0x40;
            return new byte[]
            {
                (byte)(hf & 0xFF),
                (byte)(((hf >> 8) & 0xFF) | (hfAmp & 0xFF)),
                (byte)((lf & 0xFF) | ((lfAmp << 7) & 0x80)),
                (byte)(lfAmp >> 1),
            };
        }

        [Fact]
        public void JoyConEncoder_MatchesIndependentReimpl_AcrossFullSweep()
        {
            int checkd = 0;
            for (float f = 41f; f <= 626f; f += 3f)
            {
                for (float a = 0f; a <= 0.8f; a += 0.02f)
                {
                    var got = HapticToneEncoder.EncodeJoyConRumble(f, a);
                    var exp = RefEncodeJoyCon(f, a);
                    Assert.True(exp[0] == got[0] && exp[1] == got[1] && exp[2] == got[2] && exp[3] == got[3],
                        $"mismatch at f={f} a={a}: exp {BitConverter.ToString(exp)} got {BitConverter.ToString(got)}");
                    checkd++;
                }
            }
            Assert.True(checkd > 7000, $"sweep should cover thousands of points, covered {checkd}");
        }

        /// <summary>Every frequency from 0 to 1300 Hz at every amplitude from 0
        /// to 1. These bytes drive a real motor, so each group stays inside the
        /// table: a high code from 0x0004 to 0x01FC and a low one from 0x01 to
        /// 0x7F (rumble_data_table.md:21 and :23), and no amplitude above
        /// C8 / 00 72, the last one it calls safe (:327 and :329). Both bands
        /// play the same tone or the high one its octave, and silence is the
        /// stop group at every frequency.</summary>
        [Fact]
        public void JoyConEncoder_WholeRange_StaysInsideTheTable()
        {
            byte[] stop = HapticToneEncoder.JoyConNeutral();
            for (int half = 0; half <= 2600; half++)
            {
                float f = half * 0.5f;
                for (int percent = 0; percent <= 100; percent++)
                {
                    float a = percent / 100f;
                    byte[] b = HapticToneEncoder.EncodeJoyConRumble(f, a);
                    bool right;
                    if (percent == 0)
                        right = stop.AsSpan().SequenceEqual(b);
                    else
                    {
                        int high = ((b[1] & 0x01) << 8) | b[0], low = b[2] & 0x7F;
                        int tone = low + 0x40, highTone = high / 4 + 0x60;
                        right = high is >= 0x0004 and <= 0x01FC && high % 4 == 0
                            && low is >= 0x01 and <= 0x7F
                            && highTone == (tone <= 0x60 ? tone + 0x20 : tone)
                            && (b[1] & 0xFE) <= 0xC8 && b[3] is >= 0x20 and <= 0x72
                            // A tone the high band holds has the bytes of the
                            // formula, unchanged. 0 Hz plays as the lowest tone.
                            && RefEncodeJoyCon(half == 0 ? 41f : f, a).AsSpan().SequenceEqual(b);
                    }
                    if (!right) Assert.Fail($"{f} Hz at {a}: {BitConverter.ToString(b)}");
                }
            }
        }

        /// <summary>The lowest tones, against the table's own rows. 41 Hz is low
        /// code 01 (:61), and the high band plays its octave, 82 Hz, 04 00
        /// (:93). 80 Hz is low code 20 and has no high code (:92), so its octave
        /// goes there, 160 Hz, 80 00 (:124). 82 Hz has both.</summary>
        [Theory]
        [InlineData(41f, 0x01, 0x0004)]
        [InlineData(80f, 0x20, 0x0080)]
        [InlineData(82f, 0x21, 0x0004)]
        public void JoyConEncoder_LowTones_HaveTheTablesCodes(float hz, int low, int high)
        {
            byte[] b = HapticToneEncoder.EncodeJoyConRumble(hz, 0.5f);
            Assert.Equal((low, high), (b[2] & 0x7F, ((b[1] & 0x01) << 8) | b[0]));
        }

        [Fact]
        public void JoyConEncoder_OctaveFoldsOutOfBand_AndNeverThrows()
        {
            // A sub-band 55 Hz note and a super-band 2000 Hz note must both encode
            // (folded into 41..626), not throw and not clip to a wrong byte.
            var low = HapticToneEncoder.EncodeJoyConRumble(20f, 0.5f);   // folds up
            var high = HapticToneEncoder.EncodeJoyConRumble(2500f, 0.5f); // folds down
            Assert.Equal(4, low.Length);
            Assert.Equal(4, high.Length);
        }

        // ── Steam encoders: invariants the references pin exactly ──

        [Theory]
        [InlineData(220f)]
        [InlineData(440f)]
        [InlineData(880f)]
        public void Steam2015_Period_Equals_MagicOverFrequency(float freq)
        {
            var blob = HapticToneEncoder.EncodeSteamClassic(freq, durationSeconds: -1.0);
            ushort expPeriod = (ushort)((1.0 / freq) * 495483.0);
            Assert.Equal(0x8F, blob[0]);
            Assert.Equal(0x07, blob[1]);
            Assert.Equal((byte)(expPeriod % 0xFF), blob[3]);
            Assert.Equal((byte)(expPeriod / 0xFF), blob[4]);
            // Square wave: pulse-low period repeats pulse-high.
            Assert.Equal(blob[3], blob[5]);
            Assert.Equal(blob[4], blob[6]);
            // Sustain repeat 0x7FFF.
            Assert.Equal(0x7FFF % 0xFF, blob[7]);
            Assert.Equal(0x7FFF / 0xFF, blob[8]);
        }

        [Fact]
        public void SteamDeck_UsesClassic0x8F_NotJupiter()
        {
            // The Deck reuses the 2015 Steam Controller 0x8F encoder (proven on the
            // Deck by SteamControllerSinger), so a Deck tone is a 0x8F period square,
            // not the removed 0xEA Jupiter report.
            var d = HapticToneEncoder.EncodeSteamClassic(440f, durationSeconds: -1.0, haptic: 0);
            Assert.Equal(0x8F, d[0]);
        }
    }
}
