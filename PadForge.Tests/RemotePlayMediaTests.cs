using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Concentus;
using Concentus.Structs;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>
    /// Remote Play's picture and sound as RTP: how a picture is cut, what a
    /// packet carries, what goes again when a viewer misses it, and what the
    /// viewer's own packets say. The numbers in the names are the documents
    /// they come from.
    /// </summary>
    public class RemotePlayMediaTests
    {
        internal static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));

        /// <summary>Takes what the sender sends.</summary>
        private sealed class Carrier : IRtpPath
        {
            internal readonly List<byte[]> Rtp = new(), Rtcp = new();
            public int MaxPacket => 1200;
            public bool ReportsAreShort { get; init; }
            public int Keeps { get; init; }
            public void SendRtp(byte[] packet, int length) { lock (Rtp) Rtp.Add(packet[..length]); }
            public void SendRtcp(byte[] packet, int length) { lock (Rtp) Rtcp.Add(packet[..length]); }
        }

        private static MediaPlan Plan(bool repairs = true, bool soundIsNumbered = true) => new()
        {
            Video = 96, Repair = repairs ? 97 : -1, Audio = 111,
            VideoSsrc = 0x01020304, RepairSsrc = 0x05060708, AudioSsrc = 0x090a0b0c,
            VideoExtensions = new RtpExtensions(1, 2, 0, null),
            AudioExtensions = new RtpExtensions((byte)(soundIsNumbered ? 1 : 0), 0, 0, null),
        };

        private static MediaSender Sender(Carrier carrier, MediaPlan plan) => new(carrier, plan, new RateControl(20_000_000, 8_000_000));

        private static byte[] Picture(int bytes)
        {
            var picture = new byte[bytes];
            new Random(bytes).NextBytes(picture);
            for (int i = 0; i < bytes; i++) picture[i] |= 1;                       // no start code inside
            byte[] head = [0, 0, 0, 1, 0x65];
            head.CopyTo(picture, 0);
            return picture;
        }

        private static ushort Sequence(byte[] packet) => BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
        private static uint Source(byte[] packet) => BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8));
        /// <summary>The number that counts the packets of all streams. It is the first header extension.</summary>
        private static ushort Running(byte[] packet) => BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(17));

        private static byte[] Nack(uint source, ushort sequence)
        {
            var nack = Hex("81cd0003 00000001 00000000 00000000");
            BinaryPrimitives.WriteUInt32BigEndian(nack.AsSpan(8), source);
            BinaryPrimitives.WriteUInt16BigEndian(nack.AsSpan(12), sequence);
            return nack;
        }

        // ─────────────────────────────────────────────
        //  The picture in packets
        // ─────────────────────────────────────────────

        /// <summary>Pictures cut into payloads and put together again as a
        /// receiver does it (RFC 6184 5.6 to 5.8). SEI, access unit
        /// delimiters and filler stay behind.</summary>
        [Fact]
        public void APicture_IsCutAndPutTogetherAgain()
        {
            var random = new Random(5);
            for (int round = 0; round < 300; round++)
            {
                var units = new List<byte[]>();
                var stream = new List<byte>();
                for (int i = random.Next(1, 8); i >= 0; i--)
                {
                    var unit = new byte[random.Next(2, random.Next(2) == 0 ? 60 : 5000)];
                    for (int k = 1; k < unit.Length; k++) unit[k] = (byte)random.Next(1, 256);
                    int type = i == 0 ? 1 : new[] { 7, 8, 6, 9, 12, 5, 1 }[random.Next(7)];
                    unit[0] = (byte)(0x60 | type);
                    if (type is 1 or 5 or 7 or 8) units.Add(unit);
                    stream.AddRange(random.Next(2) == 0 ? [0, 0, 0, 1] : new byte[] { 0, 0, 1 });
                    stream.AddRange(unit);
                }

                var got = new List<byte[]>();
                List<byte> piece = null;
                int marks = 0, longest = 0;
                bool ended = false;
                RtpH264.Split(stream.ToArray(), 1160, (payload, last) =>
                {
                    Assert.False(ended);
                    ended = last;
                    longest = Math.Max(longest, payload.Length);
                    if (last) marks++;
                    int type = payload[0] & 31;
                    if (type == 24)
                        for (int o = 1; o < payload.Length;)
                        {
                            int n = payload[o] << 8 | payload[o + 1];
                            got.Add(payload.Slice(o + 2, n).ToArray());
                            o += 2 + n;
                        }
                    else if (type == 28)
                    {
                        if ((payload[1] & 0x80) != 0) piece = [(byte)(payload[0] & 0xE0 | payload[1] & 31)];
                        piece.AddRange(payload[2..].ToArray());
                        if ((payload[1] & 0x40) != 0) got.Add(piece.ToArray());
                    }
                    else got.Add(payload.ToArray());
                });
                Assert.Equal(1, marks);
                Assert.True(longest <= 1160);
                Assert.Equal(units, got);
            }
        }

        /// <summary>The same in HEVC, as a receiver without decoding order
        /// numbers does it (RFC 7798 4.4). A packet of several units has the
        /// lowest layer of them in front. The three parameter sets and the slices
        /// travel, and what an HDR picture says of its light.</summary>
        [Fact]
        public void APictureInHevc_IsCutAndPutTogetherAgain()
        {
            const int Together = 48, Piece = 49;
            var random = new Random(7);
            for (int round = 0; round < 300; round++)
            {
                var units = new List<byte[]>();
                var stream = new List<byte>();
                for (int i = random.Next(1, 8); i >= 0; i--)
                {
                    var unit = new byte[random.Next(3, random.Next(2) == 0 ? 60 : 5000)];
                    for (int k = 2; k < unit.Length; k++) unit[k] = (byte)random.Next(1, 256);
                    int type = i == 0 ? 1 : new[] { 32, 33, 34, 35, 36, 38, 39, 40, 19, 21, 31, 1 }[random.Next(12)], layer = random.Next(4) == 0 ? random.Next(64) : 0;
                    (unit[0], unit[1]) = ((byte)(type << 1 | layer >> 5), (byte)(layer << 3 | random.Next(1, 8)));
                    if (type == 39 && random.Next(2) == 0) unit[2] = (byte)(random.Next(2) == 0 ? 137 : 144);
                    if (type <= 34 || type == 39 && unit[2] is 137 or 144) units.Add(unit);
                    stream.AddRange(random.Next(2) == 0 ? [0, 0, 0, 1] : new byte[] { 0, 0, 1 });
                    stream.AddRange(unit);
                }

                var got = new List<byte[]>();
                List<byte> piece = null;
                int marks = 0, longest = 0;
                bool ended = false;
                RtpH265.Split(stream.ToArray(), 1160, (payload, last) =>
                {
                    Assert.False(ended);
                    ended = last;
                    longest = Math.Max(longest, payload.Length);
                    if (last) marks++;
                    int type = payload[0] >> 1 & 63;
                    if (type == Together)
                    {
                        int before = got.Count;
                        for (int o = 2; o < payload.Length;)
                        {
                            int n = payload[o] << 8 | payload[o + 1];
                            got.Add(payload.Slice(o + 2, n).ToArray());
                            o += 2 + n;
                        }
                        static int Layer(byte[] unit) => (unit[0] & 1) << 5 | unit[1] >> 3;
                        var inside = got.Skip(before).ToList();
                        Assert.True(inside.Count > 1);
                        Assert.Equal((inside.Min(Layer), inside.Min(unit => unit[1] & 7)), (Layer(payload[..2].ToArray()), payload[1] & 7));
                    }
                    else if (type == Piece)
                    {
                        if ((payload[2] & 0x80) != 0) piece = [(byte)(payload[0] & 0x81 | (payload[2] & 63) << 1), payload[1]];
                        piece.AddRange(payload[3..].ToArray());
                        if ((payload[2] & 0x40) != 0) got.Add(piece.ToArray());
                    }
                    else got.Add(payload.ToArray());
                });
                Assert.Equal(1, marks);
                Assert.True(longest <= 1160);
                Assert.Equal(units, got);
            }
        }

        /// <summary>A unit has more than the two bytes of its header. What is
        /// shorter stays behind, and the rest of the picture travels.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void AUnitOfHevcWithoutAPayload_StaysBehind(int length)
        {
            byte[] set = [32 << 1, 1, 5, 6], slice = [1 << 1, 1, 7, 8, 9], empty = new byte[] { 1 << 1, 1 }[..length], together = [48 << 1, 1, 0, 4, .. set, 0, 5, .. slice];
            var sent = new List<byte[]>();
            RtpH265.Split([0, 0, 1, .. set, 0, 0, 1, .. empty, 0, 0, 1, .. slice], 1160, (payload, last) =>
            {
                Assert.True(last);
                sent.Add(payload.ToArray());
            });
            Assert.Equal(together, Assert.Single(sent));
        }

        /// <summary>Both codecs go in one stream, whose packets count on. The type
        /// of a packet says which one it is, and a lost one goes again with the
        /// type that its codec's repairs have. A codec without such a type has its
        /// packet sent again as it was, and that goes past the line.</summary>
        [Theory]
        [InlineData(97, 100, new[] { 100, 100, 97, 97 })]
        [InlineData(97, -1, new[] { 99, 99, 97, 97 })]
        [InlineData(-1, 100, new[] { 96, 96, 100, 100 })]
        public void TwoCodecs_ShareAStream(int repair, int hevcRepair, int[] again)
        {
            static int Type(byte[] packet) => packet[1] & 127;
            static byte[] InHevc(int bytes)
            {
                var picture = Picture(bytes);
                (picture[4], picture[5]) = (1 << 1, 1);
                return picture;
            }
            var carrier = new Carrier();
            var plan = Plan();
            (plan.Repair, plan.Hevc, plan.HevcRepair) = (repair, 99, hevcRepair);
            using var sender = Sender(carrier, plan);
            sender.SendVideo(InHevc(5_000), MediaClock.Now, PictureCodec.Hevc);
            sender.SendVideo(Picture(5_000), MediaClock.Now);
            sender.SendVideo(InHevc(100), MediaClock.Now, PictureCodec.Hevc);
            sender.Pump(MediaClock.Now);
            var sent = carrier.Rtp.ToList();
            Assert.Equal(new[] { 99, 96, 99 }, sent.Select(Type).Where((type, i) => i == 0 || type != Type(sent[i - 1])));
            Assert.All(sent, packet => Assert.Equal(0x01020304u, Source(packet)));
            for (int i = 1; i < sent.Count; i++) Assert.Equal((ushort)(Sequence(sent[0]) + i), Sequence(sent[i]));

            carrier.Rtp.Clear();
            var lost = new[] { sent[1], sent.First(packet => Type(packet) == 96) };
            foreach (var packet in lost) sender.OnRtcp(Nack(0x01020304, Sequence(packet)));
            sender.Pump(MediaClock.Now);
            Assert.Equal(again, carrier.Rtp.Select(Type));
            Assert.All(carrier.Rtp.Where(packet => Type(packet) is 96 or 99), packet => Assert.Equal(lost.Single(l => Type(l) == Type(packet)), packet));
        }

        /// <summary>What the sender makes of both codecs, at another PC's
        /// receiver. The first and the last packet of each picture are lost, and
        /// some between them. Only the next picture shows that a whole one was
        /// lost, so the last of all loses nothing. The pictures come faster than
        /// the repairs, and packets of one codec go again when the other one runs
        /// already. Each repair has the type of its packet's codec, every picture
        /// comes out as it went in, and nobody asks for a key picture.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void TwoCodecs_ReachAnotherPc(int seed)
        {
            const int Pictures = 60;
            var random = new Random(seed);
            var plan = LinkTerms.New(0).Plan();
            var carrier = new Carrier();
            using var sender = new MediaSender(carrier, plan, new RateControl(50_000_000, 50_000_000));
            long now = MediaClock.Now;
            var said = new Queue<byte[]>();
            List<(PictureCodec Codec, bool Key, byte[] Data)> sent = new(), came = new();
            var receiver = new StreamReceiver(plan, (packet, length) => said.Enqueue(packet[..length]), now)
            {
                PictureReady = p => { using (p) came.Add((p.Codec, p.IsKeyFrame, p.Data.ToArray())); },
            };

            byte[] Made(bool hevc, bool key)
            {
                var picture = new List<byte>();
                void Unit(int bytes, params byte[] header)
                {
                    picture.AddRange([0, 0, 0, 1, .. header]);
                    for (int i = 0; i < bytes; i++) picture.Add((byte)random.Next(1, 256));
                }
                if (key && hevc) { Unit(20, 32 << 1, 1); Unit(40, 33 << 1, 1); Unit(8, 34 << 1, 1); }
                else if (key) { Unit(30, 0x67); Unit(6, 0x68); }
                for (int slices = random.Next(1, 4); slices > 0; slices--)
                {
                    int bytes = random.Next(100, 15_000);
                    if (hevc) Unit(bytes, (byte)((key ? 19 : 1) << 1), 1);
                    else Unit(bytes, (byte)(key ? 0x65 : 0x41));
                }
                return picture.ToArray();
            }

            var types = new Dictionary<ushort, int>();
            bool begins = true;
            int newest = 0, late = 0;
            for (int i = 0; i < Pictures; i++)
            {
                bool hevc = i is < 21 or >= 41, key = i is 0 or 21 or 41, ends = i == Pictures - 1;
                sent.Add((hevc ? PictureCodec.Hevc : PictureCodec.H264, key, Made(hevc, key)));
                now += 5 * MediaClock.Millisecond;
                sender.SendVideo(sent[i].Data, now, sent[i].Codec);
                for (int round = 0; round == 0 || ends && came.Count < Pictures; round++)
                {
                    Assert.InRange(round, 0, 40);
                    now += 5 * MediaClock.Millisecond;
                    sender.Pump(now);
                    foreach (var packet in carrier.Rtp)
                    {
                        int type = packet[1] & 127;
                        if (Source(packet) == plan.VideoSsrc)
                        {
                            bool last = packet[1] >= 128, lost = !ends && (begins || last || random.Next(8) == 0);
                            begins = last;
                            types[Sequence(packet)] = newest = type;
                            if (lost) continue;
                        }
                        else
                        {
                            int former = types[BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(12 + plan.VideoExtensions.Length))];
                            Assert.Equal(former == plan.Hevc ? plan.HevcRepair : plan.Repair, type);
                            if (former != newest) late++;
                        }
                        receiver.OnPacket(packet, now);
                    }
                    carrier.Rtp.Clear();
                    receiver.Tick(now);
                    // Its lists of arrivals are left out, since the sender counts its own times on the real clock.
                    while (said.TryDequeue(out var compound))
                        if (RtcpReader.Read(compound, now).Lost.Count > 0) sender.OnRtcp(compound);
                }
            }
            Assert.Equal(sent.Select(p => (p.Codec, p.Key)), came.Select(p => (p.Codec, p.Key)));
            Assert.All(Enumerable.Range(0, Pictures), i => Assert.True(sent[i].Data.AsSpan().SequenceEqual(came[i].Data)));
            Assert.True(late > 0);
            Assert.Equal(0, receiver.Numbers.KeyFramesAsked);
        }

        [Fact]
        public void APacket_NeverExceedsWhatTheCarrierTakes()
        {
            foreach (bool repairs in new[] { true, false })
            {
                var carrier = new Carrier();
                using var sender = Sender(carrier, Plan(repairs));
                sender.SendVideo(Picture(50_000), MediaClock.Now);
                sender.Pump(MediaClock.Now);
                Assert.Equal(1200, carrier.Rtp.Max(p => p.Length) + (repairs ? 2 : 0));
                sender.OnRtcp(Nack(0x01020304, Sequence(carrier.Rtp[3])));
                sender.Pump(MediaClock.Now);
                Assert.Equal(1200, carrier.Rtp.Max(p => p.Length));
            }
        }

        /// <summary>One timestamp for a picture, the marker on its last
        /// packet, sequence numbers and the running number one after the
        /// other.</summary>
        [Fact]
        public void ThePackets_CountOneByOne()
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan());
            long time = MediaClock.Now;
            sender.SendVideo(Picture(20_000), time);
            sender.SendVideo(Picture(8_000), time + MediaClock.Second);
            sender.SendAudio(new byte[] { 1, 2, 3 }, time);
            sender.Pump(MediaClock.Now);

            Assert.Equal(Enumerable.Range(0, carrier.Rtp.Count).Select(i => (ushort)i), carrier.Rtp.Select(Running));
            var picture = carrier.Rtp.Where(p => Source(p) == 0x01020304).ToList();
            for (int i = 1; i < picture.Count; i++) Assert.Equal((ushort)(Sequence(picture[0]) + i), Sequence(picture[i]));
            var times = picture.GroupBy(p => BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(4))).ToList();
            Assert.Equal(2, times.Count);
            Assert.Equal(90_000u, times[1].Key - times[0].Key);
            Assert.All(times, one => Assert.Equal(one.Select((_, i) => i == one.Count() - 1), one.Select(p => (p[1] & 0x80) != 0)));
        }

        /// <summary>A browser puts its report into one datagram, and sends none that
        /// does not fit. So the longer none has come, the fewer packets carry the
        /// number that asks for a place in it. The first and the last one of a
        /// picture always do. In the others padding takes its place, and after the
        /// next report every packet has a number again.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WhereReportsAreShort_APacketStandsForOthers(bool areShort)
        {
            var carrier = new Carrier { ReportsAreShort = areShort };
            long now = MediaClock.Second;
            using var sender = new MediaSender(carrier, Plan(), new RateControl(1_000_000_000, 500_000_000)) { Clock = () => now };
            List<byte[]> Send(int pictures)
            {
                carrier.Rtp.Clear();
                for (; pictures > 0; pictures--)
                {
                    sender.SendVideo(Picture(1_200_000), now += 5 * MediaClock.Millisecond);
                    while (sender.Waiting > 0) sender.Pump(now += MediaClock.Millisecond / 2);
                }
                return carrier.Rtp.ToList();
            }
            static bool HasNumber(byte[] packet) => packet[16] == 0x11;                 // its element: number 1, two bytes

            var sent = Send(8);
            var told = sent.Where(HasNumber).ToList();
            Assert.InRange(sent.Count, 8_000, 9_000);
            Assert.InRange(told.Count, areShort ? 1_000 : sent.Count, areShort ? 1_350 : sent.Count);
            Assert.Equal(Enumerable.Range(0, told.Count).Select(i => (ushort)i), told.Select(Running));
            Assert.All(sent.Take(256), p => Assert.True(HasNumber(p)));
            Assert.All(sent.GroupBy(p => BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(4))), one => Assert.True(HasNumber(one.First()) && HasNumber(one.Last())));
            Assert.All(sent, p => Assert.Equal(0x22, p[19]));                           // the next element stands where it always does
            Assert.All(sent.Where(p => !HasNumber(p)), p => Assert.Equal(new byte[3], p[16..19]));

            // One that had none goes again and may have one then, or none once more.
            var lost = sent[^3];
            Assert.Equal(!areShort, HasNumber(lost));
            carrier.Rtp.Clear();
            sender.OnRtcp(Nack(0x01020304, Sequence(lost)));
            sender.Pump(now += MediaClock.Millisecond);
            Assert.Equal(2, carrier.Rtp.Count);
            Assert.All(carrier.Rtp, again => Assert.Equal(lost[19..24], again[19..24]));
            Assert.All(carrier.Rtp, again => Assert.True(HasNumber(again) || areShort && again.AsSpan(16, 3).SequenceEqual(new byte[3])));

            var report = new byte[64];
            sender.OnRtcp(report.AsSpan(0, TransportFeedback.Write(report, 1, 0x01020304, 0, [new PacketArrival(0, true, 1000)])));
            Assert.All(Send(1).Take(256), p => Assert.True(HasNumber(p)));
        }

        /// <summary>Sound does not wait behind the picture.</summary>
        [Fact]
        public void Sound_GoesPastTheLine()
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan());
            sender.SendVideo(Picture(20_000), MediaClock.Now);
            Assert.True(sender.Waiting > 0);
            sender.SendAudio(new byte[] { 1, 2, 3 }, MediaClock.Now);
            Assert.Equal(0x090a0b0cu, Source(Assert.Single(carrier.Rtp)));
            sender.Pump(MediaClock.Now);
            Assert.Equal(0, sender.Waiting);
        }

        // ─────────────────────────────────────────────
        //  What goes again
        // ─────────────────────────────────────────────

        /// <summary>RFC 4588 4: a packet asked for goes on the repair stream
        /// with its own sequence number in front. Without that stream the same
        /// bytes go under the same number, or AES-GCM would cover two texts
        /// with one nonce. Either way it goes twice.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ALostPacket_GoesAgain(bool repairs)
        {
            var carrier = new Carrier();
            var plan = Plan(repairs);
            using var sender = Sender(carrier, plan);
            sender.SendVideo(Picture(5_000), MediaClock.Now);
            sender.SendAudio(new byte[] { 9 }, MediaClock.Now);                     // takes a running number before the picture leaves
            sender.Pump(MediaClock.Now);
            var lost = carrier.Rtp.Where(p => Source(p) == 0x01020304).ElementAt(2);
            carrier.Rtp.Clear();

            sender.OnRtcp(Nack(0x01020304, Sequence(lost)));
            sender.Pump(MediaClock.Now);
            Assert.Equal(2, carrier.Rtp.Count);
            if (!repairs)
            {
                Assert.All(carrier.Rtp, again => Assert.Equal(lost, again));
                return;
            }
            int header = 12 + plan.VideoExtensions.Length;
            Assert.NotEqual(Sequence(carrier.Rtp[0]), Sequence(carrier.Rtp[1]));
            Assert.NotEqual(Running(carrier.Rtp[0]), Running(carrier.Rtp[1]));
            Assert.All(carrier.Rtp, again =>
            {
                Assert.Equal(97, again[1] & 127);
                Assert.Equal(0x05060708u, Source(again));
                Assert.Equal(lost[4..8], again[4..8]);
                Assert.Equal(lost[2..4], again[header..(header + 2)]);
                Assert.Equal(lost[header..], again[(header + 2)..]);
            });
        }

        /// <summary>A packet that still waits in the line was not lost, and
        /// one nobody sent cannot go again.</summary>
        [Fact]
        public void APacketThatNeverLeft_DoesNotGoAgain()
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan());
            sender.SendVideo(Picture(500), MediaClock.Now);
            for (int sequence = 0; sequence < 65536; sequence += 16)
            {
                var nack = Nack(0x01020304, (ushort)sequence);
                nack[14] = nack[15] = 0xff;
                sender.OnRtcp(nack);
            }
            Assert.Empty(carrier.Rtp);
        }

        /// <summary>A request repeated within one round trip left before the
        /// first answer could arrive.</summary>
        [Fact]
        public void ARequestRepeatedWithinARoundTrip_IsAnsweredOnce()
        {
            var history = new SendHistory();
            var packet = new byte[] { 0x80, 96, 0, 7, 1, 2, 3 };
            long now = MediaClock.Second;
            history.Keep(packet, now);
            Assert.True(history.TryTake(7, now, 20 * MediaClock.Millisecond, out var first));
            Assert.Equal(packet, first.ToArray());
            Assert.False(history.TryTake(7, now + 19 * MediaClock.Millisecond, 20 * MediaClock.Millisecond, out _));
            Assert.True(history.TryTake(7, now + 21 * MediaClock.Millisecond, 20 * MediaClock.Millisecond, out _));
            Assert.False(history.TryTake(8, now, 0, out _));
            void Keep(int from, int count, long at) { for (int i = from; i < from + count; i++) history.Keep(new byte[] { 0x80, 96, (byte)(i >> 8), (byte)i }, at); }
            Keep(8, 4095, now + MediaClock.Second / 2);                             // half a second at 80 Mbit/s
            Assert.True(history.TryTake(7, now + MediaClock.Second, 0, out _));
            Keep(4103, 1, now + MediaClock.Second);
            Assert.False(history.TryTake(7, now + 2 * MediaClock.Second, 0, out _));    // too old
        }

        /// <summary>At 400 Mbit/s a second of picture is 40,000 packets. The
        /// history grows while a receiver may still ask for the oldest one, up to
        /// half of what a sequence number tells apart. Over a way of a second it
        /// keeps them for two.</summary>
        [Fact]
        public void TheHistory_GrowsWhileSomebodyMayAsk()
        {
            static void Keep(SendHistory history, int from, int until, long at, long way = 0)
            {
                for (int i = from; i < until; i++) history.Keep([0x80, 96, (byte)(i >> 8), (byte)i], at, way);
            }
            long now = MediaClock.Second;
            var quick = new SendHistory();
            Keep(quick, 0, 20_000, now);
            Assert.All(new ushort[] { 0, 4_096, 19_999 }, n => Assert.True(quick.TryFind(n, out var packet) && Sequence(packet.ToArray()) == n));
            Keep(quick, 20_000, 40_000, now);
            Assert.False(quick.TryFind(40_000 - 32_769, out _));
            Assert.True(quick.TryFind(40_000 - 32_768, out _));

            var far = new SendHistory();
            Keep(far, 0, 4_096, now);
            Keep(far, 4_096, 8_192, now + 3 * MediaClock.Second / 2, MediaClock.Second);
            Assert.True(far.TryFind(0, out _));
            far.Clear();
            Assert.False(far.TryFind(0, out _));
        }

        /// <summary>Nobody can have missed a packet that cannot be there yet. A
        /// receiver on a thin line asks for the end of a picture when nothing comes
        /// for a moment.</summary>
        [Fact]
        public void APacketThatIsStillOnItsWay_DoesNotGoAgain()
        {
            var history = new SendHistory();
            long now = MediaClock.Second, way = 100 * MediaClock.Millisecond;
            history.Keep([0x80, 96, 0, 7, 1], now);
            Assert.False(history.TryTake(7, now + way / 2, way, out _, way * 3 / 4));
            Assert.True(history.TryTake(7, now + way, way, out _, way * 3 / 4));
        }

        /// <summary>A packet that waits to go again is not put in the line a second
        /// time, however long it waits. A round trip after it went it can be asked
        /// for again.</summary>
        [Fact]
        public void APacketThatWaitsToGoAgain_WaitsOnce()
        {
            var history = new SendHistory();
            long now = MediaClock.Second, way = 20 * MediaClock.Millisecond;
            history.Keep([0x80, 96, 0, 7, 1], now);
            Assert.False(history.IsAnswered(7));
            Assert.True(history.TryTake(7, now, way, out _));
            history.Waits(7);
            Assert.False(history.TryTake(7, now + 10 * way, way, out _));
            history.Went(7, now + 10 * way);
            Assert.True(history.IsAnswered(7));
            Assert.False(history.TryTake(7, now + 11 * way - 1, way, out _));
            Assert.True(history.TryTake(7, now + 11 * way, way, out _));

            // One that went again by itself, as a copy, is no answer.
            history.Keep([0x80, 96, 0, 8, 1], now);
            history.Went(8, now);
            Assert.False(history.IsAnswered(8));
        }

        /// <summary>A first picture of few bytes does not show how fast a far way
        /// is. So it goes again right behind itself until there are enough. Over a
        /// near way it goes once.</summary>
        [Theory]
        [InlineData(200, 13_500, 15_000)]
        [InlineData(5, 4_000, 4_800)]
        public void ASmallFirstPicture_TellsHowFastAFarWayIs(int way, int least, int most)
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan());
            sender.Rate.Expect(way * MediaClock.Millisecond);
            sender.SendVideo(Picture(4_000), MediaClock.Now);
            sender.Pump(MediaClock.Now);
            Assert.InRange(carrier.Rtp.Sum(p => p.Length + RateControl.Wrapping), least, most);
            Assert.Equal(way > 60, carrier.Rtp.Exists(p => Source(p) == 0x05060708));
            carrier.Rtp.Clear();
            sender.SendVideo(Picture(4_000), MediaClock.Now);                       // the next one goes once
            sender.Pump(MediaClock.Now);
            Assert.All(carrier.Rtp, p => Assert.Equal(0x01020304u, Source(p)));
        }

        /// <summary>When the viewer misses more than the line carries in half a
        /// second, a new key picture is there sooner than all of it. Nothing of what
        /// was asked for goes then, and nothing of it can be asked for
        /// again.</summary>
        [Fact]
        public void TooManyRepairs_MakeRoomForAKeyPicture()
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan());
            long now = MediaClock.Second;
            int wanted = 0;
            (sender.Clock, sender.KeyFrameWanted) = (() => now, () => wanted++);
            sender.SendVideo(Picture(30_000), now);
            sender.Pump(now);
            var sent = carrier.Rtp.ToList();

            // They came at 400 kbit/s.
            var list = sent.Select((p, i) => new PacketArrival(Running(p), true, (uint)((now + i * 1258L * 8 * MediaClock.Second / 400_000) / 2500))).ToArray();
            var report = new byte[1000];
            int length = TransportFeedback.Write(report, 1, 0x01020304, 0, list);
            now += MediaClock.Second;
            sender.OnRtcp(report.AsSpan(0, length));
            Assert.InRange(sender.Rate.Speed, 380_000, 440_000);

            carrier.Rtp.Clear();
            foreach (var packet in sent) sender.OnRtcp(Nack(0x01020304, Sequence(packet)));
            Assert.Equal(1, wanted);
            sender.Pump(now);
            Assert.InRange(carrier.Rtp.Count, 0, 4);
            now += MediaClock.Second;
            carrier.Rtp.Clear();
            sender.OnRtcp(Nack(0x01020304, Sequence(sent[0])));
            sender.Pump(now);
            Assert.Empty(carrier.Rtp);
        }

        /// <summary>A browser gives the places of a torn picture to newer packets
        /// when 2,048 have come since its first one. A repair would come too late
        /// then, so none goes. Who asks a second time has missed it for good and gets
        /// a key picture, and the rate goes down to what there are places for.
        /// Nothing that left before a key picture goes again, because a browser that
        /// has emptied its places would put it where the key picture has to go. A
        /// linked PC gets all it asks for.</summary>
        [Theory]
        [InlineData(2048)]
        [InlineData(0)]
        public void ABrowserWithoutAPlaceForTheRepair_GetsAKeyPicture(int places)
        {
            var carrier = new Carrier { Keeps = places };
            long now = MediaClock.Second;
            int wanted = 0, pictures = 0;
            using var sender = new MediaSender(carrier, Plan(), new RateControl(500_000_000, 500_000_000)) { Clock = () => now, KeyFrameWanted = () => wanted++ };
            void Send()
            {
                sender.SendVideo(Picture(1_100_000), now);
                while (sender.Waiting > 0) sender.Pump(now += MediaClock.Millisecond / 2);
                pictures++;
            }
            int Repairs(int asked)
            {
                var packet = carrier.Rtp.Where(p => Source(p) == 0x01020304).ElementAt(asked);
                int before = carrier.Rtp.Count;
                sender.OnRtcp(Nack(0x01020304, Sequence(packet)));
                sender.Pump(now += 100 * MediaClock.Millisecond);
                return carrier.Rtp.Count - before;
            }
            bool browser = places > 0;
            while (pictures < 3) Send();                                            // of some 940 packets each
            Assert.Equal(2, Repairs(950));
            Assert.Equal((browser ? 0 : 2, 0), (Repairs(930), wanted));
            Assert.InRange(sender.Rate.Target, 480_000_000, 500_000_000);
            Assert.Equal((browser ? 0 : 2, browser ? 1 : 0), (Repairs(930), wanted));
            Assert.InRange(sender.Rate.Target, browser ? 174_000_000 : 480_000_000, browser ? 179_000_000 : 500_000_000);

            sender.OnRtcp(Hex("81ce0002 00000001 01020304"));
            Assert.Equal(1, wanted);
            Send();
            Assert.Equal((browser ? 0 : 2, 1), (Repairs(2_000), wanted));
            Assert.Equal(2, Repairs(3_000));
        }

        /// <summary>Half a picture has left when everything that waits is thrown
        /// away. The next one's first packet has its number all the same, however
        /// long no report has come.</summary>
        /// <param name="half">For how many ms the first one leaves.</param>
        [Theory]
        [InlineData(42)]
        [InlineData(46)]
        public void BehindAPictureThatWasThrownAway_TheFirstPacketHasItsNumber(int half)
        {
            var carrier = new Carrier { ReportsAreShort = true };
            long now = MediaClock.Second;
            using var sender = new MediaSender(carrier, Plan(), new RateControl(20_000_000, 8_000_000)) { Clock = () => now };
            var report = new byte[4000];
            void Told(int from, double mbit)
            {
                var list = carrier.Rtp.Skip(from).Where(p => p[16] == 0x11).Select((p, i) => new PacketArrival(Running(p), true, (uint)((now + (long)(i * 1258 * 8 / mbit * 10)) / 2500))).ToArray();
                now += MediaClock.Second;
                sender.OnRtcp(report.AsSpan(0, TransportFeedback.Write(report, 1, 0x01020304, 0, list)));
            }
            sender.SendVideo(Picture(30_000), now);
            sender.Pump(now);
            Told(0, 4);

            // 700 numbers without a report, and then half a picture.
            for (int i = 0; i < 20; i++)
            {
                sender.SendVideo(Picture(40_000), now += 100 * MediaClock.Millisecond);
                while (sender.Waiting > 0) sender.Pump(now += MediaClock.Millisecond);
            }
            var asked = carrier.Rtp.Where(p => Source(p) == 0x01020304).Select(Sequence).ToList();
            sender.SendVideo(Picture(100_000), now += 100 * MediaClock.Millisecond);
            for (int i = 0; i < half; i++) sender.Pump(now += MediaClock.Millisecond);
            Assert.True(sender.Waiting > 0);
            foreach (ushort sequence in asked) sender.OnRtcp(Nack(0x01020304, sequence));
            Assert.Equal(0, sender.Waiting);

            carrier.Rtp.Clear();
            sender.SendVideo(Picture(20_000), now += 100 * MediaClock.Millisecond);
            while (sender.Waiting > 0) sender.Pump(now += MediaClock.Millisecond);
            Assert.Equal(0x11, carrier.Rtp.First(p => Source(p) == 0x01020304)[16]);
        }

        // ─────────────────────────────────────────────
        //  Reports
        // ─────────────────────────────────────────────

        /// <summary>RFC 3550 6.4.1: a receiver report names the sender report
        /// it answers and how long it waited, which gives the round
        /// trip.</summary>
        [Fact]
        public void AReceiverReport_GivesTheRoundTrip()
        {
            var stream = new RtpStream(0x01020304, 90000, default);
            var b = new byte[200];
            long now = MediaClock.Now;
            int length = stream.WriteReport(b, "padforge", now);
            Assert.Equal(28 + 20, length);
            Assert.Equal((200, 202, 4), (b[1], b[29], b[31]));

            var report = new byte[32];
            report[0] = 0x81;
            report[1] = 201;
            report[3] = 7;
            Hex("01020304").CopyTo(report, 8);
            BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(24), MediaClock.NtpMiddle(now));
            BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(28), 65536 / 20);          // it waited 50 ms
            long trip = Assert.Single(RtcpReader.Read(report, now + 80 * MediaClock.Millisecond).RoundTrips);
            Assert.InRange(trip, 29 * MediaClock.Millisecond, 31 * MediaClock.Millisecond);
        }

        /// <summary>On a still screen without sound the reports are all that
        /// is sent. A viewer that hears nothing for a second takes the way for
        /// broken.</summary>
        [Fact]
        public void AStillScreen_StillReports()
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan());
            long now = MediaClock.Now, end = now + 2 * MediaClock.Second;
            while (now < end) now = sender.Pump(now);
            Assert.Equal(8, carrier.Rtcp.Count);
            Assert.All(carrier.Rtcp, report => Assert.Equal(0x01020304u, BinaryPrimitives.ReadUInt32BigEndian(report.AsSpan(4))));
            sender.SendAudio(new byte[] { 1 }, now);
            carrier.Rtcp.Clear();
            sender.Pump(now);
            Assert.Equal(new[] { 0x01020304u, 0x090a0b0cu }, carrier.Rtcp.Select(report => BinaryPrimitives.ReadUInt32BigEndian(report.AsSpan(4))));
        }

        /// <summary>RFC 4585 6.2.1 and 6.3.1, RFC 5104 4.3.1, RFC 3611 4.4 and
        /// 4.5.</summary>
        [Fact]
        public void WhatAViewerAsksFor_IsRead()
        {
            var said = RtcpReader.Read(Hex("81cd0003 00000001 01020304 fffe8001"), 0);
            Assert.Equal(new (uint, ushort)[] { (0x01020304, 65534), (0x01020304, 65535), (0x01020304, 14) }, said.Lost);
            Assert.True(RtcpReader.Read(Hex("81ce0002 00000001 01020304"), 0).KeyFrame);
            Assert.True(RtcpReader.Read(Hex("84ce0004 00000001 00000000 01020304 01000000"), 0).KeyFrame);
            said = RtcpReader.Read(Hex("80cf0004 00000001 04000002 aabbccdd eeff0011"), 0);
            Assert.False(said.KeyFrame);
            Assert.Equal((1u, 0xccddeeffu), Assert.Single(said.Clocks));
            var b = new byte[24];
            Assert.Equal(24, RtcpWriter.ClockEcho(b, 0x01020304, 1, 0xccddeeff));
            Assert.Equal(Hex("80cf0005 01020304 05000003 00000001 ccddeeff 00000000"), b);
        }

        /// <summary>Several requests for a key frame within 300 ms are one.
        /// The viewer's clock goes straight back.</summary>
        [Fact]
        public void AKeyFrame_IsAskedForOnce()
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan());
            int wanted = 0;
            sender.KeyFrameWanted = () => wanted++;
            for (int i = 0; i < 5; i++) sender.OnRtcp(Hex("81ce0002 00000001 01020304"));
            Assert.Equal(1, wanted);
            sender.OnRtcp(Hex("80cf0004 00000001 04000002 aabbccdd eeff0011"));
            Assert.Equal(Hex("80cf0005 01020304 05000003 00000001 ccddeeff 00000000"), Assert.Single(carrier.Rtcp));
        }

        // ─────────────────────────────────────────────
        //  When each packet arrived
        // ─────────────────────────────────────────────

        /// <summary>draft-holmer-rmcat-transport-wide-cc-extensions-01 3.1, by
        /// hand: base 65534, 24 packets, reference 2 x 64 ms, a run of 3 small
        /// deltas, a one-bit chunk (the draft's first example in 3.1.4), a
        /// two-bit chunk with small, small, large (-1), small.</summary>
        [Fact]
        public void AnArrivalList_IsRead()
        {
            var list = RtcpReader.Read(Hex("8fcd000a 00000001 01020304 fffe0018 00000207 2003 9f1c d640 01 02 03 04 05 06 07 08 09 0a 0b 0c 0d ffff 0e 0000"), 0).Arrivals;
            Assert.Equal((24, 15), (list.Count, list.Count(a => a.Received)));
            Assert.Equal(new PacketArrival(65534, true, 0x201), list[0]);
            Assert.Equal(new PacketArrival(0, true, 0x206), list[2]);
            Assert.False(list[3].Received);
            Assert.Equal(new PacketArrival(2, true, 0x20a), list[4]);
            Assert.Equal((0x24eu, 0x25au, 0x268u), (list[17].Time, list[19].Time, list[20].Time));
            Assert.False(list[23].Received);
        }

        [Fact]
        public void AnArrivalList_IsWrittenAndReadBack()
        {
            var random = new Random(9);
            var packet = new byte[4000];
            for (int round = 0; round < 2000; round++)
            {
                var list = new PacketArrival[random.Next(1, 600)];
                uint time = (uint)random.Next();
                ushort first = (ushort)random.Next(65536);
                for (int i = 0; i < list.Length; i++)
                {
                    bool got = i == 0 || random.Next(10) > 0;
                    if (got && i > 0) time += (uint)random.Next(-3, random.Next(20) == 0 ? 900 : 20);
                    list[i] = new((ushort)(first + i), got, time);
                }
                int length = TransportFeedback.Write(packet, 1, 2, (byte)round, list);
                var back = new List<PacketArrival>();
                TransportFeedback.Read(packet.AsSpan(0, length), back);
                Assert.Equal(list, back);
            }
        }

        /// <summary>Firefox takes the running number on the picture and not on
        /// the sound. A sound packet then takes no number, or the receiver's
        /// list would show a hole for each one, which reads as loss.</summary>
        [Fact]
        public void SoundWithoutTheNumber_TakesNone()
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan(soundIsNumbered: false));
            for (int i = 0; i < 5; i++)
            {
                sender.SendVideo(Picture(100), MediaClock.Now);
                sender.SendAudio(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, MediaClock.Now);
                sender.Pump(MediaClock.Now);
            }
            Assert.Equal(new ushort[] { 0, 1, 2, 3, 4 }, carrier.Rtp.Where(p => Source(p) == 0x01020304).Select(Running));
            Assert.All(carrier.Rtp.Where(p => Source(p) == 0x090a0b0c), p => Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, p[12..]));
        }

        /// <summary>Whatever arrives from the network is read without a fault.
        /// The packets here have a right head and a wrong rest.</summary>
        [Fact]
        public void NoReport_BreaksTheReader()
        {
            var random = new Random(3);
            var junk = new byte[90];
            for (int i = 0; i < 200_000; i++)
            {
                random.NextBytes(junk);
                junk[0] = (byte)(0x80 | junk[0] & 31);
                junk[1] = (byte)(200 + junk[1] % 8);
                junk[2] = 0;
                junk[3] %= 24;
                RtcpReader.Read(junk.AsSpan(0, random.Next(91)), 0);
            }
        }

        // ─────────────────────────────────────────────
        //  Sound
        // ─────────────────────────────────────────────

        /// <summary>Recorded sound of any length becomes 10 ms Opus packets
        /// with the time of their first sample, and sounds the same after the
        /// decoder.</summary>
        [Fact]
        public void Sound_BecomesPacketsOfTenMilliseconds()
        {
            var packets = new List<(byte[] Opus, long Time)>();
            var opus = new RtpOpus((packet, time) => packets.Add((packet.ToArray(), time)));
            var random = new Random(1);
            const long start = 5 * MediaClock.Second;
            int sample = 0;
            while (sample < 48_000)
            {
                var chunk = new float[2 * Math.Min(random.Next(1, 1200), 48_000 - sample)];
                for (int i = 0; i < chunk.Length / 2; i++)
                    chunk[2 * i] = chunk[2 * i + 1] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * (sample + i) / 48_000);
                opus.Push(chunk, start + sample * MediaClock.Second / 48_000);
                sample += chunk.Length / 2;
            }
            Assert.Equal(100, packets.Count);
            for (int i = 0; i < 100; i++) Assert.InRange(packets[i].Time - (start + i * 10 * MediaClock.Millisecond), -10, 10);

            var decoder = OpusCodecFactory.CreateDecoder(48_000, 2);
            var pcm = new float[960];
            double energy = 0;
            foreach (var (packet, _) in packets.Take(50)) Assert.Equal(480, decoder.Decode(packet, pcm, 480));
            foreach (var (packet, _) in packets.Skip(50))
            {
                decoder.Decode(packet, pcm, 480);
                energy += pcm.Sum(s => s * s) / 960;
            }
            Assert.InRange(Math.Sqrt(energy / 50), 0.33, 0.37);                    // a sine of 0.5 has an effective value of 0.354
        }

        /// <summary>The timestamps count samples, and follow the clock after a
        /// pause.</summary>
        [Fact]
        public void SoundTimestamps_CountSamples()
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan());
            long time = MediaClock.Now;
            for (int i = 0; i < 3; i++) sender.SendAudio(new byte[] { 1 }, time + i * 10 * MediaClock.Millisecond + i * 1000);          // a little late each
            sender.SendAudio(new byte[] { 1 }, time + 2 * MediaClock.Second);
            var stamps = carrier.Rtp.Select(p => BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(4))).ToList();
            Assert.Equal(new uint[] { 0, 480, 960 }, stamps.Take(3).Select(s => s - stamps[0]));
            Assert.InRange(stamps[3] - stamps[0], 95_980u, 96_000u);
        }

        /// <summary>A thin line gets 40 ms in one packet and a fifth of the bits, or
        /// a quarter of them for a linked PC. One with an older PadForge gets 10 ms in
        /// each. Every kind sounds as loud as the PC.</summary>
        [Theory]
        [InlineData(SoundKind.Full, 480, 128)]
        [InlineData(SoundKind.Thin, 1920, 24)]
        [InlineData(SoundKind.ThinJoined, 1920, 32)]
        [InlineData(SoundKind.ThinSingle, 480, 32)]
        public void EveryKindOfSound_HasItsLengthAndItsBits(SoundKind kind, int samples, int kbit)
        {
            var packets = new List<(byte[] Opus, long Time)>();
            var opus = new RtpOpus((packet, time) => packets.Add((packet.ToArray(), time)), kind);
            var sound = new float[2 * 96_000];
            for (int i = 0; i < 96_000; i++) sound[2 * i] = sound[2 * i + 1] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * i / 48_000);
            for (int i = 0; i < 200; i++) opus.Push(sound.AsSpan(i * 960, 960), i * 10 * MediaClock.Millisecond);

            Assert.All(packets, p => Assert.Equal(samples, RtpOpus.SamplesIn(p.Opus)));
            Assert.Equal(96_000 / samples, packets.Count);
            Assert.InRange(packets.Sum(p => p.Opus.Length) * 8 / 2.0 / 1000, 0.3 * kbit, 1.15 * kbit);
            Assert.Equal(samples * MediaClock.Second / 48_000, packets[1].Time - packets[0].Time);
            var decoder = OpusCodecFactory.CreateDecoder(48_000, 2);
            var pcm = new float[2 * samples];
            double energy = 0;
            foreach (var (packet, _) in packets)
            {
                Assert.Equal(samples, decoder.Decode(packet, pcm, samples));
                energy = energy * 0.5 + pcm.Sum(s => s * s) / pcm.Length * 0.5;
            }
            Assert.InRange(Math.Sqrt(energy), 0.32, 0.38);                          // a sine of 0.5 has an effective value of 0.354
        }

        /// <summary>Four frames in one packet are the same four frames as in
        /// packets of their own, which a linked PC takes apart again.</summary>
        [Fact]
        public void JoinedSound_IsTheSameSound()
        {
            List<(byte[] Opus, long Time)> Made(SoundKind kind)
            {
                var packets = new List<(byte[], long)>();
                var opus = new RtpOpus((packet, time) => packets.Add((packet.ToArray(), time)), kind);
                var random = new Random(4);
                var sound = Enumerable.Range(0, 2 * 48_000).Select(i => (float)(0.3 * Math.Sin(i / 2 * 0.05) * (i / 2 / 9_600 % 2) + 0.05 * random.NextDouble())).ToArray();
                opus.Push(sound, MediaClock.Second);
                return packets;
            }
            var joined = Made(SoundKind.ThinJoined);
            var single = Made(SoundKind.ThinSingle);
            Assert.Equal((25, 100), (joined.Count, single.Count));
            for (int i = 0; i < 25; i++)
            {
                var taken = OpusPacketInfo.ParseOpusPacket(joined[i].Opus);
                Assert.Equal(single.Skip(4 * i).Take(4).Select(p => p.Opus[1..]), taken.Frames);
                Assert.All(single.Skip(4 * i).Take(4), p => Assert.Equal(joined[i].Opus[0] & ~3, p.Opus[0]));
                Assert.Equal(single[4 * i].Time, joined[i].Time);
            }
        }

        /// <summary>When the encoder goes over to another way of coding, the frames
        /// before that are a packet of their own. An empty frame and the longest one
        /// fit.</summary>
        [Fact]
        public void AnotherCoding_BeginsAnotherPacket()
        {
            var packets = new List<(byte[] Opus, long Time)>();
            var joiner = new OpusJoiner((packet, time) => packets.Add((packet.ToArray(), time)));
            byte[] Frame(byte coding, int bytes) => [coding, .. Enumerable.Range(1, bytes).Select(b => (byte)b)];
            int[] lengths = [40, 0, OpusJoiner.MostFrame, 7, 12, 13, OpusJoiner.MostFrame, OpusJoiner.MostFrame, OpusJoiner.MostFrame, OpusJoiner.MostFrame];
            byte[] codings = [0xF4, 0xF4, 0xF4, 0xF4, 0xF4, 0xF4, 0xD4, 0xD4, 0xD4, 0xD4];           // 10 ms each, the second with a narrower sound
            for (int i = 0; i < lengths.Length; i++) joiner.Add(Frame(codings[i], lengths[i]), 10 * i);

            Assert.Equal([0L, 40, 60], packets.Select(p => p.Time));
            Assert.Equal([0xF7, 0xF7, 0xD7], packets.Select(p => (int)p.Opus[0]));
            Assert.Equal([1920, 960, 1920], packets.Select(p => RtpOpus.SamplesIn(p.Opus)));
            var frames = packets.SelectMany(p => OpusPacketInfo.ParseOpusPacket(p.Opus).Frames).ToList();
            Assert.Equal(lengths.Select(bytes => Frame(0, bytes)[1..]), frames);
        }

        /// <summary>When the sound changes its kind, the first packet of the new
        /// one begins where the last one ended. The clock that gives the times is
        /// some milliseconds late now and then, and right again with the next
        /// packet. No packet stays behind for that.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(9)]
        [InlineData(19)]
        public void AnotherKindOfSound_BeginsWhereTheLastOneEnded(int late)
        {
            var carrier = new Carrier();
            using var sender = Sender(carrier, Plan());
            long time = MediaClock.Now;
            sender.SendAudio(new byte[] { 1 }, time + late * MediaClock.Millisecond, 1920);
            for (int i = 4; i < 8; i++) sender.SendAudio(new byte[] { 1 }, time + i * 10 * MediaClock.Millisecond);
            sender.SendAudio(new byte[] { 1 }, time + 80 * MediaClock.Millisecond, 1920);
            var stamps = carrier.Rtp.Select(p => BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(4))).ToList();
            Assert.Equal(new uint[] { 0, 1920, 2400, 2880, 3360, 3840 }, stamps.Select(s => s - stamps[0]));
        }

        /// <summary>A line of fewer than 700 kbit/s has the thin sound. One that
        /// carries more than twice as much for five seconds has the full one
        /// back.</summary>
        [Theory]
        [InlineData(SoundKind.Thin, 30_000)]
        [InlineData(SoundKind.ThinJoined, 40_000)]
        [InlineData(SoundKind.ThinSingle, 50_000)]
        public void TheSound_FollowsTheRate(SoundKind thin, int share)
        {
            var carrier = new Carrier();
            using var sender = new MediaSender(carrier, Plan(), new RateControl(20_000_000, 500_000));
            long now = MediaClock.Second;
            sender.Clock = () => now;
            void Hear(double seconds)
            {
                for (long end = now + (long)(seconds * MediaClock.Second); now < end; now += 10 * MediaClock.Millisecond) sender.SendAudio(new byte[] { 1 }, now);
            }
            Assert.Equal((SoundKind.Full, 0), (sender.Sound, sender.Rate.Sound));       // nobody hears it
            sender.Hears(true, thin);
            Assert.Equal((thin, share), (sender.Sound, sender.Rate.Sound));
            Hear(8);
            Assert.Equal(thin, sender.Sound);
            sender.Hears(false, thin);
            Assert.Equal(0, sender.Rate.Sound);

            using var fast = new MediaSender(carrier, Plan(), new RateControl(20_000_000, 8_000_000)) { Clock = () => now };
            fast.Hears(true, thin);
            Assert.Equal((SoundKind.Full, 150_000), (fast.Sound, fast.Rate.Sound));
        }

        // ─────────────────────────────────────────────
        //  The thread
        // ─────────────────────────────────────────────

        /// <summary>A picture leaves as soon as it is there, and the thread
        /// ends with the viewer.</summary>
        [Fact]
        public void ThePicture_LeavesByItself()
        {
            var carrier = new Carrier();
            var sender = Sender(carrier, Plan());
            sender.Start();
            sender.SendVideo(Picture(3_000), MediaClock.Now);
            Assert.True(SpinWait.SpinUntil(() => { lock (carrier.Rtp) return carrier.Rtp.Count == 3 && carrier.Rtcp.Count > 0; }, 5000));
            sender.Dispose();
            Thread.Sleep(50);
            lock (carrier.Rtp) carrier.Rtp.Clear();
            sender.SendVideo(Picture(3_000), MediaClock.Now);
            Thread.Sleep(400);
            lock (carrier.Rtp) Assert.Empty(carrier.Rtp);
        }

        /// <summary>A wait ends at its time and not a tick of the ordinary
        /// clock later, and at once when it is woken.</summary>
        [Fact]
        public void AWait_EndsOnTimeOrWhenWoken()
        {
            using var wait = new MediaWait();
            var late = new List<double>();
            for (int i = 0; i < 40; i++)
            {
                long until = MediaClock.Now + 3 * MediaClock.Millisecond;
                wait.Until(until);
                late.Add((MediaClock.Now - until) / (double)MediaClock.Millisecond);
            }
            late.Sort();
            Assert.True(late[0] > -0.1);
            Assert.True(late[10] < 5, $"a quarter of the waits ended {late[10]:F1} ms late or more");
            var woken = System.Diagnostics.Stopwatch.StartNew();
            wait.Wake();
            wait.Until(MediaClock.Now + 20 * MediaClock.Second);
            Assert.True(woken.Elapsed.TotalSeconds < 10);
        }

        /// <summary>A wait ends too for as long as something else is set, such as
        /// the event a graphics card sets when it has finished.</summary>
        [Fact]
        public void AWait_EndsWithAnEventToo()
        {
            using var done = new ManualResetEvent(true);
            using var wait = new MediaWait(done);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 3; i++) wait.Until(MediaClock.Now + 20 * MediaClock.Second);
            Assert.True(clock.Elapsed.TotalSeconds < 10);
            done.Reset();
            long until = MediaClock.Now + 3 * MediaClock.Millisecond;
            wait.Until(until);
            Assert.True(MediaClock.Now > until - MediaClock.Millisecond / 10);
        }
    }
}
