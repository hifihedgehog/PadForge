using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.Haptics;
using PadForge.Engine.RemotePlay.Media;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What the grips of a 2026 Steam Controller play for a rumble
    /// (<see cref="TritonGripRumble"/>) and for a DualSense trigger effect
    /// (<see cref="TritonTriggerHaptics"/>), read from the samples.
    /// </summary>
    public class TritonGripEffectTests
    {
        private const int Rate = 8000, Block = 15;

        /// <summary>Two triggers and the samples their grips got.</summary>
        private sealed class Grips
        {
            public readonly TritonTriggerHaptics Triggers = new();
            public readonly List<float> Left = [], Right = [];
            public float Strength = 1f;
            public long Now;

            /// <summary>Plays that many seconds with the triggers where the
            /// functions of the time put them, and answers when it
            /// began.</summary>
            public double Play(double seconds, Func<double, double> right = null, Func<double, double> left = null)
            {
                double began = Right.Count / (double)Rate;
                var stereo = new float[Block * 2];
                for (int block = 0; block < seconds * Rate / Block; block++)
                {
                    double t = block * (double)Block / Rate;
                    if (right != null) Triggers.Move(true, (float)right(t));
                    if (left != null) Triggers.Move(false, (float)left(t));
                    Array.Clear(stereo);
                    Triggers.AddTo(stereo, Rate, Strength, Now);
                    for (int i = 0; i < Block; i++)
                    {
                        Left.Add(stereo[i * 2]);
                        Right.Add(stereo[i * 2 + 1]);
                    }
                    Now += Block * MediaClock.Second / Rate;
                }
                return began;
            }

            public double End => Right.Count / (double)Rate;
        }

        private static byte[] Bytes(params int[] values)
        {
            var block = new byte[11];
            for (int i = 0; i < values.Length; i++) block[i] = (byte)values[i];
            return block;
        }

        /// <summary>The game's effects come from one thread and the end of
        /// the stream from another. Whatever they do at the same time, a
        /// trigger the game took its effect off has none.</summary>
        [Fact]
        public void AnEffectTakenOff_IsOff_WhileTheStreamEnds()
        {
            var triggers = new TritonTriggerHaptics();
            byte[] effect = Bytes(0x01, 0, 100), off = Bytes();
            using var over = new System.Threading.CancellationTokenSource();
            var stream = new System.Threading.Thread(() => { while (!over.IsCancellationRequested) triggers.Reset(); }) { IsBackground = true };
            stream.Start();
            int stands = 0;
            for (int turn = 0; turn < 100_000; turn++)
            {
                triggers.Set(true, effect);
                triggers.Set(true, off);
                triggers.Wanted(0);
                // A trigger that moves has something to say only with an
                // effect on it.
                if (triggers.Move(true, turn % 2 == 0 ? 0.4f : 0.6f)) stands++;
            }
            over.Cancel();
            stream.Join();
            Assert.Equal(0, stands);
        }

        /// <summary>A block of type 0x21 or 0x26 with a strength of 0 to 8
        /// for each tenth of the pull (TriggerEffectGenerator
        /// MultiplePositionFeedback and MultiplePositionVibration).</summary>
        private static byte[] Zones(int type, int frequency, params int[] strengths)
        {
            int active = 0;
            uint force = 0;
            for (int zone = 0; zone < strengths.Length; zone++)
            {
                if (strengths[zone] == 0) continue;
                active |= 1 << zone;
                force |= (uint)(strengths[zone] - 1) << zone * 3;
            }
            var block = Bytes(type, active, active >> 8);
            BitConverter.TryWriteBytes(block.AsSpan(3), force);
            block[9] = (byte)frequency;
            return block;
        }

        private static byte[] From(int type, int zone, int strength, int frequency = 0)
            => Zones(type, frequency, Enumerable.Range(0, 10).Select(z => z >= zone ? strength : 0).ToArray());

        private static byte[] Between(int type, int start, int end, int b3, int b4 = 0, int b5 = 0)
        {
            int mask = 1 << start | 1 << end;
            return Bytes(type, mask, mask >> 8, b3, b4, b5);
        }

        private static float Peak(List<float> samples, double from, double to)
            => samples.Skip((int)(from * Rate)).Take((int)((to - from) * Rate)).Select(Math.Abs).DefaultIfEmpty(0f).Max();

        /// <summary>When each blow above that level began: a sample past it
        /// after six milliseconds without one.</summary>
        private static List<double> Blows(List<float> samples, double from, double to, float level)
        {
            var found = new List<double>();
            int last = -Rate;
            for (int i = (int)(from * Rate); i < Math.Min(samples.Count, to * Rate); i++)
            {
                if (Math.Abs(samples[i]) < level) continue;
                if (i - last > Rate * 6 / 1000) found.Add(i / (double)Rate);
                last = i;
            }
            return found;
        }

        /// <summary>The strength of one frequency, by a windowed Fourier
        /// sum.</summary>
        private static double Tone(List<float> samples, double hz, double from, double to, int rate = Rate)
        {
            double re = 0, im = 0, sum = 0;
            int first = (int)(from * rate), count = (int)((to - from) * rate);
            for (int i = 0; i < count; i++)
            {
                double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / count), a = 2 * Math.PI * hz * i / rate;
                re += w * samples[first + i] * Math.Cos(a);
                im += w * samples[first + i] * Math.Sin(a);
                sum += w;
            }
            return 2 * Math.Sqrt(re * re + im * im) / sum;
        }

        [Fact]
        public void AResistance_ClicksWhereItSetsIn_AndIsSilentWhileTheTriggerIsHeld()
        {
            var grips = new Grips();
            grips.Triggers.Set(true, From(0x21, 4, 8));
            double before = grips.Play(0.3, t => Math.Min(0.39, t * 4));
            Assert.Equal(0f, Peak(grips.Right, before, grips.End));
            double pull = grips.Play(0.02, t => 0.39 + t * 2);
            double held = grips.Play(0.5, t => 0.43);
            Assert.InRange(Peak(grips.Right, pull, held + 0.02), 0.5f, 0.7f);
            Assert.Equal(0f, Peak(grips.Right, held + 0.1, grips.End));
        }

        [Fact]
        public void AStiffTrigger_TicksAsItMoves_TheStifferTheStronger_AndLessOnTheWayBack()
        {
            float[] peaks = [.. new[] { 2, 8 }.Select(strength =>
            {
                var grips = new Grips();
                grips.Triggers.Set(true, From(0x21, 2, strength));
                grips.Play(0.2, t => 0.25);
                double pull = grips.Play(0.5, t => 0.25 + t);
                float there = Peak(grips.Right, pull, grips.End);
                Assert.InRange(Blows(grips.Right, pull, grips.End, there / 3).Count, 9, 11);
                grips.Play(0.1);
                double back = grips.Play(0.5, t => 0.75 - t);
                Assert.InRange(Peak(grips.Right, back, back + 0.45), there * 0.4f, there * 0.6f);
                return there;
            })];
            Assert.InRange(peaks[1] / peaks[0], 1.6f, 2.4f);
        }

        [Fact]
        public void AWeapon_KnocksOnceWhereItBreaks_AndAgainOnceItWasLetGo()
        {
            var grips = new Grips();
            grips.Triggers.Set(true, Between(0x25, 3, 5, 7));
            double pull = grips.Play(0.4, t => t / 0.4);
            // The start of the resistance is a click, the break point at
            // half the pull is the hardest blow.
            float start = Peak(grips.Right, pull, pull + 0.199);
            Assert.InRange(start, 0.4f, 0.7f);
            double knock = Blows(grips.Right, pull, grips.End, 0.75f).Single();
            Assert.InRange(knock - pull, 0.2, 0.21);
            Assert.InRange(Peak(grips.Right, pull, grips.End), 0.95f, 1.1f);

            // Not let go below the start, so there is nothing to break.
            double half = grips.Play(0.6, t => t < 0.3 ? 1 - t * 2 : 0.4 + (t - 0.3) * 2);
            Assert.InRange(Peak(grips.Right, half, grips.End), 0f, 0.01f);

            double again = grips.Play(0.8, t => t < 0.4 ? 1 - t * 2.4 : (t - 0.4) * 2.4);
            Assert.Single(Blows(grips.Right, again, grips.End, 0.75f));
        }

        [Fact]
        public void APullFasterThanABlock_StillKnocks()
        {
            var grips = new Grips();
            grips.Triggers.Set(true, Between(0x25, 3, 5, 7));
            grips.Play(0.1, t => 0);
            double pull = grips.Play(0.1, t => 1);
            Assert.InRange(Peak(grips.Right, pull, pull + 0.006), 0.95f, 1.1f);
        }

        [Fact]
        public void ABow_TicksMoreAsItIsDrawn_AndSnaps()
        {
            var grips = new Grips();
            grips.Triggers.Set(true, Between(0x22, 2, 8, 7 | 7 << 3));
            double pull = grips.Play(1, t => t);
            float early = Peak(grips.Right, pull + 0.26, pull + 0.4), late = Peak(grips.Right, pull + 0.65, pull + 0.79);
            Assert.InRange(late / early, 1.8f, 4f);
            Assert.InRange(Peak(grips.Right, pull + 0.8, pull + 0.82), 0.95f, 1.2f);
            Assert.Equal(0f, Peak(grips.Right, pull + 0.98, grips.End));
        }

        [Fact]
        public void AResistanceThatEndsUnderThePull_IsABreakToo()
        {
            var grips = new Grips();
            grips.Triggers.Set(true, Zones(0x21, 0, 0, 0, 0, 8, 8, 0, 0, 0, 0, 0));
            double pull = grips.Play(0.5, t => t * 2);
            Assert.InRange(Blows(grips.Right, pull, grips.End, 0.75f).Single() - pull, 0.25, 0.26);
        }

        [Fact]
        public void AForceThatChangesUnderAHeldTrigger_IsFelt()
        {
            var grips = new Grips();
            grips.Triggers.Set(true, From(0x21, 2, 2));
            grips.Play(0.3, t => 0.6);
            grips.Triggers.Set(true, From(0x21, 2, 8));
            double stiffer = grips.Play(0.2);
            Assert.InRange(Peak(grips.Right, stiffer, stiffer + 0.01), 0.4f, 0.6f);
            grips.Triggers.Set(true, Bytes(0x05));
            double gone = grips.Play(0.2);
            Assert.InRange(Peak(grips.Right, gone, gone + 0.01), 0.2f, 0.4f);
            Assert.Equal(0f, Peak(grips.Right, gone + 0.1, grips.End));
        }

        [Theory]
        [InlineData(60)]
        [InlineData(100)]
        [InlineData(200)]
        public void AVibration_PlaysAtItsFrequency_AsStrongAsItsZone(int hz)
        {
            var grips = new Grips();
            grips.Triggers.Set(true, Zones(0x26, hz, 0, 0, 0, 0, 2, 2, 2, 8, 8, 8));
            double before = grips.Play(0.3, t => 0.35);
            Assert.Equal(0f, Peak(grips.Right, before, grips.End));
            double light = grips.Play(0.6, t => 0.55), full = grips.Play(0.6, t => 0.95);
            Assert.InRange(Tone(grips.Right, hz, light + 0.05, light + 0.55), 0.19, 0.21);
            Assert.InRange(Tone(grips.Right, hz, full + 0.05, full + 0.55), 0.78, 0.82);
            double off = grips.Play(0.2, t => 0);
            Assert.Equal(0f, Peak(grips.Right, off + 0.01, grips.End));
        }

        [Theory]
        [InlineData(8)]
        [InlineData(20)]
        [InlineData(40)]
        public void ASlowVibration_IsThatManyBlowsASecond_TheFirstAtOnce(int hz)
        {
            var grips = new Grips();
            grips.Triggers.Set(true, From(0x26, 3, 8, hz));
            grips.Play(0.1, t => 0);
            double fire = grips.Play(2, t => 0.8);
            var blows = Blows(grips.Right, fire, grips.End, 0.6f);
            Assert.InRange(blows[0] - fire, 0, 0.004);
            Assert.InRange(blows.Count, 2 * hz - 1, 2 * hz + 1);
            for (int i = 1; i < blows.Count; i++) Assert.InRange(blows[i] - blows[i - 1], 0.97 / hz, 1.03 / hz);
            if (hz == 8) Assert.InRange(Peak(grips.Right, blows[1] + 0.06, blows[2] - 0.002), 0f, 0.01f);
        }

        [Fact]
        public void Galloping_StrikesTwiceACycle()
        {
            var grips = new Grips();
            // Feet at 2 and 5 eighths, four cycles a second, in the last
            // half of the pull.
            grips.Triggers.Set(true, Between(0x23, 5, 9, 5 | 2 << 3, 4));
            double before = grips.Play(0.2, t => 0.4);
            Assert.Equal(0f, Peak(grips.Right, before, grips.End));
            double ride = grips.Play(1, t => 0.9);
            var blows = Blows(grips.Right, ride, grips.End, 0.3f);
            Assert.InRange(blows.Count, 7, 9);
            Assert.InRange(blows[0] - ride, 0, 0.004);
            for (int i = 1; i < blows.Count; i++)
                Assert.InRange(blows[i] - blows[i - 1], (i % 2 == 1 ? 0.09375 : 0.15625) - 0.002, (i % 2 == 1 ? 0.09375 : 0.15625) + 0.002);
        }

        [Fact]
        public void AMachine_GoesBackAndForthBetweenItsTwoStrengths()
        {
            var grips = new Grips();
            // Strengths 0 and 7, 100 Hz, back and forth in 0.4 seconds.
            grips.Triggers.Set(true, Between(0x27, 1, 9, 0 | 7 << 3, 100, 4));
            double on = grips.Play(0.8, t => 0.9);
            foreach (int half in new[] { 0, 1, 2, 3 })
                Assert.InRange(Tone(grips.Right, 100, on + half * 0.2 + 0.02, on + half * 0.2 + 0.18), half % 2 == 0 ? 0 : 0.77, half % 2 == 0 ? 0.01 : 0.83);
        }

        [Fact]
        public void EachTrigger_PlaysInTheGripOfItsSide()
        {
            var grips = new Grips();
            grips.Triggers.Set(false, From(0x26, 1, 8, 100));
            grips.Play(0.3, t => 1, t => 1);
            Assert.InRange(Peak(grips.Left, 0.1, 0.3), 0.7f, 0.9f);
            Assert.Equal(0f, Peak(grips.Right, 0, 0.3));
        }

        [Theory]
        [InlineData(0x01, 128)]
        [InlineData(0x11, 10)]
        public void TheOlderResistances_StartWhereTheySay(int type, int force)
        {
            var grips = new Grips();
            grips.Triggers.Set(true, Bytes(type, 102, force));
            double pull = grips.Play(0.5, t => t);
            Assert.InRange(Blows(grips.Right, pull, grips.End, 0.5f).Single() - pull, 0.4, 0.412);
        }

        [Theory]
        [InlineData(0x02, 128)]
        [InlineData(0x12, 10)]
        public void TheOlderWeapons_BreakWhereTheySay(int type, int force)
        {
            var grips = new Grips();
            grips.Triggers.Set(true, Bytes(type, 76, 153, force));
            double pull = grips.Play(0.8, t => t);
            Assert.InRange(Blows(grips.Right, pull, grips.End, 0.75f).Single() - pull, 0.6, 0.612);
        }

        [Fact]
        public void TheOlderVibration_PlaysAtItsFrequency_AndABlockWithoutAMeaningChangesNothing()
        {
            var grips = new Grips();
            grips.Triggers.Set(true, Bytes(0x06, 80, 64, 51));
            grips.Triggers.Set(true, Bytes(0xFC, 1, 2, 3));
            grips.Play(0.5, t => 0.9);
            Assert.InRange(Tone(grips.Right, 80, 0.05, 0.45), 0.39, 0.41);
        }

        [Fact]
        public void ATriggerHeldAtAnEdge_DoesNotChatter()
        {
            var random = new Random(5);
            var grips = new Grips();
            grips.Triggers.Set(true, From(0x21, 4, 8));
            grips.Play(0.1, t => 0.405);
            double held = grips.Play(2, t => 0.4 + (random.NextDouble() - 0.5) * 0.009);
            Assert.InRange(Peak(grips.Right, held + 0.1, grips.End), 0f, 0.001f);
        }

        [Fact]
        public void TheUsersStrength_ScalesIt_AndZeroIsSilence()
        {
            foreach (float strength in new[] { 0f, 0.5f })
            {
                var grips = new Grips { Strength = strength };
                grips.Triggers.Set(true, From(0x26, 1, 8, 100));
                grips.Play(0.3, t => 1);
                Assert.InRange(Peak(grips.Right, 0.1, 0.3), 0.79f * strength, 0.81f * strength);
            }
        }

        [Fact]
        public void TheStream_IsWantedFromTheFirstMove_UntilTwoSecondsAfterTheLastBlow()
        {
            const long second = MediaClock.Second;
            var grips = new Grips();
            Assert.False(grips.Triggers.Move(true, 0.5f));
            Assert.False(grips.Triggers.Wanted(0));
            Assert.False(grips.Triggers.Move(true, 0f));

            Assert.False(grips.Triggers.Set(true, From(0x21, 4, 8)));
            Assert.False(grips.Triggers.Wanted(0));
            Assert.True(grips.Triggers.Move(true, 0.1f));
            Assert.False(grips.Triggers.Move(true, 0.2f));
            Assert.True(grips.Triggers.Wanted(0));
            Assert.True(grips.Triggers.Wanted(second - 1));
            Assert.False(grips.Triggers.Wanted(second));

            grips.Now = 10 * second;
            Assert.True(grips.Triggers.Move(true, 0.45f));
            Assert.True(grips.Triggers.Wanted(grips.Now));
            grips.Play(1);
            Assert.True(grips.Triggers.Wanted(12 * second));
            Assert.False(grips.Triggers.Wanted(13 * second));

            // The game arms a trigger that is pulled already.
            Assert.True(grips.Triggers.Set(true, From(0x26, 1, 8, 30)));
        }

        private static List<float>[] Rumble(int rate, int block, params (double Seconds, ushort Low, ushort High)[] orders)
        {
            var rumble = new TritonGripRumble();
            var sides = new List<float>[] { [], [] };
            var stereo = new float[block * 2];
            foreach (var (seconds, low, high) in orders)
            {
                rumble.Set(low, high);
                for (int i = 0; i < seconds * rate / block; i++)
                {
                    Array.Clear(stereo);
                    rumble.AddTo(stereo, rate);
                    for (int k = 0; k < block; k++)
                    {
                        sides[0].Add(stereo[k * 2]);
                        sides[1].Add(stereo[k * 2 + 1]);
                    }
                }
            }
            Assert.Equal(orders[^1].Low != 0 || orders[^1].High != 0, rumble.Playing);
            return sides;
        }

        [Theory]
        [InlineData(8000, 15)]
        [InlineData(4000, 31)]
        public void TheHeavyMotor_IsALowToneOnTheLeft_AndTheLightOneAHigherOnTheRight(int rate, int block)
        {
            var heavy = Rumble(rate, block, (1.5, 65535, 0));
            Assert.InRange(20 * Math.Log10(Tone(heavy[0], 52, 0.5, 1.5, rate)), -5.2, -4.8);
            Assert.All(heavy[1], value => Assert.Equal(0f, value));

            var light = Rumble(rate, block, (1.5, 0, 65535));
            Assert.InRange(20 * Math.Log10(Tone(light[1], 74, 0.5, 1.5, rate)), -8.2, -7.8);
            Assert.All(light[0], value => Assert.Equal(0f, value));
        }

        [Fact]
        public void AFaintRumble_IsFainterAndLower()
        {
            var faint = Rumble(Rate, Block, (2, 6554, 6554));
            Assert.InRange(20 * Math.Log10(Tone(faint[0], 41.2, 1, 2)), -18.7, -18.3);
            Assert.InRange(20 * Math.Log10(Tone(faint[1], 57.8, 1, 2)), -14.5, -14.1);
        }

        [Fact]
        public void AShortKick_StaysAKick()
        {
            var kick = Rumble(Rate, Block, (0.05, 65535, 65535), (0.6, 0, 0));
            foreach (var side in kick)
            {
                float top = Peak(side, 0, 0.65);
                Assert.InRange(Peak(side, 0, 0.055), 0.2f, 0.6f);
                Assert.InRange(Peak(side, 0.25, 0.65), 0f, top * 0.25f);
                Assert.Equal(0f, Peak(side, 0.45, 0.65));
            }
        }

        [Fact]
        public void ARumbleThatJumps_MakesNoStepInTheSamples()
        {
            var rumble = Rumble(Rate, Block, (0.3, 65535, 65535), (0.02, 0, 0), (0.3, 20000, 65535), (0.5, 0, 0));
            foreach (var side in rumble)
                for (int i = 1; i < side.Count; i++)
                    Assert.InRange(Math.Abs(side[i] - side[i - 1]), 0f, 0.035f);
        }
    }
}
