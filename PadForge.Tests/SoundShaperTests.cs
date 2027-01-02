using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine.Sound;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The sound of a linked PC on its way to the speaker
    /// (<see cref="SoundShaper"/>).
    /// </summary>
    public class SoundShaperTests
    {
        private const int Rate = 48000;

        // The first bands of AutoEq's profile for the Sennheiser HD 800.
        private const string Headphone = "LSC:105:6.4:0.7:1|PK:1928:3.5:1.28:1|PK:176:-2:0.58:1|PK:5764:-7.8:3.59:1|HSC:10000:-4.2:0.7:1";

        private static SoundShape Shape(string bands = null, double preamp = 0, int crossfeed = 0, int ceiling = 0) => new()
        {
            EqEnabled = bands != null || preamp != 0,
            EqBands = bands,
            EqPreampDb = preamp,
            CrossfeedLevel = crossfeed,
            LimiterEnabled = ceiling != 0,
            LimiterCeiling = ceiling,
        };

        private static float[] Tone(double hz, double height, int frames, int channels, int rate = Rate)
        {
            var sound = new float[frames * channels];
            for (int i = 0; i < sound.Length; i++) sound[i] = (float)(height * Math.Sin(2 * Math.PI * hz * (i / channels) / rate));
            return sound;
        }

        private static float[] Noise(int frames, int channels, double height = 0.8, int seed = 7)
        {
            var random = new Random(seed);
            var sound = new float[frames * channels];
            for (int i = 0; i < sound.Length; i++) sound[i] = (float)((random.NextDouble() * 2 - 1) * height);
            return sound;
        }

        /// <summary>The sound in pieces of 10 ms, as a speaker takes it. The
        /// second settings come before the frame <paramref name="at"/>.</summary>
        private static float[] Through(float[] sound, int channels, SoundShape first, SoundShape second = null, int at = int.MaxValue, int rate = Rate)
        {
            var shaper = new SoundShaper(rate, channels);
            shaper.Set(first);
            sound = (float[])sound.Clone();
            int piece = rate / 100, frames = sound.Length / channels;
            for (int i = 0; i < frames;)
            {
                if (i == at) shaper.Set(second);
                int n = Math.Min(piece, (i < at ? Math.Min(at, frames) : frames) - i);
                shaper.Process(sound.AsSpan(i * channels, n * channels));
                i += n;
            }
            return sound;
        }

        /// <summary>The most by which the way from one sample to the next
        /// changes. A tone bends little, a jump much.</summary>
        private static double Bend(float[] sound, int channels, int from, int to)
        {
            double most = 0;
            for (int i = from * channels; i < to * channels; i++)
                most = Math.Max(most, Math.Abs((double)sound[i] - 2.0 * sound[i - channels] + sound[i - 2 * channels]));
            return most;
        }

        public static TheoryData<string, SoundShape, SoundShape> Changes => new()
        {
            { "the equalizer comes", null, Shape(Headphone, -6.1) },
            { "the equalizer goes", Shape(Headphone, -6.1), null },
            { "a band moves", Shape(Headphone), Shape(Headphone.Replace("LSC:105", "LSC:130").Replace("PK:1928", "PK:2400")) },
            { "a band goes", Shape(Headphone), Shape(Headphone[..Headphone.LastIndexOf('|')]) },
            { "the preamp", Shape(Headphone, 6), Shape(Headphone, -12) },
            { "crossfeed comes", null, Shape(crossfeed: CrossfeedStage.JanMeier) },
            { "crossfeed changes", Shape(crossfeed: CrossfeedStage.LowCrossfeed), Shape(crossfeed: CrossfeedStage.JanMeier) },
            { "crossfeed goes", Shape(crossfeed: CrossfeedStage.JanMeier), Shape(Headphone) },
            { "the limiter comes", Shape(), Shape(ceiling: 20) },
            { "the limiter goes", Shape(ceiling: 20), Shape() },
        };

        /// <summary>New settings while the sound plays make no click. The same
        /// two sounds put together without the way between them are the control:
        /// there the measure sees a click.</summary>
        [Theory]
        [MemberData(nameof(Changes))]
        public void Set_WhileTheSoundPlays_MakesNoClick(string what, SoundShape first, SoundShape second)
        {
            const int frames = Rate / 2;
            foreach (int channels in new[] { 2, 8 })
            {
                if (channels != 2 && what.StartsWith("crossfeed")) continue;
                double most = 0;
                foreach (double hz in new[] { 60.0, 440 })
                {
                    var sound = Tone(hz, 0.3, frames, channels);
                    // One side alone, so that crossfeed has something to do.
                    if (channels == 2) for (int i = 1; i < sound.Length; i += 2) sound[i] = 0;
                    var before = Through(sound, channels, first);
                    var after = Through(sound, channels, second);
                    double usual = Math.Max(Bend(before, channels, frames / 4, frames), Bend(after, channels, frames / 4, frames));
                    for (int at = frames / 2; at < frames / 2 + Rate / 60; at += 97)
                    {
                        var changed = Through(sound, channels, first, second, at);
                        Assert.Equal(before[..(at * channels)], changed[..(at * channels)]);
                        double bend = Bend(changed, channels, at, frames);
                        Assert.True(bend < usual * 2, $"{what}, {hz} Hz, {channels} channels: a bend of {bend:E2} where {usual:E2} is the most");
                        // And it arrives.
                        for (int i = (at + Rate / 10) * channels; i < changed.Length; i++) Assert.Equal(after[i], changed[i], 1e-3f);

                        var cut = before[..(at * channels)].Concat(after[(at * channels)..]).ToArray();
                        most = Math.Max(most, Bend(cut, channels, at, frames) / usual);
                    }
                }
                Assert.True(most > 20, $"{what}, {channels} channels: without a way between them it bends {most} times as much");
            }
        }

        /// <summary>A caller may leave Process out while nothing is set. What
        /// comes then comes without a click too, though the filters have heard
        /// nothing.</summary>
        [Fact]
        public void Set_AfterAWhileWithoutProcess_MakesNoClick()
        {
            const int frames = Rate / 2, at = Rate / 4;
            var sound = Tone(60, 0.3, frames, 2);
            for (int shift = 0; shift < 800; shift += 97)
            {
                var shaper = new SoundShaper(Rate, 2);
                Assert.False(shaper.Active);
                var changed = (float[])sound.Clone();
                shaper.Set(Shape(Headphone, -6.1, CrossfeedStage.JanMeier, 98));
                Assert.True(shaper.Active);
                shaper.Process(changed.AsSpan((at + shift) * 2));
                double usual = Bend(changed, 2, frames - Rate / 10, frames) + Bend(sound, 2, 2, frames);
                Assert.True(Bend(changed, 2, at, frames) < usual * 2, $"{shift}: {Bend(changed, 2, at, frames):E2} where {usual:E2} is the most");
            }
        }

        /// <summary>And what comes then knows nothing of the sound before that
        /// while. An equalizer that went on from it would play the end of it into
        /// the silence.</summary>
        [Theory]
        [InlineData(Headphone)]
        [InlineData("PK:31:6.9:1.41:1")]
        [InlineData("PK:20:12:10:1")]
        public void Set_AfterAWhileWithoutProcess_BringsNothingBack(string bands)
        {
            foreach (int channels in new[] { 2, 8 })
            {
                var shaper = new SoundShaper(Rate, channels);
                float[] Play(float[] sound)
                {
                    for (int at = 0; at < sound.Length && shaper.Active; at += 480 * channels)
                        shaper.Process(sound.AsSpan(at, Math.Min(480 * channels, sound.Length - at)));
                    return sound;
                }
                shaper.Set(Shape(bands));
                Play(Tone(50, 0.5, 5000, channels));
                shaper.Set(null);
                Play(Tone(50, 0.5, 1700, channels));
                Assert.False(shaper.Active);
                shaper.Set(Shape(bands));
                Assert.Equal(0, Play(new float[9600 * channels]).Max(Math.Abs));
            }
        }

        /// <summary>A band that is dragged hands over new settings all the time,
        /// from another thread and at any moment. The sound stays free of jumps,
        /// and its thread makes nothing new for each packet. The runtime may make
        /// something of its own there once.</summary>
        [Fact]
        public void Set_FromAnotherThreadAllTheTime_NeitherJumpsNorAllocates()
        {
            const int channels = 8, packets = 2000, packet = 480 * channels;
            var shaper = new SoundShaper(Rate, channels);
            shaper.Set(Shape(Headphone, -3, 0, 98));
            var sound = Tone(200, 0.3, 480 * 2 * packets, channels);

            bool over = false;
            int set = 0;
            var user = new Thread(() =>
            {
                for (int i = 0; !Volatile.Read(ref over); i++, set++)
                    shaper.Set(Shape(Headphone.Replace("105", (60 + i % 400).ToString()), -3 - i % 7, 0, i % 5 == 0 ? 0 : 98));
            });
            user.Start();
            long before = 0;
            for (int i = 0; i < 2 * packets; i++)
            {
                // The first half warms up.
                if (i == packets) before = GC.GetAllocatedBytesForCurrentThread();
                shaper.Process(sound.AsSpan(i * packet, packet));
                if (i % 50 == 0) Thread.Sleep(1);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Volatile.Write(ref over, true);
            user.Join();

            // The smallest object takes 24 bytes.
            Assert.True(allocated < 24 * packets, $"{allocated} bytes for {packets} packets");
            Assert.True(set > 20, $"set {set} times");
            // A tone of 200 Hz bends by 7e-4 of its height, and the loudest settings double the height.
            double bend = Bend(sound, channels, 480 * 10, 480 * 2 * packets);
            Assert.True(bend < 0.3 * 2 * 7e-4 * 3, $"a bend of {bend:E2}");
        }

        /// <summary>Each channel gets the same preamp and the same bands, the
        /// low one (the fourth) too.</summary>
        [Theory]
        [InlineData(6)]
        [InlineData(8)]
        public void Process_ManyChannels_AllSoundAsOneDoes(int channels)
        {
            var one = Noise(Rate / 4, 1);
            var all = new float[one.Length * channels];
            for (int i = 0; i < all.Length; i++) all[i] = one[i / channels];
            var shape = Shape(Headphone, -4, CrossfeedStage.JanMeier, 60);
            var single = Through(one, 1, shape);
            var many = Through(all, channels, shape);
            for (int i = 0; i < many.Length; i++) Assert.Equal(single[i / channels], many[i]);
        }

        /// <summary>What comes out of a controller comes out of a speaker too,
        /// so the order of the parts is the same. A controller's filters round
        /// to single precision between them, which is the
        /// difference.</summary>
        [Fact]
        public void Process_TwoChannels_SoundsAsAControllerDoes()
        {
            var sound = Noise(Rate, 2);
            var chain = new MirrorChain(Rate);
            chain.Configure(CrossfeedStage.Custom, false, Headphone, -3.5f, true, 60, 650, 9.5);
            var controller = (float[])sound.Clone();
            for (int i = 0; i < sound.Length; i += 960) chain.Process(controller.AsSpan(i, 960), 480);

            var shape = Shape(Headphone, -3.5, CrossfeedStage.Custom, 60);
            (shape.CrossfeedCutHz, shape.CrossfeedFeedDb) = (650, 9.5);
            var speaker = Through(sound, 2, shape);
            for (int i = Rate / 2; i < sound.Length; i++) Assert.Equal(controller[i], speaker[i], 1e-4f);
        }

        /// <summary>Nothing set, and nothing that can be heard, leaves every
        /// sample as it is, loud ones too.</summary>
        [Fact]
        public void Process_NothingSet_LeavesTheSound()
        {
            var sound = Noise(4800, 6, 1.5);
            SoundShape[] nothing = [null, Shape(), Shape("PK:1000:0:1:1|PK:200:6:1:0"), Shape(crossfeed: 3), new SoundShape { EqBands = Headphone, EqPreampDb = -6, LimiterEnabled = false }];
            foreach (var shape in nothing)
            {
                Assert.Equal(sound, Through(sound, 6, shape));
                var shaper = new SoundShaper(Rate, 6);
                shaper.Set(shape);
                shaper.Process(new float[6 * 1000]);
                Assert.False(shaper.Active);
            }
        }

        /// <summary>The shaper is in use until the old settings have gone, so
        /// whoever asks before each piece of sound hears the whole way.</summary>
        [Fact]
        public void Active_IsTrueUntilTheOldSettingsAreGone()
        {
            var shaper = new SoundShaper(Rate, 2);
            shaper.Set(Shape(Headphone));
            shaper.Process(new float[2 * 4800]);
            shaper.Set(null);
            Assert.True(shaper.Active);
            shaper.Process(new float[2 * 959]);
            Assert.True(shaper.Active);
            shaper.Process(new float[2]);
            Assert.False(shaper.Active);
        }

        /// <summary>What goes in comes out at its place. Nothing comes
        /// before it, and nothing waits.</summary>
        [Fact]
        public void Process_AddsNoDelay()
        {
            var sound = new float[2 * 9600];
            sound[2 * 5000] = sound[2 * 5000 + 1] = 0.5f;
            var shaped = Through(sound, 2, Shape(Headphone, -3, CrossfeedStage.JanMeier, 98));
            Assert.All(shaped[..(2 * 5000)], v => Assert.Equal(0, v));
            Assert.True(shaped[2 * 5000] > 0.2f);
        }

        /// <summary>The loudest channel sets the gain of all of them, and none
        /// gets past the ceiling.</summary>
        [Fact]
        public void Limiter_TakesAllChannelsDownTogether()
        {
            float[] heights = [1f, 0.5f, 0.25f, 0.1f, 0.4f, 0.2f];
            var sound = Tone(300, 1.6, Rate, 6);
            for (int i = 0; i < sound.Length; i++) sound[i] *= heights[i % 6];
            var limited = Through(sound, 6, Shape(ceiling: 70));
            for (int i = 6 * Rate / 2; i < sound.Length; i += 6)
            {
                float gain = limited[i + 2] / sound[i + 2];
                if (Math.Abs(sound[i + 2]) < 0.01f) continue;
                Assert.InRange(gain, 0.3f, 0.7f);
                foreach (int channel in new[] { 1, 3, 4, 5 }) Assert.Equal(gain, limited[i + channel] / sound[i + channel], 1e-4f);
            }
            Assert.True(limited.Skip(6 * 960).Max(Math.Abs) <= 0.7f);
        }

        /// <summary>A band does the same at every rate, as long as the sound has
        /// its frequency. One that lies above everything in the sound does
        /// nothing, where it would have changed what is at the
        /// edge.</summary>
        [Theory]
        [InlineData(8000)]
        [InlineData(11025)]
        [InlineData(16000)]
        [InlineData(22050)]
        [InlineData(32000)]
        [InlineData(44100)]
        [InlineData(48000)]
        [InlineData(96000)]
        [InlineData(192000)]
        public void Process_AnyRate_GivesTheBandItsGain(int rate)
        {
            foreach (int channels in new[] { 1, 2, 6, 8 })
            {
                var sound = Tone(1000, 0.2, rate / 2, channels, rate);
                var shaped = Through(sound, channels, Shape("PK:1000:6:1:1|PK:31:-9:1.41:1|PK:20000:12:4:1|HSC:16000:9:0.7:1"), rate: rate);
                double Loudness(float[] of) => Math.Sqrt(of.Skip(of.Length / 2).Average(v => (double)v * v));
                Assert.InRange(20 * Math.Log10(Loudness(shaped) / Loudness(sound)), 5.9, 6.2);
            }
            var shaper = new SoundShaper(rate, 2);
            shaper.Set(Shape("PK:20000:12:4:1|HSC:16000:9:0.7:1|LP:20000:0:0.7:1"));
            shaper.Process(new float[rate]);
            Assert.Equal(rate > 32000, shaper.Active);
            // A low shelf there is louder everywhere.
            shaper.Set(Shape("LSC:16000:9:0.7:1"));
            Assert.True(shaper.Active);
        }

        /// <summary>The end of a sound runs into zero. Numbers far below
        /// everything there is to hear would take the processor many times as
        /// long as others.</summary>
        [Fact]
        public void Process_Silence_EndsInZero()
        {
            var shaper = new SoundShaper(Rate, 2);
            shaper.Set(Shape("PK:20:12:2:1|" + Headphone, 3, CrossfeedStage.JanMeier, 98));
            shaper.Process(Noise(Rate, 2));
            var silence = new float[2 * 12 * Rate];
            shaper.Process(silence);
            Assert.DoesNotContain(silence, float.IsSubnormal);
            Assert.All(silence[^(2 * Rate)..], v => Assert.Equal(0, v));
        }

        /// <summary>One sample that is no number does not silence what comes
        /// after it.</summary>
        [Fact]
        public void Process_ASampleThatIsNoNumber_DoesNotStay()
        {
            var shaper = new SoundShaper(Rate, 2);
            shaper.Set(Shape(Headphone, 3, CrossfeedStage.JanMeier, 98));
            var bad = Noise(480, 2);
            (bad[100], bad[101]) = (float.NaN, float.PositiveInfinity);
            shaper.Process(bad);
            var sound = Noise(4800, 2);
            shaper.Process(sound);
            Assert.All(sound, v => Assert.InRange(v, -0.98f, 0.98f));
            Assert.Contains(sound, v => Math.Abs(v) > 0.3f);
        }

        /// <summary>After a gap in the sound, nothing of what was before it is
        /// left.</summary>
        [Fact]
        public void Reset_ForgetsTheSoundBefore()
        {
            var shape = Shape(Headphone, 3, CrossfeedStage.JanMeier, 30);
            var shaper = new SoundShaper(Rate, 2);
            shaper.Set(shape);
            shaper.Process(Noise(4800, 2));
            shaper.Reset();
            var silence = new float[960];
            shaper.Process(silence);
            Assert.All(silence, v => Assert.Equal(0, v));
        }
    }
}
