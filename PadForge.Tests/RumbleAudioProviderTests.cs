using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine.Common;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Issue #236: the WASAPI sample provider's DSP contract. Rendering
    /// runs against the RumbleAudioService's published packs, so each test
    /// publishes through the real poll-thread surface (generation checked)
    /// and silences in teardown. The levels are static, and the tests of the
    /// settings run an input manager that writes every slot's
    /// (UpdateRumbleAudioLane, SilenceAll), so these run in their collection.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class RumbleAudioProviderTests : IDisposable
    {
        private const int TestSlot = 7;

        public RumbleAudioProviderTests() => RumbleAudioService.SilenceSlot(TestSlot);
        public void Dispose()
        {
            RumbleAudioService.SilenceSlot(TestSlot);
            RumbleAudioService.StopTest(TestSlot);
        }

        private static void Publish(int slot, long pack)
            => RumbleAudioService.PublishIfCurrent(slot, RumbleAudioService.GetGeneration(slot), pack);

        private static RumbleAudioSampleProvider.Voice[] OneVoice(
            int slot, int voice = 0, int freq = 40, float gain = 1f,
            bool left = true, bool right = true)
            => new[]
            {
                new RumbleAudioSampleProvider.Voice
                {
                    Slot = slot, VoiceIndex = voice, FrequencyHz = freq,
                    Gain = gain, ToLeft = left, ToRight = right,
                },
            };

        private static float[] Render(RumbleAudioSampleProvider p, int frames)
        {
            var bytes = new byte[frames * 8];
            int got = p.Read(bytes, 0, bytes.Length);
            Assert.Equal(bytes.Length, got);
            var samples = new float[frames * 2];
            Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
            return samples;
        }

        [Fact]
        public void SilentPack_RendersExactZeros()
        {
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(OneVoice(TestSlot));
            Publish(TestSlot, 0L);
            var s = Render(p, 4800);
            foreach (var v in s) Assert.Equal(0f, v);
        }

        [Fact]
        public void FullVoice_RendersAToneWithinHeadroomClamp()
        {
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(OneVoice(TestSlot));
            Publish(TestSlot, LfeOutputState.Pack(65535, 0, 0, 0));
            // A second's worth so the envelope fully settles.
            var s = Render(p, 48000);
            float peak = 0f;
            for (int i = s.Length / 2; i < s.Length; i++)
                peak = Math.Max(peak, Math.Abs(s[i]));
            // One full voice at gain 1 renders at the fixed headroom.
            Assert.InRange(peak, 0.2f, 0.26f);
        }

        [Fact]
        public void Envelope_RampsInsteadOfStepping()
        {
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(OneVoice(TestSlot));
            Publish(TestSlot, LfeOutputState.Pack(65535, 0, 0, 0));
            var s = Render(p, 480); // first 10 ms
            // The very first samples must be near zero (click suppression),
            // not the settled amplitude.
            float earlyPeak = 0f;
            for (int i = 0; i < 20; i++) earlyPeak = Math.Max(earlyPeak, Math.Abs(s[i]));
            Assert.True(earlyPeak < 0.02f, $"first samples jumped to {earlyPeak}");
        }

        [Fact]
        public void ZeroTarget_DecaysToExactZero_NoZeroHold()
        {
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(OneVoice(TestSlot));
            Publish(TestSlot, LfeOutputState.Pack(65535, 0, 0, 0));
            Render(p, 4800);
            // The game writes zero (PWM low phase): the tone must decay to
            // EXACT zero within the short ramp, never hold.
            Publish(TestSlot, 0L);
            Render(p, 4800); // 100 ms, far beyond the ~5 ms tau
            var tail = Render(p, 480);
            foreach (var v in tail) Assert.Equal(0f, v);
        }

        [Fact]
        public void EqualFrequencyVoices_ArePhaseLocked_NeverCancel()
        {
            // Two 60 Hz voices on different slots-worth of routing summed
            // on one endpoint must reinforce (2x amplitude), not cancel.
            var p = new RumbleAudioSampleProvider();
            var voices = new[]
            {
                OneVoice(TestSlot, voice: 2, freq: 60)[0],
                OneVoice(TestSlot, voice: 3, freq: 60)[0],
            };
            p.SetVoices(voices);
            Publish(TestSlot, LfeOutputState.Pack(0, 0, 65535, 65535));
            var s = Render(p, 48000);
            float peak = 0f;
            for (int i = s.Length / 2; i < s.Length; i++)
                peak = Math.Max(peak, Math.Abs(s[i]));
            // Two phase-locked full voices sum to 2.0 * headroom (0.5).
            Assert.InRange(peak, 0.45f, 0.52f);
        }

        [Fact]
        public void CompositeClamp_BoundsTheSum()
        {
            // Four full-scale voices at gain 1 sum to 4 * 0.25 = 1.0 at
            // coincident peaks; nothing may exceed the clamp.
            var p = new RumbleAudioSampleProvider();
            var voices = new[]
            {
                OneVoice(TestSlot, 0, 60)[0],
                OneVoice(TestSlot, 1, 60)[0],
                OneVoice(TestSlot, 2, 60)[0],
                OneVoice(TestSlot, 3, 60)[0],
            };
            p.SetVoices(voices);
            Publish(TestSlot, LfeOutputState.Pack(65535, 65535, 65535, 65535));
            var s = Render(p, 48000);
            foreach (var v in s) Assert.InRange(v, -1f, 1f);
        }

        [Fact]
        public void StereoRouting_KeepsVoicesOnTheirChannels()
        {
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(OneVoice(TestSlot, voice: 0, freq: 40, left: true, right: false));
            Publish(TestSlot, LfeOutputState.Pack(65535, 0, 0, 0));
            var s = Render(p, 48000);
            float rightPeak = 0f;
            for (int i = 1; i < s.Length; i += 2)
                rightPeak = Math.Max(rightPeak, Math.Abs(s[i]));
            Assert.Equal(0f, rightPeak);
        }

        [Fact]
        public void FadeOut_ReachesCompleteSilence()
        {
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(OneVoice(TestSlot));
            Publish(TestSlot, LfeOutputState.Pack(65535, 0, 0, 0));
            Render(p, 4800);
            p.BeginFadeOut();
            Render(p, 4800); // 100 ms of fade
            Assert.True(p.FadeComplete());
            var tail = Render(p, 480);
            foreach (var v in tail) Assert.Equal(0f, v);
        }

        [Fact]
        public void StaleProducer_WatchdogSilences()
        {
            // A pack older than the watchdog window renders as silence
            // even though it is nonzero (the producer died without its
            // explicit silence edge).
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(OneVoice(TestSlot));
            Publish(TestSlot, LfeOutputState.Pack(65535, 0, 0, 0));
            var published = (long[])typeof(RumbleAudioService)
                .GetField("_lastPublishMs", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            published[TestSlot] = Environment.TickCount64 - 5000;
            foreach (var v in Render(p, 4800)) Assert.Equal(0f, v);
            // The same pack sounds while it is fresh. The stamp is a minute
            // ahead, so it stays fresh however slow the test runs.
            published[TestSlot] = Environment.TickCount64 + 60_000;
            Assert.Contains(Render(p, 4800), v => v != 0f);
        }

        [Fact]
        public void SilenceEdge_BeatsInFlightPublish()
        {
            // The generation contract: a publish that captured its
            // generation before a silence edge must be discarded.
            int gen = RumbleAudioService.GetGeneration(TestSlot);
            RumbleAudioService.SilenceSlot(TestSlot);
            RumbleAudioService.PublishIfCurrent(TestSlot, gen, LfeOutputState.Pack(65535, 0, 0, 0));
            Assert.Equal(0L, RumbleAudioService.ReadPack(TestSlot));
        }

        [Fact]
        public void TestLane_NeverTouchesThePublishedPacks()
        {
            // Provenance: the UI test tone must not appear on the pack
            // surface the mapping grid and the poll lane read.
            RumbleAudioService.PulseTestVoice(TestSlot, 0, 500);
            Assert.Equal(0L, RumbleAudioService.ReadPack(TestSlot));
            long test = RumbleAudioService.ReadTestPack(TestSlot, out int sweepHz);
            Assert.Equal(65535, LfeOutputState.Low(test));
            Assert.Equal(0, sweepHz);
            RumbleAudioService.StopTest(TestSlot);
            Assert.Equal(0L, RumbleAudioService.ReadTestPack(TestSlot, out _));
        }

        [Fact]
        public void Sweep_OverridesCarrierWithinClampRange()
        {
            RumbleAudioService.StartSweep(TestSlot, 8000);
            RumbleAudioService.ReadTestPack(TestSlot, out int hz);
            Assert.InRange(hz, 20, 120);
            RumbleAudioService.StopTest(TestSlot);
        }

        [Fact]
        public void Read_AlwaysFillsAndReturnsCount_EvenPartialFrames()
        {
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(Array.Empty<RumbleAudioSampleProvider.Voice>());
            var bytes = new byte[13]; // deliberately not frame-aligned
            for (int i = 0; i < bytes.Length; i++) bytes[i] = 0xAA;
            int got = p.Read(bytes, 0, bytes.Length);
            Assert.Equal(13, got);
            // Trailing partial-frame bytes are zero-filled, not stale.
            for (int i = 8; i < 13; i++) Assert.Equal(0, bytes[i]);
        }

        // ── Minimum Output and Response Curve (#631) ──

        private static RumbleAudioSampleProvider.Voice Shaped(float gain, float minimum, float curve, int voice = 0)
        {
            var v = OneVoice(TestSlot, voice: voice, gain: gain)[0];
            v.Minimum = minimum;
            v.Curve = curve;
            return v;
        }

        /// <summary>The highest sample of one channel from a frame on.</summary>
        private static float Peak(float[] samples, int fromFrame, int channel = 0)
        {
            float peak = 0f;
            for (int i = fromFrame * 2 + channel; i < samples.Length; i += 2)
                peak = Math.Max(peak, Math.Abs(samples[i]));
            return peak;
        }

        /// <summary>With no minimum and a curve of 1, every value a channel
        /// can hold aims at what it did before the two settings, value times
        /// gain, to the last bit.</summary>
        [Theory]
        [InlineData(1f)]
        [InlineData(0.5f)]
        [InlineData(0.73f)]
        [InlineData(0.07f)]
        public void AtTheDefaults_EveryValueKeepsItsTarget(float gain)
        {
            var voice = OneVoice(TestSlot, gain: gain)[0];
            for (int value = 0; value <= 65535; value++)
            {
                float before = value / 65535f * gain;
                float now = RumbleAudioSampleProvider.TargetFor(voice, (ushort)value);
                if (BitConverter.SingleToInt32Bits(now) != BitConverter.SingleToInt32Bits(before))
                    Assert.Fail($"value {value} aims at {now:R} and aimed at {before:R}");
            }
        }

        /// <summary>At the defaults the rendered samples are the ones from
        /// before the two settings. A rumble starts weak, grows, falls and
        /// ends, against the former loop written out here.</summary>
        [Fact]
        public void AtTheDefaults_TheSamplesAreTheOnesBefore()
        {
            const int hz = 40, frames = 1440;   // 30 ms, the renderer's buffer
            const float gain = 0.5f;
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(OneVoice(TestSlot, freq: hz, gain: gain));
            float env = 0f;
            double phase = 0;
            foreach (ushort value in new ushort[] { 257, 12000, 65535, 3000, 0, 0 })
            {
                Publish(TestSlot, LfeOutputState.Pack(value, 0, 0, 0));
                var samples = Render(p, frames);
                float target = value / 65535f * gain;
                for (int n = 0; n < frames; n++)
                {
                    env += (target - env) * (1f / (0.005f * 48000));
                    if (env < 1e-4f && target <= 0f) env = 0f;
                    phase += 2.0 * Math.PI * hz / 48000;
                    if (phase >= 2.0 * Math.PI) phase -= 2.0 * Math.PI;
                    float before = env == 0f ? 0f : env * (float)Math.Sin(phase) * 0.25f;
                    if (samples[n * 2] != before || samples[n * 2 + 1] != before)
                        Assert.Fail($"value {value}, frame {n}: {samples[n * 2]:R}, {before:R} before");
                }
            }
        }

        /// <summary>At full gain the target is the request's formula,
        /// floor + (1 - floor) * intensity^gamma, at every step of a
        /// gamepad's motor value.</summary>
        [Fact]
        public void AtFullGain_TheTargetIsTheRequestsFormula()
        {
            foreach (float floor in new[] { 0f, 0.1f, 0.25f, 0.5f })
                foreach (float gamma in new[] { 0.2f, 0.35f, 0.5f, 0.85f, 1f })
                {
                    var voice = Shaped(1f, floor, gamma);
                    for (int step = 1; step <= 255; step++)
                        Assert.Equal(floor + (1.0 - floor) * Math.Pow(step / 255.0, gamma),
                            RumbleAudioSampleProvider.TargetFor(voice, (ushort)(step * 257)), 1e-6);
                }
        }

        /// <summary>Silence stays silent at every setting. From the weakest
        /// value to the strongest the target never falls, never drops under
        /// the minimum and never passes the gain, which full rumble
        /// reaches.</summary>
        [Fact]
        public void TheTarget_RisesFromTheMinimumToTheGain()
        {
            foreach (float gain in new[] { 1f, 0.5f, 0.37f })
                foreach (float minimum in new[] { 0f, 0.2f, 0.5f })
                    foreach (float curve in new[] { 0.2f, 0.6f, 1f })
                    {
                        var voice = Shaped(gain, Math.Min(minimum, gain), curve);
                        Assert.Equal(0f, RumbleAudioSampleProvider.TargetFor(voice, 0));
                        float last = 0f;
                        for (int value = 1; value <= 65535; value++)
                        {
                            float target = RumbleAudioSampleProvider.TargetFor(voice, (ushort)value);
                            if (target < last || target < voice.Minimum || target > gain)
                                Assert.Fail($"gain {gain}, minimum {minimum}, curve {curve}, value {value}: {target:R} after {last:R}");
                            last = target;
                        }
                        Assert.Equal(gain, last, 1e-6f);
                    }
            // On a straight curve the weakest value plays at the minimum itself.
            Assert.Equal(0.2f, RumbleAudioSampleProvider.TargetFor(Shaped(1f, 0.2f, 1f), 1), 1e-4f);
        }

        /// <summary>A rumble that starts and ends at the highest minimum, each
        /// while the tone's wave stands at its peak, moves no sample further
        /// than the tone and the ramp move one. Without the ramp the step
        /// would be the whole minimum. The end reaches exact zero.</summary>
        [Fact]
        public void AStartAndAnEndAtTheMinimum_DoNotClick()
        {
            var p = new RumbleAudioSampleProvider();
            p.SetVoices(new[] { Shaped(1f, 0.5f, 1f) });
            var all = new List<float>();
            Publish(TestSlot, 0L);
            all.AddRange(Render(p, 300));       // a quarter of a 40 Hz wave, silent
            Publish(TestSlot, LfeOutputState.Pack(RumbleAudioService.WeakestRumble, 0, 0, 0));
            var weakest = Render(p, 5400);      // four and a half waves, to a peak
            all.AddRange(weakest);
            Publish(TestSlot, 0L);
            all.AddRange(Render(p, 4800));      // 100 ms

            float top = Peak(weakest, 3000);
            Assert.Equal(0.502f * 0.25f, top, 1e-4f);
            double most = top * (2 * Math.PI * 40 / 48000 + 1.0 / 240) * 1.01;
            for (int i = 2; i < all.Count; i++)
            {
                double step = Math.Abs(all[i] - all[i - 2]);
                if (step > most) Assert.Fail($"frame {i / 2} steps by {step}, more than {most}");
            }
            for (int i = all.Count - 960; i < all.Count; i++) Assert.Equal(0f, all[i]);
        }

        /// <summary>A second tone leaves the first exactly as it is, because
        /// each is shaped alone. The two play on a side each here, so the
        /// first can be read by itself.</summary>
        [Fact]
        public void ASecondTone_LeavesTheFirstAsItIs()
        {
            float[] Played(ushort second)
            {
                var low = Shaped(1f, 0.3f, 0.5f);
                var high = Shaped(1f, 0.3f, 0.5f, voice: 1);
                low.ToRight = false;
                high.ToLeft = false;
                var p = new RumbleAudioSampleProvider();
                p.SetVoices(new[] { low, high });
                Publish(TestSlot, LfeOutputState.Pack(9000, second, 0, 0));
                return Render(p, 4800);
            }
            var alone = Played(0);
            var both = Played(65535);
            for (int i = 0; i < alone.Length; i += 2) Assert.Equal(alone[i], both[i]);
            Assert.True(Peak(alone, 2400) > 0.1f);
            Assert.Equal(0f, Peak(alone, 0, channel: 1));
            Assert.True(Peak(both, 2400, channel: 1) > 0.2f);
        }

        /// <summary>The Test beside Minimum Output plays the weakest rumble: at
        /// the minimum where one is set, and next to nothing where none is. A
        /// tone's own Test plays the strongest, which is the tone's gain
        /// whatever the two settings are. Neither shows as game rumble.</summary>
        [Fact]
        public void TheTests_PlayTheWeakestRumbleAndTheStrongest()
        {
            float Played(RumbleAudioSampleProvider.Voice voice, ushort value)
            {
                var p = new RumbleAudioSampleProvider();
                p.SetVoices(new[] { voice });
                RumbleAudioService.PulseTestVoice(TestSlot, 0, 5000, value);
                Assert.Equal(0L, RumbleAudioService.ReadPack(TestSlot));
                float peak = Peak(Render(p, 4800), 2400);
                RumbleAudioService.StopTest(TestSlot);
                return peak / 0.25f;
            }
            Assert.InRange(Played(Shaped(0.5f, 0f, 1f), RumbleAudioService.WeakestRumble), 0.0005f, 0.003f);
            Assert.Equal(0.2f, Played(Shaped(0.5f, 0.2f, 1f), RumbleAudioService.WeakestRumble), 0.003f);
            Assert.Equal(0.5f, Played(Shaped(0.5f, 0f, 1f), 65535), 0.003f);
            Assert.Equal(0.5f, Played(Shaped(0.5f, 0.2f, 0.3f), 65535), 0.003f);
        }

        private static List<RumbleAudioSampleProvider.Voice> VoicesOf(RumbleAudioConfig cfg)
        {
            var voices = new List<RumbleAudioSampleProvider.Voice>();
            RumbleAudioService.AddVoices(voices, TestSlot, cfg);
            return voices;
        }

        /// <summary>A config nobody edited makes the four default tones at the
        /// default master gain, with nothing shaped.</summary>
        [Fact]
        public void AConfigAtItsDefaults_MakesTheFourTonesUnshaped()
        {
            var voices = VoicesOf(new RumbleAudioConfig());
            Assert.Equal(new[] { 0, 1, 2, 3 }, voices.Select(v => v.VoiceIndex));
            Assert.Equal(RumbleAudioConfig.DefaultFrequencyHz, voices.Select(v => v.FrequencyHz));
            Assert.All(voices, v =>
            {
                Assert.Equal(TestSlot, v.Slot);
                Assert.Equal(0.5f, v.Gain);
                Assert.Equal(0f, v.Minimum);
                Assert.Equal(1f, v.Curve);
                Assert.True(v.ToLeft && v.ToRight);
            });
        }

        /// <summary>Every tone takes the two settings, held to their ranges
        /// where a settings file has others.</summary>
        [Theory]
        [InlineData(20, 50, 0.2f, 0.5f)]
        [InlineData(50, 20, 0.5f, 0.2f)]
        [InlineData(80, 500, 0.5f, 1f)]
        [InlineData(-5, 0, 0f, 0.2f)]
        public void TheTwoSettings_ReachEveryTone_HeldToTheirRanges(int minimumPercent, int curvePercent, float minimum, float curve)
        {
            var voices = VoicesOf(new RumbleAudioConfig
            {
                MasterGainPercent = 100, MinimumOutputPercent = minimumPercent, ResponseCurvePercent = curvePercent,
            });
            Assert.Equal(4, voices.Count);
            Assert.All(voices, v =>
            {
                Assert.Equal(minimum, v.Minimum);
                Assert.Equal(curve, v.Curve);
            });
        }

        /// <summary>The gains do not scale the minimum, and a tone's gain stays
        /// its ceiling: a tone set quieter than the minimum plays every rumble
        /// at its gain.</summary>
        [Fact]
        public void TheGainIsTheCeilingOfTheMinimum_AndDoesNotScaleIt()
        {
            var cfg = new RumbleAudioConfig { MasterGainPercent = 50, MinimumOutputPercent = 40 };
            cfg.Voices.Add(new RumbleAudioVoice { Source = "Rumble High", GainPercent = 30, FrequencyHz = 80 });
            var voices = VoicesOf(cfg);
            Assert.Equal(0.5f, voices[0].Gain);
            Assert.Equal(0.4f, voices[0].Minimum);
            var quiet = voices[1];
            Assert.Equal(0.15f, quiet.Gain, 1e-6f);
            Assert.Equal(quiet.Gain, quiet.Minimum);
            foreach (ushort value in new ushort[] { 1, 257, 30000, 65535 })
                Assert.Equal(quiet.Gain, RumbleAudioSampleProvider.TargetFor(quiet, value));
        }

        /// <summary>A muted tone and one without gain are left out, a frequency
        /// is held to its range, and controller stereo keeps the low motor and
        /// the left trigger on the left side and the other two on the
        /// right.</summary>
        [Fact]
        public void MutedTonesAreLeftOut_AndStereoKeepsItsSides()
        {
            var cfg = new RumbleAudioConfig { MasterGainPercent = 100, ChannelMode = "Stereo" };
            cfg.Voices.Add(new RumbleAudioVoice { Source = "Rumble Trigger Left", GainPercent = 100, FrequencyHz = 500 });
            var voices = VoicesOf(cfg);
            Assert.Equal(new[] { (0, 40, true, false), (1, 80, false, true), (2, 120, true, false), (3, 60, false, true) },
                voices.Select(v => (v.VoiceIndex, v.FrequencyHz, v.ToLeft, v.ToRight)));

            cfg.Voices.Add(new RumbleAudioVoice { Source = "Rumble Low", Enabled = false, GainPercent = 100, FrequencyHz = 40 });
            cfg.Voices.Add(new RumbleAudioVoice { Source = "Rumble High", GainPercent = 0, FrequencyHz = 80 });
            Assert.Equal(new[] { 2, 3 }, VoicesOf(cfg).Select(v => v.VoiceIndex));
            cfg.MasterGainPercent = 0;
            Assert.Empty(VoicesOf(cfg));
        }
    }
}
