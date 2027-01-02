using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What somebody sees and hears who watches a game over a connection of any
    /// kind, in a browser and on a linked PC: from 150 kbit/s by satellite to a
    /// gigabit network. Each network runs three times with other dice for 45
    /// seconds of simulated time, and of each number the middle one counts.
    /// </summary>
    public class RemotePlayPoorNetworkTests
    {
        private static PoorNetwork[] Watch(bool pc, Action<PoorNetwork> network, double seconds = 45, bool numberedSound = true, int dice = 3)
        {
            var runs = Enumerable.Range(1, dice).Select(seed => new PoorNetwork(seed, numberedSound) { IsPc = pc }).ToArray();
            Parallel.ForEach(runs, run => { network(run); run.Run(seconds); });
            return runs;
        }

        private static double Mid(IEnumerable<double> of) => of.Order().ElementAt(1);

        /// <summary>The picture keeps moving down to 150 kbit/s, over a round trip
        /// of 0.8 seconds, and where one packet in twenty gets lost. It comes little
        /// later than the way alone takes, and the sound has next to no
        /// holes.</summary>
        /// <param name="kbit">What the line carries.</param>
        /// <param name="trip">Its round trip in ms.</param>
        /// <param name="uneven">The ms by which one packet takes longer than
        /// another.</param>
        /// <param name="loss">The share of the packets that get lost.</param>
        /// <param name="buffer">Bytes that may wait in front of it.</param>
        /// <param name="first">ms until there is a picture, at most.</param>
        /// <param name="often">Pictures a second, at least.</param>
        /// <param name="late">ms that half of them may take longer than the
        /// way.</param>
        /// <param name="gap">ms without a new one, at most.</param>
        [Theory]
        [InlineData(false, 150, 800, 20, 0, 48_000, 2000, 13, 150, 350)]
        [InlineData(true, 150, 800, 20, 0, 48_000, 2000, 12, 150, 450)]
        [InlineData(false, 200, 600, 30, 0, 64_000, 1600, 17, 160, 350)]
        [InlineData(true, 200, 600, 30, 0, 64_000, 1600, 16, 160, 350)]
        [InlineData(false, 300, 100, 5, 0, 64_000, 900, 24, 75, 180)]
        [InlineData(true, 300, 100, 5, 0, 64_000, 900, 24, 75, 180)]
        [InlineData(false, 500, 300, 20, 0.03, 128_000, 1100, 18, 120, 450)]
        [InlineData(true, 500, 300, 20, 0.03, 128_000, 1100, 18, 120, 600)]
        [InlineData(false, 1000, 150, 15, 0.05, 128_000, 800, 18, 100, 700)]
        [InlineData(true, 1000, 150, 15, 0.05, 128_000, 800, 18, 100, 700)]
        [InlineData(false, 5000, 120, 10, 0.01, 256_000, 350, 44, 70, 450)]
        [InlineData(true, 5000, 120, 10, 0.01, 256_000, 350, 44, 70, 450)]
        [InlineData(false, 256, 60, 3, 0, 6_000, 800, 22, 75, 200)]                 // what runs over is thrown away at once
        [InlineData(true, 256, 60, 3, 0, 6_000, 800, 22, 75, 200)]
        [InlineData(false, 1000, 20, 1, 0, 68_000, 1400, 38, 45, 150)]
        [InlineData(true, 1000, 20, 1, 0, 68_000, 1400, 38, 45, 150)]
        [InlineData(false, 400, 20, 1, 0, 68_000, 3000, 30, 50, 150)]
        [InlineData(true, 400, 20, 1, 0, 68_000, 3000, 30, 50, 150)]
        [InlineData(false, 100, 100, 5, 0, 24_000, 1700, 10, 120, 250)]
        [InlineData(true, 100, 100, 5, 0, 24_000, 1700, 10, 160, 250)]
        public void AThinLine_KeepsMoving(bool pc, double kbit, double trip, double uneven, double loss, int buffer, double first, double often, double late, double gap)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer) = (_ => kbit, trip, uneven, loss, buffer));
            var seen = runs.Select(r => r.From()).ToArray();
            Assert.InRange(Mid(seen.Select(s => s.First)), trip / 2, first);
            Assert.InRange(Mid(seen.Select(s => s.Often)), often, 63);
            Assert.InRange(Mid(seen.Select(s => s.Delay.Half)), 0, late);
            Assert.InRange(Mid(seen.Select(s => s.Longest)), 0, gap);
            Assert.InRange(Mid(runs.Select(r => 1 - r.Sounds.Count / (double)r.SoundsSent)), 0, 0.03);
        }

        /// <summary>NVIDIA's encoder for HEVC makes about 24 kbit of each picture of
        /// a game at 720 lines, and 200 of a key picture, however little it is asked
        /// for. This line carries sixty of them a second. So the game keeps that size
        /// for a minute once it has it, whatever the dice.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AGameThatTheLineCarries_KeepsItsSize(bool pc)
        {
            var runs = Watch(pc, n => (n.Codec, n.Dear, n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer) = (PictureCodec.Hevc, (0.026, 0.215), _ => 5000, 120, 10, 0.01, 256_000), 65, dice: 12);
            foreach (var run in runs)
                Assert.Equal([720], run.Pictures.Where(p => p.Time - run.Pictures[0].Time > 5 * MediaClock.Second).Select(p => p.Lines).Distinct());
        }

        /// <summary>A game on a display of 120 Hz now and then leaves its PC time for
        /// half of the pictures. By those a larger size would do, and soon it would
        /// have to have twice as many. So the size goes by what the display draws, and
        /// stays.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AGameAt120_KeepsItsSizeWhenItsPcIsBusy(bool pc)
        {
            var runs = Watch(pc, n => (n.Codec, n.Dear, n.Width, n.Height, n.Fps, n.Kbit, n.Trip, n.Jitter, n.Buffer, n.Manages)
                = (PictureCodec.Hevc, (0.026, 0.215), 2560, 1440, 120, _ => 2500, 30, 3, 128_000, t => t % 20 < 12 ? double.PositiveInfinity : 55), 120, dice: 6);
            foreach (var run in runs) Assert.InRange(Changes(run, 60).Count, 0, 2);
        }

        /// <summary>The seconds at which the size changed from then on, and whether
        /// it got larger.</summary>
        private static List<(double At, bool Larger)> Changes(PoorNetwork run, double from = 0)
            => run.Pictures.Zip(run.Pictures.Skip(1)).Where(p => p.First.Lines != p.Second.Lines)
                .Select(p => ((p.Second.Time - run.Pictures[0].Time) / (double)MediaClock.Second, p.Second.Lines > p.First.Lines)).Where(c => c.Item1 > from).ToList();

        /// <summary>Noise, rain or film grain make the pictures of a game larger than
        /// <see cref="PadForge.Services.RemotePlay.Picture.PictureLines.Least"/> says, whatever the encoder is asked for.
        /// Then the line seems to have enough for a size, and its pictures take more.
        /// It comes back after some seconds, and each time it was too much that takes
        /// longer. A size that lasted for more than ten seconds leaves the wait as it
        /// was.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ASizeWhosePicturesTakeTooMuch_ComesAgainLaterEachTime(bool pc)
        {
            var runs = Watch(pc, n => (n.Codec, n.Dear, n.Kbit, n.Trip, n.Jitter, n.Buffer) = (PictureCodec.Hevc, (0.036, 0.3), _ => 1350, 30, 3, 128_000), 180, dice: 6);
            foreach (var run in runs)
            {
                var changes = Changes(run);
                var waits = changes.Zip(changes.Skip(1)).Where(c => !c.First.Larger && c.Second.Larger).Select(c => c.Second.At - c.First.At).ToList();
                Assert.InRange(waits.Count, 2, 7);
                Assert.InRange(waits[0], 2, 6);
                Assert.All(waits.Zip(waits.Skip(1)), w => Assert.True(w.Second > w.First - 1, string.Join(" ", waits)));
                Assert.InRange(waits[^1], 20, 67);
            }
        }

        /// <summary>Such a wait may last a minute. When the line gets half as fast
        /// again meanwhile it has enough for those pictures too, and the larger size
        /// is there within ten seconds and stays.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ALineThatGetsFaster_BringsASizeThatWasTooMuch(bool pc)
        {
            var faster = new double[7];
            var runs = Enumerable.Range(1, 6).Select(dice => new PoorNetwork(dice) { IsPc = pc, Codec = PictureCodec.Hevc, Dear = (0.036, 0.3), Trip = 30, Jitter = 3, Buffer = 128_000 }).ToArray();
            Parallel.For(0, runs.Length, i =>
            {
                int had = 0;
                faster[i] = double.PositiveInfinity;
                runs[i].Kbit = at => at < faster[i] ? 1350 : 2000;
                runs[i].Look = n =>
                {
                    int lines = n.Pictures.Count == 0 ? 0 : n.Pictures[^1].Lines;
                    if (lines < had && n.Seconds > 50) faster[i] = Math.Min(faster[i], n.Seconds + 2);
                    had = lines;
                };
                runs[i].Run(150);
            });
            for (int i = 0; i < runs.Length; i++)
            {
                var (at, larger) = Assert.Single(Changes(runs[i], faster[i]));
                Assert.True(larger);
                Assert.InRange(at - faster[i], 0, 10);
            }
        }

        /// <summary>A desktop in which a line of text grows has its full size within
        /// a few seconds on a thin line too, or the largest one whose key picture the
        /// line carries in about a second. Then it stays. Once nothing changes any
        /// more, the picture gets sharp.</summary>
        [Theory]
        [InlineData(false, 500, 300, 30, 0.02, 1080)]
        [InlineData(true, 500, 300, 30, 0.02, 1080)]
        [InlineData(false, 150, 800, 30, 0.01, 720)]
        [InlineData(true, 150, 800, 30, 0.01, 720)]
        public void ADesktopThatHardlyChanges_KeepsItsSize(bool pc, double kbit, double trip, double uneven, double loss, int least)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer, n.New) = (_ => kbit, trip, uneven, loss, 64_000, t => t < 30 ? 0.01 : 0), 75);
            foreach (var run in runs)
            {
                var sizes = run.Pictures.Select(p => p.Lines).ToList();
                Assert.InRange(sizes.Zip(sizes.Skip(1)).Count(p => p.First != p.Second), 1, 4);
                Assert.InRange(sizes[^1], least, 1080);
            }
            Assert.InRange(Mid(runs.Select(r => r.Sharp)), 0.98, 1);
            Assert.InRange(Mid(runs.Select(r => r.From(15).Longest)), 0, 50_000);
        }

        /// <summary>A page of text begins with the lines that the network would carry
        /// of a game. It has all of them within three seconds, and stays
        /// so.</summary>
        [Theory]
        [InlineData(false, 5000, 120, 0.01)]
        [InlineData(true, 5000, 120, 0.01)]
        [InlineData(false, 2000, 80, 0.02)]
        [InlineData(true, 2000, 80, 0.02)]
        [InlineData(false, 1000, 20, 0)]
        [InlineData(true, 1000, 20, 0)]
        public void APageOfText_HasAllItsLinesSoon(bool pc, double kbit, double trip, double loss)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer, n.New) = (_ => kbit, trip, 10, loss, 128_000, _ => 0.01), 15);
            Assert.InRange(Mid(runs.Select(r => (r.Pictures.Last(p => p.Lines < 1080).Time - r.Pictures[0].Time) / (double)MediaClock.Second)), 0, 3);
        }

        /// <summary>A page that somebody scrolls for a moment now and then keeps its
        /// size too. A smaller one would make all of it coarse again, and the way
        /// back costs a whole picture.</summary>
        [Theory]
        [InlineData(false, 500, 300, 0.02, 1080)]
        [InlineData(true, 500, 300, 0.02, 1080)]
        [InlineData(false, 150, 800, 0.01, 540)]
        [InlineData(true, 150, 800, 0.01, 540)]
        public void ADesktopThatIsScrolledForAMoment_KeepsItsSize(bool pc, double kbit, double trip, double loss, int least)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer, n.New) = (_ => kbit, trip, 30, loss, 64_000, t => t % 8 < 1.5 ? 0.5 : 0.01));
            var after = runs.Select(r => r.Pictures.Where(p => p.Time - r.Pictures[0].Time > 15 * MediaClock.Second).Select(p => p.Lines).ToList()).ToArray();
            Assert.InRange(Mid(after.Select(sizes => (double)sizes.Zip(sizes.Skip(1)).Count(p => p.First != p.Second))), 0, 2);
            Assert.InRange(Mid(after.Select(sizes => (double)sizes.Order().ElementAt(sizes.Count / 2))), least, 1080);
        }

        /// <summary>What NVIDIA's encoder for HEVC made of a page in which a line of
        /// text grows, in kbit, for each picture behind the key picture at 1006
        /// lines. Until the page is sharp most are far larger than what was asked
        /// for. Each new line brings the last 17 again.</summary>
        private static readonly double[] s_textPage =
        [
            42.0, 17.7, 28.1, 1.9, 0.6, 0.6, 0.6, 0.6, 2.2, 12.7, 41.3, 19.4, 4.9, 1.8, 0.8, 0.9, 2.4, 26.0, 6.7, 35.5, 7.2, 39.4, 8.6, 40.7, 7.9, 0.7, 0.6, 0.6, 1.1, 0.7,
            1.3, 3.3, 38.1, 10.7, 44.8, 11.5, 42.6, 12.9, 43.9, 11.8, 48.6, 15.8, 48.8, 15.8, 4.7, 1.6, 0.7,
            0.8, 54.7, 11.5, 5.7, 2.7, 1.6, 1.0, 0.6, 0.8, 0.8, 1.0, 0.8, 0.8, 0.8, 0.7, 0.8, 0.5,
        ];

        /// <summary>A page of text that gets sharp stays at its size, also where
        /// packets get lost and each of them goes twice. The copies of a large
        /// picture are no sign of a slower line.</summary>
        [Theory]
        [InlineData(300, 100, 0)]
        [InlineData(500, 300, 0.02)]
        public void APageThatGetsSharp_KeepsItsSize(double kbit, double trip, double loss)
        {
            var runs = Watch(true, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Codec, n.New, n.Made) = (_ => kbit, trip, 20, loss, PictureCodec.Hevc, _ => 0.01, s_textPage));
            Assert.Equal(1080, Mid(runs.Select(r => (double)r.Pictures[^1].Lines)));
            Assert.InRange(Mid(runs.Select(r => (double)r.Pictures.Zip(r.Pictures.Skip(1)).Count(p => p.First.Lines != p.Second.Lines))), 1, 2);
        }

        /// <summary>A display may say that next to nothing of it is new while all of
        /// it moves. What the pictures cost tells, so they get smaller within about
        /// three seconds all the same, and stay so.</summary>
        [Theory]
        [InlineData(false, 150, 800, 0.01, 10)]
        [InlineData(true, 150, 800, 0.01, 10)]
        [InlineData(false, 300, 100, 0, 30)]
        [InlineData(true, 300, 100, 0, 30)]
        [InlineData(false, 500, 300, 0.02, 15)]
        [InlineData(true, 500, 300, 0.02, 15)]
        public void AMotionThatWasNotTold_GetsFewerLinesToo(bool pc, double kbit, double trip, double loss, double often)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer, n.Told) = (_ => kbit, trip, 20, loss, 64_000, 0.01));
            foreach (var run in runs)
            {
                var large = run.Pictures.Where(p => p.Lines > 360).Select(p => (p.Time - run.Pictures[0].Time) / (double)MediaClock.Second).Where(t => t > 2).ToList();
                if (large.Count > 0) Assert.InRange(large[^1] - large[0], 0, 3.3);
            }
            Assert.InRange(Mid(runs.Select(r => r.From(10).Often)), often, 63);
        }

        /// <summary>A game's menu draws the whole display again and again, however
        /// little moves in it. Only a try tells that the line carries a larger size
        /// of it, and after each one that was too much the next one waits for twice
        /// as long.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AGamesMenu_IsTriedLargerMoreAndMoreSeldom(bool pc)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer, n.New, n.Redraws) = (_ => 500, 300, 20, 0.01, 64_000, _ => 0.002, true), 75);
            foreach (var run in runs)
            {
                var larger = run.Pictures.Zip(run.Pictures.Skip(1)).Where(p => p.Second.Lines > p.First.Lines).Select(p => p.Second.Time).ToArray();
                Assert.InRange(larger.Length, 2, 4);
                var waits = larger.Zip(larger.Skip(1), (a, b) => b - a).ToArray();
                Assert.Equal(waits.Order(), waits);
            }
            Assert.InRange(Mid(runs.Select(r => r.From(10).Longest)), 0, 2500);
        }

        /// <summary>A mobile network hands its packets over now sooner and now
        /// later, by as much as 100 ms where the signal is poor. Its line is used all
        /// the same.</summary>
        /// <param name="least">kbit/s of everything that is sent, at
        /// least.</param>
        [Theory]
        [InlineData(false, 200_000, 4, 10, 0, 48_000)]
        [InlineData(true, 200_000, 4, 10, 0, 48_000)]
        [InlineData(false, 20_000, 50, 10, 0, 12_500)]
        [InlineData(true, 20_000, 50, 10, 0, 12_500)]
        [InlineData(false, 5_000, 80, 30, 0.005, 2_700)]
        [InlineData(true, 5_000, 80, 30, 0.005, 2_700)]
        [InlineData(false, 2_000, 120, 50, 0.01, 900)]
        [InlineData(true, 2_000, 120, 50, 0.01, 900)]
        public void AnUnevenWay_IsUsed(bool pc, double kbit, double trip, double uneven, double loss, double least)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer) = (_ => kbit, trip, uneven, loss, kbit > 3000 ? 500_000 : 250_000));
            Assert.InRange(Mid(runs.Select(r => r.Bytes * 8 / 1000.0 / 45)), least, kbit);
            Assert.InRange(Mid(runs.Select(r => r.From().Delay.Half)), 0, 2 * uneven + 10);
        }

        /// <summary>A way that is a little uneven and now and then stands still for
        /// a moment, as a phone's in a moving car, is no thin line.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ALineThatStops_GoesOnAtOnce(bool pc)
        {
            var seen = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer, n.StallEvery, n.StallMs) = (_ => 2000, 80, 15, 0.02, 256_000, 4, 200)).Select(r => r.From()).ToArray();
            Assert.InRange(Mid(seen.Select(s => s.Often)), 28, 63);
            Assert.InRange(Mid(seen.Select(s => s.Delay.Half)), 0, 90);
            Assert.InRange(Mid(seen.Select(s => s.Frozen)), 0, 0.02);
        }

        /// <summary>A fast line to somewhere far away has the whole picture. What
        /// gets lost on it is no sign that it is full.</summary>
        [Theory]
        [InlineData(false, 50_000, 250, 3, 0.001, 350, 15_000)]
        [InlineData(true, 50_000, 250, 3, 0.001, 350, 13_000)]
        [InlineData(false, 20_000, 600, 5, 0.005, 650, 5_500)]
        [InlineData(true, 20_000, 600, 5, 0.005, 650, 5_500)]
        public void AFastLineToFarAway_HasTheWholePicture(bool pc, double kbit, double trip, double uneven, double loss, double first, double least)
        {
            var seen = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer) = (_ => kbit, trip, uneven, loss, 1_000_000)).Select(r => r.From()).ToArray();
            Assert.InRange(Mid(seen.Select(s => s.First)), trip / 2, first);
            Assert.Equal(1080, Mid(seen.Select(s => (double)s.Lines.Half)));
            Assert.InRange(Mid(seen.Select(s => s.Often)), 48, 63);
            Assert.InRange(Mid(seen.Select(s => s.Kbit)), least, kbit);
            Assert.InRange(Mid(seen.Select(s => s.Delay.Half)), 0, 50);
        }

        /// <summary>Nothing of this costs a home network anything.</summary>
        [Theory]
        [InlineData(false, 12_000, 20, 0, 0, 200, 9_000, 30)]
        [InlineData(true, 12_000, 20, 0, 0, 200, 9_000, 30)]
        [InlineData(false, 60_000, 4, 5, 0.01, 180, 42_000, 60)]
        [InlineData(true, 60_000, 4, 5, 0.01, 180, 42_000, 60)]
        [InlineData(false, 940_000, 1, 0, 0, 100, 49_000, 3)]
        [InlineData(true, 940_000, 1, 0, 0, 100, 49_000, 3)]
        public void AHomeNetwork_HasItAll(bool pc, double kbit, double trip, double uneven, double loss, double first, double least, double late)
        {
            var seen = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer) = (_ => kbit, trip, uneven, loss, 1_000_000)).Select(r => r.From()).ToArray();
            Assert.InRange(Mid(seen.Select(s => s.First)), trip / 2, first);
            Assert.Equal(1080, seen.Min(s => s.Lines.Fewest));
            Assert.InRange(Mid(seen.Select(s => s.Often)), loss > 0 ? 42 : 58, 63);
            Assert.InRange(Mid(seen.Select(s => s.Kbit)), least, 54_000);
            Assert.InRange(Mid(seen.Select(s => s.Delay.Half)), 0, late);
        }

        private static PoorNetwork.Seen[] WatchIn8K(bool pc, bool hevc, int mbit, double trip, double loss, double late = 0)
            => Watch(pc, n => (n.Codec, n.Width, n.Height, n.Picked, n.Kbit, n.Buffer, n.Trip, n.Loss, n.Late, n.LateMs) =
                (hevc ? PictureCodec.Hevc : PictureCodec.H264, 7680, 4320, (0, 120, mbit * 1_000_000), _ => 940_000, 4_000_000, trip, loss, late, 3), 11).Select(r => r.From()).ToArray();

        /// <summary>A browser has places for 2,048 packets behind one that is
        /// missing. At 400 Mbit/s so many come within 50 ms, and once they have, no
        /// picture is whole before the next key picture. So a line that loses a
        /// packet now and then gets no more than there is room for until each repair
        /// is in, and the picture keeps moving.</summary>
        /// <param name="mbit">What was picked. The line carries 940.</param>
        [Theory]
        [InlineData(false, 400, 50, 0.0005)]
        [InlineData(true, 400, 50, 0.0005)]
        [InlineData(false, 400, 20, 0.005)]
        [InlineData(true, 400, 50, 0.02)]
        [InlineData(false, 800, 30, 0.0002)]
        public void AFastLineThatLosesAFewPackets_KeepsMovingInABrowser(bool hevc, int mbit, double trip, double loss)
        {
            var seen = WatchIn8K(false, hevc, mbit, trip, loss);
            Assert.InRange(Mid(seen.Select(s => s.Often)), 60, 125);
            Assert.InRange(Mid(seen.Select(s => s.Longest)), 0, 200);
        }

        /// <summary>Without loss a viewer has all of it, also where packets come
        /// behind some that left after them. Those are no lost ones, so not every
        /// packet goes twice for them on a far way. A linked PC asks for each of them
        /// at once, and the answers take their part.</summary>
        [Theory]
        [InlineData(false, 400, 50, 0)]
        [InlineData(false, 400, 50, 0.05)]
        [InlineData(false, 200, 100, 0.05)]
        [InlineData(true, 400, 50, 0.05)]
        [InlineData(true, 200, 100, 0.05)]
        public void AFastLineWithoutLoss_IsUsed(bool pc, int mbit, double trip, double late)
        {
            var seen = WatchIn8K(pc, true, mbit, trip, 0, late);
            Assert.InRange(Mid(seen.Select(s => s.Kbit)), (pc ? 900 : 950) * mbit, 1100 * mbit);
            Assert.InRange(Mid(seen.Select(s => s.Often)), 115, 125);
        }

        /// <summary>One packet in twenty comes behind some that left after it, as
        /// over two cables at once. The line is as fast as without that.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void PacketsOutOfOrder_AreNoSlowLine(bool pc)
        {
            var seen = Watch(pc, n => (n.Kbit, n.Trip, n.Buffer, n.Late, n.LateMs) = (_ => 940_000, 1, 1_000_000, 0.05, 3), 20).Select(r => r.From()).ToArray();
            Assert.InRange(Mid(seen.Select(s => s.Delay.Half)), 0, 5);
        }

        /// <summary>The whole rate is there about a second after the start, where a
        /// network has room for it.</summary>
        [Theory]
        [InlineData(false, 940_000, 1, 0)]
        [InlineData(true, 940_000, 1, 0)]
        [InlineData(false, 200_000, 4, 10)]
        [InlineData(true, 200_000, 4, 10)]
        public void AHomeNetwork_HasItSoon(bool pc, double kbit, double trip, double uneven)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Buffer) = (_ => kbit, trip, uneven, 1_000_000), 4);
            Assert.InRange(Mid(runs.Select(r => r.Rates.FindIndex(rate => rate > 40_000_000) / 10.0)), 0.3, 1.3);
        }

        /// <summary>A phone's Wi-Fi sleeps between two packets, and a busy PC answers
        /// late, so a near way can look like a far one in the handshake. The first
        /// report shows that it is none, and then the picture has all its
        /// lines.</summary>
        [Theory]
        [InlineData(false, 940_000, 1, 0)]
        [InlineData(true, 940_000, 1, 0)]
        [InlineData(false, 60_000, 4, 0.01)]
        [InlineData(true, 60_000, 4, 0.01)]
        [InlineData(false, 12_000, 20, 0)]
        [InlineData(true, 12_000, 20, 0)]
        public void AHomeNetworkThatAnsweredLateAtFirst_HasAllItsLinesSoon(bool pc, double kbit, double trip, double loss)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Loss, n.Buffer, n.FirstTrip) = (_ => kbit, trip, 1, loss, 1_000_000, 150), 8);
            Assert.InRange(Mid(runs.Select(r => (r.Pictures.Find(p => p.Lines == 1080).Time - r.Pictures[0].Time) / (double)MediaClock.Second)), 0, 0.6);
        }

        /// <summary>A gigabit network carries 8K at 60 pictures a second with 400
        /// Mbit/s, into a browser as well, whose reports have to be short.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AGigabitNetwork_Carries8K(bool pc)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Buffer, n.Codec, n.Width, n.Height, n.Picked) = (_ => 940_000, 1, 2_000_000, PictureCodec.Hevc, 7680, 4320, (4320, 60, 400_000_000)), 12);
            var seen = runs.Select(r => r.From()).ToArray();
            Assert.All(seen, s => Assert.Equal((4320, 4320), s.Lines));
            Assert.InRange(Mid(seen.Select(s => s.Kbit)), 385_000, 440_000);
            Assert.InRange(Mid(seen.Select(s => s.Often)), 58, 63);
            Assert.InRange(Mid(seen.Select(s => s.Delay.Most)), 0, 16);
            Assert.InRange(Mid(runs.Select(r => r.Rates.FindIndex(rate => rate > 320_000_000) / 10.0)), 1, 4);
            Assert.All(runs, r => Assert.InRange(r.LongestList, 0, 1400));
        }

        /// <summary>A fast line that is slower for some seconds, as Wi-Fi beside a
        /// download, carries what was picked again five seconds later.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AFastLineThatWasSlower_IsUsedAgainSoon(bool pc)
        {
            var runs = Watch(pc, n => (n.Kbit, n.Trip, n.Buffer, n.Codec, n.Width, n.Height, n.Picked) = (t => t is > 6 and < 11 ? 300_000 : 940_000, 1, 2_000_000, PictureCodec.Hevc, 7680, 4320, (4320, 60, 400_000_000)), 16.5);
            Assert.InRange(Mid(runs.Select(r => (double)r.Rates[105])), 150_000_000, 290_000_000);
            Assert.InRange(Mid(runs.Select(r => (double)r.Rates[160])), 390_000_000, 400_000_000);
        }

        /// <summary>Nothing arrives for a while, as when a laptop goes over to
        /// another access point. The picture is back a fifth of a second after the
        /// way is, however fast it was, and with one key picture. A browser that
        /// loses 32,768 packets in a row opens no later one.</summary>
        /// <param name="back">Whether what the viewer says arrives
        /// meanwhile.</param>
        [Theory]
        [InlineData(false, true, 800, 0.5, true)]
        [InlineData(false, true, 800, 0.5, false)]
        [InlineData(false, false, 800, 0.5, true)]
        [InlineData(false, false, 400, 1, false)]
        [InlineData(false, true, 200, 3, true)]
        [InlineData(true, true, 800, 0.5, true)]
        [InlineData(true, true, 400, 1, false)]
        [InlineData(true, true, 200, 3, true)]
        public void AWayThatIsGoneForAWhile_IsFoundAgain(bool pc, bool numberedSound, int mbit, double seconds, bool back)
        {
            var runs = Watch(pc, n =>
            {
                (n.Kbit, n.Trip, n.Buffer, n.Codec, n.Width, n.Height, n.Picked) = (_ => 940_000, 1, 2_000_000, PictureCodec.Hevc, 7680, 4320, (4320, 60, mbit * 1_000_000));
                n.Look = net => (net.Loss, net.LossBack) = net.Seconds > 5.95 && net.Seconds < 5.95 + seconds ? (1, back ? 0 : 1) : (0, 0);
            }, 8 + seconds, numberedSound);
            Assert.InRange(Mid(runs.Select(r => r.From(5).Longest)), 1000 * seconds, 1000 * seconds + 250);
            Assert.InRange(Mid(runs.Select(r => (double)r.Pictures.Count(p => p.Key))), 2, 3);
        }

        /// <summary>A line of 1 Mbit/s carries neither 1080 lines at 60 pictures a
        /// second nor many of them. What was picked by hand stays, and the other one
        /// of the two gives way. A picked bitrate is not exceeded where the line
        /// carries much more.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WhatWasPicked_Stays(bool pc)
        {
            PoorNetwork.Seen[] With(double kbit, int lines, int fps, int bits)
                => Watch(pc, n => (n.Kbit, n.Trip, n.Jitter, n.Buffer, n.Picked) = (_ => kbit, 100, 5, 128_000, (lines, fps, bits))).Select(r => r.From()).ToArray();

            var large = With(1000, 1080, 0, 0);
            Assert.All(large, s => Assert.Equal((1080, 1080), s.Lines));
            Assert.InRange(Mid(large.Select(s => s.Often)), 8, 15);

            var quick = With(1000, 0, 60, 0);
            Assert.InRange(Mid(quick.Select(s => s.Often)), 57, 63);
            Assert.InRange(Mid(quick.Select(s => (double)s.Lines.Half)), 240, 360);

            var cheap = With(5000, 0, 0, 300_000);
            Assert.All(cheap, s => Assert.InRange(s.Kbit, 200, 310));
        }

        /// <summary>A line that drops from 3 Mbit/s to 300 kbit/s, as when the phone
        /// goes behind a hill, has a picture that moves again within two seconds.
        /// Ten seconds after the line is back, the picture is as large as
        /// before. The sound goes the same way.</summary>
        [Theory]
        [InlineData(false, SoundKind.Thin)]
        [InlineData(true, SoundKind.ThinJoined)]
        public void ALineThatGetsThin_IsFollowedDownAndUp(bool pc, SoundKind thin)
        {
            var sounds = new SoundKind[3][];
            var runs = Enumerable.Range(0, 3).Select(i =>
            {
                sounds[i] = new SoundKind[50];
                return new PoorNetwork(i + 1) { IsPc = pc, Kbit = t => t is > 15 and < 30 ? 300 : 3000, Trip = 100, Jitter = 10, Buffer = 128_000, Look = n => sounds[i][Math.Min((int)n.Seconds, 49)] = n.Sender.Sound };
            }).ToArray();
            Parallel.ForEach(runs, run => run.Run(50));

            double Lines(PoorNetwork run, double from, double until)
            {
                var some = run.Pictures.Where(p => (p.Time - run.Pictures[0].Time) / (double)MediaClock.Second is var t && t > from && t < until).Select(p => (double)p.Lines).Order().ToList();
                return some[some.Count / 2];
            }
            double Longest(PoorNetwork run, double from, double until)
            {
                var shown = run.Pictures.Where(p => p.Shown >= 0).Select(p => (p.Shown - run.Pictures[0].Time) / (double)MediaClock.Second).Where(t => t > from && t < until).Order().ToList();
                return shown.Zip(shown.Skip(1), (a, b) => b - a).Max();
            }
            double before = Mid(runs.Select(r => Lines(r, 8, 15)));
            Assert.InRange(before, 540, 1080);
            Assert.InRange(Mid(runs.Select(r => Lines(r, 19, 30))), 240, 360);
            Assert.InRange(Mid(runs.Select(r => Longest(r, 14, 19))), 0, 2);
            Assert.InRange(Mid(runs.Select(r => Longest(r, 19, 30))), 0, 0.4);
            Assert.InRange(Mid(runs.Select(r => Lines(r, 42, 50))), before, 1080);
            Assert.All(sounds, s => Assert.Equal((SoundKind.Full, thin, SoundKind.Full), (s[14], s[29], s[49])));
        }

        /// <summary>Over a far way that loses packets every one goes twice from the
        /// start, as long as the way loses them, and the picture leaves them half
        /// of the line from the first one on. Over a near one a packet that is
        /// asked for is there soon enough.</summary>
        [Theory]
        [InlineData(300, true)]
        [InlineData(20, false)]
        public void OverAFarWayThatLoses_EveryPacketGoesTwice(double trip, bool twice)
        {
            bool first = false, last = true;
            int most = 0;
            new PoorNetwork(1)
            {
                Kbit = _ => 3000, Trip = trip, Loss = 0.03, Buffer = 128_000,
                Look = n =>
                {
                    if (n.Seconds is > 10 and < 20) first |= n.Sender.Rate.Copies;
                    if (n.Seconds >= 20) n.Loss = 0;
                    last = n.Sender.Rate.Copies;
                    if (last) most = Math.Max(most, n.Sender.Rate.Target);
                },
            }.Run(45);
            Assert.Equal((twice, false), (first, last));
            Assert.InRange(most, 0, 1_650_000);
        }

        /// <summary>A picture that shows nothing new goes once over such a way too,
        /// and has the bits of the copies for itself.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OverAFarWayThatLoses_AStillPageGoesOnce(bool pc)
        {
            var at = new Dictionary<int, (int Again, int Packets, double Bits)>();
            new PoorNetwork(1)
            {
                IsPc = pc, Kbit = _ => 500, Trip = 300, Jitter = 20, Loss = 0.02, New = t => t < 30 ? 0.01 : 0,
                Look = n => at.TryAdd((int)n.Seconds, (n.Repeated, n.Pictures.Sum(p => p.Packets), n.Pictures.Sum(p => (double)p.Bits))),
            }.Run(40);
            double Again(int from, int to) => (at[to].Again - at[from].Again) / (double)(at[to].Packets - at[from].Packets);
            Assert.InRange(Again(12, 29), 0.9, 1.2);
            Assert.InRange(Again(32, 39), 0, 0.15);
            Assert.InRange((at[39].Bits - at[32].Bits) / 7, 1.5 * (at[29].Bits - at[12].Bits) / 17, 500_000);
        }

        /// <summary>The second picture waits until the first one has told how fast a
        /// far way is. That took two seconds where packets of the first one came
        /// behind later ones, and where the list that names them got lost. With
        /// these dice one of the two happens.</summary>
        /// <param name="numberedSound">False as in Firefox, where no other list
        /// shows that one got lost.</param>
        /// <param name="late">The share of the packets that come 3 ms late.</param>
        /// <param name="key">Bits that each pixel of the first picture takes at
        /// least. Some make it a large one.</param>
        [Theory]
        [InlineData(false, true, 0.05, 0, 0, 9)]
        [InlineData(true, true, 0.05, 0, 0, 42)]
        [InlineData(false, true, 0, 0.02, 0.4, 32)]
        [InlineData(true, true, 0, 0.02, 0, 39)]
        [InlineData(false, false, 0, 0.02, 0.4, 18)]
        public void OverAFarWay_TheSecondPictureComesSoon(bool pc, bool numberedSound, double late, double loss, double key, int dice)
        {
            var run = new PoorNetwork(dice, numberedSound) { IsPc = pc, Kbit = _ => 20_000, Trip = 100, Late = late, LateMs = 3, Loss = loss, Dear = (0, key) }.Run(3);
            var shown = run.Pictures.Where(p => p.Shown >= 0).Take(2).Select(p => p.Shown).ToArray();
            Assert.InRange((shown[1] - shown[0]) / MediaClock.Millisecond, 0, 700);
        }

        /// <summary>In HEVC the same line has a picture of more lines, or the same
        /// ones more often.</summary>
        [Fact]
        public void HevcOnAThinLine_IsTheBetterPicture()
        {
            double Pixels(PictureCodec codec) => Mid(Watch(true, n => (n.Kbit, n.Trip, n.Buffer, n.Codec) = (_ => 800, 60, 128_000, codec)).Select(r => r.From()).Select(s => s.Often * s.Lines.Half * s.Lines.Half));
            Assert.InRange(Pixels(PictureCodec.Hevc), 1.2 * Pixels(PictureCodec.H264), double.MaxValue);
        }
    }
}
