using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PadForge.Engine;
using PadForge.Engine.RemoteLink;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>Lists of shared devices that one packet does not hold. The
    /// network cuts up a datagram of more than 1,472 bytes, and there are
    /// routers that pass no part of such a one on.</summary>
    public partial class LinkServerTests
    {
        private const int WholeList = (int)LinkMessageType.DeviceList, ListPiece = 11, OnePacket = 1472;
        /// <summary>The most a message of the link has before it is sealed when one packet of every network takes it.</summary>
        private const int LongestWhole = 1191;
        private static readonly byte[] ReadsPieces = { 1, 0, 1, 1 };

        /// <summary>Controllers as a PC shares them. The first one is the one of <see cref="PadInfo"/>. A slot belongs to one device for
        /// as long as the link lasts, so the others of each <paramref name="id"/> begin at a slot of their own.</summary>
        private static RemotePeerDeviceInfo[] Pads(int count, int serial = 200, string id = "pad", int slot = 0)
            => Enumerable.Range(0, count).Select(i => new RemotePeerDeviceInfo
            {
                PeerLocalDeviceId = (i == 0 ? "pad" : id) + i, Slot = (byte)(i == 0 ? 0 : slot + i), Name = "Pad " + i, VendorId = 0x054C, ProductId = 0x0CE6,
                NumAxes = 6, NumButtons = 17, NumHats = 1, HasRumble = true, Online = true, InputDeviceType = InputDeviceType.Gamepad,
                SerialNumber = new string('s', serial),
            }).ToArray();

        private static byte[] ListOf(RemotePeerDeviceInfo[] pads) => LinkConnection.EncodeDeviceList(pads, tailBudget: LinkConnection.MaxListPayload);

        private static string[] Ids(RemotePeerDeviceInfo[] pads) => pads.Select(pad => pad.PeerLocalDeviceId).ToArray();

        /// <summary>The ids of the other PC's devices that a server has now.</summary>
        private static string[] Has(LinkServer server)
            => ((ConcurrentDictionary<byte, RemotePeerDevice>)Field(OnlyConnection(server), "RemoteDevices")).ToArray()
                .OrderBy(device => device.Key).Select(device => device.Value.Info.PeerLocalDeviceId).ToArray();

        /// <summary>A list in pieces as they are on the wire: the list's number, which piece it is, how many there are, and its bytes.</summary>
        private static byte[][] InPieces(byte[] list, uint number)
        {
            byte[][] parts = list.Chunk(LongestWhole - 6).ToArray();
            return parts.Select((part, i) => OnePiece(number, i, parts.Length, part)).ToArray();
        }

        private static byte[] OnePiece(uint number, int which, int count, byte[] part)
            => [.. BitConverter.GetBytes(number), (byte)which, (byte)count, .. part];

        /// <summary>A message as the server's connection seals it. Each one is newer than the one before it.</summary>
        private static byte[] SealedBy(LinkServer server, byte[] payload)
            => ((LinkSession)Field(OnlyConnection(server), "DataSession")).Seal((LinkMessageType)ListPiece, 0, 0, payload);

        /// <summary>Opens what is sent to this server, beside the server itself.</summary>
        private static LinkSession Beside(LinkServer server)
        {
            object session = Field(OnlyConnection(server), "DataSession");
            return new LinkSession((byte[])Field(session, "_key"), (uint)Field(session, "_recvSalt") == 1);
        }

        /// <summary>Hands datagrams to a server in the order in which the test wants them.</summary>
        private static void Hand(LinkServer server, params byte[][] datagrams)
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            foreach (byte[] datagram in datagrams) socket.SendTo(datagram, new IPEndPoint(IPAddress.Loopback, server.Port));
        }

        private static async Task HasAsync(LinkServer server, RemotePeerDeviceInfo[] pads, LinkServer from)
            => Assert.True(await WaitUntil(() => Has(server).SequenceEqual(Ids(pads)), 5000),
                $"has {string.Join(' ', Has(server))}. " + Traffic(("from", from), ("to", server)));

        /// <summary>Whether the PC that a server is linked with reads it, as the frames for its devices ask.</summary>
        private static bool ReadsWavePlacement(LinkServer server)
            => ((LinkConnectionLifetime)Field(OnlyConnection(server), "Lifetime")).PeerReadsWavePlacement;

        /// <summary>Versions with fewer capability bytes, or with more, link as before. The one that says that it reads pieces gets a long
        /// list in pieces, and every other one gets the bytes it always got. The one that knows Remote Play runs 7.0.0 or later, which reads
        /// the steady force that a wave swings around.</summary>
        [Theory]
        [InlineData(new byte[0], false, false)]
        [InlineData(new byte[] { 1, 0 }, false, false)]
        [InlineData(new byte[] { 1, 0, 1 }, true, false)]
        [InlineData(new byte[] { 1, 0, 1, 0 }, true, false)]
        [InlineData(new byte[] { 1, 0, 1, 1 }, true, true)]
        [InlineData(new byte[] { 1, 0, 0, 1 }, false, true)]
        [InlineData(new byte[] { 1, 0, 1, 2, 9, 255, 7 }, true, true)]
        public async Task ALongList_GoesInPieces_OnlyToAPeerThatReadsThem(byte[] capabilities, bool playsRemotely, bool readsPieces)
        {
            using var a = PlayServer(ReadsPieces);
            using var b = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true, capabilities);
            await LinkAsync(a, b);
            Assert.Equal(playsRemotely, a.KnowsRemotePlay(a.ConnectedFingerprints()[0]));
            Assert.Equal(playsRemotely, b.KnowsRemotePlay(b.ConnectedFingerprints()[0]));
            Assert.Equal((playsRemotely, true), (ReadsWavePlacement(a), ReadsWavePlacement(b)));
            var reader = Beside(b);
            var sent = new ConcurrentQueue<byte[]>();
            using var between = new Between(a, b);
            between.Copies = (datagram, fromA) =>
            {
                if (fromA && datagram[0] >> 4 is WholeList or ListPiece) sent.Enqueue(datagram);
                return 1;
            };
            var pads = Pads(12);
            a.PushDeviceList(pads);
            await HasAsync(b, pads, a);

            byte[] list = ListOf(pads);
            Assert.InRange(list.Length, OnePacket, 5000);
            var opened = sent.Select(datagram =>
            {
                Assert.True(reader.Open(datagram, out var type, out byte slot, out _, out byte[] payload));
                Assert.Equal((0, datagram.Length - 30), (slot, payload.Length));
                return ((int)type, payload);
            }).ToArray();
            if (readsPieces)
            {
                Assert.Equal(InPieces(list, 1).Select(piece => (ListPiece, piece)), opened);
                // Every way of IPv6 takes a packet of 1,280 bytes, and 48 of them are its headers.
                Assert.All(sent, datagram => Assert.InRange(datagram.Length, 1, 1280 - 48));
            }
            else Assert.Equal([(WholeList, list)], opened);
        }

        /// <summary>A calibration that comes with a later list reaches the copy the other PC already has.</summary>
        [Fact]
        public async Task ABoardsCalibration_ReachesTheCopyOfTheOtherPc()
        {
            const string calibration = "07BC118B06BA46520E6E18790D5D4D4C152E1F7114075451";
            using var a = PlayServer(ReadsPieces);
            using var b = PlayServer(ReadsPieces);
            await LinkAsync(a, b);
            var list = Pads(2, 17);
            a.PushDeviceList(list);
            await HasAsync(b, list, a);
            var copies = ((ConcurrentDictionary<byte, RemotePeerDevice>)Field(OnlyConnection(b), "RemoteDevices")).Values
                .OrderBy(copy => copy.LinkSlot).Cast<ISdlInputDevice>().ToArray();
            Assert.All(copies, copy => Assert.Null(copy.BalanceCalibration));

            list[1].BalanceCalibration = calibration;
            a.PushDeviceList(list);
            Assert.True(await WaitUntil(() => copies[1].BalanceCalibration == calibration, 5000), Traffic(("from", a), ("to", b)));
            Assert.Null(copies[0].BalanceCalibration);
        }

        /// <summary>A list that one packet holds goes byte for byte as before, up to the last byte that fits.</summary>
        [Fact]
        public async Task AShortList_GoesWhole()
        {
            using var a = PlayServer(ReadsPieces);
            using var b = PlayServer(ReadsPieces);
            await LinkAsync(a, b);
            var reader = Beside(b);
            var sent = new ConcurrentQueue<byte[]>();
            using var between = new Between(a, b);
            between.Copies = (datagram, fromA) =>
            {
                if (fromA && datagram[0] >> 4 is WholeList or ListPiece) sent.Enqueue(datagram);
                return 1;
            };
            // Three controllers as they come, and five whose names fill the packet to its last byte.
            var short3 = Pads(3, 17);
            var full5 = Pads(5, 100);
            full5[4].Name += new string('n', LongestWhole - ListOf(full5).Length);
            Assert.Equal(LongestWhole, ListOf(full5).Length);
            foreach (var pads in new[] { short3, full5 })
            {
                sent.Clear();
                a.PushDeviceList(pads);
                await HasAsync(b, pads, a);
                Assert.True(reader.Open(Assert.Single(sent), out var type, out byte slot, out _, out byte[] payload));
                Assert.Equal((LinkMessageType.DeviceList, 0), (type, slot));
                Assert.Equal(ListOf(pads), payload);
            }
        }

        /// <summary>One byte more than a packet holds takes two.</summary>
        [Fact]
        public async Task AListOneByteTooLong_GoesInTwoPieces()
        {
            using var a = PlayServer(ReadsPieces);
            using var b = PlayServer(ReadsPieces);
            await LinkAsync(a, b);
            using var between = new Between(a, b);
            var pads = Pads(5, 100);
            pads[4].Name += new string('n', LongestWhole + 1 - ListOf(pads).Length);
            Assert.Equal(LongestWhole + 1, ListOf(pads).Length);
            a.PushDeviceList(pads);
            await HasAsync(b, pads, a);
            Assert.Equal((0, 2), (between.Kinds.GetValueOrDefault(WholeList), between.Kinds.GetValueOrDefault(ListPiece)));
        }

        /// <summary>Over a way that passes no datagram on that one packet does not hold, a long list arrives, and its pieces come in any order.</summary>
        [Fact]
        public async Task ALongList_Arrives_InAnyOrder()
        {
            using var a = PlayServer(ReadsPieces);
            using var b = PlayServer(ReadsPieces);
            await LinkAsync(a, b);
            var held = new ConcurrentQueue<byte[]>();
            int cutUp = 0;
            using var between = new Between(a, b);
            between.Copies = (datagram, fromA) =>
            {
                if (datagram.Length > OnePacket) { Interlocked.Increment(ref cutUp); return 0; }
                if (!fromA || datagram[0] >> 4 != ListPiece) return 1;
                held.Enqueue(datagram);
                return 0;
            };
            var dice = new Random(5);
            for (int round = 0; round < 30; round++)
            {
                held.Clear();
                var pads = Pads(10 + round % 7);
                a.PushDeviceList(pads);
                int pieces = (ListOf(pads).Length + LongestWhole - 7) / (LongestWhole - 6);
                Assert.True(await WaitUntil(() => held.Count == pieces, 5000), $"{held.Count} of {pieces} pieces, {cutUp} datagrams cut up");
                byte[][] order = held.ToArray();
                dice.Shuffle(order);
                Hand(b, order[..^1]);
                if (round == 0)
                {
                    await Task.Delay(100);
                    Assert.Equal(["pad0"], Has(b));                    // nothing of a list counts before all of it is there
                }
                Hand(b, order[^1]);
                await HasAsync(b, pads, a);
            }
            Assert.Equal(0, cutUp);
        }

        /// <summary>The program sends its list again every two seconds. The pieces of an unchanged one add up, so none of the sendings has to
        /// arrive complete, and the pieces of two lists never do.</summary>
        [Fact]
        public async Task ALostPiece_ComesWithALaterSending()
        {
            using var a = PlayServer(ReadsPieces);
            using var b = PlayServer(ReadsPieces);
            await LinkAsync(a, b);
            int came = 0;
            Func<int, bool> lost = _ => false;
            using var between = new Between(a, b);
            between.Copies = (datagram, fromA) => datagram.Length > OnePacket
                || fromA && datagram[0] >> 4 == ListPiece && Volatile.Read(ref lost)(Interlocked.Increment(ref came) - 1) ? 0 : 1;
            async Task Push(RemotePeerDeviceInfo[] pads, Func<int, bool> loses)
            {
                int pieces = InPieces(ListOf(pads), 1).Length, opened = b.DiagDatagramsOpened, passed = Enumerable.Range(0, pieces).Count(i => !loses(i));
                Assert.InRange(pieces, 3, 10);
                Volatile.Write(ref lost, loses);
                Volatile.Write(ref came, 0);
                a.PushDeviceList(pads);
                Assert.True(await WaitUntil(() => Volatile.Read(ref came) == pieces && b.DiagDatagramsOpened >= opened + passed, 5000),
                    $"{came} of {pieces} pieces sent. " + Traffic(("a", a), ("b", b)));
                await Task.Delay(50);
            }
            var pads = Pads(12);
            await Push(pads, i => i % 2 == 0);
            Assert.Equal(["pad0"], Has(b));
            await Push(pads, i => i % 2 == 1);
            await HasAsync(b, pads, a);

            // Two lists of one length. What the first one lacks is not taken from the second.
            RemotePeerDeviceInfo[] first = Pads(12, id: "one"), second = Pads(12, id: "two");
            Assert.Equal(ListOf(first).Length, ListOf(second).Length);
            await Push(first, i => i == 0);
            await Push(second, i => i == 1);
            await HasAsync(b, pads, a);
            await Push(second, i => i != 1);
            await HasAsync(b, second, a);
            // And back to the first one, which is a new list by now.
            await Push(first, i => i > 0);
            await HasAsync(b, second, a);
            await Push(first, i => i == 0);
            await HasAsync(b, first, a);
        }

        /// <summary>A newer list takes the place of an older one that lacks a piece, and what comes late of the older one changes nothing.</summary>
        [Fact]
        public async Task ANewerList_WinsOverAnOlderUnfinishedOne()
        {
            using var a = PlayServer(ReadsPieces);
            using var b = PlayServer(ReadsPieces);
            var arrived = new ConcurrentQueue<string>();
            b.DeviceConnected += device => arrived.Enqueue(device.Info.PeerLocalDeviceId);
            await LinkAsync(a, b);
            byte[][] Sealed(RemotePeerDeviceInfo[] pads, uint number) => InPieces(ListOf(pads), number).Select(piece => SealedBy(a, piece)).ToArray();

            // The newer one in pieces.
            var two = Pads(12, id: "two", slot: 40);
            var older = Sealed(Pads(12, id: "one", slot: 20), 1);
            Hand(b, older[1..]);
            Hand(b, Sealed(two, 2));
            await HasAsync(b, two, a);
            Hand(b, older[0]);

            // The newer one whole. The older one is complete after it.
            var four = Pads(4, id: "four", slot: 80);
            older = Sealed(Pads(12, id: "three", slot: 60), 3);
            Hand(b, older[1..]);
            a.PushDeviceList(four);
            await HasAsync(b, four, a);
            Hand(b, older[0]);

            // One that begins in the middle of another.
            var six = Pads(12, id: "six", slot: 120);
            older = Sealed(Pads(12, id: "five", slot: 100), 4);
            var newer = Sealed(six, 5);
            Assert.Equal((3, 3), (older.Length, newer.Length));
            Hand(b, older[0], newer[0], older[1], newer[2], older[2], newer[1]);
            await HasAsync(b, six, a);
            Assert.Contains("two1", arrived);
            Assert.DoesNotContain("one1", arrived);
            Assert.DoesNotContain("three1", arrived);
            Assert.DoesNotContain("five1", arrived);
        }

        /// <summary>What no list was cut into is dropped and leaves nothing behind, and neither does a list that cannot be read.</summary>
        [Fact]
        public async Task PiecesThatMakeNoSense_AreDropped()
        {
            using var a = PlayServer(ReadsPieces);
            using var b = PlayServer(ReadsPieces);
            await LinkAsync(a, b);
            const int full = LongestWhole - 6;
            // All of a higher number. One that counted would shut out the list that comes after them.
            var wrong = new List<byte[]> { Array.Empty<byte>(), new byte[] { 9 }, OnePiece(9, 0, 2, Array.Empty<byte>())[..5] };
            foreach (var (which, count, size) in new[]
            {
                (0, 0, full), (0, 1, full), (0, 1, 10), (0, 57, full), (0, 255, full), (2, 2, 10), (2, 2, full), (200, 2, full),
                (0, 2, 0), (0, 2, full - 1), (0, 2, full + 1), (1, 2, 0), (1, 2, full + 1), (1, 2, 60_000),
            })
                wrong.Add(OnePiece(9, which, count, new byte[size]));
            int opened = b.DiagDatagramsOpened;
            Hand(b, wrong.Select(piece => SealedBy(a, piece)).ToArray());
            Assert.True(await WaitUntil(() => b.DiagDatagramsOpened >= opened + wrong.Count, 5000), Traffic(("a", a), ("b", b)));
            Hand(b, InPieces(ListOf(Pads(12)), 1).Select(piece => SealedBy(a, piece)).ToArray());
            await HasAsync(b, Pads(12), a);

            // Pieces that fit together, and are no list.
            b.DiagLastError = null;
            Hand(b, InPieces(Enumerable.Repeat((byte)255, 3000).ToArray(), 2).Select(piece => SealedBy(a, piece)).ToArray());
            Assert.True(await WaitUntil(() => b.DiagLastError != null, 5000));
            Assert.StartsWith("devlist-recv: ", b.DiagLastError);
            // Longer than a list may be. It fills what the server puts aside, so the list after it goes out until it is there.
            Hand(b, InPieces(new byte[56 * full], 3).Select(piece => SealedBy(a, piece)).ToArray());
            Assert.True(await WaitUntil(() =>
            {
                Hand(b, InPieces(ListOf(Pads(13)), 4).Select(piece => SealedBy(a, piece)).ToArray());
                return Has(b).SequenceEqual(Ids(Pads(13)));
            }, 5000), Traffic(("a", a), ("b", b)));
        }

        /// <summary>The program takes its time with a new device. The input of the others goes on meanwhile, and what waits is bounded.</summary>
        [Fact]
        public async Task InputGoesOn_WhileTheProgramTakesALongListIn()
        {
            using var a = PlayServer(ReadsPieces);
            using var b = PlayServer(ReadsPieces);
            using var goOn = new ManualResetEventSlim();
            RemotePeerDevice pad = null;
            int waits = 0;
            b.DeviceConnected += device =>
            {
                if (device.Info.PeerLocalDeviceId == "pad0") pad = device;
                else if (Interlocked.Increment(ref waits) == 1) goOn.Wait(10_000);
            };
            await LinkAsync(a, b);
            try
            {
                a.PushDeviceList(Pads(12));
                Assert.True(await WaitUntil(() => Volatile.Read(ref waits) == 1, 5000), Traffic(("a", a), ("b", b)));
                var state = CustomInputStateCodec.CreateNeutral();
                for (int i = 1; i <= 20; i++)
                {
                    state.Axis[0] = 1000 * i;
                    a.PushLocalFrame(0, state, new CustomInputStateCodec.Caps(false, false), (ulong)i);
                    Assert.True(await WaitUntil(() => pad.GetCurrentState().Axis[0] == 1000 * i, 2000), "input waits. " + Traffic(("a", a), ("b", b)));
                }
                // Three hundred pieces of other lists. The longest list has 56.
                int opened = b.DiagDatagramsOpened;
                for (uint i = 0; i < 100; i++)
                {
                    Hand(b, InPieces(ListOf(Pads(10)), 10 + i)[..3].Select(piece => SealedBy(a, piece)).ToArray());
                    if (i % 10 == 9) Assert.True(await WaitUntil(() => b.DiagDatagramsOpened >= opened + 3 * (i + 1), 5000));
                }
                Assert.Equal(56, ((ICollection)Field(Field(OnlyConnection(b), "ListPieces"), "_came")).Count);
            }
            finally { goOn.Set(); }
            Assert.True(await WaitUntil(() => Volatile.Read(ref waits) >= 11, 5000));
            Hand(b, InPieces(ListOf(Pads(13)), 1000).Select(piece => SealedBy(a, piece)).ToArray());
            await HasAsync(b, Pads(13), a);
        }

        /// <summary>The longest list has 56 pieces, and they go in one burst. What the socket has no room for comes with a later sending.</summary>
        [Fact]
        public async Task TheLongestList_GoesBothWays()
        {
            using var a = PlayServer(ReadsPieces);
            using var b = PlayServer(ReadsPieces);
            await LinkAsync(a, b);
            var pads = Pads(200, 280);
            pads[199].Name += new string('n', LinkConnection.MaxListPayload - ListOf(pads).Length);
            Assert.Equal(LinkConnection.MaxListPayload, ListOf(pads).Length);
            Assert.Equal(56, InPieces(ListOf(pads), 1).Length);
            for (int sending = 0; sending < 10 && !(Has(a).Length == 200 && Has(b).Length == 200); sending++)
            {
                a.PushDeviceList(pads);
                b.PushDeviceList(pads);
                await Task.Delay(200);
            }
            await HasAsync(b, pads, a);
            await HasAsync(a, pads, b);
            Assert.InRange(a.DiagDatagramsSent, 56, int.MaxValue);     // in pieces, that is
        }

        /// <summary>A way for datagrams that passes none on that one packet does not hold, unless it is told to.</summary>
        private sealed class Narrow(IDatagramTransport way, int passes) : IDatagramTransport
        {
            /// <summary>What was sent, retransmissions included.</summary>
            public readonly ConcurrentQueue<byte[]> Sent = new();
            public Action<byte[]> OnDatagram { get => way.OnDatagram; set => way.OnDatagram = value; }

            public Task SendAsync(byte[] datagram, CancellationToken ct)
            {
                Sent.Enqueue(datagram);
                return datagram.Length > passes ? Task.CompletedTask : way.SendAsync(datagram, ct);
            }

            /// <summary>The lengths of the messages that carried the list, by the kind that their second byte names: 1 whole, 2 in pieces.</summary>
            public (int Kind, int Length)[] Lists => Sent.Where(d => d[0] == UdpControlChannel.TagData && d.Length > 40 && d[9] == 0x11)
                .Select(d => ((int)d[10], d.Length - 9 - 30)).Distinct().ToArray();
        }

        /// <summary>Two PCs that link over a punched way, each with its devices and its capability bytes.</summary>
        private static async Task<(string[] A, string[] B, Narrow FromA, Narrow FromB)> LinkOverUdp(RemotePeerDeviceInfo[] padsA, byte[] capsA,
            RemotePeerDeviceInfo[] padsB, byte[] capsB, int passes, int timeoutMs)
        {
            var (simA, simB) = SimTransport.Pair(0, 5);
            var (fromA, fromB) = (new Narrow(simA, passes), new Narrow(simB, passes));
            using var a = new UdpControlChannel(fromA, TimeSpan.FromMilliseconds(200));
            using var b = new UdpControlChannel(fromB, TimeSpan.FromMilliseconds(200));
            var (idsA, idsB) = await LinkOver(a, padsA, capsA, b, padsB, capsB, timeoutMs);
            return (idsA, idsB, fromA, fromB);
        }

        /// <summary>The handshake over two ends of a channel, and the ids of the other PC's devices that each end has then.</summary>
        private static async Task<(string[] A, string[] B)> LinkOver(ILinkControlChannel a, RemotePeerDeviceInfo[] padsA, byte[] capsA,
            ILinkControlChannel b, RemotePeerDeviceInfo[] padsB, byte[] capsB, int timeoutMs)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var ends = await Task.WhenAll(
                LinkConnection.RunInitiatorAsync(a, PeerIdentity.Generate(), new PeerTrustStore(), padsA, capsA, _ => true, "", cts.Token),
                LinkConnection.RunResponderAsync(b, PeerIdentity.Generate(), new PeerTrustStore(), padsB, capsB, _ => true, "", cts.Token));
            string[] Ids(LinkConnectionResult end) => end.RemoteDevices.Select(device => device.Info.PeerLocalDeviceId).ToArray();
            return (Ids(ends[0]), Ids(ends[1]));
        }

        /// <summary>A channel whose messages are no datagrams, as TCP's are none.</summary>
        private sealed class Straight(Channel<byte[]> sends, Channel<byte[]> receives) : ILinkControlChannel
        {
            public readonly List<int> Sent = new();

            public Task SendAsync(byte[] message, CancellationToken ct)
            {
                Sent.Add(message.Length);
                return sends.Writer.WriteAsync(message, ct).AsTask();
            }

            public Task<byte[]> ReceiveAsync(CancellationToken ct) => receives.Reader.ReadAsync(ct).AsTask();
        }

        /// <summary>TCP has no trouble with a long message, so the handshake over it is the one of before.</summary>
        [Fact]
        public async Task AConnectionOverTcp_TakesALongListWhole()
        {
            var (there, back) = (Channel.CreateUnbounded<byte[]>(), Channel.CreateUnbounded<byte[]>());
            var (a, b) = (new Straight(there, back), new Straight(back, there));
            var (idsA, idsB) = await LinkOver(a, Pads(12), ReadsPieces, b, Pads(14), ReadsPieces, 30_000);
            Assert.Equal(Ids(Pads(14)), idsA);
            Assert.Equal(Ids(Pads(12)), idsB);
            // Two messages of the key exchange each, and the list.
            Assert.Equal((3, 3), (a.Sent.Count, b.Sent.Count));
            Assert.Equal(30 + LinkConnection.EncodeDeviceList(Pads(12)).Length, a.Sent[2]);
            Assert.Equal(30 + LinkConnection.EncodeDeviceList(Pads(14)).Length, b.Sent[2]);
        }

        /// <summary>The first lists go through the handshake's channel. Over a punched way each of its messages is one datagram, and the whole
        /// connection failed with a long one.</summary>
        [Theory]
        [InlineData(12, 14)]
        [InlineData(3, 12)]
        [InlineData(12, 0)]
        [InlineData(200, 210)]
        public async Task APunchedConnection_TakesLongLists(int countA, int countB)
        {
            int serial = countA < 100 ? 200 : 250;
            RemotePeerDeviceInfo[] padsA = Pads(countA, serial), padsB = Pads(countB, serial);
            var (a, b, fromA, fromB) = await LinkOverUdp(padsA, ReadsPieces, padsB, ReadsPieces, OnePacket, 30_000);
            Assert.Equal(Ids(padsB), a);
            Assert.Equal(Ids(padsA), b);
            foreach (var (way, pads) in new[] { (fromA, padsA), (fromB, padsB) })
            {
                Assert.All(way.Sent, datagram => Assert.InRange(datagram.Length, 1, 1280 - 48));
                int size = LinkConnection.EncodeDeviceList(pads).Length;
                if (pads.Length <= 3) Assert.Equal([(1, size)], way.Lists);
                else Assert.Equal([(2, LongestWhole), (2, (size - 1) % (LongestWhole - 6) + 7)], way.Lists);
            }
        }

        /// <summary>A peer that does not read pieces gets its list in one message, as before, over a way that takes it.</summary>
        [Theory]
        [InlineData(new byte[] { 1, 0 })]
        [InlineData(new byte[] { 1, 0, 1 })]
        [InlineData(new byte[] { 1, 0, 1, 0 })]
        public async Task APunchedConnection_WithAnOlderPeer_IsAsBefore(byte[] older)
        {
            var (a, b, _, fromB) = await LinkOverUdp(Pads(12), older, Pads(14), ReadsPieces, 65535, 30_000);
            Assert.Equal(Ids(Pads(14)), a);
            Assert.Equal(Ids(Pads(12)), b);
            Assert.Equal([(1, LinkConnection.EncodeDeviceList(Pads(14)).Length)], fromB.Lists);
        }

        /// <summary>PadForge says that it reads pieces.</summary>
        [Fact]
        public void TheProgram_SaysThatItReadsPieces()
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(folder.FullName, "PadForge.sln"))) folder = folder.Parent;
            Assert.Contains("new LinkServer(identity, trust, ApprovePairing, new byte[] { 1, 0, 1, 1 });",
                File.ReadAllText(Path.Combine(folder.FullName, "PadForge.App", "Services", "InputService.cs")));
        }
    }
}
