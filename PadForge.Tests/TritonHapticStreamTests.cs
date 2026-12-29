using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.Haptics;
using PadForge.Engine.RemotePlay.Media;
using Xunit;
using Xunit.Abstractions;

namespace PadForge.Tests
{
    /// <summary>
    /// DualSense haptics on a 2026 Steam Controller, from the game's samples
    /// to what the grips play, over a model of the pad and its connection
    /// (<see cref="TritonPadModel"/>). Every time in here is simulated.
    /// </summary>
    public class TritonHapticStreamTests
    {
        private const long Ms = MediaClock.Millisecond, Second = MediaClock.Second;
        private readonly ITestOutputHelper _output;

        public TritonHapticStreamTests(ITestOutputHelper output) => _output = output;

        /// <summary>A format, how long its connection takes for a report,
        /// and how late a hit may be felt.</summary>
        private static (TritonPcmFormat Format, long PacketTime, long MostDelay) Connection(string name) => name switch
        {
            "cable" => (TritonPcmFormat.Cable, 1 * Ms, 31 * Ms),
            "puck" => (TritonPcmFormat.Puck, 2 * Ms, 43 * Ms),
            "narrow" => (TritonPcmFormat.PuckNarrow, 2 * Ms, 52 * Ms),
            _ => (TritonPcmFormat.Bluetooth, 35 * Ms / 10, 62 * Ms),
        };

        /// <summary>The stream, the pad and the game on one clock.</summary>
        private sealed class World
        {
            public readonly TritonPadModel Pad;
            public readonly HapticPlayoutRing Ring = new();
            public readonly TritonHapticStream Stream;
            public Func<long> Late = () => 0;
            public Func<long> GameLate = () => 0;
            public bool Wanted = true;
            public long Now;
            private long _step;

            public World(string connection, double clockError = 0)
            {
                var (format, packetTime, _) = Connection(connection);
                Pad = new TritonPadModel(packetTime, clockError);
                Stream = new TritonHapticStream(format, Pad, Ring);
            }

            /// <summary>Runs until then. The game brings
            /// <paramref name="transfer"/> milliseconds at a time, from the
            /// moment its samples are for, each a function of the time in
            /// seconds.</summary>
            public void Go(long until, int transfer = 10, Func<double, double> wave = null, long phase = 0)
            {
                int frames = transfer * HapticPlayoutRing.Rate / 1000;
                var samples = new short[frames * 2];
                long turn = (Now - phase + transfer * Ms - 1) / (transfer * Ms), arrival = turn * transfer * Ms + phase;
                long due = wave == null ? long.MaxValue : arrival + GameLate();
                while (true)
                {
                    long next = Math.Min(due, _step);
                    if (next > until) break;
                    Now = Math.Max(Now, next);
                    Pad.Advance(Now);
                    if (due <= _step)
                    {
                        for (int i = 0; i < frames; i++)
                        {
                            double value = wave((arrival + i * (double)Second / HapticPlayoutRing.Rate) / Second);
                            samples[i * 2] = samples[i * 2 + 1] = (short)Math.Clamp(Math.Round(value * 32767), -32768, 32767);
                        }
                        Ring.Write(samples, Now);
                        arrival += transfer * Ms;
                        due = Math.Max(Now, arrival + GameLate());
                        continue;
                    }
                    long back = Stream.Step(Now, Wanted);
                    _step = back == long.MaxValue ? Now + 5 * Ms : back + Late();
                }
                Now = until;
                Pad.Advance(Now);
            }

            /// <summary>When the grips first moved that much after that
            /// time.</summary>
            public long Felt(long after, float level)
                => Pad.Played.Where(p => p.Time >= after && Math.Abs(p.Left) >= level).Select(p => p.Time).DefaultIfEmpty(long.MaxValue).First();
        }

        private static double Sine(double hz, double t) => Math.Sin(2 * Math.PI * hz * t);

        public static IEnumerable<object[]> Connections()
            => from name in new[] { "cable", "puck", "narrow", "bluetooth" }
               from transfer in new[] { 10, 20 }
               select new object[] { name, transfer };

        [Theory]
        [MemberData(nameof(Connections))]
        public void AGamesVibration_ArrivesWithoutADropout_AndSoon(string connection, int transfer)
        {
            var (format, _, mostDelay) = Connection(connection);
            long latest = 0;
            for (int phase = 0; phase < transfer; phase += 3)
            {
                // Ten seconds of effects: 300 ms on, 200 ms off.
                var world = new World(connection);
                double Wave(double t) => t % 0.5 < 0.3 ? 0.6 * Math.Cos(2 * Math.PI * 160 * (t % 0.5)) : 0;
                world.Go(10 * Second, transfer, Wave, phase * Ms);
                Assert.Equal(0, world.Pad.Underruns);
                Assert.Equal(0, world.Pad.Overruns);
                Assert.Equal(0, world.Ring.Gaps);
                Assert.Equal(1, world.Pad.Starts);
                for (int hit = 1; hit < 19; hit++)
                {
                    long at = hit * Second / 2, felt = world.Felt(at - 5 * Ms, 0.3f) - at;
                    Assert.InRange(felt, 0, mostDelay);
                    latest = Math.Max(latest, felt);
                }
            }
            _output.WriteLine($"{format} {transfer} ms: felt after at most {latest / (double)Ms:F1} ms");
        }

        [Theory]
        [MemberData(nameof(Connections))]
        public void TheFirstHit_StartsThePad_AndIsFeltWhole(string connection, int transfer)
        {
            var (format, _, mostDelay) = Connection(connection);
            var world = new World(connection) { Wanted = false };
            world.Go(Second, transfer, t => 0);
            Assert.Empty(world.Pad.Played);
            // The hit begins with the transfer that arrives at one second,
            // and its thread wakes with it.
            world.Wanted = true;
            world.Go(2 * Second, transfer, t => t is >= 1.0 and < 1.1 ? 0.6 * Math.Cos(2 * Math.PI * 160 * (t - 1)) : 0);
            long felt = world.Felt(0, 0.3f) - Second;
            _output.WriteLine($"{format} {transfer} ms: the first hit after {felt / (double)Ms:F1} ms");
            Assert.InRange(felt, 0, mostDelay + 15 * Ms);
            Assert.Equal(0, world.Ring.Gaps);
            // 16 waves of 160 Hz fit into the 100 ms, and the first one
            // begins at its top.
            int risen = 0;
            for (int i = 1; i < world.Pad.Played.Count; i++)
                if (world.Pad.Played[i - 1].Left < 0.2f && world.Pad.Played[i].Left >= 0.2f) risen++;
            Assert.Equal(17, risen);
        }

        [Theory]
        [InlineData("cable", 4.0)]
        [InlineData("puck", 14.0)]
        [InlineData("narrow", 20.0)]
        [InlineData("bluetooth", 25.0)]
        public void ALateThread_IsNotFelt(string connection, double lateMs)
        {
            var random = new Random(7);
            var world = new World(connection) { Late = () => (long)(random.NextDouble() * random.NextDouble() * lateMs * Ms) };
            world.Go(20 * Second, 10, t => 0.5 * Sine(120, t));
            Assert.Equal(0, world.Pad.Underruns);
            Assert.Equal(0, world.Ring.Gaps);
            Assert.Equal(0, world.Stream.Restarts);
        }

        [Theory]
        [InlineData("cable")]
        [InlineData("bluetooth")]
        public void AGameThatDeliversUnevenly_CostsAMillisecondOrTwo_NotADropoutEachTime(string connection)
        {
            var random = new Random(3);
            var world = new World(connection) { GameLate = () => (long)(random.NextDouble() * 6 * Ms) };
            world.Go(30 * Second, 10, t => 0.5 * Sine(120, t));
            Assert.Equal(0, world.Pad.Underruns);
            Assert.InRange(world.Ring.Gaps, 0, 6);
            Assert.InRange(world.Ring.CushionFrames, 48, 480);
        }

        [Theory]
        [InlineData("cable")]
        [InlineData("puck")]
        [InlineData("bluetooth")]
        public void AStandstill_StartsTheStreamOver_WithAFullBuffer(string connection)
        {
            var world = new World(connection);
            Func<double, double> wave = t => 0.5 * Sine(120, t);
            world.Go(2 * Second, 10, wave);
            world.Pad.BlockedUntil = world.Now + 200 * Ms;
            world.Go(3 * Second, 10, wave);
            int underruns = world.Pad.Underruns;
            Assert.InRange(underruns, 1, 2);
            Assert.InRange(world.Stream.Restarts, 1, 2);
            world.Go(20 * Second, 10, wave);
            Assert.Equal(underruns, world.Pad.Underruns);
            Assert.False(world.Stream.Unfit);
        }

        [Fact]
        public void AConnectionThatKeepsStandingStill_IsSaidToBeUnfit()
        {
            var world = new World("puck");
            for (int i = 0; i < 4 && !world.Stream.Unfit; i++)
            {
                world.Go(world.Now + 2 * Second, 10, t => 0.5 * Sine(120, t));
                world.Pad.BlockedUntil = world.Now + 300 * Ms;
            }
            Assert.True(world.Stream.Unfit);
        }

        [Fact]
        public void AThreadThatSleptTooLong_IsNotTheConnectionsFault()
        {
            var world = new World("puck");
            for (int i = 0; i < 6; i++)
            {
                world.Go(world.Now + Second, 10, t => 0.5 * Sine(120, t));
                world.Late = () => 60 * Ms;
                world.Go(world.Now + 100 * Ms, 10, t => 0.5 * Sine(120, t));
                world.Late = () => 0;
            }
            Assert.InRange(world.Stream.Restarts, 5, 20);
            Assert.False(world.Stream.Unfit);
        }

        [Fact]
        public void APadThatRefusesTheStream_IsAskedOnceASecond()
        {
            var world = new World("cable");
            world.Pad.RefusesConfigure = true;
            Assert.Equal(Second, world.Stream.Step(0, true));
            Assert.Equal(Second, world.Stream.Step(500 * Ms, true));
            Assert.Equal(2 * Second, world.Stream.Step(Second, true));
            Assert.False(world.Stream.Unfit);
            Assert.Equal(3 * Second, world.Stream.Step(2 * Second, true));
            Assert.True(world.Stream.Unfit);
            Assert.False(world.Stream.On);
        }

        [Theory]
        [InlineData("cable", 100)]
        [InlineData("cable", -100)]
        [InlineData("puck", 100)]
        [InlineData("bluetooth", 100)]
        public void AClockThatRunsOff_IsCaughtUpInTheSilences(string connection, double partsPerMillion)
        {
            var world = new World(connection, partsPerMillion);
            // Five minutes of a game: effects for 4 s, quiet for 1 s.
            world.Go(300 * Second, 10, t => t % 5 < 4 ? 0.5 * Sine(120, t) : 0);
            Assert.Equal(0, world.Pad.Underruns);
            Assert.Equal(0, world.Pad.Overruns);
            Assert.Equal(0, world.Stream.Restarts);
            // By cable every 25 s, over the others every 75 and more.
            Assert.InRange(world.Pad.Starts, connection == "cable" ? 9 : 2, connection == "cable" ? 13 : 4);
        }

        [Theory]
        [InlineData("cable", 50, 6)]
        [InlineData("cable", -50, 6)]
        [InlineData("puck", 50, 2)]
        [InlineData("bluetooth", -50, 1)]
        public void AVibrationWithoutAnEnd_IsRenewedBeforeThePadRunsDry(string connection, double partsPerMillion, int starts)
        {
            var world = new World(connection, partsPerMillion);
            world.Go(400 * Second, 10, t => 0.5 * Sine(120, t));
            Assert.Equal(0, world.Pad.Underruns);
            Assert.Equal(0, world.Pad.Overruns);
            Assert.Equal(starts, world.Pad.Starts);
            // Between two samples there is no step a grip would knock with.
            float step = 0;
            for (int i = 1; i < world.Pad.Played.Count; i++)
                step = Math.Max(step, Math.Abs(world.Pad.Played[i].Left - world.Pad.Played[i - 1].Left));
            Assert.InRange(step, 0, 0.12f);
        }

        [Theory]
        [InlineData("cable", 30, 3000)]
        [InlineData("puck", 30, 3000)]
        [InlineData("bluetooth", 30, 1500)]
        public void EveryFrequencyTheGripsCanPlay_ArrivesAtItsStrength(string connection, int from, int to)
        {
            foreach (int hz in new[] { 30, 60, 100, 160, 250, 400, 700, 1000, 1500, 2000, 2500, 3000 }.Where(f => f >= from && f <= to))
            {
                var world = new World(connection);
                world.Go(2 * Second, 10, t => 0.5 * Sine(hz, t));
                double got = Strength(world.Pad, hz, Second, 18 * Second / 10);
                // The straight line the pad draws between the samples of a
                // 4 kHz stream costs the upper end a little.
                double drawn = connection == "bluetooth" ? Math.Pow(Math.Cos(Math.PI * hz / 8000), 2) : 1;
                Assert.InRange(20 * Math.Log10(got / (0.5 * drawn)), -0.7, 0.7);
            }
        }

        [Theory]
        [InlineData("cable", 5200, 2800)]
        [InlineData("cable", 7000, 1000)]
        [InlineData("bluetooth", 2700, 1300)]
        [InlineData("bluetooth", 3800, 200)]
        public void WhatTheGripsCannotPlay_DoesNotComeBackAsAnotherTone(string connection, int hz, int folded)
        {
            var world = new World(connection);
            world.Go(2 * Second, 10, t => 0.5 * Sine(hz, t));
            Assert.InRange(Strength(world.Pad, folded, Second, 18 * Second / 10), 0, 0.5 * 0.003);
        }

        /// <summary>The strength of one frequency in what was played, by a
        /// windowed Fourier sum.</summary>
        private static double Strength(TritonPadModel pad, double hz, long from, long to)
        {
            double re = 0, im = 0, sum = 0;
            foreach (var (time, left, _) in pad.Played)
            {
                if (time < from || time >= to) continue;
                double x = (time - from) / (double)(to - from), w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * x);
                double a = 2 * Math.PI * hz * time / Second;
                re += w * left * Math.Cos(a);
                im += w * left * Math.Sin(a);
                sum += w;
            }
            return 2 * Math.Sqrt(re * re + im * im) / sum;
        }

        [Fact]
        public void AStrengthPastTheTop_IsTurnedDownAsAWhole_NotCutFlat()
        {
            var world = new World("cable");
            world.Stream.Gain = 2f;
            world.Go(2 * Second, 10, t => 0.9 * Sine(100, t));
            double hundred = Strength(world.Pad, 100, Second, 18 * Second / 10);
            double third = Strength(world.Pad, 300, Second, 18 * Second / 10);
            Assert.InRange(hundred, 0.94, 0.98);
            Assert.InRange(third, 0, 0.01);
        }

        /// <summary>A pad whose buffer was emptied plays on with less of it
        /// to spare. A stream that was told fills it again in the next
        /// silence, and the connection may stand still as long as
        /// before.</summary>
        [Fact]
        public void AnEmptiedPad_IsFilledAgainInTheNextSilence()
        {
            Assert.Equal(0, Dropouts(told: true));
            Assert.NotEqual(0, Dropouts(told: false));

            static int Dropouts(bool told)
            {
                var world = new World("bluetooth");
                double Wave(double t) => t is < 1 or >= 1.5 ? 0.5 * Sine(160, t) : 0;
                world.Go(Second, 10, Wave);
                world.Pad.Empty();
                if (told) world.Stream.Disturb();
                world.Go(2 * Second, 10, Wave);
                world.Pad.BlockedUntil = world.Now + 22 * Ms;
                world.Go(3 * Second, 10, Wave);
                return world.Pad.Underruns;
            }
        }

        [Fact]
        public void TheUsersUpperEnd_LeavesWhatLiesBelowIt()
        {
            var world = new World("cable");
            world.Stream.CutoffHz = 250;
            world.Go(2 * Second, 10, t => 0.3 * Sine(80, t) + 0.3 * Sine(1000, t));
            Assert.InRange(Strength(world.Pad, 80, Second, 18 * Second / 10), 0.29, 0.31);
            Assert.InRange(Strength(world.Pad, 1000, Second, 18 * Second / 10), 0, 0.003);
        }

        [Fact]
        public void OtherSounds_PlayWithTheGames()
        {
            var world = new World("cable");
            double phase = 0;
            world.Stream.Add = (block, now) =>
            {
                for (int i = 0; i < block.Length; i += 2, phase += 2 * Math.PI * 200 / 8000)
                {
                    block[i] += (float)(0.2 * Math.Sin(phase));
                    block[i + 1] += (float)(0.2 * Math.Sin(phase));
                }
            };
            world.Go(2 * Second, 10, t => 0.4 * Sine(60, t));
            Assert.InRange(Strength(world.Pad, 60, Second, 18 * Second / 10), 0.39, 0.41);
            Assert.InRange(Strength(world.Pad, 200, Second, 18 * Second / 10), 0.19, 0.21);
        }
    }
}
