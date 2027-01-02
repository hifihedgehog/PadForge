using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>
    /// The receiving half of Remote Play between two PCs against the sender
    /// a browser session uses, over simulated networks and on simulated time.
    /// </summary>
    public class RemotePlayLinkReceiverTests
    {
        private const long Ms = MediaClock.Millisecond, Second = MediaClock.Second;

        // ─────────────────────────────────────────────
        //  The network
        // ─────────────────────────────────────────────

        private sealed record Sent(byte[] Bytes, bool Key, long At);

        /// <summary>One picture as it came out.</summary>
        private sealed record Shown(int Index, bool Key, long At);

        /// <summary>
        /// One stream: pictures into the sender, its packets sealed, over a
        /// network that loses, delays, doubles and reorders them, opened, and
        /// into the receiver. The reports go back the same way.
        /// </summary>
        private sealed class Net : IRtpPath
        {
            /// <summary>Shares of the datagrams, both ways.</summary>
            public double Loss, Twice;
            /// <summary>The way there and back, and how much longer a datagram may take by chance.</summary>
            public long Trip = 20 * Ms, Jitter;
            /// <summary>Bytes a second.</summary>
            public double Speed = 1e9 / 8;
            /// <summary>Loses this datagram. It gets the time and the plain packet.</summary>
            public Func<long, byte[], bool> Drops = (_, _) => false;
            public int PicturesPerSecond = 60;
            /// <summary>Bytes of a picture by its number, for a key picture and for another.</summary>
            public Func<int, bool, int> Size = (_, key) => key ? 150_000 : 40_000;
            /// <summary>Pictures that begin anew by themselves, as after a change of the size.</summary>
            public Func<int, bool> StartsAnew = _ => false;
            /// <summary>The encoder may skip a picture, as on a still screen.</summary>
            public Func<int, bool> Still = _ => false;
            /// <summary>Without the link's datagrams, so the receiver sees the copies too.</summary>
            public bool Bare;

            public long Now = MediaClock.Now + 3600 * Second;          // ahead of the real clock, which the sender reads for some of its reports
            public readonly long Start;
            public readonly List<Sent> Pictures = new();
            public readonly List<Shown> Out = new();
            public readonly List<RtcpFeedback> Said = new();
            public readonly List<(long At, byte[] Compound)> SaidAt = new();
            public readonly List<LinkSound> Sounds = new();
            /// <summary>The RTP times the sender wrote: one for each picture, by its last packet, and one for each packet of sound.</summary>
            public readonly List<uint> PictureTimes = new(), SoundTimes = new();
            public readonly StreamReceiver Receiver;
            public readonly MediaSender Sender;
            public readonly MediaPlan Plan;
            public int KeyFramesWanted, Requests, VideoPackets, Lost, LostOfThePicture, Numbered;
            /// <summary>After this time each packet of the picture goes out once more, as a repair that nobody asked for. 0 for never.</summary>
            public long OnceMore;
            private ushort _copies;

            private readonly PriorityQueue<Action, (long, long)> _events = new();
            private readonly Random _random;
            private readonly LinkCarrier _streaming, _watching;
            private long _order, _free, _lastKey = long.MinValue / 2, _pumpAt = long.MaxValue;
            private bool _wantsKey = true;
            private int _index;

            public Net(int seed)
            {
                _random = new Random(seed);
                Start = Now;
                var terms = LinkTerms.New(3);
                Plan = terms.Plan();
                byte[] key = new byte[32];
                _random.NextBytes(key);
                _streaming = new LinkCarrier(key, terms.KeySalt(77), true, 5, d => Send(d.ToArray(), false));
                _watching = new LinkCarrier(key, terms.KeySalt(77), false, 3, d => Send(d.ToArray(), true));
                Sender = new MediaSender(this, terms.Plan(), new RateControl(50_000_000, 50_000_000));
                Receiver = new StreamReceiver(Plan, (packet, length) => FromReceiver(packet[..length]), Now)
                {
                    PictureReady = OnPicture,
                    SoundReady = Sounds.Add,
                };
            }

            public int MaxPacket => LinkCarrier.MaxPacket;

            public void At(long time, Action what) => _events.Enqueue(what, (time, _order++));

            public Net Run(double seconds)
            {
                long end = Start + (long)(seconds * Second);
                At(Now, Picture);
                At(Now + _random.Next((int)(5 * Ms)), Tick);
                Pump();
                while (_events.TryPeek(out _, out var next) && next.Item1 <= end)
                {
                    var what = _events.Dequeue();
                    Now = Math.Max(Now, next.Item1);
                    what();
                }
                Now = end;
                Check();
                return this;
            }

            private void Tick()
            {
                Receiver.Tick(Now);
                At(Now + 5 * Ms, Tick);
            }

            private void Pump()
            {
                long next = Sender.Pump(Now);
                if (next >= _pumpAt && _pumpAt > Now) return;
                _pumpAt = next;
                At(next, () => { if (_pumpAt <= Now) { _pumpAt = long.MaxValue; Pump(); } });
            }

            private void Picture()
            {
                At(Now + Second / PicturesPerSecond, Picture);
                if (Still(_index)) { _index++; return; }
                bool key = _wantsKey || StartsAnew(_index);
                _wantsKey = false;
                byte[] picture = Encoded(Pictures.Count, key, Size(_index++, key), _random);
                Pictures.Add(new Sent(picture, key, Now));
                Sender.SendVideo(picture, Now);
                Pump();
            }

            // ── there ──

            public void SendRtp(byte[] packet, int length)
            {
                uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8)), time = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(4));
                if (ssrc == Plan.VideoSsrc)
                {
                    VideoPackets++;
                    if ((packet[1] & 0x80) != 0) PictureTimes.Add(time);
                    if (OnceMore > 0)
                    {
                        int body = 12 + ((packet[0] & 0x10) != 0 ? 4 + 4 * BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(14)) : 0);
                        byte[] copy = Rtp(Plan.RepairSsrc, _copies++, time, (packet[1] & 0x80) != 0, [packet[2], packet[3], .. packet.AsSpan(body, length - body)], type: Plan.Repair);
                        At(Now + OnceMore, () => Leaves(copy, false));
                    }
                }
                else if (ssrc == Plan.AudioSsrc) SoundTimes.Add(time);
                Numbered++;
                Leaves(packet[..length], false);
            }

            public void SendRtcp(byte[] packet, int length) => Leaves(packet[..length], false);

            private void FromReceiver(byte[] packet) => Leaves(packet, true);

            private byte[] _plain;

            private void Leaves(byte[] packet, bool back)
            {
                _plain = packet;
                if (Bare) Send(packet, back);
                else Assert.True((back ? _watching : _streaming).Send(packet));
            }

            private bool Send(byte[] datagram, bool back)
            {
                long leaves = Now;
                if (!back) leaves = _free = Math.Max(_free, Now) + (long)((datagram.Length + 28) * Second / Speed);
                if (_random.NextDouble() < Loss || Drops(Now, _plain))
                {
                    Lost++;
                    if (!back && BinaryPrimitives.ReadUInt32BigEndian(_plain.AsSpan(8)) == Plan.VideoSsrc) LostOfThePicture++;
                    return true;
                }
                for (int copies = _random.NextDouble() < Twice ? 2 : 1; copies > 0; copies--)
                    At(leaves + Trip / 2 + (Jitter > 0 ? _random.NextInt64(Jitter) : 0), () => Arrive(datagram, back));
                return true;
            }

            private void Arrive(byte[] datagram, bool back)
            {
                ReadOnlySpan<byte> packet = datagram;
                if (!Bare && !(back ? _streaming : _watching).Open(datagram, out packet)) return;
                if (back) OnFeedback(packet.ToArray());
                else Receiver.OnPacket(packet, Now);
            }

            // ── back ──

            /// <summary>What the sender does with a report, on this clock. It
            /// reads the real one for the times in it, which mean nothing here.</summary>
            private void OnFeedback(byte[] compound)
            {
                var said = RtcpReader.Read(compound, Now);
                Said.Add(said);
                SaidAt.Add((Now, compound));
                Assert.Equal(201, compound[1]);                        // each compound packet begins with a report (RFC 3550 6.1)
                if (said.Lost.Count > 0)
                {
                    Requests++;
                    Assert.All(said.Lost, l => Assert.Equal(Plan.VideoSsrc, l.Ssrc));
                    Sender.OnRtcp(compound);
                    Pump();
                }
                foreach (var (receiver, clock) in said.Clocks)
                {
                    var echo = new byte[64];
                    Leaves(echo[..RtcpWriter.ClockEcho(echo, Plan.VideoSsrc, receiver, clock)], false);
                }
                if (!said.KeyFrame || Now - _lastKey < 300 * Ms) return;
                _lastKey = Now;
                KeyFramesWanted++;
                _wantsKey = true;
            }

            // ── out ──

            private void OnPicture(LinkPicture picture)
            {
                int index = IndexOf(picture.Data.Span);
                Assert.InRange(index, 0, Pictures.Count - 1);
                Assert.True(picture.Data.Span.SequenceEqual(Pictures[index].Bytes), "picture " + index + " is not the one that was sent");
                Assert.Equal(Pictures[index].Key, picture.IsKeyFrame);
                Assert.Equal(Now, picture.Arrived);
                Out.Add(new Shown(index, picture.IsKeyFrame, Now));
                picture.Dispose();
            }

            /// <summary>In order, and none whose predecessor is missing, unless a decoder can start with it.</summary>
            private void Check()
            {
                for (int i = 0; i < Out.Count; i++)
                {
                    if (i == 0) Assert.True(Out[0].Key);
                    else if (Out[i].Key) Assert.True(Out[i].Index > Out[i - 1].Index);
                    else Assert.Equal(Out[i - 1].Index + 1, Out[i].Index);
                }
                for (int i = 0; i < PictureTimes.Count; i++)
                    Assert.InRange((int)(PictureTimes[i] - PictureTimes[0]) - (Pictures[i].At - Pictures[0].At) * 9 / 1000, -1, 1);
            }

            /// <summary>Pictures that were sent this long before the end and never came out.</summary>
            public int Missed(long before = 200 * Ms)
            {
                var shown = Out.Select(o => o.Index).ToHashSet();
                return Enumerable.Range(0, Pictures.Count).Count(i => Pictures[i].At < Now - before && !shown.Contains(i));
            }

            /// <summary>Milliseconds from the encoder to the decoder, at this share of the pictures.</summary>
            public double Took(double share)
            {
                var all = Out.Select(o => (o.At - Pictures[o.Index].At) / (double)Ms).Order().ToList();
                return all[Math.Min(all.Count - 1, (int)(share * all.Count))];
            }
        }

        /// <summary>An encoded picture: a key picture with its parameter sets, or one slice. The number of the picture is in it.</summary>
        private static byte[] Encoded(int index, bool key, int size, Random random)
        {
            var b = new byte[size];
            random.NextBytes(b);
            for (int i = 0; i < b.Length; i++) b[i] |= 1;              // no start code inside, and no zero at the end
            int at = 0;
            void Unit(byte header, int length)
            {
                b.AsSpan(at, 3).Clear();
                b[at + 3] = 1;
                b[at + 4] = header;
                for (int i = 0; i < 4 && length > 9; i++) b[at + 5 + i] = (byte)(0x80 | index >> 7 * i & 0x7F);
                at += length;
            }
            if (key)
            {
                Unit(0x67, 30);
                Unit(0x68, 10);
            }
            // Now and then a picture in several slices.
            int slices = random.Next(4) == 0 ? 4 : 1, rest = size - at;
            for (int i = 0; i < slices; i++) Unit(key ? (byte)0x65 : (byte)0x41, i < slices - 1 ? rest / slices : size - at);
            return b;
        }

        private static int IndexOf(ReadOnlySpan<byte> picture)
        {
            int index = 0;
            for (int i = 0; i < 4; i++) index |= (picture[5 + i] & 0x7F) << 7 * i;
            return index;
        }

        private static IEnumerable<Net> Runs(double seconds, Func<int, Net> net) => Enumerable.Range(1, 3).Select(seed => net(seed).Run(seconds));

        // ─────────────────────────────────────────────
        //  Pictures
        // ─────────────────────────────────────────────

        [Fact]
        public void AGoodNetwork_BringsEveryPictureAtOnce()
        {
            foreach (var net in Runs(5, seed => new Net(seed)))
            {
                Assert.Equal(0, net.Missed());
                Assert.InRange(net.Out.Count, 298, 301);
                Assert.Equal((0, 0), (net.Requests, net.KeyFramesWanted));
                var n = net.Receiver.Numbers;
                Assert.Equal((net.Out.Count, 0L, 0L, 0L), ((int)n.Pictures, n.Lost, n.Repaired, n.KeyFramesAsked));
                Assert.InRange(n.RoundTrip, 19 * Ms, 22 * Ms);
                Assert.InRange(net.Took(1), 10, 12);                   // half the trip, and what the bytes take
            }
        }

        [Theory]
        [InlineData(0.01, 0.0, 0)]
        [InlineData(0.01, 0.02, 3)]
        [InlineData(0.05, 0.05, 1)]
        [InlineData(0.2, 0.1, 2)]
        [InlineData(0.0, 0.3, 1)]
        public void LossAndDisorder_CostNoPicture(double loss, double twice, int jitter)
        {
            foreach (bool bare in new[] { false, true })
                foreach (var net in Runs(6, seed => new Net(seed) { Loss = loss, Twice = twice, Jitter = jitter * Ms, Bare = bare }))
                {
                    Assert.Equal(0, net.Missed(250 * Ms));
                    Assert.Equal(0, net.KeyFramesWanted);
                    // What the receiver counts is what the network lost, but for the packets on their way.
                    if (loss == 0) Assert.InRange(net.Receiver.Numbers.Lost, -5, 5);
                    else Assert.InRange(net.Receiver.Numbers.Lost, 0.8 * loss * net.VideoPackets, 1.2 * loss * net.VideoPackets);
                }
        }

        /// <summary>The way stands still for less than a quarter of a second. What was lost comes again, and no key frame is needed.</summary>
        [Fact]
        public void AShortGap_IsFilled()
        {
            foreach (var net in Runs(4, seed => { var n = new Net(seed); n.Drops = (at, _) => at - n.Start - 2 * Second is >= 0 and < 100 * Ms; return n; }))
            {
                Assert.Equal((0, 0), (net.Missed(), net.KeyFramesWanted));
                Assert.InRange(net.Receiver.Numbers.Repaired, 150, 400);
                Assert.InRange(net.Took(1), 100, 160);
            }
        }

        /// <summary>Around the world a repair takes longer than a quarter of a second. It is waited for, and a second one too.</summary>
        [Theory]
        [InlineData(260)]
        [InlineData(400)]
        public void OnALongWay_ALostPacketIsWaitedFor(int trip)
        {
            foreach (var net in Runs(12, seed => new Net(seed) { Trip = trip * Ms, Loss = 0.001 }))
            {
                Assert.Equal((0, 0), (net.Missed(3 * trip * Ms), net.KeyFramesWanted));
                Assert.InRange(net.Receiver.Numbers.Repaired, 5, int.MaxValue);
            }
        }

        /// <summary>On a far way that loses much, the sender sends each packet a second time, 30 ms after the first and unasked. The copies take
        /// the place of the repairs, so no picture waits for a round trip unless both got lost. They say nothing about how long an answer
        /// takes, and a copy of a packet that came counts as nothing.</summary>
        [Fact]
        public void ACopyThatNobodyAskedFor_IsNoAnswer()
        {
            foreach (var net in Runs(12, seed => new Net(seed) { Trip = 300 * Ms, Loss = 0.03, OnceMore = 30 * Ms, Size = (_, key) => key ? 15_000 : 4_000 }))
            {
                var numbers = net.Receiver.Numbers;
                Assert.Equal((0, 0), (net.Missed(900 * Ms), net.KeyFramesWanted));
                Assert.InRange(numbers.RoundTrip / (double)Ms, 295, 310);
                Assert.InRange(net.LostOfThePicture, 50, 200);
                Assert.InRange(numbers.Lost - net.LostOfThePicture, -3, 3);
                Assert.InRange(numbers.Lost - numbers.Repaired, 0, 3);
                // One packet in a thousand is lost twice. It is asked for, and some twenty pictures wait for it.
                Assert.InRange(net.Took(0.75), 149, 185);
            }
        }

        /// <summary>The copy of the last packet of a picture comes before any later packet, or before the one it was made from. It is
        /// one lost packet that was repaired, and the other copies are nothing.</summary>
        [Fact]
        public void ACopyThatComesFirst_IsARepair()
        {
            var (receiver, pictures, said) = Alone();
            void Packet(ushort n, bool marker, byte[] payload) => receiver.OnPacket(Rtp(s_terms.Video, n, 1, marker, payload), Second);
            void Copy(ushort n, bool marker, byte[] payload) => receiver.OnPacket(Rtp(s_terms.Repair, (ushort)(500 + n), 1, marker, [(byte)(n >> 8), (byte)n, .. payload], type: 97), Second);
            Packet(1, false, s_sps);
            Packet(2, false, s_pps);
            Copy(1, false, s_sps);
            Copy(2, false, s_pps);
            Assert.Equal((0, 0), (receiver.Numbers.Lost, receiver.Numbers.Repaired));
            Copy(3, true, s_slice);
            Assert.Single(pictures);
            Assert.Equal((1, 1), (receiver.Numbers.Lost, receiver.Numbers.Repaired));
            Copy(5, true, [0x61, 7]);                                  // and 4 is missing as well
            Assert.Equal((3, 1 + 1), (receiver.Numbers.Lost, receiver.Numbers.Repaired));
            Copy(4, true, [0x61, 6]);
            Copy(4, true, [0x61, 6]);
            Assert.Equal((3, 3), (receiver.Numbers.Lost, receiver.Numbers.Repaired));
            Assert.Equal(3, pictures.Count);
            Assert.Equal(-1, receiver.Numbers.RoundTrip);
        }

        /// <summary>It stands still for longer. The picture goes on with a new key frame, one trip and one picture after the way is back.</summary>
        [Theory]
        [InlineData(400)]
        [InlineData(1000)]
        [InlineData(2500)]
        public void ALongGap_EndsWithAKeyFrame(int gap)
        {
            foreach (var net in Runs(6, seed => { var n = new Net(seed); n.Drops = (at, _) => at - n.Start - 2 * Second is >= 0 && at - n.Start - 2 * Second < gap * Ms; return n; }))
            {
                var after = net.Out.First(o => o.At > net.Start + (2000 + gap) * Ms);
                Assert.True(after.Key);
                Assert.InRange((after.At - net.Start) / Ms - 2000 - gap, 0, 75);
                Assert.Equal(1, net.KeyFramesWanted);
                Assert.InRange(net.Missed(), gap * 60 / 1000, gap * 60 / 1000 + 5);
                Assert.Equal(net.Out.Count - 1 - net.Out.IndexOf(after), net.Out[^1].Index - after.Index);
            }
        }

        /// <summary>A packet that is lost each time it is sent holds the picture for a quarter of a second, and no longer.</summary>
        [Fact]
        public void APacketThatNeverComes_CostsAKeyFrame()
        {
            foreach (var net in Runs(4, seed =>
            {
                var n = new Net(seed);
                int bad = -1;
                n.Drops = (at, p) =>
                {
                    if (p[0] >> 6 != 2 || (p[1] & 0x7F) is not (96 or 97)) return false;
                    int number = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan((p[1] & 0x7F) == 96 ? 2 : 20));
                    if (bad < 0 && at > n.Start + 2 * Second && (p[1] & 0x80) == 0) bad = number;
                    return number == bad;
                };
                return n;
            }))
            {
                Assert.Equal(1, net.KeyFramesWanted);
                var after = net.Out.First(o => o.At > net.Start + 2 * Second && o.Key);
                Assert.InRange((after.At - net.Start) / Ms, 2250, 2320);
                // Asked for each round trip and a little more, not each time a packet came.
                Assert.InRange(net.Requests, 7, 16);
                Assert.Equal(net.Out[^1].Index - after.Index, net.Out.Count - 1 - net.Out.IndexOf(after));
            }
        }

        /// <summary>A new size begins with a key picture, larger than those before. It does not wait for an old one that has a hole.</summary>
        [Fact]
        public void ANewSize_GoesOnWithoutWaitingForWhatIsMissing()
        {
            foreach (var net in Runs(4, seed =>
            {
                var n = new Net(seed) { StartsAnew = i => i == 120, Size = (i, key) => i < 120 ? (key ? 40_000 : 9_000) : key ? 400_000 : 90_000 };
                int bad = -1;
                n.Drops = (at, p) =>
                {
                    if (p[0] >> 6 != 2 || (p[1] & 0x7F) is not (96 or 97)) return false;
                    int number = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan((p[1] & 0x7F) == 96 ? 2 : 20));
                    if (bad < 0 && n.Pictures.Count == 119) bad = number;            // the picture two before the new size
                    return number == bad;
                };
                return n;
            }))
            {
                Assert.Equal(0, net.KeyFramesWanted);
                var fresh = net.Out.Single(o => o.Index == 120);
                Assert.True(fresh.Key);
                Assert.InRange((fresh.At - net.Pictures[120].At) / Ms, 10, 16);
                Assert.Equal(118, net.Out[net.Out.IndexOf(fresh) - 1].Index + 1);
                Assert.Equal(2, net.Missed());
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(5)]
        [InlineData(16)]
        public void ALostStart_IsAskedFor(int lost)
        {
            foreach (var net in Runs(1, seed => { var n = new Net(seed); int left = lost; n.Drops = (_, p) => (p[1] & 0x7F) == 96 && left-- > 0; return n; }))
            {
                Assert.Equal((0, 0), (net.Missed(), net.KeyFramesWanted));
                Assert.InRange(net.Out[0].At - net.Start, 30 * Ms, 40 * Ms);
            }
        }

        /// <summary>More than sixteen packets of the first picture are gone, or all of them. The watching side cannot know how many, so it asks for a new one.</summary>
        [Theory]
        [InlineData(17)]
        [InlineData(1000)]
        public void ALostFirstPicture_IsAskedForAnew(int lost)
        {
            foreach (var net in Runs(3, seed => { var n = new Net(seed); int left = lost; n.Drops = (_, p) => (p[1] & 0x7F) == 96 && left-- > 0; return n; }))
            {
                Assert.True(net.Out[0].Key);
                Assert.Equal(1, net.KeyFramesWanted);
                Assert.InRange((net.Out[0].At - net.Start) / Ms, 300, lost < 100 ? 360 : 800);
            }
        }

        /// <summary>On a screen that stands still after a change, no later packet shows that the end of the last picture is missing.</summary>
        [Fact]
        public void TheLostEndOfTheLastPicture_IsAskedFor()
        {
            for (int kept = 28; kept < 35; kept++)
                for (int seed = 1; seed <= 2; seed++)
                {
                    var net = new Net(seed) { Still = i => i > 300 };
                    int packets = 0;
                    net.Drops = (_, p) => (p[1] & 0x7F) == 96 && net.Pictures.Count == 301 && ++packets > kept;
                    net.Run(6);
                    Assert.Equal((0, 0), (net.Missed(), net.KeyFramesWanted));
                    Assert.Equal(300, net.Out[^1].Index);
                    // Half a trip, a wait of 5 to 10 ms, and a trip for each three packets.
                    int turns = (packets - kept - 1) / 3;
                    Assert.InRange((net.Out[^1].At - net.Pictures[300].At) / Ms, 35, 42 + turns * 32);
                }
        }

        /// <summary>Nothing comes any more, in the middle of a picture. The requests stop, and key frames are asked for every 300 ms.</summary>
        [Fact]
        public void ADeadWay_IsNotFlooded()
        {
            var net = new Net(1);
            int count = 0;
            net.Drops = (at, p) => (p[1] & 0x7F) is 96 or 97 && at >= net.Start + Second && ++count % 40 != 0;
            net.Run(5);
            Assert.InRange(net.SaidAt.Sum(s => s.Compound.Length) / 5, 1000, 40_000);          // bytes a second
            var dead = new Net(1);
            int left = 1000;
            dead.Drops = (_, p) => p[0] >> 6 == 2 && (p[1] & 0x7F) is 96 or 97 && left-- <= 0;
            dead.Run(5);
            Assert.InRange(dead.Receiver.Numbers.KeyFramesAsked, 13, 17);
            Assert.InRange(dead.Requests, 0, 20);
        }

        /// <summary>The encoder lost its place, so the picture stops until a key frame, which is asked for at once.</summary>
        [Fact]
        public void ADecoderThatStartsAnew_GetsAKeyFrame()
        {
            foreach (var net in Runs(3, seed =>
            {
                var n = new Net(seed);
                n.At(n.Start + Second, () => { n.Receiver.NeedKeyFrame(n.Now); n.Receiver.NeedKeyFrame(n.Now); });
                return n;
            }))
            {
                Assert.Equal(1, net.KeyFramesWanted);
                var next = net.Out.First(o => o.At > net.Start + Second);
                Assert.True(next.Key);
                Assert.InRange((next.At - net.Start) / Ms, 1020, 1050);
            }
        }

        [Fact]
        public void APictureThatIsTooLarge_IsLeftOut()
        {
            foreach (int size in new[] { 17_000_000, 20_000_000 })
            {
                var net = new Net(1) { Size = (i, key) => i == 60 ? size : key ? 150_000 : 40_000, Speed = 1e10, StartsAnew = i => i == 60 };
                net.Run(3);
                Assert.Equal(1, net.KeyFramesWanted);
                Assert.DoesNotContain(net.Out, o => o.Index == 60);
                Assert.InRange(net.Missed(), 1, 25);
                Assert.True(net.Out[^1].Index > 170);
            }
        }

        /// <summary>A key picture in 8K at 400 Mbit/s has 1.7 MB. One of 10 MB is more packets than the receiver begins with.</summary>
        [Fact]
        public void AVeryLargePicture_GoesThrough()
        {
            var net = new Net(1) { Size = (i, key) => i == 60 ? 10_000_000 : key ? 150_000 : 40_000, Speed = 1e10 }.Run(3);
            Assert.Equal((0, 0), (net.Missed(250 * Ms), net.KeyFramesWanted));
            Assert.Contains(net.Out, o => o.Index == 60);
        }

        /// <summary>Both numbers wrap, the picture's and the one that all streams share.</summary>
        [Fact]
        public void NumbersThatWrap_ChangeNothing()
        {
            var net = new Net(3) { Loss = 0.01, Twice = 0.01, Jitter = Ms }.Run(80);
            Assert.True(net.VideoPackets > 2 * 65536);
            Assert.Equal((0, 0), (net.Missed(250 * Ms), net.KeyFramesWanted));
        }

        // ─────────────────────────────────────────────
        //  Reports
        // ─────────────────────────────────────────────

        /// <summary>The rate control lives on these lists: each packet, came or not, and when. One that was overtaken can stand in two of them, and
        /// so can what came behind it, always with the same time.</summary>
        [Fact]
        public void TheLists_NameEveryPacket()
        {
            foreach (var net in Runs(5, seed => new Net(seed) { Loss = 0.02, Jitter = Ms }))
            {
                var lists = net.Said.Where(s => s.Arrivals.Count > 0).Select(s => s.Arrivals).ToList();
                // A list may get lost itself. Within each one the numbers go up by one.
                foreach (var list in lists)
                    for (int i = 1; i < list.Count; i++) Assert.Equal((ushort)(list[i - 1].Sequence + 1), list[i].Sequence);
                var all = lists.SelectMany(l => l).GroupBy(a => a.Sequence).ToList();
                Assert.InRange(all.Count, 0.9 * net.Numbered, net.Numbered);
                Assert.All(all, packet => Assert.InRange(packet.Where(a => a.Received).Select(a => a.Time).Distinct().Count(), 0, 1));
                Assert.InRange(all.Count(packet => !packet.Last().Received) / (double)all.Count, 0.01, 0.04);
                Assert.All(lists, l => Assert.InRange(l.Count, 1, 400));
                Assert.InRange(net.SaidAt.Max(s => s.Compound.Length), 100, LinkCarrier.MaxPacket);
                // The times are the receiver's own, in steps of 250 microseconds.
                long first = lists[0].First(a => a.Received).Time, last = lists[^1].Last(a => a.Received).Time;
                Assert.InRange((last - first) / 4000.0, 4.8, 5);
            }
        }

        /// <summary>On a poor connection the lists come less often, so that they take a twentieth of it, and never less than four times a
        /// second.</summary>
        [Theory]
        [InlineData(4000, 16, 21)]                                      // 980 kbit/s
        [InlineData(1000, 9, 11)]                                       // 245 kbit/s
        [InlineData(500, 4.5, 6)]                                       // 125 kbit/s
        [InlineData(50, 3.5, 4.1)]                                      // 17 kbit/s
        public void AtALowBitrate_TheListsComeLessOften(int picture, double least, double most)
        {
            var net = new Net(1) { PicturesPerSecond = 30, Size = (_, _) => picture }.Run(11);
            var lists = Enumerable.Range(0, net.Said.Count).Where(i => net.Said[i].Arrivals.Count > 0 && net.SaidAt[i].At > net.Start + Second).ToList();
            Assert.InRange(lists.Count / 10.0, least, most);
            for (int i = 1; i < lists.Count; i++) Assert.InRange(net.SaidAt[lists[i]].At - net.SaidAt[lists[i - 1]].At, 50 * Ms, 260 * Ms);
            var all = net.Said.SelectMany(s => s.Arrivals).ToList();
            Assert.Equal(all.Count, all.Select(a => a.Sequence).Distinct().Count());
            Assert.InRange(all.Count, net.Numbered - 30, net.Numbered);
        }

        [Fact]
        public void AStillScreen_StillGetsReports()
        {
            var net = new Net(1) { Still = i => i > 60 }.Run(11);
            var after = Enumerable.Range(0, net.Said.Count).Where(i => net.SaidAt[i].At > net.Start + Second + 100 * Ms).ToList();
            Assert.InRange(after.Count, 38, 41);                       // every 250 ms
            Assert.All(after, i => Assert.Empty(net.Said[i].Arrivals));
            Assert.All(after, i => Assert.Single(net.Said[i].Clocks));
            Assert.All(after, i => Assert.Equal(52, net.SaidAt[i].Compound.Length));
            // The sender learns the round trip from them, which it needs to tell a second request from the first.
            Assert.All(after, i => Assert.InRange(net.Said[i].RoundTrips.Single(), 19 * Ms, 22 * Ms));
            Assert.All(after, i => Assert.Equal((net.Plan.VideoSsrc, 0), ReportOf(net.SaidAt[i].Compound)));
            Assert.Equal(0, net.Receiver.Numbers.KeyFramesAsked);
        }

        /// <summary>The one report of a compound packet: the stream it is about, and the lost share in 256ths (RFC 3550 6.4.1).</summary>
        private static (uint Ssrc, int Lost) ReportOf(byte[] compound)
        {
            Assert.Equal(0x81, compound[0]);
            return (BinaryPrimitives.ReadUInt32BigEndian(compound.AsSpan(8)), compound[12]);
        }

        [Fact]
        public void TheReport_SaysHowMuchWasLost()
        {
            var net = new Net(2) { Loss = 0.1 }.Run(10);
            var reports = net.SaidAt.Where(s => (s.Compound[0] & 31) == 1).Select(s => ReportOf(s.Compound)).ToList();
            Assert.All(reports, r => Assert.Equal(net.Plan.VideoSsrc, r.Ssrc));
            var shares = reports.Select(r => r.Lost / 256.0).ToList();
            Assert.InRange(shares.Average(), 0.07, 0.13);
            Assert.All(shares, s => Assert.InRange(s, 0, 0.6));
        }

        /// <summary>The header extension with the number that all streams share.</summary>
        private static byte[] Numbered(int shared) => [0xBE, 0xDE, 0, 1, 0x11, (byte)(shared >> 8), (byte)shared, 0];

        private static PacketArrival Came(int shared, long at) => new((ushort)shared, true, (uint)(at / 2500));

        private static PacketArrival Missing(int shared) => new((ushort)shared, false, 0);

        /// <summary>The lists that go out at that time.</summary>
        private static List<List<PacketArrival>> Lists(StreamReceiver receiver, List<byte[]> said, long at)
        {
            said.Clear();
            receiver.Tick(at);
            return said.Select(s => RtcpReader.Read(s, 0).Arrivals.Select(a => a.Received ? a : Missing(a.Sequence)).ToList()).Where(a => a.Count > 0).ToList();
        }

        /// <summary>A packet of sound can go twice, 20 ms apart and with the same number. The list says when the first one came.</summary>
        [Fact]
        public void TheSecondCopyOfAPacket_IsNotWhenItCame()
        {
            var (receiver, _, said) = Alone();
            byte[] packet = Rtp(s_terms.Audio, 7, 480, false, [TenMs, 1, 2], extension: Numbered(10), type: 98);
            receiver.OnPacket(packet, Second);
            receiver.OnPacket(packet, Second + 20 * Ms);
            Assert.Equal([Came(10, Second)], Assert.Single(Lists(receiver, said, Second + 50 * Ms)));
        }

        /// <summary>A packet comes just after the list that named it missing. The next list says when it came, and once more what came behind it, as a
        /// browser's does (libwebrtc modules/remote_bitrate_estimator/transport_sequence_number_feedback_generator.cc). No list goes back for one that
        /// comes still later, since its sender has made up for it by then.</summary>
        [Fact]
        public void APacketThatWasOvertaken_IsInTheNextList()
        {
            var (receiver, _, said) = Alone();
            void Comes(int number, long at) => receiver.OnPacket(Rtp(s_terms.Video, (ushort)number, 1, true, s_slice, extension: Numbered(number)), at);
            foreach (int number in new[] { 1, 3, 4, 7 }) Comes(number, Second + number * Ms);
            Assert.Equal(new[] { true, false, true, true, false, false, true }, Assert.Single(Lists(receiver, said, Second + 10 * Ms)).Select(a => a.Received));
            Comes(5, Second + 11 * Ms);
            Comes(8, Second + 12 * Ms);
            Assert.Equal([Came(5, Second + 11 * Ms), Missing(6), Came(7, Second + 7 * Ms), Came(8, Second + 12 * Ms)], Assert.Single(Lists(receiver, said, Second + 300 * Ms)));
            foreach (int number in new[] { 2, 6, 9 }) Comes(number, Second + 301 * Ms);
            Assert.Equal([Came(9, Second + 301 * Ms)], Assert.Single(Lists(receiver, said, Second + 600 * Ms)));
        }

        /// <summary>A list that goes back has as many packets as any other at most, and the next one goes on behind it.</summary>
        [Fact]
        public void AListThatGoesBack_StaysShort()
        {
            var (receiver, _, said) = Alone();
            void Comes(int number, long at) => receiver.OnPacket(Rtp(s_terms.Video, (ushort)number, 1, true, s_slice, extension: Numbered(number)), at);
            for (int number = 1; number <= 1000; number++) if (number != 2) Comes(number, Second + number * Ms / 10);
            Assert.Equal(new[] { 400, 400, 200 }, Lists(receiver, said, Second + 100 * Ms).Select(l => l.Count));
            Comes(2, Second + 101 * Ms);
            var lists = Lists(receiver, said, Second + 400 * Ms);
            Assert.Equal(new[] { 400, 400, 199 }, lists.Select(l => l.Count));
            Assert.Equal(Enumerable.Range(2, 999).Select(n => Came(n, Second + (n == 2 ? 1010 : n) * Ms / 10)), lists.SelectMany(l => l));
            Assert.InRange(said.Max(s => s.Length), 100, LinkCarrier.MaxPacket);
        }

        /// <summary>Before the first packet somebody has to say that this side is there.</summary>
        [Fact]
        public void BeforeTheFirstPicture_ItSpeaksAndAsks()
        {
            var said = new List<(long At, byte[] Packet)>();
            long now = 1000 * Second;
            var receiver = new StreamReceiver(LinkTerms.New(0).Plan(), (p, length) => said.Add((now, p[..length])), now);
            for (; now < 1003 * Second; now += 5 * Ms) receiver.Tick(now);
            Assert.Equal(1000 * Second, said[0].At);
            var keys = said.Where(s => RtcpReader.Read(s.Packet, s.At).KeyFrame).Select(s => (s.At - 1000 * Second) / Ms).ToList();
            Assert.Equal(new long[] { 1000, 2000 }, keys);
            Assert.Equal(12, said.Count - keys.Count);                 // every 250 ms
        }

        // ─────────────────────────────────────────────
        //  Sound
        // ─────────────────────────────────────────────

        [Fact]
        public void Sound_GoesThroughAsItCame()
        {
            var net = new Net(4) { Loss = 0.05 };
            var random = new Random(4);
            var opus = Enumerable.Range(0, 300).Select(i => { var b = new byte[random.Next(3, 400)]; random.NextBytes(b); b[0] &= 0xFC; return b; }).ToList();   // of one frame each
            for (int i = 0; i < opus.Count; i++) { int n = i; net.At(net.Start + 10 * n * Ms, () => net.Sender.SendAudio(opus[n], net.Now)); }
            net.Run(3.2);
            Assert.InRange(net.Sounds.Count, 265, 299);
            Assert.Equal(new[] { net.Sounds[0] }, net.Sounds.Where(s => s.IsFirst));
            ushort first = net.Sounds[0].Sequence;
            int from = opus.FindIndex(o => o.SequenceEqual(net.Sounds[0].Opus));
            foreach (var sound in net.Sounds)
            {
                int n = (ushort)(sound.Sequence - first);
                Assert.Equal(opus[from + n], sound.Opus);
            }
            Assert.Equal(Enumerable.Range(0, opus.Count).Select(i => 480 * i), net.SoundTimes.Select(t => (int)(t - net.SoundTimes[0])));
            Assert.Equal(0, net.Missed());
        }

        /// <summary>The first byte of 10 ms in stereo: CELT over the whole band (RFC 6716 3.1). Its two low bits say how many frames follow.</summary>
        private const byte TenMs = 30 << 3 | 4;

        /// <summary>Several frames in one Opus packet, in each of the forms of RFC 6716 3.2.</summary>
        private static byte[] Together(string form, params byte[][] frames)
        {
            static byte[] Length(byte[] f) => f.Length < 252 ? [(byte)f.Length] : [(byte)(252 + (f.Length & 3)), (byte)((f.Length - 252 - (f.Length & 3)) >> 2)];
            byte[] all = frames.SelectMany(f => f).ToArray();
            return form switch
            {
                "one" => [TenMs, .. all],
                "two alike" => [TenMs | 1, .. all],
                "two" => [TenMs | 2, .. Length(frames[0]), .. all],
                "alike" => [TenMs | 3, (byte)frames.Length, .. all],
                "padded" => [TenMs | 3, (byte)(0x40 | frames.Length), 3, .. all, 0, 0, 0],
                _ => [TenMs | 3, (byte)(0x80 | frames.Length), .. frames.SkipLast(1).SelectMany(Length), .. all],
            };
        }

        private static (StreamReceiver, List<LinkSound>) Listening()
        {
            var sounds = new List<LinkSound>();
            return (new StreamReceiver(s_terms.Plan(), (_, _) => { }, 0) { SoundReady = sounds.Add }, sounds);
        }

        private static byte[] SoundOf(ushort packet, int frame, byte[] opus) => Rtp(s_terms.Audio, packet, unchecked(4_294_960_000u + 480 * (uint)frame), false, opus, type: 98);

        /// <summary>Each frame comes out as a packet of its own that a decoder takes.</summary>
        [Theory]
        [InlineData("one", 70)]
        [InlineData("two alike", 70, 70)]
        [InlineData("two", 251, 70)]
        [InlineData("two", 252, 3)]
        [InlineData("two", 503, 300)]
        [InlineData("alike", 50, 50, 50, 50)]
        [InlineData("padded", 50, 50, 50, 50)]
        [InlineData("several", 255, 0, 256, 1)]
        [InlineData("several", 9, 8, 7, 6, 5, 4, 3, 2, 1, 2, 3, 4)]
        public void SeveralFramesOfSound_ComeOneByOne(string form, params int[] lengths)
        {
            var random = new Random(5);
            byte[][] frames = lengths.Select(n => { var b = new byte[n]; random.NextBytes(b); return b; }).ToArray();
            var (receiver, sounds) = Listening();
            receiver.OnPacket(SoundOf(65_534, 0, Together(form, frames)), Second);
            receiver.OnPacket(SoundOf(65_535, frames.Length, Together("one", frames[0])), Second);
            Assert.Equal(frames.Append(frames[0]).Select(f => Convert.ToHexString([TenMs, .. f])), sounds.Select(s => Convert.ToHexString(s.Opus)));
            Assert.Equal(Enumerable.Range(0, frames.Length + 1).Select(i => unchecked((ushort)(65_534 + i))), sounds.Select(s => s.Sequence));
            Assert.Equal(new[] { 0 }, sounds.Select((s, i) => (s, i)).Where(s => s.s.IsFirst).Select(s => s.i));
        }

        /// <summary>A packet of 5.1 or 7.1 sound comes out whole and with its channels, whatever its first byte says, which is about its first
        /// stream. The numbers go on where the kind of sound changes, and where packets are lost there.</summary>
        [Fact]
        public void SurroundSound_ComesWhole()
        {
            byte[] one = Together("one", [5]), several = Together("several", [1], [2, 3]);
            var (receiver, sounds) = Listening();
            ushort number = 65_532;
            int frame = 0;
            foreach (var (type, opus, comes) in new[] { (98, one, true), (101, several, true), (102, several, true), (98, several, true), (101, one, false), (102, several, true), (102, one, true) })
            {
                if (comes) receiver.OnPacket(Rtp(s_terms.Audio, number, unchecked(4_294_960_000u + 480 * (uint)frame), false, opus, type: type), Second);
                number++;
                frame += type == 98 && opus == several ? 2 : 1;
            }
            string whole = Convert.ToHexString(several), single = Convert.ToHexString(one);
            Assert.Equal([(65_532, 2, single), (65_533, 6, whole), (65_534, 8, whole), (65_535, 2, Convert.ToHexString([TenMs, 1])), (0, 2, Convert.ToHexString([TenMs, 2, 3])),
                (2, 8, whole), (3, 8, single)], sounds.Select(s => ((int)s.Sequence, s.Channels, Convert.ToHexString(s.Opus))));
        }

        /// <summary>A stream changes between single frames and four in one packet, and its network loses packets, overtakes some and brings some
        /// twice. Every frame that comes has its own number, as far behind the first one's as the frame is.</summary>
        [Fact]
        public void FramesOfSound_KeepTheirNumbers()
        {
            for (int seed = 1; seed <= 20; seed++)
            {
                var random = new Random(seed);
                var (receiver, sounds) = Listening();
                var packets = new List<(double At, byte[] Packet)>();
                int frame = 0, together = 1;
                ushort number = 65_000;
                for (int i = 0; i < 1500; i++, number++)
                {
                    if (i % 100 == 99) together = random.Next(3) switch { 0 => 1, 1 => 2, _ => 4 };
                    byte[][] frames = Enumerable.Range(frame, together).Select(n => { byte[] b = [0, 0, 0, 0, .. new byte[random.Next(60)]]; BinaryPrimitives.WriteInt32BigEndian(b, n); return b; }).ToArray();
                    byte[] packet = SoundOf(number, frame, Together(together == 1 ? "one" : "several", frames));
                    for (int copies = random.Next(20) == 0 ? 2 : 1; copies > 0; copies--)
                        if (i == 0 || random.Next(8) != 0) packets.Add((i + (i > 0 && random.Next(10) == 0 ? 3 * random.NextDouble() : 0), packet));
                    frame += together;
                }
                foreach (var (_, packet) in packets.OrderBy(p => p.At)) receiver.OnPacket(packet, Second);
                Assert.InRange(sounds.Select(s => s.Sequence).Distinct().Count(), 0.8 * frame, 0.95 * frame);
                int wrong = sounds.Count(s => unchecked((ushort)(65_000 + BinaryPrimitives.ReadInt32BigEndian(s.Opus.AsSpan(1)))) != s.Sequence);
                Assert.Equal(0, wrong);
            }
        }

        /// <summary>The sender sets its sound's time by its clock now and then, forward or back, and it is silent for a while. No sound is
        /// missing there, so no number is.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(4)]
        public void AJumpOfTheTime_LeavesNoNumberOut(int together)
        {
            var random = new Random(6);
            var (receiver, sounds) = Listening();
            int time = 0, frame = 0;
            var expected = new List<ushort>();
            for (int i = 0; i < 1000; i++, frame += together, time += 480 * together)
            {
                if (random.Next(10) == 0) time += random.Next(3) switch { 0 => 1000, 1 => -1000, _ => 480 * 500 };
                byte[][] frames = Enumerable.Range(frame, together).Select(n => new[] { (byte)n, (byte)(n >> 8) }).ToArray();
                if (i > 0 && random.Next(10) == 0) continue;
                receiver.OnPacket(Rtp(s_terms.Audio, (ushort)i, (uint)time, false, Together(together == 1 ? "one" : "several", frames), type: 98), Second);
                expected.AddRange(frames.Select(f => (ushort)(f[0] | f[1] << 8)));
            }
            Assert.Equal(expected, sounds.Select(s => s.Sequence));
            Assert.Equal(expected, sounds.Select(s => (ushort)(s.Opus[1] | s.Opus[2] << 8)));
        }

        /// <summary>A packet that does not fit together is none, and the next one is heard.</summary>
        [Fact]
        public void SoundThatDoesNotFitTogether_IsLeftOut()
        {
            byte[][] bad =
            [
                [TenMs | 1, 1, 2, 3], [TenMs | 2], [TenMs | 2, 9, 1], [TenMs | 2, 252], [TenMs | 3], [TenMs | 3, 0], [TenMs | 3, 13, .. new byte[26]],
                [TenMs | 3, 4, 1, 2, 3], [TenMs | 3, 0x84, 1, 1], [TenMs | 3, 0x84, 1, 1, 9, 1, 1, 1, 1], [TenMs | 3, 0x44, 200, 1, 2, 3, 4],
            ];
            var (receiver, sounds) = Listening();
            foreach (byte[] packet in bad) receiver.OnPacket(SoundOf(7, 0, packet), Second);
            Assert.Empty(sounds);
            receiver.OnPacket(SoundOf(8, 0, Together("several", [1], [2, 3])), Second);
            foreach (byte[] packet in bad) receiver.OnPacket(SoundOf(9, 2, packet), Second);
            receiver.OnPacket(SoundOf(10, 4, Together("one", [4])), Second);
            Assert.Equal([(8, true), (9, false), (12, false)], sounds.Select(s => ((int)s.Sequence, s.IsFirst)));
            var random = new Random(7);
            for (int i = 0; i < 20_000; i++)
            {
                var any = new byte[random.Next(1, 40)];
                random.NextBytes(any);
                receiver.OnPacket(SoundOf((ushort)random.Next(65536), random.Next(1000), any), Second);
            }
        }

        // ─────────────────────────────────────────────
        //  Bytes that make no sense
        // ─────────────────────────────────────────────

        /// <summary>One RTP packet, with what the shared sender never uses.</summary>
        private static byte[] Rtp(uint ssrc, ushort sequence, uint timestamp, bool marker, byte[] payload, int sources = 0, byte[] extension = null, int padding = 0, int type = 96)
        {
            var b = new List<byte> { (byte)(0x80 | (padding > 0 ? 0x20 : 0) | (extension != null ? 0x10 : 0) | sources), (byte)(type | (marker ? 0x80 : 0)) };
            void Add(uint value, int bytes) { for (int i = bytes - 1; i >= 0; i--) b.Add((byte)(value >> 8 * i)); }
            Add(sequence, 2);
            Add(timestamp, 4);
            Add(ssrc, 4);
            for (int i = 0; i < sources; i++) Add(0xFFFFFFFF, 4);
            if (extension != null) b.AddRange(extension);
            b.AddRange(payload);
            for (int i = 1; i <= padding; i++) b.Add((byte)(i == padding ? padding : 0));
            return b.ToArray();
        }

        private static readonly LinkTerms s_terms = LinkTerms.New(0);

        private static (StreamReceiver, List<byte[]>, List<byte[]>) Alone()
        {
            List<byte[]> pictures = new(), said = new();
            var receiver = new StreamReceiver(s_terms.Plan(), (p, length) => said.Add(p[..length]), 0)
            {
                PictureReady = p => { using (p) pictures.Add(p.Data.ToArray()); },
            };
            return (receiver, pictures, said);
        }

        private static readonly byte[] s_sps = [0x67, 1, 2, 3], s_pps = [0x68, 4], s_slice = [0x65, 9, 9, 9, 9];

        /// <summary>The receiver asks for the time so often, and each answer takes this long. At the end it knows the round trip well.</summary>
        private static void LearnTheTrip(StreamReceiver receiver, List<byte[]> said, long trip, long until, int answers = 30)
        {
            var echo = new byte[64];
            for (int i = answers; i > 0; i--)
            {
                long at = until - i * Second / 4;
                said.Clear();
                receiver.Tick(at);
                var (from, clock) = said.SelectMany(s => RtcpReader.Read(s, at).Clocks).Last();
                receiver.OnPacket(echo.AsSpan(0, RtcpWriter.ClockEcho(echo, s_terms.Video, from, clock)), at + trip);
            }
            said.Clear();
        }

        /// <summary>Ticks every 5 ms in between, and what was asked for from one time to the other: the number of a packet, or -1 for a key picture.</summary>
        private static List<(long Ms, int What)> Asked(StreamReceiver receiver, List<byte[]> said, long from, long to)
        {
            var asked = new List<(long, int)>();
            for (long ms = from; ms < to; ms += 5)
            {
                receiver.Tick(20 * Second + ms * Ms);
                foreach (var feedback in said.Select(s => RtcpReader.Read(s, 0)))
                {
                    asked.AddRange(feedback.Lost.Select(l => (ms, (int)l.Sequence)));
                    if (feedback.KeyFrame) asked.Add((ms, -1));
                }
                said.Clear();
            }
            return asked;
        }

        /// <summary>Nobody knows yet how long the way is. A missing packet is asked for less and less often, for two seconds, and nothing is asked
        /// for that may only be on its way.</summary>
        [Fact]
        public void BeforeTheRoundTripIsKnown_ItAsksLessAndLessOften()
        {
            var (receiver, _, said) = Alone();
            receiver.OnPacket(Rtp(s_terms.Video, 1, 1, false, s_sps), 20 * Second);
            receiver.OnPacket(Rtp(s_terms.Video, 3, 1, false, s_slice), 20 * Second);
            var asked = Asked(receiver, said, 0, 2200);
            Assert.Equal([(0, 2), (50, 2), (100, 2), (200, 2), (400, 2), (800, 2), (1600, 2), (2005, -1)], asked);
        }

        /// <summary>The packets of a picture come this far apart. What is on its way is not asked for, and the end that never comes is, as soon as
        /// three packets could have come.</summary>
        [Theory]
        [InlineData(1, 5)]
        [InlineData(5, 15)]
        [InlineData(40, 120)]
        [InlineData(65, 195)]
        public void TheEndOfAPicture_IsAskedForAtThePaceOfTheLine(int apart, int asksAfter)
        {
            var (receiver, _, said) = Alone();
            LearnTheTrip(receiver, said, 300 * Ms, 19 * Second);
            receiver.OnPacket(Rtp(s_terms.Video, 1, 1, false, s_sps), 20 * Second);
            var asked = new List<(long Ms, int What)>();
            long last = 0;
            for (int n = 2; n <= 60; n++)
            {
                asked.AddRange(Asked(receiver, said, last, last + apart));
                last += apart;
                receiver.OnPacket(Rtp(s_terms.Video, (ushort)n, 1, false, [0x41, 1, 2]), 20 * Second + last * Ms);
            }
            Assert.Empty(asked);
            asked = Asked(receiver, said, last, last + 290);
            Assert.Equal([61, 62, 63], asked.Select(a => a.What));
            Assert.All(asked, a => Assert.InRange(a.Ms - last, asksAfter, asksAfter + 5));
        }

        /// <summary>A line that carries 300 kbit/s, and a long way. Each picture comes in pieces 35 ms apart, and no packet is asked for.</summary>
        [Theory]
        [InlineData(800)]
        [InlineData(60)]
        public void OnAThinLine_NothingIsAskedForInVain(int trip)
        {
            foreach (var net in Runs(8, seed => new Net(seed) { Speed = 300_000 / 8, Trip = trip * Ms, PicturesPerSecond = 6, Size = (_, key) => key ? 9000 : 4500 }))
            {
                Assert.Equal((0, 0), (net.Requests, net.KeyFramesWanted));
                Assert.Equal(0, net.Missed(Second));
            }
        }

        [Fact]
        public void EveryFormOfAPacket_IsRead()
        {
            var (receiver, pictures, _) = Alone();
            uint video = s_terms.Video;
            receiver.OnPacket(Rtp(video, 10, 1, false, s_sps, sources: 15), 1);
            receiver.OnPacket(Rtp(video, 11, 1, false, s_pps, padding: 200), 1);
            receiver.OnPacket(Rtp(video, 12, 1, false, [], padding: 1), 1);                              // nothing but padding
            receiver.OnPacket(Rtp(video, 13, 1, true, s_slice, extension: [0x10, 0, 0, 2, 9, 9, 9, 9, 9, 9, 9, 9]), 1);      // extensions of the other form
            Assert.Equal(new byte[] { 0, 0, 0, 1, 0x67, 1, 2, 3, 0, 0, 0, 1, 0x68, 4, 0, 0, 0, 1, 0x65, 9, 9, 9, 9 }, Assert.Single(pictures));

            // The same as one STAP-A, and a slice in three pieces.
            receiver.OnPacket(Rtp(video, 14, 2, false, [0x78, 0, 4, .. s_sps, 0, 2, .. s_pps]), 1);
            receiver.OnPacket(Rtp(video, 15, 2, false, [0x7C, 0x85, 9, 9]), 1);
            receiver.OnPacket(Rtp(video, 16, 2, false, [0x7C, 0x05, 9]), 1);
            receiver.OnPacket(Rtp(video, 17, 2, true, [0x7C, 0x45, 9]), 1);
            Assert.Equal(pictures[0], pictures[1]);

            // A second unit after it in the same picture, and the smallest pieces.
            receiver.OnPacket(Rtp(video, 18, 3, false, [0x5C, 0x81]), 1);
            receiver.OnPacket(Rtp(video, 19, 3, false, [0x5C, 0x41, 7]), 1);
            receiver.OnPacket(Rtp(video, 20, 3, true, [0x41, 8]), 1);
            Assert.Equal(new byte[] { 0, 0, 0, 1, 0x41, 7, 0, 0, 0, 1, 0x41, 8 }, pictures[2]);
        }

        public static TheoryData<string> Nonsense => new()
        {
            "7C05,7C45",                 // the first piece of a unit is not there
            "7C8509,7C8509",             // it begins twice
            "7C8509",                    // it does not end
            "7C8509,6509",               // another unit in the middle
            "78",                        // a STAP-A without units: nothing comes out
            "780000",                    // a unit without a byte
            "78000565",                  // a unit longer than the packet
            "7800",                      // half a length
            "7C",                        // a piece without its second byte
            "79AAAA6501",                // STAP-B, MTAP and FU-B need another mode
            "7AAAAA6501", "7BAAAA6501", "7D85AAAA01", "7E01", "7F01", "6001",
        };

        /// <summary>A picture that does not fit together is left out, and the next key picture is shown.</summary>
        [Theory]
        [MemberData(nameof(Nonsense))]
        public void APictureThatDoesNotFitTogether_IsLeftOut(string packets)
        {
            var (receiver, pictures, said) = Alone();
            ushort n = 65530;
            void Key(uint timestamp)
            {
                receiver.OnPacket(Rtp(s_terms.Video, n++, timestamp, false, s_sps), Second);
                receiver.OnPacket(Rtp(s_terms.Video, n++, timestamp, false, s_pps), Second);
                receiver.OnPacket(Rtp(s_terms.Video, n++, timestamp, true, s_slice), Second);
            }
            Key(1);
            Assert.Single(pictures);
            Assert.Empty(said);
            var parts = packets.Split(',');
            for (int i = 0; i < parts.Length; i++) receiver.OnPacket(Rtp(s_terms.Video, n++, 2, i == parts.Length - 1, Convert.FromHexString(parts[i])), 2 * Second);
            Assert.Single(pictures);
            Assert.True(RtcpReader.Read(Assert.Single(said), 0).KeyFrame);        // a decoder that got half of it would show rubbish
            receiver.OnPacket(Rtp(s_terms.Video, n++, 3, true, [0x41, 1]), 2 * Second);
            Assert.Single(pictures);
            Key(4);
            Assert.Equal(2, pictures.Count);
        }

        // ─────────────────────────────────────────────
        //  HEVC
        // ─────────────────────────────────────────────

        private const int Hevc = 99, HevcRepair = 100;

        /// <summary>Parameter sets and slices with the two-byte header of HEVC: video, sequence, picture, a slice of a key picture, another slice.</summary>
        private static readonly byte[] s_vps = [0x40, 1, 5], s_sps5 = [0x42, 1, 1, 2], s_pps5 = [0x44, 1, 3], s_idr = [0x26, 1, 9, 9, 9], s_trail = [0x02, 1, 8];

        private static byte[] Units(params byte[][] units) => units.SelectMany(u => new byte[] { 0, 0, 0, 1 }.Concat(u)).ToArray();

        private static (StreamReceiver, List<(PictureCodec Codec, bool Key, byte[] Data)>, List<byte[]>) AloneWithCodecs()
        {
            var (receiver, _, said) = Alone();
            List<(PictureCodec, bool, byte[])> pictures = new();
            receiver.PictureReady = p => { using (p) pictures.Add((p.Codec, p.IsKeyFrame, p.Data.ToArray())); };
            return (receiver, pictures, said);
        }

        [Fact]
        public void EveryFormOfAnHevcPacket_IsRead()
        {
            var (receiver, pictures, said) = AloneWithCodecs();
            void Packet(ushort n, bool marker, byte[] payload) => receiver.OnPacket(Rtp(s_terms.Video, n, n, marker, payload, type: Hevc), 1);
            byte[] whole = Units(s_vps, s_sps5, s_pps5, s_idr);
            // Each unit in a packet of its own.
            Packet(10, false, s_vps);
            Packet(11, false, s_sps5);
            Packet(12, false, s_pps5);
            Packet(13, true, s_idr);
            // The parameter sets in one aggregation packet, and the slice in three pieces: kind 49, and the slice's own kind behind it.
            Packet(14, false, [0x60, 1, 0, 3, .. s_vps, 0, 4, .. s_sps5, 0, 3, .. s_pps5]);
            Packet(15, false, [0x62, 1, 0x80 | 19, 9]);
            Packet(16, false, [0x62, 1, 19, 9]);
            Packet(17, true, [0x62, 1, 0x40 | 19, 9]);
            Assert.All(pictures, p => Assert.Equal((PictureCodec.Hevc, true), (p.Codec, p.Key)));
            Assert.Equal([whole, whole], pictures.Select(p => p.Data));

            // The smallest pieces, a second slice behind them, and a header whose layer and time are not the usual ones.
            Packet(18, false, [0x63, 0x0A, 0x80 | 1]);
            Packet(19, false, [0x63, 0x0A, 0x40 | 1, 7]);
            Packet(20, true, s_trail);
            Assert.Equal((PictureCodec.Hevc, false), (pictures[2].Codec, pictures[2].Key));
            Assert.Equal(Units([0x03, 0x0A, 7], s_trail), pictures[2].Data);
            // Nothing but padding in the middle, and a slice of kind 0.
            Packet(21, false, [0x00, 1, 4]);
            receiver.OnPacket(Rtp(s_terms.Video, 22, 22, false, [], padding: 1, type: Hevc), 1);
            Packet(23, true, s_trail);
            Assert.Equal(Units([0x00, 1, 4], s_trail), pictures[3].Data);
            Assert.Empty(said);
        }

        public static TheoryData<string> HevcNonsense => new()
        {
            "620113AA,620153AA",         // the first piece of a unit is not there
            "620193AA,620193AA",         // it begins twice
            "620193AA",                  // it does not end
            "620193AA,2601AA",           // another unit in the middle
            "6001",                      // an aggregation packet without units: nothing comes out
            "60010000",                  // a unit without a byte
            "6001000126",                // a unit with half a header
            "600100052601",              // a unit longer than the packet
            "600100",                    // half a length
            "60", "26",                  // half a header
            "6201",                      // a piece without its third byte
            "6401AAAA", "7E01AAAA",      // kinds this form of the packets does not have
        };

        /// <summary>A picture that does not fit together is left out, and the next key picture is shown.</summary>
        [Theory]
        [MemberData(nameof(HevcNonsense))]
        public void AnHevcPictureThatDoesNotFitTogether_IsLeftOut(string packets)
        {
            var (receiver, pictures, said) = AloneWithCodecs();
            ushort n = 65530;
            void Packet(bool marker, byte[] payload, long now) => receiver.OnPacket(Rtp(s_terms.Video, n++, 1, marker, payload, type: Hevc), now);
            void Key(long now)
            {
                Packet(false, s_vps, now);
                Packet(false, s_sps5, now);
                Packet(false, s_pps5, now);
                Packet(true, s_idr, now);
            }
            Key(Second);
            Assert.Single(pictures);
            Assert.Empty(said);
            var parts = packets.Split(',');
            for (int i = 0; i < parts.Length; i++) Packet(i == parts.Length - 1, Convert.FromHexString(parts[i]), 2 * Second);
            Assert.Single(pictures);
            Assert.True(RtcpReader.Read(Assert.Single(said), 0).KeyFrame);
            Packet(true, s_trail, 2 * Second);
            Assert.Single(pictures);
            Key(2 * Second);
            Assert.Equal(2, pictures.Count);
        }

        /// <summary>The type of a packet says its codec, and a stream goes from one to the other and back at a key picture.</summary>
        [Fact]
        public void TheCodec_ChangesAtAKeyPicture()
        {
            var (receiver, pictures, said) = AloneWithCodecs();
            ushort n = 65533;
            void Packet(int type, bool marker, byte[] payload) => receiver.OnPacket(Rtp(s_terms.Video, n++, 1, marker, payload, type: type), Second);
            Packet(96, false, s_sps); Packet(96, true, s_slice);
            Packet(96, true, [0x41, 1]);
            Packet(Hevc, false, s_vps); Packet(Hevc, true, s_idr);
            Packet(Hevc, true, s_trail);
            Packet(96, false, s_sps); Packet(96, true, s_slice);
            Packet(96, true, [0x41, 2]);
            Assert.Equal([PictureCodec.H264, PictureCodec.H264, PictureCodec.Hevc, PictureCodec.Hevc, PictureCodec.H264, PictureCodec.H264], pictures.Select(p => p.Codec));
            Assert.Equal([true, false, true, false, true, false], pictures.Select(p => p.Key));
            Assert.Equal([Units(s_sps, s_slice), Units([0x41, 1]), Units(s_vps, s_idr), Units(s_trail), Units(s_sps, s_slice), Units([0x41, 2])], pictures.Select(p => p.Data));
            Assert.Empty(said);
        }

        /// <summary>A picture that follows one of the other codec without being a key picture cannot be decoded. Neither can one whose packets
        /// are of both.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheOtherCodecInBetween_NeedsAKeyPicture(bool insideAPicture)
        {
            var (receiver, pictures, said) = AloneWithCodecs();
            ushort n = 1;
            void Packet(int type, bool marker, byte[] payload) => receiver.OnPacket(Rtp(s_terms.Video, n++, 1, marker, payload, type: type), 2 * Second);
            Packet(Hevc, false, s_vps); Packet(Hevc, true, s_idr);
            if (insideAPicture) Packet(Hevc, false, s_trail);
            Packet(96, true, [0x41, 1]);
            Packet(Hevc, true, s_trail);
            Assert.Single(pictures);
            Assert.True(receiver.Numbers.KeyFramesAsked == 0 && said.Count == 0);        // the first request may go out 300 ms after the last one
            receiver.Tick(3 * Second);
            Assert.Contains(said, s => RtcpReader.Read(s, 0).KeyFrame);
            Packet(Hevc, false, s_vps); Packet(Hevc, true, s_idr);
            Assert.Equal([PictureCodec.Hevc, PictureCodec.Hevc], pictures.Select(p => p.Codec));
        }

        /// <summary>A repair of HEVC has a type of its own, and it fills the gap. The first packet of a key picture may be the one that was lost.</summary>
        [Fact]
        public void ALostHevcPacket_ComesAsARepair()
        {
            var (receiver, pictures, said) = AloneWithCodecs();
            void Packet(ushort n, bool marker, byte[] payload) => receiver.OnPacket(Rtp(s_terms.Video, n, 1, marker, payload, type: Hevc), Second);
            void Repair(ushort lost, bool marker, byte[] payload)
                => receiver.OnPacket(Rtp(s_terms.Repair, (ushort)(500 + lost), 1, marker, [(byte)(lost >> 8), (byte)lost, .. payload], type: HevcRepair), Second);
            Packet(2, true, s_idr);
            Assert.Contains(((uint)s_terms.Video, (ushort)1), RtcpReader.Read(said[0], 0).Lost.Select(l => (l.Ssrc, l.Sequence)));
            Repair(1, false, s_vps);
            Packet(3, false, [0x62, 1, 0x80 | 1, 5]);
            Packet(5, true, [0x62, 1, 0x40 | 1, 7]);
            Repair(4, false, [0x62, 1, 1, 6]);
            Assert.Equal([Units(s_vps, s_idr), Units([0x02, 1, 5, 6, 7])], pictures.Select(p => p.Data));
            Assert.Equal(2, receiver.Numbers.Repaired);
        }

        /// <summary>Whatever comes, nothing is thrown, nothing is read beyond a packet, and the next key picture is shown.</summary>
        [Fact]
        public void InventedPackets_DoNoHarm()
        {
            for (int seed = 0; seed < 30; seed++)
            {
                var random = new Random(seed);
                var (receiver, pictures, said) = Alone();
                receiver.SoundReady = _ => { };
                long now = Second;
                int number = random.Next(65536);
                for (int i = 0; i < 4000; i++)
                {
                    now += random.Next((int)(2 * Ms));
                    byte[] payload = new byte[random.Next(0, 60)];
                    random.NextBytes(payload);
                    int type = random.Next(3) switch { 0 => 96, 1 => 99, _ => random.Next(128) };
                    if (payload.Length > 0)
                        payload[0] = type is 99 or 100 ? (byte)(payload[0] & 0x81 | new[] { 1, 19, 32, 48, 49, 49, 49, random.Next(64) }[random.Next(8)] << 1)
                            : (byte)(payload[0] & 0xE0 | new[] { 1, 5, 7, 24, 28, 28, 28, random.Next(32) }[random.Next(8)]);
                    number += random.Next(100) switch { 0 => random.Next(-40000, 40000), < 10 => random.Next(-20, 20), _ => 1 };
                    byte[] p = Rtp(random.Next(10) switch { 0 => s_terms.Repair, 1 => s_terms.Audio, _ => s_terms.Video }, (ushort)number, (uint)i, random.Next(4) == 0, payload,
                        random.Next(20) == 0 ? random.Next(16) : 0, random.Next(5) == 0 ? [0xBE, 0xDE, 0, (byte)random.Next(3), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 0] : null, random.Next(9) == 0 ? random.Next(256) : 0, type);
                    for (int flips = random.Next(3) == 0 ? random.Next(1, 6) : 0; flips > 0; flips--) p[random.Next(p.Length)] = (byte)random.Next(256);
                    receiver.OnPacket(random.Next(10) == 0 ? p.AsSpan(0, random.Next(p.Length)) : p, now);
                    if (random.Next(3) == 0) receiver.Tick(now);
                }
                Assert.All(said, s => Assert.InRange(s.Length, 8, LinkCarrier.MaxPacket));
                // The stream that follows is a sound one, a little ahead of anything that came.
                int before = pictures.Count;
                now += 100 * Second;
                said.Clear();
                receiver.Tick(now);
                ushort highest = BinaryPrimitives.ReadUInt16BigEndian(said.First(s => s.Length >= 32 && s[0] == 0x81).AsSpan(18));
                receiver.OnPacket(Rtp(s_terms.Video, (ushort)(highest + 1), 1, false, s_sps), now);
                receiver.OnPacket(Rtp(s_terms.Video, (ushort)(highest + 2), 1, false, s_pps), now);
                receiver.OnPacket(Rtp(s_terms.Video, (ushort)(highest + 3), 1, true, s_slice), now);
                Assert.True(pictures.Count > before, "seed " + seed);
                Assert.Equal(23, pictures[^1].Length);
            }
        }

        /// <summary>Pictures come for a long time and none of them can be the first. What is kept does not grow, a key frame is asked for again and again, and it is shown.</summary>
        [Fact]
        public void WithoutAKeyPicture_ItGoesOnAsking()
        {
            var (receiver, pictures, said) = Alone();
            long now = Second;
            ushort n = 60_000;
            for (int i = 0; i < 20_000; i++, now += Ms)
            {
                receiver.OnPacket(Rtp(s_terms.Video, n++, (uint)i, i % 5 == 4, [0x41, 1, 2]), now);
                if (i % 5 == 0) receiver.Tick(now);
            }
            Assert.Empty(pictures);
            Assert.InRange(said.Count(s => RtcpReader.Read(s, 0).KeyFrame), 65, 67);
            Assert.InRange(said.Count(s => RtcpReader.Read(s, 0).Lost.Count > 0), 1, 10);      // the packets before the first one, until they were given up
            receiver.OnPacket(Rtp(s_terms.Video, n++, 20_000, false, s_sps), now);
            receiver.OnPacket(Rtp(s_terms.Video, n++, 20_000, true, s_slice), now);
            receiver.OnPacket(Rtp(s_terms.Video, n++, 20_001, true, [0x41, 1]), now);
            Assert.Equal(2, pictures.Count);
        }

        /// <summary>A packet is given up while a newer key picture is on its way. That one is waited for, and no other is asked for.</summary>
        [Fact]
        public void AKeyPictureOnItsWay_IsNotAskedForAgain()
        {
            var (receiver, pictures, said) = Alone();
            LearnTheTrip(receiver, said, 20 * Ms, Second, 4);
            void Packet(long ms, ushort n, bool marker, byte[] payload) => receiver.OnPacket(Rtp(s_terms.Video, n, 1, marker, payload), Second + ms * Ms);
            Packet(0, 1, false, s_sps);
            Packet(0, 2, true, s_slice);
            for (long ms = 1000; ms < 1400; ms += 5)
            {
                if (ms == 1000) Packet(ms, 4, true, [0x41, 1]);        // 3 is lost for good
                if (ms == 1240) { Packet(ms, 5, false, s_sps); Packet(ms, 7, true, s_slice); }
                receiver.Tick(Second + ms * Ms);
            }
            Assert.Single(pictures);
            Assert.DoesNotContain(said, s => RtcpReader.Read(s, 0).KeyFrame);
            Packet(1400, 6, false, s_pps);
            Assert.Equal(2, pictures.Count);
        }

        /// <summary>One packet is missing, and more come behind it than are remembered. A key frame is asked for at once and not after a quarter of a second.</summary>
        [Fact]
        public void MorePacketsThanAreRemembered_EndTheWait()
        {
            var (receiver, pictures, said) = Alone();
            receiver.OnPacket(Rtp(s_terms.Video, 1, 1, false, s_sps), Second);
            receiver.OnPacket(Rtp(s_terms.Video, 2, 1, true, s_slice), Second);
            ushort n = 4;                                              // 3 is missing
            for (; n < 3 + 32768; n++) receiver.OnPacket(Rtp(s_terms.Video, n, 2, true, [0x41, 1]), 2 * Second);
            Assert.DoesNotContain(said, s => RtcpReader.Read(s, 0).KeyFrame);
            receiver.OnPacket(Rtp(s_terms.Video, n++, 2, true, [0x41, 1]), 2 * Second);
            Assert.True(RtcpReader.Read(said[^1], 0).KeyFrame);
            Assert.Single(pictures);
            receiver.OnPacket(Rtp(s_terms.Video, n++, 3, false, s_sps), 2 * Second);
            receiver.OnPacket(Rtp(s_terms.Video, n++, 3, true, s_slice), 2 * Second);
            Assert.Equal(2, pictures.Count);
        }

        /// <summary>A packet at 400 Mbit/s that comes as late as a wait lasts. All behind it was kept, and nothing of it is mixed up, in H.264 as in
        /// pictures of 8K with 1,500 packets each.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(1500)]
        public void AtFullSpeed_ALatePacketIsStillWaitedFor(int packetsOfAPicture)
        {
            var (receiver, pictures, said) = Alone();
            receiver.OnPacket(Rtp(s_terms.Video, 1, 1, false, s_sps), Second);
            receiver.OnPacket(Rtp(s_terms.Video, 2, 1, true, s_slice), Second);
            byte[] Body(int n) => [0x41, (byte)(n >> 8 | 1), (byte)(n & 0xFE | 1), .. new byte[n % 50]];
            const int Last = 3 + 10_500;
            for (int n = 4; n < Last; n++)
            {
                long now = 2 * Second + (n - 4) * Second / 43_000;     // 244 ms in all
                receiver.OnPacket(Rtp(s_terms.Video, (ushort)n, 2, (n - 2) % packetsOfAPicture == 0 || n == Last - 1, Body(n)), now);
                if (n % 200 == 0) receiver.Tick(now);
            }
            Assert.Single(pictures);
            receiver.OnPacket(Rtp(s_terms.Video, 3, 2, packetsOfAPicture == 1, Body(3)), 2 * Second + 245 * Ms);
            Assert.DoesNotContain(said, s => RtcpReader.Read(s, 0).KeyFrame);
            var sent = Enumerable.Range(3, Last - 3).SelectMany(n => new byte[] { 0, 0, 0, 1 }.Concat(Body(n)));
            Assert.Equal(1 + (Last - 3 + packetsOfAPicture - 1) / packetsOfAPicture, pictures.Count);
            Assert.True(sent.SequenceEqual(pictures.Skip(1).SelectMany(p => p)));
        }

        /// <summary>Repairs are asked for as long as they are fewer packets than a key picture has.</summary>
        [Theory]
        [InlineData(20, 512, 513)]
        [InlineData(1500, 1500, 1501)]
        [InlineData(6000, 4096, 4097)]
        public void AGap_IsFilledUpToTheSizeOfAKeyPicture(int packets, int filled, int tooWide)
        {
            foreach (int gap in new[] { filled, tooWide })
            {
                var (receiver, pictures, said) = Alone();
                int n = 1;
                receiver.OnPacket(Rtp(s_terms.Video, (ushort)n, 1, false, s_sps), Second);
                while (++n <= packets) receiver.OnPacket(Rtp(s_terms.Video, (ushort)n, 1, n == packets, [0x65, 1]), Second);
                Assert.Single(pictures);
                receiver.OnPacket(Rtp(s_terms.Video, (ushort)(n + gap), 2, true, [0x41, 1]), 2 * Second);
                Assert.Equal(gap == tooWide, said.Any(s => RtcpReader.Read(s, 0).KeyFrame));
                if (gap == tooWide) continue;
                // All that is missing was asked for, in as many requests as that takes.
                receiver.Tick(2 * Second);
                Assert.Equal(Enumerable.Range(n, gap), said.SelectMany(s => RtcpReader.Read(s, 0).Lost).Select(l => (int)l.Sequence));
                for (int i = 0; i < gap; i++) receiver.OnPacket(Rtp(s_terms.Video, (ushort)(n + i), 2, true, [0x41, 1]), 2 * Second + 5 * Ms);
                Assert.Equal(2 + gap, pictures.Count);
            }
        }

        /// <summary>The number that all packets share jumps. The lists tell of the last 8,192 and are not sent by the hundred.</summary>
        [Fact]
        public void AJumpOfTheSharedNumber_IsToldInPart()
        {
            var (receiver, _, said) = Alone();
            receiver.OnPacket(Rtp(s_terms.Video, 1, 1, true, s_slice, extension: Numbered(10)), Second);
            receiver.OnPacket(Rtp(s_terms.Video, 2, 1, true, s_slice, extension: Numbered(30_010)), Second);
            receiver.Tick(2 * Second);
            var lists = said.Select(s => RtcpReader.Read(s, 0).Arrivals).Where(a => a.Count > 0).ToList();
            Assert.Equal(21, lists.Count);
            Assert.Equal(8192, lists.Sum(l => l.Count));
            Assert.Equal((30_010, true), (lists[^1][^1].Sequence, lists[^1][^1].Received));
        }

        /// <summary>A packet the link would never carry has no room here.</summary>
        [Fact]
        public void APacketOfAnImpossibleLength_IsDropped()
        {
            var (receiver, pictures, _) = Alone();
            receiver.OnPacket(Rtp(s_terms.Video, 1, 1, true, [0x67, .. new byte[1188]]), Second);       // 1,201 bytes
            receiver.OnPacket(Rtp(s_terms.Video, 1, 1, true, s_sps).AsSpan(0, 7), Second);
            receiver.OnPacket(default, Second);
            Assert.Equal(0, receiver.Numbers.Packets);
            receiver.OnPacket(Rtp(s_terms.Video, 1, 1, true, [0x67, .. new byte[1187]]), Second);       // the largest there is
            Assert.Equal(1192, Assert.Single(pictures).Length);
        }

        [Fact]
        public void InventedReports_DoNoHarm()
        {
            var (receiver, pictures, _) = Alone();
            var random = new Random(5);
            for (int i = 0; i < 20_000; i++)
            {
                var b = new byte[random.Next(0, 120)];
                random.NextBytes(b);
                if (b.Length > 3) (b[0], b[1], b[2], b[3]) = ((byte)(0x80 | b[0] & 0x3F), (byte)(200 + random.Next(8)), 0, (byte)random.Next(12));
                receiver.OnPacket(b, i * Ms);
                receiver.Tick(i * Ms);
            }
            Assert.Empty(pictures);
            receiver.OnPacket(Rtp(s_terms.Video, 5, 1, false, s_sps), 20_000 * Ms);
            receiver.OnPacket(Rtp(s_terms.Video, 6, 1, true, s_slice), 20_000 * Ms);
            Assert.Single(pictures);
        }

        /// <summary>A program without room for a picture asks for a key frame in the handler itself. What was ready behind that picture is not shown.</summary>
        [Fact]
        public void TheHandler_MayAskForAKeyFrame()
        {
            var (receiver, pictures, said) = Alone();
            receiver.PictureReady = p =>
            {
                using (p) pictures.Add(p.Data.ToArray());
                if (pictures.Count == 2) receiver.NeedKeyFrame(2 * Second);
            };
            void Packet(ushort n, bool marker, byte[] payload) => receiver.OnPacket(Rtp(s_terms.Video, n, 1, marker, payload), n < 3 ? Second : 2 * Second);
            Packet(1, false, s_sps);
            Packet(2, true, s_slice);
            Packet(4, true, [0x41, 4]);
            Packet(5, true, [0x41, 5]);
            Packet(3, true, [0x41, 3]);                                // three pictures are whole at once
            Assert.Equal(2, pictures.Count);
            Assert.True(RtcpReader.Read(said[^1], 0).KeyFrame);
            Packet(6, true, [0x41, 6]);
            Assert.Equal(2, pictures.Count);
            Packet(7, false, s_sps);
            Packet(8, true, s_slice);
            Packet(9, true, [0x41, 9]);
            Assert.Equal(4, pictures.Count);
        }

        [Fact]
        public void AClosedReceiver_SaysNothing()
        {
            var (receiver, pictures, said) = Alone();
            receiver.OnPacket(Rtp(s_terms.Video, 5, 1, false, s_sps), 1);
            said.Clear();
            receiver.Close();
            receiver.OnPacket(Rtp(s_terms.Video, 6, 1, true, s_slice), 1);
            receiver.Tick(100 * Second);
            receiver.NeedKeyFrame(200 * Second);
            Assert.Empty(pictures);
            Assert.Empty(said);
        }

        /// <summary>The memory of a picture goes back once, whoever disposes of it twice.</summary>
        [Fact]
        public void APicture_GivesItsMemoryBackOnce()
        {
            var a = new LinkPicture(System.Buffers.ArrayPool<byte>.Shared.Rent(5000), 5000, true, 2);
            Assert.Equal(5000, a.Data.Length);
            a.Dispose();
            a.Dispose();
            Assert.Equal(0, a.Data.Length);
            byte[] one = System.Buffers.ArrayPool<byte>.Shared.Rent(5000), two = System.Buffers.ArrayPool<byte>.Shared.Rent(5000);
            Assert.NotSame(one, two);
        }

        // ─────────────────────────────────────────────
        //  What is agreed in the talk
        // ─────────────────────────────────────────────

        private static System.Text.Json.JsonElement Json(string text) => System.Text.Json.JsonDocument.Parse(text).RootElement;

        [Fact]
        public void TheTerms_ReachTheOtherSide()
        {
            var terms = LinkTerms.New(200);
            Assert.NotEqual(terms.Salt, LinkTerms.New(200).Salt);
            Assert.Equal(3, new[] { terms.Video, terms.Repair, terms.Audio }.Distinct().Count());
            var message = new System.Text.Json.Nodes.JsonObject { ["type"] = "allowed", ["pc"] = "Living Room", ["stream"] = terms.Write() };
            var read = LinkTerms.Read(Json(message.ToJsonString())).Value;
            Assert.Equal((terms.Slot, terms.Video, terms.Repair, terms.Audio), (read.Slot, read.Video, read.Repair, read.Audio));
            Assert.Equal(terms.KeySalt(5), read.KeySalt(5));
            Assert.NotEqual(terms.KeySalt(5), read.KeySalt(6));
            // The talk's number in front, as it stands in the talk, then the streaming PC's bytes.
            var number = (UInt128)0x0102030405060708 << 64 | 0x090A0B0C0D0E0F10;
            Assert.Equal(Enumerable.Range(1, 16).Select(i => (byte)i).Concat(terms.Salt), terms.KeySalt(number));
            var plan = read.Plan();
            Assert.Equal((96, 97, 98), (plan.Video, plan.Repair, plan.Audio));
            Assert.Equal((99, 100), (plan.Hevc, plan.HevcRepair));
            Assert.Equal((terms.Video, terms.Repair, terms.Audio), (plan.VideoSsrc, plan.RepairSsrc, plan.AudioSsrc));
            Assert.Equal((new RtpExtensions(1, 0, 0, null), new RtpExtensions(1, 0, 0, null)), (plan.VideoExtensions, plan.AudioExtensions));
            message["stream"] = (terms with { Rate = 240 }).Write();
            Assert.Equal((120, 240), (read.Rate, LinkTerms.Read(Json(message.ToJsonString())).Value.Rate));
        }

        /// <summary>A PC that says nothing about its rate, as PadForge up to 7.1.1, or nothing that makes sense, gives 120 pictures a second.</summary>
        [Theory]
        [InlineData("", 120)]
        [InlineData(",'rate':240", 240)]
        [InlineData(",'rate':60", 60)]
        [InlineData(",'rate':0", 120)]
        [InlineData(",'rate':-60", 120)]
        [InlineData(",'rate':143.9", 120)]
        [InlineData(",'rate':99999999999", 120)]
        [InlineData(",'rate':'240'", 120)]
        [InlineData(",'rate':null", 120)]
        public void TheRateOfTheTerms_IsReadWithCare(string rate, int expected)
        {
            string message = "{'stream':{'slot':1,'salt':'AAAAAAAAAAAAAAAAAAAAAA==','video':1,'repair':2,'audio':3" + rate + "}}";
            Assert.Equal(expected, LinkTerms.Read(Json(message.Replace('\'', '"'))).Value.Rate);
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("{'stream':1}")]
        [InlineData("{'stream':{}}")]
        [InlineData("{'stream':{'slot':256,'salt':'AAAAAAAAAAAAAAAAAAAAAA==','video':1,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':'1','salt':'AAAAAAAAAAAAAAAAAAAAAA==','video':1,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':'AAAAAAAAAAAAAAAAAAAA','video':1,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':'AAAAAAAAAAAAAAAAAAAAAAAAAAAA','video':1,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':'*','video':1,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':7,'video':1,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':'AAAAAAAAAAAAAAAAAAAAAA==','video':1,'repair':1,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':'AAAAAAAAAAAAAAAAAAAAAA==','video':0,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':'AAAAAAAAAAAAAAAAAAAAAA==','video':-1,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':'AAAAAAAAAAAAAAAAAAAAAA==','video':4294967296,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':'AAAAAAAAAAAAAAAAAAAAAA==','video':1.5,'repair':2,'audio':3}}")]
        [InlineData("{'stream':{'slot':1,'salt':'AAAAAAAAAAAAAAAAAAAAAA==','video':1,'repair':2}}")]
        public void TermsThatMakeNoSense_AreNone(string message) => Assert.Null(LinkTerms.Read(Json(message.Replace('\'', '"'))));

        [Fact]
        public void AWish_IsReadWithCare()
        {
            LinkStreamWish? Read(string message) => LinkStreamWish.Read(Json(message.Replace('\'', '"')));
            Assert.Equal(new LinkStreamWish(5, 1920, 1080, 59.94), Read("{'type':'ask','stream':{'slot':5,'width':1920,'height':1080,'rate':59.94}}"));
            Assert.Equal(new LinkStreamWish(0, 800, 600, 0), Read("{'type':'view','stream':{'width':800,'height':600}}"));
            Assert.Equal(new LinkStreamWish(0, 800, 600, 0), Read("{'stream':{'width':800,'height':600,'rate':'60'}}"));
            Assert.Equal(new LinkStreamWish(0, 800, 600, 0), Read("{'stream':{'width':800,'height':600,'rate':-60}}"));
            foreach (var (said, means) in new[] { ("4", 4), ("1", 1), ("12", 12), ("13", 12), ("0", 1), ("-4", 1), ("'4'", 1), ("4.5", 1), ("99999999999", 1), ("null", 1) })
                Assert.Equal(means, Read("{'stream':{'width':800,'height':600,'soundFrames':" + said + "}}").Value.SoundFrames);
            Assert.Equal(1, Read("{'stream':{'width':800,'height':600}}").Value.SoundFrames);
            Assert.Equal(1, default(LinkStreamWish).SoundFrames);
            foreach (var (said, means) in new[] { ("8", 8), ("6", 6), ("2", 2), ("7", 6), ("5", 2), ("1", 2), ("0", 2), ("-8", 2), ("16", 8), ("'8'", 2), ("7.1", 2), ("99999999999", 2), ("null", 2) })
                Assert.Equal(means, Read("{'stream':{'width':800,'height':600,'channels':" + said + "}}").Value.Channels);
            Assert.Equal(2, Read("{'stream':{'width':800,'height':600}}").Value.Channels);
            Assert.Equal(2, default(LinkStreamWish).Channels);
            foreach (string bad in new[]
            {
                "{}", "[]", "1", "{'type':'ask'}", "{'stream':null}", "{'stream':{}}", "{'stream':{'width':800}}", "{'stream':{'width':0,'height':600}}",
                "{'stream':{'width':800,'height':16385}}", "{'stream':{'width':800,'height':1e99}}", "{'stream':{'slot':-1,'width':800,'height':600}}",
                "{'stream':{'slot':256,'width':800,'height':600}}", "{'stream':{'slot':1.5,'width':800,'height':600}}", "{'stream':{'width':'800','height':600}}",
            }) Assert.Null(Read(bad));
        }

        /// <summary>What a PC decodes: its favorite first, without names from a later version, without a codec twice, and H.264 for a PC that says nothing.</summary>
        /// <param name="expected">"As it is" stands behind a size that the decoder does not take turned, which only a plain yes says. Behind that stand the
        /// most pictures and the most bits a second, where they are said and make sense, and HDR, which a plain yes says too.</param>
        [Theory]
        [InlineData("[{'codec':'hevc','width':4096,'height':2304,'asIs':true},{'codec':'h264','width':1920,'height':1088,'asIs':false}]", "Hevc 4096x2304 as it is, H264 1920x1088")]
        [InlineData("[{'codec':'hevc','width':4096,'height':2304,'asIs':'true'},{'codec':'h264','width':1920,'height':1088,'asIs':1}]", "Hevc 4096x2304, H264 1920x1088")]
        [InlineData("[{'codec':'hevc','width':4096,'height':2176},{'codec':'h264','width':1920,'height':1088}]", "Hevc 4096x2176, H264 1920x1088")]
        [InlineData("[{'codec':'h264','width':1920,'height':1088},{'codec':'hevc','width':4096,'height':2176}]", "H264 1920x1088, Hevc 4096x2176")]
        [InlineData("[{'codec':'hevc','width':3840,'height':2160,'rate':60,'bits':80000000},{'codec':'h264','width':1920,'height':1080,'rate':72,'bits':50000000}]", "Hevc 3840x2160 60 pictures 80000000 bits, H264 1920x1080 72 pictures 50000000 bits")]
        [InlineData("[{'codec':'hevc','width':3840,'height':2160,'rate':-60,'bits':'80000000'},{'codec':'h264','width':1920,'height':1080,'rate':59.94,'bits':99999999999}]", "Hevc 3840x2160, H264 1920x1080")]
        [InlineData("[{'codec':'hevc','width':3840,'height':2160,'hdr':true},{'codec':'h264','width':1920,'height':1080,'hdr':false}]", "Hevc 3840x2160 HDR, H264 1920x1080")]
        [InlineData("[{'codec':'hevc','width':3840,'height':2160,'hdr':1},{'codec':'h264','width':1920,'height':1080,'hdr':'true'}]", "Hevc 3840x2160, H264 1920x1080")]
        [InlineData("[{'codec':'av1','width':7680,'height':4320},{'codec':'hevc','width':1920,'height':1080}]", "Hevc 1920x1080")]
        [InlineData("[{'codec':'hevc','width':1920,'height':1080},{'codec':'hevc','width':800,'height':600}]", "Hevc 1920x1080")]
        [InlineData("[{'codec':'hevc'},{'codec':'hevc','width':0,'height':9},{'codec':'hevc','width':9,'height':16385},{'codec':'h264','width':640,'height':480}]", "H264 640x480")]
        [InlineData("[{'codec':'HEVC','width':1,'height':1},{'codec':5,'width':1,'height':1},{'width':1,'height':1},null,7,[],'hevc']", "H264 16384x16384")]
        [InlineData("[]", "H264 16384x16384")]
        [InlineData("{'codec':'hevc','width':1920,'height':1080}", "H264 16384x16384")]
        [InlineData("null", "H264 16384x16384")]
        [InlineData(null, "H264 16384x16384")]
        public void TheCodecsOfAWish_AreReadWithCare(string codecs, string expected)
        {
            string message = "{'stream':{'width':800,'height':600" + (codecs == null ? "" : ",'codecs':" + codecs) + "}}";
            var wish = LinkStreamWish.Read(Json(message.Replace('\'', '"'))).Value;
            Assert.Equal(expected, string.Join(", ", wish.Codecs.Select(c => $"{c.Codec} {c.Width}x{c.Height}{(c.AsIs ? " as it is" : "")}{(c.Rate != 0 ? $" {c.Rate} pictures" : "")}{(c.Bits != 0 ? $" {c.Bits} bits" : "")}{(c.Hdr ? " HDR" : "")}")));
            Assert.Equal((800, 600), (wish.Width, wish.Height));
        }

        /// <summary>Two wishes are the same when they say the same, whichever message they came with.</summary>
        [Fact]
        public void TwoWishes_AreComparedByWhatTheySay()
        {
            LinkStreamWish With(params LinkCodec[] codecs) => new(1, 800, 600, 60) { Codecs = codecs };
            LinkCodec hevc = new(PictureCodec.Hevc, 1920, 1080), h264 = new(PictureCodec.H264, 1920, 1080);
            Assert.Equal(With(hevc, h264), With(hevc, h264));
            Assert.Equal(With(hevc, h264).GetHashCode(), With(hevc, h264).GetHashCode());
            Assert.NotEqual(With(hevc, h264), With(h264, hevc));
            Assert.NotEqual(With(hevc, h264), With(hevc));
            Assert.NotEqual(With(hevc), With(hevc with { AsIs = true }));
            Assert.NotEqual(With(hevc), With(hevc with { Rate = 60 }));
            Assert.NotEqual(With(hevc), With(hevc with { Bits = 80_000_000 }));
            Assert.NotEqual(With(hevc), With(hevc with { Hdr = true }));
            Assert.NotEqual(With(h264), new LinkStreamWish(1, 800, 600, 60));
            Assert.Equal(With(), new LinkStreamWish(1, 800, 600, 60));
            Assert.Equal(With(hevc) with { Slot = 9 }, new LinkStreamWish(9, 800, 600, 60) { Codecs = [hevc] });
            Assert.NotEqual(With(hevc), With(hevc) with { SoundFrames = 4 });
            Assert.Equal(With(hevc) with { SoundFrames = 4 }, With(hevc) with { SoundFrames = 4 });
            Assert.NotEqual(With(hevc), With(hevc) with { Channels = 8 });
            Assert.Equal(With(hevc) with { Channels = 8 }, With(hevc) with { Channels = 8 });
        }

        /// <summary>The report of the watching side, byte by byte.</summary>
        [Fact]
        public void AReceiversReport_IsLaidOutByTheStandard()
        {
            var b = new byte[40];
            Assert.Equal(8, RtcpWriter.ReceiverReport(b, 0x01020304));
            Assert.Equal(Convert.FromHexString("80C9000101020304"), b[..8]);
            Assert.Equal(32, RtcpWriter.ReceiverReport(b, 1, new ReceptionReport(0x0A0B0C0D, 128, -2, 0x00010203, 0x11223344, 0x55667788)));
            Assert.Equal(Convert.FromHexString("81C90007" + "00000001" + "0A0B0C0D" + "80FFFFFE" + "00010203" + "00000000" + "11223344" + "55667788"), b[..32]);
            RtcpWriter.ReceiverReport(b, 1, new ReceptionReport(1, 255, int.MaxValue, 0, 0, 0));
            Assert.Equal(0xFF7FFFFF, BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(12)));
        }
    }
}
