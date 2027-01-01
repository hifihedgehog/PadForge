using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>
    /// Remote Play between two PCs, the parts below the talk: the sealed
    /// datagram, and the receiver that puts the pictures together again. The
    /// networks and the time are simulated.
    /// </summary>
    public class RemotePlayLinkTests
    {
        private const long Ms = MediaClock.Millisecond, Second = MediaClock.Second;

        // ─────────────────────────────────────────────
        //  The sealed datagram
        // ─────────────────────────────────────────────

        private static byte[] Bytes(int seed, int length)
        {
            var b = new byte[length];
            new Random(seed).NextBytes(b);
            return b;
        }

        /// <summary>The two ends of one stream. What one sends lands in its list.</summary>
        /// <param name="systems">Whether the streaming PC has the system's cipher. The watching one has the other then.</param>
        private static (LinkCarrier Streaming, LinkCarrier Watching, List<byte[]> FromStreaming, List<byte[]> FromWatching) Pair(long first = 0, bool? systems = null)
        {
            byte[] key = Bytes(1, 32), salt = Bytes(2, 32);
            List<byte[]> a = new(), b = new();
            return (new LinkCarrier(key, salt, true, 7, d => { a.Add(d.ToArray()); return true; }, first, systems),
                new LinkCarrier(key, salt, false, 9, d => { b.Add(d.ToArray()); return true; }, 0, !systems), a, b);
        }

        [Fact]
        public void ADatagram_IsLaidOutAsTheLinkLaysItOut()
        {
            var (streaming, watching, sent, back) = Pair();
            byte[] packet = Bytes(3, 100), answer = Bytes(4, 40);
            ulong before = (ulong)MediaClock.Now / 10;
            Assert.True(streaming.Send(Bytes(5, 1)));
            Assert.True(streaming.Send(packet));
            Assert.True(watching.Send(answer));
            ulong after = (ulong)MediaClock.Now / 10;

            byte[] d = sent[1];
            Assert.Equal(14 + 100 + 16, d.Length);
            Assert.Equal(new byte[] { 0xD1, 7, 1, 0, 0, 0 }, d[..6]);                 // kind 13 with epoch 1, the number, the second counter
            Assert.InRange(BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(6)), before, after);
            Assert.Equal(new byte[] { 0xD1, 9, 0, 0, 0, 0 }, back[0][..6]);

            // Opened by hand: the key, the nonce with 1 for the streaming PC and 0 for the watching one, the first 14 bytes beside the text.
            byte[] key = PeerCrypto.DeriveKey(Bytes(1, 32), Bytes(2, 32), Encoding.ASCII.GetBytes("padforge-link v1 media"));
            Assert.True(PeerCrypto.Open(key, [1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0], d.AsSpan(0, 14), d.AsSpan(14), out var plain));
            Assert.Equal(packet, plain);
            Assert.True(PeerCrypto.Open(key, new byte[12], back[0].AsSpan(0, 14), back[0].AsSpan(14), out plain));
            Assert.Equal(answer, plain);

            Assert.True(watching.Open(d, out var opened));
            Assert.Equal(packet, opened.ToArray());
            Assert.True(streaming.Open(back[0], out opened));
            Assert.Equal(answer, opened.ToArray());
        }

        /// <summary>One side seals with the system's cipher and the other opens with BouncyCastle's, or the other way around.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void EveryLengthOfAPacket_GoesThrough(bool systems)
        {
            var (streaming, watching, sent, back) = Pair(0, systems);
            for (int length = 1; length <= LinkCarrier.MaxPacket; length++)
            {
                byte[] packet = Bytes(length, length);
                Assert.True(streaming.Send(packet));
                Assert.True(watching.Open(sent[^1], out var opened));
                Assert.True(opened.SequenceEqual(packet));
                Assert.True(watching.Send(packet));
                Assert.True(streaming.Open(back[^1], out opened));
                Assert.True(opened.SequenceEqual(packet));
            }
            Assert.Equal(1230, sent[^1].Length);
            Assert.False(streaming.Send(Bytes(1, LinkCarrier.MaxPacket + 1)));
            Assert.False(streaming.Send(default));
            Assert.Equal(LinkCarrier.MaxPacket, sent.Count);
        }

        /// <summary>The system's cipher and BouncyCastle's make the same bytes of the same packet.</summary>
        [Fact]
        public void TheTwoCiphers_MakeTheSameBytes()
        {
            Assert.True(LinkCipher.SystemHasOne);
            byte[] key = Bytes(6, 32), beside = Bytes(8, 14);
            LinkCipher systems = LinkCipher.New(key, true), other = LinkCipher.New(key, false);
            Assert.NotEqual(systems.GetType(), other.GetType());
            Assert.Equal(systems.GetType(), LinkCipher.New(key).GetType());           // the system's is taken where there is one
            foreach (int length in new[] { 1, 15, 16, 17, 63, 64, 65, 1199, 1200 })
            {
                byte[] nonce = Bytes(length, 12), packet = Bytes(length, length), one = new byte[length + 16], two = new byte[length + 16];
                systems.Seal(nonce, beside, packet, one);
                other.Seal(nonce, beside, packet, two);
                Assert.Equal(two, one);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void OnlyTheOtherPcsDatagramsForThisStream_Open(bool systems)
        {
            var (streaming, watching, sent, back) = Pair(0, systems);
            streaming.Send(Bytes(3, 60));
            watching.Send(Bytes(4, 60));
            byte[] good = sent[0];
            LinkCarrier Other(int key = 1, int salt = 2, bool streams = false) => new(Bytes(key, 32), Bytes(salt, 32), streams, 9, _ => true, 0, !systems);

            Assert.False(Other(key: 8).Open(good, out _));                            // another connection's key
            Assert.False(Other(salt: 8).Open(good, out _));                           // another talk, or its next stream
            Assert.False(Other(streams: true).Open(good, out _));                     // the other direction
            Assert.False(streaming.Open(good, out _));                                // its own datagram, sent back to it
            for (int length = 0; length < good.Length; length++) Assert.False(watching.Open(good[..length], out _));
            Assert.False(watching.Open([.. good, 0], out _));
            Assert.False(watching.Open(new byte[2000], out _));
            for (int bit = 0; bit < good.Length * 8; bit++)
            {
                byte[] bad = [.. good];
                bad[bit / 8] ^= (byte)(1 << bit % 8);
                Assert.False(watching.Open(bad, out var none));                       // the number in front counts as well
                Assert.True(none.IsEmpty);
            }
            // None of that has moved the window.
            Assert.True(watching.Open(good, out _));
            Assert.False(watching.Open(good, out _));                                 // a copy of it
        }

        [Fact]
        public void InventedDatagrams_ChangeNothing()
        {
            var (streaming, watching, sent, _) = Pair();
            var random = new Random(11);
            for (int i = 0; i < 3000; i++)
            {
                byte[] bad = Bytes(i, random.Next(0, 1300));
                if (bad.Length > 1) (bad[0], bad[1]) = (0xD1, 7);
                Assert.False(watching.Open(bad, out _));
            }
            streaming.Send(Bytes(3, 60));
            Assert.True(watching.Open(sent[0], out _));
        }

        [Fact]
        public void TheReplayWindow_IsWideAndExact()
        {
            var window = new LinkCarrier.ReplayWindow();
            void Comes(uint n) { Assert.True(window.IsNew(n), n + " is new"); window.Mark(n); Assert.False(window.IsNew(n), n + " came"); }
            Comes(50_000);
            Comes(50_000 - 8191);                                                     // the last place in it
            Assert.False(window.IsNew(50_000 - 8192));
            Comes(50_001);
            Assert.False(window.IsNew(50_001 - 8192));                                // it moved by one
            Comes(49_990);
            Comes(50_001 + 8191);
            Assert.False(window.IsNew(50_000));
            Assert.False(window.IsNew(50_001));                                       // still known
            Comes(50_002);                                                            // was never there, although its place was used before
            Comes(1_000_000);
            Assert.False(window.IsNew(50_001 + 8191));
            for (uint n = 1_000_000 - 8191; n < 1_000_000; n++) Comes(n);
            Comes(uint.MaxValue);
            Assert.False(window.IsNew(1_000_000));

            // Against a plain list of what came, over the whole range.
            var random = new Random(7);
            window = new LinkCarrier.ReplayWindow();
            var came = new HashSet<uint>();
            long highest = -1;
            for (int i = 0; i < 200_000; i++)
            {
                long n = random.Next(200) switch
                {
                    0 => highest + random.Next(1, 40_000),
                    < 100 => highest + random.Next(1, 4),
                    _ => highest - random.Next(0, 9600),
                };
                if (n < 0) continue;
                bool fresh = n > highest || highest - n < 8192 && !came.Contains((uint)n);
                Assert.Equal(fresh, window.IsNew((uint)n));
                if (!fresh) continue;
                window.Mark((uint)n);
                came.Add((uint)n);
                highest = Math.Max(highest, n);
            }
        }

        /// <summary>Four threads send at once, as the encoder's, the line's, the sound's and the network's do. No counter goes twice.</summary>
        [Fact]
        public void SeveralThreads_NeverShareACounter()
        {
            var (streaming, watching, sent, _) = Pair();
            Parallel.For(0, 4, thread =>
            {
                for (int i = 0; i < 5000; i++) streaming.Send([0x80, (byte)thread, (byte)(i >> 8), (byte)i]);
            });
            Assert.Equal(20_000, sent.Count);
            var next = new int[4];
            for (int i = 0; i < sent.Count; i++)
            {
                Assert.Equal((uint)i, BinaryPrimitives.ReadUInt32LittleEndian(sent[i].AsSpan(2)));
                Assert.True(watching.Open(sent[i], out var packet));
                Assert.Equal(next[packet[1]]++, packet[2] << 8 | packet[3]);
            }
        }

        [Fact]
        public void ACounterAtItsEnd_EndsTheStream()
        {
            var (streaming, watching, sent, _) = Pair(uint.MaxValue - 1L);
            Assert.False(streaming.IsUsedUp);
            Assert.True(streaming.Send([1]));
            Assert.True(streaming.Send([2]));
            Assert.True(streaming.IsUsedUp);
            Assert.False(streaming.Send([3]));                                        // the next one would have the first one's nonce
            Assert.Equal(2, sent.Count);
            Assert.True(watching.Open(sent[0], out _));
            Assert.True(watching.Open(sent[1], out var last));
            Assert.Equal(2, last[0]);
        }

        [Fact]
        public void AClosedStream_SendsNothing()
        {
            var (streaming, _, sent, _) = Pair();
            streaming.Close();
            Assert.False(streaming.Send([1]));
            Assert.Empty(sent);
        }

        /// <summary>At 50 Mbit/s 5,300 datagrams a second go out. The link makes no array for one. What is left is the cipher's own.</summary>
        [Fact]
        public void ADatagram_LeavesNextToNoGarbage()
        {
            byte[] key = Bytes(1, 32), salt = Bytes(2, 32), last = new byte[1300], packet = Bytes(3, 1200);
            int length = 0;
            var streaming = new LinkCarrier(key, salt, true, 7, d => { d.CopyTo(last); length = d.Length; return true; });
            var watching = new LinkCarrier(key, salt, false, 9, _ => true);
            long Round(int times)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < times; i++)
                {
                    streaming.Send(packet);
                    if (!watching.Open(last.AsSpan(0, length), out _)) throw new InvalidOperationException();
                }
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Round(100);
            Assert.InRange(Round(1000) / 2000.0, 0, 400);
        }
    }
}
