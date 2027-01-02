using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Tests
{
    /// <summary>
    /// How well the picture fits the network: the rate and the line in front
    /// of the carrier, on simulated networks and simulated time.
    /// </summary>
    public class RemotePlayRateTests
    {
        // ─────────────────────────────────────────────
        //  Networks
        // ─────────────────────────────────────────────

        /// <summary>The same network with other dice.</summary>
        private static IEnumerable<Net> Runs(double seconds, Func<int, Net> net) => Enumerable.Range(1, 5).Select(seed => net(seed).Run(seconds));

        [Fact]
        public void AGigabitNetwork_CarriesTheMostAtOnce()
        {
            foreach (var net in Runs(20, seed => new Net(seed, 50_000_000)))
            {
                Assert.InRange(net.Reaches(49, 0), 0, 4);
                Assert.InRange(net.Rate(5, 20), 49.5, 50.1);
                Assert.Equal((0, 0, 0), (net.Dropped, net.Skipped, net.Pauses));
                Assert.InRange(Net.Share(net.WholeMs, 0.5), 0, 1.5);
            }
        }

        /// <summary>Pictures in 4K at 60 a second and smaller ones at 240 get 80
        /// Mbit/s within four seconds on a gigabit network, and every one of them
        /// arrives in time.</summary>
        [Theory]
        [InlineData(60)]
        [InlineData(240)]
        public void AGigabitNetwork_CarriesManyPixelsASecond(int pictures)
        {
            foreach (var net in Runs(20, seed => new Net(seed, 80_000_000) { Plan = pictures }))
            {
                Assert.InRange(net.Reaches(79, 0), 0, 5);
                Assert.InRange(net.Rate(6, 20), 79.5, 80.1);
                Assert.Equal((0, 0, 0), (net.Dropped, net.Skipped, net.Pauses));
                Assert.InRange(Net.Share(net.WholeMs, 0.5), 0, 2.5);
            }
        }

        /// <summary>A packet's report comes back a second after it left. At 80
        /// Mbit/s 9,000 have left since, and the rate still knows each of
        /// them.</summary>
        [Fact]
        public void AFarViewer_HasTheWholeRateToo()
        {
            foreach (var net in Runs(40, seed => new Net(seed, 80_000_000) { TripMs = 1000 }))
                Assert.InRange(net.Rate(30, 40), 79.5, 80.1);
        }

        /// <summary>A switch port at 100 Mbit/s holds 64 KB, and a picture at
        /// 50 Mbit/s has 104. Sent at once, its end is lost.</summary>
        [Fact]
        public void ASlowPort_GetsNoMoreThanItHolds()
        {
            Net Port(int seed) => new(seed, 50_000_000) { Mbit = _ => 100, Buffer = 64 * 1024 };
            foreach (var net in Runs(20, Port))
            {
                Assert.InRange(net.Rate(5, 20), 49, 50.1);
                Assert.InRange(net.Dropped, 0, 60);
                Assert.Equal(0, net.Pauses);
            }
            foreach (var net in Runs(20, seed => { var port = Port(seed); port.AtOnce = true; return port; }))
            {
                Assert.InRange(net.Rate(5, 20), 0, 40);
                Assert.InRange(net.Dropped, 1000, int.MaxValue);
            }
        }

        /// <summary>The rate stays below what the network carries, and no line
        /// of packets stands in it.</summary>
        [Fact]
        public void ANarrowNetwork_IsFilledAndNotFlooded()
        {
            foreach (var net in Runs(40, seed => new Net(seed) { Mbit = _ => 12, TripMs = 20, Buffer = 256 * 1024 }))
            {
                Assert.InRange(net.Rate(3, 40), 9, 11);
                Assert.InRange(Net.Share(net.QueueMs, 0.99), 0, 70);
                Assert.InRange(net.Pauses, 0, 2);
            }
        }

        [Fact]
        public void ANetworkThatNarrows_IsFollowedDownAndUp()
        {
            foreach (var net in Runs(50, seed => new Net(seed) { Mbit = t => t is > 10 and < 25 ? 6 : 40, TripMs = 20, Buffer = 512 * 1024 }))
            {
                Assert.InRange(net.Rate(5, 10), 19, 20.1);
                Assert.InRange(net.Rate(12, 25), 4, 5.5);
                Assert.InRange(net.Reaches(19, 25), 25, 40);
                Assert.InRange(net.LongestMs, 0, 150);
            }
        }

        /// <summary>A still screen sends next to nothing, and nothing to
        /// report is no lost network. The first picture after it is as good as
        /// the last one before.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AStillScreen_KeepsTheRate(bool sound)
        {
            foreach (var net in Runs(20, seed => new Net(seed, 30_000_000, 20_000_000) { Mbit = _ => 100, Sound = sound, Still = t => t is > 8 and < 14 }))
            {
                Assert.InRange(net.Rate(7, 8), 29, 30.1);
                Assert.InRange(net.Rate(14, 14.5), 29, 30.1);
            }
        }

        /// <summary>Three lost packets of sound, or a way that stops for a
        /// moment, say nothing about what a picture would find there.</summary>
        [Theory]
        [InlineData(0.03, 0.0)]
        [InlineData(0.0, 0.2)]
        public void ALittleTroubleUnderAStillScreen_ChangesNothing(double lost, double stopped)
        {
            foreach (var net in Runs(20, seed => new Net(seed)
            {
                Mbit = _ => 100, TripMs = 4, Still = t => t is > 8 and < 14,
                Loss = t => t >= 10 && t < 10 + lost ? 1 : 0, Stop = (10, 10 + stopped),
            }))
                Assert.InRange(net.Rate(14, 14.5), 19, 20.1);
        }

        /// <summary>After ten minutes in which nothing was sent the clocks of
        /// the two PCs are 60 ms further apart. That is no queue.</summary>
        [Fact]
        public void ALongRest_IsNoQueue()
        {
            foreach (var net in Runs(620, seed => new Net(seed) { Mbit = _ => 100, TripMs = 4, Sound = false, Drift = 1e-4, Still = t => t is > 10 and < 610 }))
                Assert.InRange(net.Rate(610, 612), 19, 20.1);
        }

        /// <summary>Wi-Fi lets some pictures wait and loses a packet now and
        /// then. Neither is a full network.</summary>
        [Fact]
        public void AWirelessNetwork_KeepsTheRate()
        {
            foreach (var net in Runs(30, seed => new Net(seed) { Mbit = _ => 60, TripMs = 4, WaveMs = 5, Loss = _ => 0.01 }))
            {
                Assert.InRange(net.Rate(3, 30), 17, 20.1);
                Assert.InRange(net.LongestMs, 0, 120);
            }
        }

        /// <summary>A poor radio link loses one packet in ten, whatever is
        /// sent. A lower rate would not help it, and what was lost goes
        /// again.</summary>
        [Theory]
        [InlineData(0.08)]
        [InlineData(0.12)]
        public void LossThatIsNotFromTheRate_LeavesIt(double loss)
        {
            foreach (var net in Runs(30, seed => new Net(seed) { Mbit = _ => 100, TripMs = 4, Loss = _ => loss }))
                Assert.InRange(net.Rate(10, 30), 15, 20.1);
        }

        /// <summary>A headset on the same radio, a scan, or the change to
        /// another access point: for a moment nothing arrives. That is not from
        /// the rate either.</summary>
        [Theory]
        [InlineData(1, 0.03, 15)]
        [InlineData(2, 0.05, 15)]
        [InlineData(2, 0.15, 12)]
        [InlineData(5, 0.3, 10)]
        public void AMomentWithoutTheNetwork_LeavesTheRate(double every, double lasts, double least)
        {
            foreach (var net in Runs(40, seed => new Net(seed) { Mbit = _ => 100, TripMs = 4, Loss = t => t % every < lasts ? 1 : 0 }))
                Assert.InRange(net.Rate(10, 40), least, 20.1);
        }

        /// <summary>A network that is gone for half of every tenth of a second
        /// does lose by the rate: it carries only so much each time it is
        /// open.</summary>
        [Fact]
        public void ANetworkThatIsGoneHalfTheTime_GetsLess()
        {
            foreach (var net in Runs(20, seed => new Net(seed) { Mbit = _ => 100, TripMs = 4, Loss = t => t % 0.1 < 0.05 ? 1 : 0 }))
                Assert.InRange(net.Rate(3, 20), 0, 3);
        }

        /// <summary>A network with hardly a buffer loses what is too much, and
        /// no queue ever shows. That loss is from the rate, so the rate stays
        /// below what the network carries.</summary>
        [Fact]
        public void ANetworkWithoutABuffer_IsNotFlooded()
        {
            foreach (var net in Runs(30, seed => new Net(seed) { Mbit = _ => 10, TripMs = 40, Buffer = 12 * 1024 }))
            {
                Assert.InRange(net.Rate(5, 30), 7.5, 9);
                Assert.InRange(net.Dropped, 1, 1000);
                Assert.InRange(Net.Share(net.WholeMs, 0.5), 0, 30);
            }
        }

        /// <summary>A line of about one megabit carries a small picture, whether
        /// it lets what is too much wait or throws it away.</summary>
        [Theory]
        [InlineData(0.8, 50_000)]
        [InlineData(1.1, 68_000)]
        [InlineData(0.7, 6 * 1024)]
        public void ASlowLine_CarriesASmallPicture(double mbit, int buffer)
        {
            foreach (var net in Runs(30, seed => new Net(seed) { Mbit = _ => mbit, TripMs = 20, Buffer = buffer }))
                Assert.InRange(Net.Share(net.WholeMs, 0.9), 0, 100);
        }

        /// <summary>A radio link that loses one packet in five is not such a
        /// line. A lower rate does not help it, so it keeps what it
        /// has.</summary>
        [Fact]
        public void AVeryPoorRadioLink_IsNoSlowLine()
        {
            foreach (var net in Runs(30, seed => new Net(seed) { Mbit = _ => 100, TripMs = 20, Loss = _ => 0.2 }))
                Assert.InRange(net.Rate(10, 30), 0.8, 20.1);
        }

        /// <summary>The second viewer comes ten seconds after the first one,
        /// which has the whole line by then. After a minute they share it, and
        /// little of it is left over.</summary>
        [Theory]
        [InlineData(20)]
        [InlineData(40)]
        public void TwoViewersOnOneLine_ShareIt(int mbit)
        {
            double share = 0, both = 0;
            for (int seed = 1; seed <= 5; seed++)
            {
                var first = new Net(seed, 50_000_000) { Mbit = _ => mbit, TripMs = 4, Buffer = 256 * 1024 };
                var second = new Net(seed + 100, 50_000_000, beside: first) { From = 10 };
                first.Run(90);
                double one = first.Rate(60, 90), other = second.Rate(60, 90);
                share += Math.Min(one, other) / Math.Max(one, other) / 5;
                both += (one + other) / 5;
            }
            Assert.InRange(share, 0.6, 1);
            Assert.InRange(both, 0.7 * mbit, mbit);
        }

        /// <summary>A game makes fewer pictures than the viewer asked for. It
        /// gets what the network carries all the same.</summary>
        [Theory]
        [InlineData(24, 60)]
        [InlineData(30, 60)]
        [InlineData(24, 120)]
        [InlineData(30, 120)]
        [InlineData(40, 120)]
        public void ASlowerGame_GetsTheWholeRate(double fps, int plan)
        {
            foreach (var net in Runs(30, seed => new Net(seed, 50_000_000) { Mbit = _ => 50, TripMs = 4, Fps = _ => fps, Plan = plan }))
                Assert.InRange(net.Rate(20, 30), 25, 50.1);
        }

        /// <summary>A few pictures a second say little about a line, so the rate
        /// stays near what it has carried. The first fast scene then does not
        /// fill it.</summary>
        [Theory]
        [InlineData(10, 60)]
        [InlineData(15, 60)]
        [InlineData(10, 120)]
        [InlineData(15, 120)]
        public void AFewPicturesASecond_ProveNoFasterLine(double fps, int plan)
        {
            foreach (var net in Runs(26, seed => new Net(seed, 50_000_000) { Mbit = _ => 12, TripMs = 20, Fps = t => t < 20 ? fps : 60, Plan = plan }))
            {
                Assert.InRange(net.Rate(18, 20), 7.9, 9);
                Assert.Equal(0, net.Dropped);
                Assert.InRange(net.QueueMs.Max(), 0, 120);
            }
        }

        /// <summary>A Firefox that hears no sound with a number gets more as
        /// soon as the network carries more, from the least rate on too.</summary>
        [Fact]
        public void WithoutNumberedSound_TheLeastRateRises()
        {
            foreach (var net in Runs(40, seed => new Net(seed) { Mbit = t => t < 10 ? 0.45 : 50, TripMs = 20, Sound = false, Exact = true }))
            {
                Assert.InRange(net.Rate(8, 10), 0, 0.45);
                Assert.InRange(net.Rate(35, 40), 1, 20.1);
            }
        }

        /// <summary>A way that is closed gets less and less, until somebody
        /// hears it again.</summary>
        [Fact]
        public void AClosedWay_IsNotFlooded()
        {
            var rate = new RateControl(20_000_000, 8_000_000);
            long now = MediaClock.Second;
            var list = new List<PacketArrival>();
            void Send(int packets, bool heard)
            {
                for (int i = 0; i < packets; i++, now += 5 * MediaClock.Millisecond)
                {
                    rate.OnSent((ushort)i, 1200, false, now);
                    if (heard) list.Add(new((ushort)i, true, (uint)(now / 2500)));
                }
            }
            Send(20, true);
            rate.OnArrivals(list, now);
            int before = rate.Target;
            Send(1000, false);                                                      // five seconds
            Assert.InRange(rate.Target, 900_000, before / 8);
        }

        // ─────────────────────────────────────────────
        //  One rule at a time
        // ─────────────────────────────────────────────

        /// <summary>After a rest the first packet leaves in the very moment in which
        /// a list is read. Seconds later the rate still knows a queue when it sees
        /// one.</summary>
        [Fact]
        public void AListInTheMomentOfAPacket_IsNoTrouble()
        {
            var rate = new RateControl(20_000_000, 8_000_000);
            long now = MediaClock.Second;
            ushort number = 0;
            List<PacketArrival> Send(double ms, double mbit = 30, double wait = 0)
            {
                now += (long)(ms * MediaClock.Millisecond);
                var list = new List<PacketArrival>();
                for (int i = 0; i < 20; i++)
                {
                    rate.OnSent(number, 1200, false, now);
                    list.Add(new(number++, true, (uint)((now + (long)((5 + wait + i * 1258 * 8 / (mbit * 1000)) * MediaClock.Millisecond)) / 2500)));
                }
                return list;
            }

            var first = Send(0);
            var second = Send(20);
            rate.OnArrivals(first, now + 10 * MediaClock.Millisecond);
            var third = Send(300);
            rate.OnArrivals(second, now);
            rate.OnArrivals(third, now + 10 * MediaClock.Millisecond);
            for (int i = 0; i < 100; i++) rate.OnArrivals(Send(50), now + 10 * MediaClock.Millisecond);
            Assert.InRange(rate.Target, 6_000_000, 20_000_000);
            for (int i = 1; i <= 80; i++) rate.OnArrivals(Send(50, 2, Math.Min(50 * i, 2000)), now + 10 * MediaClock.Millisecond);
            Assert.InRange(rate.Target, 0, 2_000_000);
        }

        /// <summary>A rate that hears of its packets. Twenty times a second as many
        /// of them leave at once as it allows, or as the test says. They come one
        /// after the other as fast as the line is, and wait on the way as long as the
        /// test says. Only every so-and-so-many of them has a number, and the first
        /// and the last one.</summary>
        private sealed class Heard(RateControl rate, double way, int every = 1)
        {
            private const long Ms = MediaClock.Millisecond;
            private ushort _number;
            public long Now { get; private set; } = MediaClock.Second;

            public void Send(double seconds, double mbit, Func<double> wait, int packets = 0, int lost = 0)
            {
                for (long end = Now + (long)(seconds * MediaClock.Second); Now < end; Now += 50 * Ms)
                {
                    var list = new List<PacketArrival>();
                    double late = way / 2 + wait();
                    int many = packets > 0 ? packets : rate.Target / 20 / 8 / 1178 + 1;
                    for (int i = 0; i < many; i++)
                    {
                        bool told = i % every == 0 || i == many - 1;
                        rate.OnSent(told ? _number : null, 1200, false, Now);
                        if (told) list.Add(new(_number++, i >= lost, (uint)((Now + (long)((late + i * 1258 * 8 / (mbit * 1000)) * Ms)) / 2500)));
                    }
                    rate.OnArrivals(list, Now + (long)(way * Ms));
                }
            }
        }

        /// <summary>A packet with a number stands for those without one in front of
        /// it. So the rate knows as much about the line from every sixteenth packet
        /// as from all of them: its speed, what it may carry, and that it loses a
        /// fifth.</summary>
        [Fact]
        public void APacketWithANumber_StandsForThoseWithout()
        {
            (double Speed, int Target, int Fallen) Hear(int every)
            {
                var rate = new RateControl(1_000_000_000, 8_000_000) { PictureTime = 50 };
                var way = new Heard(rate, 2, every);
                way.Send(6, 400, () => 0);
                var (speed, target) = (rate.Speed, rate.Target);
                way.Send(0.2, 400, () => 0, 1900, 380);
                return (speed, target, rate.Target);
            }
            var (all, some) = (Hear(1), Hear(16));
            Assert.InRange(all.Speed, 395e6, 405e6);
            Assert.InRange(some.Speed, 0.97 * all.Speed, 1.03 * all.Speed);
            Assert.InRange(all.Target, 340_000_000, 400_000_000);
            Assert.InRange(some.Target, 0.97 * all.Target, 1.03 * all.Target);
            Assert.InRange(all.Fallen, 0.3 * all.Target, 0.85 * all.Target);
            Assert.InRange(some.Fallen, 0.9 * all.Fallen, 1.1 * all.Fallen);
        }

        /// <summary>While a way loses packets, a browser gets no more than it has
        /// places for until the repair is in, and a picture leaves room for the
        /// packets beside it. When none got lost for half a minute it has the whole
        /// rate again, and the next time after a whole one. A linked PC has all of it
        /// all the time.</summary>
        [Theory]
        [InlineData(2048)]
        [InlineData(0)]
        public void WhileTheWayLoses_ABrowserGetsWhatItHasPlacesFor(int places)
        {
            var rate = new RateControl(400_000_000, 8_000_000) { Keeps = places };
            var way = new Heard(rate, 50);
            void Is(double mbit, int picture)
            {
                Assert.InRange(rate.Target, 0.97e6 * (places > 0 ? mbit : 400), 1e6 * (places > 0 ? mbit : 400));
                Assert.InRange(rate.MostPicture(way.Now), places > 0 ? 0.97 * picture : int.MaxValue, places > 0 ? picture : int.MaxValue);
            }
            way.Send(12, 900, () => 0);
            Is(400, 1_850_000);
            way.Send(0.05, 900, () => 0, lost: 1);
            way.Send(29, 900, () => 0);
            Is(179, 785_000);
            way.Send(10, 900, () => 0);
            Is(400, 1_850_000);

            way.Send(0.05, 900, () => 0, lost: 1);
            way.Send(59, 900, () => 0);
            Is(179, 785_000);
            way.Send(10, 900, () => 0);
            Is(400, 1_850_000);
        }

        /// <summary>A full buffer throws packets away while a queue stands, and a lower
        /// rate ends that. So it holds no browser back for half a minute, also where
        /// the queue is gone by the time the last of them are missed.</summary>
        [Fact]
        public void WhatAFullBufferThrewAway_HoldsNoBrowserBack()
        {
            var rate = new RateControl(400_000_000, 8_000_000) { Keeps = 2048 };
            var way = new Heard(rate, 50);
            double queue = 0;
            way.Send(12, 900, () => 0);
            way.Send(0.25, 300, () => queue += 17, lost: 20);
            Assert.InRange(rate.Target, 100_000_000, 300_000_000);
            way.Send(12, 900, () => 0);
            Assert.InRange(rate.Target, 388_000_000, 400_000_000);
        }

        /// <summary>After a lost packet a picture for a browser over a near way may
        /// have 1.3 MB in place of 1.84. Once the way is clean it may have all of them
        /// again. An encoder opens anew for each other number, so there is one change
        /// down and one up.</summary>
        [Fact]
        public void OnceTheWayIsClean_APictureMayBeAsLargeAsBefore()
        {
            var rate = new RateControl(800_000_000, 8_000_000) { Keeps = 2048 };
            var way = new Heard(rate, 8);
            var sizes = new List<int>();
            void Send(double seconds, int lost = 0)
            {
                for (double until = way.Now / (double)MediaClock.Second + seconds; way.Now / (double)MediaClock.Second < until - 0.01;)
                {
                    way.Send(0.05, 900, () => 0, lost: lost);
                    int size = rate.MostPicture(way.Now);
                    if (sizes.Count == 0 || sizes[^1] != size) sizes.Add(size);
                }
            }
            Send(12);
            Send(0.05, 1);
            Send(35);
            Assert.Equal(3, sizes.Count);
            Assert.Equal((1_843_200, 1_843_200), (sizes[0], sizes[2]));
            Assert.InRange(sizes[1], 1_250_000, 1_310_000);
        }

        /// <summary>A packet that comes behind some that left after it may be missing
        /// in one list and stand in the next one. It is not lost, so on a far way
        /// none goes twice for it. One that never comes is.</summary>
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void APacketThatComesInTheNextList_IsNotLost(bool comes, bool twice)
        {
            var rate = new RateControl(20_000_000, 20_000_000);
            long now = MediaClock.Second;
            ushort number = 0;
            var next = new List<PacketArrival>();
            for (int i = 0; i < 100; i++, now += 50 * MediaClock.Millisecond)
            {
                var list = next;
                next = new();
                for (int k = 0; k < 100; k++, number++)
                {
                    long left = now + k * MediaClock.Millisecond / 2;
                    rate.OnSent(number, 1200, false, left);
                    var came = new PacketArrival(number, true, (uint)((left + 50 * MediaClock.Millisecond) / 2500));
                    bool late = k is 96 or 98;
                    list.Add(late ? came with { Received = false } : came);
                    if (late && comes) next.Add(came);
                }
                rate.OnArrivals(list, now + 150 * MediaClock.Millisecond);
            }
            Assert.Equal(twice, rate.Copies);
        }

        /// <summary>A way of 60 ms and more begins with what 540 lines need,
        /// because a wrong guess about it is heard of late. The first report says
        /// more. A near way begins as a home network does.</summary>
        [Fact]
        public void AFarWay_BeginsWithLittle_UntilItsFirstReport()
        {
            RateControl near = new(50_000_000, RateControl.FirstRate), far = new(50_000_000, RateControl.FirstRate);
            near.Expect(20 * MediaClock.Millisecond);
            far.Expect(200 * MediaClock.Millisecond);
            Assert.InRange(near.Target, 7_900_000, 8_000_000);
            Assert.InRange(far.Target, 1_600_000, 1_700_000);
            Assert.Equal((false, true), (near.Guesses, far.Guesses));
            Assert.Equal((false, true), (near.IsFar, far.IsFar));
            new Heard(far, 200).Send(0.05, 100, () => 0, 12);
            Assert.Equal((true, false), (far.KnowsTheWay, far.Guesses));
            Assert.InRange(far.Target, 7_900_000, 8_000_000);

            // A thin one says that it is thin. Four fifths of it are used, and the sound takes its share first.
            var thin = new RateControl(50_000_000, RateControl.FirstRate);
            thin.Expect(200 * MediaClock.Millisecond);
            new Heard(thin, 200).Send(0.05, 0.4, () => 0, 12);
            Assert.InRange(thin.Target, 155_000, 170_000);
        }

        /// <summary>The sound's share comes out of the rate, and a most that was
        /// picked by hand counts below the usual least too.</summary>
        [Fact]
        public void TheSoundAndThePickedMost_Count()
        {
            var rate = new RateControl(20_000_000, 500_000) { Sound = 0 };
            int alone = rate.Target;
            rate.Sound = 150_000;
            Assert.InRange(alone - rate.Target, 140_000, 150_000);
            rate.SetMost(20_000);
            Assert.InRange(rate.Target, 9_000, 20_000);
        }

        /// <summary>While a queue stands on the way, packets leave more slowly than
        /// the line carries them, so those that go again do not keep it full. From a
        /// quarter second of queue on no new picture leaves until a tenth is left.
        /// When it is gone, packets leave faster than the last ones
        /// arrived.</summary>
        [Fact]
        public void WhileAQueueStands_NothingIsAddedToIt()
        {
            var rate = new RateControl(20_000_000, 8_000_000) { Sound = 0 };
            var way = new Heard(rate, 20);
            way.Send(3, 10, () => 0);
            Assert.InRange(rate.Pace, 1.2 * rate.Speed, 1.3 * rate.Speed);
            Assert.Equal(0, rate.Drains(way.Now));
            way.Send(0.5, 4, () => 600);
            Assert.InRange(rate.Pace, 1_000_000, 0.9 * 4_000_000);
            Assert.InRange(rate.Drains(way.Now), 0.3, 1);
            Assert.InRange(rate.Drains(way.Now + 300 * MediaClock.Millisecond), 0.05, 0.7);
            Assert.Equal(0, rate.Drains(way.Now + 2 * MediaClock.Second));
            way.Send(1, 10, () => 0);
            Assert.Equal(0, rate.Drains(way.Now));
            Assert.InRange(rate.Pace, 1.2 * rate.Speed, 1.3 * rate.Speed);
        }

        /// <summary>Packets wait behind somebody else's, and come as close together
        /// as before. Then the line carries as much as before, and the rate stays.
        /// It falls when they come more slowly too. A queue that stays although
        /// nothing from here could still stand in it is somebody else's, so the rate
        /// comes back and lives with it.</summary>
        [Fact]
        public void AQueueOfOthers_IsLivedWith()
        {
            var rate = new RateControl(20_000_000, 8_000_000);
            var way = new Heard(rate, 20);
            way.Send(5, 30, () => 0);
            Assert.InRange(rate.Target, 19_000_000, 20_000_000);
            way.Send(0.3, 30, () => 60);
            Assert.InRange(rate.Target, 19_000_000, 20_000_000);
            way.Send(0.5, 6, () => 60);
            Assert.InRange(rate.Target, 0, 8_000_000);
            way.Send(5, 30, () => 60);
            Assert.InRange(rate.Target, 19_000_000, 20_000_000);
        }

        /// <summary>A mobile network hands its packets over now sooner and now
        /// later, by 10 to 60 ms. What waits while the line has room for twice as
        /// much is no queue. A real one still is, once it stands above
        /// that.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void AnUnevenWay_IsNoQueue(int seed)
        {
            var random = new Random(seed);
            var rate = new RateControl(8_000_000, 4_000_000);
            var way = new Heard(rate, 40);
            double wait = 0;
            double Uneven() => wait = 0.5 * wait - 10 * Math.Log(1 - random.NextDouble());
            way.Send(5, 30, Uneven);
            for (int i = 0; i < 250; i++)
            {
                way.Send(0.1, 30, Uneven);
                Assert.InRange(rate.Target, 5_000_000, 8_000_000);
            }
            double queue = 0;
            way.Send(1, 7, () => Uneven() + (queue += 15));                           // the line carries less now, and the queue grows
            Assert.InRange(rate.Target, 0, 0.9 * 7_000_000);
        }

        /// <summary>A screen that hardly changes sends next to nothing, and then one
        /// large picture, which stands in the line for longer than any queue may.
        /// What counts is how fast its packets come, and not what came on the whole
        /// in that time. So the rate stays near what the line carries.</summary>
        [Fact]
        public void ALargePictureOfAQuietScreen_TellsWhatTheLineCarries()
        {
            var rate = new RateControl(20_000_000, 8_000_000) { Sound = 0 };
            var way = new Heard(rate, 60);
            way.Send(3, 1, () => 0, 4);
            for (int i = 0; i < 5; i++)
            {
                way.Send(2, 1, () => 0, 1);
                way.Send(0.05, 1, () => 0, 40);
                double queue = 400;                                                       // that many ms 40 packets take
                way.Send(0.4, 1, () => Math.Max(0, queue -= 50), 1);
                Assert.InRange(rate.Target, 500_000, 950_000);
            }
            way.Send(1, 1, () => 0, 1);
            Assert.InRange(rate.Target, 750_000, 950_000);
        }

        /// <summary>The rate does not go beyond the speed at which packets
        /// arrive that left together. Over a far way it would be past that long
        /// before the queue is heard of.</summary>
        [Fact]
        public void TheRate_StaysBelowTheSpeedOfTheLine()
        {
            var rate = new RateControl(50_000_000, 2_000_000) { Sound = 0 };
            var way = new Heard(rate, 150);
            way.Send(30, 6, () => 0, 25);                                             // the queue of each 25 packets is gone before the next ones leave
            Assert.InRange(rate.Target, 4_000_000, 6_000_000);
        }

        // ─────────────────────────────────────────────
        //  The line
        // ─────────────────────────────────────────────

        /// <summary>A line that is cleared has nothing left to send, and its
        /// arrays are used again.</summary>
        [Fact]
        public void AClearedLine_SendsNothing()
        {
            int left = 0;
            var line = new PacketLine(new RateControl(20_000_000, 8_000_000), 1232, (_, _, _, _) => left++);
            byte[] first = line.Rent(), again = line.Rent();
            line.Add(first, 1200, null, false);
            Assert.Equal(0, line.SecondsAgain);
            line.Add(again, 1200, null, true);
            Assert.True(line.SecondsAgain > 0 && line.Seconds > line.SecondsAgain);
            line.Clear();
            Assert.Equal((0, 0), (line.Seconds, line.SecondsAgain));
            Assert.Equal(long.MaxValue, line.Send(MediaClock.Second));
            Assert.Equal(0, left);
            Assert.Equal(new HashSet<byte[]> { first, again }, new HashSet<byte[]> { line.Rent(), line.Rent() });
        }

        /// <summary>Packets leave 1.25 times as fast as the last ones arrived,
        /// those that go again before the others, and each array is used
        /// again.</summary>
        [Fact]
        public void TheLine_SendsWhatIsDueAndRepairsFirst()
        {
            var rate = new RateControl(50_000_000, 20_000_000);
            var left = new List<(byte Name, long Time)>();
            long now = MediaClock.Second;
            var line = new PacketLine(rate, 1232, (packet, _, _, _) => left.Add((packet[0], now)));
            Assert.Equal(long.MaxValue, line.Send(now));
            Assert.Equal(0, line.Seconds);

            // Two lists with twenty packets each that left together and arrived 100 microseconds apart: 100 Mbit/s.
            ushort number = 0;
            for (int l = 0; l < 2; l++, now += 50 * MediaClock.Millisecond)
            {
                var list = new List<PacketArrival>();
                for (int i = 0; i < 20; i++, number++)
                {
                    rate.OnSent(number, 1192, false, now);
                    list.Add(new(number, true, (uint)((now + i * 1000L) / 2500)));
                }
                rate.OnArrivals(list, now);
            }
            Assert.InRange(rate.Speed, 95e6, 115e6);

            void Add(byte name, bool again)
            {
                var packet = line.Rent();
                packet[0] = name;
                line.Add(packet, 1192, null, again);
            }
            for (byte i = 0; i < 100; i++) Add(i, false);
            Assert.InRange(line.Seconds, 0.007, 0.0085);                            // 1 Mbit at 125 Mbit/s
            long start = now, next;
            while ((next = line.Send(now)) != long.MaxValue)
            {
                Assert.InRange(next, now + 1, now + MediaClock.Millisecond);
                now = next;
                if (left.Count > 50 && left.All(p => p.Name != 200)) Add(200, true);
            }
            Assert.Equal(101, left.Count);
            Assert.InRange((now - start) / (double)MediaClock.Millisecond, 6.5, 8.5);
            int repair = left.FindIndex(p => p.Name == 200);
            Assert.InRange(repair, 51, 60);                                         // the others were still waiting
            Assert.Equal(Enumerable.Range(0, 100), left.Where(p => p.Name != 200).Select(p => (int)p.Name));
            var arrays = Enumerable.Range(0, 101).Select(_ => line.Rent()).ToHashSet();
            Assert.Contains(arrays, a => a[0] == 200);
        }

        /// <summary>One network with a viewer at its end, who reports what
        /// arrived 20 times a second and asks for what is missing. Another one
        /// can come beside it, behind the same narrow place.</summary>
        internal sealed class Net
        {
            private const long Ms = MediaClock.Millisecond, Second = MediaClock.Second;
            private const int Wire = 58, Packet = 1200, Head = 22;

            // The network, by second where it changes.
            public Func<double, double> Mbit = _ => 940;
            public double TripMs = 1, WaveMs;
            /// <summary>The share of the packets that is lost.</summary>
            public Func<double, double> Loss = _ => 0;
            /// <summary>What leaves between these seconds arrives at the second one.</summary>
            public (double From, double To) Stop;
            /// <summary>How much faster the viewer's clock runs, as a share.</summary>
            public double Drift;
            public int Buffer = 1024 * 1024;
            /// <summary>The second at which the viewer comes.</summary>
            public double From;
            // The picture.
            public Func<double, bool> Still = _ => false;
            public bool Sound = true, AtOnce;
            /// <summary>The most pictures a second the viewer asked for.</summary>
            public int Plan = 60;
            /// <summary>How many the program on the screen makes, by second.
            /// Null is as many as the viewer asked for.</summary>
            public Func<double, double> Fps;
            /// <summary>Every picture has just the size it was asked
            /// for.</summary>
            public bool Exact;
            public int Most = 20_000_000, Start = 8_000_000;

            // What came of it.
            public int Dropped, Skipped, Pauses;
            public double LongestMs;
            public readonly List<double> QueueMs = new(), WholeMs = new();
            private readonly List<double> _rates = new();                   // ten a second, in Mbit/s

            private sealed class Picture { public long Time, Done; public int Left; }

            /// <summary>What two viewers share: the time, the PC's own port, and the buffer in front of the narrowest place.</summary>
            private sealed class Place
            {
                public readonly List<Net> Viewers = new();
                public readonly PriorityQueue<Action, (long, long)> Events = new();
                public readonly Queue<(long Leaves, int Bytes)> Held = new();
                public long Now = Second, Order, Nic, Link, BytesHeld;
            }

            private readonly Place _place;
            private readonly Random _random;
            private readonly RateControl _rate;
            private readonly PacketLine _line;
            private readonly List<Picture> _pictures = new();
            private readonly Dictionary<ushort, long> _arrived = new();
            private readonly byte[] _direct = new byte[Packet];
            private readonly PictureRate _asks = new();
            private long _shown, _last, _drive = long.MaxValue, _wave;
            private ushort _running, _next;
            private double _seconds;

            /// <param name="beside">The viewer whose network this one shares. They run together.</param>
            public Net(int seed, int most = 20_000_000, int start = 8_000_000, Net beside = null)
            {
                _place = beside?._place ?? new Place();
                _place.Viewers.Add(this);
                if (beside != null) (Mbit, Buffer, TripMs) = (beside.Mbit, beside.Buffer, beside.TripMs);
                _random = new Random(seed);
                _rate = new RateControl(Most = most, Start = start);
                _line = new PacketLine(_rate, Packet, (packet, length, _, _) => Leave(packet, length));
            }

            private long Time => _place.Now;
            private double Now => Time / (double)Second - 1;
            private void At(long time, Action what) => _place.Events.Enqueue(what, (Math.Max(time, Time), _place.Order++));

            /// <summary>The mean rate between two seconds.</summary>
            public double Rate(double from, double to) => _rates.Skip((int)(from * 10)).Take((int)((to - from) * 10)).Average();

            /// <summary>The first second after another one at which the rate is this high.</summary>
            public double Reaches(double rate, double after)
            {
                int at = _rates.FindIndex((int)(after * 10), r => r >= rate);
                return at < 0 ? double.PositiveInfinity : at / 10.0;
            }

            public static double Share(List<double> of, double share) => of.Order().ElementAt((int)((of.Count - 1) * share));

            public Net Run(double seconds)
            {
                foreach (var viewer in _place.Viewers) viewer.Come(seconds);
                while (_place.Events.TryDequeue(out var what, out var when)) { _place.Now = when.Item1; what(); }
                foreach (var viewer in _place.Viewers) viewer.Count();
                return this;
            }

            private void Come(double seconds)
            {
                _seconds = seconds;
                for (int i = 0; i < From * 10; i++) _rates.Add(0);
                long from = Time + (long)(From * Second);
                At(from, Watch); At(from, Frame); At(from + 3 * Ms, Hear); At(from + 50 * Ms, Report);
            }

            private void Count()
            {
                long shown = 0;
                foreach (var p in _pictures)
                {
                    if (p.Time < (From + 3) * Second) { shown = Math.Max(shown, p.Done); continue; }
                    long now = Math.Max(shown, p.Done);
                    WholeMs.Add((now - p.Time) / (double)Ms - TripMs / 2);
                    double gap = (now - shown) / (double)Ms;
                    if (gap > 2000 / 60.0) (Pauses, LongestMs) = (Pauses + 1, Math.Max(LongestMs, gap));
                    shown = now;
                }
            }

            private void Watch()
            {
                _rates.Add(_rate.Target / 1e6);
                if (Now < _seconds) At(Time + Second / 10, Watch);
            }

            private void Frame()
            {
                if (Now >= _seconds) return;
                At(Time + (long)(Second / (Fps?.Invoke(Now) ?? Plan)), Frame);
                if (WaveMs > 0) _wave = (long)(-Math.Log(1 - _random.NextDouble()) * WaveMs * Ms);
                if (Still(Now)) return;
                if (!AtOnce && _line.Seconds > 1.0 / Plan) { Skipped++; return; }
                int asked = Fps == null ? _rate.Target : _asks.Ask(_rate.Target, Plan, _pictures.Count == 0 ? 0 : Time - _shown);
                _shown = Time;
                double bytes = asked / 8.0 / Plan * (_pictures.Count == 0 ? 3 : Exact ? 1 : 0.7 + 0.6 * _random.NextDouble());
                var picture = new Picture { Time = Time, Left = (int)Math.Ceiling(bytes / (Packet - Head)) };
                _pictures.Add(picture);
                for (int left = (int)Math.Ceiling(bytes); left > 0; left -= Packet - Head) Send(_pictures.Count - 1, Math.Min(left + Head, Packet), false);
            }

            private void Send(int picture, int length, bool again)
            {
                var packet = AtOnce ? _direct : _line.Rent();
                BinaryPrimitives.WriteInt32LittleEndian(packet, picture);
                packet[4] = (byte)(again ? 1 : 0);
                if (AtOnce) { Leave(packet, length); return; }
                _line.Add(packet, length, null, again);
                Drive();
            }

            private void Drive()
            {
                long next = _line.Send(Time);
                if (next >= _drive) return;
                _drive = next;
                At(next, () => { _drive = long.MaxValue; Drive(); });
            }

            private void Hear()
            {
                if (Now >= _seconds) return;
                At(Time + 10 * Ms, Hear);
                if (!Sound) return;
                BinaryPrimitives.WriteInt32LittleEndian(_direct, -1);
                Leave(_direct, 200);
            }

            /// <summary>One packet goes out: through the PC's own gigabit
            /// port, into the buffer in front of the narrowest place, and
            /// over it.</summary>
            private void Leave(byte[] packet, int length)
            {
                int index = BinaryPrimitives.ReadInt32LittleEndian(packet), wire = length + Wire;
                ushort number = _running++;
                _rate.OnSent(number, length, packet[4] == 1 && index >= 0, Time);
                _place.Nic = Math.Max(_place.Nic, Time) + wire * 8L * Second / 1_000_000_000;
                while (_place.Held.TryPeek(out var first) && first.Leaves <= _place.Nic) _place.BytesHeld -= _place.Held.Dequeue().Bytes;
                bool fits = _place.BytesHeld + wire <= Buffer;
                if (fits)
                {
                    _place.Link = Math.Max(_place.Link, _place.Nic) + (long)(wire * 8 * Second / (Mbit(Now) * 1e6));
                    _place.Held.Enqueue((_place.Link, wire));
                    _place.BytesHeld += wire;
                    QueueMs.Add((_place.Link - _place.Nic) / (double)Ms);
                }
                else Dropped++;
                if (!fits || _random.NextDouble() < Loss(Now))
                {
                    // The viewer sees the gap when the next packet is there, and asks.
                    if (index >= 0) At(Math.Max(_last, Time) + (long)((TripMs + 1) * Ms), () => Send(index, length, true));
                    return;
                }
                _last = Math.Max(_last, _place.Link + (long)(TripMs / 2 * Ms) + _wave);
                if (Now >= Stop.From && Now < Stop.To) _last = Math.Max(_last, (long)((Stop.To + 1) * Second));
                At(_last, () =>
                {
                    _arrived[number] = Time;
                    if (index >= 0 && --_pictures[index].Left == 0) _pictures[index].Done = Time;
                });
            }

            private void Report()
            {
                if (Time < (_seconds + 2) * Second) At(Time + 50 * Ms, Report);
                if (_arrived.Count == 0) return;
                var list = new List<PacketArrival>();
                for (int left = _arrived.Count; left > 0; _next++)
                {
                    bool came = _arrived.Remove(_next, out long time);
                    if (came) left--;
                    list.Add(new(_next, came, (uint)((long)(time * (1 + Drift)) / 2500 + 1_000_000)));
                }
                At(Time + (long)(TripMs / 2 * Ms), () => _rate.OnArrivals(list, Time));
            }
        }
    }
}
