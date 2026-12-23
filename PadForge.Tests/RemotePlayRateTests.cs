using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.RemotePlay.Media;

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
        //  The line
        // ─────────────────────────────────────────────

        /// <summary>Packets leave 1.25 times as fast as the last ones arrived,
        /// those that go again before the others, and each array is used
        /// again.</summary>
        [Fact]
        public void TheLine_SendsWhatIsDueAndRepairsFirst()
        {
            var rate = new RateControl(50_000_000, 20_000_000);
            var left = new List<(byte Name, long Time)>();
            long now = MediaClock.Second;
            var line = new PacketLine(rate, 1232, (packet, _, _) => left.Add((packet[0], now)));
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
        /// arrived 20 times a second and asks for what is missing.</summary>
        internal sealed class Net
        {
            private const long Ms = MediaClock.Millisecond, Second = MediaClock.Second, Interval = Second / 60;
            private const int Wire = 58, Packet = 1200;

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
            // The picture.
            public Func<double, bool> Still = _ => false;
            public bool Sound = true, AtOnce;
            public int Most = 20_000_000, Start = 8_000_000;

            // What came of it.
            public int Dropped, Skipped, Pauses;
            public double LongestMs;
            public readonly List<double> QueueMs = new(), WholeMs = new();
            private readonly List<double> _rates = new();                   // ten a second, in Mbit/s

            private sealed class Picture { public long Time, Done; public int Left; }

            private readonly PriorityQueue<Action, (long, long)> _events = new();
            private readonly Random _random;
            private readonly RateControl _rate;
            private readonly PacketLine _line;
            private readonly List<Picture> _pictures = new();
            private readonly Queue<(long Leaves, int Bytes)> _held = new();
            private readonly Dictionary<ushort, long> _arrived = new();
            private readonly byte[] _direct = new byte[Packet];
            private long _now = Second, _order, _nic, _link, _last, _drive = long.MaxValue, _bytesHeld, _wave;
            private ushort _running, _next;
            private double _seconds;

            public Net(int seed, int most = 20_000_000, int start = 8_000_000)
            {
                _random = new Random(seed);
                _rate = new RateControl(Most = most, Start = start);
                _line = new PacketLine(_rate, Packet, (packet, length, _) => Leave(packet, length));
            }

            private double Now => _now / (double)Second - 1;
            private void At(long time, Action what) => _events.Enqueue(what, (Math.Max(time, _now), _order++));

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
                _seconds = seconds;
                At(_now, Watch); At(_now, Frame); At(_now + 3 * Ms, Hear); At(_now + 50 * Ms, Report);
                while (_events.TryDequeue(out var what, out var when)) { _now = when.Item1; what(); }
                long shown = 0;
                foreach (var p in _pictures)
                {
                    if (p.Time < 3 * Second) { shown = Math.Max(shown, p.Done); continue; }
                    long now = Math.Max(shown, p.Done);
                    WholeMs.Add((now - p.Time) / (double)Ms - TripMs / 2);
                    double gap = (now - shown) / (double)Ms;
                    if (gap > 2000 / 60.0) (Pauses, LongestMs) = (Pauses + 1, Math.Max(LongestMs, gap));
                    shown = now;
                }
                return this;
            }

            private void Watch()
            {
                _rates.Add(_rate.Target / 1e6);
                if (Now < _seconds) At(_now + Second / 10, Watch);
            }

            private void Frame()
            {
                if (Now >= _seconds) return;
                At(_now + Interval, Frame);
                if (WaveMs > 0) _wave = (long)(-Math.Log(1 - _random.NextDouble()) * WaveMs * Ms);
                if (Still(Now)) return;
                if (!AtOnce && _line.Seconds > 1 / 60.0) { Skipped++; return; }
                double bytes = _rate.Target / 8.0 / 60 * (_pictures.Count == 0 ? 3 : 0.7 + 0.6 * _random.NextDouble());
                var picture = new Picture { Time = _now, Left = (int)Math.Ceiling(bytes / 1178) };
                _pictures.Add(picture);
                for (int i = picture.Left; i > 0; i--) Send(_pictures.Count - 1, false);
            }

            private void Send(int picture, bool again)
            {
                var packet = AtOnce ? _direct : _line.Rent();
                BinaryPrimitives.WriteInt32LittleEndian(packet, picture);
                packet[4] = (byte)(again ? 1 : 0);
                if (AtOnce) { Leave(packet, Packet); return; }
                _line.Add(packet, Packet, null, again);
                Drive();
            }

            private void Drive()
            {
                long next = _line.Send(_now);
                if (next >= _drive) return;
                _drive = next;
                At(next, () => { _drive = long.MaxValue; Drive(); });
            }

            private void Hear()
            {
                if (Now >= _seconds) return;
                At(_now + 10 * Ms, Hear);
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
                _rate.OnSent(number, length, packet[4] == 1 && index >= 0, _now);
                _nic = Math.Max(_nic, _now) + wire * 8L * Second / 1_000_000_000;
                while (_held.TryPeek(out var first) && first.Leaves <= _nic) _bytesHeld -= _held.Dequeue().Bytes;
                bool fits = _bytesHeld + wire <= Buffer;
                if (fits)
                {
                    _link = Math.Max(_link, _nic) + (long)(wire * 8 * Second / (Mbit(Now) * 1e6));
                    _held.Enqueue((_link, wire));
                    _bytesHeld += wire;
                    QueueMs.Add((_link - _nic) / (double)Ms);
                }
                else Dropped++;
                if (!fits || _random.NextDouble() < Loss(Now))
                {
                    // The viewer sees the gap when the next packet is there, and asks.
                    if (index >= 0) At(Math.Max(_last, _now) + (long)((TripMs + 1) * Ms), () => Send(index, true));
                    return;
                }
                _last = Math.Max(_last, _link + (long)(TripMs / 2 * Ms) + _wave);
                if (Now >= Stop.From && Now < Stop.To) _last = Math.Max(_last, (long)((Stop.To + 1) * Second));
                At(_last, () =>
                {
                    _arrived[number] = _now;
                    if (index >= 0 && --_pictures[index].Left == 0) _pictures[index].Done = _now;
                });
            }

            private void Report()
            {
                if (_now < (_seconds + 2) * Second) At(_now + 50 * Ms, Report);
                if (_arrived.Count == 0) return;
                var list = new List<PacketArrival>();
                for (int left = _arrived.Count; left > 0; _next++)
                {
                    bool came = _arrived.Remove(_next, out long time);
                    if (came) left--;
                    list.Add(new(_next, came, (uint)((long)(time * (1 + Drift)) / 2500 + 1_000_000)));
                }
                At(_now + (long)(TripMs / 2 * Ms), () => _rate.OnArrivals(list, _now));
            }
        }
    }
}
