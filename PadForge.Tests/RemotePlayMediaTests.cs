using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Concentus;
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
        /// travel.</summary>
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
                    if (type <= 34) units.Add(unit);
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
            history.Keep(packet);
            long now = MediaClock.Second;
            Assert.True(history.TryTake(7, now, 20 * MediaClock.Millisecond, out var first));
            Assert.Equal(packet, first.ToArray());
            Assert.False(history.TryTake(7, now + 19 * MediaClock.Millisecond, 20 * MediaClock.Millisecond, out _));
            Assert.True(history.TryTake(7, now + 21 * MediaClock.Millisecond, 20 * MediaClock.Millisecond, out _));
            Assert.False(history.TryTake(8, now, 0, out _));
            for (int i = 0; i < 2048; i++) history.Keep(new byte[] { 0x80, 96, (byte)((i + 8) >> 8), (byte)(i + 8) });
            Assert.False(history.TryTake(7, now + MediaClock.Second, 0, out _));    // too old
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
